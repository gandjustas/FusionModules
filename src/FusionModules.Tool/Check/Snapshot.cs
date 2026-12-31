namespace FusionModules.Tool.Check;

/// <summary>The modules of one level, their dependencies with the places that make them, and the level's measures.</summary>
internal sealed class Snapshot
{
    public required string Level { get; init; }

    public required List<string> Modules { get; init; }

    public required Dictionary<(string From, string To), long> Links { get; init; }

    public required Dictionary<(string From, string To), List<(long Weight, CodePlace Place)>> Places { get; init; }

    public required CheckMeasures Measures { get; init; }

    /// <summary>At the level 'modules': who uses each library, and where the project files say so; null at any other.</summary>
    public SnapshotLibraries? Libraries { get; init; }

    /// <summary>The level's names in the cycles, as sets.</summary>
    public List<List<string>> Cycles => CyclesOf(Modules, CycleKeys);

    /// <summary>The dependencies inside a cycle: from and to in one strongly connected component.</summary>
    public HashSet<(string From, string To)> CyclicLinks => CyclicOf(Modules, CycleKeys);

    /// <summary>The dependencies a cycle may be of, where they are not all: what a generator alone wrote is in none.</summary>
    public HashSet<(string From, string To)>? Authored { get; init; }

    private IEnumerable<(string From, string To)> CycleKeys => Authored ?? (IEnumerable<(string From, string To)>)Links.Keys;

    /// <summary>The level asked for: projects, folders (the first folder level), or a level's own name.</summary>
    public static (string Name, List<int> Modules) LevelOf(Analysis analysis, string level)
    {
        var found = analysis.Levels.FirstOrDefault(l => string.Equals(l.Level, level, StringComparison.OrdinalIgnoreCase));
        if (found.Modules is null && level == "folders")
        {
            found = FoldersOf(analysis) is { } folders
                ? analysis.Levels.First(l => l.Level == folders)
                : throw new CheckInputException("There is no level 'folders': the code is all at the top of its projects, in no folder. --level projects compares the projects; " +
                                                $"a new dependency between them fails where .fusionmodules/{Checker.ConfigFile} forbids it.");
        }

        return found.Modules is null
            ? throw new CheckInputException($"There is no level '{level}': the solution has {string.Join(", ", analysis.Levels.Select(l => l.Level))}.")
            : (found.Level, found.Modules);
    }

    /// <summary>The name of the first level of folders; null where no project has its code in folders.</summary>
    public static string? FoldersOf(Analysis analysis) => analysis.Levels.Select(l => l.Level).FirstOrDefault(name => name.StartsWith("folders", StringComparison.Ordinal));

    /// <summary>The level whose modules are the ones the code has: a ModuleBase and the libraries only it uses.</summary>
    public const string ModulesLevel = "modules";

    /// <summary>The level of a baseline nobody named one for: the solution's modules, where it has two or more; its projects otherwise.</summary>
    public static string DefaultLevel(Analysis analysis) => analysis.Composition is null ? "projects" : ModulesLevel;

