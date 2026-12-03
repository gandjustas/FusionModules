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
        set => Current.Value = value;
    }

    public static string ReadAllText(string path) => Overlay?.Text(path) ?? File.ReadAllText(path);

    /// <summary>The lines, as <see cref="File.ReadAllLines(string)"/> splits them: CRLF, LF or CR, no last empty line.</summary>
    public static string[] ReadAllLines(string path)
    {
        if (Overlay?.Text(path) is not { } text)
        {
            return File.ReadAllLines(path);
        }

        var lines = new List<string>();
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } line)
        {
            lines.Add(line);
        }

        return [.. lines];
    }

    public static byte[] ReadAllBytes(string path) => Overlay?.Text(path) is { } text ? Encoding.UTF8.GetBytes(text) : File.ReadAllBytes(path);

    public static bool Exists(string path) => Overlay?.Text(path) is not null || File.Exists(path);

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
        }
    }
}

/// <summary>
/// Files changed in memory: their full paths and new texts. Written to disk in one go — each with
/// its byte order mark, or, new, UTF-8 with one where the C# beside it has one (Program.cs first) — and only then.
/// </summary>
internal sealed class Overlay
{
    private readonly Dictionary<string, string> texts = new(StringComparer.OrdinalIgnoreCase);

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
            texts[Path.GetFullPath(path)] = text;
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

    /// <summary>The changed files written; their paths.</summary>
    public List<string> WriteToDisk()
    {
        var written = new List<string>();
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
