using System.Text.Json;
using System.Collections.Concurrent;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FusionModules.Tool.Modularize;

/// <summary>What the source says of declarations that the graph does not keep: lines, base types, packages, kinds, global usings.</summary>
internal sealed class Declarations
{
    private static readonly string[] HandlerInterfaces = ["IRequestHandler", "INotificationHandler", "IConsumer", "IIntegrationEventHandler"];
    private static readonly string[] MappingInterfaces = ["IMapFrom", "IMapTo"];

    private readonly Dictionary<string, (INamedTypeSymbol Symbol, SourceProject Project)> byName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PackageAssets> packagesOf = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> globalUsings = new(StringComparer.Ordinal);
    private readonly HashSet<string> solutionAssemblies;
    private readonly IReadOnlyList<SourceProject> sources;
    private readonly ConcurrentDictionary<(string Project, string Name), (HashSet<string> All, HashSet<string> Code)> namesOf = new();

    private readonly HashSet<(string Project, string File)> generatedFiles = [];

    private Declarations(Analysis analysis)
    {
        solutionAssemblies = analysis.Sources.Select(s => s.Compilation.AssemblyName ?? s.AssemblyName).ToHashSet(StringComparer.Ordinal);
        sources = analysis.Sources;
        foreach (var project in analysis.Sources)
        {
            foreach (var tree in project.Files.Keys)
            {
                var model = project.Compilation.GetSemanticModel(tree);
                foreach (var declaration in tree.GetRoot().DescendantNodes().OfType<BaseTypeDeclarationSyntax>())
                {
                    if (model.GetDeclaredSymbol(declaration) is INamedTypeSymbol symbol)
                    {
                        byName.TryAdd($"{project.Name}|{symbol.OriginalDefinition.ToDisplayString(CodeGraphBuilder.TypeName)}", (symbol.OriginalDefinition, project));
                    }
                }
            }

            generatedFiles.UnionWith(project.Files.Values.Where(f => f.Generated).Select(f => (project.Name, f.Display.Replace('\\', '/'))));
            globalUsings[project.Name] = [.. project.Files.Where(f => !f.Value.Generated)
                .SelectMany(f => f.Key.GetRoot().DescendantNodes().OfType<UsingDirectiveSyntax>())
                .Where(u => u.GlobalKeyword.ValueText.Length > 0).Select(u => u.ToString().Trim().TrimEnd(';')).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
            // The assets file where MSBuild put it (a BaseIntermediateOutputPath of the solution's moves it), else the default place.
            var assets = analysis.Inventory.Projects.FirstOrDefault(p => p.Name == project.Name)?.ProjectAssetsFile is { Length: > 0 } evaluated ? evaluated
                : System.IO.Path.Combine(project.Directory, "obj", "project.assets.json");
            packagesOf[project.Name] = File.Exists(assets) ? PackageAssets.Parse(File.ReadAllText(assets)) : new PackageAssets();
            if (!File.Exists(assets))
            {
                Unrestored.Add(project.Name);
            }
        }
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Analysis, Declarations> Read = [];

    /// <summary>The declarations of an analysis, read once: the construction asks for them, and the steps.</summary>
    public static Declarations Of(Analysis analysis) => Read.GetValue(analysis, a => new Declarations(a));

    /// <summary>The projects without obj/project.assets.json: not restored, so the packages their code needs are not known.</summary>
    public SortedSet<string> Unrestored { get; } = new(StringComparer.Ordinal);

    private (INamedTypeSymbol Symbol, SourceProject Project)? Find(CodeNode node) =>
        byName.TryGetValue($"{node.Project}|{node.Name}", out var found) ? found : null;

    /// <summary>The first and last line of the declaration (of a partial type, its first part).</summary>
    public int[]? Lines(CodeNode node) => Lines(node.Project, node.Name);

    /// <summary>The first and last line of a declaration found by project and name.</summary>
    public int[]? Lines(string project, string name)
    {
        if (!byName.TryGetValue($"{project}|{name}", out var found) || found.Symbol.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is not { } syntax)
        {
            return null;
        }

        var span = syntax.GetLocation().GetLineSpan();
        return [span.StartLinePosition.Line + 1, span.EndLinePosition.Line + 1];
    }

    /// <summary>The type a nested type is declared in, all the way out; the type itself when it is not nested.</summary>
    private static INamedTypeSymbol Outermost(INamedTypeSymbol type)
    {
        while (type.ContainingType is { } outer)
        {
            type = outer;
        }

        return type;
    }

    /// <summary>Whether the file declares a top-level type other than these: then the file does not move whole.</summary>
    public bool HasOthers(string project, string file, IEnumerable<string> names)
    {
        var known = names.ToHashSet(StringComparer.Ordinal);
        var path = file.Replace('\\', '/');
        return byName.Values.Any(d => d.Project.Name == project && d.Symbol.ContainingType is null
            && !known.Contains(d.Symbol.ToDisplayString(CodeGraphBuilder.TypeName))
            && d.Symbol.DeclaringSyntaxReferences.Any(r => d.Project.Files.TryGetValue(r.SyntaxTree, out var f) && f.Display.Replace('\\', '/') == path));
    }

    /// <summary>The graph ids of its base type and interfaces that the solution declares.</summary>
    public List<string> BaseTypes(CodeNode node) =>
        Find(node)?.Symbol is { } symbol
            ? [.. new[] { symbol.BaseType }.Concat(symbol.Interfaces).OfType<INamedTypeSymbol>()
                .Where(b => solutionAssemblies.Contains(b.ContainingAssembly?.Name ?? "")).Select(b => CodeFacts.Id(b.OriginalDefinition))]
            : [];

    public List<string> GlobalUsings(string project) => globalUsings.GetValueOrDefault(project) ?? [];

    /// <summary>The graph id of a declaration found by project and name, or null.</summary>
    public string? IdOf(string project, string name) => byName.TryGetValue($"{project}|{name}", out var found) ? CodeFacts.Id(found.Symbol) : null;

    /// <summary>Whether the type is an EF Core context: its data is the modules' to decide on, never a contract's.</summary>
    public bool IsContext(string project, string name) =>
        byName.TryGetValue($"{project}|{name}", out var found) && Derives(found.Symbol, "DbContext");

    /// <summary>The files a type is declared in, as the project shows them: a partial type (a migration and its Designer) has more than one.</summary>
    public List<string> Files(string project, string name) =>
        byName.TryGetValue($"{project}|{name}", out var found)
            ? [.. found.Symbol.DeclaringSyntaxReferences.Select(r => found.Project.Files.TryGetValue(r.SyntaxTree, out var f) ? f.Display.Replace('\\', '/') : "").Where(f => f.Length > 0).Distinct(StringComparer.Ordinal)]
            : [];

    /// <summary>Whether a generator or the build writes the file: it is written again where the code it was made from goes, and no step moves it.</summary>
    public bool IsGenerated(string project, string file) =>
        generatedFiles.Contains((project, file.Replace('\\', '/')));

    /// <summary>Whether a generator alone declares the type: it has no file of an author's to move.</summary>
    public bool OnlyGenerated(string project, string name) =>
        Files(project, name) is { Count: > 0 } files && files.All(file => IsGenerated(project, file));

    /// <summary>Every top-level type the projects declare: (project, display name, file as the project shows it, graph id).</summary>
    public IEnumerable<(string Project, string Name, string File, string Id)> TopLevel() =>
        byName.Values.Where(d => d.Symbol.ContainingType is null && d.Symbol.DeclaringSyntaxReferences.Length > 0)
            .Select(d => (d.Project.Name, d.Symbol.ToDisplayString(CodeGraphBuilder.TypeName),
                d.Project.Files.TryGetValue(d.Symbol.DeclaringSyntaxReferences[0].SyntaxTree, out var f) ? f.Display.Replace('\\', '/') : "", CodeFacts.Id(d.Symbol)))
            .OrderBy(d => d.Item1, StringComparer.Ordinal).ThenBy(d => d.Item2, StringComparer.Ordinal);

    /// <summary>
    /// The graph ids of the solution's types a declaration names: types, members' types, attributes' typeof. Without registrations,
    /// a call that registers or maps what another type holds (Add…, Use…, Map…, Register…, Configure…) does not count: the call
    /// moves into the module's class, and the caller no longer names it.
    /// </summary>
    public HashSet<string> Named(string project, string name, bool registrations = true)
    {
        var (all, code) = namesOf.GetOrAdd((project, name), key => NamedIn(key.Project, key.Name));
        return registrations ? all : code;
    }

    /// <summary>Reads what every top-level type names, all at once: the steps ask it of each, and the compiler's answers are most of their time.</summary>
    public void ReadNames()
    {
        ownModuleNames ??= OwnModuleNames();
        Parallel.ForEach(TopLevel().ToList(), type => Named(type.Project, type.Name));
    }

    private (HashSet<string> All, HashSet<string> Code) NamedIn(string project, string name)
    {
        var (all, code) = (new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal));
        if (!byName.TryGetValue($"{project}|{name}", out var found))
        {
            return (all, code);
        }

        foreach (var reference in found.Symbol.DeclaringSyntaxReferences)
        {
            var model = found.Project.Compilation.GetSemanticModel(reference.SyntaxTree);
            foreach (var node in reference.GetSyntax().DescendantNodes(CodeFacts.IsRead))
            {
                if (node is MethodDeclarationSyntax method && !CodeFacts.IsRead(method))
                {
                    var ids = CodeFacts.TypesOfModel(method, model).Select(Outermost).Where(t => solutionAssemblies.Contains(t.ContainingAssembly?.Name ?? "")).Select(CodeFacts.Id).ToList();
                    all.UnionWith(ids);
                    code.UnionWith(ids);
                }

                if (node is not SimpleNameSyntax simple)
                {
                    continue;
                }

                var type = NamedBy(simple, model);
                if (type is null || !solutionAssemblies.Contains(type.ContainingAssembly?.Name ?? "") || SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, found.Symbol))
                {
                    continue;
                }

                var id = CodeFacts.Id(type.OriginalDefinition);
                all.Add(id);
                if (!code.Contains(id) && RegistrationOf(simple, model) is null && !IsMarker(simple, model, found.Project))
                {
                    code.Add(id);
                }
            }
        }

        return (all, code);
    }