    public static Snapshot Of(Analysis analysis, string level, double? propagationCost)
    {
        if (level == "declared")
        {
            return Declared(analysis, propagationCost);
        }

        if (level == ModulesLevel)
        {
            return Composed(analysis, propagationCost);
        }

        var (name, modules) = LevelOf(analysis, level);
        var forest = analysis.Forest;
        var byLeaf = forest.ModuleOfLeaf(modules);
        var links = Cuts.ModuleLinks(forest, modules, byLeaf);
        var profile = Cuts.Profile(forest, analysis.Cohesion, modules, links);
        var moduleOf = Footprints.ModuleOfNodes(analysis.Graph, forest, byLeaf);
        var root = Markers.Base(analysis.Inventory.Root);
        var directories = analysis.Inventory.Projects
            .GroupBy(p => p.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => Path.GetDirectoryName(Path.Combine(analysis.Inventory.Root, g.First().Path)) ?? analysis.Inventory.Root, StringComparer.Ordinal);

        string Name(int node) => forest.Nodes[node].Path;
        var places = new Dictionary<(string, string), List<(long, CodePlace)>>();
        foreach (var (pair, list) in CycleLinks.Places(analysis.Graph, analysis.Reach, node => moduleOf[node]))
        {
            places[(Name(pair.From), Name(pair.To))] = [.. list.Select(p => (p.Weight, PlaceOf(p.Place, directories, root)))];
        }

        return new Snapshot
        {
            Level = name,
            Modules = [.. modules.Select(Name).Order(StringComparer.Ordinal)],
            Links = links.ToDictionary(l => (Name(l.Key.From), Name(l.Key.To)), l => l.Value),
            Places = places,
            Authored = [.. forest.Authored(links).Keys.Select(l => (Name(l.From), Name(l.To)))],
            Measures = new CheckMeasures
            {
                Modules = modules.Count,
                Dependencies = links.Count,
                Cycles = profile.Cycles,
                Coupling = Math.Round(profile.Coupling, 6),
                CohesiveLinks = Math.Round(profile.CohesiveLinks, 6),
                PropagationCost = propagationCost is { } cost ? Math.Round(cost, 6) : null,
            },
        };
    }

    /// <summary>
    /// The modules .fusionmodules/boundaries.json declares: a type is its declared module's by its namespace or project; a
    /// type of a shared project, or one no declaration covers, is no module's, and its links are not counted.
    /// </summary>
    private static Snapshot Declared(Analysis analysis, double? propagationCost)
    {
        if (analysis.Boundaries is not { } boundaries)
        {
            throw new CheckInputException("The level 'declared' takes the modules .fusionmodules/boundaries.json declares: there is no such file beside the solution (or give --boundaries <file>).");
        }

        return Placed(analysis, "declared", boundaries.Names, analysis.DeclaredOf, propagationCost, libraries: null);
    }

    /// <summary>
    /// The solution's modules, each with its libraries. A link to a shared library is one to no module: it is not a dependency between
    /// two, and who uses each library is compared apart. So are a host's: the analyzers keep it off the modules' types.
    /// </summary>
    private static Snapshot Composed(Analysis analysis, double? propagationCost)
    {
        if (analysis.Composition is not { } composition)
        {
            throw new CheckInputException("The level 'modules' is over the solution's modules, and fewer than two of the projects read have a ModuleBase. Give another level: baseline create --level projects.");
        }

        return Placed(analysis, ModulesLevel, composition.Modules, composition.Assign(analysis.Graph), propagationCost, SnapshotLibraries.Of(analysis, composition));
    }

    private static Snapshot Placed(Analysis analysis, string level, List<string> names, int[] declared, double? propagationCost, SnapshotLibraries? libraries)
    {
        var links = new Dictionary<(string, string), long>();
        long inside = 0, between = 0;
        foreach (var ((from, to), count) in analysis.Reach.Links)
        {
            var (a, b) = (declared[from], declared[to]);
            if (a < 0 || b < 0)
            {
                continue;
            }

            if (a == b)
            {
                inside += count;
            }
            else
            {
                between += count;
                links.AddTo((names[a], names[b]), count);
            }
        }

        var root = Markers.Base(analysis.Inventory.Root);
        var directories = analysis.Inventory.Projects
            .GroupBy(p => p.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => Path.GetDirectoryName(Path.Combine(analysis.Inventory.Root, g.First().Path)) ?? analysis.Inventory.Root, StringComparer.Ordinal);
        var places = new Dictionary<(string, string), List<(long, CodePlace)>>();
        foreach (var (pair, list) in CycleLinks.Places(analysis.Graph, analysis.Reach, node => declared[node] >= 0 ? declared[node] : -1))
        {
            places[(names[pair.From], names[pair.To])] = [.. list.Select(p => (p.Weight, PlaceOf(p.Place, directories, root)))];
        }

        var total = inside + between;
        return new Snapshot
        {
            Level = level,
            Libraries = libraries,
            Modules = [.. names.Order(StringComparer.Ordinal)],
            Links = links,
            Places = places,
            Measures = new CheckMeasures
            {
                Modules = names.Count,
                Dependencies = links.Count,
                Cycles = CyclesOf(names, links.Keys).Count,
                Coupling = total == 0 ? 0 : Math.Round((double)between / total, 6),
                CohesiveLinks = total == 0 ? 0 : Math.Round((double)inside / total, 6),
                PropagationCost = propagationCost is { } cost ? Math.Round(cost, 6) : null,
            },
        };
    }

