using System.Security.Cryptography;

namespace FusionModules.Tool;

/// <summary>The C# sources of a solution, by relative path and hash: what an inventory was taken of.</summary>
internal static class SourceFingerprint
{
    public static SortedDictionary<string, string> Of(string root)
    {
        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        // The sources on disk: what an inventory was taken of, whatever convert holds in memory.
        foreach (var file in SourceTree.Files(root).Where(File.Exists))
        {
            using var stream = File.OpenRead(file);
            result[ProcessFacts.Relative(root, file)] = Convert.ToHexString(SHA256.HashData(stream));
        }

        return result;
    }

    /// <summary>The files that differ between a fingerprint and the sources now: changed, added, removed.</summary>
    public static List<string> Changed(SortedDictionary<string, string> before, string root)
    {
        var now = Of(root);
        return [.. now.Where(pair => !before.TryGetValue(pair.Key, out var hash) || hash != pair.Value).Select(pair => pair.Key)
            .Concat(before.Keys.Where(path => !now.ContainsKey(path)))
            .Order(StringComparer.Ordinal)];
    }
}
