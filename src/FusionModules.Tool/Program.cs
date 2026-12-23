using System.Globalization;
using System.Reflection;
using System.Text.Json;
using FusionModules.Tool.Probe;

namespace FusionModules.Tool;

internal sealed class InventoryOptions
{
    public string Path { get; set; } = ".";

    public string? Output { get; set; }

    /// <summary>No restore, no build, no probe: project evaluation and deployment files only.</summary>
    public bool Static { get; set; }

    public TimeSpan ProbeTimeout { get; set; } = TimeSpan.FromSeconds(60);

    public string Configuration { get; set; } = "Debug";

    public string? Framework { get; set; }

    public string? WorkDirectory { get; set; }

    public string? EnvironmentName { get; set; }

    public string? LaunchProfile { get; set; }

    public List<string> ComposeFiles { get; set; } = [];

    public bool UseDockerCli { get; set; } = true;

    public bool AllServices { get; set; }

    public Dictionary<string, string> Environment { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>--env host:NAME=VALUE: for the host of that service, project or assembly name only.</summary>
    public List<(string Scope, string Name, string Value)> ScopedEnvironment { get; set; } = [];

    public int Parallelism { get; set; } = Math.Clamp(System.Environment.ProcessorCount / 2, 1, 4);

    public bool Quiet { get; set; }

    /// <summary>--compare: an inventory taken before, to compare this one with.</summary>
    public string? Compare { get; set; }

    /// <summary>
    /// --statements: probe each host a second time, an instrumented build of its program, for what
    /// each statement adds — registrations, hosted services, middleware, endpoints.
    /// </summary>
    public bool Statements { get; set; }

    /// <summary>
    /// With <see cref="Statements"/>, only the hosts that can be modules are probed a second time:
    /// a project targeting net8.0 or later, as FusionModules needs. convert takes no other, and the
    /// instrumented build and probe of a net6.0 service is time it never uses.
    /// </summary>
    public bool StatementsForModulesOnly { get; set; }

    /// <summary>Every host probed anew: no probe taken from the cache of the work directory.</summary>
    public bool NoCache { get; set; }

    /// <summary>
    /// The inventory taken before a step that changes C# sources only — convert's — in the same work
    /// directory: its evaluation and restore, and its deployment, are taken over where the files they
    /// read are as they were (their fingerprints the same), instead of being made again.
    /// </summary>
    public InventoryDocument? Earlier { get; set; }

    /// <summary>
    /// Where each host is probed, given by convert for the inventory after: a host it compiled in its
    /// own process, put together in a folder of the run's; null for a host nothing of which changed,
    /// whose probe <see cref="Earlier"/> has. With it, nothing is built: convert's hosts are compiled
    /// already, the others are as they were.
    /// </summary>
    public Func<HostInfo, ProjectInfo, CancellationToken, Task<ProbeTarget?>>? Targets { get; set; }

    /// <summary>
    /// The projects, by full path, the caller has just built as they are now, with this inventory's own properties — join, before
    /// convert and in the copy: they are not built again, nor is the solution restored where every other project was before.
    /// </summary>
    public Func<string, bool>? Built { get; set; }

    /// <summary>With <see cref="Built"/>: what was not built has no part in what is asked — the copy join compares the host in.</summary>
    public bool OnlyTheBuilt { get; set; }

    /// <summary>The solution loaded, or to load, for the whole run the inventory is a part of: convert's.</summary>
    public LoadedSolution? Loaded { get; set; }
}

/// <summary>An assembly to probe in place of a host's build output, and the folder it reads its settings from when not the project's.</summary>
internal sealed record ProbeTarget(string Assembly, string? ContentRoot);

/// <summary><c>dotnet modules compare</c>: two inventories, or with --merged, one host against the services it took in.</summary>
internal sealed record CompareOptions(string Before, string After, string? Host, List<string> Services);

/// <summary><c>dotnet modules topology</c>: the hosts of one inventory as one host.</summary>
internal sealed record TopologyOptions(string Inventory, List<string> Hosts, bool Pairs, string? Output = null)
{
    /// <summary>--modules: the set asked about, empty for a report of each module; null for a preview of the hosts.</summary>
    public List<string>? Modules { get; init; }

