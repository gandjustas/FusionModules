using System.Text.Json;
using System.Text.RegularExpressions;
using FusionModules.Analyzers;
using FusionModules.CodeFixes;
using FusionModules.Tool.Probe;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.MSBuild;

namespace FusionModules.Tool;

/// <summary><c>dotnet modules convert</c>: options beside the inventory's, which it takes before and after.</summary>
internal sealed class ConvertOptions
{
    public InventoryOptions Inventory { get; set; } = new();

    /// <summary>--before: an inventory of the solution as it is, taken earlier.</summary>
    public string? Before { get; set; }

    /// <summary>--verify: taken, and nothing more — convert always compiles, probes and compares before it writes.</summary>
    public bool Verify { get; set; }

    /// <summary>--dry-run: say what would change, write nothing.</summary>
    public bool DryRun { get; set; }

    /// <summary>--report: the report as JSON, here.</summary>
    public string? Report { get; set; }

    /// <summary>The whole report in the console, not the short one.</summary>
    public bool Details { get; set; }

    /// <summary>--verify-command: run in a copy with the result before it is written (dotnet test …); not exit 0, nothing is written.</summary>
    public string? VerifyCommand { get; set; }

    /// <summary>--keep-contexts: leave the services' DbContexts as they are — no MOD0016.</summary>
    public bool KeepContexts { get; set; }

