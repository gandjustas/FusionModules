using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using FusionModules.Analyzers;

namespace FusionModules.CodeFixes;

/// <summary>
/// The conversion behind MOD0015's fix and the refactoring: a program's own registrations and
/// endpoint mappings move into a module class of the same project.
/// </summary>
/// <remarks>
/// <para>
/// What moves is <see cref="ProgramConversion"/>'s answer, asked with the solution in view: the
/// project's own code is its source and the project references that no other program of the
/// solution references, directly or not. A program that references this one — its tests, an Aspire
/// AppHost — is not counted against it, nor is a test project. With no other program in view, as
/// when <c>dotnet format</c> is given the one project, a reference cannot be told from a shared
/// library, and only the project's source counts.
/// </para>
/// <para>
/// The module is <c>Module.cs</c> beside the project file, <c>internal sealed class Module : ModuleBase</c>
/// in the project's root namespace — the name every sample's module has; another name only when a type
/// called <c>Module</c> is there already. A project that has a module class gets the statements added
/// to it instead.
/// </para>
/// </remarks>
internal static class ProgramToModule
{
    private const string ModuleClassName = "Module";

    /// <summary>
    /// What the inventory says each program statement added, for the conversion under way: set by
    /// dotnet modules convert around one service, never by the IDE. See the <c>facts</c> of
    /// <see cref="ProgramConversion.Analyze"/>.
    /// </summary>
    internal static readonly System.Threading.AsyncLocal<System.Func<SyntaxNode, bool?>?> Facts = new();

    /// <summary>The statements the conversion under way leaves in the program whatever they are: set as <see cref="Facts"/> is.</summary>
    internal static readonly System.Threading.AsyncLocal<System.Func<SyntaxNode, bool>?> Stays = new();

    /// <summary>
    /// Whether the conversion under way sees the whole solution and may edit a method of a shared
    /// project when every caller can take the edit: set by dotnet modules convert, never by the IDE,
    /// where decision 3 keeps MOD0015 to the service's own projects.
    /// </summary>
    internal static readonly System.Threading.AsyncLocal<bool> SolutionWide = new();

    /// <summary>What would move out of the document, with the solution in view; null when nothing would.</summary>
    public static async Task<ConversionPlan?> PlanAsync(Document document, CancellationToken cancellationToken)
    {
        if (await PrepareAsync(document, cancellationToken).ConfigureAwait(false) is not (var root, var model, var types))
        {
            return null;
        }

        if (!SolutionWide.Value)
        {
            return Conservative(document, root, model, types, cancellationToken);
        }

        var (isOwn, ownProjects, isEditable) = await OwnCodeAsync(document.Project, model.Compilation, cancellationToken).ConfigureAwait(false);
        var compilations = new Dictionary<string, Compilation>(System.StringComparer.OrdinalIgnoreCase);

        // The other projects of the solution are read, never edited: what a shared method that stays
        // registers decides whether a registration after it may move (R1.09). Compiled when asked.
        var others = document.Project.Solution.Projects
            .Where(project => project.Id != document.Project.Id && !ownProjects.Contains(project.Id))
            .GroupBy(project => project.AssemblyName, System.StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), System.StringComparer.OrdinalIgnoreCase);
        foreach (var id in ownProjects)
        {
            if (document.Project.Solution.GetProject(id) is { } project &&
                await project.GetCompilationAsync(cancellationToken).ConfigureAwait(false) is { } compilation)
            {
                compilations[project.AssemblyName] = compilation;
            }
        }

