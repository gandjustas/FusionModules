using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace FusionModules.Tool;

/// <summary>
/// What a project references, read from its file and from the nearest Directory.Build.props, Directory.Build.targets and
/// Directory.Packages.props, as MSBuild would add it — without evaluating the project, whose files convert and join may
/// hold changed in memory. One reader for every step that asks.
/// </summary>
internal static partial class ProjectReferences
{
    private static readonly string[] BuildImports = ["Directory.Build.props", "Directory.Build.targets"];

    /// <summary>The projects a project's own file references, as full paths; none for a file that is not there or is not XML.</summary>
    public static List<string> Own(string projectFile) => Document(projectFile) is { } project ? Own(projectFile, project) : [];

    /// <summary>The projects a project references: its own file's, and those the files above it add.</summary>
    public static List<string> Direct(string projectFile) =>
        Document(projectFile) is { } project ? [.. Own(projectFile, project), .. Implicit(projectFile, project)] : [];

    /// <summary>The directories a project's code reaches: its own and its project references', transitively.</summary>
    public static List<string> Reach(string projectFile)
    {
        var reached = new List<string>();
        var queue = new Queue<string>([Path.GetFullPath(projectFile)]);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (queue.TryDequeue(out var next))
        {
            if (!visited.Add(next) || !Files.Exists(next))
            {
                continue;
            }

            // A project file that is not XML: what it reaches is not known; its own directory stands.
            reached.Add(Path.GetDirectoryName(next)!);
            foreach (var reference in Direct(next))
            {
                queue.Enqueue(reference);
            }
        }

        return reached;
    }

    /// <summary>
    /// Whether a project has FusionModules by any way — the package, or the one for EF Core which brings it, its project, its
    /// assembly —, in its own file or from a file above it whose condition holds.
    /// </summary>
    public static bool HasFusionModules(string projectFile) => HasFusionModulesItself(projectFile) ||
        (Document(projectFile) is { } project && FromAbove(projectFile, project, [.. BuildImports, "Directory.Packages.props"]).Any(item => NamesFusionModules(item.Item)));

    /// <summary>Whether a project's own file references FusionModules only under a condition: which ones hold is MSBuild's to say.</summary>
    public static bool HasFusionModulesOnCondition(string projectFile) =>
        Document(projectFile)?.Descendants().Where(NamesFusionModules).ToList() is { Count: > 0 } items && items.TrueForAll(item => item.AncestorsAndSelf().Any(element => element.Attribute("Condition") is not null));

    /// <summary>Whether a project's own file references FusionModules.</summary>
    public static bool HasFusionModulesItself(string projectFile) => Document(projectFile)?.Descendants().Any(NamesFusionModules) == true;

    private static bool NamesFusionModules(XElement item) =>
        item.Name.LocalName is "PackageReference" or "GlobalPackageReference" or "Reference" or "ProjectReference" &&
        Includes(item).Any(include => IsFusionModules(item.Name.LocalName, include));

    /// <summary>Whether an item is FusionModules or its package for EF Core, which brings it: the package, the project or the assembly.</summary>
    public static bool IsFusionModules(string type, string include) =>
        (type == "ProjectReference" ? Path.GetFileNameWithoutExtension(include.Replace('\\', '/')) : include.Split(',')[0].Trim()) is var name &&
        (name.Equals("FusionModules", StringComparison.OrdinalIgnoreCase) || name.Equals("FusionModules.EntityFrameworkCore", StringComparison.OrdinalIgnoreCase));