    /// <summary>For --modules: the code and the inventory it is read from, as evaluate takes them.</summary>
    public EvaluateOptions Analysis { get; init; } = new();
}

internal static class Program
{
    private const string Usage = """
        Usage: dotnet modules inventory [path] [options]
               dotnet modules compare <before.json> <after.json> [--merged <host> <service>...]
               dotnet modules topology <inventory.json> [<service>...] [--pairs] [-o <file.json>]
               dotnet modules topology [path | inventory.json] --modules [<module>...] [options]
               dotnet modules evaluate [path] [options]
               dotnet modules modularize [path] [options]
               dotnet modules baseline create [path] [options]
               dotnet modules check [path] [options]
               dotnet modules convert [path] [--before <inventory.json>] [--verify-command <cmd>] [--dry-run] [--keep-contexts] [--report <file>] [inventory options]
               dotnet modules join [solution] --host <project> [--verify-command <cmd>] [--setting <key>=<value>]... [--accept [<kind>] [--subject <glob>] --why <text>] [--keep-contexts] [--dry-run] [--report <file>] [inventory options]
               dotnet modules markers [path] [--json]

        inventory: what a solution deploys and what each host composes, as JSON.

          path                     A solution (.sln, .slnx, .slnf), a project (.csproj), or a directory
                                   holding exactly one of either — or, holding neither, exactly one
                                   solution in the directories below it (three levels). Defaults to
                                   the current directory.

        Options:
          -o, --output <file>      Write the JSON here instead of to standard output.
          --static                 Evaluate projects and read deployment files only: no restore, no
                                   build, no probe.
          --timeout <seconds>      How long one host may take to start under the probe (default 60).
          -c, --configuration <c>  Build configuration (default Debug).
          -f, --framework <tfm>    Target framework to build and probe multi-targeted hosts with
                                   (default: the highest).
          --environment <name>     ASPNETCORE_ENVIRONMENT / DOTNET_ENVIRONMENT for every probed host
                                   (default: the deployment's own, else Development).
          --env <NAME=VALUE>       An extra environment variable for every probed host. Repeatable.
          --env <host:NAME=VALUE>  The same for one host, named by its service, project or assembly
                                   name.
          --launch-profile <name>  The launchSettings.json profile whose environment a host without
                                   orchestration is probed with (default: the first "Project" profile).
          --compose-file <file>    Use these compose files rather than discovering them, even beside an
                                   Aspire AppHost. Repeatable.
          --no-docker              Parse compose files directly, without `docker compose config`.
          --all-services           List every DI registration, not only those touching the solution's
                                   own assemblies.
          --statements             Probe each host a second time, an instrumented build of its program,
                                   for what each statement of Program.cs (or Startup) adds.
          --work-dir <dir>         Where the tool keeps what is its own: probe results, the probed
                                   hosts' working directories (default: a directory under the system
                                   temp directory). The solution builds in place, in its own bin and obj.
          --parallel <n>           Probes to run at once (default: half the processors, at most 4).
          -q, --quiet              No progress on standard error.
          --no-cache               Probe every host anew. Otherwise a host whose project and referenced
                                   projects' files, environment and options are as a run before probed
                                   them is taken from that probe (in the work directory).
          --compare <file>         Compare with an inventory taken before, as `compare` does, and exit
                                   with 2 when they differ.
          -?, -h, --help           Show this help; every command takes it.

        compare: whether a step changed what a host composes — its endpoints, registrations, hosted
        services, DbContexts with their models, and errors — host by host. Exit code 0 the same,
        2 different.
          --merged <host> <service>...  Compare the host of the second inventory with the services of
                                   the first that it took in.

        convert: every service of the solution as a module of its own project — MOD0015's fix on each
        program, MOD0016's on each project, run with the whole solution in view — and convert's own
        edits, held in memory: the hosts built in place and probed, the changed projects compiled in
        this process, each changed host probed again and compared with what it composed before; the
        files are written only when every step held. Prints, per service, what moved, what was
        edited, and every statement the program keeps with the reason it stays.
          --before <file>          The inventory of the solution as it is, taken earlier; else taken now.
          --verify                 Accepted: convert always compiles, probes and compares.
          --dry-run                Everything but the writing.
          --keep-contexts          Leave the services' DbContexts as they are (no MOD0016).
          --report <file>          The report as JSON too.
          --verify-command <cmd>   Run this command (dotnet test …) in a copy of the solution with the
                                   result, before writing it; not exit 0, nothing is written (exit 2).
        The report ends with what was verified (✓) and what was not (?), and the guarantee given.
        A collision of the services that stops one host's start, and that convert cannot settle with
        an edit of its own, it writes in the code as a MODULE-JOIN comment above the statement it
        concerns, and lists each one in a line. What would behave otherwise in one host without
        stopping its start is a line "differs in one host", nothing in the code. Run again, convert
        takes out the markers whose reason is gone and writes the others anew. Exit code 0 converted,
        ready to join; 1 converted, markers left: the edits join needs first, each at its places;
        2 not converted, nothing written: a service did not build, the conversion does not compile,
        or a host composes something else; 4 the command line or its input is wrong.

        join: the services of a solution, each converted into a module, joined in one host. convert runs
        first, in this process; then the host is made (or given) and references each module, and the
        result is built and its host probed in a copy of the sources, and compared with what the
        services composed after convert. join's own files are written only when that held, all at once.
        Each problem is a line "file(line,column): join <stage>: message".
          --host <project>         The host: a project file, or a directory to make one in; relative to the
                                   current directory, as every path of the command line.
          --keep-contexts          Leave the services' DbContexts as they are, each with its module (no
                                   MOD0016, no merge). Without it, convert takes them apart and join
                                   merges those of one database it can prove are one.
          --dry-run                Everything but the writing.
          --report <file>          The report as JSON too.
          --verify-command <cmd>   Run this command (dotnet test …) in a copy of the solution with the
                                   result, before writing it; not exit 0, nothing is written (exit 2).
          --setting <key>=<value>  The one value of a key in one process, repeatable: the host's settings
                                   get it, and the modules' values of it are no conflict.
          --accept [join-<kind>]   On a solution joined before: what join marks (of this kind) is so on
                                   purpose. It goes into .fusionmodules/join-decisions.json, not into
                                   the code; commit it. The marker is back when what it is about changes.
          --subject <glob>         With --accept: only the markers about what matches, as the report
                                   names it: --subject "*IBasketService*".
          --why <text>             With --accept, required: why, kept with each decision.
        The report ends with what was verified (✓) and what was not (?), and the guarantee given.
        What the host composes otherwise is a MODULE-JOIN(join-…) comment at its cause; compose files,
        Dockerfiles, gateways' addresses that point at a joined service are lines, not edits. The
        services' inventory after convert is kept in <host>/Properties/modules-before-join.json:
        commit it with the host; a later run compares with it. See docs/join.md.
        Exit code 0 joined, the host composes what its modules did, but for what is decided;
        1 joined and written with join's
        markers, or convert left markers and join did nothing (do what each says, run join again);
        2 nothing written, convert's result neither (held with join's, written only with it): the
        solution does not build, convert did not convert, a key has two values, a program cannot
        move, the joined solution does not build or its host does not start; 4 the command line or
        its input is wrong.

        markers: the MODULE-JOIN markers of a solution as they are on disk, one a line; nothing built.
          --json                   Each in full: file, lines, kind, text.

        topology: what one host composing these hosts' services would report — what fails startup,
        what fails requests, what to reconcile — before anyone builds it. All hosts when none is
        named. Exit code 2 when it would fail startup.
          --pairs                  One line per pair of hosts instead: which ones merge cleanly.
          -o, --output <file>      Also write the same as JSON to this file; what is printed and the
                                   exit code stay as they are.
          --modules [<module>...]  For a solution whose modules are there already: what this set of them
                                   lacks — a module whose types one uses, a service, an entity that only a
                                   module left out gives — and the smallest set that lacks nothing, as
                                   HOSTINGSTARTUPASSEMBLIES takes it. No name: the smallest set of each
                                   module. Reads the source as evaluate does and takes its input and
                                   inventory options (--no-inventory, --inventory, --include, …). Exit
                                   code 2 when the set lacks something.

        evaluate: how coupled and how cohesive the code is as it is laid out now — by project, folder,
        file and type, along the calls that run from where requests, messages and timers come in — and
        the cut of that tree with the most cohesive links. Takes an inventory first (every inventory
        option above applies, but -o and --compare), then reads the source. Exit code 0 the report is
        written, with the projects it could not read in its notes; 4 the command line or its input is
        wrong, an inventory is not complete, or no project could be read and nothing was measured.
          --inventory <file>       Use an inventory taken before instead of taking one.
          --no-inventory           No build and no probe: the entries are what the source says.
          --allow-partial-inventory  Measure though a host did not build or start.
          --no-restore             Do not restore before reading the source.
          --include-tests          Read the test projects too.
          --include <glob>         Read only the projects whose name or path matches. Repeatable.
          --exclude <glob>         Leave these projects out. Repeatable.
          --objective <o>          pareto (default): the cut with the most cohesive links; modularity
                                   or mq: the best acyclic cut by that measure.
          --format <md|json|html>  What to write. Repeatable. Default: md to standard output; md and
                                   json into a directory. html: one page, offline, the report inside.
          -o, --output <file|dir>  A file for one format, or a directory for evaluate.md,
                                   evaluate.json (and evaluate.html).
          --detail <d>             How far down the Markdown shows the forest: folders (default),
                                   files or types.
          --label <text>           Name this evaluation: a step of a migration.
          --compare <file|dir>     An earlier evaluate.json, or its directory: what changed since.
          --underused-below <s>    A reference is thin when the dependent names less than this share
                                   of the types of the dependency it can see: 0.1 (default) or 10%.
          --boundaries <file>      The declared boundaries (default .fusionmodules/boundaries.json, if
                                   there is one): what crosses a separation. modularize does not merge
                                   across them; check's level 'declared' keeps them.
          -v, --verbose            What the analysis does as it does it, on standard error.

        evaluate measures the structure of the code; topology checks whether hosts can merge.

        baseline create: the dependencies between the solution's modules as they are, written to
        .fusionmodules/baseline.json beside the solution, to commit. Takes evaluate's input and
        inventory options. Exit code 0 written; 4 the input is wrong.
          --level <l>              modules: each project with a ModuleBase and the libraries only it
                                   uses; projects; folders; declared (boundaries.json's modules); or a
                                   level's name as evaluate writes it. Default: the configuration's;
                                   without one, modules where there are two or more, else projects.
          --config <file>          The configuration (default .fusionmodules/check.json, if there is one).
          -o, --output <file>      Where to write the baseline (default .fusionmodules/baseline.json).

        check: the code against the baseline. Fails on a dependency that makes or grows a cycle, on a
        new dependency the configuration forbids, and on a measure past a threshold the configuration
        sets; lists every dependency added, where the code makes it, every library another module
        uses now (at the level modules; no failure), and the measures' deltas. Takes
        the input and inventory options the baseline was made with. Exit code 0 passed; 1 failed;
        4 the command line, the configuration or the baseline is wrong.
          --baseline <file>        The baseline (default .fusionmodules/baseline.json).
          --config <file>          The configuration (default .fusionmodules/check.json, if there is one).
          --format <md|json|sarif> What to write. Repeatable. Default: md to standard output; all three
                                   into a directory (check.md, check.json, check.sarif).
          -o, --output <file|dir>  A file for one format, or a directory.

        modularize: the modules the code could have — built from the features its entries serve — on a
        front of variants, from the code as it is to small modules; the way to one host first, then the
        steps to the variant chosen, each with what to check after it. Writes nothing into the solution.
        Takes evaluate's input and options (but --objective, --detail, --compare, --include-tests and
        --underused-below: the tests are always read). Exit code 0 the report is written — "nothing to propose" and "the hosts
        will not merge" are lines of it; 4 the command line or its input is wrong.
          --host <project>         The host phase 1 proposes join into (default: a proposed name).
          --variants <n>           How many points of the front the Markdown shows (default 6; the JSON
                                   has every variant).
          --ceiling <n|share>      The most types a module may hold (default 0.5: half the types).
          --floor <n>              A vertical under this many types is under the floor (default 3).
          --group-by <file|folder> How entries make features before merging (default file).
          --variant <id>           The variant to give the steps for (default: the first point of the
                                   front past the code as it is).
          --no-history             Do not read git's history (default: read, for reference).
          -o, --output <file|dir>  A file for one format, or a directory for modularize.md and
                                   modularize.json.
        """;

