using System.IO.Enumeration;

namespace FusionModules.Tool;

/// <summary>What <c>evaluate</c> is told: where the inventory comes from, which projects count, how to write the report.</summary>
internal class AnalysisOptions
{
    /// <summary>The solution or project, and how its hosts are built and probed: an inventory's own options.</summary>
    public InventoryOptions Inventory { get; set; } = new();

    /// <summary>--inventory: one taken before, instead of taking one now.</summary>
    public string? InventoryFile { get; set; }

    /// <summary>--no-inventory: no build and no probe; the entries are what the source says.</summary>
    public bool NoInventory { get; set; }

    public bool AllowPartialInventory { get; set; }

    public bool NoRestore { get; set; }

    public bool IncludeTests { get; set; }

    /// <summary>Read the test projects too, for the references they make (the radius of a change), and keep them out of the measure.</summary>
    public bool KeepTestSources { get; set; }

    public List<string> Include { get; set; } = [];

    public List<string> Exclude { get; set; } = [];

    public List<string> Formats { get; set; } = [];

    public string? Output { get; set; }

    public bool Verbose { get; set; }
}

internal sealed class EvaluateOptions : AnalysisOptions
{
    /// <summary>pareto | modularity | mq</summary>
    public string Objective { get; set; } = "pareto";

    /// <summary>--underused-below: a reference is thin when the dependent names less than this share of the types of the dependency it can see.</summary>
    public double UnderusedBelow { get; set; } = 0.1;

    /// <summary>folders | files | types: how far down the Markdown shows the forest.</summary>
    public string Detail { get; set; } = "folders";

    public string? Label { get; set; }

    /// <summary>An earlier evaluate.json, or the directory that holds it.</summary>
    public string? Compare { get; set; }
}

/// <summary>How a host's inventory went, as the analysis needs it.</summary>
/// <param name="State">complete | partial | program | static | incomplete</param>
internal sealed record HostState(string Service, string Project, string State, string? Why);

/// <summary>Everything <c>evaluate</c> measures.</summary>
internal sealed class Analysis
{
    public required InventoryDocument Inventory { get; init; }

    public required string Root { get; init; }

    public required List<HostState> Hosts { get; init; }

    public required CodeGraph Graph { get; init; }

    public required RuntimeFacts Runtime { get; init; }

    public required Reach Reach { get; init; }

    /// <summary>What each entry reaches alone.</summary>
    public required EntryWalks Walks { get; init; }

    public required Forest Forest { get; init; }

    public required CohesionMetrics[] Cohesion { get; init; }

    public required List<(string Level, List<int> Modules)> Levels { get; init; }

    public required List<FrontPoint> Front { get; init; }

    public required int Knee { get; init; }

    /// <summary>The cut: the knee of the front, or the best acyclic cut by the objective asked for.</summary>
    public required List<int> Cut { get; init; }

    /// <summary>Inventory entries the source has no node for.</summary>
    public required List<string> Unmatched { get; init; }

    /// <summary>Programs entered at Main.</summary>
    public required List<int> Mains { get; init; }

    /// <summary>What was left out or went wrong without stopping the analysis.</summary>
    public required List<string> Notes { get; init; }

    /// <summary>The solution's commit, with <c>-dirty</c> for changes not committed; null outside a repository.</summary>
    public string? Commit { get; init; }

    /// <summary>The projects as the compiler saw them: what the measures that go back to the source read, and the graph does not keep.</summary>
    public IReadOnlyList<SourceProject> Sources { get; init; } = [];

    /// <summary>The test projects, read but not measured (<see cref="AnalysisOptions.KeepTestSources"/>): what they name, for the text of a step.</summary>
    public IReadOnlyList<SourceProject> TestSources { get; init; } = [];

    /// <summary>What went wrong reading the test projects: kept apart from the notes, which read as they did before the tests were read at all.</summary>
    public List<string> TestNotes { get; set; } = [];

    public bool PartialInventory => Hosts.Any(h => h.State is "partial" or "incomplete");
}

