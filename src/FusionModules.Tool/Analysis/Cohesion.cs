using System.Numerics;

namespace FusionModules.Tool;

/// <summary>A module's cohesion: LCOM4 (1 is cohesive, 0 is no methods), TCC and LCC (higher is better; null without a visible method).</summary>
internal sealed record CohesionMetrics(int Methods, int VisibleMethods, int Lcom4, double? Tcc, double? Lcc);

/// <summary>
/// LCOM4 (Hitz and Montazeri), TCC and LCC (Bieman and Kang), as Aivosto defines them for a class,
/// for any set of members the entries reach: a type, a file, a folder, a project, a module of the cut.
/// </summary>
/// <remarks>
/// The methods are the members of role <see cref="CohesionRole.Method"/> with code; constructors and
/// empty methods are not. What two methods can share is state — fields, auto-properties, field-like
/// events, captured parameters — and, in a module larger than a type, its constructors and types as
/// well: two methods that build or name the same entity belong together. LCOM4 counts the groups of
/// methods held together by shared state or a call inside the module. TCC and LCC take the visible
/// methods — a type's by declaration; a larger module's, those used from outside it (directly, or
/// through a contract of the module that is) and its entries — and connect two when the call trees
/// that start at them, inside the module, reach common state.
/// A call that leaves the module is not followed; a call to an abstract member inside it goes on to
/// the implementations the walk resolved it to.
/// <para>
/// A member a generator gave to a class written by hand (<see cref="CodeNode.GeneratedMember"/>: the property of an
/// <c>[ObservableProperty]</c>, the metadata of a <c>JsonSerializerContext</c>) is not one of the author's methods: it is not counted, and
/// is not visible. It is in the graph and a call goes through it: two methods that call or read the same one are held together, as by
/// state, and what it calls is called by the method that calls it. A type a generator wrote whole is measured as it is written.
/// That is how a <b>type</b> is measured; a module of more than one type (a file, a folder, a project, a module of the cut) counts what a
/// generator gave to a class as it did, the methods among the rest: a module with none of its own methods left would weigh in the
/// means of a level with its links and a cohesion of nothing (see docs/evaluate.md).
/// </para>
/// </remarks>
internal sealed class CohesionMeter
{
    private readonly CodeGraph graph;
    private readonly Reach reach;
    private readonly List<int>?[] outgoing;
    private readonly List<int>?[] incoming;
    private readonly Dictionary<int, List<int>> dispatchedFrom = [];
    private readonly int[] method;
    private readonly int[] shared;
    private readonly int[] inside;
    private int stamp;

    public CohesionMeter(CodeGraph graph, Reach reach)
    {
        this.graph = graph;
        this.reach = reach;
        outgoing = new List<int>?[graph.Count];
        incoming = new List<int>?[graph.Count];
        foreach (var (from, to) in reach.Links.Keys)
        {
            (outgoing[from] ??= []).Add(to);
            (incoming[to] ??= []).Add(from);
        }

        foreach (var (member, implementations) in reach.Dispatch)
        {
            foreach (var implementation in implementations)
            {
                var list = dispatchedFrom.GetOrNew(implementation);

                list.Add(member);
            }
        }

        method = new int[graph.Count];
        shared = new int[graph.Count];
        inside = new int[graph.Count];
    }

    /// <summary>Every node of the forest, measured over the reached members under it.</summary>
    public CohesionMetrics[] Measure(Forest forest)
    {
        var members = new List<int>?[forest.Nodes.Count];
        for (var node = 0; node < graph.Count; node++)
        {
            if (!reach.Reached[node] || !forest.LeafOf.TryGetValue(graph[node].Top, out var leaf))
            {
                continue;
            }

            for (var n = leaf; n >= 0; n = forest.Nodes[n].Parent)
            {
                (members[n] ??= []).Add(node);
            }
        }

        return [.. forest.Nodes.Select(n => Measure(members[n.Index] ?? [], n.Kind == "type"))];
    }

    private bool IsMethod(int node, bool asType) => graph[node] is { Role: CohesionRole.Method, IsEmpty: false } member && !(asType && member.GeneratedMember);

    private bool IsGivenMethod(int node, bool asType) => asType && graph[node] is { Role: CohesionRole.Method, GeneratedMember: true };

