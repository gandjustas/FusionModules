using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FusionModules.Tool;

/// <summary>
/// The radius of a change and the width of the contract over the modules of a level of the tree — the nodes a cut is made of, not the
/// projects — with the edges the cut is built on (the links between types the entries reach) and what the declarations name: a type's
/// base type, its interfaces, the attributes on it. The same two ideas as the project measures of <see cref="ReferenceMeasures"/>, over
/// whichever nodes the level has. Shown, and nothing decides by it.
/// </summary>
internal static class CutMeasures
{
    public static ModuleMeasuresReport? Of(Analysis analysis)
    {
        var forest = analysis.Forest;
        if (forest.Projects.Count == 0)
        {
            return null;
        }

        var (pairs, tests) = Namings(analysis);
        var report = new ModuleMeasuresReport();
        foreach (var (name, modules) in analysis.Levels)
        {
            report.Levels.Add(Level(analysis, name, modules, pairs, tests, null, null));
        }

        var rows = new List<ModuleRow>();
        var edges = new List<ContractEdge>();
        var cut = analysis.Cut.Count == 0 ? null : Level(analysis, "cut", analysis.Cut, pairs, tests, rows, edges);
        if (cut is not null)
        {
            report.Levels.Add(cut);
            report.Modules = rows;
            report.Edges = edges;
        }

        report.Notes = analysis.TestNotes.Count > 0 ? [.. analysis.TestNotes] : null;
        return report;
    }

    /// <summary>
    /// Which top-level type names which: the links the walk found between the types it reached, and what declarations name (a base type, an
    /// interface, an attribute, and the type arguments of those); and which types the test projects name, by what their code says.
    /// </summary>
    private static (HashSet<(int From, int To)> Pairs, HashSet<int> Tests) Namings(Analysis analysis)
    {
        var (graph, forest) = (analysis.Graph, analysis.Forest);
        var pairs = new HashSet<(int, int)>();
        void Add(int from, int to)
        {
            if (from != to && forest.LeafOf.ContainsKey(from) && forest.LeafOf.ContainsKey(to))
            {
                pairs.Add((from, to));
            }
        }

        foreach (var (from, to) in analysis.Reach.Links.Keys)
        {
            Add(graph[from].Top, graph[to].Top);
        }

        foreach (var project in analysis.Sources)
        {
            foreach (var type in ReferenceMeasures.DeclaredTypes(project.Compilation.Assembly.GlobalNamespace)
                         .Where(t => !t.IsImplicitlyDeclared && t.Locations.Any(l => l.IsInSource) && !CodeFacts.IsExcluded(t)))
            {
                if (graph.Find(CodeFacts.Id(type.OriginalDefinition)) is not { } declared)
                {
                    continue;
                }

                var from = graph[declared].Top;
                void Names(ITypeSymbol? named)
                {
                    if (named is not INamedTypeSymbol symbol)
                    {
                        return;
                    }

                    if (graph.Find(CodeFacts.Id(symbol.OriginalDefinition)) is { } node)
                    {
                        Add(from, graph[node].Top);
                    }

                    foreach (var argument in symbol.TypeArguments)
                    {
                        Names(argument);
                    }
                }

                Names(type.BaseType);
                foreach (var contract in type.Interfaces)
                {
                    Names(contract);
                }

                foreach (var attribute in type.GetAttributes())
                {
                    Names(attribute.AttributeClass);
                }
            }
        }

        var tests = new HashSet<int>();
        foreach (var test in analysis.TestSources.OrderBy(t => t.Name, StringComparer.Ordinal))
        {
            foreach (var (tree, file) in test.Files.Where(f => !f.Value.Generated))
            {
                var model = test.Compilation.GetSemanticModel(tree);
                foreach (var name in tree.GetRoot().DescendantNodes().OfType<SimpleNameSyntax>())
                {
                    var info = model.GetSymbolInfo(name);
                    var symbol = info.Symbol ?? info.CandidateSymbols.FirstOrDefault();
                    var type = symbol switch
                    {
                        INamedTypeSymbol t => t,
                        IMethodSymbol m => m.ContainingType,
                        IPropertySymbol p => p.ContainingType,
                        IFieldSymbol f => f.ContainingType,
                        IEventSymbol e => e.ContainingType,
                        _ => null,
                    };
                    if (type is not null && graph.Find(CodeFacts.Id(type.OriginalDefinition)) is { } node && forest.LeafOf.ContainsKey(graph[node].Top))
                    {
                        tests.Add(graph[node].Top);
                    }
                }
            }
        }

        return ([.. pairs], tests);
    }