/// <summary>An analysis that cannot go on, said to the user without a stack trace.</summary>
internal sealed class AnalysisException(string message) : Exception(message);

/// <summary>
/// The analysis <c>evaluate</c> reports: the inventory, the source
/// of every project the hosts load, the code graph, the walk from the entries, the forest with its
/// metrics, the levels, the front and the cut.
/// </summary>
internal static class Analyzer
{
    private static readonly string[] StartupKinds = ["web", "worker", "console"];

    /// <summary>Executables that are not the application: they would bring their own entries and their test doubles.</summary>
    private static readonly string[] NotApplications = ["BenchmarkDotNet", "NBomber"];

    public static async Task<Analysis> RunAsync(AnalysisOptions options, string objective, Action<string> log, Action<string> verbose, CancellationToken cancellationToken = default)
    {
        var notes = new List<string>();
        var inventory = await InventoryAsync(options, log, cancellationToken);
        var root = inventory.Root;
        foreach (var project in inventory.Projects.Where(p => p.FullPath.Length == 0))
        {
            // Read from a file: the paths the document does not carry.
            project.FullPath = Path.GetFullPath(Path.Combine(root, project.Path));
            project.ProjectReferencePaths = [.. project.ProjectReferences.Select(r => Path.GetFullPath(Path.Combine(root, r)))];
        }

        var hosts = HostStates(inventory, options);
        foreach (var host in hosts)
        {
            verbose($"Inventory of {host.Service} ({host.Project}): {host.State}{(host.Why is null ? "" : " — " + host.Why)}");
        }

        var incomplete = hosts.Where(h => h.State == "incomplete").ToList();
        if (incomplete.Count > 0 && !options.AllowPartialInventory)
        {
            throw new AnalysisException(
                "The inventory of " + string.Join(", ", incomplete.Select(h => h.Service)) + " is not complete:\n" +
                string.Join("\n", incomplete.Select(h => $"  {h.Service}: {h.Why}")) +
                "\nWithout it the walk misses entries and sends interface calls to every implementation. Make the hosts start (--environment, --env, " +
                "--launch-profile; see the inventory's errors and hints), or measure anyway with --allow-partial-inventory, or from the source alone with --no-inventory.");
        }

        var scope = Scope(inventory, options, notes);
        if (scope.Count == 0)
        {
            throw new AnalysisException("No C# project to read: the solution's projects are all tests, app hosts or left out by --exclude.");
        }

        var target = inventory.Input.Path.Length > 0 && File.Exists(inventory.Input.Path) ? inventory.Input.Path : scope[0].FullPath;
        // The compiler's references come from the restore; an inventory just taken has restored already, in the
        // solution's tree as its builds are. When the analysis restores itself, that goes into the work
        // directory: evaluate writes nothing into the solution's tree of its own.
        var restores = !options.NoRestore && (options.InventoryFile is not null || options.NoInventory || options.Inventory.Static);
        var workspace = new Workspace(
            options.Inventory.WorkDirectory is null ? Workspace.DefaultFor(target) : Path.GetFullPath(options.Inventory.WorkDirectory), options.Inventory.Configuration,
            artifactsOutput: restores, audit: false);
        if (restores)
        {
            log($"Restoring {Path.GetFileName(target)} into {workspace.Directory}");
            var restore = await HostBuilder.RestoreAsync(target, workspace, cancellationToken);
            if (!restore.Succeeded)
            {
                notes.Add(RestoreNote(restore.Output));
            }
        }

        var tests = options.KeepTestSources && !options.IncludeTests ? TestScope(inventory, options, scope) : [];
        log($"Reading {scope.Count} project(s)" + (tests.Count == 0 ? "" : $" and {tests.Count} test project(s) for what they name"));
        var (loaded, errors) = await SourceLoader.LoadAsync([.. scope, .. tests], workspace, options.Inventory.Framework, verbose, cancellationToken);
        var testPaths = tests.Select(t => t.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var sources = loaded.Where(l => !testPaths.Contains(l.Path)).ToList();
        var testSources = loaded.Where(l => testPaths.Contains(l.Path)).ToList();
        // A test project that cannot be read costs the text of a step a line, not the analysis: it is said, and the step does not know what it names.
        var testNotes = errors.Where(e => tests.Any(t => e.StartsWith(t.Name + ":", StringComparison.Ordinal))).Select(e => $"Test project not read — {e.Split('\n')[0]}; what it names is unknown.").ToList();
        errors = [.. errors.Where(e => !tests.Any(t => e.StartsWith(t.Name + ":", StringComparison.Ordinal)))];
        foreach (var error in errors)
        {
            notes.Add($"Not read — {error}");
            log($"  not read — {error}");
        }

        if (sources.Count == 0)
        {
            throw new AnalysisException("No project could be read:\n" + string.Join("\n", errors.Select(e => "  " + e)));
        }

        var analysis = Measure(inventory, hosts, sources, objective, notes, await CommitAsync(root, cancellationToken), verbose, testSources, cancellationToken);
        analysis.TestNotes = testNotes;
        if (NothingMeasured(analysis.Forest.LeafOf.Count, errors) is { } nothing)
        {
            throw new AnalysisException(nothing);
        }

        return analysis;
    }

    /// <summary>
    /// Why an analysis that read some projects and reached no code is no result: projects that could not be read are the
    /// entries' own, and a report of nothing would say a solution is empty. Null when something was measured, or when
    /// every project was read (a solution with no code to reach is what the report then says).
    /// </summary>
    internal static string? NothingMeasured(int types, IReadOnlyList<string> errors) =>
        types > 0 || errors.Count == 0
            ? null
            : $"Nothing was measured: no entry reaches any code of the projects that could be read, and {errors.Count} project(s) could not be read:\n" +
              string.Join("\n", errors.Take(3).Select(e => "  " + e.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)[0]));

