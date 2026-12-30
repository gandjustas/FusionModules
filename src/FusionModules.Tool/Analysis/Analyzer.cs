using System.IO.Enumeration;

namespace FusionModules.Tool;

/// <summary>What <c>evaluate</c> is told: where the inventory comes from, which projects count, what is measured and how the report is written.</summary>
internal sealed class EvaluateOptions
{
    /// <summary>The solution or project, and how its hosts are built and probed: an inventory's own options.</summary>
    public InventoryOptions Inventory { get; set; } = new();

    /// <summary>--inventory: one taken before, instead of taking one now.</summary>
    public string? InventoryFile { get; set; }

    /// <summary>Without --probe: no build and no probe; the entries are what the source says.</summary>
    public bool NoInventory { get; set; }

    public bool AllowPartialInventory { get; set; }

    public bool NoRestore { get; set; }

    public bool IncludeTests { get; set; }

    public List<string> Include { get; set; } = [];

    public List<string> Exclude { get; set; } = [];

    public List<string> Formats { get; set; } = [];

    public string? Output { get; set; }

    public bool Verbose { get; set; }

    /// <summary>pareto | modularity | mq</summary>
    public string Objective { get; set; } = "pareto";

    /// <summary>--underused-below: a reference is thin when the dependent names less than this share of the types of the dependency it can see.</summary>
    public double UnderusedBelow { get; set; } = 0.1;

    /// <summary>folders | files | types: how far down the Markdown shows the forest.</summary>
    public string Detail { get; set; } = "folders";

    public string? Label { get; set; }

    /// <summary>An earlier evaluate.json, or the directory that holds it.</summary>
    public string? Compare { get; set; }

    /// <summary>--boundaries: the declared boundaries, instead of .fusionmodules/boundaries.json beside the input.</summary>
    public string? Boundaries { get; set; }
}

/// <summary>How a host's inventory went, as the analysis needs it.</summary>
/// <param name="State">complete | partial | program | static | platform | incomplete</param>
internal sealed record HostState(string Service, string Project, string State, string? Why);

/// <summary>Everything <c>evaluate</c> measures.</summary>
internal sealed class Analysis
{
    public required InventoryDocument Inventory { get; init; }

    public required List<HostState> Hosts { get; init; }

    public required CodeGraph Graph { get; init; }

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

    /// <summary>The programs among them entered at Main whatever else is an entry: console and client programs.</summary>
    public List<int> MainsAlways { get; init; } = [];

    /// <summary>The open members of the libraries nothing in the solution references, as entries.</summary>
    public List<int> PublicApi { get; init; } = [];

    /// <summary>Those libraries, by name: the surface that <see cref="PublicApi"/> is of.</summary>
    public List<string> Surface { get; init; } = [];

    /// <summary>What was left out or went wrong without stopping the analysis.</summary>
    public required List<string> Notes { get; init; }

    /// <summary>The solution's commit, with <c>-dirty</c> for changes not committed; null outside a repository.</summary>
    public string? Commit { get; init; }

    /// <summary>What the architect declared (.fusionmodules/boundaries.json), and the declared module of each node; null without a file.</summary>
    public Boundaries? Boundaries { get; set; }

    /// <summary>The declared module of each node, by <see cref="Boundaries"/>; empty without them.</summary>
    public int[] DeclaredOf { get; set; } = [];

    /// <summary>The modules as the code draws them: each project with a ModuleBase and the libraries only it uses; null with fewer than two.</summary>
    public ModuleComposition? Composition { get; init; }

    /// <summary>The modules the projects draw and the code does not say yet (<see cref="DrawnModules"/>); null when there are none.</summary>
    public ModuleComposition? Drawn { get; init; }

    /// <summary>The projects as the compiler saw them: what the measures that go back to the source read, and the graph does not keep.</summary>
    public IReadOnlyList<SourceProject> Sources { get; init; } = [];

    /// <summary>The test projects, read but not measured (read for the radius of a change): what they name, for the text of a step.</summary>
    public IReadOnlyList<SourceProject> TestSources { get; init; } = [];

    /// <summary>The libraries read that nothing in the solution uses and that are not packable: no entry of their own.</summary>
    public List<string> NotPackable { get; set; } = [];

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
    private static readonly string[] StartupKinds = ["web", "worker", "console", "client"];