    private static async Task<int> Main(string[] args)
    {
        // A crash past every catch — a thread of a library's — says so in a line, not only by its exit code
        // (run-aspnetcore's and ms-sample's runs ended -1 with one line of output and no report).
        AppDomain.CurrentDomain.UnhandledException += (_, unhandled) =>
            Console.Error.WriteLine($"dotnet-modules: the process stops on an exception nothing caught: {unhandled.ExceptionObject}");
        try
        {
            return await RunAsync(args);
        }
        finally
        {
            await ProcessRunner.ShutdownCompilerAsync();
        }
    }

    private static async Task<int> RunAsync(string[] args)
    {
        ProcessRunner.Inherited = new HashSet<string>(System.Environment.GetEnvironmentVariables().Keys.Cast<string>(), StringComparer.OrdinalIgnoreCase);

        // MSBuildWorkspace's build host inherits these too: see ProcessRunner.OwnBuild.
        foreach (var (name, value) in ProcessRunner.OwnBuild)
        {
            System.Environment.SetEnvironmentVariable(name, value);
        }

        if (args.Length == 0 || IsHelp(args[0]))
        {
            Console.WriteLine(Usage);
            return args.Length == 0 ? 1 : 0;
        }

        if (args[0] is "--version")
        {
            Console.WriteLine(Version);
            return 0;
        }

        Console.OutputEncoding = System.Text.Encoding.UTF8;
        try
        {
            return args[0] switch
            {
                "inventory" => await InventoryAsync(Parse(args[1..])),
                "compare" => await CompareAsync(ParseCompare(args[1..])),
                "topology" => await TopologyAsync(ParseTopology(args[1..])),
                "convert" => await ConvertAsync(ParseConvert(args[1..])),
                "join" => await JoinAsync(ParseJoin(args[1..])),
                "markers" => MarkersCommand(args[1..]),
                "evaluate" => await EvaluateAsync(ParseEvaluate(args[1..])),
                "modularize" => await ModularizeAsync(ParseModularize(args[1..])),
                "baseline" => await BaselineAsync(ParseCheck(args[1..], baseline: true)),
                "check" => await CheckAsync(ParseCheck(args[1..], baseline: false)),
                _ => throw new UsageException($"Unknown command '{args[0]}'."),
            };
        }
        catch (UsageException exception)
        {
            await Console.Error.WriteLineAsync(exception.Message);
            await Console.Error.WriteLineAsync("Run 'dotnet modules --help' for the commands and their options.");
            return InputError(args);
        }
        catch (HelpRequested)
        {
            Console.WriteLine(Usage);
            return 0;
        }
        catch (Exception exception) when (exception is InventoryInputException or AnalysisException or Check.CheckInputException)
        {
            await Console.Error.WriteLineAsync(exception.Message);
            return InputError(args);
        }
    }

