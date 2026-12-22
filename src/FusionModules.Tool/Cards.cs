using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FusionModules.Tool.Probe;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FusionModules.Tool;

/// <summary>
/// One conflict of the services in one host, as convert found it: what it is and why, every place by
/// the file as it is on disk with the line quoted, and the edit at each place. Settle decides what
/// becomes of it: convert's own edit, a line of the report, or a MODULE-JOIN marker.
/// </summary>
internal sealed class Card
{
    /// <summary>service-collision | auth-scheme | settings-key | user-secrets | shared-table | one-per-process | convert-statement | host-statement</summary>
    public string Kind { get; set; } = "";

    public string Title { get; set; } = "";

    public string Why { get; set; } = "";

    /// <summary>The one instruction: the edit convert chose where there was a choice, said once.</summary>
    public string? Choice { get; set; }

    public HashSet<string> Services { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public List<CardPlace> Places { get; set; } = [];

    /// <summary>What a decision about the card holds for besides its places' lines: other code it was made of (a registry's line).</summary>
    public List<string> Evidence { get; set; } = [];

    /// <summary>What makes two cards one: the kind and what it is about.</summary>
    public string Key { get; set; } = "";

    /// <summary>The edit is not one convert can make: the places say what their lines become, for whoever makes it.</summary>
    public bool OwnersEdit { get; set; }

    /// <summary>
    /// Its subject stops one host's start — a fact of what made the card: the startup check's
    /// collision, a scheme of one name, a table two modules map. Without convert's edit such a card
    /// is a marker; any other is a line "differs in one host".
    /// </summary>
    public bool StopsStart { get; set; }

    /// <summary>
    /// Its subject is code to change before join though one host starts without it: a route two
    /// modules serve with handlers of their own, an endpoint name two give, files found by a content
    /// root. Without convert's edit such a card is a marker too. Settings are not: what the modules
    /// value otherwise is join's to take into the host, and to fail on.
    /// </summary>
    public bool BeforeJoin { get; set; }
}

internal sealed class CardPlace
{
    public string File { get; set; } = "";

    public int Line { get; set; }

    /// <summary>The line as it is on disk when the card was written.</summary>
    public string Quote { get; set; } = "";

    public string Was { get; set; } = "";

    /// <summary>What the line becomes, as code; null where the place has no edit of its own.</summary>
    public string? Became { get; set; }

    /// <summary>The line goes: a whole statement on its line.</summary>
    public bool Removed { get; set; }
}

/// <summary>The kinds of card, each made from what the inventory found and what the disk holds now.</summary>
internal static partial class Cards
{
    private static IEnumerable<CardPlace> FindAll(ISolutionView view, string file, Regex pattern, Func<string, string> became)
    {
        if (!Files.Exists(file))
        {
            yield break;
        }

        var lines = Files.ReadAllLines(file);
        for (var i = 0; i < lines.Length; i++)
        {
            if (pattern.IsMatch(lines[i]))
            {
                yield return new CardPlace { File = view.Relative(file), Line = i + 1, Quote = lines[i].Trim(), Was = lines[i].Trim(), Became = became(lines[i]).Trim() };
            }
        }
    }

    /// <summary>The line of the closing brace of a module's ConfigureServices, 1-based.</summary>
    internal static int? ConfigureServicesEnd(string module)
    {
        var tree = CSharpSyntaxTree.ParseText(Files.ReadAllText(module));
        var method = tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>().FirstOrDefault(candidate => candidate.Identifier.ValueText == "ConfigureServices");
        return method?.Body is { } body ? body.CloseBraceToken.GetLocation().GetLineSpan().StartLinePosition.Line + 1 : null;
    }

    /// <summary>The methods a statement's own call chain calls, outermost last: not the calls in its arguments.</summary>
    internal static List<string> ChainNames(string statement)
    {
        var parsed = SyntaxFactory.ParseStatement(statement.Trim());
        var expression = parsed switch
        {
            ExpressionStatementSyntax expressionStatement => expressionStatement.Expression,
            LocalDeclarationStatementSyntax local => local.Declaration.Variables.FirstOrDefault()?.Initializer?.Value,
            _ => null,
        };
        if (expression is AwaitExpressionSyntax awaited)
        {
            expression = awaited.Expression;
        }

        var names = new List<string>();
        while (expression is InvocationExpressionSyntax invocation)
        {
            if (invocation.Expression is MemberAccessExpressionSyntax member)
            {
                names.Add(member.Name.Identifier.ValueText);
                expression = member.Expression;
            }
            else
            {
                if (invocation.Expression is SimpleNameSyntax simple)
                {
                    names.Add(simple.Identifier.ValueText);
                }

                break;
            }
        }

        return [.. names.Where(name => name.Length > 0 && char.IsUpper(name[0]))];
    }

    public static Card ServiceCollision(ISolutionView view, ServiceCollision collision, List<ServiceSite> sites, InventoryDocument before)
    {
        var type = collision.ServiceType.Split(" [")[0];
        var shortName = Qualifier.Replace(type, "").Split('<')[0];
        var places = new List<CardPlace>();
        foreach (var site in sites)
        {
            var files = SourceTree.Files(view.OwnDirectories(site.Service)).ToList();
            var registration = new Regex($@"\bAdd(Singleton|Scoped|Transient)\s*<\s*{Regex.Escape(shortName)}\b");
            var consumer = new Regex($@"(?<![\w.]){Regex.Escape(shortName)}\s+(\w+)\s*(,|\)|$)");
            foreach (var file in files)
            {
                var registered = FindAll(view, file, registration, line => registration.Replace(line, match => $"AddKeyed{match.Groups[1].Value}<{shortName}") .Replace(">();", $">(\"{site.Service}\");").Replace(">()", $">(\"{site.Service}\")")).ToList();
                places.AddRange(registered);

                // The attribute by its namespace where the file has no using of it: the edit compiles as it stands.
                var attribute = UsingDependencyInjection.IsMatch(Files.ReadAllText(file)) ? "FromKeyedServices" : "Microsoft.Extensions.DependencyInjection.FromKeyedServices";
                var consumed = FindAll(view, file, consumer, line => consumer.Replace(line, match => $"[{attribute}(\"{site.Service}\")] {shortName} {match.Groups[1].Value}{match.Groups[2].Value}", 1))
                    .Where(place => !MemberDeclaration.IsMatch(place.Quote)).ToList();
                places.AddRange(consumed);
            }
        }

        return new Card
        {
            Kind = "service-collision",
            Key = $"service-collision|{type}",
            StopsStart = true,
            Title = $"{type}: each module registers its own, and one host resolves one",
            Why = $"{string.Join(" and ", sites.Select(site => $"{site.Service} ({string.Join(", ", site.Implementations)})"))} each register it. Together, the last registered wins for everyone, and FusionModules' startup check stops the host to say so.",
            Choice = "Each module registers its implementation keyed by its service's name, and its own consumers take it with [FromKeyedServices(\"<service>\")].",
            Services = [with(global::System.StringComparer.Ordinal), .. sites.Select(site => site.Service)],
            Places = places,
        };
    }

