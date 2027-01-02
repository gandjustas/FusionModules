using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FusionModules.Tool;

/// <summary>
/// Part of <see cref="Joiner"/>: step 5, what convert left in the services' programs into the host's —
/// registrations before its Build(), the pipeline before its Run, what follows Run after it — each
/// once; then the services' programs gone. What cannot move is a problem at its place.
/// </summary>
internal sealed partial class Joiner
{
    /// <summary>The usings join added to the host's program: the fix loop takes out those the program does not use.</summary>
    private readonly HashSet<string> addedUsings = new(StringComparer.Ordinal);

    /// <summary>The lines of the host's program that came from a service's, with where from: a build error there says so.</summary>
    private readonly SortedDictionary<int, (string Origin, string Into)> hostOrigins = [];

    /// <summary>The host's program's lines from a service's, with where from and where a build error's Do sends them.</summary>
    internal IReadOnlyDictionary<int, (string Origin, string Into)> HostOrigins => hostOrigins;

    /// <summary>One statement to move: its text as the host writes it, where it came from, and its section.</summary>
    private sealed record Moved(string Text, string Origin, string Normalized, string Into = "");

    /// <summary>
    /// A program's text as join reads it: a builder a method of the solution's makes, with that
    /// method's body in place of the call where that is mechanical (<see cref="OwnBuilder"/>), a note;
    /// a problem at the call where it is not, <paramref name="refused"/> set.
    /// </summary>
    private string OwnBuilderText(string program, out bool refused)
    {
        var inlined = OwnBuilder.Inline(Files.ReadAllText(program), () => SourceTree.Files(root, "*.cs"));
        refused = inlined.Refused is not null;
        if (inlined.Refused is { } why)
        {
            Problem("program", Relative(program), why.Why, "program", inlined.Line, doing: why.Do);
        }
        else if (inlined.Note is { } note)
        {
            Report.Notes.Add($"{Relative(program)}: {note}");
        }

        return inlined.Text;
    }

    /// <summary>
    /// A service's call that a method of the solution's, called by the host's program, makes itself:
    /// eShop's AddServiceDefaults calls AddBasicServiceDefaults first, which basket-api's and
    /// order-processor's programs called — in one host twice, a second health check "self", and join's
    /// own false join-health-check. It goes, a note says why.
    /// </summary>
    private void Covered(List<Moved> registrations, IReadOnlyList<string> hostTexts)
    {
        var bodies = OwnMethodCalls();
        if (bodies.Count == 0)
        {
            return;
        }

        var covering = new Dictionary<string, string>(StringComparer.Ordinal);
        void Cover(string by, string method, HashSet<string> visited)
        {
            if (!visited.Add(method) || !bodies.TryGetValue(method, out var calls))
            {
                return;
            }

            foreach (var (callee, arguments) in calls)
            {
                covering.TryAdd(callee + arguments, by);
                Cover(by, callee, visited);
            }
        }

        foreach (var text in hostTexts.Concat(registrations.Select(moved => moved.Text)))
        {
            if (Invoked(text) is { } call)
            {
                Cover(call.Name, call.Name, new HashSet<string>(StringComparer.Ordinal));
            }
        }

        registrations.RemoveAll(moved =>
        {
            if (Invoked(moved.Text) is not { } call || !covering.TryGetValue(call.Name + call.Arguments, out var by) || by == call.Name)
            {
                return false;
            }

            report.Steps.Add($"{moved.Origin}: {call.Name} — the host's {by} calls it already");
            return true;
        });
    }

    /// <summary>What a method of the solution's calls on its receiver, itself or through another of the solution's.</summary>
    private static HashSet<string> CallsOf(Dictionary<string, List<(string Name, string Arguments)>> bodies, string method, HashSet<string> visited)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        if (!visited.Add(method) || !bodies.TryGetValue(method, out var calls))
        {
            return names;
        }

        foreach (var (name, _) in calls)
        {
            names.Add(name);
            names.UnionWith(CallsOf(bodies, name, visited));
        }

