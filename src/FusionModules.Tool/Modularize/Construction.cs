using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
namespace FusionModules.Tool.Modularize;

/// <summary>How the construction groups entries and where it stops a module: <c>modularize</c>'s options.</summary>
internal sealed record ConstructionOptions
{
    /// <summary>file | folder: entries of one file, or of one folder, are one function.</summary>
    public string GroupBy { get; init; } = "file";

    /// <summary>The most types a module may hold; null: half of the types the entries reach.</summary>
    public int? Ceiling { get; init; }

    /// <summary>The ceiling as a share of the types the entries reach, when <see cref="Ceiling"/> is not given.</summary>
    public double CeilingShare { get; init; } = 0.5;

    /// <summary>A vertical under this many types is shown as under the floor, and merged only by merge+floor.</summary>
    public int Floor { get; init; } = 3;
}

/// <summary>An entry as the construction sees it: the top-level type that declares it and those its walk reaches.</summary>
internal sealed record ConstructionEntry(int Node, int Top, int[] Tops, string Project, string File, string Folder, string? Kind)
{
    public bool CrossCutting => Kind is { } kind && Construction.CrossCuttingKinds.Contains(kind);
}

/// <summary>A function: the feature entries of one file (or folder), or the host's — a program's cross-cutting and service entries.</summary>
/// <param name="Module">The module of the solution's (<see cref="ModuleComposition"/>) its entries are in: functions of two are never one.</param>
internal sealed record ConstructionFunction(string Key, string Program, bool Host, int Entries, string? Module = null);

/// <summary>Everything the construction goes by, read once from <c>evaluate</c>'s analysis.</summary>
internal sealed class ConstructionFacts
{
    public required Analysis Analysis { get; init; }

    public required ConstructionOptions Options { get; init; }

    /// <summary>The top-level types the entries reach, in the graph's order: what is placed.</summary>
    public required List<int> Tops { get; init; }

    public required List<ConstructionEntry> Entries { get; init; }

    public required List<ConstructionFunction> Functions { get; init; }

    /// <summary>The functions that reach each placed type. A type that declares entries is its entries' functions' alone.</summary>
    public required Dictionary<int, SortedSet<int>> FunctionsOf { get; init; }

    /// <summary>Which top-level type names which (<see cref="CutMeasures.Namings"/>).</summary>
    public required HashSet<(int From, int To)> Pairs { get; init; }

    /// <summary>The types test projects name.</summary>
    public required HashSet<int> TestTops { get; init; }


    public required HashSet<int> Entities { get; init; }

    public required HashSet<int> Contexts { get; init; }

    /// <summary>The program of a project: the one program whose references reach it; a project several reach has none.</summary>
    public required Dictionary<string, string> ProgramOf { get; init; }

    /// <summary>Client programs (MAUI, WPF, WebAssembly…): not a host for modules; their entries seed nothing.</summary>
    public required HashSet<string> Clients { get; init; }

    /// <summary>Entries of client programs left out.</summary>
    public required int ClientEntries { get; init; }

    /// <summary>Feature functions that reach nothing outside their own files — a redirect to the documentation, an error page: the host's.</summary>
    public required List<string> ServiceFunctions { get; init; }

    public required int Ceiling { get; init; }

    public int Floor => Options.Floor;

    /// <summary>The namespace every placed type is under: "" when they share none.</summary>
    public required string RootNamespace { get; init; }

    /// <summary>The input's name without its extension ("App" without one): what names a library when there is no root namespace.</summary>
    public required string Stem { get; init; }

    public CodeGraph Graph => Analysis.Graph;

    /// <summary>The module of the solution's a project is part of already; null for any other, and in a solution with fewer than two.</summary>
    public string? ModuleOf(string project) => Analysis.Composition?.ModuleOf(project);
}

/// <summary>A module of a variant: what it is named after, its kind, and the functions it holds.</summary>
internal sealed class VariantModule
{
    public required string Name { get; set; }

    /// <summary>What the module is named after: its function's file, its folder or its project, the first of several. The name may say more ("[h] A + B", "Orders.cs (+2)").</summary>
    public string Path { get => path ?? Name; init => path = value; }

    private readonly string? path;

