using FusionModules.Tool.Probe;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace FusionModules.Tool;

/// <summary>
/// The projects convert changed, compiled in the tool's process — each against the changed projects
/// it references as they are now in memory, the others as their build made them — and each host
/// whose code changed put together in a folder of its own: its build output linked, the changed
/// assemblies in place of the built ones. What the probe then runs is the converted service, and
/// nothing of it is on disk in the solution.
/// </summary>
/// <remarks>
/// What the tool's Roslyn cannot compile is checked otherwise. A generator it cannot load (Razor's of
/// a newer SDK) is taken as the build ran it, from the files the build wrote; where convert changed a
/// file such a generator reads (a .razor page), the projects are built from a copy of the solution's
/// sources with convert's changes, outside the solution. A program the deployment does not run is not
/// built: its conversion is held to the errors it had before.
/// </remarks>
internal sealed partial class ProjectEmitter(
    Solution converted, Solution original, IReadOnlyList<ProjectInfo> projects, string directory, string root, Overlay overlay, IReadOnlyList<string> globalProperties)
{
    private readonly Dictionary<ProjectId, EmittedProject> emitted = [];

    /// <summary>The projects whose documents, or additional documents, convert changed or added.</summary>
    public IReadOnlyList<ProjectId> Changed { get; } =
    [
        .. converted.GetChanges(original).GetProjectChanges()
            .Where(change => change.GetChangedDocuments(onlyGetDocumentsWithTextChanges: true).Any() || change.GetAddedDocuments().Any() ||
                             change.GetChangedAdditionalDocuments().Any() || change.GetAddedAdditionalDocuments().Any())
            .Select(change => change.ProjectId),
    ];

    /// <summary>
    /// Every changed project compiled, in the order of their references: the errors of each that does
    /// not compile. An empty list means each compiled.
    /// </summary>
    public async Task<List<EmitFailure>> EmitAllAsync(CancellationToken cancellationToken)
    {
        var failures = new List<EmitFailure>();
        await FindCallersAsync(cancellationToken);
        var order = converted.GetProjectDependencyGraph().GetTopologicallySortedProjects(cancellationToken).Where(Changed.Contains).ToList();
        foreach (var id in order)
        {
            var result = await EmitAsync(id, cancellationToken);
            if (result.Errors.Count > 0 || result.Problem is not null)
            {
                failures.Add(new EmitFailure(converted.GetProject(id)!.Name, result.Errors, result.Files, result.Problem));
            }
        }

        // Of a project convert did not change, only what it did not say before: one read without a generator of its build has errors as it is.
        foreach (var id in callers)
        {
            var project = converted.GetProject(id)!;
            if (projects.FirstOrDefault(candidate => string.Equals(candidate.FullPath, project.FilePath, StringComparison.OrdinalIgnoreCase)) is { } info &&
                (await EmitAsync(id, cancellationToken)).Errors.Count > 0 &&
                await CompileAsync(project, info, cancellationToken) is { } now &&
                await CompileAsync(original.GetProject(id)!, info, cancellationToken) is { } was)
            {
                var before = Errors(was.Compilation, cancellationToken).Select(Key).ToHashSet(StringComparer.Ordinal);
                if (Errors(now.Compilation, cancellationToken).Where(error => !before.Contains(Key(error))).ToList() is { Count: > 0 } added)
                {
                    failures.Add(new EmitFailure(project.Name, [.. added.Select(error => error.ToString())], Files(added), null));
                }
            }
        }

        var built = order.Where(id => emitted[id].NeedsBuild).Select(id => converted.GetProject(id)!).ToList();
        if (failures.Count == 0 && built.Count > 0)
        {
            failures.AddRange(await BuildCopyAsync(built, cancellationToken));
        }

        return failures;
    }

    private static IEnumerable<Diagnostic> Errors(Compilation compilation, CancellationToken cancellationToken) =>
        compilation.GetDiagnostics(cancellationToken).Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);

    /// <summary>
    /// The projects convert did not change that reference one whose members it did: they compile as they are — a WebApplication is an
    /// IEndpointRouteBuilder too — but their assemblies call the member that was, and the host failed with MissingMethodException
    /// (booking-modular-monolith's Identity, calling UseMigration of its building blocks).
    /// </summary>
    private readonly HashSet<ProjectId> callers = [];

    private async Task FindCallersAsync(CancellationToken cancellationToken)
    {
        var graph = converted.GetProjectDependencyGraph();
        foreach (var change in converted.GetChanges(original).GetProjectChanges())
        {
            var gone = new HashSet<string>(StringComparer.Ordinal);
            foreach (var id in change.GetChangedDocuments(onlyGetDocumentsWithTextChanges: true))
            {
                gone.UnionWith(await MembersAsync(original.GetDocument(id), cancellationToken));
            }

            if (gone.Count == 0)
            {
                continue;
            }

            foreach (var id in change.GetChangedDocuments(onlyGetDocumentsWithTextChanges: true).Concat(change.GetAddedDocuments()))
            {
                gone.ExceptWith(await MembersAsync(converted.GetDocument(id), cancellationToken));
            }

            if (gone.Count > 0)
            {
                callers.UnionWith(graph.GetProjectsThatTransitivelyDependOnThisProject(change.ProjectId).Except(Changed));
            }
        }
    }

    /// <summary>The members a file declares that another project may call, as their callers know them: the return type with the rest.</summary>
    private static async Task<HashSet<string>> MembersAsync(Document? document, CancellationToken cancellationToken)
    {
        var members = new HashSet<string>(StringComparer.Ordinal);
        if (document is not null && await document.GetSyntaxRootAsync(cancellationToken) is { } tree && await document.GetSemanticModelAsync(cancellationToken) is { } model)
        {
            foreach (var node in tree.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.MemberDeclarationSyntax>())
            {
                if (model.GetDeclaredSymbol(node, cancellationToken) is IMethodSymbol or IPropertySymbol && model.GetDeclaredSymbol(node, cancellationToken) is { DeclaredAccessibility: not Accessibility.Private } symbol)
                {
                    members.Add($"{(symbol as IMethodSymbol)?.ReturnType ?? (symbol as IPropertySymbol)?.Type} {symbol.GetDocumentationCommentId()}");
                }
            }
        }

        return members;
    }

    /// <summary>
    /// What stops <c>dotnet build</c> though all of it compiles, each with its place under the root: the errors of the solution's own analyzers
    /// in the changed projects, and a program that uses the types of a service that is a module now (MOD0004). And the analyzers not run.
    /// </summary>
    public async Task<(List<string> Errors, List<string> NotRun)> BrokenRulesAsync(CancellationToken cancellationToken)
    {
        var errors = new List<string>();
        var notRun = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var id in Changed)
        {
            var project = converted.GetProject(id)!;
            if (projects.FirstOrDefault(candidate => string.Equals(candidate.FullPath, project.FilePath, StringComparison.OrdinalIgnoreCase)) is not { } info ||
                await CompileAsync(project, info, cancellationToken) is not { } compiled)
            {
                continue;
            }

            notRun.UnionWith(SolutionRules.NotRun(compiled.Compilation, project));
            var broken = await SolutionRules.BrokenAsync(compiled.Compilation, project, async () =>
                original.GetProject(id) is { } was && await CompileAsync(was, info, cancellationToken) is { } before ? before.Compilation : null, cancellationToken);
            errors.AddRange(broken.Select(error => error.Location.SourceTree?.FilePath is { Length: > 0 } file
                ? $"{ProcessFacts.Relative(root, file)}:{error.Location.GetLineSpan().StartLinePosition.Line + 1} {error.Id}: {error.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}"
                : $"{project.Name} {error.Id}: {error.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}"));
        }

        // DrawTogether.MigrationService takes the DbContext of the web project beside it: a module is not a library, and the build says so there.
        var graph = converted.GetProjectDependencyGraph();
        foreach (var id in Changed.SelectMany(graph.GetProjectsThatTransitivelyDependOnThisProject).Distinct())
        {
            if (converted.GetProject(id) is { CompilationOptions.OutputKind: OutputKind.ConsoleApplication or OutputKind.WindowsApplication } program &&
                projects.FirstOrDefault(candidate => string.Equals(candidate.FullPath, program.FilePath, StringComparison.OrdinalIgnoreCase)) is { } info &&
                await CompileAsync(program, info, cancellationToken) is { } compiled)
            {
                errors.AddRange((await SolutionRules.UsedModulesAsync(compiled.Compilation, program.AnalyzerOptions, cancellationToken)).Select(used =>
                    $"{(used.At is { } at ? $"{ProcessFacts.Relative(root, at.SourceTree!.FilePath)}:{at.GetLineSpan().StartLinePosition.Line + 1}" : program.Name)} MOD0004: {program.Name} uses {used.What}, and that project is a module now. Move it into a library that both reference"));
            }
        }

        return (errors, [.. notRun]);
    }

    private async Task<EmittedProject> EmitAsync(ProjectId id, CancellationToken cancellationToken)
    {
        if (emitted.TryGetValue(id, out var done))
        {
            return done;
        }

        var project = converted.GetProject(id)!;
        var info = projects.FirstOrDefault(candidate => string.Equals(candidate.FullPath, project.FilePath, StringComparison.OrdinalIgnoreCase));
        if (info is null || await CompileAsync(project, info, cancellationToken) is not { } compiled)
        {
            return emitted[id] = new EmittedProject(null, [], [with(global::System.StringComparer.Ordinal)], $"{project.Name} could not be compiled: no compilation of it", false);
        }

        // A file a generator of the build's reads, changed: what it makes of it only a build shows.
        var (compilation, notLoaded) = compiled;
        var needsBuild = notLoaded.Count > 0 && await AdditionalChangedAsync(project, cancellationToken);
        if (info.TargetPath is not { } built || !File.Exists(built))
        {
            // Not built — a program the deployment does not run: its conversion adds no error to those it had.
            var before = original.GetProject(id) is { } unconverted && await CompileAsync(unconverted, info, cancellationToken) is { } was
                ? was.Compilation.GetDiagnostics(cancellationToken).Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(Key).ToHashSet(StringComparer.Ordinal)
                : [with(global::System.StringComparer.Ordinal)];
            var added = compilation.GetDiagnostics(cancellationToken).Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error && !before.Contains(Key(diagnostic))).ToList();
            return emitted[id] = new EmittedProject(null, [.. added.Select(error => error.ToString())], Files(added), null, needsBuild);
        }

        var output = Path.Combine(directory, "projects", $"{project.Name}-{Guid.NewGuid():N}", Path.GetFileName(built));
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        var result = StatementFacts.EmitAssembly(compilation, built, output, cancellationToken);
        var errors = result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToList();

        // Errors the project had in this process before convert touched it are the tool's compilation's,
        // not convert's: eShop's WebApp (round 4, 1.4) — its pages, generated by the build, name the
        // components of a Razor class library this process compiles without Razor's generator; the real
        // build passes. A build from a copy proves the project; its build output stands for the probe.
        if (errors.Count > 0 && original.GetProject(id) is { } source && await CompileAsync(source, info, cancellationToken) is { } compiledBefore)
        {
            var hadBefore = compiledBefore.Compilation.GetDiagnostics(cancellationToken).Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(Key).ToHashSet(StringComparer.Ordinal);
            if (errors.All(error => hadBefore.Contains(Key(error))))
            {
                return emitted[id] = new EmittedProject(null, [], [with(global::System.StringComparer.Ordinal)], null, NeedsBuild: true);
            }
        }

        return emitted[id] = new EmittedProject(result.Success ? output : null, [.. errors.Select(error => error.ToString())], Files(errors), null, needsBuild);
    }

    /// <summary>
    /// The project's compilation: the generators that load ran in it, what the others wrote in the
    /// build added as it was written there; and the generators that did not load.
    /// </summary>
    private static async Task<(Compilation Compilation, List<string> NotLoaded)?> CompileAsync(Project project, ProjectInfo info, CancellationToken cancellationToken)
    {
        if (await project.GetCompilationAsync(cancellationToken) is not { } compilation)
        {
            return null;
        }

        StatementFacts.Generators(project, info, out var generated, out var notLoaded);
        return (compilation.AddSyntaxTrees(generated.Select(file =>
            CSharpSyntaxTree.ParseText(Microsoft.CodeAnalysis.Text.SourceText.From(File.ReadAllText(file), System.Text.Encoding.UTF8), (CSharpParseOptions)project.ParseOptions!, file, cancellationToken))), notLoaded);
    }

    /// <summary>An error as it reads wherever it is compiled: its id, its file and its message, not its position.</summary>
    internal static string Key(Diagnostic diagnostic) => $"{diagnostic.Id}|{diagnostic.Location.SourceTree?.FilePath}|{diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}";

    private static HashSet<string> Files(IEnumerable<Diagnostic> errors) =>
        new(errors.Select(error => error.Location.SourceTree?.FilePath).OfType<string>().Select(Path.GetFullPath), StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether convert changed or added an additional file of the project: a .razor page, say.</summary>
    private async Task<bool> AdditionalChangedAsync(Project project, CancellationToken cancellationToken)
    {
        if (original.GetProject(project.Id) is not { } before)
        {
            return true;
        }

        foreach (var document in project.AdditionalDocuments)
        {
            if (before.GetAdditionalDocument(document.Id) is not { } was ||
                !(await document.GetTextAsync(cancellationToken)).ContentEquals(await was.GetTextAsync(cancellationToken)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The projects built from a copy of the solution's sources with convert's changes — outside the
    /// solution, its own outputs untouched: the errors of each that does not build, by the files they are in.
    /// </summary>
    private async Task<List<EmitFailure>> BuildCopyAsync(List<Project> built, CancellationToken cancellationToken)
    {
        var copy = SourceCopy.Make(root, Path.Combine(directory, "sources", Guid.NewGuid().ToString("N")), overlay);

        var failures = new List<EmitFailure>();
        foreach (var project in built)
        {
            if (project.FilePath is not { } file || SourceCopy.Relative(root, file) is not { } relative)
            {
                failures.Add(new EmitFailure(project.Name, [], [with(global::System.StringComparer.Ordinal)], $"{project.Name} is outside {root}: its build from a copy of the sources cannot be checked"));
                continue;
            }

            var arguments = new List<string> { "build", Path.Combine(copy, relative), "-nologo", "-v:q", "-clp:NoSummary;ErrorsOnly" };
            arguments.AddRange(globalProperties.Select(property => $"-p:{property}"));
            var result = await ProcessRunner.RunAsync("dotnet", arguments, copy, TimeSpan.FromMinutes(20), cancellationToken: cancellationToken);
            if (result.Succeeded)
            {
                continue;
            }

            // Each error by the file in the solution it is in, so that the edit there can be undone.
            var errors = HostBuilder.ErrorLines(result.Output).Distinct(StringComparer.Ordinal).Select(line => line.Replace(copy, root, StringComparison.OrdinalIgnoreCase)).ToList();
            var files = errors.Select(line => ErrorFile.Match(line)).Where(match => match.Success).Select(match => Path.GetFullPath(match.Groups[1].Value)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            failures.Add(new EmitFailure(project.Name, errors.Count > 0 ? errors : [result.TimedOut ? "the build timed out" : $"the build exited {result.ExitCode}"], files, null));
        }

        return failures;
    }

    /// <summary>
    /// The host of this project as convert changed it, in a folder of its own: its build output linked,
    /// each changed assembly of its own and of the projects it references in place of the built one.
    /// Null when nothing of the host changed: its build output is the converted service already.
    /// </summary>
    public async Task<string?> HostAsync(ProjectInfo host, CancellationToken cancellationToken)
    {
        if (host.TargetPath is not { } built || converted.Projects.FirstOrDefault(candidate => string.Equals(candidate.FilePath, host.FullPath, StringComparison.OrdinalIgnoreCase)) is not { } project)
        {
            return null;
        }

        var graph = converted.GetProjectDependencyGraph();
        var mine = graph.GetProjectsThatThisProjectTransitivelyDependsOn(project.Id).Append(project.Id).Where(id => Changed.Contains(id) || callers.Contains(id)).ToList();
        if (mine.Count == 0)
        {
            return null;
        }

        var assemblies = new List<string>();
        foreach (var id in mine)
        {
            if ((await EmitAsync(id, cancellationToken)).Path is { } path)
            {
                assemblies.Add(path);
            }
        }

        var folder = Path.Combine(directory, "hosts", $"{host.Name}-{Guid.NewGuid():N}");
        var output = Path.GetDirectoryName(built)!;
        StatementFacts.Link(output, folder, [.. assemblies.Select(Path.GetFileName).OfType<string>()]);
        foreach (var assembly in assemblies)
        {
            File.Copy(assembly, Path.Combine(folder, Path.GetFileName(assembly)), overwrite: true);
        }

        return Path.Combine(folder, Path.GetFileName(built));
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^(.+?)\(\d+,\d+(?:,\d+,\d+)?\):\s*error\s")]
    private static partial System.Text.RegularExpressions.Regex ErrorFile { get; }
}

/// <summary>
/// A project compiled in the tool's process: the assembly written, or null; its errors and the files
/// they are in, or why it was not compiled; whether a build has still to show what it makes of a
/// changed file a generator of the build's reads.
/// </summary>
internal sealed record EmittedProject(string? Path, List<string> Errors, HashSet<string> Files, string? Problem, bool NeedsBuild);

/// <summary>A changed project that does not compile, or could not be checked: its errors, the files they are in, or why.</summary>
internal sealed record EmitFailure(string Project, List<string> Errors, HashSet<string> Files, string? Problem);