    /// <param name="asType">As one type: only state is shared, and the visible methods are the declared ones.</param>
    public CohesionMetrics Measure(IReadOnlyList<int> members, bool asType)
    {
        stamp++;
        foreach (var member in members)
        {
            inside[member] = stamp;
        }

        bool Inside(int node) => inside[node] == stamp;

        var methods = new List<int>();
        var connectors = 0;
        foreach (var member in members)
        {
            method[member] = IsMethod(member, asType) ? methods.Count : -1;
            if (method[member] >= 0)
            {
                methods.Add(member);
            }

            var node = graph[member];
            shared[member] = node.Role == CohesionRole.State || IsGivenMethod(member, asType) || (!asType && node.Kind is NodeKind.Constructor or NodeKind.Type) ? connectors++ : -1;
        }

        if (methods.Count == 0)
        {
            return new CohesionMetrics(0, 0, 0, null, null);
        }

        var (calls, uses) = MethodLinks(methods, outgoing, reach.Dispatch, Inside, node => method[node], node => shared[node], node => IsGivenMethod(node, asType));

        // Used from outside: called from there, or resolved from a contract that is outside or is itself called from there.
        bool FromOutside(int member) => (incoming[member] ?? []).Any(source => !Inside(source));
        bool Visible(int member) => graph[member].Entry is not null || (asType
            ? graph[member].IsVisible
            : FromOutside(member) || (dispatchedFrom.GetValueOrDefault(member) ?? []).Any(contract => !Inside(contract) || FromOutside(contract)));
        var visible = new List<int>();
        for (var m = 0; m < methods.Count; m++)
        {
            if (Visible(methods[m]) || (asType && ExposedByGiven(methods[m], Inside, Visible)))
            {
                visible.Add(m);
            }
        }

        var (tcc, lcc) = Connected(visible, calls, uses, connectors);
        return new CohesionMetrics(methods.Count, visible.Count, Join(calls, uses, connectors).Count, tcc, lcc);
    }

    /// <summary>
    /// Whether a member a generator gave to the class — a command that calls the author's private method, which is how the method is
    /// used — is visible and goes through to this one: the method is as visible as what exposes it.
    /// </summary>
    private bool ExposedByGiven(int method, Func<int, bool> inside, Func<int, bool> visible)
    {
        var seen = new HashSet<int> { method };
        var pending = new Stack<int>();
        pending.Push(method);
        while (pending.Count > 0)
        {
            foreach (var source in incoming[pending.Pop()] ?? [])
            {
                if (inside(source) && IsGivenMethod(source, true) && seen.Add(source))
                {
                    if (visible(source))
                    {
                        return true;
                    }

                    pending.Push(source);
                }
            }
        }

        return false;
    }

    /// <summary>
    /// What each method calls and what state it uses, of the targets of its links that are <paramref name="inside"/>: the calls as the
    /// numbers <paramref name="methodAt"/> gives the methods (a call to an abstract member goes on to the implementations the walk
    /// resolved it to), the state as the numbers <paramref name="connectorAt"/> gives the pieces of it (negative: not state, not a method).
    /// A member that <paramref name="isGiven"/> (a generator's, in a class by hand) is a piece of state too, and the method goes on through it
    /// to what it calls.
    /// </summary>
    internal static (List<int>[] Calls, List<int>[] Uses) MethodLinks(
        IReadOnlyList<int> methods, List<int>?[] outgoing, Dictionary<int, List<int>> dispatch, Func<int, bool> inside, Func<int, int> methodAt, Func<int, int> connectorAt,
        Func<int, bool>? isGiven = null)
    {
        var calls = new List<int>[methods.Count];
        var uses = new List<int>[methods.Count];
        for (var m = 0; m < methods.Count; m++)
        {
            (calls[m], uses[m]) = ([], []);
            var seen = new HashSet<int> { methods[m] };
            var pending = new Stack<int>();
            pending.Push(methods[m]);
            while (pending.Count > 0)
            {
                foreach (var target in outgoing[pending.Pop()] ?? [])
                {
                    if (!inside(target) || !seen.Add(target))
                    {
                        continue;
                    }

                    if (connectorAt(target) >= 0)
                    {
                        uses[m].Add(connectorAt(target));
                    }

                    if (methodAt(target) >= 0)
                    {
                        calls[m].Add(methodAt(target));
                    }

                    if (isGiven?.Invoke(target) == true)
                    {
                        pending.Push(target);
                    }

                    foreach (var implementation in dispatch.GetValueOrDefault(target) ?? [])
                    {
                        if (inside(implementation) && methodAt(implementation) >= 0)
                        {
                            calls[m].Add(methodAt(implementation));
                        }
                        else if (inside(implementation) && isGiven?.Invoke(implementation) == true && seen.Add(implementation))
                        {
                            uses[m].Add(connectorAt(implementation));
                            pending.Push(implementation);
                        }
                    }
                }
            }
        }

        return (calls, uses);
    }

