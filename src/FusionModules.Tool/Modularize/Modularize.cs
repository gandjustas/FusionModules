using System.Globalization;
using System.Text.Json.Serialization;

namespace FusionModules.Tool.Modularize;

/// <summary><c>dotnet modules modularize</c>: evaluate's input, and the options of the construction and of the report.</summary>
internal sealed class ModularizeOptions
{
    /// <summary>The analysis' options: the input, the inventory, the formats and the output. The tests are read apart, as evaluate reads them for its radius.</summary>
    public EvaluateOptions Analysis { get; set; } = new();

    public string? Host { get; set; }

    /// <summary>How many points past the layout as it is the Markdown shows; the JSON has every variant.</summary>
    public int Variants { get; set; } = 6;

    public ConstructionOptions Construction { get; set; } = new();

    public bool NoHistory { get; set; }

    /// <summary>The variant to give steps for; null: the first point of the front past the layout as it is.</summary>
    public string? Variant { get; set; }

    /// <summary>
    /// The options that make the variants, as a command line gives them again: the run that verifies a step makes the same variants
    /// (it dropped --ceiling, and the variant it named was then another). An inventory given is taken again after the step, as after.json.
    /// </summary>
    public string Rerun()
    {
        var defaults = new ConstructionOptions();
        var parts = new List<string>();
        if (Host is not null)
        {
            parts.Add($"--host {Quote(Host)}");
        }

        if (Construction.Ceiling is { } ceiling)
        {
            parts.Add($"--ceiling {ceiling.ToString(CultureInfo.InvariantCulture)}");
        }
        else if (!Construction.CeilingShare.Equals(defaults.CeilingShare))
        {
            parts.Add($"--ceiling {Construction.CeilingShare.ToString(CultureInfo.InvariantCulture)}");
        }

        if (Construction.Floor != defaults.Floor)
        {
            parts.Add($"--floor {Construction.Floor.ToString(CultureInfo.InvariantCulture)}");
        }

        if (Construction.GroupBy != defaults.GroupBy)
        {
            parts.Add($"--group-by {Construction.GroupBy}");
        }

        if (Analysis.NoInventory)
        {
            parts.Add("--no-inventory");
        }
        else if (Analysis.InventoryFile is not null)
        {
            parts.Add("--inventory after.json");
        }

        return string.Concat(parts.Select(p => " " + p));
    }

    private static string Quote(string value) => value.Contains(' ', StringComparison.Ordinal) ? $"\"{value}\"" : value;
}

/// <summary>modularize.json (schemaVersion 1, design.md section 7).</summary>
internal sealed class ModularizeDocument
{
    public string Kind { get; init; } = "modularize";

    /// <summary>2: the summary, and each variant's shared entities by name.</summary>
    public int SchemaVersion { get; init; } = 2;

    public required string Tool { get; init; }

    public string? Label { get; init; }

    public required string Input { get; init; }

    /// <summary>What to read first: where the solution stands, what is proposed, what is yours to decide, and the first step.</summary>
    public ReportSummary? Summary { get; set; }

    public required ModularizeFacts Facts { get; init; }

    public required List<ModularizeAxis> Axes { get; init; }

    public required PhaseOne Phase1 { get; init; }

    public required List<ModularizeVariant> Variants { get; init; }

    /// <summary>The variants the Markdown shows, in its order.</summary>
    public required List<string> Shown { get; init; }

    public string? Chosen { get; init; }

    public List<Step> Steps { get; init; } = [];

    public List<string> Decisions { get; init; } = [];

    public List<string> Notes { get; init; } = [];
}

/// <summary>One edit of a step: what to do, and where. Only the fields an edit needs are set.</summary>
internal sealed record StepEdit
{
    /// <summary>
    /// create-project | add-to-solution | empty-project | package | framework | module-class | move | stays | namespace | visibility |
    /// internal | internals | reference | registration | scan | flag | mvc | nameof | host-reference | activate | validate | test-host |
    /// tests | severity | global-usings | ambiguity | invert | own-module | marker | web-host
    /// </summary>
    public required string Do { get; init; }

    public string? Path { get; init; }

    public string? Project { get; init; }

    public string? Type { get; init; }

    public string? File { get; init; }

    public int[]? Lines { get; init; }

