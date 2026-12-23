namespace FusionModules.Tool;

/// <summary>Strongly connected components of a small directed graph (Tarjan, without recursion).</summary>
internal static class Components
{
    /// <summary>The component of each node; components are numbered so that one comes after everything it points at.</summary>
    public static int[] Of(int count, IEnumerable<(int From, int To)> edges)
    {
        var next = new List<int>?[count];
        foreach (var (from, to) in edges)
        {
            if (from != to)
            {
                (next[from] ??= []).Add(to);
            }
        }

        var order = Collections.Filled(count, -1);
        var low = new int[count];
        var component = Collections.Filled(count, -1);
        var stack = new Stack<int>();
        var work = new Stack<(int Node, int Edge)>();
        var (counter, components) = (0, 0);
        for (var start = 0; start < count; start++)
        {
            if (order[start] >= 0)
            {
                continue;
            }

            work.Push((start, 0));
            while (work.TryPop(out var frame))
            {
                var (node, edge) = frame;
                if (edge == 0)
                {
                    order[node] = low[node] = counter++;
                    stack.Push(node);
                }

                var successors = next[node];
                if (successors is not null && edge < successors.Count)
                {
                    work.Push((node, edge + 1));
                    var successor = successors[edge];
                    if (order[successor] < 0)
                    {
                        work.Push((successor, 0));
                    }
                    else if (component[successor] < 0)
                    {
                        low[node] = Math.Min(low[node], order[successor]);
                    }

                    continue;
                }

                foreach (var successor in successors ?? [])
                {
                    if (component[successor] < 0)
                    {
                        low[node] = Math.Min(low[node], low[successor]);
                    }
                }

                if (low[node] == order[node])
                {
                    int popped;
                    do
                    {
                        popped = stack.Pop();
                        component[popped] = components;
                    }
                    while (popped != node);
                    components++;
                }
            }
        }

        return component;
    }

    /// <summary>How many components hold more than one node, and how many nodes are in them.</summary>
    public static (int Cycles, int Nodes) Cycles(int count, IEnumerable<(int From, int To)> edges)
    {
        var sizes = Of(count, edges).CountBy(c => c).Select(g => g.Value).Where(size => size > 1).ToList();
        return (sizes.Count, sizes.Sum());
    }
}

/// <summary>A node of the forest: a project, a folder, a file or a type, with the links inside it and across its edge.</summary>
internal sealed class ForestNode
{
    public required int Index { get; init; }

    /// <summary>project | folder | file | type</summary>
    public required string Kind { get; init; }

    public required string Name { get; init; }

    /// <summary>The project, the folders and the file with <c>/</c>, then <c>#</c> and the type.</summary>
    public required string Path { get; init; }

    public required int Parent { get; init; }

    /// <summary>0 for a project, 1 for what is directly in it, ….</summary>
    public required int Depth { get; init; }

    public List<int> Children { get; } = [];

    /// <summary>For a type: written by a generator or the build, with no author's file behind it.</summary>
    public bool Generated { get; set; }

    /// <summary>For a type: the types without methods that are part of it.</summary>
    public List<string> Absorbed { get; } = [];

    /// <summary>The types under it that the entries reach.</summary>
    public int Types { get; set; }

    public int ContractTypes { get; set; }

    /// <summary>Links with both ends under it.</summary>
    public long Internal { get; set; }

    public long LinksOut { get; set; }

    public long LinksIn { get; set; }

    /// <summary>Of the links out, the weight of those whose target is an interface, an abstract class or a member of one.</summary>
    public long LinksOutAbstract { get; set; }

    public long External => LinksOut + LinksIn;

    /// <summary>The share of its links that cross its edge.</summary>
    public double Coupling => Internal + External == 0 ? 0 : (double)External / (Internal + External);

    /// <summary>Mancoridis' cluster factor, 2i / (2i + e).</summary>
    public double ClusterFactor => Internal == 0 ? 0 : 2.0 * Internal / ((2.0 * Internal) + External);

    /// <summary>Martin's afferent coupling: the types outside that depend on a type inside.</summary>
    public int Ca { get; set; }

    /// <summary>Martin's efferent coupling: the types inside that depend on a type outside.</summary>
    public int Ce { get; set; }

