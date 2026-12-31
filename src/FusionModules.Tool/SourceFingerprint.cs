using System.Security.Cryptography;

namespace FusionModules.Tool;

/// <summary>The C# sources of a solution, by relative path and hash: what an inventory was taken of.</summary>
internal static class SourceFingerprint
{
    /// <summary>The sources under the root, and those of the projects beside it: an inventory of one project has the projects it references.</summary>
    public static SortedDictionary<string, string> Of(string root, IEnumerable<ProjectInfo>? projects = null)
    {
        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var beside = (projects ?? []).Where(p => ProcessFacts.IsOutside(p.Path)).Select(p => Path.GetDirectoryName(Path.GetFullPath(Path.Combine(root, p.Path)))!).Distinct(StringComparer.OrdinalIgnoreCase);
        // The sources on disk: what an inventory was taken of, whatever convert holds in memory.
        foreach (var file in beside.Prepend(root).SelectMany(folder => SourceTree.Files(folder)).Distinct(StringComparer.OrdinalIgnoreCase).Where(File.Exists))
        {
            using var stream = File.OpenRead(file);
            result[ProcessFacts.Relative(root, file)] = Convert.ToHexString(SHA256.HashData(stream));
        }

        return result;
    }

    /// <summary>The files that differ between a fingerprint and the sources now: changed, added, removed.</summary>
    public static List<string> Changed(SortedDictionary<string, string> before, string root, IEnumerable<ProjectInfo>? projects = null)
    {
        // A fingerprint of an earlier version has the files under the root alone: it says nothing of the others.
        var now = Of(root, before.Keys.Any(ProcessFacts.IsOutside) ? projects : null);
        return [.. now.Where(pair => !before.TryGetValue(pair.Key, out var hash) || hash != pair.Value).Select(pair => pair.Key)
            .Concat(before.Keys.Where(path => !now.ContainsKey(path)))
            .Order(StringComparer.Ordinal)];
    }
}