        return names;
    }

    /// <summary>A statement that is one call on a name — `builder.AddBasicServiceDefaults();` —: its method and its arguments, whitespace out.</summary>
    private static (string Name, string Arguments)? Invoked(string text) =>
        SyntaxFactory.ParseStatement(text) is ExpressionStatementSyntax { Expression: InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax, Name: var name } } call }
            ? (name.Identifier.ValueText, Normalize(call.ArgumentList.ToString()))
            : null;

    /// <summary>
    /// The solution's extension methods, by name, each with the calls its body makes on its receiver —
    /// statements of their own, not under a condition —: what a call of it makes too.
    /// </summary>
    private Dictionary<string, List<(string Name, string Arguments)>> OwnMethodCalls()
    {
        var calls = new Dictionary<string, List<(string Name, string Arguments)>>(StringComparer.Ordinal);
        foreach (var method in Code.Extensions.SelectMany(named => named))
        {
            // `return builder.AddX();` and `=> builder.AddX();` call it as a statement does.
            var expressions = method.Method.Body?.Statements.Select(statement => statement switch
            {
                ExpressionStatementSyntax of => of.Expression,
                ReturnStatementSyntax of => of.Expression,
                _ => null,
            }) ?? [method.Method.ExpressionBody?.Expression];
            var list = calls.TryGetValue(method.Name, out var known) ? known : calls[method.Name] = [];
            list.AddRange(expressions.OfType<InvocationExpressionSyntax>()
                .Where(call => call.Expression is MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax target } && target.Identifier.ValueText == method.Receiver.Identifier.ValueText)
                .Select(call => (((MemberAccessExpressionSyntax)call.Expression).Name.Identifier.ValueText, Normalize(call.ArgumentList.ToString()))));
        }

        return calls;
    }

    /// <summary>
    /// What one process has once, said where a service's statement in the host's program sets it: a
    /// type's static state — MultiShop's JwtSecurityTokenHandler.DefaultInboundClaimTypeMap.Remove("sub")
    /// of Basket's, every module's JWTs' now —, and the default authentication scheme, the last
    /// AddAuthentication(scheme)'s of several.
    /// </summary>
    private void ProcessWide(List<StatementSyntax> host, List<Moved> moved, HashSet<string> locals, string hostProgram, IReadOnlyList<(HostInfo Host, ProjectInfo Project)> modules)
    {
        foreach (var statement in moved.Where(statement => !statement.Origin.StartsWith("join:", StringComparison.Ordinal)))
        {
            if (SyntaxFactory.ParseStatement(statement.Text) is ExpressionStatementSyntax { Expression: var expression } &&
                StaticState(expression, locals) is { } state)
            {
                report.Notes.Add($"{statement.Origin}: {state} is the process's — in the host, for every module's code, not its service's only ({statement.Text.Trim()})");
            }
        }

        // A rerun's schemes are the host's own statements: each at its line, not "at the host's program"
        // five times (ms-sample, MultiShop). And what the modules register themselves — the statements
        // join put into a module, a module's ConfigureServices — and the bodies of the solution's methods
        // these call: eShop's AddDefaultAuthentication (Bearer), WebApp's AddApplicationServices (cookies,
        // OIDC) and Identity's AddIdentity were three defaults in one host, and not a line.
        // In the order they run: the modules' registrations by their HostingStartup, when the builder is
        // made — before every statement of the host's program —, then the program's; a method's body where it is called.
        // eShop's line had Identity's AddIdentity after WebApp's AddApplicationServices, "challenged with
        // IdentityConstants.ApplicationScheme", where WebApp's DefaultChallengeScheme came last. And the modules a run
        // before joined register theirs too: simple-store's rerun lost Identity's AddIdentity and named Payment's Bearer.
        var texts = ModuleRegistrations([.. modules.Concat(joining).DistinctBy(module => module.Project.Path, StringComparer.OrdinalIgnoreCase)])
            .Concat(host.Select(statement => (Text: statement.ToString(), Origin: $"{Relative(hostProgram)}:{statement.Line().ToString(CultureInfo.InvariantCulture)}")))
            .Concat(moved.Select(statement => (statement.Text, statement.Origin))).ToList();
        texts = [.. texts.SelectMany(item => (IEnumerable<(string Text, string Origin)>)[item, .. OwnBodies([item], deep: true)]).DistinctBy(PlaceOf, StringComparer.Ordinal)];
        var schemes = texts.Select(item => (item.Origin, Scheme: DefaultScheme().Match(item.Text)))
            .Where(item => item.Scheme.Success).ToList();

        // Two branches of one if/else are one call — one of them runs (arcade's StartupExtension.cs:82 and :146, "the last
        // of 2 AddAuthentication calls"): the later stands for both, and the line names the other.
        var branches = new List<string>();
        for (var i = schemes.Count - 2; i >= 0; i--)
        {
            if (schemes.Skip(i + 1).Any(later => Alternatives(schemes[i].Origin, later.Origin)))
            {
                branches.Add($"{schemes[i].Scheme.Groups["scheme"].Value.Trim()} at {schemes[i].Origin}");
                schemes.RemoveAt(i);
            }
        }

        var branchesSaid = branches.Count > 0 ? $" — with {string.Join(", ", branches)}, the other branch of one if/else" : string.Empty;
        var identities = texts.Where(item => IdentityDefaults().IsMatch(item.Text)).ToList();
        var bare = texts.Where(item => BareAuthentication().IsMatch(item.Text)).ToList();
        if (schemes.Count + identities.Count + bare.Count > 1)
        {
            // DefaultAuthenticateScheme and DefaultChallengeScheme come before DefaultScheme, the last set of
            // each (simple-store: Identity's set both — the line named Payment's DefaultScheme).
            // AddIdentity<,> sets both to Identity.Application.
            var withOptions = texts.Select(item => IdentityDefaults().IsMatch(item.Text)
                ? (Text: "DefaultAuthenticateScheme = IdentityConstants.ApplicationScheme; DefaultChallengeScheme = IdentityConstants.ApplicationScheme;", item.Origin)
                : item).ToList();
            string? Last(string option) => withOptions.Select(item => Regex.Matches(item.Text, $@"\b{option}\s*=\s*(?<scheme>[^;,}}\r\n]+)").LastOrDefault() is { } match ? $"{match.Groups["scheme"].Value.Trim()} ({option} at {item.Origin})" : null)
                .LastOrDefault(found => found is not null);
            var authenticate = Last("DefaultAuthenticateScheme");
            var challenge = Last("DefaultChallengeScheme");
            if (identities.Count == 0 && bare.Count == 0)
            {
                var last = schemes[^1].Scheme.Groups["scheme"].Value.Trim();
                report.Notes.Add($"the default authentication scheme is {last}, the last of {schemes.Count.ToString(CultureInfo.InvariantCulture)} AddAuthentication calls ({string.Join(", ", schemes.Select(item => $"{item.Scheme.Groups["scheme"].Value.Trim()} at {item.Origin}"))}{branchesSaid}): an endpoint that names no scheme " +
                                 (authenticate is null && challenge is null
                                     ? "authenticates with it"
                                     : $"authenticates with {authenticate ?? last} and is challenged with {challenge ?? last} — those options come before the default scheme"));
            }
            else
            {
                var defaultScheme = schemes.Count > 0 ? schemes[^1].Scheme.Groups["scheme"].Value.Trim() : null;
                var owners = schemes.Select(item => (item.Origin, Said: $"{item.Scheme.Groups["scheme"].Value.Trim()} at {item.Origin}"))
                    .Concat(identities.Select(item => (item.Origin, Said: $"Identity.Application by AddIdentity at {item.Origin}")))
                    .Concat(bare.Select(item => (item.Origin, Said: $"its service's one scheme by AddAuthentication() at {item.Origin}")))
                    .OrderBy(item => texts.FindIndex(text => text.Origin == item.Origin)).Select(item => item.Said);
                report.Notes.Add($"{(schemes.Count + identities.Count + bare.Count).ToString(CultureInfo.InvariantCulture)} registrations make a default authentication scheme, each its service's ({string.Join("; ", owners)}): one host has one default for every module — an endpoint that names no scheme (RequireAuthorization(), [Authorize]) " +
                                 (authenticate is null && challenge is null && defaultScheme is null
                                     ? "has none: with more than one scheme in the process, AddAuthentication() makes none the default"
                                     : $"authenticates with {authenticate ?? defaultScheme ?? "none"} and is challenged with {challenge ?? defaultScheme ?? "none"}") +
                                 ", not with its service's: where a module's endpoints need their own, they name it (AuthenticationSchemes)");
            }
        }

        schemeTexts = texts;
    }

    /// <summary>The registrations ProcessWide read, in their order: the default scheme's markers, once the host's program is written.</summary>
    private List<(string Text, string Origin)> schemeTexts = [];

    /// <summary>
    /// The host's default scheme against each module's service's: where they differ, the module's endpoints that name no
    /// scheme ([Authorize], RequireAuthorization()) authenticate in the host with another — eShop's Basket gRPC,
    /// Ordering.API/Module.cs:21 under WebApp's cookies. A marker at the host's registration
    /// that decides it, naming those endpoints; a policy scheme of the host's own code forwards per request and is the
    /// host's decision — a line, no marker.
    /// </summary>
    private void DefaultSchemeMarkers(List<(string Text, string Origin)> texts, List<Moved> moved, string hostProgram, IReadOnlyList<(HostInfo Host, ProjectInfo Project)> modules)
    {
        var host = EffectiveScheme(texts);
        if (host.Scheme is null)
        {
            return;
        }

        // Where the host makes it, as its text says: a statement of a program join deletes is the line it wrote in the host's
        // — a later run reads it there ("BetaCookies (Beta/Program.cs:4)" was "(Host/Program.cs:8)" a run after).
        // Its line there as written, not as now: the fix loop takes out the usings join added and the host does not use, and the
        // markers go in above — simple-store: every place 24 lines down, the line of the next service's statement.
        // A place of the host's own program is one too: on a rerun, the marker above it moves it down.
        string InHost(string origin) => moved.Any(item => item.Origin == origin) && hostOrigins.Any(item => item.Value.Origin == origin)
            ? HostPlaceToken(origin)
            : origin.StartsWith(Relative(hostProgram) + ":", StringComparison.OrdinalIgnoreCase) && int.TryParse(origin[(origin.LastIndexOf(':') + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var line)
                ? Markers.LineToken(Relative(hostProgram), line)
                : origin;

        // A policy scheme of the host's own code chooses each request's scheme: which one a module's requests get, join
        // does not read. It is compared as any other default (eShop: under the host's policy, Identity.API's [Authorize]
        // and its user were the storefront's cookies' — exit 0, silent).
        var hostDirectory = Path.GetDirectoryName(hostProgram)!;
        bool MakesPolicy(string directory) => Regex.IsMatch(string.Concat(SourceTree.Files(directory, "*.cs").Select(Files.ReadAllText)), $@"\.AddPolicyScheme\(\s*{Regex.Escape(host.Raw!)}\s*,");

        // Written into a module after the join, it is the host's decision at the wrong place: the marker stands at the module's AddIdentity,
        // and a local model made eShop's policy schemes there. join did not know them, and the same four markers came back. A policy the
        // service had before the join is its own, and decides nothing for the other modules.
        var inModule = MakesPolicy(hostDirectory) ? null : modules.Concat(joining)
            .Where(module => !HadPolicyScheme(module.Host))
            .Select(module => (module.Host.Service, Directory: Path.GetDirectoryName(Path.Combine(root, module.Project.Path))!))
            .Where(module => MakesPolicy(module.Directory)).Select(module => ((string Service, string Directory)?)module).FirstOrDefault();
        var policyDirectory = inModule?.Directory ?? hostDirectory;
        var policy = inModule is not null || MakesPolicy(hostDirectory);
        if (inModule is { } misplaced)
        {
            report.Notes.Add($"{InHost(host.Origin!)}: the policy scheme {host.Scheme}, which chooses the scheme of every module's requests, is made in {misplaced.Service}'s module — the decision is the host's: move it, with where it is made the default, into {Relative(hostDirectory)}");
        }

        // The schemes the policy forwards to, as its code names them — its selector, and the host's methods the selector calls.
        // A module's own among them is the owner's decision for that module's requests: eShop's redo forwarded a bearer token,
        // /api and gRPC to Bearer, Identity's pages to Identity.Application, the rest to the storefront's cookie — and join wrote
        // its four markers again on the next run.
        var byHeaderAlone = false;
        var forwards = policy ? PolicyForwards(policyDirectory, host.Raw!, out byHeaderAlone) : new HashSet<string>(StringComparer.Ordinal);

        // The host's own code, where it registered a default of its own (eShop's WebApp: WebAppCookies, its pages' [Authorize]
        // and the storefront's GetTokenAsync("access_token") of the default scheme — under AddIdentity's Identity.Application in
        // one host, silent): compared as a module's service is.
        var hostOwn = new List<(string Text, string Origin)>();
        if (Files.Exists(hostProgram))
        {
            var hostTree = CSharpSyntaxTree.ParseText(Files.ReadAllText(hostProgram)).GetCompilationUnitRoot();
            hostOwn = [.. hostTree.Members.OfType<GlobalStatementSyntax>().Where(global => !moved.Any(item => item.Text.Trim() == global.Statement.ToString().Trim()))
                .Select(global => (Text: global.Statement.ToString(), Origin: $"{Relative(hostProgram)}:{global.Statement.Line().ToString(CultureInfo.InvariantCulture)}"))];
            hostOwn = [.. hostOwn.SelectMany(item => (IEnumerable<(string Text, string Origin)>)[item, .. OwnBodies([item], deep: true)]).DistinctBy(PlaceOf, StringComparer.Ordinal)];
        }

        var hostDirectoryPrefix = Relative(hostDirectory).TrimEnd('/') + "/";
        // Every module the host has, those a run before joined too: eShop's rerun compared the host's own code only — after
        // "DefaultAuthenticateScheme = WebAppCookies" in the host, Identity.API's [Authorize] under the storefront's cookies, exit 0.
        var compared = modules.Concat(joining).DistinctBy(module => module.Project.Path, StringComparer.OrdinalIgnoreCase)
            .Select(module => (Service: module.Host.Service, Directory: Path.GetDirectoryName(Path.Combine(root, module.Project.Path))!, Own: (List<(string Text, string Origin)>?)null, Files: (IEnumerable<string>)[], Host: (HostInfo?)module.Host))
            .Append((Service: Path.GetFileName(hostDirectory) + " (the host's own code)", Directory: hostDirectory, Own: hostOwn,
                     Files: hostOwn.Where(item => !item.Origin.StartsWith(hostDirectoryPrefix, StringComparison.OrdinalIgnoreCase)).Select(item => Path.Combine(root, item.Origin[..item.Origin.LastIndexOf(':')])).Distinct(StringComparer.OrdinalIgnoreCase), Host: (HostInfo?)null))
            .ToList();
        var untold = new List<string>();
        foreach (var (serviceName, directory, given, beyond, serviceHost) in compared)
        {
            var runtime = serviceHost?.Runtime;
            var prefix = Relative(directory).TrimEnd('/') + "/";
            // The service's program as join read it, each statement: one that another program had too is one statement of the
            // host's, at the other's origin — eShop's Basket and Webhooks AddDefaultAuthentication, Ordering's.
            var program = Path.GetFullPath(Path.Combine(directory, "Program.cs"));
            var programOwn = programTexts.TryGetValue(program, out var programText)
                ? CSharpSyntaxTree.ParseText(programText).GetCompilationUnitRoot().Members.OfType<GlobalStatementSyntax>()
                    .Select(global => (Text: global.Statement.ToString(), Origin: $"{Relative(program)}:{global.Statement.Line().ToString(CultureInfo.InvariantCulture)}")).ToList()
                : [.. moved.Where(item => item.Origin.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).Select(item => (item.Text, item.Origin))];
            var own = given ?? [.. ModuleRegistrations([.. modules.Concat(joining).Where(module => Path.GetDirectoryName(Path.Combine(root, module.Project.Path)) == directory).DistinctBy(module => module.Project.Path, StringComparer.OrdinalIgnoreCase)]).Concat(programOwn)];
            if (given is null)
            {
                own = [.. own.SelectMany(item => (IEnumerable<(string Text, string Origin)>)[item, .. OwnBodies([item], deep: true)]).DistinctBy(PlaceOf, StringComparer.Ordinal)];
            }

            // The host's policy, made in this module, is not what its service authenticated with.
            var service = EffectiveScheme(serviceHost is not null && inModule?.Service == serviceName ? [.. own.Where(item => !item.Text.Contains(host.Raw!, StringComparison.Ordinal))] : own);

            // Its place as the host has it: a statement of the program join deletes is the line it wrote in the host's; kept
            // in the baseline for a later run, which reads the service's program no more (eShop's rerun: "its service
            // as convert's inventory read it" for AuthenticationExtensions.cs:33, each marker's text rewritten).
            if (service.Origin is { } origin)
            {
                service = (service.Scheme, service.Raw, InHost(origin));
            }

            // Never a place in a program join deletes (eShop's identity-api: AddIdentity at its Program.cs:7, which convert had
            // moved into its module already): a later run would name a file that is not there.
            if (serviceHost is not null && service is { Scheme: not null, Origin: { } kept } &&
                !programTexts.ContainsKey(Path.GetFullPath(Path.Combine(root, kept.LastIndexOf(':') is var colon and > 0 ? kept[..colon] : kept))))
            {
                serviceHost.DefaultSchemeOrigin = service.Origin;
            }

            // A module a run before joined: its program is gone, and what made its default with it (eShop's Basket,
            // AddDefaultAuthentication in its program, now the host's). Its service's default as the probe read it, at the
            // place the run that joined it found it.
            if (service.Scheme is null && runtime is not null &&
                (runtime.DefaultAuthenticateScheme ?? (runtime.AuthenticationSchemes is [var only] ? only[..only.LastIndexOf(" (", StringComparison.Ordinal)] : null)) is { Length: > 0 } recorded)
            {
                service = (recorded, $"\"{recorded}\"", serviceHost?.DefaultSchemeOrigin ?? "its service as convert's inventory read it");
            }

            if (service.Scheme is null || service.Scheme == host.Scheme)
            {
                // Right only while the host's default is this one, and the markers of the others ask to change it.
                if (service.Scheme is not null && IdentityServerWithoutScheme(SourceTree.Files(directory, "*.cs").Where(file => !InTests(file) && Files.Exists(file)).SelectMany(LinesOf)) is { } signsIn)
                {
                    untold.Add($"When you change the host's default scheme, set options.Authentication.CookieAuthenticationScheme = {service.Raw} in AddIdentityServer's options ({Relative(signsIn.File)}:{signsIn.Line.ToString(CultureInfo.InvariantCulture)}) too: " +
                               $"{serviceName}'s IdentityServer takes its login page from the default scheme's cookie, and a policy scheme has none.");
                }

                continue;
            }

            // What names no scheme: [Authorize], RequireAuthorization(), the code that reads the request's user — eShop's
            // Basket gRPC, without [Authorize], read HttpContext.User — and a token of the default scheme (GetTokenAsync("access_token")).
            var lines = SourceTree.Files(directory, "*.cs").Concat(SourceTree.Files(directory, "*.razor")).Concat(beyond)
                .Where(file => !InTests(file) && Files.Exists(file))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .SelectMany(LinesOf).ToList();

            // IdentityServer takes its login page from the cookie options of the scheme it considers its own, the default one unless it is
            // told: under eShop's policy scheme, which has no cookie, /connect/authorize threw, and no test of one module saw it.
            if (IdentityServerWithoutScheme(lines) is { } server)
            {
                LeftOut.Add(new Card
                {
                    Kind = Markers.JoinKind + "identity-server-scheme",
                    Key = $"{Markers.JoinKind}identity-server-scheme|{serviceName}",
                    Title = $"IdentityServer of {serviceName} signs users in with the default scheme, which is {host.Scheme} in the host ({InHost(host.Origin!)}) and was {service.Scheme} in its service",
                    Why = "IdentityServer reads the user, and the address of the login page, from the cookie of the default scheme unless its options name another: with the host's default, /connect/authorize fails, or asks for another sign-in.",
                    Choice = $"Name the scheme in AddIdentityServer's options: options.Authentication.CookieAuthenticationScheme = {service.Raw}; then run join again.",
                    OwnersEdit = true,
                    Services = [with(global::System.StringComparer.Ordinal), serviceName],
                    Places = [new CardPlace { File = Relative(server.File), Line = server.Line, Quote = server.Text }],
                });
            }

            // The user read where no endpoint names a scheme: by the default's — where they name theirs, the user is theirs (MultiShop, ms-sample).
            var namesSchemes = lines.Any(place => place.Text.Contains("AuthenticationSchemes", StringComparison.Ordinal));
            var relying = lines
                .Where(place => !place.Text.Contains("AuthenticationSchemes", StringComparison.Ordinal) &&
                                (Regex.IsMatch(place.Text, @"\[Authorize(?:\(|\])") || place.Text.Contains(".RequireAuthorization(", StringComparison.Ordinal) ||
                                 (!namesSchemes && Regex.IsMatch(place.Text, @"HttpContext(?:\(\))?\??\.User\b")) || Regex.IsMatch(place.Text, @"\.GetTokenAsync\(\s*""[^""]*""\s*\)")))
                .Select(place => new CardPlace { File = Relative(place.File), Line = place.Line, Quote = place.Text }).ToList();
            if (relying.Count == 0)
            {
                continue;
            }

            // By the header alone a request without a token is the host's — the pilot on eShop: /api/orders answered with the storefront's
            // login page, not 401, and let the storefront's cookie in; every test passed.
            var byHeader = byHeaderAlone && service.Scheme == "Bearer" && forwards.Contains(service.Scheme);
            if (forwards.Contains(service.Scheme) && !byHeader)
            {
                report.Notes.Add($"{serviceName}'s default scheme was {service.Scheme} ({service.Origin}); the host's is the policy scheme {host.Scheme} ({InHost(host.Origin!)}), which forwards to {service.Scheme} — which of {serviceName}'s requests get it is the policy's, the owner's decision");
                continue;
            }

            var module = (Host: new HostInfo { Service = serviceName }, Project: (ProjectInfo?)null);

            var (file, line) = host.Origin!.LastIndexOf(':') is var at and > 0 && int.TryParse(host.Origin[(at + 1)..], CultureInfo.InvariantCulture, out var number) ? (host.Origin[..at], number) : (host.Origin, 0);
            // A statement join moves into the host's program stands there — the service's program is not where the host
            // gets it; a method's body or the host's own code stands where it is.
            var hostLines = Files.Exists(hostProgram) ? Files.ReadAllLines(hostProgram) : [];
            var movedHere = moved.Any(item => item.Origin == host.Origin) ? Array.FindIndex(hostLines, candidate => candidate.Contains("AddAuthentication", StringComparison.Ordinal) && candidate.Contains(host.Raw!, StringComparison.Ordinal)) : -1;
            const string ByHeader = "by the header, a request without a token gets the host's login page in place of 401, and a browser signed in to the host is let in by its cookie.";
            const string GrpcPath = "A gRPC call's path is the package and the service of the .proto, /package.Service/Method. ";
            var at0 = movedHere >= 0
                ? new CardPlace { File = Relative(hostProgram), Line = movedHere + 1, Quote = hostLines[movedHere].Trim() }
                : Files.Exists(Path.Combine(root, file)) && line > 0
                ? new CardPlace { File = file, Line = line, Quote = Files.ReadAllLines(Path.Combine(root, file)).ElementAtOrDefault(line - 1)?.Trim() ?? string.Empty }
                : HostProgramPlace(hostProgram);
            LeftOut.Add(new Card
            {
                Kind = Markers.JoinKind + "default-scheme",
                Key = $"{Markers.JoinKind}default-scheme|{module.Host.Service}",
                Title = byHeader
                    ? $"The host's policy scheme {host.Scheme} ({InHost(host.Origin!)}) chooses {service.Scheme} by the Authorization header alone: a request to {module.Host.Service} without a token gets another scheme, and its service answered it with 401"
                    : $"The host's default authentication scheme is {host.Scheme} ({InHost(host.Origin!)}){(policy ? ", a policy scheme that chooses each request's" : string.Empty)}, {module.Host.Service}'s was {service.Scheme} ({service.Origin}): its endpoints that name no scheme authenticate with {(policy ? $"the scheme {host.Scheme} chooses" : host.Scheme)} in the host",
                Why = $"One host has one default scheme for every module; {relying.Count.ToString(CultureInfo.InvariantCulture)} of {module.Host.Service}'s places name none — endpoints, code that reads the request's user or a token of the default scheme — ({string.Join("; ", relying.Take(3).Select(place => $"{place.File}:{place.Line.ToString(CultureInfo.InvariantCulture)}"))}{(relying.Count > 3 ? "; …" : string.Empty)}), and a request its service accepted with {service.Scheme} the host challenges, its user and its tokens {host.Scheme}'s.",
                // The second migration: the eShop owner named Bearer on each API's endpoints, as this choice alone said, and an endpoint
                // that names a scheme authenticates again — the functional tests' test user was replaced, 13 tests got 401. The
                // host's policy schemes did it, and join reads them as forwarding.
                Choice = byHeader
                    ? $"Make the policy choose {service.Scheme} for {module.Host.Service}'s requests by their path, with a token or without, and so the policy of DefaultChallengeScheme; then run join again. Now, {ByHeader} {GrpcPath}".TrimEnd()
                    : $"Make {module.Host.Service}'s places listed below authenticate with {service.Scheme}, as in its service; then run join again. " +
                         $"Where several modules' requests need several schemes, rather make the host's DefaultAuthenticateScheme and DefaultChallengeScheme policy schemes (AddPolicyScheme with a ForwardDefaultSelector), in the host's own code ({Relative(hostProgram)} or a method it calls, not in a module), that forward {module.Host.Service}'s requests to {service.Scheme}: join reads them as forwarding. " +
                         // A local model forwarded eShop's basket by a path it guessed, /Basket.Basket for /BasketApi.Basket: every call was anonymous.
                         (service.Scheme == "Bearer" ? $"Tell its requests by their path, not by the Authorization header: {ByHeader} {GrpcPath}" : string.Empty) +
                         $"An endpoint that names {service.Scheme} authenticates the request again with it, and the user something else set on the request (a test host's authentication handler) is replaced.",
                OwnersEdit = true,
                Services = [with(global::System.StringComparer.Ordinal), module.Host.Service],
                Places = [at0, .. relying],
            });
        }

        // Said where the default is changed, not by the next run's marker alone: a local model made eShop's policy schemes by these markers,
        // did not run join again, and nobody could sign in — every test passed.
        foreach (var card in untold.Count == 0 ? [] : LeftOut.Where(card => card.Kind == Markers.JoinKind + "default-scheme"))
        {
            card.Choice = $"{card.Choice} {string.Join(" ", untold)}";
        }
    }

    /// <summary>The lines of a file that are not a comment.</summary>
    private static IEnumerable<(string File, int Line, string Text)> LinesOf(string file) =>
        Files.ReadAllLines(file).Select((line, index) => (File: file, Line: index + 1, Text: line.Trim())).Where(place => !place.Text.StartsWith("//", StringComparison.Ordinal));

    /// <summary>Where these lines add IdentityServer, when none of them names the cookie scheme it signs users in with; else null.</summary>
    private static (string File, int Line, string Text)? IdentityServerWithoutScheme(IEnumerable<(string File, int Line, string Text)> lines)
    {
        (string File, int Line, string Text)? server = null;
        foreach (var place in lines)
        {
            if (Regex.IsMatch(place.Text, @"\bCookieAuthenticationScheme\s*=(?!=)"))
            {
                return null;
            }

            server ??= place.Text.Contains(".AddIdentityServer(", StringComparison.Ordinal) ? place : null;
        }

        return server;
    }

    /// <summary>Whether the service composed a policy scheme of its own before the join.</summary>
    private static bool HadPolicyScheme(HostInfo host) =>
        host.Runtime?.AuthenticationSchemes?.Any(scheme => scheme.Contains("PolicySchemeHandler", StringComparison.Ordinal)) == true;

    /// <summary>
    /// The schemes a policy scheme of the host's code forwards to, by name: the string literals and the scheme constants
    /// (CookieAuthenticationDefaults.AuthenticationScheme is Cookies) of its AddPolicyScheme call, and of the bodies of the
    /// host's own methods it calls, two levels down (eShop's ForwardDefaultSelector = context => SchemeOf(context, …)). A constant of
    /// the host's own, by its simple name, is what it is set to.
    /// </summary>
    private static HashSet<string> PolicyForwards(string hostDirectory, string raw, out bool byHeaderAlone)
    {
        var (byHeader, byEndpoint) = (false, false);
        var forwards = new HashSet<string>(StringComparer.Ordinal);
        var roots = SourceTree.Files(hostDirectory, "*.cs").Where(Files.Exists).Select(file => CSharpSyntaxTree.ParseText(Files.ReadAllText(file)).GetRoot()).ToList();
        var methods = roots.SelectMany(root => root.DescendantNodes().OfType<MethodDeclarationSyntax>()).ToLookup(method => method.Identifier.ValueText, StringComparer.Ordinal);
        var constants = roots.SelectMany(root => root.DescendantNodes().OfType<FieldDeclarationSyntax>())
            .Where(field => field.Modifiers.Any(SyntaxKind.ConstKeyword) || (field.Modifiers.Any(SyntaxKind.StaticKeyword) && field.Modifiers.Any(SyntaxKind.ReadOnlyKeyword)))
            .SelectMany(field => field.Declaration.Variables).Where(variable => variable.Initializer is not null)
            .ToLookup(variable => variable.Identifier.ValueText, variable => SchemeName(variable.Initializer!.Value.ToString()), StringComparer.Ordinal);
        var read = new List<SyntaxNode>(roots.SelectMany(root => root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            .Where(call => call.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "AddPolicyScheme" } &&
                           call.ArgumentList.Arguments.FirstOrDefault()?.ToString().Trim() == raw.Trim()));
        for (var level = 0; level < 3 && read.Count > 0; level++)
        {
            var next = new List<SyntaxNode>();
            foreach (var node in read)
            {
                var names = node.DescendantNodes().OfType<IdentifierNameSyntax>().Select(name => name.Identifier.ValueText).ToHashSet(StringComparer.Ordinal);
                byHeader |= names.Contains("Headers");
                byEndpoint |= names.Overlaps(RequestPlace);
                foreach (var literal in node.DescendantNodes().OfType<LiteralExpressionSyntax>().Where(literal => literal.IsKind(SyntaxKind.StringLiteralExpression)))
                {
                    forwards.Add(literal.Token.ValueText);
                }

                foreach (var constant in node.DescendantNodes().OfType<MemberAccessExpressionSyntax>())
                {
                    forwards.Add(SchemeName(constant.ToString()));
                }

                forwards.UnionWith(node.DescendantNodes().OfType<IdentifierNameSyntax>().SelectMany(name => constants[name.Identifier.ValueText]));

                next.AddRange(node.DescendantNodes().OfType<InvocationExpressionSyntax>()
                    .Select(call => call.Expression switch { IdentifierNameSyntax name => name.Identifier.ValueText, MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText, _ => null })
                    .OfType<string>().SelectMany(name => methods[name]).Where(method => !read.Contains(method)));
            }

            read = next;
        }

        // The policy's own name is an argument of its AddPolicyScheme, not a scheme it forwards to.
        forwards.Remove(SchemeName(raw));
        forwards.ExceptWith(constants[raw.Trim().Split('.')[^1]]);
        byHeaderAlone = byHeader && !byEndpoint;
        return forwards;
    }

    /// <summary>What of a request or its endpoint tells which module it is to.</summary>
    private static readonly string[] RequestPlace = ["Path", "PathBase", "Host", "GetEndpoint", "ContentType", "RouteValues", "LocalPort", "Port"];

    /// <summary>
    /// The scheme an endpoint that names none authenticates with, of these registrations in their order: the last
    /// DefaultAuthenticateScheme, else the last default (AddAuthentication(scheme), DefaultScheme, AddIdentity's
    /// Identity.Application); by its name, constants as the handlers' (JwtBearerDefaults… is Bearer).
    /// </summary>
    private static (string? Scheme, string? Raw, string? Origin) EffectiveScheme(List<(string Text, string Origin)> texts)
    {
        (string? Raw, string? Origin) authenticate = default, scheme = default, one = default;
        var handlers = 0;
        foreach (var (text, origin) in texts)
        {
            // AddAuthentication() and one handler: the service's one scheme is its default — eShop's AddDefaultAuthentication,
            // AddAuthentication().AddJwtBearer(…), was no scheme at all, and its modules were never compared.
            foreach (Match handler in OneHandler().Matches(text))
            {
                handlers++;
                one = (handler.Groups["name"].Success ? handler.Groups["name"].Value : handler.Groups["kind"].Value switch
                {
                    "JwtBearer" => "JwtBearerDefaults.AuthenticationScheme",
                    "Cookie" => "CookieAuthenticationDefaults.AuthenticationScheme",
                    _ => "OpenIdConnectDefaults.AuthenticationScheme",
                }, origin);
            }

            if (IdentityDefaults().IsMatch(text))
            {
                authenticate = ("IdentityConstants.ApplicationScheme", origin);
            }

            if (DefaultScheme().Match(text) is { Success: true } match)
            {
                scheme = (match.Groups["scheme"].Value.Trim(), origin);
            }

            if (Regex.Matches(text, @"\bDefaultAuthenticateScheme\s*=\s*(?<scheme>[^;,}()\r\n]+(?:\([^()]*\))?)").LastOrDefault() is { } explicitly)
            {
                authenticate = (explicitly.Groups["scheme"].Value.Trim(), origin);
            }
        }

        var (raw, from) = authenticate.Raw is not null ? authenticate : scheme.Raw is not null ? scheme : handlers == 1 ? one : default;
        return raw is null ? (null, null, null) : (SchemeName(raw), raw, from);
    }

    /// <summary>A handler of AddAuthentication(): AddJwtBearer, AddCookie, AddOpenIdConnect, with its scheme's name where it gives one.</summary>
    [GeneratedRegex(@"\.Add(?<kind>JwtBearer|Cookie|OpenIdConnect)\(\s*(?:""(?<name>[^""]+)"")?")]
    private static partial Regex OneHandler();

    private static string SchemeName(string raw) => raw.Trim() switch
    {
        "JwtBearerDefaults.AuthenticationScheme" => "Bearer",
        "CookieAuthenticationDefaults.AuthenticationScheme" => "Cookies",
        "OpenIdConnectDefaults.AuthenticationScheme" => "OpenIdConnect",
        "IdentityConstants.ApplicationScheme" => "Identity.Application",
        var other => other.Trim('"'),
    };

    /// <summary>
    /// A middleware or a mapping the host's program makes twice — once in a method of the solution's that one program's
    /// statement calls, once as another program's own statement —: arcade's UseArcadeGameDefaults runs UseCors, UseSwagger,
    /// MapControllerRoute("default"), and admin's and promo's programs ran the same beside it; and two ConfigureResource of
    /// AddOpenTelemetry, each its service's name. In the host each runs twice, and join said nothing. A line each.
    /// </summary>
    private void TwiceInThePipeline(List<StatementSyntax> host, List<Moved> pipeline, List<Moved> registrations, string hostProgram, List<(string Text, string Origin)> configures)
    {
        static IEnumerable<string> Names(string text, Func<string, bool> take) =>
            SyntaxFactory.ParseStatement(text).DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>()
                .Where(call => !call.Ancestors().Any(node => node is ArgumentSyntax or LambdaExpressionSyntax))
                .Select(call => call.Expression is MemberAccessExpressionSyntax access ? access.Name.Identifier.ValueText : null)
                .OfType<string>().Where(take);

        var hostTexts = host.Select(statement => (Text: statement.ToString(), Origin: $"{Relative(hostProgram)}:{statement.Line().ToString(CultureInfo.InvariantCulture)}")).ToList();
        // A module's Configure runs in the host's pipeline too, at UseModuleRouting(): run-aspnetcore's UseApiServices, moved there by
        // hand, ran UseHealthChecks("/health") beside the host program's — a line on the run before the move, none after.
        var inModules = configures.Select(item => item.Origin).ToHashSet(StringComparer.Ordinal);
        foreach (var (items, take, needsBody) in new (List<(string Text, string Origin)> Items, Func<string, bool> Take, bool NeedsBody)[]
                 {
                     ([.. hostTexts, .. pipeline.Select(item => (item.Text, item.Origin)), .. configures], name => Regex.IsMatch(name, "^(Use|Map)[A-Z]") && name != "UseModuleRouting", true),
                     ([.. hostTexts, .. registrations.Select(item => (item.Text, item.Origin))], name => name == "ConfigureResource", false),
                 })
        {
            var direct = items.SelectMany(item => Names(item.Text, take).Select(name => (Name: name, item.Origin, Via: (string?)null, item.Text))).ToList();
            var viaBodies = items.SelectMany(item => OwnBodies([item]).Where(body => !OffForTheCall(body.Origin, item.Text))
                .SelectMany(body => Names(body.Text, take).Select(name => (Name: name, Origin: item.Origin, Via: (string?)body.Origin, body.Text)))).ToList();
            foreach (var group in direct.Concat(viaBodies).GroupBy(found => found.Name, StringComparer.Ordinal))
            {
                // Two programs' own UseCors are one statement of the host's already; a body's beside a statement is what is unseen.
                // So are two different statements of a middleware in the host's program: on a later run, what the first saw
                // through a body is the host's own — run-aspnetcore's two UseExceptionHandler, a line on 03 and none on 04–06.
                // A mapping or a branch (MapGet, UseWhen) is many by design.
                var places = group.DistinctBy(found => found.Origin, StringComparer.Ordinal).ToList();
                var manyByDesign = group.Key.StartsWith("Map", StringComparison.Ordinal) || group.Key is "UseWhen" or "UseMiddleware" or "UseEndpoints";
                var twoOwn = group.Key.StartsWith("Use", StringComparison.Ordinal) && !manyByDesign &&
                             places.Select(found => Normalize(found.Text)).Distinct(StringComparer.Ordinal).Count() > 1;
                // simple-store: each module's own app.UseEndpoints(e => e.Map<X>Endpoints()), which convert writes in its
                // Configure, was "UseEndpoints runs twice … keep one" — six modules' endpoints, not one thing twice.
                // eShop: MapGet, MapPut, MapPost, MapDelete of Catalog's, Ordering's and Webhooks' own Map…Api methods, called in
                // their modules' Configure (read since), "runs twice … keep one" — the modules' APIs, not one thing twice. By design
                // many, through a method's body too.
                if (places.Count < 2 || manyByDesign || (needsBody && places.All(found => found.Via is null) && !twoOwn && !places.Any(found => inModules.Contains(found.Origin))))
                {
                    continue;
                }

                string Where(string origin) => inModules.Contains(origin) ? $"{origin}, in the module's Configure" : origin;
                report.Notes.Add($"{group.Key} runs twice in the host — {string.Join(", ", places.Select(found => found.Via is null ? $"at {Where(found.Origin)}" : $"in the method at {found.Via}, called at {Where(found.Origin)}"))}: {(group.Key == "UseExceptionHandler"
                    ? "the last of them in the pipeline gets an exception first, and what it answers the others never see; keep the ones that answer for requests of their own"
                    : "once in one process, as each service ran it once; keep one")}");
            }
        }

        // arcade: UseArcadeGameDefaults runs UseRouting, UseAuthentication, UseAuthorization, and stood before the
        // host's app.UseModuleRouting(), which makes them — a program's own UseRouting is a line ("the host's UseModuleRouting()
        // makes it"), the same calls in a method of the solution's were none.
        foreach (var item in hostTexts.Concat(pipeline.Select(item => (item.Text, item.Origin))).DistinctBy(PlaceOf, StringComparer.Ordinal))
        {
            var made = OwnBodies([item], deep: true).Where(body => !OffForTheCall(body.Origin, item.Text))
                .SelectMany(body => Names(body.Text, name => ProgramParts.ModuleRouting.Contains(name) && name != "UseModuleRouting").Select(name => (Name: name, Via: body.Origin)))
                .ToList();
            if (made.Count == 0 || Names(item.Text, _ => true).FirstOrDefault() is not { } called)
            {
                continue;
            }

            report.Notes.Add($"{item.Origin}: {called} runs {string.Join(", ", made.Select(found => found.Name).Distinct(StringComparer.Ordinal))} (in the method at {string.Join(", ", made.Select(found => found.Via).Distinct(StringComparer.Ordinal))}), " +
                             "which the host's UseModuleRouting() makes: in one host they run twice, the method's first where its call stands before it. Leave them out of the method where the host calls it — by a parameter of the method's, say — and keep them where each service runs alone");
        }
    }

    /// <summary>
    /// How two calls of the solution's own method differ: each parameter whose value is not the same, with each call's
    /// value and place — arcade: "ConfigureArcadeServices is called here with other arguments than at
    /// game-dice/Program.cs:10" named neither serviceName nor its values, and the session compared the calls by hand.
    /// </summary>
    private string ArgumentsDiffer(string name, string here, string hereOrigin, string there, string thereOrigin)
    {
        static InvocationExpressionSyntax? Call(string text, string name) => SyntaxFactory.ParseStatement(text).DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>()
            .FirstOrDefault(call => call.Expression is MemberAccessExpressionSyntax access && access.Name.Identifier.ValueText == name);
        if (Call(here, name) is not { } hereCall || Call(there, name) is not { } thereCall)
        {
            return string.Empty;
        }

        // The method's parameters after its receiver, where the solution declares one method of the name with as many.
        var count = Math.Max(hereCall.ArgumentList.Arguments.Count, thereCall.ArgumentList.Arguments.Count);
        var declared = Code.Extensions[name].Where(method => method.Parameters.Count >= count).Select(method => method.Parameters).ToList();
        var parameters = declared.Count == 1 ? declared[0] : null;

        // The value, and how it is shown: a default is the same value as the same text given.
        (string Raw, string Shown) Value(InvocationExpressionSyntax call, int index, string? parameter, ExpressionSyntax? fallback)
        {
            var arguments = call.ArgumentList.Arguments;
            var named = parameter is null ? null : arguments.FirstOrDefault(argument => argument.NameColon?.Name.Identifier.ValueText == parameter);
            var positional = named ?? (index < arguments.Count && arguments[index].NameColon is null ? arguments[index] : null);
            var raw = Regex.Replace((positional?.Expression ?? fallback)?.ToString().Trim() ?? "none", @"\s+", " ");
            return (raw, positional is null && fallback is not null ? $"its default {raw}" : raw);
        }

        var differences = new List<string>();
        for (var index = 0; index < (parameters?.Count ?? count); index++)
        {
            var parameter = parameters?[index];
            var label = parameter?.Identifier.ValueText ?? $"argument {(index + 1).ToString(CultureInfo.InvariantCulture)}";
            var (a, b) = (Value(hereCall, index, parameter?.Identifier.ValueText, parameter?.Default?.Value), Value(thereCall, index, parameter?.Identifier.ValueText, parameter?.Default?.Value));
            if (a.Raw != b.Raw)
            {
                var (one, other) = FromTheDifference(a.Shown, b.Shown);
                differences.Add($"{label}: {one} at {hereOrigin}, {other} at {thereOrigin}");
            }
        }

        return differences.Count == 0 ? string.Empty : $" ({string.Join("; ", differences)})";
    }

    /// <summary>
    /// Two values as a message shows them: whole when short; of a long one — a lambda that configures a library — what
    /// begins a little before the first character that differs, so that the two are never cut to one text.
    /// </summary>
    internal static (string One, string Other) FromTheDifference(string one, string other)
    {
        const int Whole = 80;
        const int Before = 20;
        var same = one.Zip(other).TakeWhile(pair => pair.First == pair.Second).Count();
        string Cut(string value)
        {
            if (value.Length <= Whole)
            {
                return value;
            }

            var start = Math.Clamp(same - Before, 0, value.Length - 1);
            var part = value[start..Math.Min(value.Length, start + Whole)];
            return $"{(start > 0 ? "…" : string.Empty)}{part}{(start + Whole < value.Length ? "…" : string.Empty)}";
        }

        return (Cut(one), Cut(other));
    }

    /// <summary>
    /// Whether a method body's statement at an origin ("file:line") is under an `if` of one of the method's bool parameters
    /// that the call in a caller's text turns off — a literal false (true for `!parameter`), or the parameter's default so:
    /// arcade's UseArcadeGameDefaults runs `if (rateLimiting) app.UseRPS();`, dice passes rateLimiting: false, and the line
    /// said UseRPS runs twice.
    /// </summary>
    private bool OffForTheCall(string origin, string caller)
    {
        var colon = origin.LastIndexOf(':');
        if (colon < 1 || !int.TryParse(origin[(colon + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var line))
        {
            return false;
        }

        var file = Path.Combine(root, origin[..colon]);
        if (!Files.Exists(file))
        {
            return false;
        }

        var statement = CSharpSyntaxTree.ParseText(Files.ReadAllText(file)).GetRoot().DescendantNodes().OfType<StatementSyntax>()
            .FirstOrDefault(node => node is ExpressionStatementSyntax or ReturnStatementSyntax && node.Line() == line);
        if (statement?.FirstAncestorOrSelf<MethodDeclarationSyntax>() is not { } method)
        {
            return false;
        }

        var parameters = method.ParameterList.Parameters;
        var calls = SyntaxFactory.ParseStatement(caller).DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>()
            .Where(call => call.Expression is MemberAccessExpressionSyntax access && access.Name.Identifier.ValueText == method.Identifier.ValueText).ToList();
        // arcade: `if (!inModuleHost && app.Environment.IsDevelopment())` with inModuleHost: true — a condition of `&&`
        // is off where one of its operands is: each operand read as an `if` of its own.
        static IEnumerable<ExpressionSyntax> Operands(ExpressionSyntax condition) => condition switch
        {
            ParenthesizedExpressionSyntax parenthesized => Operands(parenthesized.Expression),
            BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.LogicalAndExpression) => Operands(binary.Left).Concat(Operands(binary.Right)),
            _ => [condition],
        };

        foreach (var condition in statement.Ancestors().TakeWhile(node => node != method).OfType<IfStatementSyntax>()
                     .Where(test => test.Statement.Span.Contains(statement.Span)).SelectMany(test => Operands(test.Condition)))
        {
            var (name, on) = condition switch
            {
                IdentifierNameSyntax identifier => (identifier.Identifier.ValueText, "true"),
                PrefixUnaryExpressionSyntax { OperatorToken.ValueText: "!", Operand: IdentifierNameSyntax identifier } => (identifier.Identifier.ValueText, "false"),
                _ => (null, null),
            };
            var index = name is null ? -1 : parameters.IndexOf(parameter => parameter.Identifier.ValueText == name);
            if (index < 0 || calls.Count == 0)
            {
                continue;
            }

            // The call's argument for it: by name, else by position (an extension's receiver is not an argument).
            var position = parameters[0].Modifiers.Any(SyntaxKind.ThisKeyword) ? index - 1 : index;
            if (calls.All(call =>
                    (call.ArgumentList.Arguments.FirstOrDefault(argument => argument.NameColon?.Name.Identifier.ValueText == name) ??
                     (position >= 0 && position < call.ArgumentList.Arguments.Count && call.ArgumentList.Arguments[position].NameColon is null ? call.ArgumentList.Arguments[position] : null)) is { } given
                        ? given.Expression is LiteralExpressionSyntax literal && literal.Token.ValueText != on && literal.Token.ValueText is "true" or "false"
                        : parameters[index].Default?.Value is LiteralExpressionSyntax fallback && fallback.Token.ValueText != on && fallback.Token.ValueText is "true" or "false"))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// A method of the solution's that two modules call in their ConfigureServices runs twice in one host: what it adds
    /// that is not idempotent — progcoder's Basket.Infrastructure AddInfrastructure, of basket-api's and
    /// basket-worker-outbox's, decorated the repository's cache with the cache again, and gave one gRPC client its
    /// interceptor twice; the comparison put a marker at a consumer, without the cause. A line at each.
    /// </summary>
    private void LibraryTwice(IReadOnlyList<(HostInfo Host, ProjectInfo Project)> modules)
    {
        var own = OwnExtensionMethods();
        // By the declaration each module's project reaches, not by the name: progcoder's AddInfrastructureServices is a method of
        // each module's own library, and the line about Basket.Infrastructure's listed 23 modules for two.
        var callers = new Dictionary<string, (string Name, string File, List<string> Services)>(StringComparer.OrdinalIgnoreCase);
        foreach (var module in modules)
        {
            var reach = ProjectReferences.Reach(Path.Combine(root, module.Project.Path));
            foreach (var name in ModuleRegistrations([module])
                         .SelectMany(item => SyntaxFactory.ParseStatement(item.Text).DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>())
                         .Select(call => call.Expression is MemberAccessExpressionSyntax access ? access.Name.Identifier.ValueText : null)
                         .OfType<string>().Where(own.ContainsKey).Distinct(StringComparer.Ordinal))
            {
                foreach (var file in Code.Reached(name, reach).Select(method => Path.GetFullPath(method.File)).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    var key = name + "|" + file;
                    (callers.TryGetValue(key, out var known) ? known : callers[key] = (name, file, [])).Services.Add(module.Host.Service);
                }
            }
        }

        foreach (var (name, file, services) in callers.Values.Where(item => item.Services.Distinct(StringComparer.Ordinal).Count() > 1))
        {
            foreach (var method in Code.ExtensionsOf(file).Where(method => method.Name == name).Select(method => method.Method))
            {
                var again = method.DescendantNodes().OfType<InvocationExpressionSyntax>()
                    .Where(call => call.Expression is MemberAccessExpressionSyntax access && NotIdempotent().IsMatch(access.Name.Identifier.ValueText))
                    .Select(call => $"{((MemberAccessExpressionSyntax)call.Expression).Name}{Regex.Replace(call.ArgumentList.ToString(), @"\s+", " ")} at {Relative(file)}:{call.Line().ToString(CultureInfo.InvariantCulture)}")
                    .ToList();
                if (again.Count > 0)
                {
                    report.Notes.Add($"{Relative(file)}:{method.Line().ToString(CultureInfo.InvariantCulture)}: {name} is called by {string.Join(" and ", services.Distinct(StringComparer.Ordinal))} — in one host twice, and what it adds runs twice: {string.Join("; ", again)} — each a second time over the first's; call it once in the host (one module, or the host's program), or make those calls once");
                }
            }
        }
    }

    /// <summary>
    /// Assembly.GetEntryAssembly() in the modules' code or the code they reach is the host's assembly in one host, not the
    /// service's: arcade's ArcadeDataSource read its CA bundle from it — embedded in auth's assembly, not in the host's —, and
    /// neither tool said so. A line at each, for a run that stops on a problem; the end of one that does not
    /// puts a join-entry-assembly marker in its place (<see cref="EntryAssemblyUses"/>).
    /// </summary>
    private void EntryAssembly(IReadOnlyList<string> reach)
    {
        foreach (var file in reach.SelectMany(directory => SourceTree.Files(directory, "*.cs")).Distinct(StringComparer.OrdinalIgnoreCase).Where(file => Files.Exists(file) && !Path.GetFileName(file).Equals("Program.cs", StringComparison.OrdinalIgnoreCase)))
        {
            var lines = Files.ReadAllLines(file);
            for (var index = 0; index < lines.Length; index++)
            {
                if (lines[index].Contains("GetEntryAssembly()", StringComparison.Ordinal) && !lines[index].TrimStart().StartsWith("//", StringComparison.Ordinal))
                {
                    report.Notes.Add($"{Relative(file)}:{(index + 1).ToString(CultureInfo.InvariantCulture)}: Assembly.GetEntryAssembly() is the host's assembly in one host, not a service's — what it reads there (an embedded resource, a name, a version) is the host's now; a module's own is typeof(<a type of the module>).Assembly");
                }
            }
        }
    }

    /// <summary>
    /// What one container or one bus has once by a name, two modules' classes of one name or one type give twice — found by
    /// reading progcoder's code, silent in join: MassTransit's ConfigureEndpoints names a consumer's queue by
    /// its class name, so two modules' OrderCreatedConsumer are one receive endpoint; AddGrpcClient&lt;T&gt; adds the typed
    /// client T with TryAddTransient, so a second module's T is the first's client — its name, its address. A line each.
    /// </summary>
    private void OneOfAName(IReadOnlyList<(HostInfo Host, ProjectInfo Project)> modules, string? hostPath = null)
    {
        var consumers = new List<(string Name, string Place, string Module)>();
        var clients = new List<(string Name, string Place, string Module)>();
        var texts = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var registries = new Dictionary<string, (int Index, string Place)>(StringComparer.Ordinal);
        var generic = new List<(string Module, string File, string Text)>();
        var declared = new Dictionary<(string Module, string Name), HashSet<string>>(EqualityComparer<(string Module, string Name)>.Default);
        foreach (var (service, project) in modules)
        {
            foreach (var file in ProjectReferences.Reach(Path.Combine(root, project.Path)).SelectMany(directory => SourceTree.Files(directory, "*.cs")).Distinct(StringComparer.OrdinalIgnoreCase).Where(Files.Exists))
            {
                var lines = Files.ReadAllLines(file);
                var whole = string.Join('\n', lines);
                (texts.TryGetValue(service.Service, out var known) ? known : texts[service.Service] = []).Add(whole);

                NameKeyedScan(service.Service, file, whole);

                // A class's declaration by its syntax, not a line: progcoder's consumers have their primary constructor's
                // parameters on lines of their own, ": IConsumer<…>" on the next — two pairs of one name, silent.
                if (whole.Contains("IConsumer<", StringComparison.Ordinal))
                {
                    foreach (var type in CSharpSyntaxTree.ParseText(whole).GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>()
                                 .Where(type => type.BaseList?.Types.Any(baseType => baseType.Type is GenericNameSyntax { Identifier.ValueText: "IConsumer" } or QualifiedNameSyntax { Right: GenericNameSyntax { Identifier.ValueText: "IConsumer" } }) == true))
                    {
                        consumers.Add((type.Identifier.ValueText, $"{Relative(file)}:{type.Identifier.Line().ToString(CultureInfo.InvariantCulture)}", service.Service));
                    }
                }

                for (var index = 0; index < lines.Length; index++)
                {
                    if (lines[index].TrimStart().StartsWith("//", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    var place = $"{Relative(file)}:{(index + 1).ToString(CultureInfo.InvariantCulture)}";

                    foreach (Match client in Regex.Matches(lines[index], @"\.AddGrpcClient<(?<name>[\w.]+)>\s*\("))
                    {
                        // A client its own project generates from a .proto (<Protobuf Include=…>) is that assembly's type: progcoder's
                        // five CatalogGrpcClient are five types, TryAddTransient keeps each, and the line was false.
                        var name = client.Groups["name"].Value.Split('.')[^1];
                        clients.Add((GeneratedBy(file) is { } generator ? $"{name}|{generator}" : name, place, service.Service));
                    }
                }
            }
        }

        void NameKeyedScan(string owner, string file, string whole)
        {
            // A registry the solution's own code keys by a type's name — eShop's AddSubscription<T, TH>,
            // EventTypes[typeof(T).Name] = typeof(T) —, the types of that name each module declares, and the calls.
            if (NameKeyed().IsMatch(whole))
            {
                foreach (var method in CSharpSyntaxTree.ParseText(whole).GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>().Where(method => method.TypeParameterList is not null))
                {
                    var parameters = method.TypeParameterList!.Parameters.Select(parameter => parameter.Identifier.ValueText).ToList();
                    foreach (var access in method.DescendantNodes().OfType<ElementAccessExpressionSyntax>().Where(access => !KeepsEachType(method, access)))
                    {
                        if (access.ArgumentList.Arguments is [{ Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Name", Expression: TypeOfExpressionSyntax { Type: IdentifierNameSyntax keyed } } }] &&
                            parameters.IndexOf(keyed.Identifier.ValueText) is >= 0 and var index)
                        {
                            registries.TryAdd(method.Identifier.ValueText, (index, $"{Relative(file)}:{access.Line().ToString(CultureInfo.InvariantCulture)}"));
                        }
                    }
                }
            }

            if (whole.Contains('<', StringComparison.Ordinal))
            {
                generic.Add((owner, file, whole));
            }

            foreach (Match declaration in TypeDeclarationName().Matches(whole))
            {
                var key = (owner, declaration.Groups["name"].Value);
                (declared.TryGetValue(key, out var places) ? places : declared[key] = new HashSet<string>(StringComparer.OrdinalIgnoreCase)).Add(file);
            }
        }

        // And the host's own code, not its modules': eShop's WebApp subscribes to four of the events, each its own type, and
        // the second migration's second run saw one marker where there were four.
        if (hostPath is not null)
        {
            var moduleDirectories = modules.Select(module => Path.GetDirectoryName(Path.GetFullPath(Path.Combine(root, module.Project.Path)))!).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var hostName = $"{Path.GetFileNameWithoutExtension(hostPath)} (the host)";
            foreach (var file in ProjectReferences.Reach(Path.GetFullPath(hostPath)).Where(directory => !moduleDirectories.Contains(directory))
                         .SelectMany(directory => SourceTree.Files(directory, "*.cs")).Distinct(StringComparer.OrdinalIgnoreCase).Where(Files.Exists))
            {
                NameKeyedScan(hostName, file, Files.ReadAllText(file).ReplaceLineEndings("\n"));
            }
        }

        static IEnumerable<IGrouping<string, (string Name, string Place, string Module)>> Twice(List<(string Name, string Place, string Module)> found) =>
            found.DistinctBy(item => (item.Name, item.Place)).GroupBy(item => item.Name, StringComparer.Ordinal)
                .Where(group => group.Select(item => item.Place).Distinct(StringComparer.Ordinal).Count() > 1 && group.Select(item => item.Module).Distinct(StringComparer.Ordinal).Count() > 1);

        // A marker at both classes, exit 1 — the endpoint's messages are shared between them as
        // between competing consumers, each module gets some of its own. A consumer whose module names its endpoint —
        // AddConsumer<T>(…).Endpoint(e => e.Name = …), a ConsumerDefinition<T>, ConfigureConsumer<T> on a ReceiveEndpoint
        // of its own — is no longer one of them.
        bool Named(string module, string name) => texts.GetValueOrDefault(module, []).Any(text =>
            Regex.IsMatch(text, $@"AddConsumer<\s*([\w]+\.)*{Regex.Escape(name)}\s*(,[^>]*)?>\s*\([^;]*?\)\s*\.\s*Endpoint\s*\(") ||
            Regex.IsMatch(text, $@"ConsumerDefinition<\s*([\w]+\.)*{Regex.Escape(name)}\s*>") ||
            Regex.IsMatch(text, $@"ConfigureConsumer<\s*([\w]+\.)*{Regex.Escape(name)}\s*>"));
        foreach (var group in Twice([.. consumers.Where(item => !Named(item.Module, item.Name))]))
        {
            var places = group.DistinctBy(item => item.Place, StringComparer.Ordinal).Select(item =>
            {
                var colon = item.Place.LastIndexOf(':');
                var line = int.Parse(item.Place[(colon + 1)..], CultureInfo.InvariantCulture);
                return new CardPlace { File = item.Place[..colon], Line = line, Quote = Files.ReadAllLines(Path.Combine(root, item.Place[..colon])).ElementAtOrDefault(line - 1)?.Trim() ?? string.Empty };
            }).ToList();
            var owners = group.Select(item => item.Module).Distinct(StringComparer.Ordinal).ToList();
            LeftOut.Add(new Card
            {
                Kind = Markers.JoinKind + "consumer-endpoint",
                Key = $"{Markers.JoinKind}consumer-endpoint|{group.Key}",
                Title = $"The consumer {group.Key} is a class of {string.Join(" and ", owners)}: on one bus MassTransit's ConfigureEndpoints names its receive endpoint by the class name, and both are one endpoint",
                Why = $"{string.Join("; ", group.Select(item => $"{item.Module}'s at {item.Place}").Distinct(StringComparer.Ordinal))}. One endpoint, one queue: its messages go to the two classes as to competing consumers, so each module gets only some of its own, and the other's code handles the rest.",
                Choice = $"Give each module's {group.Key} an endpoint name of its own; then run join again.",
                OwnersEdit = true,
                Services = [with(global::System.StringComparer.Ordinal), .. owners],
                Places = places,
            });
        }

        // eShop's second migration: 13 integration events declared in two to four modules each, four subscribed in several. In one
        // process the registry holds one type of a name, the last added; the bus resolves the name to it, and the handlers the
        // other modules registered for their own type of that name are never called — no error, no line. join said
        // "structural verification passed", and its settings step asked for one EventBus:SubscriptionClientName.
        var registered = new List<(string Name, string Place, string Module, string Method)>();
        foreach (var (module, file, text) in generic)
        {
            foreach (Match call in GenericCall().Matches(text))
            {
                if (registries.TryGetValue(call.Groups["method"].Value, out var registry) &&
                    call.Groups["arguments"].Value.Split(',') is var arguments && arguments.Length > registry.Index)
                {
                    var line = text.AsSpan(0, call.Index).Count('\n') + 1;
                    registered.Add((arguments[registry.Index].Trim().Split('.')[^1], $"{Relative(file)}:{line.ToString(CultureInfo.InvariantCulture)}", module, call.Groups["method"].Value));
                }
            }
        }

        foreach (var group in registered.DistinctBy(item => (item.Name, item.Place, item.Module)).GroupBy(item => (item.Name, item.Method)))
        {
            var owners = group.Select(item => item.Module).Distinct(StringComparer.Ordinal).ToList();
            var types = owners.SelectMany(owner => declared.TryGetValue((owner, group.Key.Name), out var found) ? found : Enumerable.Empty<string>()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (owners.Count < 2 || types.Count < 2 || group.Select(item => item.Place).Distinct(StringComparer.Ordinal).Count() < 2)
            {
                continue;
            }

            var registry = registries[group.Key.Method];
            LeftOut.Add(new Card
            {
                Kind = Markers.JoinKind + "name-registry",
                Key = $"{Markers.JoinKind}name-registry|{group.Key.Name}",
                Title = $"{group.Key.Name} is a type of {string.Join(" and ", owners)}: {group.Key.Method} keys its registry by typeof(T).Name ({registry.Place}), and one process holds one type of a name",
                Why = $"{string.Join("; ", group.Select(item => $"{item.Module} at {item.Place}").Distinct(StringComparer.Ordinal))}; the types: {string.Join(", ", types.Select(Relative))}. The last {group.Key.Method} of the name wins: the name resolves to that module's type, and what the other modules registered for their own {group.Key.Name} is never called — silently.",
                Choice = $"Make the modules use one {group.Key.Name} (a project of contracts they share), or key the registry at {registry.Place} by what two types do not share (typeof(T).FullName); then run join again. " +
                         $"With one type, two modules' handlers of it are registered as one service with one key: where the registry registers them so and each is meant to run, mark the handlers' interface [MultipleImplementations], or FusionModules stops the host at its start.",
                OwnersEdit = true,
                Services = [with(global::System.StringComparer.Ordinal), .. owners],
                Places = [.. group.DistinctBy(item => item.Place, StringComparer.Ordinal).Select(item =>
                {
                    var colon = item.Place.LastIndexOf(':');
                    var line = int.Parse(item.Place[(colon + 1)..], CultureInfo.InvariantCulture);
                    return new CardPlace { File = item.Place[..colon], Line = line, Quote = Files.ReadAllLines(Path.Combine(root, item.Place[..colon])).ElementAtOrDefault(line - 1)?.Trim() ?? string.Empty };
                })],
                Evidence = [LineAt(registry.Place)],
            });
        }

        foreach (var group in Twice(clients))
        {
            report.Notes.Add($"the typed gRPC client {group.Key.Split('|')[0]} is added by {string.Join(" and ", group.Select(item => $"{item.Module} at {item.Place}").Distinct(StringComparer.Ordinal))} — AddGrpcClient<T> adds T with TryAddTransient: in one container the first one's client (its name, its address) is every module's {group.Key.Split('|')[0]}; give the others a client type of their own, or resolve it by its name (GrpcClientFactory.CreateClient<T>(name))");
        }
    }

    /// <summary>
    /// Whether the registry holds every type of a name: what stands under the key is a collection, and the type is added to it —
    /// eShop as its marker asked, `if (!types.TryGetValue(typeof(T).Name, out var all)) { types[typeof(T).Name] = all = []; } all.Add(typeof(T));`,
    /// or `types[typeof(T).Name].Add(typeof(T))`. The marker came back on every run, for --accept to settle.
    /// </summary>
    private static bool KeepsEachType(MethodDeclarationSyntax method, ElementAccessExpressionSyntax access)
    {
        var key = Normalize(access.ArgumentList.Arguments[0].ToString());
        var type = (access.ArgumentList.Arguments[0].Expression as MemberAccessExpressionSyntax)?.Expression.ToString();

        // types[typeof(T).Name] = typeof(T): one type of a name, whatever else the method does.
        if (access.Parent is AssignmentExpressionSyntax assigned && assigned.Left == access && assigned.Right is TypeOfExpressionSyntax)
        {
            return false;
        }

        return method.DescendantNodes().OfType<InvocationExpressionSyntax>().Any(call =>
            call is { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Add", Expression: var collection }, ArgumentList.Arguments: [{ Expression: TypeOfExpressionSyntax added }] } &&
            added.ToString() == type &&
            (collection is ElementAccessExpressionSyntax { ArgumentList.Arguments: [var at] } && Normalize(at.ToString()) == key ||
             collection is IdentifierNameSyntax local && OfTheKey(local.Identifier.ValueText)));

        // The local that holds the collection: TryGetValue's out, or assigned in the statement that names the key.
        bool OfTheKey(string local) =>
            method.DescendantNodes().OfType<InvocationExpressionSyntax>().Any(call =>
                call.ArgumentList.Arguments is [var first, { Expression: DeclarationExpressionSyntax { Designation: SingleVariableDesignationSyntax taken } }] &&
                Normalize(first.ToString()) == key && taken.Identifier.ValueText == local) ||
            method.DescendantNodes().OfType<VariableDeclaratorSyntax>().Any(variable =>
                variable.Identifier.ValueText == local && variable.Initializer is { } value && Normalize(value.ToString()).Contains(key, StringComparison.Ordinal));
    }

    /// <summary>A place (file:line) as "file: its line".</summary>
    private string LineAt(string place)
    {
        var colon = place.LastIndexOf(':');
        var line = int.Parse(place[(colon + 1)..], CultureInfo.InvariantCulture);
        return $"{place[..colon]}: {Files.ReadAllLines(Path.Combine(root, place[..colon])).ElementAtOrDefault(line - 1)?.Trim()}";
    }

    [GeneratedRegex(@"\[\s*typeof\s*\(\s*\w+\s*\)\s*\.\s*Name\s*\]")]
    private static partial Regex NameKeyed();

    [GeneratedRegex(@"\.\s*(?<method>\w+)\s*<(?<arguments>[\w.,\s]+)>\s*\(", RegexOptions.ExplicitCapture)]
    private static partial Regex GenericCall();

    [GeneratedRegex(@"\b(class|record|struct)\s+(?<name>\w+)", RegexOptions.ExplicitCapture)]
    private static partial Regex TypeDeclarationName();

    /// <summary>The project file nearest a source file, where it generates gRPC code from a .proto of its own (a Protobuf item); else null.</summary>
    private string? GeneratedBy(string file)
    {
        return ProcessFacts.NearestProject(file, root) is { } project && Files.ReadAllText(project).Contains("<Protobuf ", StringComparison.Ordinal) ? project : null;
    }

    /// <summary>
    /// UseHttpsRedirection in the host's program while the host serves no https address — MultiShop, three rounds: "Failed
    /// to determine the https port for redirect" in the log, and the request is not redirected. A line. Where it does redirect,
    /// a marker for the modules whose services did not.
    /// </summary>
    internal void HttpsRedirection(string hostProgram, IReadOnlyList<(HostInfo Host, ProjectInfo Project)> modules)
    {
        var lines = Files.Exists(hostProgram) ? Files.ReadAllLines(hostProgram) : [];
        var index = Array.FindIndex(lines, line => line.Contains("UseHttpsRedirection(", StringComparison.Ordinal) && !line.TrimStart().StartsWith("//", StringComparison.Ordinal));
        if (index < 0)
        {
            return;
        }

        // An address the host serves — a launch profile's applicationUrl, Kestrel's, Urls, an https port —, not any https:// of its
        // settings: the modules' settings moved in on a later run (an authority, a client's address), and the line was gone.
        var directory = Path.GetDirectoryName(hostProgram)!;
        var https = new[] { Path.Combine(directory, "Properties", "launchSettings.json") }.Concat(SettingsFiles(directory))
            .Any(file => Files.Exists(file) && ServedHttps().IsMatch(Files.ReadAllText(file)));
        if (!https)
        {
            report.Notes.Add($"{Relative(hostProgram)}:{(index + 1).ToString(CultureInfo.InvariantCulture)}: UseHttpsRedirection, and the host serves no https address (its launch profiles, its settings) — it does not redirect, and logs \"Failed to determine the https port for redirect\": give the host an https address, or leave the call out");
            return;
        }

        // Over every request of the host, and modules whose own services did not redirect — the pilot on eShop: the mobile gateway got
        // a 307 to https://aspire.dev.internal, WebhookClient lost its Authorization on the way, and every test passed.
        var call = CSharpSyntaxTree.ParseText(string.Join('\n', lines)).GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>()
            .FirstOrDefault(call => Named(call) == "UseHttpsRedirection" && !call.Ancestors().OfType<InvocationExpressionSyntax>().Any(outer => Named(outer) is "UseWhen" or "MapWhen" or "Map"));
        var plain = call is null ? [] : modules
            .Where(module => module.Host.Runtime?.Pipeline is { } pipeline && !pipeline.Any(middleware => middleware.EndsWith(".HttpsRedirectionMiddleware", StringComparison.Ordinal)) &&
                             !(programTexts.TryGetValue(Path.GetFullPath(Path.Combine(root, Path.GetDirectoryName(module.Project.Path) ?? "", "Program.cs")), out var program) && program.Contains("UseHttpsRedirection(", StringComparison.Ordinal)))
            .Select(module => (module.Host.Service, Route: module.Host.Runtime!.Endpoints?.FirstOrDefault(endpoint => endpoint.Assembly is not null && endpoint.Assembly == (module.Project.AssemblyName ?? module.Project.Name))?.Route))
            .Where(module => module.Route is not null).ToList();
        if (plain.Count == 0)
        {
            return;
        }

        const string Kind = Markers.JoinKind + "https-redirection";
        LeftOut.Add(new Card
        {
            Kind = Kind,
            Key = $"{Kind}|UseHttpsRedirection",
            Title = $"The host redirects http to https, and {string.Join(", ", plain.Select(module => module.Service))} did not: a client that calls them over http gets a 307",
            Why = $"The middleware is the host's, for every module's requests: {string.Join("; ", plain.Select(module => $"{module.Service} {module.Route}"))}. A gateway passes the redirect on, with an address its client may not reach; HttpClient drops the Authorization header on the way; a gRPC client does not follow it.",
            Choice = "Redirect the host's own pages only, app.UseWhen(context => …, branch => branch.UseHttpsRedirection()), with a condition that leaves out these modules' paths; then run join again. " +
                     $"If every client calls them by https, leave the code and run join with --accept {Kind} --why \"<the reason>\".",
            OwnersEdit = true,
            Services = [with(global::System.StringComparer.Ordinal), .. plain.Select(module => module.Service)],
            Places = [new CardPlace { File = Relative(hostProgram), Line = call!.Line(), Quote = lines[call!.Line() - 1].Trim() }],
        });

        static string? Named(InvocationExpressionSyntax call) => (call.Expression as MemberAccessExpressionSyntax)?.Name.Identifier.ValueText;
    }

    /// <summary>An https address a host serves: applicationUrl, Url or Urls with https://, or an https port.</summary>
    [GeneratedRegex(@"""(?:applicationUrl|Url|Urls|ASPNETCORE_URLS)""\s*:\s*""[^""]*https://|""(?:https_port|HTTPS_PORTS|ASPNETCORE_HTTPS_PORT|ASPNETCORE_HTTPS_PORTS)""\s*:", RegexOptions.IgnoreCase)]
    private static partial Regex ServedHttps();

    /// <summary>What adds again each time it runs: a decorator over the last registration, a client's handler or interceptor.</summary>
    [GeneratedRegex(@"^(Decorate|AddInterceptor|AddHttpMessageHandler|AddPolicyHandler|AddResilienceHandler|AddStandardResilienceHandler|AddTransientHttpErrorPolicy)$")]
    private static partial Regex NotIdempotent();

    /// <summary>The statements of each module's ConfigureServices, in the overlay — what join put there and what the module had: (text, file:line).</summary>
    private List<(string Text, string Origin)> ModuleRegistrations(IReadOnlyList<(HostInfo Host, ProjectInfo Project)> modules)
    {
        var found = new List<(string Text, string Origin)>();
        foreach (var (_, project) in modules)
        {
            foreach (var (file, module) in ModuleClass.Below(Path.GetDirectoryName(Path.Combine(root, project.Path))!))
            {
                foreach (var method in module.Members.OfType<MethodDeclarationSyntax>().Where(method => method.Identifier.ValueText == "ConfigureServices"))
                {
                    found.AddRange(Statements(method).Select(statement => (statement.ToString(), $"{Relative(file)}:{statement.Line().ToString(CultureInfo.InvariantCulture)}")));
                }
            }
        }

        return found;
    }

    /// <summary>Whether two places (file:line) are in the two branches of one if/else: one of them runs.</summary>
    private bool Alternatives(string first, string second)
    {
        static (string File, int Line)? Split(string origin) =>
            origin.LastIndexOf(':') is var at and > 0 && int.TryParse(origin[(at + 1)..], CultureInfo.InvariantCulture, out var line) ? (origin[..at], line) : null;

        if (Split(first) is not { } a || Split(second) is not { } b || !a.File.Equals(b.File, StringComparison.OrdinalIgnoreCase) || a.Line == b.Line ||
            Path.Combine(root, a.File) is var path && !Files.Exists(path))
        {
            return false;
        }

        var tree = CSharpSyntaxTree.ParseText(Files.ReadAllText(path));
        var lines = tree.GetText().Lines;
        if (a.Line > lines.Count || b.Line > lines.Count)
        {
            return false;
        }

        var nodeA = tree.GetRoot().FindToken(lines[a.Line - 1].Start + (lines[a.Line - 1].ToString().Length - lines[a.Line - 1].ToString().TrimStart().Length)).Parent;
        var nodeB = tree.GetRoot().FindToken(lines[b.Line - 1].Start + (lines[b.Line - 1].ToString().Length - lines[b.Line - 1].ToString().TrimStart().Length)).Parent;
        return nodeA is not null && nodeB is not null && nodeA.Ancestors().OfType<IfStatementSyntax>().Any(branch => branch.Else is { } other &&
            ((branch.Statement.Span.Contains(nodeA.Span) && other.Span.Contains(nodeB.Span)) || (other.Span.Contains(nodeA.Span) && branch.Statement.Span.Contains(nodeB.Span))));
    }

    /// <summary>The statements of the solution's own extension methods these texts call, one level: (text, file:line).</summary>
    private List<(string Text, string Origin)> OwnBodies(IEnumerable<(string Text, string Origin)> texts, bool deep = false)
    {
        var own = OwnExtensionMethods();
        var found = new List<(string Text, string Origin)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var current = texts.ToList();

        // Deep: the bodies of the methods those bodies call, in turn — eShop's WebApp program calls AddApplicationServices,
        // which calls AddAuthenticationServices, where the host's AddAuthentication is: one level did not see it.
        for (var level = 0; level < (deep ? 6 : 1) && current.Count > 0; level++)
        {
            var next = new List<(string Text, string Origin)>();
            foreach (var item in current)
            {
                var names = SyntaxFactory.ParseStatement(item.Text).DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>()
                    .Select(call => call.Expression is MemberAccessExpressionSyntax access ? access.Name.Identifier.ValueText : null)
                    .OfType<string>().Where(own.ContainsKey).ToHashSet(StringComparer.Ordinal);

                // The method its own project reaches, not every one of the name: progcoder's modules each have a UseApi of their
                // own, and Basket's statement was bound to Search's, "runs twice … in the method at Search.Api/…".
                var reach = ReachOf(item.Origin);
                foreach (var name in names)
                {
                    foreach (var file in Code.Reached(name, reach).GroupBy(method => method.File, StringComparer.OrdinalIgnoreCase).Where(file => seen.Add(name + "|" + file.Key)))
                    {
                        next.AddRange(file.SelectMany(method => Statements(method.Method))
                            .Select(statement => (statement.ToString(), $"{Relative(file.Key)}:{statement.Line().ToString(CultureInfo.InvariantCulture)}")));
                    }
                }
            }

            found.AddRange(next);
            current = next;
        }

        return found;
    }

    private readonly Dictionary<string, List<string>> reachOf = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The directories the project of an origin ("file:line", the root's) reaches; empty where no project file is above it.</summary>
    private List<string> ReachOf(string origin)
    {
        var colon = origin.LastIndexOf(':');
        var file = Path.GetFullPath(Path.Combine(root, colon > 1 ? origin[..colon] : origin));
        return ProcessFacts.NearestProject(file, root) is not { } project ? []
            : reachOf.TryGetValue(project, out var known) ? known : reachOf[project] = ProjectReferences.Reach(project);
    }

    /// <summary>A method's statements, nested blocks' too; an expression body as one.</summary>
    private static IEnumerable<SyntaxNode> Statements(MethodDeclarationSyntax method) =>
        method.Body is { } body
            ? body.DescendantNodes().Where(node => node is ExpressionStatementSyntax or ReturnStatementSyntax)
            : method.ExpressionBody is { } arrow ? [arrow.Expression] : [];

    /// <summary>AddIdentity&lt;TUser, TRole&gt;: Identity.Application its DefaultAuthenticateScheme and DefaultChallengeScheme.</summary>
    [GeneratedRegex(@"\.AddIdentity<")]
    private static partial Regex IdentityDefaults();

    /// <summary>AddAuthentication() with no scheme: its service's one scheme the default, where it had one.</summary>
    [GeneratedRegex(@"\.AddAuthentication\(\s*\)")]
    private static partial Regex BareAuthentication();

    /// <summary>`Type.Member = …` or `Type.Member.Method(…)`, a type by its name (not a local): the member's name; `AppContext.SetSwitch(…)` too.</summary>
    private static string? StaticState(ExpressionSyntax expression, HashSet<string> locals)
    {
        static string? TypeMember(ExpressionSyntax target, HashSet<string> locals) =>
            target is MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax or MemberAccessExpressionSyntax } access &&
            Leftmost(access) is { } type && char.IsUpper(type[0]) && !locals.Contains(type)
                ? access.ToString()
                : null;

        static string? Leftmost(ExpressionSyntax expression) => expression switch
        {
            IdentifierNameSyntax name => name.Identifier.ValueText,
            MemberAccessExpressionSyntax access => Leftmost(access.Expression),
            _ => null,
        };

        return expression switch
        {
            AssignmentExpressionSyntax { Left: MemberAccessExpressionSyntax left } => TypeMember(left, locals),
            InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Expression: MemberAccessExpressionSyntax member, Name.Identifier.ValueText: var method } }
                when method is "Remove" or "Clear" or "Add" or "TryAdd" or "Set" or "Insert" => TypeMember(member, locals),
            InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "AppContext" }, Name.Identifier.ValueText: "SetSwitch" } } => "AppContext's switch",
            _ => null,
        };
    }

    /// <summary>AddAuthentication with a scheme: a string, a constant, an options lambda's DefaultScheme.</summary>
    [GeneratedRegex(@"\.AddAuthentication\(\s*(?:(?<scheme>(?![^()]*=>)[^()\s,][^(),]*?)\s*\)|[^)]*?DefaultScheme\s*=\s*(?<scheme>[^;,}()\r\n]+(?:\([^()]*\))?))")]
    private static partial Regex DefaultScheme();

    /// <summary>A call that reads a value and registers nothing, by its name: GetConnectionString, GetSection, Get&lt;T&gt;, IsDevelopment.</summary>
    [GeneratedRegex("^(Get|Is)(?![a-z])")]
    private static partial Regex Reads();

    /// <summary>
    /// A package's call in a service's own method that join moved into its module, which the host's
    /// program makes too: two programs' one call join made one, this one it cannot take out of the
    /// method — run-aspnetcore's AddApiServices with AddCarter() mapped each Carter endpoint twice.
    /// A marker at the call's line.
    /// </summary>
    private void Twice(List<(string Service, string Name, List<string> Reach)> moved, List<string> host, string hostProgram)
    {
        var made = new Dictionary<string, string>(StringComparer.Ordinal);
        var madeByName = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var text in host)
        {
            foreach (var call in SyntaxFactory.ParseStatement(text).DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>())
            {
                if (call.Expression is MemberAccessExpressionSyntax access)
                {
                    var line = string.Join(" ", text.Split((char[])['\r', '\n', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries));
                    made.TryAdd(access.Name.ToString() + Normalize(call.ArgumentList.ToString()), line);
                    madeByName.TryAdd(access.Name.ToString(), line);
                }
            }
        }

        var own = OwnExtensionMethods();
        var marked = new HashSet<string>(StringComparer.Ordinal);
        var takenOut = new Dictionary<string, List<InvocationExpressionSyntax>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (service, name, reach) in moved)
        {
            foreach (var file in SolutionCode.Within(Code.Extensions[name], reach).Select(method => method.File).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var unit = CSharpSyntaxTree.ParseText(Files.ReadAllText(file)).GetCompilationUnitRoot();
                foreach (var method in unit.DescendantNodes().OfType<MethodDeclarationSyntax>().Where(method =>
                             method.Identifier.ValueText == name && method.ParameterList.Parameters.FirstOrDefault()?.Modifiers.Any(SyntaxKind.ThisKeyword) == true))
                {
                    // A local of the method is a value of the module's own: progcoder's AddSqlServer(connectionString: conn!),
                    // each module's conn its own database, was "called here and in the host's program" 21 times, as
                    // catalog-api's block with a conn of its own was in the host's program.
                    var methodLocals = method.DescendantNodes().OfType<VariableDeclaratorSyntax>().Select(variable => variable.Identifier.ValueText)
                        .Concat(method.DescendantNodes().OfType<SingleVariableDesignationSyntax>().Select(variable => variable.Identifier.ValueText))
                        .ToHashSet(StringComparer.Ordinal);
                    foreach (var call in ((SyntaxNode?)method.Body ?? method.ExpressionBody)?.DescendantNodes().OfType<InvocationExpressionSyntax>() ?? [])
                    {
                        if (call.Expression is MemberAccessExpressionSyntax calledAccess && !own.ContainsKey(calledAccess.Name.Identifier.ValueText) &&
                            call.ArgumentList.DescendantNodes().OfType<IdentifierNameSyntax>().Any(identifier => methodLocals.Contains(identifier.Identifier.ValueText) &&
                                !(identifier.Parent is MemberAccessExpressionSyntax member && member.Name == identifier)))
                        {
                            continue;
                        }

                        // The head of a chain — AddHealthChecks() of AddHealthChecks().AddSqlServer(…) — is the
                        // builder the chain adds to: taken out, the chain's own goes too (run-aspnetcore); a call in
                        // an argument — GetConnectionString("Database") — is a value, not a registration.
                        // A method of the solution's own the host's program calls too: by its name, its arguments each
                        // program's spelling of the same configuration (progcoder: AddSwaggerServices in eight
                        // modules' AddApiServices and in the host's program, SwaggerDoc("v1") nine times, silent).
                        // So is a read anywhere — var connection = configuration.GetConnectionString("Database"), IsDevelopment() —:
                        // it registers nothing, and made twice it is no different (run-aspnetcore's Ordering, the second case).
                        if (call.Expression is not MemberAccessExpressionSyntax access || access.Name.Identifier.ValueText == name || Reads().IsMatch(access.Name.Identifier.ValueText) ||
                            call.Parent is MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax } || call.Ancestors().Any(node => node is ArgumentSyntax) ||
                            !(own.ContainsKey(access.Name.Identifier.ValueText)
                                ? madeByName.TryGetValue(access.Name.ToString(), out var hostCall)
                                : made.TryGetValue(access.Name.ToString() + Normalize(call.ArgumentList.ToString()), out hostCall)))
                        {
                            continue;
                        }

                        var line = call.Line();
                        var called = $"{access.Name}{call.ArgumentList}";
                        if (!marked.Add($"{file}:{line.ToString(CultureInfo.InvariantCulture)}"))
                        {
                            continue;
                        }

                        // A call that is once per host (Carter's AddCarter() scans every assembly — a
                        // second maps each endpoint twice): taken out of the method, said in a line; its program, which
                        // called the method, is deleted — the host's program makes the call for every module.
                        if (!own.ContainsKey(access.Name.Identifier.ValueText) && ProgramParts.OncePerHost.Contains(access.Name.Identifier.ValueText))
                        {
                            (takenOut.TryGetValue(file, out var spans) ? spans : takenOut[file] = []).Add(call);
                            report.Steps.Add($"{Relative(file)}:{line.ToString(CultureInfo.InvariantCulture)}: {called} taken out of {name}, which {service}'s module calls — the host's program calls it once for every module ({hostCall}), and a second {access.Name}() makes what it registers twice");
                            continue;
                        }

                        LeftOut.Add(new Card
                        {
                            Kind = Markers.JoinKind + "twice",
                            Key = $"{Markers.JoinKind}twice|{Relative(file)}: {called} in {name}",
                            Title = $"{called} is called here and in the host's program ({hostCall}): one host makes it twice",
                            Why = $"join moved the call of {name} into {service}'s module; the host's program calls {called} for every module already, and in one container what it registers is registered twice{(access.Name.Identifier.ValueText == "AddCarter" ? " — Carter's AddCarter maps each endpoint twice" : string.Empty)}.",
                            Choice = $"Make {called} made once in the host — by the host's program, not by {name}; then run join again.",
                            OwnersEdit = true,
                            Services = [with(global::System.StringComparer.Ordinal), service],
                            Places = [new CardPlace { File = Relative(file), Line = line, Quote = Files.ReadAllLines(file).ElementAtOrDefault(line - 1)?.Trim() ?? string.Empty }],
                        });
                        // With what to do: on a run that stops on a problem the marker is not written, and run-aspnetcore's
                        // AddExceptionHandler was a line without a Do, a marker one run later.
                        report.Notes.Add($"{Relative(file)}:{line.ToString(CultureInfo.InvariantCulture)}: {called} in {name}, which {service}'s module calls — the host's program calls it too: take {called} out of {name} (a join-twice marker says so where join writes)");
                    }
                }
            }
        }

        foreach (var (file, calls) in takenOut)
        {
            var text = Files.ReadAllText(file);
            var edits = new List<(int Start, int Length, string Text)>();
            foreach (var call in calls.DistinctBy(call => call.SpanStart))
            {
                var receiver = ((MemberAccessExpressionSyntax)call.Expression).Expression;

                // services.AddCarter(); — the statement goes; return services.AddCarter(); or
                // services.AddX().AddCarter(); — the receiver stays, what it returns the same collection.
                if (call.Parent is ExpressionStatementSyntax statement && receiver is IdentifierNameSyntax or MemberAccessExpressionSyntax)
                {
                    var (start, length) = SpanEdits.Lines(text, statement.Span);
                    edits.Add((start, length, string.Empty));
                }
                else
                {
                    edits.Add((receiver.Span.End, call.Span.End - receiver.Span.End, string.Empty));
                }
            }

            Files.Write(file, SpanEdits.Apply(text, edits));
        }
    }

    /// <summary>
    /// Where a call is not on its line as the file is — it is in the body of the program's own builder method, which
    /// join writes in place of the call there —, what says so: arcade's "AddArcadeServiceDefaults is called here" stood on
    /// `var builder = ArcadeHost.CreateBuilder(args, DbTlsMode.VerifyServerCertificate);` (arcade).
    /// </summary>
    private string InBuilder(string file, int line, string name)
    {
        var full = Path.Combine(root, file);
        if (!File.Exists(full) || File.ReadAllLines(full) is not { } lines || line < 1 || line > lines.Length || lines[line - 1].Contains(name, StringComparison.Ordinal))
        {
            return string.Empty;
        }

        return $" — not in this line's text: in the body of the builder method it calls ({lines[line - 1].Trim()}), which join writes in place of the call, its arguments that body's parameters";
    }

    /// <summary>
    /// A section of the host's program in an order every program's keeps: a statement after all that came before it in any
    /// program — arcade's dice called AddGameHealthChecker("dice") before ConfigureArcadeServices, which admin's program had
    /// placed first, and the shared method, which reads the collection, took the host for no game.
    /// Programs that agree give the order they gave before; where two put statements in opposite orders, the first
    /// program's stands and a line names them.
    /// </summary>
    private void KeepEachOrder(List<Moved> section, List<(string Service, List<Moved> Items)> sequences)
    {
        var index = new Dictionary<Moved, int>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < section.Count; i++)
        {
            index[section[i]] = i;
        }

        var next = section.ToDictionary<Moved, Moved, List<(Moved To, string Service)>>(item => item, _ => [], ReferenceEqualityComparer.Instance);
        var incoming = section.ToDictionary<Moved, Moved, int>(item => item, _ => 0, ReferenceEqualityComparer.Instance);
        foreach (var (service, items) in sequences)
        {
            var known = items.Where(index.ContainsKey).ToList();
            for (var i = 1; i < known.Count; i++)
            {
                if (!ReferenceEquals(known[i - 1], known[i]) && !next[known[i - 1]].Any(edge => ReferenceEquals(edge.To, known[i])))
                {
                    next[known[i - 1]].Add((known[i], service));
                    incoming[known[i]]++;
                }
            }
        }

        var ordered = new List<Moved>();
        var left = new SortedSet<int>(Enumerable.Range(0, section.Count));
        while (left.Count > 0)
        {
            var free = left.Where(i => incoming[section[i]] == 0).Cast<int?>().FirstOrDefault();
            if (free is null)
            {
                // Opposite orders: the earlier of the order before stands, said with the two statements and whose programs
                // put them how — MultiShop's line named two places of one program and not the other; run-aspnetcore's said
                // "keeps the first program's" of an order that was not.
                var stuck = left.Select(i => section[i]).ToList();
                free = left.Min;
                var first = section[free.Value];
                var pair = stuck.Where(other => !ReferenceEquals(other, first))
                    .Select(other => (Other: other,
                        Ahead: sequences.FirstOrDefault(sequence => Before(sequence.Items, first, other)).Service,
                        Behind: sequences.FirstOrDefault(sequence => Before(sequence.Items, other, first)).Service))
                    .FirstOrDefault(candidate => candidate.Ahead is not null && candidate.Behind is not null);
                // The one the host's program has first as written: what handles every module's errors goes to the front of the
                // pipeline after this — run-aspnetcore's line said MapCarter() first, and UseExceptionHandler stood ahead.
                var hostFirst = pair.Other is not null && ProgramParts.Stage(pair.Other.Text) < ProgramParts.Stage(first.Text) ? pair.Other : first;
                report.Notes.Add(pair.Other is not null
                    ? $"{Short(first)} and {Short(pair.Other)}: {pair.Ahead}'s program has the first ahead, {pair.Behind}'s the second — opposite orders; the host's program has {Short(hostFirst)} first; see that it is the order the shared code needs"
                    : $"{string.Join(", ", stuck.Take(6).Select(Short))}: the services' programs have these statements in opposite orders — the host's program has them in this order; see that it is the order the shared code needs");
            }

            var item = section[free.Value];
            left.Remove(free.Value);
            ordered.Add(item);
            foreach (var (to, _) in next[item])
            {
                incoming[to]--;
            }
        }

        // One line a section, each statement that moved ahead with what it passed (arcade: 14 such lines were noise).
        var moved = new List<string>();
        for (var i = 0; i < ordered.Count; i++)
        {
            var overtaken = ordered.Skip(i + 1).Where(other => index[other] < index[ordered[i]]).Select(Short).ToList();
            if (overtaken.Count > 0)
            {
                moved.Add($"{Short(ordered[i])} before {overtaken[0]}{(overtaken.Count > 1 ? $" and {(overtaken.Count - 1).ToString(CultureInfo.InvariantCulture)} more" : string.Empty)}");
            }
        }

        if (moved.Count > 0)
        {
            report.Notes.Add($"the host's program keeps each service's order — a statement after all that came before it in any program, so these come earlier than in the first program: {string.Join("; ", moved)}");
        }

        section.Clear();
        section.AddRange(ordered);

        static bool Before(List<Moved> items, Moved one, Moved other) =>
            items.FindIndex(item => ReferenceEquals(item, one)) is var at and >= 0 && items.FindIndex(item => ReferenceEquals(item, other)) is var then and >= 0 && at < then;

        // A statement by its text, short, and its place: ms-sample read "ahead of where … and 4 more" without the statements.
        static string Short(Moved item) =>
            $"{(Regex.Replace(item.Text.Trim(), @"\s+", " ") is var text && text.Length > 80 ? text[..80] + "…" : text)} ({item.Origin})";
    }

    /// <summary>Each pipeline statement's side of routing and authentication in its program, by the host's statement.</summary>
    private readonly Dictionary<Moved, int> pipelineSides = [];

    /// <summary>Whether the joined code registers antiforgery: the host's UseAntiforgery() goes after its authentication.</summary>
    private bool antiforgeryRegistered;

    /// <summary>UseAuthentication, UseAuthorization, UseAntiforgery that the services with middleware between routing and them called.</summary>
    private readonly HashSet<string> betweenAuthentication = new(StringComparer.Ordinal);

    /// <summary>What registers antiforgery's services: AddAntiforgery, MVC with views, Razor Pages, Razor components.</summary>
    [GeneratedRegex(@"\.Add(?:Antiforgery|ControllersWithViews|RazorPages|RazorComponents|Mvc)\b")]
    private static partial Regex AntiforgeryServices();

    /// <summary>What registers authentication: AddAuthentication, ASP.NET Core Identity.</summary>
    [GeneratedRegex(@"\.Add(?:Authentication|Identity|DefaultIdentity)\b|\.AddIdentity<")]
    private static partial Regex AuthenticationServices();

    /// <summary>What a service with middleware between routing and authentication calls after it, in WebApplication's order.</summary>
    private static readonly string[] AuthenticationCalls = ["UseAuthentication", "UseAuthorization", "UseAntiforgery"];

    private static string BeforeRoutingNote(string origin, string? name, string service) =>
        $"{origin}: {name ?? "its block"} stood before UseRouting in {service}'s program, after the authentication WebApplication adds first there; in the host it runs before UseModuleRouting()'s authentication, without the user";

    /// <summary>The side after routing of a program that registers no authentication and calls no UseAuthentication: after routing only.</summary>
    private const int AfterRoutingOnly = 3;

    private static string SideName(int side) => side switch
    {
        0 => "before routing and authentication",
        1 => "between routing and authentication",
        AfterRoutingOnly => "after routing, in a program without authentication,",
        _ => "after routing and authentication",
    };

    /// <summary>
    /// The side of routing and authentication each pipeline statement of a program stands on: 0 before UseRouting (or before
    /// UseAuthentication, routing left to WebApplication), 1 between an explicit UseRouting and UseAuthentication/UseAuthorization,
    /// 2 after them — and every statement of a program that calls none of them, as WebApplication adds them first.
    /// </summary>
    private static Func<StatementSyntax, int> Sides(List<StatementSyntax> statements, bool authenticates)
    {
        static bool AuthenticatesToo(StatementSyntax statement) => !Regex.IsMatch(statement.ToString(), @"\bauthentication\s*:\s*false\b");
        var names = statements.Select(ProgramParts.Called).ToList();

        // Without authentication services and an explicit UseAuthentication, what stands after routing is after routing only:
        // UseModuleRouting() and WebApplication add authentication where it is registered (progcoder's gRPC services).
        var after = authenticates || names.Any(name => name is "UseAuthentication" or "UseAuthorization") ? 2 : AfterRoutingOnly;
        var routing = names.FindIndex(name => name is "UseRouting" or "UseModuleRouting");
        var authentication = names.FindIndex(name => name is "UseAuthentication" or "UseAuthorization");
        if (routing >= 0 && names[routing] == "UseModuleRouting" && AuthenticatesToo(statements[routing]))
        {
            authentication = authentication < 0 ? routing : Math.Min(authentication, routing);
        }

        return statement =>
        {
            var index = statements.IndexOf(statement);
            if (index < 0 || (routing < 0 && authentication < 0))
            {
                return index < 0 ? 0 : after;
            }

            var first = routing < 0 ? authentication : authentication < 0 ? routing : Math.Min(routing, authentication);
            return index < first ? 0
                : routing >= 0 && authentication > routing && index > routing && index < authentication ? 1
                : after;
        };
    }

    /// <summary>The host's program with the statements in: each section at its place, the usings the services' had and the host has not, ValidateModules and UseModuleRouting.</summary>
    private void WriteHostProgram(string file, ProgramParts host, List<Moved> before, List<Moved> registrations, List<Moved> pipeline, List<Moved> after, List<string> usings)
    {
        var text = Files.ReadAllText(file);
        var newLine = Markers.NewLineOf(text);
        var hostStatements = host.Root.Members.OfType<GlobalStatementSyntax>().Select(global => global.Statement).ToList();
        var routing = hostStatements.FirstOrDefault(statement => ProgramParts.Called(statement) == "UseModuleRouting");

        // The pipeline in the order one process needs: what handles every module's errors first, then
        // the services' middleware as they had it, the modules' routing, and last what ends the
        // pipeline or needs routing before it (Ocelot, UseEndpoints, a SPA) — MultiShop's gateway
        // answered every request before the modules' endpoints.
        // arcade: UseModuleRouting() — routing, authentication, authorization — was written after every service's
        // middleware, and promo's UseRPS, after UseAuthentication in its program, limited by IP, not by the player. Each
        // statement goes on the side of them it stood on in its program.
        var front = pipeline.Where(statement => ProgramParts.Stage(statement.Text) < 0).ToList();
        var tail = pipeline.Where(statement => ProgramParts.Stage(statement.Text) > 0).OrderBy(statement => ProgramParts.Stage(statement.Text)).ToList();
        var middle = pipeline.Where(statement => ProgramParts.Stage(statement.Text) == 0).ToList();
        var ahead = middle.Where(statement => pipelineSides.GetValueOrDefault(statement) == 0).ToList();
        var between = middle.Where(statement => pipelineSides.GetValueOrDefault(statement) == 1).ToList();
        var behind = middle.Where(statement => pipelineSides.GetValueOrDefault(statement) >= 2).ToList();
        pipeline.Clear();
        pipeline.AddRange(front.Concat(ahead));

        // The UseModuleRouting() of a host join made in this run is join's own: where services had middleware between routing
        // and authentication, the three-part form takes its place (progcoder's Monolith). A host's own is the owner's.
        var replaced = routing is not null && report.HostCreated && between.Count > 0 &&
                       routing.ToString().Trim() == $"{host.App}.UseModuleRouting();" ? routing : null;

        // The host's own UseAntiforgery(), in a program that leaves routing to WebApplication: before the UseModuleRouting()
        // join writes, it sees no endpoint and checks nothing, and UseModuleRouting() — or the three-part form's — adds
        // antiforgery after authentication. eShop's WebApp: two UseAntiforgery() in the joined pipeline.
        var ownAntiforgery = routing is null && !hostStatements.Any(statement => ProgramParts.Called(statement) == "UseRouting")
            ? hostStatements.Where(statement => statement.ToString().Trim() == $"{host.App}.UseAntiforgery();").ToList()
            : [];
        foreach (var statement in ownAntiforgery)
        {
            report.Steps.Add($"{Relative(file)}:{statement.Line().ToString(CultureInfo.InvariantCulture)}: {host.App}.UseAntiforgery() taken out — before UseModuleRouting() it sees no endpoint; UseModuleRouting() adds antiforgery after authentication");
        }
        if (routing is null || replaced is not null)
        {
            // FusionModules' extension: a host of its own may not import it (ms-sample's ModulesHost).
            if (!host.Root.Usings.Any(directive => directive.Name?.ToString() == "FusionModules"))
            {
                usings.Add("using FusionModules;");
            }

            if (between.Count == 0)
            {
                pipeline.Add(new Moved($"{host.App}.UseModuleRouting();", "join: the modules' endpoints routed by FusionModules", "routing"));
            }
            else
            {
                // What stood between routing and authentication stays there (progcoder's UseSerilogReqLogging, eShop's
                // UseIdentityServer): routing alone, that middleware, then what those services called — antiforgery last,
                // never before authentication.
                pipeline.Add(new Moved($"{host.App}.UseModuleRouting(authentication: false, authorization: false, antiforgery: false);", "join: the modules' endpoints routed by FusionModules", "routing"));
                pipeline.AddRange(between);
                // Antiforgery after authentication, as WebApplication puts it: where a service called it, or where the joined
                // code registers it (MVC with views, Razor Pages, Razor components) — UseModuleRouting's own would stand
                // before authentication here, its tokens checked without the user. A module without it is not affected:
                // the middleware checks only endpoints that ask for it.
                if (antiforgeryRegistered || ownAntiforgery.Count > 0)
                {
                    betweenAuthentication.Add("UseAntiforgery");
                }

                foreach (var call in AuthenticationCalls.Where(betweenAuthentication.Contains))
                {
                    pipeline.Add(new Moved($"{host.App}.{call}();", "join: what the services called after their middleware between routing and it", "routing"));
                }
            }

            pipeline.AddRange(behind);
            pipeline.AddRange(tail);
            tail.Clear();
        }
        else
        {
            // The host's own UseModuleRouting(): what stood after routing goes after it, with what needs routing.
            foreach (var statement in between)
            {
                report.Notes.Add($"{statement.Origin}: stood between routing and authentication in its program; the host's own UseModuleRouting() authenticates before it");
            }

            tail.InsertRange(0, between.Concat(behind));
        }

        // A blank line after a block's closing brace, as programs are written and as analyzers ask (StyleCop's SA1513).
        string Block(IReadOnlyList<Moved> statements) => string.Concat(statements.Select(statement =>
            statement.Text.ReplaceLineEndings(newLine) + newLine + (statement.Text.TrimEnd().EndsWith('}') ? newLine : string.Empty)));
        var edits = new List<(int Position, string Text)>();
        if (before.Count > 0)
        {
            edits.Add((host.Create.SpanStart, Block(before)));
        }

        // ValidateModules on the builder, where FusionModules' generator writes it for the host.
        if (generator && !host.Create.ToString().Contains("ValidateModules", StringComparison.Ordinal) &&
            host.Create is LocalDeclarationStatementSyntax { Declaration.Variables: [{ Initializer.Value: { } created }] })
        {
            edits.Add((created.Span.End, ".ValidateModules()"));
        }

        if (registrations.Count > 0)
        {
            edits.Add((host.Build.SpanStart, Block(registrations)));
        }

        if (pipeline.Count > 0)
        {
            edits.Add(((routing ?? host.Run).SpanStart, Block(pipeline)));
        }

        // The host's UseModuleRouting() the three-part form replaces: its line goes, after the pipeline inserted before it.
        if (replaced is not null)
        {
            edits.Add((replaced.FullSpan.End, string.Empty));
        }

        if (tail.Count > 0)
        {
            edits.Add((routing!.FullSpan.End, (text[..routing.FullSpan.End].EndsWith('\n') ? string.Empty : newLine) + Block(tail)));
        }

        if (after.Count > 0)
        {
            edits.Add((host.Run.FullSpan.End, (text[..host.Run.FullSpan.End].EndsWith('\n') ? string.Empty : newLine) + Block(after)));
        }

        foreach (var statement in ownAntiforgery)
        {
            edits.Add((statement.FullSpan.End, string.Empty));
        }

        // From the end, so that the earlier positions stand.
        foreach (var (position, inserted) in edits.OrderByDescending(edit => edit.Position))
        {
            text = text.Insert(position, inserted);
            if (replaced is not null && position == replaced.FullSpan.End && inserted.Length == 0)
            {
                text = text.Remove(replaced.SpanStart, replaced.FullSpan.End - replaced.SpanStart);
            }

            if (inserted.Length == 0 && ownAntiforgery.FirstOrDefault(statement => statement.FullSpan.End == position) is { } own)
            {
                text = text.Remove(own.FullSpan.Start, own.FullSpan.Length);
            }
        }

        var present = host.Root.Usings.Select(directive => directive.ToString().Trim()).ToHashSet(StringComparer.Ordinal);
        var missing = usings.Distinct(StringComparer.Ordinal).Where(directive => !present.Contains(directive) && !directive.StartsWith("global ", StringComparison.Ordinal)).ToList();
        if (missing.Count > 0)
        {
            var insertAt = host.Root.Usings.Count > 0 ? host.Root.Usings.Last().FullSpan.End : 0;
            text = text.Insert(insertAt, string.Concat(missing.Select(directive => directive + newLine)));
            addedUsings.UnionWith(missing);
        }

        Files.Write(file, text);

        // Where each moved statement stands now: a build error at one of its lines names where it came from.
        // In the order they were inserted, which is the program's: a first line many statements share
        // (builder.Services) is found after the statement before it.
        var lines = text.Split('\n').Select(line => line.TrimEnd('\r')).ToArray();
        var from = 0;
        foreach (var statement in before.Concat(registrations).Concat(pipeline).Concat(tail).Concat(after))
        {
            var own = statement.Text.ReplaceLineEndings("\n").Split('\n');
            var index = Enumerable.Range(from, Math.Max(0, lines.Length - from - own.Length + 1))
                .FirstOrDefault(start => own.Select((line, offset) => lines[start + offset] == line).All(same => same), -1);
            if (index < 0)
            {
                continue;
            }

            for (var line = 0; line < own.Length; line++)
            {
                hostOrigins[index + 1 + line] = (statement.Origin, statement.Into);
            }

            from = index + own.Length;
        }
    }

    /// <summary>The statements of a module's Configure, each with its origin: what the host's pipeline runs of the module's.</summary>
    private List<(string Text, string Origin)> ModuleConfigure(string directory)
    {
        foreach (var (file, module) in ModuleClass.Below(directory).Take(1))
        {
            return [.. module.Members.OfType<MethodDeclarationSyntax>()
                .Where(method => method.Identifier.ValueText == "Configure" && method.Modifiers.Any(SyntaxKind.OverrideKeyword))
                .SelectMany(method => method.Body?.Statements.Select(statement => (SyntaxNode)statement) ?? (method.ExpressionBody is { } arrow ? [arrow.Expression] : []))
                .Select(node => (Text: node is StatementSyntax ? node.ToString() : node + ";", Origin: $"{Relative(file)}:{node.Line().ToString(CultureInfo.InvariantCulture)}"))];
        }

        return [];
    }

    /// <summary>The solution's own extension methods a module's ConfigureServices calls, by name.</summary>
    private static List<string> OwnCallsInModule(string directory, Dictionary<string, List<(string Receiver, int Parameters)>> own)
    {
        foreach (var (_, module) in ModuleClass.Below(directory).Take(1))
        {
            return [.. module.Members.OfType<MethodDeclarationSyntax>()
                .Where(method => method.Identifier.ValueText == "ConfigureServices")
                .SelectMany(method => ((SyntaxNode?)method.Body ?? method.ExpressionBody)?.DescendantNodes().OfType<InvocationExpressionSyntax>() ?? [])
                .Select(call => call.Expression is MemberAccessExpressionSyntax access ? access.Name.Identifier.ValueText : null)
                .OfType<string>().Where(own.ContainsKey).Distinct(StringComparer.Ordinal)];
        }

        return [];
    }

    /// <summary>The app's calls of a block when each maps endpoints (Map…) and none adds middleware: their names; else none.</summary>
    private static List<string> OnlyMaps(StatementSyntax block, string app)
    {
        var calls = block.DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Select(call => call.Expression is MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax receiver, Name: var called } && receiver.Identifier.ValueText == app ? called.Identifier.ValueText : null)
            .OfType<string>().ToList();
        return calls.Count > 0 && calls.All(called => called.StartsWith("Map", StringComparison.Ordinal))
            ? [.. calls.Distinct(StringComparer.Ordinal).Select(called => called + "()")]
            : [];
    }

    /// <summary>
    /// Where in a service's module a statement of its program goes when the host cannot compile it:
    /// the module's method (ConfigureServices or Configure) at its line, or its class where it has none.
    /// </summary>
    /// <summary>app.MapRazorComponents&lt;App&gt;(), with what is chained to it.</summary>
    private static bool MapsBlazor(StatementSyntax statement) =>
        statement is ExpressionStatementSyntax && statement.DescendantNodes().OfType<GenericNameSyntax>().Any(name => name.Identifier.ValueText == "MapRazorComponents" && name.Parent is MemberAccessExpressionSyntax);

    /// <summary>Whether the root component a mapping names is a .razor file of the project's own.</summary>
    private static bool OwnComponent(StatementSyntax statement, string directory) =>
        statement.DescendantNodes().OfType<GenericNameSyntax>().First(name => name.Identifier.ValueText == "MapRazorComponents").TypeArgumentList.Arguments is [{ } component] &&
        component.ToString().Split('.', ':')[^1] is var type && SourceTree.Files(directory, "*.razor").Any(file => Path.GetFileNameWithoutExtension(file) == type);

    private string ModulePlace(string directory, string method)
    {
        if (ModuleClass.Below(directory).FirstOrDefault() is { File: { } file, Class: { } module })
        {
            var name = module.Identifier.ValueText;
            return module.Members.OfType<MethodDeclarationSyntax>().FirstOrDefault(declared => declared.Identifier.ValueText == method && declared.Modifiers.Any(SyntaxKind.OverrideKeyword)) is { } there
                ? $"{name}.{method} in {Relative(file)}:{there.Identifier.Line().ToString(CultureInfo.InvariantCulture)}"
                : $"a new override of {method} in {name}, {Relative(file)}:{module.Keyword.Line().ToString(CultureInfo.InvariantCulture)}";
        }

        return $"the module's {method}";
    }

    [GeneratedRegex(@"Filters\s*\.\s*Add\s*(<\s*AuthorizeFilter\s*>|\(\s*new\s+(Microsoft\.AspNetCore\.Mvc\.Authorization\.)?AuthorizeFilter\b)")]
    private static partial Regex GlobalAuthorizeFilter();

    /// <summary>
    /// What to write in place of a global AuthorizeFilter, by its places (MultiShop):
    /// the attribute with the policy's schemes — known from the policy's builder, not "..." —, the
    /// service's controllers that lack one, the line of the filter, and the policy's local that only
    /// the filter read, which would go into the host's program dead.
    /// </summary>
    private string AuthorizeFilterDo(string program, StatementSyntax statement)
    {
        string At(SyntaxNode node) => $"{Relative(program)}:{node.Line().ToString(CultureInfo.InvariantCulture)}";
        var filter = statement.DescendantNodes().OfType<InvocationExpressionSyntax>().FirstOrDefault(call => GlobalAuthorizeFilter().IsMatch(call.ToString()) && call.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Add" });

        // The service's controllers that say nothing of authorization themselves.
        var controllers = new List<string>();
        foreach (var file in SourceTree.Files(Path.GetDirectoryName(program)!, "*.cs"))
        {
            var lines = Files.ReadAllLines(file);
            for (var index = 0; index < lines.Length; index++)
            {
                if (ControllerClass().IsMatch(lines[index]) &&
                    !lines.Skip(Math.Max(0, index - 4)).Take(Math.Min(index, 4)).Any(line => line.Contains("[Authorize", StringComparison.Ordinal) || line.Contains("[AllowAnonymous", StringComparison.Ordinal)))
                {
                    controllers.Add($"{Relative(file)}:{(index + 1).ToString(CultureInfo.InvariantCulture)}");
                }
            }
        }

        var on = controllers.Count == 0 ? string.Empty : $" ({string.Join(", ", controllers.Take(8))}{(controllers.Count > 8 ? $" and {(controllers.Count - 8).ToString(CultureInfo.InvariantCulture)} more" : string.Empty)})";
        return $"Make this service's controllers{on} authorize as the filter did, and take the filter out of the statement at {(filter is null ? At(statement) : At(filter))}; then run join again.";
    }

    [GeneratedRegex(@"\bclass\s+\w+\s*(?:<[^>]*>)?\s*:\s*(?:[\w.]+\.)?(?:ControllerBase|Controller)\b")]
    private static partial Regex ControllerClass();

    [GeneratedRegex(@"\b(ContentRootPath|ContentRootFileProvider|WebRootPath|WebRootFileProvider)\b")]
    private static partial Regex ContentRoot();

    /// <summary>The namespaces a project imports for every file: its &lt;Using&gt; items and its sources' <c>global using</c> directives, as plain usings.</summary>
    private static IEnumerable<string> GlobalUsings(string projectPath)
    {
        var fromProject = (Files.Exists(projectPath) ? ProjectFile.Load(projectPath).Items("Using") : []).Where(name => name.Length > 0).Select(name => $"using {name};");
        var fromSources = SourceTree.Files(Path.GetDirectoryName(projectPath)!, "*.cs")
            .SelectMany(file => GlobalUsing().Matches(Files.ReadAllText(file)).Select(match => $"using {match.Groups["rest"].Value.Trim()};"));
        return fromProject.Concat(fromSources).Distinct(StringComparer.Ordinal).ToList();
    }

    [GeneratedRegex(@"^\s*global\s+using\s+(?<rest>[^;]+);", RegexOptions.Multiline)]
    private static partial Regex GlobalUsing();

    /// <summary>A statement's text with the locals renamed: identifiers only, never a member's name.</summary>
    private static string Renamed(SyntaxNode statement, IReadOnlyDictionary<string, string> renames)
    {
        var tokens = statement.DescendantTokens()
            .Where(token => token.IsKind(SyntaxKind.IdentifierToken) && renames.ContainsKey(token.ValueText) &&
                            !(token.Parent is IdentifierNameSyntax name && name.Parent is MemberAccessExpressionSyntax access && access.Name == name))
            .ToList();
        return statement.ReplaceTokens(tokens, (token, _) => SyntaxFactory.Identifier(token.LeadingTrivia, renames[token.ValueText], token.TrailingTrivia)).ToString();
    }

    /// <summary>The leftmost name of a chain of calls and members: builder of builder.Services.AddApiVersioning(…).</summary>
    private static string? OfBuilder(ExpressionSyntax? expression) => expression switch
    {
        IdentifierNameSyntax name => name.Identifier.ValueText,
        MemberAccessExpressionSyntax access => OfBuilder(access.Expression),
        InvocationExpressionSyntax call => OfBuilder(call.Expression),
        ElementAccessExpressionSyntax element => OfBuilder(element.Expression),
        _ => null,
    };

    /// <summary>The locals statements declare at their top level.</summary>
    private static IEnumerable<string> Declared(IEnumerable<StatementSyntax> statements) =>
        statements.OfType<LocalDeclarationStatementSyntax>().SelectMany(declaration => declaration.Declaration.Variables).Select(variable => variable.Identifier.ValueText);

    /// <summary>
    /// The first method of the solution's own the statement calls that the service's code reaches in some
    /// files and the other modules' code declares in others: one name, two methods, ambiguous where every
    /// module is in reach. Null when there is none.
    /// </summary>
    private string? Ambiguous(StatementSyntax statement, IReadOnlyList<string> reach, IReadOnlyList<string> allReach, Dictionary<string, List<(string Receiver, int Parameters)>> own)
    {
        foreach (var name in statement.DescendantNodes().OfType<InvocationExpressionSyntax>()
                     .Select(call => call.Expression is MemberAccessExpressionSyntax access ? access.Name.Identifier.ValueText : null)
                     .OfType<string>().Where(own.ContainsKey).Distinct(StringComparer.Ordinal))
        {
            var mine = reach.SelectMany(directory => DeclaredIn(directory).GetValueOrDefault(name) ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (mine.Count > 0 && allReach.SelectMany(directory => DeclaredIn(directory).GetValueOrDefault(name) ?? []).Any(file => !mine.Contains(file)))
            {
                return name;
            }
        }

        return null;
    }

    /// <summary>A statement's text without its whitespace: two programs' one call, however laid out, are one.</summary>
    private static string Normalize(string text) => Regex.Replace(text, @"\s+", string.Empty);

    /// <summary>A statement in a message: on one line, a long one — a local function whole — by its start.</summary>
    private static string Shown(StatementSyntax statement)
    {
        var line = Regex.Replace(statement.ToString(), @"\s+", " ");
        return line.Length > 120 ? line[..100].TrimEnd() + " …" : line;
    }

    /// <summary>
    /// The Do of one call text with a local each program declares: eShop's AddDefaultOpenApi(withApiVersioning) in three programs,
    /// each 'withApiVersioning' the same AddApiVersioning(…) — told only "with what every module needs of it",
    /// its owner wrote a method for it. The same expression in each program: that it is, and the expression; other ones: each value and its place.
    /// </summary>
    private string LocalsDo(string name, List<string> locals, string program, string firstProgram)
    {
        var values = locals.Select(local => (Local: local, Here: LocalValue(program, local), There: LocalValue(firstProgram, local))).ToList();
        if (values.Count > 0 && values.All(value => value.Here is not null && value.There is not null && Normalize(value.Here.Value.Value) == Normalize(value.There.Value.Value)))
        {
            return $"Make {name} called once in the host, with {string.Join(", ", values.Select(value => $"'{value.Local}'"))} written as the expression {(values.Count == 1 ? "it holds" : "each holds")}, the same in each program: " +
                   $"{string.Join("; ", values.Select(value => (values.Count == 1 ? string.Empty : $"'{value.Local}' ") + value.Here!.Value.Value))}; then run join again.";
        }

        var known = values.Where(value => value.Here is not null || value.There is not null)
            .Select(value => $"'{value.Local}' is {string.Join(", ", new[] { value.There, value.Here }.OfType<(string Value, string Place)>().Select(item => $"{item.Value} at {item.Place}"))}").ToList();
        return $"Make {name} called once in the host, with what every module needs of it{(known.Count > 0 ? $" — {string.Join("; ", known)}" : string.Empty)}; then run join again.";
    }

    /// <summary>A local of a program's top-level statements: its initializer, comments out, on one line, and the declaration's place; null where none.</summary>
    private (string Value, string Place)? LocalValue(string program, string local)
    {
        var full = Path.GetFullPath(Path.Combine(root, program));
        if ((programTexts.TryGetValue(full, out var read) ? read : Files.Exists(full) ? Files.ReadAllText(full) : null) is not { } text)
        {
            return null;
        }

        var variable = CSharpSyntaxTree.ParseText(text).GetCompilationUnitRoot().Members.OfType<GlobalStatementSyntax>()
            .Select(global => global.Statement).OfType<LocalDeclarationStatementSyntax>()
            .SelectMany(declaration => declaration.Declaration.Variables).FirstOrDefault(candidate => candidate.Identifier.ValueText == local);
        if (variable?.Initializer?.Value is not { } value)
        {
            return null;
        }

        var bare = value.ReplaceTrivia(value.DescendantTrivia().Where(trivia => trivia.IsKind(SyntaxKind.SingleLineCommentTrivia) || trivia.IsKind(SyntaxKind.MultiLineCommentTrivia)), (_, _) => default);
        var shown = Regex.Replace(bare.ToString(), @"\s+", " ").Trim();
        return (shown.Length > 200 ? shown[..180] + "…" : shown, $"{program}:{variable.Line().ToString(CultureInfo.InvariantCulture)}");
    }

    /// <summary>
    /// The extension methods the solution's own code declares: a call of one of them is the solution's,
    /// a call of any other a package's (rule 11). By the declaration's name, as the solution writes it.
    /// </summary>
    private Dictionary<string, List<(string Receiver, int Parameters)>> OwnExtensionMethods()
    {
        // The index's own answer once a version of the files: asked for each statement.
        if (ownExtensions is not { } known || known.Of != Code.Extensions)
        {
            ownExtensions = known = (Code.Extensions, Code.Extensions.ToDictionary(named => named.Key, named => named.Select(method => (method.ReceiverType, method.MostArguments)).ToList(), StringComparer.Ordinal));
        }

        return known.Methods;
    }

    private (ILookup<string, ExtensionMethod> Of, Dictionary<string, List<(string Receiver, int Parameters)>> Methods)? ownExtensions;

    /// <summary>
    /// Whether a call of this name returns the builder it is called on, so that a call chained after it is on the
    /// application too. A package's middleware method does by convention (UseStaticFiles, UseSwaggerUI); the solution's
    /// own does only when each extension method of that name it declares returns its receiver's type or an
    /// application builder — a UseX that returns another builder ends the chain on the application.
    /// </summary>
    private bool ReturnsItsBuilder(string name)
    {
        return Code.Extensions[name].All(method => ExtensionMethod.Bare(method.Method.ReturnType) is var returned &&
            (returned == method.ReceiverType || returned is "IApplicationBuilder" or "WebApplication"));
    }

    /// <summary>Per directory, the solution's declarations in it — types and extension methods — by name, each with its files.</summary>
    private readonly Dictionary<string, Dictionary<string, List<string>>> declarations = new(StringComparer.OrdinalIgnoreCase);

    private Dictionary<string, List<string>> DeclaredIn(string directory)
    {
        if (declarations.TryGetValue(directory, out var known))
        {
            return known;
        }

        var found = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        // A component's file declares its class by its name (App.razor's App).
        foreach (var file in SourceTree.Files(directory, "*.razor"))
        {
            var component = Path.GetFileNameWithoutExtension(file);
            (found.TryGetValue(component, out var files) ? files : found[component] = []).Add(file);
        }

        foreach (var file in SourceTree.Files(directory, "*.cs"))
        {
            foreach (var name in Code.NamesOf(file))
            {
                (found.TryGetValue(name, out var files) ? files : found[name] = []).Add(file);
            }
        }

        return declarations[directory] = found;
    }

    /// <summary>
    /// Where the names a statement uses are declared, as its project reaches them: "" when it names
    /// none of the solution's, else each name with its files — two texts alike, two such sets unlike,
    /// are two statements.
    /// </summary>
    private string Identity(StatementSyntax statement, IReadOnlyList<string> reach) =>
        string.Concat(statement.DescendantTokens().Where(token => token.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.IdentifierToken)).Select(token => token.ValueText)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(name => Identity(name, reach)));

    private string Identity(string name, IReadOnlyList<string> reach)
    {
        var files = reach.SelectMany(directory => DeclaredIn(directory).GetValueOrDefault(name) ?? []).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        return files.Count == 0 ? string.Empty : $"\u0001{name}@{string.Join(",", files)}";
    }

    /// <summary>
    /// Whether a statement calls the solution's own method rather than a package's of the same name:
    /// by the name, then — where the text shows them — by the receiver (builder.Services, the builder,
    /// the application) and the number of arguments. Where the text does not show which, it is the
    /// solution's, and a line of the output says so.
    /// </summary>
    private bool Own(StatementSyntax statement, ProgramParts parts, Dictionary<string, List<(string Receiver, int Parameters)>> own, string origin)
    {
        if (ProgramParts.FirstCall(statement) is not { Expression: MemberAccessExpressionSyntax access } call ||
            !own.TryGetValue(access.Name.Identifier.ValueText, out var declared))
        {
            return false;
        }

        var name = access.Name.Identifier.ValueText;
        var receiver = access.Expression.ToString();
        // The application's Services are its provider, the builder's a collection: progcoder's
        // `await host.Services.RegisterJobsAsync()` (this IServiceProvider) was "a package's", went into
        // the host's program and failed its build a run later.
        string[]? receivers = receiver == $"{parts.App}.Services" ? ["IServiceProvider"]
            : receiver.EndsWith(".Services", StringComparison.Ordinal) ? ["IServiceCollection"]
            : receiver == parts.Builder ? ["WebApplicationBuilder", "IHostApplicationBuilder"]
            : receiver == parts.App ? ["WebApplication", "IApplicationBuilder", "IEndpointRouteBuilder", "IHost"]
            : null;
        if (receivers is null)
        {
            report.Steps.Add($"{origin}: {name} is taken for the solution's own (its declaration and a package's would both fit what the text shows)");
            return true;
        }

        var arguments = call.ArgumentList.Arguments.Count;
        // simple-store: AddServiceDefaults<TBuilder>(this TBuilder builder) is the solution's — its receiver a type parameter.
        if (declared.Any(method => (receivers.Contains(method.Receiver, StringComparer.Ordinal) || TypeParameter().IsMatch(method.Receiver)) && arguments <= method.Parameters))
        {
            return true;
        }

        report.Steps.Add($"{origin}: {name} is a package's — the solution's {name} takes {string.Join(" or ", declared.Select(method => method.Receiver).Distinct(StringComparer.Ordinal))} and other arguments (rule 11: idempotent)");
        return false;
    }

    /// <summary>A receiver that is a type parameter by its name: T, TBuilder.</summary>
    [GeneratedRegex(@"^T([A-Z]\w*)?$")]
    private static partial Regex TypeParameter();
}