    /// <summary>vertical | horizontal-module | library | host</summary>
    public string Kind { get; set; } = "library";

    public List<int> Functions { get; init; } = [];
}

/// <summary>A division of the placed types into modules: one step of the knob, or the code as it is laid out now.</summary>
internal sealed class Variant
{
    public required string Id { get; init; }

    /// <summary>now | projects | merge | merge+overlap | merge+floor</summary>
    public required string Family { get; init; }

    /// <summary>The number of merges; null for a layout as it is now.</summary>
    public int? Merges { get; init; }

    public required string How { get; init; }

    /// <summary>The module of each placed type.</summary>
    public required Dictionary<int, int> Of { get; init; }

    public required List<VariantModule> Modules { get; init; }

    /// <summary>The modules the variant is made of, when they are projects: the solution's own, or those its projects draw.</summary>
    public ModuleComposition? Composition { get; init; }
}

/// <summary>
/// The modules a solution could have, built from its functions rather than from the tree of projects
/// and folders (design.md, section 4). A type one group of functions reaches is that group's vertical;
/// one several reach is horizontal, grouped by the project it is in, and projects that name each other
/// in a cycle are one. The knob is the number of merges of two groups of one program: those that share
/// the most types no other group reaches, under the ceiling.
/// </summary>
internal static class Construction
{
    /// <summary>Entries that serve every feature rather than one: they seed no vertical, and are the host's.</summary>
    public static readonly HashSet<string> CrossCuttingKinds = new(StringComparer.Ordinal) { "authentication", "exception-handler", "middleware", "filter", "http-handler" };

    public const string Shared = "(shared)";

    /// <summary>The layout whose modules are the solution's own.</summary>
    public const string NowModules = "now-modules";

    /// <summary>The layout whose modules are those the projects draw already, none of them said in the code yet: no type moves.</summary>
    public const string ProjectModules = "project-modules";

    /// <summary>The key of a module no feature's entry is in: a consumer of another's calls, or endpoints that reach nothing past their file.</summary>
    private const string ModulePrefix = "[module] ";

    private const string HostPrefix = "[host] ";

    /// <summary>(reader, owner) of every constant of the solution read by another of its types, as graph tops.</summary>
    internal static HashSet<(int From, int To)> ConstantReads(Analysis analysis)
    {
        var graph = analysis.Graph;
        var reads = new HashSet<(int, int)>();
        foreach (var project in analysis.Sources)
        {
            foreach (var (tree, file) in project.Files.Where(f => !f.Value.Generated))
            {
                var model = project.Compilation.GetSemanticModel(tree);
                foreach (var name in tree.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.SimpleNameSyntax>())
                {
                    if (model.GetSymbolInfo(name).Symbol is not Microsoft.CodeAnalysis.IFieldSymbol { IsConst: true, ContainingType: { } owner }
                        || model.GetEnclosingSymbol(name.SpanStart) is not { } enclosing)
                    {
                        continue;
                    }

                    var reader = enclosing as Microsoft.CodeAnalysis.INamedTypeSymbol ?? enclosing.ContainingType;
                    if (reader is not null && graph.Find(CodeFacts.Id(reader.OriginalDefinition)) is { } from && graph.Find(CodeFacts.Id(owner.OriginalDefinition)) is { } to
                        && graph[from].Top != graph[to].Top)
                    {
                        reads.Add((graph[from].Top, graph[to].Top));
                    }
                }
            }
        }

        return reads;
    }

