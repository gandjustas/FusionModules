namespace FusionModules.Tool;

/// <summary>
/// The project's files that an application reads by a path relative to the working directory. The probe's is a scratch folder, so that what the
/// application writes does not land in the solution; two gateways of 41 open solutions read their routes from there, did not start, and
/// convert refused the solution. They get a copy of the file or folder they ask for.
/// </summary>
internal static class ProjectFiles
{
    /// <summary>Copies what the messages say is missing in the scratch folder, where the project has it; false when there is nothing to copy.</summary>
    public static bool Give(string project, string scratch, IEnumerable<string> messages)
    {
        var given = false;
        var root = Path.GetFullPath(scratch) + Path.DirectorySeparatorChar;
        foreach (var message in messages)
        {
            var start = message.IndexOf(root, StringComparison.OrdinalIgnoreCase);
            if (start < 0)
            {
                continue;
            }

            // The file, or the first folder of the path: what else is in it is read next.
            var rest = message[(start + root.Length)..];
            var end = rest.IndexOfAny(['\'', '"', '\r', '\n', Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]);
            var name = (end < 0 ? rest : rest[..end]).TrimEnd('.', ' ');
            if (name.Length > 0 && !SourceTree.IsSkipped(name) && !Path.Exists(Path.Combine(scratch, name)))
            {
                given |= Copy(Path.Combine(project, name), Path.Combine(scratch, name));
            }
        }

        return given;
    }

    /// <summary>What the scratch folder has of the project's, copied again: the project's files may have changed since.</summary>
    public static void Refresh(string project, string scratch)
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(scratch).ToList())
        {
            Copy(Path.Combine(project, Path.GetFileName(entry)), entry);
        }
    }

    private static bool Copy(string from, string to)
    {
        try
        {
            if (File.Exists(from))
            {
                File.Copy(from, to, overwrite: true);
                return true;
            }

            if (!Directory.Exists(from))
            {
                return false;
            }

            Directory.CreateDirectory(to);
            foreach (var file in SourceTree.Files(from, "*").Where(File.Exists))
            {
                var target = Path.Combine(to, Path.GetRelativePath(from, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target, overwrite: true);
            }

            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
