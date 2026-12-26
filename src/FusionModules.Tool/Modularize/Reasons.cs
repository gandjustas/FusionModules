namespace FusionModules.Tool.Modularize;

/// <summary>
/// Why a proposed module is what it is, with the evidence: the types its own entries alone use, the types it shares and with whom, the
/// dependencies that need a contract, the cycle it would be in, the entries that seed it, and what the walk could not resolve. In the
/// report model, so that Markdown, JSON and HTML show the same; no recommendation without it.
/// </summary>
internal sealed class ModuleReasons
{
    /// <summary>One sentence: what makes it a module of its kind.</summary>
    public string Why { get; set; } = "";

    /// <summary>Its types that only its own entries reach.</summary>
    public int Own { get; set; }

    /// <summary>Its types other modules' entries reach too, with those modules; the most shared first, ten at most.</summary>
    public List<SharedUse> Shared { get; set; } = [];

    /// <summary>How many of its types are shared in all (<see cref="Shared"/> lists ten at most).</summary>
    public int SharedTotal { get; set; }

    /// <summary>Each module it names types of: what to do about the dependency, the types, and a place that shows it.</summary>
    public List<ContractNeed> Contracts { get; set; } = [];

    /// <summary>The modules it would be in a cycle with after the contract work; empty when none.</summary>
    public List<string> Cycle { get; set; } = [];

    /// <summary>The entries that seed it, "Project/File:line kind", ten at most.</summary>
    public List<string> Entries { get; set; } = [];

    /// <summary>Calls to abstractions of its own that went to every implementation: the walk could not tell which runs. Absent when none.</summary>
    public Uncertainty? Uncertain { get; set; }

    /// <summary>The declared modules its types are in, with how many, when they are more than one: it crosses what the architect declared. Absent otherwise.</summary>
    public List<string>? Declared { get; set; }
}

internal sealed class SharedUse
{
    public string Type { get; set; } = "";

    /// <summary>Project/File:line.</summary>
    public string Place { get; set; } = "";

    public List<string> With { get; set; } = [];
}

internal sealed class ContractNeed
{
    public string To { get; set; } = "";

    /// <summary>
    /// extract: types two verticals name of each other, to move into a contract both reference; invert: a vertical's types another
    /// module names, to put behind an interface the vertical implements; reference: a library or shared module, referenced as it is.
    /// </summary>
    public string Work { get; set; } = "";

    /// <summary>The types named, ten at most.</summary>
    public List<string> Types { get; set; } = [];

    public int TypesTotal { get; set; }

    /// <summary>A type of this module that names one of them: "Name (Project/File:line)".</summary>
    public string? Place { get; set; }
}

internal sealed class Uncertainty
{
    public int Calls { get; set; }

    /// <summary>"Member → n implementations", five at most.</summary>
    public List<string> Examples { get; set; } = [];
}

internal static class Reasons
{
    private const int Listed = 10;