    /// <summary>
    /// A singleton one method of the solution's makes in each service with that service's own values
    /// (mgms' AddFairRounds(configuration, "coinflip"): IDataProtector, FairGame, IGameHealthChecker):
    /// the same lambda or type, so no implementation differs, but one host keeps the last. A marker at
    /// each service's call and at the method, words only.
    /// </summary>
    public static Card OwnValuesCollision(ISolutionView view, ServiceCollision collision, List<ServiceSite> sites, string root)
    {
        var type = collision.ServiceType.Split(" [")[0];
        var shortName = Qualifier.Replace(type, "").Split('<')[0];
        var sources = root.Length > 0 ? SourceTree.Files(root, "*.cs").ToList() : [];
        var registered = collision.Method is { } method
            ? CallSites.Declaration(sources, method, view.Relative)
            : sources.SelectMany(file => FindAll(view, file, new Regex($@"\bAdd(Singleton|Scoped|Transient)\s*(<\s*{Regex.Escape(shortName)}\b|\(\s*new\s+([\w.]+\.)?{Regex.Escape(shortName)}\b)"), line => line)).FirstOrDefault();
        var names = new HashSet<string>(StringComparer.Ordinal);
        if (collision.Method is { } written)
        {
            names.Add(written);
        }
        else if (registered is not null && CallSites.Enclosing(Path.Combine(root, registered.File), registered.Line) is { } enclosing)
        {
            names.Add(enclosing);
        }

        var places = new List<CardPlace>();
        string? called = null;
        foreach (var site in sites)
        {
            if (CallSites.CallerIn([.. view.OwnDirectories(site.Service)], sources, new HashSet<string>(names, StringComparer.Ordinal), view.Relative, out var name) is { } call)
            {
                places.Add(call);
                called ??= name;
            }
        }

        if (registered is not null)
        {
            places.Add(new CardPlace { File = registered.File, Line = registered.Line, Quote = registered.Quote });
        }

        var maker = collision.Method ?? called ?? "the method that registers it";

        // The shared code reads the type itself (mgms' FairRoundService<,> takes FairGame): made for one
        // value per process, not keyable by a module. One marker names every call and every registration
        // of the callers' values, and no key (round 4, 2.6).
        if (registered is not null && (collision.Method ?? called) is { } makerName && root.Length > 0 &&
            PerProcessValues.ReadByTheSharedCode(root, registered, shortName, view.Relative) is { } reader)
        {
            return OnePerProcessCard(view, sites, root, sources, registered, reader, makerName, type, shortName);
        }

        return new Card
        {
            Kind = "service-collision",
            Key = $"service-collision|{type}",
            OwnersEdit = true,
            StopsStart = true,
            Title = $"{type}: each module's singleton, made by {maker} with the module's own values, and one host keeps one",
            Why = $"{string.Join(" and ", sites.Select(site => $"{site.Service} ({string.Join(", ", site.Implementations)})"))} each register it through {maker}, with values of their own. Together, the last one wins for everyone, and FusionModules' startup check stops the host to say so.",
            Choice = $"Register {shortName} keyed by the module in {maker} and resolve it by that key in each module's own code; or give each module a type of its own; or call {called ?? maker} in one module only.",
            Services = [with(global::System.StringComparer.Ordinal), .. sites.Select(site => site.Service)],
            Places = [.. places.DistinctBy(place => $"{place.File}:{place.Line}", StringComparer.Ordinal)],
        };
    }

    /// <summary>
    /// Shared code made for one value per process (mgms: "one game per process"): every call of the
    /// method and of the others its callers give values of their own, every registration those values
    /// make — nested methods' singletons, SetApplicationName —, and the line where the shared code
    /// reads the type. No key by module: that is the shared code's rewrite.
    /// </summary>
    private static Card OnePerProcessCard(ISolutionView view, List<ServiceSite> sites, string root, List<string> sources,
        CardPlace registered, CardPlace reader, string maker, string type, string shortName)
    {
        var (calls, registrations, methods) = PerProcessValues.Places(sources, maker, view.Relative);
        var registration = registrations.FirstOrDefault(place => place.Quote.Contains(shortName, StringComparison.Ordinal)) ?? registered;
        var value = PerProcessValues.Value(root, registration) ?? "value";
        var services = sites.Select(site => site.Service).ToList();
        var others = methods.Skip(1).ToList();
        var places = new List<CardPlace> { registration };
        places.AddRange(calls);
        places.AddRange(registrations);
        places.Add(reader);
        var count = calls.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return new Card
        {
            Kind = "service-collision",
            Key = $"service-collision|{type}",
            OwnersEdit = true,
            StopsStart = true,
            Title = $"{type}: the services are made for one {value} per process — {maker} registers what serves one {value}, and the shared code reads it; one host keeps one",
            Why = $"{string.Join(", ", services)} and the other callers — {count} call(s) of {string.Join(", ", methods)} — each give their own {value}, and the singletons made of it ({string.Join("; ", registrations.Select(place => $"{place.File}:{place.Line.ToString(System.Globalization.CultureInfo.InvariantCulture)}"))}) serve that {value} alone: the shared code reads {shortName} itself ({reader.File}:{reader.Line.ToString(System.Globalization.CultureInfo.InvariantCulture)}). In one host the last call wins for every module: FusionModules' startup check stops the host at {shortName}; the others — a protector's purpose, an application name — do not stop it, and are wrong for every module but one." +
                  (others.Count > 0 ? $" {string.Join(", ", others)} make such singletons of the callers' values too." : string.Empty),
            Choice = $"join cannot take these services into one host as they are, and convert does not key them: the shared code reads one {value}. Either leave all but one of them out of the join — take FusionModules' reference out of the others' projects, and with it what convert wrote them: their Module.cs and the statements it moved out of their programs (their projects as before convert); the reference alone out, Module.cs no longer builds —, or make the shared code serve several {value}s in one process, each of the places below. Then run convert again.",
            Services = [with(global::System.StringComparer.Ordinal), .. services],
            Places = [.. places.DistinctBy(place => $"{place.File}:{place.Line}", StringComparer.Ordinal)],
        };
    }

