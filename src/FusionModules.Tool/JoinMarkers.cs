using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FusionModules.Tool;

/// <summary>
/// Part of <see cref="Joiner"/>: what the joined host composes otherwise than its modules' services
/// did after convert, written in the code as MODULE-JOIN markers of join's own kinds (join-…) — the
/// same blocks convert writes: the problem, one instruction, the places, "Then delete this comment."
/// Each run takes join's markers out in memory and writes them anew; convert's it leaves alone.
/// </summary>
internal sealed partial class Joiner
{
    /// <summary>The comparison's sections a difference line starts with, longest first.</summary>
    private static readonly string[] Sections =
    [
        "framework registrations", "authentication scheme", "hosted service", "health check", "registration", "endpoint", "static file", "DbContext", "error", "status", "environment", "model",
    ];

    /// <summary>join's markers of the solution taken out of its files, in the overlay: they are written anew from what is found now.</summary>
    private void StripJoinMarkers()
    {
        foreach (var file in SourceTree.Files(root))
        {
            var text = Files.ReadAllText(file);
            if (text.Contains(Markers.Tag, StringComparison.Ordinal) && Markers.Strip(text, Markers.IsJoins) is { Removed: > 0 } stripped)
            {
                Files.Write(file, stripped.Text);
            }
        }
    }

