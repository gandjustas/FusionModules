using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FusionModules.Tool;

/// <summary>
/// A project added to a solution's text, .slnx or .sln, as `dotnet sln add` would add it — written by
/// hand, because `dotnet sln add` refuses a solution it finds wrong anywhere else (a folder holding
/// two projects of one file name), and writes nothing then.
/// </summary>
internal static partial class SolutionFile
{
    /// <summary>
    /// The projects the configuration join and `dotnet build` build does not: Debug, any platform (a
    /// library's Debug|x86 without Build.0 is an old .sln's usual). Of a filter, those of its projects that its solution says so of.
    /// </summary>
    internal static IEnumerable<(string Project, int Line, string Configuration)> NotBuiltInDebug(string solutionPath) =>
        SolutionReader.FilteredSolution(solutionPath) is { } filtered
            ? NotBuiltInDebug(filtered).Where(entry => SolutionReader.FilterProjects(solutionPath).Contains(entry.Project, StringComparer.OrdinalIgnoreCase))
            : NotBuilt(Files.ReadAllText(solutionPath), solutionPath)
            .Where(entry => entry.Configuration is "every configuration" || (entry.Configuration.StartsWith("Debug", StringComparison.OrdinalIgnoreCase) &&
                                                                              (entry.Configuration.Contains('*', StringComparison.Ordinal) || entry.Configuration.Contains("Any CPU", StringComparison.OrdinalIgnoreCase) || !entry.Configuration.Contains('|', StringComparison.Ordinal))));

