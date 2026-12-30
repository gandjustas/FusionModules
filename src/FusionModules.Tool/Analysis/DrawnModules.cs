namespace FusionModules.Tool;

/// <summary>
/// The modules a solution's projects draw already, without a ModuleBase: a program puts together several groups of projects, each
/// with entries of its own. Of 41 open solutions about 14 are made so. A group is the projects of one name less the layer it ends in
/// (Shop.Orders.Api, Shop.Orders.Infrastructure), and its root, the project nothing else of the group references, is where the
/// ModuleBase goes. What the module holds is then what <see cref="ModuleComposition"/> says of that root, so that the solution reads
/// the same once the steps are done.
/// </summary>
internal static class DrawnModules
{
    /// <summary>What a project's name ends in when the project is a layer or a part of a module and not one of its own.</summary>
    private static readonly string[] Layers =
    [
        "Api", "API", "PublicApi", "PublicAPI", "WebApi", "WebAPI", "Web", "Endpoints", "Presentation", "Controllers", "Application", "UseCases", "Features", "Core", "Domain", "Model", "Models",
        "Infrastructure", "Infra", "DataAccess", "Data", "Persistence", "Persistance", "Repository", "Repositories", "EntityFrameworkCore", "Migrations",
        "Contracts", "Contract", "Abstractions", "Interfaces", "Shared", "Module", "IntegrationEvents", "IntegrationsEvents", "Events", "Messages",
    ];

    /// <summary>The longest first: OrdersWebApi ends in WebApi, though in Api too.</summary>
    private static readonly string[] Suffixes = [.. Layers.OrderByDescending(l => l.Length)];

    /// <summary>The layers a module has for the others to reference: a reference to one is no use of the module itself.</summary>
    private static readonly string[] Public = ["Contracts", "Contract", "PublicApi", "PublicAPI", "IntegrationEvents", "IntegrationsEvents", "Events", "Messages"];

    private static readonly HashSet<string> Served = new(StringComparer.Ordinal) { "endpoint", "hub", "page", "grpc" };

    /// <summary>
    /// The composition the solution has once each group's root has its ModuleBase; null when no program puts together two groups or
    /// more, or when every one of them is a module already.
    /// </summary>
    public static ModuleComposition? Of(CodeGraph graph, InventoryDocument inventory)
    {
        var roots = Roots(graph, inventory);
        return roots.All(r => graph.Projects[r].IsModule) ? null : ModuleComposition.Of(graph, inventory, [.. roots]);
    }

    /// <summary>The roots of the groups, the modules there are among them; empty when no program puts together two or more.</summary>
    internal static SortedSet<string> Roots(CodeGraph graph, InventoryDocument inventory)
    {
        var clients = inventory.Projects.Where(p => Analyzer.KindOf(inventory, p) == "client").Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        var direct = graph.Projects.Values.ToDictionary(p => p.Name, p => p.References.Where(r => !p.BuildOnly.Contains(r) && graph.Projects.ContainsKey(r)).ToList(), StringComparer.Ordinal);
        var kinds = graph.Nodes.Where(n => n.Entry is not (null or "main" or "public-api") && !Modularize.Construction.CrossCuttingKinds.Contains(n.Entry))
            .GroupBy(n => n.Project, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Select(n => n.Entry!).ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);

        var entries = graph.Nodes.Where(n => n.Entry is not null && kinds.TryGetValue(n.Project, out var k) && k.Contains(n.Entry)).GroupBy(n => n.Project, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        int EntriesOf(IEnumerable<string> projects) => projects.Sum(p => entries.GetValueOrDefault(p));

        HashSet<string> Reached(string from, string? without = null)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal) { from };
            var stack = new Stack<string>([from]);
            while (stack.TryPop(out var project))
            {
                foreach (var reference in direct[project].Where(r => r != without && seen.Add(r)))
                {
                    stack.Push(reference);
                }
            }

            return seen;
        }

