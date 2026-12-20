namespace FusionModules.Tool;

/// <summary>
/// A copy of a solution's sources, outside it, with a run's overlay over them: where the run's
/// changes are built and its host probed, the solution's own outputs untouched.
/// </summary>
internal static class SourceCopy
{
    private static readonly HashSet<string> Skipped = new(StringComparer.OrdinalIgnoreCase) { "bin", "obj", "artifacts", ".git", ".vs", ".idea", ".claude", "node_modules", "TestResults" };

    /// <summary>The sources of <paramref name="root"/> in <paramref name="copy"/>, the overlay's changes and deletions applied.</summary>
    /// <remarks>
    /// The copy is at a work directory's <c>&lt;kind&gt;/&lt;id&gt;</c>; a work directory inside the tree (--work-dir
    /// under the solution) is not copied, or the copy would copy itself, and the copies before it.
    /// </remarks>
    public static void Make(string root, string copy, Overlay overlay)
    {
        var destination = Path.GetFullPath(copy);
        var work = Path.GetDirectoryName(Path.GetDirectoryName(destination)) ?? destination;
        Copy(root, copy, [destination, work]);
        overlay.ApplyTo(root, copy);
    }

    /// <summary>The solution's sources, without what builds, tools and version control keep beside them.</summary>
    private static void Copy(string from, string to, string[] excluded)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.EnumerateFiles(from))
        {
            if (Path.GetFileName(file) != ".git")
            {
                File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
            }
        }

        foreach (var folder in Directory.EnumerateDirectories(from))
        {
            if (!Skipped.Contains(Path.GetFileName(folder)) && !excluded.Contains(Path.GetFullPath(folder), StringComparer.OrdinalIgnoreCase))
            {
                Copy(folder, Path.Combine(to, Path.GetFileName(folder)), excluded);
            }
        }
    }

    /// <summary>A path relative to the root, or null when it is outside it.</summary>
    public static string? Relative(string root, string path)
    {
        var relative = Path.GetRelativePath(root, Path.GetFullPath(path));
        return relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative) ? null : relative;
    }
}
