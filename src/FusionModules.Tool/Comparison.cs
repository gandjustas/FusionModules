using System.Text.RegularExpressions;
using FusionModules.Tool.Probe;

namespace FusionModules.Tool;

/// <summary>
/// Two inventories compared host by host: the check that a step of a migration changed nothing a
/// host composes. What moving code into a module changes by design is not a difference — handler and
/// factory names that move from <c>Program</c> to <c>Module</c>, the compiler's lambda numbering,
/// FusionModules' own registrations — and everything else is.
/// </summary>
internal static partial class Comparison
{

    /// <summary>
    /// What is compared: one line per thing a host composes, the same line for the same thing in both.
    /// <paramref name="Counted"/>: in a merge, how many times matters — an endpoint mapped twice fails,
    /// a bus started by five modules runs five times — where registrations add up legitimately and
    /// are compared by presence. <paramref name="Merged"/>: compared in a merge at all.
    /// </summary>
    private sealed record Section(string Name, Func<ProbeOutput, IEnumerable<string>> Lines, bool GoneIsNote = false, bool AddedIsNote = false, bool Counted = true, bool Merged = true);

    private static readonly Section[] Sections =
    [
        new("status", runtime => [runtime.Status]),
        new("environment", runtime => [runtime.EnvironmentName ?? "(none)"]),
        new("module", runtime => (runtime.Modules ?? []).Select(module => module.Type), GoneIsNote: true, AddedIsNote: true, Merged: false),
        // By what a request sees, its authorization included. The handler is left out: a lambda
        // mapped in Program.cs is Program.<Main>$… before and Module.<Configure>… after.
        new("endpoint", runtime => (runtime.Endpoints ?? []).Select(Endpoint)),
        // What a GET without parameters gets: the same mapping may answer 500 after a move.
        new("response", runtime => runtime.Responses ?? [], Merged: false),
        new("static asset endpoints", runtime => [$"{runtime.StaticAssetEndpoints ?? 0}"], Merged: false),
        new("registration", runtime => Registrations(runtime).Select(service => $"{service.Lifetime} {Names.Service(service)} -> {Names.Implementation(service)}"), Counted: false),
        // The registration a single resolution returns: what a moved registration can change
        // without adding or removing anything.
        new("winner", runtime => Registrations(runtime).Where(service => service.Wins == true).Select(service => $"{Names.Service(service)} -> {Names.Implementation(service)}"), Merged: false),
        new("framework registrations", runtime => (runtime.FrameworkServices ?? [with(global::System.StringComparer.Ordinal)]).Where(pair => pair.Key != Collisions.FusionModulesAssembly).Select(pair => $"{pair.Key}: {pair.Value}"), Merged: false),
        new("hosted service", runtime => HostedServices(runtime).Select(HostedService)),
        new("health check", runtime => runtime.HealthChecks ?? []),
        new("authentication scheme", runtime => runtime.AuthenticationSchemes ?? []),
        new("DbContext", runtime => (runtime.DbContexts ?? []).Select(context =>
            $"{context.Type} ({context.Provider ?? "?"}: {context.ConnectionString ?? "no connection string"}; {context.Lifetime}{(context.Pooled ? ", pooled" : "")}" +
            $"; migrations {context.MigrationsAssembly ?? "-"} {context.MigrationsHistoryTable ?? "-"})"), Counted: false),
        // By stage and type: messages describe the moment, which a module changes. One gone is good news.
        new("error", runtime => runtime.Errors.Select(error => $"{error.Stage}: {error.Type ?? "error"}"), GoneIsNote: true),
    ];

    /// <summary>The probe's stage that reads a section, where it is one of its own.</summary>
    private static readonly Dictionary<string, string> ReadBy = new(StringComparer.Ordinal)
    {
        ["health check"] = "health checks",
        ["authentication scheme"] = "authentication",
        ["DbContext"] = "dbcontext",
        ["endpoint"] = "endpoints",
        ["registration"] = "services",
    };

