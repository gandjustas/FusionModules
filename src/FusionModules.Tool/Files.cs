using System.Text;

namespace FusionModules.Tool;

/// <summary>
/// The solution's files as convert sees them while it works: its own changes over what is on disk.
/// Every reader and writer of convert's — cards, settles, markers, the settings reads — goes through
/// here; with an <see cref="Overlay"/> set for the run, nothing reaches the disk until the overlay is
/// written, once the conversion is proved; without one, this is the disk.
/// </summary>
internal static class Files
{
    private static readonly AsyncLocal<Overlay?> Current = new();

    /// <summary>The overlay of this run's flow: set by convert for its run, unset everywhere else.</summary>
    public static Overlay? Overlay
    {
        get => Current.Value;
        set
        {
            Current.Value = value;
            Changed();
        }
    }

    private static long version;

    /// <summary>Another number after each write or deletion, in memory or on disk: what was read before may be another text now.</summary>
    public static long Version => Interlocked.Read(ref version);

    internal static void Changed() => Interlocked.Increment(ref version);

    public static string ReadAllText(string path) => Overlay?.Text(path) ?? (Deleted(path) ? throw new FileNotFoundException("Deleted in this run.", path) : FromDisk(path));

    /// <summary>What is on disk, whatever the run holds, in the file's own encoding.</summary>
    public static string FromDisk(string path)
    {
        var bytes = File.ReadAllBytes(path);
        using var reader = new StreamReader(new MemoryStream(bytes), EncodingOf(bytes), detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    /// <summary>
    /// The encoding a file is in, as the compiler reads it, with its byte order mark or none: UTF-16 and UTF-32 by their mark, UTF-8 where it is
    /// valid, else the machine's code page. A file convert edits stays in it: dev-store's MessageBusConfig.cs, UTF-16, became UTF-8, a diff git
    /// shows as binary (0.24's check).
    /// </summary>
    public static Encoding EncodingOf(byte[] bytes)
    {
        foreach (var marked in new Encoding[] { Encoding.UTF8, Encoding.UTF32, Encoding.Unicode, Encoding.BigEndianUnicode })
        {
            if (bytes.AsSpan().StartsWith(marked.Preamble))
            {
                return marked;
            }
        }

        if (System.Text.Unicode.Utf8.IsValid(bytes))
        {
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        }

        var page = CodePagesEncodingProvider.Instance.GetEncoding(0);
        return page is null or UTF8Encoding ? Encoding.Latin1 : page;
    }

    /// <summary>A file the run deletes: not there for its readers, though still on disk.</summary>
    private static bool Deleted(string path) => Overlay?.IsDeleted(path) == true;

    /// <summary>The lines, as <see cref="File.ReadAllLines(string)"/> splits them: CRLF, LF or CR, no last empty line.</summary>
    public static string[] ReadAllLines(string path)
    {
        if (Overlay?.Text(path) is not { } text)
        {
            return Deleted(path) ? throw new FileNotFoundException("Deleted in this run.", path) : File.ReadAllLines(path, EncodingOf(File.ReadAllBytes(path)));
        }

        var lines = new List<string>();
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } line)
        {
            lines.Add(line);
        }

        return [.. lines];
    }

    public static byte[] ReadAllBytes(string path) => Overlay?.Text(path) is { } text ? Encoding.UTF8.GetBytes(text) : Deleted(path) ? throw new FileNotFoundException("Deleted in this run.", path) : File.ReadAllBytes(path);

    public static bool Exists(string path) => Overlay?.Text(path) is not null || (!Deleted(path) && File.Exists(path));

    /// <summary>A file's new text: into the overlay when there is one, else to disk, its byte order mark kept.</summary>
    public static void Write(string path, string text)
    {
        if (Overlay is { } overlay)
        {
            overlay.Set(path, text);
        }
        else
        {
            Markers.Write(path, text);
            Changed();
        }
    }
}

/// <summary>
/// Files changed in memory: their full paths and new texts, and the files deleted. Written to disk in
/// one go — each with its byte order mark, or, new, UTF-8 with one where the C# beside it has one
/// (Program.cs first), the deleted ones deleted — and only then. A new project is its new files.
/// </summary>
internal sealed class Overlay
{
    private readonly Dictionary<string, string> texts = new(StringComparer.OrdinalIgnoreCase);

    private readonly HashSet<string> deleted = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>When the run read the sources: a file changed since, by someone else, is not written over.</summary>
    private DateTime readSince = DateTime.UtcNow;

    /// <summary>The run's own edits on the disk (the packages' versions) and its builds are made: what is read is read from now on.</summary>
    public void ReadFromNow() => readSince = DateTime.UtcNow;

    /// <summary>A file deleted: gone for the run's readers, and from the disk when the overlay is written.</summary>
    public void Delete(string path)
    {
        lock (texts)
        {
            var full = Path.GetFullPath(path);
            texts.Remove(full);
            deleted.Add(full);
            Files.Changed();
        }
    }

    public bool IsDeleted(string path)
    {
        lock (texts)
        {
            return deleted.Contains(Path.GetFullPath(path));
        }
    }

    /// <summary>The files deleted that the disk still has: what writing the overlay deletes.</summary>
    public IReadOnlyList<string> Removed()
    {
        lock (texts)
        {
            return [.. deleted.Where(File.Exists).Order(StringComparer.OrdinalIgnoreCase)];
        }
    }

