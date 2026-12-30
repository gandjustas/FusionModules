using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FusionModules.Tool;

/// <summary>
/// Two gauges of what a project reference costs, from the work on cost of change rather than on the shape of a graph: the radius of a
/// change over the references between projects (how far a change travels, and how near the tests are — the distance of Memon et al.,
/// "Taming Google-Scale Continuous Testing", ICSE-SEIP 2017) and the use of each reference (how little of a dependency a dependent names —
/// the underused dependency of Vakilian et al., "Automated Decomposition of Build Targets", ICSE 2015, and Morgenthaler et al.,
/// "Searching for Build Debt", 2012). They are shown by <c>evaluate</c> and decide nothing.
/// </summary>
internal static class ReferenceMeasures
{
    /// <summary>The projects the measures are over: those that are read and measured, and not tests; the tests, read for what they reference, apart.</summary>
    private sealed class Projects
    {
        public required List<SourceProject> Measured { get; init; }

        public required List<SourceProject> Tests { get; init; }

        /// <summary>Every project by name, tests too.</summary>
        public required Dictionary<string, SourceProject> ByName { get; init; }

        public required HashSet<string> TestNames { get; init; }

        /// <summary>The direct ProjectReferences among the projects read, by name, that the code can name; a reference to a project not read, or to an analyzer, is no edge.</summary>
        public required Dictionary<string, List<string>> References { get; init; }

        public static Projects Of(Analysis analysis)
        {
            var kinds = analysis.Inventory.Projects.GroupBy(p => p.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Kind, StringComparer.Ordinal);
            var testNames = analysis.TestSources.Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
            foreach (var source in analysis.Sources.Where(s => kinds.GetValueOrDefault(s.Name) == "test"))
            {
                testNames.Add(source.Name);
            }

            var all = analysis.Sources.Concat(analysis.TestSources).GroupBy(s => s.Name, StringComparer.Ordinal).Select(g => g.First()).OrderBy(s => s.Name, StringComparer.Ordinal).ToList();
            var byName = all.ToDictionary(s => s.Name, s => s, StringComparer.Ordinal);
            return new Projects
            {
                Measured = [.. all.Where(s => !testNames.Contains(s.Name))],
                Tests = [.. all.Where(s => testNames.Contains(s.Name))],
                ByName = byName,
                TestNames = testNames,
                // A reference the compilation does not see (an analyzer, ReferenceOutputAssembly=false) is no dependency the code can name: it is no edge.
                References = all.ToDictionary(
                    s => s.Name,
                    s => s.References.Where(r => byName.TryGetValue(r, out var to) && s.Compilation.ReferencedAssemblyNames.Any(a => string.Equals(a.Name, to.Compilation.AssemblyName, StringComparison.Ordinal))).Order(StringComparer.Ordinal).ToList(),
                    StringComparer.Ordinal),
            };
        }
    }

    // ---- The radius of a change ----

    /// <summary>
    /// For each project, the projects that depend on it at distance 1, 2, 3, … (the references taken backwards, the shortest way), and
    /// the test projects that reach it; for the solution, what a change to one project rebuilds, on average and at most.
    /// </summary>
    public static RadiusReport Radius(Analysis analysis)
    {
        var projects = Projects.Of(analysis);
        var dependentsOf = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (user, used) in projects.References.SelectMany(r => r.Value.Select(to => (From: r.Key, To: to))))
        {
            dependentsOf.GetOrNew(used).Add(user);
        }

        // Shortest distance from a project to each that depends on it, by a breadth-first walk of the references taken backwards.
        Dictionary<string, int> Reach(string start, Func<string, bool> through)
        {
            var distance = new Dictionary<string, int>(StringComparer.Ordinal) { [start] = 0 };
            var queue = new Queue<string>([start]);
            while (queue.TryDequeue(out var current))
            {
                foreach (var next in dependentsOf.GetValueOrDefault(current, []).Where(through).Order(StringComparer.Ordinal))
                {
                    if (distance.TryAdd(next, distance[current] + 1))
                    {
                        queue.Enqueue(next);
                    }
                }
            }

            distance.Remove(start);
            return distance;
        }