    /// <summary>
    /// A card for each difference: its kind by the comparison's section, its place the line of a
    /// module's code that names what differs — the route, the type, the name — or else the module's
    /// class, else the host's program; one instruction.
    /// </summary>
    internal List<Card> DifferenceCards(IEnumerable<string> differences, IReadOnlyList<(HostInfo Host, ProjectInfo Project)> modules, string hostPath)
    {
        var cards = new List<Card>();
        // run-aspnetcore, progcoder: "+ endpoint …, which no service composed" — each service had
        // composed it; the host composed it twice, as a moved method calls AddCarter() besides the host's
        // program. Such an endpoint is that join-twice marker's, said there, not a marker of its own.
        var carterTwice = LeftOut.Where(card => card.Kind == Markers.JoinKind + "twice" && card.Title.StartsWith("AddCarter(", StringComparison.Ordinal)).ToList();
        var twiceEndpoints = new Dictionary<Card, List<string>>();
        var hostDirectory = Path.GetDirectoryName(Path.GetFullPath(hostPath))!;
        foreach (var difference in differences.Distinct(StringComparer.Ordinal))
        {
            var sign = difference.StartsWith("- ", StringComparison.Ordinal) ? '-' : difference.StartsWith("+ ", StringComparison.Ordinal) ? '+' : ' ';
            var rest = sign == ' ' ? difference : difference[2..];
            var moreOften = rest.EndsWith(Comparison.MoreOften, StringComparison.Ordinal);
            rest = moreOften ? rest[..^Comparison.MoreOften.Length] : rest;
            var section = Sections.FirstOrDefault(name => rest.StartsWith(name + " ", StringComparison.Ordinal) || rest.StartsWith(name + ":", StringComparison.Ordinal)) ?? "difference";
            var what = section == "difference" ? rest : rest[section.Length..].TrimStart(' ', ':');
            var module = modules.FirstOrDefault(candidate => Regex.IsMatch(rest, $@"(?<![\w.]){Regex.Escape(candidate.Project.AssemblyName ?? candidate.Project.Name)}(?![\w.])"));

            // A registration a shared library makes names no module's assembly: the service that composed it is the one whose
            // probe after convert has it, where one has (eShop's HttpClientAuthorizationDelegatingHandler of ServiceDefaults,
            // "which a service composed", was the host's own WebApp's).
            if (module.Project is null && sign == '-' && section == "registration" && what.Split(' ') is [_, var registered, ..] &&
                modules.Where(candidate => candidate.Host.Runtime?.Services?.Any(item => item.ServiceType == registered) == true).ToList() is [var only])
            {
                module = only;
            }

            var service = module.Host?.Service;

            // The host's own service — a service taken as the host, compared with what it composed before join —: what its own
            // code composes otherwise is the host owner's edit. eShop's WebApp moved to AddAuthToken(scheme), and a
            // join-registration marker asked to undo it. A line, with the difference.
            if (module.Project is { } hostsOwn && string.Equals(Path.GetFullPath(Path.Combine(root, hostsOwn.Path)), Path.GetFullPath(hostPath), StringComparison.OrdinalIgnoreCase))
            {
                report.Notes.Add($"{service}, the host's own service: {difference} — what the host's own code composes is its owner's decision, not compared with the service before join");
                continue;
            }

            // The same where the host was never a service here (eShop's website taken as the host without convert): a type its own
            // project declares is registered by its own code alone, as no module can reference the host.
            if (module.Project is null && section is "registration" or "hosted service" && TypeOf(section, what) is { } typed && Declarations(ShortType(typed), [hostDirectory]).Contains(NamespaceOf(typed) ?? string.Empty))
            {
                report.Notes.Add($"{Path.GetFileNameWithoutExtension(hostPath)}, the host: {difference} — what the host's own code composes is its owner's decision, not compared with what it composed before");
                continue;
            }

            if (sign == '+' && section == "endpoint" && carterTwice.Count > 0)
            {
                var twice = carterTwice.FirstOrDefault(card => service is not null && card.Services.Contains(service)) ?? carterTwice[0];
                (twiceEndpoints.TryGetValue(twice, out var list) ? list : twiceEndpoints[twice] = []).Add(what);
                continue;
            }

            var directories = (module.Project is { } project ? [project] : modules.Select(item => item.Project))
                .Select(item => Path.GetDirectoryName(Path.Combine(root, item.Path))!).ToList();
            // An endpoint by its method and path first: run-aspnetcore's GET and PUT /products were put on
            // CreateProductEndpoint's MapPost("/products") — 6 of 16 markers in another endpoint's file.
            var place = section == "endpoint" && MappedBy(what) is { } mapping ? Find(mapping, directories) : null;

            // eShop: a gRPC method's endpoint is mapped by MapGrpcService<T>() — the marker stood at the class Module line.
            place ??= section == "endpoint" && what.Contains("(grpc,", StringComparison.Ordinal) ? Find(new Regex(@"\bMapGrpcService\s*<"), directories) : null;
            var reach = (module.Project is { } own ? [own] : modules.Select(item => item.Project))
                .SelectMany(item => ProjectReferences.Reach(Path.Combine(root, item.Path))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            // progcoder: Scrutor's Decorate<IBasketRepository, …> in Basket.Infrastructure, a library the module
            // references — the marker stood at the host's UseModuleRouting; progcoder: and, the decorator found
            // after any line naming the type, at DeleteBasketCommandHandler's constructor. The Decorate first.
            if (place is null && section is "registration" or "framework registrations" && what.Contains("[Decorated]", StringComparison.Ordinal) && Needle(section, what) is { Length: > 1 } decorated)
            {
                place = Find(new Regex($@"\bDecorate\s*<\s*([\w.]+\.)?{Regex.Escape(decorated)}\b"), reach);
            }

            place ??= Needle(section, what) is { Length: > 1 } needle ? Find(needle, directories, TypeOf(section, what)) : null;
            if (place is null && section is "registration" or "framework registrations" && Needle(section, what) is { Length: > 1 } type)
            {
                place = Find(type, reach, TypeOf(section, what));
            }

            // arcade: /alive and /health, mapped by the host's own MapArcadeHealthChecks() — the marker stood at
            // UseModuleRouting. The host's statement that maps the path, itself or through a method of the solution's.
            place ??= section == "endpoint" && RouteOf().Match(what) is { Success: true } path ? HostStatementMapping(hostPath, path.Groups["path"].Value) : null;
            // Not a module's code: the host's line that maps it (MultiShop's Ocelot controllers by
            // MapControllers, the static assets by MapStaticAssets), before the module's class or UseModuleRouting.
            place ??= (section is "endpoint" or "static file" ? HostMapping(hostPath, section == "endpoint" ? what : "MapStaticAssets") : null) ?? (module.Project is not null ? ModuleClassPlace(directories) : null) ?? HostProgramPlace(hostPath);
            var kind = Markers.JoinKind + section.Replace(' ', '-').ToLowerInvariant();
            var card = new Card
            {
                Kind = kind,
                Key = $"{kind}|{difference}",
                Title = sign == '+' && moreOften
                    ? $"The joined host composes {section} {what} more often than any service did after convert — a service composed it, and something composes it again in one host"
                    : sign == '+'
                    ? $"The joined host composes {section} {what}, which no service composed after convert"
                    : $"The joined host does not compose {section} {what}, which {service ?? "a service"} composed after convert",
                Why = $"{service ?? "A module"} runs in one host now; what it composes there depends on something the host has otherwise than the service had — its name, its environment, its settings, another module's registrations or pipeline.",
                Choice = sign == '+' && moreOften
                    ? $"Make it composed once, where {What(section)} (the line below)."
                    : sign == '+'
                    ? $"Make the module add it only where the service did (the line below: where {What(section)})."
                    : $"Make the module compose it in the host as the service did (the line below: where {What(section)}).",
                OwnersEdit = true,
                StopsStart = false,
                Places = [place],
            };
            if (service is not null)
            {
                card.Services.Add(service);
            }

            // The pilot on eShop: a registration changed on purpose, and the marker asked only to undo it.
            if (section is "registration" && TypeOf(section, what) is { } changed)
            {
                card.Choice += $" If you changed it on purpose, leave the code and run join with --accept {kind} --subject \"*{changed}*\" --why \"<the reason>\".";
            }

            if (section == "static file")
            {
                card.Title = $"The joined host does not serve {what}, which a service served after convert";
                card.Why = "MapStaticAssets serves the files of the host's build: its own wwwroot and those of the libraries it references. A page that links one of these is shown without it.";
                card.Choice = "Find what the pages that link these files need: a file of a module's belongs in the module's wwwroot; a file the SDK makes for a program, in the host's project (the property or the package the service's project had).";
            }

            if (section == "DbContext")
            {
                SayHostsConnection(card, what.Split(' ')[0]);
            }

            cards.Add(card);
        }

        foreach (var (twice, endpoints) in twiceEndpoints)
        {
            var count = endpoints.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var some = string.Join("; ", endpoints.Take(3)) + (endpoints.Count > 3 ? "; …" : string.Empty);
            twice.Why += $" The joined host composes {count} endpoint(s) twice so ({some}) — each service composed them once: they go with this call.";
            report.Notes.Add($"{count} endpoint(s) the joined host composes twice ({some}): the AddCarter() of {twice.Places.FirstOrDefault()?.File}:{twice.Places.FirstOrDefault()?.Line.ToString(System.Globalization.CultureInfo.InvariantCulture)} besides the host's program's — at its join-twice marker, not markers of their own");
        }

        return cards;
    }

    /// <summary>
    /// The comparison's differences less what is not the host composing otherwise, each a line:
    /// MVC's controllers registered as services by join's own MOD0011 fix (41 markers at MultiShop);
    /// a DbContext both compose, whose connection only differs — the service was probed with its
    /// compose environment, the host with its settings (run-aspnetcore's Ordering), but not one that is
    /// the host's own key's (<see cref="HostsConnection"/>): one difference, the service's line; an endpoint the
    /// service authenticated by its default scheme and the module by its own scheme by name.
    /// </summary>
    internal List<string> WhatDiffers(List<string> differences, IEnumerable<string>? composed = null, string? hostPath = null, IReadOnlyList<(HostInfo Host, ProjectInfo Project)>? modules = null)
    {
        // What the joined host composes, each endpoint as an added line: on a rerun the host's own composition — convert
        // probes the host — has the module's endpoint as it is now, so "+ endpoint" is no difference, and "- endpoint …
        // authenticated" stood alone (eShop's 20 join-endpoint markers after RequireAuthorization(policy => …)).
        var partners = differences.Concat((composed ?? []).Select(line => $"+ endpoint {line}")).ToList();
        var kept = new List<string>();
        var controllers = 0;
        foreach (var difference in differences)
        {
            if (ControllerAsService().IsMatch(difference))
            {
                controllers++;
                continue;
            }

            if (DbContextOf().Match(difference) is { Success: true } context &&
                differences.Any(other => other[0] != difference[0] && DbContextOf().Match(other) is { Success: true } same && same.Groups["type"].Value == context.Groups["type"].Value))
            {
                var type = context.Groups["type"].Value;
                if (hostPath is not null && modules is not null &&
                    differences.Select(other => DbContextConnection().Match(other)).FirstOrDefault(other => other.Success && other.Groups["type"].Value == type) is { } composedWith &&
                    HostsConnection(type, composedWith.Groups["connection"].Value, hostPath, modules) is { } key)
                {
                    hostConnections[type] = key;
                    report.Notes.Remove(key.Note ?? string.Empty);
                    if (difference[0] == '-')
                    {
                        kept.Add(difference);
                    }

                    continue;
                }

                if (difference[0] == '-')
                {
                    report.Notes.Add($"DbContext {context.Groups["type"].Value}: the host composes it with other options than its service under the probe after convert (its connection, from the environment it was probed in) — not a difference of the code");
                }

                continue;
            }

            if (EndpointOf().Match(difference) is { Success: true } endpoint && EndpointPair(difference, endpoint, partners))
            {
                continue;
            }

            kept.Add(difference);
        }

        if (controllers > 0)
        {
            report.Steps.Add($"{controllers.ToString(System.Globalization.CultureInfo.InvariantCulture)} controller(s) registered as services in the host — MVC's activation of internal controllers, FusionModules' fix (MOD0011): not a difference");
        }

        return kept;
    }

    /// <summary>
    /// "- endpoint R (…; authenticated)" and "+ endpoint R (…; schemes=S)": the service's default
    /// scheme and the module's own by name — one authentication; a line, not a difference.
    /// </summary>
    private bool EndpointPair(string difference, Match endpoint, List<string> differences)
    {
        var other = differences.FirstOrDefault(candidate => candidate[0] != difference[0] && EndpointOf().Match(candidate) is { Success: true } match &&
                                                            match.Groups["route"].Value == endpoint.Groups["route"].Value && match.Groups["owner"].Value == endpoint.Groups["owner"].Value);
        if (other is null || EndpointOf().Match(other) is not { Success: true } pair)
        {
            return false;
        }

        var (was, now) = difference[0] == '-' ? (endpoint.Groups["auth"].Value, pair.Groups["auth"].Value) : (pair.Groups["auth"].Value, endpoint.Groups["auth"].Value);

        // "anonymous" and "no authorization": both let every caller in, and authentication runs as before — the redo's 8
        // markers on Basket's gRPC, anonymous by Bearer in the module, no authorization by its default scheme in the service
        // (0.12). They differ only under a fallback policy, which a line says.
        if (was != now && (was, now) is ("anonymous", "no authorization") or ("no authorization", "anonymous"))
        {
            if (difference[0] == '-')
            {
                report.Notes.Add($"endpoint {endpoint.Groups["route"].Value}: {was} in the service, {now} in the host — every caller let in either way; not the same only if the host sets AuthorizationOptions.FallbackPolicy, which applies to an endpoint with no authorization");
            }

            return true;
        }

        if (was != "authenticated" || !now.StartsWith("schemes=", StringComparison.Ordinal))
        {
            return false;
        }

        if (difference[0] == '-')
        {
            report.Steps.Add($"endpoint {endpoint.Groups["route"].Value}: authenticated by the service's default scheme, now by the module's own ({now}) — one authentication");
        }

        return true;
    }

    [GeneratedRegex(@"^\+ registration Transient (?<type>[\w.]+Controller) -> \k<type> \(")]
    private static partial Regex ControllerAsService();

    [GeneratedRegex(@"^[-+] DbContext (?<type>[\w.]+) \(")]
    private static partial Regex DbContextOf();

    [GeneratedRegex(@"^[-+] endpoint (?<route>.+?) \((?<owner>[^;]+); (?<auth>[^)]*)\)$")]
    private static partial Regex EndpointOf();

    /// <summary>The services join leaves out, each a marker of its own: written with join's others.</summary>
    internal List<Card> LeftOut { get; } = [];

    /// <summary>
    /// A service with FusionModules and no module — convert left its program as it was (MultiShop's
    /// Images and Payment) —: not joined, a marker at its program. A service is kept out of join by
    /// taking its FusionModules reference out.
    /// </summary>
    internal void NotJoined(InventoryDocument after, string hostPath, ConvertReport converted)
    {
        foreach (var host in after.Hosts)
        {
            var project = Path.GetFullPath(Path.Combine(root, host.Project));
            var info = after.Projects.FirstOrDefault(candidate => string.Equals(candidate.Path, host.Project, StringComparison.OrdinalIgnoreCase));
            if (info is not { OutputType: "Exe" or "WinExe", IsTestProject: false } || info.Kind == "aspire-host" ||
                string.Equals(project, Path.GetFullPath(hostPath), StringComparison.OrdinalIgnoreCase) ||
                !ProjectReferences.HasFusionModules(project) || ProcessFacts.HasModule(project))
            {
                continue;
            }

            var program = Path.Combine(Path.GetDirectoryName(project)!, "Program.cs");
            var lines = Files.Exists(program) ? Files.ReadAllLines(program) : [];
            var index = Math.Max(0, Array.FindIndex(lines, line => line.Contains("CreateBuilder", StringComparison.Ordinal)));
            var why = converted.Services.FirstOrDefault(service => string.Equals(service.Project, host.Project, StringComparison.OrdinalIgnoreCase))?.Reason ?? "convert made no module of it";
            LeftOut.Add(new Card
            {
                Kind = Markers.JoinKind + "not-joined",
                Key = $"{Markers.JoinKind}not-joined|{host.Service}",
                Title = $"{host.Service} is not joined: it references FusionModules and has no module ({why})",
                Why = $"join takes the services that are modules; {host.Service} stays a service of its own beside {Path.GetFileNameWithoutExtension(hostPath)}.",
                // MultiShop, progcoder: without the assembly's HostingStartup the class is MOD0003, and a
                // worker's project (Microsoft.NET.Sdk.Worker) imports neither namespace — two more convert runs.
                Choice = $"Make {host.Service} a module (a Module class in {Relative(Path.GetDirectoryName(project)!)}); then run convert and join again.",
                OwnersEdit = true,
                Services = [with(global::System.StringComparer.Ordinal), host.Service],
                Places = [new CardPlace { File = Relative(program), Line = index + 1, Quote = lines.ElementAtOrDefault(index)?.Trim() ?? string.Empty }],
            });
            report.Notes.Add($"{host.Service}: not joined — {why}");
        }
    }

    /// <summary>
    /// A service with a module and FusionModules that the deployment does not run — arcade's admin, dice, l18n and promo once
    /// their resources were taken out of the AppHost by the letter of an apphost problem —: join takes the services the
    /// deployment runs, and it was left out without a line, exit 0 with one module of five. A problem at its
    /// program: nothing is written.
    /// </summary>
    internal void NotDeployed(InventoryDocument after, string hostPath)
    {
        if (after.Deployment.Kind is not ("aspire" or "compose"))
        {
            return;
        }

        foreach (var info in after.Projects.Where(project => project is { OutputType: "Exe" or "WinExe", IsTestProject: false } && project.Kind != "aspire-host"))
        {
            var project = Path.GetFullPath(Path.Combine(root, info.Path));
            if (string.Equals(project, Path.GetFullPath(hostPath), StringComparison.OrdinalIgnoreCase) ||
                after.Hosts.Any(host => string.Equals(Path.GetFullPath(Path.Combine(root, host.Project)), project, StringComparison.OrdinalIgnoreCase)) ||
                !ProjectReferences.HasFusionModules(project) || !ProcessFacts.HasModule(project))
            {
                continue;
            }

            var program = Path.Combine(Path.GetDirectoryName(project)!, "Program.cs");
            var lines = Files.Exists(program) ? Files.ReadAllLines(program) : [];
            var index = Array.FindIndex(lines, line => line.Contains("CreateBuilder", StringComparison.Ordinal));
            var deployment = after.Deployment.Kind == "aspire" ? "the AppHost" : "the compose files";
            var sources = after.Deployment.Sources.Count > 0 ? $" ({string.Join(", ", after.Deployment.Sources)})" : string.Empty;
            Problem("deployment", Relative(Files.Exists(program) ? program : project),
                $"{info.Name} has a module and references FusionModules, and {deployment}{sources} does not run it: join takes the services the deployment runs, so it is not joined — and not left out on purpose either",
                "not-deployed", index >= 0 ? index + 1 : null,
                doing: $"Make {deployment} and {Relative(project)} agree on whether {info.Name} is joined; then run join again.");
        }
    }

    /// <summary>
    /// A module whose service did not start under the probe after convert: what the host composes of
    /// it is not compared — a marker at its module class, not a silent line (MultiShop, run-aspnetcore's Basket).
    /// </summary>
    private void NotCompared(string service, ProjectInfo project, string status)
    {
        var directory = Path.GetDirectoryName(Path.Combine(root, project.Path))!;
        if (ModuleClassPlace([directory]) is not { } place)
        {
            return;
        }

        LeftOut.Add(new Card
        {
            Kind = Markers.JoinKind + "not-compared",
            Key = $"{Markers.JoinKind}not-compared|{service}",
            Title = $"{service} is joined and not compared: it did not start under the probe after convert ({status})",
            Why = $"join proves a module by comparing what the host composes of it with what its service composed alone; {service} composed nothing to compare with.",
            Choice = $"Make {service} start under the probe after convert; then run convert and join again.",
            OwnersEdit = true,
            Services = [with(global::System.StringComparer.Ordinal), service],
            Places = [place],
        });
        report.Notes.Add($"{service}: not compared — it did not start under the probe after convert ({status})");
    }

    private static string What(string section) => section switch
    {
        "endpoint" => "the endpoint is mapped",
        "registration" or "framework registrations" => "the service is registered",
        "hosted service" => "the hosted service is added",
        "health check" => "the health check is added",
        "authentication scheme" => "the scheme is added",
        "DbContext" => "the context is registered",
        _ => "it comes from",
    };

    /// <summary>What to look for in the modules' code: a route's path, a type's short name, a name in quotes.</summary>
    private static string? Needle(string section, string what) => section switch
    {
        "endpoint" when RouteOf().Match(what) is { Success: true } route => route.Groups["path"].Value,
        // A factory's or an instance's registration by its service: ms-sample's "-> factory lambda" was
        // put on `var factory = new ConnectionFactory()`.
        "health check" or "authentication scheme" => what.Split(' ')[0].Trim('"'),
        _ => TypeOf(section, what) is { } type ? ShortType(type) : null,
    };

    /// <summary>The type a difference is about, by its full name as the probe gives it, without type arguments; null where it is about none.</summary>
    private static string? TypeOf(string section, string what) => (section switch
    {
        "registration" when what.Split(" -> ") is [_, var implementation, ..] && implementation.Split(' ')[0] is not ("factory" or "instance" or "lambda") => implementation.Split(' ')[0],
        "registration" when what.Split(" -> ") is [var service, ..] => service.Split(' ').ElementAtOrDefault(1) ?? service,
        "hosted service" or "DbContext" => what.Split(' ')[0],
        _ => null,
    })?.Split('[')[0].Split('<')[0].Trim();

    private static string ShortType(string type) => type.Split('[')[0].Split('<')[0].Split('.')[^1].Trim();

    private static string? NamespaceOf(string type) => type.Split('[')[0].Split('<')[0].Trim() is var name && name.LastIndexOf('.') is > 0 and var dot ? name[..dot] : null;

    /// <summary>The namespaces these directories declare a type of this name in; the global one is empty.</summary>
    private static HashSet<string> Declarations(string name, IReadOnlyList<string> directories)
    {
        var namespaces = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in directories.SelectMany(directory => SourceTree.Files(directory, "*.cs")).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var text = Files.ReadAllText(file);
            if (text.Contains(name, StringComparison.Ordinal) && Regex.IsMatch(text, $@"\b(?:class|record|struct|interface)\s+{Regex.Escape(name)}\b"))
            {
                namespaces.UnionWith(CSharpSyntaxTree.ParseText(text).GetRoot().DescendantNodes().OfType<BaseTypeDeclarationSyntax>().Where(type => type.Identifier.ValueText == name)
                    .Select(type => string.Join('.', type.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Reverse().Select(part => part.Name.ToString()))));
            }
        }

        return namespaces;
    }