    /// <summary>LCOM4's groups: the methods held together by a call or by state two of them use.</summary>
    internal static DisjointSets Join(List<int>[] calls, List<int>[] uses, int connectors)
    {
        var sets = new DisjointSets(calls.Length);
        var firstUser = Collections.Filled(connectors, -1);
        for (var m = 0; m < calls.Length; m++)
        {
            foreach (var callee in calls[m])
            {
                sets.Union(m, callee);
            }

            foreach (var connector in uses[m])
            {
                if (firstUser[connector] < 0)
                {
                    firstUser[connector] = m;
                }
                else
                {
                    sets.Union(m, firstUser[connector]);
                }
            }
        }

        return sets;
    }

    /// <summary>TCC and LCC: the pairs of visible methods whose call trees reach common state, directly, and through other methods.</summary>
    private static (double? Tcc, double? Lcc) Connected(List<int> visible, List<int>[] calls, List<int>[] uses, int connectors)
    {
        var n = visible.Count;
        if (n == 0)
        {
            return (null, null);
        }

        if (n == 1)
        {
            return (1, 1);
        }

        // What each method's call tree uses: its own, and its callees', closed over the components of
        // the call graph (a component comes after everything it calls).
        var count = calls.Length;
        var stateWords = Math.Max(1, (connectors + 63) / 64);
        var component = Components.Of(count, Enumerable.Range(0, count).SelectMany(m => calls[m].Select(c => (m, c))));
        var components = component.Length == 0 ? 0 : component.Max() + 1;
        var reachedBy = new ulong[components][];
        foreach (var group in Enumerable.Range(0, count).GroupBy(m => component[m]).OrderBy(g => g.Key))
        {
            var set = new ulong[stateWords];
            foreach (var m in group)
            {
                foreach (var connector in uses[m])
                {
                    set[connector >> 6] |= 1UL << (connector & 63);
                }

                foreach (var callee in calls[m])
                {
                    if (component[callee] != group.Key)
                    {
                        Or(set, reachedBy[component[callee]]);
                    }
                }
            }

            reachedBy[group.Key] = set;
        }

        // For each piece of state, the visible methods that reach it; two methods that share one are connected.
        var words = (n + 63) / 64;
        var users = new Dictionary<int, ulong[]>();
        for (var v = 0; v < n; v++)
        {
            foreach (var connector in Bits(reachedBy[component[visible[v]]]))
            {
                if (!users.TryGetValue(connector, out var set))
                {
                    users[connector] = set = new ulong[words];
                }

                set[v >> 6] |= 1UL << (v & 63);
            }
        }

        long direct = 0;
        var sets = new DisjointSets(n);
        var row = new ulong[words];
        for (var v = 0; v < n; v++)
        {
            Array.Clear(row);
            foreach (var connector in Bits(reachedBy[component[visible[v]]]))
            {
                Or(row, users[connector]);
            }

            foreach (var other in Bits(row))
            {
                if (other != v)
                {
                    direct++;
                    sets.Union(v, other);
                }
            }
        }

        var pairs = (double)n * (n - 1) / 2;
        return (direct / 2 / pairs, sets.Sizes().Sum(size => (double)size * (size - 1) / 2) / pairs);
    }

    private static void Or(ulong[] into, ulong[] from)
    {
        for (var w = 0; w < into.Length; w++)
        {
            into[w] |= from[w];
        }
    }

    private static IEnumerable<int> Bits(ulong[] set)
    {
        for (var w = 0; w < set.Length; w++)
        {
            for (var bits = set[w]; bits != 0; bits &= bits - 1)
            {
                yield return (w << 6) + BitOperations.TrailingZeroCount(bits);
            }
        }
    }
}

/// <summary>Union-find over 0..n−1.</summary>
internal sealed class DisjointSets(int count)
{
    private readonly int[] parent = [.. Enumerable.Range(0, count)];

    public int Find(int x)
    {
        while (parent[x] != x)
        {
            parent[x] = parent[parent[x]];
            x = parent[x];
        }

        return x;
    }

    public void Union(int a, int b) => parent[Find(a)] = Find(b);

    public int Count => Enumerable.Range(0, parent.Length).Count(x => Find(x) == x);

    public IEnumerable<int> Sizes() => Enumerable.Range(0, parent.Length).CountBy(Find).Select(g => g.Value);
}
