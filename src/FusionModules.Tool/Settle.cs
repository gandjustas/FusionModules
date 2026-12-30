using System.Text.RegularExpressions;

namespace FusionModules.Tool;

/// <summary>What becomes of a card: the tool's own edit, a line of the report, or a marker.</summary>
internal enum Settlement
{
    /// <summary>Every place has its edit: the tool makes it, and the build says whether it holds.</summary>
    Apply,

    /// <summary>The host starts without it: a difference in behaviour, a line of the report, nothing in the code.</summary>
    Difference,

    /// <summary>The host does not start without it, or the modules are not one host's without it, and the tool has no edit for it: a MODULE-JOIN marker.</summary>
    Mark,
}

/// <summary>
/// The rule of 29.11.2026, widened 03.12.2026: a marker where the services do not run in one host
/// without the edit — a collision the inventory found that stops the start — or where code is to
/// change before join though the start does not stop: a route two modules serve, an endpoint name two
/// give. A card whose every place says what the line becomes is convert's to make; any other about
/// behaviour — settings the modules value otherwise among them, which are join's — is a line of the
/// report.
/// </summary>
internal static class Settle
{
    /// <summary>
    /// What becomes of the card, by the one rule: convert's edit where every place says what its line
    /// becomes; else a marker where its subject stops one host's start; else a line of the report.
    /// </summary>
    public static Settlement Of(Card card) =>
        Applicable(card) ? Settlement.Apply : Unmade(card);

    /// <summary>A card convert does not make — no edit, or one that did not hold: a marker where its subject stops the start or is to settle before join, else a line.</summary>
    public static Settlement Unmade(Card card) => card.StopsStart || card.BeforeJoin ? Settlement.Mark : Settlement.Difference;

    /// <summary>Some place changes, and every one that does is a line on disk that goes or becomes the code given.</summary>
    public static bool Applicable(Card card)
    {
        if (card.OwnersEdit || card.Places.Count == 0)
        {
            return false;
        }

        var edits = card.Places.Where(Changes).ToList();
        return edits.Count > 0 && edits.All(place => place.Line > 0 && !string.IsNullOrWhiteSpace(place.Quote));
    }

    /// <summary>A place whose line changes: it goes, or becomes code other than it was.</summary>
    public static bool Changes(CardPlace place) =>
        place.Removed || (place.Became is { } became && became != place.Was);

    /// <summary>
    /// The card's edits made in the files under the root, each place's line found by its number or,
    /// moved since, by its text alone. The files as they were before, to put back; null — and nothing
    /// written — where a place's line is not found once.
    /// </summary>
    public static Dictionary<string, string>? Apply(string root, Card card)
    {
        var originals = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var edited = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var newLines = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in card.Places.Where(Changes).GroupBy(place => FileOf(root, place), StringComparer.OrdinalIgnoreCase))
        {
            if (!Files.Exists(group.Key))
            {
                return null;
            }

            var text = Files.ReadAllText(group.Key);
            originals[group.Key] = text;
            newLines[group.Key] = Markers.NewLineOf(text);
            var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').ToList();

            // Each place's line, found before any is edited; the edits from the bottom up.
            var found = new List<(int Index, CardPlace Place)>();
            foreach (var place in group)
            {
                var index = place.Line - 1 < lines.Count && place.Line > 0 && lines[place.Line - 1].Trim() == place.Quote.Trim()
                    ? place.Line - 1
                    : lines.FindAll(line => line.Trim() == place.Quote.Trim()).Count == 1 ? lines.FindIndex(line => line.Trim() == place.Quote.Trim()) : -1;
                if (index < 0 || found.Any(item => item.Index == index))
                {
                    return null;
                }

                found.Add((index, place));
            }

            foreach (var (index, place) in found.OrderByDescending(item => item.Index))
            {
                if (place.Removed)
                {
                    // Only a whole statement on its line goes: its parentheses close on it.
                    if (place.Quote.Count(c => c == '(') != place.Quote.Count(c => c == ')'))
                    {
                        return null;
                    }

                    lines.RemoveAt(index);
                    continue;
                }

                var indent = lines[index][..(lines[index].Length - lines[index].TrimStart().Length)];
                var became = place.Became!.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
                // The first line takes the line's indent; the others keep theirs (written for the place).
                var written = became.Select((line, i) => i == 0 ? indent + line.TrimStart() : (line.Length > 0 && !char.IsWhiteSpace(line[0]) ? indent + line : line)).ToList();
                lines.RemoveAt(index);
                lines.InsertRange(index, written);
            }

            edited[group.Key] = lines;
        }

        if (edited.Count == 0)
        {
            return null;
        }

        foreach (var (file, lines) in edited)
        {
            Files.Write(file, string.Join(newLines[file], lines));
        }

        return originals;
    }

    /// <summary>
    /// The file a place's line is in: its own, where the line is; else the one C# file of the solution
    /// that has it — a statement that moved from its program into the module since the card named
    /// it (MultiShop's AddAuthentication).
    /// </summary>
    private static string FileOf(string root, CardPlace place)
    {
        var own = Path.GetFullPath(Path.Combine(root, place.File));
        bool Has(string file) => Files.ReadAllLines(file).Any(line => line.Trim() == place.Quote.Trim());
        if (Files.Exists(own) && Has(own))
        {
            return own;
        }

        var found = Markers.Sources(root).Where(Has).Take(2).ToList();
        return found.Count == 1 ? Path.GetFullPath(found[0]) : own;
    }

    /// <summary>The files put back as they were.</summary>
    public static void Undo(Dictionary<string, string> originals)
    {
        foreach (var (file, text) in originals)
        {
            Files.Write(file, text);
        }
    }

    /// <summary>The card as one line of the report: what differs, and what the host does about it.</summary>
    public static string Line(Card card)
    {
        var what = card.Title.TrimEnd('.', ' ');
        var main = Instruction(card.Choice);
        // An edit recommended, not made — said so, so that the line does not read as done (eShop,
        // arcade, progcoder in round 6: "X's own key … in the host's settings").
        return main is null ? $"{card.Kind}: {what}." : card.OwnersEdit ? $"{card.Kind}: {what}. Not made by convert; recommended: {main}" : $"{card.Kind}: {what}. {main}";
    }

    /// <summary>Where convert edited for a card: " Edited at file:line, …", each place it changed; empty where it changed none.</summary>
    public static string EditedAt(Card card)
    {
        var places = card.Places.Where(place => place.Removed || (place.Became is { } became && became != place.Quote))
            .Select(place => $"{place.File}:{place.Line.ToString(System.Globalization.CultureInfo.InvariantCulture)}").Distinct(StringComparer.Ordinal).ToList();
        return places.Count == 0 ? string.Empty : $" Edited at {string.Join(", ", places)}.";
    }

    /// <summary>A card's choice as one instruction on one line; null where it has none.</summary>
    public static string? Instruction(string? choice) =>
        string.IsNullOrWhiteSpace(choice)
            ? null
            : string.Join(" ", choice.Replace("\r", "", StringComparison.Ordinal).Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0));
}
