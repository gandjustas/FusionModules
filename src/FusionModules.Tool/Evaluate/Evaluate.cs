using System.Globalization;
using System.Text;
using System.Text.Json;
using FusionModules.Tool.Probe;

namespace FusionModules.Tool;

/// <summary><c>dotnet modules evaluate</c>: the analysis as a document, and the document against an earlier one.</summary>
internal static class Evaluate
{
    public const string FileName = "evaluate";

    public static EvaluateDocument Report(Analysis analysis, EvaluateOptions options)
    {
        var (graph, reach, forest, cohesion) = (analysis.Graph, analysis.Reach, analysis.Forest, analysis.Cohesion);
        NodeReport Node(int n) => NodeOf(forest.Nodes[n], cohesion[n]);

        var document = new EvaluateDocument
        {
            Kind = "evaluate",
            Tool = $"FusionModules.Tool {Program.Version}",
            GeneratedAtUtc = DateTimeOffset.UtcNow,
            Root = analysis.Inventory.Root,
            Input = analysis.Inventory.Input.Path,
            Step = new StepInfo { Label = options.Label, Commit = analysis.Commit },
            Objective = options.Objective,
            Inventory = new EvaluateInventory
            {
                Source = options.InventoryFile is not null ? "file" : options.NoInventory ? "none" : "probe",
                Partial = analysis.PartialInventory,
                Hosts = analysis.Hosts,
                ResolvedByContainer = reach.ResolvedByContainer,
                ResolvedToAll = reach.ResolvedToAll,
            },
            Notes = analysis.Notes,
        };

        foreach (var entry in reach.Entries.Select(e => graph[e]).OrderBy(e => e.Entry, StringComparer.Ordinal).ThenBy(e => e.Name, StringComparer.Ordinal))
        {
            document.Entries.ByKind.Increment(entry.Entry!);
            document.Entries.List.Add(new EntryReport { Kind = entry.Entry!, Name = entry.Name, Project = entry.Project, File = entry.DeclaredIn, Line = entry.Line });
        }

        document.Entries.Mains = [.. analysis.Mains.Select(m => graph[m].Project).Order(StringComparer.Ordinal)];
        document.Entries.NotPackable = analysis.NotPackable.Count > 0 ? [.. analysis.NotPackable] : null;
        EntrySources(analysis, document.Entries);
        document.Entries.Unmatched = analysis.Unmatched;
        var propagation = Propagation.Of(graph, reach);
        document.Totals = new EvaluateTotals
        {
            Projects = forest.Projects.Count,
            Types = forest.LeafOf.Count,
            Members = reach.Reached.Count(r => r),
            Links = forest.Total,
            PropagationCost = propagation?.Cost,
            PropagationTypes = propagation?.Types,
        };

        document.Levels = [.. analysis.Levels.Select(l =>
        {
            var measured = Profile(analysis, l.Modules);
            return new LevelReport
            {
                Level = l.Level,
                Profile = measured.Profile,
                CycleLinks = measured.Cycles,
                Dependencies = l.Level != "projects" ? null : [.. measured.Links
                    .OrderBy(k => forest.Nodes[k.Key.From].Path, StringComparer.Ordinal).ThenBy(k => forest.Nodes[k.Key.To].Path, StringComparer.Ordinal)
                    .Select(k => new DependencyReport { From = forest.Nodes[k.Key.From].Path, To = forest.Nodes[k.Key.To].Path, Links = k.Value, Back = measured.Links.GetValueOrDefault((k.Key.To, k.Key.From)) })],
            };
        })];
        document.Front = [.. analysis.Front.Select((p, i) => new FrontReport { Modules = p.Modules.Count, Coupling = p.Coupling, CohesiveLinks = p.CohesiveLinks, Knee = i == analysis.Knee })];

        var (cutProfile, footprints, cutCycles, links) = Profile(analysis, analysis.Cut);
        document.Cut = new CutReport
        {
            Profile = cutProfile,
            CycleLinks = cutCycles,
            LargestFootprints = footprints is null ? null : Footprints.Largest(graph, footprints, m => forest.Nodes[m].Path),
            Modules = [.. analysis.Cut.Select(Node)],
            Dependencies = [.. links
                .OrderByDescending(l => l.Value).ThenBy(l => forest.Nodes[l.Key.From].Path, StringComparer.Ordinal).ThenBy(l => forest.Nodes[l.Key.To].Path, StringComparer.Ordinal)
                .Select(l => new DependencyReport
                {
                    From = forest.Nodes[l.Key.From].Path,
                    To = forest.Nodes[l.Key.To].Path,
                    Links = l.Value,
                    Back = links.GetValueOrDefault((l.Key.To, l.Key.From)),
                })],
            Diagram = Mermaid.Modules(
                [.. analysis.Cut.Select(m => (Mermaid.Label(forest.Nodes[m].Path), forest.Nodes[m].Types))],
                [.. links.Select(l => (analysis.Cut.IndexOf(l.Key.From), analysis.Cut.IndexOf(l.Key.To), l.Value))]),
            KeptWhole = [.. forest.CyclicChildren.OrderBy(c => forest.Nodes[c.Key].Path, StringComparer.Ordinal)
                .Select(c => new KeptWhole
                {
                    Node = forest.Nodes[c.Key].Path,
                    Cycle = [.. c.Value.Select(child => forest.Nodes[child].Name)],
                    CycleLinks = forest.CycleBreaks.TryGetValue(c.Key, out var broken) ? Report(broken, n => forest.Nodes[n].Path) : null,
                })],
        };

        var splitGenerated = forest.Nodes.Count(n => n.Kind == "type" && n.Generated && cohesion[n.Index].Lcom4 > 1);
        document.SplitTypesGenerated = splitGenerated > 0 ? splitGenerated : null;
        document.SplitTypes = [.. forest.Nodes.Where(n => n.Kind == "type" && !n.Generated && cohesion[n.Index].Lcom4 > 1)
            .OrderByDescending(n => cohesion[n.Index].Lcom4).ThenBy(n => n.Path, StringComparer.Ordinal).Select(n => Node(n.Index))];
        document.Forest = [.. forest.Nodes.Select(n => Node(n.Index))];
        document.Projects = [.. graph.Projects.Values.OrderBy(p => p.Name, StringComparer.Ordinal).Select(p => new ProjectReport
        {
            Name = p.Name,
            Module = p.IsModule,
            References = p.References,
            Node = forest.Projects.Select(n => forest.Nodes[n]).FirstOrDefault(n => n.Name == p.Name) is { } node ? Node(node.Index) : null,
        })];
        var unreached = Enumerable.Range(0, graph.Count).Where(n => graph[n].Kind == NodeKind.Type && graph[n].Top == n && !forest.LeafOf.ContainsKey(n)).ToList();
        document.Unreached = [.. unreached.Where(n => !graph[n].Generated).Select(n => $"{graph[n].Project}/{graph[n].File}#{graph[n].Name}").Order(StringComparer.Ordinal)];
        if (unreached.Any(n => graph[n].Generated))
        {
            document.UnreachedGenerated = new SortedDictionary<string, int>(unreached.Where(n => graph[n].Generated).GroupBy(n => graph[n].Project, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal), StringComparer.Ordinal);
        }
        document.Radius = ReferenceMeasures.Radius(analysis);
        document.Radius.Notes = analysis.TestNotes.Count > 0 ? [.. analysis.TestNotes] : null;
        document.Underused = ReferenceMeasures.Underused(analysis, options.UnderusedBelow);
        document.LevelMeasures = CutMeasures.Of(analysis);
        document.Boundaries = BoundariesMeasure.Of(analysis);
        document.Modules = ModulesMeasure.Of(analysis);
        document.Summary = EvaluateSummary.Of(document);
        return document;
    }

