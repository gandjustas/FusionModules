using System.Text.Json;
using System.Text.RegularExpressions;
using FusionModules.Analyzers;
using FusionModules.CodeFixes;
using FusionModules.Tool.Probe;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.MSBuild;

namespace FusionModules.Tool;

/// <summary>Part of <see cref="Converter"/>: convert --verify: the inventory after, and what of the comparison the conversion is expected to change.</summary>
internal sealed partial class Converter
{
    /// <summary>
    /// The inventory after, taken as the one before was — every option the run was given — but for
    /// what only the one before does: the statements' facts, an output file, a comparison of its own.
    /// What convert cannot have changed it takes over from <paramref name="earlier"/> where its files
    /// are as they were: the projects' evaluation and restore, the deployment.
    /// </summary>
    internal static InventoryOptions After(InventoryOptions given, string path, InventoryDocument? earlier = null) => new()
    {
        Path = path,
        Earlier = earlier,
        Statements = false,
        Configuration = given.Configuration,
        Framework = given.Framework,
        WorkDirectory = given.WorkDirectory,
        EnvironmentName = given.EnvironmentName,
        LaunchProfile = given.LaunchProfile,
        ComposeFiles = given.ComposeFiles,
        UseDockerCli = given.UseDockerCli,
        AllServices = given.AllServices,
        OneHostPerProject = given.OneHostPerProject,
        Environment = given.Environment,
        ScopedEnvironment = given.ScopedEnvironment,
        ProbeTimeout = given.ProbeTimeout,
        Parallelism = given.Parallelism,
        NoCache = given.NoCache,
        Quiet = given.Quiet,
    };

    /// <summary>Each host's differences, without what the conversion is expected to change; whether none is left.</summary>
    private static bool Compare(InventoryDocument before, InventoryDocument after, ConvertReport report)
    {
        var comparison = Comparison.Compare(before, after);
        var same = comparison.OnlyBefore.Count == 0 && comparison.OnlyAfter.Count == 0;
        foreach (var host in comparison.Hosts)
        {
            var differences = Unexpected(RegisteredOnceNow(host.Differences, after.Hosts.FirstOrDefault(now => now.Service == host.Service)?.Runtime), report.Services.FirstOrDefault(service => service.Service == host.Service), report.SchemesRenamed, report.KeyedTypes, ranOn: host.InPart.Contains("endpoints")).ToList();

            // A response the probe did not send on one side, or that timed out there, is not an
            // answer to compare (MultiShop's WebUI pages, waiting on an address nobody listens at,
            // ate the probe's twenty seconds before convert and not after).
            var unsent = differences.Select(difference => ResponseDifference.Match(difference))
                .Where(match => match.Success && (match.Groups[2].Value.StartsWith("not sent", StringComparison.Ordinal) || match.Groups[2].Value.StartsWith("timeout", StringComparison.Ordinal)))
                .Select(match => match.Groups[1].Value).ToHashSet(StringComparer.Ordinal);

            // A response on one side only — the probe's time ran out before it asked (run-aspnetcore's
            // shopping.web /Index, waiting on its gateway): the endpoint itself is compared apart.
            var sides = differences.Select(difference => ResponseDifferencePath.Match(difference)).Where(match => match.Success)
                .GroupBy(match => match.Groups[1].Value, StringComparer.Ordinal);
            unsent.UnionWith(sides.Where(side => side.Select(match => match.Value[0]).Distinct().Count() == 1).Select(side => side.Key));
            if (unsent.Count > 0)
            {
                differences = [.. differences.Where(difference => ResponseDifferencePath.Match(difference) is not { Success: true } match || !unsent.Contains(match.Groups[1].Value))];
                report.Notes.Add($"{host.Service}: not compared — GET {string.Join(", ", unsent.Order(StringComparer.Ordinal))}: not sent or timed out in one of the two probes (the probe's time ran out, or the page waits on an address that does not answer)");
            }

            // A service convert wrote nothing to runs as it did: what its two probes saw otherwise is
            // the probe's — an exception's text that changes from run to run, a page that waited
            // longer — not the conversion's (eShop's webhooksclient, ms-sample's net5.0 PaymentService).
            var serviceConversion = report.Services.FirstOrDefault(service => service.Service == host.Service);
            if (serviceConversion?.Outcome is not (null or "unchanged" or "not taken"))
            {
                report.Notes.AddRange(host.Notes.Where(note => note.Contains(" not compared (", StringComparison.Ordinal) || note.Contains("did not start in time before", StringComparison.Ordinal))
                    .Select(note => note.StartsWith(host.Service, StringComparison.Ordinal) ? note : $"{host.Service}: {note}"));
                foreach (var check in host.InPart)
                {
                    if (!report.InPart.TryGetValue(check, out var services))
                    {
                        report.InPart[check] = services = [];
                    }

                    services.Add(host.Service);
                }
            }

            if (differences.Count > 0 && serviceConversion?.Outcome is null or "unchanged" or "not taken")
            {
                report.Notes.Add($"{host.Service}: convert wrote nothing to it; its two probes differ ({string.Join("; ", differences.Take(3))}{(differences.Count > 3 ? "; …" : "")}) — the probe's runs, not a change: not counted");
                differences = [];
            }

            // Nothing moved out of its program, and nothing was read of it before: there is nothing convert could have changed.
            if (serviceConversion is { Moved: 0 } && differences is [Comparison.NothingRead])
            {
                report.Notes.Add($"{host.Service}: {Comparison.NothingRead}");
                differences = [];
            }

            same &= differences.Count == 0;
            if (serviceConversion is not null)
            {
                serviceConversion.Differences = differences;
            }
            else if (differences.Count > 0)
            {
                report.Notes.Add($"{host.Service}: {string.Join("; ", differences)}");
            }
        }

        if (ReadLate(comparison) is { Count: > 0 } late)
        {
            report.Notes.Add($"{string.Join(", ", late)}: run convert once more. Their routes were read only now that they start, and what collides with the other services' is found then");
        }

        return same;
    }

