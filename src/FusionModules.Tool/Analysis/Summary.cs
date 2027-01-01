namespace FusionModules.Tool;

/// <summary>
/// What a report says first, before any metric: the size of what was read, the few findings that matter most in plain words, each
/// with its evidence, and one step to take first. <c>evaluate</c> and <c>modularize</c> fill it from their own documents; the
/// console, the Markdown, the JSON and the HTML show the same.
/// </summary>
internal sealed class ReportSummary
{
    // What a note of an analysis read in part begins with: a report made of one says it too.
    public const string NotRead = "Not read — ";
    public const string RestoreErrors = "Restore reported errors";
    public const string Generator = "The source generator ";

    /// <summary>What the note of an inventory file taken before the code changed begins with.</summary>
    public const string StaleInventory = "The inventory is older than the code";

    /// <summary>One sentence: projects, types, entries.</summary>
    public string Size { get; set; } = "";

    /// <summary>The most important first, five at most.</summary>
    public List<Finding> Findings { get; set; } = [];

    /// <summary>What to do first; absent when nothing is to be done.</summary>
    public FirstStep? FirstStep { get; set; }

    /// <summary>The notes that say the analysis read a part of the solution, or an inventory of the code as it was, a line each.</summary>
    public static IEnumerable<string> OfWhatWasNotRead(IEnumerable<string> notes) =>
        notes.Where(n => new[] { NotRead, RestoreErrors, Generator, StaleInventory }.Any(kind => n.StartsWith(kind, StringComparison.Ordinal))).Select(n => n.Split('\n')[0].TrimEnd());

    /// <summary>The finding before all others when projects were not read: the rest is of the others. Null when all were.</summary>
    public static Finding? Unread(IReadOnlyList<string> notes)
    {
        var names = notes.Where(n => n.StartsWith(NotRead, StringComparison.Ordinal)).Select(n => n[NotRead.Length..].Split(':')[0]).ToList();
        return names.Count == 0 ? null : new Finding
        {
            Kind = "not-read",
            Text = $"{names.Count} project{(names.Count == 1 ? "" : "s")} could not be read: all that follows is of the others.",
            Do = "see why in the notes, make the solution restore and build, and run it again.",
            Evidence = [.. names.Take(5)],
        };
    }

    /// <summary>The finding of an inventory file taken before the code changed. Null when it was not.</summary>
    public static Finding? Stale(IReadOnlyList<string> notes) =>
        notes.FirstOrDefault(n => n.StartsWith(StaleInventory, StringComparison.Ordinal)) is not { } note ? null : new Finding
        {
            Kind = "stale-inventory",
            Text = note,
            Do = "take the inventory again if what the hosts set up has changed.",
        };
}

internal sealed class Finding
{
    /// <summary>
    /// evaluate: not-read | stale-inventory | boundary-violation | project-cycle | unused-reference | thin-reference | shared-type | wide-radius | folder-cycle | untested.
    /// modularize: not-read | stale-inventory | phase1 | topology | proposal | shared-entity | under-floor | client.
    /// </summary>
    public string Kind { get; set; } = "";

    /// <summary>What is so, in plain words.</summary>
    public string Text { get; set; } = "";

    /// <summary>What to do about it; absent when it is for information.</summary>
    public string? Do { get; set; }

    /// <summary>Where it shows: files and lines, or the names it is about; the first few.</summary>
    public List<string> Evidence { get; set; } = [];
}

internal sealed class FirstStep
{
    public string Text { get; set; } = "";

    /// <summary>The command to run for it, when it is one.</summary>
    public string? Command { get; set; }
}

internal static class SummaryWriter
{
    /// <summary>The summary as the top of a Markdown report: a section of its own.</summary>
    public static void Markdown(TextWriter writer, ReportSummary summary)
    {
        writer.WriteLine("## Summary");
        writer.WriteLine();
        writer.WriteLine(summary.Size);
        writer.WriteLine();
        if (summary.Findings.Count == 0)
        {
            writer.WriteLine("Nothing stands out.");
        }

        var number = 0;
        foreach (var finding in summary.Findings)
        {
            writer.WriteLine($"{++number}. {finding.Text}" + (finding.Do is { } todo ? $" **Do:** {todo}" : ""));
            foreach (var evidence in finding.Evidence)
            {
                writer.WriteLine($"   - `{evidence}`");
            }
        }

        if (summary.FirstStep is { } first)
        {
            writer.WriteLine();
            writer.WriteLine($"**First step:** {first.Text}");
            if (first.Command is { } command)
            {
                writer.WriteLine();
                writer.WriteLine("```");
                writer.WriteLine(command);
                writer.WriteLine("```");
            }
        }

        writer.WriteLine();
    }

    /// <summary>The summary on the console, after the report is written to files: what to read first, without opening them.</summary>
    public static void Console(TextWriter writer, ReportSummary summary)
    {
        writer.WriteLine();
        writer.WriteLine(summary.Size);
        var number = 0;
        foreach (var finding in summary.Findings)
        {
            writer.WriteLine($"  {++number}. {finding.Text}");
            if (finding.Do is { } todo)
            {
                writer.WriteLine($"     Do: {todo}");
            }

            // All of it, a few lines a finding: of "4 references" three were shown, and the reader went to the report for the fourth.
            foreach (var evidence in finding.Evidence)
            {
                writer.WriteLine($"     - {evidence}");
            }
        }

        if (summary.FirstStep is { } first)
        {
            writer.WriteLine($"First step: {first.Text}");
            if (first.Command is { } command)
            {
                writer.WriteLine($"  {command}");
            }
        }
    }
}
