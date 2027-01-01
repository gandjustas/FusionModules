namespace FusionModules.Tool.Modularize;

/// <summary>A module of a variant, measured: its size, entries and data, and the project it would live in.</summary>
internal sealed class ModuleMeasures
{
    public required int Types { get; init; }

    public required int Entries { get; init; }

    public required int Entities { get; init; }

    /// <summary>The project holding three in five of its types, the largest module first; null: a new project. For a module of the solution's, with its libraries, the project of its ModuleBase.</summary>
    public string? Home { get; init; }

    /// <summary>The projects its types stay in: the home, and the libraries of a module of the solution's.</summary>
    public IReadOnlySet<string> Projects { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>The modules whose types it names, with how many types of each.</summary>
    public required SortedDictionary<int, int> DependsOn { get; init; }
}

/// <summary>
/// A variant on its axes — each one work or risk — and what is shown beside them
/// without taking part in the front: the checks and the sizes.
/// </summary>
internal sealed class VariantMeasures
{
    public required List<ModuleMeasures> Modules { get; init; }

    // The axes.
    /// <summary>Work: types that change project.</summary>
    public required int Moved { get; init; }

    /// <summary>Work: types verticals name of each other, with what they name of verticals — the contracts to extract.</summary>
    public required int Extracted { get; init; }

    /// <summary>Work: types of verticals that other modules name — dependencies to turn around.</summary>
    public required int ToInvert { get; init; }

    public int ContractWork => Extracted + ToInvert;

    /// <summary>Benefit: the share of the placed types that live in a vertical.</summary>
    public required double VerticalShare { get; init; }

    /// <summary>Risk: how many modules one entry's walk touches, the 95th percentile.</summary>
    public required double? PerEntryP95 { get; init; }

    /// <summary>Risk: modules in a cycle of names the contract work leaves: an edge all of whose types are extracted or inverted is priced there already.</summary>
    public required int InCycles { get; init; }

    // Shown, not axes.
    public required int NewProjects { get; init; }

    public required int? VerticalsWithoutTests { get; init; }

    /// <summary>Entities two verticals or more reach: a decision for a person (O-5).</summary>
    public required List<int> SharedEntities { get; init; }

    public required int AcrossPrograms { get; init; }

    public required int OverCeiling { get; init; }

    public required int UnderFloor { get; init; }


    public bool OnFront { get; set; }

    // What the reasons of each module are read from (ModularizeModule.Reasons): not in the JSON as such.
    /// <summary>For each dependency between two modules, the types of the second the first names.</summary>
    public Dictionary<(int From, int To), HashSet<int>> Named { get; init; } = [];

    /// <summary>The types to extract into contracts: what verticals name of each other, closed over what that names.</summary>
    public HashSet<int> ExtractedTypes { get; init; } = [];

    /// <summary>The types of verticals other modules name, not extracted: dependencies to turn around.</summary>
    public HashSet<int> InvertedTypes { get; init; } = [];

    /// <summary>For each module, the cycle it is in after the contract work (a component number), or -1.</summary>
    public int[] Cycle { get; init; } = [];

    /// <summary>The axes in the front's order, each to be made small: one to make large counts negative, none counts as 0.</summary>
    public double[] Axes => [.. Measures.Axes.Select(a => (a.Of(this) ?? 0) * (a.Direction == "max" ? -1 : 1))];
}

/// <summary>
/// An axis of the front: its id in the JSON, its column in the Markdown, whether it is made small (min) or large (max), whether it
/// counts the work of the steps or what the division is for, and its value of a variant.
/// </summary>
internal sealed record Axis(string Id, string Name, string Direction, string Means, Func<VariantMeasures, double?> Of, bool Percent = false);

internal static class Measures
{
    /// <summary>The five axes, defined once: the front, the JSON and the Markdown read them here.</summary>
    public static readonly Axis[] Axes =
    [
        new("moved", "types moved ↓", "min", "work", m => m.Moved),
        new("contractWork", "contract work (to extract + to invert) ↓", "min", "work", m => m.ContractWork),
        new("verticalShare", "types in verticals ↑", "max", "goal", m => m.VerticalShare, Percent: true),
        new("perEntryP95", "modules per entry, p95 ↓", "min", "goal", m => m.PerEntryP95),
        new("inCycles", "modules in cycles ↓", "min", "goal", m => m.InCycles),
    ];

