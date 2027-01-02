using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FusionModules.Tool.Probe;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FusionModules.Tool;

/// <summary><c>dotnet modules join</c>: the host, and the inventory's options, which convert takes before and after.</summary>
internal sealed class JoinOptions
{
    public InventoryOptions Inventory { get; set; } = new();

    /// <summary>--host: the project the modules are joined in; made when it is not there.</summary>
    public string Host { get; set; } = "";

    /// <summary>--keep-contexts: the services' DbContexts as they are — no MOD0016, no merge.</summary>
    public bool KeepContexts { get; set; }

    /// <summary>--dry-run: everything but the writing.</summary>
    public bool DryRun { get; set; }

    /// <summary>--report: the report as JSON, here.</summary>
    public string? Report { get; set; }

    /// <summary>The whole report in the console, not the short one.</summary>
    public bool Details { get; set; }

    /// <summary>A command run in a copy with the result before it is written (dotnet test …): not exit 0, nothing is written.</summary>
    public string? VerifyCommand { get; set; }

    /// <summary>
    /// --setting key=value, repeatable: the one value of a key in one process — the host's settings get it, and the
    /// modules' values of it are no conflict. eShop's redo: seven keys of two values each, 23 places edited by hand.
    /// </summary>
    public Dictionary<string, string> Settings { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>--accept: the markers this run would write go into .fusionmodules/join-decisions.json, decided.</summary>
    public bool Accept { get; set; }

    /// <summary>--accept join-…: the markers of this kind only.</summary>
    public string? AcceptKind { get; set; }

    /// <summary>--subject: the markers about what matches only — one of a kind, not all of it.</summary>
    public string? AcceptSubject { get; set; }

    /// <summary>--why: why what --accept takes is so.</summary>
    public string? Why { get; set; }
}

/// <summary>
/// One thing join stopped on or names, at its place when it has one: what an AI or a person fixes
/// before running join again. A problem without a place is a defect of join's, not of the code.
/// </summary>
internal sealed record Problem(string Stage, string? File, int? Line, int? Column, string Code, string Message, string Do)
{
    /// <summary>
    /// <c>file(line,column): join stage: message Do: instruction</c> — what, where, why, and the one
    /// thing to do; the place relative to the solution. One line whatever of the code it quotes: ClassifiedAds'
    /// builder is a chain of calls over nine.
    /// </summary>
    public string OneLine => string.Join(' ', ((File is null
        ? $"join {Stage}: {Message}"
        : $"{File}({(Line ?? 1).ToString(CultureInfo.InvariantCulture)},{(Column ?? 1).ToString(CultureInfo.InvariantCulture)}): join {Stage}: {Message}") + $" Do: {Do}").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
}

/// <summary>What join did, or why it did not: the JSON of --report, and what the output says.</summary>
internal sealed class JoinReport
{
    public string Solution { get; set; } = "";

    /// <summary>The host project, relative to the solution.</summary>
    public string Host { get; set; } = "";

    public bool HostCreated { get; set; }

    /// <summary>The services joined in the host, each a module of its own project.</summary>
    public List<string> Modules { get; set; } = [];

    public bool Written { get; set; }

    /// <summary>The files join changes, relative to the solution: written unless a step failed or --dry-run.</summary>
    public List<string> Changed { get; set; } = [];

    /// <summary>The files join deletes, relative to the solution.</summary>
    public List<string> Deleted { get; set; } = [];

    public List<Problem> Problems { get; set; } = [];

    /// <summary>What the host composes otherwise than the services did, after convert.</summary>
    public List<string> Differences { get; set; } = [];

    /// <summary>What the owner is to know: what the host does otherwise, what join left as it was and why.</summary>
    public List<string> Notes { get; set; } = [];

    /// <summary>What join did, statement by statement and project by project: nothing in it asks for a look.</summary>
    public List<string> Steps { get; set; } = [];

    /// <summary>join's MODULE-JOIN markers in the solution once it is done: what the host composes otherwise, at its places.</summary>
    public List<MarkerRecord> Markers { get; set; } = [];

    /// <summary>What join found and the owner has decided (.fusionmodules/join-decisions.json): no marker, no exit code 1.</summary>
    public List<JoinDecision> Decided { get; set; } = [];

    /// <summary>The folders of the host and of its modules, relative, each with its slash: what of <see cref="Notes"/> is in them is the host's.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public List<string> HostFolders { get; set; } = [];

    /// <summary>convert's report, when join ran it.</summary>
    public ConvertReport? Convert { get; set; }

    /// <summary>convert's exit code, when join ran it: not 0, it is join's, and convert's report is printed whole.</summary>
    public int? ConvertExitCode { get; set; }

    public int ExitCode { get; set; }

    /// <summary>Where the run's time went, stage by stage; convert's own stages are in its report.</summary>
    public List<ConvertPhase> Phases { get; set; } = [];

    /// <summary>What the run verified and what it did not; null when the command line was wrong.</summary>
    public VerificationReport? Verification { get; set; }
}

/// <summary>
/// The services of a solution, converted, joined in one host: convert first, in this process; then
/// join's own changes, held in an overlay; the result built and its host probed in a copy of the
/// sources, and compared with what the services composed after convert. convert's result is held in
/// the same overlay. Written once, at the end, only when that held; on any failure, or any exception,
/// nothing is written, convert's result neither.
/// </summary>
internal sealed partial class Joiner(JoinOptions options, Action<string> log)
{
    /// <summary>Test only: the stage at which a run throws, to show that a failure in the middle writes nothing.</summary>
    internal const string FaultVariable = "FUSION_MODULES_JOIN_TEST_FAULT";

    private const string Alias = "modules";

    private readonly JoinReport report = new();

    /// <summary>FusionModules' packages, brought to this tool's version for the run; put back when it writes nothing.</summary>
    private FusionPackages? fusionPackages;

    private string root = "";
    private SolutionCode? solutionCode;

    /// <summary>The solution's own declarations as the run has them; made once the root is known.</summary>
    private SolutionCode Code => solutionCode ??= new SolutionCode(root);

    private TestCode? testCode;

    /// <summary>Whether FusionModules' analyzers — the generator of ValidateModules — reach the modules, and so the host.</summary>
    private bool generator;

    /// <summary>Whether join makes the host on this run: its settings are join's to write (the gRPC modules' endpoints).</summary>
    private bool hostMade;

    /// <summary>Whether the host's program was written, in memory — a problem of a statement leaves it out, not the program.</summary>
    private bool hostProgramWritten;

    /// <summary>Tests: whether the host is join's to make on this run.</summary>
    internal bool HostMade { get => hostMade; set => hostMade = value; }

    /// <summary>Tests: a joiner over a solution's directory, its steps called one by one.</summary>
    internal static Joiner Over(string root, JoinOptions? options = null) => new(options ?? new JoinOptions(), _ => { }) { root = root };

    /// <summary>Tests: what the steps called so far said.</summary>
    internal JoinReport Report => report;

    public async Task<JoinReport> RunAsync(CancellationToken cancellationToken = default)
    {
        MsBuildProjects.For(options.Inventory.Configuration, InputResolver.Resolve(options.Inventory.Path).Root);
        var overlay = new Overlay();
        var directory = BuildLeftovers.DirectoryOf(options.Inventory.Path);
        var changedBefore = await BuildLeftovers.ChangedAsync(directory, cancellationToken);
        if (!options.DryRun && await Uncommitted.NoteAsync(directory, cancellationToken) is { } uncommitted)
        {
            log(uncommitted);
        }

        var ended = false;
        List<string> rewritten, raised;
        try
        {
            report.ExitCode = await JoinAsync(overlay, cancellationToken);
            ended = true;
        }
        catch (InventoryInputException exception)
        {
            // At what is wrong: --host's path as the command line gave it, else the solution (run-aspnetcore's .sln(1,1) for --host).
            Problem("input", exception.Place ?? (report.Solution.Length > 0 ? Relative(report.Solution) : options.Inventory.Path), exception.Message, "input", 1, doing: "Correct the command line or the solution as the message says, then run join again.");
            report.ExitCode = 4;
        }
        catch (NotWrittenException exception)
        {
            Problem("write", Relative(exception.File), exception.Why, "write", 1, doing: "Free the file, then run join again.");
            report.ExitCode = 2;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Whatever it was, nothing is on disk, convert's neither: the overlay is written last, or not at all.
            Problem("internal", report.Solution.Length > 0 ? Relative(report.Solution) : options.Inventory.Path, $"{exception.GetType().Name}: {exception.Message}", "exception", 1,
                doing: "Nothing was written. Run join again with --report <file>; if it fails the same way, report the exception with that file to FusionModules.");
            report.Notes.Add(exception.ToString());
            report.ExitCode = 2;
        }
        finally
        {
            Files.Overlay = null;

            // Nothing written: the host's program is the one on the disk, and so are the lines a note names.
            if (report.ExitCode == 2 && report.Host.Length > 0)
            {
                PlaceHostProgramNotes(Path.Combine(root, Path.GetDirectoryName(report.Host) ?? "", "Program.cs"));
            }

            // Nothing written is nothing changed: the packages' versions neither. A run that wrote and was stopped then has written.
            raised = fusionPackages?.Changed.ToList() ?? [];
            if (options.DryRun || !ended || report.ExitCode is not (0 or 1))
            {
                fusionPackages?.Undo();
            }

            fusionPackages?.Kept();

            // What its builds in the tree rewrote besides (eShop's ClientApp's protoc output, LF): as it was, stopped or not.
            rewritten = await BuildLeftovers.RestoreAsync(directory, changedBefore, overlay.Changed().Select(change => change.Path).Concat(overlay.Removed()).Concat(raised), CancellationToken.None);
        }

        // The projects whose package version was raised are join's changes too.
        if (report.ExitCode is 0 or 1)
        {
            report.Changed = [.. report.Changed.Union(raised.Select(Relative), StringComparer.OrdinalIgnoreCase)];
        }

        report.Written |= fusionPackages?.Changed.Count > 0;

        report.Verification = report.ExitCode == 4 ? null : Verification.Of(new VerifiedStages(builtCopy, startedHost, comparedHost, publishedHost), report.Differences, commandRun, differencesFail: false, decidedDifferences, decidedMarkers, openMarkers);

        foreach (var file in rewritten)
        {
            report.Notes.Add($"{(root.Length > 0 ? Relative(file) : file)}: rewritten by a build with other line endings only — restored from git");
        }

        return report;
    }

    private readonly System.Diagnostics.Stopwatch clock = new();

    /// <summary>The seconds since a stage last ended, and the next begins.</summary>
    private double Seconds()
    {
        var seconds = Math.Round(clock.Elapsed.TotalSeconds, 1);
        clock.Restart();
        return seconds;
    }

    /// <summary>The end of a stage: its time, and in the tests its fault.</summary>
    private void Phase(string stage, string? name = null)
    {
        report.Phases.Add(new ConvertPhase(name ?? stage, Seconds()));
        Fault(stage);
    }

