using System.Globalization;

namespace FusionModules.Tool;

/// <summary>
/// What a run of convert or join checked, and what it did not: the end of its report, so that exit 0 says how much
/// it means. What is not checked is listed every time, not only in the documentation.
/// </summary>
internal sealed class VerificationReport
{
    /// <summary>
    /// structural (built, started, composes the same) | structural-with-differences (join: the differences are marked, or decided)
    /// | none (a check failed or was not reached).
    /// </summary>
    public string Guarantee { get; set; } = "none";

    /// <summary>The guarantee in one sentence: the report's last word on it.</summary>
    public string Verdict { get; set; } = "";

    public List<VerificationItem> Items { get; set; } = [];

    /// <summary>--verify-command's run, when one was given.</summary>
    public VerifyCommandReport? Command { get; set; }
}

internal sealed class VerificationItem
{
    public string Check { get; set; } = "";

    /// <summary>verified | differs | decided (join: every difference is in join-decisions.json) | failed | not-reached | not-verified</summary>
    public string Status { get; set; } = "not-verified";

    public string? Detail { get; set; }
}

internal sealed class VerifyCommandReport
{
    public string Command { get; set; } = "";

    /// <summary>Null when it did not run to its end: timed out.</summary>
    public int? ExitCode { get; set; }

    public bool TimedOut { get; set; }

    public double Seconds { get; set; }

    /// <summary>Its last lines, standard output then standard error.</summary>
    public string Output { get; set; } = "";
}

/// <summary>How far the run's own checks got: null where it did not get to the check. Published is join's: null, and it is listed as not verified.</summary>
internal sealed record VerifiedStages(bool? Built, bool? Started, bool? Compared, bool? Published = null, int RuleErrors = 0);

internal static class Verification
{
    /// <summary>The longest a --verify-command may run.</summary>
    public static readonly TimeSpan CommandTimeout = TimeSpan.FromMinutes(60);

    /// <summary>What the probe's comparison covers, each with the categories of difference lines that are about it.</summary>
    private static readonly (string Check, string[] Categories)[] Compared =
    [
        ("endpoints", ["endpoint", "response", "static asset endpoints", "static file"]),
        ("DI registrations", ["registration", "winner", "framework registrations", "registration order of"]),
        ("middleware order", ["pipeline"]),
        ("hosted services", ["hosted service", "start order of the application's hosted services"]),
        ("health checks", ["health check"]),
        ("authentication schemes", ["authentication scheme"]),
        ("DbContexts", ["DbContext", "model"]),
    ];

    private const string Publishing = "publishing";

    /// <summary>What no run checks: said with each report, with what to check it with. Publishing is, where join published the host.</summary>
    internal static readonly (string Check, string Detail)[] NotChecked =
    [
        ("middleware behaviour", "the order is compared, not what each middleware does with a request"),
        ("authentication behaviour", "the schemes are compared, not which user a request is — see the Known limits of docs/reference/join.md"),
        ("data and migrations", "no database is opened: data is not moved, migrations are not run"),
        ("message brokers", "no message is sent or received"),
        ("configuration per environment", "the host is probed in one environment, with its settings as they are"),
        (Publishing, "the host is built and started from its build's output: run dotnet publish on it"),
        ("deployment files", "compose, Dockerfiles, Kubernetes manifests and gateways are named, not run"),
    ];