    public string? To { get; init; }

    public string? Text { get; init; }

    public string? Rule { get; init; }

    public string? Why { get; init; }

    public List<string>? Items { get; init; }
}

/// <summary>What shows that a step is done: the commands, and what the next run of modularize should measure.</summary>
internal sealed class StepVerify
{
    public required List<string> Commands { get; init; }

    /// <summary>The types of the chosen variant still to move after this step, as the next run measures them.</summary>
    public required int MovedAfter { get; set; }

    /// <summary>Entries that must still be there: compare's endpoints before and after.</summary>
    public List<string> Entries { get; init; } = [];

    /// <summary>
    /// What the commands must show. Not -warnaserror: a solution's build has warnings of its own before any step (MyWarehouse:
    /// NuGet's audit), and a step answers for the ones it brings.
    /// </summary>
    public List<string> Expect { get; init; } =
    [
        "the build: no MOD diagnostic, and no warning the build before the step did not have",
        "compare: no endpoint and no registration lost — where the hosts can be probed",
        "the tests that passed before the step pass",
    ];
}

/// <summary>
/// The steps to a variant, the decisions they leave — a held module's with no step too — and the modules held as libraries,
/// by the variant's module index.
/// </summary>
internal sealed record StepPlan(List<Step> Steps, List<string> Decisions, IReadOnlySet<int> Held);

/// <summary>A step for a person or an agent (design.md section 7): one module, or one kind of work, at a time.</summary>
internal sealed class Step
{
    /// <summary>The step's place, counted from 1: set once the steps are in order.</summary>
    public int Order { get; set; }

    public required string Id { get; init; }

    /// <summary>framework | introduce | contracts | library | module | invert</summary>
    public required string Kind { get; init; }

    public required string Title { get; init; }

    public required string Why { get; init; }

    public List<StepEdit> Edits { get; init; } = [];

    /// <summary>What the source does not show and the checks must catch.</summary>
    public List<string> Unknown { get; init; } = [];

    public required StepVerify Verify { get; init; }

    public List<string> Decisions { get; init; } = [];
}

internal sealed class ModularizeFacts
{
    public int Types { get; init; }

    public int Entries { get; init; }

    public int Functions { get; init; }

    public int Ceiling { get; init; }

    public int Floor { get; init; }

    public string GroupBy { get; init; } = "file";

    public int Entities { get; init; }

    public int ClientEntries { get; init; }

    public List<string> ServiceFunctions { get; init; } = [];

    public HistoryFacts? History { get; init; }
}

internal sealed record ModularizeAxis(string Id, string Name, string Direction, string Means);

internal sealed class ModularizeVariant
{
    public required string Id { get; init; }

    public required string Family { get; init; }

    public int? Merges { get; init; }

    public required string How { get; init; }

    public bool OnFront { get; init; }

    public required SortedDictionary<string, double?> Values { get; init; }

    public HistoryShare? Git { get; init; }

    public required SortedDictionary<string, int?> Checks { get; init; }

    /// <summary>The entities two verticals or more reach, by name: whose each one is, a person decides. Absent when none.</summary>
    public List<string>? SharedEntities { get; init; }

    public required List<ModularizeModule> Modules { get; init; }
}

internal sealed class ModularizeModule
{
    public required string Name { get; init; }

    public required string Proposed { get; init; }

    public required string Kind { get; init; }

    public string? Home { get; init; }

    /// <summary>The projects its types stay in, the home first, when they are more than one: a module the solution has, with its libraries. Absent otherwise.</summary>
    public List<string>? MemberProjects { get; init; }

    public int Types { get; init; }

    public int Entries { get; init; }

    public List<string> Entities { get; init; } = [];

    public SortedDictionary<string, int> DependsOn { get; init; } = new(StringComparer.Ordinal);

    /// <summary>The types, "Name (Project/File:line)": the variants shown and the one chosen only.</summary>
    public List<string>? TypeList { get; set; }

    /// <summary>Why it is a module, with the evidence: the variants shown and the one chosen only.</summary>
    public ModuleReasons? Reasons { get; set; }

    [JsonIgnore]
    public int Index { get; init; }
}

/// <summary>Builds the report: phase 1, the variants and their front, and the steps to the chosen one.</summary>
internal static class Modularizer
{
    public const string FileName = "modularize";