        static int[] ByDistance(IEnumerable<int> distances)
        {
            var list = distances.ToList();
            var counts = new int[list.Count == 0 ? 0 : list.Max()];
            foreach (var d in list)
            {
                counts[d - 1]++;
            }

            return counts;
        }

        var rows = new List<ProjectRadius>();
        var pooled = new List<int>();
        var nearest = new List<int>();
        foreach (var project in projects.Measured)
        {
            var dependents = Reach(project.Name, name => !projects.TestNames.Contains(name));
            var tests = Reach(project.Name, _ => true).Where(r => projects.TestNames.Contains(r.Key)).Select(r => r.Value).ToList();
            pooled.AddRange(dependents.Values);
            if (tests.Count > 0)
            {
                nearest.Add(tests.Min());
            }

            rows.Add(new ProjectRadius
            {
                Project = project.Name,
                Dependents = [.. ByDistance(dependents.Values)],
                DependentsTotal = dependents.Count,
                Farthest = dependents.Count == 0 ? 0 : dependents.Values.Max(),
                Tests = [.. ByDistance(tests)],
                TestsTotal = tests.Count,
                NearestTest = tests.Count == 0 ? null : tests.Min(),
            });
        }

        rows = [.. rows.OrderByDescending(r => r.DependentsTotal).ThenByDescending(r => r.Farthest).ThenBy(r => r.Project, StringComparer.Ordinal)];
        var count = projects.Measured.Count;
        var largest = rows.FirstOrDefault();
        var mean = count == 0 ? 0 : rows.Average(r => r.DependentsTotal);
        return new RadiusReport
        {
            Totals = new RadiusTotals
            {
                Projects = count,
                References = projects.Measured.Sum(p => projects.References[p.Name].Count(r => !projects.TestNames.Contains(r))),
                Depth = Depth(projects),
                MeanRadius = mean,
                MeanRadiusShare = count > 1 ? mean / (count - 1) : null,
                LargestRadius = largest?.DependentsTotal ?? 0,
                LargestRadiusProject = largest is { DependentsTotal: > 0 } ? largest.Project : null,
                MedianDistance = pooled.Median(),
                LargestDistance = pooled.Count == 0 ? 0 : pooled.Max(),
                TestProjects = projects.Tests.Count,
                WithoutTests = rows.Count(r => r.TestsTotal == 0),
                MedianNearestTest = nearest.Median(),
            },
            Projects = rows,
        };
    }

    /// <summary>The longest chain of references among the projects, in references; a cycle, which a build does not allow, is cut where it closes.</summary>
    private static int Depth(Projects projects)
    {
        var memo = new Dictionary<string, int>(StringComparer.Ordinal);
        var open = new HashSet<string>(StringComparer.Ordinal);
        int Of(string name)
        {
            if (memo.TryGetValue(name, out var known))
            {
                return known;
            }

            if (!open.Add(name))
            {
                return 0;
            }

            var depth = 0;
            foreach (var next in projects.References[name].Where(r => !projects.TestNames.Contains(r)))
            {
                depth = Math.Max(depth, 1 + Of(next));
            }

            open.Remove(name);
            return memo[name] = depth;
        }

        return projects.Measured.Count == 0 ? 0 : projects.Measured.Max(p => Of(p.Name));
    }

    // ---- The use of each reference ----

    /// <summary>Whether the author's code goes through the assemblies of the program: those loaded, those referenced, the files beside it.</summary>
    private static bool LooksThroughAssemblies(SourceProject project) =>
        project.Files.Where(f => !f.Value.Generated).Any(f => f.Key.GetRoot().DescendantTokens().Any(token => token.ValueText
            is "GetAssemblies" or "GetReferencedAssemblies" or "DependencyContext" or "LoadFrom" or "LoadFromAssemblyPath" or "LoadFromAssemblyName" or "*.dll"));

    /// <summary>The types the compilation declares in its source, nested ones too.</summary>
    internal static IEnumerable<INamedTypeSymbol> DeclaredTypes(Compilation compilation) =>
        compilation.GetSymbolsWithName(_ => true, SymbolFilter.Type).OfType<INamedTypeSymbol>();

    /// <summary>
    /// For each type the project declares in source: the types its declaration names — its base type, its interfaces and the
    /// attributes on it, and with <paramref name="typeArguments"/> the type arguments of each of those too. What no member's use says.
    /// </summary>
    public static IEnumerable<(INamedTypeSymbol Type, List<INamedTypeSymbol> Names)> DeclarationNames(Compilation compilation, bool typeArguments)
    {
        void Collect(ITypeSymbol? type, List<INamedTypeSymbol> into)
        {
            if (type is not INamedTypeSymbol named)
            {
                return;
            }

            into.Add(named);
            if (typeArguments)
            {
                foreach (var argument in named.TypeArguments)
                {
                    Collect(argument, into);
                }
            }
        }

        foreach (var type in DeclaredTypes(compilation).Where(t => !t.IsImplicitlyDeclared && t.Locations.Any(l => l.IsInSource) && !CodeFacts.IsExcluded(t)))
        {
            var names = new List<INamedTypeSymbol>();
            Collect(type.BaseType, names);
            foreach (var contract in type.Interfaces)
            {
                Collect(contract, names);
            }

            foreach (var attribute in type.GetAttributes())
            {
                Collect(attribute.AttributeClass, names);
            }

            yield return (type, names);
        }
    }

    /// <summary>
    /// The top-level types of other assemblies that the project's whole source names, by assembly: what dotnet ef and the generators wrote too,
    /// which the graph leaves out. A migrations project names the contexts in nothing else ([DbContext(typeof(OrdersContext))]), and
    /// "names no type, remove the reference" was the report's first step for one that does not compile without it. A using alone is no use.
    /// </summary>
    internal static Dictionary<string, HashSet<string>> NamedInSource(Compilation compilation)
    {
        var named = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var tree in compilation.SyntaxTrees)
        {
            var model = compilation.GetSemanticModel(tree);
            foreach (var used in tree.GetRoot().DescendantNodes(node => node is not UsingDirectiveSyntax && CodeFacts.IsRead(node)).SelectMany(node => Used(node, model)))
            {
                var type = used;
                while (type?.ContainingType is { } outer)
                {
                    type = outer;
                }

                if (type?.ContainingAssembly is { } assembly && !SymbolEqualityComparer.Default.Equals(assembly, compilation.Assembly))
                {
                    named.GetOrNew(assembly.Name).Add(type.Name);
                }
            }
        }

        return named;

        static IEnumerable<INamedTypeSymbol?> Used(SyntaxNode node, SemanticModel model)
        {
            switch (node)
            {
                case SimpleNameSyntax name:
                    var info = model.GetSymbolInfo(name);
                    var symbol = info.Symbol ?? info.CandidateSymbols.FirstOrDefault();
                    return [symbol as INamedTypeSymbol ?? symbol?.ContainingType];
                case MethodDeclarationSyntax method when !CodeFacts.IsRead(method):
                    return CodeFacts.TypesOfModel(method, model);
                default:
                    return [];
            }
        }
    }

    /// <summary>
    /// For each reference A → B between projects, how many of the types of B that A can see it names; for each project, how many of the
    /// types it shows no other project names. A type is a top-level type; what names it is what the walk reads (the links of the code graph).
    /// </summary>
    public static UnderusedReport Underused(Analysis analysis, double threshold)
    {
        var projects = Projects.Of(analysis);
        var graph = analysis.Graph;

        // Which projects name each top-level type from outside its own project.
        var namedBy = new Dictionary<int, HashSet<string>>();
        void Name(int user, int used)
        {
            var (from, to) = (graph[user], graph[used]);
            if (from.Project != to.Project)
            {
                namedBy.GetOrNew(to.Top).Add(from.Project);
            }
        }

        foreach (var (from, to) in graph.Links.Keys)
        {
            Name(from, to);
        }

        foreach (var (member, implementations) in graph.Implementations)
        {
            foreach (var (_, type) in implementations)
            {
                Name(type, member);
            }
        }

        // What the declarations name, which no member's use says: a type's base type and interfaces, and the attributes on it and on the assembly.
        foreach (var project in projects.Measured)
        {
            void Names(IEnumerable<INamedTypeSymbol> named)
            {
                foreach (var type in named)
                {
                    if (graph.Find(CodeFacts.Id(type.OriginalDefinition)) is { } node && graph[node].Project != project.Name)
                    {
                        namedBy.GetOrNew(graph[node].Top).Add(project.Name);
                    }
                }
            }

            Names(project.Compilation.Assembly.GetAttributes().Select(a => a.AttributeClass).OfType<INamedTypeSymbol>());
            foreach (var (_, names) in DeclarationNames(project.Compilation, typeArguments: false))
            {
                Names(names);
            }
        }

        // What each project shows: its public top-level types, and the internal ones.
        var shown = new Dictionary<string, (HashSet<int> Public, HashSet<int> Internal, HashSet<string> Friends)>(StringComparer.Ordinal);
        foreach (var project in projects.Measured)
        {
            var (publicTypes, internalTypes) = (new HashSet<int>(), new HashSet<int>());
            foreach (var type in DeclaredTypes(project.Compilation).Where(t => t.ContainingType is null))
            {
                if (graph.Find(CodeFacts.Id(type.OriginalDefinition)) is { } node && graph[node].Top == node && graph[node].Project == project.Name)
                {
                    (type.DeclaredAccessibility == Accessibility.Public ? publicTypes : internalTypes).Add(node);
                }
            }

            var friends = project.Compilation.Assembly.GetAttributes()
                .Where(a => a.AttributeClass?.Name == "InternalsVisibleToAttribute" && a.ConstructorArguments.Length > 0)
                .Select(a => a.ConstructorArguments[0].Value as string)
                .OfType<string>()
                .Select(f => f.Split(',')[0].Trim())
                .ToHashSet(StringComparer.Ordinal);
            shown[project.Name] = (publicTypes, internalTypes, friends);
        }

        var measured = projects.Measured.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        var usedProjects = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var (top, users) in namedBy)
        {
            foreach (var user in users)
            {
                usedProjects.GetOrNew(user).Add(graph[top].Project);
            }
        }

        HashSet<string> Closure(IEnumerable<string> start, HashSet<(string From, string To)>? without = null)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var stack = new Stack<string>(start);
            while (stack.TryPop(out var current))
            {
                if (seen.Add(current))
                {
                    foreach (var next in projects.References.GetValueOrDefault(current, []).Where(next => without?.Contains((current, next)) != true))
                    {
                        stack.Push(next);
                    }
                }
            }

            return seen;
        }

        // What a program finds at run time among the assemblies beside it, and no code names: controllers, which MVC takes from every assembly
        // referenced, and whatever a program that goes through its assemblies looks for (a modular monolith's IModule: Confab, Inflow).
        var withEntries = graph.Nodes.Where(n => n.Entry is not null).Select(n => n.Project).ToHashSet(StringComparer.Ordinal);
        var scanning = projects.Measured.Where(p => LooksThroughAssemblies(p)).Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        var outputs = graph.Mains.Keys.Where(measured.Contains).ToDictionary(p => p, p => Closure([p]), StringComparer.Ordinal);

        // The reference alone puts the project in the output of a program, and there it is found: without it the program loses what it does.
        bool Loaded(string from, string to) =>
            outputs.Any(output => output.Value.Contains(from) && output.Value.Contains(to) && Lost(output.Key, output.Value, from, to) is { Count: > 0 } lost
                && (output.Value.Overlaps(scanning) || lost.Overlaps(withEntries)));

        HashSet<string> Lost(string program, HashSet<string> output, string from, string to)
        {
            var left = new HashSet<string>(StringComparer.Ordinal);
            var stack = new Stack<string>([program]);
            while (stack.TryPop(out var current))
            {
                if (left.Add(current))
                {
                    foreach (var next in projects.References.GetValueOrDefault(current, []).Where(next => current != from || next != to))
                    {
                        stack.Push(next);
                    }
                }
            }

            return left.Contains(to) ? new HashSet<string>(StringComparer.Ordinal) : output.Except(left, StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
        }

        // Only of the projects with a reference the graph finds no use of: each is bound whole.
        bool Unnamed(string from, string to) => !(usedProjects.TryGetValue(from, out var uses) && uses.Contains(to));
        var inSource = projects.Measured
            .Where(p => projects.References[p.Name].Any(to => measured.Contains(to) && Unnamed(p.Name, to)))
            .AsParallel()
            .Select(p => (p.Name, Named: NamedInSource(p.Compilation)))
            .ToDictionary(p => p.Name, p => p.Named, StringComparer.Ordinal);
        // What the report calls unused it asks to remove, all of it: each is compiled without, along with those before it.
        var files = analysis.Inventory.Projects.GroupBy(p => p.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        string PathOf(string project) => files.TryGetValue(project, out var file) ? Path.Combine(analysis.Inventory.Root, file.Path) : project;
        var removed = new HashSet<(string From, string To)>();
        var proofs = projects.Measured.ToDictionary(p => p.Name, p => new WithoutReferences(
            p.Compilation, files.GetValueOrDefault(p.Name)?.ProjectAssetsFile is { Length: > 0 } assets ? assets : Path.Combine(p.Directory, "obj", "project.assets.json")), StringComparer.Ordinal);
        var closures = projects.Measured.ToDictionary(p => p.Name, p => Closure([p.Name]), StringComparer.Ordinal);

        // The project itself, and each that references it: what a reference brings in reaches those too (starterkit's Shared → Core, whose types Identity.Contracts names).
        bool CompilesWithout(string from, string to)
        {
            var cut = new HashSet<(string From, string To)>(removed) { (from, to) };
            var paths = cut.Select(edge => (PathOf(edge.From), PathOf(edge.To))).ToList();
            return projects.Measured.Where(p => closures[p.Name].Contains(from)).All(p =>
            {
                var left = Closure([p.Name], cut);
                return proofs[p.Name].Compile(closures[p.Name].Where(r => !left.Contains(r)).Select(r => projects.ByName[r].Compilation.AssemblyName ?? r), paths);
            });
        }

        var none = new HashSet<string>(StringComparer.Ordinal);
        HashSet<string> InSource(string from, string to) =>
            inSource.TryGetValue(from, out var assemblies) && assemblies.TryGetValue(projects.ByName[to].Compilation.AssemblyName ?? to, out var types) ? types : none;

        var rows = new List<ReferenceUse>();
        foreach (var from in projects.Measured)
        {
            foreach (var to in projects.References[from.Name].Where(measured.Contains))
            {
                var (publicTypes, internalTypes, friends) = shown[to];
                var assembly = from.Compilation.AssemblyName ?? from.AssemblyName;
                var sees = friends.Contains(from.AssemblyName) || friends.Contains(assembly);
                var used = publicTypes.Concat(internalTypes).Where(t => namedBy.GetValueOrDefault(t)?.Contains(from.Name) == true).ToHashSet();
                var visible = new HashSet<int>(publicTypes);
                if (sees)
                {
                    visible.UnionWith(internalTypes);
                }

                visible.UnionWith(used);
                var status = "used";
                var outsideTheGraph = used.Count == 0 ? InSource(from.Name, to) : none;
                var count = used.Count + outsideTheGraph.Count;
                if (count == 0)
                {
                    var fromModule = analysis.Graph.Projects.TryGetValue(from.Name, out var a) && a.IsModule;
                    var toModule = analysis.Graph.Projects.TryGetValue(to, out var b) && b.IsModule;
                    if (toModule && !fromModule)
                    {
                        // A host references the modules it composes and never names their types (MOD0004): the reference copies the assembly.
                        status = "module";
                    }
                    else
                    {
                        // Needed only for what it brings in: A names a project that it reaches through this reference alone.
                        var others = Closure(projects.References[from.Name].Where(r => r != to && !removed.Contains((from.Name, r))), removed);
                        var through = Closure([to]);
                        var needed = through.Any(c => c != to && measured.Contains(c) && !others.Contains(c) && (!Unnamed(from.Name, c) || InSource(from.Name, c).Count > 0));
                        status = needed ? "transitive"
                            : Loaded(from.Name, to) ? "loaded"
                            : CompilesWithout(from.Name, to) ? "unused"
                            : "transitive";
                        if (status == "unused")
                        {
                            removed.Add((from.Name, to));
                        }
                    }
                }

                rows.Add(new ReferenceUse
                {
                    From = from.Name,
                    To = to,
                    Used = count,
                    Visible = Math.Max(visible.Count, count),
                    Share = visible.Count == 0 && count == 0 ? null : (double)count / Math.Max(visible.Count, count),
                    InternalsVisible = sees,
                    Status = status,
                    Pattern = status == "unused" ? ProjectReferences.PatternOf(PathOf(from.Name), PathOf(to)) : null,
                    UsedTypes = count is > 0 and <= 3 ? [.. used.Select(t => graph[t].Name).Concat(outsideTheGraph).Order(StringComparer.Ordinal)] : null,
                    Wiring = used.Count > 0 && used.All(t => graph[t].IsStatic) ? true : null,
                });
            }
        }

        rows = [.. rows
            .OrderBy(r => r.Status == "module" ? 1 : 0)
            .ThenBy(r => r.Share ?? 2)
            .ThenByDescending(r => r.Visible)
            .ThenBy(r => r.From, StringComparer.Ordinal)
            .ThenBy(r => r.To, StringComparer.Ordinal)];

        var counted = rows.Where(r => r.Status != "module" && r.Share is not null).ToList();
        var exposure = new List<TypeExposure>();
        foreach (var project in projects.Measured)
        {
            var (publicTypes, internalTypes, friends) = shown[project.Name];
            var dependents = projects.Measured.Where(m => m.Name != project.Name && projects.References[m.Name].Contains(project.Name)).ToList();
            var visible = new HashSet<int>(publicTypes);
            foreach (var dependent in dependents.Where(d => friends.Contains(d.AssemblyName) || friends.Contains(d.Compilation.AssemblyName ?? d.AssemblyName)))
            {
                visible.UnionWith(internalTypes);
            }

            if (visible.Count > 0 && dependents.Count > 0)
            {
                var unnamed = visible.Count(t => !(namedBy.GetValueOrDefault(t)?.Any(user => measured.Contains(user)) ?? false));
                exposure.Add(new TypeExposure { Project = project.Name, Visible = visible.Count, Unnamed = unnamed, Share = (double)unnamed / visible.Count });
            }
        }

        return new UnderusedReport
        {
            Totals = new UsageTotals
            {
                Threshold = threshold,
                References = rows.Count,
                MedianShare = counted.Select(r => r.Share!.Value).Median(),
                Below = counted.Count(r => r.Share < threshold),
                Unused = rows.Count(r => r.Status == "unused"),
                TransitiveOnly = rows.Count(r => r.Status == "transitive"),
                ByDesign = rows.Count(r => r.Status == "module"),
                Loaded = rows.Count(r => r.Status == "loaded"),
                NoVisibleTypes = rows.Count(r => r.Status != "module" && r.Share is null),
            },
            References = rows,
            Exposure = [.. exposure.OrderByDescending(e => e.Unnamed).ThenByDescending(e => e.Share).ThenBy(e => e.Project, StringComparer.Ordinal)],
            Shared = [.. namedBy
                .Select(n => (Top: n.Key, Users: n.Value.Where(u => measured.Contains(u)).Order(StringComparer.Ordinal).ToList()))
                .Where(n => n.Users.Count >= 3 && measured.Contains(graph[n.Top].Project) && !graph[n.Top].Generated)
                .OrderByDescending(n => n.Users.Count).ThenBy(n => graph[n.Top].Name, StringComparer.Ordinal)
                .Take(10)
                .Select(n => new SharedType { Type = graph[n.Top].Name, Project = graph[n.Top].Project, File = graph[n.Top].File, NamedBy = n.Users, Static = graph[n.Top].IsStatic })],
        };
    }
}
