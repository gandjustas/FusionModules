namespace FusionModules.Tool;

/// <summary>A link that holds a cycle: the parts it runs between (nodes of the forest, or modules), its weight, and the places in the code that make it.</summary>
internal sealed record CycleLink(int From, int To, long Weight, IReadOnlyList<string> Places);

/// <summary>
/// A set of links whose removal leaves the parts without a cycle: found by a greedy ordering, so a set
/// and not the lightest there is.
/// </summary>
/// <param name="Weight">What the set weighs.</param>
/// <param name="Between">What all the links weigh that run between parts of one cycle, both ways.</param>
internal sealed record CycleBreak(IReadOnlyList<CycleLink> Links, long Weight, long Between);

/// <summary>
/// The links to take out of a directed graph to leave it acyclic, lightest by total weight as far as a
/// greedy ordering finds: the parts are put in an order that keeps most of the weight pointing one way,
/// the links that point back are the set, and each is given back that does not close a cycle again.
/// </summary>
internal static class CycleLinks
{
    /// <summary>The most places shown for a link.</summary>
    public const int MaxPlaces = 10;

    /// <summary>The largest group of parts that is given back links in; a larger one keeps the set the ordering found.</summary>
    private const int RefineUpTo = 2000;

    /// <summary>A place in the code: the file of the member that makes the link, and the line.</summary>
    public static string Place(CodeGraph graph, int member, int line) => $"{graph[member].Project}/{graph[member].DeclaredIn ?? graph[member].File}:{line}";

    /// <summary>Where each link between two parts of a placement is made: by the part of the member each end is in, −1 for a member not in any.</summary>
    public static Dictionary<(int From, int To), List<(long Weight, string Place)>> Places(CodeGraph graph, Reach reach, Func<int, int> partOf)
    {
        var places = new Dictionary<(int, int), List<(long, string)>>();
        foreach (var ((from, to), count) in reach.Links)
        {
            var pair = (partOf(from), partOf(to));
            if (pair.Item1 < 0 || pair.Item2 < 0 || pair.Item1 == pair.Item2 || !graph.Sites.TryGetValue((from, to), out var lines))
            {
                continue;
            }

            var list = places.GetOrNew(pair);

            list.AddRange(lines.Select(line => ((long)count, Place(graph, from, line))));
        }

        return places;
    }

    /// <param name="edges">The weight of the links from one part to another, the parts numbered however the caller likes.</param>
    /// <param name="places">Where in the code each link is made, with the weight of the link there.</param>
    /// <returns>Null when the parts form no cycle.</returns>
    public static CycleBreak? Of(IReadOnlyDictionary<(int From, int To), long> edges, IReadOnlyDictionary<(int From, int To), List<(long Weight, string Place)>> places)
    {
        var parts = edges.Keys.SelectMany(e => new[] { e.From, e.To }).Distinct().Order().ToArray();
        var index = parts.ToPositions();
        var component = Components.Of(parts.Length, edges.Keys.Select(e => (index[e.From], index[e.To])));
        var groups = component.Select((c, i) => (Component: c, Part: i)).GroupBy(x => x.Component).Where(g => g.Count() > 1).OrderBy(g => g.Min(x => x.Part)).ToList();
        if (groups.Count == 0)
        {
            return null;
        }

        var links = new List<CycleLink>();
        long between = 0;
        foreach (var group in groups)
        {
            var members = group.Select(x => parts[x.Part]).Order().ToArray();
            var inside = edges.Where(e => e.Key.From != e.Key.To && component[index[e.Key.From]] == group.Key && component[index[e.Key.To]] == group.Key)
                .OrderBy(e => e.Key.From).ThenBy(e => e.Key.To).ToList();
            between += inside.Sum(e => e.Value);
            foreach (var (from, to) in Feedback(members, inside.ToDictionary(e => e.Key, e => e.Value)))
            {
                links.Add(new CycleLink(
                    from,
                    to,
                    edges[(from, to)],
                    [.. (places.GetValueOrDefault((from, to)) ?? [])
                        .OrderByDescending(p => p.Weight).ThenBy(p => p.Place, StringComparer.Ordinal).Select(p => p.Place).Distinct(StringComparer.Ordinal).Take(MaxPlaces)]));
            }
        }

        var ordered = links.OrderByDescending(l => l.Weight).ThenBy(l => l.From).ThenBy(l => l.To).ToList();
        return new CycleBreak(ordered, ordered.Sum(l => l.Weight), between);
    }