    /// <summary>An input error's exit code: convert's 1 says markers are left, so its input errors are 4, and those of join, evaluate and modularize with them; the other commands' are 1.</summary>
    private static int InputError(string[] args) => args.Length > 0 && args[0] is "convert" or "join" or "evaluate" or "modularize" or "baseline" or "check" ? 4 : 1;

    internal static string Version =>
        typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0] ?? "0.0.0";

    private static async Task<int> InventoryAsync(InventoryOptions options)
    {
        // Read first: a wrong path should not cost a build of the solution.
        var baseline = options.Compare is null ? null : await ReadAsync(options.Compare);

        if (options.Statements && !Microsoft.Build.Locator.MSBuildLocator.IsRegistered)
        {
            Microsoft.Build.Locator.MSBuildLocator.RegisterDefaults();
        }

        Action<string> log = options.Quiet ? _ => { } : message => Console.Error.WriteLine(message);
        var document = await new Inventory(options, log).RunAsync();
        var json = JsonSerializer.Serialize(document, JsonFormat.Options);
        if (options.Output is null)
        {
            await Console.Out.WriteLineAsync(json);
        }
        else
        {
            await File.WriteAllTextAsync(options.Output, json);
            log($"Wrote {options.Output}: {document.Deployment.Services.Count} deployment services, {document.Projects.Count} projects, {document.Hosts.Count} hosts, {document.Errors.Count} errors.");
        }

        if (baseline is null)
        {
            return 0;
        }

        // Beside the JSON, not into it, when the JSON goes to standard output.
        var comparison = Comparison.Compare(baseline, document);
        comparison.Write(options.Output is null ? Console.Error : Console.Out, options.Compare!, options.Output ?? "this inventory");
        return comparison.Same ? 0 : 2;
    }

    private static async Task<int> ConvertAsync(ConvertOptions options)
    {
        if (!Microsoft.Build.Locator.MSBuildLocator.IsRegistered)
        {
            Microsoft.Build.Locator.MSBuildLocator.RegisterDefaults();
        }

        Action<string> log = options.Inventory.Quiet ? _ => { } : message => Console.Error.WriteLine(message);
        ConvertReport report;
        int exitCode;
        try
        {
            (report, exitCode) = await new Converter(options, log).RunAsync();
        }
        catch (Exception exception) when (exception is not (OperationCanceledException or InventoryInputException))
        {
            // Whatever it was, nothing of convert's is on disk: the overlay is written last. Said, and the report written.
            report = new ConvertReport { Solution = options.Inventory.Path };
            report.Failures.Add($"internal: {exception.GetType().Name}: {exception.Message} — nothing written. Run convert again with --report <file>; if it fails the same way, report the exception with that file to FusionModules.");
            report.Notes.Add(exception.ToString());
            exitCode = 2;
        }

        await Converter.WriteAsync(report, new ShownPaths.Writer(Console.Out, report.Root), options.Report);

        // Where the time went, -q or not: on standard error, beside the report's own copy — after the report, not in it
        // (run-aspnetcore, mgms: "convert phases" between two services' sections, round 6, 3.3).
        await Console.Out.FlushAsync();
        await Console.Error.WriteLineAsync(PhasesLine("convert", report.Phases));
        return exitCode;
    }

    private static string PhasesLine(string command, IEnumerable<ConvertPhase> phases) =>
        $"{command} phases: " + string.Join("; ", phases.Select(phase => $"{phase.Name} {phase.Seconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)}s"));

    private static async Task<int> JoinAsync(JoinOptions options)
    {
        if (!Microsoft.Build.Locator.MSBuildLocator.IsRegistered)
        {
            Microsoft.Build.Locator.MSBuildLocator.RegisterDefaults();
        }

        Action<string> log = options.Inventory.Quiet ? _ => { } : message => Console.Error.WriteLine(message);
        var report = await new Joiner(options, log).RunAsync();
        var root = report.Solution.Length > 0 && File.Exists(report.Solution) ? Path.GetDirectoryName(Path.GetFullPath(report.Solution))! : report.Convert?.Root ?? string.Empty;
        await Joiner.WriteAsync(report, new ShownPaths.Writer(Console.Out, root), options.Report);
        await Console.Out.FlushAsync();
        if (report.Phases.Count > 0)
        {
            await Console.Error.WriteLineAsync(PhasesLine("join", report.Phases));
        }

        return report.ExitCode;
    }