    /// <summary>Executables that are not the application: they would bring their own entries and their test doubles.</summary>
    private static readonly string[] NotApplications = ["BenchmarkDotNet", "NBomber"];

    public static async Task<Analysis> RunAsync(EvaluateOptions options, Action<string> log, Action<string> verbose, CancellationToken cancellationToken = default)
    {
        var notes = new List<string>();

        // Read first: a wrong file should not cost the analysis.
        var boundaries = await FusionModules.Tool.Boundaries.ReadAsync(options.Boundaries, options.Inventory.Path);
        var inventory = await InventoryAsync(options, log, cancellationToken);
        var root = inventory.Root;
        MsBuildProjects.For(options.Inventory.Configuration, root);
        foreach (var project in inventory.Projects.Where(p => p.FullPath.Length == 0))
        {
            // Read from a file: the paths the document does not carry.
            project.FullPath = Path.GetFullPath(Path.Combine(root, project.Path));
            project.ProjectReferencePaths = [.. project.ProjectReferences.Select(r => Path.GetFullPath(Path.Combine(root, r)))];
        }

        if (Names.TellApart(inventory.Projects) is { Count: > 0 } shared)
        {
            var example = inventory.Projects.First(project => project.Name.EndsWith("." + shared[0], StringComparison.OrdinalIgnoreCase)).Name;
            notes.Add($"{(shared.Count == 1 ? "One name is" : $"{shared.Count} names are")} of several projects each ({string.Join(", ", shared.Take(5))}{(shared.Count > 5 ? ", …" : "")}): such a project is named with its directories, {example}.");
        }

        // An inventory read from a file does not say which libraries are packable: ask MSBuild for the ones that could be the surface.
        foreach (var project in Unreferenced(inventory).Where(p => p.IsPackable is null))
        {
            project.IsPackable = await ProjectEvaluator.IsPackableAsync(project.FullPath, cancellationToken) ?? true;
        }

        var hosts = HostStates(inventory, options);
        foreach (var host in hosts)
        {
            verbose($"Inventory of {host.Service} ({host.Project}): {host.State}{(host.Why is null ? "" : " — " + host.Why)}");
        }

        notes.AddRange(PlatformNotes(hosts));
        if (options.InventoryFile is not null && StaleNote(inventory) is { } stale)
        {
            notes.Add(stale);
            log(stale);
        }

        var incomplete = hosts.Where(h => h.State == "incomplete").ToList();
        if (incomplete.Count > 0 && !options.AllowPartialInventory)
        {
            throw new AnalysisException(
                "The inventory of " + string.Join(", ", incomplete.Select(h => h.Service)) + " is not complete:\n" +
                string.Join("\n", incomplete.Select(h => $"  {h.Service}: {h.Why}")) +
                "\nWithout it the walk misses entries and sends interface calls to every implementation. Make the hosts start (--environment, --env, " +
                "--launch-profile; see the inventory's errors and hints), or measure anyway with --allow-partial-inventory, or from the source alone, without --probe.");
        }

        var scope = Scope(inventory, options, notes);
        if (scope.Count == 0)
        {
            // Two of the solutions of 0.24's check keep their shared projects and package versions in a git submodule: cloned without it,
            // MSBuild reads no project, and "the projects are all tests" was said of 19 and 77 of them.
            if (inventory.Projects.FirstOrDefault(p => p.InSolution && p.Error is not null && p.Kind != "test") is { Error: { } unread } first)
            {
                var submodules = File.Exists(Path.Combine(inventory.Root, ".gitmodules")) ? "\nThe repository has git submodules: git submodule update --init fetches those that are not here." : string.Empty;
                throw new AnalysisException($"No C# project to read: MSBuild reads none of them, the first: {first.Path}: {unread}{submodules}");
            }

            throw new AnalysisException(
                "No C# project to read: the solution's projects are all tests" + (options.IncludeTests ? "" : " (--include-tests reads them)") + ", app hosts or left out by --exclude.");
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

        // The test projects are read for the references they make (the radius of a change), and are not measured.
        var tests = options.IncludeTests ? [] : TestScope(inventory, options, scope);
        log($"Reading {scope.Count} project(s)" + (tests.Count == 0 ? "" : $" and {tests.Count} test project(s) for what they name"));
        var (loaded, loadErrors) = await SourceLoader.LoadAsync([.. scope, .. tests], workspace, options.Inventory.Framework, verbose, cancellationToken, emitGeneratorsInto: restores ? workspace.Directory : null,
            answers: await MsBuildAnswers.ForAsync(workspace.Directory, root, options.Inventory.NoCache, cancellationToken));
        var testPaths = tests.Select(t => t.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var sources = loaded.Where(l => !testPaths.Contains(l.Path)).ToList();
        var testSources = loaded.Where(l => testPaths.Contains(l.Path)).ToList();
        // A test project that cannot be read costs the text of a step a line, not the analysis: it is said, and the step does not know what it names.
        var testNotes = loadErrors.Where(e => testPaths.Contains(e.Path)).Select(e => $"Test project not read — {e.Message.Split('\n')[0]}; what it names is unknown.").ToList();
        var errors = loadErrors.Where(e => !testPaths.Contains(e.Path)).Select(e => e.Message).ToList();
        foreach (var error in errors)
        {
            notes.Add(ReportSummary.NotRead + error);
            log($"  not read — {error}");
        }

        foreach (var note in UnloadedGeneratorNotes(loaded))
        {
            notes.Add(note);
            log($"  {note}");
        }

        if (sources.Count == 0)
        {
            throw new AnalysisException("No project could be read:\n" + string.Join("\n", errors.Select(e => "  " + e)));
        }

        var analysis = Measure(
            inventory, hosts, sources, options.Objective, notes, await CommitAsync(root, cancellationToken), verbose, testSources, SurfaceOf(inventory, scope), cancellationToken);
        analysis.TestNotes = testNotes;
        analysis.Boundaries = boundaries;
        analysis.DeclaredOf = boundaries?.Assign(analysis.Graph) ?? [];
        analysis.NotPackable = NotPackableOf(inventory, scope);
        if (NothingMeasured(analysis.Forest.LeafOf.Count, errors) is { } nothing)
        {
            throw new AnalysisException(nothing);
        }

        return analysis;
    }

    /// <summary>
    /// One line for each source generator that did not load, with the projects that use it: those are read, and what the generator
    /// writes is not. The same generator used by twenty projects is one line, not twenty.
    /// </summary>
    internal static IEnumerable<string> UnloadedGeneratorNotes(IEnumerable<SourceProject> projects) =>
        projects
            .SelectMany(p => p.UnloadedGenerators.Select(u => (u.Generator, u.Why, Project: p.Name)))
            .GroupBy(u => (u.Generator, u.Why))
            .OrderBy(g => g.Key.Generator, StringComparer.Ordinal).ThenBy(g => g.Key.Why, StringComparer.Ordinal)
            .Select(g =>
            {
                var names = g.Select(u => u.Project).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
                return $"{ReportSummary.Generator}{g.Key.Generator} did not load ({g.Key.Why}): what it writes is not read in {(names.Count == 1 ? "project " : $"{names.Count} projects: ")}{string.Join(", ", names)}.";
            });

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
        IReadOnlyList<SourceProject>? testSources = null, IReadOnlySet<string>? surface = null, CancellationToken cancellationToken = default)
    {
        var graph = new CodeGraph();
        var builder = new CodeGraphBuilder(graph) { ClientProjects = ProjectsOfKind(inventory, "client") };
        foreach (var source in sources)
        {
            builder.Add(source, cancellationToken);
        }

        builder.Finish();
        verbose($"Code graph: {graph.Count} nodes, {graph.Links.Count} links, {graph.GeneratedFiles} generated file(s), measured with the rest");

        var runtime = RuntimeFacts.From(inventory);
        var unmatched = Entries.Apply(graph, runtime);
        var programs = hosts.Where(h => h.State == "program").Select(h => Names.ProjectOf(inventory, h.Project)).ToHashSet(StringComparer.Ordinal);
        var (mains, mainsAlways) = Entries.EnterAtMain(graph, programs, ProjectsOfKind(inventory, "console", "client"));
        var publicApi = Entries.EnterAtPublicApi(graph, surface ?? new HashSet<string>(StringComparer.Ordinal));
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
            Hosts = hosts,
            Graph = graph,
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
            MainsAlways = mainsAlways,
            PublicApi = publicApi,
            Surface = [.. (surface ?? new HashSet<string>(StringComparer.Ordinal)).Order(StringComparer.Ordinal)],
            Notes = notes,
            Commit = commit,
            Composition = ModuleComposition.Of(graph, inventory),
            Drawn = DrawnModules.Of(graph, inventory),
            Sources = sources,
            TestSources = testSources ?? [],
        };
    }

