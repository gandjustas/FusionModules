using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FusionModules.Tool;

/// <summary>
/// What puts each assembly on a project's compile path, by obj/project.assets.json: the packages, projects and shared frameworks it references
/// and what they bring. A reference may name nothing and still bring a package the code uses: Mailing named no type of Core, and had
/// ILogger from Core's packages alone (fullstackhero's starter kit) — the advice to remove the reference did not compile.
/// </summary>
internal sealed class CompilePath
{
    private readonly Dictionary<string, HashSet<string>> brings = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<string>> assemblies = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> direct = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> projects = new(StringComparer.OrdinalIgnoreCase);

    private string own = "";

    private const string Framework = "framework:";

    /// <summary>Null when there is no assets file, or one that cannot be read: what the packages bring is then not known.</summary>
    public static CompilePath? Read(string file)
    {
        try
        {
            return File.Exists(file) ? Parse(File.ReadAllText(file), Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(file)))!) : null;
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <param name="json">The assets file.</param>
    /// <param name="directory">The project's directory, which the paths of the projects are relative to, where the file does not say it.</param>
    internal static CompilePath Parse(string json, string directory)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var path = new CompilePath();
        static IEnumerable<JsonProperty> Members(JsonElement element, string name) =>
            element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object ? value.EnumerateObject() : [];

        foreach (var library in Members(root, "targets").SelectMany(target => target.Value.EnumerateObject()))
        {
            var name = library.Name.Split('/')[0];
            var brought = path.brings.TryGetValue(name, out var known) ? known : path.brings[name] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            brought.UnionWith(Members(library.Value, "dependencies").Select(dependency => dependency.Name));
            if (library.Value.TryGetProperty("frameworkReferences", out var frameworks) && frameworks.ValueKind == JsonValueKind.Array)
            {
                brought.UnionWith(frameworks.EnumerateArray().Select(framework => Framework + framework.GetString()));
            }

            var files = path.assemblies.TryGetValue(name, out var had) ? had : path.assemblies[name] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            files.UnionWith(Members(library.Value, "compile").Select(compiled => compiled.Name).Where(compiled => compiled.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                .Select(compiled => Path.GetFileNameWithoutExtension(compiled)));
        }

        if (root.TryGetProperty("project", out var project))
        {
            if (project.TryGetProperty("restore", out var restore) && restore.TryGetProperty("projectPath", out var projectPath) && projectPath.GetString() is { Length: > 0 } itself)
            {
                path.own = Path.GetFullPath(itself);
                directory = Path.GetDirectoryName(path.own) ?? directory;
            }

            foreach (var framework in Members(project, "frameworks"))
            {
                path.direct.UnionWith(Members(framework.Value, "dependencies").Select(dependency => dependency.Name));
                path.direct.UnionWith(Members(framework.Value, "frameworkReferences").Select(reference => Framework + reference.Name));
            }

            foreach (var library in Members(root, "libraries").Where(library => library.Value.TryGetProperty("msbuildProject", out _)))
            {
                path.projects[Path.GetFullPath(Path.Combine(directory, library.Value.GetProperty("msbuildProject").GetString()!.Replace('\\', Path.DirectorySeparatorChar)))] = library.Name.Split('/')[0];
            }

            foreach (var reference in Members(restore, "frameworks").SelectMany(framework => Members(framework.Value, "projectReferences")))
            {
                if (path.projects.TryGetValue(Path.GetFullPath(reference.Name), out var name))
                {
                    path.direct.Add(name);
                }
            }
        }

        return path;
    }