    public static ModuleReasons Of(ConstructionFacts facts, Variant variant, VariantMeasures measures, int m, IReadOnlyDictionary<int, string> names)
    {
        var (graph, of) = (facts.Graph, variant.Of);
        var module = variant.Modules[m];
        var functionModule = new Dictionary<int, int>();
        for (var x = 0; x < variant.Modules.Count; x++)
        {
            foreach (var function in variant.Modules[x].Functions)
            {
                functionModule[function] = x;
            }
        }

        string Place(int type) => $"{graph[type].Project}/{graph[type].File}:{graph[type].Line}";
        var types = facts.Tops.Where(t => of.TryGetValue(t, out var x) && x == m).ToList();
        var own = 0;
        var shared = new List<(int Type, List<string> With)>();
        foreach (var type in types)
        {
            var others = (facts.FunctionsOf.GetValueOrDefault(type) ?? []).Where(functionModule.ContainsKey).Select(f => functionModule[f]).Where(x => x != m).Distinct().Order().ToList();
            if (others.Count == 0)
            {
                own++;
            }
            else
            {
                shared.Add((type, [.. others.Select(x => names[x])]));
            }
        }

        var contracts = new List<ContractNeed>();
        foreach (var ((from, to), named) in measures.Named.Where(n => n.Key.From == m).OrderByDescending(n => n.Value.Count).ThenBy(n => names[n.Key.To], StringComparer.Ordinal))
        {
            var work = named.Any(measures.ExtractedTypes.Contains) ? "extract" : named.Any(measures.InvertedTypes.Contains) ? "invert" : "reference";
            var pair = facts.Pairs.Where(p => of.TryGetValue(p.From, out var a) && a == m && named.Contains(p.To)).OrderBy(p => p.From).ThenBy(p => p.To).Select(p => ((int, int)?)p).FirstOrDefault();
            contracts.Add(new ContractNeed
            {
                To = names[to],
                Work = work,
                Types = [.. named.Select(t => graph[t].Name).Order(StringComparer.Ordinal).Take(Listed)],
                TypesTotal = named.Count,
                Place = pair is { } p ? $"{graph[p.Item1].Name} ({Place(p.Item1)}) names {graph[p.Item2].Name}" : null,
            });
        }

        var cycle = measures.Cycle.Length > m && measures.Cycle[m] >= 0
            ? Enumerable.Range(0, measures.Cycle.Length).Where(x => x != m && measures.Cycle[x] == measures.Cycle[m]).Select(x => names[x]).Order(StringComparer.Ordinal).ToList()
            : [];

        var entries = facts.Entries.Where(e => of.TryGetValue(e.Top, out var x) && x == m)
            // A Razor component has no line: its .razor file is the place.
            .Select(e => $"{e.Project}/{graph[e.Node].DeclaredIn ?? graph[e.Node].File}{(graph[e.Node].Line > 0 ? $":{graph[e.Node].Line}" : "")} {e.Kind ?? "entry"}")
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

        var typeSet = types.ToHashSet();
        var uncertain = facts.Analysis.Reach.Uncertain.Where(u => typeSet.Contains(graph[u.Key].Top)).OrderByDescending(u => u.Value).ThenBy(u => graph[u.Key].Name, StringComparer.Ordinal).ToList();

        // A module as it is may be a program: its code is one, and it has no ModuleBase.
        var program = variant.Id == Construction.NowModules && types.Count > 0 && types.All(t => graph.Projects.TryGetValue(graph[t].Project, out var p) && !p.IsModule)
            && types.Any(t => graph.Mains.ContainsKey(graph[t].Project));
        var users = measures.Named.Keys.Where(n => n.To == m).Select(n => n.From).Distinct().Count();
        var sharedWith = shared.SelectMany(s => s.With).Distinct(StringComparer.Ordinal).Count();

        // Its types in more than one declared module (.fusionmodules/boundaries.json): the walls keep the features of declared
        // modules apart, not the types one feature alone reaches.
        var declared = facts.Analysis.DeclaredOf;
        var crossing = declared.Length == 0 || facts.Analysis.Boundaries is not { } boundaries ? [] :
            types.Where(t => declared[t] >= 0).GroupBy(t => declared[t]).OrderByDescending(g => g.Count()).ThenBy(g => g.Key)
                .Select(g => $"{boundaries.Names[g.Key]} ({g.Count()})").ToList();
        return new ModuleReasons
        {
            Declared = crossing.Count > 1 ? crossing : null,
            Why = module.Kind switch
            {
                "vertical" when program => "a program as it is, not a module: it has no ModuleBase",
                "vertical" when variant.Id == Construction.ProjectModules => facts.Graph.Projects[module.Name].IsModule
                    ? "a module the solution has: its ModuleBase and the libraries only it uses"
                    : "a module the projects draw: a program puts it together with the others, and the libraries only it uses are part of it",
                "vertical" when entries.Count == 0 || variant.Id == Construction.NowModules => "a module the solution has: its ModuleBase and the libraries only it uses",
                "vertical" => $"its {Count(entries.Count, "entry", "entries")} {(entries.Count == 1 ? "reaches" : "reach")} {Count(own, "type")} no other module's entries reach" + (shared.Count > 0 ? $"; {Count(shared.Count, "type")} of it other modules use too" : ""),
                "horizontal-module" => $"code the entries of {Count(sharedWith, "other module")} use, kept together by the project it is in",
                "host" => "the program's own code: its cross-cutting entries (authentication, middleware, filters) and its wiring stay in the host",
                _ => $"code the features use that holds no entry of its own: a library {Count(users, "module")} {(users == 1 ? "uses" : "use")}",
            },
            Own = own,
            Shared = [.. shared.OrderByDescending(s => s.With.Count).ThenBy(s => graph[s.Type].Name, StringComparer.Ordinal).Take(Listed)
                .Select(s => new SharedUse { Type = graph[s.Type].Name, Place = Place(s.Type), With = s.With })],
            SharedTotal = shared.Count,
            Contracts = contracts,
            Cycle = cycle,
            Entries = [.. entries.Take(Listed)],
            Uncertain = uncertain.Count == 0 ? null : new Uncertainty
            {
                Calls = uncertain.Count,
                Examples = [.. uncertain.Take(5).Select(u => $"{graph[u.Key].Name} → {u.Value} implementations")],
            },
        };
    }

    private static string Count(int count, string one, string? many = null) => $"{count} {(count == 1 ? one : many ?? one + "s")}";
}
