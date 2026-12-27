using System.Text.Json;
using System.Text.RegularExpressions;
using NuGet.Versioning;

namespace FusionModules.Tool;

/// <summary>A version a file has beside this tool's.</summary>
internal enum VersionOrder
{
    Lower,
    Same,
    Newer,

    /// <summary>An expression MSBuild gives no version for: taken for a lower one, a newer version would be lowered.</summary>
    Unknown,
}

/// <summary>
/// The versions a solution's files name beside <paramref name="version"/>, this tool's. $(Base)-rc.1 is what MSBuild makes of it in each project
/// <paramref name="readers"/> gives for the file, in every configuration and for every framework it has: higher in one of them, it is higher —
/// written over for Debug, the Release build got a lower package.
/// </summary>
internal sealed partial class VersionOrders(string version, string configuration, Func<string, IEnumerable<string>> readers, Action<string, string> say, CancellationToken cancellationToken)
{
    private readonly NuGetVersion tool = NuGetVersion.Parse(version);

    private readonly Dictionary<(string File, string Written), VersionOrder> known = [];

    /// <summary>The order of a version as a file has it; a higher one and one that cannot be known are said, once.</summary>
    public async Task<VersionOrder> OfAsync(string file, string written)
    {
        written = written.Trim();
        return known.TryGetValue((file, written), out var order) ? order : known[(file, written)] = await FindAsync(file, written);
    }

    private async Task<VersionOrder> FindAsync(string file, string written)
    {
        List<(string Value, string? Build)> values = [(written, null)];
        if (Expression().IsMatch(written))
        {
            values = [.. (await Task.WhenAll(readers(file).Select(project => ValuesAsync(project, written)))).SelectMany(found => found)];
        }

        var orders = values.ConvertAll(value => (value.Value, value.Build, Order: Of(value.Value)));
        if (orders.Find(value => value.Order == VersionOrder.Newer) is { Value: { } newer } higher)
        {
            say(file, $"FusionModules {written}{(newer == written ? string.Empty : $", {newer} in {higher.Build},")} is newer than this tool, {version}: dotnet tool update FusionModules.Tool");
            return VersionOrder.Newer;
        }

        if (orders.Exists(value => value.Order == VersionOrder.Unknown))
        {
            say(file, $"the version of FusionModules is {(written.Length == 0 ? "empty" : written)}, which MSBuild gives no version for, and it stays: make it {version}, the version of this tool, if it is lower");
            return VersionOrder.Unknown;
        }

        return orders.Exists(value => value.Order == VersionOrder.Lower) ? VersionOrder.Lower : VersionOrder.Same;
    }

    private VersionOrder Of(string value)
    {
        // [1.2.3] is that version alone.
        if (NuGetVersion.TryParse(value.TrimStart('[').TrimEnd(']'), out var one))
        {
            return one.CompareTo(tool) switch { < 0 => VersionOrder.Lower, 0 => VersionOrder.Same, _ => VersionOrder.Newer };
        }

        if (value.Length == 0 || Expression().IsMatch(value))
        {
            return VersionOrder.Unknown;
        }

        // A range or 0.* is no one version: made one, but where this tool's is below all of it — (1.2.3, ) has no 1.2.3.
        return VersionRange.TryParse(value, out var range) && range.MinVersion?.CompareTo(tool) is { } least && (least > 0 || (least == 0 && !range.IsMinInclusive))
            ? VersionOrder.Newer : VersionOrder.Lower;
    }

    /// <summary>
    /// A version with the properties it reads as MSBuild has them, a value for each build of a project; what is left of an expression (a
    /// function, an item's metadata) stays in it.
    /// </summary>
    private async Task<List<(string Value, string? Build)>> ValuesAsync(string project, string written)
    {
        var names = Reads().Matches(written).Select(read => read.Groups["name"].Value).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (names.Count == 0 || await PropertiesAsync(project, [.. names, "Configurations", "TargetFrameworks"], configuration, null) is not { } first)
        {
            return [(written, null)];
        }

        static string[] Each(string list) => list.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string?[] frameworks = Each(first["TargetFrameworks"]) is { Length: > 0 } several ? [.. several] : [null];
        var builds = Each(first["Configurations"]).Prepend(configuration).Distinct(StringComparer.OrdinalIgnoreCase).SelectMany(name => frameworks.Select(framework => (Configuration: name, Framework: framework)));
        return [.. await Task.WhenAll(builds.Select(async build =>
        {
            var properties = build.Framework is null && build.Configuration == configuration ? first : await PropertiesAsync(project, names, build.Configuration, build.Framework);
            return (properties is null ? written : Reads().Replace(written, read => properties[read.Groups["name"].Value].Trim()).Trim(), (string?)$"{build.Configuration}{(build.Framework is null ? string.Empty : $" for {build.Framework}")}");
        }))];
    }

    /// <summary>What MSBuild makes of properties in a build of a project; null where it cannot read it.</summary>
    private async Task<Dictionary<string, string>?> PropertiesAsync(string project, List<string> names, string build, string? framework)
    {
        // Of one property MSBuild prints the bare value, of two and more JSON.
        string[] arguments = ["-getProperty:MSBuildProjectName", .. names.Select(name => $"-getProperty:{name}"), .. framework is null ? Array.Empty<string>() : [$"-p:TargetFramework={framework}"]];
        using var document = await FusionPackages.EvaluationAsync(project, build, arguments, cancellationToken);
        return document?.RootElement.GetProperty("Properties").EnumerateObject().ToDictionary(property => property.Name, property => property.Value.GetString() ?? string.Empty, StringComparer.OrdinalIgnoreCase);
    }

    [GeneratedRegex(@"\$\(\s*(?<name>\w+)\s*\)")]
    private static partial Regex Reads();

    [GeneratedRegex(@"[$%@]\(")]
    private static partial Regex Expression();
}