    private async Task<int> JoinAsync(Overlay overlay, CancellationToken cancellationToken)
    {
        clock.Start();
        var input = InputResolver.Resolve(options.Inventory.Path);
        if (input.Solution is not { } solution)
        {
            throw new InventoryInputException("join takes a solution: the host is added to it. Name the .sln or .slnx.");
        }

        root = input.Root;
        // The host goes into the filter's solution too, and join proves its result in a copy of the folder.
        var whole = SolutionReader.FilteredSolution(solution) ?? solution;
        if (ProcessFacts.IsOutside(Path.GetRelativePath(root, whole)))
        {
            throw new InventoryInputException($"{Path.GetFileName(solution)} filters {Path.GetRelativePath(root, whole).Replace('\\', '/')}, outside its own folder: put the filter beside its solution, or give join the solution.");
        }

        report.Solution = solution;
        ReadDecisions();
        RememberContexts();
        var workDirectory = options.Inventory.WorkDirectory ?? Workspace.DefaultFor(solution);
        var workspace = new Workspace(workDirectory, options.Inventory.Configuration);
        var (hostPath, hostExists) = HostPath();
        report.Host = Relative(hostPath);
        hostMade = !hostExists;

        // 0. FusionModules at this tool's version: what convert and join write needs it.
        fusionPackages = await FusionPackages.BringAsync(root, await SolutionReader.ProjectsAsync(solution, cancellationToken), hostPath, Program.Version, options.Inventory.Configuration, FusionPackages.RestoreAsync, log, cancellationToken);
        report.Notes.AddRange(fusionPackages.Notes);
        overlay.ReadFromNow();

        // 1. What join builds builds as it is: the services, the host, and what references them (tests,
        // an AppHost). A project of none of them is not built (eShop's MAUI ClientApp); one that
        // references them and does not build as it is is left as it is (ms-sample's ContractTests and
        // its AppHost of a deprecated workload) — each a line.
        await ScopeAsync(solution, hostPath, cancellationToken);
        // From the current directory, as the headers are: MultiShop's "Building MultiShop.sln" ran from the repository's root.
        log($"Building {Path.GetRelativePath(Environment.CurrentDirectory, solution).Replace('\\', '/')}{(scope is null ? string.Empty : $" ({scope.Count.ToString(CultureInfo.InvariantCulture)} projects: the services, the host, and what references them)")}");
        if (!await BuildAsync(solution, root, null, workspace, "build", cancellationToken))
        {
            return 2;
        }

        Phase("build");

        var (converter, converted, convertCode) = await ConvertFirstAsync(solution, hostPath, hostExists, overlay, cancellationToken);
        if (convertCode != 0)
        {
            return convertCode;
        }

        var after = converter.InventoryAfter ?? throw new InvalidOperationException("convert returned 0 without an inventory after");
        PackageSequences.AddRange(converted.PackageSequences);
        Files.Overlay = overlay;
        Fault("convert");

        // The services join takes: each a module of its own project now. One with FusionModules and no
        // module is not joined, and a marker says so.
        var modules = Modules(after, hostPath);
        NotJoined(after, hostPath, converted);
        NotDeployed(after, hostPath);

        // 9. What a run before joined, by the code: the libraries with a module the host references; and
        // what they composed as services, kept in the solution beside the host when they were joined.
        var baselinePath = Path.Combine(Path.GetDirectoryName(hostPath)!, "Properties", "modules-before-join.json");
        var baseline = hostExists && File.Exists(baselinePath) ? await Program.ReadAsync(baselinePath) : null;
        var joinedBefore = hostExists ? JoinedModules(hostPath, after, baseline) : [];
        if (modules.Count == 0 && joinedBefore.Count == 0)
        {
            throw new InventoryInputException("No service of the solution has a module: convert took none. Nothing to join.");
        }

        var all = modules.Concat(joinedBefore).ToList();
        joining = all;
        report.Modules = [.. all.Select(module => module.Host.Service)];
        Files.Overlay = overlay;

        // join's markers of an earlier run out, in memory: written anew from what is found now.
        StripJoinMarkers();
        generator = FusionModulesReference(Path.GetDirectoryName(hostPath)!, all).Generator;

        var expected = Expected(after, baseline, joinedBefore, hostExists ? hostPath : null);
        if (joinedBefore.Count > 0 && baseline is null)
        {
            report.Notes.Add($"{Relative(baselinePath)} is not there: the modules joined before are checked for the host's start, not compared");
        }

        if (modules.Count > 0)
        {
            Files.Write(baselinePath, JsonSerializer.Serialize(expected, JsonFormat.Options) + "\n");
        }

        // The services whose programs move into the host; one without a Program.cs stays as it is.
        var movers = modules.Where(module => Files.Exists(Path.Combine(root, Path.GetDirectoryName(module.Project.Path) ?? "", "Program.cs"))).ToList();
        foreach (var (service, project) in modules.Except(movers))
        {
            report.Notes.Add($"{service.Service}: no Program.cs beside {project.Path}: it stays as it is");
        }

        // The host: made, or given — then it references each module and names it in its launch profile.
        if (hostExists)
        {
            ReferenceModules(hostPath, all);
            EmptyHostModule(hostPath);
        }
        else
        {
            MakeHost(hostPath, modules, programs: modules.Count - movers.Count);
        }

        LaunchProfile(hostPath, all);
        HostIntoSolution(solution, whole, hostPath, hostExists);

        // A module the solution's configuration does not build: the host would start without it
        // (simple-store's Checkout, <Build Project="false"/> in Debug — 59 markers, none naming it).
        if (!BuiltBySolution(solution, all, hostPath))
        {
            return 2;
        }

        // 4. The services' settings into the host's files; 5. their programs into the host's, and what
        // their registrations collide on once they are the modules' — all three in one run: a program's
        // problems are not left behind the settings' for the next round (progcoder's 03, 04, 05).
        var settled = Settings(hostPath, modules) & GrpcAddressesResolve(hostPath, all);
        var programmed = Programs(hostPath, movers);
        var stores = PackageStores(movers);
        var held = ProgramCollisions(movers, after, hostPath) && stores && settled && programmed &&
                   report.Problems.All(problem => problem.Stage != "deployment");

        // A statement's or a setting's problem stops the join, but not before the copy is built and probed:
        // what only those find comes in this run too. A host program join could not write,
        // or a problem of another stage, stops it here.
        if (!held && (!hostProgramWritten ||
                      report.Problems.Any(problem => problem.Stage is not ("program" or "settings" or "deployment"))))
        {
            return 2;
        }

        if (!held)
        {
            // Those of the programs and settings by their count, not every problem's so far: arcade's "9 problem(s)" stood over
            // ten lines, an apphost problem among them.
            report.Notes.Add($"{report.Problems.Count(problem => problem.Stage is "program" or "settings" or "deployment").ToString(System.Globalization.CultureInfo.InvariantCulture)} problem(s) of the programs and settings stop the join; the copy is built and probed all the same — without what they hold back — for what only the build and the start find: nothing is compared, nothing written");
        }

        // 3. Each service whose program moved a library now, and the wave no rule reports.
        var libraries = new List<string>();
        var keptPublic = new HashSet<string>(StringComparer.Ordinal);

        // The host's own wwwroot is at the root already (eShop's WebApp): a module's file of the same name is not.
        HostAtRoot(hostPath);
        foreach (var (_, project) in movers)
        {
            var projectPath = Path.Combine(root, project.Path);
            MakeLibrary(projectPath, project);
            keptPublic.UnionWith(Wave(projectPath, after));
            ProgramNamedByModule(projectPath);
            libraries.Add(Path.GetFullPath(projectPath));
        }

        HostServesBlazor(hostPath, [.. movers.Select(module => module.Project)]);

        // The services' contexts of one database, one context of the host (without --keep-contexts: convert took them apart).
        if (!options.KeepContexts)
        {
            MergeContexts(modules, hostPath);
        }

        // 7. What the solution needs to build and run with the host: its tests, its AppHost; the rest named.
        if (!Surroundings(hostPath, all, after))
        {
            return 2;
        }

        Phase("host", "the host and the modules");

        // FusionModules' rules over the result, their fixes applied until none is.
        if (libraries.Count > 0 && !await FixAsync(solution, overlay, workspace, libraries, hostPath, keptPublic, cancellationToken))
        {
            return 2;
        }

        Phase("fix", "rules and fixes");

        // Over the host's program as written: the fixes above change it after the programs' step — ms-sample's line said
        // Program.cs:70 for the call at 64.
        HttpsRedirection(Path.Combine(Path.GetDirectoryName(hostPath)!, "Program.cs"), all);

        // 8. Built and probed in a copy of the sources with join's changes; compared with the services after convert.
        if (await BuiltInACopyAsync(solution, overlay, workspace, workDirectory, libraries, hostPath, keptPublic, cancellationToken) is not { } copy)
        {
            return 2;
        }

        var copiedSolution = Path.Combine(copy, Path.GetRelativePath(root, solution));
        Phase("verify", "build, in the copy");
        builtCopy = true;
        DeclareMerge(expected);
        List<(HostInfo Host, ProjectInfo Project)> compared = [.. modules.Concat(joinedBefore.Where(_ => baseline is not null))];
        var composed = await CompareAsync(expected, compared, copiedSolution, copy, hostPath, cancellationToken);
        report.Phases.Add(new ConvertPhase("probe and compare the host", Seconds()));
        if (composed)
        {
            startedHost = true;
            comparedHost = held ? true : null;
        }
        else if (report.Problems.Any(problem => problem is { Stage: "verify", Code: "build" }))
        {
            builtCopy = false;
        }
        else
        {
            startedHost = false;
        }

        if (!composed || !held)
        {
            // Under the programs' and settings' problems, what the host composes otherwise is theirs as much as anyone's.
            report.Differences.Clear();
            return 2;
        }

        if (!await PublishAsync(hostPath, hostExists, copy, movers, workspace, cancellationToken))
        {
            return 2;
        }

        Phase("publish", "publish the host");

        HostsOwnSchemes(hostPath, all);
        EntryAssemblyUses(hostPath, all);
        ExceptionHandlers(hostPath, all);
        SigningKeys(hostPath, all);
        KeepContextsFrom(all.Select(module => module.Host));
        MergeIntoBaseline(baselinePath);

        MarkDifferences(modules, all, hostPath, baselinePath);

        await InTheTreesEndingsAsync(overlay, cancellationToken);
        report.Changed = [.. overlay.Changed().Select(change => Relative(change.Path))];
        report.Deleted = [.. overlay.Removed().Select(Relative)];
        await IgnoredAsync([.. overlay.Changed().Select(change => change.Path)], cancellationToken);
        if (options.VerifyCommand is { } command && !await CommandPassesAsync(command, solution, overlay, workDirectory, cancellationToken))
        {
            return 2;
        }

        Fault("write");
        cancellationToken.ThrowIfCancellationRequested();
        if (!options.DryRun)
        {
            var written = overlay.WriteToDisk();
            report.Written = written.Count > 0;
            converted.Written = converted.Changed.Count > 0;
            if (written.Count > 0)
            {
                log($"Wrote {written.Count} files.");

                // A line's place at a service's program join deleted is the line it wrote in the host's program: arcade's
                // "UseArcadeForwardedHeaders runs twice — at admin/Program.cs:32", a file no longer there.
                report.Notes = [.. report.Notes.Select(InWrittenHost)];
                report.Steps = [.. report.Steps.Select(InWrittenHost)];
            }
        }

        return report.Markers.Count > 0 ? 1 : 0;
    }