    public static async Task<ModularizeDocument> RunAsync(Analysis analysis, ModularizeOptions options, Action<string> log, CancellationToken cancellationToken)
    {
        MsBuildProjects.For(options.Analysis.Inventory.Configuration, analysis.Inventory.Root);
        var facts = Construction.Facts(analysis, options.Construction);
        var phase = PhaseOnes.Of(facts, options.Host);
        var variants = Construction.Now(facts)
            .Concat(Construction.Merges(facts))
            .GroupBy(v => v.Id, StringComparer.Ordinal).Select(g => g.First())
            .ToList();

        // Variants that came to one division are one row, under the first's name: a merge+floor or merge+overlap that came to a merge
        // variant, and as well two layouts as they are (sample 03: now-projects and now-folders) or two later families (VSA:
        // merge+overlap-3 and merge+floor-3). A merge variant that is a layout as it is stays: the steps are for one past it. Each
        // division is written once, not once per pair.
        var divisions = new HashSet<string>(StringComparer.Ordinal);
        // The solution's own modules are what the steps lead to: a merge variant that comes to them asks for nothing.
        var asTheModulesAre = variants.FirstOrDefault(v => v.Id == Construction.NowModules) is { } own && variants.RemoveAll(v => v.Family != "now" && Division(v) == Division(own)) > 0;
        // The modules the projects draw are what the steps are for, whatever layout as it is comes to the same division; a merge variant that does is that one.
        variants.RemoveAll(v => !divisions.Add((v.Family == "now" ? "now " : "") + Division(v)));
        log($"modularize: measuring {variants.Count} variant(s)");
        var measures = variants.AsParallel().AsOrdered().WithCancellation(cancellationToken).Select(v => Measures.Of(facts, v)).ToList();
        Measures.MarkFront(measures);
        HistoryFacts? history = null;
        if (!options.NoHistory)
        {
            log("modularize: reading the history (git log)");
            history = await History.ReadAsync(facts, cancellationToken);
        }

        var shown = Shown(variants, measures, options.Variants);
        // Chosen from the whole front, not from what the Markdown shows: --variants 1 chose merge+overlap-1 on MyWarehouse, the default merge-0.
        // Before phase 1 the variants are a preview on the solution as it is (eShop's services): a person runs modularize again after
        // convert and join, and the steps of a variant built from programs that will not stay apart were a 134 KB report to throw away.
        var preview = phase.Kind is "services" or "converted-services";
        var chosen = options.Variant ?? (preview ? null : Choose([.. variants.Select((v, i) => (v.Id, v.Family, v.Modules.Count, measures[i].OnFront))]) is var pick and >= 0 ? variants[pick].Id : null);
        var chosenIndex = chosen is null ? -1 : variants.FindIndex(v => v.Id == chosen);
        if (options.Variant is not null && chosenIndex < 0)
        {
            throw new AnalysisException($"--variant {options.Variant}: no such variant; the variants are {string.Join(", ", variants.Select(v => v.Id))}.");
        }

        // A --variant that is not shown has its row too: the ← marked no row (A19).
        if (chosenIndex >= 0 && !shown.Contains(chosenIndex))
        {
            shown.Add(chosenIndex);
        }

        var plan = chosenIndex < 0 ? null : Steps.Of(facts, variants[chosenIndex], measures[chosenIndex], phase, rerun: options.Rerun());
        var steps = plan?.Steps ?? [];
        var rows = variants.Select((v, i) => Row(facts, v, measures[i], history, shown.Contains(i) || i == chosenIndex, i == chosenIndex ? plan?.Held : null)).ToList();
        // The history's note is the facts' (printed under the table): it was a note as well, and the Markdown said it twice.
        var notes = new List<string>();

        if (preview && chosenIndex < 0)
        {
            notes.Add("phase 1 comes first: the variants are a preview on the solution as it is — no variant is chosen and there are no steps; run modularize again after phase 1, or choose one with --variant");
        }

        if (chosenIndex < 0 && !(preview && variants.Where((v, i) => v.Family != "now" && measures[i].OnFront).Any()))
        {
            // Nothing past the code as it is: say why, from the first merge variant (merge-0), so that the person knows what to change —
            // and that every merge variant is over the ceiling only when each is (it was said after merge-0 alone was looked at).
            var first = variants.FindIndex(v => v.Family == "merge");
            var merges = Enumerable.Range(0, variants.Count).Where(i => variants[i].Family != "now").ToList();
            var over = first < 0 || !merges.All(i => measures[i].OverCeiling > 0) ? [] : Enumerable.Range(0, variants[first].Modules.Count).Where(m => measures[first].Modules[m].Types > facts.Ceiling)
                .Select(m => $"{variants[first].Modules[m].Name} ({measures[first].Modules[m].Types} types)").ToList();
            // When every module over the ceiling is the features' shared code, the features are not apart: no option makes modules of them (VSA).
            var shared = over.Count > 0 && Enumerable.Range(0, variants[first].Modules.Count).Where(m => measures[first].Modules[m].Types > facts.Ceiling)
                .All(m => variants[first].Modules[m].Kind != "vertical" && variants[first].Modules[m].Name.StartsWith("[h] ", StringComparison.Ordinal));
            var sharedTypes = !shared ? 0 : Enumerable.Range(0, variants[first].Modules.Count).Where(m => measures[first].Modules[m].Types > facts.Ceiling).Sum(m => measures[first].Modules[m].Types);
            notes.Add(asTheModulesAre
                ? $"nothing to propose past the code as it is: the features make the modules the solution has ({string.Join(", ", analysis.Composition!.Modules)}){(analysis.Composition.Projects.Values.Any(p => p.Role == ProjectRole.Shared) ? "; the libraries they share stay as they are" : "")}"
                : shared
                ? $"nothing to propose past the code as it is: the features share {sharedTypes} of {facts.Tops.Count} types — {string.Join(", ", over)}, over the ceiling ({facts.Ceiling} types): at this grouping the application is one module"
                : over.Count > 0
                ? $"nothing to propose past the code as it is: every merge variant has a module over the ceiling ({facts.Ceiling} types) — {string.Join(", ", over)}; --ceiling raises it, --group-by folder makes features of folders"
                : "nothing to propose past the code as it is: no variant built from the features is on the front");
        }

        var judged = chosenIndex >= 0 ? chosenIndex : variants.FindIndex(v => v.Family == "merge");
        var verticals = judged < 0 ? [] : Enumerable.Range(0, variants[judged].Modules.Count).Where(m => variants[judged].Modules[m].Kind == "vertical").ToList();
        if (options.Construction.GroupBy == "file" && !asTheModulesAre && verticals.Count > 0 && verticals.Count(m => measures[judged].Modules[m].Types < facts.Floor) * 2 > verticals.Count)
        {
            notes.Add($"more than half of the verticals of {variants[judged].Id} are under the floor ({facts.Floor} types): a feature here is a file of a use case, not a module — try --group-by folder");
        }

        notes.AddRange(phase.Notes);
        notes.AddRange(ReportSummary.OfWhatWasNotRead(analysis.Notes));
        var decisions = new List<string>();
        if (phase.Path.Any(p => p.Command.Contains(" join ", StringComparison.Ordinal)) && options.Host is null)
        {
            decisions.Add("host: the host join composes into — a proposed name is given, the choice is yours (--host)");
        }

        decisions.AddRange(plan?.Decisions ?? []);
        var document = new ModularizeDocument
        {
            Tool = Program.Version,
            Label = options.Analysis.Label,
            Input = analysis.Inventory.Input?.Path ?? "",
            Facts = new ModularizeFacts
            {
                Types = facts.Tops.Count,
                Entries = facts.Entries.Count,
                Functions = facts.Functions.Count,
                Ceiling = facts.Ceiling,
                Floor = facts.Floor,
                GroupBy = options.Construction.GroupBy,
                Entities = facts.Entities.Count,
                ClientEntries = facts.ClientEntries,
                ServiceFunctions = facts.ServiceFunctions,
                History = history,
            },
            Axes = [.. Measures.Axes.Select(a => new ModularizeAxis(a.Id, a.Name, a.Direction, a.Means))],
            Phase1 = phase,
            Variants = rows,
            Shown = [.. shown.Select(i => variants[i].Id)],
            Chosen = chosen,
            Steps = steps,
            Decisions = decisions,
            Notes = notes,
        };
        document.Summary = ModularizeSummary.Of(document);
        return document;
    }