    private static async Task<InventoryDocument> InventoryAsync(EvaluateOptions options, Action<string> log, CancellationToken cancellationToken)
    {
        if (options.InventoryFile is not null)
        {
            return await Program.ReadAsync(options.InventoryFile);
        }

        options.Inventory.Static |= options.NoInventory;
        options.Inventory.OnlyRead = true;
        return await new Inventory(options.Inventory, log).RunAsync(cancellationToken);
    }

    /// <summary>
    /// What an inventory read from a file no longer says of the code: not an error, as it is of convert, which writes by it.
    /// Tests aside: no host composes anything of theirs. Null when nothing changed, or the file does not say what it was taken of.
    /// </summary>
    internal static string? StaleNote(InventoryDocument inventory)
    {
        if (inventory.Sources is not { } sources)
        {
            return null;
        }

        var tests = inventory.Projects.Where(p => p.Kind == "test" && p.Path.Contains('/', StringComparison.Ordinal)).Select(p => p.Path[..(p.Path.LastIndexOf('/') + 1)]).ToList();
        var changed = SourceFingerprint.Changed(sources, inventory.Root, inventory.Projects).Where(file => !tests.Exists(test => file.StartsWith(test, StringComparison.OrdinalIgnoreCase))).ToList();
        return changed.Count == 0 ? null
            : $"{ReportSummary.StaleInventory}: {(changed.Count == 1 ? "1 file" : $"{changed.Count} files")} changed since ({string.Join(", ", changed.Take(5))}{(changed.Count > 5 ? ", …" : "")}). The endpoints and services are those of then, the code is that of now.";
    }