    /// <summary>2. convert, in this process: what it leaves to do is its report, its exit code join's.</summary>
    private async Task<(Converter Converter, ConvertReport Report, int ExitCode)> ConvertFirstAsync(string solution, string hostPath, bool hostExists, Overlay overlay, CancellationToken cancellationToken)
    {
        // convert's inventory before is of what was just built.
        options.Inventory.Built = BuiltHere(solution);

        // 2. convert, in this process: what it leaves to do is its report, its exit code join's.
        // Its result held in join's overlay: written with join's, or not at all — on join's 2 the tree is as it was.
        var convertOptions = new ConvertOptions { Inventory = options.Inventory, KeepContexts = options.KeepContexts, DryRun = options.DryRun, Into = overlay };
        if (hostExists)
        {
            convertOptions.Excluded.Add(Relative(hostPath));
        }

        var converter = new Converter(convertOptions, log);
        var (converted, convertCode) = await converter.RunAsync(cancellationToken);
        report.Convert = converted;
        report.ConvertExitCode = convertCode;
        report.Phases.Add(new ConvertPhase("convert", Seconds()));
        options.Inventory.Built = null;
        if (convertCode != 0)
        {
            // Its markers are convert's result, to do before join: written, as convert alone writes them.
            if (convertCode == 1 && !options.DryRun)
            {
                converted.Written = overlay.WriteToDisk().Count > 0;
                log($"Wrote {converted.Changed.Count} files (convert's).");
            }

            foreach (var failure in converted.Failures)
            {
                Problem("convert", Relative(solution), failure, "convert", 1, doing: "Do what convert's report above says at its places, then run join again.");
            }

            report.Notes.Add(convertCode == 1
                ? converted.Markers.Count == 0
                    ? "dotnet build stops at what convert wrote, as its report says above: fix it, and run join again"
                    : "convert left MODULE-JOIN markers: do what each says, delete it, and run join again"
                : "convert did not convert: nothing of join's was done");
        }

        return (converter, converted, convertCode);
    }

    /// <summary>What the host is compared with: the services as convert left them, and those joined before as they were then; <paramref name="hostPath"/>, a host that was there.</summary>
    private InventoryDocument Expected(InventoryDocument after, InventoryDocument? baseline, List<(HostInfo Host, ProjectInfo Project)> joinedBefore, string? hostPath)
    {
        var expected = after;
        foreach (var host in baseline?.Hosts.Where(host => joinedBefore.Any(joined => joined.Host.Service == host.Service) && after.Hosts.All(other => other.Service != host.Service)) ?? [])
        {
            expected.Hosts.Add(host);
        }

        // A host that was a service is compared with what it composed itself before join (eShop's WebApp:
        // its pages, schemes and registrations were 34 markers "which no service composed"): as the first
        // run found it, kept in the baseline; a later run's convert sees it joined already.
        // A host a run before made, or one that was no service then, is in no baseline: what a later run's convert
        // probes of it is the modules' composition, joined — never what the services composed (arcade, progcoder: its
        // /alive, /health, IBasketRepository taken for a service's, the rerun dropped their markers, arcade was 0).
        if (hostPath is not null && baseline?.Hosts.FirstOrDefault(host => SameProject(host.Project, hostPath)) is { } hostBefore)
        {
            expected.Hosts.RemoveAll(host => SameProject(host.Project, hostPath));
            expected.Hosts.Add(hostBefore);
        }
        else if (hostPath is not null && baseline is not null)
        {
            expected.Hosts.RemoveAll(host => SameProject(host.Project, hostPath));
        }

        return expected;
    }

    /// <summary>The host into the solution's file, and into the filter's.</summary>
    private void HostIntoSolution(string solution, string whole, string hostPath, bool hostExists)
    {
        // A host join made goes into the solution; so does a given one that is not in it — found at verify
        // otherwise, after a whole build and probe (run-aspnetcore, progcoder: "has no host", 215 s, 282 s).
        foreach (var file in new[] { whole, solution }.Distinct(StringComparer.Ordinal))
        {
            var solutionText = Files.ReadAllText(file);
            var withHost = file == whole ? SolutionFile.WithProject(solutionText, file, hostPath) : SolutionFile.WithProjectInFilter(solutionText, file, whole, hostPath);
            if (!string.Equals(withHost, solutionText, StringComparison.Ordinal))
            {
                Files.Write(file, withHost);
                if (hostExists)
                {
                    report.Steps.Add($"{Relative(file)}: {Relative(hostPath)} added — the host was not in the solution");
                }
            }
        }
    }

    /// <summary>The solution with join's changes, built in a copy of its sources: the copy's folder, or null with the errors as problems.</summary>
    private async Task<string?> BuiltInACopyAsync(string solution, Overlay overlay, Workspace workspace, string workDirectory, List<string> libraries, string hostPath, HashSet<string> keptPublic, CancellationToken cancellationToken)
    {
        var copy = SourceCopy.Make(root, Path.Combine(workDirectory, "join", Guid.NewGuid().ToString("N")), overlay);
        var copiedSolution = Path.Combine(copy, Path.GetRelativePath(root, solution));
        builtCopy = false;
        log("Building the joined solution, in a copy");
        if (!await BuildAsync(copiedSolution, copy, root, workspace, "verify", cancellationToken))
        {
            // MOD0011 over Razor pages only the build sees: fixed, and built again — once.
            var fromBuild = report.Problems.Where(problem => problem is { Stage: "verify", Code: "MOD0011", File: not null }).ToList();
            if (fromBuild.Count == 0 || fromBuild.Count != report.Problems.Count(problem => problem.Stage == "verify") || libraries.Count == 0)
            {
                return null;
            }

            report.Problems.RemoveAll(fromBuild.Contains);
            if (!await FixAsync(solution, overlay, workspace, libraries, hostPath, keptPublic, cancellationToken, fromBuild))
            {
                return null;
            }

            copy = SourceCopy.Make(root, Path.Combine(workDirectory, "join", Guid.NewGuid().ToString("N")), overlay);
            copiedSolution = Path.Combine(copy, Path.GetRelativePath(root, solution));
            if (!await BuildAsync(copiedSolution, copy, root, workspace, "verify", cancellationToken))
            {
                return null;
            }
        }


        return copy;
    }

    /// <summary>What the host composes otherwise: a marker at each place, written with the rest — exit code 1. So is a service join did not take, or did not compare: not silently (MultiShop's Images and Payment).</summary>
    private void MarkDifferences(List<(HostInfo Host, ProjectInfo Project)> modules, List<(HostInfo Host, ProjectInfo Project)> all, string hostPath, string baselinePath)
    {
        // A place in the host's program a marker names: its line once the fix loop is done, and once the markers are in.
        // The markers the owner has decided are none.
        var hostProgramPath = Path.Combine(Path.GetDirectoryName(hostPath)!, "Program.cs");
        var cards = Undecided([.. DifferenceCards(report.Differences, all, hostPath), .. LeftOut], joinsNow: modules.Count > 0);
        openMarkers = [.. cards.Where(LeftOut.Contains).Select(card => card.Kind)];
        foreach (var card in cards)
        {
            card.Title = HostPlaces(card.Title, hostProgramPath, (file, line) => Markers.LineToken(file, line));
        }

        var hostBeforeMarkers = Files.Exists(hostProgramPath) ? Files.ReadAllLines(hostProgramPath) : [];
        if (cards.Count > 0)
        {
            Markers.Insert(root, cards);
        }

        var hostLines = Markers.LineMap(hostBeforeMarkers, Files.Exists(hostProgramPath) ? Files.ReadAllLines(hostProgramPath) : []);

        PlaceHostProgramNotes(hostProgramPath);

        report.Markers = [.. Markers.Read(root).Where(marker => Markers.IsJoins(marker.Kind))];

        // Where each service's default scheme was made, as this run read it before deleting its program: kept in the baseline,
        // so that a later run's default-scheme marker names that place too, word for word (eShop's rerun).
        if (modules.Count > 0 && modules.Any(module => module.Host.DefaultSchemeOrigin is not null))
        {
            var kept = JsonSerializer.Deserialize<InventoryDocument>(Files.ReadAllText(baselinePath), JsonFormat.Options)!;
            foreach (var host in kept.Hosts)
            {
                host.DefaultSchemeOrigin = modules.FirstOrDefault(module => module.Host.Service == host.Service).Host?.DefaultSchemeOrigin is { } origin
                    ? HostPlaces(origin, hostProgramPath, (file, line) => $"{file}:{(line <= hostLines.Length && hostLines[line - 1] >= 0 ? hostLines[line - 1] + 1 : line).ToString(CultureInfo.InvariantCulture)}")
                    : host.DefaultSchemeOrigin;
            }

            Files.Write(baselinePath, JsonSerializer.Serialize(kept, JsonFormat.Options) + "\n");
        }
    }

    /// <summary>What is to be written, in the tree's line endings: a file that was there keeps its own, a new one takes the solution file's (MultiShop, simple-store: the host's files LF, or mixed, in CRLF repositories).</summary>
    private async Task InTheTreesEndingsAsync(Overlay overlay, CancellationToken cancellationToken)
    {
        var solutionFile = File.Exists(options.Inventory.Path) ? options.Inventory.Path
            : Directory.Exists(options.Inventory.Path) ? Directory.EnumerateFiles(options.Inventory.Path, "*.sln*").FirstOrDefault() : null;
        var treeEnding = solutionFile is not null ? EndingOf(await File.ReadAllTextAsync(solutionFile, cancellationToken)) : null;
        foreach (var (path, text) in overlay.Changed())
        {
            // A file of mixed endings is left as join made it: no ending is its own.
            var ending = File.Exists(path) ? EndingOf(await File.ReadAllTextAsync(path, cancellationToken)) : treeEnding;
            if (ending is not null && WithEnding(text, ending) is var ended && ended != text)
            {
                overlay.Set(path, ended);
            }
        }
    }

    /// <summary>The user's command, on what would be written: not exit 0, nothing is.</summary>
    private async Task<bool> CommandPassesAsync(string command, string solution, Overlay overlay, string workDirectory, CancellationToken cancellationToken)
    {
        commandRun = await Verification.RunCommandAsync(command, root, overlay, workDirectory, log, cancellationToken);
        report.Phases.Add(new ConvertPhase("your command", Seconds()));
        if (commandRun.ExitCode != 0)
        {
            Problem("verify-command", Relative(solution), commandRun.TimedOut ? $"your command did not finish in {Verification.CommandTimeout.TotalMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture)} minutes: {command}" : $"your command failed (exit {commandRun.ExitCode?.ToString(System.Globalization.CultureInfo.InvariantCulture)}): {command}", "verify-command", 1,
                doing: "It ran in a copy of the solution with join's result; its last lines are under 'What was verified'. Fix what it found, or run join without --verify-command to write the result and look at it.");
            return false;
        }

        return true;
    }