    /// <summary>
    /// Whether a file that names a type by its short name means this one. False only where the file sees another type of that
    /// name, which the solution declares, and not this one's namespace: eShop's BasketService is a gRPC service of Basket and
    /// a client of the storefront, and the storefront's markers stood in Basket.
    /// </summary>
    private Func<string, bool> Means(string type)
    {
        if (NamespaceOf(type) is not { } own)
        {
            return _ => true;
        }

        var others = new Lazy<HashSet<string>>(() => Declarations(ShortType(type), [root]).Where(name => name != own && name.Length > 0).ToHashSet(StringComparer.Ordinal));
        var global = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        return file =>
        {
            if (others.Value.Count == 0)
            {
                return true;
            }

            var text = Files.Exists(file) ? Files.ReadAllText(file) : string.Empty;
            var seen = UsedNamespace().Matches(text).Select(match => match.Groups["name"].Value).ToHashSet(StringComparer.Ordinal);
            foreach (Match match in DeclaredNamespace().Matches(text))
            {
                for (var name = match.Groups["name"].Value; name.Length > 0; name = name.LastIndexOf('.') is > 0 and var dot ? name[..dot] : string.Empty)
                {
                    seen.Add(name);
                }
            }

            if (ProcessFacts.NearestProject(file, root) is { } project)
            {
                seen.UnionWith(global.TryGetValue(project, out var known) ? known : global[project] = GlobalUsings(project).Select(line => line["using ".Length..].TrimEnd(';').Trim()).ToHashSet(StringComparer.Ordinal));
            }

            return seen.Contains(own) || text.Contains(type, StringComparison.Ordinal) || !seen.Overlaps(others.Value);
        };
    }

