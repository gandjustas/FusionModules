using System.Globalization;

namespace FusionModules.Tool;

/// <summary>How the reports write numbers: shares in percent, ratios to two places, a dash for none.</summary>
internal static class Format
{
    public static string Percent(double share) => (share * 100).ToString("0.0", CultureInfo.InvariantCulture) + " %";

    public static string OptionalPercent(double? share) => share is { } s ? Percent(s) : "–";

    public static string Ratio(double? value) => value is { } v ? v.ToString("0.00", CultureInfo.InvariantCulture) : "–";

    /// <summary>A change of a share, in percentage points.</summary>
    public static string Points(double before, double after) => Signed((after - before) * 100, "0.0") + " pp";

    public static string Signed(double change, string format = "0.00")
    {
        var size = Math.Abs(change).ToString(format, CultureInfo.InvariantCulture);
        return size.All(c => c is '0' or '.') ? "=" : (change > 0 ? "+" : "−") + size;
    }

    public static string Signed(long change) => change == 0 ? "=" : (change > 0 ? "+" : "−") + Math.Abs(change).ToString(CultureInfo.InvariantCulture);

    /// <summary>A cell of a Markdown table: no bar, no line break.</summary>
    public static string Cell(string text) => text.Replace("|", "\\|", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);

    /// <summary>A number of modules or links: whole, or to one place when a median fell between two.</summary>
    /// <summary>A mean to one decimal, whole when it is.</summary>
    public static string Mean(double value) => Count(Math.Round(value, 1, MidpointRounding.AwayFromZero));

    public static string Count(double value) => value % 1 == 0 ? ((long)value).ToString(CultureInfo.InvariantCulture) : value.ToString("0.0", CultureInfo.InvariantCulture);

    public const string FootprintColumns = "Entries | Modules per entry: median | p95 | within 1 | within 2 | Links across modules per entry: median | p95 |";

    public const string FootprintRule = "---:|---:|---:|---:|---:|---:|---:|";

    public static string Footprint(EntryFootprint f) =>
        $"{f.Entries} | {Count(f.Median)} | {Count(f.P95)} | {Percent(f.Within1)} | {Percent(f.Within2)} | {Count(f.CrossingMedian)} | {Count(f.CrossingP95)} |";

    public static string Step(StepInfo step) => (step.Label, step.Commit) switch
    {
        ({ } label, { } commit) => $"{label} ({commit})",
        ({ } label, null) => label,
        (null, { } commit) => commit,
        _ => "unnamed",
    };
}

/// <summary>An evaluation as Markdown.</summary>
internal static class EvaluateWriter
{
    private const string ProfileHeader = "| Modules | Coupling | TCC | LCC | Cohesive links | Groups beyond one | Cohesive methods | Dependencies | Cycles | I | D | Modularity | MQ | Across via contracts |";
    private const string ProfileRule = "|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|";