    /// <summary>
    /// The variant the steps are for when none is asked: the modules the projects draw already, when they do, for nothing moves to get
    /// there and the merges are measured from there on; else the first point of the front past the code as it is, in the order the Markdown
    /// shows them with room for all — merge and merge+floor from large modules to small, then merge+overlap; -1 when none is on it.
    /// </summary>
    internal static int Choose(IReadOnlyList<(string Id, string Family, int Modules, bool OnFront)> variants) =>
        Enumerable.Range(0, variants.Count).Where(i => variants[i].Family == "projects" || (variants[i].Family != "now" && variants[i].OnFront))
            .OrderBy(i => variants[i].Family != "projects").ThenBy(i => variants[i].Family == "merge+overlap").ThenBy(i => variants[i].Modules).ThenBy(i => variants[i].Id, StringComparer.Ordinal)
            .DefaultIfEmpty(-1).First();

    /// <summary>The division a variant makes, as text: its modules' types, whatever the modules are called.</summary>
    private static string Division(Variant variant) =>
        string.Join("|", variant.Of.GroupBy(p => p.Value).Select(g => string.Join(",", g.Select(p => p.Key).Order())).Order(StringComparer.Ordinal));

    /// <summary>
    /// The variants the Markdown shows: the layouts as they are, always; then up to <paramref name="count"/> points of the front, from
    /// large modules to small (fewer modules first), merge+overlap only as the last of them (design.md, О-8, О-9).
    /// </summary>
    internal static List<int> Shown(List<Variant> variants, List<VariantMeasures> measures, int count)
    {
        var now = Enumerable.Range(0, variants.Count).Where(i => variants[i].Family is "now" or "projects").ToList();
        var front = Enumerable.Range(0, variants.Count).Where(i => variants[i].Family is "merge" or "merge+floor" && measures[i].OnFront)
            .OrderBy(i => variants[i].Modules.Count).ThenBy(i => variants[i].Id, StringComparer.Ordinal).ToList();
        var overlap = Enumerable.Range(0, variants.Count).Where(i => variants[i].Family == "merge+overlap" && measures[i].OnFront)
            .OrderBy(i => variants[i].Modules.Count).ThenBy(i => variants[i].Id, StringComparer.Ordinal).ToList();
        var room = Math.Max(count - (overlap.Count > 0 ? 1 : 0), 0);
        var picked = front.Count <= room ? front : [.. Enumerable.Range(0, room).Select(k => front[room == 1 ? 0 : (int)Math.Round(k * (front.Count - 1) / (double)(room - 1))]).Distinct()];
        if (overlap.Count > 0)
        {
            picked.Add(overlap[0]);
        }

        return [.. now, .. picked];
    }