    private static IEnumerable<string> Includes(XElement item) =>
        ((string?)item.Attribute("Include") ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static XDocument? Document(string file)
    {
        try
        {
            return Files.Exists(file) ? XDocument.Parse(Files.ReadAllText(file)) : null;
        }
        catch (System.Xml.XmlException)
        {
            // The build says what is wrong with it; what it adds is not known here.
            return null;
        }
    }

    private static List<string> Own(string projectFile, XDocument project)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(projectFile))!;
        return [.. project.Descendants().Where(element => element.Name.LocalName == "ProjectReference")
            .SelectMany(Includes).SelectMany(include => Matched(directory, InFull(include, projectFile)))];
    }

    /// <summary>The pattern a project's own file references another by — `..\BuildingBlocks\src\**\*.csproj` —; null where it names it.</summary>
    public static string? PatternOf(string projectFile, string referenced) =>
        Document(projectFile)?.Descendants().Where(element => element.Name.LocalName == "ProjectReference").SelectMany(Includes)
            .FirstOrDefault(include => include.IndexOfAny(Wildcards) >= 0 && Matched(Path.GetDirectoryName(Path.GetFullPath(projectFile))!, include).Contains(Path.GetFullPath(referenced), StringComparer.OrdinalIgnoreCase));

    private static readonly char[] Wildcards = ['*', '?'];

    /// <summary>The projects an Include stands for: the one it names, or those its pattern matches, as MSBuild reads *, ? and **.</summary>
    private static IEnumerable<string> Matched(string directory, string include)
    {
        include = include.Replace('\\', '/');
        var wildcard = include.IndexOfAny(Wildcards);
        if (wildcard < 0)
        {
            return [Path.GetFullPath(Path.Combine(directory, include))];
        }

        var fixedPart = include[..(include.LastIndexOf('/', wildcard) + 1)];
        var from = Path.GetFullPath(Path.Combine(directory, fixedPart));
        var pattern = new Regex("^" + Regex.Escape(include[fixedPart.Length..]).Replace(@"\*\*/", "(?:.*/)?", StringComparison.Ordinal)
            .Replace(@"\*", "[^/]*", StringComparison.Ordinal).Replace(@"\?", "[^/]", StringComparison.Ordinal) + "$", RegexOptions.IgnoreCase);
        return SourceTree.Files(from, "*.*proj").Where(file => pattern.IsMatch(Path.GetRelativePath(from, file).Replace('\\', '/')));
    }

    /// <summary>
    /// The project references the files above a project add to it: mgms' services reach shared/utils by
    /// `&lt;ProjectReference Include="$(MSBuildThisFileDirectory)shared\utils\…" /&gt;` under
    /// `Condition="'$(MinigmzService)' == 'true'"` — admin's statements, unseen there, were not dice's, and the
    /// builder's body stood twice in the host's program (round 5, 1.7).
    /// </summary>
    private static IEnumerable<string> Implicit(string projectFile, XDocument project)
    {
        foreach (var (file, item) in FromAbove(projectFile, project, BuildImports).Where(item => item.Item.Name.LocalName == "ProjectReference"))
        {
            // As MSBuild has it: a relative path of an imported file is the project's, not the file's.
            foreach (var reference in Includes(item).Select(include => InFull(include, file)).Where(include => !include.Contains("$(", StringComparison.Ordinal))
                         .SelectMany(include => Matched(Path.GetDirectoryName(Path.GetFullPath(projectFile))!, include)))
            {
                yield return reference;
            }
        }
    }

    /// <summary>An Include with the directory of the file it is written in, where it says $(MSBuildThisFileDirectory).</summary>
    private static string InFull(string include, string file) =>
        include.Replace("$(MSBuildThisFileDirectory)", Path.GetDirectoryName(Path.GetFullPath(file))! + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The items the nearest files of these names above a project add to it: those whose condition —
    /// `'$(Name)' == 'value'`, by the project's property, or the files' — holds, or which cannot be told here.
    /// </summary>
    private static List<(string File, XElement Item)> FromAbove(string projectFile, XDocument project, IEnumerable<string> names)
    {
        var documents = names.Select(name => Nearest(Path.GetDirectoryName(projectFile)!, name)).OfType<string>()
            .Select(file => (File: file, Document: Document(file))).Where(pair => pair.Document is not null).ToList();

        string? Property(string name) =>
            documents.Select(pair => pair.Document!).Prepend(project)
                .SelectMany(document => document.Descendants().Where(element => element.Name.LocalName == name && element.Parent?.Name.LocalName == "PropertyGroup"))
                .Select(element => element.Value.Trim()).FirstOrDefault();

        bool Holds(XElement element) =>
            element.AncestorsAndSelf().Select(item => (string?)item.Attribute("Condition")).OfType<string>().All(condition =>
                PropertyCondition().Match(condition) is not { Success: true } match ||
                string.Equals(Property(match.Groups["name"].Value) ?? string.Empty, match.Groups["value"].Value, StringComparison.OrdinalIgnoreCase) == (match.Groups["op"].Value == "=="));

        return [.. documents.SelectMany(pair => pair.Document!.Descendants()
            .Where(element => element.Parent?.Name.LocalName == "ItemGroup" && Holds(element)).Select(element => (pair.File, element)))];
    }

    /// <summary>The nearest file of a name in a directory or above it, as MSBuild imports Directory.Build.props.</summary>
    private static string? Nearest(string directory, string name)
    {
        for (var current = directory; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
        {
            var file = Path.Combine(current, name);
            if (Files.Exists(file))
            {
                return file;
            }
        }

        return null;
    }

    [GeneratedRegex(@"^\s*'\$\((?<name>\w+)\)'\s*(?<op>==|!=)\s*'(?<value>[^']*)'\s*$", RegexOptions.ExplicitCapture)]
    private static partial Regex PropertyCondition();
}
