using System.Globalization;

namespace FusionModules.Tool;

/// <summary>
/// The modules the solution has, read from its project references and its code: what each is made of, what it shares, and what it needs that
/// only another module gives. Facts, not faults: a shared library is one, and so is a contract another module implements — but a
/// deployment without that module has to do without it, and nothing in the references says so.
/// </summary>
internal sealed class ModulesReport
{
    public List<ComposedModule> Modules { get; set; } = [];

    /// <summary>The libraries of no one module: several use them, or a module and a host.</summary>
    public List<SharedLibrary> Shared { get; set; } = [];

    /// <summary>The hosts, the libraries only they use, and what neither a module nor a host uses.</summary>
    public List<ProjectOutside> Outside { get; set; } = [];
}

internal sealed class ComposedModule
{
    /// <summary>The project with the ModuleBase.</summary>
    public string Name { get; set; } = "";

    /// <summary>Reached top-level types, its libraries' too.</summary>
    public int Types { get; set; }

    /// <summary>The libraries only this module uses.</summary>
    public List<string> Libraries { get; set; } = [];

    /// <summary>The shared libraries it references, with the links to each: apart from those to modules, so that code moved to a shared library does not read as fewer dependencies.</summary>
    public List<LibraryUse> Shared { get; set; } = [];

    /// <summary>The modules it references, itself or through a library of its own.</summary>
    public List<string> References { get; set; } = [];

    /// <summary>The links of its code to other modules' code.</summary>
    public List<ModuleUse> Uses { get; set; } = [];

    /// <summary>What it uses and only other modules give.</summary>
    public List<ModuleNeed> Requires { get; set; } = [];

    /// <summary>What it gives that other modules require.</summary>
    public List<ModuleOffer> Provides { get; set; } = [];
}

internal sealed class SharedLibrary
{
    public string Name { get; set; } = "";

    /// <summary>Reached top-level types.</summary>
    public int Types { get; set; }

    /// <summary>The modules and hosts that reference it, themselves or through a library of theirs.</summary>
    public List<string> UsedBy { get; set; } = [];
}

internal sealed class ProjectOutside
{
    public string Name { get; set; } = "";

    /// <summary>host | host-library | other</summary>
    public string Role { get; set; } = "";

    public List<string> UsedBy { get; set; } = [];
}

internal sealed class LibraryUse
{
    public string Library { get; set; } = "";

    public long Links { get; set; }
}

internal sealed class ModuleUse
{
    public string Module { get; set; } = "";

    public long Links { get; set; }

    /// <summary>Where, the heaviest first, at most five: Project/File.cs:line.</summary>
    public List<string> Places { get; set; } = [];
}

internal sealed class ModuleNeed
{
    /// <summary>service: an interface it calls and others implement; entity: a type it takes from the context and others configure.</summary>
    public string Kind { get; set; } = "";

    public string Name { get; set; } = "";

    /// <summary>The modules that give it: any one of them will do when there are several.</summary>
    public List<string> ProvidedBy { get; set; } = [];

    /// <summary>The module does not start without one of them: its project uses that one's types, or those of a module that does. Otherwise nothing checks that it is there.</summary>
    public bool Referenced { get; set; }

    /// <summary>For a service: the module does without it — it takes it by GetService, as an IEnumerable or by a parameter with a default, and in no other way.</summary>
    public bool? Optional { get; set; }

    /// <summary>For a service: whether a host of the inventory had it registered. Absent without a probed host: the source alone says who implements it, not who registers it.</summary>
    public bool? Registered { get; set; }

    /// <summary>Where the module uses it, at most five: Project/File.cs:line.</summary>
    public List<string> Places { get; set; } = [];

    /// <summary>For a service: only a constructor takes it, and nothing reached calls it. The host fails without it all the same.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool OnlyTaken { get; set; }

    /// <summary>The project the use is in, where the need is of no module (<see cref="ModulesMeasure.HostNeeds"/>).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Consumer { get; set; } = "";
}

internal sealed class ModuleOffer
{
    public string Kind { get; set; } = "";

    public string Name { get; set; } = "";

    public List<string> RequiredBy { get; set; } = [];
}