    /// <summary>
    /// A type the modules register with implementations of their own where no line of the services'
    /// own code does — a shared library's method, a package's call: a marker in each service's module
    /// class, which says who registers it and what to do, in words; no line has an edit.
    /// </summary>
    public static Card UnplacedCollision(ISolutionView view, ServiceCollision collision, List<ServiceSite> sites)
    {
        var type = collision.ServiceType.Split(" [")[0];
        var several = sites.Any(site => site.Implementations.Count > 1);
        var where = sites.All(site => site.Implementations.Count > 1)
            ? "each a set of its own, which convert does not key: whether the host reads one sequence of them all or each module its own is the owner's choice"
            : "not in a line of the services' own code: a shared library's method or a package's call does, for each";

        var byLibrary = ByLibrary(sites);
        // Before join there is no host: the services' own settings, which join carries into the host's (progcoder 6).
        var allowedIn = $"in the appsettings.json of {string.Join(", ", sites.Select(site => site.Service))} — `\"FusionModules\": {{ \"AllowedServiceCollisions\": [ \"{type.Split('.')[^1]}\" ] }}`, which join carries into the host's settings —";
        return new Card
        {
            Kind = "service-collision",
            Key = $"service-collision|{type}",
            OwnersEdit = true,
            StopsStart = true,
            Title = $"{type}: each module registers its own, and one host resolves one",
            Why = $"{string.Join(" and ", sites.Select(site => $"{site.Service} ({string.Join(", ", site.Implementations)})"))} each register it — {where}. Together, the last registered wins for everyone, and FusionModules' startup check stops the host to say so.",
            Choice = (several
                ? $"Where each module's registrations are meant to be read together, as a sequence, mark the type [MultipleImplementations] where it is the solution's, or list it under FusionModules:AllowedServiceCollisions {allowedIn} where it is a package's type that the solution's code registers. Otherwise the call that registers it registers it keyed by the module's service, and each module takes its own with [FromKeyedServices(\"<service>\")]."
                : "The call that registers it registers it keyed by the module's service — in the shared method, with the key each module passes — and each module's code takes its own with [FromKeyedServices(\"<service>\")].") + byLibrary,
            Services = [with(global::System.StringComparer.Ordinal), .. sites.Select(site => site.Service)],
            Places = [.. sites.Select(site => Compatibility.ModuleClass(view, site.Service)).OfType<CardPlace>()],
        };
    }

    /// <summary>The library whose code registers a site's implementation, where another site's is the same library's: null where none is shared.</summary>
    internal static string? SharedLibrary(ServiceSite site, IEnumerable<ServiceSite> sites)
    {
        string? Library(ServiceSite one) => one.Implementations.Select(implementation => LibraryOf().Match(implementation)).FirstOrDefault(match => match.Success)?.Groups["library"].Value;
        return Library(site) is { } library && sites.Any(other => other.Service != site.Service && Library(other) == library) ? library : null;
    }

    /// <summary>
    /// progcoder 5 (round 4, 2.5): Notification.Infrastructure registers IMongoClient for two modules — its code
    /// does not know which module it serves, so a key "of the module" is no edit; one key of the library is,
    /// and the two modules' one registration is a repeat, not a collision. Empty where no library serves two.
    /// </summary>
    internal static string ByLibrary(IEnumerable<ServiceSite> sites)
    {
        var shared = sites
            .SelectMany(site => site.Implementations.Select(implementation => (site.Service, Library: LibraryOf().Match(implementation) is { Success: true } match ? match.Groups["library"].Value : null)))
            .Where(item => item.Library is not null).Distinct()
            .GroupBy(item => item.Library!, StringComparer.Ordinal)
            .Where(group => group.Select(item => item.Service).Distinct(StringComparer.Ordinal).Skip(1).Any())
            .Select(group => $"{string.Join(" and ", group.Select(item => item.Service).Distinct(StringComparer.Ordinal))} by {group.Key}")
            .ToList();
        return shared.Count == 0
            ? string.Empty
            : $" Modules that register it by one library's code — {string.Join("; ", shared)} — share that library's registration: its code does not know which of them it serves, so key it there by the library (one key, such as the library's name) and take it with [FromKeyedServices(that key)] in the library's own code; the modules' one registration of it is a repeat, not a collision.";
    }

    /// <summary>
    /// Why the implementations each module registers cannot be keyed by its service mechanically,
    /// or null when they can: each module's own code registers one with a plain AddX&lt;TService,
    /// TImpl&gt;() and its own constructors take it.
    /// </summary>
    public static string? KeyedRefusal(Card card, List<ServiceSite> sites, ISolutionView view)
    {
        if (card.Places.Count == 0)
        {
            return "no line of the services' code registers it: a package does, inside a call every module makes";
        }

        var shortName = Qualifier.Replace(card.Key["service-collision|".Length..], "").Split('<')[0];
        foreach (var site in sites)
        {
            var registrations = card.Places.Where(place => place.Became is { } became && became.Contains($"(\"{site.Service}\")", StringComparison.Ordinal) && became.Contains("AddKeyed", StringComparison.Ordinal)).ToList();
            var consumers = card.Places.Where(place => place.Became?.Contains($"FromKeyedServices(\"{site.Service}\")]", StringComparison.Ordinal) == true).ToList();
            var resolved = SourceTree.Files(view.OwnDirectories(site.Service)).Any(file => Regex.IsMatch(Files.ReadAllText(file), $@"Get(Required)?Service\s*<\s*{Regex.Escape(shortName)}\s*>"));
            var refused = registrations.Count == 0 ? $"{site.Service} registers it where no plain AddX<{shortName}, …>() shows it — a factory, a shared method"
                : registrations.Any(place => place.Became == place.Quote || !place.Quote.Contains(">()", StringComparison.Ordinal)) ? $"{site.Service} registers it with a factory, which a keyed registration calls otherwise"
                : consumers.Count == 0 ? $"no constructor of {site.Service}'s own takes it: whoever resolves it would have to name a key"
                : resolved ? $"{site.Service} resolves it with GetService, not by its constructors"
                : null;
            if (refused is not null)
            {
                return refused;
            }
        }

        return null;
    }

