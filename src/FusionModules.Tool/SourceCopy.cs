namespace FusionModules.Tool;

/// <summary>
/// A copy of a solution's sources, outside it, with a run's overlay over them: where the run's
/// changes are built and its host probed, the solution's own outputs untouched.
/// </summary>
internal static class SourceCopy
{
    /// <summary>
    /// The sources of <paramref name="root"/> in <paramref name="copy"/>, the overlay's changes and deletions applied: the
    /// folder of the copy that stands for <paramref name="root"/>.
    /// </summary>
    /// <remarks>
    /// The copy is at a work directory's <c>&lt;kind&gt;/&lt;id&gt;</c>; a work directory inside the tree (--work-dir
    /// under the solution) is not copied, or the copy would copy itself, and the copies before it.
    /// A solution below its repository's root (src/Shop.slnx) stands as deep in the copy, with the files of the folders above
    /// it beside: a build finds Directory.Build.props, Directory.Packages.props, nuget.config and global.json by walking up, and
    /// without them the copy did not restore (0.22: "Project Api does not support any target frameworks").
    /// </remarks>
    public static string Make(string root, string copy, Overlay overlay)
    {
        var destination = Path.GetFullPath(copy);
        var work = Path.GetDirectoryName(Path.GetDirectoryName(destination)) ?? destination;
        var from = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var top = Markers.Base(from).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(top, from, StringComparison.OrdinalIgnoreCase))
        {
            Copy(root, copy, [destination, work]);
            overlay.ApplyTo(root, copy);
            return copy;
        }

        var inner = Path.Combine(destination, Path.GetRelativePath(top, from));
        Above(top, from, destination);
        Copy(from, inner, [destination, work]);
        overlay.ApplyTo(top, destination);
        return inner;
    }

    /// <summary>A file above the solution's folder is taken up to this size: what a build reads there is settings, not data.</summary>
    private const long LargestAbove = 1024 * 1024;

    /// <summary>
    /// The files of the folders between the repository's root and the solution's, each folder's own, and what their
    /// MSBuild files import from elsewhere in the repository (eng/Versions.props).
    /// </summary>
    private static void Above(string top, string root, string destination)
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var imports = new Queue<string>();
        void Take(string file)
        {
            if (!taken.Add(file) || Path.GetFileName(file) == ".git" || new FileInfo(file).Length > LargestAbove)
            {
                return;
            }

            var target = Path.Combine(destination, Path.GetRelativePath(top, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
            if (Path.GetExtension(file).ToUpperInvariant() is ".PROPS" or ".TARGETS")
            {
                imports.Enqueue(file);
            }
        }

        for (var folder = Path.GetDirectoryName(root); folder is not null; folder = Path.GetDirectoryName(folder))
        {
            foreach (var file in Directory.EnumerateFiles(folder))
            {
                Take(file);
            }

            if (string.Equals(folder, top, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }
        }

        while (imports.TryDequeue(out var file))
        {
            foreach (var imported in Imported(file).Where(imported => Relative(top, imported) is not null && Relative(root, imported) is null))
            {
                Take(imported);
            }
        }
    }

    /// <summary>The files an MSBuild file imports by a path it spells out: relative, or from its own folder.</summary>
    private static IEnumerable<string> Imported(string file)
    {
        System.Xml.Linq.XDocument document;
        try
        {
            document = System.Xml.Linq.XDocument.Load(file);
        }
        catch (Exception exception) when (exception is System.Xml.XmlException or IOException or UnauthorizedAccessException)
        {
            yield break;
        }

        var folder = Path.GetDirectoryName(file)!;
        foreach (var import in document.Descendants().Where(element => element.Name.LocalName == "Import"))
        {
            var project = ((string?)import.Attribute("Project"))?.Replace("$(MSBuildThisFileDirectory)", folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(project) || project.Contains("$(", StringComparison.Ordinal))
            {
                continue;
            }

            var path = Path.GetFullPath(project.Replace('\\', Path.DirectorySeparatorChar), folder);
            var name = Path.GetFileName(path);
            if (!name.Contains('*', StringComparison.Ordinal))
            {
                if (File.Exists(path))
                {
                    yield return path;
                }
            }
            else if (Path.GetDirectoryName(path) is { } among && !among.Contains('*', StringComparison.Ordinal) && Directory.Exists(among))
            {
                foreach (var found in Directory.EnumerateFiles(among, name))
                {
                    yield return found;
                }
            }
        }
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
            if (!SourceTree.IsSkipped(Path.GetFileName(folder)) && !excluded.Contains(Path.GetFullPath(folder), StringComparer.OrdinalIgnoreCase))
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