    /// <summary>The analysis proper, once the inventory is taken and the source is read.</summary>
    internal static Analysis Measure(
        InventoryDocument inventory, List<HostState> hosts, IReadOnlyList<SourceProject> sources, string objective, List<string> notes, string? commit, Action<string> verbose,
        IReadOnlyList<SourceProject>? testSources = null, CancellationToken cancellationToken = default)
    {
        var graph = new CodeGraph();
        var builder = new CodeGraphBuilder(graph);
        foreach (var source in sources)
        {
            builder.Add(source, cancellationToken);
        }

        builder.Finish();
        verbose($"Code graph: {graph.Count} nodes, {graph.Links.Count} links, {graph.GeneratedFiles} generated file(s) not measured");

        var runtime = RuntimeFacts.From(inventory);
        var unmatched = Entries.Apply(graph, runtime);
        var programs = hosts.Where(h => h.State == "program").Select(h => Path.GetFileNameWithoutExtension(h.Project)).ToHashSet(StringComparer.Ordinal);
        var mains = Entries.EnterAtMain(graph, programs);
        foreach (var node in graph.Nodes.Where(n => n.Entry is not null))
        {
            verbose($"  entry {node.Entry}: {node.Name}");
        }

        var services = runtime.Services.Count > 0 ? runtime.Services : null;
        var reach = Reach.Walk(graph, services, verbose);
        var walks = EntryWalks.Of(graph, services, reach.Entries);
        if (walks.All.Count == 0)
        {
            notes.Add("No entry: the footprint of an entry is not measured.");
        }

        var forest = Forest.Build(graph, reach);
        var cohesion = new CohesionMeter(graph, reach).Measure(forest);
        var levels = forest.Levels();
        var (front, knee) = Cuts.Pareto(forest, cohesion);
        var cut = objective switch
        {
            "modularity" => forest.BestCut(forest.Modularity),
            "mq" => forest.BestCut(n => n.ClusterFactor),
            _ => knee >= 0 ? [.. front[knee].Modules] : [],
        };
        verbose($"Forest: {forest.Nodes.Count} nodes, {forest.Total} links; front of {front.Count} cut(s); the cut has {cut.Count} module(s)");

        return new Analysis
        {
            Inventory = inventory,
            Root = inventory.Root,
            Hosts = hosts,
            Graph = graph,
            Runtime = runtime,
            Reach = reach,
            Walks = walks,
            Forest = forest,
            Cohesion = cohesion,
            Levels = levels,
            Front = front,
            Knee = knee,
            Cut = cut,
            Unmatched = unmatched,
            Mains = mains,
            Notes = notes,
            Commit = commit,
            Sources = sources,
            TestSources = testSources ?? [],
        };
    }