    /// <summary>
    /// What a bus registration configures besides its consumers, each a line: an EF outbox (one bus
    /// binds its outbox to one DbContext), a saga and its repository (found by type, or as a public
    /// state machine), a message scheduler (only that service's transport had it) — simple-store's six
    /// AddMassTransit calls, of which one bus kept checkout's alone.
    /// </summary>
    internal static List<string> BusExtras(IEnumerable<(string Service, string Statement)> sites)
    {
        var extras = new List<string>();
        foreach (var (service, statement) in sites)
        {
            if (PackageRules.Outbox.Match(statement) is { Success: true } outbox)
            {
                extras.Add($"{service}: a transactional outbox on {outbox.Groups[1].Value}{(statement.Contains("UseBusOutbox", StringComparison.Ordinal) ? " (UseBusOutbox)" : "")} — one bus has one bus outbox, bound to one DbContext: the others' messages would be published into a context they never save");
            }

            foreach (Match saga in PackageRules.Saga.Matches(statement))
            {
                extras.Add(saga.Groups[1].Success
                    ? $"{service}: the saga {saga.Groups[1].Value} ({saga.Groups[2].Value}){(PackageRules.SagaRepository.IsMatch(statement) ? " with its EF repository" : "")} — added by its type, not by an assembly scan"
                    : $"{service}: sagas by assembly — AddSagaStateMachines finds public state machines only");
            }

            if (PackageRules.Scheduler.Match(statement) is { Success: true } scheduler)
            {
                extras.Add($"{service}: a message scheduler ({scheduler.Value}) — only its transport had it, and its timeouts need it");
            }
        }

        return extras;
    }

    /// <summary>
    /// What one process has one of, started by several services: one registration in the host, the
    /// modules' parts given to it. The registering method is the call the services' statements
    /// share in the solution's sources (MassTransit behind AddMessageBroker); every call of it is a
    /// place, the host's kept with every module's assembly, the others removed.
    /// </summary>
    public static Card? OnePerProcess(ISolutionView view, string type, List<(string Service, string Statement)> sites, string root, IReadOnlyCollection<string>? services = null)
    {
        var sources = SourceTree.Files(root).ToList();
        var texts = sources.ToDictionary(file => file, Files.ReadAllText, StringComparer.OrdinalIgnoreCase);
        // The registering call is on the statement's own chain (builder.Services.AddMassTransit(…),
        // .AddMessageBroker(…)) — not a call inside its arguments: TimeSpan.FromSeconds is everywhere.
        var names = sites.SelectMany(site => ChainNames(site.Statement)).Distinct(StringComparer.Ordinal).ToList();
        var name = names
            .Select(candidate => (Name: candidate, Calls: texts.Values.Sum(text => Regex.Count(text, $@"\.\s*{candidate}\s*\("))))
            .Where(candidate => candidate.Calls >= 2)
            .OrderByDescending(candidate => candidate.Calls)
            .Select(candidate => candidate.Name)
            .FirstOrDefault();
        var shortName = Qualifier.Replace(type, "");
        var card = new Card
        {
            Kind = "one-per-process",
            Key = $"one-per-process|{type}",
            OwnersEdit = true,

            // The second registration fails one host's start (MassTransit: "AddMassTransit() was already
            // called"): a marker where convert does not make the edit, not a line and exit 0 (run-aspnetcore's D1).
            StopsStart = true,
            Title = $"{shortName}: {string.Join(" and ", sites.Select(site => site.Service))} each start one, and one process has one",
            Why = $"Each service registered it for itself. In one host the second registration fails the start ({shortName} is configured once per process) or runs it twice.",
            Services = [with(global::System.StringComparer.Ordinal), .. sites.Select(site => site.Service)],
        };
        if (type.StartsWith("MassTransit.", StringComparison.Ordinal))
        {
            return Bus(view, card, sites, texts, services);
        }

        if (name is null)
        {
            card.Choice = "Keep one registration, in the host's program, and give it what each module's registered; remove the modules' own.";
            foreach (var (_, statement) in sites)
            {
                card.Places.Add(new CardPlace { File = "(the statement is in no file now)", Quote = Whitespace.Replace(statement, " "), Was = Whitespace.Replace(statement, " ") });
            }

            return card;
        }

        // Every call of it, with the assembly each passes: the assembly named the way the host can, by its name.
        var calls = new List<(string File, int Line, string Quote, List<string> Assemblies)>();
        string? definition = null;
        int definitionLine = 0;
        foreach (var (file, text) in texts)
        {
            var lines = text.Split((char)10);
            for (var i = 0; i < lines.Length; i++)
            {
                if (Regex.IsMatch(lines[i], $@"\bstatic\b.*\b{name}\s*(<[^()]*>)?\s*$|\bstatic\b.*\b{name}\s*\("))
                {
                    definition = file;
                    definitionLine = i + 1;
                    continue;
                }

                if (Regex.IsMatch(lines[i], $@"\.\s*{name}\s*\("))
                {
                    var assembly = AssemblyOf(file);
                    var arguments = Regex.Match(lines[i], $@"{name}\s*\((.*)\)").Groups[1].Value;
                    var named = AssemblyArgument.Matches(arguments)
                        .Select(_ => $"Assembly.Load(\"{assembly}\")").ToList();
                    calls.Add((file, i + 1, lines[i].Trim(), named));
                }
            }
        }

        // A registration that spans lines (AddMassTransit(x => { … })) is no line to remove: each
        // configures its own consumers and transport, and no line says what one of them becomes.
        static bool Whole(string line) => line.Count(c => c == '(') == line.Count(c => c == ')');
        if (calls.Count > 0 && calls.Any(call => !Whole(call.Quote)))
        {
            var extras = BusExtras(sites);
            card.Choice = $"Each {name} call spans several lines and configures its own part — consumers, endpoints, transport — so no line can simply go. " +
                (extras.Count == 0
                    ? $"One {name} in the host's program, with every module's consumers added to it (by each module's assembly, Assembly.Load(\"<the module's assembly>\")) and the transport settings of one of them; the modules' own calls removed whole."
                    : $"A bus per module ({name}<I<Module>Bus>, MassTransit's MultiBus), each with its own call's configuration as it was: the calls configure more than consumers —\n" +
                      string.Join("\n", extras.Select(extra => $"  - {extra}")));
            foreach (var call in calls)
            {
                card.Places.Add(new CardPlace { File = view.Relative(call.File), Line = call.Line, Quote = call.Quote, Was = call.Quote });
            }

            return card;
        }

        var hostFirst = calls.OrderBy(call => call.File.Contains("Program.cs", StringComparison.Ordinal) && !texts[call.File].Contains("ModuleBase", StringComparison.Ordinal) ? 0 : 1).ToList();
        var kept = hostFirst[0];
        var assemblies = calls.SelectMany(call => call.Assemblies).Distinct(StringComparer.Ordinal).ToList();
        var keptText = assemblies.Count == 0 ? kept.Quote : Regex.Replace(kept.Quote, $@"{name}\s*\(([^()]*(\([^()]*\))*[^()]*)\)", match =>
        {
            var existing = TrailingAssemblyArgument.Replace(match.Groups[1].Value, "");
            return $"{name}({existing}, {string.Join(", ", assemblies)})";
        });
        var many = assemblies.Count > 1;
        card.Choice = $"The one registration is {name} in {view.Shown(kept.File)}" +
                      (assemblies.Count > 0 ? $", given {string.Join(" and ", assemblies)} — the assemblies the others passed; add `using System.Reflection;` to that file if it has none" : "") +
                      ". The others are removed." +
                      (many && definition is not null ? $" {name} takes one assembly: make that parameter `params Assembly[] assemblies` and add the consumers of each." : "");
        card.Places.Add(new CardPlace { File = view.Relative(kept.File), Line = kept.Line, Quote = kept.Quote, Was = kept.Quote, Became = keptText });
        foreach (var call in hostFirst.Skip(1))
        {
            card.Places.Add(new CardPlace { File = view.Relative(call.File), Line = call.Line, Quote = call.Quote, Was = call.Quote, Removed = true });
        }

        if (many && definition is not null)
        {
            var line = Files.ReadAllLines(definition)[definitionLine - 1].Trim();
            card.Places.Add(new CardPlace { File = view.Relative(definition), Line = definitionLine, Quote = line, Was = line });
        }

        return card;
    }