    [GeneratedRegex(@"^\s*(?:global\s+)?using\s+(?<name>[\w.]+)\s*;", RegexOptions.Multiline)]
    private static partial Regex UsedNamespace();

    [GeneratedRegex(@"^\s*namespace\s+(?<name>[\w.]+)", RegexOptions.Multiline)]
    private static partial Regex DeclaredNamespace();

    /// <summary>An endpoint's mapping call by its method and path — MapGet("/products" —; null for several methods or none.</summary>
    private static Regex? MappedBy(string what)
    {
        var match = Regex.Match(what, @"^(?<method>GET|POST|PUT|DELETE|PATCH)\s+(?<path>/\S*)");
        if (!match.Success)
        {
            return null;
        }

        var method = match.Groups["method"].Value;
        var path = match.Groups["path"].Value;
        return new Regex($@"\bMap{method[0]}{method[1..].ToLowerInvariant()}\s*\(\s*""{Regex.Escape(path)}/?""|\b(?:Http{method[0]}{method[1..].ToLowerInvariant()})\s*\(\s*""{Regex.Escape(path.TrimStart('/'))}/?""");
    }

    /// <summary>The first line of the modules' C# that names the needle: as a string ("/orders", "db") or as a type (Orders, AddX&lt;Orders&gt;).</summary>
    private CardPlace? Find(string needle, IReadOnlyList<string> directories, string? type = null)
    {
        var quoted = needle.StartsWith('/') || !Regex.IsMatch(needle, @"^\w+$");
        var pattern = quoted ? new Regex($"\"{Regex.Escape(needle)}\"") : new Regex($@"(?<![\w.]){Regex.Escape(needle)}(?!\w)");
        return Find(pattern, directories, quoted, type is null ? null : Means(type));
    }