    /// <summary>The assemblies that leave the compile path with these references between projects, given by their paths: nothing else brings them.</summary>
    public HashSet<string> Without(IReadOnlyCollection<(string From, string To)> references)
    {
        var cut = new HashSet<(string From, string To)>();
        var left = new HashSet<string>(direct, StringComparer.OrdinalIgnoreCase);
        foreach (var (from, to) in references)
        {
            if (!projects.TryGetValue(Path.GetFullPath(to), out var name))
            {
                continue;
            }

            if (Path.GetFullPath(from).Equals(own, StringComparison.OrdinalIgnoreCase))
            {
                left.Remove(name);
            }
            else if (projects.TryGetValue(Path.GetFullPath(from), out var user))
            {
                cut.Add((user, name));
            }
        }

        var all = Assemblies(direct, []);
        all.ExceptWith(Assemblies(left, cut));
        return all;
    }

    private HashSet<string> Assemblies(IEnumerable<string> start, HashSet<(string From, string To)> cut)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var stack = new Stack<string>(start);
        while (stack.TryPop(out var name))
        {
            if (!seen.Add(name))
            {
                continue;
            }

            if (name.StartsWith(Framework, StringComparison.Ordinal))
            {
                found.UnionWith(Modularize.PackageAssets.FrameworkAssemblies(name[Framework.Length..]));
                continue;
            }

            if (assemblies.TryGetValue(name, out var files))
            {
                found.UnionWith(files);
            }

            if (brings.TryGetValue(name, out var brought))
            {
                foreach (var next in brought.Where(next => cut.Count == 0 || !cut.Any(edge =>
                    edge.From.Equals(name, StringComparison.OrdinalIgnoreCase) && edge.To.Equals(next, StringComparison.OrdinalIgnoreCase))))
                {
                    stack.Push(next);
                }
            }
        }

        return found;
    }
}

/// <summary>Whether one project's source compiles without references to projects but for the usings left over: the proof of the advice to remove one.</summary>
internal sealed class WithoutReferences(Compilation compilation, string assetsFile)
{
    private readonly Lazy<CompilePath?> path = new(() => CompilePath.Read(assetsFile));

    // What the source needs at all, asked once: most of what goes away is not among it, and then there is nothing to compile again.
    private readonly Lazy<HashSet<string>> used = new(() => compilation.GetUsedAssemblyReferences()
        .Select(compilation.GetAssemblyOrModuleSymbol).OfType<IAssemblySymbol>().Select(assembly => assembly.Name).ToHashSet(StringComparer.OrdinalIgnoreCase));

    // An error the source has with the references too says nothing about them.
    private readonly Lazy<HashSet<string>> errorsBefore = new(() => Errors(compilation));

    /// <param name="projects">The assemblies of the projects that no longer reach this one.</param>
    /// <param name="references">The references taken out, by the paths of their projects: the packages that only they bring go too.</param>
    public bool Compile(IEnumerable<string> projects, IReadOnlyCollection<(string From, string To)> references)
    {
        var gone = new HashSet<string>(projects, StringComparer.OrdinalIgnoreCase);
        if (path.Value is { } brought)
        {
            gone.UnionWith(brought.Without(references));
        }

        if (gone.Count == 0 || !gone.Overlaps(used.Value))
        {
            return true;
        }

        var left = compilation.RemoveReferences(compilation.References.Where(reference =>
            compilation.GetAssemblyOrModuleSymbol(reference) is IAssemblySymbol assembly && gone.Contains(assembly.Name)));
        return Errors(left).IsSubsetOf(errorsBefore.Value);
    }

    /// <summary>The errors of a compilation outside its usings, each with its place.</summary>
    private static HashSet<string> Errors(Compilation compilation) =>
        compilation.GetDiagnostics()
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error && !InUsing(diagnostic.Location))
            .Select(diagnostic => $"{diagnostic.Id} {diagnostic.Location.SourceTree?.FilePath} {diagnostic.Location.SourceSpan}").ToHashSet(StringComparer.Ordinal);

    private static bool InUsing(Location location) =>
        location.SourceTree is { } tree && tree.GetRoot().FindNode(location.SourceSpan).AncestorsAndSelf().Any(node => node is UsingDirectiveSyntax);
}