    private static async Task<InventoryDocument> InventoryAsync(AnalysisOptions options, Action<string> log, CancellationToken cancellationToken)
    {
        if (options.InventoryFile is not null)
        {
            return await Program.ReadAsync(options.InventoryFile);
        }

        options.Inventory.Static |= options.NoInventory;
        return await new Inventory(options.Inventory, log).RunAsync(cancellationToken);
    }

    internal static List<HostState> HostStates(InventoryDocument inventory, AnalysisOptions options)
    {
        var states = new List<HostState>();
        foreach (var host in inventory.Hosts)
        {
            var runtime = host.Runtime;
            var project = inventory.Projects.FirstOrDefault(p => string.Equals(p.Path, host.Project, StringComparison.OrdinalIgnoreCase));
            var error = runtime?.Errors.FirstOrDefault();
            var why = error is null ? null : $"{error.Stage}: {error.Message.Split('\n')[0]}";
            var state = (host.BuildError, runtime?.Status) switch
            {
                (not null, _) => ("incomplete", "it did not build: " + host.BuildError!.Split('\n')[0]),
                (_, "started") => ("complete", null),
                // No host to capture: the program is entered at Main.
                (_, "skipped") => ("program", why),
                // A console program that built its host and returned — a migration, a seeder — is entered at Main too.
                (_, "built") when project?.Kind == "console" && runtime!.Services is not null => ("program", why),
                // The registrations were captured when the host was built, and the endpoints mapped by then.
                (_, "built" or "timeout") when runtime!.Services is not null => ("partial", $"{runtime.Status} — {why ?? "startup did not complete"}"),
                (_, null) when options.NoInventory || inventory.Hosts.All(h => h.Runtime is null) => ("static", null),
                (_, null) => ("incomplete", "it was not probed"),
                _ => ("incomplete", $"{runtime!.Status} — {why ?? "the host did not start"}"),
            };
            states.Add(new HostState(host.Service, host.Project, state.Item1, state.Item2));
        }

        return states;
    }

    /// <summary>
    /// What a restore with errors says: the first three of its error lines, in ordinal order — MSBuild restores the projects
    /// in parallel and prints them as they finish, which is not the same order twice.
    /// </summary>
    internal static string RestoreNote(string output) =>
        "Restore reported errors; types of packages that did not restore are unknown to the analysis: " +
        string.Join("; ", HostBuilder.ErrorLines(output).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Take(3));

    /// <summary>
    /// The projects to read: the startup projects with what they reference, transitively; a solution
    /// with no startup project, whole. Tests, load tests, benchmarks and app hosts are left out,
    /// and each one said.
    /// </summary>
    internal static List<ProjectInfo> Scope(InventoryDocument inventory, AnalysisOptions options, List<string> notes)
    {
        var byPath = inventory.Projects.ToDictionary(p => p.Path, StringComparer.OrdinalIgnoreCase);
        bool IsCSharp(ProjectInfo p) => p.Path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) && p.Error is null;
        string? LeftOut(ProjectInfo p) =>
            p.Kind == "aspire-host" ? "an Aspire app host"
            : p.Kind == "test" && !options.IncludeTests ? "a test project (--include-tests reads it)"
            : p.PackageReferences.FirstOrDefault(r => NotApplications.Contains(r.Id, StringComparer.OrdinalIgnoreCase)) is { } package ? $"it references {package.Id}"
            : null;

