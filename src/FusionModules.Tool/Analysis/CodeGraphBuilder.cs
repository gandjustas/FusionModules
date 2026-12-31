using System.Collections.Concurrent;
using FusionModules.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FusionModules.Tool;

/// <summary>
/// Reads projects into a <see cref="CodeGraph"/>, referenced projects first. Three passes over a
/// project: what it declares; what implements what, what runs when a type is constructed and what
/// Entity Framework makes of it; and what each member uses.
/// </summary>
internal sealed class CodeGraphBuilder(CodeGraph graph)
{
    internal static readonly SymbolDisplayFormat TypeName =
        SymbolDisplayFormat.CSharpErrorMessageFormat.WithMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.None);

    private readonly CodeGraph graph = graph;
    private readonly Dictionary<ISymbol, int> known = new(SymbolEqualityComparer.Default);

    /// <summary>The client applications among the projects (WPF, WinForms, MAUI, Blazor WebAssembly), by name: a method of theirs that a control's event calls is an entry.</summary>
    public IReadOnlySet<string> ClientProjects { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    public void Add(SourceProject project, CancellationToken cancellationToken)
    {
        var compilation = project.Compilation;
        graph.Projects[project.Name] = new CodeProject(
            project.Name, project.Path, project.AssemblyName, project.References,
            // A FusionModules module: a hosting startup whose type derives from ModuleBase; another package's startup (Application Insights, say) is not one.
            ModuleFacts.IsModuleAssembly(compilation.Assembly, compilation.GetTypeByMetadataName(ModuleFacts.HostingStartupAttributeMetadataName), ModuleFacts.GetModuleBaseType(compilation)))
        {
            BuildOnly = project.BuildOnly,
        };

        var entryPoint = compilation.GetEntryPoint(cancellationToken);
        var types = new List<INamedTypeSymbol>();
        var seen = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        // Generated code is the project's code as much as the rest: a mapper a generator writes is what runs, and what it calls is reached through it.
        // What the author wrote first: a partial type is in the file of its first part, and one written by hand is not in a generated file.
        var sources = project.Files.OrderBy(f => f.Value.Generated).ThenBy(f => f.Value.Display, StringComparer.Ordinal).ThenBy(f => f.Key.FilePath, StringComparer.Ordinal).ToList();
        graph.GeneratedFiles += sources.Count(f => f.Value.Generated);
        foreach (var (tree, file) in sources.Where(f => f.Value.Mapped))
        {
            mapped.Add(tree);
        }

        var models = Bound(compilation, sources.Select(s => s.Key), cancellationToken);
        foreach (var (tree, file) in sources)
        {
            var model = models[tree];
            var root = tree.GetRoot(cancellationToken);
            foreach (var declaration in root.DescendantNodes(n => n is not (BaseMethodDeclarationSyntax or BasePropertyDeclarationSyntax or BaseFieldDeclarationSyntax)).OfType<BaseTypeDeclarationSyntax>())
            {
                if (model.GetDeclaredSymbol(declaration, cancellationToken) is not INamedTypeSymbol type || CodeFacts.IsExcluded(type))
                {
                    continue;
                }

                type = type.OriginalDefinition;
                DeclareType(type, project, file);
                if (!seen.Add(type))
                {
                    continue; // Another part of a partial type: its members are declared already.
                }

                types.Add(type);
                foreach (var member in type.GetMembers())
                {
                    // An implicit constructor stays: new T() and the container reach it.
                    if (!member.IsImplicitlyDeclared || member is IMethodSymbol { MethodKind: MethodKind.Constructor })
                    {
                        DeclareMember(member, project, file);
                    }
                }
            }

            // Top-level statements: the Main the compiler makes of them.
            if (entryPoint is not null && root is CompilationUnitSyntax unit && unit.Members.OfType<GlobalStatementSyntax>().Any())
            {
                DeclareType(entryPoint.ContainingType, project, file);
                DeclareMember(entryPoint, project, file);
            }
        }

        foreach (var type in types)
        {
            Relate(type, cancellationToken);
        }

        foreach (var (tree, _) in sources)
        {
            new Uses(this, models[tree], entryPoint, cancellationToken).Visit(tree.GetRoot(cancellationToken));
        }

        if (entryPoint is not null && Find(entryPoint) is { } main)
        {
            graph.Mains[project.Name] = main;
        }
    }

    /// <summary>
    /// A semantic model for each file, asked already — for all the files at once — what the walks below ask one after another: a model
    /// keeps what it has bound, and binding is most of the walk's time. The walks themselves stay one after another: the order they
    /// meet the code in is the order of the graph.
    /// </summary>
    private static ConcurrentDictionary<SyntaxTree, SemanticModel> Bound(Compilation compilation, IEnumerable<SyntaxTree> trees, CancellationToken cancellationToken)
    {
        var models = new ConcurrentDictionary<SyntaxTree, SemanticModel>();
        Parallel.ForEach(trees, new ParallelOptions { CancellationToken = cancellationToken }, tree =>
        {
            var model = models[tree] = compilation.GetSemanticModel(tree);
            foreach (var node in tree.GetRoot(cancellationToken).DescendantNodes(CodeFacts.IsRead).Where(n => n is SimpleNameSyntax or InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax))
            {
                model.GetSymbolInfo(node, cancellationToken);
            }
        });
        return models;
    }

    /// <summary>Once every project is read: code that names a request reaches its handler, as a mediator's Send takes it there.</summary>
    public void Finish()
    {
        var handlers = graph.RequestHandlers.GroupBy(h => h.Request).ToDictionary(g => g.Key, g => g.Select(h => h.Handler).ToList());
        if (handlers.Count == 0)
        {
            return;
        }

        foreach (var (from, to) in graph.Links.Keys.ToList())
        {
            var request = graph[to].Kind == NodeKind.Constructor ? graph[to].Type : to;
            if (graph[to].Kind is NodeKind.Type or NodeKind.Constructor && handlers.TryGetValue(request, out var list))
            {
                foreach (var handler in list.Where(h => graph[h].Type != graph[from].Type))
                {
                    graph.Link(from, handler);
                }
            }
        }
    }

    private int? Find(ISymbol symbol)
    {
        symbol = symbol.OriginalDefinition;
        if (!known.TryGetValue(symbol, out var node))
        {
            known[symbol] = node = graph.Find(CodeFacts.Id(symbol)) ?? -1;
        }

        return node < 0 ? null : node;
    }

    // ---- Declarations.

    private int DeclareType(INamedTypeSymbol type, SourceProject project, SourceFile file)
    {
        type = type.OriginalDefinition;
        if (Find(type) is { } existing)
        {
            return existing;
        }

        // The container first: a nested type's leaf is its container, in its container's file.
        int? top = type.ContainingType is { } container ? graph[DeclareType(container, project, file)].Top : null;
        var id = CodeFacts.Id(type);
        var node = graph.Add(id, self => new CodeNode
        {
            Id = id,
            Kind = NodeKind.Type,
            Name = type.ToDisplayString(TypeName),
            Type = self,
            Top = top ?? self,
            Project = top is { } t ? graph[t].Project : project.Name,
            File = top is { } f ? graph[f].File : file.Display,
            // The Razor generator's scaffolding in a component's file (a type for the inference of a generic component's arguments) is written by it, and not by the author of the component.
            Generated = top is { } g ? graph[g].Generated : file.Generated || type.ContainingNamespace.ToDisplayString().StartsWith("__Blazor", StringComparison.Ordinal),
            DeclaredIn = DeclaredIn(type, project) ?? file.Display,
            Line = LineOf(type),
            IsStatic = type.IsStatic,
            IsContract = type.TypeKind == TypeKind.Interface || (type.IsAbstract && !type.IsStatic),
            IsInterface = type.TypeKind == TypeKind.Interface,
            IsVisible = type.DeclaredAccessibility != Accessibility.Private,
            IsPublicApi = IsPublic(type),
        });
        known[type] = node;
        return node;
    }

    private int? DeclareMember(ISymbol member, SourceProject project, SourceFile file)
    {
        member = member.OriginalDefinition;
        NodeKind? kind = member switch
        {
            IMethodSymbol { MethodKind: MethodKind.Constructor or MethodKind.StaticConstructor } => NodeKind.Constructor,
            IMethodSymbol { MethodKind: MethodKind.Ordinary or MethodKind.UserDefinedOperator or MethodKind.Conversion or MethodKind.ExplicitInterfaceImplementation } => NodeKind.Method,
            IPropertySymbol => NodeKind.Property,
            IFieldSymbol { IsImplicitlyDeclared: false } => NodeKind.Field,
            IEventSymbol => NodeKind.Event,
            _ => null,
        };
        if (kind is null)
        {
            return null;
        }

        var type = DeclareType(member.ContainingType, project, file);
        var owner = graph[type];
        var id = CodeFacts.Id(member);
        var node = graph.Add(id, _ => new CodeNode
        {
            Id = id,
            Kind = kind.Value,
            Name = $"{owner.Name}.{(kind == NodeKind.Constructor ? "ctor" : member.Name)}",
            Type = type,
            Top = owner.Top,
            Project = owner.Project,
            File = owner.File,
            Generated = owner.Generated,
            GeneratedMember = !owner.Generated && InGeneratedFile(member, project) == true,
            DeclaredIn = DeclaredIn(member, project) ?? owner.DeclaredIn,
            Line = LineOf(member),
            IsStatic = member.IsStatic,
            PutsTogether = member is IMethodSymbol composing && CodeFacts.PutsTogether(composing),
            Entry = member is IMethodSymbol method ? CodeFacts.EntryOf(method) ?? (ClientProjects.Contains(project.Name) ? CodeFacts.UiHandlerOf(method) : null) : null,
            Role = RoleOf(member),
            IsEmpty = IsEmpty(member),
            IsVisible = member.DeclaredAccessibility != Accessibility.Private,
            IsPublicApi = member.DeclaredAccessibility == Accessibility.Public && IsPublic(member.ContainingType),
        });
        known[member] = node;
        return node;
    }

    /// <summary>Public, and nested in nothing but public types.</summary>
    private static bool IsPublic(INamedTypeSymbol type)
    {
        for (var current = type; current is not null; current = current.ContainingType)
        {
            if (current.DeclaredAccessibility != Accessibility.Public)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Whether the member's own declaration is in a generated file; null for one with no source (an implicit member).</summary>
    private static bool? InGeneratedFile(ISymbol symbol, SourceProject project) =>
        symbol.Locations.FirstOrDefault(l => l.IsInSource)?.SourceTree is { } tree && project.Files.TryGetValue(tree, out var file) ? file.Generated : null;

    private static string? DeclaredIn(ISymbol symbol, SourceProject project) =>
        symbol.Locations.FirstOrDefault(l => l.IsInSource)?.SourceTree is { } tree && project.Files.TryGetValue(tree, out var file) ? file.Display : null;

    /// <summary>The trees whose file is shown as another: a component's class is at its <c>.razor</c> file, and a line of the generated file is not one of that.</summary>
    private readonly HashSet<SyntaxTree> mapped = [];

    private int LineOf(ISymbol symbol) =>
        symbol.Locations.FirstOrDefault(l => l.IsInSource) is { } location ? LineOf(location) : 0;

    private int LineOf(Location location) =>
        location.SourceTree is { } tree && mapped.Contains(tree) ? 0 : location.GetLineSpan().StartLinePosition.Line + 1;

    private static CohesionRole RoleOf(ISymbol member) => member switch
    {
        IMethodSymbol { MethodKind: MethodKind.Constructor or MethodKind.StaticConstructor } => CohesionRole.None,
        IMethodSymbol => CohesionRole.Method,
        IFieldSymbol { IsConst: true } => CohesionRole.None,
        IFieldSymbol => CohesionRole.State,
        IPropertySymbol or IEventSymbol => member.IsAbstract || HasCode(member) ? CohesionRole.Method : CohesionRole.State,
        _ => CohesionRole.None,
    };

    /// <summary>A property or an event written with code, not left to the compiler.</summary>
    private static bool HasCode(ISymbol member) =>
        member.DeclaringSyntaxReferences.Select(r => r.GetSyntax()).Any(syntax => syntax switch
        {
            PropertyDeclarationSyntax property => property.ExpressionBody is not null || property.AccessorList?.Accessors.Any(a => a.Body is not null || a.ExpressionBody is not null) == true,
            IndexerDeclarationSyntax or EventDeclarationSyntax => true,
            _ => false,
        });

    private static bool IsEmpty(ISymbol member)
    {
        if (member is not (IMethodSymbol or IPropertySymbol or IEventSymbol))
        {
            return false;
        }

        if (member.IsAbstract || member.IsExtern)
        {
            return true;
        }

        var syntax = member.DeclaringSyntaxReferences.Select(r => r.GetSyntax()).ToList();
        return syntax.Count == 0
            ? member is IMethodSymbol
            : syntax.All(node => node is BaseMethodDeclarationSyntax { ExpressionBody: null } method && (method.Body is null || method.Body.Statements.Count == 0));
    }

    // ---- What implements what, what runs on construction, what Entity Framework makes of a type.

    private void Relate(INamedTypeSymbol type, CancellationToken cancellationToken)
    {
        if (Find(type) is not { } typeNode)
        {
            return;
        }

        var constructors = type.InstanceConstructors.Select(c => Find(c)).OfType<int>().ToList();
        foreach (var constructor in constructors)
        {
            graph.RunsOnConstruction(typeNode, constructor);
        }

        foreach (var parameter in type.InstanceConstructors.SelectMany(c => c.Parameters))
        {
            Taken(Find(parameter.ContainingSymbol), parameter, parameter.Type, parameter.HasExplicitDefaultValue);
        }

        // An interface's member, wherever the type gets its implementation from — a base class too.
        foreach (var contract in type.AllInterfaces.SelectMany(i => i.GetMembers()))
        {
            if (type.FindImplementationForInterfaceMember(contract) is not { } implementation || Find(implementation) is not { } implementationNode)
            {
                continue;
            }

            graph[implementationNode].IsVisible = true;
            if (Find(contract) is { } contractNode)
            {
                graph.Implements(contractNode, implementationNode, typeNode);
            }
            else
            {
                // The framework's interface: the framework calls it once it has the object.
                if (!type.IsAbstract)
                {
                    graph.RunsOnConstruction(typeNode, implementationNode);
                }
            }
        }

        foreach (var member in type.GetMembers())
        {
            if (Find(member) is not { } node)
            {
                continue;
            }

            for (var overridden = Overridden(member); overridden is not null; overridden = Overridden(overridden))
            {
                if (Find(overridden) is { } baseNode)
                {
                    graph.Implements(baseNode, node, typeNode);
                    graph[node].IsVisible = true;
                }
                else if (overridden.ContainingType.SpecialType != SpecialType.System_Object && !type.IsAbstract)
                {
                    graph.RunsOnConstruction(typeNode, node);
                    graph[node].IsVisible = true;
                    break;
                }
            }

            if (member is IPropertySymbol { SetMethod: not null } injected && HasAttribute(injected, "InjectAttribute"))
            {
                Taken(node, injected, injected.Type, hasDefault: false);
            }

            if (member is IMethodSymbol method)
            {
                foreach (var parameter in method.Parameters.Where(p => HasAttribute(p, "FromServicesAttribute") || HasAttribute(p, "FromKeyedServicesAttribute")))
                {
                    Taken(node, parameter, parameter.Type, parameter.HasExplicitDefaultValue);
                }

                if (CodeFacts.IsMiddlewareInvoke(method))
                {
                    graph.RunsOnConstruction(typeNode, node);
                }

                if (CodeFacts.RequestOf(method) is INamedTypeSymbol request && Find(request) is { } requestNode)
                {
                    graph.RequestHandlers.Add((requestNode, node));
                }
            }

            // What a constructor initializes: the fields and properties written with an initializer.
            if (!member.IsStatic && member is IFieldSymbol or IPropertySymbol && HasInitializer(member, cancellationToken))
            {
                foreach (var constructor in constructors)
                {
                    graph.Link(constructor, node);
                }
            }
        }

        // The type is the entry when none of its members is one of that kind already (a worker's ExecuteAsync).
        if (CodeFacts.TypeEntry(type) is { } entry && !type.GetMembers().Any(m => Find(m) is { } member && graph[member].Entry == entry))
        {
            graph[typeNode].Entry ??= entry;
        }

        foreach (var property in type.GetMembers().OfType<IPropertySymbol>())
        {
            if (property.Type is INamedTypeSymbol { Name: "DbSet", TypeArguments: [INamedTypeSymbol set] } && Find(property) is { } propertyNode && Find(set) is { } setNode)
            {
                graph.EntitySetProperties[propertyNode] = setNode;
            }
        }

        // What data a type holds: a context's sets, and what configures an entity.
        if (HasAttribute(type, "TableAttribute"))
        {
            graph.TabledEntities.Add(typeNode);
        }

        if (CodeFacts.DerivesFrom(type, "Microsoft.EntityFrameworkCore.DbContext"))
        {
            graph.Contexts.Add(typeNode);
            foreach (var property in type.GetMembers().OfType<IPropertySymbol>())
            {
                if (property.Type is INamedTypeSymbol { Name: "DbSet", TypeArguments: [INamedTypeSymbol entity] } && Find(entity) is { } entityNode)
                {
                    graph.EntitySets.Add((typeNode, entityNode));
                }
            }
        }

        foreach (var configuration in type.AllInterfaces.Where(i => i.Name == "IEntityTypeConfiguration" && i.ContainingNamespace.ToDisplayString() == "Microsoft.EntityFrameworkCore"))
        {
            if (configuration.TypeArguments is [INamedTypeSymbol entity] && Find(entity) is { } entityNode)
            {
                graph.EntityConfigurations.Add((typeNode, entityNode));
            }
        }

        foreach (var handler in type.AllInterfaces.Where(CodeFacts.IsEventHandler))
        {
            if (handler.TypeArguments.FirstOrDefault() is INamedTypeSymbol message && Find(message) is { } messageNode)
            {
                graph.Messages.Add(messageNode);
            }
        }
    }

    private static bool HasAttribute(ISymbol symbol, string name) => symbol.GetAttributes().Any(a => a.AttributeClass?.Name == name);

    /// <summary>A class or an interface of the solution's that the container is asked for.</summary>
    private void Taken(int? by, ISymbol at, ITypeSymbol type, bool hasDefault)
    {
        if (by is { } member && type is INamedTypeSymbol { TypeKind: TypeKind.Interface or TypeKind.Class } && Find(type.OriginalDefinition) is { } service)
        {
            graph.ServicesTaken.Add(new ServiceTaken(member, service, LineOf(at), hasDefault));
        }
    }

    private static ISymbol? Overridden(ISymbol symbol) => symbol switch
    {
        IMethodSymbol method => method.OverriddenMethod,
        IPropertySymbol property => property.OverriddenProperty,
        IEventSymbol @event => @event.OverriddenEvent,
        _ => null,
    };

    private static bool HasInitializer(ISymbol member, CancellationToken cancellationToken) =>
        member.DeclaringSyntaxReferences.Any(r => r.GetSyntax(cancellationToken) is VariableDeclaratorSyntax { Initializer: not null } or PropertyDeclarationSyntax { Initializer: not null });

    // ---- Uses: what each member names.

    /// <summary>
    /// Walks one file with the member each node is written in on a stack: a mapped handler's lambda
    /// is a member of its own; other lambdas and local functions belong to the member around them; a
    /// primary constructor's parameters and base arguments to that constructor; what is on a type
    /// itself (an attribute) to the type.
    /// </summary>
    private sealed class Uses(CodeGraphBuilder builder, SemanticModel model, IMethodSymbol? entryPoint, CancellationToken cancellationToken) : CSharpSyntaxWalker
    {
        private readonly CodeGraph graph = builder.graph;
        private readonly Stack<int?> owners = new();
        private readonly Dictionary<SyntaxNode, int> handlers = [];

        private int? Owner => owners.Count > 0 ? owners.Peek() : null;

        private void Within(int? owner, Action visit)
        {
            owners.Push(owner);
            visit();
            owners.Pop();
        }

        private int? Declared(SyntaxNode declaration) =>
            model.GetDeclaredSymbol(declaration, cancellationToken) is { } symbol ? builder.Find(symbol) : null;

        public override void DefaultVisit(SyntaxNode node)
        {
            switch (node)
            {
                case TypeDeclarationSyntax type:
                    VisitType(type);
                    return;
                case MethodDeclarationSyntax when !CodeFacts.IsRead(node):
                    return;
                case BaseTypeDeclarationSyntax or BaseMethodDeclarationSyntax or BasePropertyDeclarationSyntax or EnumMemberDeclarationSyntax:
                    Within(Declared(node), () => base.DefaultVisit(node));
                    return;
                case BaseFieldDeclarationSyntax field:
                    Within(field.Declaration.Variables.FirstOrDefault() is { } first ? Declared(first) : null, () => base.DefaultVisit(node));
                    return;
                case VariableDeclaratorSyntax { Parent.Parent: BaseFieldDeclarationSyntax } variable:
                    Within(Declared(variable), () => base.DefaultVisit(node));
                    return;
                case GlobalStatementSyntax:
                    Within(entryPoint is null ? null : builder.Find(entryPoint), () => base.DefaultVisit(node));
                    return;
                case AnonymousFunctionExpressionSyntax when handlers.TryGetValue(node, out var handler):
                    Within(handler, () => base.DefaultVisit(node));
                    return;
                case InvocationExpressionSyntax invocation:
                    Mapped(invocation);
                    Scanned(invocation);
                    Data(invocation);
                    Tables(invocation);
                    Registered(invocation);
                    break;
                case SimpleNameSyntax name:
                    Named(name);
                    break;
                case ObjectCreationExpressionSyntax { Type: SimpleNameSyntax { Identifier.ValueText: "ServiceDescriptor" }, ArgumentList: { } described } descriptor:
                    Use(model.GetSymbolInfo(node, cancellationToken).Symbol, node);
                    Registers(descriptor, [], described, factory: described.Arguments.ElementAtOrDefault(1)?.Expression is not TypeOfExpressionSyntax);
                    break;
                case BaseObjectCreationExpressionSyntax or ConstructorInitializerSyntax or PrimaryConstructorBaseTypeSyntax or AttributeSyntax or ElementAccessExpressionSyntax:
                    Use(model.GetSymbolInfo(node, cancellationToken).Symbol, node);
                    break;
                case BinaryExpressionSyntax or PrefixUnaryExpressionSyntax or PostfixUnaryExpressionSyntax or AssignmentExpressionSyntax:
                    // A user-defined operator is a call.
                    Use(model.GetSymbolInfo(node, cancellationToken).Symbol as IMethodSymbol is { MethodKind: MethodKind.UserDefinedOperator } @operator ? @operator : null, node);
                    break;
            }

            base.DefaultVisit(node);
        }

        private void VisitType(TypeDeclarationSyntax type)
        {
            var typeNode = Declared(type);
            var primary = type.ParameterList is null
                ? null
                : (model.GetDeclaredSymbol(type, cancellationToken) as INamedTypeSymbol)?.InstanceConstructors
                    .FirstOrDefault(c => c.DeclaringSyntaxReferences.Any(r => r.GetSyntax(cancellationToken) == type));
            var primaryNode = primary is null ? typeNode : builder.Find(primary) ?? typeNode;
            foreach (var child in type.ChildNodes())
            {
                Within(child is ParameterListSyntax or BaseListSyntax ? primaryNode : typeNode, () => Visit(child));
            }
        }

        private void Use(ISymbol? symbol, SyntaxNode at)
        {
            if (symbol is null || Owner is not { } from)
            {
                return;
            }

            symbol = symbol is IMethodSymbol { ReducedFrom: { } reduced } ? reduced : symbol;
            if (builder.Find(symbol) is not { } to)
            {
                return;
            }

            graph.Link(from, to, builder.LineOf(at.GetLocation()));
        }

        private void Named(SimpleNameSyntax name)
        {
            if (name.Parent is NameColonSyntax or NameEqualsSyntax or ExplicitInterfaceSpecifierSyntax)
            {
                return;
            }

            var info = model.GetSymbolInfo(name, cancellationToken);
            switch (info.Symbol ?? info.CandidateSymbols.FirstOrDefault())
            {
                case IParameterSymbol parameter:
                    Captured(parameter);
                    break;
                case INamedTypeSymbol type when IsTypeUse(name):
                    Use(type, name);
                    break;
                case INamedTypeSymbol:
                    break;
                // A construction is linked from the creation; a local function or a lambda is part of its member.
                case IMethodSymbol { MethodKind: MethodKind.Constructor or MethodKind.LocalFunction or MethodKind.AnonymousFunction }:
                    break;
                case { } symbol:
                    Use(symbol, name);
                    break;
            }
        }

        /// <summary>
        /// A type named for a variable, a parameter, a return, a cast, a pattern, a generic argument,
        /// typeof — not the type a <c>new</c> constructs (that is the constructor), not the qualifier
        /// of a member (<c>Type.Member</c> is the member), not a base type or an attribute.
        /// </summary>
        private static bool IsTypeUse(SimpleNameSyntax name)
        {
            if (name.Parent is QualifiedNameSyntax { Left: var left } && left == name)
            {
                return false;
            }

            // The whole of a name written with its namespace: Namespace.Type, as a name or as a member access.
            SyntaxNode node = name;
            while ((node.Parent is QualifiedNameSyntax { Right: var right } && right == node) || node.Parent is AliasQualifiedNameSyntax ||
                   (node.Parent is MemberAccessExpressionSyntax { Name: var member } && member == node))
            {
                node = node.Parent;
            }

            return node.Parent switch
            {
                ObjectCreationExpressionSyntax { Type: var type } when type == node => false,
                MemberAccessExpressionSyntax { Expression: var expression } when expression == node => false,
                AttributeSyntax => false,
                _ => !node.Ancestors().TakeWhile(a => a is not MemberDeclarationSyntax || a is BaseTypeDeclarationSyntax).Any(a => a is BaseListSyntax),
            };
        }

        /// <summary>A primary constructor's parameter used in a member is the type's state, as a field would be: the constructor sets it, the members read it.</summary>
        private void Captured(IParameterSymbol parameter)
        {
            if (parameter.ContainingSymbol is not IMethodSymbol { MethodKind: MethodKind.Constructor } constructor ||
                !constructor.DeclaringSyntaxReferences.Any(r => r.GetSyntax(cancellationToken) is TypeDeclarationSyntax) ||
                builder.Find(constructor) is not { } constructorNode || Owner is not { } from || from == constructorNode)
            {
                return;
            }

            var type = graph[graph[constructorNode].Type];
            var id = $"C:{graph[constructorNode].Id}#{parameter.Name}";
            var isNew = graph.Find(id) is null;
            var captured = graph.Add(id, _ => new CodeNode
            {
                Id = id,
                Kind = NodeKind.Field,
                Name = $"{type.Name}.{parameter.Name}",
                Type = type.Type,
                Top = type.Top,
                Project = type.Project,
                File = type.File,
                Generated = type.Generated,
                DeclaredIn = type.DeclaredIn,
                Line = type.Line,
                Role = CohesionRole.State,
            });
            if (isNew)
            {
                graph.Link(constructorNode, captured);
            }

            graph.Link(from, captured);
        }

        /// <summary>
        /// A call that registers an assembly's types: an argument that is an assembly, or a
        /// <c>…AssemblyContaining&lt;T&gt;</c>, or AutoMapper's types. Which project's assembly, when the
        /// argument says; the call's own name says what kind of types.
        /// </summary>
        private void Scanned(InvocationExpressionSyntax invocation)
        {
            if (model.GetSymbolInfo(invocation, cancellationToken).Symbol is not IMethodSymbol call)
            {
                return;
            }

            string? argument = null;
            string? project = null;
            int? markerNode = null;
            if (call.Name.EndsWith("AssemblyContaining", StringComparison.Ordinal) && call.TypeArguments is [INamedTypeSymbol marker])
            {
                (argument, project, markerNode) = ($"<{marker.Name}>", ProjectOf(marker), builder.Find(marker.OriginalDefinition));
            }
            else if (invocation.ArgumentList.Arguments.FirstOrDefault(a => IsAssembly(model.GetTypeInfo(a.Expression, cancellationToken).Type) || IsAssemblies(a.Expression)) is { } assembly)
            {
                // A local set to the assembly once (fitnet's MediationModule: var commandsHandlersAssembly = typeof(IContractsModule).Assembly).
                var expression = model.GetSymbolInfo(assembly.Expression, cancellationToken).Symbol is ILocalSymbol { DeclaringSyntaxReferences: [var local] }
                    && local.GetSyntax(cancellationToken) is VariableDeclaratorSyntax { Initializer.Value: var value } ? value : assembly.Expression;
                (argument, project, markerNode) = (assembly.Expression.ToString(), AssemblyProject(expression), MarkerOf(expression));
            }
            else if (call.Name is "AddAutoMapper" or "AddMaps" &&
                     invocation.ArgumentList.Arguments.FirstOrDefault(a => a.Expression is TypeOfExpressionSyntax) is { Expression: TypeOfExpressionSyntax typeOf })
            {
                (argument, project) = (typeOf.ToString(), model.GetTypeInfo(typeOf.Type, cancellationToken).Type is INamedTypeSymbol named ? ProjectOf(named) : null);
            }
            else
            {
                return;
            }

            var declared = call.DeclaringSyntaxReferences;
            graph.Scans.Add(new AssemblyScan(Owner, call.Name, AssemblyScan.KindOf(call.Name), project, Owner is { } at ? graph[at].File : "",
                builder.LineOf(invocation.GetLocation()), argument!)
            {
                Marker = markerNode,
                Declarer = declared.Length > 0 ? call.ContainingType.Name : "",
                Private = declared.Length > 0 && call.DeclaredAccessibility == Accessibility.Private,
                ExportedOnly = declared.Any(r => r.GetSyntax(cancellationToken).ToString().Contains("GetExportedTypes", StringComparison.Ordinal)),
            });
        }

        /// <summary><c>db.Set&lt;E&gt;()</c>, whatever the context is called here, and <c>modelBuilder.Entity&lt;E&gt;()</c>.</summary>
        private void Data(InvocationExpressionSyntax invocation)
        {
            var name = invocation.Expression switch
            {
                MemberAccessExpressionSyntax { Name: GenericNameSyntax generic } => generic,
                MemberBindingExpressionSyntax { Name: GenericNameSyntax generic } => generic,
                GenericNameSyntax generic => generic,
                _ => null,
            };
            if (name is not { Identifier.ValueText: "Set" or "Entity", TypeArgumentList.Arguments.Count: 1 } || Owner is not { } from ||
                model.GetSymbolInfo(invocation, cancellationToken).Symbol is not IMethodSymbol { TypeArguments: [INamedTypeSymbol entity] } call || builder.Find(entity) is not { } node)
            {
                return;
            }

            if (call.Name == "Set" && call.ReturnType.Name == "DbSet")
            {
                graph.EntityUses.Add((from, node, builder.LineOf(invocation.GetLocation())));
            }
            else if (call.Name == "Entity" && call.ContainingType.Name == "ModelBuilder")
            {
                graph.EntityMappings.Add((from, node));
            }
        }

        /// <summary>The name a call is written with: the method's, whatever it is called on.</summary>
        private static SimpleNameSyntax? NameOf(InvocationExpressionSyntax invocation) => invocation.Expression switch
        {
            MemberAccessExpressionSyntax access => access.Name,
            MemberBindingExpressionSyntax binding => binding.Name,
            SimpleNameSyntax simple => simple,
            _ => null,
        };

        /// <summary><c>ToTable("orders")</c> and the like on an entity's builder: who says it knows where the entity is.</summary>
        private void Tables(InvocationExpressionSyntax invocation)
        {
            if (NameOf(invocation)?.Identifier.ValueText is "ToTable" or "ToView" or "ToSqlQuery" or "ToFunction" && Owner is { } from &&
                invocation is { Expression: MemberAccessExpressionSyntax { Expression: var on }, ArgumentList.Arguments: [{ Expression: not AnonymousFunctionExpressionSyntax }, ..] } &&
                model.GetTypeInfo(on, cancellationToken).Type is INamedTypeSymbol { Name: "EntityTypeBuilder", TypeArguments: [INamedTypeSymbol entity] } && builder.Find(entity) is { } node)
            {
                graph.EntityTables.Add((from, node));
            }
        }

        /// <summary>
        /// What a call puts in the container, or asks of it. By the call: a lifetime's method (<c>AddScoped</c>, <c>TryAddSingleton</c>, the
        /// keyed ones), a typed client, a context, a <c>ServiceDescriptor</c>; and any other over the service collection that is given a
        /// contract and what implements it. A name that says neither registers what this does not know, and is not guessed at.
        /// </summary>
        private void Registered(InvocationExpressionSyntax invocation)
        {
            if (NameOf(invocation) is not { } name || Owner is not { } from)
            {
                return;
            }

            var text = name.Identifier.ValueText;
            if (text is "GetRequiredService" or "GetRequiredKeyedService")
            {
                if (name is GenericNameSyntax { TypeArgumentList.Arguments: [var asked] } && model.GetTypeInfo(asked, cancellationToken).Type is INamedTypeSymbol service && builder.Find(service.OriginalDefinition) is { } node)
                {
                    graph.ServicesTaken.Add(new ServiceTaken(from, node, builder.LineOf(name.GetLocation()), HasDefault: false));
                }

                return;
            }

            var descriptor = text is "Singleton" or "Scoped" or "Transient" or "KeyedSingleton" or "KeyedScoped" or "KeyedTransient" or "Describe" or "DescribeKeyed";
            if (!descriptor && text != "Scan" && !text.StartsWith("Add", StringComparison.Ordinal) && !text.StartsWith("TryAdd", StringComparison.Ordinal))
            {
                return;
            }

            if (model.GetSymbolInfo(invocation, cancellationToken).Symbol is not IMethodSymbol call)
            {
                return;
            }

            var method = call.ReducedFrom ?? call;
            if (descriptor ? method.ContainingType.Name != "ServiceDescriptor"
                : method.Parameters.FirstOrDefault()?.Type.Name is not ("IServiceCollection" or "IHostApplicationBuilder" or "WebApplicationBuilder"))
            {
                return;
            }

            if (text == "Scan")
            {
                graph.ScansForServices = true;
                return;
            }

            var hosted = text == "AddHostedService";
            var types = call.TypeArguments;
            if (!hosted && !descriptor && !IsRegistration(text) &&
                !(types is [INamedTypeSymbol contract, INamedTypeSymbol given] && given.AllInterfaces.Append<INamedTypeSymbol?>(given.BaseType).Any(b => SymbolEqualityComparer.Default.Equals(b?.OriginalDefinition, contract.OriginalDefinition))))
            {
                return;
            }

            Registers(invocation, types, invocation.ArgumentList, factory: call.Parameters.Any(p => p.Name is "implementationFactory" or "implementationInstance" or "factory"), hosted);
            if (text.Contains("DbContext", StringComparison.Ordinal) && types is [_, INamedTypeSymbol context])
            {
                // AddDbContext<IOrders, OrdersContext>: the context itself is there too.
                Registers(invocation, [context], invocation.ArgumentList, factory: false);
            }
        }

        private static bool IsRegistration(string call)
        {
            var name = call.StartsWith("Try", StringComparison.Ordinal) ? call[3..] : call;
            return name is "AddSingleton" or "AddScoped" or "AddTransient" or "AddKeyedSingleton" or "AddKeyedScoped" or "AddKeyedTransient" or "AddHttpClient" or "AddGrpcClient" or "AddRefitClient"
                || name.Contains("DbContext", StringComparison.Ordinal);
        }

        private void Registers(ExpressionSyntax at, IReadOnlyList<ITypeSymbol> types, ArgumentListSyntax arguments, bool factory, bool hosted = false)
        {
            if (Owner is not { } from)
            {
                return;
            }

            // AddSingleton(typeof(IStore<>), typeof(Store<>)): the types are arguments.
            var named = types.Count > 0 ? types : [.. arguments.Arguments.Select(a => a.Expression).OfType<TypeOfExpressionSyntax>().Select(t => model.GetTypeInfo(t.Type, cancellationToken).Type).OfType<ITypeSymbol>()];
            int? Node(ITypeSymbol? type) => type is INamedTypeSymbol symbol ? builder.Find(symbol.OriginalDefinition) : null;
            if (named.Count == 0)
            {
                return;
            }

            var service = hosted ? null : Node(named[0]);
            var implementation = factory ? null : Node(named[^1]) is { } last && !graph[last].IsContract ? last : (int?)null;
            var mentioned = named.Skip(hosted ? 0 : 1).Select(Node)
                .Concat(arguments.Arguments.Select(a => Node(model.GetTypeInfo(a.Expression is LambdaExpressionSyntax { ExpressionBody: { } body } ? body : a.Expression, cancellationToken).Type)))
                .Concat(arguments.DescendantNodes().OfType<SimpleNameSyntax>().Select(n => Node(model.GetSymbolInfo(n, cancellationToken).Symbol as INamedTypeSymbol)))
                .Append(implementation).OfType<int>().Distinct().ToList();
            if (service is not null || mentioned.Count > 0)
            {
                graph.Registrations.Add(new ServiceRegistration(from, service, implementation, mentioned, builder.LineOf(at.GetLocation())));
            }
        }

        private static bool IsAssembly(ITypeSymbol? type) => type?.ToDisplayString() == "System.Reflection.Assembly";

        private bool IsAssemblies(ExpressionSyntax expression) =>
            model.GetTypeInfo(expression, cancellationToken).Type is IArrayTypeSymbol { ElementType: var element } && IsAssembly(element);

        /// <summary><c>typeof(T).Assembly</c>, <c>Assembly.GetExecutingAssembly()</c> (the caller's own), <c>Assembly.GetAssembly(typeof(T))</c>; null for anything else.</summary>
        private string? AssemblyProject(ExpressionSyntax expression) => expression switch
        {
            MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Assembly", Expression: TypeOfExpressionSyntax typeOf } =>
                model.GetTypeInfo(typeOf.Type, cancellationToken).Type is INamedTypeSymbol named ? ProjectOf(named) : null,
            InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "GetExecutingAssembly" } } =>
                Owner is { } owner ? graph[owner].Project : null,
            InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "GetAssembly" }, ArgumentList.Arguments: [{ Expression: TypeOfExpressionSyntax typeOf }] } =>
                model.GetTypeInfo(typeOf.Type, cancellationToken).Type is INamedTypeSymbol named ? ProjectOf(named) : null,
            _ => null,
        };

        /// <summary>The T of <c>typeof(T).Assembly</c> or <c>Assembly.GetAssembly(typeof(T))</c>; the caller's own type for <c>GetExecutingAssembly()</c>.</summary>
        private int? MarkerOf(ExpressionSyntax expression) => expression switch
        {
            MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Assembly", Expression: TypeOfExpressionSyntax typeOf } =>
                model.GetTypeInfo(typeOf.Type, cancellationToken).Type is INamedTypeSymbol named ? builder.Find(named.OriginalDefinition) : null,
            InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "GetExecutingAssembly" } } => Owner,
            InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "GetAssembly" }, ArgumentList.Arguments: [{ Expression: TypeOfExpressionSyntax typeOf }] } =>
                model.GetTypeInfo(typeOf.Type, cancellationToken).Type is INamedTypeSymbol named ? builder.Find(named.OriginalDefinition) : null,
            _ => null,
        };

        private string? ProjectOf(INamedTypeSymbol type) => builder.Find(type.OriginalDefinition) is { } node ? graph[node].Project : null;

        /// <summary>
        /// A minimal API's handler: a lambda passed to MapGet and the like becomes a node of its own,
        /// an entry — Main is wiring, the lambda is a feature; a method passed as the handler is an
        /// entry itself.
        /// </summary>
        private void Mapped(InvocationExpressionSyntax invocation)
        {
            if (invocation.ArgumentList.Arguments.LastOrDefault()?.Expression is not { } handler ||
                model.GetSymbolInfo(invocation, cancellationToken).Symbol is not IMethodSymbol map ||
                !map.Name.StartsWith("Map", StringComparison.Ordinal) ||
                map.ContainingType?.Name is not ("EndpointRouteBuilderExtensions" or "RouteHandlerServices") ||
                !(map.ReducedFrom ?? map).Parameters.Any(p => p.Type.Name == "Delegate"))
            {
                return;
            }

            if (handler is AnonymousFunctionExpressionSyntax lambda)
            {
                if (Owner is not { } mapper)
                {
                    return;
                }

                var outer = graph[mapper];
                var route = invocation.ArgumentList.Arguments.Count > 1 && invocation.ArgumentList.Arguments[0].Expression is LiteralExpressionSyntax literal ? " " + literal.Token.ValueText : "";
                var id = $"H:{outer.Id}@{lambda.SpanStart}";
                handlers[lambda] = graph.Add(id, _ => new CodeNode
                {
                    Id = id,
                    Kind = NodeKind.Handler,
                    Name = $"{outer.Name} → {map.Name}{route}",
                    Type = outer.Type,
                    Top = outer.Top,
                    Project = outer.Project,
                    File = outer.File,
                    Generated = outer.Generated,
                    GeneratedMember = outer.GeneratedMember,
                    DeclaredIn = outer.DeclaredIn,
                    Line = builder.LineOf(lambda.GetLocation()),
                    IsStatic = true,
                    Entry = "endpoint",
                    Role = CohesionRole.Method,
                    IsVisible = true,
                });
                foreach (var parameter in (model.GetSymbolInfo(lambda, cancellationToken).Symbol as IMethodSymbol)?.Parameters ?? [])
                {
                    builder.Taken(handlers[lambda], parameter, parameter.Type, parameter.HasExplicitDefaultValue);
                }
            }
            else if (model.GetSymbolInfo(handler, cancellationToken) is var info && (info.Symbol ?? info.CandidateSymbols.FirstOrDefault()) is IMethodSymbol method &&
                     builder.Find(method) is { } target)
            {
                graph[target].Entry ??= "endpoint";
                foreach (var parameter in method.Parameters)
                {
                    builder.Taken(target, parameter, parameter.Type, parameter.HasExplicitDefaultValue);
                }
            }
        }

    }
}
