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

    /// <summary>The projects a project's own file references, on a condition or not, as full paths; none for a file that is not there or is not XML.</summary>
    public static List<string> Own(string projectFile) =>
        Document(projectFile) is { } project ? Referenced(projectFile, OwnItems(projectFile, project), new Conditions(projectFile, project)) : [];

    /// <summary>The projects a project's own file references whatever the build: no condition is on them, and none that may hold takes them away.</summary>
    public static List<string> Always(string projectFile) =>
        Document(projectFile) is { } project ? Referenced(projectFile, OwnItems(projectFile, project).Where(item => item.Item.Attribute("Include") is null || !IsOnCondition(item.Item)), new Conditions(projectFile, project), always: true) : [];

    /// <summary>The names a project's own file references another by, on a condition or not: its Aliases; null for none.</summary>
    public static string? AliasesOf(string projectFile, string referenced) =>
        Document(projectFile) is { } project && OwnItems(projectFile, project).Select(item => item.Item)
            .FirstOrDefault(item => Referenced(projectFile, [(projectFile, item)], new Conditions(projectFile, project)).Contains(Path.GetFullPath(referenced), StringComparer.OrdinalIgnoreCase)) is { } found
            ? ProjectXml.Metadata(found, "Aliases").Select(ProjectXml.ValueOf).FirstOrDefault() : null;

    /// <summary>
    /// The projects a project references: its own file's, and those the files above it add: a Directory.Build.props may give
    /// each service a shared project by `&lt;ProjectReference Include="$(MSBuildThisFileDirectory)shared\…" /&gt;` on a property the
    /// service sets. Unseen, the services' calls into it were not one call, and stood twice in the host's program.
    /// </summary>
    public static List<string> Direct(string projectFile)
    {
        if (Document(projectFile) is not { } project)
        {
            return [];
        }

        // In MSBuild's order: Directory.Build.props, the project, Directory.Build.targets. A Remove takes what is before it.
        var above = FromAbove(projectFile, project, BuildImports).Where(item => item.Item.Name.LocalName == "ProjectReference").ToLookup(item => item.File.EndsWith(".props", StringComparison.OrdinalIgnoreCase));
        return Referenced(projectFile, [.. above[true], .. OwnItems(projectFile, project), .. above[false]], new Conditions(projectFile, project));
    }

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
        Document(projectFile)?.Descendants().Where(NamesFusionModules).ToList() is { Count: > 0 } items && items.TrueForAll(IsOnCondition);

    private static bool IsOnCondition(XElement item) => item.AncestorsAndSelf().Any(element => element.Attribute("Condition") is not null || IsOtherwise(element));

    /// <summary>What a Choose has where none of its conditions holds.</summary>
    private static bool IsOtherwise(XElement element) => element.Name.LocalName == "Otherwise";

    /// <summary>Whether a project's own file references FusionModules.</summary>
    public static bool HasFusionModulesItself(string projectFile) => Document(projectFile)?.Descendants().Any(NamesFusionModules) == true;

    private static bool NamesFusionModules(XElement item) =>
        item.Name.LocalName is "PackageReference" or "GlobalPackageReference" or "Reference" or "ProjectReference" &&
        Includes(item).Any(include => IsFusionModules(item.Name.LocalName, include));

    /// <summary>Whether an item is FusionModules or its package for EF Core, which brings it: the package, the project or the assembly.</summary>
    public static bool IsFusionModules(string type, string include) =>
        (type == "ProjectReference" ? Path.GetFileNameWithoutExtension(include.Replace('\\', '/')) : include.Split(',')[0].Trim()) is var name &&
        (name.Equals("FusionModules", StringComparison.OrdinalIgnoreCase) || name.Equals("FusionModules.EntityFrameworkCore", StringComparison.OrdinalIgnoreCase));

    private static string[] Includes(XElement item) => ProjectXml.Names(item, "Include");

    private static XDocument? Document(string file) => Files.Exists(file) ? ProjectXml.Parse(Files.ReadAllText(file)) : null;

    private static IEnumerable<(string File, XElement Item)> OwnItems(string projectFile, XDocument project) =>
        ProjectXml.Items(project, "ProjectReference").Select(item => (projectFile, item));

    /// <summary>
    /// What ProjectReference items, in their order, come to: each Include less its Exclude, and less a Remove after it. The project's own
    /// first. A pattern that covers the project itself gives no reference to it: MSBuild would refuse one. What cannot be told here — a condition,
    /// a property in a path — takes nothing away; for the references there are <paramref name="always"/>, it takes away what it may.
    /// </summary>
    private static List<string> Referenced(string projectFile, IEnumerable<(string File, XElement Item)> items, Conditions conditions, bool always = false)
    {
        var self = Path.GetFullPath(projectFile);
        var directory = Path.GetDirectoryName(self)!;
        var found = new List<(string Project, bool Own)>();

        // As MSBuild has it: a relative path of an imported file is the project's, not the file's.
        IEnumerable<string> Projects(XElement item, string attribute, string file) =>
            ProjectXml.Names(item, attribute).Select(value => InFull(value, file)).Where(value => !IsExpression(value)).SelectMany(value => Matched(directory, value));
        bool MayBeAny(XElement item, string attribute, string file) => always && ProjectXml.Names(item, attribute).Any(value => IsExpression(InFull(value, file)));

        foreach (var (file, item) in items)
        {
            if (item.Attribute("Remove") is { } remove)
            {
                if (conditions.Hold(item) ?? always)
                {
                    var removed = Projects(item, "Remove", file).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    var all = remove.Value.Trim() == "@(ProjectReference)" || MayBeAny(item, "Remove", file);
                    found.RemoveAll(reference => all || removed.Contains(reference.Project));
                }

                continue;
            }

            if (MayBeAny(item, "Exclude", file))
            {
                continue;
            }

            found.AddRange(Projects(item, "Include", file).Except(Projects(item, "Exclude", file).Append(self), StringComparer.OrdinalIgnoreCase).Select(project => (project, file == projectFile)));
        }

        return [.. found.Where(reference => reference.Own).Concat(found.Where(reference => !reference.Own)).Select(reference => reference.Project)];
    }

    private static bool IsExpression(string value) => value.Contains("$(", StringComparison.Ordinal) || value.Contains("@(", StringComparison.Ordinal);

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

    /// <summary>An Include with the directory of the file it is written in, where it says $(MSBuildThisFileDirectory).</summary>
    private static string InFull(string include, string file) =>
        include.Replace("$(MSBuildThisFileDirectory)", Path.GetDirectoryName(Path.GetFullPath(file))! + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The items the nearest files of these names above a project add to it: those whose condition —
    /// `'$(Name)' == 'value'`, by the project's property, or the files' — holds, or which cannot be told here.
    /// </summary>
    private static List<(string File, XElement Item)> FromAbove(string projectFile, XDocument project, IEnumerable<string> names)
    {
        var documents = DocumentsAbove(projectFile, names);
        var conditions = new Conditions(projectFile, project, [.. documents.Select(pair => pair.Document)]);
        return [.. documents.SelectMany(pair => pair.Document.Descendants()
            .Where(element => element.Parent?.Name.LocalName == "ItemGroup" && conditions.Hold(element) != false).Select(element => (pair.File, element)))];
    }

    private static List<(string File, XDocument Document)> DocumentsAbove(string projectFile, IEnumerable<string> names) =>
        [.. names.Select(name => Nearest(Path.GetDirectoryName(projectFile)!, name)).OfType<string>()
            .Select(file => (File: file, Document: Document(file))).Where(pair => pair.Document is not null).Select(pair => (pair.File, pair.Document!))];

    /// <summary>What can be told of a condition without MSBuild: `'$(Name)' == 'value'`, by the property the project or a file above it sets.</summary>
    private sealed class Conditions(string projectFile, XDocument project, List<XDocument>? above = null)
    {
        /// <summary>What the build itself is given or finds out: not empty because no file here sets it.</summary>
        private static readonly HashSet<string> OfTheBuild = new(StringComparer.OrdinalIgnoreCase) { "Configuration", "Platform", "TargetFramework", "RuntimeIdentifier", "OS", "SolutionName", "SolutionDir" };

        private readonly Lazy<List<XDocument>> documents = new(() => [project, .. above ?? [.. DocumentsAbove(projectFile, BuildImports).Select(pair => pair.Document)]]);

        /// <summary>Whether the conditions on an item hold; null where they cannot be told here.</summary>
        public bool? Hold(XElement item)
        {
            var each = item.AncestorsAndSelf().Where(IsOtherwise).Select(_ => (bool?)null)
                .Concat(item.AncestorsAndSelf().Select(element => (string?)element.Attribute("Condition")).OfType<string>().Select(Holds)).ToList();
            return each.Contains(false) ? false : each.Contains(null) ? null : true;
        }

        private bool? Holds(string condition) =>
            PropertyCondition().Match(condition) is { Success: true } match && Property(match.Groups["name"].Value) is { } value
                ? string.Equals(value, match.Groups["value"].Value, StringComparison.OrdinalIgnoreCase) == (match.Groups["op"].Value == "==")
                : null;

        /// <summary>The names being looked up: one set on a condition on itself, by another, is not told here.</summary>
        private readonly HashSet<string> asked = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>A property as the project sets it, else a file above it, else its default there; null where a condition that cannot be told decides.</summary>
        private string? Property(string name)
        {
            if (name.Equals("MSBuildProjectName", StringComparison.OrdinalIgnoreCase))
            {
                return Path.GetFileNameWithoutExtension(projectFile);
            }

            if (!asked.Add(name))
            {
                return null;
            }

            try
            {
                string? byDefault = null;
                foreach (var document in documents.Value)
                {
                    string? value = null;
                    foreach (var setting in ProjectXml.Properties(document, name))
                    {
                        if (IsDefault(setting, name))
                        {
                            byDefault ??= setting.Value.Trim();
                        }
                        else if (Hold(setting) is not { } holds)
                        {
                            return null;
                        }
                        else if (holds)
                        {
                            value = setting.Value.Trim();
                        }
                    }

                    if (value is not null)
                    {
                        return IsExpression(value) ? null : value;
                    }
                }

                return byDefault is not null ? IsExpression(byDefault) ? null : byDefault
                    : OfTheBuild.Contains(name) || name.StartsWith("MSBuild", StringComparison.OrdinalIgnoreCase) ? null : string.Empty;
            }
            finally
            {
                asked.Remove(name);
            }
        }

        /// <summary>`Condition="'$(X)' == ''"`: what X is where nothing has set it.</summary>
        private static bool IsDefault(XElement setting, string name) =>
            setting.AncestorsAndSelf().Select(element => (string?)element.Attribute("Condition")).OfType<string>().ToList() is { Count: 1 } conditions &&
            PropertyCondition().Match(conditions[0]) is { Success: true } match && match.Groups["name"].Value.Equals(name, StringComparison.OrdinalIgnoreCase) && match.Groups["op"].Value == "==" && match.Groups["value"].Value.Length == 0;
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