internal static class ModulesMeasure
{
    private const int MostPlaces = 5;

    public static ModulesReport? Of(Analysis analysis)
    {
        if (analysis.Composition is not { } composition)
        {
            return null;
        }

        var graph = analysis.Graph;
        var moduleOf = composition.Assign(graph);
        var names = composition.Modules;
        var tops = analysis.Forest.LeafOf.Keys.Where(n => graph[n].Kind == NodeKind.Type && graph[n].Top == n).ToList();
        var typesOf = tops.GroupBy(t => graph[t].Project, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var report = new ModulesReport
        {
            Shared = [.. composition.Projects.Values.Where(p => p.Role == ProjectRole.Shared)
                .Select(p => new SharedLibrary { Name = p.Name, Types = typesOf.GetValueOrDefault(p.Name), UsedBy = p.UsedBy })],
            Outside = [.. composition.Projects.Values.Where(p => p.Role is ProjectRole.Host or ProjectRole.Outside)
                .Select(p => new ProjectOutside { Name = p.Name, Role = p.Role == ProjectRole.Outside ? "other" : p.UsedBy.Count > 0 ? "host-library" : "host", UsedBy = p.UsedBy })],
        };

        var toModules = new Dictionary<(int From, int To), long>();
        var toShared = new Dictionary<(int From, string To), long>();
        foreach (var ((from, to), count) in analysis.Reach.Links)
        {
            if (moduleOf[from] < 0)
            {
                continue;
            }

            if (moduleOf[to] >= 0 && moduleOf[to] != moduleOf[from])
            {
                toModules.AddTo((moduleOf[from], moduleOf[to]), count);
            }
            else if (composition.Projects.GetValueOrDefault(graph[to].Project) is { Role: ProjectRole.Shared })
            {
                toShared.AddTo((moduleOf[from], graph[to].Project), count);
            }
        }

        var places = toModules.Count == 0 ? [] : CycleLinks.Places(graph, analysis.Reach, node => moduleOf[node]);
        var needs = Needs(analysis, composition);
        for (var module = 0; module < names.Count; module++)
        {
            var name = names[module];
            report.Modules.Add(new ComposedModule
            {
                Name = name,
                Types = composition.ProjectsOf(name).Sum(p => typesOf.GetValueOrDefault(p)),
                Libraries = composition.LibrariesOf(name),
                Shared = [.. report.Shared.Where(s => s.UsedBy.Contains(name)).Select(s => new LibraryUse { Library = s.Name, Links = toShared.GetValueOrDefault((module, s.Name)) })],
                References = [.. composition.References.Where(r => r.From == name).Select(r => r.To)],
                Uses = [.. toModules.Where(l => l.Key.From == module).OrderByDescending(l => l.Value).ThenBy(l => names[l.Key.To], StringComparer.Ordinal)
                    .Select(l => new ModuleUse
                    {
                        Module = names[l.Key.To],
                        Links = l.Value,
                        Places = [.. (places.GetValueOrDefault(l.Key) ?? []).OrderByDescending(p => p.Weight).ThenBy(p => p.Place, StringComparer.Ordinal).Select(p => p.Place).Distinct(StringComparer.Ordinal).Take(MostPlaces)],
                    })],
                Requires = needs.GetValueOrDefault(name) ?? [],
                Provides = [.. needs.SelectMany(n => n.Value.Where(need => need.ProvidedBy.Contains(name)).Select(need => (By: n.Key, need.Kind, need.Name)))
                    .GroupBy(x => (x.Kind, x.Name)).OrderBy(g => g.Key.Kind, StringComparer.Ordinal).ThenBy(g => g.Key.Name, StringComparer.Ordinal)
                    .Select(g => new ModuleOffer { Kind = g.Key.Kind, Name = g.Key.Name, RequiredBy = [.. g.Select(x => x.By).Order(StringComparer.Ordinal)] })],
            });
        }

        return report;
    }

    /// <summary>
    /// What a module uses and only other modules give. A service: an interface of the solution's that its code calls, with no implementation
    /// in the module itself, in a shared library or in a host. An entity: a type it takes from a context by <c>Set&lt;E&gt;()</c> or a
    /// <c>DbSet&lt;E&gt;</c> property and that only other modules configure. Both compile, and fail when the module that gives them is
    /// left out: the service when it is resolved, the entity at the query.
    /// </summary>
    public static Dictionary<string, List<ModuleNeed>> Needs(Analysis analysis, ModuleComposition composition) =>
        Needs(analysis, composition, composition.Modules, composition.Assign(analysis.Graph));

    /// <summary>What the hosts' own code, and that of the libraries only they use, takes and only modules give: by project.</summary>
    public static Dictionary<string, List<ModuleNeed>> HostNeeds(Analysis analysis, ModuleComposition composition)
    {
        var projects = composition.Projects.Values.Where(p => p.Role == ProjectRole.Host).Select(p => p.Name).ToList();
        var index = projects.Select((name, i) => (name, i)).ToDictionary(x => x.name, x => x.i, StringComparer.Ordinal);
        return Needs(analysis, composition, projects, [.. analysis.Graph.Nodes.Select(n => index.GetValueOrDefault(n.Project, -1))]);
    }

    /// <param name="consumers">Whose needs: the modules, or the hosts' projects.</param>
    /// <param name="consumerOf">The consumer of each node, −1 for none.</param>
    private static Dictionary<string, List<ModuleNeed>> Needs(Analysis analysis, ModuleComposition composition, List<string> consumers, int[] consumerOf)
    {
        var graph = analysis.Graph;
        var reached = analysis.Reach.Reached;
        var names = composition.Modules;
        var moduleOf = composition.Assign(graph);
        var found = new Dictionary<(int Module, string Kind, int Type), (SortedSet<string> By, List<(int Weight, string Place)> Places)>();

        // Everyone who gives it, and none but modules other than this one: a host, a shared library or the module itself is always there with it.
        void Need(int from, string kind, int type, IReadOnlyCollection<int> givers, int weight, IEnumerable<int> lines)
        {
            var module = consumerOf[from];
            if (module < 0 || !reached[from] || givers.Count == 0 || givers.Any(giver => consumerOf[giver] == module || (moduleOf[giver] < 0 && !IsOutside(giver))))
            {
                return;
            }

            var by = givers.Where(giver => moduleOf[giver] >= 0).Select(giver => names[moduleOf[giver]]).ToList();
            if (by.Count == 0)
            {
                return;
            }

            if (!found.TryGetValue((module, kind, type), out var need))
            {
                found[(module, kind, type)] = need = (new SortedSet<string>(StringComparer.Ordinal), []);
            }

            need.By.UnionWith(by);
            need.Places.AddRange(lines.Where(line => line > 0).Select(line => (weight, CycleLinks.Place(graph, from, line))));
        }

        bool IsOutside(int node) => composition.Projects.GetValueOrDefault(graph[node].Project) is null or { Role: ProjectRole.Outside };

        // By the type and not by the member: what is registered is the service, whichever of its members this module calls.
        var implementers = graph.Implementations.Where(i => graph[graph[i.Key].Type].IsInterface)
            .GroupBy(i => graph[i.Key].Type)
            .ToDictionary(g => g.Key, g => g.SelectMany(i => i.Value).Select(i => i.Type).Where(type => !graph[type].IsContract).Distinct().ToList());
        foreach (var ((from, to), count) in graph.Links)
        {
            if (graph[to].Kind != NodeKind.Type && implementers.TryGetValue(graph[to].Type, out var givers))
            {
                Need(from, "service", graph[to].Type, givers, count, graph.Sites.GetValueOrDefault((from, to)) ?? []);
            }
        }

        // Taken by a constructor and called by nothing an entry reaches: the container still has to give it, at the start where it
        // checks its services (Development). Said to lack nothing in the first run of 0.21, and the host did not start. A type the
        // code creates itself is given its arguments there, by nobody's registration.
        var created = graph.Links.Keys.Where(l => graph[l.To].Kind == NodeKind.Constructor).Select(l => l.To).ToHashSet();
        var called = found.Keys.ToHashSet();
        foreach (var (constructor, service, line) in graph.ConstructorServices)
        {
            if (consumerOf[constructor] is var consumer and >= 0 && !called.Contains((consumer, "service", service)) && !created.Contains(constructor) && implementers.TryGetValue(service, out var givers))
            {
                Need(constructor, "service", service, givers, 1, [line]);
            }
        }

        // A module may add to what another configures (sample 03's OrderCustomerConfiguration): the entity is the declaring module's to give, where it does.
        List<int> GiversOf(int entity, List<int> givers) =>
            moduleOf[entity] >= 0 && givers.Where(giver => moduleOf[giver] == moduleOf[entity]).ToList() is { Count: > 0 } own ? own : givers;

        var configured = graph.EntityConfigurations.Select(c => (Giver: c.Configuration, c.Entity))
            .Concat(graph.EntityMappings.Select(m => (Giver: m.From, m.Entity)))
            .Concat(graph.EntitySets.Select(s => (Giver: s.Context, s.Entity)))
            .GroupBy(c => c.Entity).ToDictionary(g => g.Key, g => GiversOf(g.Key, [.. g.Select(c => c.Giver).Distinct()]));
        foreach (var (from, entity, line) in graph.EntityUses)
        {
            Need(from, "entity", entity, configured.GetValueOrDefault(entity) ?? [], 1, [line]);
        }

        foreach (var ((from, to), count) in graph.Links)
        {
            if (graph.EntitySetProperties.TryGetValue(to, out var entity))
            {
                Need(from, "entity", entity, configured.GetValueOrDefault(entity) ?? [], count, graph.Sites.GetValueOrDefault((from, to)) ?? []);
            }
        }

        // What the hosts of the inventory had registered, a factory's too: the walk keeps only what names its implementation.
        var registered = analysis.Inventory.Hosts.SelectMany(h => h.Runtime?.Services ?? []).Select(s => CodeGraph.Normalize(s.ServiceType)).ToHashSet(StringComparer.Ordinal);
        var startsWith = StartsWith(graph, composition);
        var sources = analysis.Sources.ToLookup(s => s.Name, StringComparer.Ordinal);
        bool Optional(string consumer, int type) =>
            OptionalServices.Only((names.Contains(consumer) ? composition.ProjectsOf(consumer) : [consumer]).SelectMany(p => sources[p]), graph[type]);

        return found.GroupBy(f => consumers[f.Key.Module], StringComparer.Ordinal).ToDictionary(
            g => g.Key,
            g => g.OrderBy(f => f.Key.Kind, StringComparer.Ordinal).ThenBy(f => graph[f.Key.Type].Name, StringComparer.Ordinal).Select(f => new ModuleNeed
            {
                Kind = f.Key.Kind,
                Name = graph[f.Key.Type].Name,
                ProvidedBy = [.. f.Value.By],
                Referenced = f.Value.By.Overlaps(Behind(startsWith, consumers[f.Key.Module])),
                Optional = f.Key.Kind == "service" && Optional(consumers[f.Key.Module], f.Key.Type) ? true : null,
                Consumer = g.Key,
                OnlyTaken = f.Key.Kind == "service" && !called.Contains(f.Key),
                Registered = f.Key.Kind != "service" || registered.Count == 0 ? null : registered.Contains(CodeGraph.Normalize(graph[f.Key.Type].Name)),
                Places = [.. f.Value.Places.OrderByDescending(p => p.Weight).ThenBy(p => p.Place, StringComparer.Ordinal).Select(p => p.Place).Distinct(StringComparer.Ordinal).Take(MostPlaces)],
            }).ToList(),
            StringComparer.Ordinal);
    }

    /// <summary>
    /// The modules a module does not start without: those whose types its own project uses. The runtime reads the module's assembly
    /// references (<c>ModuleBase.ValidateReferences</c>), and the compiler writes one for an assembly the code names, and for no other: a
    /// project reference nothing uses, and a use from a library of the module, are checked by nobody.
    /// </summary>
    public static Dictionary<(string From, string To), List<string>> StartsWith(CodeGraph graph, ModuleComposition composition)
    {
        var roots = composition.Modules.ToHashSet(StringComparer.Ordinal);
        return graph.Links
            .Where(l => graph[l.Key.From].Project != graph[l.Key.To].Project && roots.Contains(graph[l.Key.From].Project) && roots.Contains(graph[l.Key.To].Project))
            .GroupBy(l => (graph[l.Key.From].Project, graph[l.Key.To].Project))
            .ToDictionary(
                g => g.Key,
                g => g.SelectMany(l => (graph.Sites.GetValueOrDefault(l.Key) ?? []).Where(line => line > 0).Select(line => (l.Value, Place: CycleLinks.Place(graph, l.Key.From, line))))
                    .OrderByDescending(p => p.Value).ThenBy(p => p.Place, StringComparer.Ordinal).Select(p => p.Place).Distinct(StringComparer.Ordinal).Take(MostPlaces).ToList());
    }

    /// <summary>The modules a module does not start without, and those they do not.</summary>
    private static HashSet<string> Behind(Dictionary<(string From, string To), List<string>> startsWith, string module)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<string>([module]);
        while (stack.TryPop(out var next))
        {
            foreach (var (_, to) in startsWith.Keys.Where(r => r.From == next && seen.Add(r.To)))
            {
                stack.Push(to);
            }
        }

        return seen;
    }

