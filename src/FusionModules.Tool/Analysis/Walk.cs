namespace FusionModules.Tool;

/// <summary>What the hosts' inventories say about the code: where they are entered, and what the container resolves a service to.</summary>
internal sealed class RuntimeFacts
{
    /// <summary>Service type to implementation types, by normalized name.</summary>
    public Dictionary<string, HashSet<string>> Services { get; } = new(StringComparer.Ordinal);

    /// <summary>Entries by kind: an endpoint's handler type and method, a hosted service's type; each with the assembly that owns it.</summary>
    public List<(string Kind, string Type, string? Method, string? Assembly)> Entries { get; } = [];

    public static RuntimeFacts From(InventoryDocument inventory)
    {
        var facts = new RuntimeFacts();
        // By host name, not in the order the inventory lists them: what is marked first as an entry keeps its kind.
        foreach (var runtime in inventory.Hosts.OrderBy(h => h.Service, StringComparer.Ordinal).ThenBy(h => h.Project, StringComparer.Ordinal).Select(h => h.Runtime).OfType<Probe.ProbeOutput>())
        {
            foreach (var service in runtime.Services ?? [])
            {
                if (service.ImplementationType is not { } implementation)
                {
                    continue; // A factory says what makes the object, not what it is.
                }

                facts.Services.GetOrNew(CodeGraph.Normalize(service.ServiceType)).Add(CodeGraph.Normalize(implementation));
            }

            foreach (var endpoint in runtime.Endpoints ?? [])
            {
                // A Razor page is named by its path, not its type: the source knows its handlers (PageModel.On…).
                if (endpoint.Handler is not { Length: > 0 } handler || endpoint.Kind == "static-assets" || handler.StartsWith('/'))
                {
                    continue;
                }

                var (type, method) = SplitHandler(handler);
                facts.Entries.Add((endpoint.Kind switch { "page" => "page", "hub" => "hub", "grpc" => "grpc", "component" => "component", _ => "endpoint" }, type, method, endpoint.Assembly));
            }

            foreach (var hosted in runtime.HostedServices ?? [])
            {
                if (hosted is { Application: true, Type: { } type })
                {
                    facts.Entries.Add(("hosted", type, null, hosted.Assembly));
                }
            }
        }

        return facts;
    }

    /// <summary>
    /// <c>Namespace.Type.Method</c> into its type and method; a lambda's compiler-made name
    /// (<c>Program.&lt;&lt;Main&gt;$&gt;b__0_1</c>, <c>Type.&lt;Map&gt;b__2_0</c>) into the type it is written in and
    /// the method around it; a component or a hub, which is a type alone, as it is.
    /// </summary>
    internal static (string Type, string? Method) SplitHandler(string handler)
    {
        var made = handler.IndexOf(".<", StringComparison.Ordinal);
        if (made > 0)
        {
            var rest = handler[(made + 2)..];
            var end = rest.LastIndexOf('>');
            var outer = end > 0 ? rest[..end].Trim('<', '>') : "";
            return (handler[..made], "lambda in " + (outer.Length == 0 || outer == "Main>$" ? "Main" : outer.TrimEnd('$', '>')));
        }

        var generic = handler.IndexOf('<', StringComparison.Ordinal);
        var dot = (generic > 0 ? handler[..generic] : handler).LastIndexOf('.');
        return dot > 0 && generic < 0 ? (handler[..dot], handler[(dot + 1)..]) : (handler, null);
    }
}

