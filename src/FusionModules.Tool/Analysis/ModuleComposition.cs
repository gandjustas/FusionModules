namespace FusionModules.Tool;

/// <summary>What a project is to the modules of the solution.</summary>
internal enum ProjectRole
{
    /// <summary>The project with the ModuleBase: the module's one point of composition, and its name.</summary>
    Module,

    /// <summary>A library only one module uses: part of that module.</summary>
    Library,

    /// <summary>A library several modules use, or a module and a host: nobody's, and no fault of anyone's.</summary>
    Shared,

    /// <summary>A program the modules run in or beside, or a library only such programs use.</summary>
    Host,

    /// <summary>What no module and no host uses: a client, a migrator, a library nothing references.</summary>
    Outside,
}

/// <summary>A project's role, and who uses it: the module of a library, the modules and hosts of a shared one.</summary>
internal sealed record ComposedProject(string Name, ProjectRole Role, List<string> UsedBy);

/// <summary>
/// The modules as the code already draws them: a module is a project with a ModuleBase and the libraries it references that no
/// other module does. The boundary is in the project references, so nobody writes it down a second time (a review of 0.13:
/// Orders.Module over Orders.Infrastructure and Orders.Application was three modules to every command, one for each project).
/// That a library has one user is what the references say today, not a decision: a second user makes it shared, and check says so.
/// </summary>
internal sealed class ModuleComposition
{
    /// <summary>The modules, by their projects' names, sorted.</summary>
    public required List<string> Modules { get; init; }

    public required SortedDictionary<string, ComposedProject> Projects { get; init; }

    /// <summary>The modules a module references, itself or through its libraries: what the runtime activates it with.</summary>
    public required List<(string From, string To)> References { get; init; }

    /// <summary>The programs that reference modules, and may themselves be one: each host with the modules it can run.</summary>
    public required SortedDictionary<string, List<string>> Hosts { get; init; }

    /// <summary>The project each reference a consumer reaches a library by is written in: (consumer, library) to the project files that name the library.</summary>
    public required Dictionary<(string Consumer, string Library), List<string>> Through { get; init; }

    /// <summary>The composition of a solution with two modules or more; null for any other, whose projects are its modules.</summary>
    /// <param name="drawn">The projects to take for the modules: those <see cref="DrawnModules"/> finds; the ones with a ModuleBase when not given.</param>
    public static ModuleComposition? Of(CodeGraph graph, InventoryDocument inventory, List<string>? drawn = null)
    {
        var roots = (drawn ?? graph.Projects.Values.Where(p => p.IsModule).Select(p => p.Name)).Order(StringComparer.Ordinal).ToList();
        if (roots.Count < 2)
        {
            return null;
        }

        var isRoot = roots.ToHashSet(StringComparer.Ordinal);
        // What the compiler gets: a reference for the build's order, or to an analyzer, uses nothing of the project.
        var direct = graph.Projects.Values.ToDictionary(p => p.Name, p => p.References.Where(r => !p.BuildOnly.Contains(r)).ToList(), StringComparer.Ordinal);
        var consumers = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        var through = new Dictionary<(string, string), List<string>>();
        var references = new List<(string, string)>();

        // From a module or a host along the references, up to the next module: what is behind that one is its own.
        HashSet<string> Walk(string consumer)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal) { consumer };
            var modules = new HashSet<string>(StringComparer.Ordinal);
            var queue = new Queue<string>([consumer]);
            while (queue.TryDequeue(out var project))
            {
                foreach (var reference in direct.GetValueOrDefault(project) ?? [])
                {
                    if (isRoot.Contains(reference))
                    {
                        modules.Add(reference);
                        continue;
                    }

                    through.GetOrNew((consumer, reference)).Add(project);
                    if (seen.Add(reference))
                    {
                        queue.Enqueue(reference);
                    }
                }
            }

            foreach (var project in seen.Where(p => p != consumer))
            {
                if (!consumers.TryGetValue(project, out var by))
                {
                    consumers[project] = by = new SortedSet<string>(StringComparer.Ordinal);
                }

                by.Add(consumer);
            }