    public static ConstructionFacts Facts(Analysis analysis, ConstructionOptions options)
    {
        var (graph, forest) = (analysis.Graph, analysis.Forest);
        var tops = forest.LeafOf.Keys.Order().ToList();
        var placed = tops.ToHashSet();
        var (pairs, testTops) = CutMeasures.Namings(analysis);
        // A type moves whole, and what its members no entry reaches name goes with it: a formatter one method of which the entries
        // reach, and another an EF interceptor calls, named the labels of three features, and the report said it named nothing. Not
        // the code that puts the application together, which names every feature: its calls go to the modules' classes.
        var mains = graph.Mains.Values.ToHashSet();
        foreach (var (from, to) in graph.Links.Keys.Where(l => !analysis.Reach.Reached[l.From] && !graph[l.From].PutsTogether && !mains.Contains(l.From)))
        {
            if (graph[from].Top is var a && graph[to].Top is var b && a != b && placed.Contains(a) && placed.Contains(b))
            {
                pairs.Add((a, b));
            }
        }

        // How a program puts its modules together is no dependency on what they hold: what a generator writes into it, and the types it
        // names to give their assemblies away.
        var declarations = Declarations.Of(analysis);
        pairs.RemoveWhere(p => graph[p.From] is var from && graph.Mains.ContainsKey(from.Project) && from.Project != graph[p.To].Project
            && (declarations.IsGeneratedInProgram(from.Project, from.Name) || declarations.OnlyMarked(from.Project, from.Name).Contains(graph[p.To].Id)));
        var clients = analysis.Inventory.Projects.Where(p => Analyzer.KindOf(analysis.Inventory, p) == "client").Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        var programOf = Programs(graph, clients);

        var entries = new List<ConstructionEntry>();
        var clientEntries = 0;
        foreach (var walk in analysis.Walks.All)
        {
            var node = graph[walk.Entry];
            if (clients.Contains(node.Project))
            {
                clientEntries++;
                continue;
            }

            var file = node.File.Replace('\\', '/');
            var folder = file.Contains('/') ? file[..file.LastIndexOf('/')] : "";
            entries.Add(new ConstructionEntry(walk.Entry, node.Top, [.. walk.Nodes.Select(n => graph[n].Top).Where(placed.Contains).Distinct().Order()],
                node.Project, $"{node.Project}/{file}", $"{node.Project}/{folder}", node.Entry));
        }

        string HostOf(ConstructionEntry entry) => $"{HostPrefix}{programOf.GetValueOrDefault(entry.Project) ?? Shared}";
        string FeatureOf(ConstructionEntry entry) => options.GroupBy == "folder" ? entry.Folder : entry.File;

        // A feature function that reaches nothing outside its own files serves the host: the defect of
        // a documentation redirect or an error controller that the stage A probe made a vertical of one type.
        var service = entries.Where(e => !e.CrossCutting).GroupBy(FeatureOf, StringComparer.Ordinal)
            .Where(g => g.SelectMany(e => e.Tops).Distinct().All(top => g.Any(e => e.File == $"{graph[top].Project}/{graph[top].File.Replace('\\', '/')}")))
            .Select(g => g.Key).Order(StringComparer.Ordinal).ToList();
        var serviceSet = service.ToHashSet(StringComparer.Ordinal);

        // A module of the solution's holds its entries whatever they are, and is there without any: its code is no host's.
        string? ModuleOf(string project) => analysis.Composition?.ModuleOf(project);
        var featured = entries.Where(e => !e.CrossCutting && !serviceSet.Contains(FeatureOf(e))).Select(e => ModuleOf(e.Project)).OfType<string>().ToHashSet(StringComparer.Ordinal);
        string FunctionOf(ConstructionEntry entry) => ModuleOf(entry.Project) is { } module && !featured.Contains(module) ? ModulePrefix + module
            : entry.CrossCutting || serviceSet.Contains(FeatureOf(entry)) ? HostOf(entry) : FeatureOf(entry);

        var keys = entries.Select(FunctionOf)
            .Concat(tops.Select(top => ModuleOf(graph[top].Project)).OfType<string>().Where(module => !featured.Contains(module)).Select(module => ModulePrefix + module))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var index = keys.ToPositions();
        var functions = keys.Select(key =>
        {
            var host = key.StartsWith(HostPrefix, StringComparison.Ordinal);
            var project = host ? "" : key.StartsWith(ModulePrefix, StringComparison.Ordinal) ? key[ModulePrefix.Length..] : entries.First(e => FunctionOf(e) == key).Project;
            return new ConstructionFunction(key, host ? key[HostPrefix.Length..] : programOf.GetValueOrDefault(project) ?? Shared, host, entries.Count(e => FunctionOf(e) == key), host ? null : ModuleOf(project));
        }).ToList();

        var functionsOf = tops.ToDictionary(top => top, _ => new SortedSet<int>());
        foreach (var entry in entries)
        {
            foreach (var top in entry.Tops)
            {
                functionsOf[top].Add(index[FunctionOf(entry)]);
            }
        }

        // A type that declares entries belongs to its entries' functions, whoever else names it: what
        // the others name of it is contract work. Without this, a controller another controller calls
        // went horizontal and left its models a vertical without entries (eShop's Identity Quickstart).
        foreach (var declared in entries.GroupBy(e => e.Top).Where(g => placed.Contains(g.Key)))
        {
            functionsOf[declared.Key] = [.. declared.Select(e => index[FunctionOf(e)])];
        }

        // A constant is inlined where it is read, and a constant's initializer is no code the walks follow: a type whose constants
        // other types read serves their functions too (found on fitnet chapter 2, where ApiPaths, read by the constants of three
        // features' paths, moved with one of them). Pairs and functions both take these reads.
        // A holder of path constants that only a registration reads (fitnet's PassesApiPaths, read in MapGet's argument) is reached
        // by no walk: the reads go on through it to the constants it reads in turn.
        var reads = ConstantReads(analysis);
        var readsFrom = reads.GroupBy(r => r.From).ToDictionary(g => g.Key, g => g.Select(r => r.To).ToList());
        var constants = new List<(int From, int To)>();
        foreach (var reader in reads.Select(r => r.From).Where(placed.Contains).Distinct().Order())
        {
            var seen = new HashSet<int> { reader };
            var stack = new Stack<int>(readsFrom[reader]);
            while (stack.TryPop(out var owner))
            {
                if (!seen.Add(owner))
                {
                    continue;
                }

                if (placed.Contains(owner))
                {
                    constants.Add((reader, owner));
                }
                else
                {
                    foreach (var next in readsFrom.GetValueOrDefault(owner) ?? [])
                    {
                        stack.Push(next);
                    }
                }
            }
        }

        pairs.UnionWith(constants);
        var declaresEntries = entries.Select(e => e.Top).ToHashSet();
        for (var changed = true; changed;)
        {
            changed = false;
            foreach (var (from, to) in constants.Where(c => !declaresEntries.Contains(c.To)))
            {
                var before = functionsOf[to].Count;
                functionsOf[to].UnionWith(functionsOf[from]);
                changed |= functionsOf[to].Count != before;
            }
        }

        // What is in a module of the solution's is that module's, whoever else's entries reach it: the solution drew the line, and a
        // module others call (a contract it implements, an event it handles) was taken apart by its callers. Between the module's own
        // functions it is as anywhere: one's, or shared by those that reach it — by all of them when none does.
        var functionsOfModule = functions.Select((function, f) => (function.Module, f)).Where(x => x.Module is not null)
            .GroupBy(x => x.Module!, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Select(x => x.f).ToHashSet(), StringComparer.Ordinal);
        foreach (var top in tops)
        {
            if (ModuleOf(graph[top].Project) is { } module && functionsOfModule.TryGetValue(module, out var ownFunctions))
            {
                functionsOf[top] = [.. functionsOf[top].Any(ownFunctions.Contains) ? functionsOf[top].Where(ownFunctions.Contains) : ownFunctions];
            }
        }

        // A type of a library the modules share is shared by those whose code names it, though the entries of one alone reach it: a
        // contract one implements and another calls was the caller's, and moved to it.
        if (analysis.Composition is { } shape)
        {
            var intoShared = pairs.Where(p => functionsOf.ContainsKey(p.From) && functionsOf.ContainsKey(p.To) && shape.Projects[graph[p.To].Project].Role == ProjectRole.Shared).ToList();
            for (var changed = true; changed;)
            {
                changed = false;
                foreach (var (from, to) in intoShared)
                {
                    var before = functionsOf[to].Count;
                    functionsOf[to].UnionWith(functionsOf[from]);
                    changed |= functionsOf[to].Count != before;
                }
            }
        }

        var entityFacts = DataFacts.Entities(graph, analysis.Inventory);
        return new ConstructionFacts
        {
            Analysis = analysis,
            Options = options,
            Tops = tops,
            Entries = entries,
            Functions = functions,
            FunctionsOf = functionsOf,
            Pairs = pairs,
            TestTops = testTops,
            Entities = [.. entityFacts.Select(f => graph[f.Entity].Top).Where(placed.Contains)],
            Contexts = [.. entityFacts.SelectMany(f => f.Contexts).Select(c => graph[c].Top).Where(placed.Contains)],
            ProgramOf = programOf,
            Clients = clients,
            ClientEntries = clientEntries,
            ServiceFunctions = [.. service.Where(key => entries.First(e => FeatureOf(e) == key) is var entry && ModuleOf(entry.Project) is null)],
            Ceiling = options.Ceiling ?? Math.Max(1, (int)Math.Ceiling(tops.Count * options.CeilingShare)),
            RootNamespace = Namespaces.Common(tops.Select(t => graph[t].Name)),
            Stem = System.IO.Path.GetFileNameWithoutExtension(analysis.Inventory.Input?.Path ?? "") is { Length: > 0 } stem ? stem : "App",
        };
    }