/// <summary>Marks the graph's entries from the inventories, on top of what the source says.</summary>
internal static class Entries
{
    /// <summary>Marks each inventory entry on its node; returns what the source has no node for (the framework's own, mostly).</summary>
    public static List<string> Apply(CodeGraph graph, RuntimeFacts facts)
    {
        var types = graph.TypesByName();
        var membersOf = new Dictionary<int, List<int>>();
        for (var node = 0; node < graph.Count; node++)
        {
            if (graph[node].Kind != NodeKind.Type)
            {
                var list = membersOf.GetOrNew(graph[node].Type);

                list.Add(node);
            }
        }

        var unmatched = new List<string>();
        // In an order of their own: the first to mark a node sets its kind, whichever host or endpoint came first.
        foreach (var (kind, typeName, method, assembly) in facts.Entries.Distinct()
            .OrderBy(e => e.Type, StringComparer.Ordinal).ThenBy(e => e.Method, StringComparer.Ordinal).ThenBy(e => e.Kind, StringComparer.Ordinal).ThenBy(e => e.Assembly, StringComparer.Ordinal))
        {
            // "Type.Method" may be a type the handler string did not tell apart from a method: try the whole first.
            var candidates = types.GetValueOrDefault(CodeGraph.Normalize(typeName));
            var member = method;
            if (method is not null && !method.StartsWith("lambda in ", StringComparison.Ordinal) &&
                types.TryGetValue(CodeGraph.Normalize($"{typeName}.{method}"), out var whole))
            {
                (candidates, member) = (whole, null);
            }

            // Of several types of one name — two programs' Program — the one in the entry's assembly.
            if (candidates?.Where(t => graph.Projects.GetValueOrDefault(graph[t].Project)?.AssemblyName == assembly).ToList() is { Count: > 0 } own)
            {
                candidates = own;
            }

            if (candidates is null)
            {
                unmatched.Add(method is null ? $"{kind} {typeName}" : $"{kind} {typeName}.{method}");
                continue;
            }

            foreach (var type in candidates)
            {
                var members = membersOf.GetValueOrDefault(type) ?? [];
                List<int> matched = [];
                if (member is null)
                {
                    graph[type].Entry ??= kind;
                    continue;
                }

                if (member.StartsWith("lambda in ", StringComparison.Ordinal))
                {
                    // The lambda's own node when the source found the map; otherwise the method it is written in.
                    var outer = member["lambda in ".Length..];
                    bool IsOuter(int m) => graph[m].Kind != NodeKind.Handler && (graph[m].Member == outer || (outer == "Main" && graph[m].Member == "<Main>$"));
                    var outers = members.Where(IsOuter).Select(m => graph[m].Name).ToHashSet(StringComparer.Ordinal);
                    matched = [.. members.Where(m => graph[m].Kind == NodeKind.Handler && outers.Any(o => graph[m].Name.StartsWith(o + " → ", StringComparison.Ordinal)))];
                    if (matched.Count > 0)
                    {
                        continue; // Entries already, from the source.
                    }

                    matched = [.. members.Where(m => graph[m].Kind == NodeKind.Handler)];
                    if (matched.Count == 0)
                    {
                        matched = [.. members.Where(IsOuter)];
                    }
                }
                else
                {
                    matched = [.. members.Where(m => graph[m].Kind == NodeKind.Method && graph[m].Member == member)];
                }

                foreach (var node in matched)
                {
                    graph[node].Entry ??= kind;
                }

                if (matched.Count == 0)
                {
                    graph[type].Entry ??= kind;
                }
            }
        }

        return [.. unmatched.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
    }

    /// <summary>
    /// Main as the entry of a program without a host, of one that builds its host only to use its
    /// services and returns (a migration, a seeder), of every program when nothing at all is an
    /// entry, and of each <paramref name="always"/> — the console and client programs: a program is
    /// entered at its Main whatever else the solution has. Not of a host that runs: its Main is wiring,
    /// its entries are what it maps and starts. Returns the programs marked, and those of them marked
    /// only because they are always entered.
    /// </summary>
    public static (List<int> Marked, List<int> Always) EnterAtMain(CodeGraph graph, IReadOnlySet<string> programs, IReadOnlySet<string>? always = null)
    {
        var marked = new List<int>();
        var onlyAlways = new List<int>();
        var none = !graph.Nodes.Any(n => n.Entry is not null);
        foreach (var (project, main) in graph.Mains.OrderBy(m => m.Key, StringComparer.Ordinal))
        {
            if (graph[main].Entry is not null)
            {
                continue;
            }

            var byHost = none || programs.Contains(project);
            if (byHost || always?.Contains(project) == true)
            {
                graph[main].Entry = "main";
                marked.Add(main);
                if (!byHost)
                {
                    onlyAlways.Add(main);
                }
            }
        }

        return (marked, onlyAlways);
    }

    /// <summary>
    /// What a library offers whoever references it, as the entries of a solution that has no program for it: the open members
    /// of the open types of <paramref name="libraries"/> — the libraries nothing in the solution references — that have code,
    /// and a type with no such member itself (a contract, a record, an enumeration). Returns the nodes marked.
    /// </summary>
    public static List<int> EnterAtPublicApi(CodeGraph graph, IReadOnlySet<string> libraries)
    {
        var marked = new List<int>();
        var typesWithMembers = new HashSet<int>();
        for (var node = 0; node < graph.Count; node++)
        {
            var member = graph[node];
            if (member is not { IsPublicApi: true, Kind: NodeKind.Method or NodeKind.Constructor or NodeKind.Property, IsEmpty: false } || !libraries.Contains(member.Project) ||
                graph[member.Type].IsContract || (member.Kind == NodeKind.Property && member.Role != CohesionRole.Method))
            {
                continue;
            }

            typesWithMembers.Add(member.Type);
            if (member.Entry is null)
            {
                member.Entry = "public-api";
                marked.Add(node);
            }
        }

        for (var node = 0; node < graph.Count; node++)
        {
            var type = graph[node];
            if (type is { Kind: NodeKind.Type, IsPublicApi: true, Entry: null } && libraries.Contains(type.Project) && !typesWithMembers.Contains(node))
            {
                type.Entry = "public-api";
                marked.Add(node);
            }
        }

        return marked;
    }
}

/// <summary>
/// What the entries reach. Every link out of a reached member counts. A call to an interface,
/// abstract or virtual member goes on to its implementations — those the container registers for
/// the service when an inventory knows them, otherwise every one in the solution — and counts as a
/// link from each of them to the member, the way the code depends. A type is constructed when an
/// instance member of it is reached (someone made the instance: <c>new</c>, the container, the
/// framework), when an entry is on it, or when a call is resolved to it; what runs then — its
/// constructors and initializers, the framework's callbacks on it — is reached too.
/// </summary>
internal sealed class Reach
{
    public required bool[] Reached { get; init; }