        var reached = direct.Keys.ToDictionary(p => p, p => Reached(p), StringComparer.Ordinal);
        var roots = new SortedSet<string>(StringComparer.Ordinal);
        // A program, or a service that is a module already and has the groups behind it.
        var composers = graph.Projects.Values.Where(p => (p.IsModule || graph.Mains.ContainsKey(p.Name)) && !clients.Contains(p.Name)).Select(p => p.Name).ToList();
        foreach (var composer in composers)
        {
            var behind = reached[composer].Where(p => p != composer && !graph.Mains.ContainsKey(p) && !clients.Contains(p)).ToList();
            var groups = behind.GroupBy(StemOf, StringComparer.Ordinal).Where(g => g.Key.Length > 0 && g.Any(p => kinds.ContainsKey(p) || graph.Projects[p].IsModule)).Select(g => (Stem: g.Key, Projects: g.ToList())).ToList();
            // What the composer reaches without one project, asked for a project once and not for each pair of groups.
            var around = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            HashSet<string> Around(string p) => around.TryGetValue(p, out var known) ? known : around[p] = Reached(composer, p);
            var found = groups.Select(g => (g.Stem, g.Projects, Root: RootOf(g.Projects, reached, graph)))
                // One reached only through another group is part of that group's module: a feature of it, however it is called. Through a
                // project of no group it is a module still: the migrations' project of starter-kit is all that references Notifications.
                .Where(g => !groups.Where(o => o.Stem != g.Stem).SelectMany(o => o.Projects).Any(p => reached[p].Contains(g.Root) && !Around(p).Contains(g.Root))).ToList();
            // What every other group references is what they share, though it has a worker or an error page of its own; and what another
            // references past its contracts is a module only when requests come to it.
            var modules = found.Where(g => found.Where(o => o.Stem != g.Stem).ToList() is var others
                && (graph.Projects[g.Root].IsModule || others.Count(o => o.Projects.Any(p => direct[p].Any(r => g.Projects.Contains(r) && !Public.Any(l => r.EndsWith(l, StringComparison.Ordinal))))) is var users
                    && (users == 0 || (users < others.Count && g.Projects.Any(p => kinds.TryGetValue(p, out var k) && k.Overlaps(Served)))))).ToList();
            // What services share is no module of theirs, though it has a health check or a worker of its own (eShop's ServiceDefaults and
            // EventBusRabbitMQ): another program with requests of its own reaches it and none of the others, or the entries are in the programs, not in the groups.
            modules = [.. modules.Where(g => graph.Projects[g.Root].IsModule || !composers.Any(o => o != composer && graph.Mains.ContainsKey(o) && !g.Projects.Contains(o) && kinds.TryGetValue(o, out var own) && own.Overlaps(Served)
                && reached[o].Contains(g.Root) && !modules.Any(m => m.Stem != g.Stem && reached[o].Contains(m.Root))))];
            if (modules.Count > 0)
            {
                modules.AddRange(CalledAlone([.. modules.Select(g => (g.Stem, g.Projects))], behind, groups.Select(g => g.Stem).ToHashSet(StringComparer.Ordinal))
                    .Where(g => !behind.Any(p => !g.Projects.Contains(p) && reached[p].Contains(g.Root) && !Around(p).Contains(g.Root))));
            }

            var inGroups = modules.SelectMany(g => g.Projects).ToHashSet(StringComparer.Ordinal);
            var above = composers.Where(o => !inGroups.Contains(o) && modules.Any(g => reached[o].Contains(g.Root)));
            if (modules.Count >= 2 && EntriesOf(inGroups) * 3 >= EntriesOf(above))
            {
                roots.UnionWith(modules.Select(g => g.Root));
            }
        }

        // A module no request comes to, only the others' calls: its projects are one of its own for them to reference (Modules.Stocks.PublicApi)
        // and what is behind it, which the program puts together and nothing else references. It has no entry to know it by, so that is asked
        // for whole; and what every other module calls, two or more, is what they share.
        IEnumerable<(string Stem, List<string> Projects, string Root)> CalledAlone(List<(string Stem, List<string> Projects)> modules, List<string> behind, HashSet<string> known)
        {
            bool IsPublic(string project) => Public.Any(l => project.EndsWith(l, StringComparison.Ordinal));
            var called = behind.GroupBy(StemOf, StringComparer.Ordinal).Where(g => g.Key.Length > 0 && !known.Contains(g.Key)).Select(g => (Stem: g.Key, Projects: g.ToList(), Root: RootOf([.. g], reached, graph)))
                .Where(g => g.Projects.Any(IsPublic) && !IsPublic(g.Root) && !behind.Any(p => !g.Projects.Contains(p) && direct[p].Any(r => g.Projects.Contains(r) && !IsPublic(r)))).ToList();
            var all = modules.Concat(called.Select(g => (g.Stem, g.Projects))).ToList();
            return called.Where(g => all.Count(o => o.Stem != g.Stem && o.Projects.Any(p => direct[p].Any(g.Projects.Contains))) is var users && (users == 1 || (users > 1 && users < all.Count - 1)));
        }

        if (roots.Count > 0)
        {
            roots.UnionWith(graph.Projects.Values.Where(p => p.IsModule).Select(p => p.Name));
        }

        return roots;
    }

    /// <summary>The project of a group nothing else of it references: a module that is one already, else the one that reaches the most of it.</summary>
    private static string RootOf(List<string> projects, Dictionary<string, HashSet<string>> reached, CodeGraph graph) =>
        projects.OrderByDescending(p => graph.Projects[p].IsModule)
            .ThenBy(p => projects.Any(o => o != p && reached[o].Contains(p)))
            .ThenByDescending(p => projects.Count(reached[p].Contains))
            .ThenBy(p => p, StringComparer.Ordinal).First();

    /// <summary>A project's name less the layers it ends in: Shop.Orders of Shop.Orders.Application.Contracts, Orders of OrdersInfrastructure; empty for a layer alone.</summary>
    internal static string StemOf(string project)
    {
        var parts = project.Split('.').ToList();
        while (parts.Count > 0 && Layers.Contains(parts[^1], StringComparer.Ordinal))
        {
            parts.RemoveAt(parts.Count - 1);
        }

        if (parts.Count > 0 && Suffixes.FirstOrDefault(l => parts[^1].Length > l.Length && parts[^1].EndsWith(l, StringComparison.Ordinal) && char.IsLower(parts[^1][^(l.Length + 1)])) is { } layer)
        {
            parts[^1] = parts[^1][..^layer.Length];
        }

        return string.Join('.', parts);
    }
}
