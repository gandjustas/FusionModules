using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using FusionModules.Tool.Probe;

namespace FusionModules.Tool;

/// <summary>
/// .fusionmodules/boundaries.json: what the architect has decided, and the tools respect — the modules by namespace or
/// project, the pairs that must not depend on each other, and what anyone may use. check takes the separations as
/// rules, modularize the modules as walls it does not merge across, evaluate reports what crosses them.
/// </summary>
internal sealed class BoundariesConfig
{
    /// <summary>The schema, for an editor: schemas/boundaries.schema.json.</summary>
    [JsonPropertyName("$schema")]
    public string? Schema { get; set; }

    public List<DeclaredModule> Modules { get; set; } = [];

    public List<Separation> Separate { get; set; } = [];

    /// <summary>Globs over projects or namespaces whose types are no module's and anyone may use: shared kernels, service defaults.</summary>
    public List<string> Shared { get; set; } = [];
}

internal sealed class DeclaredModule
{
    public string Name { get; set; } = "";

    /// <summary>Globs over a type's namespace or its project's name: * any run of characters, ? one. The first module that matches a type has it.</summary>
    public List<string> Include { get; set; } = [];
}

internal sealed class Separation
{
    /// <summary>Two declared modules: neither may use the other.</summary>
    public List<string> Between { get; set; } = [];

    public string? Why { get; set; }
}

/// <summary>The declarations applied to a graph: the declared module of each node.</summary>
internal sealed class Boundaries
{
    public const string FileName = "boundaries.json";

    /// <summary>A node no declaration covers.</summary>
    public const int Undeclared = -1;

    /// <summary>A node of a shared project or namespace.</summary>
    public const int Shared = -2;

    private static readonly JsonSerializerOptions Options = new(JsonFormat.Options)
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    public required BoundariesConfig Config { get; init; }

    /// <summary>The file it was read from.</summary>
    public required string File { get; init; }

    public List<string> Names => [.. Config.Modules.Select(m => m.Name)];

    /// <summary>The separated pairs, as indexes of <see cref="Names"/>, both ways.</summary>
    public HashSet<(int A, int B)> Separated
    {
        get
        {
            var index = Names.Select((n, i) => (n, i)).ToDictionary(x => x.n, x => x.i, StringComparer.Ordinal);
            return [.. Config.Separate.SelectMany(s => new[] { (index[s.Between[0]], index[s.Between[1]]), (index[s.Between[1]], index[s.Between[0]]) })];
        }
    }

    /// <summary>The boundaries beside the input (.fusionmodules/boundaries.json), or the file given; null when there are none.</summary>
    public static async Task<Boundaries?> ReadAsync(string? path, string input)
    {
        var file = path ?? Path.Combine(BuildLeftovers.DirectoryOf(input), ".fusionmodules", FileName);
        if (!System.IO.File.Exists(file))
        {
            return path is null ? null : throw new AnalysisException($"{path}: no such boundaries file.");
        }

        BoundariesConfig config;
        try
        {
            config = JsonSerializer.Deserialize<BoundariesConfig>(await System.IO.File.ReadAllTextAsync(file), Options) ?? new BoundariesConfig();
        }
        catch (JsonException exception)
        {
            throw new AnalysisException($"{file} is not a boundaries file: {exception.Message}");
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var module in config.Modules)
        {
            if (string.IsNullOrWhiteSpace(module.Name) || module.Include.Count == 0)
            {
                throw new AnalysisException($"{file}: a module needs a name and at least one include glob — {JsonSerializer.Serialize(module, JsonFormat.Options)}.");
            }

            if (!names.Add(module.Name))
            {
                throw new AnalysisException($"{file}: the module {module.Name} is declared twice.");
            }
        }

        foreach (var separation in config.Separate)
        {
            if (separation.Between.Count != 2 || separation.Between.Any(n => !names.Contains(n)) || separation.Between[0] == separation.Between[1])
            {
                throw new AnalysisException($"{file}: separate takes two different declared modules — {string.Join(", ", separation.Between)}; declared: {string.Join(", ", names)}.");
            }
        }

        return new Boundaries { Config = config, File = file };
    }

    /// <summary>Whether a glob matches the whole text: * any run of characters, ? one; case as written.</summary>
    internal static bool Matches(string glob, string text) =>
        Regex.IsMatch(text, "^" + Regex.Escape(glob).Replace("\\*", ".*", StringComparison.Ordinal).Replace("\\?", ".", StringComparison.Ordinal) + "$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>A top-level type's namespace from its name: "Ordering.Api.OrdersApi" → "Ordering.Api"; "" for the global namespace.</summary>
    internal static string NamespaceOf(string typeName)
    {
        var generic = typeName.IndexOf('<', StringComparison.Ordinal);
        var name = generic >= 0 ? typeName[..generic] : typeName;
        var dot = name.LastIndexOf('.');
        return dot > 0 ? name[..dot] : "";
    }

    /// <summary>The declared module of a type, by its namespace and project: an index of <see cref="Names"/>, or <see cref="Shared"/>, or <see cref="Undeclared"/>.</summary>
    public int ModuleOf(string @namespace, string project)
    {
        bool Covers(string glob) => Matches(glob, @namespace) || Matches(glob, project);
        if (Config.Shared.Any(Covers))
        {
            return Shared;
        }

        for (var i = 0; i < Config.Modules.Count; i++)
        {
            if (Config.Modules[i].Include.Any(Covers))
            {
                return i;
            }
        }

        return Undeclared;
    }

    /// <summary>The declared module of every node of the graph, by its top-level type.</summary>
    public int[] Assign(CodeGraph graph)
    {
        var byTop = new Dictionary<int, int>();
        var result = new int[graph.Count];
        for (var node = 0; node < graph.Count; node++)
        {
            var top = graph[node].Top;
            if (!byTop.TryGetValue(top, out var module))
            {
                module = ModuleOf(NamespaceOf(graph[top].Name), graph[top].Project);
                byTop[top] = module;
            }

            result[node] = module;
        }

        return result;
    }
}
