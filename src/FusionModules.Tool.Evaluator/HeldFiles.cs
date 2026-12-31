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

    /// <summary>What the evaluation at work read and looked for. It is one flow, whatever threads MSBuild gives it.</summary>
    private readonly AsyncLocal<Seen?> seen = new();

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

    /// <summary>From here on, what this flow reads and looks for: MSBuild's own questions, asked with the values it has at the time and only where a condition holds.</summary>
    public Seen Record() => seen.Value = new();

    public override bool FileExists(string path)
    {
        var full = Looked(path);
        return made.Contains(full) || (!deleted.Contains(full) && base.FileExists(path));
    }

    public override bool DirectoryExists(string path) => folders.Contains(Looked(path)) || base.DirectoryExists(path);

    public override bool FileOrDirectoryExists(string path) => FileExists(path) || DirectoryExists(path);

    public override IEnumerable<string> EnumerateFiles(string path, string searchPattern = "*", SearchOption searchOption = SearchOption.TopDirectoryOnly) =>
        OnDisk(path, () => base.EnumerateFiles(path, searchPattern, searchOption)).Where(file => !deleted.Contains(Full(file))).Concat(In(made, path, searchPattern, searchOption));

    public override IEnumerable<string> EnumerateDirectories(string path, string searchPattern = "*", SearchOption searchOption = SearchOption.TopDirectoryOnly) =>
        OnDisk(path, () => base.EnumerateDirectories(path, searchPattern, searchOption)).Concat(In(folders, path, searchPattern, searchOption));

    public override IEnumerable<string> EnumerateFileSystemEntries(string path, string searchPattern = "*", SearchOption searchOption = SearchOption.TopDirectoryOnly) =>
        OnDisk(path, () => base.EnumerateFileSystemEntries(path, searchPattern, searchOption)).Where(file => !deleted.Contains(Full(file)))
            .Concat(In(made, path, searchPattern, searchOption)).Concat(In(folders, path, searchPattern, searchOption));

    private IEnumerable<string> OnDisk(string path, Func<IEnumerable<string>> entries)
    {
        var full = Full(path);
        seen.Value?.Lists(full);
        return folders.Contains(full) ? [] : entries();
    }

    /// <summary>Those of the paths in a folder, written from the folder as it was asked for: a relative one gives relative ones.</summary>
    private static IEnumerable<string> In(HashSet<string> paths, string path, string pattern, SearchOption option)
    {
        var folder = Full(path);
        return paths.Where(each => (option == SearchOption.AllDirectories ? each.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                                       : string.Equals(Path.GetDirectoryName(each), folder, StringComparison.OrdinalIgnoreCase)) &&
                                   FileSystemName.MatchesSimpleExpression(pattern, Path.GetFileName(each)))
            .Select(each => Path.Combine(path, Path.GetRelativePath(folder, each)));
    }

    /// <summary>MSBuild's word of an import, said in the flow of the evaluation: it opens the file of one that has no condition without asking here.</summary>
    public void Import(string? file, bool missing)
    {
        if (seen.Value is not { } now)
        {
            return;
        }

        now.Lists();
        if (!string.IsNullOrEmpty(file))
        {
            (missing ? now.Looked : now.Imported).TryAdd(Full(file), true);
        }
    }

    private string Looked(string path)
    {
        var full = Full(path);
        seen.Value?.Looked.TryAdd(full, true);
        return full;
    }

    private static string Full(string path) => string.IsNullOrEmpty(path) ? path : Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
}

/// <summary>What the evaluations of a project read and looked for, full paths.</summary>
internal sealed class Seen
{
    /// <summary>The folders listed since MSBuild last spoke of an import.</summary>
    private readonly ConcurrentQueue<string> listed = [];

    /// <summary>The files imported, those before a broken one too.</summary>
    public ConcurrentDictionary<string, bool> Imported { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The files and folders asked for, there or not.</summary>
    public ConcurrentDictionary<string, bool> Looked { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The folders the pattern of an import was looked for in.</summary>
    public ConcurrentDictionary<string, bool> Listed { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Another evaluation of the project begins: what is listed and not taken yet was for the last one's items.</summary>
    public void Next() => listed.Clear();

    /// <summary>For a pattern of an import, which MSBuild speaks of next, or of items, which it evaluates once there are no more imports: of those it says nothing.</summary>
    public void Lists(string folder) => listed.Enqueue(folder);

    public void Lists()
    {
        while (listed.TryDequeue(out var folder))
        {
            Listed.TryAdd(folder, true);
        }
    }
}
