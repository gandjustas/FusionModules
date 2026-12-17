using System.Numerics;

namespace FusionModules.Tool;

/// <summary>
/// The propagation cost of the types the entries reach: the share of all pairs of types in which the
/// first depends on the second, directly or through others, a type counting as depending on itself.
/// What it counts is structure — a lower bound on what a change reaches: what the types share through
/// the database or a message, and what changes together in the history, it does not see.
/// </summary>
internal static class Propagation
{
    /// <summary>The columns of types counted in one pass, in 64-bit words: a pass holds a row of this many words for each component.</summary>
    private const int Words = 64;

    /// <summary>
    /// One type depends on another when a member of the first links to a member of the other or to the
    /// other itself. Types that depend on each other in a cycle reach the same types; the components
    /// of the cycles are taken in the order of their dependencies, each reaching its own types and what
    /// those it depends on reach.
    /// </summary>
    public static (double Cost, int Types)? Of(CodeGraph graph, Reach reach)
    {
        var types = Enumerable.Range(0, graph.Count).Where(n => reach.Reached[n]).Select(n => graph[n].Top).Distinct().Order().ToArray();
        if (types.Length == 0)
        {
            return null;
        }

        var index = types.ToPositions();
        var edges = reach.Links.Keys
            .Select(l => (From: index[graph[l.From].Top], To: index[graph[l.To].Top]))
            .Where(e => e.From != e.To)
            .Distinct()
            .ToList();
        var component = Components.Of(types.Length, edges);
        var count = component.Max() + 1;
        var members = Enumerable.Range(0, count).Select(_ => new List<int>()).ToArray();
        for (var type = 0; type < types.Length; type++)
        {
            members[component[type]].Add(type);
        }

        var successors = Enumerable.Range(0, count).Select(_ => new HashSet<int>()).ToArray();
        foreach (var (from, to) in edges)
        {
            if (component[from] != component[to])
            {
                successors[component[from]].Add(component[to]);
            }
        }

        // A component is numbered after everything it depends on: one pass in order sees them first.
        long reaching = 0;
        var rows = new ulong[count][];
        for (var first = 0; first < types.Length; first += Words * 64)
        {
            for (var c = 0; c < count; c++)
            {
                var row = rows[c] ??= new ulong[Words];
                Array.Clear(row);
                foreach (var type in members[c].Where(t => t >= first && t < first + (Words * 64)))
                {
                    row[(type - first) / 64] |= 1UL << ((type - first) % 64);
                }

                foreach (var next in successors[c])
                {
                    for (var w = 0; w < Words; w++)
                    {
                        row[w] |= rows[next][w];
                    }
                }

                var bits = 0;
                foreach (var word in row)
                {
                    bits += BitOperations.PopCount(word);
                }

                reaching += (long)bits * members[c].Count;
            }
        }

        return ((double)reaching / ((double)types.Length * types.Length), types.Length);
    }
}
