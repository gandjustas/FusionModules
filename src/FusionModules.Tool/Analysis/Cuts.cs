namespace FusionModules.Tool;

/// <summary>How a set of modules scores. The columns of a cut of the forest.</summary>
internal sealed record CutProfile
{
    public int Modules { get; init; }

    public long Internal { get; init; }

    public long Between { get; init; }

    /// <summary>The share of all links that run between modules.</summary>
    public double Coupling { get; init; }

    /// <summary>The modules' TCC and LCC, weighted by their internal links.</summary>
    public double? Tcc { get; init; }

    public double? Lcc { get; init; }

    /// <summary>Σ i·TCC / m: the share of all links that are inside a module whose methods are directly connected.</summary>
    public double CohesiveLinks { get; init; }

    /// <summary>Σ (LCOM4 − 1): the groups of methods beyond one per module.</summary>
    public int Fragmentation { get; init; }

    /// <summary>The share of methods in modules whose LCOM4 is 1.</summary>
    public double CohesiveShare { get; init; }

    public int Dependencies { get; init; }

    public int Cycles { get; init; }

    public int ModulesInCycles { get; init; }

    public double Instability { get; init; }

    public double Distance { get; init; }

    public double MQ { get; init; }

    public double Modularity { get; init; }

    /// <summary>The weight of the links between modules whose target is an interface, an abstract class or a member of one.</summary>
    public long? AbstractBetween { get; init; }

    /// <summary>Their share of the links between modules; absent when none run between modules.</summary>
    public double? AbstractShare { get; init; }

    /// <summary>How many modules the code each entry runs is in, and what crosses between them; null when nothing is entered.</summary>
    public EntryFootprint? Footprint { get; init; }
}

/// <summary>A cut on the Pareto front: its coupling, its cohesive links, its modules.</summary>
internal sealed record FrontPoint(double Coupling, double CohesiveLinks, IReadOnlyList<int> Modules);

/// <summary>
/// Scores cuts of the forest, and finds the Pareto front of all of them by coupling and cohesive links.
/// </summary>
/// <remarks>
/// Both axes add up over modules — a module's coupling is its <c>e/2m</c>, its cohesive links
/// <c>i·TCC/m</c> — so the best cuts of a node are the node whole and the sums of its children's
/// best cuts, and one pass from the leaves up builds every node's front. TCC and not LCC: through a
/// shared kernel everything is connected indirectly, LCC grows with size as coupling falls, and the
/// whole project would beat every cut. A node whose children form a cycle is only ever whole, so no
/// cut on the front has a cycle between its modules. Fronts are thinned to one point per 1/500 of
/// coupling.
/// </remarks>
internal static class Cuts
{
    private const double Bin = 1.0 / 500;

    /// <summary>The links between the cut's modules, each direction apart; <paramref name="moduleOf"/> is the module of each leaf, when it is at hand.</summary>
    public static Dictionary<(int From, int To), long> ModuleLinks(Forest forest, IReadOnlyList<int> modules, Dictionary<int, int>? moduleOf = null)
    {
        moduleOf ??= forest.ModuleOfLeaf(modules);
        var links = new Dictionary<(int, int), long>();
        foreach (var ((from, to), count) in forest.Between)
        {
            var (a, b) = (moduleOf[from], moduleOf[to]);
            if (a != b)
            {
                links.AddTo((a, b), count);
            }
        }

        return links;
    }

    /// <param name="links">The cut's <see cref="ModuleLinks"/>.</param>
    public static CutProfile Profile(Forest forest, CohesionMetrics[] cohesion, IReadOnlyList<int> modules, Dictionary<(int From, int To), long> links)
    {
        var position = modules.ToPositions();
        return Profile(
            forest.Total,
            [.. modules.Select(m => forest.Nodes[m]).Select(n => new Measured(cohesion[n.Index], n.Internal, n.External, n.Instability, n.Distance))],
            [.. links.Keys.Select(l => (position[l.From], position[l.To]))],
            [.. forest.Authored(links).Keys.Select(l => (position[l.From], position[l.To]))]);
    }

    /// <summary>What a profile is made of, for one module.</summary>
    internal sealed record Measured(CohesionMetrics Cohesion, long Internal, long External, double Instability, double Distance);

    /// <param name="authored">The dependencies a cycle is looked for in: <paramref name="dependencies"/>, or fewer (<see cref="Forest.Authored"/>).</param>
    public static CutProfile Profile(long total, IReadOnlyList<Measured> modules, IReadOnlyCollection<(int From, int To)> dependencies, IReadOnlyCollection<(int From, int To)>? authored = null)
    {
        var inside = modules.Sum(m => m.Internal);
        var (cycles, inCycles) = Components.Cycles(modules.Count, authored ?? dependencies);
        // A module with no method has no cohesion to average: it does not weigh in the mean (a module with methods and none visible does, as 0).
        var weighed = modules.Where(m => m.Cohesion.Methods > 0).Sum(m => m.Internal);
        double? Weighted(Func<CohesionMetrics, double?> value) => weighed == 0 ? null : modules.Where(m => m.Cohesion.Methods > 0).Sum(m => m.Internal * (value(m.Cohesion) ?? 0)) / weighed;
        var methods = modules.Sum(m => m.Cohesion.Methods);
        double Modularity(Measured m)
        {
            var degree = ((2.0 * m.Internal) + m.External) / (2.0 * total);
            return ((double)m.Internal / total) - (degree * degree);
        }

        return new CutProfile
        {
            Modules = modules.Count,
            Internal = inside,
            Between = total - inside,
            Coupling = total == 0 ? 0 : (double)(total - inside) / total,
            Tcc = Weighted(c => c.Tcc),
            Lcc = Weighted(c => c.Lcc),
            CohesiveLinks = total == 0 ? 0 : modules.Sum(m => m.Internal * (m.Cohesion.Tcc ?? 0)) / total,
            Fragmentation = modules.Sum(m => Math.Max(m.Cohesion.Lcom4 - 1, 0)),
            CohesiveShare = methods == 0 ? 0 : (double)modules.Where(m => m.Cohesion.Lcom4 == 1).Sum(m => m.Cohesion.Methods) / methods,
            Dependencies = dependencies.Count,
            Cycles = cycles,
            ModulesInCycles = inCycles,
            Instability = modules.Count == 0 ? 0 : modules.Average(m => m.Instability),
            Distance = modules.Count == 0 ? 0 : modules.Average(m => m.Distance),
            MQ = modules.Sum(m => m.Internal == 0 ? 0 : 2.0 * m.Internal / ((2.0 * m.Internal) + m.External)),
            Modularity = total == 0 ? 0 : modules.Sum(Modularity),
        };
    }