    /// <summary>"Project/Folder/File.cs:12" as CycleLinks writes a place: the file under the project's directory, from the repository's root.</summary>
    internal static CodePlace PlaceOf(string place, IReadOnlyDictionary<string, string> directories, string root)
    {
        var colon = place.LastIndexOf(':');
        var path = colon > 0 ? place[..colon] : place;
        var line = colon > 0 && int.TryParse(place[(colon + 1)..], System.Globalization.CultureInfo.InvariantCulture, out var number) ? number : 0;
        var slash = path.IndexOf('/', StringComparison.Ordinal);
        var file = slash > 0 && directories.TryGetValue(path[..slash], out var directory)
            ? Path.GetRelativePath(root, Path.Combine(directory, path[(slash + 1)..]))
            : path;
        return new CodePlace { File = file.Replace('\\', '/'), Line = line };
    }

    public BaselineDocument Baseline(string tool, string? commit, string inventory) => new()
    {
        Tool = tool,
        Commit = commit,
        Level = Level,
        Inventory = inventory,
        Modules = Modules,
        Libraries = Libraries is null ? null : [.. Libraries.UsedBy.Select(l => new BaselineLibrary { Name = l.Key, UsedBy = [.. l.Value] })],
        Dependencies = [.. Links.OrderBy(l => l.Key.From, StringComparer.Ordinal).ThenBy(l => l.Key.To, StringComparer.Ordinal)
            .Select(l => new BaselineDependency { From = l.Key.From, To = l.Key.To, Links = l.Value })],
        Cycles = Cycles,
        Measures = Measures,
    };

    internal static List<List<string>> CyclesOf(IReadOnlyList<string> modules, IEnumerable<(string From, string To)> links)
    {
        var (names, component) = Components(modules, links);
        return [.. names.Select((n, i) => (Name: n, Component: component[i]))
            .GroupBy(x => x.Component).Where(g => g.Count() > 1)
            .Select(g => g.Select(x => x.Name).Order(StringComparer.Ordinal).ToList())
            .OrderBy(c => c[0], StringComparer.Ordinal)];
    }

    internal static HashSet<(string From, string To)> CyclicOf(IReadOnlyList<string> modules, IEnumerable<(string From, string To)> links)
    {
        var list = links.ToList();
        var (names, component) = Components(modules, list);
        var index = names.Select((n, i) => (n, i)).ToDictionary(x => x.n, x => x.i, StringComparer.Ordinal);
        return [.. list.Where(l => l.From != l.To && component[index[l.From]] == component[index[l.To]])];
    }

    private static (List<string> Names, int[] Component) Components(IReadOnlyList<string> modules, IEnumerable<(string From, string To)> links)
    {
        var list = links.ToList();
        var names = modules.Concat(list.SelectMany(l => new[] { l.From, l.To })).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var index = names.Select((n, i) => (n, i)).ToDictionary(x => x.n, x => x.i, StringComparer.Ordinal);
        return (names, FusionModules.Tool.Components.Of(names.Count, list.Where(l => l.From != l.To).Select(l => (index[l.From], index[l.To]))));
    }
}

/// <summary>Who uses each library of the solution, by the project references, and the place that says so.</summary>
internal sealed class SnapshotLibraries
{
    /// <summary>The modules and hosts that use a library, themselves or through others; a module that is used is no library.</summary>
    public required SortedDictionary<string, List<string>> UsedBy { get; init; }

    /// <summary>(user, library): the user's projects that name the library in their project files, each with the line.</summary>
    public required IReadOnlyDictionary<(string User, string Library), List<(string Project, CodePlace Place)>> Through { get; init; }