    /// <summary>"health check not compared: not read in catalog (…)" when a side's probe failed to read the section; null otherwise.</summary>
    private static string? Unread(Section section, IEnumerable<(string Service, ProbeOutput Runtime)> sides)
    {
        if (!ReadBy.TryGetValue(section.Name, out var stage))
        {
            return null;
        }

        // Not read: its stage failed and nothing of it came back (endpoints read in part are compared).
        var failed = sides.Select(side => (side.Service, Error: side.Runtime.Errors.FirstOrDefault(error => error.Stage == stage), Read: section.Lines(side.Runtime).Any()))
            .Where(side => side.Error is not null && !side.Read).Select(side => (side.Service, side.Error)).ToList();
        if (failed.Count == 0)
        {
            return null;
        }

        var why = failed[0].Error!.Message.Split('\n').Select(part => part.Trim()).Where(part => part.Length > 0).Take(2);
        return $"{section.Name} not compared: not read in {string.Join(", ", failed.Select(side => side.Service).Distinct(StringComparer.Ordinal))} ({failed[0].Error!.Hint ?? string.Join(" ", why)})";
    }

    /// <summary>
    /// The message of the error a line names — its first line, compared by stage and type alone —
    /// so that the line says what failed (arcade, round 6, D8: "- error build: System.InvalidOperationException").
    /// </summary>
    private static string ErrorMessage(string line, IEnumerable<ProbeOutput> runtimes)
    {
        var message = runtimes.SelectMany(runtime => runtime.Errors).FirstOrDefault(error => $"{error.Stage}: {error.Type ?? "error"}" == line)?.Message;
        if (string.IsNullOrWhiteSpace(message))
        {
            return "";
        }

        var first = string.Join("; ", message.Split('\n').Select(part => part.Trim()).Where(part => part.Length > 0).Take(2));
        return $" — {(first.Length > 300 ? first[..300] + "…" : first)}";
    }