    /// <summary>
    /// MassTransit's bus, which each service starts: the user's rule. Where a service binds its bus
    /// to a DbContext of its own (an EF outbox) or a saga, a bus per module (MultiBus); else one bus,
    /// its registration the same statement in each program — which join makes once in the host — adding
    /// every module's consumers the process has. Either way each service still starts alone, so join's
    /// comparison asks nothing back (run-aspnetcore D2, progcoder 3–5). The places are the calls of the
    /// method that calls AddMassTransit itself — AddMessageBroker, not the layer's AddInfrastructureServices
    /// around it —, not an overload's forwarding return; null where the programs make it one already.
    /// </summary>
    private static Card? Bus(ISolutionView view, Card card, List<(string Service, string Statement)> sites, Dictionary<string, string> texts, IReadOnlyCollection<string>? services)
    {
        // The method that calls AddMassTransit itself: a static method of the solution's, or none —
        // a program's or a module's own call.
        var registrars = new HashSet<string>(StringComparer.Ordinal);
        var declarations = new List<(string File, MethodDeclarationSyntax Method)>();
        var direct = new List<(string File, InvocationExpressionSyntax Call)>();
        var trees = texts.ToDictionary(pair => pair.Key, pair => CSharpSyntaxTree.ParseText(pair.Value).GetRoot(), StringComparer.OrdinalIgnoreCase);
        foreach (var (file, root) in trees)
        {
            foreach (var call in root.DescendantNodes().OfType<InvocationExpressionSyntax>().Where(call => CalledName(call) == "AddMassTransit"))
            {
                if (call.FirstAncestorOrSelf<MethodDeclarationSyntax>() is { } method && method.Modifiers.Any(modifier => modifier.ValueText == "static"))
                {
                    registrars.Add(method.Identifier.ValueText);
                    declarations.Add((file, method));
                }
                else
                {
                    direct.Add((file, call));
                }
            }
        }

        var calls = new List<(string File, InvocationExpressionSyntax Call)>(direct);
        foreach (var (file, root) in trees)
        {
            calls.AddRange(root.DescendantNodes().OfType<InvocationExpressionSyntax>()
                .Where(call => CalledName(call) is { } called && registrars.Contains(called) && call.FirstAncestorOrSelf<MethodDeclarationSyntax>()?.Identifier.ValueText != called)
                .Select(call => (file, call)));
        }

        string? ServiceOf(string file) => (services ?? []).Concat(sites.Select(site => site.Service)).Distinct(StringComparer.Ordinal)
            .FirstOrDefault(service => view.OwnDirectories(service).Any(directory => file.StartsWith(directory.TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || file.StartsWith(directory.TrimEnd('\\', '/') + '/', StringComparison.OrdinalIgnoreCase)));
        var placed = calls.Select(call => (call.File, call.Call, Statement: call.Call.FirstAncestorOrSelf<StatementSyntax>() ?? (SyntaxNode)call.Call, Service: ServiceOf(call.File))).ToList();
        var starting = sites.Select(site => site.Service).Concat(placed.Select(call => call.Service).OfType<string>()).Distinct(StringComparer.Ordinal).ToList();
        card.Services = [with(global::System.StringComparer.Ordinal), .. starting];
        card.Title = $"MassTransit's bus: {string.Join(", ", starting)} each start one, and one process has one";

        // One statement of each program, the same text, naming no assembly by where it runs: join
        // makes it once in the host's program, and each service alone keeps its bus. Nothing to do.
        static string Flat(SyntaxNode node) => Whitespace.Replace(node.ToString(), " ").Trim();
        if (placed.Count > 1 && placed.All(call => Path.GetFileName(call.File) == "Program.cs" && call.Call.FirstAncestorOrSelf<MemberDeclarationSyntax>() is null or GlobalStatementSyntax) &&
            placed.Select(call => Flat(call.Statement)).Distinct(StringComparer.Ordinal).Count() == 1 &&
            !SelfAssembly.IsMatch(placed[0].Statement.ToString()))
        {
            return null;
        }

        var configured = placed.Where(call => call.Service is not null).Select(call => (call.Service!, call.Statement.ToString()))
            .Concat(declarations.Select(declaration => (ServiceOf(declaration.File) ?? Path.GetFileNameWithoutExtension(declaration.File), declaration.Method.ToString())))
            .Concat(sites.Select(site => (site.Service, site.Statement)))
            .ToList();
        var extras = BusExtras(configured).Distinct(StringComparer.Ordinal).ToList();
        var own = extras.Any(extra => extra.Contains("outbox", StringComparison.Ordinal) || extra.Contains("saga", StringComparison.Ordinal));
        var shared = declarations.Where(declaration => ServiceOf(declaration.File) is null).Select(declaration => declaration.Method.Identifier.ValueText).Distinct(StringComparer.Ordinal).ToList();
        var registration = registrars.Count > 0 ? string.Join(" / ", registrars.Order(StringComparer.Ordinal)) : "AddMassTransit";
        card.Why = $"Each of {string.Join(", ", starting)} starts a MassTransit bus of its own ({registration}). In one host the second AddMassTransit fails the start: \"AddMassTransit() was already called\".";
        if (own)
        {
            card.Choice = $"A bus per module — MassTransit's MultiBus —, as a service binds its bus to a DbContext of its own or a saga: in each module an interface of its own, `public interface I<Module>Bus : IBus` — declared in the service's own project, in the namespace of its Module class, beside it, where its Module.cs sees it as it stands and its Program.cs with that namespace's using —, and its call AddMassTransit<I<Module>Bus>(…) with its configuration as it was" +
                          (shared.Count > 0 ? $" ({string.Join(", ", shared)} is shared code: make it generic in the bus, {shared[0]}<TBus>(…) where TBus : class, IBus, calling AddMassTransit<TBus>(…), and each module passes its own interface)" : "") +
                          "; an EF outbox on such a bus is AddEntityFrameworkOutbox<I<Module>Bus, TDb>(…); and the code that publishes takes its own bus's publisher, Bind<I<Module>Bus, IPublishEndpoint> (namespace MassTransit.DependencyInjection) and its .Value, not IPublishEndpoint or IBus, which are one bus's — at the places below. Each service alone keeps its bus; the host runs one per module. What the calls configure besides consumers:\n" +
                          string.Join("\n", extras.Select(extra => $"  - {extra}"));
        }
        else
        {
            card.Choice = $"One bus for the process, with every module's consumers: register it in each service's Program.cs with the same text — join puts that statement in the host's program once —, naming every module's consumer assembly by its name and adding those the process has (a service alone has its own: Assembly.Load of a name it does not reference throws, so look the names up in AppDomain.CurrentDomain.GetAssemblies()). Take the calls below that are not in a program out of the modules' code. Each service alone keeps its bus with its consumers; the host has one with all of them.";
        }

        foreach (var call in placed.OrderBy(call => view.Relative(call.File), StringComparer.Ordinal))
        {
            var line = call.Call.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
            var quote = texts[call.File].Split((char)10)[line - 1].Trim();
            card.Places.Add(new CardPlace { File = view.Relative(call.File), Line = line, Quote = quote, Was = quote });
        }

        foreach (var (file, method) in declarations)
        {
            var line = method.Identifier.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
            var quote = texts[file].Split((char)10)[line - 1].Trim();
            card.Places.Add(new CardPlace { File = view.Relative(file), Line = line, Quote = quote, Was = quote });
        }

        // Where a module publishes through the one bus's IPublishEndpoint or IBus: each takes its own bus's.
        if (own)
        {
            foreach (var service in starting)
            {
                foreach (var (file, text) in texts.Where(pair => ServiceOf(pair.Key) == service).OrderBy(pair => pair.Key, StringComparer.Ordinal))
                {
                    if (!Publisher.IsMatch(text))
                    {
                        continue;
                    }

                    // Where the publisher is taken — a parameter (a constructor's, a primary constructor's, a method's) or
                    // GetRequiredService<IPublishEndpoint>() —, not the field it is kept in: simple-store D4 (round 7, 3.3),
                    // "At …CatalogService.cs:16, now: private readonly IPublishEndpoint _publishEndpoint;" beside the
                    // constructors, and alone on the rerun, the constructors done: the field may stay IPublishEndpoint.
                    var lines = text.Split((char)10);
                    var taken = CSharpSyntaxTree.ParseText(text).GetRoot().DescendantNodes()
                        .Where(node => node is ParameterSyntax { Type: { } type } && IsPublisher(type) ||
                                       node is GenericNameSyntax { Identifier.ValueText: "GetRequiredService" or "GetService", TypeArgumentList.Arguments: [var argument] } && IsPublisher(argument))
                        .Select(node => node.GetLocation().GetLineSpan().StartLinePosition.Line)
                        .Distinct()
                        .Order();
                    foreach (var i in taken)
                    {
                        card.Places.Add(new CardPlace { File = view.Relative(file), Line = i + 1, Quote = lines[i].Trim(), Was = lines[i].Trim() });
                    }
                }
            }
        }

        return card;
    }

    private static string? CalledName(InvocationExpressionSyntax call) => call.Expression switch
    {
        MemberAccessExpressionSyntax { Name: var name } => name.Identifier.ValueText,
        SimpleNameSyntax name => name.Identifier.ValueText,
        _ => null,
    };

    /// <summary>A file that names IPublishEndpoint or IBus: one bus's publisher.</summary>
    [GeneratedRegex(@"\bI(?:PublishEndpoint|Bus)\b")]
    private static partial Regex Publisher { get; }

    /// <summary>IPublishEndpoint or IBus, as written or qualified (MassTransit.IBus).</summary>
    private static bool IsPublisher(TypeSyntax type) => type switch
    {
        IdentifierNameSyntax name => name.Identifier.ValueText is "IPublishEndpoint" or "IBus",
        QualifiedNameSyntax qualified => IsPublisher(qualified.Right),
        AliasQualifiedNameSyntax alias => IsPublisher(alias.Name),
        _ => false,
    };

    /// <summary>An expression whose assembly is wherever the statement runs: the host's, once in its program.</summary>
    [GeneratedRegex(@"GetExecutingAssembly|GetEntryAssembly|GetCallingAssembly|typeof\s*\(")]
    private static partial Regex SelfAssembly { get; }

    /// <summary>
    /// A hosted service a shared project's method registers — every caller gets one — which the
    /// host and its modules each call: in one process it starts once per caller. The method itself
    /// is shared code, so the edit is made there: return at its start when what the hosted service
    /// runs is registered already, with what the method returns at its end.
    /// </summary>
    public static Card? SharedHostedOnce(ISolutionView view, string assembly, string method, List<string> services, string root)
    {
        foreach (var file in SourceTree.Files(root))
        {
            var text = Files.ReadAllText(file);
            if (!text.Contains(method, StringComparison.Ordinal))
            {
                continue;
            }

            var tree = CSharpSyntaxTree.ParseText(text);
            var declaration = tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>()
                .FirstOrDefault(candidate => candidate.Identifier.ValueText == method && candidate.Body is { Statements.Count: > 0 } && candidate.Modifiers.Any(modifier => modifier.ValueText == "static"));
            if (declaration is null || declaration.ParameterList.Parameters.Count == 0)
            {
                continue;
            }

            var body = declaration.Body!;
            var resolved = HostedServiceFactory.Match(body.ToString()) is { Success: true } hosted ? hosted.Groups[1].Value
                : AddHostedServiceCall.Match(body.ToString()) is { Success: true } added ? added.Groups[1].Value
                : null;
            if (resolved is null)
            {
                return null;
            }

            // AddHostedService<T>() registers IHostedService with T as its implementation: the
            // descriptor's ServiceType is IHostedService, never T (mgms' AccessListSubscriber). It is
            // TryAddEnumerable too, so T itself starts once; what a second call does again is the
            // method's other registrations.
            var byImplementation = !HostedServiceRegistration.IsMatch(body.ToString());
            var test = byImplementation ? $"ImplementationType == typeof({resolved})" : $"ServiceType == typeof({resolved})";

            // Guarded already: the first caller's registration serves the others.
            if (body.ToString().Contains(test, StringComparison.Ordinal) || body.ToString().Contains($"ServiceType == typeof({resolved})", StringComparison.Ordinal))
            {
                return null;
            }

            var parameter = declaration.ParameterList.Parameters[0];
            var collection = (parameter.Type?.ToString() ?? "").Contains("IServiceCollection", StringComparison.Ordinal) ? parameter.Identifier.ValueText : $"{parameter.Identifier.ValueText}.Services";
            var returned = body.Statements.OfType<ReturnStatementSyntax>().LastOrDefault()?.Expression?.ToString();
            if (declaration.ReturnType.ToString() != "void" && returned is null)
            {
                return null;
            }

            var first = body.Statements[0];
            var line = first.Line();
            var lines = Files.ReadAllLines(file);
            var quote = lines[line - 1].Trim();
            var indent = lines[line - 1][..(lines[line - 1].Length - lines[line - 1].TrimStart().Length)];
            var guard = $"if ({collection}.Any(d => d.{test}))\n{indent}{{\n{indent}    return{(returned is null ? "" : " " + returned)};\n{indent}}}\n{indent}";

            // mgms (round 4, 2.6): the guard decided for every module what the first caller passed — its
            // serviceName, its isGame — and AccessListSubscriber is registered only with two connection strings.
            var others = declaration.ParameterList.Parameters.Skip(1).Select(item => item.Identifier.ValueText).ToList();
            var firstDecides = others.Count == 0 ? string.Empty
                : $" What the method makes of its other parameters ({string.Join(", ", others)}) is the first caller's for every module: the others' values go unused in one host — where they must not, give the method's per-caller part a method of its own that each module calls.";
            var registration = body.DescendantNodes().OfType<InvocationExpressionSyntax>().FirstOrDefault(call => call.ToString().Contains(resolved, StringComparison.Ordinal));
            var condition = registration?.Ancestors().TakeWhile(node => node != body).OfType<IfStatementSyntax>().FirstOrDefault()?.Condition.ToString();
            var conditional = condition is null ? string.Empty
                : $" {resolved} is registered only when {condition}: where it is not, the guard does not return, and the method runs whole for each caller.";
            return new Card
            {
                Kind = "one-per-process",
                Key = $"one-per-process|{assembly}.{method}",
                Title = $"{method} starts a hosted service for each caller: {string.Join(", ", services)} each call it, and one process needs one",
                Why = byImplementation
                    ? $"{method} ({assembly}, shared code) registers the hosted service {resolved} and what it needs. Each of {string.Join(", ", services)} calls it once in its own process; in one host every module calls it. AddHostedService adds {resolved} once however often it is called, but the method's other registrations run again for each caller — a second authentication scheme of one name fails the start."
                    : $"{method} ({assembly}, shared code) registers a hosted service that runs {resolved}. Each of {string.Join(", ", services)} calls it once in its own process; in one host every module calls it, so the host starts it {services.Count} times — {services.Count} consumers of one queue, say.",
                Choice = $"The method returns at its start when {resolved} is registered already — the first caller's registration serves every module — with what it returns at its end. Every module's own subscriptions chained on the result still go to the one registration.{firstDecides}{conditional}",
                Services = [with(global::System.StringComparer.Ordinal), .. services],
                Places = [new CardPlace { File = view.Relative(file), Line = line, Quote = quote, Was = quote, Became = guard + quote }],
            };
        }

        return null;
    }

    private static string AssemblyOf(string file)
    {
        if (ProcessFacts.NearestProject(file) is not { } project)
        {
            return "?";
        }

        var match = AssemblyNameElement.Match(Files.ReadAllText(project));
        return match.Success ? match.Groups[1].Value : Path.GetFileNameWithoutExtension(project);
    }

    /// <summary>
    /// What convert left in a program that the inventory says adds the service's own — kept back
    /// only for its place (it shares a statement with what may not move, or comes after a contract
    /// that stays): the edit is to move it into the module, keeping the order of the two. The other statements convert leaves are the whole
    /// application's: a host makes its own; they are no card.
    /// </summary>
    public static List<Card> ConvertStatements(ConvertReport report)
    {
        var cards = new List<Card>();
        foreach (var service in report.Services.Where(service => service.Outcome is "converted" or "unchanged"))
        {
            var directory = Path.GetDirectoryName(Path.Combine(report.Root, service.Project))!;
            var program = Path.Combine(directory, "Program.cs");
            var module = SourceTree.Files(directory).FirstOrDefault(file => ProcessFacts.ModuleClassLine(Files.ReadAllText(file)) >= 0);
            if (!Files.Exists(program) || module is null || ConfigureServicesEnd(module) is not { } end)
            {
                continue;
            }

            var programLines = Files.ReadAllLines(program);
            var moduleLines = Files.ReadAllLines(module);
            foreach (var remaining in service.Remaining.Where(item => item.OwnKeptBack && !AppStatement.IsMatch(item.Statement)))
            {
                // The statement found by its text, near the line convert saw it at: markers taken out move lines.
                var reported = LineSuffix.Match(remaining.Place) is { Success: true } at ? int.Parse(at.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : 1;
                var flat = Whitespace.Replace(remaining.Statement, "");
                var line = Enumerable.Range(0, programLines.Length).Where(i => programLines[i].Trim().Length > 0 && flat.StartsWith(Whitespace.Replace(programLines[i], ""), StringComparison.Ordinal))
                    .OrderBy(i => Math.Abs(i + 1 - reported)).Select(i => i + 1).FirstOrDefault();
                if (line == 0)
                {
                    continue;
                }

                var quote = programLines[line - 1].Trim();
                var indent = new string(' ', moduleLines[end - 1].Length - moduleLines[end - 1].TrimStart().Length + 4);
                var relativeProgram = ProcessFacts.Relative(report.Root, program);
                var relativeModule = ProcessFacts.Relative(report.Root, module);
                cards.Add(new Card
                {
                    Kind = "convert-statement",
                    OwnersEdit = true,
                    Key = $"convert-statement|{service.Project}|{Whitespace.Replace(remaining.Statement, "")}",
                    Title = $"{service.Service ?? service.Project}'s program keeps a registration of its own",
                    Why = $"The inventory says '{remaining.Statement}' adds {service.Service ?? service.Project}'s own services, but convert left it in Program.cs: {remaining.Reason}. A host runs the module, not the service's program: in one host it is not made. Which of the two statements it is tied to comes first, convert cannot tell, so it does not move it.",
                    Choice = "Move it into the module: remove it from Program.cs and add it at the end of the module's ConfigureServices, just before the line quoted there (its closing brace). If what it is tied to has to run before it, move that too, in the program's order.",
                    Services = [with(global::System.StringComparer.Ordinal), service.Service ?? service.Project],
                    Places =
                    [
                        new CardPlace { File = relativeProgram, Line = line, Quote = quote, Was = remaining.Statement },
                        new CardPlace { File = relativeModule, Line = end, Quote = moduleLines[end - 1].Trim(), Was = moduleLines[end - 1].Trim(), Became = $"{indent}{remaining.Statement}\n{moduleLines[end - 1].Trim()}" },
                    ],
                });
            }
        }

        return cards;
    }

    [GeneratedRegex(@"^.*\.")]
    private static partial Regex Qualifier { get; }

    /// <summary>An implementation's library, as the collision names it: "factory lambda (Notification.Infrastructure)".</summary>
    [GeneratedRegex(@"\((?<library>[\w.]+)\)(?:\s*\[[^\]]*\])?\s*$")]
    private static partial Regex LibraryOf();

    [GeneratedRegex(@"using\s+Microsoft\.Extensions\.DependencyInjection\s*;")]
    private static partial Regex UsingDependencyInjection { get; }

    [GeneratedRegex(@"^\s*(private|protected|public|internal|readonly|static)\b")]
    private static partial Regex MemberDeclaration { get; }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace { get; }

    [GeneratedRegex(@"Assembly\.GetExecutingAssembly\(\)|typeof\([^)]*\)\.Assembly")]
    private static partial Regex AssemblyArgument { get; }

    [GeneratedRegex(@",\s*(Assembly\.GetExecutingAssembly\(\)|typeof\([^)]*\)\.Assembly)")]
    private static partial Regex TrailingAssemblyArgument { get; }

    [GeneratedRegex(@"AddSingleton<IHostedService>\([^;]*GetRequiredService<([\w.]+)>")]
    private static partial Regex HostedServiceFactory { get; }

    [GeneratedRegex(@"AddHostedService<([\w.]+)>")]
    private static partial Regex AddHostedServiceCall { get; }

    [GeneratedRegex(@"AddSingleton<IHostedService>\(")]
    private static partial Regex HostedServiceRegistration { get; }

    [GeneratedRegex(@"<AssemblyName>([^<]+)</AssemblyName>")]
    private static partial Regex AssemblyNameElement { get; }

    [GeneratedRegex(@"^\s*(await\s+)?app\b")]
    private static partial Regex AppStatement { get; }

    [GeneratedRegex(@":(\d+)$")]
    private static partial Regex LineSuffix { get; }
}