    private static ModularizeVariant Row(ConstructionFacts facts, Variant variant, VariantMeasures measures, HistoryFacts? history, bool withTypes, IReadOnlySet<int>? held = null)
    {
        var graph = facts.Graph;
        var typesOf = facts.Tops.Where(variant.Of.ContainsKey).GroupBy(t => variant.Of[t]).ToDictionary(g => g.Key, g => g.ToList());
        var names = Steps.ProposedNames(facts, variant);
        return new ModularizeVariant
        {
            Id = variant.Id,
            Family = variant.Family,
            Merges = variant.Merges,
            How = variant.How,
            OnFront = measures.OnFront,
            // Every axis but the share counts whole things: rounding leaves those as they are.
            Values = new SortedDictionary<string, double?>(Measures.Axes.ToDictionary(a => a.Id, a => a.Of(measures) is { } value ? Math.Round(value, 3) : (double?)null, StringComparer.Ordinal), StringComparer.Ordinal),
            Git = history is null ? null : History.Share(history, variant),
            Checks = new SortedDictionary<string, int?>(StringComparer.Ordinal)
            {
                ["overCeiling"] = measures.OverCeiling,
                ["underFloor"] = measures.UnderFloor,
                ["acrossPrograms"] = measures.AcrossPrograms,
                ["sharedEntities"] = measures.SharedEntities.Count,
                ["verticalsWithoutTests"] = measures.VerticalsWithoutTests,
                ["newProjects"] = measures.NewProjects,
                ["toExtract"] = measures.Extracted,
                ["toInvert"] = measures.ToInvert,
            },
            SharedEntities = measures.SharedEntities.Count == 0 ? null : [.. measures.SharedEntities.Select(t => graph[t].Name).Order(StringComparer.Ordinal)],
            Modules = [.. variant.Modules.Select((module, m) =>
            {
                var types = typesOf.GetValueOrDefault(m) ?? [];
                return new ModularizeModule
                {
                    Index = m,
                    Name = module.Name,
                    Proposed = names[m],
                    // A module the steps hold stays a library others reference: the table said horizontal-module, the steps library.
                    Kind = held?.Contains(m) == true ? "library" : module.Kind,
                    Home = measures.Modules[m].Home,
                    MemberProjects = measures.Modules[m] is { Home: { } home, Projects.Count: > 1 } at ? [home, .. at.Projects.Where(p => p != home).Order(StringComparer.Ordinal)] : null,
                    Types = measures.Modules[m].Types,
                    Entries = measures.Modules[m].Entries,
                    Entities = [.. types.Where(facts.Entities.Contains).Select(t => graph[t].Name).Order(StringComparer.Ordinal)],
                    // By the names the table shows: the raw function keys were mixed in with them.
                    DependsOn = new SortedDictionary<string, int>(measures.Modules[m].DependsOn.ToDictionary(d => names[d.Key], d => d.Value, StringComparer.Ordinal), StringComparer.Ordinal),
                    TypeList = withTypes ? [.. types.Select(t => $"{graph[t].Name} ({graph[t].Project}/{graph[t].File}:{graph[t].Line})").Order(StringComparer.Ordinal)] : null,
                    Reasons = withTypes ? Modularize.Reasons.Of(facts, variant, measures, m, names) : null,
                };
            })],
        };
    }
}

