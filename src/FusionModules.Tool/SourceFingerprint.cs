using System.Security.Cryptography;

namespace FusionModules.Tool;

/// <summary>The C# sources of a solution, by relative path and hash: what an inventory was taken of.</summary>
internal static class SourceFingerprint
{
    private static readonly string[] Skipped = ["bin", "obj", "artifacts", "node_modules", ".git", ".vs"];

    public static SortedDictionary<string, string> Of(string root)
    {
        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in Files(root))
        {
            using var stream = File.OpenRead(file);
            result[Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/')] = Convert.ToHexString(SHA256.HashData(stream));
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

    private static IEnumerable<string> Files(string directory)
    {
        foreach (var file in Directory.EnumerateFiles(directory, "*.cs"))
        {
            yield return file;
        }

        foreach (var child in Directory.EnumerateDirectories(directory))
        {
            if (Skipped.Contains(Path.GetFileName(child), StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (var file in Files(child))
            {
                yield return file;
            }
        }
    }
}