    /// <summary>
    /// A note's places at a program join deleted — "admin/Program.cs:32" — as the lines join wrote them in the host's
    /// program; a place of a statement that went elsewhere (into a module) stays as it was.
    /// </summary>
    internal string InWrittenHost(string note)
    {
        if (report.Host.Length == 0 || report.Deleted.Count == 0)
        {
            return note;
        }

        var hostProgram = Relative(Path.Combine(Path.GetDirectoryName(Path.Combine(root, report.Host))!, "Program.cs"));
        var deleted = report.Deleted.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Regex.Replace(note, @"(?<![\w./-])(?<file>[\w./-]+\.cs):(?<line>\d+)", match =>
        {
            if (!deleted.Contains(match.Groups["file"].Value))
            {
                return match.Value;
            }

            var origin = match.Value;
            var line = hostOrigins.Where(item => item.Value.Origin == origin).Select(item => item.Key).DefaultIfEmpty(0).Min();
            return line > 0 ? $"{hostProgram}:{line.ToString(CultureInfo.InvariantCulture)}" : match.Value;
        });
    }

    /// <summary>
    /// The files join writes that git ignores, each a line: run-aspnetcore's .gitignore took the host's
    /// Properties/launchSettings.json — the only file that names its modules — out of every clone.
    /// </summary>
    internal async Task IgnoredAsync(List<string> paths, CancellationToken cancellationToken)
    {
        if (paths.Count == 0)
        {
            return;
        }

        try
        {
            var result = await ProcessRunner.RunAsync("git", ["-c", "core.quotePath=false", "-C", root, "check-ignore", "-v", "--", .. paths.Select(Relative)], root, TimeSpan.FromMinutes(1), cancellationToken: cancellationToken);

            // "<source>:<line>:<pattern>\t<path>" a file, the path as given.
            foreach (var line in result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var tab = line.IndexOf('\t', StringComparison.Ordinal);
                if (tab < 0)
                {
                    continue;
                }

                var path = line[(tab + 1)..].Trim('"');
                var why = line[..tab];
                var names = path.EndsWith("launchSettings.json", StringComparison.OrdinalIgnoreCase) ? " — it is the file that names the host's modules (ASPNETCORE_HOSTINGSTARTUPASSEMBLIES)" : string.Empty;
                // The command as it runs where join was run: run-aspnetcore's ran from the repository's root, the solution in src/.
                var here = Path.GetRelativePath(Environment.CurrentDirectory, Path.Combine(root, path)).Replace('\\', '/');
                report.Notes.Add($"{path}: git ignores it ({why}){names}: commit it with git add -f {here}");
            }
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            report.Notes.Add($"git check-ignore did not run ({exception.Message}): whether git ignores a file join writes is not known");
        }
    }

    /// <summary>
    /// The modules a run before joined, by the code: projects the host references that are libraries
    /// with a module class and no program. Each by its service's name as the baseline knows it.
    /// </summary>
    private List<(HostInfo Host, ProjectInfo Project)> JoinedModules(string hostPath, InventoryDocument after, InventoryDocument? baseline)
    {
        var referenced = ProjectReferences.Own(hostPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. after.Projects
            .Where(project => referenced.Contains(Path.GetFullPath(Path.Combine(root, project.Path))) && project.OutputType is not ("Exe" or "WinExe") &&
                              ProcessFacts.HasModule(Path.Combine(root, project.Path)) && !Files.Exists(Path.Combine(root, Path.GetDirectoryName(project.Path) ?? "", "Program.cs")))
            .Select(project => (Host: baseline?.Hosts.FirstOrDefault(host => string.Equals(host.Project, project.Path, StringComparison.OrdinalIgnoreCase)) ?? new HostInfo { Service = project.Name, Project = project.Path }, Project: project))
            .OrderBy(pair => pair.Host.Service, StringComparer.Ordinal)];
    }

    /// <summary>In the copy, each AppHost left unbuilt references the host, as join's edit would have made it reference it.</summary>
    private void ReferenceTheHostFromUnbuiltAppHosts(string copy, string hostPath)
    {
        foreach (var relative in unbuilt)
        {
            var appHost = Path.Combine(copy, relative);
            if (!relative.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) || !File.Exists(appHost) ||
                !IsAppHost(File.ReadAllText(appHost)))
            {
                continue;
            }

            var host = Path.GetRelativePath(Path.GetDirectoryName(appHost)!, Path.Combine(copy, Path.GetRelativePath(root, hostPath)));
            var hostFull = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(appHost)!, host));
            if (ProjectReferences.Own(appHost).Contains(hostFull, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            var document = System.Xml.Linq.XDocument.Load(appHost, System.Xml.Linq.LoadOptions.PreserveWhitespace);
            var ns = document.Root!.Name.Namespace;
            document.Root.Add(new System.Xml.Linq.XElement(ns + "ItemGroup", new System.Xml.Linq.XElement(ns + "ProjectReference", new System.Xml.Linq.XAttribute("Include", host))));
            document.Save(appHost);
        }
    }

    /// <summary>Whether a project path of the inventory (relative to the solution's root) is this project file.</summary>
    private bool SameProject(string project, string path) =>
        string.Equals(Path.GetFullPath(Path.Combine(root, project)), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase);

    /// <summary>The services with a module, after convert: executables, not tests or AppHosts, and not the host.</summary>
    private List<(HostInfo Host, ProjectInfo Project)> Modules(InventoryDocument after, string hostPath) =>
        [.. after.Hosts
            .Select(host => (Host: host, Project: after.Projects.FirstOrDefault(project => string.Equals(project.Path, host.Project, StringComparison.OrdinalIgnoreCase))))
            .Where(pair => pair.Project is { OutputType: "Exe" or "WinExe", IsTestProject: false } project && project.Kind is not "aspire-host" &&
                           !string.Equals(Path.GetFullPath(Path.Combine(root, project.Path)), hostPath, StringComparison.OrdinalIgnoreCase) &&
                           ProcessFacts.HasModule(Path.Combine(root, project.Path)))
            .OrderBy(pair => pair.Host.Service, StringComparer.Ordinal)
            .Select(pair => (pair.Host, pair.Project!))];

