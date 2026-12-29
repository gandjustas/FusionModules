using System.Collections.Concurrent;
using System.IO.Enumeration;
using Microsoft.Build.FileSystem;

namespace FusionModules.Tool.Evaluator;

/// <summary>The disk as the tool's edits make it: a file it has made is there, with its folder, and one it deletes is not.</summary>
internal sealed class HeldFiles : MSBuildFileSystemBase
{
    private readonly HashSet<string> deleted = new(StringComparer.OrdinalIgnoreCase);

    private readonly HashSet<string> made = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The folders of the files made that the disk has not.</summary>
    private readonly HashSet<string> folders = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What the evaluation at work looked for. It is one flow, whatever threads MSBuild gives it.</summary>
    private readonly AsyncLocal<ConcurrentDictionary<string, bool>?> looked = new();

    public HeldFiles(Dictionary<string, string?> held)
    {
        foreach (var (path, text) in held)
        {
            if (text is null)
            {
                deleted.Add(path);
            }
            else if (!File.Exists(path))
            {
                made.Add(path);
                for (var folder = Path.GetDirectoryName(path); folder is not null && !Directory.Exists(folder); folder = Path.GetDirectoryName(folder))
                {
                    folders.Add(folder);
                }
            }
        }
    }

    /// <summary>From here on, what this flow looks for: MSBuild's own questions, asked with the values it has at the time and only where a condition holds.</summary>
    public ConcurrentDictionary<string, bool> Record() => looked.Value = new(StringComparer.OrdinalIgnoreCase);

    public override bool FileExists(string path) => made.Contains(Looked(path)) || (!deleted.Contains(Full(path)) && base.FileExists(path));

    public override bool DirectoryExists(string path) => folders.Contains(Looked(path)) || base.DirectoryExists(path);

    public override bool FileOrDirectoryExists(string path) => FileExists(path) || DirectoryExists(path);

    public override IEnumerable<string> EnumerateFiles(string path, string searchPattern = "*", SearchOption searchOption = SearchOption.TopDirectoryOnly) =>
        OnDisk(path, () => base.EnumerateFiles(path, searchPattern, searchOption)).Where(file => !deleted.Contains(Full(file))).Concat(In(made, path, searchPattern, searchOption));

    public override IEnumerable<string> EnumerateDirectories(string path, string searchPattern = "*", SearchOption searchOption = SearchOption.TopDirectoryOnly) =>
        OnDisk(path, () => base.EnumerateDirectories(path, searchPattern, searchOption)).Concat(In(folders, path, searchPattern, searchOption));

    public override IEnumerable<string> EnumerateFileSystemEntries(string path, string searchPattern = "*", SearchOption searchOption = SearchOption.TopDirectoryOnly) =>
        OnDisk(path, () => base.EnumerateFileSystemEntries(path, searchPattern, searchOption)).Where(file => !deleted.Contains(Full(file)))
            .Concat(In(made, path, searchPattern, searchOption)).Concat(In(folders, path, searchPattern, searchOption));

    private IEnumerable<string> OnDisk(string path, Func<IEnumerable<string>> entries) => folders.Contains(Full(path)) ? [] : entries();

    /// <summary>Those of the paths in a folder, written from the folder as it was asked for: a relative one gives relative ones.</summary>
    private static IEnumerable<string> In(HashSet<string> paths, string path, string pattern, SearchOption option)
    {
        var folder = Full(path);
        return paths.Where(each => (option == SearchOption.AllDirectories ? each.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                                       : string.Equals(Path.GetDirectoryName(each), folder, StringComparison.OrdinalIgnoreCase)) &&
                                   FileSystemName.MatchesSimpleExpression(pattern, Path.GetFileName(each)))
            .Select(each => Path.Combine(path, Path.GetRelativePath(folder, each)));
    }

    /// <summary>A file asked for elsewhere: MSBuild opens an import that has no condition without asking here.</summary>
    public string Looked(string path)
    {
        var full = Full(path);
        looked.Value?.TryAdd(full, true);
        return full;
    }

    private static string Full(string path) => string.IsNullOrEmpty(path) ? path : Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
}