    /// <summary>
    /// What the entries of a solution come from, when some come from a source that is not the host's — a program's Main whatever else
    /// there is, a library's open members, a client's handlers, a function's trigger — and how they divide among the projects.
    /// </summary>
    private static void EntrySources(Analysis analysis, EvaluateEntries entries)
    {
        var graph = analysis.Graph;
        var sources = new List<string>();
        if (analysis.MainsAlways.Count > 0)
        {
            sources.Add($"main: {string.Join(", ", analysis.MainsAlways.Select(m => graph[m].Project).Order(StringComparer.Ordinal))} — a console or client program is entered at its Main, whatever else the solution has.");
        }

        if (analysis.PublicApi.Count > 0)
        {
            sources.Add($"public-api: the open members of the open types of {string.Join(", ", analysis.Surface)} — the surface of a library that nothing in the solution references, which no program here uses.");
        }

        if (entries.ByKind.ContainsKey("ui-handler"))
        {
            sources.Add("ui-handler: methods taking (object, EventArgs) in the types of a client application; what XAML or a designer file wires to a control is not in the code that was read.");
        }

        if (entries.ByKind.ContainsKey("function"))
        {
            sources.Add("function: methods with [Function] or [FunctionName], which the Functions host calls from their triggers.");
        }

        if (sources.Count == 0)
        {
            return;
        }

        entries.Sources = sources;
        entries.ByProject = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var entry in entries.List)
        {
            entries.ByProject.Increment(entry.Project);
        }
    }

    /// <summary>The links a cycle is broken at, as the report says them: by the path of each module they join.</summary>
    private static CycleBreakReport Report(CycleBreak broken, Func<int, string> name) => new()
    {
        Links = [.. broken.Links.Select(l => new CycleLinkReport { From = name(l.From), To = name(l.To), Weight = l.Weight, Places = l.Places.Count > 0 ? [.. l.Places] : null })],
        Weight = broken.Weight,
        Between = broken.Between,
    };

    /// <summary>A cut's profile with the footprint of the entries in it.</summary>
    private static (CutProfile Profile, List<(EntryWalk Walk, int[] Modules, long Crossings)>? Entries, CycleBreakReport? Cycles, Dictionary<(int From, int To), long> Links) Profile(Analysis analysis, IReadOnlyList<int> modules)
    {
        // What the cut makes of the leaves and of their links is worked out once for all that is measured over it.
        var byLeaf = analysis.Forest.ModuleOfLeaf(modules);
        var links = Cuts.ModuleLinks(analysis.Forest, modules, byLeaf);
        var profile = Cuts.Profile(analysis.Forest, analysis.Cohesion, modules, links);
        var moduleOf = Footprints.ModuleOfNodes(analysis.Graph, analysis.Forest, byLeaf);
        var measured = Footprints.Measure(
            analysis.Walks,
            node => moduleOf[node],
            (from, to, count) => moduleOf[from] >= 0 && moduleOf[to] >= 0 && moduleOf[from] != moduleOf[to] ? count : 0);
        long between = 0, abstractBetween = 0;
        foreach (var ((from, to), count) in analysis.Reach.Links)
        {
            if (moduleOf[from] >= 0 && moduleOf[to] >= 0 && moduleOf[from] != moduleOf[to])
            {
                between += count;
                if (analysis.Graph[analysis.Graph[to].Type].IsContract)
                {
                    abstractBetween += count;
                }
            }
        }

        profile = profile with { AbstractBetween = abstractBetween, AbstractShare = between == 0 ? null : (double)abstractBetween / between };
        // Where the modules use each other in a cycle: the links that hold it.
        var cycles = profile.Cycles == 0
            ? null
            : CycleLinks.Of(analysis.Forest.Authored(links), CycleLinks.Places(analysis.Graph, analysis.Reach, node => moduleOf[node])) is { } broken
                ? Report(broken, n => analysis.Forest.Nodes[n].Path)
                : null;
        return measured is { } m ? (profile with { Footprint = m.Summary }, m.Entries, cycles, links) : (profile, null, cycles, links);
    }

    private static NodeReport NodeOf(ForestNode node, CohesionMetrics cohesion) => new()
    {
        Path = node.Path,
        Kind = node.Kind,
        Name = node.Name,
        Depth = node.Depth,
        Types = node.Types,
        Internal = node.Internal,
        LinksIn = node.LinksIn,
        LinksOut = node.LinksOut,
        LinksOutAbstract = node.LinksOutAbstract,
        AbstractOut = node.LinksOut == 0 ? null : (double)node.LinksOutAbstract / node.LinksOut,
        Coupling = node.Coupling,
        Ca = node.Ca,
        Ce = node.Ce,
        Instability = node.Instability,
        Abstractness = node.Abstractness,
        Distance = node.Distance,
        Methods = cohesion.Methods,
        VisibleMethods = cohesion.VisibleMethods,
        Lcom4 = cohesion.Lcom4,
        Tcc = cohesion.Tcc,
        Lcc = cohesion.Lcc,
        Absorbed = node.Absorbed.Count > 0 ? node.Absorbed : null,
    };

    /// <summary>An evaluate.json, or the directory that holds one.</summary>
    public static async Task<EvaluateDocument> ReadAsync(string path)
    {
        var file = Directory.Exists(path) ? Path.Combine(path, FileName + ".json") : path;
        if (!File.Exists(file))
        {
            throw new InventoryInputException($"No evaluation at {path}: expected an {FileName}.json, or a directory that holds one.");
        }

        try
        {
            await using var stream = File.OpenRead(file);
            return await JsonSerializer.DeserializeAsync<EvaluateDocument>(stream, JsonFormat.Options) is { Kind: "evaluate" } document
                ? document
                : throw new InventoryInputException($"{file} is not an evaluation: take one with `{Invocation.Tool} evaluate -o <directory>`.");
        }
        catch (JsonException exception)
        {
            throw new InventoryInputException($"{file} is not an evaluation: {exception.Message}");
        }
    }

    public static EvaluateComparison Compare(EvaluateDocument before, EvaluateDocument after)
    {
        static CutProfile Projects(EvaluateDocument document) => document.Levels.FirstOrDefault(l => l.Level == "projects")?.Profile ?? new CutProfile();
        static (List<string> Added, List<string> Removed) Difference(IEnumerable<string> before, IEnumerable<string> after)
        {
            var (was, now) = (before.ToHashSet(StringComparer.Ordinal), after.ToHashSet(StringComparer.Ordinal));
            return ([.. now.Except(was, StringComparer.Ordinal).Order(StringComparer.Ordinal)], [.. was.Except(now, StringComparer.Ordinal).Order(StringComparer.Ordinal)]);
        }

        static ModuleLevelReport? CutLevel(EvaluateDocument document) => document.LevelMeasures?.Levels.FirstOrDefault(l => l.Level == "cut");

        // A measure is compared when both documents have it.
        static (T? Before, T? After) Both<T>(T? before, T? after)
            where T : class => before is not null && after is not null ? (before, after) : (null, null);

        var radius = Both(before.Radius?.Totals, after.Radius?.Totals);
        var usage = Both(before.Underused?.Totals, after.Underused?.Totals);
        var cut = Both(CutLevel(before), CutLevel(after));
        var projects = Difference(before.Projects.Where(p => p.Node is not null).Select(p => p.Name), after.Projects.Where(p => p.Node is not null).Select(p => p.Name));
        var modules = Difference(before.Cut.Modules.Select(m => m.Path), after.Cut.Modules.Select(m => m.Path));
        var cycles = Difference(before.Cut.KeptWhole.Select(k => k.Node), after.Cut.KeptWhole.Select(k => k.Node));
        return new EvaluateComparison
        {
            Before = before.Step,
            After = after.Step,
            BeforePartial = before.Inventory.Partial,
            ProjectsBefore = Projects(before),
            ProjectsAfter = Projects(after),
            CutBefore = before.Cut.Profile,
            CutAfter = after.Cut.Profile,
            EntriesBefore = before.Entries.ByKind,
            EntriesAfter = after.Entries.ByKind,
            TotalsBefore = before.Totals,
            TotalsAfter = after.Totals,
            RadiusBefore = radius.Before,
            RadiusAfter = radius.After,
            UsageBefore = usage.Before,
            UsageAfter = usage.After,
            CutMeasuresBefore = cut.Before,
            CutMeasuresAfter = cut.After,
            ProjectsAdded = projects.Added,
            ProjectsRemoved = projects.Removed,
            ModulesAdded = modules.Added,
            ModulesRemoved = modules.Removed,
            CyclesAdded = cycles.Added,
            CyclesRemoved = cycles.Removed,
        };
    }
}

