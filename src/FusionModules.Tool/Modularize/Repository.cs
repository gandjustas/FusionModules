using System.Text.RegularExpressions;

namespace FusionModules.Tool.Modularize;

/// <summary>
/// What the repository's own files say that the steps must follow: the central package versions, and analyzer severities raised
/// for every rule. Read from the solution's root; a test builds one by hand.
/// </summary>
internal sealed partial class Repository
{
    /// <summary>Whether a Directory.Packages.props manages the versions (NU1010 for a reference without a PackageVersion).</summary>
    public bool Central { get; init; }

    /// <summary>The PackageVersion items of Directory.Packages.props: id → version.</summary>
    public Dictionary<string, string> CentralVersions { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Where every analyzer diagnostic is raised to an error: "file: line". The Info rules FusionModules has then fail the build.</summary>
    public List<string> RaisedToError { get; init; } = [];

    public static Repository Read(string root)
    {
        // The Directory.Packages.props MSBuild finds for the solution, in its folder or above, and only when it manages the versions.
        var central = CentralPackages.For(root);
        var raised = new List<string>();
        foreach (var name in new[] { ".editorconfig", ".globalconfig" })
        {
            var path = Path.Combine(root, name);
            if (File.Exists(path))
            {
                raised.AddRange(RaisedLines(File.ReadAllText(path)).Select(line => $"{name}: {line}"));
            }
        }

        return new Repository { Central = central.On, CentralVersions = central.On ? central.Versions : new(StringComparer.OrdinalIgnoreCase), RaisedToError = raised };
    }

    /// <summary>The lines of an .editorconfig or .globalconfig that raise every analyzer diagnostic, or FusionModules' usage category, to error.</summary>
    internal static IEnumerable<string> RaisedLines(string text) =>
        text.Split('\n').Select(line => line.Trim()).Where(line => RaisedToErrorLine().IsMatch(line));

    [GeneratedRegex(@"^dotnet_analyzer_diagnostic\.(category-FusionModules\.Usage\.)?severity\s*=\s*error\b", RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture)]
    private static partial Regex RaisedToErrorLine();
}