    internal static List<HostState> HostStates(InventoryDocument inventory, EvaluateOptions options)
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
            // A host the probe cannot run because of its platform is no incomplete inventory: its entries are what the source says.
            var framework = project is null || project.TargetFrameworks.Count == 0 ? null : Frameworks.Choose(project.TargetFrameworks, options.Inventory.Framework);
            if (framework is not null && (HostProber.IsNetFramework(framework) || (state.Item1 is "incomplete" && Frameworks.IsBeforeTheProbe(framework))))
            {
                state = ("platform", HostProber.IsNetFramework(framework)
                    ? $"it targets {framework}, .NET Framework: the probe runs in .NET's runtime, which cannot load it"
                    : $"it targets {framework}, older than the runtime the probe runs in, and {state.Item2 ?? "it did not start"}");
            }

            states.Add(new HostState(host.Service, host.Project, state.Item1, state.Item2));
        }

        return states;
    }

    /// <summary>
    /// What a restore with errors says: the first three of its error lines, in ordinal order — MSBuild restores the projects
    /// in parallel and prints them as they finish, which is not the same order twice.
    /// </summary>
    internal static string RestoreNote(string output) =>
        ReportSummary.RestoreErrors + "; types of packages that did not restore are unknown to the analysis: " +
        string.Join("; ", HostBuilder.FirstErrors(output));

    /// <summary>A C# project the inventory could evaluate.</summary>
    private static bool IsCSharp(ProjectInfo p) => p.Path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) && p.Error is null;

    /// <summary>The reference that makes the project a benchmark or a load test, not the application; null when it has none.</summary>
    private static PackageInfo? NotApplication(ProjectInfo p) =>
        p.PackageReferences.FirstOrDefault(r => NotApplications.Contains(r.Id, StringComparer.OrdinalIgnoreCase));

    /// <summary>
    /// The projects to read: the startup projects with what they reference, transitively; a solution
    /// with no startup project, whole. Tests, load tests, benchmarks and app hosts are left out,
    /// and each one said.
    /// </summary>
    internal static List<ProjectInfo> Scope(InventoryDocument inventory, EvaluateOptions options, List<string> notes)
    {
        var byPath = inventory.Projects.ToDictionary(p => p.Path, StringComparer.OrdinalIgnoreCase);
        string? LeftOut(ProjectInfo p) =>
            p.Kind == "aspire-host" ? "an Aspire app host"
            : p.Kind == "test" && !options.IncludeTests ? "a test project (--include-tests reads it)"
            : NotApplication(p) is { } package ? $"it references {package.Id}"
            : null;

        var hostProjects = inventory.Hosts.Select(h => h.Project).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var startup = inventory.Projects
            .Where(p => IsCSharp(p) && (hostProjects.Contains(p.Path) || (p.InSolution && StartupKinds.Contains(KindOf(inventory, p))) || (options.IncludeTests && p.Kind == "test")))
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

        void AddWithWhatItReferences(ProjectInfo project)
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

        startup.ForEach(AddWithWhatItReferences);

        // A library no project of the solution references is read too: the solution has no program that uses it. What it offers is its entries
        // when it is packable (the surface); one that is not has none, and what of it nothing else reaches is "not reached".
        var unused = Unreferenced(inventory).Where(p => LeftOut(p) is null).ToList();
        foreach (var project in unused)
        {
            AddWithWhatItReferences(project);
        }

        var withoutEntries = unused.Where(p => p.IsPackable == false).Select(p => p.Name).Order(StringComparer.Ordinal).ToList();
        if (withoutEntries.Count > 0)
        {
            notes.Add($"{string.Join(", ", withoutEntries)}: {(withoutEntries.Count == 1 ? "a library that is" : "libraries that are")} not packable and that nothing in the solution uses — no entry of {(withoutEntries.Count == 1 ? "its" : "their")} own; what no other entry reaches is not reached.");
        }

        foreach (var project in inventory.Projects.Where(p => p.InSolution && !p.Path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)))
        {
            notes.Add($"{project.Name} is not read: {LanguageOf(project.Path)}.");
        }

        foreach (var project in inventory.Projects.Where(p => p.Error is not null && p.Path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)))
        {
            notes.Add($"{project.Name} could not be evaluated and is not read: {project.Error!.Split('\n')[0]}");
        }

        bool Matches(ProjectInfo p, string glob) => GlobMatches(glob, p.Name) || GlobMatches(glob, p.Path);
        return [.. scope.Values
            .Where(p => options.Include.Count == 0 || options.Include.Any(g => Matches(p, g)))
            .Where(p => !options.Exclude.Any(g => Matches(p, g)))
            .OrderBy(p => p.Path, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>A line for each host that was not probed because of its platform: its entries are what the source says.</summary>
    internal static IEnumerable<string> PlatformNotes(IEnumerable<HostState> hosts) =>
        hosts.Where(h => h.State == "platform").Select(h => $"{h.Service} was not probed: {h.Why}; its entries are what the source says.");

    /// <summary>Why a project that is not a .csproj is not read.</summary>
    private static string LanguageOf(string path) =>
        Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".fsproj" => "its language is F#, and only C# is read",
            ".vbproj" => "its language is Visual Basic, and only C# is read",
            var extension => $"it is a {extension} project, and only C# (.csproj) is read",
        };

    /// <summary>
    /// The project's kind as the inventory gives it, except for a client application the inventory calls a library: a MAUI, WPF or
    /// Windows Forms project whose <c>OutputType</c> is <c>Exe</c> for some of its target frameworks only is evaluated, for the
    /// inventory, with the one that is not (eShop's ClientApp). The project file says what it is.
    /// </summary>
    internal static string KindOf(InventoryDocument inventory, ProjectInfo project) =>
        Kinds.GetValue(project, p => ReadKind(inventory, p));

    /// <summary>The kinds <see cref="KindOf"/> has read: it is asked for each project several times, and the answer is in a file.</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ProjectInfo, string> Kinds = [];

    private static string ReadKind(InventoryDocument inventory, ProjectInfo project)
    {
        if (project.Kind != "library" || !project.Path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
        {
            return project.Kind;
        }

        try
        {
            var root = System.Xml.Linq.XDocument.Load(System.IO.Path.Combine(inventory.Root, project.Path)).Root;
            bool Is(string name, Func<string, bool> value) => root!.Descendants(name).Any(e => value(e.Value.Trim()));
            return Is("UseMaui", v => v.Equals("true", StringComparison.OrdinalIgnoreCase))
                   || Is("UseWPF", v => v.Equals("true", StringComparison.OrdinalIgnoreCase))
                   || Is("UseWindowsForms", v => v.Equals("true", StringComparison.OrdinalIgnoreCase))
                ? Is("OutputType", v => v.Equals("Exe", StringComparison.OrdinalIgnoreCase) || v.Equals("WinExe", StringComparison.OrdinalIgnoreCase)) ? "client" : project.Kind
                : project.Kind;
        }
        catch (Exception e) when (e is IOException or System.Xml.XmlException or UnauthorizedAccessException or ArgumentException)
        {
            return project.Kind;
        }
    }

    private static HashSet<string> ProjectsOfKind(InventoryDocument inventory, params string[] kinds) =>
        inventory.Projects.Where(p => kinds.Contains(KindOf(inventory, p), StringComparer.Ordinal)).Select(p => p.Name).ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// The libraries of the solution that are packable and that nothing else in it references: what they offer, their open members, is
    /// the entries of a solution with no program for them. A library that is not packable is not shipped, and offers nothing.
    /// </summary>
    internal static List<ProjectInfo> Surface(InventoryDocument inventory) => [.. Unreferenced(inventory).Where(p => p.IsPackable == true)];

    /// <summary>
    /// The libraries of the solution nothing else in it references: the vertices of the graph of project references, tests apart
    /// (a test project references what it tests, and that does not make it used; nor does a benchmark or an Aspire app host, which
    /// are left out of the reading).
    /// </summary>
    internal static List<ProjectInfo> Unreferenced(InventoryDocument inventory)
    {
        var referenced = inventory.Projects
            .Where(p => p.InSolution && p.Kind is not ("test" or "aspire-host") && NotApplication(p) is null)
            .SelectMany(p => p.ProjectReferences)
            .Select(reference => reference.Replace('\\', '/')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. inventory.Projects
            .Where(p => p.InSolution && KindOf(inventory, p) == "library" && IsCSharp(p) && !referenced.Contains(p.Path.Replace('\\', '/')))
            .OrderBy(p => p.Path, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>The names of the libraries in <paramref name="scope"/> that nothing uses and that are not packable.</summary>
    internal static List<string> NotPackableOf(InventoryDocument inventory, IReadOnlyList<ProjectInfo> scope)
    {
        var read = scope.Select(p => p.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. Unreferenced(inventory).Where(p => p.IsPackable == false && read.Contains(p.Path)).Select(p => p.Name).Order(StringComparer.Ordinal)];
    }

    /// <summary>The names of the libraries in <paramref name="scope"/> that are the surface of the solution.</summary>
    internal static HashSet<string> SurfaceOf(InventoryDocument inventory, IReadOnlyList<ProjectInfo> scope)
    {
        var read = scope.Select(p => p.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Surface(inventory).Where(p => read.Contains(p.Path)).Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>The solution's test projects that <see cref="Scope"/> leaves out and that can be read: C#, in the solution, not a benchmark.</summary>
    internal static List<ProjectInfo> TestScope(InventoryDocument inventory, EvaluateOptions options, List<ProjectInfo> scope) =>
        [.. inventory.Projects
            .Where(p => p.Kind == "test" && p.InSolution && IsCSharp(p) &&
                !scope.Any(s => string.Equals(s.Path, p.Path, StringComparison.OrdinalIgnoreCase)) &&
                NotApplication(p) is null &&
                !options.Exclude.Any(g => GlobMatches(g, p.Name) || GlobMatches(g, p.Path)))
            .OrderBy(p => p.Path, StringComparer.OrdinalIgnoreCase)];

    /// <summary><c>*</c> for any run of characters, <c>?</c> for one; the whole name or path, whatever its case.</summary>
    internal static bool GlobMatches(string glob, string name) =>
        FileSystemName.MatchesSimpleExpression(glob.Replace('\\', '/'), name, ignoreCase: true);

    /// <summary>The solution's commit, with <c>-dirty</c> for a tracked file changed and not committed — what the tool or the user wrote into the tree (a report, a build's output) is not a change to the solution.</summary>
    internal static async Task<string?> CommitAsync(string root, CancellationToken cancellationToken)
    {
        try
        {
            var head = await ProcessRunner.RunAsync("git", ["rev-parse", "--short", "HEAD"], root, TimeSpan.FromSeconds(20), cancellationToken: cancellationToken);
            if (!head.Succeeded || head.StandardOutput.Trim() is not { Length: > 0 } commit)
            {
                return null;
            }

            var status = await ProcessRunner.RunAsync("git", ["status", "--porcelain", "--untracked-files=no"], root, TimeSpan.FromSeconds(20), cancellationToken: cancellationToken);
            return status.Succeeded && status.StandardOutput.Trim().Length > 0 ? commit + "-dirty" : commit;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return null; // No git, or not a repository: the step simply has no commit.
        }
    }
}
