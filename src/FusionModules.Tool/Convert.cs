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

    /// <summary>--keep-contexts: leave the services' DbContexts as they are — no MOD0016.</summary>
    public bool KeepContexts { get; set; }
}

/// <summary>What convert did with one service, and what it left, statement by statement.</summary>
internal sealed class ServiceConversion
{
    public string Project { get; set; } = "";

    public string? Service { get; set; }

    /// <summary>converted | unchanged | not taken</summary>
    public string Outcome { get; set; } = "";

    public string? Reason { get; set; }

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

    /// <summary>
    /// Whether the solution built before convert, as the inventory before saw it — its restore and
    /// its hosts' builds; null when not known. A solution that did not build before is not counted
    /// as broken by convert.
    /// </summary>
    public bool? BuiltBefore { get; set; }

    public string? BuildOutput { get; set; }

    public bool? Same { get; set; }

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

    /// <summary>The service types convert registered keyed by each module's service, and the edit built.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public HashSet<string> KeyedTypes { get; } = new(StringComparer.Ordinal);

    /// <summary>Convert renamed the schemes several modules registered under one name, and the rename built.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool SchemesRenamed { get; set; }

    /// <summary>What behaves otherwise once the modules are one host and does not stop its start: each, a line — nothing in the code.</summary>
    public List<string> Behaviour { get; set; } = [];

    public List<string> Notes { get; set; } = [];

    /// <summary>How long each phase took, in order; an inventory's stages under its own name ("inventory before: build").</summary>
    public List<ConvertPhase> Phases { get; set; } = [];
}