/// <summary>Mermaid for module graphs: evaluate's cut.</summary>
internal static class Mermaid
{
    /// <summary>A module's name in a diagram: its path, a type by its short name; entities for what Mermaid would read as markup.</summary>
    public static string Label(string path)
    {
        var hash = path.IndexOf('#', StringComparison.Ordinal);
        if (hash >= 0)
        {
            var type = path[(hash + 1)..];
            var generic = type.IndexOf('<', StringComparison.Ordinal);
            var dot = (generic < 0 ? type : type[..generic]).LastIndexOf('.');
            path = path[..hash] + "#" + type[(dot + 1)..];
        }

        return Escape(path);
    }

    public static string Escape(string text) =>
        text.Replace("\"", "#quot;", StringComparison.Ordinal).Replace("<", "#lt;", StringComparison.Ordinal).Replace(">", "#gt;", StringComparison.Ordinal);

    /// <param name="modules">Label and size in types.</param>
    /// <param name="links">From and to by position, and the links.</param>
    public static string Modules(IReadOnlyList<(string Label, int Size)> modules, IReadOnlyList<(int From, int To, long Links)> links)
    {
        var text = new StringBuilder("flowchart LR\n");
        for (var m = 0; m < modules.Count; m++)
        {
            var (label, size) = modules[m];
            text.Append(CultureInfo.InvariantCulture, $"  m{m}[\"{label}<br/>{size} type{(size == 1 ? "" : "s")}\"]\n");
        }

        foreach (var (from, to, count) in links.Where(l => l.From >= 0 && l.To >= 0).OrderByDescending(l => l.Links).ThenBy(l => l.From).ThenBy(l => l.To))
        {
            text.Append(CultureInfo.InvariantCulture, $"  m{from} -->|{count}| m{to}\n");
        }

        return text.ToString();
    }
}