    /// <param name="differencesFail">convert: a difference is a failure (nothing written); join: it is marked (exit 1).</param>
    /// <param name="decided">join: the differences the owner decided to keep, not among <paramref name="differences"/>.</param>
    /// <param name="markers">join: the decided markers no difference shows — what only the source says, a service left out. They do not change the guarantee, which is about what was compared; the verdict names them.</param>
    /// <param name="open">join: the kinds of the markers written that no difference shows. They do not change the guarantee either; without them the verdict said "passed" beside an open marker (the second case, 0.15).</param>
    /// <param name="inPart">A check, and the services it did not see whole: the host stopped, or did not start in time, before convert.</param>
    public static VerificationReport Of(VerifiedStages stages, IEnumerable<string> differences, VerifyCommandReport? command, bool differencesFail, IReadOnlyList<string>? decided = null, IReadOnlyList<JoinDecision>? markers = null, IReadOnlyList<string>? open = null, IReadOnlyDictionary<string, List<string>>? inPart = null)
    {
        var items = new List<VerificationItem>
        {
            stages.Built is true && stages.RuleErrors > 0
                ? new VerificationItem { Check = "builds", Status = "differs", Detail = $"it compiles, and analyzers stop dotnet build at {stages.RuleErrors.ToString(CultureInfo.InvariantCulture)} error(s), listed" }
                : Item("builds", stages.Built, null),
            Item("host starts", stages.Started, null),
        };
        var lines = differences.ToList();
        var start = lines.Where(line => Category(line).Split(' ')[0] is "probe" or "status" or "error" or "module" or "environment" or "build").ToList();
        if (start.Count > 0 && stages.Started is true)
        {
            items[1] = new VerificationItem { Check = "host starts", Status = differencesFail ? "failed" : "differs", Detail = Count(start) };
        }

        // A line of no check here is a difference all the same: "passed" beside it was wrong (0.19's trial: a model's line).
        var others = lines.Except(start, StringComparer.Ordinal).Where(line => !Compared.Any(compared => compared.Categories.Any(category => Category(line).StartsWith(category, StringComparison.Ordinal)))).ToList();
        if (others.Count > 0)
        {
            items.Add(new VerificationItem { Check = "what the hosts compose otherwise", Status = differencesFail ? "failed" : "differs", Detail = Count(others) });
        }

        foreach (var (check, categories) in Compared)
        {
            var mine = lines.Where(line => categories.Any(category => Category(line).StartsWith(category, StringComparison.Ordinal))).ToList();
            var kept = (decided ?? []).Where(line => categories.Any(category => Category(line).StartsWith(category, StringComparison.Ordinal))).ToList();
            if (stages.Compared is true && mine.Count == 0 && inPart?.GetValueOrDefault(check) is { Count: > 0 } partly)
            {
                items.Add(new VerificationItem { Check = check, Status = "not-verified", Detail = $"compared in part: {string.Join(", ", partly)} stopped, or did not start in time, when it ran before convert" });
                continue;
            }

            items.Add(stages.Compared is true && mine.Count == 0 && kept.Count > 0
                ? new VerificationItem { Check = check, Status = "decided", Detail = Count(kept) }
                : stages.Compared is not true || mine.Count == 0
                ? Item(check, stages.Compared, null)
                : new VerificationItem { Check = check, Status = differencesFail ? "failed" : "differs", Detail = Count(mine) });
        }

        if (stages.Published is not null)
        {
            items.Add(Item(Publishing, stages.Published, null));
        }

        items.Add(command is null
            ? new VerificationItem { Check = "your command", Status = "not-verified", Detail = "no --verify-command: the application's tests were not run" }
            : new VerificationItem
            {
                Check = "your command",
                Status = command.ExitCode == 0 ? "verified" : "failed",
                Detail = command.TimedOut
                    ? $"{command.Command}: stopped after {CommandTimeout.TotalMinutes.ToString(CultureInfo.InvariantCulture)} minutes"
                    : $"{command.Command}: exit {command.ExitCode?.ToString(CultureInfo.InvariantCulture)}",
            });
        items.AddRange(NotChecked.Where(item => item.Check != Publishing || stages.Published is null).Select(item => new VerificationItem { Check = item.Check, Status = "not-verified", Detail = item.Detail }));

        var own = items.Where(item => item.Check != "your command" && item.Status != "not-verified").ToList();
        var guarantee = own.Any(item => item.Status is "failed" or "not-reached")
            ? "none"
            : own.Any(item => item.Status is "differs" or "decided") ? "structural-with-differences" : "structural";
        var verdict = guarantee switch
        {
            "structural" => "Structural verification passed",
            "structural-with-differences" when own.All(item => item.Status != "differs") => $"Structural verification passed but for the {(decided!.Count == 1 ? "difference" : $"{decided.Count.ToString(CultureInfo.InvariantCulture)} differences")} decided in {Joiner.DecisionsFile}",
            "structural-with-differences" => "Structural verification passed but for what the MODULE-JOIN markers name",
            _ => $"Not verified: {string.Join(", ", own.Where(item => item.Status is "failed" or "not-reached").Select(item => item.Status == "failed" ? $"{item.Check} failed" : $"{item.Check} not reached"))}",
        };
        // With a difference marked, the verdict names the markers already.
        if (guarantee != "none" && open is { Count: > 0 } && own.All(item => item.Status != "differs"))
        {
            verdict += $"; it does not cover what the MODULE-JOIN markers name: {string.Join(", ", open.GroupBy(kind => kind, StringComparer.Ordinal).OrderBy(kind => kind.Key, StringComparer.Ordinal).Select(kind => $"{kind.Count().ToString(CultureInfo.InvariantCulture)} {kind.Key}"))}";
        }

        if (guarantee != "none" && markers is { Count: > 0 })
        {
            verdict += Besides(markers);
        }

        if (guarantee != "none" && inPart is { Count: > 0 })
        {
            verdict += $"; compared in part: {string.Join("; ", inPart.OrderBy(check => check.Key, StringComparer.Ordinal).Select(check => $"{check.Key} of {string.Join(", ", check.Value)}"))}";
        }

        if (command is not null)
        {
            verdict += command.ExitCode == 0 ? "; your command passed" : "; your command failed";
        }

        return new VerificationReport { Guarantee = guarantee, Verdict = verdict + ".", Items = items, Command = command };
    }