    /// <summary><c>join</c>'s command line: its own options, the rest the inventory's.</summary>
    internal static JoinOptions ParseJoin(string[] args)
    {
        var options = new JoinOptions();
        var rest = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case var help when IsHelp(help): throw new HelpRequested();
                case "--host" when i + 1 < args.Length: options.Host = args[++i]; break;
                case "--host": throw new UsageException("--host takes the host's project, or a directory to make it in.");
                case "--report" when i + 1 < args.Length: options.Report = args[++i]; break;
                case "--verify-command" when i + 1 < args.Length: options.VerifyCommand = args[++i]; break;
                case "--dry-run": options.DryRun = true; break;
                case "--keep-contexts": options.KeepContexts = true; break;
                case "--setting" when i + 1 < args.Length && args[i + 1].IndexOf('=', StringComparison.Ordinal) > 0:
                    var setting = args[++i];
                    var equals = setting.IndexOf('=', StringComparison.Ordinal);
                    // A key as configuration reads it: Identity__Url, as an environment variable writes it, is Identity:Url.
                    options.Settings[setting[..equals].Trim().Replace("__", ":", StringComparison.Ordinal)] = setting[(equals + 1)..];
                    break;
                case "--setting": throw new UsageException("--setting takes key=value: the one value of a key in the host's settings (EventBus:SubscriptionClientName=eShop).");
                case "--accept":
                    options.Accept = true;
                    if (i + 1 < args.Length && Markers.IsJoins(args[i + 1])) options.AcceptKind = args[++i];
                    break;
                case "--subject" when i + 1 < args.Length && args[i + 1].Trim().Length > 0: options.AcceptSubject = args[++i].Trim(); break;
                case "--subject": throw new UsageException("--subject takes what the markers --accept decides are about: a pattern, * for any run of characters.");
                case "--why" when i + 1 < args.Length && args[i + 1].Trim().Length > 0: options.Why = args[++i].Trim(); break;
                case "--why": throw new UsageException("--why takes the reason of what --accept decides.");
                case "-o" or "--output" or "--compare" or "--statements" or "--static" or "--before" or "--verify":
                    throw new UsageException($"join does not take {args[i]}: it takes its inventories itself, and writes its report with --report.");
                default: rest.Add(args[i]); break;
            }
        }

        if (options.Host.Length == 0)
        {
            throw new UsageException("join needs --host <project>: the project the modules run in, made when it is not there.");
        }

        if (options.Why is not null && !options.Accept)
        {
            throw new UsageException("--why goes with --accept: it is the reason of what --accept decides.");
        }

        if (options.AcceptSubject is not null && !options.Accept)
        {
            throw new UsageException("--subject goes with --accept: it says which markers --accept decides.");
        }

        if (options.Accept && options.Why is null)
        {
            throw new UsageException("--accept needs --why <text>: the reason is what the next reader of the decision has.");
        }

        options.Inventory = Parse([.. rest]);
        return options;
    }

    /// <summary><c>dotnet modules markers</c>: read from disk, nothing built.</summary>
    private static int MarkersCommand(string[] args)
    {
        var (path, json) = ParseMarkers(args);
        var input = InputResolver.Resolve(path ?? Directory.GetCurrentDirectory());
        var markers = Markers.Read(input.Root);
        if (json)
        {
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(markers, JsonFormat.Options));
        }
        else
        {
            foreach (var marker in markers)
            {
                Console.WriteLine(ShownPaths.Line(marker.OneLine, input.Root, Environment.CurrentDirectory));
            }

            Console.WriteLine(markers.Count == 0 ? "No MODULE-JOIN marker." : $"{markers.Count} MODULE-JOIN marker(s): in each file, at each line, a comment says what to do; do it, and delete the comment.");
        }

        return 0;
    }

    /// <summary><c>markers</c>' command line: one path at most, and --json.</summary>
    internal static (string? Path, bool Json) ParseMarkers(string[] args)
    {
        if (args.Any(IsHelp))
        {
            throw new HelpRequested();
        }

        if (args.FirstOrDefault(arg => arg.StartsWith('-') && arg != "--json") is { } unknown)
        {
            throw new UsageException($"markers does not take {unknown}: only a path and --json.");
        }

        var paths = args.Where(arg => !arg.StartsWith('-')).ToList();
        return paths.Count > 1
            ? throw new UsageException("markers takes one path: a solution, a project or a directory.")
            : (paths.FirstOrDefault(), args.Contains("--json"));
    }

    internal static ConvertOptions ParseConvert(string[] args)
    {
        var options = new ConvertOptions();
        var rest = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--before" when i + 1 < args.Length: options.Before = args[++i]; break;
                case "--report" when i + 1 < args.Length: options.Report = args[++i]; break;
                case "--verify-command" when i + 1 < args.Length: options.VerifyCommand = args[++i]; break;
                case "--verify": options.Verify = true; break;
                case "--dry-run": options.DryRun = true; break;
                case "--keep-contexts": options.KeepContexts = true; break;
                case "-o" or "--output" or "--compare" or "--statements" or "--static":
                    // Inventory's options that convert would only ignore: its inventory is its own.
                    throw new UsageException($"convert does not take {args[i]}: it takes the inventory itself, with every statement's facts, and writes its report with --report.");
                default: rest.Add(args[i]); break;
            }
        }

        options.Inventory = Parse([.. rest]);
        return options;
    }

    private static async Task<int> CompareAsync(CompareOptions options)
    {
        var before = await ReadAsync(options.Before);
        var after = await ReadAsync(options.After);
        var comparison = options.Host is null
            ? Comparison.Compare(before, after)
            : Comparison.CompareMerged(before, options.Services, after, options.Host);
        comparison.Write(Console.Out, options.Before, options.After);
        return comparison.Same ? 0 : 2;
    }

    private static async Task<int> EvaluateAsync(EvaluateOptions options)
    {
        // Read first: a wrong path should not cost the analysis.
        var earlier = options.Compare is null ? null : await Evaluate.ReadAsync(options.Compare);
        var (log, verbose) = Logs(options);
        var analysis = await Analyzer.RunAsync(options, log, verbose);
        var document = Evaluate.Report(analysis, options);
        document.Comparison = earlier is null ? null : Evaluate.Compare(earlier, document);
        await Reports.WriteAsync(options.Formats, options.Output, Evaluate.FileName, document, writer => EvaluateWriter.Write(writer, document, options.Detail), log);
        if (options.Output is not null && document.Summary is { } summary)
        {
            // The report went to files: its summary on the console, what to read first without opening them.
            SummaryWriter.Console(Console.Out, summary);
        }

        return 0;
    }

    private static async Task<int> ModularizeAsync(Modularize.ModularizeOptions options)
    {
        var (log, verbose) = Logs(options.Analysis);
        var analysis = await Analyzer.RunAsync(options.Analysis, log, verbose);
        var document = await Modularize.Modularizer.RunAsync(analysis, options, log, CancellationToken.None);
        await Reports.WriteAsync(options.Analysis.Formats, options.Analysis.Output, Modularize.Modularizer.FileName, document, writer => Modularize.ModularizeWriter.Write(writer, document), log);
        if (options.Analysis.Output is not null && document.Summary is { } summary)
        {
            SummaryWriter.Console(Console.Out, summary);
        }

        return 0;
    }

    /// <summary>baseline create's and check's options: their own, then evaluate's input and inventory options.</summary>
    internal static Check.CheckOptions ParseCheck(string[] args, bool baseline)
    {
        if (baseline && (args.Length == 0 || args[0] != "create"))
        {
            throw new UsageException("baseline takes one subcommand: baseline create [path] [options].");
        }

        var options = new Check.CheckOptions();
        var rest = new List<string>();
        for (var i = baseline ? 1 : 0; i < args.Length; i++)
        {
            var argument = args[i];
            string Value() => NextValue(args, ref i);
            switch (argument)
            {
                case "--level" when baseline: options.Level = Value(); break;
                case "--config": options.Config = Value(); break;
                case "--baseline" when !baseline: options.Baseline = Value(); break;
                case "--format" when !baseline: options.Formats.Add(OneOf(argument, Value(), "md", "json", "sarif")); break;
                case "-o" or "--output": options.Output = Value(); break;
                case "--objective" or "--detail" or "--compare" or "--label" or "--underused-below" or "--format" or "--level" or "--baseline":
                    throw new UsageException($"{argument} is not {(baseline ? "baseline create" : "check")}'s.");
                default: rest.Add(argument); break;
            }
        }

        options.Analysis = ParseEvaluate([.. rest]);
        if (!baseline && options.Output is { } output && Path.GetExtension(output) is ".md" or ".json" or ".sarif" && options.Formats.Count > 1)
        {
            throw new UsageException($"{output} is one file: give one --format, or a directory.");
        }

        return options;
    }

    private static async Task<int> BaselineAsync(Check.CheckOptions options)
    {
        var input = options.Analysis.Inventory.Path;
        var config = await Check.Checker.ReadConfigAsync(options.Config, input);
        var (log, verbose) = Logs(options.Analysis);
        var analysis = await Analyzer.RunAsync(options.Analysis, log, verbose);
        var snapshot = Check.Snapshot.Of(analysis, options.Level ?? config.Level ?? Check.Snapshot.DefaultLevel(analysis), Propagation.Of(analysis.Graph, analysis.Reach)?.Cost);
        var baseline = snapshot.Baseline(Version, analysis.Commit, InventoryMode(options.Analysis));
        var file = options.Output ?? Path.Combine(Check.Checker.Folder(input), Check.Checker.BaselineFile);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        await File.WriteAllTextAsync(file, JsonSerializer.Serialize(baseline, JsonFormat.Options).Replace("\r\n", "\n", StringComparison.Ordinal) + "\n");
        Console.WriteLine($"Baseline written to {file}: {baseline.Level}, {baseline.Modules.Count} modules, {baseline.Dependencies.Count} dependencies, {baseline.Cycles.Count} cycle(s).");
        if (baseline.Level == Check.Snapshot.ModulesLevel && NotCompared(analysis) is { Count: > 0 } rest)
        {
            Console.WriteLine($"In no module, and not compared: {string.Join(", ", rest)}. --level projects compares every project.");
        }

        return 0;
    }

    /// <summary>The projects with code that are part of no module and shared by none: hosts, services with no module yet, clients.</summary>
    private static List<string> NotCompared(Analysis analysis)
    {
        var withCode = analysis.Forest.LeafOf.Keys.Select(node => analysis.Graph[node].Project).ToHashSet(StringComparer.Ordinal);
        return [.. analysis.Composition!.Projects.Values.Where(p => p.Role is ProjectRole.Host or ProjectRole.Outside && withCode.Contains(p.Name)).Select(p => p.Name)];
    }

    private static async Task<int> CheckAsync(Check.CheckOptions options)
    {
        // Read first: a wrong configuration or a missing baseline should not cost the analysis.
        var input = options.Analysis.Inventory.Path;
        var config = await Check.Checker.ReadConfigAsync(options.Config, input);
        var baseline = await Check.Checker.ReadBaselineAsync(options.Baseline, input);
        var mode = InventoryMode(options.Analysis);
        if (baseline.Inventory != mode)
        {
            throw new Check.CheckInputException($"The baseline was made with the inventory '{baseline.Inventory}' and this run's is '{mode}': abstract calls resolve otherwise, and the dependencies would differ for it. Run check as the baseline was made ({(baseline.Inventory == "none" ? "--no-inventory" : baseline.Inventory == "file" ? "--inventory <file>" : "without --no-inventory")}), or make the baseline again.");
        }

        var (log, verbose) = Logs(options.Analysis);
        var analysis = await Analyzer.RunAsync(options.Analysis, log, verbose);
        var snapshot = Check.Snapshot.Of(analysis, baseline.Level, Propagation.Of(analysis.Graph, analysis.Reach)?.Cost);
        var report = Check.Checker.Compare(snapshot, baseline, Check.Checker.WithSeparations(config, analysis.Boundaries, snapshot.Level), Version, analysis.Commit);
        await WriteCheckAsync(options, report);
        return report.Passed ? 0 : 1;
    }

    private static string InventoryMode(EvaluateOptions options) => options.NoInventory ? "none" : options.InventoryFile is not null ? "file" : "probe";

    private static async Task WriteCheckAsync(Check.CheckOptions options, Check.CheckReport report)
    {
        string Text(string format)
        {
            if (format == "json")
            {
                return JsonSerializer.Serialize(report, JsonFormat.Options) + "\n";
            }

            if (format == "sarif")
            {
                return Check.CheckWriters.Sarif(report);
            }

            using var writer = new StringWriter();
            Check.CheckWriters.Markdown(writer, report);
            return writer.ToString();
        }

        if (options.Output is null)
        {
            Console.Write(Text(options.Formats.FirstOrDefault() ?? "md"));
            return;
        }

        var extension = Path.GetExtension(options.Output).TrimStart('.');
        if (extension is "md" or "json" or "sarif")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(options.Output))!);
            await File.WriteAllTextAsync(options.Output, Text(options.Formats.FirstOrDefault() ?? extension));
        }
        else
        {
            Directory.CreateDirectory(options.Output);
            foreach (var format in options.Formats.Count > 0 ? options.Formats.Distinct(StringComparer.Ordinal) : ["md", "json", "sarif"])
            {
                await File.WriteAllTextAsync(Path.Combine(options.Output, $"check.{format}"), Text(format));
            }
        }

        // The report went to files: the verdict and the findings on the console.
        Console.WriteLine($"Architecture check {(report.Passed ? "passed" : "failed")}: {report.Findings.Count(f => f.Severity == "error")} error(s), {report.Findings.Count(f => f.Severity == "warning")} warning(s), {report.Added.Count} dependencies added.");
        foreach (var finding in report.Findings)
        {
            Console.WriteLine($"  {finding.Severity}: {finding.Text}");
        }
    }

    /// <summary>modularize's options: its own, then evaluate's — but those that choose evaluate's own report.</summary>
    internal static Modularize.ModularizeOptions ParseModularize(string[] args)
    {
        var options = new Modularize.ModularizeOptions();
        var construction = options.Construction;
        var rest = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            var argument = args[i];
            string Value() => NextValue(args, ref i);
            switch (argument)
            {
                case "--host": options.Host = Value(); break;
                case "--variants": options.Variants = Count(argument, Value(), least: 1); break;
                case "--ceiling":
                    var ceiling = Value();
                    construction = ceiling.Contains('.', StringComparison.Ordinal) || ceiling.EndsWith('%')
                        ? construction with { Ceiling = null, CeilingShare = Share(argument, ceiling) }
                        : construction with { Ceiling = Count(argument, ceiling, least: 1) };
                    break;
                case "--floor": construction = construction with { Floor = Count(argument, Value(), least: 1) }; break;
                case "--group-by": construction = construction with { GroupBy = OneOf(argument, Value(), "file", "folder") }; break;
                case "--variant": options.Variant = Value(); break;
                case "--no-history": options.NoHistory = true; break;
                case "--objective" or "--detail" or "--compare" or "--include-tests" or "--underused-below":
                    throw new UsageException($"{argument} is evaluate's: modularize does not take it.");
                default: rest.Add(argument); break;
            }
        }

        options.Construction = construction;
        // The tests are read as evaluate reads them for its radius, apart from the code: a test project is no program and no module.
        options.Analysis = ParseEvaluate([.. rest]);
        return options;
    }

    /// <summary>A whole number of at least <paramref name="least"/>.</summary>
    private static int Count(string argument, string value, int least) =>
        int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number) && number >= least
            ? number
            : throw new UsageException($"{argument} expects a whole number of at least {least}, not '{value}'.");

    private static (Action<string> Log, Action<string> Verbose) Logs(EvaluateOptions options) =>
        (options.Inventory.Quiet ? _ => { } : message => Console.Error.WriteLine(message),
         options.Verbose ? message => Console.Error.WriteLine(message) : _ => { });

    private static async Task<int> TopologyAsync(TopologyOptions options)
    {
        if (options.Modules is { } modules)
        {
            var (log, verbose) = Logs(options.Analysis);
            var sets = ModuleSets.Of(await Analyzer.RunAsync(options.Analysis, log, verbose), modules);
            ModuleSets.Write(Console.Out, sets);
            if (options.Output is not null)
            {
                sets.Inventory = options.Analysis.InventoryFile is { } file ? Path.GetFullPath(file) : null;
                var output = Path.GetFullPath(options.Output);
                Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                await File.WriteAllTextAsync(output, sets.Serialize());
            }

            return sets.Lacks ? 2 : 0;
        }

        var inventory = await ReadAsync(options.Inventory);
        if (options.Pairs)
        {
            var pairs = Topology.Pairs(inventory, options.Hosts).ToList();
            foreach (var pair in pairs)
            {
                Console.WriteLine(pair.Line);
            }

            if (options.Output is not null)
            {
                await TopologyDocument.WriteAsync(options.Output, TopologyDocument.OfPairs(options.Inventory, pairs));
            }

            return 0;
        }

        var report = Topology.Preview(inventory, options.Hosts);
        report.Write(Console.Out);
        if (options.Output is not null)
        {
            await TopologyDocument.WriteAsync(options.Output, TopologyDocument.Of(options.Inventory, report));
        }

        return report.FailsStartup ? 2 : 0;
    }

    /// <summary>An inventory document, or an input error that says what is wrong with the file.</summary>
    internal static async Task<InventoryDocument> ReadAsync(string path)
    {
        if (!File.Exists(path))
        {
            throw new InventoryInputException($"No inventory at {path}.");
        }

        try
        {
            await using var stream = File.OpenRead(path);
            return await JsonSerializer.DeserializeAsync<InventoryDocument>(stream, JsonFormat.Options) is { Tool.Length: > 0 } document
                ? document
                : throw new InventoryInputException($"{path} is not an inventory: take one with `dotnet modules inventory -o {System.IO.Path.GetFileName(path)}`.");
        }
        catch (JsonException exception)
        {
            throw new InventoryInputException($"{path} is not an inventory: {exception.Message}");
        }
    }

    /// <summary>What evaluate's options are: its own, the analysis', and what is left is the inventory's — its path and how its hosts are built and probed.</summary>
    internal static EvaluateOptions ParseEvaluate(string[] args)
    {
        var options = new EvaluateOptions();
        var inventory = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            var argument = args[i];
            string Value() => NextValue(args, ref i);
            switch (argument)
            {
                case "--objective": options.Objective = OneOf(argument, Value(), "pareto", "modularity", "mq"); break;
                case "--detail": options.Detail = OneOf(argument, Value(), "folders", "files", "types"); break;
                case "--label": options.Label = Value(); break;
                case "--compare": options.Compare = Value(); break;
                case "--boundaries": options.Boundaries = Value(); break;
                case "--underused-below": options.UnderusedBelow = Share(argument, Value()); break;
                case "--inventory": options.InventoryFile = Value(); break;
                case "--no-inventory": options.NoInventory = true; break;
                case "--allow-partial-inventory": options.AllowPartialInventory = true; break;
                case "--no-restore": options.NoRestore = true; break;
                case "--include-tests": options.IncludeTests = true; break;
                case "--include": options.Include.Add(Value()); break;
                case "--exclude": options.Exclude.Add(Value()); break;
                case "--format": options.Formats.Add(OneOf(argument, Value(), "md", "json", "html")); break;
                case "-o" or "--output": options.Output = Value(); break;
                case "-v" or "--verbose": options.Verbose = true; break;
                default: inventory.Add(argument); break;
            }
        }

        options.Inventory = Parse([.. inventory]);
        if (options.InventoryFile is not null && options.NoInventory)
        {
            throw new UsageException("--inventory and --no-inventory exclude each other.");
        }

        Reports.Check(options.Formats, options.Output);
        return options;
    }

    /// <summary>A share, as a fraction (0.1) or in percent (10%): above 0 and at most 1.</summary>
    private static double Share(string argument, string value)
    {
        var percent = value.EndsWith('%');
        return double.TryParse(percent ? value[..^1] : value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number) &&
            (percent ? number / 100 : number) is > 0 and <= 1 and var share
            ? share
            : throw new UsageException($"{argument} expects a share above 0 and at most 1 (0.1, or 10%), not '{value}'.");
    }

    /// <summary>The value of the option at <paramref name="i"/>: the argument after it, which the index moves to.</summary>
    private static string NextValue(string[] args, ref int i) =>
        i + 1 < args.Length ? args[++i] : throw new UsageException($"{args[i]} needs a value.");

    private static string OneOf(string argument, string value, params string[] allowed) =>
        allowed.Contains(value, StringComparer.Ordinal) ? value : throw new UsageException($"{argument} expects {string.Join(", ", allowed[..^1])} or {allowed[^1]}, not '{value}'.");

    internal static CompareOptions ParseCompare(string[] args)
    {
        var (files, flags) = Split(args, "--merged");
        var merged = flags.GetValueOrDefault("--merged");
        if (files.Count != 2 || merged is { Count: < 2 })
        {
            throw new UsageException("compare expects two inventories, and after --merged a host and the services it took in.");
        }

        return new CompareOptions(files[0], files[1], merged?[0], merged is null ? [] : merged[1..]);
    }

    internal static TopologyOptions ParseTopology(string[] args)
    {
        if (args.Contains("--modules"))
        {
            return ParseTopologyOfModules(args);
        }

        var (names, flags) = Split(args, "--pairs", "-o", "--output");
        if (flags.ContainsKey("-o") && flags.ContainsKey("--output"))
        {
            throw new UsageException("topology takes one -o (--output).");
        }

        var output = flags.GetValueOrDefault("-o") ?? flags.GetValueOrDefault("--output");
        if (names.Count == 0 || flags.GetValueOrDefault("--pairs") is { Count: > 0 } || output is { Count: not 1 })
        {
            throw new UsageException("topology expects an inventory, then the services to compose, then --pairs if wanted and -o with a file if wanted.");
        }

        return new TopologyOptions(names[0], names[1..], flags.ContainsKey("--pairs"), output?[0]);
    }

    /// <summary>topology --modules: the names up to the next option, separated by spaces, commas or, as in HOSTINGSTARTUPASSEMBLIES, semicolons; the rest is evaluate's input.</summary>
    private static TopologyOptions ParseTopologyOfModules(string[] args)
    {
        var modules = new List<string>();
        var rest = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--modules":
                    while (i + 1 < args.Length && !args[i + 1].StartsWith('-'))
                    {
                        modules.AddRange(args[++i].Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                    }

                    break;
                case "--pairs":
                    throw new UsageException("--pairs compares hosts, and --modules chooses modules: topology takes one of them.");
                case "--objective" or "--detail" or "--label" or "--compare" or "--boundaries" or "--underused-below" or "--format" or "--include-tests":
                    throw new UsageException($"{args[i]} is evaluate's: topology --modules does not take it.");
                default: rest.Add(args[i]); break;
            }
        }

        var analysis = ParseEvaluate([.. rest]);
        if (analysis.Inventory.Path is { } path && path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            // The inventory by its place, as topology takes it without --modules.
            if (analysis.InventoryFile is not null || analysis.NoInventory)
            {
                throw new UsageException("topology --modules takes one inventory, or none with --no-inventory.");
            }

            analysis.InventoryFile = path;
            analysis.Inventory.Path = new InventoryOptions().Path;
        }

        return new TopologyOptions(analysis.InventoryFile ?? "", [], Pairs: false, analysis.Output) { Modules = modules, Analysis = analysis };
    }

    /// <summary>The arguments before the first flag, and each flag's own: the arguments up to the next flag.</summary>
    private static (List<string> Positionals, Dictionary<string, List<string>> Flags) Split(string[] args, params string[] known)
    {
        var positionals = new List<string>();
        var flags = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var current = positionals;
        foreach (var argument in args)
        {
            if (IsHelp(argument))
            {
                throw new HelpRequested();
            }

            if (argument.StartsWith('-'))
            {
                current = known.Contains(argument) && !flags.ContainsKey(argument)
                    ? flags[argument] = []
                    : throw new UsageException($"Unknown argument '{argument}'.");
            }
            else
            {
                current.Add(argument);
            }
        }

        return (positionals, flags);
    }

    internal static InventoryOptions Parse(string[] args)
    {
        var options = new InventoryOptions();
        var pathSet = false;
        for (var i = 0; i < args.Length; i++)
        {
            var argument = args[i];
            string Value()
            {
                if (i + 1 >= args.Length)
                {
                    throw new UsageException($"{argument} needs a value.");
                }

                return args[++i];
            }

            switch (argument)
            {
                case var help when IsHelp(help): throw new HelpRequested();
                case "-o" or "--output": options.Output = Value(); break;
                case "--static": options.Static = true; break;
                case "--timeout":
                    var seconds = Value();
                    options.ProbeTimeout = double.TryParse(seconds, NumberStyles.Float, CultureInfo.InvariantCulture, out var timeout) && timeout > 0 && timeout <= int.MaxValue / 1000
                        ? TimeSpan.FromSeconds(timeout)
                        : throw new UsageException($"--timeout expects a positive number of seconds, not '{seconds}'.");
                    break;
                case "-c" or "--configuration": options.Configuration = Value(); break;
                case "-f" or "--framework": options.Framework = Value(); break;
                case "--environment": options.EnvironmentName = Value(); break;
                case "--launch-profile": options.LaunchProfile = Value(); break;
                case "--compose-file": options.ComposeFiles.Add(Value()); break;
                case "--no-docker": options.UseDockerCli = false; break;
                case "--all-services": options.AllServices = true; break;
                case "--statements": options.Statements = true; break;
                case "--work-dir": options.WorkDirectory = Value(); break;
                case "--parallel":
                    var count = Value();
                    options.Parallelism = int.TryParse(count, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parallelism) && parallelism >= 1
                        ? parallelism
                        : throw new UsageException($"--parallel expects a whole number of at least 1, not '{count}'.");
                    break;
                case "-q" or "--quiet": options.Quiet = true; break;
                case "--no-cache": options.NoCache = true; break;
                case "--compare": options.Compare = Value(); break;
                case "--env":
                    var pair = Value();
                    var equals = pair.IndexOf('=');
                    if (equals <= 0)
                    {
                        throw new UsageException($"--env expects NAME=VALUE, not '{pair}'.");
                    }

                    var key = pair[..equals];
                    var colon = key.IndexOf(':');
                    if (colon > 0 && colon < key.Length - 1)
                    {
                        // host:NAME=VALUE, for one host; decided against the hosts once they are known.
                        options.ScopedEnvironment.Add((key[..colon], key[(colon + 1)..], pair[(equals + 1)..]));
                    }
                    else
                    {
                        options.Environment[key] = pair[(equals + 1)..];
                    }

                    break;
                default:
                    if (argument.StartsWith('-') || pathSet)
                    {
                        throw new UsageException($"Unknown argument '{argument}'.");
                    }

                    options.Path = argument;
                    pathSet = true;
                    break;
            }
        }

        return options;
    }

    private sealed class HelpRequested : Exception;

    /// <summary>The three ways to ask for help, as <c>dotnet</c> takes them: at the top and in every command.</summary>
    private static bool IsHelp(string argument) => argument is "-?" or "-h" or "--help";

    /// <summary>A command line the tool does not take: its message, and where the usage is. Never an error of the run itself.</summary>
    internal sealed class UsageException(string message) : Exception(message);
}