    public double Instability => Ca + Ce == 0 ? 0 : (double)Ce / (Ca + Ce);

    public double Abstractness => Types == 0 ? 0 : (double)ContractTypes / Types;

    /// <summary>The distance from the main sequence, |A + I − 1|.</summary>
    public double Distance => Math.Abs(Abstractness + Instability - 1);
}

/// <summary>
/// The containment forest — project, folders, file, type — over the types the entries reach, with
/// the walk's links summed at every node. Every node is a candidate module.
/// </summary>
internal sealed class Forest
{
    public List<ForestNode> Nodes { get; } = [];

    public List<int> Projects { get; } = [];

    /// <summary>Every counted link, once.</summary>
    public long Total { get; private set; }

    /// <summary>The forest's leaf of each top-level type of the graph (an absorbed type's is the type that absorbed it).</summary>
    public Dictionary<int, int> LeafOf { get; } = [];

    /// <summary>Links between leaves, both ends different.</summary>
    public Dictionary<(int From, int To), long> Between { get; } = [];

    /// <summary>Whether a node may be cut into its children: not when they use each other in a cycle.</summary>
    public bool[] Splittable { get; private set; } = [];

    /// <summary>For a node that may not be cut: the children in the cycle.</summary>
    public Dictionary<int, List<int>> CyclicChildren { get; } = [];

    /// <summary>For a node that may not be cut: links among its children whose removal leaves them without a cycle.</summary>
    public Dictionary<int, CycleBreak> CycleBreaks { get; } = [];

    /// <summary>For each node, whether a generator wrote every type under it.</summary>
    private bool[] generatedOnly = [];

    /// <summary>For two leaves that use each other: the node that holds both, and the children of it that hold each.</summary>
    private readonly Dictionary<(int, int), (int Node, int From, int To)> childPair = [];

    public static Forest Build(CodeGraph graph, Reach reach)
    {
        var forest = new Forest();
        var byPath = new Dictionary<string, int>(StringComparer.Ordinal);
        int Node(string kind, string name, string path, int parent, int depth)
        {
            if (byPath.TryGetValue(path, out var existing))
            {
                return existing;
            }

            var node = new ForestNode { Index = forest.Nodes.Count, Kind = kind, Name = name, Path = path, Parent = parent, Depth = depth };
            forest.Nodes.Add(node);
            byPath[path] = node.Index;
            (parent >= 0 ? forest.Nodes[parent].Children : forest.Projects).Add(node.Index);
            return node.Index;
        }

        var absorbedBy = Absorption(graph, reach);
        var leaves = Enumerable.Range(0, graph.Count).Where(n => reach.Reached[n]).Select(n => graph[n].Top).Distinct().Where(t => !absorbedBy.ContainsKey(t))
            .OrderBy(t => graph[t].Project, StringComparer.Ordinal).ThenBy(t => graph[t].File, StringComparer.Ordinal).ThenBy(t => graph[t].Name, StringComparer.Ordinal);
        foreach (var top in leaves)
        {
            var type = graph[top];
            var parent = Node("project", type.Project, type.Project, -1, 0);
            var segments = type.File.Split('/');
            var path = type.Project;
            for (var s = 0; s < segments.Length; s++)
            {
                path += "/" + segments[s];
                parent = Node(s == segments.Length - 1 ? "file" : "folder", segments[s], path, parent, s + 1);
            }

            forest.LeafOf[top] = Node("type", type.Name, path + "#" + type.Name, parent, segments.Length + 1);
            forest.Nodes[forest.LeafOf[top]].Generated = type.Generated;
        }

        foreach (var (absorbed, by) in absorbedBy.OrderBy(a => graph[a.Key].Name, StringComparer.Ordinal))
        {
            forest.LeafOf[absorbed] = forest.LeafOf[by];
            forest.Nodes[forest.LeafOf[by]].Absorbed.Add(graph[absorbed].Name);
        }

        foreach (var ((from, to), count) in reach.Links)
        {
            var (a, b) = (forest.LeafOf[graph[from].Top], forest.LeafOf[graph[to].Top]);
            forest.Total += count;
            if (a != b)
            {
                forest.Between.AddTo((a, b), count);
            }

            forest.Count(a, b, count);
            if (a != b && graph[graph[to].Type].IsContract)
            {
                forest.CountAbstract(a, b, count);
            }
        }

        foreach (var (type, leaf) in forest.LeafOf)
        {
            for (var n = leaf; n >= 0; n = forest.Nodes[n].Parent)
            {
                forest.Nodes[n].Types++;
                if (graph[type].IsContract)
                {
                    forest.Nodes[n].ContractTypes++;
                }
            }
        }

        forest.Martin();
        forest.FindCycles();
        forest.FindCycleLinks(graph, reach);
        return forest;
    }