    /// <summary>Every host of one inventory against the host of the same service in the other.</summary>
    public static ComparisonResult Compare(InventoryDocument before, InventoryDocument after)
    {
        var result = new ComparisonResult();
        var beforeHosts = before.Hosts.ToDictionary(host => host.Service, StringComparer.OrdinalIgnoreCase);
        var afterHosts = after.Hosts.ToDictionary(host => host.Service, StringComparer.OrdinalIgnoreCase);
        foreach (var name in beforeHosts.Keys.Union(afterHosts.Keys, StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
        {
            if (!beforeHosts.TryGetValue(name, out var was))
            {
                result.OnlyAfter.Add(name);
            }
            else if (!afterHosts.TryGetValue(name, out var now))
            {
                result.OnlyBefore.Add(name);
            }
            else
            {
                result.Hosts.Add(Host(name, [was], now, merged: false));
            }
        }

        return result;
    }

    /// <summary>
    /// One host of the second inventory against the services of the first that it took in: it serves
    /// the union of their endpoints and starts their hosted services, each no more times than one
    /// service did, and has every registration and DbContext one of them had — once, the programs'
    /// shared ones included, so those are compared as sets.
    /// </summary>
    /// <summary>The one difference of a host whose first probe ran out of time before the program had built anything.</summary>
    internal const string NothingRead = "nothing of it was read before: it was still at its first statements when the time ran out, and there is nothing to compare with; --timeout <seconds> gives it longer";

    /// <summary>After an added line of a merge that a service had too: the host has it more often than any service did.</summary>
    internal const string MoreOften = " — more often than any service composed it";

    public static ComparisonResult CompareMerged(InventoryDocument before, IReadOnlyCollection<string> services, InventoryDocument after, string host, string? hostAssembly = null)
    {
        var sources = Names.Hosts(before, services, "the first inventory");
        var merged = Names.Hosts(after, [host], "the second inventory")[0];
        var result = new ComparisonResult();
        result.Hosts.Add(Host($"{merged.Service} = {string.Join(" + ", sources.Select(source => source.Service))}", sources, merged, merged: true, hostAssembly));
        return result;
    }

    private static HostComparison Host(string name, IReadOnlyList<HostInfo> before, HostInfo after, bool merged, string? hostAssembly = null)
    {
        var host = new HostComparison(name);
        foreach (var source in before.Where(source => source.BuildError is null != (after.BuildError is null)))
        {
            host.Differences.Add(after.BuildError is null ? $"build: failed ({source.Service}) -> succeeded" : $"build: succeeded ({source.Service}) -> failed");
        }

        if (before.Any(source => source.Runtime is null) || after.Runtime is null)
        {
            if (before.Any(source => source.Runtime is not null) || after.Runtime is not null)
            {
                host.Differences.Add($"probe: {string.Join(", ", before.Select(source => source.Runtime?.Status ?? "not run"))} -> {after.Runtime?.Status ?? "not run"}");
            }

            return host;
        }

        // What a host mapped after the statement it stopped at — a migration without its database — was not
        // there to read before; in a module it is. Neither that nor what a host that did not start in time
        // showed is a change (0.19's trial: two solutions of seven refused, one of them by its time alone).
        var stopped = before.Where(source => source.Runtime!.EndpointsReadFrom is { } from && !from.StartsWith("pipeline", StringComparison.Ordinal)).ToList();
        var late = !merged && before[0].Runtime!.Status == "timeout" && after.Runtime.Status != "timeout";
        if (late && before[0].Runtime is { EnvironmentName: null, Services: null or { Count: 0 } } && after.Runtime.EnvironmentName is not null)
        {
            // Every line of the second would be a difference (EcommerceDDD's product catalog: "- environment (none)", and two hundred more).
            host.Differences.Add(NothingRead);
            return host;
        }

        if (late)
        {
            host.Notes.Add($"{after.Service}: did not start in time before, and {(after.Runtime.Status == "started" ? "started" : "got further")} after — compared as far as it was read; --timeout <seconds> gives it longer");
        }

        foreach (var section in Sections.Where(section => !merged || section.Merged))
        {
            if (late && section.Name == "status")
            {
                continue;
            }

            // A section a side could not read — simple-store's health checks, where MassTransit 9 wanted
            // its license — is not compared: only what both sides read is (else "- health check self").
            if (Unread(section, before.Select(source => (source.Service, source.Runtime!)).Append((after.Service, after.Runtime))) is { } unread)
            {
                host.Notes.Add(unread);
                continue;
            }

            // What each line may number in the host: as many as the one service that had most of it,
            // for a merge; there, only whether it is there at all, when the count is not the point.
            var setOnly = merged && !section.Counted;
            var expected = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var source in before)
            {
                foreach (var group in section.Lines(source.Runtime!).GroupBy(line => line, StringComparer.Ordinal))
                {
                    expected[group.Key] = setOnly ? 1 : Math.Max(expected.GetValueOrDefault(group.Key), group.Count());
                }
            }

            var actual = section.Lines(after.Runtime).GroupBy(line => line, StringComparer.Ordinal).ToDictionary(group => group.Key, group => setOnly ? 1 : group.Count(), StringComparer.Ordinal);

            // A service's statement join moved into the host's program: its lambda is the host's
            // assembly's now, the same registration (simple-store's AddSingleton<KurrentDBClient>(sp => …),
            // marked by join as the host's and as gone from Inventory). On a later run the host's own
            // composition before it has the host's line too: it stays, and the service's is the same one
            // (simple-store's second join: 0, then 1 and a marker on an unchanged tree).
            if (merged && hostAssembly is not null)
            {
                var suffix = $" ({hostAssembly})";
                foreach (var line in actual.Keys.Where(line => line.EndsWith(suffix, StringComparison.Ordinal)).ToList())
                {
                    var stem = line[..^suffix.Length];
                    if (expected.Keys.FirstOrDefault(candidate => !actual.ContainsKey(candidate) && candidate.StartsWith(stem + " (", StringComparison.Ordinal) && candidate.EndsWith(')') &&
                                                                  !candidate[(stem.Length + 2)..^1].Contains(' ', StringComparison.Ordinal)) is { } was)
                    {
                        actual[was] = actual[line];
                        if (!expected.ContainsKey(line))
                        {
                            actual.Remove(line);
                        }

                        host.Notes.Add($"{section.Name} {was}: the host's program makes it now ({hostAssembly}), the statement moved there");
                    }
                }
            }

            // A path that timed out on either side was not answered there: nothing to compare, said.
            if (section.Name == "response")
            {
                static string PathOf(string line) => line.LastIndexOf(' ') is var space and > 0 ? line[..space] : line;
                var timedOut = expected.Keys.Concat(actual.Keys).Where(line => line.EndsWith(" timeout", StringComparison.Ordinal)).Select(PathOf).ToHashSet(StringComparer.Ordinal);
                foreach (var path in timedOut.Order(StringComparer.Ordinal))
                {
                    host.Notes.Add($"response {path}: timed out {(expected.Keys.Any(line => line == path + " timeout") ? "before" : "after")}, not compared");
                    foreach (var line in expected.Keys.Where(line => PathOf(line) == path).ToList())
                    {
                        expected.Remove(line);
                    }

                    foreach (var line in actual.Keys.Where(line => PathOf(line) == path).ToList())
                    {
                        actual.Remove(line);
                    }
                }
            }

            // An endpoint a stopped host had mapped is compared, whatever changed of it: only a route it had not is one it did not reach.
            static string RouteOf(string line) => line.Split(" (")[0];
            var mapped = section.Name == "endpoint" ? expected.Keys.Select(RouteOf).ToHashSet(StringComparer.Ordinal) : new HashSet<string>(StringComparer.Ordinal);
            foreach (var line in expected.Keys.Union(actual.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal))
            {
                var was = expected.GetValueOrDefault(line);
                var now = actual.GetValueOrDefault(line);
                var gone = merged ? (now == 0 ? 1 : 0) : was - now;
                var added = now - was;
                for (var i = 0; i < gone; i++)
                {
                    (section.GoneIsNote ? host.Notes : host.Differences).Add($"- {section.Name} {line}{(section.Name == "error" ? ErrorMessage(line, before.Select(source => source.Runtime!)) : "")}");
                }

                if (section.Name == "endpoint" && stopped.Count > 0 && added > 0 && !mapped.Contains(RouteOf(line)))
                {
                    host.Unseen.AddRange(Enumerable.Repeat(line, added));
                    continue;
                }

                var ofTheStop = section.Name == "error" && (late || (stopped.Count > 0 && line.Split(':')[0] is "endpoints" or "output"));
                for (var i = 0; i < added; i++)
                {
                    // One the services composed, the host more often (round 5, 2.5: /alive, /health, Carter's endpoints —
                    // "which no service composed after convert" was untrue of each).
                    (section.AddedIsNote || ofTheStop ? host.Notes : host.Differences).Add($"+ {section.Name} {line}{(section.Name == "error" ? ErrorMessage(line, [after.Runtime]) : "")}{(merged && was > 0 ? MoreOften : "")}");
                }
            }
        }

        if (host.Unseen.Count > 0)
        {
            host.InPart.Add("endpoints");
            var some = string.Join(", ", host.Unseen.Take(3).Select(line => line.Split(" (")[0])) + (host.Unseen.Count > 3 ? ", …" : string.Empty);
            var one = stopped[0].Runtime!.Errors.FirstOrDefault(error => error.Stage == "startup")?.Message.Split('\n')[0].Trim();
            host.Notes.Add($"{host.Unseen.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)} endpoint(s) not compared ({some}): {string.Join(", ", stopped.Select(source => source.Service))} stopped before mapping them, before{(one is null ? string.Empty : $" ({one})")}");
        }

        Models(host, before, after, merged);
        StaticFiles(host, before, after, merged);

        // The application's hosted services start in registration order, and a module registers
        // before the program does: the same ones in another order are a difference of their own.
        if (!merged)
        {
            var was = StartOrder(before[0].Runtime!);
            var now = StartOrder(after.Runtime);
            if (!was.SequenceEqual(now, StringComparer.Ordinal) && was.Order(StringComparer.Ordinal).SequenceEqual(now.Order(StringComparer.Ordinal), StringComparer.Ordinal))
            {
                host.Differences.Add($"start order of the application's hosted services: {string.Join(", ", was)} -> {string.Join(", ", now)}");
            }

            // Of a host that did not start in time there is no pipeline to compare; one that stopped before
            // its endpoints stopped before the middleware beside them too.
            if (!late)
            {
                Pipeline(host, before[0].Runtime!, after.Runtime);
            }

            if (late || host.Unseen.Count > 0)
            {
                host.InPart.Add("middleware order");
            }

            RegistrationOrder(host, before[0].Runtime!, after.Runtime);
        }

        return host;
    }

    /// <summary>
    /// The files the services served by MapStaticAssets and the host does not, in one line: a page without its styles or
    /// without Blazor's script answers 200, and nothing else here says so (eShopLite, 0.22). What the host serves
    /// besides is no difference, and neither is what the SDK makes for each program under the program's own name.
    /// </summary>
    private static void StaticFiles(HostComparison host, IReadOnlyList<HostInfo> before, HostInfo after, bool merged)
    {
        var served = before.Select(source => source.Runtime!).Append(after.Runtime!).ToList();
        if (!merged || served.All(runtime => runtime.StaticAssetEndpoints is null))
        {
            return;
        }

        if (served.Any(runtime => runtime.StaticAssetEndpoints > 0 && runtime.StaticFiles is null))
        {
            host.Notes.Add("static files not compared: an inventory of an earlier version has their number alone");
            return;
        }

        static bool OfTheProgram(string file) =>
            file.StartsWith("_framework/Microsoft.NET.Sdk.", StringComparison.Ordinal) ||
            (!file.Contains('/', StringComparison.Ordinal) && (file.EndsWith(".styles.css", StringComparison.Ordinal) || file.EndsWith(".modules.json", StringComparison.Ordinal)));
        var gone = before.SelectMany(source => source.Runtime!.StaticFiles ?? []).Where(file => !OfTheProgram(file))
            .Except(after.Runtime!.StaticFiles ?? [], StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

        // One join serves under the module's own path, another module's being at the root: said where it moved it.
        gone.RemoveAll(file => (after.Runtime.StaticFiles ?? []).Any(served => served.EndsWith("/" + file, StringComparison.Ordinal)));
        if (gone.Count > 0)
        {
            host.Differences.Add($"- static file {string.Join(", ", gone.Take(5))}{(gone.Count > 5 ? $" and {(gone.Count - 5).ToString(System.Globalization.CultureInfo.InvariantCulture)} more" : "")}");
        }
    }

    /// <summary>
    /// The application's own pipeline, middleware by middleware in order: a request goes through it
    /// in that order, so another order is another application even with the same middleware. Not
    /// read on one side — an inventory of an earlier version, a Startup's pipeline — is a note.
    /// </summary>
    private static void Pipeline(HostComparison host, ProbeOutput before, ProbeOutput after)
    {
        if (before.Pipeline is null || after.Pipeline is null)
        {
            if (before.Pipeline is not null || after.Pipeline is not null)
            {
                host.Notes.Add($"pipeline not compared: not read {(after.Pipeline is null ? "after" : "before")}");
            }

            return;
        }

        if (!before.Pipeline.SequenceEqual(after.Pipeline, StringComparer.Ordinal))
        {
            host.Differences.Add($"pipeline: {string.Join(" > ", before.Pipeline)} -> {string.Join(" > ", after.Pipeline)}");
        }
    }

    /// <summary>
    /// The order of the registrations of one service type that are all there on both sides: what a
    /// collection resolves in, and which one wins. A registration that came or went is the
    /// registration section's; here, only the same ones in another order.
    /// </summary>
    private static void RegistrationOrder(HostComparison host, ProbeOutput before, ProbeOutput after)
    {
        static Dictionary<string, List<string>> ByService(ProbeOutput runtime) => Registrations(runtime)
            .GroupBy(service => $"{Names.Service(service)}{(service.Key is null ? "" : $" [{service.Key}]")}", StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .ToDictionary(group => group.Key, group => group.Select(service => $"{service.Lifetime} {Names.Implementation(service)}").ToList(), StringComparer.Ordinal);

        var was = ByService(before);
        var now = ByService(after);
        foreach (var (service, order) in was.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (now.TryGetValue(service, out var current) &&
                !order.SequenceEqual(current, StringComparer.Ordinal) &&
                order.Order(StringComparer.Ordinal).SequenceEqual(current.Order(StringComparer.Ordinal), StringComparer.Ordinal))
            {
                host.Differences.Add($"registration order of {service}: {string.Join(", ", order)} -> {string.Join(", ", current)}");
            }
        }
    }

    /// <summary>
    /// The models of the contexts both sides have, entity type by entity type, in EF Core's own
    /// description of them: a table, a column's type or length, a key, an index, a relationship, a
    /// query filter, a seed row. An entity type that came or went is one line; one that changed is
    /// a line for each thing that did. In a merge the host's context has what any of the services'
    /// had — a context composed from modules is the union of theirs. A model that was not read on
    /// one side — an inventory taken by an earlier version, a context that could not be created —
    /// is a note: nothing is known about it either way.
    /// </summary>
    private static void Models(HostComparison host, IReadOnlyList<HostInfo> before, HostInfo after, bool merged)
    {
        foreach (var context in (after.Runtime!.DbContexts ?? []).OrderBy(context => context.Type, StringComparer.Ordinal))
        {
            var sources = before.SelectMany(source => source.Runtime!.DbContexts ?? []).Where(source => source.Type == context.Type).ToList();
            if (sources.Count == 0)
            {
                continue;
            }

            if (context.Model is null || sources.Any(source => source.Model is null))
            {
                if (context.Model is not null || sources.Any(source => source.Model is not null))
                {
                    var why = context.Model is null ? context.ModelError : sources.First(source => source.Model is null).ModelError;
                    host.Notes.Add($"model of {context.Type} not compared: not read {(context.Model is null ? "after" : "before")}{(why is null ? "" : $" ({why})")}");
                }

                continue;
            }

            var was = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (var (entity, lines) in sources.SelectMany(source => ModelLines(source.Model!, Tables(source))))
            {
                if (!was.TryGetValue(entity, out var known))
                {
                    was.Add(entity, known = new(StringComparer.Ordinal));
                }

                known.UnionWith(lines);
            }

            var now = ModelLines(context.Model, Tables(context)).ToDictionary(pair => pair.Entity, pair => pair.Lines, StringComparer.Ordinal);
            foreach (var entity in was.Keys.Union(now.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal))
            {
                var what = entity.Length == 0 ? $"model {context.Type}" : $"model {context.Type}: {entity}";
                if (!now.TryGetValue(entity, out var current))
                {
                    host.Differences.Add($"- {what}");
                }
                else if (!was.TryGetValue(entity, out var earlier))
                {
                    // A host that took services in has their entities; one of its own beside them is a note.
                    (merged ? host.Notes : host.Differences).Add($"+ {what}");
                }
                else
                {
                    var gone = earlier.Except(current, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
                    var come = current.Except(earlier, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
                    if (MadeAnew(gone, come) is { Count: > 0 } properties)
                    {
                        host.Notes.Add($"{what}: seed data not compared in part: {string.Join(", ", properties)} — a GUID, a password hash or a time, another one in each run");
                    }

                    host.Differences.AddRange(gone.Select(line => $"- {what}: {line}"));
                    host.Differences.AddRange(come.Select(line => $"+ {what}: {line}"));
                }
            }
        }
    }

    /// <summary>
    /// Takes away the seed rows that differ only in what the application makes anew each time it runs: IdentityUser's ConcurrencyStamp, its
    /// password's hash, a DateTime.Now (NarForum, 0.24's check). The properties it was, by name.
    /// </summary>
    private static List<string> MadeAnew(List<string> gone, List<string> come)
    {
        var properties = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var was in gone.Where(line => line.Contains("Seed: ", StringComparison.Ordinal)).ToList())
        {
            var masked = Generated().Replace(was, "$1=*");
            if (come.FirstOrDefault(line => Generated().Replace(line, "$1=*") == masked) is not { } now)
            {
                continue;
            }

            properties.UnionWith(Generated().Matches(was).Zip(Generated().Matches(now)).Where(pair => pair.First.Value != pair.Second.Value).Select(pair => pair.First.Groups[1].Value));
            gone.Remove(was);
            come.Remove(now);
        }

        return [.. properties];
    }

    [GeneratedRegex("""\b(\w+)=(?:"?[0-9a-fA-F]{8}(?:-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}"?|"AQAAAA[\w+/=]{40,}"|\d\d/\d\d/\d{4} \d\d:\d\d:\d\d(?: [+-]\d\d:\d\d)?)(?=, |$)""")]
    private static partial Regex Generated();

    /// <summary>
    /// A model's lines by entity type — the model's own under an empty name — each with the
    /// headings it stands under, so that an annotation says whose it is:
    /// <c>Properties / Price / Annotations / Relational:ColumnType: numeric(18,2)</c>.
    /// </summary>
    internal static IEnumerable<(string Entity, HashSet<string> Lines)> ModelLines(ProbeDbModel model, bool tables = true)
    {
        if (model.Lines.Count > 0)
        {
            yield return (string.Empty, Flatten(tables ? model.Lines : WithoutTables(model.Lines)));
        }

        foreach (var entity in model.Entities)
        {
            yield return (entity.Name, Flatten(tables ? WithoutDefaultTable(entity) : WithoutTables(entity.Lines)));
        }
    }

    /// <summary>
    /// Whether the context's provider has tables. The in-memory one takes a table's name and does nothing with it: the ToTable that MOD0016 writes
    /// for a DbSet's name, which a relational provider gives by itself, was a difference (VerticalSliceArchitecture, 0.24's check).
    /// </summary>
    private static bool Tables(ProbeDbContext context) => context.Provider != "Microsoft.EntityFrameworkCore.InMemory";

    /// <summary>The lines without what only a relational provider reads.</summary>
    private static List<string> WithoutTables(List<string> lines) => Without(lines, line => line.StartsWith("Relational:", StringComparison.Ordinal));

    /// <summary>
    /// The lines without a table's name that EF Core gives anyway: a DbSet called as its entity type leaves it on the model, and the same table
    /// comes without the DbSet (NarForum, 0.24's check). Of an entity type with a base or an owner the table is by default theirs, not its own.
    /// </summary>
    private static List<string> WithoutDefaultTable(ProbeDbEntity entity)
    {
        var heading = entity.Lines.Count > 0 ? entity.Lines[0] : "";
        return heading.Contains(" Base: ", StringComparison.Ordinal) || heading.Contains(" Owned", StringComparison.Ordinal)
            ? entity.Lines
            : Without(entity.Lines, line => line == $"Relational:TableName: {entity.Name.Split('.', '+')[^1]}");
    }

    /// <summary>Without these lines, each given without its indent, and without a heading left with nothing under it.</summary>
    private static List<string> Without(List<string> lines, Func<string, bool> dropped)
    {
        var kept = lines.Where(line => !dropped(line.TrimStart())).ToList();
        static int Indent(string line) => line.Length - line.TrimStart().Length;
        return [.. kept.Where((line, i) => line.Trim() != "Annotations:" || (i + 1 < kept.Count && Indent(kept[i + 1]) > Indent(line)))];
    }

    private static HashSet<string> Flatten(List<string> lines)
    {
        var flat = new HashSet<string>(StringComparer.Ordinal);
        var path = new List<(int Indent, string Name)>();
        foreach (var line in lines)
        {
            var text = line.TrimStart();
            var indent = line.Length - text.Length;
            while (path.Count > 0 && path[^1].Indent >= indent)
            {
                path.RemoveAt(path.Count - 1);
            }

            flat.Add(string.Concat(path.Select(part => part.Name + " / ")) + text);

            // A heading is named by its first word: "Price (decimal) Required" is Price, whatever else it says.
            var end = text.IndexOfAny([' ', ':']);
            path.Add((indent, end < 0 ? text : text[..end]));
        }

        return flat;
    }

    private static List<string> StartOrder(ProbeOutput runtime) =>
        [.. HostedServices(runtime).Where(service => service.Application).Select(HostedService)];

    private static IEnumerable<ProbeService> Registrations(ProbeOutput runtime) =>
        (runtime.Services ?? []).Where(service => service.Assembly != Collisions.FusionModulesAssembly && service.ServiceAssembly != Collisions.FusionModulesAssembly);

    /// <summary>The services two runs of a host register otherwise: another implementation or lifetime, one more or one less, or another that wins.</summary>
    internal static HashSet<string> RegisteredOtherwise(ProbeOutput before, ProbeOutput after)
    {
        static Dictionary<string, List<string>> Of(ProbeOutput runtime) => Registrations(runtime).GroupBy(Names.Service, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Select(service => $"{service.Lifetime} {Names.Implementation(service)} {service.Wins == true}").Order(StringComparer.Ordinal).ToList(), StringComparer.Ordinal);
        var (was, now) = (Of(before), Of(after));
        return was.Keys.Union(now.Keys, StringComparer.Ordinal)
            .Where(service => !(was.GetValueOrDefault(service) ?? []).SequenceEqual(now.GetValueOrDefault(service) ?? [], StringComparer.Ordinal))
            .ToHashSet(StringComparer.Ordinal);
    }

    private static IEnumerable<ProbeHostedService> HostedServices(ProbeOutput runtime) =>
        (runtime.HostedServices ?? []).Where(service => service.Assembly != Collisions.FusionModulesAssembly);

    private static string HostedService(ProbeHostedService service) =>
        service.Type ?? Names.WithAssembly(Names.Method(service.Factory ?? "(factory)"), service.Assembly);

    /// <summary>The endpoints a host composes, each as the comparison's line reads it.</summary>
    internal static IEnumerable<string> EndpointLines(ProbeOutput? runtime) => (runtime?.Endpoints ?? []).Select(Endpoint);

    private static string Endpoint(ProbeEndpoint endpoint) =>
        $"{(endpoint.Methods is { Count: > 0 } methods ? string.Join(",", methods.Order(StringComparer.Ordinal)) : "*")} " +
        $"{(endpoint.Route is { } route ? "/" + route.TrimStart('/') : endpoint.Kind == "static-assets" ? "static files (MapStaticAssets)" : endpoint.DisplayName)} ({endpoint.Kind}" +
        $"{(endpoint.Assembly is null ? "" : ", " + endpoint.Assembly)}; " +
        $"{(endpoint.AllowAnonymous ? "anonymous" : endpoint.Authorization is { Count: > 0 } policies ? string.Join(", ", policies.Order(StringComparer.Ordinal)) : "no authorization")})";
}

internal sealed class ComparisonResult
{
    public List<HostComparison> Hosts { get; } = [];

    public List<string> OnlyBefore { get; } = [];

    public List<string> OnlyAfter { get; } = [];

    public bool Same => OnlyBefore.Count == 0 && OnlyAfter.Count == 0 && Hosts.All(host => host.Differences.Count == 0);

    public void Write(TextWriter writer, string beforeLabel, string afterLabel)
    {
        writer.WriteLine($"Comparing {beforeLabel} with {afterLabel}.");
        foreach (var host in Hosts)
        {
            writer.WriteLine();
            writer.WriteLine(host.Differences.Count == 0 ? $"{host.Service}: the same" : $"{host.Service}: {Count(host.Differences.Count, "difference")}");
            foreach (var difference in host.Differences)
            {
                writer.WriteLine($"  {difference}");
            }

            foreach (var note in host.Notes)
            {
                writer.WriteLine($"  note: {note}");
            }
        }

        foreach (var (services, label) in new[] { (OnlyBefore, beforeLabel), (OnlyAfter, afterLabel) })
        {
            foreach (var service in services)
            {
                writer.WriteLine();
                writer.WriteLine($"{service}: only in {label}");
            }
        }

        var different = Hosts.Count(host => host.Differences.Count > 0);
        writer.WriteLine();
        writer.WriteLine(
            $"{Count(Hosts.Count, "host")} compared: {Hosts.Count - different} the same, {different} different" +
            (OnlyBefore.Count + OnlyAfter.Count > 0 ? $"; {OnlyBefore.Count} only before, {OnlyAfter.Count} only after." : "."));
    }

    internal static string Count(int count, string what) => $"{count} {what}{(count == 1 ? "" : "s")}";
}

internal sealed class HostComparison(string service)
{
    public string Service { get; } = service;

    public List<string> Differences { get; } = [];

    public List<string> Notes { get; } = [];

    /// <summary>The endpoints after of a host that before stopped short of mapping all it maps: read on one side, compared on none.</summary>
    public List<string> Unseen { get; } = [];

    /// <summary>The checks of the verdict this host was not read whole for: its endpoints, its pipeline.</summary>
    public List<string> InPart { get; } = [];
}