    public static void Write(TextWriter writer, ModulesReport modules)
    {
        static string Links(long links) => links.ToString(CultureInfo.InvariantCulture);
        static string List(IEnumerable<string> items) => string.Join(", ", items) is { Length: > 0 } list ? Format.Cell(list) : "–";

        writer.WriteLine();
        writer.WriteLine("## Modules");
        writer.WriteLine();
        writer.WriteLine("From the project references: a module is the project with a `ModuleBase` and the libraries no other module or host uses. In brackets, the links to each.");
        writer.WriteLine();
        writer.WriteLine("| Module | Types | Its libraries | Shared libraries | Uses modules |");
        writer.WriteLine("|---|---:|---|---|---|");
        foreach (var module in modules.Modules)
        {
            var uses = module.Uses.Select(u => $"{u.Module} ({Links(u.Links)})").Concat(module.References.Where(r => module.Uses.All(u => u.Module != r)).Select(r => $"{r} (0)"));
            writer.WriteLine($"| {Format.Cell(module.Name)} | {module.Types} | {List(module.Libraries)} | {List(module.Shared.Select(s => $"{s.Library} ({Links(s.Links)})"))} | {List(uses)} |");
        }

        if (modules.Shared.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine($"Shared: {string.Join("; ", modules.Shared.Select(s => $"{s.Name} ({s.Types} types) — {string.Join(", ", s.UsedBy)}"))}.");
        }

        if (modules.Outside.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine($"In no module: {string.Join("; ", modules.Outside.Select(p => p.Role switch { "host" => $"{p.Name} (host)", "host-library" => $"{p.Name} — {string.Join(", ", p.UsedBy)}", _ => p.Name }))}.");
        }

        var needs = modules.Modules.SelectMany(m => m.Requires.Select(need => (m.Name, Need: need))).ToList();
        if (needs.Count == 0)
        {
            return;
        }

        writer.WriteLine();
        writer.WriteLine("### What a module needs of another");
        writer.WriteLine();
        writer.WriteLine("A deployment that leaves out the module that gives it has a module that does not work: a service fails when it is resolved, an entity at the query. Where the module's own project uses the other's types, the module says so at startup; where it does not, nothing does. `dotnet modules topology --modules` says what a chosen set of modules lacks.");
        writer.WriteLine();
        writer.WriteLine("| Module | Needs | Kind | Given by | Checked at startup | Where |");
        writer.WriteLine("|---|---|---|---|---|---|");
        foreach (var (module, need) in needs)
        {
            var given = string.Join(" or ", need.ProvidedBy) + (need.Registered == false ? "; not registered in the inventory's hosts" : "");
            writer.WriteLine($"| {Format.Cell(module)} | `{Format.Cell(need.Name)}` | {need.Kind}{(need.Optional == true ? ", optional" : "")} | {Format.Cell(given)} | {(need.Referenced ? "yes" : "no")} | {List(need.Places)} |");
        }
    }
}
