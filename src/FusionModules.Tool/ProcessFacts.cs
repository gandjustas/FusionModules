using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FusionModules.Tool;

/// <summary>What convert reads of a solution beside its cards: the process-wide hosted services, modules, build output.</summary>
internal static partial class ProcessFacts
{
    /// <summary>
    /// What one process has one of that several of these services start, by the inventory: a
    /// package's hosted service (MassTransit's bus, Quartz's scheduler) with the statements that
    /// added it, and a hosted service a shared project's method registers for each caller.
    /// </summary>
    internal static ProcessWideFacts ProcessWide(InventoryDocument before, List<HostInfo> services)
    {
        var pendingOnce = new List<(string Type, List<(string Service, string Statement)> Sites)>();
        var pendingShared = new List<(string Assembly, string Method, List<string> Services)>();
        var byType = new Dictionary<string, List<(string Service, string Statement)>>(StringComparer.Ordinal);
        foreach (var host in services)
        {
            if (host.Runtime is not { Statements: { } statements, HostedServices: { } hosted })
            {
                continue;
            }

            foreach (var statement in statements)
            {
                foreach (var index in statement.HostedServices ?? [])
                {
                    var type = hosted[index].Type ?? "";
                    if (hosted[index].Application || type.Length == 0 || !PackageRules.OncePerProcess.IsMatch(type))
                    {
                        continue;
                    }

                    if (StatementText(statement.Id) is { } text)
                    {
                        if (!byType.TryGetValue(type, out var list))
                        {
                            byType[type] = list = [];
                        }

                        if (!list.Any(item => item.Service == host.Service))
                        {
                            list.Add((host.Service, text));
                        }
                    }
                }
            }
        }

        foreach (var (type, sites) in byType.Where(pair => pair.Value.Count > 1))
        {
            // A bus per module: one process, one hosted service for every bus.
            if (PackageRules.IsMultiBus(type, sites.Where(site => !site.Statement.StartsWith('(')).Select(site => site.Statement)))
            {
                continue;
            }

            pendingOnce.Add((type, sites));
        }

        // A hosted service a shared project's method registers — the solution's own event bus — that
        // the host and the services each start: one process would start it once for each.
        var own = services.Select(host => before.Projects.FirstOrDefault(project => project.Path == host.Project)?.AssemblyName ?? Path.GetFileNameWithoutExtension(host.Project)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var solution = before.Projects.Select(project => project.AssemblyName ?? project.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var shared = new Dictionary<(string Assembly, string Method), List<string>>();
        foreach (var host in services)
        {
            foreach (var hosted in host.Runtime?.HostedServices ?? [])
            {
                if (!hosted.Application || hosted.Assembly is not { } assembly || own.Contains(assembly) || !solution.Contains(assembly) ||
                    LambdaMethod.Match(hosted.Factory ?? hosted.Type ?? "") is not { Success: true } method)
                {
                    continue;
                }

                var key = (assembly, method.Groups[1].Value);
                if (!shared.TryGetValue(key, out var callers))
                {
                    shared[key] = callers = [];
                }

                if (!callers.Contains(host.Service))
                {
                    callers.Add(host.Service);
                }
            }
        }

        foreach (var ((assembly, method), callers) in shared.Where(pair => pair.Value.Count > 1))
        {
            pendingShared.Add((assembly, method, callers));
        }

        return new ProcessWideFacts(pendingOnce, pendingShared);
    }

    /// <summary>A statement id's file and position (the instrumentation's "file|position"), while its file is there.</summary>
    private static (string File, int Position)? Parse(string id)
    {
        var bar = id.LastIndexOf('|');
        return bar < 0 || !int.TryParse(id[(bar + 1)..], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var position) || !File.Exists(id[..bar]) ? null : (id[..bar], position);
    }

    /// <summary>A statement's text, from the id its mark carried, while its file is there.</summary>
    internal static string? StatementText(string id)
    {
        if (Parse(id) is not var (file, position))
        {
            return null;
        }

        var root = CSharpSyntaxTree.ParseText(File.ReadAllText(file)).GetCompilationUnitRoot();
        return root.DescendantNodes().OfType<StatementSyntax>().FirstOrDefault(statement => statement.SpanStart == position)?.ToString();
    }

    /// <summary>A statement's place as file:line, the file relative to the root, from the id its mark carried.</summary>
    internal static string? StatementPlace(string id, string root)
    {
        if (Parse(id) is not var (file, position))
        {
            return null;
        }

        var text = File.ReadAllText(file);
        var line = 1 + text.AsSpan(0, Math.Min(position, text.Length)).Count('\n');
        return $"{Relative(root, file)}:{line}";
    }

    /// <summary>A path relative to a folder, with forward slashes.</summary>
    internal static string Relative(string root, string path) => Path.GetRelativePath(root, path).Replace('\\', '/');

    /// <summary>Whether a relative path leads out of the folder it is relative to: `..` and what is below it, another drive; not a folder named `..generated`.</summary>
    internal static bool IsOutside(string relative) => relative is ".." || relative.StartsWith("../", StringComparison.Ordinal) || relative.StartsWith("..\\", StringComparison.Ordinal) || Path.IsPathRooted(relative);

    /// <summary>Whether a project's code has a module class: convert made it a module, now or earlier.</summary>
    internal static bool HasModule(string projectPath) => ModuleClass.Below(Path.GetDirectoryName(projectPath)!).Any();

    /// <summary>The line (0-based) of a text's module class, or -1.</summary>
    internal static int ModuleClassLine(string text) => ModuleClass.In(text)?.Keyword.GetLocation().GetLineSpan().StartLinePosition.Line ?? -1;

    /// <summary>The project file nearest above a file: the first folder up from it with a .csproj — within a directory, where one is given.</summary>
    internal static string? NearestProject(string file, string? within = null)
    {
        var top = within is null ? 0 : Path.GetFullPath(within).TrimEnd(Path.DirectorySeparatorChar).Length;
        for (var directory = Path.GetDirectoryName(Path.GetFullPath(file)); directory is not null && directory.Length >= top; directory = Path.GetDirectoryName(directory))
        {
            // A folder the run made is not on disk yet.
            if (Directory.Exists(directory) && Directory.EnumerateFiles(directory, "*.csproj").FirstOrDefault() is { } project)
            {
                return project;
            }
        }

        return null;
    }

    /// <summary>The line (1-based) a syntax node starts on.</summary>
    internal static int Line(this Microsoft.CodeAnalysis.SyntaxNode node) => node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

    /// <summary>The line (1-based) a token is on.</summary>
    internal static int Line(this Microsoft.CodeAnalysis.SyntaxToken token) => token.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

    [GeneratedRegex(@"\.<(\w+)>b__")]
    private static partial Regex LambdaMethod { get; }
}

/// <summary>What one process has one of: a package's hosted service several services start, by the statements that add it; a shared method that registers a hosted service for each caller.</summary>
internal sealed record ProcessWideFacts(
    List<(string Type, List<(string Service, string Statement)> Sites)> Once,
    List<(string Assembly, string Method, List<string> Services)> Shared);