        var hostProjects = inventory.Hosts.Select(h => h.Project).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var startup = inventory.Projects
            .Where(p => IsCSharp(p) && (hostProjects.Contains(p.Path) || (p.InSolution && StartupKinds.Contains(p.Kind)) || (options.IncludeTests && p.Kind == "test")))
            .ToList();
        // Said by what a project is, not by its OutputType alone: a test project's Exe comes from the test SDK's props, which
        // exist once the project is restored — the same solution said fewer tests before its restore than after.
        foreach (var project in inventory.Projects.Where(p => p.InSolution &&
            (p.OutputType?.Contains("exe", StringComparison.OrdinalIgnoreCase) == true || p.Kind is "test" or "aspire-host")))
        {
            if (LeftOut(project) is { } reason)
            {
                notes.Add($"{project.Name} is left out: {reason}.");
            }
        }

        startup = [.. startup.Where(p => LeftOut(p) is null)];
        var scope = new Dictionary<string, ProjectInfo>(StringComparer.OrdinalIgnoreCase);
        if (startup.Count == 0)
        {
            foreach (var project in inventory.Projects.Where(p => IsCSharp(p) && LeftOut(p) is null && (p.Kind != "test" || options.IncludeTests)))
            {
                scope[project.Path] = project;
            }
        }

        foreach (var project in startup)
        {
            scope[project.Path] = project;
            foreach (var reference in project.TransitiveProjectReferences)
            {
                if (byPath.TryGetValue(reference, out var referenced) && IsCSharp(referenced) && LeftOut(referenced) is null)
                {
                    scope[referenced.Path] = referenced;
                }
            }
        }

        foreach (var project in inventory.Projects.Where(p => p.Error is not null))
        {
            notes.Add($"{project.Name} could not be evaluated and is not read: {project.Error!.Split('\n')[0]}");
        }

        bool Matches(ProjectInfo p, string glob) => GlobMatches(glob, p.Name) || GlobMatches(glob, p.Path);
        return [.. scope.Values
            .Where(p => options.Include.Count == 0 || options.Include.Any(g => Matches(p, g)))
            .Where(p => !options.Exclude.Any(g => Matches(p, g)))
            .OrderBy(p => p.Path, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>The solution's test projects that <see cref="Scope"/> leaves out and that can be read: C#, in the solution, not a benchmark.</summary>
    internal static List<ProjectInfo> TestScope(InventoryDocument inventory, AnalysisOptions options, List<ProjectInfo> scope) =>
        [.. inventory.Projects
            .Where(p => p.Kind == "test" && p.InSolution && p.Path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) && p.Error is null &&
                !scope.Any(s => string.Equals(s.Path, p.Path, StringComparison.OrdinalIgnoreCase)) &&
                !p.PackageReferences.Any(r => NotApplications.Contains(r.Id, StringComparer.OrdinalIgnoreCase)) &&
                !options.Exclude.Any(g => GlobMatches(g, p.Name) || GlobMatches(g, p.Path)))
            .OrderBy(p => p.Path, StringComparer.OrdinalIgnoreCase)];

    /// <summary><c>*</c> for any run of characters, <c>?</c> for one; the whole name or path, whatever its case.</summary>
    internal static bool GlobMatches(string glob, string name) =>
        FileSystemName.MatchesSimpleExpression(glob.Replace('\\', '/'), name, ignoreCase: true);

    private static async Task<string?> CommitAsync(string root, CancellationToken cancellationToken)
    {
        try
        {
            var head = await ProcessRunner.RunAsync("git", ["rev-parse", "--short", "HEAD"], root, TimeSpan.FromSeconds(20), cancellationToken: cancellationToken);
            if (!head.Succeeded || head.StandardOutput.Trim() is not { Length: > 0 } commit)
            {
                return null;
            }

            var status = await ProcessRunner.RunAsync("git", ["status", "--porcelain"], root, TimeSpan.FromSeconds(20), cancellationToken: cancellationToken);
            return status.Succeeded && status.StandardOutput.Trim().Length > 0 ? commit + "-dirty" : commit;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return null; // No git, or not a repository: the step simply has no commit.
        }
    }
}