    public required Dictionary<(int From, int To), int> Links { get; init; }

    public required List<int> Entries { get; init; }

    /// <summary>The nodes reached, in the order the walk met them (the ones <see cref="Reached"/> marks).</summary>
    public required List<int> Visited { get; init; }

    /// <summary>For each abstract member reached: the implementations its calls were resolved to.</summary>
    public required Dictionary<int, List<int>> Dispatch { get; init; }

    public int ResolvedByContainer { get; init; }

    public int ResolvedToAll { get; init; }

    /// <summary>
    /// The abstract members whose calls went to every implementation of two or more, with how many: the container did not say which
    /// (no inventory, or a service it does not register), so the walk took them all — where a report is uncertain.
    /// </summary>
    public Dictionary<int, int> Uncertain { get; init; } = [];

    /// <summary>What every entry reaches together.</summary>
    public static Reach Walk(CodeGraph graph, IReadOnlyDictionary<string, HashSet<string>>? services, Action<string>? log = null) =>
        new Walker(graph, services).Run(EntryNodes(graph), log);

    /// <summary>The nodes the walk starts from, in the order of the graph.</summary>
    public static List<int> EntryNodes(CodeGraph graph) => [.. Enumerable.Range(0, graph.Count).Where(n => graph[n].Entry is not null)];
}

/// <summary>
/// The walk itself, over the links of a graph: run from all the entries at once for what they reach
/// together, or from one entry for what it alone reaches. The rules are the same either way, and what
/// all the entries reach together is the union of what each reaches.
/// </summary>
internal sealed class Walker
{
    private readonly CodeGraph graph;
    private readonly IReadOnlyDictionary<string, HashSet<string>>? services;
    private readonly List<(int To, int Count)>?[] outgoing;
    private readonly Dictionary<string, List<int>> types;