    /// <summary>
    /// The projects a configuration of the solution does not build — .slnx's &lt;Build Project="false"/&gt;,
    /// .sln's ActiveCfg without its Build.0 —, each with the line that says so and the configuration.
    /// </summary>
    internal static List<(string Project, int Line, string Configuration)> NotBuilt(string text, string solutionPath)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(solutionPath))!;
        var found = new List<(string, int, string)>();
        var lines = text.Split('\n');
        if (solutionPath.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase))
        {
            string? project = null;
            for (var index = 0; index < lines.Length; index++)
            {
                if (SlnxProject().Match(lines[index]) is { Success: true } opened)
                {
                    project = opened.Groups["self"].Success ? null : opened.Groups["path"].Value;
                    continue;
                }

                if (lines[index].Contains("</Project>", StringComparison.Ordinal))
                {
                    project = null;
                }
                else if (project is not null && SlnxNotBuilt().Match(lines[index]) is { Success: true } build)
                {
                    found.Add((Path.GetFullPath(Path.Combine(directory, project.Replace('\\', '/'))), index + 1, build.Groups["solution"].Success ? build.Groups["solution"].Value : "every configuration"));
                }
            }

            return found;
        }

        var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines)
        {
            if (SlnProject().Match(line) is { Success: true } declared && declared.Groups["path"].Value.EndsWith("proj", StringComparison.OrdinalIgnoreCase))
            {
                paths[declared.Groups["id"].Value] = Path.GetFullPath(Path.Combine(directory, declared.Groups["path"].Value.Replace('\\', '/')));
            }
        }

        var built = lines.Select(line => SlnConfiguration().Match(line)).Where(match => match.Success && match.Groups["what"].Value == "Build.0")
            .Select(match => $"{match.Groups["id"].Value}|{match.Groups["configuration"].Value}").ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < lines.Length; index++)
        {
            if (SlnConfiguration().Match(lines[index]) is { Success: true } active && active.Groups["what"].Value == "ActiveCfg" &&
                paths.TryGetValue(active.Groups["id"].Value, out var path) && !built.Contains($"{active.Groups["id"].Value}|{active.Groups["configuration"].Value}"))
            {
                found.Add((path, index + 1, active.Groups["configuration"].Value));
            }
        }

        return found;
    }

    [GeneratedRegex(@"<Project\s+Path=""(?<path>[^""]+)""[^>]*?(?<self>/)?>")]
    private static partial Regex SlnxProject();

    [GeneratedRegex(@"<Build\b(?=[^>]*\bProject=""false"")(?:[^>]*\bSolution=""(?<solution>[^""]+)"")?[^>]*/?>")]
    private static partial Regex SlnxNotBuilt();

    [GeneratedRegex(@"^Project\(""\{[^}]+\}""\)\s*=\s*""[^""]*"",\s*""(?<path>[^""]+)"",\s*""(?<id>\{[^}]+\})""")]
    private static partial Regex SlnProject();

    [GeneratedRegex(@"^\s*(?<id>\{[^}]+\})\.(?<configuration>[^.]+(?:\.[^.=]+)*?)\.(?<what>ActiveCfg|Build\.0)\s*=")]
    private static partial Regex SlnConfiguration();

    /// <summary>The C# project type of a .sln, for SDK-style projects.</summary>
    private const string CSharpProjectType = "9A19103F-16F7-4668-BE54-9A1E7A4F7556";

    /// <summary>
    /// A solution filter's text with the project in it, named from its solution's folder as the others are; the same text when it
    /// is there already. The rest of the text stays as it was written.
    /// </summary>
    public static string WithProjectInFilter(string text, string filterPath, string solutionPath, string projectPath)
    {
        var name = Path.GetFileName(filterPath);
        var relative = Path.GetRelativePath(Path.GetDirectoryName(solutionPath)!, projectPath).Replace('\\', '/');
        var bytes = Encoding.UTF8.GetBytes(text);
        var reader = new Utf8JsonReader(bytes, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var (inProjects, forward, open, start, end) = (false, false, -1, -1, -1);
        while (reader.Read())
        {
            if (!inProjects)
            {
                inProjects = reader.TokenType == JsonTokenType.PropertyName && reader.CurrentDepth == 2 && reader.ValueTextEquals("projects");
            }
            else if (reader.TokenType == JsonTokenType.StartArray)
            {
                open = (int)reader.BytesConsumed;
            }
            else if (reader.TokenType == JsonTokenType.String && open >= 0)
            {
                var project = reader.GetString()!;
                if (string.Equals(project.Replace('\\', '/'), relative, StringComparison.OrdinalIgnoreCase))
                {
                    return text;
                }

                forward |= project.Contains('/', StringComparison.Ordinal);
                (start, end) = ((int)reader.TokenStartIndex, (int)reader.BytesConsumed);
            }
            else
            {
                break;
            }
        }

        if (open < 0)
        {
            throw new InventoryInputException($"{name} has no list of projects: the host cannot be added to it.");
        }

        var added = $"\"{(forward ? relative : relative.Replace("/", @"\\", StringComparison.Ordinal))}\"";
        if (start < 0)
        {
            return string.Concat(Encoding.UTF8.GetString(bytes, 0, open), added, Encoding.UTF8.GetString(bytes, open, bytes.Length - open));
        }

        // On a line of its own where the last one is, beside it where it is not.
        var before = Encoding.UTF8.GetString(bytes, 0, start);
        var space = before[(before.TrimEnd().Length)..];
        return string.Concat(Encoding.UTF8.GetString(bytes, 0, end), ",", space, added, Encoding.UTF8.GetString(bytes, end, bytes.Length - end));
    }

    /// <summary>The solution's text with the project in it; the same text when it is there already.</summary>
    public static string WithProject(string text, string solutionPath, string projectPath)
    {
        var relative = Path.GetRelativePath(Path.GetDirectoryName(solutionPath)!, projectPath);
        var newLine = Markers.NewLineOf(text);
        if (text.Replace('\\', '/').Contains(relative.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase))
        {
            return text;
        }

        if (solutionPath.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase))
        {
            var end = text.LastIndexOf("</Solution>", StringComparison.Ordinal);
            return end < 0
                ? throw new InventoryInputException($"{Path.GetFileName(solutionPath)} has no </Solution>: the host cannot be added to it.")
                : string.Concat(text.AsSpan(0, end), $"  <Project Path=\"{relative.Replace('\\', '/')}\" />{newLine}", text.AsSpan(end));
        }

        // A .sln: the project's block before Global, and a build of it in each configuration the solution has.
        var global = GlobalLine().Match(text);
        if (!global.Success)
        {
            throw new InventoryInputException($"{Path.GetFileName(solutionPath)} has no Global section: the host cannot be added to it.");
        }

        var id = Guid.NewGuid().ToString("B").ToUpperInvariant();
        var name = Path.GetFileNameWithoutExtension(projectPath);
        var block = $"Project(\"{{{CSharpProjectType}}}\") = \"{name}\", \"{relative.Replace('/', '\\')}\", \"{id}\"{newLine}EndProject{newLine}";
        text = text.Insert(global.Index, block);

        var configurations = SolutionConfigurations().Match(text);
        var projectSection = ProjectConfigurations().Match(text);
        if (!configurations.Success || !projectSection.Success)
        {
            return text;
        }

        var lines = configurations.Groups["body"].Value.Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.Contains('=', StringComparison.Ordinal))
            .Select(line => line.Split('=')[0].Trim())
            .SelectMany(configuration => new[]
            {
                $"\t\t{id}.{configuration}.ActiveCfg = {configuration}",
                $"\t\t{id}.{configuration}.Build.0 = {configuration}",
            });
        return text.Insert(projectSection.Groups["end"].Index, string.Concat(lines.Select(line => line + newLine)));
    }

    [GeneratedRegex(@"^Global\r?$", RegexOptions.Multiline)]
    private static partial Regex GlobalLine();

    [GeneratedRegex(@"GlobalSection\(SolutionConfigurationPlatforms\)\s*=\s*preSolution(?<body>.*?)EndGlobalSection", RegexOptions.Singleline)]
    private static partial Regex SolutionConfigurations();

    [GeneratedRegex(@"GlobalSection\(ProjectConfigurationPlatforms\)\s*=\s*postSolution.*?(?<end>\t*EndGlobalSection)", RegexOptions.Singleline)]
    private static partial Regex ProjectConfigurations();
}
