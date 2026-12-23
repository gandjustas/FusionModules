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

    public static string ReadAllText(string path) => Overlay?.Text(path) ?? (Deleted(path) ? throw new FileNotFoundException("Deleted in this run.", path) : File.ReadAllText(path));

    /// <summary>A file the run deletes: not there for its readers, though still on disk.</summary>
    private static bool Deleted(string path) => Overlay?.IsDeleted(path) == true;

    /// <summary>The lines, as <see cref="File.ReadAllLines(string)"/> splits them: CRLF, LF or CR, no last empty line.</summary>
    public static string[] ReadAllLines(string path)
    {
        if (Overlay?.Text(path) is not { } text)
        {
            return Deleted(path) ? throw new FileNotFoundException("Deleted in this run.", path) : File.ReadAllLines(path);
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
        [.. All().Where(pair => !File.Exists(pair.Path) || File.ReadAllText(pair.Path) != pair.Text)];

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

    /// <summary>The changed files written, the deleted ones deleted; their paths.</summary>
    public List<string> WriteToDisk()
    {
        var written = new List<string>();
        foreach (var path in Removed())
        {
            File.Delete(path);
            written.Add(path);
        }

        foreach (var (path, text) in Changed())
        {
            if (File.Exists(path))
            {
                Markers.Write(path, text);
            }
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: MarkedBeside(path)));
            }

            written.Add(path);
        }

        return written;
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
