using System.Text.Json;
using System.Text.RegularExpressions;
using FusionModules.Tool.Probe;

namespace FusionModules.Tool.Check;

/// <summary>
/// The code as it is against the baseline. A new cycle fails; a new dependency a rule forbids fails, one the baseline had
/// already is a warning; a threshold fails only where the configuration sets one. Every other change is a delta, said and
/// not judged.
/// </summary>
internal static class Checker
{
    public const string ConfigFile = "check.json";

    public const string BaselineFile = "baseline.json";

    public const int MostPlaces = 5;

    /// <summary>The folder the configuration and the baseline are in by default: .fusionmodules beside the solution.</summary>
    public static string Folder(string input) => Path.Combine(BuildLeftovers.DirectoryOf(input), ".fusionmodules");

    /// <summary>Written by hand: comments and trailing commas are fine, a key the tool does not know is a mistake, not a rule off.</summary>
    private static readonly JsonSerializerOptions ConfigOptions = new(JsonFormat.Options)
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
    };

    public static async Task<CheckConfig> ReadConfigAsync(string? path, string input)
    {
        var file = path ?? Path.Combine(Folder(input), ConfigFile);
        if (!File.Exists(file))
        {
            return path is null ? new CheckConfig() : throw new CheckInputException($"{path}: no such configuration.");
        }

        CheckConfig config;
        try
        {
            config = JsonSerializer.Deserialize<CheckConfig>(await File.ReadAllTextAsync(file), ConfigOptions) ?? new CheckConfig();
        }
        catch (JsonException exception)
        {
            throw new CheckInputException($"{file} is not a check configuration: {exception.Message}");
        }

        foreach (var rule in config.Forbid.Where(r => string.IsNullOrWhiteSpace(r.From) || string.IsNullOrWhiteSpace(r.To)))
        {
            throw new CheckInputException($"{file}: a forbid rule needs both from and to (a glob, * for any) — {JsonSerializer.Serialize(rule, JsonFormat.Options)}.");
        }

        return config;
    }

    public static async Task<BaselineDocument> ReadBaselineAsync(string? path, string input)
    {
        var file = path ?? Path.Combine(Folder(input), BaselineFile);
        if (!File.Exists(file))
        {
            throw new CheckInputException($"{file}: no baseline. Make one with: dotnet modules baseline create {input}");
        }

        BaselineDocument? baseline;
        try
        {
            baseline = JsonSerializer.Deserialize<BaselineDocument>(await File.ReadAllTextAsync(file), JsonFormat.Options);
        }
        catch (JsonException exception)
        {
            throw new CheckInputException($"{file} is not a baseline: {exception.Message}");
        }

        return baseline is { Kind: "baseline" } && baseline.SchemaVersion == 1
            ? baseline
            : throw new CheckInputException($"{file} is not a baseline this tool reads (kind baseline, schemaVersion 1): make it again with baseline create.");
    }

    /// <summary>Whether a name matches a glob: * any run of characters, ? one; case as written.</summary>
    internal static bool Matches(string glob, string name) =>
        Regex.IsMatch(name, "^" + Regex.Escape(glob).Replace("\\*", ".*", StringComparison.Ordinal).Replace("\\?", ".", StringComparison.Ordinal) + "$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>The separations boundaries.json declares, as forbid rules both ways: at the level 'declared', whose modules they name.</summary>
    public static CheckConfig WithSeparations(CheckConfig config, Boundaries? boundaries, string level)
    {
        if (boundaries is null || level != "declared")
        {
            return config;
        }

        var why = (Separation s) => s.Why ?? $"declared separate in {Path.GetFileName(boundaries.File)}";
        config.Forbid.AddRange(boundaries.Config.Separate.SelectMany(s => new[]
        {
            new ForbiddenDependency { From = s.Between[0], To = s.Between[1], Why = why(s) },
            new ForbiddenDependency { From = s.Between[1], To = s.Between[0], Why = why(s) },
        }));
        return config;
    }

    public static CheckReport Compare(Snapshot now, BaselineDocument baseline, CheckConfig config, string tool, string? commit)
    {
        var report = new CheckReport { Tool = tool, Commit = commit, BaselineCommit = baseline.Commit, Level = now.Level };
        var before = baseline.Dependencies.Select(d => (d.From, d.To)).ToHashSet();
        var renamed = baseline.Modules.Except(now.Modules, StringComparer.Ordinal).ToList();
        if (renamed.Count > 0)
        {
            report.Notes.Add($"Modules of the baseline that are not there now (renamed or removed): {string.Join(", ", renamed.Take(10))}. Their dependencies count as removed, and those of a new name as added.");
        }

        DependencyChange Change((string From, string To) link)
        {
            var places = now.Places.GetValueOrDefault(link) ?? [];
            return new DependencyChange
            {
                From = link.From,
                To = link.To,
                Links = now.Links.GetValueOrDefault(link),
                Places = [.. places.OrderByDescending(p => p.Weight).ThenBy(p => p.Place.File, StringComparer.Ordinal).ThenBy(p => p.Place.Line)
                    .Select(p => p.Place).DistinctBy(p => (p.File, p.Line)).Take(MostPlaces)],
                PlacesTotal = places.Select(p => (p.Place.File, p.Place.Line)).Distinct().Count(),
            };
        }

        var added = now.Links.Keys.Where(l => !before.Contains(l)).OrderBy(l => l.From, StringComparer.Ordinal).ThenBy(l => l.To, StringComparer.Ordinal).ToList();
        report.Added = [.. added.Select(Change)];
        report.Removed = [.. baseline.Dependencies.Where(d => !now.Links.ContainsKey((d.From, d.To))).Select(d => new DependencyChange { From = d.From, To = d.To, Links = d.Links })];

        // A new cycle: a dependency inside a cycle now that was not inside one in the baseline — a cycle made, or one that grew.
        var cyclicBefore = Snapshot.CyclicOf(baseline.Modules, before);
        var cyclicNow = now.CyclicLinks;
        foreach (var cycle in now.Cycles)
        {
            var members = cycle.ToHashSet(StringComparer.Ordinal);
            var fresh = cyclicNow.Where(l => members.Contains(l.From) && !cyclicBefore.Contains(l))
                .OrderBy(l => l.From, StringComparer.Ordinal).ThenBy(l => l.To, StringComparer.Ordinal).ToList();
            if (fresh.Count == 0)
            {
                continue;
            }

            // The dependencies the change added are what made it: those are what to annotate; a link that was there and is in the cycle now only because of them is not.
            var made = fresh.Where(l => !before.Contains(l)).ToList();
            fresh = made.Count > 0 ? made : fresh;

            var grew = baseline.Cycles.Any(c => c.Any(members.Contains));
            report.Findings.Add(new CheckFinding
            {
                Rule = "new-cycle",
                Text = (grew ? $"A cycle grew: {string.Join(", ", cycle)} use each other now" : $"A new cycle: {string.Join(", ", cycle)} use each other")
                    + $". The {(fresh.Count == 1 ? "dependency" : "dependencies")} that made it: {string.Join("; ", fresh.Select(l => $"{l.From} → {l.To}"))}.",
                Dependencies = [.. fresh.Select(Change)],
            });
        }

        // A forbidden dependency: new, an error; in the baseline already, a warning, so it is not forgotten.
        foreach (var link in now.Links.Keys.OrderBy(l => l.From, StringComparer.Ordinal).ThenBy(l => l.To, StringComparer.Ordinal))
        {
            if (config.Forbid.FirstOrDefault(r => Matches(r.From, link.From) && Matches(r.To, link.To)) is not { } rule)
            {
                continue;
            }

            var known = before.Contains(link);
            report.Findings.Add(new CheckFinding
            {
                Rule = "forbidden",
                Severity = known ? "warning" : "error",
                Text = $"{link.From} → {link.To}{(known ? ", in the baseline already," : "")} is forbidden by \"{rule.From} → {rule.To}\"" + (rule.Why is { } why ? $": {why}" : "") + ".",
                Dependencies = [Change(link)],
            });
        }

        var measures = new (string Name, double? Before, double? After, Limit? Limit)[]
        {
            ("coupling", baseline.Measures.Coupling, now.Measures.Coupling, config.Thresholds?.Coupling),
            ("cohesiveLinks", baseline.Measures.CohesiveLinks, now.Measures.CohesiveLinks, config.Thresholds?.CohesiveLinks),
            ("propagationCost", baseline.Measures.PropagationCost, now.Measures.PropagationCost, config.Thresholds?.PropagationCost),
            ("dependencies", baseline.Measures.Dependencies, now.Measures.Dependencies, null),
            ("cycles", baseline.Measures.Cycles, now.Measures.Cycles, null),
            ("modules", baseline.Measures.Modules, now.Measures.Modules, null),
        };
        foreach (var (name, was, @is, limit) in measures)
        {
            report.Measures.Add(new MeasureDelta { Name = name, Before = was, After = @is });
            if (limit is null || @is is not { } value)
            {
                continue;
            }

            var broken = new List<string>();
            if (limit.Max is { } max && value > max) broken.Add(FormattableString.Invariant($"above its maximum {max:0.####}"));
            if (limit.Min is { } min && value < min) broken.Add(FormattableString.Invariant($"below its minimum {min:0.####}"));
            if (limit.MaxIncrease is { } up && was is { } b1 && value - b1 > up) broken.Add(FormattableString.Invariant($"up {value - b1:0.####} from the baseline's {b1:0.####}, more than {up:0.####}"));
            if (limit.MaxDecrease is { } down && was is { } b2 && b2 - value > down) broken.Add(FormattableString.Invariant($"down {b2 - value:0.####} from the baseline's {b2:0.####}, more than {down:0.####}"));
            if (broken.Count > 0)
            {
                report.Findings.Add(new CheckFinding { Rule = "threshold", Text = FormattableString.Invariant($"{name} is {value:0.####}: ") + string.Join("; ", broken) + "." });
            }
        }

        report.Passed = report.Findings.All(f => f.Severity != "error");
        return report;
    }
}