    /// <summary>The top-level type a name is of, or whose member it is.</summary>
    private static INamedTypeSymbol? NamedBy(SimpleNameSyntax simple, SemanticModel model)
    {
        var type = model.GetSymbolInfo(simple).Symbol switch
        {
            INamedTypeSymbol t => t,
            IMethodSymbol m => (m.ReducedFrom ?? m).ContainingType,
            IPropertySymbol p => p.ContainingType,
            IFieldSymbol f => f.ContainingType,
            _ => null,
        };
        return type is null ? null : Outermost(type);
    }

    private HashSet<string>? ownModuleNames;

    private HashSet<string> OwnModuleNames() => OwnModules().Select(o => o.Name).ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// Whether a name is how a program gives a module's assembly away and no use of the type: typeof(X).Assembly, a typeof in a list, or
    /// a class that is a module by the solution's own interface (found on starter-kit, whose Program lists typeof(BillingModule) for its
    /// loader and typeof(GetTenantStatusQueryHandler) for Mediator: 252 types behind them were the contracts).
    /// </summary>
    private bool IsMarker(SimpleNameSyntax simple, SemanticModel model, SourceProject project)
    {
        // Of another project: what the program holds itself may move, and a list of it is a use like any other.
        if (!IsProgram(project) || model.GetSymbolInfo(simple).Symbol is not INamedTypeSymbol symbol || symbol.ContainingAssembly?.Name is not { } assembly
            || assembly == project.Compilation.AssemblyName || !solutionAssemblies.Contains(assembly))
        {
            return false;
        }

        if (simple.Ancestors().TakeWhile(a => a is NameSyntax or TypeOfExpressionSyntax).OfType<TypeOfExpressionSyntax>().FirstOrDefault() is { } type
            && type.Parent is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Assembly" } or ExpressionElementSyntax or InitializerExpressionSyntax)
        {
            return true;
        }

        ownModuleNames ??= OwnModuleNames();
        return ownModuleNames.Contains(symbol.OriginalDefinition.ToDisplayString(CodeGraphBuilder.TypeName));
    }

    private static bool IsProgram(SourceProject project) => project.Compilation.Options.OutputKind is not OutputKind.DynamicallyLinkedLibrary;

    /// <summary>Where a program names a type of another project only to give its assembly away (<see cref="IsMarker"/>): the graph id of the type's top-level type.</summary>
    internal sealed record Marker(string Project, string File, int Line, string Type, string Target);

    /// <summary>Every such place of the programs' own code.</summary>
    public List<Marker> Markers()
    {
        var found = new List<Marker>();
        foreach (var project in sources.Where(IsProgram))
        {
            foreach (var (tree, file) in project.Files.Where(f => !f.Value.Generated))
            {
                var model = project.Compilation.GetSemanticModel(tree);
                foreach (var simple in tree.GetRoot().DescendantNodes().OfType<SimpleNameSyntax>())
                {
                    if (IsMarker(simple, model, project) && model.GetSymbolInfo(simple).Symbol is INamedTypeSymbol type)
                    {
                        found.Add(new Marker(project.Name, file.Display.Replace('\\', '/'), simple.Line(), type.ToDisplayString(CodeGraphBuilder.TypeName), CodeFacts.Id(Outermost(type).OriginalDefinition)));
                    }
                }
            }
        }

        return found;
    }

    /// <summary>
    /// Whether a declaration of a program is a generator's alone: it names what the generator found in the assemblies the program
    /// references (Mediator lists every handler), and is written again without them.
    /// </summary>
    public bool IsGeneratedInProgram(string project, string name) =>
        byName.TryGetValue($"{project}|{name}", out var found) && IsProgram(found.Project)
        // The class of the top-level statements may have a generated part and no other declaration: the statements are the author's.
        && found.Project.Compilation.GetEntryPoint(default)?.ContainingType is var main && !SymbolEqualityComparer.Default.Equals(main, found.Symbol)
        && found.Symbol.DeclaringSyntaxReferences is { Length: > 0 } references && references.All(r => found.Project.Files.TryGetValue(r.SyntaxTree, out var file) && file.Generated);

    private readonly Dictionary<string, HashSet<string>> onlyMarked = new(StringComparer.Ordinal);

    /// <summary>
    /// The graph ids of the types a declaration of a program names as <see cref="IsMarker"/> says and nowhere else. The top-level
    /// statements declare no type, and are the program's all the same.
    /// </summary>
    public HashSet<string> OnlyMarked(string project, string name)
    {
        var key = $"{project}|{name}";
        if (onlyMarked.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var marked = onlyMarked[key] = new HashSet<string>(StringComparer.Ordinal);
        if (sources.FirstOrDefault(s => s.Name == project) is not { } source || !IsProgram(source))
        {
            return marked;
        }

        List<SyntaxNode> parts = byName.TryGetValue(key, out var found) ? [.. found.Symbol.DeclaringSyntaxReferences.Select(r => r.GetSyntax())]
            : name == "Program" ? [.. source.Files.Keys.SelectMany(t => t.GetRoot().ChildNodes().OfType<GlobalStatementSyntax>())]
            : [];
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var part in parts)
        {
            var model = source.Compilation.GetSemanticModel(part.SyntaxTree);
            foreach (var simple in part.DescendantNodes().OfType<SimpleNameSyntax>())
            {
                if (NamedBy(simple, model) is { } type)
                {
                    (IsMarker(simple, model, source) ? marked : used).Add(CodeFacts.Id(type.OriginalDefinition));
                }
            }
        }

        marked.ExceptWith(used);
        return marked;
    }

    /// <summary>Method names that register or map what a type holds: the calls a module's class makes instead of its caller.</summary>
    private static readonly string[] RegistrationPrefixes = ["Add", "Use", "Map", "Register", "Configure"];

    /// <summary>The registration call a name is part of — its method's name, or the type it is called on — or null.</summary>
    private static InvocationExpressionSyntax? RegistrationOf(SimpleNameSyntax simple, SemanticModel model)
    {
        // The nearest call whose callee — not its arguments — holds the name: Orders.OrdersEndpoints.Map(app) holds OrdersEndpoints.
        var invocation = simple.Ancestors().TakeWhile(a => a is MemberAccessExpressionSyntax or InvocationExpressionSyntax or QualifiedNameSyntax or AliasQualifiedNameSyntax)
            .OfType<InvocationExpressionSyntax>().FirstOrDefault(call => call.Expression.Span.Contains(simple.Span));
        return invocation is not null && model.GetSymbolInfo(invocation).Symbol is IMethodSymbol method && (method.IsStatic || method.ReducedFrom is not null)
            && RegistrationPrefixes.Any(prefix => method.Name.StartsWith(prefix, StringComparison.Ordinal))
            // Pass.Register(customer, …) on fitnet is a factory.
            && CodeFacts.HostingRoleOf((method.ReducedFrom ?? method).Parameters.FirstOrDefault()?.Type) is not null ? invocation : null;
    }

    /// <summary>
    /// A call outside a type to a static or extension method of it that registers or maps what it holds. Besides where and what: the type
    /// of the method's first parameter, the type the call is made in, the pipeline calls its method makes (UseAuthentication…), and the
    /// arguments that name what is internal to the caller's project, with their value where the source gives it.
    /// </summary>
    internal sealed record RegistrationCall(string Project, string File, int Line, string Call, string Target, string Method, HostingRole? Receiver)
    {
        public string FirstType { get; init; } = "";

        public string Caller { get; init; } = "";

        public List<string> Pipeline { get; init; } = [];

        public List<string> CallerArguments { get; init; } = [];
    }

    /// <summary>The calls that build the host's request pipeline: a module's Configure runs after it, so they stay in the host.</summary>
    internal static readonly string[] PipelineCalls = ["UseRouting", "UseAuthentication", "UseAuthorization", "UseCors", "UseEndpoints"];

    private static List<string> PipelineOf(IMethodSymbol method)
    {
        var calls = new List<string>();
        foreach (var reference in method.DeclaringSyntaxReferences)
        {
            foreach (var invocation in reference.GetSyntax().DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                var name = invocation.Expression switch
                {
                    MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
                    SimpleNameSyntax simple => simple.Identifier.ValueText,
                    _ => "",
                };
                if (PipelineCalls.Contains(name, StringComparer.Ordinal) && !calls.Contains(name, StringComparer.Ordinal))
                {
                    calls.Add(name);
                }
            }
        }

        return calls;
    }

    /// <summary>The arguments of a call that name a member of a type of the caller's project that is not public: "Module.Passes (\"Passes\")".</summary>
    private static List<string> CallerArgumentsOf(InvocationExpressionSyntax invocation, SemanticModel model, string assembly)
    {
        var found = new List<string>();
        foreach (var argument in invocation.ArgumentList.Arguments)
        {
            if (model.GetSymbolInfo(argument.Expression).Symbol is not (IFieldSymbol or IPropertySymbol) || model.GetSymbolInfo(argument.Expression).Symbol is not { ContainingType: { } owner } symbol
                || owner.ContainingAssembly?.Name != assembly || owner.DeclaredAccessibility == Accessibility.Public)
            {
                continue;
            }

            var value = symbol switch
            {
                IFieldSymbol { HasConstantValue: true } constant => constant.ConstantValue?.ToString(),
                _ => symbol.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() switch
                {
                    VariableDeclaratorSyntax { Initializer.Value: var initial } => Literal(initial),
                    PropertyDeclarationSyntax { Initializer.Value: var initial } => Literal(initial),
                    _ => null,
                },
            };
            found.Add(value is null ? argument.ToString() : $"{argument} (\"{value}\")");
        }

        return found;

        static string? Literal(ExpressionSyntax expression) => expression switch
        {
            LiteralExpressionSyntax literal => literal.Token.ValueText,
            BaseObjectCreationExpressionSyntax { ArgumentList.Arguments: [{ Expression: LiteralExpressionSyntax literal }] } => literal.Token.ValueText,
            _ => null,
        };
    }

    /// <summary>The registration calls of the projects to the solution's types, made from another type: where, what, to which type (graph id).</summary>
    public List<RegistrationCall> RegistrationCalls()
    {
        var calls = new List<RegistrationCall>();
        // Every project, not only those that declare a type: a host whose only file is a Program.cs of top-level statements declares none.
        foreach (var project in sources)
        {
            foreach (var (tree, file) in project.Files.Where(f => !f.Value.Generated))
            {
                var model = project.Compilation.GetSemanticModel(tree);
                foreach (var invocation in tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>())
                {
                    var name = invocation.Expression switch
                    {
                        MemberAccessExpressionSyntax member => member.Name,
                        SimpleNameSyntax simple => simple,
                        _ => null,
                    };
                    if (name is null || RegistrationOf(name, model) is null || model.GetSymbolInfo(invocation).Symbol is not IMethodSymbol method)
                    {
                        continue;
                    }

                    var target = Outermost((method.ReducedFrom ?? method).ContainingType.OriginalDefinition);
                    var caller = model.GetEnclosingSymbol(invocation.SpanStart);
                    var callerType = (caller as INamedTypeSymbol ?? caller?.ContainingType) is { } enclosing ? Outermost(enclosing) : null;

                    if (!solutionAssemblies.Contains(target.ContainingAssembly?.Name ?? "") || SymbolEqualityComparer.Default.Equals(callerType?.OriginalDefinition, target))
                    {
                        continue;
                    }

                    var declared = method.ReducedFrom ?? method;
                    var receiver = CodeFacts.HostingRoleOf(declared.Parameters.FirstOrDefault()?.Type);
                    calls.Add(new RegistrationCall(project.Name, file.Display.Replace('\\', '/'), name.Line(), Written(invocation, name), CodeFacts.Id(target), method.Name, receiver)
                    {
                        FirstType = declared.Parameters.FirstOrDefault()?.Type.Name ?? "",
                        Caller = callerType?.OriginalDefinition.ToDisplayString(CodeGraphBuilder.TypeName) ?? "",
                        Pipeline = PipelineOf(declared.OriginalDefinition),
                        CallerArguments = CallerArgumentsOf(invocation, model, project.AssemblyName),
                    });
                }
            }
        }

        return [.. calls.OrderBy(c => c.Project, StringComparer.Ordinal).ThenBy(c => c.File, StringComparer.Ordinal).ThenBy(c => c.Line)];
    }

    /// <summary>
    /// A type of the solution's the top-level statements of a program name: by a registration of the host's own
    /// (services.AddScoped&lt;IStock, Stock&gt;(), app.MapHub&lt;OrdersHub&gt;(…)), which moves into the module's class, or in code that stays.
    /// </summary>
    internal sealed record ProgramUse(string Project, string Target, RegistrationCall? Registration);

    /// <summary>
    /// What top-level statements name: they declare no type, so that no declaration says it, and a type they use became internal to
    /// its module with the host still calling it.
    /// </summary>
    public List<ProgramUse> ProgramUses() => programUses ??= ReadProgramUses();

    private List<ProgramUse>? programUses;

    private List<ProgramUse> ReadProgramUses()
    {
        var uses = new List<ProgramUse>();
        foreach (var project in sources.Where(IsProgram))
        {
            foreach (var (tree, file) in project.Files.Where(f => !f.Value.Generated))
            {
                var model = project.Compilation.GetSemanticModel(tree);
                // With what a partial class Program beside the statements holds: the two are one type.
                var parts = tree.GetRoot().DescendantNodes().Where(n => n is GlobalStatementSyntax || (n is TypeDeclarationSyntax type && HasStatements(project, model.GetDeclaredSymbol(type) as INamedTypeSymbol)));
                foreach (var simple in parts.SelectMany(s => s.DescendantNodes()).OfType<SimpleNameSyntax>())
                {
                    if (NamedBy(simple, model) is not { } type || !solutionAssemblies.Contains(type.ContainingAssembly?.Name ?? "")
                        || IsMarker(simple, model, project) || RegistrationOf(simple, model) is not null)
                    {
                        continue;
                    }

                    var target = CodeFacts.Id(type.OriginalDefinition);
                    if (HostRegistration(simple, model) is not var (call, method, on))
                    {
                        uses.Add(new ProgramUse(project.Name, target, null));
                        continue;
                    }

                    uses.Add(new ProgramUse(project.Name, target, new RegistrationCall(project.Name, file.Display.Replace('\\', '/'), method.Line(), Written(call, method), target, method.Identifier.ValueText, on)));
                }
            }
        }

        return [.. uses.Distinct().OrderBy(u => u.Project, StringComparer.Ordinal).ThenBy(u => u.Registration?.File, StringComparer.Ordinal).ThenBy(u => u.Registration?.Line)];
    }

    private static bool HasStatements(SourceProject project, INamedTypeSymbol? type) =>
        type is not null && project.Compilation.GetEntryPoint(default) is { ContainingType: var main } entry && SymbolEqualityComparer.Default.Equals(main, type)
        && entry.DeclaringSyntaxReferences.Any(r => r.GetSyntax() is CompilationUnitSyntax);

    /// <summary>Whether the declaration is the class of a program's top-level statements: what it names is in <see cref="ProgramUses"/>.</summary>
    public bool IsStatements(string project, string name) => byName.TryGetValue($"{project}|{name}", out var found) && IsProgram(found.Project) && HasStatements(found.Project, found.Symbol);

    /// <summary>The calls that only say where the registrations are made: the ones within them are what moves.</summary>
    private static readonly string[] Places = ["ConfigureServices", "ConfigureAppConfiguration", "ConfigureHostConfiguration", "ConfigureWebHost", "ConfigureWebHostDefaults", "ConfigureContainer", "ConfigureLogging"];

    /// <summary>The nearest call on the host's services or application a name is a type argument or an argument of, and what it is on.</summary>
    private static (InvocationExpressionSyntax Call, SimpleNameSyntax Method, HostingRole On)? HostRegistration(SimpleNameSyntax simple, SemanticModel model)
    {
        foreach (var call in simple.Ancestors().OfType<InvocationExpressionSyntax>())
        {
            if (call.Expression is MemberAccessExpressionSyntax { Name: var name, Expression: var receiver } && name != simple
                && (call.ArgumentList.Span.Contains(simple.Span) || name.Span.Contains(simple.Span))
                && RegistrationPrefixes.Any(prefix => name.Identifier.ValueText.StartsWith(prefix, StringComparison.Ordinal))
                && !Places.Contains(name.Identifier.ValueText, StringComparer.Ordinal) && CodeFacts.HostingRoleOf(model.GetTypeInfo(receiver).Type) is { } on)
            {
                return (call, name, on);
            }
        }

        return null;
    }

    /// <summary>
    /// A call as a step names it: its own method and arguments, on what the chain it is part of begins with. The first line of the
    /// expression was the first call of the chain, whichever of its calls the step was about (found on ClassifiedAds, where every
    /// module's step moved AddAuditLogModule).
    /// </summary>
    private static string Written(InvocationExpressionSyntax invocation, SimpleNameSyntax name)
    {
        var start = invocation.Expression;
        while (start is MemberAccessExpressionSyntax or InvocationExpressionSyntax)
        {
            start = start is MemberAccessExpressionSyntax member ? member.Expression : ((InvocationExpressionSyntax)start).Expression;
        }

        var chained = invocation.Expression is MemberAccessExpressionSyntax { Expression: var on } && (on is InvocationExpressionSyntax || invocation.Expression.ToString().Contains('\n', StringComparison.Ordinal));
        var lines = (chained ? $"{start}.{name}{invocation.ArgumentList}" : invocation.ToString()).Split('\n');
        return lines[0].Trim() + (lines.Length > 1 ? " …" : "");
    }

    /// <summary>A class through which the solution's own loader registers what a module holds, and the members the loader calls.</summary>
    internal sealed record OwnModule(string Project, string File, int[] Lines, string Name, string Interface, List<string> Members);

    /// <summary>
    /// The classes that are modules by the solution's own interface (IModule of Confab and Inflow, ISubdomainModule of SaaStack): it is
    /// declared in the solution, takes the host's services or application, and classes of two projects or more implement it. A loader
    /// finds them by reflection, so that no call in the host names them.
    /// </summary>
    public List<OwnModule> OwnModules()
    {
        static bool Takes(ISymbol member) => member switch
        {
            IMethodSymbol { MethodKind: MethodKind.Ordinary } method => method.Parameters.Any(p => CodeFacts.HostingRoleOf(p.Type) is not null),
            // Action<ConfigurationManager, IServiceCollection> RegisterServices { get; }
            IPropertySymbol { Type: INamedTypeSymbol type } => type.TypeArguments.Any(a => CodeFacts.HostingRoleOf(a) is not null),
            _ => false,
        };

        var found = new List<(INamedTypeSymbol Interface, OwnModule Module)>();
        foreach (var (symbol, project) in byName.Values.Where(t => t.Symbol is { TypeKind: TypeKind.Class, IsAbstract: false }))
        {
            foreach (var contract in symbol.AllInterfaces.Where(i => solutionAssemblies.Contains(i.ContainingAssembly?.Name ?? "")))
            {
                var members = contract.GetMembers().Where(Takes).Select(m => m.Name).Distinct(StringComparer.Ordinal).ToList();
                var name = symbol.ToDisplayString(CodeGraphBuilder.TypeName);
                if (members.Count > 0 && symbol.DeclaringSyntaxReferences.FirstOrDefault()?.SyntaxTree is { } tree && project.Files.TryGetValue(tree, out var file) && !file.Generated)
                {
                    found.Add((contract, new OwnModule(project.Name, file.Display.Replace('\\', '/'), Lines(project.Name, name) ?? [], name, contract.Name, members)));
                }
            }
        }

        // The same interface is another symbol in each compilation that references its project: its name says which it is.
        return [.. found.GroupBy(f => CodeFacts.Id(f.Interface.OriginalDefinition), StringComparer.Ordinal).Where(g => g.Select(f => f.Module.Project).Distinct(StringComparer.Ordinal).Count() > 1)
            .SelectMany(g => g.Select(f => f.Module)).OrderBy(m => m.Name, StringComparer.Ordinal)];
    }

    /// <summary>The checks in a type that read whether a module is enabled: a call to a method named …Enabled…, or a key with :Enabled.</summary>
    public List<string> FlagChecks(string project, string name)
    {
        if (!byName.TryGetValue($"{project}|{name}", out var found))
        {
            return [];
        }

        var checks = new List<string>();
        foreach (var reference in found.Symbol.DeclaringSyntaxReferences)
        {
            var model = found.Project.Compilation.GetSemanticModel(reference.SyntaxTree);
            foreach (var node in reference.GetSyntax().DescendantNodes())
            {
                var text = node switch
                {
                    InvocationExpressionSyntax invocation when model.GetSymbolInfo(invocation).Symbol is IMethodSymbol { Name: var method } called
                        && method.Contains("Enabled", StringComparison.Ordinal) && !Diagnostics(called) => invocation.ToString(),
                    LiteralExpressionSyntax literal when literal.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.StringLiteralExpression) && literal.Token.ValueText.Contains(":Enabled", StringComparison.OrdinalIgnoreCase) => literal.ToString(),
                    _ => null,
                };
                if (text is not null)
                {
                    checks.Add($"{name}:{node.GetLocation().GetLineSpan().StartLinePosition.Line + 1} {text.Split('\n')[0].Trim()}");
                }
            }
        }

        return checks;
    }