    /// <summary>The links of one strongly connected group to take out.</summary>
    private static List<(int From, int To)> Feedback(int[] parts, Dictionary<(int From, int To), long> edges)
    {
        // Eades, Lin and Smyth, by weight: sinks go last, sources first, otherwise the part that sends out the most more than it takes in goes next.
        var outgoing = parts.ToDictionary(p => p, _ => new List<(int To, long Weight)>());
        var incoming = parts.ToDictionary(p => p, _ => new List<(int From, long Weight)>());
        foreach (var ((from, to), weight) in edges)
        {
            outgoing[from].Add((to, weight));
            incoming[to].Add((from, weight));
        }

        var (outWeight, inWeight) = (parts.ToDictionary(p => p, p => outgoing[p].Sum(o => o.Weight)), parts.ToDictionary(p => p, p => incoming[p].Sum(i => i.Weight)));
        var remaining = parts.ToHashSet();
        var (first, last) = (new List<int>(), new List<int>());

        void Remove(int part)
        {
            remaining.Remove(part);
            foreach (var (to, weight) in outgoing[part])
            {
                inWeight[to] -= weight;
            }

            foreach (var (from, weight) in incoming[part])
            {
                outWeight[from] -= weight;
            }
        }

        while (remaining.Count > 0)
        {
            var changed = true;
            while (changed)
            {
                changed = false;
                foreach (var part in remaining.Order().ToList())
                {
                    if (remaining.Contains(part) && outgoing[part].All(o => !remaining.Contains(o.To)))
                    {
                        last.Add(part);
                        Remove(part);
                        changed = true;
                    }
                }

                foreach (var part in remaining.Order().ToList())
                {
                    if (remaining.Contains(part) && incoming[part].All(i => !remaining.Contains(i.From)))
                    {
                        first.Add(part);
                        Remove(part);
                        changed = true;
                    }
                }
            }

            if (remaining.Count > 0)
            {
                var next = remaining.OrderByDescending(p => outWeight[p] - inWeight[p]).ThenBy(p => p).First();
                first.Add(next);
                Remove(next);
            }
        }

        last.Reverse();
        var position = first.Concat(last).ToPositions();
        var back = edges.Keys.Where(e => position[e.From] > position[e.To]).ToList();
        return parts.Length > RefineUpTo ? back : GiveBack(edges, back);
    }

    /// <summary>Each link of the set, heaviest first, is given back when the rest still has no path from where it goes to where it comes from.</summary>
    private static List<(int From, int To)> GiveBack(Dictionary<(int From, int To), long> edges, List<(int From, int To)> back)
    {
        var kept = new Dictionary<int, List<int>>();
        foreach (var (from, to) in edges.Keys.Except(back))
        {
            var list = kept.GetOrNew(from);

            list.Add(to);
        }

        bool Reaches(int start, int goal)
        {
            var seen = new HashSet<int> { start };
            var stack = new Stack<int>([start]);
            while (stack.TryPop(out var part))
            {
                if (part == goal)
                {
                    return true;
                }

                foreach (var next in kept.GetValueOrDefault(part) ?? [])
                {
                    if (seen.Add(next))
                    {
                        stack.Push(next);
                    }
                }
            }

            return false;
        }

        var still = new List<(int From, int To)>();
        foreach (var (from, to) in back.OrderByDescending(e => edges[e]).ThenBy(e => e.From).ThenBy(e => e.To))
        {
            if (Reaches(to, from))
            {
                still.Add((from, to));
            }
            else
            {
                (kept.TryGetValue(from, out var list) ? list : kept[from] = []).Add(to);
            }
        }

        return still;
    }
}