/// <summary>modularize.md: for a person — phase 1, the table of variants, the modules of the chosen one, its steps.</summary>
internal static class ModularizeWriter
{
    public static void Write(TextWriter writer, ModularizeDocument document)
    {
        var f = document.Facts;
        writer.WriteLine($"# modularize{(document.Label is { } label ? $" — {label}" : "")}");
        writer.WriteLine();
        writer.WriteLine($"{document.Input}: {f.Types} types reached from {f.Entries} entries, {f.Functions} functions (grouped by {f.GroupBy}); a module holds at most {f.Ceiling} types, a vertical under {f.Floor} is under the floor; {f.Entities} entities.");
        if (f.ClientEntries > 0)
        {
            writer.WriteLine($"Client programs: {f.ClientEntries} entries not counted — a client is an application of its own, not a module.");
        }

        writer.WriteLine();
        if (document.Summary is { } summary)
        {
            SummaryWriter.Markdown(writer, summary);
        }

        writer.WriteLine("## Phase 1: one host");
        writer.WriteLine();
        var p = document.Phase1;
        writer.WriteLine($"Kind: **{p.Kind}** — programs {Join(p.Programs)}; modules {Join(p.Modules)}{(p.Clients.Count > 0 ? $"; clients {Join(p.Clients)}" : "")}.");
        foreach (var check in p.Checks)
        {
            writer.WriteLine($"- {check.Kind} in {check.Where}: {check.What}");
        }

        if (p.Topology is { } topology)
        {
            writer.WriteLine($"- topology of one host: {(topology.FailsStartup == true ? "fails at startup" : "starts")} — {string.Join(", ", topology.Counts ?? [])}");
        }

        foreach (var step in p.Path)
        {
            writer.WriteLine($"{step.Order}. `{step.Command}`");
            foreach (var expect in step.Expect)
            {
                writer.WriteLine($"   - {expect}");
            }
        }

        if (!p.Needed && p.Path.Count == 0)
        {
            writer.WriteLine("Nothing to do before phase 2.");
        }

        writer.WriteLine();
        writer.WriteLine("## Phase 2: the variants");
        writer.WriteLine();
        writer.WriteLine("| variant | modules | " + string.Join(" | ", document.Axes.Select(a => a.Name)) + " | over ceiling | under floor | shared entities | git (single / chance) |");
        writer.WriteLine("|---|---:|" + string.Concat(Enumerable.Repeat("---:|", document.Axes.Count)) + "---:|---:|---:|---|");
        foreach (var id in document.Shown)
        {
            var v = document.Variants.Single(x => x.Id == id);
            var mark = (v.OnFront ? " ●" : "") + (v.Id == document.Chosen ? " ←" : "");
            var values = string.Concat(Measures.Axes.Select(a => (a.Percent ? Percent(v.Values[a.Id]) : Number(v.Values[a.Id])) + " | "));
            writer.WriteLine($"| {v.Id}{mark} | {v.Modules.Count(m => m.Kind != "host")} | {values}{v.Checks["overCeiling"]} | {v.Checks["underFloor"]} | {v.Checks["sharedEntities"]} | {Git(v.Git)} |");
        }

        writer.WriteLine();
        writer.WriteLine($"● on the front: no other variant is as good on every axis and better on one. ← the variant the steps are for{(document.Chosen is { } c ? $" ({c}; another: --variant <id>)" : "")}. Git is for reference, never an axis.");
        if (document.Facts.History?.Note is { } historyNote)
        {
            writer.WriteLine($"History: {historyNote}.");
        }

        if (document.Chosen is { } chosen && document.Variants.SingleOrDefault(v => v.Id == chosen) is { } variant)
        {
            writer.WriteLine();
            writer.WriteLine($"## The modules of {variant.Id}");
            writer.WriteLine();
            writer.WriteLine(variant.How + ".");
            writer.WriteLine();
            writer.WriteLine("| module | kind | home | types | entries | entities | depends on |");
            writer.WriteLine("|---|---|---|---:|---:|---|---|");
            foreach (var module in variant.Modules.OrderBy(m => m.Kind == "host").ThenByDescending(m => m.Types).ThenBy(m => m.Proposed, StringComparer.Ordinal))
            {
                writer.WriteLine($"| {module.Proposed} | {module.Kind} | {(module.MemberProjects is { } members ? $"{members[0]} (with {string.Join(", ", members.Skip(1))})" : module.Home ?? "(new)")} | {module.Types} | {module.Entries} | {Join(module.Entities)} | {string.Join(", ", module.DependsOn.Select(d => $"{d.Key} ({d.Value})"))} |");
            }

            foreach (var module in variant.Modules.Where(m => m.Reasons is not null).OrderBy(m => m.Kind == "host").ThenByDescending(m => m.Types).ThenBy(m => m.Proposed, StringComparer.Ordinal))
            {
                WriteReasons(writer, module);
            }
        }

        if (document.Steps.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine("## Steps");
            writer.WriteLine();
            writer.WriteLine("One at a time; the next starts when the verification of this one passes. modularize.json has every field of each edit.");
            // The verification is the same for every step but its count: said once (it was a line of each step, 3-5 % of the report).
            var verify = document.Steps[0].Verify;
            var once = document.Steps.All(s => s.Verify.Commands.SequenceEqual(verify.Commands, StringComparer.Ordinal) && s.Verify.Expect.SequenceEqual(verify.Expect, StringComparer.Ordinal));
            if (once)
            {
                writer.WriteLine();
                writer.WriteLine($"Verify each step: {string.Join("; ", verify.Commands.Select(command => $"`{command}`"))} — {string.Join("; ", verify.Expect)}.");
            }

            foreach (var step in document.Steps)
            {
                writer.WriteLine();
                writer.WriteLine($"### {step.Order}. {step.Title}");
                writer.WriteLine();
                writer.WriteLine(step.Why + ".");
                writer.WriteLine();
                foreach (var edit in step.Edits)
                {
                    writer.WriteLine($"- **{edit.Do}** {Describe(edit)}");
                }

                foreach (var unknown in step.Unknown)
                {
                    writer.WriteLine($"- unknown: {unknown}");
                }

                var left = $"then {step.Verify.MovedAfter} type(s) of the variant left to move{(step.Verify.Entries.Count > 0 ? $"; entries still there: {step.Verify.Entries.Count}" : "")}";
                writer.WriteLine(once
                    ? $"- verify as above; {left}"
                    : $"- verify: {string.Join("; ", step.Verify.Commands.Select(command => $"`{command}`"))} — {string.Join("; ", step.Verify.Expect)}; {left}");
                foreach (var decision in step.Decisions)
                {
                    writer.WriteLine($"- decide: {decision}");
                }
            }
        }

        if (document.Decisions.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine("## Yours to decide");
            writer.WriteLine();
            foreach (var decision in document.Decisions)
            {
                writer.WriteLine($"- {decision}");
            }
        }

        if (document.Notes.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine("## Notes");
            writer.WriteLine();
            foreach (var note in document.Notes)
            {
                writer.WriteLine($"- {note}");
            }
        }
    }