            modules.Remove(consumer);
            return modules;
        }

        foreach (var root in roots)
        {
            references.AddRange(Walk(root).Order(StringComparer.Ordinal).Select(module => (root, module)));
        }

        // A program that is no module and has entries of its own, or loads modules, is a host: what it references itself it uses,
        // past the modules. One entered at Main alone that loads none — a migrator, a seeder — is a tool of theirs, and not another
        // user of what it opens. Neither is a client: it runs elsewhere.
        var clients = inventory.Projects.Where(p => Analyzer.KindOf(inventory, p) == "client").Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        var withEntries = graph.Nodes.Where(n => n.Entry is not (null or "main")).Select(n => n.Project).ToHashSet(StringComparer.Ordinal);
        var hosts = graph.Mains.Keys.Where(p => !isRoot.Contains(p) && !clients.Contains(p) && (withEntries.Contains(p) || Loaded(direct, p, isRoot).Count > 0))
            .Order(StringComparer.Ordinal).ToList();
        foreach (var host in hosts)
        {
            Walk(host);
        }

        var projects = new SortedDictionary<string, ComposedProject>(StringComparer.Ordinal);
        foreach (var project in graph.Projects.Keys)
        {
            List<string> by = consumers.TryGetValue(project, out var users) ? [.. users] : [];
            var modules = by.Count(isRoot.Contains);
            projects[project] = new ComposedProject(
                project,
                isRoot.Contains(project) ? ProjectRole.Module
                    : hosts.Contains(project) ? ProjectRole.Host
                    : modules == 1 && by.Count == 1 ? ProjectRole.Library
                    : modules > 0 ? ProjectRole.Shared
                    : by.Count > 0 ? ProjectRole.Host
                    : ProjectRole.Outside,
                isRoot.Contains(project) || hosts.Contains(project) ? [] : by);
        }

        var running = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var program in graph.Mains.Keys.Where(p => !clients.Contains(p)))
        {
            if (Loaded(direct, program, isRoot) is { Count: > 0 } loaded)
            {
                running[program] = loaded;
            }
        }

        return new ModuleComposition { Modules = roots, Projects = projects, References = references, Hosts = running, Through = through };
    }

    /// <summary>The modules a program can run: all it references, those behind other modules too, itself left out.</summary>
    private static List<string> Loaded(Dictionary<string, List<string>> direct, string program, HashSet<string> roots)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<string>([program]);
        while (stack.TryPop(out var project))
        {
            if (seen.Add(project))
            {
                (direct.GetValueOrDefault(project) ?? []).ForEach(stack.Push);
            }
        }

        return [.. seen.Where(p => p != program && roots.Contains(p)).Order(StringComparer.Ordinal)];
    }

    /// <summary>The module a project is part of; null for a shared library, a host's and what is outside.</summary>
    public string? ModuleOf(string project) => Projects.TryGetValue(project, out var composed)
        ? composed.Role switch { ProjectRole.Module => project, ProjectRole.Library => composed.UsedBy[0], _ => null }
        : null;

    /// <summary>The projects of a module: its own first, then its libraries by name.</summary>
    public List<string> ProjectsOf(string module) => [module, .. LibrariesOf(module)];

    public List<string> LibrariesOf(string module) =>
        [.. Projects.Values.Where(p => p.Role == ProjectRole.Library && p.UsedBy[0] == module).Select(p => p.Name)];

    /// <summary>The module of every node of the graph, by its project: an index of <see cref="Modules"/>, −1 for a node of none.</summary>
    public int[] Assign(CodeGraph graph)
    {
        var index = Modules.Select((name, i) => (name, i)).ToDictionary(x => x.name, x => x.i, StringComparer.Ordinal);
        var byProject = Projects.Keys.ToDictionary(p => p, p => ModuleOf(p) is { } module ? index[module] : -1, StringComparer.Ordinal);
        return [.. graph.Nodes.Select(n => byProject.GetValueOrDefault(n.Project, -1))];
    }
}