    /// <summary>"; not compared, and decided in …: 4 join-name-registry; left out of the host: basket".</summary>
    private static string Besides(IReadOnlyList<JoinDecision> markers)
    {
        const string LeftOut = Markers.JoinKind + "not-joined";
        var kinds = markers.Where(marker => marker.Kind != LeftOut).GroupBy(marker => marker.Kind, StringComparer.Ordinal).OrderBy(kind => kind.Key, StringComparer.Ordinal)
            .Select(kind => $"{kind.Count().ToString(CultureInfo.InvariantCulture)} {kind.Key}").ToList();
        var services = markers.Where(marker => marker.Kind == LeftOut).Select(marker => marker.Subject).Order(StringComparer.Ordinal).ToList();
        return (kinds.Count > 0 ? $"; it does not cover what the source alone shows, decided in {Joiner.DecisionsFile}: {string.Join(", ", kinds)}" : string.Empty)
            + (services.Count > 0 ? $"; left out of the host, as decided: {string.Join(", ", services)}" : string.Empty);
    }

    private static VerificationItem Item(string check, bool? passed, string? detail) => new()
    {
        Check = check,
        Status = passed switch { true => "verified", false => "failed", null => "not-reached" },
        Detail = detail,
    };

    private static string Count(List<string> lines) =>
        lines.Count == 1 ? lines[0].TrimStart('-', '+', ' ') : $"{lines.Count.ToString(CultureInfo.InvariantCulture)} differences, the first: {lines[0].TrimStart('-', '+', ' ')}";

    /// <summary>A difference line's category: "- endpoint: GET /x" → endpoint; "pipeline: A > B -> …" → pipeline.</summary>
    internal static string Category(string line)
    {
        var text = line.TrimStart('-', '+', ' ');
        var colon = text.IndexOf(':', StringComparison.Ordinal);
        return colon > 0 ? text[..colon] : text;
    }