    /// <summary>The host project: --host as a project file, or a directory holding one, or where to make it.</summary>
    internal (string Path, bool Exists) HostPath()
    {
        if (string.IsNullOrWhiteSpace(options.Host))
        {
            throw new InventoryInputException("join needs --host <project>: the project the modules run in, made when it is not there.");
        }

        // Relative to the current directory, as every path of the command line: run-aspnetcore's
        // `--host src/ModulesHost` from the repository's root made src/src/ModulesHost.
        var given = Path.GetFullPath(options.Host);
        if (Directory.Exists(given))
        {
            var projects = Directory.GetFiles(given, "*.csproj");
            if (projects.Length == 1)
            {
                return (projects[0], true);
            }

            // A build's bin and obj are no files of a project's: what a rolled-back join left (run-aspnetcore's src/ModulesHost).
            // Nor are the host's settings written ahead of it — appsettings*.json, Properties/launchSettings.json —:
            // the host is made around them, and they are its (run-aspnetcore, progcoder: a Do put
            // Kestrel:Endpoints in the host's appsettings.json, and the next run said "holds files", exit 4).
            if (projects.Length > 1 || Directory.EnumerateFileSystemEntries(given).Any(entry => !(Directory.Exists(entry) && Path.GetFileName(entry) is "bin" or "obj") && !HostSettingsAhead(given, entry)))
            {
                throw new InventoryInputException($"{Relative(given)} holds {(projects.Length > 1 ? "several projects" : "files and no project")}: name the host's project file, or a new directory to make it in.", options.Host);
            }
        }

        if (File.Exists(given))
        {
            return given.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
                ? (ProcessFacts.HasModule(given) ? throw new InventoryInputException(
                    $"{Relative(given)} is a module (convert made it one, or you did): join puts modules into a host, and a module is none. "
                    + $"To keep it as the host — a website the other services join —, take its conversion back (git restore its folder to the commit before) and run join on the solution: join converts the others itself. "
                    + "Or name a new directory, and join makes a host there.") : (given, true))
                : throw new InventoryInputException($"--host {options.Host}: a C# project file (.csproj), or a directory to make one in.");
        }

        var directory = given.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) ? Path.GetDirectoryName(given)! : given;
        var name = given.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) ? Path.GetFileNameWithoutExtension(given) : Path.GetFileName(directory.TrimEnd('/', '\\'));
        return SourceCopy.Relative(root, directory) is null
            ? throw new InventoryInputException($"--host {options.Host} is outside the solution's directory: the host is made beside its modules. Say --host {Converter.FromHere(Path.Combine(root, name)).Replace('\\', '/')}")
            : (Path.Combine(directory, name + ".csproj"), false);
    }

    /// <summary>A file of the host's settings in its directory before its project: appsettings*.json, or Properties holding launchSettings.json only.</summary>
    private static bool HostSettingsAhead(string directory, string entry) =>
        File.Exists(entry)
            ? Path.GetFileName(entry).StartsWith("appsettings", StringComparison.OrdinalIgnoreCase) && entry.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
            : Path.GetFileName(entry) == "Properties" && Path.GetDirectoryName(entry) == directory &&
              Directory.EnumerateFileSystemEntries(entry).All(file => Path.GetFileName(file).Equals("launchSettings.json", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// A host made, in the overlay: Sdk.Web, the modules' highest framework, FusionModules as they
    /// reference it, each module referenced under an alias, its program and launch settings.
    /// </summary>
    internal void MakeHost(string project, List<(HostInfo Host, ProjectInfo Project)> modules, int programs)
    {
        var directory = Path.GetDirectoryName(project)!;
        var framework = modules.SelectMany(module => module.Project.TargetFrameworks)
            .Where(tfm => Frameworks.VersionOf(tfm).Major >= 8)
            .OrderByDescending(Frameworks.VersionOf).FirstOrDefault() ?? "net8.0";
        var (fusion, generator) = FusionModulesReference(directory, modules);
        // Web programs referenced by a web program each bring the SDK's own static assets — its hot
        // reload module among them — and the host's build refuses them twice. Until the services are
        // libraries, the host takes no static web assets.
        var assets = programs > 0
            ? "\n    <!-- The modules are web programs still: the SDK's static assets of each would be the host's twice. -->\n    <StaticWebAssetsEnabled>false</StaticWebAssetsEnabled>"
            : string.Empty;
        static string Lines(IEnumerable<XElement> items) => string.Join("\n", items.Select(item => "    " + item.ToString(SaveOptions.DisableFormatting)));
        Files.Write(project, $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">

              <PropertyGroup>
                <TargetFramework>{framework}</TargetFramework>
                <Nullable>enable</Nullable>
                <ImplicitUsings>enable</ImplicitUsings>{assets}
              </PropertyGroup>

              <ItemGroup>
            {Lines(fusion)}
              </ItemGroup>

              <!-- The modules this host runs, named by HOSTINGSTARTUPASSEMBLIES. Aliased: the host names none of their types. -->
              <ItemGroup>
            {Lines(modules.Select(module => ModuleReference(directory, module.Project)))}
              </ItemGroup>

            </Project>

            """);

        // ValidateModules is generated from the host's references by FusionModules' analyzers: only where they reach the host.
        var validate = generator ? ".ValidateModules()" : string.Empty;

        // ASP.NET Core 10 generates it; written, it is a rule's error under strict analyzers (fullstackhero's starter kit: CA1515, S1118).
        var entry = Frameworks.VersionOf(framework).Major >= 10 ? string.Empty : "\n// Integration tests need a handle on the entry point.\npublic partial class Program;\n";
        Files.Write(Path.Combine(directory, "Program.cs"), $$"""
            using FusionModules;

            // The modules this process runs are named by HOSTINGSTARTUPASSEMBLIES (Properties/launchSettings.json).
            var builder = WebApplication.CreateBuilder(args){{validate}};

            var app = builder.Build();

            app.UseModuleRouting();

            await app.RunAsync();
            {{entry}}
            """);
        report.HostCreated = true;
        report.Notes.Add($"made {Relative(project)}: a web host of {modules.Count} modules, {framework}{(generator ? string.Empty : "; without ValidateModules — FusionModules' analyzers do not reach it, the generator that writes it")}");
    }

    /// <summary>
    /// FusionModules as the modules reference it, for the host: a PackageReference as it is, a
    /// reference to a project or an assembly with its path made the host's; and whether its analyzers
    /// — the generator of ValidateModules — come with it.
    /// </summary>
    private (List<XElement> References, bool Generator) FusionModulesReference(string hostDirectory, List<(HostInfo Host, ProjectInfo Project)> modules)
    {
        foreach (var (_, project) in modules)
        {
            var path = Path.Combine(root, project.Path);
            var document = XDocument.Parse(Files.ReadAllText(path));
            var items = document.Descendants().Where(element => element.Name.LocalName is "PackageReference" or "ProjectReference" or "Reference").ToList();
            if (items.FirstOrDefault(item => item.Name.LocalName == "PackageReference" && (string?)item.Attribute("Include") == "FusionModules") is { } package)
            {
                return ([CentralPackages.Move(package, path, hostDirectory, root)], true);
            }

            var own = new List<XElement>();
            var analyzers = false;
            foreach (var item in items.Where(item => item.Name.LocalName is "ProjectReference" or "Reference"))
            {
                var include = (string?)item.Attribute("Include") ?? "";
                var isLibrary = IsLibrary(item);
                var isAnalyzers = item.Name.LocalName == "ProjectReference" && Path.GetFileNameWithoutExtension(include) is "FusionModules.Analyzers";
                if (!isLibrary && !isAnalyzers)
                {
                    continue;
                }

                // A project's path is its Include; an assembly's, its HintPath, an attribute or an element.
                var copy = ProjectFile.InNamespace(item, XNamespace.None);
                if (copy.Name.LocalName == "ProjectReference")
                {
                    copy.SetAttributeValue("Include", Rebase(path, hostDirectory, include));
                }
                else if (copy.Attribute("HintPath") is { } hintAttribute)
                {
                    hintAttribute.Value = Rebase(path, hostDirectory, hintAttribute.Value);
                }
                else if (copy.Element("HintPath") is { } hintElement)
                {
                    hintElement.Value = Rebase(path, hostDirectory, hintElement.Value);
                }

                analyzers |= isAnalyzers;
                own.Add(copy);
            }

            if (own.Count > 0)
            {
                return (own, analyzers);
            }
        }

        throw new InventoryInputException("No module project references FusionModules as a package, a project or an assembly: the host could not reference it as they do.");
    }

    /// <summary>Whether an item is FusionModules itself: the package, its project, its assembly.</summary>
    private static bool IsLibrary(XElement item) =>
        (string?)item.Attribute("Include") is { } include && (item.Name.LocalName == "ProjectReference" ? Path.GetFileNameWithoutExtension(include.Replace('\\', '/')) : include) == "FusionModules";

    /// <summary>A module's project as the host references it: under an alias, for the host names none of its types.</summary>
    private XElement ModuleReference(string hostDirectory, ProjectInfo module, string? aliases = Alias) =>
        new("ProjectReference", new XAttribute("Include", Path.GetRelativePath(hostDirectory, Path.Combine(root, module.Path)).Replace('\\', '/')), aliases is null ? null : new XAttribute("Aliases", aliases));

    /// <summary>A path written in one project file, as another project file in <paramref name="toDirectory"/> writes it.</summary>
    private static string Rebase(string fromProject, string toDirectory, string path) =>
        path.Contains("$(", StringComparison.Ordinal) || Path.IsPathRooted(path)
            ? path
            : Path.GetRelativePath(toDirectory, Path.GetFullPath(Path.Combine(Path.GetDirectoryName(fromProject)!, path))).Replace('\\', '/');

    /// <summary>
    /// A host given: each module it does not reference yet, referenced under the alias. One it references on a condition it does not
    /// reference in every build, and a build without it has no module: it gets one of its own beside it, by the names that one has. Of the
    /// two the compiler takes the last one's, and the host's code names the module's types where it was written to.
    /// </summary>
    internal void ReferenceModules(string project, List<(HostInfo Host, ProjectInfo Project)> modules)
    {
        var directory = Path.GetDirectoryName(project)!;
        var referenced = ProjectReferences.Always(project).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = modules.Where(module => !referenced.Contains(Path.GetFullPath(Path.Combine(root, module.Project.Path)))).ToList();
        var onCondition = ProjectReferences.Own(project).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string? Aliases(ProjectInfo module) => Path.Combine(root, module.Path) is var path && onCondition.Contains(Path.GetFullPath(path)) ? ProjectReferences.AliasesOf(project, path) : Alias;

        // A host of its own without FusionModules (ms-sample's ModulesHost): its program calls UseModuleRouting.
        var fusion = ProjectReferences.HasFusionModules(project);
        if (missing.Count == 0 && fusion)
        {
            return;
        }

        var items = missing.Select(module => ModuleReference(directory, module.Project, Aliases(module.Project))).ToList();
        if (!fusion)
        {
            items.InsertRange(0, FusionModulesReference(directory, modules).References);
            report.Steps.Add($"{Relative(project)} references FusionModules now, as its modules do");
        }

        var edit = ProjectFile.Load(project);
        edit.AddItems(items);
        edit.Save();
        if (missing.Count > 0)
        {
            report.Steps.Add($"{Relative(project)} references {string.Join(", ", missing.Select(module => module.Host.Service))} now, aliased '{Alias}'");
        }
    }

    /// <summary>
    /// The host's launch profile names its modules: ASPNETCORE_HOSTINGSTARTUPASSEMBLIES in the first
    /// profile that runs the project, made with one when there is none.
    /// </summary>
    internal static void LaunchProfile(string project, List<(HostInfo Host, ProjectInfo Project)> modules)
    {
        var path = Path.Combine(Path.GetDirectoryName(project)!, "Properties", "launchSettings.json");
        // In one order, whatever order a run found them in (MultiShop's changed between runs).
        var assemblies = string.Join(';', modules.Select(module => module.Project.AssemblyName ?? module.Project.Name).Order(StringComparer.Ordinal));
        var settings = Files.Exists(path)
            ? Json.Read(path) as System.Text.Json.Nodes.JsonObject ?? []
            : [];
        var profiles = settings["profiles"] as System.Text.Json.Nodes.JsonObject ?? [];
        settings["profiles"] = profiles;
        // Every profile that runs the host — http, https, IIS Express —: ms-sample's https ran it without its modules.
        var running = profiles.Select(pair => pair.Value).OfType<System.Text.Json.Nodes.JsonObject>()
            .Where(candidate => (string?)candidate["commandName"] is "Project" or "IISExpress" or "IIS").ToList();
        if (running.Count == 0)
        {
            var profile = new System.Text.Json.Nodes.JsonObject
            {
                ["commandName"] = "Project",
                ["launchBrowser"] = false,
                ["applicationUrl"] = "http://localhost:5080",
                ["environmentVariables"] = new System.Text.Json.Nodes.JsonObject { ["ASPNETCORE_ENVIRONMENT"] = "Development" },
            };
            profiles["http"] = profile;
            running.Add(profile);
        }

        var changed = false;
        foreach (var profile in running)
        {
            var variables = profile["environmentVariables"] as System.Text.Json.Nodes.JsonObject ?? [];
            profile["environmentVariables"] = variables;
            if ((string?)variables["ASPNETCORE_HOSTINGSTARTUPASSEMBLIES"] != assemblies)
            {
                variables["ASPNETCORE_HOSTINGSTARTUPASSEMBLIES"] = assemblies;
                changed = true;
            }
        }

        if (!changed)
        {
            return;
        }

        Json.Write(path, settings);
    }

    /// <summary>
    /// `dotnet build` of a solution; each error a problem at its place, in the solution's own paths
    /// when the build was of a copy.
    /// </summary>
    private async Task<bool> BuildAsync(string target, string directory, string? copyOf, Workspace workspace, string stage, CancellationToken cancellationToken)
    {
        // What failed only references the services: left as it is, the rest built again — as many times as the solution has
        // projects at most, since each leaves one more (eShop built 1,861 times, never returning, before this bound).
        var limit = Math.Max(1, solutionProjects.Count) + 1;
        for (var pass = 1; ; pass++)
        {
            var arguments = new List<string> { "build", Scoped(target, workspace), "-nologo", "-v:q", "-clp:NoSummary;ErrorsOnly" };
            arguments.AddRange(workspace.GlobalProperties.Select(property => $"-p:{property}"));
            var result = await ProcessRunner.RunAsync("dotnet", arguments, directory, TimeSpan.FromMinutes(30), cancellationToken: cancellationToken);
            if (result.Succeeded)
            {
                return true;
            }

            var errors = HostBuilder.ErrorLines(result.Output).Distinct(StringComparer.Ordinal).ToList();
            var left = stage == "build" && LeaveUnbuilt(errors);
            if (left && pass < BuildPasses(limit))
            {
                continue;
            }

            if (left)
            {
                // The bound, reached: what still fails, by project — each left out, and another failing after it.
                var failing = errors.Select(HostBuilder.ErrorProject).OfType<string>().Select(project => Relative(Path.GetFullPath(project))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                Problem(stage, Relative(target), $"the build failed {pass.ToString(CultureInfo.InvariantCulture)} times, each time failing in projects that only reference the services, which join left out; " +
                                                 $"it builds no more times than that, and the last failed in {string.Join(", ", failing)}", "build-limit", 1, doing: BuildDo(stage));
            }
            else if (builtAgain is { } again)
            {
                Problem(stage, again.Project, again.Message, "built-again", 1, doing: BuildDo(stage, again.Project));
            }

            ReportBuildErrors(errors, result, target, directory, copyOf, stage);
            return false;
        }
    }

    /// <summary>Test only: how many times step 1 builds at most — the variable's number when it sets one, else the solution's bound.</summary>
    private static int BuildPasses(int limit) =>
        int.TryParse(Environment.GetEnvironmentVariable(BuildPassesVariable), NumberStyles.Integer, CultureInfo.InvariantCulture, out var passes) && passes > 0 ? Math.Min(passes, limit) : limit;

    internal const string BuildPassesVariable = "FUSION_MODULES_JOIN_BUILD_PASSES";

    /// <summary>A code of the compiler's or of FusionModules' own analyzers: any other is of the solution's.</summary>
    [GeneratedRegex(@"^(?:CS|MOD)\d+$")]
    private static partial Regex CompilerOrModuleRule { get; }

    /// <summary>A failed build's errors, each a problem at its place, in the solution's own paths when the build was of a copy.</summary>
    internal void ReportBuildErrors(List<string> errors, ProcessResult result, string target, string directory, string? copyOf, string stage)
    {
        // The projects build at once and end in any order: by file, the compiler's order kept in each, so that two runs list the same.
        foreach (var line in errors.OrderBy(line => ErrorLine.Match(line).Groups["file"].Value.Trim(), StringComparer.Ordinal))
        {
            var shown = copyOf is null ? line : line.Replace(directory, copyOf, StringComparison.OrdinalIgnoreCase);
            var match = ErrorLine.Match(shown);
            if (match.Success && !match.Groups["line"].Success &&
                Placed(stage, match.Groups["code"].Value, match.Groups["message"].Value.Trim()) is { Count: > 0 } placed)
            {
                // MOD0014, MOD0017: reported for the build, placed at what they name.
                report.Problems.AddRange(placed);
            }
            else if (match.Success && HostBuilder.ErrorProject(shown) is { } project &&
                     (!Path.IsPathRooted(match.Groups["file"].Value) || SourceCopy.Relative(copyOf ?? directory, match.Groups["file"].Value) is null) &&
                     !match.Groups["file"].Value.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            {
                // A file outside the solution (an SDK's targets) or none (CSC, MSBUILD): the project is the place.
                var message = match.Groups["message"].Value.Trim();

                // Two projects' wwwroot files at one path of the host (eShop's Identity.API and WebApp): the files, not a type, are the cause.
                var doing = message.Contains("Conflicting assets with the same target path", StringComparison.Ordinal)
                    ? "Make each project's wwwroot files served at a path of their own in the host; then run join again."
                    : BuildDo(stage, Relative(project));
                Problem(stage, Relative(project), $"{Path.GetFileName(project)}: {message} (at {match.Groups["file"].Value.Trim()})", match.Groups["code"].Value, 1, doing: doing);
            }
            else if (match.Success)
            {
                // An error at a statement join moved into the host's program: where it came from.
                var moved = match.Groups["line"].Success && Path.GetFileName(match.Groups["file"].Value) == "Program.cs" &&
                            hostOrigins.TryGetValue(int.Parse(match.Groups["line"].Value, CultureInfo.InvariantCulture), out var origin)
                    ? origin.Origin.StartsWith("join:", StringComparison.Ordinal)
                        // join's own line (UseModuleRouting): not a service's statement to move (ms-sample's "into ,").
                        ? (Why: $" (written by {origin.Origin}: the host does not compile it — it needs FusionModules, referenced and imported)",
                           Do: "Make the host's program compile with FusionModules, referenced and imported; then run join again.")
                        : !CompilerOrModuleRule.IsMatch(match.Groups["code"].Value)
                            // An analyzer of the solution's own on the text join wrote: it compiles, and no other place is right for it.
                            ? (Why: $" (moved from {origin.Origin}: it compiles, and {match.Groups["code"].Value} is an analyzer's rule, not the compiler's)",
                               Do: $"Turn {match.Groups["code"].Value} off for the host's program in .editorconfig — [**/{Path.GetFileName(Path.GetDirectoryName(match.Groups["file"].Value))}/Program.cs] with dotnet_diagnostic.{match.Groups["code"].Value}.severity = none —; then run join again.")
                        : (Why: $" (moved from {origin.Origin}: the host does not compile it — it names the module's own code, which the host does not see)",
                           Do: MoveDo(origin.Origin, origin.Into))
                    : match.Groups["code"].Value is "CS0122" or "CS0281"
                        ? (Why: string.Empty, Do: "Make the project that names the type see its library's internals; then run join again.")
                        : (Why: string.Empty, Do: BuildDo(stage, stage == "build" && HostBuilder.ErrorProject(shown) is { } failed ? Relative(failed) : null));
                Problem(stage, Relative(match.Groups["file"].Value), match.Groups["message"].Value.Trim() + moved.Why, match.Groups["code"].Value,
                    match.Groups["line"].Success ? int.Parse(match.Groups["line"].Value, CultureInfo.InvariantCulture) : null,
                    match.Groups["column"].Success ? int.Parse(match.Groups["column"].Value, CultureInfo.InvariantCulture) : null, moved.Do);
            }
            else
            {
                Problem(stage, Relative(target.StartsWith(directory, StringComparison.OrdinalIgnoreCase) && copyOf is not null ? Path.Combine(copyOf, Path.GetRelativePath(directory, target)) : target), shown, "build", 1, doing: BuildDo(stage));
            }
        }

        if (errors.Count == 0)
        {
            Problem(stage, Relative(copyOf is not null ? Path.Combine(copyOf, Path.GetRelativePath(directory, target)) : target), result.TimedOut ? "the build timed out" : $"the build exited {result.ExitCode.ToString(CultureInfo.InvariantCulture)}: {ProcessRunner.Tail(result.Output, 6)}", "build", 1, doing: BuildDo(stage));
        }
    }

    /// <summary>
    /// The joined host probed in the copy and compared with what its modules' services composed after
    /// convert. A host that does not start, or composes something else, is a problem at the host's
    /// program.
    /// </summary>
    private async Task<bool> CompareAsync(InventoryDocument after, List<(HostInfo Host, ProjectInfo Project)> modules, string copiedSolution, string copy, string hostPath, CancellationToken cancellationToken)
    {
        log("Probing the host, in the copy");

        // The compose files name the services, not the host join made, which they would leave out of
        // the inventory: in the copy, the host is probed as its launch profile runs it.
        foreach (var compose in Directory.EnumerateFiles(copy, "*compose*.y*ml", SearchOption.AllDirectories))
        {
            File.Delete(compose);
        }

        // An AppHost join leaves unbuilt is read by its project references, in the copy too: there,
        // it references the host (ms-sample's "no host of this project" on a host join had made).
        ReferenceTheHostFromUnbuiltAppHosts(copy, hostPath);

        var inventoryOptions = Converter.After(options.Inventory, copiedSolution);
        inventoryOptions.Built = BuiltHere(copiedSolution);
        inventoryOptions.OnlyTheBuilt = true;
        var joined = await new Inventory(inventoryOptions, log).RunAsync(cancellationToken);
        var hostRelative = Path.GetRelativePath(root, hostPath).Replace('\\', '/');
        var program = Relative(Path.Combine(Path.GetDirectoryName(hostPath)!, "Program.cs"));
        if (joined.Hosts.FirstOrDefault(host => string.Equals(host.Project.Replace('\\', '/'), hostRelative, StringComparison.OrdinalIgnoreCase)) is not { } host)
        {
            Problem("verify", Relative(hostPath), "the inventory of the joined solution has no host of this project", "host", 1, doing: "Make the host a web project of the solution that builds (dotnet build), then run join again.");
            return false;
        }

        if (host.BuildError is { } buildError)
        {
            Problem("verify", Relative(hostPath), $"the host does not build: {buildError.Split('\n')[0].Replace(copy, root, StringComparison.OrdinalIgnoreCase)}", "build", 1, doing: BuildDo("verify"));
            return false;
        }

        if (host.Runtime is not { Status: "started" })
        {
            StartProblems(host.Runtime?.Errors.FirstOrDefault() ?? ProbeError.Of("probe", host.Runtime?.Status ?? "not probed"), copy, hostPath);
            return false;
        }

        // Started without a module: one cause, not a marker for each thing the modules compose (ms-sample's 41).
        if (modules.Count > 0 && host.Runtime.Modules is { Count: 0 })
        {
            var launch = Path.Combine(Path.GetDirectoryName(hostPath)!, "Properties", "launchSettings.json");
            var variables = host.Environment?.GetValueOrDefault("ASPNETCORE_HOSTINGSTARTUPASSEMBLIES");
            Problem("start", Relative(launch), $"the host started without its modules: under the probe ASPNETCORE_HOSTINGSTARTUPASSEMBLIES is {(string.IsNullOrEmpty(variables) ? "not set" : $"'{variables}'")}", "no-modules", 1,
                doing: $"Make ASPNETCORE_HOSTINGSTARTUPASSEMBLIES name the modules ({string.Join(';', modules.Select(module => module.Project.AssemblyName ?? module.Project.Name).Order(StringComparer.Ordinal))}) where the host is run; then run join again.");
            return false;
        }

        // A service that did not start under the probe after convert composed nothing to compare with:
        // the host is compared with the ones that did; what it composes of the others is not compared.
        var started = modules.Where(module => after.Hosts.FirstOrDefault(item => item.Service == module.Host.Service)?.Runtime is { Status: "started" }).ToList();
        foreach (var (service, project) in modules.Except(started))
        {
            var status = after.Hosts.FirstOrDefault(item => item.Service == service.Service)?.Runtime is { } runtime
                ? $"{runtime.Status}{(runtime.Errors.FirstOrDefault()?.Message is { } why ? ": " + why.Split('\n')[0].Trim() : string.Empty)}"
                : "not probed";
            NotCompared(service.Service, project, status);
        }

        if (started.Count == 0)
        {
            return true;
        }

        var notCompared = modules.Except(started).Select(module => module.Project.AssemblyName ?? module.Project.Name).ToList();

        // The host's own composition, when it was a service before join: part of what is expected of it.
        var own = after.Hosts.FirstOrDefault(item => SameProject(item.Project, hostPath) && modules.All(module => module.Host.Service != item.Service));
        var ownCompared = own?.Runtime is { Status: "started" };
        if (own is not null && !ownCompared)
        {
            report.Notes.Add($"{own.Service} (the host) did not start under the probe before join: what it composes besides its modules is not compared");
        }

        DeclareInHost(host);
        var comparison = Comparison.CompareMerged(after, [.. started.Select(module => module.Host.Service).Concat(ownCompared ? [own!.Service] : [])], joined, host.Service,
            joined.Projects.FirstOrDefault(project => SameProject(project.Path, hostPath)) is { } hostProject ? hostProject.AssemblyName ?? hostProject.Name : Path.GetFileNameWithoutExtension(hostPath));
        // What a side's probe could not read is not compared, said (simple-store's licence of MassTransit 9).
        report.Notes.AddRange(comparison.Hosts.SelectMany(item => item.Notes).Where(note => note.Contains(" not compared: not read in ", StringComparison.Ordinal)));
        if (comparison.Same)
        {
            return true;
        }

        // Each difference a marker at its cause, written with the rest: the host builds and starts. Not
        // what join itself composes, nor what only the probe's environment made differ (a line each).
        report.Differences.AddRange(WhatDiffers([.. comparison.Hosts.SelectMany(item => item.Differences).Concat(comparison.OnlyBefore).Concat(comparison.OnlyAfter)],
                Comparison.EndpointLines(host.Runtime), hostPath, modules)
            // With a service not compared, what the host composes besides is no one's to say: only what it lacks —
            // but what a compared module's own code composes besides is that module's (run-aspnetcore's Catalog
            // endpoints twice, unmarked while Basket and Ordering were not compared).
            .Where(difference => (notCompared.Count == 0 && (own is null || ownCompared)) || !difference.StartsWith("+ ", StringComparison.Ordinal) ||
                                 started.Any(module => System.Text.RegularExpressions.Regex.IsMatch(difference, $@"(?<![\w.]){System.Text.RegularExpressions.Regex.Escape(module.Project.AssemblyName ?? module.Project.Name)}(?![\w.])")))
            .Where(difference => !difference.StartsWith("status", StringComparison.Ordinal) && !difference.StartsWith("probe", StringComparison.Ordinal) &&
                                 !notCompared.Any(assembly => System.Text.RegularExpressions.Regex.IsMatch(difference, $@"(?<![\w.]){System.Text.RegularExpressions.Regex.Escape(assembly)}(?![\w.])"))));
        return true;
    }

    // How far join's own checks got, for the verification at the end of the report.
    private bool? builtCopy;
    private bool? startedHost;
    private bool? comparedHost;
    private VerifyCommandReport? commandRun;

    /// <summary>The kinds of the markers written that no difference shows: what the source alone says, a service left out.</summary>
    private List<string> openMarkers = [];

    private void Problem(string stage, string? file, string message, string code, int? line = null, int? column = null, string? doing = null)
    {
        // A place in the user's tree: a line join rewrote in memory is the line on disk it came from
        // (eShop's AppHost.cs(57,30) was line 81 on disk); one only join writes says so.
        if (stage is "verify" or "start" && file is not null && line is > 0 && InUserTree(file, line.Value) is { } mapped && (mapped.File != file || mapped.Line != line))
        {
            message += mapped.File == file ? $" (line {line.Value.ToString(CultureInfo.InvariantCulture)} as join rewrites the file)" : $" (at {file}:{line.Value.ToString(CultureInfo.InvariantCulture)} as join writes it)";
            (file, line, column) = (mapped.File, mapped.Line, null);
        }

        // The copy was probed without what the settings problems hold back: a start that throws may be their
        // consequence — ms-sample's AddPolicy(null) without the host's appsettings.json, eShop's "Section 'Scopes'
        // not found" without the Identity keys; both passed once those were done.
        if (stage == "start" && code == "start" && report.Problems.Any(known => known.Stage == "settings"))
        {
            message += " — the copy was probed without the settings the settings problems hold back, so this may be their consequence";
            doing = "After the settings problems: " + (doing ?? "Make this work in the joined host; then run join again.");
        }

        // One error reported twice — two target frameworks, two passes — is one problem (simple-store).
        var problem = new Problem(stage, file, line is > 0 ? line : 1, column, code, message, doing ?? "Do what the message says, then run join again.");
        if (!report.Problems.Any(known => known.OneLine == problem.OneLine && known.Do == problem.Do))
        {
            report.Problems.Add(problem);
        }
    }

    /// <summary>Each service's program as join read it, before it moved: by its full path.</summary>
    private readonly Dictionary<string, string> programTexts = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A statement's place in the host's program, by its origin: its line is known only once the fix loop is done.</summary>
    private static string HostPlaceToken(string origin) => $"⟪{origin}⟫";

    /// <summary>The host-program places of a text, each as the host's program has its statement now.</summary>
    private string HostPlaces(string text, string hostProgram, Func<string, int, string> render) =>
        Regex.Replace(Regex.Replace(text, "⟪(?<origin>[^⟫]+)⟫", match =>
            hostOrigins.Where(item => item.Value.Origin == match.Groups["origin"].Value).Select(item => item.Key).DefaultIfEmpty(0).Min() is var line and > 0
                ? render(Relative(hostProgram), line)
                : match.Groups["origin"].Value),
            @"⟦(?<file>[^⟧]+):(?<line>\d+)⟧", match => render(match.Groups["file"].Value, int.Parse(match.Groups["line"].Value, CultureInfo.InvariantCulture)));

    /// <summary>The Do of a statement join moved into the host's program that the host does not compile: into its module.</summary>
    internal string MoveDo(string origin, string into)
    {
        if (OfTheApplicationItself(origin, into) is { } method)
        {
            return $"{into.Split(' ').First(word => word.Contains("Configure", StringComparison.Ordinal))} has no {method.Receiver}, which {method.Name} takes: write the statements of {method.Name} ({method.Place}) in the service's program, in place of its call at {origin} — join puts each where it belongs —; then run join again.";
        }

        // simple-store: "at its end" — and join wrote AddIdentity (Program.cs:18, earlier in the program) after
        // what was moved there by hand: Identity's defaults became Identity.Application, exit 0. What join moves into the
        // same method from earlier lines of the program goes with it, ahead, in one move.
        var ahead = Ahead(origin, into);
        return ahead.Count == 0
            ? $"Move the statement at {origin}{Readers(origin)} into {into}{AtItsEnd(into)}, out of the service's program; then run join again."
            : $"Move the statements at {string.Join(", ", ahead)} — join moves {(ahead.Count == 1 ? "it" : "them")} there too — and at {origin}{Readers(origin)} into {into}{AtItsEnd(into)}, in the program's order, out of the service's program; then run join again.";
    }

    /// <summary>
    /// The solution's own method a statement calls that takes the application itself, a WebApplication or its builder: a
    /// module's methods are given an IApplicationBuilder and an IHostApplicationBuilder, so the call does not compile there,
    /// and what it holds is often the host's — run-aspnetcore's UseApiServices(this WebApplication) was to be moved into
    /// Module.Configure, with its MapCarter and its exception handler (the second case, 0.15).
    /// </summary>
    private (string Name, string Receiver, string Place)? OfTheApplicationItself(string origin, string into)
    {
        var takes = into.Contains("ConfigureServices", StringComparison.Ordinal) ? "WebApplicationBuilder" : "WebApplication";
        var colon = origin.LastIndexOf(':');
        if (colon <= 0 || !int.TryParse(origin[(colon + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var line) ||
            Path.GetFullPath(Path.Combine(root, origin[..colon])) is var file &&
            (programTexts.TryGetValue(file, out var read) ? read : Files.Exists(file) ? Files.ReadAllText(file) : null) is not { } text ||
            CSharpSyntaxTree.ParseText(text).GetCompilationUnitRoot().Members.OfType<GlobalStatementSyntax>()
                .FirstOrDefault(global => global.Line() == line) is not { Statement: ExpressionStatementSyntax { Expression: var expression } })
        {
            return null;
        }

        var call = (expression is AwaitExpressionSyntax awaited ? awaited.Expression : expression) as InvocationExpressionSyntax;
        if (call?.Expression is not MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax, Name.Identifier.ValueText: var name })
        {
            return null;
        }

        var reach = ReachOf(origin);
        return Code.Reached(name, reach).FirstOrDefault() is { } method && method.ReceiverType == takes
            ? (name, takes, $"{Relative(method.File)}:{method.Line.ToString(CultureInfo.InvariantCulture)}")
            : null;
    }

    /// <summary>What join moves into a module's method from lines of the same program before this one.</summary>
    private List<string> Ahead(string origin, string into)
    {
        var colon = origin.LastIndexOf(':');
        if (colon <= 0 || !int.TryParse(origin[(colon + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var line))
        {
            return [];
        }

        return [.. intoModuleMoves.Where(item => item.Into == into)
            .Select(item => (item.Origin, At: item.Origin.LastIndexOf(':')))
            .Where(item => item.At > 0 && string.Equals(item.Origin[..item.At], origin[..colon], StringComparison.OrdinalIgnoreCase) &&
                           int.TryParse(item.Origin[(item.At + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var other) && other < line)
            .Select(item => item.Origin).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>The statements join moved into a module's ConfigureServices: their origin and the method's place.</summary>
    private readonly List<(string Origin, string Into)> intoModuleMoves = [];

    /// <summary>
    /// Where in a module's ConfigureServices the moved statements go: after its last statement, which convert moved there
    /// from earlier in the program — simple-store: "into Module.ConfigureServices in Module.cs:16", the
    /// method's header, said nothing of the four statements already in it.
    /// </summary>
    internal string AtItsEnd(string into)
    {
        var place = Regex.Match(into, @"^(?:\w+)\.ConfigureServices in (?<file>[^\s,()]+\.cs):\d+$");
        if (!place.Success)
        {
            return string.Empty;
        }

        var module = Path.GetFullPath(Path.Combine(root, place.Groups["file"].Value));
        if ((File.Exists(module) ? File.ReadAllText(module) : Files.Exists(module) ? Files.ReadAllText(module) : null) is not { } text)
        {
            return string.Empty;
        }

        var method = CSharpSyntaxTree.ParseText(text).GetCompilationUnitRoot().DescendantNodes().OfType<MethodDeclarationSyntax>()
            .FirstOrDefault(declaration => declaration.Identifier.ValueText == "ConfigureServices" && declaration.Modifiers.Any(modifier => modifier.ValueText == "override"));
        if (method?.Body?.Statements.LastOrDefault() is not { } last)
        {
            return string.Empty;
        }

        return $", at its end (after {place.Groups["file"].Value}:{(last.GetLocation().GetLineSpan().EndLinePosition.Line + 1).ToString(CultureInfo.InvariantCulture)})";
    }

    internal string Readers(string origin)
    {
        var colon = origin.LastIndexOf(':');
        // The program as join read it: by verify, join has taken it out of the service (simple-store's
        // Identity: "Do" moved `var jwt = …` alone, its AddAuthentication left without it).
        if (colon <= 0 || !int.TryParse(origin[(colon + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var line) ||
            Path.GetFullPath(Path.Combine(root, origin[..colon])) is var file &&
            (programTexts.TryGetValue(file, out var read) ? read : Files.Exists(file) ? Files.ReadAllText(file) : null) is not { } text)
        {
            return string.Empty;
        }

        var statements = CSharpSyntaxTree.ParseText(text).GetCompilationUnitRoot().Members.OfType<GlobalStatementSyntax>().Select(global => global.Statement).ToList();
        var index = statements.FindIndex(statement => statement.Line() == line);
        if (index < 0 || statements[index] is not LocalDeclarationStatementSyntax declaration)
        {
            return string.Empty;
        }

        var names = declaration.Declaration.Variables.Select(variable => variable.Identifier.ValueText).ToHashSet(StringComparer.Ordinal);
        var readers = statements.Skip(index + 1)
            .Where(statement => statement.DescendantNodes().OfType<IdentifierNameSyntax>().Any(name => names.Contains(name.Identifier.ValueText)))
            .Select(statement => $"{origin[..colon]}:{statement.Line().ToString(CultureInfo.InvariantCulture)}")
            .ToList();
        return readers.Count == 0 ? string.Empty : $" and the statements that read {string.Join(", ", names.Select(name => $"'{name}'"))} (at {string.Join(", ", readers)})";
    }

    /// <summary>
    /// Where a line of a file as join has it in memory is in the user's tree: a statement moved into
    /// the host's program, its service's line; a file join rewrote, its line on disk by the lines both
    /// share — the nearest before it where join wrote this one. Null where the file is not on disk.
    /// </summary>
    internal (string File, int Line)? InUserTree(string file, int line)
    {
        var full = Path.GetFullPath(Path.Combine(root, file));
        if (report.Host.Length > 0 && string.Equals(full, Path.Combine(Path.GetDirectoryName(Path.Combine(root, report.Host))!, "Program.cs"), StringComparison.OrdinalIgnoreCase) &&
            hostOrigins.TryGetValue(line, out var origin) && origin.Origin.LastIndexOf(':') is var colon and > 0 &&
            int.TryParse(origin.Origin[(colon + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var from))
        {
            return (origin.Origin[..colon], from);
        }

        if (Files.Overlay?.Text(full) is not { } now || !File.Exists(full))
        {
            return File.Exists(full) ? (file, line) : null;
        }

        var map = Markers.LineMap(File.ReadAllLines(full), now.Split('\n').Select(text => text.TrimEnd('\r')).ToArray());
        var on = Array.FindLastIndex(map, mapped => mapped >= 0 && mapped <= line - 1);
        return on < 0 ? (file, 1) : (file, on + 1);
    }

    /// <summary>What to do about a build error at its stage: the solution as it is, or the joined one.</summary>
    private static string BuildDo(string stage, string? project = null) => stage == "build"
        ? $"Make {project ?? "the solution"} build as it is; then run join again."
        : $"Make {project ?? "this"} build in the joined solution, where each service is a library; then run join again.";

    private string Relative(string path) => root.Length == 0 ? path : ProcessFacts.Relative(root, path);

    /// <summary>Test only: a run that throws at this stage, as any failure in the middle would.</summary>
    internal static void Fault(string stage)
    {
        if (string.Equals(Environment.GetEnvironmentVariable(FaultVariable), stage, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"a fault at '{stage}', as the test asked ({FaultVariable})");
        }
    }

    /// <summary>A build's error line: <c>file(line,column): error CODE: message [project]</c>, or <c>file : error CODE: message</c>.</summary>
    [GeneratedRegex(@"^(?<file>[^(]+?)(?:\((?<line>\d+),(?<column>\d+)(?:,\d+,\d+)?\))?\s*:\s*error\s+(?<code>[A-Za-z]+\d+)\s*:\s*(?<message>.*?)(?:\s+\[[^\]]+\])?$")]
    private static partial Regex ErrorLine { get; }

    /// <summary>A text's one line ending — CRLF or LF —; null for none or both.</summary>
    internal static string? EndingOf(string text)
    {
        var crlf = text.Contains("\r\n", StringComparison.Ordinal);
        var lf = text.Replace("\r\n", string.Empty, StringComparison.Ordinal).Contains('\n', StringComparison.Ordinal);
        return crlf == lf ? null : crlf ? "\r\n" : "\n";
    }

    /// <summary>The text with every line ending <paramref name="ending"/>.</summary>
    private static string WithEnding(string text, string ending) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", ending, StringComparison.Ordinal);

    // Exit 2 after convert had a result: held with join's, not written either (progcoder: "Wrote 30 files", then 2).
    private static string ConvertHeld(JoinReport report) =>
        report.Convert is { Written: false, Changed.Count: > 0 } converted && report.ConvertExitCode == 0
            ? $"; nor convert's result, {converted.Changed.Count.ToString(CultureInfo.InvariantCulture)} files: the next run converts again"
            : string.Empty;

    /// <summary>What came of the run, what is left to the user, what was verified: what the console shows without --details.</summary>
    public static async Task WriteBriefAsync(JoinReport report, TextWriter writer)
    {
        if (report.Convert is { } converted && report.ConvertExitCode is not (null or 0))
        {
            await Converter.WriteBriefAsync(converted, writer);
            await writer.WriteLineAsync();
        }

        await writer.WriteLineAsync(Headline(report));
        if (report.Modules.Count > 0)
        {
            await writer.WriteLineAsync($"  {ReportText.Count(report.Modules.Count, "module")}: {string.Join(", ", report.Modules)}");
        }

        if (report.Changed.Count + report.Deleted.Count > 0)
        {
            await writer.WriteLineAsync($"  {ReportText.Count(report.Changed.Count, "file")} {(report.Written ? "written" : "to write")}, {report.Deleted.Count.ToString(CultureInfo.InvariantCulture)} {(report.Written ? "deleted: git diff shows them" : "to delete")}");
        }

        await ReportText.ListAsync(writer, "To fix, then run join again:", report.Problems.Select(problem => problem.OneLine), whole: true);
        await ReportText.ListAsync(writer, $"Left to you, {ReportText.Count(report.Markers.Count, "place")}. A MODULE-JOIN comment at each {(report.Written || report.Changed.Count == 0 ? "says" : "would say")} what to do: do it, delete the comment, run join again. What is so on purpose, once you have read it: --accept [join-<kind>] [--subject <glob>] --why <text>",
            report.Markers.Select(marker => marker.OneLine));
        // Before the rest: the host's first run fails on these.
        bool Asks(string note) => note.Contains(" — points at ", StringComparison.Ordinal) && report.HostFolders.Any(folder => note.StartsWith(folder, StringComparison.OrdinalIgnoreCase));
        await ReportText.ListAsync(writer, "Before the first run: the host asks for these modules at their old addresses, where nothing answers now. Give each the host's address, or call the module in the process:", report.Notes.Where(Asks));
        await ReportText.ListAsync(writer, "Worth knowing:", report.Notes.Where(note => !note.Contains("   at ", StringComparison.Ordinal) && !Asks(note)));
        if (report.Decided.Count > 0)
        {
            await writer.WriteLineAsync();
            await writer.WriteLineAsync($"Decided ({Joiner.DecisionsFile}), no marker: {string.Join(", ", report.Decided.GroupBy(decision => decision.Kind, StringComparer.Ordinal).Select(kind => $"{kind.Count().ToString(CultureInfo.InvariantCulture)} {kind.Key}"))}");
        }

        if (report.Verification is { } verification && report.ConvertExitCode is null or 0)
        {
            await Verification.WriteBriefAsync(writer, verification);
        }

        await NextAsync(report, writer);
    }

    // Join leaves the modules apart but for their network calls: what grows between them from here on is check's to say.
    private static async Task NextAsync(JoinReport report, TextWriter writer)
    {
        if (report.ExitCode == 0 && report.Written && report.Modules.Count > 1 && !File.Exists(Path.Combine(Check.Checker.Folder(report.Solution), Check.Checker.BaselineFile)))
        {
            await writer.WriteLineAsync($"Next: record what the modules use of each other, commit it, and let CI compare: {Invocation.Command("baseline create", Converter.FromHere(report.Solution))} --level modules, then {Invocation.Command("check", Converter.FromHere(report.Solution))}");
        }
    }

    private static string Headline(JoinReport report) => report.ExitCode switch
    {
        0 => $"Joined {report.Modules.Count.ToString(CultureInfo.InvariantCulture)} modules in {report.Host}{(report.Written ? string.Empty : " (nothing written)")}.",
        1 when report.ConvertExitCode == 1 => $"convert left markers: {Converter.FromHere(report.Solution)} is not joined (nothing of join's written).",
        1 => $"Joined {report.Modules.Count.ToString(CultureInfo.InvariantCulture)} modules in {report.Host}{(report.Written ? string.Empty : " (nothing written)")}, {report.Markers.Count.ToString(CultureInfo.InvariantCulture)} MODULE-JOIN marker(s) left: the host composes something otherwise than the services did.",
        4 => "join did not run: the command line or its input is wrong.",
        _ => $"Not joined: {Converter.FromHere(report.Solution)} (nothing written{ConvertHeld(report)}).",
    };

    /// <summary>The report whole: every file and every step, convert's report before it where convert left something to do.</summary>
    public static async Task WriteAsync(JoinReport report, TextWriter writer)
    {
        // What convert left to do — its markers, each at its places — is its report's to say.
        if (report.Convert is { } converted && report.ConvertExitCode is not (null or 0))
        {
            await Converter.WriteAsync(converted, writer);
            await writer.WriteLineAsync();
        }

        var headline = Headline(report);

        // Exit 2: the last line, after the problems it is about (run-aspnetcore, ms-sample: README §4 says so).
        var last = report.ExitCode is not (0 or 1 or 4);
        if (!last)
        {
            await writer.WriteLineAsync(headline);
        }

        if (report.Modules.Count > 0)
        {
            await writer.WriteLineAsync($"  modules: {string.Join(", ", report.Modules)}");
        }

        foreach (var change in report.Changed)
        {
            await writer.WriteLineAsync($"  {(report.Written ? "wrote" : "would write")} {change}");
        }

        foreach (var deleted in report.Deleted)
        {
            await writer.WriteLineAsync($"  {(report.Written ? "deleted" : "would delete")} {deleted}");
        }

        foreach (var note in report.Steps.Concat(report.Notes).Where(note => !note.Contains("   at ", StringComparison.Ordinal)))
        {
            await writer.WriteLineAsync($"  {note}");
        }

        if (report.Decided.Count > 0)
        {
            await writer.WriteLineAsync($"Decided ({Joiner.DecisionsFile}), no marker:");
            foreach (var decision in report.Decided)
            {
                await writer.WriteLineAsync($"  {decision.Kind} {decision.Subject} — {decision.Why}");
            }
        }

        foreach (var marker in report.Markers)
        {
            await writer.WriteLineAsync(marker.OneLine);
        }

        if (report.Markers.Count > 0)
        {
            await writer.WriteLineAsync($"{report.Markers.Count.ToString(CultureInfo.InvariantCulture)} MODULE-JOIN marker(s) of join's: in each file, at each line, a comment says what to do; do it, delete the comment, and run join again. What is so on purpose, decide with --accept [join-<kind>] [--subject <glob>] --why <text>, once you have read them.");
        }

        foreach (var problem in report.Problems)
        {
            await writer.WriteLineAsync(problem.OneLine);
        }

        if (report.Verification is { } verification && report.ConvertExitCode is null or 0)
        {
            await Verification.WriteAsync(writer, verification);
        }

        if (last)
        {
            await writer.WriteLineAsync(headline);
        }

        await NextAsync(report, writer);
    }
}