    /// <summary>A logger's or a trace source's IsEnabled: whether to write a message, never whether a module is on.</summary>
    private static bool Diagnostics(IMethodSymbol method) =>
        method.ContainingNamespace?.ToDisplayString() is { } space
        && (space.StartsWith("Microsoft.Extensions.Logging", StringComparison.Ordinal) || space.StartsWith("System.Diagnostics", StringComparison.Ordinal) || space.StartsWith("Serilog", StringComparison.Ordinal));


    /// <summary>Whether a type is declared public: MOD0001 closes it in a module.</summary>
    public bool IsPublic(string project, string name) =>
        byName.TryGetValue($"{project}|{name}", out var found) && found.Symbol.DeclaredAccessibility == Accessibility.Public;

    /// <summary>The graph ids of the solution's types its public face names: base types, and the types of its public members.</summary>
    public HashSet<string> Signature(string project, string name)
    {
        var named = new HashSet<string>(StringComparer.Ordinal);
        if (!byName.TryGetValue($"{project}|{name}", out var found))
        {
            return named;
        }

        void Add(ITypeSymbol? type)
        {
            switch (type)
            {
                case IArrayTypeSymbol array:
                    Add(array.ElementType);
                    break;
                case INamedTypeSymbol named1:
                    foreach (var argument in named1.TypeArguments)
                    {
                        Add(argument);
                    }

                    var outer = Outermost(named1.OriginalDefinition);

                    if (solutionAssemblies.Contains(outer.ContainingAssembly?.Name ?? "") && !SymbolEqualityComparer.Default.Equals(outer, found.Symbol))
                    {
                        named.Add(CodeFacts.Id(outer));
                    }

                    break;
            }
        }

        Add(found.Symbol.BaseType);
        foreach (var face in found.Symbol.Interfaces)
        {
            Add(face);
        }

        foreach (var member in found.Symbol.GetMembers().Where(m => m.DeclaredAccessibility == Accessibility.Public))
        {
            switch (member)
            {
                case IMethodSymbol method:
                    Add(method.ReturnType);
                    foreach (var parameter in method.Parameters)
                    {
                        Add(parameter.Type);
                    }

                    break;
                case IPropertySymbol property:
                    Add(property.Type);
                    break;
                case IFieldSymbol field:
                    Add(field.Type);
                    break;
            }
        }

        return named;
    }

