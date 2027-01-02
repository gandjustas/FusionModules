using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using FusionModules.Tool.Probe;

namespace FusionModules.Tool;

/// <summary>
/// .fusionmodules/join-decisions.json: what join marked and the owner decided to keep. eShop's redo ran join again after
/// its in-process calls: 18 markers, most of them deliberate changes, and nothing to say so with — a marker deleted comes
/// back while its reason stays. Written by <c>join --accept</c> or by hand; docs/reference/join.md describes it.
/// </summary>
internal sealed class JoinDecisionsFile
{
    /// <summary>The schema, for an editor: schemas/join-decisions.schema.json.</summary>
    [JsonPropertyName("$schema")]
    public string? Schema { get; set; }

    /// <summary>
    /// --keep-contexts, given once: the modules keep their DbContexts on every run after. Without it, a run that forgot the flag — a local
    /// model's, on eShop, its context compacted in between — took the contexts of a joined host apart. Null when never given.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? KeepContexts { get; set; }

    public List<JoinDecision> Decisions { get; set; } = [];
}

internal sealed class JoinDecision
{
    /// <summary>The marker's kind: join-registration, join-name-registry, …</summary>
    public string Kind { get; set; } = "";

    /// <summary>What the marker is about: the whole difference line, or the type, the service, the file.</summary>
    public string Subject { get; set; } = "";

    /// <summary>The marker's first sentence when it was decided, for the reader; not compared.</summary>
    public string? Title { get; set; }

    public string Why { get; set; } = "";

    /// <summary>
    /// The lines of code the marker stood on, where its subject does not say them: another line, or one more, is another
    /// marker, and the decision does not hold for it. Null for a difference, whose subject is all of it.
    /// </summary>
    public List<string>? Code { get; set; }
}

/// <summary>Part of <see cref="Joiner"/>: the markers the owner has decided, taken out of what join writes.</summary>
internal sealed partial class Joiner
{
    internal const string DecisionsFile = ".fusionmodules/join-decisions.json";

    private const string DecisionsSchema = "https://raw.githubusercontent.com/gandjustas/FusionModules/master/schemas/join-decisions.schema.json";

    /// <summary>Kinds that say join could not check something: there is nothing decided in them, and a decision would hide it.</summary>
    private static readonly HashSet<string> Undecidable = new(StringComparer.Ordinal) { "join-not-compared", "join-error", "join-status" };

    private static readonly JsonSerializerOptions DecisionsFormat = new(JsonFormat.Options)
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    private JoinDecisionsFile decisions = new();

    /// <summary>Whether an earlier run was given --keep-contexts and wrote it down.</summary>
    internal static bool KeepsContexts(string root)
    {
        var joiner = Over(root);
        joiner.ReadDecisions();
        return joiner.decisions.KeepContexts == true;
    }

    /// <summary>--keep-contexts of an earlier run is this one's.</summary>
    internal void RememberContexts()
    {
        if (decisions.KeepContexts == true && !options.KeepContexts)
        {
            options.KeepContexts = true;
            report.Notes.Add($"--keep-contexts, as an earlier run was given it ({DecisionsFile}): every DbContext stays as it is. To have them merged, take \"keepContexts\" out of the file");
        }
    }

    /// <summary>--keep-contexts written down, where there is a context to keep.</summary>
    internal void KeepContextsFrom(IEnumerable<HostInfo> joined)
    {
        if (options.KeepContexts && decisions.KeepContexts != true && joined.Any(host => host.Runtime?.DbContexts is { Count: > 0 }))
        {
            decisions.KeepContexts = true;
            WriteDecisions();
        }
    }

    private void WriteDecisions()
    {
        decisions.Schema ??= DecisionsSchema;
        Files.Write(Path.Combine(root, DecisionsFile), JsonSerializer.Serialize(decisions, JsonFormat.Options) + "\n");
    }

    /// <summary>The decisions of the solution, read before anything is built: a file join cannot read stops it, as a decision that silently means nothing is worse than none.</summary>
    internal void ReadDecisions()
    {
        var path = Path.Combine(root, DecisionsFile);
        if (!Files.Exists(path))
        {
            return;
        }

        try
        {
            decisions = JsonSerializer.Deserialize<JoinDecisionsFile>(Files.ReadAllText(path), DecisionsFormat) ?? new JoinDecisionsFile();
        }
        catch (JsonException exception)
        {
            throw new InventoryInputException($"{DecisionsFile} is not a decisions file: {exception.Message}");
        }

        // A null written by hand is what the file does not say: the deserializer puts it in a property that is never null.
        if (decisions.Decisions is null)
        {
            throw new InventoryInputException($"{DecisionsFile} is not a decisions file: \"decisions\" is null, where a list is expected.");
        }

        var seen = new HashSet<(string, string)>();
        foreach (var decision in decisions.Decisions)
        {
            var name = decision is null ? string.Empty : $"{decision.Kind} {decision.Subject}".Trim();
            var wrong = decision is null || !Markers.IsJoins(decision.Kind ?? string.Empty) || string.IsNullOrWhiteSpace(decision.Subject) ? "a decision needs the kind of a marker of join's (join-…) and its subject"
                : string.IsNullOrWhiteSpace(decision.Why) ? "a decision needs a why"
                : decision.Code?.Contains(null!) == true ? "a line of its code is null"
                : Undecidable.Contains(decision.Kind!) ? "join could not check what this marker names, so there is nothing to decide: fix it"
                : !seen.Add((decision.Kind!, decision.Subject)) ? "decided twice"
                : null;
            if (wrong is not null)
            {
                throw new InventoryInputException($"{DecisionsFile}: {(name.Length > 0 ? name : "(empty)")}: {wrong}.");
            }
        }
    }

