using System.IO.Enumeration;

namespace FusionModules.Tool;

/// <summary>
/// The solution's own files below a folder — one walk for every reader of the sources, so that what
/// the inventory fingerprints, what markers are read from and what convert's cards search are one
/// set of files.
/// </summary>
internal static class SourceTree
{
    /// <summary>Folders that hold none of the solution's sources: build output (bin, obj, the artifacts layout), node packages, git's and Visual Studio's.</summary>
    private static readonly HashSet<string> Skipped = new(["bin", "obj", "artifacts", "node_modules", ".git", ".vs"], StringComparer.OrdinalIgnoreCase);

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

        // As Directory.EnumerateFiles with AllDirectories walks — hidden files and links included — but
        // not into a skipped folder at all, and past a folder it may not read.
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.None, MatchType = MatchType.Win32 };
        IEnumerable<string> onDisk = new FileSystemEnumerable<string>(directory, (ref FileSystemEntry entry) => entry.ToFullPath(), options)
        {
            ShouldRecursePredicate = (ref FileSystemEntry entry) => !Skipped.Contains(entry.FileName.ToString()),
            ShouldIncludePredicate = (ref FileSystemEntry entry) => !entry.IsDirectory && FileSystemName.MatchesSimpleExpression(pattern, entry.FileName),
        };
        // Without the files the run deletes: they are gone for its readers.
        return Tool.Files.Overlay is { } overlay ? onDisk.Where(file => !overlay.IsDeleted(file)).Concat(added) : onDisk.Concat(added);
    }

    /// <summary>The files below each of these folders, each once.</summary>
    public static IEnumerable<string> Files(IEnumerable<string> directories, string pattern = "*.cs") =>
        directories.SelectMany(directory => Files(directory, pattern)).Distinct(StringComparer.OrdinalIgnoreCase);
}
