using System.Text.Json;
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
    private readonly Dictionary<string, HashSet<string>> namedCache = new(StringComparer.Ordinal);

    private Declarations(Analysis analysis)
    {
        solutionAssemblies = analysis.Sources.Select(s => s.AssemblyName).ToHashSet(StringComparer.Ordinal);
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

    public static Declarations Of(Analysis analysis) => new(analysis);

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
        var key = $"{project}|{name}|{registrations}";
        if (namedCache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var named = namedCache[key] = new HashSet<string>(StringComparer.Ordinal);
        if (!byName.TryGetValue($"{project}|{name}", out var found))
        {
            return named;
        }

        foreach (var reference in found.Symbol.DeclaringSyntaxReferences)
        {
            var model = found.Project.Compilation.GetSemanticModel(reference.SyntaxTree);
            foreach (var simple in reference.GetSyntax().DescendantNodes().OfType<SimpleNameSyntax>())
            {
                if (!registrations && RegistrationOf(simple, model) is not null)
                {
                    continue;
                }

                var type = model.GetSymbolInfo(simple).Symbol switch
                {
                    INamedTypeSymbol t => t,
                    IMethodSymbol m => (m.ReducedFrom ?? m).ContainingType,
                    IPropertySymbol p => p.ContainingType,
                    IFieldSymbol f => f.ContainingType,
                    _ => null,
                };
                type = type is null ? null : Outermost(type);
                if (type is not null && solutionAssemblies.Contains(type.ContainingAssembly?.Name ?? "") && !SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, found.Symbol))
                {
                    named.Add(CodeFacts.Id(type.OriginalDefinition));
                }
            }
        }

        return named;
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
            && Hosting((method.ReducedFrom ?? method).Parameters.FirstOrDefault()?.Type) is not null ? invocation : null;
    }

    /// <summary>
    /// What a registration's first parameter is, by its type: "services" (a service collection), "configuration" (a configuration or
    /// its builder), "app" (the application, its builder or endpoints), "builder" (another builder) — or null, and the call is not
    /// a registration: Pass.Register(customer, …) on fitnet is a factory.
    /// </summary>
    internal static string? Hosting(ITypeSymbol? type) => type?.Name switch
    {
        null => null,
        "IServiceCollection" => "services",
        var name when name.Contains("Configuration", StringComparison.Ordinal) => "configuration",
        "WebApplication" or "IApplicationBuilder" or "IEndpointRouteBuilder" or "IHost" => "app",
        var name when name.EndsWith("Builder", StringComparison.Ordinal) => "builder",
        _ => null,
    };

    /// <summary>
    /// A call outside a type to a static or extension method of it that registers or maps what it holds. Besides where and what: the type
    /// of the method's first parameter, the type the call is made in, the pipeline calls its method makes (UseAuthentication…), and the
    /// arguments that name what is internal to the caller's project, with their value where the source gives it.
    /// </summary>
    internal sealed record RegistrationCall(string Project, string File, int Line, string Call, string Target, string Method, string Receiver)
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
                    var receiver = Hosting(declared.Parameters.FirstOrDefault()?.Type) ?? "";
                    calls.Add(new RegistrationCall(project.Name, file.Display.Replace('\\', '/'), invocation.GetLocation().GetLineSpan().StartLinePosition.Line + 1,
                        invocation.ToString().Split('\n')[0].Trim(), CodeFacts.Id(target), method.Name, receiver)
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
    private static HashSet<string> FrameworkAssemblies(string framework) => Frameworks.GetOrAdd(framework, name =>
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