    /// <summary>A module's reasons: why, and the evidence under it.</summary>
    private static void WriteReasons(TextWriter writer, ModularizeModule module)
    {
        var r = module.Reasons!;
        writer.WriteLine();
        writer.WriteLine($"### {module.Proposed}");
        writer.WriteLine();
        writer.WriteLine($"A {module.Kind}: {r.Why}." + (module.Kind != "vertical" && r.Own > 0 ? $" {r.Own} of its {module.Types} types are its own entries' alone." : ""));
        writer.WriteLine();
        if (r.SharedTotal > 0)
        {
            writer.WriteLine($"- shared ({r.SharedTotal}): " + string.Join("; ", r.Shared.Select(s => $"{s.Type} with {string.Join(", ", s.With)} (`{s.Place}`)")) + (r.SharedTotal > r.Shared.Count ? "; …" : ""));
        }

        foreach (var c in r.Contracts)
        {
            var what = c.Work switch { "extract" => "extract into a contract", "invert" => "invert behind an interface", _ => "reference" };
            writer.WriteLine($"- depends on {c.To}: {what} — {c.TypesTotal} type(s): {string.Join(", ", c.Types)}{(c.TypesTotal > c.Types.Count ? ", …" : "")}" + (c.Place is { } place ? $"; e.g. {place}" : ""));
        }

        if (r.Cycle.Count > 0)
        {
            writer.WriteLine($"- in a cycle with {string.Join(", ", r.Cycle)} after the contract work");
        }

        if (r.Entries.Count > 0)
        {
            writer.WriteLine($"- entries: {string.Join(", ", r.Entries.Select(e => $"`{e}`"))}{(module.Entries > r.Entries.Count ? ", …" : "")}");
        }

        if (r.Uncertain is { } u)
        {
            writer.WriteLine($"- uncertain: {u.Calls} call(s) to its abstractions went to every implementation — {string.Join("; ", u.Examples)}");
        }

        if (r.Declared is { } declared)
        {
            writer.WriteLine($"- crosses declared modules: {string.Join(", ", declared)} — a feature reaches their types alone; move them, or let the declaration go");
        }
    }