    /// <summary>Empty again: what a run put into it is not kept.</summary>
    public void Clear()
    {
        lock (texts)
        {
            texts.Clear();
            deleted.Clear();
            Files.Changed();
        }
    }

    public string? Text(string path)
    {
        lock (texts)
        {
            return texts.GetValueOrDefault(Path.GetFullPath(path));
        }
    }

    public void Set(string path, string text)
    {
        lock (texts)
        {
            var full = Path.GetFullPath(path);
            texts[full] = text;
            deleted.Remove(full);
            Files.Changed();
        }
    }

    /// <summary>Every file the overlay holds, with its text.</summary>
    public IReadOnlyList<(string Path, string Text)> All()
    {
        lock (texts)
        {
            return [.. texts.Select(pair => (pair.Key, pair.Value)).OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)];
        }
    }

    /// <summary>The files the overlay holds that the disk has not, below a folder and matching a pattern.</summary>
    public IEnumerable<string> Added(string directory, string pattern)
    {
        var below = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return All().Select(pair => pair.Path)
            .Where(path => path.StartsWith(below, StringComparison.OrdinalIgnoreCase) && !File.Exists(path) &&
                           System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(pattern, Path.GetFileName(path)));
    }

    /// <summary>The files whose text differs from the disk's: what writing the overlay changes.</summary>
    public IReadOnlyList<(string Path, string Text)> Changed() =>
        [.. All().Where(pair => !File.Exists(pair.Path) || Files.FromDisk(pair.Path) != pair.Text)];

    /// <summary>
    /// The files of a solution copied with the overlay over them: its changed files as the overlay
    /// holds them, its deleted ones gone. What is outside <paramref name="root"/> is not copied.
    /// </summary>
    public void ApplyTo(string root, string copy)
    {
        foreach (var (path, text) in All())
        {
            if (SourceCopy.Relative(root, path) is { } relative)
            {
                var target = Path.Combine(copy, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.WriteAllText(target, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            }
        }

        foreach (var path in Removed())
        {
            if (SourceCopy.Relative(root, path) is { } relative)
            {
                File.Delete(Path.Combine(copy, relative));
            }
        }
    }

    /// <summary>
    /// The changed files written, the deleted ones deleted; their paths. All of them or none: when one cannot be —
    /// open in another program, read-only — those done before it are put back, and a <see cref="NotWrittenException"/>
    /// names it. A file someone changed while the run worked is not written over: nothing is written then.
    /// </summary>
    public List<string> WriteToDisk()
    {
        var removed = Removed();
        var changed = Changed();
        List<string> all = [.. removed, .. changed.Select(change => change.Path)];
        if (all.FirstOrDefault(path => File.Exists(path) && File.GetLastWriteTimeUtc(path) > readSince) is { } edited)
        {
            throw new NotWrittenException(edited, "was changed while the tool worked, and what it would write does not have that change. Nothing was written: run it again.");
        }

        var done = new List<(string Path, byte[]? Before)>();
        var folders = new List<string>();
        var current = string.Empty;
        try
        {
            foreach (var path in all)
            {
                current = path;
                var before = File.Exists(path) ? File.ReadAllBytes(path) : null;
                for (var folder = Path.GetDirectoryName(path)!; !Directory.Exists(folder); folder = Path.GetDirectoryName(folder)!)
                {
                    folders.Add(folder);
                }

                // Before the change, not after: a write that fails halfway leaves half a file.
                done.Add((path, before));
                if (done.Count <= removed.Count)
                {
                    File.Delete(path);
                    continue;
                }

                var text = changed[done.Count - 1 - removed.Count].Text;
                if (before is not null)
                {
                    Markers.Write(path, text);
                }
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.WriteAllText(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: MarkedBeside(path)));
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            var left = PutBack(done, folders);
            throw new NotWrittenException(current, left.Count == 0
                ? $"could not be written: {exception.Message} Nothing was changed: what had been written before it is as it was. Close what holds the file, or make it writable, and run again."
                : $"could not be written: {exception.Message} These files could not be put back, take them from git: {string.Join(", ", left)}.");
        }

        return all;
    }

    /// <summary>Every file as it was, the folders made for new ones gone; the files that could not be put back.</summary>
    private static List<string> PutBack(List<(string Path, byte[]? Before)> done, List<string> folders)
    {
        var left = new List<string>();
        foreach (var (path, before) in done.AsEnumerable().Reverse())
        {
            try
            {
                if (before is null)
                {
                    if (File.Exists(path))
                    {
                        File.Delete(path);
                    }
                }
                else if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(before))
                {
                    File.WriteAllBytes(path, before);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                left.Add(path);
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

        return left;
    }

    /// <summary>Whether the C# beside a new file starts with a byte order mark: the program it was split from first.</summary>
    private static bool MarkedBeside(string path)
    {
        var directory = Path.GetDirectoryName(path)!;
        var program = Path.Combine(directory, "Program.cs");
        var beside = File.Exists(program) ? program : Directory.EnumerateFiles(directory, "*.cs").Order(StringComparer.Ordinal).FirstOrDefault();
        if (beside is null)
        {
            return false;
        }

        Span<byte> head = stackalloc byte[3];
        using var stream = File.OpenRead(beside);
        return stream.Read(head) == 3 && head.SequenceEqual(Encoding.UTF8.Preamble);
    }
}

/// <summary>What a run made could not be written, and the tree is as it was: the file, and why.</summary>
internal sealed class NotWrittenException(string file, string why) : Exception($"{file} {why}")
{
    public string File { get; } = file;

    public string Why { get; } = why;
}
