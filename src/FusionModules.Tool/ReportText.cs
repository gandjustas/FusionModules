using System.Globalization;

namespace FusionModules.Tool;

/// <summary>
/// What convert and join print. In the console a report is short: what came of the run, what is left to the user, what was
/// verified. All of it, statement by statement, goes to a file beside the run's own (<see cref="FileOf"/>), and to the console
/// with --details: on eShop convert printed 231 lines, and the first thing to do was the 173rd.
/// </summary>
internal static class ReportText
{
    /// <summary>The longest line of a short report: some three lines of a console.</summary>
    private const int Width = 260;

    /// <summary>Where the whole report of a command's last run on a solution is; null without a solution.</summary>
    public static string? FileOf(string command, InventoryOptions options, string solution) =>
        FolderOf(options, solution) is { } folder ? Path.Combine(folder, $"{command}-report.txt") : null;

    /// <summary>
    /// The folder of the whole reports: .fusionmodules/reports beside the solution, or --work-dir; null without a solution. Not the system's
    /// temporary folder, where they were: a coding agent that may read only the repository was refused the one file the last line named.
    /// </summary>
    public static string? FolderOf(InventoryOptions options, string input) =>
        !File.Exists(input) && !Directory.Exists(input) ? null
        : options.WorkDirectory is { } work ? Path.GetFullPath(work)
        : Path.Combine(BuildLeftovers.DirectoryOf(input), ".fusionmodules", "reports");

    /// <summary>The folder of a report, made; git ignores what is in .fusionmodules/reports, by a .gitignore of the folder's own.</summary>
    public static void MakeFolder(string folder)
    {
        Directory.CreateDirectory(folder);
        var ignore = Path.Combine(folder, ".gitignore");
        if (Path.GetFileName(folder) == "reports" && Path.GetFileName(Path.GetDirectoryName(folder)) == ".fusionmodules" && !File.Exists(ignore))
        {
            File.WriteAllText(ignore, "*\n");
        }
    }

    /// <summary>One line, and no longer than three of a console: a sentence said whole where it fits, else cut at a word.</summary>
    public static string Cut(string text)
    {
        var line = text.ReplaceLineEndings(" ").Trim();
        if (line.Length <= Width)
        {
            return line;
        }

        var sentence = line.LastIndexOf(". ", Width, StringComparison.Ordinal);
        if (sentence > Width / 3)
        {
            return line[..(sentence + 1)];
        }

        var word = line.LastIndexOf(' ', Width - 2);
        return line[..(word > 0 ? word : Width - 2)].TrimEnd(',', ';', ':', ' ') + " …";
    }

    /// <summary>A titled list, a line for each, cut — or whole and from the first column, as an IDE reads a problem; nothing for none.</summary>
    public static async Task ListAsync(TextWriter writer, string title, IEnumerable<string> lines, bool whole = false)
    {
        var all = lines.ToList();
        if (all.Count == 0)
        {
            return;
        }

        await writer.WriteLineAsync();
        await writer.WriteLineAsync(title);
        foreach (var line in all)
        {
            await writer.WriteLineAsync(whole ? line : "  " + Cut(line));
        }
    }

    /// <summary>"1 file", "3 files".</summary>
    public static string Count(long count, string one, string? many = null) =>
        $"{count.ToString(CultureInfo.InvariantCulture)} {(count == 1 ? one : many ?? one + "s")}";

    /// <summary>
    /// A command's report printed: the whole of it with <paramref name="details"/>, else the short one, with the whole in a file
    /// it names. A file that cannot be written costs the run nothing: the whole is printed.
    /// </summary>
    public static async Task PrintAsync(TextWriter console, string root, string? file, bool details, Func<TextWriter, Task> whole, Func<TextWriter, Task> brief)
    {
        if (file is null)
        {
            details = true;
        }
        else if (!details)
        {
            try
            {
                MakeFolder(Path.GetDirectoryName(file)!);
                await using (var text = new StreamWriter(file))
                {
                    await whole(new ShownPaths.Writer(text, root));
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                details = true;
            }
        }

        await (details ? whole : brief)(new ShownPaths.Writer(console, root));
        if (!details)
        {
            await console.WriteLineAsync($"The whole report, statement by statement: {file}");
        }
    }
}