    /// <summary>What a type no entry reaches is, when it travels with the types it names: migrations, validators, registrations.</summary>
    public string CompanionKind(string project, string name) =>
        byName.TryGetValue($"{project}|{name}", out var found) ? found.Symbol switch
        {
            var s when Derives(s, "Migration") || Derives(s, "ModelSnapshot") => "migration",
            var s when Derives(s, "AbstractValidator") => "validator",
            { IsStatic: true } s when s.GetMembers().OfType<IMethodSymbol>().Any(m => m.IsExtensionMethod) => "registration",
            var s => KindOf(s) ?? KindsOf(s).FirstOrDefault() ?? "type",
        } : "type";

    /// <summary>What assembly scans register the type and the types nested in it as: VSA's BookAppointment holds a Handler and a Validator.</summary>
    public IReadOnlySet<string> Kinds(string project, string name) =>
        byName.TryGetValue($"{project}|{name}", out var found) ? KindsOf(found.Symbol) : Empty;

    /// <summary>The extension methods a type declares, by namespace and name.</summary>
    public IEnumerable<(string Namespace, string Name)> Extensions(CodeNode node) =>
        Find(node)?.Symbol is { IsStatic: true } symbol
            ? symbol.GetMembers().OfType<IMethodSymbol>().Where(m => m.IsExtensionMethod).Select(m => (symbol.ContainingNamespace.ToDisplayString(), m.Name)).Distinct()
            : [];

