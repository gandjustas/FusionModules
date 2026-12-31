namespace FusionModules.Tool;

/// <summary>
/// Which projects give a service or an entity: not where the class is, but where it is put into the container or the model. A class
/// in a shared library is there in every deployment, and its registration is only where the module that makes it is: <c>Price</c> in
/// Common, registered by Orders, is not there for Catalog alone.
/// </summary>
internal sealed class Provision
{
    private readonly CodeGraph graph;
    private readonly ModuleComposition composition;
    private readonly Dictionary<int, List<int>> callers = [];
    private readonly Dictionary<int, HashSet<string>> roots = [];
    private readonly Dictionary<int, List<int>> implementers;
    private readonly Dictionary<int, List<ServiceRegistration>> registrations;
    private readonly ILookup<int, ServiceRegistration> constructed;
    private readonly Dictionary<string, HashSet<string>?> registeredByModules;
    private readonly Dictionary<int, List<string>> services = [];
    private readonly Dictionary<int, List<string>> entities = [];
    private readonly HashSet<(int Type, int Entity)> tables;

    public Provision(Analysis analysis, ModuleComposition composition)
    {
        graph = analysis.Graph;
        this.composition = composition;
        foreach (var (from, to) in graph.Links.Keys)
        {
            callers.GetOrNew(to).Add(from);
        }

        implementers = graph.Implementations.Where(i => graph[graph[i.Key].Type].IsInterface)
            .GroupBy(i => graph[i.Key].Type)
            .ToDictionary(g => g.Key, g => g.SelectMany(i => i.Value).Select(i => i.Type).Where(type => !graph[type].IsContract).Distinct().ToList());
        // What only a test or a tool registers is there in no deployment.
        var deployed = graph.Registrations.Where(r => Roots(r.From).Any(p => !IsOutside(p))).ToList();
        registrations = deployed.Where(r => r.Service is not null).GroupBy(r => r.Service!.Value).ToDictionary(g => g.Key, g => g.ToList());
        constructed = deployed.Where(r => r.Implementation is not null).ToLookup(r => r.Implementation!.Value);
        tables = [.. graph.EntityTables.Select(t => (graph[t.From].Type, t.Entity))];

        // As the hosts of the inventory had it: the modules that registered a service, null where the program or a package did.
        var assemblies = composition.Modules.GroupBy(m => graph.Projects[m].AssemblyName, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        registeredByModules = analysis.Inventory.Hosts.SelectMany(h => h.Runtime?.Services ?? []).GroupBy(s => CodeGraph.Normalize(s.ServiceType), StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => g.Select(s => s.Module is { } module ? assemblies.GetValueOrDefault(module) : null).ToList() is var modules && modules.Contains(null) ? null : modules.OfType<string>().ToHashSet(StringComparer.Ordinal),
                StringComparer.Ordinal);
    }

    /// <summary>What a project is part of: its module, or itself.</summary>
    public string PartOf(string project) => composition.ModuleOf(project) ?? project;

    /// <summary>There whatever modules are: a host's project, a shared library.</summary>
    public bool IsAlwaysThere(string project) => composition.ModuleOf(project) is null && !IsOutside(project);

    private bool IsOutside(string project) => composition.Projects.GetValueOrDefault(project) is null or { Role: ProjectRole.Outside };

    private bool IsShared(string project) => composition.Projects.GetValueOrDefault(project)?.Role == ProjectRole.Shared;

    /// <summary>The registrations of a service, those of a deployment.</summary>
    public IReadOnlyList<ServiceRegistration> RegistrationsOf(int service) => registrations.GetValueOrDefault(service) ?? [];

    /// <summary>Whether a module has a class of the service's: that it gives it needs no more explaining.</summary>
    public bool HasClass(string module, int service) => (implementers.GetValueOrDefault(service) ?? [service]).Any(c => composition.ModuleOf(graph[c].Project) == module);

    /// <summary>The projects that give the service. Empty for a type nobody registers or implements.</summary>
    public List<string> OfService(int service)
    {
        if (services.TryGetValue(service, out var known))
        {
            return known;
        }

        var classes = implementers.GetValueOrDefault(service) ?? [];
        List<string> givers;
        if (registrations.TryGetValue(service, out var registered))
        {
            // A class no registration names may have one this does not see. In a shared library that is no evidence once the service has
            // one that is seen, unless something registers what it finds in an assembly.
            var named = registered.SelectMany(r => r.Named).ToHashSet();
            givers = [.. registered.SelectMany(r => Roots(r.From)), .. classes.Where(c => !named.Contains(c) && (!IsShared(graph[c].Project) || Scanned(graph[c].Project))).Select(c => graph[c].Project)];
        }
        else if (classes.Count > 0 && registeredByModules.GetValueOrDefault(CodeGraph.Normalize(graph[service].Name)) is { Count: > 0 } modules)
        {
            givers = [.. modules];
        }
        else
        {
            givers = [.. classes.Select(c => graph[c].Project)];
        }

        return services[service] = [.. givers.Distinct(StringComparer.Ordinal)];
    }

    private bool Scanned(string project) => graph.ScansForServices || graph.Scans.Any(s => s.Kind == "unknown" && (s.Project is null || s.Project == project));

    /// <summary>The modules and hosts that have the container construct a class of a shared library: what it takes, they need.</summary>
    public IEnumerable<string> ConstructedFor(int type) =>
        IsShared(graph[type].Project) ? constructed[type].SelectMany(r => Roots(r.From)).Select(PartOf).Distinct(StringComparer.Ordinal) : [];

    /// <summary>
    /// The projects that put the entity in a model. What the entity's own module does decides, where it does: a module may add to what
    /// another maps. Then who says where it is stored: a relationship or an index over another module's table is no table
    /// (<c>MOD0017</c> tells an owner the same way).
    /// </summary>
    public List<string> OfEntity(int entity)
    {
        if (entities.TryGetValue(entity, out var known))
        {
            return known;
        }

        var givers = new List<(string Project, bool Stores)>();
        foreach (var (configuration, _) in graph.EntityConfigurations.Where(c => c.Entity == entity && !graph[c.Configuration].IsContract))
        {
            var project = graph[configuration].Project;
            var appliers = Appliers(configuration);
            var stores = tables.Contains((configuration, entity)) || appliers.Any(IsInContext);
            // A module's own is applied with it (ApplyModuleConfigurations). A shared library's is applied where the code says so, and nowhere else.
            givers.AddRange((IsShared(project) ? appliers.SelectMany(Roots) : [project]).Select(p => (p, stores)));
        }

        givers.AddRange(graph.EntityMappings.Where(m => m.Entity == entity)
            .SelectMany(m => Roots(m.From).Select(p => (p, tables.Contains((graph[m.From].Type, entity)) || IsInContext(m.From)))));
        givers.AddRange(graph.EntitySets.Where(s => s.Entity == entity).Select(s => (graph[s.Context].Project, true)));

        if (composition.ModuleOf(graph[entity].Project) is { } declaring && givers.Where(g => PartOf(g.Project) == declaring).ToList() is { Count: > 0 } own)
        {
            givers = own;
        }
        else if (!graph.TabledEntities.Contains(entity) && givers.Where(g => g.Stores).ToList() is { Count: > 0 } storing)
        {
            givers = storing;
        }

        return entities[entity] = [.. givers.Select(g => g.Project).Distinct(StringComparer.Ordinal)];
    }

    private bool IsInContext(int member) => graph.Contexts.Contains(graph[member].Type);

    /// <summary>The members that apply a configuration: that construct it, or have the model take what is in its assembly.</summary>
    private List<int> Appliers(int configuration) =>
    [
        .. (graph.OnConstruction.GetValueOrDefault(configuration) ?? []).Where(m => graph[m].Kind == NodeKind.Constructor).SelectMany(c => callers.GetValueOrDefault(c) ?? []),
        .. graph.Scans.Where(s => s.Kind == "entity-configurations" && (s.Project is null || s.Project == graph[configuration].Project)).Select(s => s.Owner).OfType<int>(),
    ];

    /// <summary>
    /// The projects a member is run from: up its callers to those nothing calls — <c>ConfigureServices</c>, a program's Main. An
    /// extension method of a shared library is run where it is called. An instance member of one may be called by what inherits it as well, which no link says:
    /// it counts for itself too.
    /// </summary>
    private HashSet<string> Roots(int member)
    {
        if (roots.TryGetValue(member, out var known))
        {
            return known;
        }

        var found = new HashSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<int> { member };
        var stack = new Stack<int>([member]);
        while (stack.TryPop(out var next))
        {
            var from = callers.GetValueOrDefault(next) ?? [];
            if (from.Count == 0 || (!graph[next].IsStatic && IsShared(graph[next].Project)))
            {
                found.Add(graph[next].Project);
            }

            foreach (var caller in from.Where(seen.Add))
            {
                stack.Push(caller);
            }
        }

        if (found.Count == 0)
        {
            found.Add(graph[member].Project);
        }

        return roots[member] = found;
    }
}