    /// <summary>The program of each project: the one program, not a client, whose references reach it (itself, for a program).</summary>
    public static Dictionary<string, string> Programs(CodeGraph graph, IReadOnlySet<string> clients)
    {
        var reached = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var program in graph.Mains.Keys.Where(p => !clients.Contains(p)).Order(StringComparer.Ordinal))
        {
            foreach (var project in PhaseOnes.Reached(graph, program))
            {
                reached.GetOrNew(project).Add(program);
            }
        }

        return reached.Where(r => r.Value.Count == 1).ToDictionary(r => r.Key, r => r.Value.First(), StringComparer.Ordinal);
    }

    /// <summary>The code as it is laid out now: by project, by the projects' first folders, and by the cut <c>evaluate</c> chose.</summary>
    public static List<Variant> Now(ConstructionFacts facts)
    {
        var graph = facts.Graph;
        var variants = new List<Variant>();
        if (facts.Analysis.Composition is { } composition)
        {
            var modules = ByKey(facts, NowModules, "the modules the solution has: each project with a ModuleBase and the libraries only it uses", top => facts.ModuleOf(graph[top].Project) ?? graph[top].Project, composition: composition);
            foreach (var module in modules.Modules)
            {
                // A module is one whatever it holds, and a shared library is a library though it holds data: neither is work to do.
                module.Kind = composition.Projects[module.Name].Role switch { ProjectRole.Module => "vertical", ProjectRole.Shared => "library", _ => module.Kind };
            }

            variants.Add(modules);
        }

        if (facts.Analysis.Drawn is { } drawn)
        {
            var modules = ByKey(facts, ProjectModules, "the modules the projects draw already: each group of projects a program puts together is one",
                top => drawn.ModuleOf(graph[top].Project) ?? graph[top].Project, "projects", drawn);
            foreach (var module in modules.Modules)
            {
                // A program's own code stays the program's; what several modules use, or none, is a library as it is.
                module.Kind = drawn.Projects[module.Name].Role == ProjectRole.Module ? "vertical" : graph.Mains.ContainsKey(module.Name) ? "host" : "library";
            }

            variants.Add(modules);
        }

        variants.AddRange(
        [
            ByKey(facts, "now-projects", "the projects as they are", top => graph[top].Project),
            ByKey(facts, "now-folders", "the projects' first folders as they are", top =>
            {
                var parts = graph[top].File.Replace('\\', '/').Split('/');
                return parts.Length <= 1 ? graph[top].Project : $"{graph[top].Project}/{parts[0]}";
            }),
        ]);

        var (forest, cut) = (facts.Analysis.Forest, facts.Analysis.Cut);
        var byLeaf = forest.ModuleOfLeaf(cut);
        var position = cut.ToPositions();
        var of = facts.Tops.ToDictionary(top => top, top => position[byLeaf[forest.LeafOf[top]]]);
        variants.Add(Kinded(facts, new Variant
        {
            Id = "now-cut", Family = "now", How = "the cut evaluate chose", Of = of,
            Modules = [.. cut.Select(m => new VariantModule { Name = forest.Nodes[m].Path })],
        }));
        return variants;
    }

    private static Variant ByKey(ConstructionFacts facts, string id, string how, Func<int, string> keyOf, string family = "now", ModuleComposition? composition = null)
    {
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        var modules = new List<VariantModule>();
        var of = new Dictionary<int, int>();
        foreach (var top in facts.Tops)
        {
            var key = keyOf(top);
            if (!index.TryGetValue(key, out var module))
            {
                index[key] = module = modules.Count;
                modules.Add(new VariantModule { Name = key });
            }

            of[top] = module;
        }

        return Kinded(facts, new Variant { Id = id, Family = family, How = how, Of = of, Modules = modules, Composition = composition });
    }

    /// <summary>
    /// The kinds of a layout that does not say them: a module holding feature entries is vertical, even when
    /// another such module names it (the contract work prices that; a horizontal module there hid a feature
    /// project's entries from the vertical share, fitnet's folders 26.7 %); one without is a horizontal module
    /// when it holds data or entries of the host, else a library.
    /// </summary>
    private static Variant Kinded(ConstructionFacts facts, Variant variant)
    {
        var count = variant.Modules.Count;
        var features = new int[count];
        var anyEntries = new int[count];
        foreach (var entry in facts.Entries.Where(e => variant.Of.ContainsKey(e.Top)))
        {
            anyEntries[variant.Of[entry.Top]]++;
            features[variant.Of[entry.Top]] += entry.CrossCutting ? 0 : 1;
        }

        for (var m = 0; m < count; m++)
        {
            variant.Modules[m].Kind = features[m] > 0
                ? "vertical"
                : anyEntries[m] > 0 || HoldsData(facts, variant, m) ? "horizontal-module" : "library";
        }

        return variant;
    }

    public static bool HoldsData(ConstructionFacts facts, Variant variant, int module) =>
        facts.Entities.Concat(facts.Contexts).Any(top => variant.Of.TryGetValue(top, out var m) && m == module);

    /// <summary>
    /// The merge families in one pass. merge: from one group per function, two groups that share the most types no other group reaches
    /// join, while the module stays under the ceiling and within one program; each step is a variant. merge+overlap goes on from merge's
    /// last state with the groups that share the most at all; merge+floor goes on from it joining, of all the pairs one of which is under
    /// the floor, the one that shares the most, again and again, and is one variant. Run apart, each family went through merge's steps
    /// again to the same state (B10, C4 of the review).
    /// </summary>
    public static IEnumerable<Variant> Merges(ConstructionFacts facts)
    {
        var group = Enumerable.Range(0, facts.Functions.Count).ToArray();
        var members = Enumerable.Range(0, facts.Functions.Count).Select(f => new List<int> { f }).ToList();
        var step = 0;
        yield return Snapshot(facts, "merge", step, group, members);
        while (Best(facts, group, gainOnly: true, flooring: false) is { } pair)
        {
            Join(group, members, pair);
            yield return Snapshot(facts, "merge", ++step, group, members);
        }

        var (overlapGroup, overlapMembers, overlapStep) = (group.ToArray(), members.Select(m => m.ToList()).ToList(), step);
        while (Best(facts, overlapGroup, gainOnly: false, flooring: false) is { } pair)
        {
            Join(overlapGroup, overlapMembers, pair);
            yield return Snapshot(facts, "merge+overlap", ++overlapStep, overlapGroup, overlapMembers);
        }

        var floorStep = step;
        while (Best(facts, group, gainOnly: false, flooring: true) is { } pair)
        {
            Join(group, members, pair);
            floorStep++;
        }

        yield return Snapshot(facts, "merge+floor", floorStep, group, members);
    }

    /// <summary>The variants of one merge family, as <see cref="Merges"/> makes them.</summary>
    internal static IEnumerable<Variant> Merge(ConstructionFacts facts, string family) => Merges(facts).Where(v => v.Family == family);

    /// <summary>
    /// The two groups to join next: those that gain the most types no other group reaches (with <paramref name="gainOnly"/>, only a pair
    /// that gains one), then share the most, then make the smaller module; under the ceiling and within one program, never the host's.
    /// Flooring, only a pair one of which holds fewer exclusive types than the floor, by what they share.
    /// Never two groups whose entries are in different modules the solution has already: the solution drew that line
    /// (eShop's Webhooks.API and Catalog.API joined into one vertical of twelve projects).
    /// </summary>
    private static (int Into, int From)? Best(ConstructionFacts facts, int[] group, bool gainOnly, bool flooring)
    {
        var functions = facts.Functions;
        var gain = new Dictionary<(int, int), int>();
        var shares = new Dictionary<(int, int), int>();
        var exclusive = new Dictionary<int, int>();
        foreach (var top in facts.Tops)
        {
            var groups = facts.FunctionsOf[top].Select(f => group[f]).Distinct().Order().ToArray();
            if (groups.Length == 1)
            {
                exclusive.AddTo(groups[0], 1);
            }
            else if (groups.Length == 2)
            {
                gain.AddTo((groups[0], groups[1]), 1);
            }

            for (var i = 0; i < groups.Length; i++)
            {
                for (var j = i + 1; j < groups.Length; j++)
                {
                    shares.AddTo((groups[i], groups[j]), 1);
                }
            }
        }

        var walls = new Dictionary<int, HashSet<string>>();
        for (var f = 0; f < functions.Count; f++)
        {
            if (functions[f].Module is { } module)
            {
                walls.GetOrNew(group[f]).Add(module);
            }
        }

        // The architect's walls: groups whose entries are in different declared modules (.fusionmodules/boundaries.json) are not merged.
        var declared = facts.Analysis.DeclaredOf;
        var declaredWalls = new Dictionary<int, HashSet<int>>();
        if (declared.Length > 0)
        {
            foreach (var entry in facts.Entries.Where(e => declared[e.Top] >= 0))
            {
                foreach (var f in facts.FunctionsOf[entry.Top])
                {
                    declaredWalls.GetOrNew(group[f]).Add(declared[entry.Top]);
                }
            }
        }

        bool Walled((int A, int B) key) =>
            (walls.TryGetValue(key.A, out var a) && walls.TryGetValue(key.B, out var b) && !a.SetEquals(b)) ||
            (declaredWalls.TryGetValue(key.A, out var da) && declaredWalls.TryGetValue(key.B, out var db) && !da.SetEquals(db));
        return shares
            .Where(o => !Walled(o.Key))
            .Select(o => (o.Key, Gain: gain.GetValueOrDefault(o.Key), Overlap: o.Value,
                Size: exclusive.GetValueOrDefault(o.Key.Item1) + exclusive.GetValueOrDefault(o.Key.Item2) + gain.GetValueOrDefault(o.Key)))
            .Where(g => g.Size <= facts.Ceiling && (!gainOnly || g.Gain > 0))
            .Where(g => functions[g.Key.Item1].Program == functions[g.Key.Item2].Program && !functions[g.Key.Item1].Host && !functions[g.Key.Item2].Host)
            .Where(g => !flooring || Math.Min(exclusive.GetValueOrDefault(g.Key.Item1), exclusive.GetValueOrDefault(g.Key.Item2)) < facts.Floor)
            .OrderByDescending(g => flooring ? 0 : g.Gain).ThenByDescending(g => g.Overlap).ThenBy(g => g.Size).ThenBy(g => g.Key.Item1).ThenBy(g => g.Key.Item2)
            .Select(g => ((int, int)?)g.Key).FirstOrDefault();
    }

    private static void Join(int[] group, List<List<int>> members, (int Into, int From) pair)
    {
        foreach (var f in members[pair.From])
        {
            group[f] = pair.Into;
        }

        members[pair.Into].AddRange(members[pair.From]);
        members[pair.From].Clear();
    }

    private static Variant Snapshot(ConstructionFacts facts, string family, int step, int[] group, List<List<int>> members)
    {
        var (graph, functions) = (facts.Graph, facts.Functions);
        var modules = new List<VariantModule>();
        var of = new Dictionary<int, int>();
        var verticalOf = new Dictionary<int, int>();
        var horizontalTypes = new List<int>();
        foreach (var top in facts.Tops)
        {
            var groups = facts.FunctionsOf[top].Select(f => group[f]).Distinct().ToList();
            if (groups.Count == 0)
            {
                continue;
            }

            if (groups.Count > 1)
            {
                horizontalTypes.Add(top);
                continue;
            }

            if (!verticalOf.TryGetValue(groups[0], out var module))
            {
                verticalOf[groups[0]] = module = modules.Count;
                var held = members[groups[0]];
                var named = held.OrderByDescending(f => functions[f].Entries).ThenBy(f => f).First();
                modules.Add(new VariantModule
                {
                    Name = held.Count == 1 ? functions[named].Key : $"{functions[named].Key} (+{held.Count - 1})",
                    Path = functions[named].Key,
                    Kind = functions[groups[0]].Host ? "host" : "vertical",
                    Functions = [.. held.Order()],
                });
            }

            of[top] = module;
        }

        // Horizontal: by project, and the projects' groups that name each other in a cycle are one.
        var projects = horizontalTypes.Select(t => graph[t].Project).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var projectIndex = projects.ToPositions();
        var horizontalOf = horizontalTypes.ToDictionary(t => t, t => projectIndex[graph[t].Project]);
        var next = Enumerable.Range(0, projects.Count).Select(_ => new SortedSet<int>()).ToArray();
        foreach (var (from, to) in facts.Pairs)
        {
            if (horizontalOf.TryGetValue(from, out var a) && horizontalOf.TryGetValue(to, out var b) && a != b)
            {
                next[a].Add(b);
            }
        }

        var component = Components.Of(projects.Count, next.SelectMany((set, a) => set.Select(b => (a, b))));
        var componentModule = new Dictionary<int, int>();
        var entryTops = facts.Entries.Select(e => e.Top).ToHashSet();
        foreach (var top in horizontalTypes)
        {
            var c = component[horizontalOf[top]];
            if (!componentModule.TryGetValue(c, out var module))
            {
                componentModule[c] = module = modules.Count;
                var together = Enumerable.Range(0, projects.Count).Where(p => component[p] == c).Select(p => projects[p]).ToList();
                modules.Add(new VariantModule { Name = $"[h] {string.Join(" + ", together)}", Path = together[0] });
            }

            of[top] = module;
        }

        var variant = new Variant
        {
            Id = $"{family}-{step}",
            Family = family,
            Merges = step,
            How = family == "merge+floor" ? $"{step} merge(s): those that gain a vertical type, then, again and again, the pair of one program one of which is under the floor ({facts.Floor}) that shares the most types"
                : step == 0 ? "a vertical per function: the feature entries of one " + facts.Options.GroupBy
                : $"{step} merge(s) of the groups that share the most types no other reaches{(family == "merge+overlap" ? ", then of those that share the most at all" : "")}",
            Of = of,
            Modules = modules,
        };

        // A horizontal group is a module when it holds entries or data; a library otherwise. A library of the solution's modules, one's or
        // shared, stays one though it holds data: the modules use it as it is, and making a module of it is no step anyone needs.
        bool ModulesLibrary(int m) => facts.Analysis.Composition is { } composition
            && horizontalTypes.Where(t => of[t] == m).All(t => composition.Projects[graph[t].Project].Role is ProjectRole.Library or ProjectRole.Shared);
        for (var m = 0; m < modules.Count; m++)
        {
            if (modules[m].Kind == "library" && (facts.Tops.Any(t => entryTops.Contains(t) && of.TryGetValue(t, out var x) && x == m) || (HoldsData(facts, variant, m) && !ModulesLibrary(m))))
            {
                modules[m].Kind = "horizontal-module";
            }
        }

        return variant;
    }
}

/// <summary>The namespaces of the solution's type names: a type's own, and what several share.</summary>
internal static class Namespaces
{
    /// <summary>The namespace of a type's display name: "" for a type in none.</summary>
    public static string Of(string name) => name.Split('<')[0].LastIndexOf('.') is var dot and > 0 ? name[..dot] : "";

    /// <summary>The namespace the types' names all are under: "" when they share none.</summary>
    public static string Common(IEnumerable<string> names) =>
        names.Select(Of).Where(n => n.Length > 0).DefaultIfEmpty("").Aggregate(Prefix);

    private static string Prefix(string a, string b) =>
        string.Join('.', a.Split('.').Zip(b.Split('.')).TakeWhile(p => p.First == p.Second).Select(p => p.First));
}