    private static ModuleLevelReport Level(
        Analysis analysis, string level, IReadOnlyList<int> modules, HashSet<(int From, int To)> pairs, HashSet<int> tests, List<ModuleRow>? rows, List<ContractEdge>? edges)
    {
        var forest = analysis.Forest;
        var byLeaf = forest.ModuleOfLeaf(modules);
        var position = modules.ToPositions();
        var count = modules.Count;
        int ModuleOf(int top) => position[byLeaf[forest.LeafOf[top]]];

        var types = new int[count];
        foreach (var top in forest.LeafOf.Keys)
        {
            types[ModuleOf(top)]++;
        }

        var dependents = Enumerable.Range(0, count).Select(_ => new SortedSet<int>()).ToArray();
        var dependencies = Enumerable.Range(0, count).Select(_ => new SortedSet<int>()).ToArray();
        var named = Enumerable.Range(0, count).Select(_ => new HashSet<int>()).ToArray();
        var byEdge = new Dictionary<(int From, int To), HashSet<int>>();
        foreach (var (from, to) in pairs)
        {
            var (a, b) = (ModuleOf(from), ModuleOf(to));
            if (a == b)
            {
                continue;
            }

            dependents[b].Add(a);
            dependencies[a].Add(b);
            named[b].Add(to);
            (byEdge.TryGetValue((a, b), out var set) ? set : byEdge[(a, b)] = []).Add(to);
        }

        // For each module, the modules that depend on it, by the shortest way; the walk is finite where modules use each other in a cycle,
        // and the modules of a cycle are in each other's radius.
        static int[] Walk(SortedSet<int>[] next, IEnumerable<int> starts)
        {
            var distance = new int[next.Length];
            Array.Fill(distance, -1);
            var queue = new Queue<int>();
            foreach (var start in starts)
            {
                distance[start] = 0;
                queue.Enqueue(start);
            }

            while (queue.TryDequeue(out var current))
            {
                foreach (var n in next[current].Where(n => distance[n] < 0))
                {
                    distance[n] = distance[current] + 1;
                    queue.Enqueue(n);
                }
            }

            return distance;
        }

        var radius = new int[count];
        var farthest = new int[count];
        var byDistance = new List<int>[count];
        var pooled = new List<int>();
        for (var m = 0; m < count; m++)
        {
            // A module's own distance is 0, and it is no dependent of itself even in a cycle.
            var distance = Walk(dependents, [m]);
            var reached = distance.Where((d, i) => i != m && d > 0).ToList();
            radius[m] = reached.Count;
            farthest[m] = reached.Count == 0 ? 0 : reached.Max();
            byDistance[m] = [.. Enumerable.Range(1, farthest[m]).Select(d => reached.Count(r => r == d))];
            pooled.AddRange(reached);
        }

        // The tests: a module they name has distance 0; one it depends on is as far as the modules in between.
        var sources = tests.Select(ModuleOf).Distinct().ToList();
        var toTest = sources.Count == 0 ? null : Walk(dependencies, sources);
        var nearest = toTest is null ? [] : toTest.Where(d => d >= 0).Select(d => d).ToList();

        var shares = Enumerable.Range(0, count).Where(m => types[m] > 0).Select(m => (double)named[m].Count / types[m]).ToList();
        var used = Enumerable.Range(0, count).Where(m => types[m] > 0 && named[m].Count > 0).Select(m => (double)named[m].Count / types[m]).ToList();
        var largest = Enumerable.Range(0, count).OrderByDescending(m => radius[m]).ThenByDescending(m => farthest[m]).ThenBy(m => forest.Nodes[modules[m]].Path, StringComparer.Ordinal).First();

        if (rows is not null)
        {
            rows.AddRange(Enumerable.Range(0, count)
                .Select(m => new ModuleRow
                {
                    Module = forest.Nodes[modules[m]].Path,
                    Types = types[m],
                    Dependents = byDistance[m],
                    DependentsTotal = radius[m],
                    Farthest = farthest[m],
                    NearestTest = toTest is null || toTest[m] < 0 ? null : toTest[m],
                    Named = named[m].Count,
                    NamedShare = types[m] == 0 ? null : (double)named[m].Count / types[m],
                })
                .OrderByDescending(r => r.DependentsTotal).ThenByDescending(r => r.Farthest).ThenBy(r => r.Module, StringComparer.Ordinal));
        }

        if (edges is not null)
        {
            edges.AddRange(byEdge
                .Select(e => new ContractEdge
                {
                    From = forest.Nodes[modules[e.Key.From]].Path,
                    To = forest.Nodes[modules[e.Key.To]].Path,
                    Named = e.Value.Count,
                    Types = types[e.Key.To],
                    Share = types[e.Key.To] == 0 ? null : (double)e.Value.Count / types[e.Key.To],
                })
                .OrderByDescending(e => e.Named).ThenByDescending(e => e.Share).ThenBy(e => e.From, StringComparer.Ordinal).ThenBy(e => e.To, StringComparer.Ordinal));
        }

        return new ModuleLevelReport
        {
            Level = level,
            Modules = count,
            Dependencies = byEdge.Count,
            MeanRadius = radius.Average(),
            LargestRadius = radius[largest],
            LargestRadiusModule = radius[largest] > 0 ? forest.Nodes[modules[largest]].Path : null,
            MedianDistance = ReferenceMeasures.Median(pooled),
            LargestDistance = pooled.Count == 0 ? 0 : pooled.Max(),
            TestProjects = analysis.TestSources.Count,
            WithoutTests = toTest is null ? count : toTest.Count(d => d < 0),
            MedianNearestTest = ReferenceMeasures.Median(nearest),
            WithOutsideUsers = Enumerable.Range(0, count).Count(m => named[m].Count > 0),
            MedianNamedShare = ReferenceMeasures.Median(shares),
            MedianNamedShareUsed = ReferenceMeasures.Median(used),
            AllNamed = Enumerable.Range(0, count).Count(m => types[m] > 0 && named[m].Count == types[m]),
            NoneNamed = Enumerable.Range(0, count).Count(m => types[m] > 0 && named[m].Count == 0),
        };
    }
}