    /// <summary>
    /// The first line of the modules' C# a pattern matches, not a comment: a type's first where it is
    /// registered (Add…&lt;T&gt;, AddX(…T…)), then any — ms-sample's IDiscountService was put on its class's file.
    /// </summary>
    private CardPlace? Find(Regex pattern, IReadOnlyList<string> directories, bool quoted = true, Func<string, bool>? means = null) =>
        (quoted ? null : FindLine(pattern, directories, quoted, registering: true, means)) ?? FindLine(pattern, directories, quoted, registering: false, means);

    private CardPlace? FindLine(Regex pattern, IReadOnlyList<string> directories, bool quoted, bool registering, Func<string, bool>? means)
    {
        foreach (var file in directories.SelectMany(directory => SourceTree.Files(directory, "*.cs")).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var lines = Files.ReadAllLines(file);
            for (var index = 0; index < lines.Length; index++)
            {
                var line = lines[index];
                if (pattern.IsMatch(line) && !line.TrimStart().StartsWith("//", StringComparison.Ordinal) &&
                    (quoted || line.Contains('(', StringComparison.Ordinal) || line.Contains('<', StringComparison.Ordinal)) &&
                    (!registering || RegisteringCall().IsMatch(line)) && means?.Invoke(file) != false)
                {
                    return new CardPlace { File = Relative(file), Line = index + 1, Quote = line.Trim() };
                }
            }
        }

        return null;
    }

    /// <summary>The line a module's class is declared on, in the first of these directories that has one.</summary>
    private CardPlace? ModuleClassPlace(IReadOnlyList<string> directories)
    {
        if (directories.SelectMany(ModuleClass.Below).FirstOrDefault() is { File: { } file, Class: { } module })
        {
            var line = module.Keyword.GetLocation().GetLineSpan().StartLinePosition.Line;
            return new CardPlace { File = Relative(file), Line = line + 1, Quote = Files.ReadAllLines(file)[line].Trim() };
        }

        return null;
    }

    /// <summary>The line of the host's program that maps an endpoint of this kind: its call by the kind in the difference.</summary>
    private CardPlace? HostMapping(string hostPath, string what)
    {
        string[] calls = what.Contains("static-assets", StringComparison.Ordinal) || what.Contains("MapStaticAssets", StringComparison.Ordinal) ? ["MapStaticAssets"]
            : what.Contains("(controller,", StringComparison.Ordinal) ? ["MapControllers", "MapControllerRoute", "MapDefaultControllerRoute", "MapAreaControllerRoute"]
            : what.Contains("(page,", StringComparison.Ordinal) ? ["MapRazorPages"]
            : what.Contains("(component,", StringComparison.Ordinal) ? ["MapRazorComponents"]
            : [];
        var program = Path.Combine(Path.GetDirectoryName(hostPath)!, "Program.cs");
        if (calls.Length == 0 || !Files.Exists(program))
        {
            return null;
        }

        var lines = Files.ReadAllLines(program);
        var index = Array.FindIndex(lines, line => calls.Any(call => line.Contains(call + "(", StringComparison.Ordinal) || line.Contains(call + "<", StringComparison.Ordinal)));
        return index < 0 ? null : new CardPlace { File = Relative(program), Line = index + 1, Quote = lines[index].Trim() };
    }

