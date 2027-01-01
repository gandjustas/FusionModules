using System.IO.Enumeration;
using System.Text.RegularExpressions;

namespace FusionModules.Tool;

/// <summary>
/// The solution's own files below a folder — one walk for every reader of the sources, so that what
/// the inventory fingerprints, what markers are read from and what convert's cards search are one
/// set of files.
/// </summary>
internal static partial class SourceTree
{
    /// <summary>
    /// Folders that hold none of the solution's sources: build output (bin, obj, the artifacts layout, test results), node
    /// packages, git's and the editors' — .claude/worktrees holds whole checkouts of the same solution, each class of it twice.
    /// </summary>
    private static readonly HashSet<string> Skipped =
        new(["bin", "obj", "artifacts", "TestResults", "node_modules", ".git", ".vs", ".idea", ".claude"], StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether a folder of this name holds none of the solution's sources.</summary>
    public static bool IsSkipped(string folderName) => Skipped.Contains(folderName);

    /// <summary>The files below a folder that match a pattern (* and ?, any case), outside the skipped folders; none for a folder that is not there.</summary>
    public static IEnumerable<string> Files(string directory, string pattern = "*.cs")
    {
        // And the files convert's run holds in memory that the disk has not yet: a new module class.
        var added = Tool.Files.Overlay?.Added(directory, pattern) ?? [];
        if (!Directory.Exists(directory))
        {
            return added;
        }

        var onDisk = Walk(directory, pattern);
        // Without the files the run deletes: they are gone for its readers.
        return Tool.Files.Overlay is { } overlay ? onDisk.Where(file => !overlay.IsDeleted(file)).Concat(added) : onDisk.Concat(added);
    }

    /// <summary>
    /// A file with a device's name, which Windows neither reads nor copies by its path: "2>nul" in Git Bash leaves one, an agent wrote
    /// it into eShop's folder, and evaluate stopped with "The parameter is incorrect: '\\.\nul'". Nothing a solution is made of.
    /// </summary>
    public static bool IsDevice(string name) => OperatingSystem.IsWindows() && DeviceName().IsMatch(name);

    [GeneratedRegex(@"^(?:CON|PRN|AUX|NUL|COM\d|LPT\d)(?:\.|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex DeviceName();

    /// <summary>
    /// As Directory.EnumerateFiles with AllDirectories walks — a folder's files, then its folders' in turn, hidden
    /// files and links included, a linked folder not entered — but not into a skipped folder at all, past a folder it
    /// may not read, and each folder's entries by name, case ignored. The file system's own order is that on Windows
    /// and none in particular on Linux, where "the first line that names it" would differ from one machine to the next.
    /// </summary>
    private static IEnumerable<string> Walk(string directory, string pattern)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.None, MatchType = MatchType.Win32 };
        var folders = new Queue<string>([directory]);
        while (folders.TryDequeue(out var folder))
        {
            List<(string Path, string Name, bool IsDirectory, bool IsLink)> entries;
            try
            {
                entries = [.. new FileSystemEnumerable<(string, string, bool, bool)>(folder,
                    (ref FileSystemEntry entry) => (entry.ToFullPath(), entry.FileName.ToString(), entry.IsDirectory, (entry.Attributes & FileAttributes.ReparsePoint) == FileAttributes.ReparsePoint), options)];
            }
            catch (Exception exception) when (folder != directory && exception is UnauthorizedAccessException or IOException)
            {
                continue;
            }

            // Names that differ by case only (Linux) by their code units, so that the order is one.
            entries.Sort((left, right) => StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name) is var byName and not 0
                ? byName : StringComparer.Ordinal.Compare(left.Name, right.Name));
            foreach (var (path, name, isDirectory, isLink) in entries)
            {
                if (isDirectory)
                {
                    if (!isLink && !Skipped.Contains(name))
                    {
                        folders.Enqueue(path);
                    }
                }
                else if (FileSystemName.MatchesSimpleExpression(pattern, name) && !IsDevice(name))
                {
                    yield return path;
                }
            }
        }
    }

    /// <summary>The files below each of these folders, each once.</summary>
    public static IEnumerable<string> Files(IEnumerable<string> directories, string pattern = "*.cs") =>
        directories.SelectMany(directory => Files(directory, pattern)).Distinct(StringComparer.OrdinalIgnoreCase);
}