    /// <summary>
    /// The types without methods that are part of another: a DTO, an enum, an options class that one
    /// type with methods in its project has more than half of its links with. Alone it would add
    /// nothing to a module's cohesion, and a cut would leave it a module of one type. Not a contract
    /// (an interface, an abstract class, an event's message): that keeps its users and its
    /// implementations apart. And not a type many use about equally.
    /// The methods are the author's, as in the cohesion: a class by hand that a generator gave its only methods (a
    /// <c>JsonSerializerContext</c>) is a type without methods.
    /// </summary>
    private static Dictionary<int, int> Absorption(CodeGraph graph, Reach reach)
    {
        var withMethods = new HashSet<int>();
        for (var n = 0; n < graph.Count; n++)
        {
            if (reach.Reached[n] && graph[n] is { Role: CohesionRole.Method, IsEmpty: false, GeneratedMember: false })
            {
                withMethods.Add(graph[n].Top);
            }
        }

        var links = new Dictionary<int, Dictionary<int, long>>();
        void Add(int a, int b, long count)
        {
            var by = links.GetOrNew(a);

            by.AddTo(b, count);
        }

        foreach (var ((from, to), count) in reach.Links)
        {
            var (a, b) = (graph[from].Top, graph[to].Top);
            if (a != b)
            {
                Add(a, b, count);
                Add(b, a, count);
            }
        }

        var absorbed = new Dictionary<int, int>();
        foreach (var (type, by) in links)
        {
            if (withMethods.Contains(type) || graph[type].IsContract || graph.Messages.Contains(type))
            {
                continue;
            }

            var total = by.Values.Sum();
            var best = by.Where(b => withMethods.Contains(b.Key) && graph[b.Key].Project == graph[type].Project)
                .OrderByDescending(b => b.Value).ThenBy(b => graph[b.Key].File == graph[type].File ? 0 : 1).ThenBy(b => graph[b.Key].Name, StringComparer.Ordinal)
                .FirstOrDefault();
            if (best.Value > 0 && 2 * best.Value > total)
            {
                absorbed[type] = best.Key;
            }
        }

        return absorbed;
    }

    /// <summary>
    /// The lowest node that holds both <paramref name="a"/> and <paramref name="b"/> (-1 when they are in different projects: projects
    /// are roots, so two projects never meet), and the children of it that hold each of them (-1 when the node is that one itself).
    /// The nodes passed on the way up are those a link leaves from <paramref name="a"/> and enters at <paramref name="b"/>.
    /// </summary>
    private (int Meet, int BelowA, int BelowB) Meet(int a, int b)
    {
        var (belowA, belowB) = (-1, -1);
        while (a != b && (a >= 0 || b >= 0))
        {
            // The deeper side climbs.
            if (a >= 0 && (b < 0 || Nodes[a].Depth >= Nodes[b].Depth))
            {
                (belowA, a) = (a, Nodes[a].Parent);
            }
            else
            {
                (belowB, b) = (b, Nodes[b].Parent);
            }
        }

        return (a, belowA, belowB);
    }

    /// <summary>A link counted at every node: inside those that hold both ends, across the edge of those that hold one.</summary>
    private void Count(int a, int b, long count)
    {
        var (meet, _, _) = Meet(a, b);
        for (var n = a; n != meet; n = Nodes[n].Parent)
        {
            Nodes[n].LinksOut += count;
        }

        for (var n = b; n != meet; n = Nodes[n].Parent)
        {
            Nodes[n].LinksIn += count;
        }

        for (var n = meet; n >= 0; n = Nodes[n].Parent)
        {
            Nodes[n].Internal += count;
        }
    }