        // The solution's own source, shared or not, as against packages.
        var solutionAssemblies = new HashSet<string>(document.Project.Solution.Projects.Select(project => project.AssemblyName), System.StringComparer.OrdinalIgnoreCase);
        return ProgramConversion.Analyze(
            model,
            root,
            types,
            isOwn,
            cancellationToken,
            method => Sources(method, compilations, others, cancellationToken),
            assembly => solutionAssemblies.Contains(assembly.Identity.Name),
            isEditable,
            Facts.Value,
            method => Callers(document.Project.Solution, method, cancellationToken),
            solutionWide: true,
            stays: Stays.Value);
    }

    /// <summary>
    /// MOD0015's own fix — the IDE's, dotnet format's: what the analyzer counts, written out. It
    /// knows what the analyzer knows: the program's project, then its project references taken at
    /// their word, no other project's source; whole statements of the program move, no method of
    /// the solution's is split, and one of the project's is retyped only where it is called once.
    /// </summary>
    private static ConversionPlan? Conservative(Document document, CompilationUnitSyntax root, SemanticModel model, ProgramConversion.Types types, CancellationToken cancellationToken)
    {
        var own = model.Compilation.Assembly;
        System.Func<IMethodSymbol, IEnumerable<(SyntaxNode Declaration, Compilation Compilation)>> noOtherSources = _ => [];
        var plan = ProgramConversion.Analyze(model, root, types, assembly => SymbolEqualityComparer.Default.Equals(assembly, own), cancellationToken, noOtherSources);
        if (plan is not null)
        {
            return plan;
        }

        var projects = ProgramConversionAnalyzer.ProjectReferences(model.Compilation, document.Project.AnalyzerOptions.AnalyzerConfigOptionsProvider.GlobalOptions);
        return projects.Count == 0
            ? null
            : ProgramConversion.Analyze(
                model,
                root,
                types,
                assembly => SymbolEqualityComparer.Default.Equals(assembly, own) || projects.Contains(TopologyConventions.WithoutWhitespace(assembly.Identity.Name)),
                cancellationToken,
                noOtherSources);
    }

    /// <summary>
    /// Every reference to a method in the solution, with its semantic model; null when one cannot
    /// be read. Synchronous, as the analysis is: only dotnet modules convert asks, off any UI thread.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "VSTHRD002", Justification = "A callback of the synchronous analysis MOD0015 shares with its analyzer; only dotnet modules convert asks, off any UI thread.")]
    private static System.Collections.Generic.IReadOnlyList<(SyntaxNode Node, SemanticModel Model)>? Callers(Solution solution, IMethodSymbol method, CancellationToken cancellationToken)
    {
        var definition = Microsoft.CodeAnalysis.FindSymbols.SymbolFinder.FindSourceDefinitionAsync(method, solution, cancellationToken).GetAwaiter().GetResult() ?? method;
        var found = new System.Collections.Generic.List<(SyntaxNode, SemanticModel)>();
        foreach (var reference in Microsoft.CodeAnalysis.FindSymbols.SymbolFinder.FindReferencesAsync(definition, solution, cancellationToken).GetAwaiter().GetResult())
        {
            foreach (var location in reference.Locations)
            {
                if (location.Document.GetSyntaxRootAsync(cancellationToken).GetAwaiter().GetResult() is not { } root ||
                    location.Document.GetSemanticModelAsync(cancellationToken).GetAwaiter().GetResult() is not { } model)
                {
                    return null;
                }

                found.Add((root.FindNode(location.Location.SourceSpan, getInnermostNodeForTie: true), model));
            }
        }

        return found;
    }

    /// <summary>
    /// Whether anything may move as a build sees the project, every project reference its own: the
    /// analyzer's question, cheap enough to ask at each caret — no other project is compiled. The
    /// conversion asks again with the solution in view, and may find less.
    /// </summary>
    public static async Task<bool> MayConvertAsync(Document document, CancellationToken cancellationToken) =>
        await PrepareAsync(document, cancellationToken).ConfigureAwait(false) is (var root, var model, var types) &&
        ProgramConversionAnalyzer.Analyze(
            model,
            root,
            types,
            ProgramConversionAnalyzer.ProjectReferences(model.Compilation, document.Project.AnalyzerOptions.AnalyzerConfigOptionsProvider.GlobalOptions),
            cancellationToken) is not null;

    /// <summary>The document, when it has a program's shape and the project references FusionModules rather than builds it.</summary>
    private static async Task<(CompilationUnitSyntax Root, SemanticModel Model, ProgramConversion.Types Types)?> PrepareAsync(
        Document document, CancellationToken cancellationToken)
    {
        if (await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false) is not CompilationUnitSyntax root ||
            !ProgramConversion.MightApply(root) ||
            await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false) is not { } model ||
            ModuleFacts.GetModuleBaseType(model.Compilation) is not { } moduleBase ||
            SymbolEqualityComparer.Default.Equals(moduleBase.ContainingAssembly, model.Compilation.Assembly) ||
            ProgramConversion.Types.For(model.Compilation) is not { } types)
        {
            return null;
        }

        return (root, model, types);
    }

    /// <summary>
    /// An own method's declarations in its project's compilation, found by its documentation ID: in
    /// a workspace a referenced project's symbols may not lead to their source by themselves.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "VSTHRD002", Justification = "A callback of the synchronous analysis MOD0015 shares with its analyzer; only dotnet modules convert asks, off any UI thread.")]
    private static IEnumerable<(SyntaxNode Declaration, Compilation Compilation)> Sources(
        IMethodSymbol method, Dictionary<string, Compilation> compilations, Dictionary<string, Project> others, CancellationToken cancellationToken)
    {
        var name = method.ContainingAssembly.Identity.Name;
        if (!compilations.TryGetValue(name, out var compilation) &&
            others.TryGetValue(name, out var other) &&
            other.GetCompilationAsync(cancellationToken).GetAwaiter().GetResult() is { } compiled)
        {
            compilations[name] = compilation = compiled;
        }

        if (compilation is null ||
            DocumentationCommentId.CreateDeclarationId(method) is not { } id)
        {
            yield break;
        }

        foreach (var symbol in DocumentationCommentId.GetSymbolsForDeclarationId(id, compilation).OfType<IMethodSymbol>())
        {
            foreach (var reference in symbol.DeclaringSyntaxReferences)
            {
                if (compilation.SyntaxTrees.Contains(reference.SyntaxTree))
                {
                    yield return (reference.GetSyntax(cancellationToken), compilation);
                }
            }
        }
    }

    /// <summary>
    /// A project whose program has nothing of its own to move made a module all the same: a new
    /// <c>Module.cs</c>, its hosting startup attribute, the usings it needs and an empty module class —
    /// what join takes as a module (MultiShop's D1, progcoder's 14: no module, so not joined, and the
    /// class written by hand lacked the attribute). The solution unchanged when the project has a
    /// module class already. In the program's encoding and line breaks.
    /// </summary>
    public static async Task<Solution> EmptyModuleAsync(Project project, CancellationToken cancellationToken)
    {
        if (await ModuleEditing.FindAsync(project, cancellationToken).ConfigureAwait(false) is not null)
        {
            return project.Solution;
        }

        var program = project.Documents.FirstOrDefault(document => string.Equals(document.Name, "Program.cs", System.StringComparison.OrdinalIgnoreCase));
        var lineBreak = program is not null && await program.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false) is { } root
            ? ModuleEditing.LineBreakOf(root)
            : "\n";
        var encoding = program is null ? null : (await program.GetTextAsync(cancellationToken).ConfigureAwait(false)).Encoding;
        return await CreateModuleAsync(project.Solution, project.Id, string.Empty, string.Empty, null, "builder", "app", new HashSet<string>(System.StringComparer.Ordinal), lineBreak, encoding, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The conversion; the solution unchanged when nothing moves.</summary>
    public static async Task<Solution> ConvertAsync(Document document, CancellationToken cancellationToken)
    {
        var converted = await ConvertCoreAsync(document, cancellationToken).ConfigureAwait(false);
        return converted == document.Project.Solution
            ? converted
            : await TidyAsync(converted, document, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The program after the move, tidied: the usings only the moved code needed go, and runs of
    /// blank lines where statements left close up — unless the program had such runs already, as
    /// its author's choice.
    /// </summary>
    private static async Task<Solution> TidyAsync(Solution solution, Document original, CancellationToken cancellationToken)
    {
        if (solution.GetDocument(original.Id) is not { } changed ||
            await changed.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false) is not CompilationUnitSyntax root)
        {
            return solution;
        }

        var before = await ModuleEditing.UnusedUsingsAsync(original, cancellationToken).ConfigureAwait(false);
        var after = await ModuleEditing.UnusedUsingsAsync(changed, cancellationToken).ConfigureAwait(false);
        var unused = root.Usings
            .Where(directive => directive.GlobalKeyword.IsKind(SyntaxKind.None) && after.Contains(Key(directive)) && !before.Contains(Key(directive)))
            .ToList();
        if (unused.Count > 0)
        {
            root = root.RemoveNodes(unused, SyntaxRemoveOptions.KeepLeadingTrivia)!;
        }

        var originalText = (await original.GetTextAsync(cancellationToken).ConfigureAwait(false)).ToString();
        var text = root.ToFullString();
        if (!HasBlankLineRuns(originalText))
        {
            var lineBreak = ModuleEditing.LineBreakOf(root);
            text = CollapseBlankLines(text.Replace("\r\n", "\n")).Replace("\n", lineBreak);
        }

        var encoding = (await changed.GetTextAsync(cancellationToken).ConfigureAwait(false)).Encoding;
        return solution.WithDocumentText(original.Id, SourceText.From(text, encoding));

        static string Key(UsingDirectiveSyntax directive) => directive.WithoutTrivia().ToString();
    }

    private static async Task<Solution> ConvertCoreAsync(Document document, CancellationToken cancellationToken)
    {
        var solution = document.Project.Solution;
        if (await PlanAsync(document, cancellationToken).ConfigureAwait(false) is not { } plan ||
            await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false) is not CompilationUnitSyntax root ||
            await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false) is not { } model)
        {
            return solution;
        }

        var project = document.Project;
        var existing = await ModuleEditing.FindAsync(project, cancellationToken).ConfigureAwait(false);

        // A module class in this very document would be edited twice by one change.
        if (existing is not null && existing.Document.Id == document.Id)
        {
            return solution;
        }

        var lineBreak = ModuleEditing.LineBreakOf(root);
        var namespaces = Namespaces(plan, model, cancellationToken);

        // The names the module's code uses: an existing override's parameter, or the usual one, as
        // long as nothing in the moved code has that name already.
        MethodDeclarationSyntax? configureServices = null;
        MethodDeclarationSyntax? configure = null;
        SemanticModel? moduleModel = null;
        if (existing is not null)
        {
            moduleModel = await existing.Document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
            if (moduleModel is null)
            {
                return solution;
            }

            configureServices = ModuleEditing.FindOverride(existing.Declaration, moduleModel, "ConfigureServices", ModuleFacts.HostApplicationBuilderMetadataName, cancellationToken);
            configure = ModuleEditing.FindOverride(existing.Declaration, moduleModel, "Configure", ModuleFacts.ApplicationBuilderMetadataName, cancellationToken);
        }

        var builder = PickName(plan.Registrations, configureServices?.ParameterList.Parameters[0].Identifier.Text, "builder", "hostBuilder", "applicationBuilder");
        var endpoints = PickName(plan.Mappings, null, "endpoints", "routes", "endpointRoutes");
        var app = PickName(plan.Mappings, configure?.ParameterList.Parameters[0].Identifier.Text, "app", "application");
        if (builder is null || endpoints is null || app is null ||
            await project.GetCompilationAsync(cancellationToken).ConfigureAwait(false) is not { } projectCompilation)
        {
            return solution;
        }

        // The module's name is known before its code is written: the executing assembly is named by it.
        var className = existing?.Symbol.Name ?? ClassName(project, projectCompilation, RootNamespace(project));
        var hidden = HiddenNames(plan, model, projectCompilation, existing?.Symbol.ContainingNamespace.ToDisplayString() ?? RootNamespace(project), cancellationToken);
        var registrations = Text(plan.Registrations, builder, endpoints, className, hidden);
        var mappings = plan.Mappings.Count == 0
            ? string.Empty
            : $"{app}.UseEndpoints({endpoints} =>\n{{\n{ModuleEditing.Indent(Text(plan.Mappings, builder, endpoints, className, hidden), "    ", "\n")}\n}});";

        // The program's startup work: a hosted service of the module's, registered first.
        string? startupWork = null;
        if (plan.StartupWork.Count > 0)
        {
            var startupName = StartupWorkName(existing?.Symbol);
            startupWork = StartupWorkClass(plan, startupName, className, hidden);
            var registration = $"{builder}.Services.AddHostedService<{startupName}>();";
            registrations = registrations.Length == 0 ? registration : registration + "\n\n" + registrations;
            namespaces.UnionWith(["Microsoft.Extensions.DependencyInjection", "Microsoft.Extensions.Hosting", "System.Threading", "System.Threading.Tasks"]);
            if (plan.StartupUsesConfiguration)
            {
                namespaces.Add("Microsoft.Extensions.Configuration");
            }
        }

        // Out of the program first: the module's document may be new, and the program's nodes are
        // only valid in the root they came from.
        // UseModuleRouting is an extension of FusionModules: the program needs the namespace unless
        // a global using brings it already.
        var importsFusionModules = !plan.RoutingCall.StartsWith("UseModuleRouting", System.StringComparison.Ordinal) ||
            model.GetImportScopes(root.SpanStart, cancellationToken).SelectMany(scope => scope.Imports)
                .Any(import => import.NamespaceOrType is INamespaceSymbol { Name: "FusionModules", ContainingNamespace.IsGlobalNamespace: true });
        var program = (CompilationUnitSyntax)RemoveFromProgram(root, plan, lineBreak, importsFusionModules);
        program = ModuleEditing.EnsureUsings(program, model, root.Members.FirstOrDefault()?.SpanStart ?? root.FullSpan.End, plan.ProgramNamespaces);
        solution = solution.WithDocumentSyntaxRoot(document.Id, program);
        solution = await EditMethodsAsync(solution, document, plan, cancellationToken).ConfigureAwait(false);

        if (existing is not null)
        {
            if (registrations.Length > 0)
            {
                namespaces.Add("Microsoft.Extensions.Hosting");
            }

            if (mappings.Length > 0)
            {
                namespaces.Add("Microsoft.AspNetCore.Builder");
            }

            var declaration = existing.Declaration;
            var marked = Mark(declaration, configureServices, configure, out var servicesMark, out var configureMark);
            var moduleLineBreak = ModuleEditing.LineBreakOf(await existing.Document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false) ?? root);

            if (registrations.Length > 0)
            {
                marked = marked.GetAnnotatedNodes(servicesMark).OfType<MethodDeclarationSyntax>().SingleOrDefault() is { } method
                    ? ModuleEditing.AppendToOverride(marked, method, registrations, moduleLineBreak)
                    : ModuleEditing.AddOverride(marked, $"protected override void ConfigureServices(IHostApplicationBuilder {builder})", registrations, moduleLineBreak);
            }

            if (mappings.Length > 0)
            {
                marked = marked.GetAnnotatedNodes(configureMark).OfType<MethodDeclarationSyntax>().SingleOrDefault() is { } method
                    ? ModuleEditing.AppendToOverride(marked, method, mappings, moduleLineBreak)
                    : ModuleEditing.AddOverride(marked, $"protected override void Configure(IApplicationBuilder {app})", mappings, moduleLineBreak);
            }

            if (startupWork is not null)
            {
                var indent = ModuleEditing.MemberIndent(marked);
                var member = SyntaxFactory.ParseMemberDeclaration(ModuleEditing.Indent(startupWork, indent, moduleLineBreak) + moduleLineBreak);
                if (member is not null)
                {
                    marked = marked.AddMembers(member.WithLeadingTrivia(member.GetLeadingTrivia().Insert(0, SyntaxFactory.EndOfLine(moduleLineBreak))));
                }
            }

            var moduleRoot = (CompilationUnitSyntax)(await existing.Document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false))!;
            var updated = ModuleEditing.EnsureUsings(
                moduleRoot.ReplaceNode(declaration, marked),
                moduleModel!,
                declaration.SpanStart,
                namespaces.Where(ns => !Encloses(ns, existing.Symbol.ContainingNamespace)));
            return solution.WithDocumentSyntaxRoot(existing.Document.Id, updated);
        }

        var encoding = (await document.GetTextAsync(cancellationToken).ConfigureAwait(false)).Encoding;
        return await CreateModuleAsync(solution, project.Id, registrations, mappings, startupWork, builder, app, namespaces, lineBreak, encoding, cancellationToken).ConfigureAwait(false);
    }

    /// <summary><c>StartupWork</c>, or another name when the module has a member of that name.</summary>
    private static string StartupWorkName(INamedTypeSymbol? module)
    {
        var name = "StartupWork";
        for (var i = 2; module is not null && !module.GetMembers(name).IsEmpty; i++)
        {
            name = "StartupWork" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return name;
    }

    /// <summary>
    /// The module's startup work: an <c>IHostedLifecycleService</c> that runs the program's
    /// statements in <c>StartingAsync</c>, given the host — under the application's name — and
    /// what else of it the statements used, with <c>\n</c> line breaks.
    /// </summary>
    private static string StartupWorkClass(ConversionPlan plan, string name, string className, Dictionary<SyntaxNode, string> hidden)
    {
        var host = plan.StartupHostName ?? "app";
        var fields = new List<(string Type, string Name)> { ("IHost", host) };
        if (plan.StartupUsesEnvironment)
        {
            fields.Add(("IHostEnvironment", "environment"));
        }

        if (plan.StartupUsesConfiguration)
        {
            fields.Add(("IConfiguration", "configuration"));
        }

        var body = string.Concat(plan.StartupWork.Select(statement => StartupText(statement, host, className, hidden)));
        body = CollapseBlankLines(BuilderRewriting.Outdent(body).Replace("\r\n", "\n")).Trim('\n');
        var awaits = plan.StartupWork.Any(statement => statement.Node.DescendantNodes().OfType<AwaitExpressionSyntax>().Any());

        var lines = new List<string>
        {
            "/// <summary>What the program did between Build() and Run(): run as the host starts, before its other services.</summary>",
            $"private sealed class {name} : IHostedLifecycleService",
            "{",
        };
        lines.AddRange(fields.Select(field => $"    private readonly {field.Type} {field.Name};"));
        lines.Add(string.Empty);
        lines.Add($"    public {name}({string.Join(", ", fields.Select(field => field.Type + " " + field.Name))})");
        lines.Add("    {");
        lines.AddRange(fields.Select(field => $"        this.{field.Name} = {field.Name};"));
        lines.Add("    }");
        lines.Add(string.Empty);
        lines.Add($"    public {(awaits ? "async " : string.Empty)}Task StartingAsync(CancellationToken cancellationToken)");
        lines.Add("    {");
        lines.Add(ModuleEditing.Indent(body, "        ", "\n"));
        if (!awaits)
        {
            lines.Add(string.Empty);
            lines.Add("        return Task.CompletedTask;");
        }

        lines.Add("    }");
        lines.Add(string.Empty);
        foreach (var stage in new[] { "StartAsync", "StartedAsync", "StoppingAsync", "StopAsync", "StoppedAsync" })
        {
            lines.Add($"    public Task {stage}(CancellationToken cancellationToken) => Task.CompletedTask;");
        }

        lines.Add("}");
        return string.Join("\n", lines);
    }

    /// <summary>A statement of the startup work as the module writes it: the application's parts by their fields, and the start's token where a call takes one.</summary>
    private static string StartupText(MovedStatement statement, string host, string className, Dictionary<SyntaxNode, string> hidden)
    {
        var rewrites = statement.Rewrites.ToDictionary(pair => pair.Key, pair => pair.Value);
        var tokens = statement.TokenArguments.ToDictionary(pair => (SyntaxNode)pair.Key, pair => pair.Value);
        var rewritten = statement.Node.ReplaceNodes(
            rewrites.Keys.Concat(tokens.Keys).Concat(Within(hidden, statement.Node)).Distinct(),
            (original, current) =>
            {
                if (rewrites.TryGetValue(original, out var rewrite))
                {
                    return SyntaxFactory.ParseExpression(rewrite switch
                    {
                        ModuleRewrite.StartupEnvironment => "environment",
                        ModuleRewrite.StartupConfiguration => "configuration",
                        ModuleRewrite.StartupServices => host + ".Services",
                        ModuleRewrite.ModuleAssembly => $"typeof({className}).Assembly",
                        _ => host,
                    }).WithTriviaFrom(original);
                }

                if (hidden.TryGetValue(original, out var space))
                {
                    return Qualified(space, current);
                }

                return current is InvocationExpressionSyntax invocation && tokens.TryGetValue(original, out var parameter)
                    ? invocation.AddArgumentListArguments(SyntaxFactory.Argument(
                        SyntaxFactory.NameColon(parameter),
                        default,
                        SyntaxFactory.IdentifierName("cancellationToken")))
                    : current;
            });
        return rewritten.ToFullString();
    }

    /// <summary>
    /// What the plan changes in own methods: statements that left them, parameters retyped to
    /// <c>IHost</c>, with the usings that needs. The program's own methods are changed with the program.
    /// </summary>
    private static async Task<Solution> EditMethodsAsync(Solution solution, Document program, ConversionPlan plan, CancellationToken cancellationToken)
    {
        var original = program.Project.Solution;
        foreach (var edit in plan.Edits.Values)
        {
            if (original.GetDocumentId(edit.Tree) is not { } id ||
                id == program.Id ||
                original.GetDocument(id) is not { } before ||
                await before.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false) is not { } model ||
                await edit.Tree.GetRootAsync(cancellationToken).ConfigureAwait(false) is not CompilationUnitSyntax root)
            {
                continue;
            }

            var edited = (CompilationUnitSyntax)Apply(root, edit);
            edited = ModuleEditing.EnsureUsings(edited, model, root.Members.FirstOrDefault()?.SpanStart ?? 0, edit.Namespaces);
            solution = solution.WithDocumentSyntaxRoot(id, edited);
        }

        return solution;
    }

    /// <summary>An edit made on a root its nodes belong to: nodes written anew, then statements removed.</summary>
    private static SyntaxNode Apply(SyntaxNode root, MethodEdit edit)
    {
        var replaced = edit.Replaced.ToDictionary(pair => pair.Key, pair => pair.Value);
        var tracked = root.TrackNodes(edit.Removed.Concat(replaced.Keys));
        tracked = tracked.ReplaceNodes(
            replaced.Keys.Select(node => tracked.GetCurrentNode(node)).OfType<SyntaxNode>(),
            (original, _) =>
            {
                // A type or a name as written; anything else — a member read as a host reads it — an expression.
                var text = replaced.First(pair => tracked.GetCurrentNode(pair.Key) == original).Value;
                SyntaxNode written = original is TypeSyntax ? SyntaxFactory.ParseTypeName(text) : SyntaxFactory.ParseExpression(text);
                return written.WithTriviaFrom(original);
            });
        return tracked.RemoveNodes(edit.Removed.Select(node => tracked.GetCurrentNode(node)).OfType<SyntaxNode>(), SyntaxRemoveOptions.KeepNoTrivia)!;
    }

    /// <summary>
    /// The project's own code, as far as the solution shows it: the compilation's own assembly, and
    /// the projects it references, directly or not, that no other program references.
    /// </summary>
    /// <remarks>
    /// Only web programs count against it: a worker (<c>Host.CreateApplicationBuilder</c>) cannot
    /// become a module, and one that shares the service's Application project is the same service's
    /// other half — its code goes into the service's module when the time comes, not into a library.
    /// </remarks>
    internal static async Task<(System.Func<IAssemblySymbol, bool> IsOwn, List<ProjectId> Projects, System.Func<IAssemblySymbol, bool> IsEditable)> OwnCodeAsync(
        Project project, Compilation compilation, CancellationToken cancellationToken)
    {
        var solution = project.Solution;
        var graph = solution.GetProjectDependencyGraph();
        var dependents = new HashSet<ProjectId>(graph.GetProjectsThatTransitivelyDependOnThisProject(project.Id));
        // Any other program in view means the solution is: a reference no web program shares is the
        // service's own. None at all — dotnet format given the one project — and nothing can be told.
        // convert has the solution: its one program's libraries are that program's (VerticalSliceArchitecture's AddApplication()).
        var inView = SolutionWide.Value;
        var others = new List<Project>();
        var anyOthers = new List<Project>();
        foreach (var other in solution.Projects)
        {
            if (other.Id != project.Id && !dependents.Contains(other.Id) && IsProgram(other) && !IsTest(other))
            {
                inView = true;
                anyOthers.Add(other);
                if (await IsWebProgramAsync(other, cancellationToken).ConfigureAwait(false))
                {
                    others.Add(other);
                }
            }
        }

        var own = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
        var projects = new List<ProjectId>();
        if (inView)
        {
            var shared = new HashSet<ProjectId>(others.SelectMany(other => graph.GetProjectsThatThisProjectTransitivelyDependsOn(other.Id)));
            foreach (var id in graph.GetProjectsThatThisProjectTransitivelyDependsOn(project.Id))
            {
                if (!shared.Contains(id) && solution.GetProject(id) is { } referenced)
                {
                    own.Add(referenced.AssemblyName);
                    projects.Add(id);
                }
            }
        }

        // What the fix may edit — split a method, retype it — is what no other program calls: a
        // worker sharing the service's Application project would lose what its method gives up.
        var usedElsewhere = new HashSet<ProjectId>(anyOthers.SelectMany(other => graph.GetProjectsThatThisProjectTransitivelyDependsOn(other.Id)));
        var editable = new HashSet<string>(
            projects.Where(id => !usedElsewhere.Contains(id)).Select(id => solution.GetProject(id)!.AssemblyName),
            System.StringComparer.OrdinalIgnoreCase);

        var assembly = compilation.Assembly;
        return (
            candidate => SymbolEqualityComparer.Default.Equals(candidate, assembly) || own.Contains(candidate.Identity.Name),
            projects,
            candidate => SymbolEqualityComparer.Default.Equals(candidate, assembly) || editable.Contains(candidate.Identity.Name));
    }

    private static bool IsProgram(Project project) =>
        project.CompilationOptions?.OutputKind is OutputKind.ConsoleApplication or OutputKind.WindowsApplication;

    /// <summary>
    /// A program that hosts ASP.NET Core: its own code builds a web host. Having
    /// <c>WebApplication</c> in its references is not enough — a worker gets the shared framework
    /// through a gRPC or health-check package as readily as a web API does.
    /// </summary>
    private static async Task<bool> IsWebProgramAsync(Project project, CancellationToken cancellationToken)
    {
        if (await project.GetCompilationAsync(cancellationToken).ConfigureAwait(false) is not { } compilation ||
            compilation.GetTypeByMetadataName(ModuleFacts.WebApplicationMetadataName) is null)
        {
            return false;
        }

        var webApplicationBuilder = compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Builder.WebApplicationBuilder");
        foreach (var document in project.Documents)
        {
            if (await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false) is not { } root)
            {
                continue;
            }

            if (root.DescendantNodes().OfType<IdentifierNameSyntax>().Any(name =>
                    name.Identifier.Text is "WebApplication" or "WebHost" or "ConfigureWebHostDefaults" or "ConfigureWebHost" or "UseStartup"))
            {
                return true;
            }

            // A builder made by the solution's own factory — MinigmzHost.CreateBuilder(args) — is
            // a web host's all the same: what the program's builder local is, not what it is called.
            if (webApplicationBuilder is not null &&
                root is CompilationUnitSyntax unit &&
                ProgramConversion.MightApply(unit) &&
                await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false) is { } model &&
                unit.DescendantNodes().OfType<VariableDeclaratorSyntax>().Any(variable =>
                    variable.Initializer?.Value is InvocationExpressionSyntax made &&
                    SymbolEqualityComparer.Default.Equals(model.GetTypeInfo(made, cancellationToken).Type, webApplicationBuilder)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// A test project: classified as one by the package's targets, or referencing a test framework.
    /// Test projects are programs too, and reference whatever they test.
    /// </summary>
    private static bool IsTest(Project project) =>
        ModuleFacts.GetProjectKind(project.AnalyzerOptions.AnalyzerConfigOptionsProvider.GlobalOptions) == ProjectKind.Test ||
        project.MetadataReferences.OfType<PortableExecutableReference>().Any(reference =>
            System.IO.Path.GetFileName(reference.FilePath ?? string.Empty) is { Length: > 0 } name &&
            TestFrameworks.Any(prefix => name.StartsWith(prefix, System.StringComparison.OrdinalIgnoreCase)));

    private static readonly string[] TestFrameworks =
    [
        "xunit", "nunit", "MSTest", "TUnit", "Microsoft.VisualStudio.TestPlatform", "Microsoft.Testing.Platform",
    ];

    /// <summary>
    /// A name for the module's parameter that nothing in the moved code uses already, other than
    /// what the rewrite writes: the existing override's when there is one, or the first free one.
    /// </summary>
    private static string? PickName(List<MovedStatement> statements, string? existing, params string[] candidates)
    {
        var used = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (var statement in statements)
        {
            var replaced = statement.Rewrites.Select(rewrite => rewrite.Key.Span).ToList();
            foreach (var token in statement.Node.DescendantTokens())
            {
                if (token.IsKind(SyntaxKind.IdentifierToken) && !replaced.Any(span => span.Contains(token.Span)))
                {
                    used.Add(token.Text);
                }
            }
        }

        if (existing is not null)
        {
            return used.Contains(existing) ? null : existing;
        }

        return candidates.FirstOrDefault(candidate => !used.Contains(candidate));
    }

    /// <summary>The statements as module code, comments included, outdented, with <c>\n</c> line breaks.</summary>
    private static string Text(List<MovedStatement> statements, string builder, string endpoints, string className, Dictionary<SyntaxNode, string> hidden)
    {
        var parts = statements.Select(statement =>
        {
            var rewritten = statement.Node.ReplaceNodes(
                statement.Rewrites.Select(rewrite => rewrite.Key).Concat(Within(hidden, statement.Node)),
                (original, current) => hidden.TryGetValue(original, out var space)
                    ? Qualified(space, current)
                    : SyntaxFactory.ParseExpression(Replacement(statement.Rewrites.First(rewrite => rewrite.Key == original).Value, builder, endpoints, className))
                        .WithTriviaFrom(original));

            // A call cut out of a chain: builder.Services.Call(…), on one line, where the chain was.
            if (statement.IsLink && rewritten is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access } link)
            {
                var indentation = statement.Node.FirstAncestorOrSelf<StatementSyntax>() is { } enclosing ? ModuleEditing.IndentationOf(enclosing) : string.Empty;
                return indentation + link.WithExpression(access
                        .WithExpression(access.Expression.WithoutTrivia())
                        .WithOperatorToken(access.OperatorToken.WithoutTrivia()))
                    .WithoutTrivia()
                    .ToString() + ";\n";
            }

            // The expression body of a UseEndpoints lambda becomes a statement of its own: its first line at the
            // column it stood at, as its later lines are.
            // Each statement is outdented on its own: they come from different places — progcoder's MapHub from UseApi's
            // body, eight columns in, its MapGet from the program, at none — and the least of them all left MapHub
            // indented past MapGet in the module (round 7, 3.5).
            var text = statement.Node is ExpressionSyntax
                ? "\n" + new string(' ', statement.Node.GetLocation().GetLineSpan().StartLinePosition.Character) + rewritten.ToString() + ";\n"
                : rewritten.ToFullString();
            // A blank line before it, in its leading trivia, stays between it and the one before.
            var blankBefore = text.Replace("\r\n", "\n").TrimStart(' ', '\t').StartsWith("\n", System.StringComparison.Ordinal);
            return (blankBefore ? "\n" : string.Empty) + BuilderRewriting.Outdent(text) + "\n";
        });

        return CollapseBlankLines(string.Concat(parts).Replace("\r\n", "\n")).Trim('\n');
    }

    /// <summary>Runs of blank lines as one: statements brought together from different groups bring their spacing with them.</summary>
    internal static string CollapseBlankLines(string text) =>
        System.Text.RegularExpressions.Regex.Replace(text, @"\n([ \t]*\n){2,}", "\n\n");

    private static bool HasBlankLineRuns(string text) =>
        System.Text.RegularExpressions.Regex.IsMatch(text.Replace("\r\n", "\n"), @"\n([ \t]*\n){2,}");

    private static string Replacement(ModuleRewrite rewrite, string builder, string endpoints, string className) => rewrite switch
    {
        ModuleRewrite.ModuleAssembly => $"typeof({className}).Assembly",
        ModuleRewrite.Builder => builder,
        ModuleRewrite.BuilderServices => $"{builder}.Services",
        ModuleRewrite.BuilderConfiguration => $"{builder}.Configuration",
        ModuleRewrite.BuilderEnvironment => $"{builder}.Environment",
        ModuleRewrite.WebEnvironment => $"((Microsoft.AspNetCore.Hosting.IWebHostEnvironment){builder}.Environment)",
        _ => endpoints,
    };

    /// <summary>
    /// The program without what moved, and with <c>UseRouting</c> after the application is built
    /// when its endpoints moved and it had none: routing <c>WebApplication</c> adds by itself only
    /// while it has endpoints of its own, at the same place.
    /// </summary>
    private static SyntaxNode RemoveFromProgram(CompilationUnitSyntax root, ConversionPlan plan, string lineBreak, bool importsFusionModules)
    {
        var anchor = plan.RoutingAfter is { } after ? (after.Parent as GlobalStatementSyntax ?? (SyntaxNode)after) : null;
        var spacers = Spacers(plan.Removed);
        plan.Edits.TryGetValue(root.SyntaxTree, out var ownMethods);
        var tracked = root.TrackNodes(plan.Removed
            .Concat(spacers)
            .Concat(plan.Kept.Keys)
            .Concat(plan.Inserted.Keys)
            .Concat(ownMethods is null ? [] : ownMethods.Removed.Concat(ownMethods.Replaced.Select(pair => pair.Key)))
            .Concat(anchor is null ? [] : [anchor]));

        // What the program's own methods give up, and what they give back where they are called.
        if (ownMethods is not null)
        {
            var replaced = ownMethods.Replaced.ToDictionary(pair => tracked.GetCurrentNode(pair.Key)!, pair => pair.Value);
            tracked = tracked.ReplaceNodes(replaced.Keys, (original, _) => SyntaxFactory.ParseTypeName(replaced[original]).WithTriviaFrom(original));
            tracked = tracked.RemoveNodes(ownMethods.Removed.Select(node => tracked.GetCurrentNode(node)).OfType<SyntaxNode>(), SyntaxRemoveOptions.KeepNoTrivia)!;
        }

        foreach (var pair in plan.Inserted)
        {
            if (tracked.GetCurrentNode(pair.Key) is not { } at)
            {
                continue;
            }

            var indentation = ModuleEditing.IndentationOf(pair.Key);
            var text = string.Concat(pair.Value.SelectMany(part => part.TrimEnd('\n').Split('\n')).Select(line => (line.Length == 0 ? string.Empty : indentation + line) + lineBreak));
            var statements = SyntaxFactory.ParseCompilationUnit(text).Members.OfType<GlobalStatementSyntax>().ToList();
            tracked = tracked.InsertNodesBefore(at, at is GlobalStatementSyntax ? statements : statements.Select(global => (SyntaxNode)global.Statement));
        }

        // A chain cut in two keeps the calls that stayed, as they were written.
        tracked = tracked.ReplaceNodes(
            plan.Kept.Keys.Select(chain => tracked.GetCurrentNode(chain)).OfType<ExpressionSyntax>(),
            (original, _) => plan.Kept.First(pair => tracked.GetCurrentNode(pair.Key) == original).Value.WithTriviaFrom(original));

        if (anchor is not null && tracked.GetCurrentNode(anchor) is { } current)
        {
            var statement = SyntaxFactory.ParseStatement($"{ModuleEditing.IndentationOf(plan.RoutingAfter!)}{plan.ApplicationName}.{plan.RoutingCall};{lineBreak}");
            tracked = tracked.InsertNodesAfter(current, [anchor is GlobalStatementSyntax ? SyntaxFactory.GlobalStatement(statement) : statement]);
        }

        // A blank line that set off a group of statements stays, on the statement that now follows.
        tracked = tracked.ReplaceNodes(
            spacers.Select(node => tracked.GetCurrentNode(node)).OfType<SyntaxNode>(),
            (_, node) => node.WithLeadingTrivia(node.GetLeadingTrivia().Insert(0, SyntaxFactory.EndOfLine(lineBreak))));

        var result = tracked.RemoveNodes(plan.Removed.Select(node => tracked.GetCurrentNode(node)).OfType<SyntaxNode>(), SyntaxRemoveOptions.KeepNoTrivia)!;
        if (!importsFusionModules)
        {
            var directive = SyntaxFactory.ParseCompilationUnit("using FusionModules;" + lineBreak).Usings[0];
            var index = InsertionIndex(result.Usings);
            if (result.Usings.Count == 0)
            {
                // The file's first using: set off from the code by a blank line.
                result = result.WithUsings(result.Usings.Add(directive.WithTrailingTrivia(SyntaxFactory.EndOfLine(lineBreak), SyntaxFactory.EndOfLine(lineBreak))));
            }
            else if (index == 0)
            {
                // Before the first using, inside whatever opens the list: a #region, a file header.
                var first = result.Usings[0];
                result = result.WithUsings(result.Usings
                    .Replace(first, first.WithLeadingTrivia())
                    .Insert(0, directive.WithLeadingTrivia(first.GetLeadingTrivia())));
            }
            else
            {
                result = result.WithUsings(result.Usings.Insert(index, directive));
            }
        }

        return result;
    }

    /// <summary>Where <c>using FusionModules;</c> goes: after the System ones, in order among the rest.</summary>
    private static int InsertionIndex(SyntaxList<UsingDirectiveSyntax> usings)
    {
        var index = 0;
        while (index < usings.Count &&
               usings[index].Name?.ToString() is { } name &&
               (name == "System" || name.StartsWith("System.", System.StringComparison.Ordinal) || string.CompareOrdinal(name, "FusionModules") < 0))
        {
            index++;
        }

        return index;
    }

    /// <summary>
    /// The statements that follow a run of removed ones which began with a blank line, when they
    /// do not begin with one themselves: without it, two groups of the program would run together.
    /// </summary>
    private static List<SyntaxNode> Spacers(List<SyntaxNode> removedNodes)
    {
        var removed = new HashSet<SyntaxNode>(removedNodes);
        var spacers = new List<SyntaxNode>();
        foreach (var parent in removedNodes.Select(node => node.Parent).OfType<SyntaxNode>().Distinct())
        {
            var siblings = parent.ChildNodes().ToList();
            for (var i = 1; i < siblings.Count; i++)
            {
                if (!removed.Contains(siblings[i]) || removed.Contains(siblings[i - 1]) || !StartsWithBlankLine(siblings[i]))
                {
                    continue;
                }

                var next = i;
                while (next < siblings.Count && removed.Contains(siblings[next]))
                {
                    next++;
                }

                if (next < siblings.Count && siblings[next] is StatementSyntax or GlobalStatementSyntax && !StartsWithBlankLine(siblings[next]))
                {
                    spacers.Add(siblings[next]);
                }
            }
        }

        return spacers;
    }

    private static bool StartsWithBlankLine(SyntaxNode node) =>
        node.GetLeadingTrivia().FirstOrDefault(trivia => !trivia.IsKind(SyntaxKind.WhitespaceTrivia)).IsKind(SyntaxKind.EndOfLineTrivia);

    private static ClassDeclarationSyntax Mark(
        ClassDeclarationSyntax declaration,
        MethodDeclarationSyntax? configureServices,
        MethodDeclarationSyntax? configure,
        out SyntaxAnnotation servicesMark,
        out SyntaxAnnotation configureMark)
    {
        var services = servicesMark = new SyntaxAnnotation();
        var pipeline = configureMark = new SyntaxAnnotation();
        return declaration.ReplaceNodes(
            new[] { configureServices, configure }.Where(method => method is not null).Cast<SyntaxNode>(),
            (original, current) => current.WithAdditionalAnnotations(original == configureServices ? services : pipeline));
    }

    /// <summary>
    /// A new <c>Module.cs</c> with the module class, its hosting startup attribute and the usings it
    /// needs, in the program's encoding.
    /// </summary>
    private static async Task<Solution> CreateModuleAsync(
        Solution solution,
        ProjectId projectId,
        string registrations,
        string mappings,
        string? startupWork,
        string builder,
        string app,
        HashSet<string> namespaces,
        string lineBreak,
        System.Text.Encoding? encoding,
        CancellationToken cancellationToken)
    {
        var project = solution.GetProject(projectId)!;
        var compilation = await project.GetCompilationAsync(cancellationToken).ConfigureAwait(false);
        if (compilation is null)
        {
            return solution;
        }

        var ns = RootNamespace(project);
        var className = ClassName(project, compilation, ns);

        // A Module.cs the project file still lists but that holds nothing — left by an earlier run
        // whose file was deleted — is the module's file, not a reason to write Module2.cs.
        var directory = project.FilePath is { } projectPath ? System.IO.Path.GetDirectoryName(projectPath) : null;
        Document? reusable = null;
        foreach (var candidate in project.Documents)
        {
            if (directory is not null &&
                candidate.FilePath is { } candidatePath &&
                string.Equals(candidatePath, System.IO.Path.Combine(directory, className + ".cs"), System.StringComparison.OrdinalIgnoreCase) &&
                (await candidate.GetTextAsync(cancellationToken).ConfigureAwait(false)).ToString().Trim().Length == 0)
            {
                reusable = candidate;
                break;
            }
        }

        var fileName = reusable is not null ? className + ".cs" : FileName(project, className);
        var fileScoped = project.ParseOptions is CSharpParseOptions options &&
            options.LanguageVersion.MapSpecifiedToEffectiveVersion() >= LanguageVersion.CSharp10;

        namespaces.Add("FusionModules");
        namespaces.Add("Microsoft.AspNetCore.Hosting");
        if (registrations.Length > 0)
        {
            namespaces.Add("Microsoft.Extensions.Hosting");
        }

        if (mappings.Length > 0)
        {
            namespaces.Add("Microsoft.AspNetCore.Builder");
        }

        var members = new List<string>();
        if (registrations.Length > 0)
        {
            members.Add(Method($"protected override void ConfigureServices(IHostApplicationBuilder {builder})", registrations));
        }

        if (mappings.Length > 0)
        {
            members.Add(Method($"protected override void Configure(IApplicationBuilder {app})", mappings));
        }

        if (startupWork is not null)
        {
            members.Add(startupWork);
        }

        // A type of the solution's own called ModuleBase would be the one the name finds.
        var moduleBase = compilation.GetSymbolsWithName("ModuleBase", SymbolFilter.Type, cancellationToken).Any()
            ? "global::FusionModules.ModuleBase"
            : "ModuleBase";

        string Render(IEnumerable<string> usings)
        {
            var lines = new List<string>();
            lines.AddRange(usings.Select(name => $"using {name};"));
            if (lines.Count > 0)
            {
                lines.Add(string.Empty);
            }

            lines.Add($"[assembly: HostingStartup(typeof({(ns.Length > 0 ? ns + "." : string.Empty)}{className}))]");
            lines.Add(string.Empty);

            var indent = string.Empty;
            if (ns.Length > 0 && fileScoped)
            {
                lines.Add($"namespace {ns};");
                lines.Add(string.Empty);
            }
            else if (ns.Length > 0)
            {
                lines.Add($"namespace {ns}");
                lines.Add("{");
                indent = "    ";
            }

            lines.Add($"{indent}internal sealed class {className} : {moduleBase}");
            lines.Add($"{indent}{{");
            if (members.Count > 0)
            {
                lines.Add(ModuleEditing.Indent(string.Join("\n\n", members), indent + "    ", "\n"));
            }

            lines.Add($"{indent}}}");
            if (ns.Length > 0 && !fileScoped)
            {
                lines.Add("}");
            }

            return (string.Join("\n", lines) + "\n").Replace("\n", lineBreak);
        }

        // Added once without usings to learn which are in scope already — global and implicit ones —
        // and then written with only the missing ones.
        var filePath = project.FilePath is { } path ? System.IO.Path.Combine(System.IO.Path.GetDirectoryName(path)!, fileName) : null;
        var draft = reusable is not null
            ? reusable.WithText(SourceText.From(Render([]), encoding))
            : project.AddDocument(fileName, SourceText.From(Render([]), encoding), filePath: filePath);
        var model = await draft.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        var draftRoot = await draft.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        var position = draftRoot?.DescendantNodes().OfType<ClassDeclarationSyntax>().FirstOrDefault()?.SpanStart ?? 0;
        var imported = model is null
            ? new HashSet<string>(System.StringComparer.Ordinal)
            : new HashSet<string>(
                model.GetImportScopes(position, cancellationToken).SelectMany(scope => scope.Imports).Select(import => import.NamespaceOrType)
                    .OfType<INamespaceSymbol>().Select(symbol => symbol.ToDisplayString()),
                System.StringComparer.Ordinal);
        var missing = namespaces
            .Where(name => name.Length > 0 && !imported.Contains(name) && !Encloses(name, ns))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name == "System" || name.StartsWith("System.", System.StringComparison.Ordinal) ? 0 : 1)
            .ThenBy(name => name, System.StringComparer.Ordinal);

        return draft.WithText(SourceText.From(Render(missing), encoding)).Project.Solution;

        static string Method(string signature, string statements) =>
            signature + "\n{\n" + ModuleEditing.Indent(statements, "    ", "\n") + "\n}";
    }

    /// <summary>Whether a <c>using</c> of <paramref name="name"/> is redundant inside <paramref name="ns"/>: it is that namespace or encloses it.</summary>
    private static bool Encloses(string name, string ns) =>
        name == ns || ns.StartsWith(name + ".", System.StringComparison.Ordinal);

    private static bool Encloses(string name, INamespaceSymbol? ns) =>
        ns is { IsGlobalNamespace: false } && Encloses(name, ns.ToDisplayString());

    /// <summary>The project's root namespace, as an identifier path.</summary>
    private static string RootNamespace(Project project)
    {
        var name = project.DefaultNamespace is { Length: > 0 } ns ? ns : project.AssemblyName;
        var parts = name.Split('.').Select(Identifier).Where(part => part.Length > 0);
        return string.Join(".", parts);
    }

    private static string Identifier(string part)
    {
        var cleaned = new string(part.Select(c => char.IsLetterOrDigit(c) || c == '_' ? c : '_').ToArray());
        return cleaned.Length > 0 && char.IsDigit(cleaned[0]) ? "_" + cleaned : cleaned;
    }

    /// <summary><c>Module</c>, or — when the namespace has one already — the project's name and <c>Module</c>.</summary>
    private static string ClassName(Project project, Compilation compilation, string ns)
    {
        string Qualified(string name) => ns.Length > 0 ? ns + "." + name : name;

        if (compilation.GetTypeByMetadataName(Qualified(ModuleClassName)) is null)
        {
            return ModuleClassName;
        }

        var stem = string.Concat(project.AssemblyName.Split('.', '-', ' ').Select(Identifier).Select(part =>
            part.Length > 0 ? char.ToUpperInvariant(part[0]) + part.Substring(1) : part)) + ModuleClassName;
        var name = stem;
        for (var i = 2; compilation.GetTypeByMetadataName(Qualified(name)) is not null; i++)
        {
            name = stem + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return name;
    }

    private static string FileName(Project project, string className)
    {
        var directory = project.FilePath is { } path ? System.IO.Path.GetDirectoryName(path) : null;
        bool Taken(string name) => project.Documents.Any(document =>
            (document.Name.Equals(name, System.StringComparison.OrdinalIgnoreCase) && document.Folders.Count == 0) ||
            (directory is not null && document.FilePath is { } file &&
             string.Equals(file, System.IO.Path.Combine(directory, name), System.StringComparison.OrdinalIgnoreCase)));

        var fileName = $"{className}.cs";
        for (var i = 2; Taken(fileName); i++)
        {
            fileName = $"{className}{i.ToString(System.Globalization.CultureInfo.InvariantCulture)}.cs";
        }

        return fileName;
    }

    /// <summary>
    /// The namespaces the moved code's names come from: types named by their simple name, and the
    /// classes extension methods are declared in — which <c>using</c> brings an extension method
    /// into scope is not visible in the call.
    /// </summary>
    private static HashSet<string> Namespaces(ConversionPlan plan, SemanticModel model, CancellationToken cancellationToken)
    {
        var namespaces = new HashSet<string>(System.StringComparer.Ordinal);
        foreach (var statement in plan.Registrations.Concat(plan.Mappings).Concat(plan.StartupWork))
        {
            // What a rewrite replaces is not in the module: the builder, or the chain a call was cut from.
            var replaced = statement.Rewrites.Select(rewrite => rewrite.Key.Span).ToList();
            var statementModel = statement.Model ?? model;
            foreach (var name in statement.Node.DescendantNodesAndSelf().OfType<SimpleNameSyntax>())
            {
                if (replaced.Any(span => span.Contains(name.Span)))
                {
                    continue;
                }

                if (name is IdentifierNameSyntax { IsVar: true })
                {
                    continue;
                }

                var symbol = statementModel.GetSymbolInfo(name, cancellationToken).Symbol;
                INamespaceSymbol? ns = symbol switch
                {
                    IMethodSymbol { ReducedFrom: not null } extension => extension.ContainingType.ContainingNamespace,
                    IMethodSymbol member when ExtensionBlocks.IsExtension(member.ContainingType) => member.ContainingType.ContainingNamespace,
                    // An attribute's name is its constructor to the compiler: [FromBody] on a lambda's parameter.
                    IMethodSymbol { MethodKind: MethodKind.Constructor } constructor when !IsQualified(name) => constructor.ContainingType.ContainingNamespace,
                    INamedTypeSymbol type when !IsQualified(name) => type.ContainingNamespace,
                    _ => null,
                };

                if (ns is { IsGlobalNamespace: false })
                {
                    namespaces.Add(ns.ToDisplayString());
                }
            }
        }

        return namespaces;
    }

    /// <summary>
    /// The names of the moved code that mean something else in the module's namespace, each with the namespace to write before it. A
    /// top-level program is in the global namespace, and the module in the project's own: NarForumUser.Client, a namespace, hid the class
    /// Client the program registers (0.24's check: CS0118).
    /// </summary>
    private static Dictionary<SyntaxNode, string> HiddenNames(ConversionPlan plan, SemanticModel model, Compilation compilation, string moduleNamespace, CancellationToken cancellationToken)
    {
        // The module's namespace and those around it, the innermost first; one that no code declares has no members.
        var around = new List<INamespaceSymbol>();
        INamespaceSymbol? current = compilation.GlobalNamespace;
        foreach (var part in moduleNamespace.Split('.'))
        {
            current = current?.GetNamespaceMembers().FirstOrDefault(inner => inner.Name == part);
            if (current is null)
            {
                break;
            }

            around.Insert(0, current);
        }

        var hidden = new Dictionary<SyntaxNode, string>();
        foreach (var statement in plan.Registrations.Concat(plan.Mappings).Concat(plan.StartupWork))
        {
            var replaced = statement.Rewrites.Select(rewrite => rewrite.Key.Span).ToList();
            var statementModel = statement.Model ?? model;
            foreach (var name in statement.Node.DescendantNodesAndSelf().OfType<SimpleNameSyntax>())
            {
                if (IsQualified(name) || name is IdentifierNameSyntax { IsVar: true } || name.Parent is NameColonSyntax or NameEqualsSyntax || replaced.Any(span => span.Contains(name.Span)) ||
                    (name is IdentifierNameSyntax identifier && statementModel.GetAliasInfo(identifier, cancellationToken) is not null) ||
                    statementModel.GetSymbolInfo(name, cancellationToken).Symbol is not INamespaceOrTypeSymbol { ContainingType: null, ContainingNamespace: not null } symbol ||
                    symbol is ITypeSymbol and not INamedTypeSymbol)
                {
                    continue;
                }

                var arity = (symbol as INamedTypeSymbol)?.Arity ?? 0;
                var found = around.SelectMany(space => space.GetMembers(name.Identifier.ValueText).Where(member => (member as INamedTypeSymbol)?.Arity is null or 0 ? arity == 0 : ((INamedTypeSymbol)member).Arity == arity).Take(1)).FirstOrDefault();
                if (found is not null && found.ToDisplayString() != symbol.ToDisplayString())
                {
                    hidden[name] = symbol.ContainingNamespace.IsGlobalNamespace ? "global::" : symbol.ContainingNamespace.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ".";
                }
            }
        }

        return hidden;
    }

    private static IEnumerable<SyntaxNode> Within(Dictionary<SyntaxNode, string> hidden, SyntaxNode node) =>
        hidden.Keys.Where(name => name.SyntaxTree == node.SyntaxTree && node.FullSpan.Contains(name.Span));

    private static SyntaxNode Qualified(string space, SyntaxNode name) =>
        SyntaxFactory.ParseTypeName(space + name.WithoutTrivia().ToFullString()).WithTriviaFrom(name);

    private static bool IsQualified(SimpleNameSyntax name) =>
        (name.Parent is QualifiedNameSyntax qualified && qualified.Right == name) ||
        (name.Parent is MemberAccessExpressionSyntax access && access.Name == name);
}
