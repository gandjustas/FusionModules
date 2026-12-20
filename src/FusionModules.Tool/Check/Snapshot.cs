namespace FusionModules.Tool.Check;

/// <summary>The modules of one level, their dependencies with the places that make them, and the level's measures.</summary>
internal sealed class Snapshot
{
    public required string Level { get; init; }

    public required List<string> Modules { get; init; }

    public required Dictionary<(string From, string To), long> Links { get; init; }

    public required Dictionary<(string From, string To), List<(long Weight, CodePlace Place)>> Places { get; init; }

    public required CheckMeasures Measures { get; init; }

    /// <summary>The level's names in the cycles, as sets.</summary>
    public List<List<string>> Cycles => CyclesOf(Modules, Links.Keys);

    /// <summary>The dependencies inside a cycle: from and to in one strongly connected component.</summary>
    public HashSet<(string From, string To)> CyclicLinks => CyclicOf(Modules, Links.Keys);

    /// <summary>The level asked for: projects, folders (the first folder level), or a level's own name.</summary>
    public static (string Name, List<int> Modules) LevelOf(Analysis analysis, string level)
    {
        var found = analysis.Levels.FirstOrDefault(l => string.Equals(l.Level, level, StringComparison.OrdinalIgnoreCase));
        if (found.Modules is null && level == "folders")
        {
            found = analysis.Levels.FirstOrDefault(l => l.Level.StartsWith("folders", StringComparison.Ordinal));
        }

        return found.Modules is null
            ? throw new CheckInputException($"There is no level '{level}': the solution has {string.Join(", ", analysis.Levels.Select(l => l.Level))}.")
            : (found.Level, found.Modules);
    }

    public static Snapshot Of(Analysis analysis, string level, double? propagationCost)
    {
        if (level == "declared")
        {
            return Declared(analysis, propagationCost);
        }

        var (name, modules) = LevelOf(analysis, level);
        var forest = analysis.Forest;
        var byLeaf = forest.ModuleOfLeaf(modules);
        var links = Cuts.ModuleLinks(forest, modules, byLeaf);
        var profile = Cuts.Profile(forest, analysis.Cohesion, modules, links);
        var moduleOf = Footprints.ModuleOfNodes(analysis.Graph, forest, byLeaf);
        var root = RepositoryRoot(analysis.Inventory.Root);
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

        var names = boundaries.Names;
        var declared = analysis.DeclaredOf;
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

        var root = RepositoryRoot(analysis.Inventory.Root);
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
            Level = "declared",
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

    /// <summary>The nearest directory up from the solution's with a .git: where a pull request's paths start. The solution's own outside a repository.</summary>
    internal static string RepositoryRoot(string start)
    {
        for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, ".git")) || File.Exists(Path.Combine(directory.FullName, ".git")))
            {
                return directory.FullName;
            }
        }

        return start;
    }

    public BaselineDocument Baseline(string tool, string? commit, string inventory) => new()
    {
        Tool = tool,
        Commit = commit,
        Level = Level,
        Inventory = inventory,
        Modules = Modules,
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

/// <summary>A configuration or a baseline that cannot be used: exit 4, before or instead of the analysis.</summary>
internal sealed class CheckInputException(string message) : Exception(message);