    /// <summary>A link to a contract, counted at every node it leaves.</summary>
    private void CountAbstract(int a, int b, long count)
    {
        var (meet, _, _) = Meet(a, b);
        for (var n = a; n != meet; n = Nodes[n].Parent)
        {
            Nodes[n].LinksOutAbstract += count;
        }
    }

    /// <summary>Each type that depends on another counts once for every node it leaves and every node it enters.</summary>
    private void Martin()
    {
        var afferent = new HashSet<int>?[Nodes.Count];
        var efferent = new HashSet<int>?[Nodes.Count];
        foreach (var (a, b) in Between.Keys)
        {
            var (meet, _, _) = Meet(a, b);
            for (var x = a; x != meet; x = Nodes[x].Parent)
            {
                (efferent[x] ??= []).Add(a);
            }

            for (var y = b; y != meet; y = Nodes[y].Parent)
            {
                (afferent[y] ??= []).Add(a);
            }
        }

        for (var n = 0; n < Nodes.Count; n++)
        {
            Nodes[n].Ca = afferent[n]?.Count ?? 0;
            Nodes[n].Ce = efferent[n]?.Count ?? 0;
        }
    }

    /// <summary>
    /// Links between parts an author can cut apart: not those of a part every type of which a generator wrote. A folder such as
    /// obj (Refit's client of an interface in Services) becomes no project, and its links are no one's to take out:
    /// "cut Services → obj" was the second case's advice (0.15).
    /// </summary>
    public Dictionary<(int From, int To), long> Authored(Dictionary<(int From, int To), long> links) =>
        links.Where(l => !generatedOnly[l.Key.From] && !generatedOnly[l.Key.To]).ToDictionary(l => l.Key, l => l.Value);

    /// <summary>The nodes every type of which a generator wrote.</summary>
    private bool[] GeneratedOnly()
    {
        var only = Collections.Filled(Nodes.Count, true);
        foreach (var leaf in LeafOf.Values.Distinct().Where(leaf => !Nodes[leaf].Generated))
        {
            for (var n = leaf; n >= 0 && only[n]; n = Nodes[n].Parent)
            {
                only[n] = false;
            }
        }

        return only;
    }

    /// <summary>
    /// Parts that depend on each other both ways are one module: cut apart they could not become
    /// projects, since project references cannot form a cycle. A link between two leaves is a link
    /// between the two children of their lowest common node that hold them; where those children
    /// form a cycle, the node stays whole.
    /// </summary>
    private void FindCycles()
    {
        generatedOnly = GeneratedOnly();
        var edges = new Dictionary<int, HashSet<(int From, int To)>>();
        foreach (var (a, b) in Between.Keys)
        {
            var (x, belowX, belowY) = Meet(a, b);
            // What a generator alone wrote is in no cycle an author could cut: see Authored.
            if (x >= 0 && belowX >= 0 && belowY >= 0 && !generatedOnly[belowX] && !generatedOnly[belowY])
            {
                childPair[(a, b)] = (x, belowX, belowY);
                var set = edges.GetOrNew(x);

                set.Add((belowX, belowY));
            }
        }

        Splittable = Collections.Filled(Nodes.Count, true);
        foreach (var (node, set) in edges)
        {
            var children = Nodes[node].Children;
            var local = children.ToPositions();
            var component = Components.Of(children.Count, set.Select(e => (local[e.From], local[e.To])));
            var sizes = component.GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
            var cyclic = children.Where(c => sizes[component[local[c]]] > 1).ToList();
            if (cyclic.Count > 0)
            {
                Splittable[node] = false;
                CyclicChildren[node] = cyclic;
            }
        }
    }