    /// <summary>
    /// The services whose routes were read only after convert. ClassifiedAds' six waited for their databases before it, SampleBank's three
    /// stopped before they mapped their endpoints: their routes met the others' only in a second run.
    /// </summary>
    internal static List<string> ReadLate(ComparisonResult comparison) =>
        [.. comparison.Hosts.Where(host => host.Unseen.Count > 0 || host.Notes.Any(note => note.Contains("did not start in time before, and started after", StringComparison.Ordinal))).Select(host => host.Service)];

    /// <summary>
    /// The services that use the types of other services' projects — their DTOs, most often (MicroservicePatterns' TripPlanningService): as
    /// modules, those must run in the same process, and the service no longer starts alone. FusionModules' check says so when the converted
    /// service starts; the comparison said "no connection string" of its context, or nothing where the service had not started in time before.
    /// </summary>
    internal static List<string> NeedsModules(InventoryDocument before, InventoryDocument after)
    {
        static Match? Requires(HostInfo? host) => host?.Runtime?.Errors.Select(error => RequiresModules().Match(error.Message ?? string.Empty)).FirstOrDefault(match => match.Success);
        return [.. after.Hosts
            .Where(host => Requires(before.Hosts.FirstOrDefault(was => was.Service == host.Service)) is null)
            .Select(host => (host.Service, Match: Requires(host)))
            .Where(host => host.Match is not null)
            .Select(host => $"{host.Service} uses types of {host.Match!.Groups["names"].Value.Replace("'", string.Empty, StringComparison.Ordinal)}, services too: as modules they must run in one process with it, and it would not start alone — move the types it uses into a library both reference, or remove its reference to those projects, and run convert again")];
    }

    [GeneratedRegex("\\bModule '[^']+' requires (?<names>'[^']+'(?:, '[^']+')*), which (?:was|were) not activated", RegexOptions.ExplicitCapture)]
    private static partial Regex RequiresModules();

    /// <summary>
    /// What a conversion is expected to change in what a host composes: the module's startup work,
    /// a hosted service of its own, and — the work having moved out of the program, where it failed
    /// without a database under the probe — a host that now starts.
    /// </summary>
    private static IEnumerable<string> Unexpected(List<string> differences, ServiceConversion? conversion = null, bool schemesRenamed = false, IReadOnlySet<string>? keyed = null, bool ranOn = false)
    {
        if (schemesRenamed)
        {
            differences = SchemesRenamed(differences);
        }

        if (keyed is { Count: > 0 })
        {
            differences = KeyedNow(differences, keyed);
        }

        var renamed = (conversion?.HealthChecksRenamed ?? []).SelectMany(name => new[] { $"- health check {name.From}", $"+ health check {name.To}" }).ToHashSet(StringComparer.Ordinal);
        differences = [.. differences.Where(difference => !renamed.Contains(difference))];
        var startupWork = differences.Any(difference => difference.Contains(StartupWorkMarker, StringComparison.Ordinal));
        differences = [.. differences.Where(difference => !RoutingMadeExplicit(difference))];

        // A host that now starts — its startup work no longer failing without a database — runs
        // the program past where it stopped: the middleware after it is added too, the rest as it was.
        // So does one whose startup work fails still, as a hosted service's now (booking-modular-monolith without its database): it maps
        // what it had not reached (ranOn).
        var startedNow = startupWork && (ranOn || (differences.Contains("- status built") && differences.Contains("+ status started")));
        foreach (var difference in differences)
        {
            // A host whose startup work failed without a database under the probe now starts, and
            // answers requests it never got before: new answers, not changed ones.
            if (difference.Contains(StartupWorkMarker, StringComparison.Ordinal) ||
                (startupWork && (difference is "- status built" or "+ status started" || difference.StartsWith("+ response ", StringComparison.Ordinal))) ||
                (startedNow && (PipelineGrewOn(difference) || RoutingMadeExplicit(difference, grewOn: true))))
            {
                continue;
            }

            yield return difference;
        }
    }

    /// <summary>
    /// The differences convert's own renaming of a scheme makes (auth-scheme, settled): the scheme
    /// under its module's name, by the same handler, and each endpoint that took the default
    /// authenticated now naming it. Each pair taken out; the rest as they are.
    /// </summary>
    internal static List<string> SchemesRenamed(List<string> differences)
    {
        var left = new List<string>(differences);
        static string? Scheme(string difference) => SchemeDifference.Match(difference) is { Success: true } match ? match.Groups[1].Value : null;
        foreach (var removed in differences.Where(difference => difference.StartsWith("- authentication scheme ", StringComparison.Ordinal)))
        {
            var handler = Scheme(removed);
            var added = left.FirstOrDefault(difference => difference.StartsWith("+ authentication scheme ", StringComparison.Ordinal) && Scheme(difference) == handler);
            if (handler is not null && added is not null && left.Contains(removed))
            {
                left.Remove(removed);
                left.Remove(added);
            }
        }

        // "(controller, X; authenticated)" → "(controller, X; schemes=S)"; "(component, X; roles=Admin)" →
        // "(component, X; roles=Admin;schemes=S)": the same once the scheme and "authenticated" are out.
        static string Endpoint(string difference) =>
            AuthenticatedPart.Replace(SchemesPart.Replace(difference[2..], ""), "");
        foreach (var removed in differences.Where(difference => difference.StartsWith("- endpoint ", StringComparison.Ordinal) && !difference.Contains("schemes=", StringComparison.Ordinal)))
        {
            var added = left.FirstOrDefault(difference => difference.StartsWith("+ endpoint ", StringComparison.Ordinal) && difference.Contains("schemes=", StringComparison.Ordinal) && Endpoint(difference) == Endpoint(removed));
            if (added is not null && left.Contains(removed))
            {
                left.Remove(removed);
                left.Remove(added);
            }
        }

        return left;
    }

    /// <summary>
    /// A class registered as itself twice the same way, and once now: MassTransit's AddConsumer adds the consumer only where it is not
    /// there yet, and the module's own AddScoped of it comes first now (SampleBank). One resolution gives the same class, and nobody asks for all
    /// the registrations of a class under its own name. What is taken out is said by nothing: nothing changed.
    /// </summary>
    internal static List<string> RegisteredOnceNow(List<string> differences, ProbeOutput? after)
    {
        var left = new List<string>(differences);
        foreach (var service in after?.Services ?? [])
        {
            if (service.ImplementationType != service.ServiceType || service.Key is not null)
            {
                continue;
            }

            var same = $"{Names.Service(service)} -> {Names.Implementation(service)}";
            if (left.Remove($"- registration {service.Lifetime} {same}"))
            {
                left.Remove($"- winner {same}");
            }
        }

        return left;
    }

    /// <summary>
    /// The differences convert's keyed registration of a type makes: each registration and winner of
    /// it the same but for its key ("T -> I" before, "T [key svc] -> I" after). Each pair taken out;
    /// the rest as they are.
    /// </summary>
    internal static List<string> KeyedNow(List<string> differences, IReadOnlySet<string> types)
    {
        var left = new List<string>(differences);
        static string Unkeyed(string difference) => KeyPart.Replace(difference[2..], "");
        bool OfType(string difference) => types.Any(type => difference.Contains($" {type} ", StringComparison.Ordinal) || difference.Contains($" {type} [key ", StringComparison.Ordinal));
        foreach (var removed in differences.Where(difference => difference.StartsWith("- ", StringComparison.Ordinal) && !difference.Contains("[key ", StringComparison.Ordinal) && OfType(difference)))
        {
            var added = left.FirstOrDefault(difference => difference.StartsWith("+ ", StringComparison.Ordinal) && difference.Contains("[key ", StringComparison.Ordinal) && Unkeyed(difference) == Unkeyed(removed));
            if (added is not null && left.Contains(removed))
            {
                left.Remove(removed);
                left.Remove(added);
            }
        }

        return left;
    }

    private static readonly string[] ImplicitMiddleware =
    [
        "Microsoft.AspNetCore.Routing.EndpointRoutingMiddleware",
        "Microsoft.AspNetCore.Authentication.AuthenticationMiddleware",
        "Microsoft.AspNetCore.Authorization.AuthorizationMiddlewareInternal",
        "Microsoft.AspNetCore.Antiforgery.Internal.AntiforgeryMiddleware",
    ];

    /// <summary>
    /// The routing a module needs written out where WebApplication added it by itself: the program
    /// had no UseRouting, and now starts its pipeline with it — and with the authentication,
    /// authorization and antiforgery WebApplication adds there too — the rest unchanged. The
    /// implicit ones stand first in the pipeline, as these do.
    /// </summary>
    /// <param name="grewOn">The program also ran on past where it stopped: more may follow (booking-modular-monolith: both at once).</param>
    internal static bool RoutingMadeExplicit(string difference, bool grewOn = false)
    {
        if (!difference.StartsWith("pipeline: ", StringComparison.Ordinal) || difference["pipeline: ".Length..].Split(" -> ") is not [var was, var now])
        {
            return false;
        }

        var before = was.Split(" > ", StringSplitOptions.RemoveEmptyEntries);
        var after = now.Split(" > ", StringSplitOptions.RemoveEmptyEntries).ToList();
        if (before.Contains(ImplicitMiddleware[0]) || after.FirstOrDefault() != ImplicitMiddleware[0])
        {
            return false;
        }

        // What leads now that the program did not place itself — WebApplication adds each implicit
        // one only where the program has none — and then the program's pipeline as it was.
        var leading = after.TakeWhile(step => ImplicitMiddleware.Contains(step) && !before.Contains(step)).Count();
        var rest = after.Skip(leading);
        return (grewOn ? rest.Take(before.Length) : rest).SequenceEqual(before, StringComparer.Ordinal);
    }

    /// <summary>The pipeline as it was, and more after it: what a program adds once it runs on past where it stopped.</summary>
    internal static bool PipelineGrewOn(string difference) =>
        difference.StartsWith("pipeline: ", StringComparison.Ordinal) &&
        difference["pipeline: ".Length..].Split(" -> ") is [var was, var now] &&
        now.Split(" > ", StringSplitOptions.RemoveEmptyEntries) is var after &&
        was.Split(" > ", StringSplitOptions.RemoveEmptyEntries) is var before &&
        after.Length > before.Length &&
        after.Take(before.Length).SequenceEqual(before, StringComparer.Ordinal);

    [GeneratedRegex(@"^[-+] response GET (\S+) (.*)$")]
    private static partial Regex ResponseDifference { get; }

    [GeneratedRegex(@"^[-+] response GET (\S+) ")]
    private static partial Regex ResponseDifferencePath { get; }

    [GeneratedRegex(@"^[-+] authentication scheme \S+ (\(.*\))$")]
    private static partial Regex SchemeDifference { get; }

    [GeneratedRegex(@"; authenticated(?=\)$)")]
    private static partial Regex AuthenticatedPart { get; }

    [GeneratedRegex(@";?\s*schemes=[^;)]+")]
    private static partial Regex SchemesPart { get; }

    [GeneratedRegex(@" \[key [^\]]+\]")]
    private static partial Regex KeyPart { get; }
}