    /// <summary>
    /// An authentication scheme the host's own code registers is the host's decision, not a difference from the services:
    /// eShop's owner gave the host policy schemes after the first join, and the comparison put two join-authentication-scheme
    /// markers at UseModuleRouting with "Make the module add it only where the service did" — the host's edit could not be
    /// taken, exit 1 for good. Out of the comparison, a line each. So is a policy scheme written into a module, whose service
    /// had none: what it decides is the host's too, and the line says where it belongs.
    /// </summary>
    internal void HostsOwnSchemes(string hostPath, IEnumerable<(HostInfo Host, ProjectInfo Project)> joined)
    {
        var hostDirectory = Path.GetDirectoryName(hostPath)!;
        var prefix = Relative(hostDirectory).TrimEnd('/') + "/";
        foreach (var difference in report.Differences.Where(difference => difference.Length > 2 && difference[2..].StartsWith("authentication scheme ", StringComparison.Ordinal)).ToList())
        {
            var scheme = difference[(2 + "authentication scheme ".Length)..].Split(' ')[0];
            var own = RegisteredIn(hostDirectory, scheme, @"Add(?!Authentication\b)\w*");
            if (own.File is not null && Relative(own.File).StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                report.Differences.Remove(difference);
                report.Notes.Add($"{Relative(own.File)}:{own.Line.ToString(System.Globalization.CultureInfo.InvariantCulture)}: the host's own code registers the authentication scheme {scheme} — the host's decision, not compared with the services' ({difference})");
                continue;
            }

            if (difference[0] != '+' || !difference.Contains("PolicySchemeHandler", StringComparison.Ordinal))
            {
                continue;
            }

            var (service, place) = joined.Where(module => !HadPolicyScheme(module.Host))
                .Select(module => (module.Host.Service, Place: RegisteredIn(Path.GetDirectoryName(Path.Combine(root, module.Project.Path))!, scheme, "AddPolicyScheme")))
                .FirstOrDefault(module => module.Place.File is not null);
            if (place.File is not null)
            {
                report.Differences.Remove(difference);
                report.Notes.Add($"{Relative(place.File)}:{place.Line.ToString(System.Globalization.CultureInfo.InvariantCulture)}: {service}'s module registers the policy scheme {scheme}, which its service had not — the host's decision, not compared with the services': move it into {Relative(hostDirectory)} ({difference})");
            }
        }

        // Where the code of a directory registers the scheme, by a call of this name.
        static (string? File, int Line) RegisteredIn(string directory, string scheme, string call)
        {
            var lines = SourceTree.Files(directory, "*.cs")
                .SelectMany(file => Files.ReadAllLines(file).Select((line, index) => (File: file, Line: index + 1, Text: line)))
                .Where(place => !place.Text.TrimStart().StartsWith("//", StringComparison.Ordinal)).ToList();

            // The scheme by its literal or by a constant of the host's code: the redo's policy schemes were
            // AddPolicyScheme(AuthenticateScheme, …), const string AuthenticateScheme = "eShop.Authenticate", and stood as
            // two markers.
            var names = new List<string> { @"""" + Regex.Escape(scheme) + @"""" };
            names.AddRange(lines.Select(place => Regex.Match(place.Text, @"\bconst\s+string\s+(?<name>\w+)\s*=\s*""" + Regex.Escape(scheme) + @"""\s*;"))
                .Where(match => match.Success).Select(match => @"(?:\w+\.)?" + match.Groups["name"].Value + @"\b").Distinct(StringComparer.Ordinal));
            var (file, line, _) = lines.FirstOrDefault(place => names.Any(name => Regex.IsMatch(place.Text, $@"\.{call}\s*(<[^>]*>)?\s*\(\s*" + name)));
            return (file, line);
        }
    }

    /// <summary>
    /// IdentityServer's AddDeveloperSigningCredential() without a file name reads tempkey.jwk in the process's working directory, and
    /// makes it when it is not there. eShop: the host made a new key beside itself at its first start, Identity.API's committed one
    /// was read no more, and neither a test nor the comparison said a word — every token issued before is of a key the host does not know.
    /// A marker at the call while the module's key is not the host's.
    /// </summary>
    internal void SigningKeys(string hostPath, IEnumerable<(HostInfo Host, ProjectInfo Project)> joined)
    {
        var hostDirectory = Path.GetDirectoryName(hostPath)!;
        foreach (var (host, project) in joined)
        {
            var directory = Path.GetDirectoryName(Path.Combine(root, project.Path))!;
            string[] names = ["tempkey.jwk", "tempkey.rsa"];
            var key = names.Select(name => Path.Combine(directory, name)).FirstOrDefault(Files.Exists);
            var hosts = key is null ? null : Path.Combine(hostDirectory, Path.GetFileName(key));
            if (key is null || (Files.Exists(hosts!) && Files.ReadAllText(hosts!).Trim() == Files.ReadAllText(key).Trim()))
            {
                continue;
            }

            // The call in the module, or in the host's program, where join moved it.
            if (new[] { directory, hostDirectory }.SelectMany(KeyCalls).FirstOrDefault() is not { } place)
            {
                continue;
            }

            // The project may name the file, and does not build without it: eShop's <Content Include="tempkey.jwk" …>.
            var projectFile = Path.Combine(root, project.Path);
            var items = Files.Exists(projectFile)
                ? Files.ReadAllLines(projectFile).Select((line, index) => new CardPlace { File = Relative(projectFile), Line = index + 1, Quote = line.Trim() })
                    .Where(line => line.Quote.Contains(Path.GetFileName(key), StringComparison.OrdinalIgnoreCase)).ToList()
                : [];
            LeftOut.Add(new Card
            {
                Kind = Markers.JoinKind + "signing-key",
                Key = $"{Markers.JoinKind}signing-key|{host.Service}",
                Title = $"{host.Service}'s IdentityServer signed with the key in {Relative(key)}, which the host does not read",
                Why = $"AddDeveloperSigningCredential() without a file name takes {Path.GetFileName(key)} from the working directory of the process, under dotnet run and Aspire the project's folder: now the host's. What is not there it makes, without a word, and a token signed with the service's key is not valid in the host.",
                Choice = $"Move {Relative(key)} to {Relative(hosts!)}, over the one a start of the host may have made there already" +
                         (items.Count > 0 ? $", and the item that names it ({items[0].File}:{items[0].Line.ToString(CultureInfo.InvariantCulture)}) to the host's project" : string.Empty) + "; then run join again.",
                OwnersEdit = true,
                Services = [with(global::System.StringComparer.Ordinal), host.Service],
                Places = [place, .. items],
            });
        }

        IEnumerable<CardPlace> KeyCalls(string directory) =>
            SourceTree.Files(directory, "*.cs").Where(Files.Exists).Select(file => (File: file, Text: Files.ReadAllText(file)))
                .Where(source => source.Text.Contains("AddDeveloperSigningCredential", StringComparison.Ordinal))
                .SelectMany(source =>
                {
                    var tree = CSharpSyntaxTree.ParseText(source.Text);
                    return tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>()
                        .Where(call => call.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "AddDeveloperSigningCredential" } &&
                                       !call.ArgumentList.Arguments.Select((argument, index) => argument.NameColon?.Name.Identifier.ValueText ?? (index == 1 ? "filename" : string.Empty)).Contains("filename", StringComparer.Ordinal))
                        .Select(call => tree.GetText().Lines.GetLineFromPosition(((MemberAccessExpressionSyntax)call.Expression).Name.SpanStart))
                        .Select(line => new CardPlace { File = Relative(source.File), Line = line.LineNumber + 1, Quote = line.ToString().Trim() });
                });
    }

    /// <summary>
    /// Assembly.GetEntryAssembly() in the code a module reaches, not the host's own: in its service it was the service, in
    /// one host it is the host. The second migration: eShop's event log looked the event types up in the entry assembly, found
    /// none in WebApp, and placing an order failed; join had said it in one line of forty. A marker at each place, instead
    /// of that line. One compared with a name (Catalog's GetEntryAssembly()?.GetName().Name == "GetDocument.Insider") asks
    /// which process runs, as convert reads it: neither.
    /// </summary>
    internal void EntryAssemblyUses(string hostPath, IEnumerable<(HostInfo Host, ProjectInfo Project)> joined)
    {
        report.Notes.RemoveAll(note => note.Contains(": Assembly.GetEntryAssembly() is the host's assembly in one host", StringComparison.Ordinal));
        var hostDirectory = Path.GetFullPath(Path.GetDirectoryName(hostPath)!);
        var files = joined.SelectMany(module => ProjectReferences.Reach(Path.Combine(root, module.Project.Path)).Select(directory => (module.Host.Service, Directory: Path.GetFullPath(directory))))
            .Where(item => !string.Equals(item.Directory, hostDirectory, StringComparison.OrdinalIgnoreCase))
            .SelectMany(item => SourceTree.Files(item.Directory, "*.cs").Where(Files.Exists).Select(file => (item.Service, File: file)))
            .GroupBy(item => item.File, item => item.Service, StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase);
        var types = new Lazy<List<DeclaredType>>(() => DeclaredTypes(joined.SelectMany(module => ProjectReferences.Reach(Path.Combine(root, module.Project.Path))).Concat(ProjectReferences.Reach(Path.GetFullPath(hostPath)))));
        foreach (var group in files)
        {
            var text = Files.ReadAllText(group.Key);
            if (!text.Contains("GetEntryAssembly", StringComparison.Ordinal))
            {
                continue;
            }

            var users = group.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            var tree = Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(text);
            var lines = tree.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax>()
                .Where(call => call.ArgumentList.Arguments.Count == 0 && !Converter.TestsTheProcess(call) &&
                               call.Expression is Microsoft.CodeAnalysis.CSharp.Syntax.MemberAccessExpressionSyntax { Name.Identifier.ValueText: "GetEntryAssembly" } access &&
                               access.Expression.ToString().Split('.')[^1] == "Assembly")
                .Select(call => tree.GetText().Lines.GetLineFromPosition(call.SpanStart)).DistinctBy(line => line.LineNumber);
            foreach (var line in lines)
            {
                var place = new CardPlace { File = Relative(group.Key), Line = line.LineNumber + 1, Quote = line.ToString().Trim() };
                LeftOut.Add(new Card
                {
                    Kind = Markers.JoinKind + "entry-assembly",
                    Key = $"{Markers.JoinKind}entry-assembly|{place.File}: {place.Quote}",
                    Title = $"Assembly.GetEntryAssembly() in code {string.Join(", ", users)} run{(users.Count == 1 ? "s" : string.Empty)}: in one host it is the host's assembly, not the service's",
                    Why = "In its own process the entry assembly was the service's; in the joined host it is the host's, for every module. What the code looks up there — types, resources, attributes, its version — is the host's: a module's own is not found, and nothing fails until that path runs." + SeveralOfAName(text, types.Value),
                    Choice = "Make it read the assembly it means: typeof(T).Assembly of a type of that assembly, or, for types of several assemblies (an event's type by its name), look them up in AppDomain.CurrentDomain.GetAssemblies() by the type's full name (Type.FullName): a short name finds the first module's type, and what that one has not is lost without an error. Then run join again.",
                    OwnersEdit = true,
                    Services = [with(global::System.StringComparer.Ordinal), .. users],
                    Places = [place],
                });
            }
        }
    }

    /// <summary>A type the modules' and the host's code declares: what it derives from, and the names of its data.</summary>
    private sealed record DeclaredType(string Name, string FullName, string Place, HashSet<string> Bases, HashSet<string> Members);

    private List<DeclaredType> DeclaredTypes(IEnumerable<string> directories) =>
    [
        .. directories.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).SelectMany(directory => SourceTree.Files(directory, "*.cs")).Distinct(StringComparer.OrdinalIgnoreCase).Where(Files.Exists)
            .SelectMany(file => CSharpSyntaxTree.ParseText(Files.ReadAllText(file)).GetRoot().DescendantNodes().OfType<TypeDeclarationSyntax>().Select(type => new DeclaredType(
                type.Identifier.ValueText,
                string.Join('.', type.Ancestors().Reverse().Select(part => part switch { BaseNamespaceDeclarationSyntax space => space.Name.ToString(), TypeDeclarationSyntax outer => outer.Identifier.ValueText, _ => null }).OfType<string>().Append(type.Identifier.ValueText)),
                $"{Relative(file)}:{type.Identifier.Line().ToString(CultureInfo.InvariantCulture)}",
                (type.BaseList?.Types ?? []).Select(baseType => ShortType(baseType.Type.ToString())).ToHashSet(StringComparer.Ordinal),
                type.Members.OfType<PropertyDeclarationSyntax>().Select(property => property.Identifier.ValueText)
                    .Concat(type is RecordDeclarationSyntax { ParameterList.Parameters: var parameters } ? parameters.Select(parameter => parameter.Identifier.ValueText) : []).ToHashSet(StringComparer.Ordinal)))),
    ];

    /// <summary>
    /// The names a lookup by a type's short name takes one type of several for: the types derived from what this file names
    /// (eShop's event log: IntegrationEvent), those first whose data differs. The storefront's copy of an event had no
    /// OrderStockItems, and the order never left AwaitingValidation.
    /// </summary>
    private static string SeveralOfAName(string text, List<DeclaredType> types)
    {
        var words = Regex.Matches(text, @"\b[A-Z]\w+\b").Select(match => match.Value).ToHashSet(StringComparer.Ordinal);
        var declared = types.Select(type => type.Name).Where(words.Contains).ToHashSet(StringComparer.Ordinal);
        var several = types.Where(type => type.Bases.Overlaps(declared)).GroupBy(type => type.Name, StringComparer.Ordinal)
            .Where(group => group.Select(type => type.FullName).Distinct(StringComparer.Ordinal).Count() > 1)
            .Select(group =>
            {
                var each = group.GroupBy(type => type.FullName, StringComparer.Ordinal).Select(same => same.SelectMany(type => type.Members).ToHashSet(StringComparer.Ordinal)).ToList();
                var apart = each.SelectMany(members => members).Distinct(StringComparer.Ordinal).Where(member => !each.TrueForAll(members => members.Contains(member))).Order(StringComparer.Ordinal).ToList();
                return (group.Key, Places: group.Select(type => type.Place).Order(StringComparer.Ordinal).ToList(), Apart: apart, Bases: group.SelectMany(type => type.Bases).Where(declared.Contains));
            })
            .OrderByDescending(item => item.Apart.Count > 0).ThenBy(item => item.Key, StringComparer.Ordinal).ToList();
        if (several.Count == 0)
        {
            return string.Empty;
        }

        const int Shown = 3;
        var names = several.Take(Shown).Select(item => $"{item.Key} ({string.Join(", ", item.Places)}{(item.Apart.Count > 0 ? $"; {string.Join(", ", item.Apart)} not in each" : string.Empty)})");
        return $" {several.Count.ToString(CultureInfo.InvariantCulture)} name{(several.Count == 1 ? string.Empty : "s")} of {string.Join(", ", several.SelectMany(item => item.Bases).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))}'s types {(several.Count == 1 ? "is" : "are each")} several types in this host: " +
               string.Join(", ", names) + (several.Count > Shown ? $" and {(several.Count - Shown).ToString(CultureInfo.InvariantCulture)} more." : ".");
    }

    /// <summary>
    /// An IExceptionHandler that answers every exception — no return but true — beside another answer: a page
    /// (UseExceptionHandler("/Error")), a handler registered after it. In its own process it answered its service's exceptions;
    /// every UseExceptionHandler of one process asks the registered handlers first, so the other answer is never given:
    /// run-aspnetcore's storefront showed the APIs' JSON where its error page was, the middleware order verified (the second
    /// case, 0.15). Read from the host as it is joined, so that a later run says the same, and nothing once the handler
    /// returns false for what is not its own.
    /// </summary>
    internal void ExceptionHandlers(string hostPath, IReadOnlyList<(HostInfo Host, ProjectInfo Project)> joined)
    {
        var program = Path.Combine(Path.GetDirectoryName(hostPath)!, "Program.cs");
        List<(string Text, string Origin)> texts = [.. ModuleRegistrations(joined)];
        if (Files.Exists(program))
        {
            texts.AddRange(CSharpSyntaxTree.ParseText(Files.ReadAllText(program)).GetRoot().DescendantNodes().OfType<GlobalStatementSyntax>()
                .Select(global => (global.Statement.ToString(), $"{Relative(program)}:{global.Statement.Line().ToString(CultureInfo.InvariantCulture)}")));
        }

        texts.AddRange(joined.SelectMany(module => ModuleConfigure(Path.GetDirectoryName(Path.Combine(root, module.Project.Path))!)));
        texts.AddRange(OwnBodies(texts, deep: true));

        // Each call with the line it is on, in a block of several too.
        List<(MemberAccessExpressionSyntax Access, ArgumentListSyntax Arguments, string File, int Line)> Calls(string name) =>
        [
            .. texts.SelectMany(item => SyntaxFactory.ParseStatement(item.Text).DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>()
                    .Where(call => call.Expression is MemberAccessExpressionSyntax access && access.Name.Identifier.ValueText == name)
                    .Select(call => (Access: (MemberAccessExpressionSyntax)call.Expression, call.ArgumentList, File: item.Origin[..item.Origin.LastIndexOf(':')],
                        Line: int.Parse(item.Origin[(item.Origin.LastIndexOf(':') + 1)..], CultureInfo.InvariantCulture) +
                              ((MemberAccessExpressionSyntax)call.Expression).Name.GetLocation().GetLineSpan().StartLinePosition.Line)))
                .DistinctBy(call => (call.File, call.Line)),
        ];

        var handlers = Calls("AddExceptionHandler")
            .Select(call => (Type: (call.Access.Name as GenericNameSyntax)?.TypeArgumentList.Arguments is [var type] ? type.ToString().Split('.')[^1] : null, call.File, call.Line))
            .Where(handler => handler.Type is not null).DistinctBy(handler => handler.Type, StringComparer.Ordinal).ToList();
        var pages = Calls("UseExceptionHandler").Where(call => call.Arguments.Arguments is [var argument, ..] && argument.Expression is not LambdaExpressionSyntax { Block.Statements.Count: 0 })
            .Select(call => $"UseExceptionHandler({(call.Arguments.Arguments[0].Expression is LiteralExpressionSyntax path ? path.ToString() : "…")}) at {Markers.LineToken(call.File, call.Line)}").ToList();
        for (var index = 0; index < handlers.Count; index++)
        {
            var handler = handlers[index];
            List<string> unheard = [.. handlers.Skip(index + 1).Select(later => $"{later.Type}, registered at {Markers.LineToken(later.File, later.Line)}"), .. pages];
            if (unheard.Count == 0)
            {
                return;
            }

            var found = Markers.Sources(root).Where(file => Files.ReadAllText(file).Contains(handler.Type!, StringComparison.Ordinal))
                .SelectMany(file => CSharpSyntaxTree.ParseText(Files.ReadAllText(file)).GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>()
                    .Where(type => type.Identifier.ValueText == handler.Type).SelectMany(type => type.Members.OfType<MethodDeclarationSyntax>())
                    .Where(method => method.Identifier.ValueText == "TryHandleAsync").Select(method => (File: file, Method: method)))
                .FirstOrDefault();
            if (found.Method is null)
            {
                report.Notes.Add($"{handler.File}:{handler.Line.ToString(CultureInfo.InvariantCulture)}: {handler.Type} gets every module's exceptions in one host, before {string.Join(", ", unheard.Select(PlainPlaces))}; its TryHandleAsync is not in the solution's sources, so whether it leaves any to {(unheard.Count == 1 ? "it" : "them")} is not read");
                continue;
            }

            if (!AnswersEverything(found.Method))
            {
                continue;
            }

            var line = found.Method.Identifier.Line();
            var file = Path.GetFullPath(found.File);
            LeftOut.Add(new Card
            {
                Kind = Markers.JoinKind + "exception-handler",
                Key = $"{Markers.JoinKind}exception-handler|{Relative(found.File)}: {handler.Type}",
                Title = $"{handler.Type} answers every module's exceptions in one host, so {(unheard.Count == 1 ? "this never answers" : "these never answer")}: {string.Join("; ", unheard)}",
                Why = "The exception handlers a process registers are asked first, whichever module's request failed, and this one returns true for each. In its own process it answered its service's exceptions only: another module's page that fails now shows this handler's answer, not its own.",
                Choice = $"Make {handler.Type} return false for the requests that are not its modules' — by the endpoint of HttpContext.Features.Get<IExceptionHandlerFeature>(), say, before it writes the response —; then run join again.",
                OwnersEdit = true,
                Services = [with(global::System.StringComparer.Ordinal), .. joined.Where(module => ProjectReferences.Reach(Path.Combine(root, module.Project.Path))
                    .Any(directory => file.StartsWith(Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))).Select(module => module.Host.Service)],
                Places = [new CardPlace { File = Relative(found.File), Line = line, Quote = Files.ReadAllLines(found.File)[line - 1].Trim() }],
            });

            // The handlers after it are in its marker: whether they answer everything is asked once they are heard.
            return;
        }

        static string PlainPlaces(string text) => text.Replace("⟦", string.Empty, StringComparison.Ordinal).Replace("⟧", string.Empty, StringComparison.Ordinal);
    }

    /// <summary>Whether each return of a TryHandleAsync is true: a literal, or a ValueTask of it.</summary>
    private static bool AnswersEverything(MethodDeclarationSyntax method)
    {
        static bool True(ExpressionSyntax? value) => value switch
        {
            LiteralExpressionSyntax literal => literal.IsKind(SyntaxKind.TrueLiteralExpression),
            InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "FromResult" }, ArgumentList.Arguments: [var given] } => True(given.Expression),
            BaseObjectCreationExpressionSyntax { ArgumentList.Arguments: [var given] } => True(given.Expression),
            _ => false,
        };

        if (method.ExpressionBody is { } arrow)
        {
            return True(arrow.Expression);
        }

        var returns = method.Body?.DescendantNodes(node => node is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)).OfType<ReturnStatementSyntax>().ToList() ?? [];
        return returns.Count > 0 && returns.All(item => True(item.Expression));
    }

    /// <summary>The statement of the host's program that names a path in quotes, itself or in a method of the solution's it calls.</summary>
    private CardPlace? HostStatementMapping(string hostPath, string path)
    {
        var program = Path.Combine(Path.GetDirectoryName(hostPath)!, "Program.cs");
        if (path.Length < 2 || !Files.Exists(program))
        {
            return null;
        }

        var text = Files.ReadAllText(program);
        var quoted = $"\"{path}\"";
        foreach (var statement in Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(text).GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.GlobalStatementSyntax>().Select(global => global.Statement))
        {
            var origin = $"{Relative(program)}:{statement.Line().ToString(System.Globalization.CultureInfo.InvariantCulture)}";
            if (statement.ToString().Contains(quoted, StringComparison.Ordinal) || OwnBodies([(statement.ToString(), origin)], deep: true).Any(body => body.Text.Contains(quoted, StringComparison.Ordinal)))
            {
                var line = statement.Line();
                return new CardPlace { File = Relative(program), Line = line, Quote = Files.ReadAllLines(program).ElementAtOrDefault(line - 1)?.Trim() ?? string.Empty };
            }
        }

        return null;
    }

    /// <summary>
    /// The empty module convert made a service that join takes as the host — eShop's WebApp: "an empty module made, for join to
    /// take" —: as the host's own it is no module of the join, its [assembly: HostingStartup] names a class that adds nothing,
    /// and it stood without a line. A line: what to delete.
    /// </summary>
    internal void EmptyHostModule(string hostPath)
    {
        var file = Path.Combine(Path.GetDirectoryName(hostPath)!, "Module.cs");
        if (!Files.Exists(file))
        {
            return;
        }

        if (ModuleClass.In(Files.ReadAllText(file)) is { Identifier.ValueText: "Module", Members.Count: 0 })
        {
            report.Notes.Add($"{Relative(file)}: an empty module of the host's own project — convert made it for the service join now takes as the host; the host is no module of the join, and its class adds nothing: delete the file (its [assembly: HostingStartup(…)] with it)");
        }
    }

    private CardPlace HostProgramPlace(string hostPath)
    {
        var program = Path.Combine(Path.GetDirectoryName(hostPath)!, "Program.cs");
        var lines = Files.Exists(program) ? Files.ReadAllLines(program) : [];
        var index = Math.Max(0, Array.FindIndex(lines, line => line.Contains("UseModuleRouting", StringComparison.Ordinal)));
        return new CardPlace { File = Relative(program), Line = index + 1, Quote = lines.ElementAtOrDefault(index)?.Trim() ?? "" };
    }

    [GeneratedRegex(@"^\S+\s+(?<path>/\S*)")]
    private static partial Regex RouteOf();
}