    /// <summary>
    /// For each node kept whole: the links among its children that hold a cycle — a set whose removal
    /// leaves the children acyclic, with where in the code each is made.
    /// </summary>
    private void FindCycleLinks(CodeGraph graph, Reach reach)
    {
        var weights = new Dictionary<int, Dictionary<(int From, int To), long>>();
        foreach (var (pair, weight) in Between)
        {
            if (childPair.TryGetValue(pair, out var c) && CyclicChildren.ContainsKey(c.Node))
            {
                weights.GetOrNew(c.Node).AddTo((c.From, c.To), weight);
            }
        }

        var places = new Dictionary<int, Dictionary<(int From, int To), List<(long Weight, string Place)>>>();
        foreach (var ((from, to), count) in reach.Links)
        {
            var pair = (LeafOf[graph[from].Top], LeafOf[graph[to].Top]);
            if (pair.Item1 == pair.Item2 || !childPair.TryGetValue(pair, out var c) || !CyclicChildren.ContainsKey(c.Node) || !graph.Sites.TryGetValue((from, to), out var lines))
            {
                continue;
            }

            places.GetOrNew(c.Node).GetOrNew((c.From, c.To)).AddRange(lines.Select(line => ((long)count, CycleLinks.Place(graph, from, line))));
        }

        foreach (var node in CyclicChildren.Keys.Order())
        {
            if (weights.TryGetValue(node, out var edges) && CycleLinks.Of(edges, places.GetValueOrDefault(node) ?? []) is { } found)
            {
                CycleBreaks[node] = found;
            }
        }
    }

    /// <summary>A node's share of the modularity of a cut it is a module of: i/m − ((2i + e) / 2m)².</summary>
    public double Modularity(ForestNode node)
    {
        if (Total == 0)
        {
            return 0;
        }

        var degree = ((2.0 * node.Internal) + node.External) / (2.0 * Total);
        return ((double)node.Internal / Total) - (degree * degree);
    }

    /// <summary>The uniform cuts: projects; the folders at each depth (a shorter branch is cut at its file); files; types.</summary>
    public List<(string Level, List<int> Modules)> Levels()
    {
        var levels = new List<(string, List<int>)> { ("projects", [.. Projects]) };
        var deepest = Nodes.Where(n => n.Kind == "file").Select(n => n.Depth).DefaultIfEmpty(1).Max();
        for (var depth = 1; depth < deepest; depth++)
        {
            var at = depth;
            levels.Add(($"folders, depth {depth}", Cut(n => n.Kind == "file" || (n.Kind == "folder" && n.Depth == at))));
        }

        levels.Add(("files", Cut(n => n.Kind == "file")));
        levels.Add(("types", Cut(n => n.Kind == "type")));
        return levels;
    }

    /// <summary>The first nodes down each branch that <paramref name="stop"/> accepts.</summary>
    public List<int> Cut(Func<ForestNode, bool> stop)
    {
        var modules = new List<int>();
        var stack = new Stack<int>(Enumerable.Reverse(Projects));
        while (stack.TryPop(out var n))
        {
            if (stop(Nodes[n]) || Nodes[n].Children.Count == 0)
            {
                modules.Add(n);
                continue;
            }

            foreach (var child in Enumerable.Reverse(Nodes[n].Children))
            {
                stack.Push(child);
            }
        }

        return modules;
    }

    /// <summary>
    /// The best cut by a measure that sums over modules: a node is a module, or its children are cut
    /// on their own, whichever scores more — and only where the children form no cycle. A tie keeps
    /// the node whole.
    /// </summary>
    public List<int> BestCut(Func<ForestNode, double> score)
    {
        var best = new double[Nodes.Count];
        var whole = new bool[Nodes.Count];
        // Children come after their parents in Nodes: a reverse pass sees them first.
        for (var n = Nodes.Count - 1; n >= 0; n--)
        {
            var node = Nodes[n];
            var own = score(node);
            var split = node.Children.Count == 0 || !Splittable[n] ? double.NegativeInfinity : node.Children.Sum(c => best[c]);
            whole[n] = own >= split - 1e-12;
            best[n] = whole[n] ? own : split;
        }

        return Cut(node => whole[node.Index]);
    }

    /// <summary>The module of each leaf under a cut.</summary>
    public Dictionary<int, int> ModuleOfLeaf(IEnumerable<int> modules)
    {
        var map = new Dictionary<int, int>();
        foreach (var module in modules)
        {
            var stack = new Stack<int>([module]);
            while (stack.TryPop(out var n))
            {
                if (Nodes[n].Kind == "type")
                {
                    map[n] = module;
                }

                foreach (var child in Nodes[n].Children)
                {
                    stack.Push(child);
                }
            }
        }

        return map;
    }
}