    /// <summary>The solution's contract libraries: no module and no program, by its name …Contracts or …ModuleContracts, and another project references it.</summary>
    internal static IEnumerable<string> ContractLibraries(CodeGraph graph) =>
        graph.Projects.Values.Where(p => !p.IsModule && !graph.Mains.ContainsKey(p.Name)
                && new[] { p.Name, p.AssemblyName }.Any(n => n is "Contracts" or "ModuleContracts" || n.EndsWith(".Contracts", StringComparison.Ordinal) || n.EndsWith(".ModuleContracts", StringComparison.Ordinal))
                && graph.Projects.Values.Any(q => q.References.Contains(p.Name, StringComparer.Ordinal)))
            .Select(p => p.Name);

    public static VariantMeasures Of(ConstructionFacts facts, Variant variant)
    {
        var (graph, of, modules) = (facts.Graph, variant.Of, variant.Modules);
        var count = modules.Count;
        var types = new int[count];
        var entities = new int[count];
        foreach (var top in facts.Tops.Where(of.ContainsKey))
        {
            types[of[top]]++;
            entities[of[top]] += facts.Entities.Contains(top) ? 1 : 0;
        }

        var entries = new int[count];
        foreach (var entry in facts.Entries.Where(e => of.ContainsKey(e.Top)))
        {
            entries[of[entry.Top]]++;
        }

        var depends = Enumerable.Range(0, count).Select(_ => new SortedSet<int>()).ToArray();
        var dependsCount = Enumerable.Range(0, count).Select(_ => new SortedDictionary<int, int>()).ToArray();
        var named = new Dictionary<(int From, int To), HashSet<int>>();
        var (pairs, namedBy) = facts.PairsInOrder;
        foreach (var (from, to) in pairs.Where(p => of.ContainsKey(p.From) && of.ContainsKey(p.To)))
        {
            var (a, b) = (of[from], of[to]);
            if (a != b)
            {
                depends[a].Add(b);
                named.GetOrNew((a, b)).Add(to);
            }
        }

        foreach (var ((a, b), set) in named)
        {
            dependsCount[a][b] = set.Count;
        }

        bool IsVertical(int m) => modules[m].Kind == "vertical";

        // A module's home: a project holding three in five of its types, the largest module first. A program is the home of
        // its host only, unless it is a module already (a converted service): a module in the host's project would put it in
        // every deployment, which is what MOD0004 keeps the host from.
        // The code as it is moves nothing. Elsewhere a library of the program's own that no module names is the host's code, and stays with it.
        // A contract library the steps made (X.Contracts or X.ModuleContracts, a library another project references) holds its types
        // where they belong: they are not left to move, and it is no module's home (found on fitnet, where the second run made it the
        // home of the module whose context the contracts held, and on MyWarehouse, where a run right after the contracts step did not
        // know the library yet).
        var contractLibraries = ContractLibraries(graph).ToHashSet(StringComparer.Ordinal);
        var asLaidOut = variant.Id is "now-projects" or Construction.NowModules or Construction.ProjectModules;
        var composition = variant.Composition ?? facts.Analysis.Composition;
        bool MayHold(int m, string project) => !contractLibraries.Contains(project) && (asLaidOut || modules[m].Kind == "host" || !graph.Mains.ContainsKey(project) || facts.Clients.Contains(project)
            || (graph.Projects.TryGetValue(project, out var p) && p.IsModule)
            || (modules[m].Kind == "library" && !named.Keys.Any(k => k.To == m && modules[k.From].Kind != "host")));

        // A horizontal module is named after the project its types are in ("[h] Application"): it keeps that project, before a
        // vertical with more of its types there takes it and leaves the project's own code to move to a new one.
        bool NamedAfter(int m, string project) => modules[m].Name == $"[h] {project}";
        var homes = new Dictionary<int, string>();
        var taken = new HashSet<string>(StringComparer.Ordinal);
        var candidates = new List<(int Module, string Project, int Count, bool Whole)>();
        foreach (var byModule in facts.Tops.Where(of.ContainsKey).GroupBy(t => of[t]))
        {
            foreach (var byProject in byModule.GroupBy(t => graph[t].Project, StringComparer.Ordinal))
            {
                if (byProject.Count() * 5 >= types[byModule.Key] * 3 && MayHold(byModule.Key, byProject.Key))
                {
                    candidates.Add((byModule.Key, byProject.Key, byProject.Count(), false));
                }
            }

            // A vertical's home may be a module of the solution's with its libraries: its types stay in whichever of them they are.
            // In a layout by projects or folders each is a module of its own.
            if (IsVertical(byModule.Key) && (variant.Family != "now" || variant.Id == Construction.NowModules))
            {
                foreach (var whole in byModule.GroupBy(t => composition?.ModuleOf(graph[t].Project), StringComparer.Ordinal).Where(g => g.Key is not null && g.Count() * 5 >= types[byModule.Key] * 3))
                {
                    candidates.Add((byModule.Key, whole.Key!, whole.Count(), true));
                }
            }
        }

        var wholes = new HashSet<int>();
        foreach (var (m, project, _, whole) in candidates.OrderByDescending(c => NamedAfter(c.Module, c.Project)).ThenByDescending(c => c.Count).ThenByDescending(c => c.Whole).ThenBy(c => c.Module).ThenBy(c => c.Project, StringComparer.Ordinal))
        {
            // A program is shared by its host and the libraries of its own that stay with it: all of them are the host's code.
            var hostsCode = !asLaidOut && graph.Mains.ContainsKey(project) && modules[m].Kind is "host" or "library";
            if (!homes.ContainsKey(m) && (hostsCode || taken.Add(project)))
            {
                homes[m] = project;
                if (whole)
                {
                    wholes.Add(m);
                }
            }
        }

        // A library of a module's that another module of the variant is at home in is that one's.
        var projectsOf = homes.ToDictionary(h => h.Key, h => (IReadOnlySet<string>)(wholes.Contains(h.Key)
            ? composition!.ProjectsOf(h.Value).Where(p => p == h.Value || !homes.Values.Contains(p, StringComparer.Ordinal)).ToHashSet(StringComparer.Ordinal)
            : new HashSet<string>([h.Value], StringComparer.Ordinal)));

        // The host's code stays where it is: no step moves it, and it was left to move after the last step (fitnet, eShop, VSA).
        var declarations = Declarations.Of(facts.Analysis);
        var moved = facts.Tops.Count(t => of.TryGetValue(t, out var m) && modules[m].Kind != "host" && !(projectsOf.TryGetValue(m, out var stays) && stays.Contains(graph[t].Project)) && !contractLibraries.Contains(graph[t].Project)
            && !declarations.IsStatements(graph[t].Project, graph[t].Name));

        // Contracts: what verticals name of each other, closed over what that names of verticals; then what the others name of verticals.
        var verticalPairs = named.Keys.Where(p => IsVertical(p.From) && IsVertical(p.To)).ToList();
        var extracted = new HashSet<int>(verticalPairs.SelectMany(p => named[p]));
        var queue = new Queue<int>(extracted.Order());
        while (queue.TryDequeue(out var type))
        {
            foreach (var to in namedBy[type].Where(t => of.TryGetValue(t, out var m) && IsVertical(m) && extracted.Add(t)))
            {
                queue.Enqueue(to);
            }
        }

        var inverted = named.Where(p => !IsVertical(p.Key.From) && IsVertical(p.Key.To)).SelectMany(p => p.Value).Where(t => !extracted.Contains(t)).ToHashSet();
        // A cycle the contract work breaks is counted once, there: every merge variant had one on every input, and it told nothing apart.
        var cycleEdges = depends.SelectMany((set, a) => set.Select(b => (a, b))).Where(e => !named[e].All(t => extracted.Contains(t) || inverted.Contains(t)));
        var cycleList = cycleEdges.ToList();
        var component = Components.Of(count, cycleList);
        var together = component.CountBy(c => c).ToDictionary();
        var cycleOf = component.Select(c => together[c] > 1 ? c : -1).ToArray();

        // What each entry goes through: the modules, and, for one of a vertical, the entities.
        var perEntry = new double[facts.Entries.Count];
        var lastSeen = new int[count];
        Array.Fill(lastSeen, -1);
        var verticalsOf = facts.Entities.Where(of.ContainsKey).Where(entity => !IsVertical(of[entity])).ToDictionary(entity => entity, _ => new HashSet<int>());
        for (var e = 0; e < perEntry.Length; e++)
        {
            var entry = facts.Entries[e];
            var vertical = of.TryGetValue(entry.Top, out var own) && IsVertical(own) ? own : -1;
            foreach (var top in entry.Tops)
            {
                if (of.TryGetValue(top, out var m) && lastSeen[m] != e)
                {
                    lastSeen[m] = e;
                    perEntry[e]++;
                }

                if (vertical >= 0 && verticalsOf.TryGetValue(top, out var verticals))
                {
                    verticals.Add(vertical);
                }
            }
        }

        Array.Sort(perEntry);

        int? withoutTests = null;
        if (facts.Analysis.TestSources.Count > 0)
        {
            var distance = new int[count];
            Array.Fill(distance, -1);
            var tests = new Queue<int>();
            foreach (var m in facts.TestTops.Where(of.ContainsKey).Select(t => of[t]).Distinct().Order())
            {
                distance[m] = 0;
                tests.Enqueue(m);
            }

            while (tests.TryDequeue(out var current))
            {
                foreach (var n in depends[current].Where(n => distance[n] < 0))
                {
                    distance[n] = distance[current] + 1;
                    tests.Enqueue(n);
                }
            }

            withoutTests = Enumerable.Range(0, count).Count(m => IsVertical(m) && distance[m] < 0);
        }

        var shared = verticalsOf.Where(v => v.Value.Count >= 2).Select(v => v.Key).Order().ToList();

        var sizes = types.ToList();
        return new VariantMeasures
        {
            Modules = [.. Enumerable.Range(0, count).Select(m => new ModuleMeasures { Types = types[m], Entries = entries[m], Entities = entities[m], Home = homes.GetValueOrDefault(m), Projects = projectsOf.GetValueOrDefault(m) ?? new HashSet<string>(StringComparer.Ordinal), DependsOn = dependsCount[m] })],
            Moved = moved,
            Extracted = extracted.Count,
            ToInvert = inverted.Count,
            VerticalShare = facts.Tops.Count == 0 ? 0 : (double)Enumerable.Range(0, count).Where(IsVertical).Sum(m => types[m]) / facts.Tops.Count,
            PerEntryP95 = perEntry.Length == 0 ? null : Footprints.Percentile(perEntry, 0.95),
            InCycles = Components.Cycles(count, cycleList).Nodes,
            NewProjects = Enumerable.Range(0, count).Count(m => !homes.ContainsKey(m)),
            VerticalsWithoutTests = withoutTests,
            SharedEntities = shared,
            AcrossPrograms = facts.Tops.Where(of.ContainsKey).GroupBy(t => of[t])
                .Count(types => types.Select(t => facts.ProgramOf.GetValueOrDefault(graph[t].Project)).OfType<string>().Distinct(StringComparer.Ordinal).Count() > 1),
            OverCeiling = sizes.Count(s => s > facts.Ceiling),
            UnderFloor = Enumerable.Range(0, count).Count(m => IsVertical(m) && types[m] < facts.Floor),
            Named = named,
            ExtractedTypes = extracted,
            InvertedTypes = inverted,
            Cycle = cycleOf,
        };
    }

    /// <summary>
    /// A variant is on the front when no other is as good on every axis and better on one. A variant with a module over the ceiling
    /// is not a modular one: it is shown, never on the front, and dominates nothing — else one module of the
    /// whole application, all of it "vertical", would be the best on every axis but the work.
    /// </summary>
    public static void MarkFront(IReadOnlyList<VariantMeasures> rows)
    {
        var within = rows.Where(r => r.OverCeiling == 0).ToList();
        foreach (var row in rows)
        {
            var a = row.Axes;
            row.OnFront = row.OverCeiling == 0 && !within.Any(other =>
            {
                var b = other.Axes;
                return !ReferenceEquals(other, row) && b.Zip(a).All(x => x.First <= x.Second + 1e-12) && b.Zip(a).Any(x => x.First < x.Second - 1e-12);
            });
        }
    }
}
