using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FusionModules.Tool;

/// <summary>What the tool knows of a solution that a card's places need: paths relative to it, a service's own directories.</summary>
internal interface ISolutionView
{
    string Relative(string path);

    /// <summary>A path as a reader standing in the repository names it: from its root (see <see cref="Markers.Base"/>).</summary>
    string Shown(string path) => Relative(path);

    List<string> OwnDirectories(string service);
}

/// <summary>A MODULE-JOIN comment as it stands on disk.</summary>
internal sealed class MarkerRecord
{
    public string File { get; set; } = "";

    /// <summary>The comment's first line, 1-based.</summary>
    public int Line { get; set; }

    public int EndLine { get; set; }

    public string Kind { get; set; } = "";

    /// <summary>The first sentence, for a one-line listing.</summary>
    public string Summary { get; set; } = "";

    /// <summary>The whole comment without its "//".</summary>
    public string Text { get; set; } = "";

    public string OneLine => $"{File}:{Line} {Kind} — {Summary}";
}

/// <summary>
/// MODULE-JOIN: what convert could not do itself, written in the code right above the statement it
/// concerns — a comment block a model with nothing else in front of it can act on. Convert writes
/// them from scratch each run: the ones whose reason is gone go, a deleted one whose reason stays
/// comes back, the places named are the places as the files are now.
/// </summary>
internal static partial class Markers
{
    public const string Tag = "MODULE-JOIN(";
    public const string Last = "Then delete this comment.";

    /// <summary>The kinds of join's markers begin so; convert's do not. Each command takes out and writes its own only.</summary>
    public const string JoinKind = "join-";

    /// <summary>Whether a marker of this kind is join's.</summary>
    public static bool IsJoins(string kind) => kind.StartsWith(JoinKind, StringComparison.Ordinal);

    /// <summary>Whether a marker of this kind is convert's.</summary>
    public static bool IsConverts(string kind) => !IsJoins(kind);

    private static bool IsLast(string line) => line.Contains(Last, StringComparison.Ordinal);

    /// <summary>A place of a card's title by its line as the file is before the markers go in: written as its line once they are.</summary>
    public static string LineToken(string file, int line) => $"⟦{file}:{line.ToString(CultureInfo.InvariantCulture)}⟧";

    /// <summary>
    /// A card as lines of text: the problem (what collides, and why one host does not start), then
    /// one instruction with its places, each that changes with "Was → Make it". No options, no "Do not
    /// touch", no command to run, no word about whose decision it is: the tool chose the one edit
    /// (29.11.2026). A place whose line does not change says where, without an edit of its own.
    /// </summary>
    public static List<string> Lines(Card card, Func<string, int, int> line, string last, string? root = null)
    {
        // The places as a reader standing in the repository finds them: from its root, not the solution's folder.
        string Shown(string file) => root is null ? file : Markers.Shown(root, file);

        // A place in the title by its line before the markers go in (Markers.LineToken): its line once they are in.
        var title = Regex.Replace(card.Title, @"⟦(?<file>[^⟧]+):(?<line>\d+)⟧", match =>
            $"{Shown(match.Groups["file"].Value)}:{line(match.Groups["file"].Value, int.Parse(match.Groups["line"].Value, CultureInfo.InvariantCulture)).ToString(CultureInfo.InvariantCulture)}");
        var lines = new List<string> { $"{Tag}{card.Kind}): {Sentence(title)}" };
        lines.AddRange(Wrap(card.Why));
        if (card.Choice is { } choice)
        {
            lines.AddRange(Wrap(choice));
        }

        // Every place, said once; the ones whose line changes with what it was and what it becomes.
        foreach (var place in card.Places.DistinctBy(place => (place.File, place.Line, place.Quote, place.Became, place.Removed)))
        {
            lines.Add(place.Line > 0 ? $"At {Shown(place.File)}:{line(place.File, place.Line)}, now: {place.Quote}" : $"At {Shown(place.File)}: {place.Quote}");
            if (!Settle.Changes(place))
            {
                continue;
            }

            var was = place.Was.Replace("\r", "", StringComparison.Ordinal).Split('\n');
            var became = place.Removed ? ["(this line removed)"] : place.Became!.Replace("\r", "", StringComparison.Ordinal).Split('\n');
            lines.Add("  Was: " + was[0]);
            lines.AddRange(was.Skip(1).Select(text => "       " + text));
            lines.Add("  Make it: " + became[0]);
            lines.AddRange(became.Skip(1).Select(text => "           " + text));
        }

        if (last.Length > 0)
        {
            lines.Add(last);
        }

        // The word a TODO search finds is not in a marker: a quoted line that has it is written apart.
        // Every line of the text a line of the comment: a title quoting a statement of several lines
        // commented its first only, and the rest was code (progcoder's join-twice, CS1513 at exit 1).
        return [.. lines.SelectMany(text => text.Replace("\r", "", StringComparison.Ordinal).Split('\n')).Select(text => Todo.Replace(text, "TO DO"))];
    }