    /// <summary>
    /// Projects that are not services, whatever they build — relative to the solution, as the
    /// inventory names them: join's host, which composes the modules and is not one.
    /// </summary>
    public HashSet<string> Excluded { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// join's overlay: convert's result held there, not written — join writes it with its own, or,
    /// when join does not hold, nothing (progcoder: convert's 30 files on disk after join's 2).
    /// </summary>
    public Overlay? Into { get; set; }

    /// <summary>What stays in a service's program, by service: moved, it changed what the service composes, in this command's try before.</summary>
    public Dictionary<string, KeptBack> KeptBack { get; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>What stays in a service's program for what it registers; everything, when <paramref name="Services"/> is null.</summary>
/// <param name="Difference">What the service composed otherwise with it moved: the first of the differences.</param>
internal sealed record KeptBack(IReadOnlySet<string>? Services, string Difference);

/// <summary>What convert did with one service, and what it left, statement by statement.</summary>
internal sealed class ServiceConversion
{
    public string Project { get; set; } = "";

    public string? Service { get; set; }

    /// <summary>What a report calls it: the service, or of a project the deployment does not run, the project — by its name, not its path.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Name => Service ?? Path.GetFileNameWithoutExtension(Project);

    /// <summary>converted | unchanged | not taken</summary>
    public string Outcome { get; set; } = "";

    public string? Reason { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public KeptBack? KeptBack { get; set; }

    /// <summary>What the fix moved: registrations, mappings and startup statements.</summary>
    public int Moved { get; set; }

    public int StartupWork { get; set; }

    public List<string> EditedFiles { get; set; } = [];

    public List<RemainingStatement> Remaining { get; set; } = [];

    public List<string> Differences { get; set; } = [];

    /// <summary>Why the inventory says nothing of what each statement added, when it does not.</summary>
    public string? FactsNote { get; set; }

    /// <summary>Calls of the application-wide lists that the inventory decided: name, place, and whether they moved for it.</summary>
    public List<string> DecidedByFacts { get; set; } = [];

    /// <summary>
    /// The service's own code that named its assembly by the program or the entry point, and what
    /// it names it by now — or why it was left: <c>typeof(Program)</c> and <c>GetEntryAssembly()</c>.
    /// </summary>
    public List<string> AssemblyIdentity { get; set; } = [];

    /// <summary>An <c>if</c> after Build() that mixed middleware with startup work, divided in two so that the work moves.</summary>
    public List<string> Divided { get; set; } = [];

    /// <summary>Health checks of the service's own code that another service has by the same name, and the name each has now.</summary>
    public List<string> HealthCheckNames { get; set; } = [];

    /// <summary>The health checks convert named: the name each had, and the one it has now.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public List<(string From, string To)> HealthChecksRenamed { get; } = [];

    /// <summary>
    /// The registrations a statement the program keeps made, by their index in the host's
    /// <c>Services</c> as the inventory before saw it, each with that statement's place in the program
    /// as convert writes it (full path, line): the program's, not the module's, once convert is done.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public Dictionary<int, (string File, int Line)> KeptRegistrations { get; } = [];

    /// <summary>
    /// Where each statement the inventory saw stands once convert has written the service — in the
    /// program, or in the module it moved into — by the statement's id (full path, line).
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public Dictionary<string, (string File, int Line)> StatementPlaces { get; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// A statement the program keeps, where it is, and why it stays; with what the inventory says it
/// added, when the inventory knows.
/// </summary>
internal sealed record RemainingStatement(string Place, string Statement, string Reason, string? Added = null, bool OwnKeptBack = false);

internal sealed class ConvertReport
{
    public string Solution { get; set; } = "";

    /// <summary>The solution's directory, which the services' paths are relative to.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Root { get; set; } = "";

    public bool Written { get; set; }

    /// <summary>The files convert changes, relative to the solution: written unless a step failed or --dry-run.</summary>
    public List<string> Changed { get; set; } = [];

    /// <summary>Why the conversion was not written: a service that did not build, a conversion that does not compile, a host that composes something else.</summary>
    public List<string> Failures { get; set; } = [];

    /// <summary>The MODULE-JOIN markers in the solution once convert is done: what it could not do itself.</summary>
    public List<MarkerRecord> Markers { get; set; } = [];

    /// <summary>The changed projects compiled in the tool's process.</summary>
    public bool? Built { get; set; }

    /// <summary>What stops <c>dotnet build</c> though the compiler takes what convert wrote: errors of the solution's own analyzers, and a program that uses the types of a module (MOD0004).</summary>
    public List<string> RuleErrors { get; set; } = [];

    public bool? Same { get; set; }

    /// <summary>A service cannot start alone as a module, for the others whose types it uses: leaving more in its program does not help.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool NeedsOthers { get; set; }

    public List<ServiceConversion> Services { get; set; } = [];

    public List<string> EntityConfigurations { get; set; } = [];

    public List<string> EntityConfigurationFiles { get; set; } = [];

    /// <summary>
    /// What the services collide on once together, that convert leaves: each with both places —
    /// the statement that adds it, where the inventory knows it, else the service.
    /// </summary>
    public List<string> Collisions { get; set; } = [];

    /// <summary>What convert edited itself where a marker would have stood: each card, a line.</summary>
    public List<string> Settled { get; set; } = [];

    /// <summary>What the run verified and what it did not; null when it changed nothing or stopped before converting.</summary>
    public VerificationReport? Verification { get; set; }

    /// <summary>The service types convert registered keyed by each module's service, and the edit built.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public HashSet<string> KeyedTypes { get; } = new(StringComparer.Ordinal);

    /// <summary>Each check of the verdict, and the services compared in part for it: they stopped, or did not start in time, before convert.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public Dictionary<string, List<string>> InPart { get; } = new(StringComparer.Ordinal);

    /// <summary>Convert renamed the schemes several modules registered under one name, and the rename built.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool SchemesRenamed { get; set; }

    /// <summary>
    /// The service types a package's own call registers in each module, with the package's own
    /// implementations — a sequence the package reads (rule 11: simple-store's MassTransit agents,
    /// outbox and inbox registrations, one per bus): no marker; join allows them in the host's
    /// FusionModules:AllowedServiceCollisions.
    /// </summary>
    public List<string> PackageSequences { get; set; } = [];

    /// <summary>What behaves otherwise once the modules are one host and does not stop its start: each, a line — nothing in the code.</summary>
    public List<string> Behaviour { get; set; } = [];

    public List<string> Notes { get; set; } = [];

    /// <summary>How long each phase took, in order; an inventory's stages under its own name ("inventory before: build").</summary>
    public List<ConvertPhase> Phases { get; set; } = [];
}

/// <summary>One phase of a convert or join run and its wall-clock seconds.</summary>
internal sealed record ConvertPhase(string Name, double Seconds);

/// <summary>
/// The conversion of every service of a solution into a module of its own project: MOD0015's fix
/// on each program, then MOD0016's on each project, with the solution in view, and convert's own
/// edits; held in memory, compiled in the tool's process, probed and compared with the inventory
/// taken before — and written only then.
/// </summary>
internal sealed partial class Converter(ConvertOptions options, Action<string> log)
{
    private const string StartupWorkMarker = ".Module.StartupWork";

    private readonly System.Diagnostics.Stopwatch clock = new();

    /// <summary>The solution as MSBuild loads it, open for the whole run: what convert compiles is the solution it converted.</summary>
    private LoadedSolution? loaded;

    /// <summary>
    /// The inventory after: each host as convert leaves it, the changed ones probed from what was
    /// compiled. Null when the run stopped before it — a service that did not build, a conversion that
    /// does not compile. What join compares the host it puts together with.
    /// </summary>
    public InventoryDocument? InventoryAfter { get; private set; }

    /// <summary>The time since the last phase ended, recorded under this name.</summary>
    private void Phase(ConvertReport report, string name)
    {
        report.Phases.Add(new ConvertPhase(name, Math.Round(clock.Elapsed.TotalSeconds, 1)));
        clock.Restart();
    }

    /// <summary>An inventory's run, its stages under its name.</summary>
    private async Task<InventoryDocument> InventoryAsync(InventoryOptions inventoryOptions, List<ConvertPhase> phases, string name, CancellationToken cancellationToken)
    {
        var inventory = new Inventory(inventoryOptions, log);
        var document = await inventory.RunAsync(cancellationToken);
        phases.AddRange(inventory.Phases.Select(phase => new ConvertPhase($"{name}: {phase.Name}", Math.Round(phase.Time.TotalSeconds, 1))));
        return document;
    }

    /// <summary>
    /// The run: the hosts built in place and probed — the inventory before —; every service converted
    /// in memory, MOD0016, convert's own edits and the markers, over the files as they are; the changed
    /// projects compiled in the tool's process and each changed host probed as soon as it is put
    /// together — the inventory after —; the two compared. Written only when every step held: then 0,
    /// nothing left to do before join, or 1, markers left. 2 when a step did not hold — a host that
    /// did not build, a conversion that does not compile, a host that composes something else — and
    /// then nothing is written.
    /// </summary>
    public async Task<(ConvertReport Report, int ExitCode)> RunAsync(CancellationToken cancellationToken = default)
    {
        MsBuildProjects.For(options.Inventory.Configuration, InputResolver.Resolve(options.Inventory.Path).Root);
        while (true)
        {
            var (report, exitCode) = await TryAsync(cancellationToken);
            if (exitCode != 2 || report.Same != false || report.NeedsOthers || report.Failures.Count != 1 || !KeepBack(report))
            {
                // What stays for it, before all else worth knowing: one service's order used to be the whole solution's "not converted".
                report.Notes.InsertRange(0, report.Services.Where(service => service is { KeptBack: not null, Outcome: not "not taken" }).Select(service => service.KeptBack!.Services is null
                    ? $"{service.Name}: everything stays in its program. With what convert moves, {(service.KeptBack.Difference == Comparison.NothingRead ? "it could not be checked" : "it composed something else")}: {service.KeptBack.Difference}"
                    : $"{service.Name}: what registers {string.Join(", ", service.KeptBack.Services.Order(StringComparer.Ordinal).Take(3))} stays in its program. Moved, it came in another order: {service.KeptBack.Difference}"));
                return (report, exitCode);
            }

            log($"{string.Join(", ", report.Services.Where(service => service.Differences.Count > 0).Select(service => service.Name))}: composes something else with what convert moves — once more with that left in the program");
            foreach (var service in report.Services)
            {
                foreach (var difference in service.Differences)
                {
                    log($"  {service.Name}: {difference}");
                }
            }

            options.Into?.Clear();
        }
    }

    /// <summary>
    /// What to leave in the programs of the services that compose something else: the statements that register what differs, or — where that is
    /// not known, or did not help — everything. False when there is nothing more to leave.
    /// </summary>
    private bool KeepBack(ConvertReport report)
    {
        var more = false;
        foreach (var service in report.Services.Where(service => service.Differences.Count > 0))
        {
            var known = options.KeptBack.GetValueOrDefault(service.Name);
            if (service.Moved == 0 || known is { Services: null })
            {
                return false;
            }

            var before = inventoryBefore?.Hosts.FirstOrDefault(host => host.Service == service.Service)?.Runtime;
            var after = InventoryAfter?.Hosts.FirstOrDefault(host => host.Service == service.Service)?.Runtime;
            var services = known is null && before is { Statements.Count: > 0, StatementsNote: null } && after is not null ? Comparison.RegisteredOtherwise(before, after) : null;
            options.KeptBack[service.Name] = new KeptBack(services is { Count: > 0 } ? services : null, known?.Difference ?? string.Join("; ", service.Differences.Take(5)));
            more = true;
        }

        return more;
    }

    private InventoryDocument? inventoryBefore;

    private async Task<(ConvertReport Report, int ExitCode)> TryAsync(CancellationToken cancellationToken)
    {
        clock.Restart();
        var overlay = options.Into ?? new Overlay();
        Files.Overlay = overlay;
        var directory = BuildLeftovers.DirectoryOf(options.Inventory.Path);
        var changedBefore = await BuildLeftovers.ChangedAsync(directory, cancellationToken);
        if (options.Into is null && !options.DryRun && await Uncommitted.NoteAsync(directory, cancellationToken) is { } uncommitted)
        {
            log(uncommitted);
        }

        ConvertReport? done = null;
        FusionPackages? packages = null;
        FusionPackages? kept = null;
        try
        {
            // FusionModules at this tool's version, before anything is read; inside join, join did it.
            if (options.Into is null)
            {
                var input = InputResolver.Resolve(options.Inventory.Path);
                IReadOnlyList<string> projects = input.Solution is { } solution ? await SolutionReader.ProjectsAsync(solution, cancellationToken) : [input.Project!];
                packages = await FusionPackages.BringAsync(input.Root, projects, null, Program.Version, options.Inventory.Configuration, FusionPackages.RestoreAsync, log, cancellationToken);
            }

            var (before, report) = await InventoryBeforeAsync(cancellationToken);
            inventoryBefore = before;
            done = report;
            Joiner.Fault("convert");
            report.Root = before.Root;
            report.Notes.AddRange(packages?.Notes ?? []);
            report.Notes.AddRange(before.Deployment.Notes.Where(note => note.Contains(Inventory.OneModule, StringComparison.Ordinal)));

            // The host join made or took — its program routes the modules — is no service: convert after
            // join converted progcoder's src/Monolith and could not compile it (UseModuleRouting, CS1061).
            foreach (var host in HostsOfModules(before).Where(host => !options.Excluded.Contains(host)))
            {
                options.Excluded.Add(host);
                report.Notes.Add($"{host}: the host of the modules (its program calls UseModuleRouting) — not a service; convert leaves it as it is");
            }

            if (NotBuilt(before) is { Count: > 0 } broken)
            {
                report.Failures.AddRange(broken);
                return (report, ExitCode(report));
            }

            if (NotRestored(before) is { Count: > 0 } unrestored)
            {
                report.Failures.AddRange(unrestored);
                return (report, ExitCode(report));
            }

            // A service that does not start under the probe, before convert: its failure compared with
            // its failure after is no proof — run-aspnetcore's and simple-store's 0 with services failed.
            // One convert does not take is no service of its, and its start proves nothing of a conversion:
            // a line (ms-sample's net6.0 gateway stopped convert with exit 2).
            var services = Services(before);
            // Those a filter leaves out are probed as they were last built, whatever the sources say since: one line for all.
            var leftOut = options.Inventory.Path is var given && InputResolver.Resolve(given).Solution is { } filter ? await SolutionReader.LeftOutAsync(filter, cancellationToken) : null;
            bool Outside(HostInfo host) => leftOut?.Projects.Contains(Path.GetFullPath(Path.Combine(before.Root, host.Project)), StringComparer.OrdinalIgnoreCase) == true;
            if (leftOut is not null)
            {
                report.Notes.AddRange(OutsideFilter(before, leftOut.Value, [.. services.Where(host => Outside(host) && host.Runtime is { Status: "failed" }).Select(host => host.Service)]));
            }

            foreach (var host in services.Where(host => !Takes(before, host) && !Outside(host) && host.Runtime is { Status: "failed" }))
            {
                report.Notes.Add($"{host.Service} does not start under the probe{WhyNotStarted(host)} — not taken by convert ({WhyNotTaken(before, host)}), so not a failure");
            }

            // simple-store: Checkout.API left out of the .slnx's Debug build — convert took it
            // with 0, and join stopped on it at input, a run later. Said now, a line.
            report.Notes.AddRange(NotBuiltBySolution(before, services.Where(host => Takes(before, host))));
            // eShop: the line came among the notes after the run, the service converted by then — said as the run
            // starts too, before convert writes.
            foreach (var line in BlazorApps(before.Root, services.Where(host => Takes(before, host))))
            {
                log("note: " + line);
                report.Notes.Add(line);
            }

            if (NotStarted(services.Where(host => Takes(before, host))) is { Count: > 0 } failed)
            {
                report.Failures.AddRange(failed);
                return (report, ExitCode(report));
            }

            var plan = await PlanAsync(before, report, cancellationToken);
            foreach (var (file, text) in await ChangesAsync(plan.Original, plan.Converted, cancellationToken))
            {
                overlay.Set(file, text.ToString());
            }

            var settling = EditsAndMarkers(before, plan.ProcessWide, report);
            if (!NothingTaken(report))
            {
                KeepAdvice(before.Root, report);
            }

            await VerifyAsync(before, plan, overlay, settling, report, cancellationToken);
            report.Markers = [.. Markers.Read(before.Root).Where(marker => Markers.IsConverts(marker.Kind))];
            report.Changed = [.. overlay.Changed().Select(change => ProcessFacts.Relative(before.Root, change.Path))];

            // The user's command, on what would be written — not inside join, which runs it on its own result.
            VerifyCommandReport? command = null;
            if (report.Failures.Count == 0 && options.Into is null && options.VerifyCommand is { } verifyCommand && report.Changed.Count > 0)
            {
                command = await Verification.RunCommandAsync(verifyCommand, before.Root, overlay, options.Inventory.WorkDirectory ?? Workspace.DefaultFor(before.Input.Path), log, cancellationToken);
                if (command.ExitCode != 0)
                {
                    report.Failures.Add(command.TimedOut
                        ? $"your command did not finish in {Verification.CommandTimeout.TotalMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture)} minutes: {verifyCommand}"
                        : $"your command failed (exit {command.ExitCode?.ToString(System.Globalization.CultureInfo.InvariantCulture)}) in a copy with convert's result: {verifyCommand}");
                }

                Phase(report, "your command");
            }

            if (report.Changed.Count > 0 || report.Failures.Count > 0)
            {
                var compared = report.Same is not null;
                report.Verification = Verification.Of(
                    new VerifiedStages(report.Built, compared ? true : null, compared ? true : null, RuleErrors: report.RuleErrors.Count),
                    report.Services.SelectMany(service => service.Differences),
                    command,
                    differencesFail: true,
                    inPart: report.InPart);
            }

            // No service to take: the reference added to look is taken back, and nothing is said of it ("nothing written", "1 file written").
            var nothing = options.Into is null && NothingTaken(report);
            if (nothing)
            {
                report.Changed.Clear();
                report.Notes.RemoveAll(note => packages?.Notes.Contains(note) == true);
            }

            if (report.Failures.Count == 0 && !options.DryRun && options.Into is null && !nothing)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    // ms-sample, simple-store: "Wrote 0 files." beside "(nothing written)".
                    var written = overlay.WriteToDisk().Select(Path.GetFullPath).Union(packages?.Changed ?? [], StringComparer.OrdinalIgnoreCase).Count();
                    report.Written = written > 0;
                    if (written > 0)
                    {
                        log($"Wrote {written} files.");
                    }
                }
                catch (NotWrittenException exception)
                {
                    report.Failures.Add($"{ProcessFacts.Relative(before.Root, exception.File)} {exception.Why}");
                }
            }

            report.Changed = nothing ? [] : [.. report.Changed.Union((packages?.Changed ?? []).Select(file => ProcessFacts.Relative(before.Root, file)), StringComparer.OrdinalIgnoreCase)];
            if (leftOut is not null && report.Failures.Count == 0 && UsersOutside(before.Root, leftOut.Value, report.Changed) is { } users)
            {
                report.Notes.Insert(0, users);
            }

            if (report.Written)
            {
                kept = packages;
                kept?.Kept();
            }

            Phase(report, "write");
            return (report, ExitCode(report));
        }
        finally
        {
            Files.Overlay = null;
            loaded?.Dispose();
            options.Inventory.Loaded = null;
            var brought = packages?.Changed.ToList() ?? [];
            if (kept is null)
            {
                packages?.Undo();
            }

            // What its builds in the tree rewrote besides (eShop's ClientApp's protoc output, LF): as it was.
            foreach (var file in await BuildLeftovers.RestoreAsync(directory, changedBefore, overlay.Changed().Select(change => change.Path).Concat(overlay.Removed()).Concat(brought), CancellationToken.None))
            {
                done?.Notes.Add($"{(done.Root.Length > 0 ? ProcessFacts.Relative(done.Root, file) : file)}: rewritten by a build with other line endings only — restored from git");
            }
        }
    }

    /// <summary>Whether there are services and convert can take none: their framework, most often ("Converted Confab.sln", exit 0, was said of three on net5.0).</summary>
    internal static bool NothingTaken(ConvertReport report) => report.Services.Count > 0 && report.Services.TrueForAll(service => service.Outcome == "not taken");

    /// <summary>2 when a step did not hold, or there was no service to take, nothing written; else 1 where markers are left, 0 where none is.</summary>
    private int ExitCode(ConvertReport report) => report.Failures.Count > 0 || (options.Into is null && NothingTaken(report)) ? 2 : report.Markers.Count > 0 || report.RuleErrors.Count > 0 ? 1 : 0;

    /// <summary>
    /// The services that did not build before convert — their own projects or what they reference,
    /// restore included; a test project of the solution that does not is not theirs.
    /// </summary>
    private List<string> NotBuilt(InventoryDocument before) =>
        [.. Services(before).Where(host => host.BuildError is not null).GroupBy(host => host.BuildError!.Split('\n')[0], host => host.Service, StringComparer.Ordinal)
            // As the tree is now, edits after convert's last run included: eShop's CS9113 came of convert's own content-root
            // marker done to the letter, and "before convert" read as the solution's own fault.
            // What fails for every service alike is one reason: food-delivery's nine told one package's error nine times.
            .Select(same => $"{Listed([.. same])} {(same.Count() == 1 ? "does" : "do")} not build as the tree is now — before this run of convert, with what was edited since its last (a marker done, say): {same.Key}")];

    private static string Listed(List<string> names) => names.Count == 1 ? names[0] : $"{string.Join(", ", names[..^1])} and {names[^1]}";

    /// <summary>
    /// The services that reference FusionModules where the restore failed and resolved no version of it: without the package
    /// the compilation has no ModuleBase, and each was "not taken — the project does not reference FusionModules", exit 0,
    /// nothing written (the eShop bench on Linux: its MAUI projects need workloads the machine has not, and a project that
    /// cannot be evaluated fails the restore of the whole solution).
    /// </summary>
    internal static List<string> NotRestored(InventoryDocument before)
    {
        var restore = before.Errors.Where(error => error.Stage == "restore").ToList();
        if (restore.Count == 0)
        {
            return [];
        }

        var services = before.Hosts.Select(host => host.Project).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var unresolved = before.Projects
            .Where(project => services.Contains(project.Path) && project.PackageReferences.Any(package => package.Id == "FusionModules" && package.Resolved is null))
            .Select(project => project.Path)
            .Order(StringComparer.Ordinal)
            .ToList();
        if (unresolved.Count == 0)
        {
            return [];
        }

        var first = restore.Select(error => $"{error.Subject}: {error.Message.Split('\n')[0]}").Take(3);
        return [$"the solution does not restore, and FusionModules is not resolved in {string.Join(", ", unresolved)}: {string.Join("; ", first)} — restore it (dotnet restore) and run convert again; a project that cannot be restored on this machine (a workload missing) fails the restore of all"];
    }

    /// <summary>
    /// Services that each map a Blazor application (MapRazorComponents&lt;App&gt;): one host runs one, and join leaves the
    /// others out — eShop: convert made WebhookClient a module with markers, and join then said to
    /// leave it out of the join, the work done for nothing. Said by convert, before it converts: a line.
    /// </summary>
    internal static List<string> BlazorApps(string root, IEnumerable<HostInfo> services)
    {
        var apps = new List<string>();
        foreach (var service in services)
        {
            var directory = Path.GetDirectoryName(Path.Combine(root, service.Project ?? string.Empty));
            if (directory is null || !Directory.Exists(directory))
            {
                continue;
            }

            var place = SourceTree.Files(directory, "*.cs")
                .Select(file => (File: file, Line: Array.FindIndex(Files.ReadAllLines(file), line => line.Contains("MapRazorComponents<", StringComparison.Ordinal) && !line.TrimStart().StartsWith("//", StringComparison.Ordinal)) + 1))
                .FirstOrDefault(found => found.Line > 0);
            if (place.File is not null)
            {
                apps.Add($"{service.Service} ({ProcessFacts.Relative(root, place.File)}:{place.Line.ToString(System.Globalization.CultureInfo.InvariantCulture)})");
            }
        }

        return apps.Count < 2
            ? []
            : [$"{string.Join(", ", apps)} each map a Blazor application (MapRazorComponents<App>): one host runs one, and join leaves the others out of the join — the one that stays apart, keep it out of convert too: remove its FusionModules reference before convert, or after it what convert wrote it with the reference — its Module.cs, the statements it moved, an authentication scheme it renamed (`git diff` of its project shows them all)"];
    }

    /// <summary>
    /// The services convert takes that the solution's Debug configuration does not build — join stops on
    /// each at input (simple-store: Checkout.API left out of the .slnx's Debug build, convert said nothing).
    /// </summary>
    internal static List<string> NotBuiltBySolution(InventoryDocument before, IEnumerable<HostInfo> taken)
    {
        if (before.Input.Solution is not { Length: > 0 } solution || Path.Combine(before.Root, solution) is var path && !Files.Exists(path))
        {
            return [];
        }

        var services = taken.ToList();
        solution = SolutionReader.FilteredSolution(path) is { } filtered ? ProcessFacts.Relative(before.Root, filtered) : solution;
        return [.. SolutionFile.NotBuiltInDebug(path).SelectMany(entry => services
            .Where(host => string.Equals(Path.GetFullPath(Path.Combine(before.Root, host.Project)), entry.Project, StringComparison.OrdinalIgnoreCase))
            .Select(host => $"{host.Service}: not built in the solution's configuration {entry.Configuration} ({solution}:{entry.Line.ToString(System.Globalization.CultureInfo.InvariantCulture)}) — convert converts it, and join stops on it: let the solution build it, or leave the service out of the join"))];
    }

    /// <summary>What a run on a solution filter does not see: an AppHost the filter leaves out, whose environment the services run without; services it leaves out that did not start.</summary>
    internal static List<string> OutsideFilter(InventoryDocument before, (string Solution, List<string> Projects) leftOut, List<string> notStarted)
    {
        var notes = new List<string>();
        if (before.Projects.All(project => !project.InSolution || project.Kind != "aspire-host") &&
            leftOut.Projects.Where(project => Joiner.IsAppHost(Files.ReadAllText(project))).Select(project => ProcessFacts.Relative(before.Root, project)).ToList() is { Count: > 0 } appHosts)
        {
            notes.Add($"{string.Join(", ", appHosts)}: an Aspire AppHost of {Path.GetFileName(leftOut.Solution)} the filter leaves out — the services are probed without the environment it gives them; add it to the filter where they do not start or start otherwise");
        }

        if (notStarted.Count > 0)
        {
            notes.Add($"{string.Join(", ", notStarted.Order(StringComparer.Ordinal))}: outside the filter, probed as last built, and not started — not taken by convert, so not a failure");
        }

        return notes;
    }

    /// <summary>
    /// The projects of the solution a filter leaves out that reference one convert changed: neither edited nor compiled
    /// here. A filter of four services: exit 1, and three test projects outside it no longer built.
    /// </summary>
    internal static string? UsersOutside(string root, (string Solution, List<string> Projects) leftOut, IEnumerable<string> changed)
    {
        var files = changed.Select(file => Path.GetFullPath(Path.Combine(root, file))).ToList();
        var users = leftOut.Projects
            .Where(project => ProjectReferences.Reach(project).Skip(1).Any(directory => files.Any(file => file.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))))
            .Select(project => ProcessFacts.Relative(root, project))
            .Order(StringComparer.Ordinal)
            .ToList();
        return users.Count == 0
            ? null
            : $"{users.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)} project(s) outside the filter reference what convert changed: {string.Join(", ", users)} — neither edited nor compiled by this run; build {ProcessFacts.Relative(root, leftOut.Solution)}, and where one does not build, add it to the filter and run convert again from the sources as they were";
    }

    /// <summary>The executable projects whose program calls UseModuleRouting: a host of modules, join's.</summary>
    internal static List<string> HostsOfModules(InventoryDocument before) =>
        [.. before.Projects.Where(IsService)
            .Where(project => Path.Combine(before.Root, Path.GetDirectoryName(project.Path) ?? "", "Program.cs") is var program && Files.Exists(program) &&
                              Files.ReadAllText(program).Contains("UseModuleRouting(", StringComparison.Ordinal) &&
                              // A converted service routes its own module too: the host has none of its own.
                              !ProcessFacts.HasModule(Path.Combine(before.Root, project.Path)))
            .Select(project => project.Path)];

    /// <summary>
    /// The services the probe could not start before convert: what convert compares them by is
    /// their failure, which the conversion cannot be proved against — and join leaves such a module
    /// uncompared. Each reason once, with the exception's first line and the probe's hint, and the services
    /// it is of; then, once, what to do (eShopOnAbp's eight each told it, 0.24's check).
    /// </summary>
    internal static List<string> NotStarted(IEnumerable<HostInfo> services)
    {
        var failed = services.Where(host => host.Runtime is { Status: "failed" }).ToList();
        List<string> lines = [.. failed.GroupBy(WhyNotStarted, host => host.Service, StringComparer.Ordinal)
            .Select(same => $"{Listed([.. same])} {(same.Count() == 1 ? "does not start as it is" : "do not start as they are")}, before convert{same.Key}")];
        if (lines.Count > 0)
        {
            lines.Add($"convert proves a conversion by what each service composes when it starts. Make {(failed.Count == 1 ? "it" : "them")} start under the probe, then run convert again: " +
                      $"a setting a service lacks is given with --env {(failed.Count == 1 ? failed[0].Service : "<service>")}:NAME=VALUE (Jwt__Key=…), a server it waits for is started or made optional.");
        }

        return lines;
    }

    private static string WhyNotStarted(HostInfo host) => Inventory.FirstError(host.Runtime!) is { } error
        ? $": {(error.Type is null ? "" : error.Type + ": ")}{error.Message.Split('\n')[0].Trim()}{(error.Hint is null ? "" : " — " + error.Hint)}"
        : "";

    /// <summary>
    /// The inventory of the solution as it is, taken now — its hosts built in place — or read from
    /// --before when it is not older than the sources. The markers an earlier run left stay on disk:
    /// comments, they change nothing a host composes; convert takes them out in memory.
    /// </summary>
    private async Task<(InventoryDocument Before, ConvertReport Report)> InventoryBeforeAsync(CancellationToken cancellationToken)
    {
        // What each statement adds decides, where it can, what the application-wide lists would.
        options.Inventory.Statements = true;

        // Of the hosts that can be modules: a net6.0 service is not one convert takes.
        options.Inventory.StatementsForModulesOnly = true;
        options.Inventory.OneHostPerProject = true;

        if (options.Before is null && InputResolver.Resolve(options.Inventory.Path) is var input)
        {
            options.Inventory.Loaded = loaded = Load(input.Solution ?? input.Project!);
        }

        var inventoryPhases = new List<ConvertPhase>();
        var before = options.Before is { } path
            ? await Program.ReadAsync(path)
            : await InventoryAsync(options.Inventory, inventoryPhases, "inventory before", cancellationToken);
        var report = new ConvertReport { Solution = before.Input.Path };
        Phase(report, options.Before is null ? "inventory before" : "inventory before (read)");
        report.Phases.AddRange(inventoryPhases);

        // An inventory older than the sources describes another solution: stop before the long work.
        if (options.Before is not null && before.Sources is { } sources &&
            SourceFingerprint.Changed(sources, before.Root, before.Projects) is { Count: > 0 } stale)
        {
            throw new InventoryInputException(
                $"{options.Before} is older than the sources: {string.Join(", ", stale.Take(5))}{(stale.Count > 5 ? $" and {stale.Count - 5} more" : string.Empty)} changed since. Take the inventory again, or leave --before out.");
        }

        return (before, report);
    }

    /// <summary>The solution as loaded, as converted, and what one process has one of, read while the programs were as the inventory saw them.</summary>
    private sealed record ConvertPlan(
        Solution Original,
        Solution Converted,
        ProcessWideFacts ProcessWide);

    private LoadedSolution Load(string path) => new(path, new Workspace(options.Inventory.WorkDirectory ?? Workspace.DefaultFor(path), options.Inventory.Configuration));

    /// <summary>
    /// The solution loaded as the inventory's build sees it, the markers of an earlier run taken out,
    /// and every service of it converted, in memory; MOD0016 on every project unless --keep-contexts.
    /// Nothing written.
    /// </summary>
    private async Task<ConvertPlan> PlanAsync(InventoryDocument before, ConvertReport report, CancellationToken cancellationToken)
    {
        log($"Opening {Converter.FromHere(before.Input.Path)}");
        loaded ??= Load(before.Input.Path);
        var original = await loaded.OpenAsync(cancellationToken);
        foreach (var diagnostic in loaded.Loaded.Diagnostics.Where(diagnostic => diagnostic.Kind == WorkspaceDiagnosticKind.Failure && !LoadedSolution.IsAudit(diagnostic.Message)).Take(5))
        {
            report.Notes.Add("Workspace: " + diagnostic.Message);
        }

        Phase(report, "load the solution");
        var solution = await WithoutMarkersAsync(original, cancellationToken);
        foreach (var info in before.Projects.Where(IsTaken))
        {
            var conversion = new ServiceConversion
            {
                Project = info.Path,
                Service = before.Hosts.FirstOrDefault(host => host.Project == info.Path)?.Service,
            };
            conversion.KeptBack = options.KeptBack.GetValueOrDefault(conversion.Name);
            report.Services.Add(conversion);
            solution = await ConvertProjectAsync(solution, info, before, conversion, cancellationToken);

            // Converted, its program is written as it was read: the functions' statements where their calls were.
            if (conversion.Outcome == "converted" && ProjectOf(original, before.Root, info) is { } own && loaded.Unfolded.Where(pair => pair.Key.ProjectId == own.Id).ToList() is { Count: > 0 } unfolded)
            {
                original = await loaded.AsOnDiskAsync(original, own.Id, cancellationToken);
                foreach (var (id, functions) in unfolded)
                {
                    report.Notes.Add($"{ProcessFacts.Relative(before.Root, original.GetDocument(id)!.FilePath!)}: {string.Join(", ", functions)}, called once each, put in place of the calls — their statements are the program's, and go where each belongs");
                }
            }
        }

        Phase(report, "services");

        // Modules or programs, as convert writes them: what a converted service's program keeps — a
        // package's call such as AddCarter() — registers for the program, not for its module, and
        // the startup check does not compare it. The inventory before counted it as the future
        // module's; a run over this result reads it as the program's, and says the same. Nothing moved,
        // and everything is the program's: SaaStack's one call registers it all and builds the application,
        // no statement on its own, and the markers "each module registers its own" were gone with the second run. One an earlier run
        // converted is no different: a worker's empty module is loaded by no web host, and its program's registrations read as the module's
        // (ClassifiedAds.Migrator: three markers with the second run).
        var kept = report.Services.Where(conversion => conversion.Outcome is "converted" or "unchanged" && conversion.Service is not null)
            .ToDictionary(conversion => conversion.Service!, StringComparer.OrdinalIgnoreCase);
        before.Collisions.Services = Collisions.Services(before.Hosts, (host, index) =>
            IsPrograms(kept.GetValueOrDefault(host.Service), index));
        SplitPackageServices(before);
        report.Collisions = CollisionPlaces(before, (service, index) =>
            kept.TryGetValue(service, out var conversion) && conversion.KeptRegistrations.TryGetValue(index, out var place)
                ? $"{ProcessFacts.Relative(before.Root, place.File)}:{place.Line}"
                : null, (service, id) =>
            kept.TryGetValue(service, out var conversion) && conversion.StatementPlaces.TryGetValue(id, out var place)
                ? $"{ProcessFacts.Relative(before.Root, place.File)}:{place.Line}"
                : null);
        var withModules = solution;
        // On its own after a join that kept the contexts: join hands its own flag over.
        if (options.Into is null && !options.KeepContexts && Joiner.KeepsContexts(before.Root))
        {
            options.KeepContexts = true;
            report.Notes.Add($"--keep-contexts, as join was given it ({Joiner.DecisionsFile})");
        }

        if (!options.KeepContexts)
        {
            solution = await EntityConfigurationsAsync(solution, report, before.Root, cancellationToken);
            Phase(report, "MOD0016");
        }
        else
        {
            report.Notes.Add(KeepContextsNote(PreparedContexts(before.Root)));
        }

        // What one process has one of, read while the programs are as the inventory saw them: the disk.
        // The markers are about every service of the solution that is a module — converted now, on
        // an earlier run, or by another command's selection —, whichever services this run took.
        var processWide = ProcessFacts.ProcessWide(before, Services(before));
        report.EntityConfigurationFiles = [.. (await ChangesAsync(withModules, solution, cancellationToken)).Select(change => ProcessFacts.Relative(before.Root, change.Path))];
        return new ConvertPlan(original, solution, processWide);
    }

    /// <summary>Whether a registration, by its index in the host's services, stays the program's as convert writes the service.</summary>
    internal static bool IsPrograms(ServiceConversion? conversion, int registration) =>
        conversion is not null && (conversion.Moved == 0 || conversion.KeptRegistrations.ContainsKey(registration));

    private static Project? ProjectOf(Solution solution, string root, ProjectInfo info) =>
        System.IO.Path.GetFullPath(System.IO.Path.Combine(root, info.Path)) is var full
            ? solution.Projects.FirstOrDefault(candidate => string.Equals(candidate.FilePath, full, StringComparison.OrdinalIgnoreCase))
            : null;

    /// <summary>The solution with the MODULE-JOIN markers of an earlier run taken out of its documents: they are written anew from what is found now.</summary>
    private static async Task<Solution> WithoutMarkersAsync(Solution solution, CancellationToken cancellationToken)
    {
        foreach (var document in solution.Projects.SelectMany(project => project.Documents).ToList())
        {
            var text = await document.GetTextAsync(cancellationToken);
            if (text.ToString() is var content && content.Contains(Markers.Tag, StringComparison.Ordinal) && Markers.Strip(content, Markers.IsConverts) is { Removed: > 0 } stripped)
            {
                solution = solution.WithDocumentText(document.Id, Microsoft.CodeAnalysis.Text.SourceText.From(stripped.Text, text.Encoding));
            }
        }

        return solution;
    }

    /// <summary>The hosts of the solution that are services: executables, not tests or AppHosts.</summary>
    private List<HostInfo> Services(InventoryDocument before) =>
        [.. before.Hosts.Where(host => before.Projects.FirstOrDefault(project => project.Path == host.Project) is { } info && IsTaken(info))];

    /// <summary>
    /// Whether convert would make this service a module: a framework FusionModules runs on, and
    /// FusionModules referenced — by its project file, or by a Directory.Build.props above it.
    /// </summary>
    private static bool Takes(InventoryDocument before, HostInfo host) => WhyNotTaken(before, host) is null;

    private static string? WhyNotTaken(InventoryDocument before, HostInfo host)
    {
        if (before.Projects.FirstOrDefault(project => project.Path == host.Project) is not { } info)
        {
            return null;
        }

        if (!Frameworks.CanBeModule(info.TargetFrameworks))
        {
            return $"targets {string.Join(", ", info.TargetFrameworks)}";
        }

        var file = System.IO.Path.GetFullPath(System.IO.Path.Combine(before.Root, info.Path));
        return Files.Exists(file) && !ProjectReferences.HasFusionModules(file) ? "it does not reference FusionModules" : null;
    }

    /// <summary>A service convert takes: an executable that is not a test, an AppHost, or a project it was told is none.</summary>
    private bool IsTaken(ProjectInfo project) => IsService(project) && !options.Excluded.Contains(project.Path);

    /// <summary>Convert's own edits made, each with the files as they were; and the cards left a marker.</summary>
    private sealed class Settling
    {
        public List<(Card Card, Dictionary<string, string> Originals)> Applied { get; } = [];

        public List<Card> Marked { get; } = [];

        /// <summary>The files the cards' places are in, as they were when the cards were written.</summary>
        public Dictionary<string, string[]> Found { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// An .editorconfig that raises every analyzer diagnostic to an error makes one of the advice convert leaves (a context it does not split, a
    /// statement that can move later), and the converted solution would not build: the two rules are set back to what they are, below that line.
    /// </summary>
    private static void KeepAdvice(string root, ConvertReport report)
    {
        string[] rules = ["MOD0015", "MOD0016"];
        foreach (var name in new[] { ".editorconfig", ".globalconfig" })
        {
            var path = System.IO.Path.Combine(root, name);
            if (!Files.Exists(path))
            {
                continue;
            }

            var text = Files.ReadAllText(path);
            var missing = rules.Where(rule => !text.Contains($"dotnet_diagnostic.{rule}.severity", StringComparison.OrdinalIgnoreCase)).ToList();
            if (missing.Count == 0 || Modularize.Repository.RaisedLines(text).FirstOrDefault() is not { } raised)
            {
                continue;
            }

            var newLine = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            var at = text.IndexOf(raised, StringComparison.Ordinal) + raised.Length;
            Markers.Write(path, text.Insert(at, string.Concat(missing.Select(rule => $"{newLine}dotnet_diagnostic.{rule}.severity = suggestion"))));
            report.Settled.Add($"severity: {name} raises every analyzer diagnostic to an error, and {string.Join(" and ", missing)} are advice on what can move into a module: they stay suggestions there");
        }
    }

    /// <summary>
    /// What convert finds across the solution as converted — in memory —: what it can make itself it
    /// makes, proved by the compilation that follows; what does not stop one host's start is a line of
    /// the report; a MODULE-JOIN marker only for what is left (29.11.2026).
    /// </summary>
    private Settling EditsAndMarkers(InventoryDocument before, ProcessWideFacts processWide, ConvertReport report)
    {
        var settling = new Settling();
        var modules = Services(before).Where(host => ProcessFacts.HasModule(System.IO.Path.Combine(before.Root, host.Project))).ToList();
        var cards = FindCards(before, modules, processWide, report);

        // The files as the cards read them: a marker's lines are mapped through convert's own edits.
        foreach (var file in cards.SelectMany(card => card.Places).Select(place => System.IO.Path.GetFullPath(System.IO.Path.Combine(before.Root, place.File))).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (Files.Exists(file))
            {
                settling.Found[file] = Files.ReadAllLines(file);
            }
        }

        foreach (var card in cards)
        {
            if (Settle.Of(card) == Settlement.Apply && Settle.Apply(before.Root, card) is { } originals)
            {
                settling.Applied.Add((card, originals));
            }
            else
            {
                Unmade(settling, card, report);
            }
        }

        return settling;
    }

    /// <summary>A card convert does not make: a marker, or a line of the report, by the rule.</summary>
    private static void Unmade(Settling settling, Card card, ConvertReport report)
    {
        if (Settle.Unmade(card) == Settlement.Mark)
        {
            settling.Marked.Add(card);
        }
        else
        {
            report.Behaviour.Add(Settle.Line(card));
        }
    }

    /// <summary>
    /// The conversion proved, in memory: the changed projects compiled in the tool's process — an edit
    /// of convert's own whose files do not compile undone alone, its card a marker or a line; anything
    /// else that does not compile a failure —; the markers put in; then each changed host probed from
    /// what was compiled, as soon as it is put together, and compared with what it composed before.
    /// </summary>
    private async Task VerifyAsync(InventoryDocument before, ConvertPlan plan, Overlay overlay, Settling settling, ConvertReport report, CancellationToken cancellationToken)
    {
        var directory = System.IO.Path.Combine(options.Inventory.WorkDirectory ?? Workspace.DefaultFor(before.Input.Path), "convert", Guid.NewGuid().ToString("N"));
        ProjectEmitter emitter;
        while (true)
        {
            emitter = new ProjectEmitter(await WithOverlayAsync(plan.Converted, overlay, cancellationToken), plan.Original, before.Projects, directory, before.Root, overlay, new Workspace(options.Inventory.WorkDirectory ?? Workspace.DefaultFor(before.Input.Path), options.Inventory.Configuration).GlobalProperties);
            var failures = await emitter.EmitAllAsync(cancellationToken);
            if (failures.Count == 0)
            {
                break;
            }

            var files = failures.SelectMany(failure => failure.Files).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var culprits = settling.Applied.Where(item => item.Originals.Keys.Any(file => files.Contains(System.IO.Path.GetFullPath(file)))).ToList();
            if (culprits.Count == 0)
            {
                foreach (var (project, errors, _, problem) in failures)
                {
                    report.Failures.Add(problem ?? $"{project} does not compile once converted: {string.Join("; ", errors.Take(5))}");
                }

                report.Built = false;
                Phase(report, "compile");
                return;
            }

            foreach (var item in culprits)
            {
                Settle.Undo(item.Originals);
                settling.Applied.Remove(item);
                Unmade(settling, item.Card, report);
                report.Notes.Add($"convert's {item.Card.Kind} edit does not compile; undone, a marker or a line as it would be without it ({item.Card.Title})");
            }
        }

        // Every edit with its place: arcade's guard in shared code (one-per-process) and its settings value
        // (settings-key) were made in files no service's block names.
        report.Settled.AddRange(settling.Applied.Select(item => Settle.Line(item.Card) + Settle.EditedAt(item.Card)));
        report.SchemesRenamed = settling.Applied.Any(item => item.Card.Kind == "auth-scheme");
        report.KeyedTypes.UnionWith(settling.Applied.Where(item => item.Card.Kind == "service-collision").Select(item => item.Card.Key["service-collision|".Length..]));
        (report.RuleErrors, var notRun) = await emitter.BrokenRulesAsync(cancellationToken);
        if (notRun.Count > 0)
        {
            report.Notes.Add($"run dotnet build: it may stop at a rule convert did not check. The analyzers {string.Join(", ", notRun)} need a newer compiler than convert has, and warnings are errors here");
        }

        Phase(report, "compile");

        // A card whose first place is no C# — eShop's route-collision of two `@page "/"`, Home.razor:1 first — stands at its
        // first place in C# (Program.cs:24), naming the others: a real collision was a line of the summary.
        Markers.CodeFirst(settling.Marked);
        Markers.Insert(before.Root, settling.Marked, settling.Found);
        foreach (var card in settling.Marked.Where(card => card.Places.FirstOrDefault() is not { Line: > 0 } place || !place.File.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)))
        {
            report.Notes.Add($"not written as a marker — no line of C# to stand above: {card.Kind}: {card.Title}");
        }

        Phase(report, "markers");

        // The inventory after: nothing built; each host convert changed probed from what was compiled,
        // its settings as convert leaves them; the others as the inventory before probed them.
        var inventory = After(options.Inventory, before.Input.Path, before);
        inventory.Targets = async (host, project, token) =>
            await emitter.HostAsync(project, token) is { } assembly ? new ProbeTarget(assembly, ContentRoot(project, overlay, directory)) : null;
        var inventoryPhases = new List<ConvertPhase>();
        var after = await InventoryAsync(inventory, inventoryPhases, "inventory after", cancellationToken);
        InventoryAfter = after;
        Phase(report, "inventory after");
        report.Phases.AddRange(inventoryPhases);

        report.Built = true;
        report.Same = Compare(before, after, report);
        var needy = options.Into is null ? NeedsModules(before, after) : [];
        report.Failures.AddRange(needy);
        report.NeedsOthers = needy.Count > 0;
        if (report.Same == false && needy.Count == 0)
        {
            report.Failures.Add("a host composes something else than before: see each service's 'differs'");
        }

        Phase(report, "compare");
    }

    /// <summary>
    /// The converted solution with what convert's run holds of its files: its own edits and markers in
    /// the C# documents and Razor files; a user-secrets id it changed in a project file, in the
    /// attribute the build generated from it.
    /// </summary>
    private static async Task<Solution> WithOverlayAsync(Solution solution, Overlay overlay, CancellationToken cancellationToken)
    {
        foreach (var (path, text) in overlay.All())
        {
            foreach (var id in solution.GetDocumentIdsWithFilePath(path))
            {
                if (solution.GetDocument(id) is { } document)
                {
                    if ((await document.GetTextAsync(cancellationToken)).ToString() != text)
                    {
                        solution = solution.WithDocumentText(id, Microsoft.CodeAnalysis.Text.SourceText.From(text, (await document.GetTextAsync(cancellationToken)).Encoding));
                    }
                }
                else if (solution.GetAdditionalDocument(id) is not null)
                {
                    solution = solution.WithAdditionalDocumentText(id, Microsoft.CodeAnalysis.Text.SourceText.From(text));
                }
            }

            if (path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".props", StringComparison.OrdinalIgnoreCase))
            {
                var was = UserSecretsId.Match(await File.ReadAllTextAsync(path, cancellationToken));
                var now = UserSecretsId.Match(text);
                if (was.Success && now.Success && was.Groups[1].Value != now.Groups[1].Value)
                {
                    var from = $"UserSecretsIdAttribute(\"{was.Groups[1].Value}\")";
                    var to = $"UserSecretsIdAttribute(\"{now.Groups[1].Value}\")";
                    foreach (var document in solution.Projects.SelectMany(project => project.Documents).ToList())
                    {
                        var content = (await document.GetTextAsync(cancellationToken)).ToString();
                        if (content.Contains(from, StringComparison.Ordinal))
                        {
                            solution = solution.WithDocumentText(document.Id, Microsoft.CodeAnalysis.Text.SourceText.From(content.Replace(from, to, StringComparison.Ordinal)));
                        }
                    }
                }
            }
        }

        return solution;
    }

    [GeneratedRegex(@"<UserSecretsId>\s*([^<]+?)\s*</UserSecretsId>")]
    private static partial Regex UserSecretsId { get; }

    /// <summary>
    /// Where a converted host reads its settings: its project's folder, or — where convert changed a
    /// file of it other than its C# (appsettings.json) — a copy of that folder, linked, with the
    /// changed files as convert leaves them.
    /// </summary>
    private static string? ContentRoot(ProjectInfo project, Overlay overlay, string directory)
    {
        var folder = System.IO.Path.GetDirectoryName(project.FullPath)!;
        var mine = overlay.All().Where(pair => pair.Path.StartsWith(folder + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                                               !pair.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)).ToList();
        if (mine.Count == 0)
        {
            return null;
        }

        var copy = System.IO.Path.Combine(directory, "content", $"{project.Name}-{Guid.NewGuid():N}");
        foreach (var file in SourceTree.Files(folder, "*").Where(file => File.Exists(file) && !mine.Any(pair => string.Equals(pair.Path, file, StringComparison.OrdinalIgnoreCase))))
        {
            var target = System.IO.Path.Combine(copy, System.IO.Path.GetRelativePath(folder, file));
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }

        foreach (var (path, text) in mine)
        {
            var target = System.IO.Path.Combine(copy, System.IO.Path.GetRelativePath(folder, path));
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
            File.WriteAllText(target, text);
        }

        return copy;
    }

    /// <summary>
    /// What convert finds across the solution, each a card that says, as a fact, whether its subject
    /// stops one host's start: Settle decides — convert's own edit, a line "differs in one host", or
    /// a marker. A marker comes only from a collision the inventory found that stops the start and
    /// has no edit convert makes: a service type the modules register otherwise (the startup check),
    /// an authentication scheme of one name whose rename did not hold, a table two modules map in
    /// one database. What one process has one of, a registration a program keeps back, a key, a
    /// store of secrets: convert's edit or a line.
    /// </summary>
    /// <summary>
    /// The service collisions only a package makes, apart (rule 11): the service type and every
    /// implementation from assemblies not the solution's — unless a line of the solution's code
    /// registers the type itself (AddSingleton&lt;IMongoClient&gt;(…), typeof(…)): that is the solution's
    /// registration, and collides.
    /// </summary>
    internal static void SplitPackageServices(InventoryDocument before) =>
        Collisions.Split(before.Collisions, Collisions.SolutionAssemblies(before), WrittenBySolution(before.Root));

    /// <summary>
    /// Whether a line of the solution's code registers a collision's service itself — by its type
    /// argument, typeof, or a ready object of its own type (AddSingleton(new MongoClient(…))): what the
    /// modules' records say at startup, read from the source. A package's method that makes a ready
    /// object in each module (MassTransit's IAgentRegistration under AddEntityFrameworkOutbox) writes none.
    /// </summary>
    internal static Func<ServiceCollision, bool> WrittenBySolution(string root)
    {
        var sources = root.Length > 0 ? Markers.Sources(root).Select(Files.ReadAllText).ToList() : [];
        return collision =>
        {
            var shortName = collision.ServiceType.Split(" [")[0].Split('<')[0].Split('.')[^1];
            var explicitly = new Regex($@"\b(Try)?Add(Keyed)?(Singleton|Scoped|Transient)\s*(<\s*([\w.]+\.)?{Regex.Escape(shortName)}\b|\(\s*new\s+([\w.]+\.)?{Regex.Escape(shortName)}\b)|typeof\s*\(\s*([\w.]+\.)?{Regex.Escape(shortName)}\s*\)");
            return sources.Any(text => explicitly.IsMatch(text));
        };
    }

    /// <summary>The types the services' own settings allow several modules to register: FusionModules:AllowedServiceCollisions, any of their files.</summary>
    internal static HashSet<string> AllowedCollisions(List<HostInfo> services) =>
        services.SelectMany(service => service.Configuration?.Values.AsEnumerable() ?? [])
            .SelectMany(file => file.Where(entry => entry.Key.Equals(TopologyConventions.AllowedServiceCollisionsKey, StringComparison.OrdinalIgnoreCase) ||
                                                    entry.Key.StartsWith(TopologyConventions.AllowedServiceCollisionsKey + ":", StringComparison.OrdinalIgnoreCase)))
            .SelectMany(entry => (entry.Value ?? string.Empty).Split(ListSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .ToHashSet(StringComparer.Ordinal);

    private static readonly char[] ListSeparators = [';', ','];

    [GeneratedRegex(@"^.*\.")]
    private static partial Regex Qualifier();

    private static List<Card> FindCards(InventoryDocument before, List<HostInfo> converted, ProcessWideFacts processWide, ConvertReport report)
    {
        var view = new SolutionView(before, converted);
        var cards = new List<Card>();
        var names = converted.Select(host => host.Service).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var unplaced = new List<(ServiceCollision Collision, List<ServiceSite> Sites)>();
        foreach (var collision in before.Collisions.Services.Where(collision => collision.ByModules))
        {
            var sites = collision.Sites.Where(site => names.Contains(site.Service)).ToList();
            if (sites.Count < 2)
            {
                continue;
            }

            // A set each module registers several of, read as a sequence, still stops the start:
            // FusionModules' check compares the sets. Whether it is one sequence for the host or one
            // per module is the owner's choice, which no line decides — a marker in the module classes.
            if (sites.All(site => site.Implementations.Count > 1))
            {
                unplaced.Add((collision, sites));
                continue;
            }

            // One method of the solution's, each service calling it with its own values: at its
            // declaration and at each service's call, words only — the owner picks the fix.
            if (collision.OwnValues)
            {
                cards.Add(Cards.OwnValuesCollision(view, collision, sites, before.Root));
                continue;
            }

            // Keyed by the service's name where every registration is a plain AddX<T, TImpl>() of the
            // services' own code and their own constructors take it: convert's edit, proved by the
            // build and --verify. Else a marker: the registrations convert cannot rewrite named, with
            // no edit of theirs, the consumers' edit as it would be.
            var card = Cards.ServiceCollision(view, collision, sites, before);
            if (card.Places.Count > 0)
            {
                if (Cards.KeyedRefusal(card, sites, view) is { } refused)
                {
                    card.Why += $" Keying them is not mechanical: {refused}.";
                    card.OwnersEdit = true;
                    foreach (var place in card.Places.Where(place => place.Became is { } became && became.Contains("AddKeyed", StringComparison.Ordinal) && !place.Quote.Contains(">()", StringComparison.Ordinal)))
                    {
                        place.Became = null;
                    }
                }

                cards.Add(card);
            }
            else
            {
                unplaced.Add((collision, sites));
            }
        }

        // One process has one bus, one scheduler: one registration in a host is composition, which
        // convert, writing services that still run alone, does not make. A line, with the recipe.
        var once = new List<Card>();
        foreach (var (type, all) in processWide.Once)
        {
            var sites = all.Where(site => names.Contains(site.Service)).ToList();
            if (sites.Count > 1)
            {
                if (Cards.OnePerProcess(view, type, sites, before.Root, names) is { } card)
                {
                    once.Add(card);
                }
                else
                {
                    report.Behaviour.Add($"{type}: {string.Join(", ", sites.Select(site => site.Service))} each start one with the same statement of its program — join makes it once in the host's program, and each service alone keeps its own");
                }
            }
        }

        // A startup collision no line of the services' own code registers: a marker in each module's
        // class — unless it is the package's own registrations of a bus one process has one of: then
        // that card is the marker, the collisions its reason (simple-store's MassTransit).
        // Rule 11: what a package registers in each module, no code of the solution's making it — a
        // line, not a marker; the startup check and MOD0014 leave it alone too.
        foreach (var collision in before.Collisions.PackageServices)
        {
            var type = collision.ServiceType.Split(" [")[0];
            var sites = collision.Sites.Where(site => names.Contains(site.Service)).ToList();
            if (sites.Count > 1)
            {
                report.PackageSequences.Add(type);
                report.Behaviour.Add($"{type}: a package registers its own in each module ({string.Join(", ", sites.Select(site => site.Service))}) — no code of the solution's registers it, and one host's checks leave it alone (rule 11)");
            }
        }

        var allowed = AllowedCollisions(converted);
        var solution = Collisions.SolutionAssemblies(before);
        foreach (var (collision, sites) in unplaced)
        {
            var type = collision.ServiceType.Split(" [")[0];
            var package = type.Split('.')[0];

            // Allowed by the services' own settings (FusionModules:AllowedServiceCollisions): the owner's answer, as the host's check takes it.
            if (allowed.Contains(type) || allowed.Contains(Qualifier().Replace(type, string.Empty)))
            {
                report.Notes.Add($"{type}: each module registers its own — allowed by FusionModules:AllowedServiceCollisions in the services' settings, as one host's check allows it there");
                continue;
            }

            // A package's own type only: the names of a solution's projects begin alike (Pitstop.Infrastructure.Messaging, Pitstop.VehicleManagementAPI).
            if (!(collision.ServiceAssembly is { Length: > 0 } declaring && solution.Contains(declaring)) && once.FirstOrDefault(card => card.Key["one-per-process|".Length..].StartsWith(package + ".", StringComparison.Ordinal) && sites.All(site => card.Services.Contains(site.Service))) is { } bus)
            {
                bus.StopsStart = true;
                bus.Why += $" The startup check stops one host's start on {type}, which {package} registers for each of them.";
                continue;
            }

            cards.Add(Cards.UnplacedCollision(view, collision, sites));
        }

        cards.AddRange(once);

        foreach (var (assembly, method, all) in processWide.Shared)
        {
            var callers = all.Where(names.Contains).ToList();
            if (callers.Count > 1 && Cards.SharedHostedOnce(view, assembly, method, callers, before.Root) is { } card)
            {
                cards.Add(card);
            }
        }

        cards.AddRange(Cards.ConvertStatements(report));
        cards.AddRange(Compatibility.Find(before, converted, view, before.Root));

        // arcade: "keep it so only where that one scheme is right" read as a way out — the guard kept, the comment
        // deleted, and the next run wrote the marker again. It says it is none.
        // arcade: convert's own guard in ConfigureArcadeServices returns before its AddJwtBearer for
        // every caller after the first, while the auth-scheme marker in that file said "a guard … is not seen".
        foreach (var guard in cards.Where(card => card.Kind == "one-per-process" && card.Places.Count == 1 && card.Places[0].Became is not null).ToList())
        {
            var at = guard.Places[0];
            foreach (var scheme in cards.Where(card => card.Kind == "auth-scheme" && card.Places.Any(place => place.File == at.File && place.Line > at.Line)))
            {
                scheme.Choice = scheme.Choice?.Replace(
                    "A guard that registers it once at run time is not seen: until join, each service runs alone.",
                    $"convert's one-per-process guard at {at.File}:{at.Line.ToString(System.Globalization.CultureInfo.InvariantCulture)} returns before this registration for every module after the first in one host: the first caller's scheme, with its options, serves every module. That keeps one host starting, and is no way out of this marker: convert writes it again while the calls differ — only one of the two ways above takes it away.",
                    StringComparison.Ordinal);
            }
        }

        GuardsWritten(cards, before.Root);

        // A card that may be a marker stands above a line of C#: where its first place is none, the
        // module classes of its services come first.
        foreach (var card in cards.Where(card => card.StopsStart && !(card.Places.FirstOrDefault() is { Line: > 0 } first && first.File.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))))
        {
            card.Places.InsertRange(0, card.Services.Select(service => Compatibility.ModuleClass(view, service)).OfType<CardPlace>());
        }

        return cards;
    }

    /// <summary>
    /// An auth-scheme marker below a one-per-process guard convert wrote a run before — in the file now, no card —
    /// says that guard, as the run that wrote it did (arcade: "a guard … is not seen" the next run).
    /// </summary>
    internal static void GuardsWritten(List<Card> cards, string root)
    {
        foreach (var scheme in cards.Where(card => card.Kind == "auth-scheme" && card.Choice is not null))
        {
            foreach (var place in scheme.Places.Where(place => place.Line > 0 && place.File.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)))
            {
                if (WrittenGuard(Path.Combine(root, place.File), place.Line) is { } guarded)
                {
                    scheme.Choice = scheme.Choice!.Replace(
                        "A guard that registers it once at run time is not seen: until join, each service runs alone.",
                        $"convert's one-per-process guard at {place.File}:{guarded.ToString(System.Globalization.CultureInfo.InvariantCulture)}, written a run before, returns before this registration for every module after the first in one host: the first caller's scheme, with its options, serves every module. That keeps one host starting, and is no way out of this marker: convert writes it again while the calls differ — only one of the two ways above takes it away.",
                        StringComparison.Ordinal);
                    break;
                }
            }
        }
    }

    /// <summary>
    /// The line of a one-per-process guard ahead of a line in its method — `if (services.Any(d => d.ImplementationType ==
    /// typeof(T))) { return …; }`, the method's first statement, as convert writes it —; null without one.
    /// </summary>
    internal static int? WrittenGuard(string file, int line)
    {
        if (!Files.Exists(file))
        {
            return null;
        }

        var text = Files.ReadAllText(file);
        var tree = Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(text);
        var root = tree.GetRoot();
        var lines = tree.GetText().Lines;
        if (line < 1 || line > lines.Count)
        {
            return null;
        }

        var position = lines[line - 1].Start;
        var method = root.FindToken(position).Parent?.AncestorsAndSelf().OfType<MethodDeclarationSyntax>().FirstOrDefault();
        if (method?.Body is not { Statements: [IfStatementSyntax first, ..] } ||
            first.SpanStart >= position ||
            !System.Text.RegularExpressions.Regex.IsMatch(first.Condition.ToString(), @"\.Any\(\s*\w+\s*=>\s*\w+\.(ImplementationType|ServiceType)\s*==\s*typeof\(") ||
            !first.Statement.DescendantNodesAndSelf().OfType<ReturnStatementSyntax>().Any())
        {
            return null;
        }

        return first.Line();
    }

    /// <summary>The solution as convert sees it for markers: paths relative to it, a service's own directories.</summary>
    private sealed class SolutionView(InventoryDocument before, List<HostInfo> services) : ISolutionView
    {
        public string Relative(string path) => ProcessFacts.Relative(before.Root, path);

        public string Shown(string path) => Markers.Shown(before.Root, Relative(path));

        public List<string> OwnDirectories(string service)
        {
            if (services.FirstOrDefault(host => string.Equals(host.Service, service, StringComparison.OrdinalIgnoreCase)) is not { } host ||
                before.Projects.FirstOrDefault(project => project.Path == host.Project) is not { } info)
            {
                return [];
            }

            var others = before.Hosts.Where(other => other.Project != host.Project)
                .SelectMany(other => before.Projects.FirstOrDefault(project => project.Path == other.Project)?.TransitiveProjectReferences ?? [])
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            return [.. info.TransitiveProjectReferences.Where(reference => !others.Contains(reference)).Select(reference => System.IO.Path.GetDirectoryName(System.IO.Path.Combine(before.Root, reference))!)
                .Prepend(System.IO.Path.GetDirectoryName(System.IO.Path.Combine(before.Root, host.Project))!).Distinct(StringComparer.OrdinalIgnoreCase)];
        }
    }

    /// <summary>
    /// The files where an earlier convert, run without --keep-contexts, made DbSets extension
    /// members (MOD0016's "=> context.Set&lt;T&gt;()"), relative to the root: those contexts are not as
    /// they were, whatever this run's flag.
    /// </summary>
    internal static List<string> PreparedContexts(string root) =>
        [.. SourceTree.Files(root)
            .Where(file => ContextSetLambda.IsMatch(File.ReadAllText(file)))
            .Select(file => ProcessFacts.Relative(root, file))
            .Order(StringComparer.Ordinal)];

    /// <summary>What --keep-contexts did, by the code: nothing now, and what an earlier run made already.</summary>
    internal static string KeepContextsNote(IReadOnlyList<string> prepared) => prepared.Count == 0
        ? "--keep-contexts: the services' DbContexts are left as they are (no MOD0016)"
        : $"--keep-contexts: no MOD0016 now — but an earlier convert without the flag made the DbSets extension members already ({string.Join(", ", prepared.Take(6))}{(prepared.Count > 6 ? $", {prepared.Count - 6} more" : "")}): those DbContexts stay as that run left them";

    [GeneratedRegex(@"\bDbContext\s+context\)[\s\S]*?=>\s*context\.Set<")]
    private static partial Regex ContextSetLambda { get; }
}

/// <summary>What the inventory says each statement of one program added, read for one service.</summary>