    /// <summary>The user's command, in a copy of the sources with the run's result: what would be written, before it is.</summary>
    public static async Task<VerifyCommandReport> RunCommandAsync(string command, string root, Overlay overlay, string workDirectory, Action<string> log, CancellationToken cancellationToken)
    {
        var copy = SourceCopy.Make(root, Path.Combine(workDirectory, "verify", Guid.NewGuid().ToString("N")), overlay);
        log($"Running your command in a copy with the result: {command}");
        var (shell, arguments) = OperatingSystem.IsWindows()
            ? ("cmd.exe", new[] { "/d", "/s", "/c", command })
            : ("/bin/sh", new[] { "-c", command });
        var result = await ProcessRunner.RunAsync(shell, arguments, copy, CommandTimeout, cancellationToken: cancellationToken);
        var output = string.Join("\n", new[] { result.StandardOutput, result.StandardError }.Where(text => !string.IsNullOrWhiteSpace(text)));
        return new VerifyCommandReport
        {
            Command = command,
            ExitCode = result.TimedOut ? null : result.ExitCode,
            TimedOut = result.TimedOut,
            Seconds = Math.Round(result.Elapsed.TotalSeconds, 1),
            Output = ProcessRunner.Tail(output.Replace(copy, root, StringComparison.OrdinalIgnoreCase), 30),
        };
    }

    /// <summary>What was verified, what was not reached and what no run verifies, a line of each; a check that failed or differs on its own.</summary>
    public static async Task WriteBriefAsync(TextWriter writer, VerificationReport verification)
    {
        string Of(string status) => string.Join(", ", verification.Items.Where(item => item.Status == status).Select(item => item.Check));

        await writer.WriteLineAsync();
        if (Of("verified") is { Length: > 0 } verified)
        {
            await writer.WriteLineAsync($"✓ Verified: {verified}");
        }

        foreach (var item in verification.Items.Where(item => item.Status is not ("verified" or "not-verified" or "not-reached")))
        {
            await writer.WriteLineAsync(ReportText.Cut(Line(item)));
        }

        if (Of("not-reached") is { Length: > 0 } missed)
        {
            await writer.WriteLineAsync($"· Not reached: {missed}");
        }

        if (Of("not-verified") is { Length: > 0 } open)
        {
            await writer.WriteLineAsync($"? Not verified: {open}");
        }

        await CommandAsync(writer, verification);

        // Without a guarantee the verdict names the same checks once more.
        if (verification.Guarantee != "none")
        {
            await writer.WriteLineAsync(verification.Verdict);
        }
    }

    private static string Line(VerificationItem item)
    {
        var mark = item.Status switch { "verified" => "✓", "differs" => "≠", "decided" => "≈", "failed" => "✗", "not-reached" => "·", _ => "?" };
        var status = item.Status switch { "not-reached" => " — not reached", "not-verified" => " — not verified", "decided" => " — differs, as decided", _ => "" };
        return $"{mark} {item.Check}{status}{(item.Detail is null ? "" : $": {item.Detail}")}";
    }

    public static async Task WriteAsync(TextWriter writer, VerificationReport verification)
    {
        await writer.WriteLineAsync();
        await writer.WriteLineAsync("What was verified:");
        foreach (var item in verification.Items)
        {
            await writer.WriteLineAsync("  " + Line(item));
        }

        await CommandAsync(writer, verification);
        await writer.WriteLineAsync(verification.Verdict);
    }

    /// <summary>The last lines of the user's command, where it failed.</summary>
    private static async Task CommandAsync(TextWriter writer, VerificationReport verification)
    {
        if (verification.Command is { ExitCode: not 0 } failed && failed.Output.Length > 0)
        {
            await writer.WriteLineAsync($"  your command's last lines ({failed.Seconds.ToString("0.0", CultureInfo.InvariantCulture)} s):");
            foreach (var line in failed.Output.Split('\n'))
            {
                await writer.WriteLineAsync($"    {line.TrimEnd('\r')}");
            }
        }
    }
}