    public Walker(CodeGraph graph, IReadOnlyDictionary<string, HashSet<string>>? services)
    {
        this.graph = graph;
        this.services = services;
        outgoing = new List<(int To, int Count)>?[graph.Count];
        foreach (var ((from, to), count) in graph.Links)
        {
            (outgoing[from] ??= []).Add((to, count));
        }

        types = graph.TypesByName();
    }

    public Reach Run(IReadOnlyList<int> entryNodes, Action<string>? log = null)
    {
        var reached = new bool[graph.Count];
        var constructed = new bool[graph.Count];
        var links = new Dictionary<(int, int), int>();
        var dispatch = new Dictionary<int, List<int>>();
        var queue = new Queue<int>();
        var visited = new List<int>();
        var (byContainer, toAll) = (0, 0);
        var uncertain = new Dictionary<int, int>();

        void Visit(int node)
        {
            if (!reached[node])
            {
                reached[node] = true;
                visited.Add(node);
                queue.Enqueue(node);
            }
        }

        void Construct(int type)
        {
            if (constructed[type])
            {
                return;
            }

            constructed[type] = true;
            Visit(type);
            foreach (var member in graph.OnConstruction.GetValueOrDefault(type) ?? [])
            {
                Visit(member);
            }
        }

        List<(int Member, int Type)> Resolve(int member, List<(int Member, int Type)> implementations)
        {
            if (services is not null && services.TryGetValue(CodeGraph.Normalize(graph[graph[member].Type].Name), out var registered))
            {
                var chosen = registered.SelectMany(name => types.GetValueOrDefault(name) ?? []).ToHashSet();
                var resolved = implementations.Where(i => chosen.Contains(i.Type)).ToList();
                if (resolved.Count > 0)
                {
                    byContainer++;
                    log?.Invoke($"  {graph[member].Name} → {string.Join(", ", resolved.Select(r => graph[r.Type].Name))} (the container)");
                    return resolved;
                }
            }

            toAll++;
            if (implementations.Select(i => i.Type).Distinct().Count() > 1)
            {
                uncertain[member] = implementations.Select(i => i.Type).Distinct().Count();
            }

            log?.Invoke($"  {graph[member].Name} → {string.Join(", ", implementations.Select(r => graph[r.Type].Name))} (every implementation)");
            return implementations;
        }

        var entries = new List<int>();
        foreach (var node in entryNodes)
        {
            entries.Add(node);
            if (graph[node].Kind == NodeKind.Type)
            {
                Construct(node);
            }
            else
            {
                Visit(node);
            }
        }

        while (queue.TryDequeue(out var node))
        {
            if (graph[node] is { Kind: not (NodeKind.Type or NodeKind.Handler), IsStatic: false } instance)
            {
                Construct(instance.Type);
            }

            foreach (var (to, count) in outgoing[node] ?? [])
            {
                links.AddTo((node, to), count);
                Visit(to);
            }

            if (!graph.Implementations.TryGetValue(node, out var implementations))
            {
                continue;
            }

            foreach (var (member, type) in Resolve(node, implementations))
            {
                var resolved = dispatch.GetOrNew(node);

                if (!resolved.Contains(member))
                {
                    resolved.Add(member);
                }

                if (member != node)
                {
                    links.AddTo((member, node), 1);
                }

                Visit(member);
                Construct(type);
            }
        }

        return new Reach { Reached = reached, Visited = visited, Links = links, Entries = entries, Dispatch = dispatch, ResolvedByContainer = byContainer, ResolvedToAll = toAll, Uncertain = uncertain };
    }
}
