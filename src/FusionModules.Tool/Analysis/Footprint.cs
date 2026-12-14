namespace FusionModules.Tool;

/// <summary>What one entry reaches alone: its nodes and the links among them, by the walk's own rules.</summary>
internal sealed record EntryWalk(int Entry, int[] Nodes, (int From, int To, int Count)[] Links);

/// <summary>
/// The walk run from each entry on its own. What all the entries reach together is the union of
/// these, and the links of each are counted as the walk counts them.
/// </summary>
internal sealed class EntryWalks(IReadOnlyList<EntryWalk> all)
{
    public IReadOnlyList<EntryWalk> All { get; } = all;

    public static EntryWalks Of(CodeGraph graph, IReadOnlyDictionary<string, HashSet<string>>? services, IReadOnlyList<int> entries)
    {
        var walker = new Walker(graph, services);
        var walks = new List<EntryWalk>(entries.Count);
        foreach (var entry in entries)
        {
            var reach = walker.Run([entry]);
            // The nodes in the order of the graph; the links as the walk made them, which the consumers only add up.
            var nodes = reach.Visited.ToArray();
            Array.Sort(nodes);
            walks.Add(new EntryWalk(entry, nodes, [.. reach.Links.Select(l => (l.Key.From, l.Key.To, l.Value))]));
        }

        return new EntryWalks(walks);
    }
}

/// <summary>
/// How many modules the code an entry runs is in, and how much of what it runs crosses from one
/// module to another: the middle and the high end over all the entries, and the share of entries that
/// stay within one module and within two.
/// </summary>
internal sealed record EntryFootprint
{
    public int Entries { get; init; }

    /// <summary>The modules holding something the entry reaches: the median over the entries.</summary>
    public double Median { get; init; }

    /// <summary>The 95th percentile, nearest rank.</summary>
    public double P95 { get; init; }

    public double Within1 { get; init; }

    public double Within2 { get; init; }

    /// <summary>The weight of the links an entry reaches that run from one module to another: the median over the entries.</summary>
    public double CrossingMedian { get; init; }

    public double CrossingP95 { get; init; }
}

/// <summary>An entry's footprint.</summary>
internal sealed record EntryFootprintRow
{
    public string Kind { get; init; } = "";

    public string Name { get; init; } = "";

    public string Project { get; init; } = "";

    public string? File { get; init; }

    public int Line { get; init; }

    public int Modules { get; init; }

    public long Crossings { get; init; }

    /// <summary>The modules, by their names.</summary>
    public List<string> Via { get; init; } = [];
}

internal static class Footprints
{
    /// <param name="walks">What each entry reaches.</param>
    /// <param name="moduleOf">The module of a node, or −1 for code that is not counted.</param>
    /// <param name="crossing">The weight of a reached link that runs from one module to another (0 inside one, or when an end is not counted).</param>
    public static (EntryFootprint Summary, List<(EntryWalk Walk, int[] Modules, long Crossings)> Entries)? Measure(
        EntryWalks walks, Func<int, int> moduleOf, Func<int, int, int, long> crossing)
    {
        if (walks.All.Count == 0)
        {
            return null;
        }

        var entries = new List<(EntryWalk, int[], long)>(walks.All.Count);
        foreach (var walk in walks.All)
        {
            var modules = walk.Nodes.Select(moduleOf).Where(m => m >= 0).Distinct().Order().ToArray();
            long crossings = 0;
            foreach (var (from, to, count) in walk.Links)
            {
                crossings += crossing(from, to, count);
            }

            entries.Add((walk, modules, crossings));
        }

        var counts = entries.Select(e => (double)e.Item2.Length).Order().ToArray();
        var crossed = entries.Select(e => (double)e.Item3).Order().ToArray();
        var summary = new EntryFootprint
        {
            Entries = entries.Count,
            Median = Median(counts),
            P95 = Percentile(counts, 0.95),
            Within1 = (double)counts.Count(c => c <= 1) / counts.Length,
            Within2 = (double)counts.Count(c => c <= 2) / counts.Length,
            CrossingMedian = Median(crossed),
            CrossingP95 = Percentile(crossed, 0.95),
        };
        return (summary, entries);
    }

    /// <summary>The middle of sorted values: the middle one, or the mean of the two in the middle.</summary>
    public static double Median(double[] sorted) =>
        sorted.Length % 2 == 1 ? sorted[sorted.Length / 2] : (sorted[(sorted.Length / 2) - 1] + sorted[sorted.Length / 2]) / 2;

    /// <summary>Nearest rank: the value at ⌈p·n⌉ of the sorted ones.</summary>
    public static double Percentile(double[] sorted, double p) => sorted[Math.Max((int)Math.Ceiling(p * sorted.Length), 1) - 1];

    /// <summary>The module of each node of the graph under a cut of the forest; −1 where the walk did not reach.</summary>
    public static int[] ModuleOfNodes(CodeGraph graph, Forest forest, IReadOnlyList<int> modules) =>
        ModuleOfNodes(graph, forest, forest.ModuleOfLeaf(modules));

    /// <param name="byLeaf">The module of each leaf under the cut: <see cref="Forest.ModuleOfLeaf"/>.</param>
    public static int[] ModuleOfNodes(CodeGraph graph, Forest forest, Dictionary<int, int> byLeaf)
    {
        var result = new int[graph.Count];
        for (var node = 0; node < result.Length; node++)
        {
            result[node] = forest.LeafOf.TryGetValue(graph[node].Top, out var leaf) && byLeaf.TryGetValue(leaf, out var module) ? module : -1;
        }

        return result;
    }

    /// <summary>The ten entries that run through the most modules, then across the most links.</summary>
    public static List<EntryFootprintRow> Largest(
        CodeGraph graph, List<(EntryWalk Walk, int[] Modules, long Crossings)> entries, Func<int, string> name, int take = 10) =>
        [.. entries
            .Select(e => (e.Walk, e.Modules, e.Crossings, Node: graph[e.Walk.Entry]))
            .OrderByDescending(e => e.Modules.Length).ThenByDescending(e => e.Crossings)
            .ThenBy(e => e.Node.Name, StringComparer.Ordinal).ThenBy(e => e.Node.Entry, StringComparer.Ordinal).ThenBy(e => e.Node.Project, StringComparer.Ordinal)
            .Take(take)
            .Select(e => new EntryFootprintRow
            {
                Kind = e.Node.Entry!,
                Name = e.Node.Name,
                Project = e.Node.Project,
                File = e.Node.DeclaredIn,
                Line = e.Node.Line,
                Modules = e.Modules.Length,
                Crossings = e.Crossings,
                Via = [.. e.Modules.Select(name).Order(StringComparer.Ordinal)],
            })];
}
