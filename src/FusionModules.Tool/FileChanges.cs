namespace FusionModules.Tool;

/// <summary>
/// Files a run changes on the disk, each with what it was before and what the run left in it: put back when the run does not
/// keep them, but for one that someone else has changed since. The one way the tool takes back what it wrote.
/// </summary>
internal sealed class FileChanges
{
    /// <param name="Before">The file's bytes before the run's first change; null where there was no file.</param>
    /// <param name="After">What the run left; null where it deleted the file.</param>
    /// <param name="Done">Whether the change went through: one that failed halfway leaves half a file, which is no one's edit.</param>
    private sealed record Change(byte[]? Before, byte[]? After, bool Done);

    private readonly Dictionary<string, Change> files = new(StringComparer.OrdinalIgnoreCase);

    private readonly List<string> folders = [];

    /// <summary>The files changed, full paths.</summary>
    public IReadOnlyCollection<string> Paths => files.Keys;

    /// <summary>What is in a file now; null where there is none.</summary>
    public static byte[]? Read(string path) => File.Exists(path) ? File.ReadAllBytes(path) : null;

    /// <summary>One change of a file, its folder made where there is none.</summary>
    public void Make(string path, Action change)
    {
        lock (files)
        {
            var before = files.TryGetValue(path, out var known) ? known.Before : Read(path);
            // Before the change, not after: what fails halfway is put back too.
            files[path] = new Change(before, null, Done: false);
            for (var folder = Path.GetDirectoryName(path)!; !Directory.Exists(folder); folder = Path.GetDirectoryName(folder)!)
            {
                folders.Add(folder);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            change();
            files[path] = new Change(before, Read(path), Done: true);
            MsBuildProjects.HasMade(path);
        }
    }

    /// <summary>
    /// Every file as it was, the folders made for new ones gone. <paramref name="edited"/>: changed by someone since, and left as it is now;
    /// <paramref name="failed"/>: could not be written.
    /// </summary>
    public void PutBack(out List<string> edited, out List<(string Path, string Why)> failed)
    {
        edited = [];
        failed = [];
        lock (files)
        {
            foreach (var (path, change) in files)
            {
                try
                {
                    var now = Read(path);
                    if (Same(now, change.Before))
                    {
                        continue;
                    }

                    if (change.Done && !Same(now, change.After))
                    {
                        edited.Add(path);
                    }
                    else if (change.Before is null)
                    {
                        File.Delete(path);
                    }
                    else
                    {
                        File.WriteAllBytes(path, change.Before);
                    }

                    MsBuildProjects.HasMade(path);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    failed.Add((path, exception.Message));
                }
            }

            foreach (var folder in folders.OrderByDescending(folder => folder.Length).Where(Directory.Exists))
            {
                try
                {
                    Directory.Delete(folder);
                }
                catch (IOException)
                {
                    // Something else is in it by now.
                }
            }

            files.Clear();
            folders.Clear();
        }
    }

    private static bool Same(byte[]? one, byte[]? other) => one is null ? other is null : other is not null && one.AsSpan().SequenceEqual(other);
}