    /// <summary>What a user's own code names of these libraries: read when a change asks, for most never are.</summary>
    public required Func<string, IReadOnlyCollection<string>, List<LibraryTypeUse>> UsesOf { get; init; }

    private static List<LibraryTypeUse> Uses(CodeGraph graph, ModuleComposition composition, Func<string, CodePlace> placeOf, string user, IReadOnlyCollection<string> libraries)
    {
        var projects = composition.Projects.Values
            .Where(p => p.Name == user || (p.Role is ProjectRole.Library or ProjectRole.Host && p.UsedBy.Contains(user)))
            .Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        return [.. graph.Links.Where(l => libraries.Contains(graph[l.Key.To].Project, StringComparer.Ordinal) && projects.Contains(graph[l.Key.From].Project))
            .GroupBy(l => graph[l.Key.To].Top)
            .Select(g => new LibraryTypeUse
            {
                Type = graph[g.Key].Name,
                Links = g.Sum(l => (long)l.Value),
                Members = [.. g.Where(l => graph[l.Key.To].Kind is not (NodeKind.Type or NodeKind.Constructor)).GroupBy(l => graph[l.Key.To].Member, StringComparer.Ordinal)
                    .OrderByDescending(m => m.Sum(l => l.Value)).ThenBy(m => m.Key, StringComparer.Ordinal).Select(m => m.Key).Take(MostUses)],
                Places = [.. g.SelectMany(l => (graph.Sites.GetValueOrDefault(l.Key) ?? []).Where(line => line > 0).Select(line => CycleLinks.Place(graph, l.Key.From, line)))
                    .Distinct(StringComparer.Ordinal).Select(placeOf).OrderBy(p => p.File, StringComparer.Ordinal).ThenBy(p => p.Line).Take(MostUses)],
            })
            .OrderByDescending(u => u.Links).ThenBy(u => u.Type, StringComparer.Ordinal)];
    }

    private const int MostUses = 5;

    public static SnapshotLibraries Of(Analysis analysis, ModuleComposition composition)
    {
        var root = Markers.Base(analysis.Inventory.Root);
        var files = analysis.Inventory.Projects.GroupBy(p => p.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => Path.GetFullPath(Path.Combine(analysis.Inventory.Root, g.First().Path)), StringComparer.Ordinal);
        var directories = files.ToDictionary(f => f.Key, f => Path.GetDirectoryName(f.Value)!, StringComparer.Ordinal);
        var lines = new Dictionary<string, string[]>(StringComparer.Ordinal);
        CodePlace At(string project, string library)
        {
            if (!files.TryGetValue(project, out var file))
            {
                return new CodePlace { File = project, Line = 1 };
            }

            if (!lines.TryGetValue(project, out var text))
            {
                lines[project] = text = File.Exists(file) ? File.ReadAllLines(file) : [];
            }

            // A reference from a Directory.Build.props is not in the project's file: its first line, then.
            var name = files.TryGetValue(library, out var other) ? Path.GetFileName(other) : library;
            var line = Array.FindIndex(text, l => l.Contains(name, StringComparison.OrdinalIgnoreCase));
            return new CodePlace { File = Path.GetRelativePath(root, file).Replace('\\', '/'), Line = Math.Max(0, line) + 1 };
        }

        return new SnapshotLibraries
        {
            UsedBy = new SortedDictionary<string, List<string>>(composition.Projects.Values.Where(p => p.UsedBy.Count > 0).ToDictionary(p => p.Name, p => p.UsedBy, StringComparer.Ordinal), StringComparer.Ordinal),
            UsesOf = (user, libraries) => Uses(analysis.Graph, composition, place => Snapshot.PlaceOf(place, directories, root), user, libraries),
            Through = composition.Through.ToDictionary(t => t.Key, t => t.Value.Select(project => (project, At(project, t.Key.Library))).ToList()),
        };
    }
}

/// <summary>A configuration or a baseline that cannot be used: exit 4, before or instead of the analysis.</summary>
internal sealed class CheckInputException(string message) : Exception(message);