/// <summary>One phase of a convert run and its wall-clock seconds.</summary>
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
    private MSBuildWorkspace? workspace;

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
        clock.Restart();
        var overlay = new Overlay();
        Files.Overlay = overlay;
        try
        {
            var (before, report) = await InventoryBeforeAsync(cancellationToken);
            report.Root = before.Root;
            if (NotBuilt(before) is { Count: > 0 } broken)
            {
                report.Failures.AddRange(broken);
                return (report, ExitCode(report));
            }

            var plan = await PlanAsync(before, report, cancellationToken);
            foreach (var (file, text) in await ChangesAsync(plan.Original, plan.Converted, cancellationToken))
            {
                overlay.Set(file, text.ToString());
            }

            var settling = EditsAndMarkers(before, plan.ProcessWide, report);
            await VerifyAsync(before, plan, overlay, settling, report, cancellationToken);
            report.Markers = Markers.Read(before.Root);
            report.Changed = [.. overlay.Changed().Select(change => ProcessFacts.Relative(before.Root, change.Path))];
            if (report.Failures.Count == 0 && !options.DryRun)
            {
                report.Written = overlay.WriteToDisk().Count > 0;
                log($"Wrote {report.Changed.Count} files.");
            }

            Phase(report, "write");
            return (report, ExitCode(report));
        }
        finally
        {
            Files.Overlay = null;
            workspace?.Dispose();
        }
    }

    /// <summary>2 when a step did not hold, nothing written; else 1 where markers are left, 0 where none is.</summary>
    private static int ExitCode(ConvertReport report) => report.Failures.Count > 0 ? 2 : report.Markers.Count > 0 ? 1 : 0;

    /// <summary>
    /// The services that did not build before convert — their own projects or what they reference,
    /// restore included; a test project of the solution that does not is not theirs.
    /// </summary>
    private static List<string> NotBuilt(InventoryDocument before) =>
        [.. Services(before).Where(host => host.BuildError is not null)
            .Select(host => $"{host.Service} does not build as it is, before convert: {host.BuildError!.Split('\n')[0]}")];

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

        var inventoryPhases = new List<ConvertPhase>();
        var before = options.Before is { } path
            ? await Program.ReadAsync(path)
            : await InventoryAsync(options.Inventory, inventoryPhases, "inventory before", cancellationToken);
        var report = new ConvertReport { Solution = before.Input.Path };
        Phase(report, options.Before is null ? "inventory before" : "inventory before (read)");
        report.Phases.AddRange(inventoryPhases);

        // An inventory older than the sources describes another solution: stop before the long work.
        if (options.Before is not null && before.Sources is { } sources &&
            SourceFingerprint.Changed(sources, before.Root) is { Count: > 0 } stale)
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

    /// <summary>
    /// The solution loaded as the inventory's build sees it, the markers of an earlier run taken out,
    /// and every service of it converted, in memory; MOD0016 on every project unless --keep-contexts.
    /// Nothing written.
    /// </summary>
    private async Task<ConvertPlan> PlanAsync(InventoryDocument before, ConvertReport report, CancellationToken cancellationToken)
    {
        log($"Opening {before.Input.Path}");
        workspace = MSBuildWorkspace.Create(new Workspace(options.Inventory.WorkDirectory ?? Workspace.DefaultFor(before.Input.Path), options.Inventory.Configuration).GlobalProperties
            .Select(property => property.Split('=', 2)).ToDictionary(pair => pair[0], pair => pair[1], StringComparer.OrdinalIgnoreCase));
        var original = before.Input.Kind == "project"
            ? (await workspace.OpenProjectAsync(before.Input.Path, cancellationToken: cancellationToken)).Solution
            : await workspace.OpenSolutionAsync(before.Input.Path, cancellationToken: cancellationToken);
        foreach (var diagnostic in workspace.Diagnostics.Where(diagnostic => diagnostic.Kind == WorkspaceDiagnosticKind.Failure).Take(5))
        {
            report.Notes.Add("Workspace: " + diagnostic.Message);
        }

        Phase(report, "load the solution");
        var solution = await WithoutMarkersAsync(original, cancellationToken);
        foreach (var info in before.Projects.Where(IsService))
        {
            var conversion = new ServiceConversion
            {
                Project = info.Path,
                Service = before.Hosts.FirstOrDefault(host => host.Project == info.Path)?.Service,
            };
            report.Services.Add(conversion);
            solution = await ConvertProjectAsync(solution, info, before, conversion, cancellationToken);
        }

        Phase(report, "services");

        // Modules or programs, as convert writes them: what a converted service's program keeps — a
        // package's call such as AddCarter() — registers for the program, not for its module, and
        // the startup check does not compare it. The inventory before counted it as the future
        // module's; a run over this result reads it as the program's, and says the same.
        var kept = report.Services.Where(conversion => conversion.Outcome == "converted" && conversion.Service is not null)
            .ToDictionary(conversion => conversion.Service!, StringComparer.OrdinalIgnoreCase);
        before.Collisions.Services = Collisions.Services(before.Hosts, (host, index) =>
            kept.TryGetValue(host.Service, out var conversion) && conversion.KeptRegistrations.ContainsKey(index));
        report.Collisions = CollisionPlaces(before, (service, index) =>
            kept.TryGetValue(service, out var conversion) && conversion.KeptRegistrations.TryGetValue(index, out var place)
                ? $"{ProcessFacts.Relative(before.Root, place.File)}:{place.Line}"
                : null, (service, id) =>
            kept.TryGetValue(service, out var conversion) && conversion.StatementPlaces.TryGetValue(id, out var place)
                ? $"{ProcessFacts.Relative(before.Root, place.File)}:{place.Line}"
                : null);
        var withModules = solution;
        if (!options.KeepContexts)
        {
            solution = await EntityConfigurationsAsync(solution, report, cancellationToken);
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

    /// <summary>The solution with the MODULE-JOIN markers of an earlier run taken out of its documents: they are written anew from what is found now.</summary>
    private static async Task<Solution> WithoutMarkersAsync(Solution solution, CancellationToken cancellationToken)
    {
        foreach (var document in solution.Projects.SelectMany(project => project.Documents).ToList())
        {
            var text = await document.GetTextAsync(cancellationToken);
            if (text.ToString() is var content && content.Contains(Markers.Tag, StringComparison.Ordinal) && Markers.Strip(content) is { Removed: > 0 } stripped)
            {
                solution = solution.WithDocumentText(document.Id, Microsoft.CodeAnalysis.Text.SourceText.From(stripped.Text, text.Encoding));
            }
        }

        return solution;
    }

    /// <summary>The hosts of the solution that are services: executables, not tests or AppHosts.</summary>
    private static List<HostInfo> Services(InventoryDocument before) =>
        [.. before.Hosts.Where(host => before.Projects.FirstOrDefault(project => project.Path == host.Project) is { } info && IsService(info))];

    /// <summary>Convert's own edits made, each with the files as they were; and the cards left a marker.</summary>
    private sealed class Settling
    {
        public List<(Card Card, Dictionary<string, string> Originals)> Applied { get; } = [];

        public List<Card> Marked { get; } = [];

        /// <summary>The files the cards' places are in, as they were when the cards were written.</summary>
        public Dictionary<string, string[]> Found { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// What convert finds across the solution as converted — in memory —: what it can make itself it
    /// makes, proved by the compilation that follows; what does not stop one host's start is a line of
    /// the report; a MODULE-JOIN marker only for what is left (29.11.2026).
    /// </summary>
    private static Settling EditsAndMarkers(InventoryDocument before, ProcessWideFacts processWide, ConvertReport report)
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

        report.Settled.AddRange(settling.Applied.Select(item => Settle.Line(item.Card)));
        report.SchemesRenamed = settling.Applied.Any(item => item.Card.Kind == "auth-scheme");
        report.KeyedTypes.UnionWith(settling.Applied.Where(item => item.Card.Kind == "service-collision").Select(item => item.Card.Key["service-collision|".Length..]));
        Phase(report, "compile");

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
        Phase(report, "inventory after");
        report.Phases.AddRange(inventoryPhases);

        report.Built = true;
        report.Same = Compare(before, after, report);
        if (report.Same == false)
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
                once.Add(Cards.OnePerProcess(view, type, sites, before.Root));
            }
        }

        // A startup collision no line of the services' own code registers: a marker in each module's
        // class — unless it is the package's own registrations of a bus one process has one of: then
        // that card is the marker, the collisions its reason (simple-store's MassTransit).
        foreach (var (collision, sites) in unplaced)
        {
            var type = collision.ServiceType.Split(" [")[0];
            var package = type.Split('.')[0];
            if (once.FirstOrDefault(card => card.Key["one-per-process|".Length..].StartsWith(package + ".", StringComparison.Ordinal) && sites.All(site => card.Services.Contains(site.Service))) is { } bus)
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

        // A card that may be a marker stands above a line of C#: where its first place is none, the
        // module classes of its services come first.
        foreach (var card in cards.Where(card => card.StopsStart && !(card.Places.FirstOrDefault() is { Line: > 0 } first && first.File.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))))
        {
            card.Places.InsertRange(0, card.Services.Select(service => Compatibility.ModuleClass(view, service)).OfType<CardPlace>());
        }

        return cards;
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