    /// <summary>
    /// handlers | validators | mappings | entity-configurations | controllers: what assembly scans register the type and the types nested
    /// in it as. A use case of one static class with its Handler and Validator nested in it is registered by both scans.
    /// </summary>
    public IReadOnlySet<string> Kinds(CodeNode node) => Find(node)?.Symbol is { } symbol ? KindsOf(symbol) : Empty;

    private static readonly IReadOnlySet<string> Empty = new HashSet<string>(StringComparer.Ordinal);

    private static SortedSet<string> KindsOf(INamedTypeSymbol symbol) =>
        new(Nested(symbol).Select(KindOf).OfType<string>(), StringComparer.Ordinal);

    private static IEnumerable<INamedTypeSymbol> Nested(INamedTypeSymbol symbol) => [symbol, .. symbol.GetTypeMembers().SelectMany(Nested)];

    private static string? KindOf(INamedTypeSymbol symbol)
    {
        var interfaces = symbol.AllInterfaces.Select(i => i.Name).ToHashSet(StringComparer.Ordinal);
        return interfaces.Overlaps(HandlerInterfaces) ? "handlers"
            : interfaces.Contains("IEntityTypeConfiguration") ? "entity-configurations"
            : interfaces.Overlaps(MappingInterfaces) || Derives(symbol, "Profile") ? "mappings"
            : Derives(symbol, "AbstractValidator") ? "validators"
            : CodeFacts.IsController(symbol) ? "controllers"
            : null;
    }