    /// <summary>
    /// The cards less the ones decided. With --accept, a card of the kind and subject it names is decided now — not on a run
    /// that joins services: its markers no one has read yet. What is decided leaves the report's differences; the file is written with
    /// the rest of join's result.
    /// </summary>
    internal List<Card> Undecided(List<Card> cards, bool joinsNow)
    {
        var left = new List<Card>();
        var found = new HashSet<JoinDecision>();
        var taken = new List<JoinDecision>();
        foreach (var card in cards)
        {
            var (kind, subject) = (card.Kind, card.Key.StartsWith(card.Kind + "|", StringComparison.Ordinal) ? card.Key[(card.Kind.Length + 1)..] : card.Key);
            var code = report.Differences.Contains(subject) ? null : CodeOf(card);
            var known = decisions.Decisions.FirstOrDefault(decision => decision.Kind == kind && decision.Subject == subject);
            if (known is not null)
            {
                found.Add(known);
            }

            var holds = known is not null && (code is null || (known.Code is { } then && then.Order(StringComparer.Ordinal).SequenceEqual(code, StringComparer.Ordinal)));
            if (!holds && options.Accept && !joinsNow && (options.AcceptKind is null || options.AcceptKind == kind) &&
                (options.AcceptSubject is null || Analyzer.GlobMatches(options.AcceptSubject, subject)) && !Undecidable.Contains(kind))
            {
                if (known is not null)
                {
                    decisions.Decisions.Remove(known);
                }

                known = new JoinDecision { Kind = kind, Subject = subject, Title = TitleOf(card), Why = options.Why!, Code = code };
                decisions.Decisions.Add(known);
                found.Add(known);
                holds = true;
                taken.Add(known);
            }

            if (holds)
            {
                report.Decided.Add(known!);
                if (code is null)
                {
                    report.Differences.RemoveAll(difference => difference == subject);
                    decidedDifferences.Add(subject);
                }
                else
                {
                    decidedMarkers.Add(known!);
                }

                continue;
            }

            if (known is not null)
            {
                report.Notes.Add($"{DecisionsFile}: {kind} {subject}: decided for other code than there is now — the marker is back; decide it again with --accept, or do what it says");
            }

            left.Add(card);
        }

        foreach (var stale in decisions.Decisions.Where(decision => !found.Contains(decision)))
        {
            report.Notes.Add($"{DecisionsFile}: {stale.Kind} {stale.Subject}: decided, and no longer found — take the decision out");
        }

        if (options.Accept && joinsNow)
        {
            report.Notes.Add("--accept decided nothing: this run joins services, and no one has read its markers yet — read them, then run join again with --accept");
        }
        else if (options.Accept && taken.Count == 0)
        {
            report.Notes.Add($"--accept decided nothing: no marker{(options.AcceptKind is { } only ? $" {only}" : string.Empty)}{(options.AcceptSubject is { } about ? $" about \"{about}\"" : string.Empty)} is left to decide");
        }

        if (taken.Count > 0)
        {
            // Each by name: --accept takes several at once, and one taken unread is a difference nobody will see again.
            report.Notes.Add($"--accept decided {taken.Count.ToString(CultureInfo.InvariantCulture)} on this run, because \"{options.Why}\":");
            report.Notes.AddRange(taken.Select(decision => $"  {decision.Kind} {decision.Subject}"));
            decisions.Decisions = [.. decisions.Decisions.OrderBy(decision => decision.Kind, StringComparer.Ordinal).ThenBy(decision => decision.Subject, StringComparer.Ordinal)];
            WriteDecisions();
        }

        return left;
    }

    /// <summary>The differences the owner decided: out of the report's, and still not "the same" in its verification.</summary>
    private readonly List<string> decidedDifferences = [];

    /// <summary>The markers decided that no difference of the composition shows: what only the source says, and a service left out.</summary>
    private readonly List<JoinDecision> decidedMarkers = [];

    /// <summary>The code a card is about: its places' lines, and what else it was made of; without the line numbers, which any edit moves.</summary>
    private static List<string> CodeOf(Card card) =>
        [.. card.Places.Select(place => $"{place.File}: {place.Quote.Trim()}").Concat(card.Evidence).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    /// <summary>A card's title as one line, its places by their files alone.</summary>
    private static string TitleOf(Card card) =>
        LineNumber().Replace(PlaceToken().Replace(card.Title, "$1"), "$1");

    [GeneratedRegex(@"[⟪⟦]([^⟫⟧]+)[⟫⟧]")]
    private static partial Regex PlaceToken();

    [GeneratedRegex(@"(\.(?:cs|razor|cshtml|json)):\d+")]
    private static partial Regex LineNumber();
}