    public static void Write(TextWriter writer, EvaluateDocument document, string detail)
    {
        writer.WriteLine($"# Evaluation of {Path.GetFileName(document.Input)}");
        writer.WriteLine();
        writer.WriteLine($"Step: {Format.Step(document.Step)}. {ReportText.Count(document.Totals.Projects, "project")}, {ReportText.Count(document.Totals.Types, "type")} and {ReportText.Count(document.Totals.Members, "member")} reached, {ReportText.Count(document.Totals.Links, "link")}.");
        if (document.Inventory.Partial)
        {
            writer.WriteLine();
            writer.WriteLine("> Partial inventory: what the walk missed for it can look like less coupling than there is.");
        }

        if (document.Summary is { } summary)
        {
            writer.WriteLine();
            SummaryWriter.Markdown(writer, summary);
        }
        else
        {
            writer.WriteLine();
        }

        writer.WriteLine("## Entries");
        writer.WriteLine();
        writer.WriteLine(document.Entries.ByKind.Count == 0
            ? "None: nothing in the code is entered." + (document.Entries.NotPackable is { Count: > 0 } notPackable
                ? $" A solution with no program is entered at the open members of its libraries that are packable (IsPackable), and {string.Join(", ", notPackable)} {(notPackable.Count == 1 ? "is" : "are")} not."
                : "")
            : string.Join(", ", document.Entries.ByKind.Select(e => $"{e.Value} {e.Key}")) + ".");
        if (document.Entries.Mains.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine($"Entered at Main: {string.Join(", ", document.Entries.Mains)}.");
        }

        if (document.Entries.Sources is { Count: > 0 } sources)
        {
            writer.WriteLine();
            writer.WriteLine("Where the entries come from besides the inventory and the framework's conventions:");
            writer.WriteLine();
            foreach (var source in sources)
            {
                writer.WriteLine($"- {source}");
            }

            writer.WriteLine();
            writer.WriteLine($"By project: {string.Join(", ", document.Entries.ByProject!.Select(p => $"{p.Key} {p.Value}"))}.");
        }

        writer.WriteLine();
        writer.WriteLine(document.Inventory.Source == "none"
            ? "No inventory: the entries are what the source says, and a call to an interface goes to every implementation."
            : $"Inventory ({document.Inventory.Source}): {document.Inventory.ResolvedByContainer} abstract call(s) resolved to what the container registers, {document.Inventory.ResolvedToAll} to every implementation.");
        if (document.Inventory.Hosts.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine("| Host | Project | Inventory | |");
            writer.WriteLine("|---|---|---|---|");
            foreach (var host in document.Inventory.Hosts)
            {
                writer.WriteLine($"| {Format.Cell(host.Service)} | {Format.Cell(host.Project)} | {host.State} | {Format.Cell(host.Why ?? "")} |");
            }
        }

        if (document.Modules is { } modules)
        {
            ModulesMeasure.Write(writer, modules);
        }

        if (document.Boundaries is { } boundaries)
        {
            BoundariesMeasure.Write(writer, boundaries);
        }

        writer.WriteLine();
        writer.WriteLine("## Levels");
        writer.WriteLine();
        if (document.Totals.PropagationCost is { } propagation)
        {
            writer.WriteLine($"Propagation cost: {Format.Percent(propagation)} of the pairs of the {document.Totals.PropagationTypes} types reached are pairs in which the first depends on the second, directly or through others (a type's pair with itself counts).");
            writer.WriteLine();
        }

        writer.WriteLine("| Level " + ProfileHeader);
        writer.WriteLine("|---" + ProfileRule);
        foreach (var level in document.Levels)
        {
            writer.WriteLine($"| {level.Level} {Profile(level.Profile)}");
        }

        if (document.Levels.Any(l => l.Profile.Footprint is not null))
        {
            writer.WriteLine();
            writer.WriteLine("The code each entry runs, by the modules it is in at each level:");
            writer.WriteLine();
            writer.WriteLine("| Level | " + Format.FootprintColumns);
            writer.WriteLine("|---|" + Format.FootprintRule);
            foreach (var level in document.Levels.Where(l => l.Profile.Footprint is not null))
            {
                writer.WriteLine($"| {level.Level} | {Format.Footprint(level.Profile.Footprint!)}");
            }
        }

        foreach (var level in document.Levels.Where(l => l.CycleLinks is not null))
        {
            writer.WriteLine();
            writer.WriteLine($"The modules of {level.Level} use each other in a cycle.");
            CycleLinks(writer, level.CycleLinks!, "");
        }

        writer.WriteLine();
        writer.WriteLine($"## The cut ({document.Objective})");
        writer.WriteLine();
        writer.WriteLine(ProfileHeader);
        writer.WriteLine(ProfileRule);
        writer.WriteLine(Profile(document.Cut.Profile));
        if (document.Cut.CycleLinks is not null)
        {
            writer.WriteLine();
            writer.WriteLine("The modules of the cut use each other in a cycle.");
            CycleLinks(writer, document.Cut.CycleLinks, "");
        }

        if (document.Cut.Profile.Footprint is { } footprint)
        {
            writer.WriteLine();
            writer.WriteLine("| " + Format.FootprintColumns);
            writer.WriteLine("|" + Format.FootprintRule);
            writer.WriteLine("| " + Format.Footprint(footprint));
        }

        if (document.Cut.LargestFootprints is { Count: > 0 } largest)
        {
            writer.WriteLine();
            writer.WriteLine($"The {largest.Count} entries that run through the most modules of the cut:");
            writer.WriteLine();
            writer.WriteLine("| Entry | Kind | Where | Modules | Links across |");
            writer.WriteLine("|---|---|---|---:|---:|");
            foreach (var row in largest)
            {
                writer.WriteLine($"| {Format.Cell(row.Name)} | {row.Kind} | {Format.Cell(row.Project + (row.File is null ? "" : "/" + row.File) + (row.Line > 0 ? ":" + row.Line : ""))} | {row.Modules} | {row.Crossings} |");
            }
        }
        if (document.Front.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine("The front — the cuts no other beats on both coupling and cohesive links:");
            writer.WriteLine();
            writer.WriteLine("| Modules | Coupling | Cohesive links | |");
            writer.WriteLine("|---:|---:|---:|---|");
            foreach (var point in document.Front)
            {
                writer.WriteLine($"| {point.Modules} | {Format.Percent(point.Coupling)} | {Format.Percent(point.CohesiveLinks)} | {(point.Knee ? "the knee" : "")} |");
            }
        }

        writer.WriteLine();
        writer.WriteLine("```mermaid");
        writer.Write(document.Cut.Diagram);
        writer.WriteLine("```");
        writer.WriteLine();
        Nodes(writer, document.Cut.Modules, "Module");
        if (document.Cut.Dependencies.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine("| From | To | Links | Back |");
            writer.WriteLine("|---|---|---:|---:|");
            foreach (var dependency in document.Cut.Dependencies)
            {
                writer.WriteLine($"| {Format.Cell(dependency.From)} | {Format.Cell(dependency.To)} | {dependency.Links} | {dependency.Back} |");
            }
        }

        if (document.Cut.KeptWhole.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine("Kept whole — their parts use each other in a cycle, and could not become projects:");
            writer.WriteLine();
            foreach (var kept in document.Cut.KeptWhole)
            {
                writer.WriteLine($"- `{kept.Node}`: {string.Join(", ", kept.Cycle)}");
                if (kept.CycleLinks is { } broken)
                {
                    CycleLinks(writer, broken, "  ");
                }
            }
        }

        if (document.SplitTypes.Count > 0 || document.SplitTypesGenerated is not null)
        {
            writer.WriteLine();
            writer.WriteLine("## Types whose methods fall into several groups");
            writer.WriteLine();
            if (document.SplitTypes.Count > 0)
            {
                writer.WriteLine("| Type | LCOM4 | Methods | TCC |");
                writer.WriteLine("|---|---:|---:|---:|");
                foreach (var type in document.SplitTypes)
                {
                    writer.WriteLine($"| {Format.Cell(type.Path)} | {type.Lcom4} | {type.Methods} | {Format.Ratio(type.Tcc)} |");
                }
            }

            if (document.SplitTypesGenerated is { } generatedSplit)
            {
                if (document.SplitTypes.Count > 0)
                {
                    writer.WriteLine();
                }

                writer.WriteLine($"Not listed: {generatedSplit} generated type(s) with several groups of methods too — what a generator or a tool wrote is not the author's to split.");
            }
        }

        writer.WriteLine();
        writer.WriteLine("## Projects and the forest");
        writer.WriteLine();
        var shown = detail switch { "types" => document.Forest, "files" => document.Forest.Where(n => n.Kind != "type"), _ => document.Forest.Where(n => n.Kind is "project" or "folder") };
        Nodes(writer, [.. shown], "Node", indent: true);
        var unread = document.Projects.Where(p => p.Node is null).Select(p => p.Name).ToList();
        if (unread.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine($"No entry reaches anything in: {string.Join(", ", unread)}.");
        }

        if (document.Unreached.Count > 0 || document.UnreachedGenerated is not null)
        {
            writer.WriteLine();
            writer.WriteLine($"## Not reached ({document.Unreached.Count})");
            writer.WriteLine();
            writer.WriteLine("Wiring and code no entry leads to. Listed, not measured.");
            writer.WriteLine();
            foreach (var type in document.Unreached)
            {
                writer.WriteLine($"- `{type}`");
            }

            if (document.UnreachedGenerated is { } generated)
            {
                if (document.Unreached.Count > 0)
                {
                    writer.WriteLine();
                }

                writer.WriteLine($"Not listed: {generated.Values.Sum()} generated type(s) — {string.Join(", ", generated.Select(g => $"{g.Key} {g.Value}"))}. What a generator or a tool wrote is in the graph like the rest; it is not wiring or dead code of the author's to read through.");
            }
        }

        if (document.Entries.Unmatched.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine("## Inventory entries without source");
            writer.WriteLine();
            foreach (var entry in document.Entries.Unmatched)
            {
                writer.WriteLine($"- {entry}");
            }
        }

        if (document.Radius is { } radius)
        {
            Radius(writer, radius, detail);
        }

        if (document.Underused is { } underused)
        {
            Underused(writer, underused, detail);
        }

        if (document.LevelMeasures is { } measures)
        {
            ModuleMeasures(writer, measures, detail);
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

        if (document.Comparison is { } comparison)
        {
            writer.WriteLine();
            Comparison(writer, comparison, "## ");
        }
    }

    /// <summary>How many rows a table of the references shows: the worst first, and the rest in the JSON.</summary>
    private static int Rows(string detail) => detail switch { "types" => int.MaxValue, "files" => 50, _ => 20 };

    private static string ByDistance(List<int> counts) => counts.Count == 0 ? "–" : string.Join(" / ", counts);

    private static void More(TextWriter writer, int total, int shown)
    {
        if (total > shown)
        {
            writer.WriteLine();
            writer.WriteLine($"and {total - shown} more, in the JSON (`--detail files` shows 50, `--detail types` all).");
        }
    }

    /// <summary>The radius of a change and the width of the contract over the modules of each level of the tree, and of the cut.</summary>
    private static void ModuleMeasures(TextWriter writer, ModuleMeasuresReport measures, string detail)
    {
        writer.WriteLine();
        writer.WriteLine("## Radius and contract by level");
        writer.WriteLine();
        writer.WriteLine(
            "The same two measures as for the projects, over the modules of each level of the tree (`Levels`) and of the cut, with the links between the types the entries reach as the dependencies " +
            "(and what a declaration names: a base type, an interface, an attribute). **Radius**: the modules that a change to a module reaches — those that depend on it, directly or through others; the " +
            "distance is the number of dependencies on the shortest way. Where modules use each other in a cycle the walk is finite and the modules of a cycle are in each other's radius. " +
            "A test is at distance 0 from a module that holds a type it names, and further from the modules that those depend on. **Contract**: the share of a module's types that a type of " +
            "another module names — a module whose types are all named has a contract as wide as itself; one whose types none names is not used. " +
            "The mean radius is the propagation cost's own quantity over modules, not another one: at the level of types, with the same dependencies, it is the propagation cost times the number of types, less one. " +
            "What is new here is the breakdown by distance, the modules with the largest radius, the tests, and the contract. " +
            "What the walk does not read counts as not named: reflection, scanning an assembly, generated code and the types of packages.");
        writer.WriteLine();
        writer.WriteLine("| Level | Modules | Dependencies | Mean radius | Largest radius | Distance: median / most | Not reached by a test | Nearest test (median) | Named by others: median share (used / all) | All named | None named |");
        writer.WriteLine("|---|---:|---:|---:|---:|---|---:|---:|---|---:|---:|");
        foreach (var level in measures.Levels)
        {
            writer.WriteLine(
                $"| {Format.Cell(level.Level)} | {level.Modules} | {level.Dependencies} | {Format.Mean(level.MeanRadius)} | {level.LargestRadius} | " +
                $"{(level.MedianDistance is { } median ? Format.Count(median) : "–")} / {level.LargestDistance} | {(level.TestProjects == 0 ? "–" : level.WithoutTests)} | " +
                $"{(level.MedianNearestTest is { } nearest ? Format.Count(nearest) : "–")} | {Format.OptionalPercent(level.MedianNamedShareUsed)} / {Format.OptionalPercent(level.MedianNamedShare)} | {level.AllNamed} | {level.NoneNamed} |");
        }

        var limit = Rows(detail);
        if (measures.Modules.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine("The modules of the cut, those a change reaches most first:");
            writer.WriteLine();
            writer.WriteLine("| Module | Types | Radius | Depending on it, by distance 1 / 2 / 3 … | Farthest | Nearest test | Types named by others | Share |");
            writer.WriteLine("|---|---:|---:|---|---:|---:|---:|---:|");
            foreach (var row in measures.Modules.Take(limit))
            {
                writer.WriteLine(
                    $"| {Format.Cell(row.Module)} | {row.Types} | {row.DependentsTotal} | {ByDistance(row.Dependents)} | {row.Farthest} | {(row.NearestTest is { } n ? n : "–")} | {row.Named} | {Format.OptionalPercent(row.NamedShare)} |");
            }

            More(writer, measures.Modules.Count, limit);
        }

        if (measures.Edges.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine("The dependencies of the cut, the widest first — how many of the types of the module depended on the other names:");
            writer.WriteLine();
            writer.WriteLine("| From | To | Types named | Types of To | Share |");
            writer.WriteLine("|---|---|---:|---:|---:|");
            foreach (var edge in measures.Edges.Take(limit))
            {
                writer.WriteLine($"| {Format.Cell(edge.From)} | {Format.Cell(edge.To)} | {edge.Named} | {edge.Types} | {Format.OptionalPercent(edge.Share)} |");
            }

            More(writer, measures.Edges.Count, limit);
        }
    }

    /// <summary>The radius of a change: over the references between projects, how many projects depend on each, and how near the tests are.</summary>
    private static void Radius(TextWriter writer, RadiusReport radius, string detail)
    {
        var t = radius.Totals;
        writer.WriteLine();
        writer.WriteLine("## Radius of a change");
        writer.WriteLine();
        writer.WriteLine(
            $"A change to a project rebuilds the projects that depend on it, directly or through others — its radius. Over the {t.Projects} projects with code and the {t.References} project references among them (a chain of at most {t.Depth}): " +
            $"mean radius {Format.Mean(t.MeanRadius)}{(t.MeanRadiusShare is { } share ? $" ({Format.Percent(share)} of the other projects)" : "")}, " +
            $"largest {t.LargestRadius}{(t.LargestRadiusProject is { } name ? $" (`{name}`)" : "")}; the distance (in references) from a changed project to a project that depends on it is {(t.MedianDistance is { } median ? $"{Format.Count(median)} at the median" : "–")}, at most {t.LargestDistance}. " +
            "Only the references between projects count — the NuGet packages, and what the code runs, do not (the propagation cost is over the types the entries reach).");
        writer.WriteLine();
        writer.WriteLine(t.TestProjects == 0
            ? "No test project was read: the distance to the tests is not measured."
            : $"The {t.TestProjects} test project(s) are read for the references they make and are left out of the means: {t.WithoutTests} of the {t.Projects} projects are reached by none" +
              $"{(t.MedianNearestTest is { } nearest ? $", and where one reaches a project the nearest is {Format.Count(nearest)} reference(s) away at the median" : "")}.");
        foreach (var note in radius.Notes ?? [])
        {
            writer.WriteLine();
            writer.WriteLine($"- {note}");
        }

        writer.WriteLine();
        writer.WriteLine("| Project | Radius | Depending on it, by distance 1 / 2 / 3 … | Farthest | Test projects | By distance | Nearest test |");
        writer.WriteLine("|---|---:|---|---:|---:|---|---:|");
        var limit = Rows(detail);
        foreach (var row in radius.Projects.Take(limit))
        {
            writer.WriteLine($"| {Format.Cell(row.Project)} | {row.DependentsTotal} | {ByDistance(row.Dependents)} | {row.Farthest} | {row.TestsTotal} | {ByDistance(row.Tests)} | {(row.NearestTest is { } n ? n : "–")} |");
        }

        More(writer, radius.Projects.Count, limit);
    }

    /// <summary>The use of each reference: how many of the types of the dependency that the dependent can see it names.</summary>
    private static void Underused(TextWriter writer, UnderusedReport usage, string detail)
    {
        var t = usage.Totals;
        writer.WriteLine();
        writer.WriteLine("## Use of the project references");
        writer.WriteLine();
        writer.WriteLine(
            $"Of the {t.References} references between projects with code, the dependent names a median of {(t.MedianShare is { } median ? Format.Percent(median) : "–")} of the types of the dependency that it can see " +
            $"(public ones, and internal ones where the dependency lets it see them); {t.Below} are under {Format.Percent(t.Threshold)} (`--underused-below`), {t.Unused} name no type and are needed for nothing else, " +
            $"{t.TransitiveOnly} name none and are there for what they bring in, {t.ByDesign} are a program's reference to a module it composes (never named, MOD0004; left out of the counts)" +
            $"{(t.Loaded > 0 ? $", {t.Loaded} name none and put a project beside a program that finds it at run time (its controllers, or a walk through the assemblies): they stay" : "")}" +
            $"{(t.NoVisibleTypes > 0 ? $", {t.NoVisibleTypes} are to a project that shows no type" : "")}. " +
            "What the walk does not read counts as not named: a type found by reflection or by scanning an assembly, one that only `var` carries, and the types of packages.");
        writer.WriteLine();
        writer.WriteLine("| From | To | Types named | Visible | Share | |");
        writer.WriteLine("|---|---|---:|---:|---:|---|");
        var limit = Rows(detail);
        foreach (var row in usage.References.Take(limit))
        {
            var remark = row.Status switch { "unused" => "no type named", "transitive" => "needed only for what it brings in", "module" => "by design", "loaded" => "found at run time", _ => row.Share is { } s && s < t.Threshold ? "thin" : "" };
            writer.WriteLine($"| {Format.Cell(row.From)} | {Format.Cell(row.To)} | {row.Used} | {row.Visible} | {Format.OptionalPercent(row.Share)} | {remark} |");
        }

        More(writer, usage.References.Count, limit);
        var shown = usage.Exposure.Where(e => e.Unnamed > 0).ToList();
        if (shown.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine("The types a project shows that no other project names:");
            writer.WriteLine();
            writer.WriteLine("| Project | Visible types | Named by no other project | Share |");
            writer.WriteLine("|---|---:|---:|---:|");
            foreach (var row in shown.Take(limit))
            {
                writer.WriteLine($"| {Format.Cell(row.Project)} | {row.Visible} | {row.Unnamed} | {Format.Percent(row.Share)} |");
            }

            More(writer, shown.Count, limit);
        }
    }

    /// <summary>The links that hold a cycle: how much they weigh against all the links between the parts, and the heaviest of them with where they are made.</summary>
    private static void CycleLinks(TextWriter writer, CycleBreakReport broken, string indent)
    {
        const int Shown = 20;
        writer.WriteLine(
            $"{indent}- Taking out {broken.Links.Count} link(s), {broken.Weight} of the {broken.Between} that run between the parts of the cycle, would leave no cycle " +
            "(a set found by ordering the parts, not the lightest there is):");
        foreach (var link in broken.Links.Take(Shown))
        {
            var places = link.Places is { Count: > 0 } list ? " — " + string.Join(", ", list.Select(p => $"`{p}`")) : "";
            writer.WriteLine($"{indent}  - `{link.From}` → `{link.To}`, weight {link.Weight}{places}");
        }

        if (broken.Links.Count > Shown)
        {
            writer.WriteLine($"{indent}  - and {broken.Links.Count - Shown} more, in the JSON.");
        }
    }

    private static string Profile(CutProfile p) =>
        $"| {p.Modules} | {Format.Percent(p.Coupling)} | {Format.Ratio(p.Tcc)} | {Format.Ratio(p.Lcc)} | {Format.Percent(p.CohesiveLinks)} | {p.Fragmentation} | {Format.Percent(p.CohesiveShare)} " +
        $"| {p.Dependencies} | {p.Cycles} | {Format.Ratio(p.Instability)} | {Format.Ratio(p.Distance)} | {Format.Ratio(p.Modularity)} | {Format.Ratio(p.MQ)} | {Format.OptionalPercent(p.AbstractShare)} |";

    private static void Nodes(TextWriter writer, IReadOnlyList<NodeReport> nodes, string title, bool indent = false)
    {
        writer.WriteLine($"| {title} | Types | Links inside | In | Out | Out via contracts | Crossing | Ca | Ce | I | A | D | Methods | LCOM4 | TCC | LCC |");
        writer.WriteLine("|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|");
        foreach (var node in nodes)
        {
            var name = indent ? string.Concat(Enumerable.Repeat("&nbsp;&nbsp;", node.Depth)) + Format.Cell(node.Name) : Format.Cell(node.Path);
            writer.WriteLine(
                $"| {name} | {node.Types} | {node.Internal} | {node.LinksIn} | {node.LinksOut} | {Format.OptionalPercent(node.AbstractOut)} | {Format.Percent(node.Coupling)} | {node.Ca} | {node.Ce} " +
                $"| {Format.Ratio(node.Instability)} | {Format.Ratio(node.Abstractness)} | {Format.Ratio(node.Distance)} | {node.Methods} | {node.Lcom4} | {Format.Ratio(node.Tcc)} | {Format.Ratio(node.Lcc)} |");
        }
    }

    /// <summary>Two evaluations side by side: the projects' level and the cut with the change of each measure, then what came and went.</summary>
    public static void Comparison(TextWriter writer, EvaluateComparison comparison, string heading)
    {
        writer.WriteLine($"{heading}Since {Format.Step(comparison.Before)}");
        writer.WriteLine();
        if (comparison.BeforePartial)
        {
            writer.WriteLine("> The earlier evaluation had a partial inventory: what its walk missed can look like a change.");
            writer.WriteLine();
        }

        writer.WriteLine("| | Modules | Coupling | TCC | LCC | Cohesive links | Dependencies | Cycles |");
        writer.WriteLine("|---|---:|---:|---:|---:|---:|---:|---:|");
        Rows(writer, "Projects", comparison.ProjectsBefore, comparison.ProjectsAfter);
        Rows(writer, "The cut", comparison.CutBefore, comparison.CutAfter);
        writer.WriteLine();
        var kinds = comparison.EntriesBefore.Keys.Union(comparison.EntriesAfter.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal)
            .Select(k => (Kind: k, Before: comparison.EntriesBefore.GetValueOrDefault(k), After: comparison.EntriesAfter.GetValueOrDefault(k)))
            .Select(k => k.Before == k.After ? $"{k.After} {k.Kind}" : $"{k.Before} → {k.After} {k.Kind}");
        writer.WriteLine($"Entries: {string.Join(", ", kinds)}.");
        if (comparison.TotalsBefore.PropagationCost is { } before && comparison.TotalsAfter.PropagationCost is { } after)
        {
            writer.WriteLine($"Propagation cost: {Format.Percent(before)} → {Format.Percent(after)} ({Format.Points(before, after)}).");
        }

        if (comparison.RadiusBefore is { } radiusBefore && comparison.RadiusAfter is { } radiusAfter)
        {
            writer.WriteLine(
                $"Radius of a change: mean {Format.Mean(radiusBefore.MeanRadius)} → {Format.Mean(radiusAfter.MeanRadius)}, largest {radiusBefore.LargestRadius} → {radiusAfter.LargestRadius}, " +
                $"depth {radiusBefore.Depth} → {radiusAfter.Depth}.");
        }

        if (comparison.UsageBefore is { } usageBefore && comparison.UsageAfter is { } usageAfter)
        {
            writer.WriteLine(
                $"Use of the references: {usageBefore.References} → {usageAfter.References} reference(s), median use {Format.OptionalPercent(usageBefore.MedianShare)} → {Format.OptionalPercent(usageAfter.MedianShare)}, " +
                $"thin {usageBefore.Below} → {usageAfter.Below}, unused {usageBefore.Unused} → {usageAfter.Unused}.");
        }

        if (comparison.CutMeasuresBefore is { } cutBefore && comparison.CutMeasuresAfter is { } cutAfter)
        {
            writer.WriteLine(
                $"Radius and contract of the cut: {cutBefore.Modules} → {cutAfter.Modules} module(s), mean radius {Format.Mean(cutBefore.MeanRadius)} → {Format.Mean(cutAfter.MeanRadius)}, " +
                $"largest {cutBefore.LargestRadius} → {cutAfter.LargestRadius}, not reached by a test {cutBefore.WithoutTests} → {cutAfter.WithoutTests}, median share named {Format.OptionalPercent(cutBefore.MedianNamedShare)} → {Format.OptionalPercent(cutAfter.MedianNamedShare)}, " +
                $"all named {cutBefore.AllNamed} → {cutAfter.AllNamed}, none named {cutBefore.NoneNamed} → {cutAfter.NoneNamed}.");
        }

        writer.WriteLine(
            $"Reached: {Change(comparison.TotalsBefore.Types, comparison.TotalsAfter.Types)} types, {Change(comparison.TotalsBefore.Members, comparison.TotalsAfter.Members)} members, " +
            $"{Change(comparison.TotalsBefore.Links, comparison.TotalsAfter.Links)} links.");
        List(writer, "Projects added", comparison.ProjectsAdded);
        List(writer, "Projects removed", comparison.ProjectsRemoved);
        List(writer, "Modules of the cut added", comparison.ModulesAdded);
        List(writer, "Modules of the cut removed", comparison.ModulesRemoved);
        List(writer, "Kept whole for a cycle now", comparison.CyclesAdded);
        List(writer, "No longer kept whole for a cycle", comparison.CyclesRemoved);
    }

    private static string Change(long before, long after) => before == after ? $"{after}" : $"{before} → {after}";

    private static void Rows(TextWriter writer, string name, CutProfile before, CutProfile after)
    {
        writer.WriteLine(
            $"| {name}, before | {before.Modules} | {Format.Percent(before.Coupling)} | {Format.Ratio(before.Tcc)} | {Format.Ratio(before.Lcc)} | {Format.Percent(before.CohesiveLinks)} | {before.Dependencies} | {before.Cycles} |");
        writer.WriteLine(
            $"| {name}, now | {after.Modules} | {Format.Percent(after.Coupling)} | {Format.Ratio(after.Tcc)} | {Format.Ratio(after.Lcc)} | {Format.Percent(after.CohesiveLinks)} | {after.Dependencies} | {after.Cycles} |");
        writer.WriteLine(
            $"| change | {Format.Signed(after.Modules - before.Modules)} | {Format.Points(before.Coupling, after.Coupling)} | {Format.Signed((after.Tcc ?? 0) - (before.Tcc ?? 0))} " +
            $"| {Format.Signed((after.Lcc ?? 0) - (before.Lcc ?? 0))} | {Format.Points(before.CohesiveLinks, after.CohesiveLinks)} | {Format.Signed(after.Dependencies - before.Dependencies)} | {Format.Signed(after.Cycles - before.Cycles)} |");
    }

    private static void List(TextWriter writer, string title, List<string> items)
    {
        if (items.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine($"{title}: {string.Join(", ", items.Select(i => $"`{i}`"))}.");
        }
    }
}