    private static bool Derives(INamedTypeSymbol type, string name)
    {
        for (var current = type.BaseType; current is not null; current = current.BaseType)
        {
            if (current.Name == name)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The packages the project references directly whose assemblies — their own or their dependencies' — the declaration names, each
    /// with the version restored and the first symbol it names; code no entry reaches has them too (FluentValidation for the validators).
    /// A package only the framework brings (System.Collections on net6.0) is no reference to add: found on MyWarehouse, where the steps
    /// listed System.Runtime and System.Linq as packages.
    /// </summary>
    public IEnumerable<(string Package, string? Version, string Why)> Packages(string project, string name, bool web)
    {
        if (!byName.TryGetValue($"{project}|{name}", out var found) || packagesOf.GetValueOrDefault(found.Project.Name) is not { Owners.Count: > 0 } packages)
        {
            yield break;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var reference in found.Symbol.DeclaringSyntaxReferences)
        {
            var model = found.Project.Compilation.GetSemanticModel(reference.SyntaxTree);
            foreach (var simple in reference.GetSyntax().DescendantNodes().OfType<SimpleNameSyntax>())
            {
                var symbol = model.GetSymbolInfo(simple).Symbol;
                var assembly = (symbol is IMethodSymbol { ReducedFrom: { } reduced } ? reduced : symbol)?.ContainingAssembly?.Name;
                if (assembly is not null && packages.DirectReference(assembly, web) is { } package && seen.Add(package))
                {
                    yield return (package, packages.Versions.GetValueOrDefault(package), $"{symbol!.Name} ({assembly})");
                }
            }
        }
    }
}

/// <summary>What obj/project.assets.json says of a project's packages: who puts each assembly on the compile path, what each depends on, which are direct.</summary>
internal sealed class PackageAssets
{
    /// <summary>Assembly name → the package that puts it on the compile path.</summary>
    public Dictionary<string, string> Owners { get; } = new(StringComparer.Ordinal);

    /// <summary>Package → the packages it depends on.</summary>
    public Dictionary<string, List<string>> Dependencies { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The packages the project references itself.</summary>
    public SortedSet<string> Direct { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Package → the version restored.</summary>
    public Dictionary<string, string> Versions { get; } = new(StringComparer.OrdinalIgnoreCase);

    public static PackageAssets Parse(string json)
    {
        var assets = new PackageAssets();
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.TryGetProperty("targets", out var targets))
            {
                foreach (var library in targets.EnumerateObject().SelectMany(t => t.Value.EnumerateObject()))
                {
                    if (!library.Value.TryGetProperty("type", out var type) || type.GetString() != "package")
                    {
                        continue;
                    }

                    var parts = library.Name.Split('/');
                    assets.Versions.TryAdd(parts[0], parts.ElementAtOrDefault(1) ?? "");
                    if (library.Value.TryGetProperty("dependencies", out var dependencies))
                    {
                        var list = assets.Dependencies.TryGetValue(parts[0], out var known) ? known : assets.Dependencies[parts[0]] = [];
                        list.AddRange(dependencies.EnumerateObject().Select(d => d.Name).Where(d => !list.Contains(d, StringComparer.OrdinalIgnoreCase)));
                    }

                    if (library.Value.TryGetProperty("compile", out var compile))
                    {
                        foreach (var file in compile.EnumerateObject().Select(f => f.Name).Where(f => f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)))
                        {
                            assets.Owners.TryAdd(System.IO.Path.GetFileNameWithoutExtension(file), parts[0]);
                        }
                    }
                }
            }

            if (root.TryGetProperty("project", out var project) && project.TryGetProperty("frameworks", out var frameworks))
            {
                foreach (var framework in frameworks.EnumerateObject())
                {
                    if (framework.Value.TryGetProperty("dependencies", out var direct))
                    {
                        foreach (var dependency in direct.EnumerateObject())
                        {
                            assets.Direct.Add(dependency.Name);
                        }
                    }
                }
            }
        }
        catch (JsonException)
        {
            // An unreadable assets file names no package: the step then says none, and the build after it does.
        }

        return assets;
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, HashSet<string>> Frameworks = new(StringComparer.Ordinal);

    /// <summary>
    /// The assemblies of an installed shared framework, by name: what a project has without a package — any project NETCore.App's, a
    /// project on the Web SDK (a module) AspNetCore.App's too. Read beside the runtime the tool runs on.
    /// </summary>
    internal static HashSet<string> FrameworkAssemblies(string framework) => Frameworks.GetOrAdd(framework, name =>
    {
        var runtime = System.IO.Path.GetDirectoryName(typeof(object).Assembly.Location);
        var shared = runtime is null ? null : System.IO.Path.GetDirectoryName(System.IO.Path.GetDirectoryName(runtime));
        var folder = shared is null ? null : System.IO.Path.Combine(shared, name);
        // The version of the runtime the tool runs on, else the newest by version: by text, 9.0.5 came after 10.0.1.
        var versions = folder is not null && System.IO.Directory.Exists(folder) ? System.IO.Directory.GetDirectories(folder) : [];
        var version = versions.FirstOrDefault(v => System.IO.Path.GetFileName(v) == Environment.Version.ToString())
            ?? versions.OrderBy(v => System.Version.TryParse(System.IO.Path.GetFileName(v).Split('-')[0], out var parsed) ? parsed : new System.Version()).LastOrDefault();
        return version is null ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : System.IO.Directory.GetFiles(version, "*.dll").Select(System.IO.Path.GetFileNameWithoutExtension).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
    });

    /// <summary>The package the project references itself that brings the assembly: its owner, or the first direct reference whose dependencies reach it.</summary>
    public string? DirectReference(string assembly, bool web = false)
    {
        if (!Owners.TryGetValue(assembly, out var owner))
        {
            return null;
        }

        if (Direct.Contains(owner))
        {
            return owner;
        }

        // What the framework or ASP.NET Core's shared framework has, a package brings only on its way: no reference to add (found on
        // MyWarehouse, where Task and IConfiguration were put down to a code generator and a Key Vault package).
        if (FrameworkAssemblies("Microsoft.NETCore.App").Contains(assembly) || (web && FrameworkAssemblies("Microsoft.AspNetCore.App").Contains(assembly)))
        {
            return null;
        }

        foreach (var direct in Direct)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { direct };
            var queue = new Queue<string>([direct]);
            while (queue.TryDequeue(out var current))
            {
                foreach (var next in Dependencies.GetValueOrDefault(current) ?? [])
                {
                    if (next.Equals(owner, StringComparison.OrdinalIgnoreCase))
                    {
                        return direct;
                    }

                    if (seen.Add(next))
                    {
                        queue.Enqueue(next);
                    }
                }
            }
        }

        return null;
    }
}
