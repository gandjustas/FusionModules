namespace FusionModules.Tool;

/// <summary>
/// A copy of a solution's sources, outside it, with a run's overlay over them: where the run's
/// changes are built and its host probed, the solution's own outputs untouched.
/// </summary>
internal static class SourceCopy
{
    private static readonly HashSet<string> Skipped = new(StringComparer.OrdinalIgnoreCase) { "bin", "obj", "artifacts", ".git", ".vs", ".idea", ".claude", "node_modules", "TestResults" };

    /// <summary>The sources of <paramref name="root"/> in <paramref name="copy"/>, the overlay's changes and deletions applied.</summary>
    public static void Make(string root, string copy, Overlay overlay)
    {
        Copy(root, copy);
        overlay.ApplyTo(root, copy);
    }

    /// <summary>The solution's sources, without what builds, tools and version control keep beside them.</summary>
    private static void Copy(string from, string to)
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
            if (!Skipped.Contains(Path.GetFileName(folder)))
            {
                Copy(folder, Path.Combine(to, Path.GetFileName(folder)));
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