    private static string Describe(StepEdit edit)
    {
        var parts = new List<string>();
        if (edit.Type is not null)
        {
            parts.Add(edit.Type);
        }

        if (edit.File is not null)
        {
            parts.Add($"`{(edit.Project is not null ? edit.Project + "/" : "")}{edit.File}{(edit.Lines is { Length: 2 } l ? $":{l[0]}–{l[1]}" : "")}`");
        }
        else if (edit.Project is not null)
        {
            parts.Add(edit.Project);
        }

        if (edit.To is not null)
        {
            parts.Add($"→ {edit.To}");
        }

        if (edit.Text is not null)
        {
            parts.Add($"`{edit.Text}`");
        }

        if (edit.Items is { Count: > 0 } items)
        {
            parts.Add($"({string.Join("; ", items)})");
        }

        if (edit.Rule is not null)
        {
            parts.Add($"[{edit.Rule}]");
        }

        if (edit.Why is not null)
        {
            parts.Add($"— {edit.Why}");
        }

        return string.Join(" ", parts);
    }

    private static string Join(List<string> items) => items.Count == 0 ? "none" : string.Join(", ", items);

    private static string Number(double? value) => value is { } v ? v.ToString("0.##", CultureInfo.InvariantCulture) : "—";

    private static string Percent(double? value) => value is { } v ? (v * 100).ToString("0.0", CultureInfo.InvariantCulture) + " %" : "—";

    private static string Git(HistoryShare? share) =>
        share is null ? "—" : $"{(share.SingleModule * 100).ToString("0.0", CultureInfo.InvariantCulture)} / {(share.Chance * 100).ToString("0.0", CultureInfo.InvariantCulture)} ({share.Commits})";
}