    /// <summary>
    /// A point of a node's front: the node whole, or the sum of one point of each child so far. A sum is the sum before it and the pick
    /// in the child added last, so that a combination costs one object and no copy of its picks (<see cref="PicksOf"/>).
    /// </summary>
    private sealed record Point(double Coupling, double Cohesion, bool Whole, Point? Previous = null, int Pick = -1);

    /// <summary>The pick in each of a node's <paramref name="children"/>, of a sum that was made child by child.</summary>
    private static int[] PicksOf(Point point, int children)
    {
        var picks = new int[children];
        for (var i = children - 1; i >= 0; i--)
        {
            picks[i] = point.Pick;
            point = point.Previous!;
        }

        return picks;
    }

    /// <summary>The front, least coupled first, and the knee on it: the most cohesive links, of equal ones the least coupled.</summary>
    public static (List<FrontPoint> Front, int Knee) Pareto(Forest forest, CohesionMetrics[] cohesion)
    {
        if (forest.Projects.Count == 0)
        {
            return ([], -1);
        }

        var total = (double)Math.Max(forest.Total, 1);
        var fronts = new List<Point>[forest.Nodes.Count];
        for (var n = forest.Nodes.Count - 1; n >= 0; n--)
        {
            var node = forest.Nodes[n];
            var whole = new Point(node.External / (2 * total), node.Internal * (cohesion[n].Tcc ?? 0) / total, true);
            fronts[n] = node.Children.Count == 0 || !forest.Splittable[n] ? [whole] : Thin([.. Sum(node.Children.Select(c => fronts[c])), whole]);
        }

        var front = Sum(forest.Projects.Select(p => fronts[p])).Select(point =>
        {
            var modules = new List<int>();
            var picks = PicksOf(point, forest.Projects.Count);
            for (var i = 0; i < forest.Projects.Count; i++)
            {
                Collect(forest, fronts, forest.Projects[i], picks[i], modules);
            }

            return new FrontPoint(point.Coupling, point.Cohesion, modules);
        }).ToList();

        // Not scaled to the front's range: on a front whose cohesion hardly varies, scaling would
        // make a small gain look as large as a large cost.
        var knee = Enumerable.Range(0, front.Count).MaxBy(i => (Math.Round(front[i].CohesiveLinks, 9), -i));
        return (front, knee);
    }

    /// <summary>One point of each child's front, summed; thinned after each child.</summary>
    private static List<Point> Sum(IEnumerable<List<Point>> children)
    {
        var partial = new List<Point> { new(0, 0, false) };
        foreach (var child in children)
        {
            var next = new List<Point>(partial.Count * child.Count);
            foreach (var point in partial)
            {
                for (var i = 0; i < child.Count; i++)
                {
                    next.Add(new Point(point.Coupling + child[i].Coupling, point.Cohesion + child[i].Cohesion, false, point, i));
                }
            }

            partial = Thin(next);
        }

        return partial;
    }

    /// <summary>The points no other beats on both axes, one per bin of coupling; a tie keeps the coarser cut.</summary>
    private static List<Point> Thin(List<Point> points)
    {
        var best = new SortedDictionary<long, Point>();
        foreach (var point in points)
        {
            var bin = (long)Math.Floor(point.Coupling / Bin);
            if (!best.TryGetValue(bin, out var kept) || point.Cohesion > kept.Cohesion + 1e-12 ||
                (Math.Abs(point.Cohesion - kept.Cohesion) <= 1e-12 && (point.Coupling < kept.Coupling - 1e-12 || (point.Whole && !kept.Whole))))
            {
                best[bin] = point;
            }
        }

        var front = new List<Point>();
        foreach (var point in best.Values)
        {
            if (front.Count == 0 || point.Cohesion > front[^1].Cohesion + 1e-12)
            {
                front.Add(point);
            }
        }

        return front;
    }

    private static void Collect(Forest forest, List<Point>[] fronts, int node, int pick, List<int> modules)
    {
        var point = fronts[node][pick];
        if (point.Whole || forest.Nodes[node].Children.Count == 0)
        {
            modules.Add(node);
            return;
        }

        var children = forest.Nodes[node].Children;
        var picks = PicksOf(point, children.Count);
        for (var i = 0; i < children.Count; i++)
        {
            Collect(forest, fronts, children[i], picks[i], modules);
        }
    }
}