    /// <summary>
    /// Where paths in a marker start: the repository's root (the nearest folder up from the solution's
    /// that holds .git), where a reader — or a model — stands; the solution's folder when there is none.
    /// </summary>
    public static string Base(string root)
    {
        for (var directory = new DirectoryInfo(Path.GetFullPath(root)); directory is not null; directory = directory.Parent)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, ".git")) || File.Exists(Path.Combine(directory.FullName, ".git")))
            {
                return directory.FullName;
            }
        }

        return Path.GetFullPath(root);
    }

    /// <summary>A path relative to the solution's folder, as relative to <see cref="Base"/>.</summary>
    public static string Shown(string root, string file) =>
        ProcessFacts.Relative(Base(root), Path.GetFullPath(Path.Combine(root, file)));

    private static string Sentence(string text) => text.TrimEnd().EndsWith('.') ? text.TrimEnd() : text.TrimEnd() + ".";

    private static IEnumerable<string> Wrap(string text) =>
        text.Replace("\r", "", StringComparison.Ordinal).Split('\n').Select(line => line.TrimEnd()).Where(line => line.Length > 0);

    /// <summary>The marker blocks of a text taken out — those of the kinds <paramref name="which"/> takes, every one without it —: the text without them, and how many.</summary>
    public static (string Text, int Removed) Strip(string text, Func<string, bool>? which = null)
    {
        var newLine = NewLineOf(text);
        var lines = text.Split('\n');
        var kept = new List<string>(lines.Length);
        var removed = 0;
        for (var i = 0; i < lines.Length; i++)
        {
            if (lines[i].TrimStart().StartsWith("// " + Tag, StringComparison.Ordinal) &&
                (which is null || which(MarkerHead.Match(lines[i].TrimStart()).Groups[1].Value)))
            {
                var end = i;
                while (end < lines.Length && lines[end].TrimStart().StartsWith("//", StringComparison.Ordinal) && !IsLast(lines[end]))
                {
                    end++;
                }

                if (end < lines.Length && IsLast(lines[end]))
                {
                    removed++;
                    i = end;
                    continue;
                }
            }

            kept.Add(lines[i]);
        }

        return removed == 0 ? (text, 0) : (string.Join("\n", kept).Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", newLine, StringComparison.Ordinal), removed);
    }

    /// <summary>The C# files of a solution's directory, not its build output.</summary>
    public static IEnumerable<string> Sources(string root) =>
        SourceTree.Files(root);

    /// <summary>Every marker of the solution taken out of its files; the files that changed.</summary>
    public static List<string> StripAll(string root)
    {
        var changed = new List<string>();
        foreach (var file in Sources(root))
        {
            var text = Files.ReadAllText(file);
            if (!text.Contains(Tag, StringComparison.Ordinal))
            {
                continue;
            }

            var (stripped, removed) = Strip(text);
            if (removed > 0)
            {
                Files.Write(file, stripped);
                changed.Add(file);
            }
        }

        return changed;
    }

    /// <summary>A card whose first place is no C# file: its first place in C# first, where a marker can stand.</summary>
    public static void CodeFirst(IEnumerable<Card> cards)
    {
        foreach (var card in cards.Where(card => card.Places.FirstOrDefault() is { } first && !first.File.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)))
        {
            if (card.Places.FirstOrDefault(place => place.Line > 0 && place.File.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) is { } code)
            {
                card.Places.Remove(code);
                card.Places.Insert(0, code);
            }
        }
    }

    /// <summary>
    /// The cards written as markers above their first place, in files without markers: each
    /// place's line as it will be once every marker is in. The files written.
    /// </summary>
    /// <param name="found">The files as they were when the cards were written, by full path: convert's own edits made since move lines, and each place's line is mapped through them.</param>
    public static List<string> Insert(string root, IReadOnlyList<Card> cards, IReadOnlyDictionary<string, string[]>? found = null)
    {
        // Each place's line as the file is now: mapped from the file as it was when the card was
        // written, line by line; a line an edit changed, found by its text, the nearest to where it was.
        var maps = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var place in cards.SelectMany(card => card.Places).Where(place => place.Line > 0 && place.Quote.Trim().Length > 0 && Files.Exists(Path.Combine(root, place.File))))
        {
            var path = Path.GetFullPath(Path.Combine(root, place.File));
            var current = Files.ReadAllLines(path);
            if (found?.GetValueOrDefault(path) is { } then)
            {
                var map = maps.TryGetValue(path, out var known) ? known : maps[path] = LineMap(then, current);
                if (place.Line <= map.Length && map[place.Line - 1] >= 0)
                {
                    place.Line = map[place.Line - 1] + 1;
                    continue;
                }
            }

            if (place.Line <= current.Length && current[place.Line - 1].Trim() == place.Quote.Trim())
            {
                continue;
            }

            var nearest = Enumerable.Range(0, current.Length).Where(index => current[index].Trim() == place.Quote.Trim())
                .OrderBy(index => Math.Abs(index - (place.Line - 1))).Select(index => index + 1).FirstOrDefault();
            if (nearest > 0)
            {
                place.Line = nearest;
            }
        }

        var anchored = cards.Where(card => card.Places.FirstOrDefault() is { Line: > 0 } place && place.File.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && Files.Exists(Path.Combine(root, place.File))).ToList();

        // Each marker above the statement its first place is in, not inside it: eShop's content-root marker stood between the
        // lines of Catalog's AddKeyedSingleton(…, (services, _) => new PhysicalFileProvider(Path.Combine(…ContentRootPath…))) (0.12).
        var above = new Dictionary<Card, int>();
        foreach (var group in anchored.GroupBy(card => card.Places[0].File, StringComparer.OrdinalIgnoreCase))
        {
            var text = Files.ReadAllText(Path.Combine(root, group.Key));
            var tree = CSharpSyntaxTree.ParseText(text);
            var source = tree.GetText();
            foreach (var card in group)
            {
                above[card] = card.Places[0].Line;
                if (card.Places[0].Line > source.Lines.Count)
                {
                    continue;
                }

                var line = source.Lines[card.Places[0].Line - 1];
                var first = line.ToString().Length - line.ToString().TrimStart().Length;
                var token = tree.GetRoot().FindToken(line.Start + first);
                if (token.Parent?.AncestorsAndSelf().FirstOrDefault(node =>
                        (node is StatementSyntax and not BlockSyntax) ||
                        (node is MemberDeclarationSyntax and not BaseTypeDeclarationSyntax and not BaseNamespaceDeclarationSyntax)) is { } statement)
                {
                    var start = source.Lines.GetLineFromPosition(statement.SpanStart).LineNumber + 1;
                    if (start < card.Places[0].Line)
                    {
                        above[card] = start;
                    }
                }
            }
        }

        // How many lines each marker takes does not depend on the numbers in it.
        var sizes = anchored.ToDictionary(card => card, card => Lines(card, (_, line) => line, Last).Count);
        int Mapped(string file, int line) => line + anchored.Where(card => string.Equals(card.Places[0].File, file, StringComparison.OrdinalIgnoreCase) && above[card] <= line).Sum(card => sizes[card]);

        var written = new List<string>();
        foreach (var group in anchored.GroupBy(card => card.Places[0].File, StringComparer.OrdinalIgnoreCase))
        {
            var path = Path.Combine(root, group.Key);
            var text = Files.ReadAllText(path);
            var newLine = NewLineOf(text);
            var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').ToList();
            foreach (var card in group.OrderByDescending(card => above[card]).ThenByDescending(card => card.Key, StringComparer.Ordinal))
            {
                var at = above[card] - 1;
                if (at >= lines.Count)
                {
                    continue;
                }

                var indent = lines[at][..(lines[at].Length - lines[at].TrimStart().Length)];
                lines.InsertRange(at, Lines(card, Mapped, Last, root).Select(line => $"{indent}// {line}".TrimEnd()));
            }

            Files.Write(path, string.Join(newLine, lines));
            written.Add(path);
        }

        return written;
    }

    /// <summary>
    /// Where each line of a file's earlier text is in its text now, -1 for a line that is not there
    /// unchanged: the longest common sequence of lines, after the common start and end.
    /// </summary>
    internal static int[] LineMap(string[] then, string[] now)
    {
        // A number for each line's text: numbers are compared faster.
        var numbers = new Dictionary<string, int>(StringComparer.Ordinal);
        int[] Numbered(string[] lines) => [.. lines.Select(line => numbers.TryGetValue(line, out var known) ? known : numbers[line] = numbers.Count)];

        var map = Enumerable.Repeat(-1, then.Length).ToArray();
        Match(Numbered(then), 0, then.Length, Numbered(now), 0, now.Length, map);
        return map;
    }

    /// <summary>The cells one table may have, 4 MB; what changed in a file is far below it, a file written anew is not.</summary>
    private const long Cells = 1 << 20;

    /// <summary>
    /// The longest common sequence of two ranges of lines, into the map. A table of rows by columns for what fits;
    /// else halved where a longest sequence passes (Hirschberg), which takes memory for two rows.
    /// </summary>
    private static void Match(int[] then, int start, int endThen, int[] now, int startNow, int endNow, int[] map)
    {
        while (start < endThen && startNow < endNow && then[start] == now[startNow])
        {
            map[start++] = startNow++;
        }

        while (endThen > start && endNow > startNow && then[endThen - 1] == now[endNow - 1])
        {
            map[--endThen] = --endNow;
        }

        // The middle: what changed, small next to the file.
        var rows = endThen - start;
        var columns = endNow - startNow;
        if (rows == 0 || columns == 0)
        {
            return;
        }

        if (rows > 1 && (long)rows * columns > Cells)
        {
            var middle = start + rows / 2;
            var above = Lengths(then, start, middle, now, startNow, columns, forward: true);
            var below = Lengths(then, middle, endThen, now, startNow, columns, forward: false);
            var split = Enumerable.Range(0, columns + 1).MaxBy(column => above[column] + below[column]);
            Match(then, start, middle, now, startNow, startNow + split, map);
            Match(then, middle, endThen, now, startNow + split, endNow, map);
            return;
        }

        var length = new int[rows + 1, columns + 1];
        for (var i = rows - 1; i >= 0; i--)
        {
            for (var j = columns - 1; j >= 0; j--)
            {
                length[i, j] = then[start + i] == now[startNow + j] ? length[i + 1, j + 1] + 1 : Math.Max(length[i + 1, j], length[i, j + 1]);
            }
        }

        for (int i = 0, j = 0; i < rows && j < columns;)
        {
            if (then[start + i] == now[startNow + j])
            {
                map[start + i] = startNow + j;
                i++;
                j++;
            }
            else if (length[i + 1, j] >= length[i, j + 1])
            {
                i++;
            }
            else
            {
                j++;
            }
        }
    }

    /// <summary>The longest common sequence of the rows with the columns up to each one, or, backward, from each one on.</summary>
    private static int[] Lengths(int[] then, int from, int to, int[] now, int startNow, int columns, bool forward)
    {
        var previous = new int[columns + 1];
        var current = new int[columns + 1];
        for (var i = 0; i < to - from; i++)
        {
            var line = forward ? then[from + i] : then[to - 1 - i];
            if (forward)
            {
                for (var j = 1; j <= columns; j++)
                {
                    current[j] = line == now[startNow + j - 1] ? previous[j - 1] + 1 : Math.Max(previous[j], current[j - 1]);
                }
            }
            else
            {
                for (var j = columns - 1; j >= 0; j--)
                {
                    current[j] = line == now[startNow + j] ? previous[j + 1] + 1 : Math.Max(previous[j], current[j + 1]);
                }
            }

            (previous, current) = (current, previous);
        }

        return previous;
    }

    /// <summary>The markers on disk, in the solution.</summary>
    public static List<MarkerRecord> Read(string root)
    {
        var files = Sources(root);
        var markers = new List<MarkerRecord>();
        var shownFrom = Base(root);
        foreach (var file in files)
        {
            var text = Files.ReadAllText(file);
            if (!text.Contains(Tag, StringComparison.Ordinal))
            {
                continue;
            }

            var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                var trimmed = lines[i].TrimStart();
                if (!trimmed.StartsWith("// " + Tag, StringComparison.Ordinal))
                {
                    continue;
                }

                var end = i;
                var body = new StringBuilder();
                while (end < lines.Length && lines[end].TrimStart().StartsWith("//", StringComparison.Ordinal))
                {
                    var content = lines[end].TrimStart()[2..];
                    body.Append(content.StartsWith(' ') ? content[1..] : content).Append('\n');
                    if (IsLast(lines[end]))
                    {
                        break;
                    }

                    end++;
                }

                var head = MarkerHead.Match(trimmed);
                var first = head.Groups[2].Value;
                markers.Add(new MarkerRecord
                {
                    File = ProcessFacts.Relative(shownFrom, file),
                    Line = i + 1,
                    EndLine = Math.Min(end, lines.Length - 1) + 1,
                    Kind = head.Groups[1].Value,
                    Summary = first.Contains(". ", StringComparison.Ordinal) ? first[..(first.IndexOf(". ", StringComparison.Ordinal) + 1)] : first,
                    Text = body.ToString().TrimEnd(),
                });
                i = end;
            }
        }

        return [.. markers.OrderBy(marker => marker.File, StringComparer.OrdinalIgnoreCase).ThenBy(marker => marker.Line)];
    }

    /// <summary>The line break a file's text uses: CRLF where it has one, else LF.</summary>
    internal static string NewLineOf(string text) => text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

    /// <summary>A file written back in the encoding it was in, with the byte order mark where it had one; in UTF-8 where that encoding has not all of the text's characters.</summary>
    internal static void Write(string path, string text)
    {
        var encoding = File.Exists(path) ? Files.EncodingOf(File.ReadAllBytes(path)) : new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        File.WriteAllText(path, text, encoding.GetString(encoding.GetBytes(text)) == text ? encoding : Encoding.UTF8);
    }

    [GeneratedRegex("TODO", RegexOptions.IgnoreCase)]
    private static partial Regex Todo { get; }

    [GeneratedRegex(@"MODULE-JOIN\(([^)]*)\):\s*(.*)$")]
    private static partial Regex MarkerHead { get; }
}
