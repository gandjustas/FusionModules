using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FusionModules.Tool;

/// <summary>
/// Part of <see cref="Joiner"/>: step 4, the services' settings in the host's files. One key valued
/// otherwise in two places stops the join with every place; Logging is the host's to say; the rest
/// goes into the host's file of the same name, and the launch profiles' variables into its profile.
/// No section renamed, no value chosen by a majority.
/// </summary>
internal sealed partial class Joiner
{
    /// <summary>
    /// The clients that call a gRPC module over http, without TLS: the settings' gRPC addresses that start with http://, and the
    /// solution's code that gives a gRPC client or channel the address http://{module}. Tests aside.
    /// </summary>
    private List<(string Owner, CardPlace Place)> PlainGrpcClients(IReadOnlyList<string> owners, IReadOnlyList<string> settings)
    {
        var plain = new List<(string Owner, CardPlace Place)>();
        foreach (var setting in settings)
        {
            // "<file>:<line> <key> <value>", as the problem's message lists them.
            var parts = setting.Split(' ', 3);
            var at = parts[0].LastIndexOf(':');
            if (parts.Length == 3 && parts[2].StartsWith("http://", StringComparison.OrdinalIgnoreCase) && at > 0 &&
                int.TryParse(parts[0][(at + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var line))
            {
                plain.Add((owners.FirstOrDefault(owner => parts[2].Contains(owner, StringComparison.OrdinalIgnoreCase)) ?? string.Join(", ", owners),
                           new CardPlace { File = parts[0][..at], Line = line, Quote = $"{parts[1]} {parts[2]}" }));
            }
        }

        plain.AddRange(GrpcAddresses(owners, "http://"));
        return plain;
    }

    /// <summary>Service discovery's "the first of the two that is there", an HttpClient's only.</summary>
    private static readonly string[] TwoSchemes = ["https+http://", "http+https://"];

    /// <summary>
    /// A gRPC client's address of two schemes at a module, one joined before too: a problem. The pilot on eShop: join said to
    /// call basket-api by https, a local model wrote https+http://basket-api, which an HttpClient takes — exit 0, and a 500
    /// on every page of the storefront.
    /// </summary>
    internal bool GrpcAddressesResolve(string hostPath, IReadOnlyList<(HostInfo Host, ProjectInfo Project)> modules)
    {
        var launch = Path.Combine(Path.GetDirectoryName(hostPath)!, "Properties", "launchSettings.json");
        var scheme = Files.Exists(launch) && Files.ReadAllText(launch).Contains("https://", StringComparison.OrdinalIgnoreCase) ? "https" : "http";
        var found = TwoSchemes.SelectMany(two => GrpcAddresses([.. modules.Select(module => module.Host.Service)], two)).ToList();
        foreach (var (owner, place) in found)
        {
            Problem("settings", place.File, $"this gRPC client's address of {owner} has two schemes, and a gRPC channel takes one: its first call throws \"No address resolver configured for the scheme\"", "grpc-endpoint", place.Line,
                doing: $"Make the client at {place.File}:{place.Line.ToString(CultureInfo.InvariantCulture)} call {scheme}://{owner}; then run join again.");
        }

        return found.Count == 0;
    }

    /// <summary>The solution's code that gives a gRPC client or channel the address {scheme}{module}: in a line that names gRPC, or in the block of a call that does (AddGrpcClient). Tests aside.</summary>
    private IEnumerable<(string Owner, CardPlace Place)> GrpcAddresses(IReadOnlyList<string> owners, string scheme)
    {
        foreach (var file in SourceTree.Files(root, "*.cs").Where(file => !InTests(file)))
        {
            var text = Files.ReadAllText(file);
            if (!text.Contains("Grpc", StringComparison.Ordinal) || !text.Contains($"\"{scheme}", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var lines = Files.ReadAllLines(file);
            foreach (var literal in CSharpSyntaxTree.ParseText(text).GetRoot().DescendantNodes().OfType<LiteralExpressionSyntax>().Where(literal => literal.Token.Value is string))
            {
                var line = literal.Line();
                if (owners.FirstOrDefault(owner => literal.Token.ValueText.StartsWith(scheme + owner, StringComparison.OrdinalIgnoreCase)) is { } called &&
                    (lines[line - 1].Contains("Grpc", StringComparison.Ordinal) ||
                     literal.Ancestors().OfType<InvocationExpressionSyntax>().Any(call => call.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: var name } && name.Contains("Grpc", StringComparison.Ordinal))))
                {
                    yield return (called, new CardPlace { File = Relative(file), Line = line, Quote = lines[line - 1].Trim() });
                }
            }
        }
    }

    /// <summary>The variables of a launch profile that are the host's own, whatever the services said.</summary>
    private static readonly HashSet<string> HostVariables = new(StringComparer.OrdinalIgnoreCase)
    {
        "ASPNETCORE_HOSTINGSTARTUPASSEMBLIES", "ASPNETCORE_URLS", "ASPNETCORE_HTTP_PORTS", "ASPNETCORE_HTTPS_PORTS",
    };

    /// <summary>The services' appsettings*.json and launch profiles' variables into the host's; false, with every place, where one key has two values.</summary>
    internal bool Settings(string hostPath, IReadOnlyList<(HostInfo Host, ProjectInfo Project)> modules)
    {
        var hostDirectory = Path.GetDirectoryName(hostPath)!;
        settingsModules = modules;
        RelativeSqlite(hostDirectory, modules);
        KeysOfTheHost(hostDirectory, modules);
        var held = true;
        var http2 = new List<(string Owner, CardPlace Place)>();
        var hostHttp2 = false;
        var names = modules.SelectMany(module => SettingsFiles(Path.GetDirectoryName(Path.Combine(root, module.Project.Path))!))
            .Select(Path.GetFileName).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var name in names)
        {
            var hostFile = Path.Combine(hostDirectory, name);
            var sources = new List<(string Owner, string File, JsonObject Json)>();
            if (Files.Exists(hostFile) && Read(hostFile) is { } hostJson)
            {
                sources.Add(("the host", hostFile, SettingsTree.Nested(hostJson)));
            }

            foreach (var (service, project) in modules)
            {
                var file = Path.Combine(root, Path.GetDirectoryName(project.Path) ?? "", name);
                if (Files.Exists(file) && Read(file) is { } json)
                {
                    sources.Add((service.Service, file, SettingsTree.Nested(json)));
                }
            }

            // Kestrel is the host's: its endpoints and protocols are the process's, not a module's
            // (run-aspnetcore's Discount.Grpc, Protocols Http2, would serve the host HTTP/2 only).
            hostHttp2 |= sources.Where(source => source.Owner == "the host")
                .Any(source => Leaves(source.Json) is var leaves && leaves.Any(leaf => leaf.Key.StartsWith("Kestrel:", StringComparison.OrdinalIgnoreCase) && leaf.Key.EndsWith(":Protocols", StringComparison.OrdinalIgnoreCase) &&
                    (leaf.Value is "Http2" || (leaf.Value is "Http1AndHttp2" && leaves.Any(url => url.Key.StartsWith("Kestrel:", StringComparison.OrdinalIgnoreCase) && url.Key.EndsWith(":Url", StringComparison.OrdinalIgnoreCase) && (url.Value ?? "").StartsWith("https:", StringComparison.OrdinalIgnoreCase))))));
            foreach (var (owner, file, json) in sources.Where(source => source.Owner != "the host"))
            {
                if (json.FirstOrDefault(pair => pair.Key.Equals("Kestrel", StringComparison.OrdinalIgnoreCase)) is { Key: { } kestrel } section)
                {
                    var leaves = Leaves(new JsonObject { [kestrel] = section.Value?.DeepClone() });
                    foreach (var leaf in leaves.Where(leaf => leaf.Key.EndsWith(":Protocols", StringComparison.OrdinalIgnoreCase) && leaf.Value is "Http2"))
                    {
                        var line = SettingsPlace(file, leaf.Key);
                        http2.Add((owner, new CardPlace { File = Relative(file), Line = line, Quote = Files.ReadAllLines(file).ElementAtOrDefault(line - 1)?.Trim() ?? string.Empty }));
                    }

                    json.Remove(kestrel);
                    report.Notes.Add($"{Relative(file)}: {string.Join(", ", leaves.Select(leaf => $"{leaf.Key} {Shown(leaf.Key, leaf.Value)}"))} — {owner}'s, not taken: Kestrel's endpoints and protocols are the host's (a gRPC module without TLS needs an endpoint of the host's with Http2)");
                }
            }

            // --setting: the value given is the one each file that had the key has now, so that they agree on it and nothing beside it changes.
            var into = sources.FirstOrDefault(source => source.Owner == "the host").Json ?? [];
            var given = new List<string>();
            foreach (var (key, value) in options.Settings)
            {
                var having = sources.Select(source => (source.Owner, source.File, source.Json, Had: SettingsTree.TryFind(source.Json, key, out var node, out var spelled), Node: node, Spelled: spelled)).Where(source => source.Had).ToList();
                if (having.Count == 0)
                {
                    continue;
                }

                var typed = Typed(key, value, [.. having.Select(source => (source.File, source.Node))]);
                var had = string.Join(", ", having.Select(source => $"{source.Owner} had {Shown(key, source.Node)}").Distinct(StringComparer.Ordinal));
                foreach (var (_, _, json, _, _, _) in having)
                {
                    SettingsTree.Set(json, key, typed?.DeepClone());
                }

                settingsGiven.Add(key);
                if (having.Exists(source => source.Owner == "the host"))
                {
                    given.Add(key);
                }

                // Spelled as the settings spell it: --setting identity:audience=… is the Identity section's Audience.
                report.Notes.Add($"{Relative(hostFile)}: {having[0].Spelled} {Shown(key, typed)}, given with --setting — {had}");
            }

            if (!Conflicts(sources, SettingsPlace))
            {
                held = false;
                continue;
            }

            var added = new List<string>(given);
            foreach (var (_, _, json) in sources.Where(source => source.Owner != "the host"))
            {
                SettingsTree.Merge(json, into, added);
            }

            if (added.Count > 0)
            {
                Json.Write(hostFile, into);
                report.Steps.Add($"{Relative(hostFile)}: {added.Count.ToString(CultureInfo.InvariantCulture)} key(s) of the modules' {name}");
            }
        }

        // A key given with --setting that no settings file names — read by the code alone, or by a package —: the host's
        // appsettings.json gets it all the same, as the command line said.
        var unseen = options.Settings.Keys.Where(key => !settingsGiven.Contains(key)).ToList();
        if (unseen.Count > 0)
        {
            var file = Path.Combine(hostDirectory, "appsettings.json");
            var json = SettingsTree.Nested((Files.Exists(file) ? Read(file) : null) ?? []);
            foreach (var key in unseen)
            {
                if (SettingsTree.Set(json, key, JsonValue.Create(options.Settings[key])) is { } why)
                {
                    throw new InventoryInputException($"--setting {key}=…: {why} in the host's {Relative(file)}. Name a key the settings can have beside what is there.");
                }

                report.Notes.Add($"{Relative(file)}: {key} {Shown(key, options.Settings[key])}, given with --setting — no settings file of the modules' or the host's names it");
            }

            Json.Write(file, json);
        }

        // A module that maps gRPC services with no Kestrel protocols in its settings — its HTTP/2 came of its code or
        // of the AppHost (arcade's auth: WithArcadeEndpoints, Http1AndHttp2 and a "grpc" endpoint) —: under a host without
        // TLS or Http2 its gRPC is not reachable either, and join wrote the new host no endpoint.
        var hostLaunch = Path.Combine(hostDirectory, "Properties", "launchSettings.json");
        var hostHttps = Files.Exists(hostLaunch) && Files.ReadAllText(hostLaunch).Contains("https://", StringComparison.OrdinalIgnoreCase);
        if (!hostHttp2 && !hostHttps)
        {
            foreach (var (service, project) in modules.Where(module => http2.All(item => item.Owner != module.Host.Service)))
            {
                var directory = Path.GetDirectoryName(Path.Combine(root, project.Path))!;
                if (SettingsFiles(directory).Any(file => Read(file) is { } json && Leaves(json).Any(leaf => leaf.Key.StartsWith("Kestrel:", StringComparison.OrdinalIgnoreCase) && leaf.Key.EndsWith(":Protocols", StringComparison.OrdinalIgnoreCase))))
                {
                    continue;
                }

                var mapped = SourceTree.Files(directory, "*.cs")
                    .Select(file => (File: file, Line: Array.FindIndex(Files.ReadAllLines(file), line => line.Contains("MapGrpcService<", StringComparison.Ordinal) && !line.TrimStart().StartsWith("//", StringComparison.Ordinal)) + 1))
                    .FirstOrDefault(place => place.Line > 0);
                if (mapped.File is not null)
                {
                    http2.Add((service.Service, new CardPlace { File = Relative(mapped.File), Line = mapped.Line, Quote = Files.ReadAllLines(mapped.File)[mapped.Line - 1].Trim() }));
                }
            }
        }

        // gRPC over HTTP/2 without TLS (progcoder's five gRPC modules, Protocols Http2): the host's endpoint
        // serves HTTP/1.1 — its gRPC is not reachable, and join said so in lines and exited 0.
        if (http2.Count > 0 && !hostHttp2)
        {
            var clients = modules.Select(module => Path.GetDirectoryName(Path.Combine(root, module.Project.Path))!).Append(hostDirectory)
                .SelectMany(SettingsFiles).Where(file => Read(file) is not null)
                .SelectMany(file => Leaves(Read(file)!).Where(leaf => leaf.Key.Contains("grpc", StringComparison.OrdinalIgnoreCase) && (leaf.Value ?? "").StartsWith("http", StringComparison.OrdinalIgnoreCase))
                    .Select(leaf => $"{Relative(file)}:{SettingsPlace(file, leaf.Key).ToString(CultureInfo.InvariantCulture)} {leaf.Key} {leaf.Value}"))
                .Distinct(StringComparer.Ordinal).ToList();
            // A problem, not a marker: a JSON file holds no comment, and the host would start with its gRPC
            // unreachable — eShop's basket over http://basket-api, run-aspnetcore's GrpcSettings:DiscountUrl (Р2).
            var owners = http2.Select(item => item.Owner).Distinct(StringComparer.Ordinal).ToList();

            // An https endpoint of the host's serves HTTP/2 by TLS (Kestrel's Http1AndHttp2): the modules' gRPC is reachable there,
            // and a client that calls it over http is not — eShop's WebApp called http://basket-api; its owner made it
            // https://basket-api, and join asked for an endpoint all the same, the module's Protocols in its settings.
            if (hostHttps && !hostMade)
            {
                var plain = PlainGrpcClients(owners, clients);
                if (plain.Count == 0)
                {
                    report.Notes.Add($"{string.Join(", ", owners)} served gRPC over HTTP/2 without TLS; the host serves it at its https endpoint, over HTTP/2 by TLS — their clients call it by https. " +
                                     $"A client outside this solution (a mobile application) that called {string.Join(", ", owners.Select(owner => AtItsAddress(owner, modules)))} finds nothing there: for it, give the host one more address with HTTP/2 only");
                    return LaunchVariables(hostPath, modules) && held;
                }

                // eShop: https://basket-api held under the https profile, and under the http one, which its browser tests need, the
                // storefront's basket failed: there the host has no https endpoint.
                var withoutHttps = LaunchesWithoutHttps(hostLaunch)
                    ? $" Started without https, as a profile of {Relative(hostLaunch)} does, the host has no HTTP/2 endpoint, and the call fails: what works in both is calling the module in the process"
                    : string.Empty;
                foreach (var (owner, place) in plain)
                {
                    Problem("settings", place.File, $"this client calls {owner}'s gRPC over http, without TLS: the host has no endpoint with Http2, and serves HTTP/2 at its https endpoint only — here the call gets HTTP/1.1", "grpc-endpoint", place.Line,
                        doing: $"Make the client at {place.File}:{place.Line.ToString(CultureInfo.InvariantCulture)} call https://{owner}; then run join again.{withoutHttps}");
                }

                return false;
            }

            // A host join makes has no settings of anyone's yet: its endpoints are join's to write, and a Do
            // naming its appsettings.json led to a dead end — the file is not there on exit 2, and a
            // directory of it alone was "files and no project" (run-aspnetcore, progcoder).
            if (hostMade)
            {
                // The clients' addresses where the host has them: its own files, the services' keys in them —
                // a client's place in a service's file, edited, did not come into the host's (run-aspnetcore).
                GrpcEndpoints(hostDirectory, owners, modules, [.. names.Select(name => Path.Combine(hostDirectory, name))]);
                AllowPackageSequences(hostDirectory);
                return LaunchVariables(hostPath, modules) && held;
            }

            var why = $"{string.Join(", ", owners)} served gRPC over HTTP/2 without TLS (Kestrel Protocols Http2 in their settings, or gRPC services mapped with HTTP/2 set by their code or the AppHost), and the host has no endpoint with Http2: Kestrel's endpoints are the host's, its endpoint serves HTTP/1.1, and the modules' gRPC services are not reachable in the host" +
                      (clients.Count > 0 ? $" — their clients' addresses: {string.Join("; ", clients)}" : string.Empty);
            var doing = "Give the host an endpoint that serves the modules' gRPC over HTTP/2, and point the clients' addresses at it; then run join again.";
            foreach (var place in http2.Select(item => item.Place).DistinctBy(place => $"{place.File}:{place.Line}", StringComparer.Ordinal))
            {
                Problem("settings", place.File, why, "grpc-endpoint", place.Line, doing: doing);
            }

            held = false;
        }

        // The host serves Http2 already (eShop's WebApp, its Kestrel:Endpoints by the owner): under an
        // AppHost, the gRPC modules' names answer at that endpoint.
        if (http2.Count > 0 && hostHttp2 && HostHttp2Endpoint(hostDirectory) is { } served)
        {
            foreach (var owner in http2.Select(item => item.Owner).Distinct(StringComparer.Ordinal))
            {
                GrpcEndpointOf[owner] = served;
            }
        }

        // A client in the host's settings at a local address the host serves none of: a problem at its key
        // — it was a line once, on the run that made the host, and the host kept https://localhost:5052, exit 0
        // (run-aspnetcore).
        if (http2.Count > 0 && hostHttp2 && !GrpcClients(hostDirectory))
        {
            held = false;
        }

        AllowPackageSequences(hostDirectory);
        return LaunchVariables(hostPath, modules) && held;
    }

    /// <summary>
    /// The endpoint each gRPC module is served at in the host, by the name an Aspire AppHost gives it:
    /// Aspire makes an endpoint of the host's resource of each Kestrel:Endpoints entry in its
    /// appsettings.json — named by the scheme when it is the scheme's only one, by the entry when two
    /// share it —, with transport http2 where the entry's Protocols is Http2, and gives it its port by
    /// Kestrel__Endpoints__&lt;name&gt;__Url (Aspire's ProjectResourceBuilderExtensions; not run). The
    /// AppHost's edit points services__&lt;service&gt;__http__0 there, not at "http" — HTTP/1.1.
    /// </summary>
    internal Dictionary<string, string> GrpcEndpointOf { get; } = new(StringComparer.Ordinal);

    /// <summary>The name an AppHost gives the host's first http endpoint with Protocols Http2 in its appsettings.json, or null.</summary>
    private static string? HostHttp2Endpoint(string hostDirectory)
    {
        var file = Path.Combine(hostDirectory, "appsettings.json");
        if (!Files.Exists(file) || Read(file) is not { } json ||
            json.FirstOrDefault(pair => pair.Key.Equals("Kestrel", StringComparison.OrdinalIgnoreCase)).Value is not JsonObject kestrel ||
            kestrel.FirstOrDefault(pair => pair.Key.Equals("Endpoints", StringComparison.OrdinalIgnoreCase)).Value is not JsonObject endpoints)
        {
            return null;
        }

        var http = endpoints.Where(pair => pair.Value is JsonObject entry && (entry["Url"]?.ToString() ?? "").StartsWith("http://", StringComparison.OrdinalIgnoreCase)).ToList();
        var served = http.FirstOrDefault(pair => pair.Value is JsonObject entry && entry["Protocols"]?.ToString() == "Http2");
        return served.Key is null ? null : http.Count > 1 ? served.Key : "http";
    }

    /// <summary>
    /// The endpoints of a host join makes, for its gRPC modules without TLS: Kestrel:Endpoints in its
    /// appsettings.json — "Http" at its launch profile's address (Kestrel:Endpoints puts applicationUrl
    /// aside), and an Http2 endpoint for each gRPC module at the address its own launch profile gave
    /// it, so a client that reached the service there reaches the host; a line names them and the
    /// clients' addresses.
    /// </summary>
    private void GrpcEndpoints(string hostDirectory, List<string> owners, IReadOnlyList<(HostInfo Host, ProjectInfo Project)> modules, List<string> hostFiles)
    {
        var hostUrl = HttpUrls(Path.Combine(hostDirectory, "Properties", "launchSettings.json")).FirstOrDefault() ?? "http://localhost:5080";
        var taken = new HashSet<string>([PortOf(hostUrl)], StringComparer.Ordinal);
        // Named as an Aspire AppHost names them (two http entries: by their names), so the AppHost's
        // "http" is the host's Http endpoint still, and its "grpc" the modules'.
        var endpoints = new JsonObject { ["http"] = new JsonObject { ["Url"] = hostUrl } };
        var said = new List<string>();
        var next = 5081;
        foreach (var owner in owners)
        {
            var project = modules.First(module => module.Host.Service == owner).Project;
            var own = HttpUrls(Path.Combine(root, Path.GetDirectoryName(project.Path) ?? "", "Properties", "launchSettings.json"))
                .FirstOrDefault(url => !taken.Contains(PortOf(url)));
            string url;
            if (own is not null)
            {
                url = own;
                said.Add($"{owner} at {url} (its launch profile's: a client that reached it there reaches the host)");
            }
            else
            {
                while (taken.Contains(next.ToString(CultureInfo.InvariantCulture)))
                {
                    next++;
                }

                url = $"http://localhost:{next.ToString(CultureInfo.InvariantCulture)}";
                said.Add($"{owner} at {url} (it had no http address of its own in a launch profile)");
            }

            taken.Add(PortOf(url));
            var name = "grpc" + (owners.Count > 1 ? "-" + new string([.. owner.ToLowerInvariant().Where(char.IsAsciiLetterOrDigit)]) : string.Empty);
            endpoints[name] = new JsonObject { ["Url"] = url, ["Protocols"] = "Http2" };
            GrpcEndpointOf[owner] = name;
        }

        var file = Path.Combine(hostDirectory, "appsettings.json");
        var json = Files.Exists(file) ? Read(file) ?? [] : [];
        if (json["Kestrel"] is not JsonObject kestrel)
        {
            kestrel = [];
            json["Kestrel"] = kestrel;
        }

        kestrel["Endpoints"] = endpoints;
        Json.Write(file, json);

        // The clients' addresses where the host has them — its own files, the services' keys in them: a client's
        // place in a service's file, edited, did not come into the host's (run-aspnetcore) —, each pointed at its
        // endpoint where join knows which.
        GrpcClients(hostDirectory, hostFiles);
        var clients = hostFiles.Where(hostFile => Files.Exists(hostFile) && Read(hostFile) is not null)
            .SelectMany(hostFile => GrpcClientLeaves(Read(hostFile)!).Select(leaf => $"{Relative(hostFile)}:{SettingsPlace(hostFile, leaf.Key).ToString(CultureInfo.InvariantCulture)} {leaf.Key} {leaf.Value}"))
            .Distinct(StringComparer.Ordinal).ToList();
        report.Notes.Add($"{Relative(file)}: Kestrel:Endpoints made by join, as the host is new — Http at {hostUrl} (its launch profile's: with Kestrel:Endpoints, applicationUrl no longer applies), and HTTP/2 without TLS for the gRPC of {string.Join("; ", said)}" +
                         (clients.Count > 0 ? $". The clients' addresses: {string.Join("; ", clients)} — one at another address reaches the host at none of these: point it at its module's" : string.Empty) +
                         UnderAppHost(owners));
    }

    /// <summary>
    /// What a gRPC endpoint of the host's means under an Aspire AppHost of the solution's, or nothing
    /// without one. By Aspire's source, not by a run (eShop): AddProject makes an endpoint
    /// of the host's resource of each Kestrel:Endpoints entry in its appsettings.json — "http" for a
    /// scheme's only entry, the entry's name where two share it —, http2 where its Protocols is Http2,
    /// its port given by Kestrel__Endpoints__&lt;name&gt;__Url; join's edit of the AppHost points
    /// services__&lt;service&gt;__http__0 at the gRPC one (<see cref="GrpcEndpointOf"/>).
    /// </summary>
    private string UnderAppHost(List<string> owners)
    {
        var appHosts = SourceTree.Files(root, "*.csproj")
            .Where(file => IsAppHost(Files.ReadAllText(file))).Select(Relative).ToList();
        return appHosts.Count == 0 ? string.Empty
            : $". Under the AppHost ({string.Join(", ", appHosts)}) these entries are the endpoints of the host's resource, by their names — Aspire's, made of the host's Kestrel:Endpoints, each given its port —, and join's edit of the AppHost points {string.Join(", ", owners.Select(owner => $"services__{owner}__http__0 at GetEndpoint(\"{GrpcEndpointOf.GetValueOrDefault(owner, "grpc")}\")"))}";
    }

    /// <summary>A gRPC client's address among the settings: a key that names grpc, not Kestrel's, valued an http(s) address.</summary>
    private static IEnumerable<KeyValuePair<string, string?>> GrpcClientLeaves(JsonObject json) =>
        Leaves(json).Where(leaf => leaf.Key.Contains("grpc", StringComparison.OrdinalIgnoreCase) && !leaf.Key.StartsWith("Kestrel:", StringComparison.OrdinalIgnoreCase) &&
                                   (leaf.Value ?? "").StartsWith("http", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The host's gRPC clients at a local address (localhost, 127.0.0.1) whose port none of the host's
    /// Kestrel:Endpoints has. Where the endpoint is known — the host's only Http2 one, or the one named
    /// for the module the key names — join points the key at it, in place, and a line says so; else a
    /// problem at each key of a file on disk. An address of another host (a compose name) is the
    /// points-at lines'.
    /// </summary>
    private bool GrpcClients(string hostDirectory, IEnumerable<string>? files = null)
    {
        var settings = Path.Combine(hostDirectory, "appsettings.json");
        var endpoints = Files.Exists(settings) && Read(settings) is { } hostJson
            ? Leaves(hostJson).Where(leaf => leaf.Key.StartsWith("Kestrel:Endpoints:", StringComparison.OrdinalIgnoreCase) && leaf.Key.EndsWith(":Url", StringComparison.OrdinalIgnoreCase) && leaf.Value is not null)
                .Select(leaf => (Name: leaf.Key.Split(':')[2], Url: leaf.Value!, Http2: hostJson["Kestrel"]?["Endpoints"]?[leaf.Key.Split(':')[2]]?["Protocols"]?.ToString() is "Http2" or "Http1AndHttp2")).ToList()
            : [];
        var ports = endpoints.Select(endpoint => PortOf(endpoint.Url)).ToHashSet(StringComparer.Ordinal);
        if (ports.Count == 0)
        {
            return true;
        }

        var served = endpoints.Where(endpoint => endpoint.Http2).ToList();
        var http2 = string.Join(", ", served.Select(endpoint => $"{endpoint.Name} {endpoint.Url}"));
        var held = true;
        foreach (var file in files ?? SettingsFiles(hostDirectory).Where(File.Exists))
        {
            if (!Files.Exists(file) || Read(file) is not { } json)
            {
                continue;
            }

            foreach (var leaf in GrpcClientLeaves(json))
            {
                if (LocalAddress().Match(leaf.Value!) is not { Success: true } local || ports.Contains(local.Groups["port"].Value))
                {
                    continue;
                }

                // The endpoint it means: the only Http2 one, or the one whose module the key names —
                // grpc-discount for GrpcSettings:DiscountUrl.
                var key = Letters(leaf.Key);
                var named = served.Where(endpoint => endpoint.Name.StartsWith("grpc-", StringComparison.OrdinalIgnoreCase) && Letters(endpoint.Name[5..]) is { Length: > 0 } module && key.Contains(module, StringComparison.Ordinal)).ToList();
                var target = served.Count == 1 ? served[0] : named.Count == 1 ? named[0] : default;
                var line = SettingsPlace(file, leaf.Key);
                if (target.Name is not null && PointAt(file, line, leaf.Value!, target.Url))
                {
                    report.Steps.Add($"{Relative(file)}:{line.ToString(CultureInfo.InvariantCulture)}: {leaf.Key} pointed by join at the host's Http2 endpoint {target.Name} ({target.Url}) — it was {leaf.Value}, an address the host serves none of: in one host the module it calls answers there");
                    continue;
                }

                if (!File.Exists(file))
                {
                    continue;
                }

                Problem("settings", Relative(file), $"{leaf.Key} is {leaf.Value}, a gRPC client's address at none of the host's endpoints: in one host the module it calls answers at the host's{(http2.Length > 0 ? $" Http2 endpoint ({http2})" : " endpoints")}{(served.Count > 1 ? " — which of them the key does not say" : string.Empty)}", "grpc-client", line,
                    doing: $"Point {leaf.Key} in {Relative(file)} at the host's endpoint that serves the module it calls; then run join again.");
                held = false;
            }
        }

        return held;
    }

    /// <summary>A name's letters and digits, lower case: GrpcSettings:DiscountUrl → grpcsettingsdiscounturl.</summary>
    private static string Letters(string name) => new([.. name.ToLowerInvariant().Where(char.IsAsciiLetterOrDigit)]);

    /// <summary>Writes an address in place of another at its key's line of a settings file, the rest of the file as it was.</summary>
    private static bool PointAt(string file, int line, string was, string url)
    {
        var lines = Files.ReadAllText(file).Split('\n');
        var quoted = $"\"{was}\"";
        if (line < 1 || line > lines.Length)
        {
            return false;
        }

        var at = lines[line - 1].IndexOf(quoted, StringComparison.Ordinal);
        if (at < 0)
        {
            return false;
        }

        lines[line - 1] = string.Concat(lines[line - 1].AsSpan(0, at), $"\"{url}\"", lines[line - 1].AsSpan(at + quoted.Length));
        Files.Write(file, string.Join('\n', lines));
        return true;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^https?://(localhost|127\.0\.0\.1|\[::1\]):(?<port>\d{2,5})(/|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.ExplicitCapture)]
    private static partial System.Text.RegularExpressions.Regex LocalAddress();

    /// <summary>The http (not https) addresses of a launch settings file's profiles, in their order.</summary>
    private static List<string> HttpUrls(string file) =>
        !Files.Exists(file) ? [] :
        [.. System.Text.RegularExpressions.Regex.Matches(Files.ReadAllText(file), @"""applicationUrl""\s*:\s*""([^""]*)""")
            .SelectMany(match => match.Groups[1].Value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Where(url => url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>The service, with the http address of its launch profile where it has one.</summary>
    private string AtItsAddress(string owner, IReadOnlyList<(HostInfo Host, ProjectInfo Project)> modules) =>
        HttpUrls(Path.Combine(root, Path.GetDirectoryName(modules.First(module => module.Host.Service == owner).Project.Path) ?? "", "Properties", "launchSettings.json")) is [var url, ..]
            ? $"{owner} at {url}" : $"{owner} over http";

    private static string PortOf(string url) => System.Text.RegularExpressions.Regex.Match(url, @":(\d{2,5})/?$") is { Success: true } port ? port.Groups[1].Value : url;

    /// <summary>The types convert found a package registers in each module as a sequence (rule 11): allowed in the host's check.</summary>
    internal List<string> PackageSequences { get; } = [];

    /// <summary>
    /// PackageSequences under FusionModules:AllowedServiceCollisions in the host's appsettings.json —
    /// simple-store's MassTransit agents, outbox and inbox registrations, one a bus — beside what it allows already.
    /// </summary>
    private void AllowPackageSequences(string hostDirectory)
    {
        // A host FusionModules' build reaches knows the solution's assemblies, and its startup check
        // leaves a package's registrations alone: nothing to allow. One that references the bare
        // assembly (no build targets) does not, and checks every registration.
        if (PackageSequences.Count == 0 || generator)
        {
            return;
        }

        var file = Path.Combine(hostDirectory, "appsettings.json");
        var json = Files.Exists(file) ? Read(file) ?? [] : [];
        if (json["FusionModules"] is not JsonObject section)
        {
            section = [];
            json["FusionModules"] = section;
        }

        var listed = section["AllowedServiceCollisions"] switch
        {
            JsonArray array => array.Select(item => item?.ToString() ?? string.Empty).ToList(),
            { } value => [.. value.ToString().Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)],
            null => new List<string>(),
        };
        var added = PackageSequences.Where(type => !listed.Contains(type, StringComparer.Ordinal)).Distinct(StringComparer.Ordinal).ToList();
        if (added.Count == 0)
        {
            return;
        }

        section["AllowedServiceCollisions"] = string.Join(";", listed.Concat(added));
        Json.Write(file, json);
        report.Steps.Add($"{Relative(file)}: FusionModules:AllowedServiceCollisions allows {string.Join(", ", added)} — a package's registrations each module makes, read by it as a sequence (rule 11)");
    }

    /// <summary>
    /// One key, each place's value: two values are one problem, at the first place, naming every place and its value —
    /// but under Logging, where the host's level is the one that applies, said in a line.
    /// </summary>
    private bool Conflicts(List<(string Owner, string File, JsonObject Json)> sources, Func<string, string, int> line)
    {
        var held = true;
        foreach (var difference in SettingsTree.Differences([.. sources.Select(source => source.Json)]))
        {
            var key = difference.Key;
            // Two lists of one length that hold different keys: what each has that another lacks is the difference.
            var common = difference.Having.Select(item => SettingsTree.LeafKeys(item.Node).ToHashSet(StringComparer.OrdinalIgnoreCase)).Aggregate((all, keys) => { all.IntersectWith(keys); return all; });
            var sameLength = difference.Having.TrueForAll(item => item.Node is JsonArray) && difference.Having.Select(item => ((JsonArray)item.Node!).Count).Distinct().Count() == 1;
            var having = difference.Having.Select(item =>
            {
                var own = sameLength ? SettingsTree.LeafKeys(item.Node).Except(common, StringComparer.OrdinalIgnoreCase).ToList() : [];
                return (sources[item.Source].Owner, sources[item.Source].File, Value: Shown(key, item.Node) + (own.Count == 0 ? string.Empty : $" with {string.Join(", ", own.Take(3))}{(own.Count > 3 ? ", …" : string.Empty)}"));
            }).ToList();

            if (key.Equals("Logging", StringComparison.OrdinalIgnoreCase) || key.StartsWith("Logging:", StringComparison.OrdinalIgnoreCase))
            {
                // A key of Logging that is no level — progcoder's Logging:Serilog:ServiceName — was "the host's level
                // applies", and the host logged as app.job, the first module's.
                var shown = string.Join(", ", having.Select(item => $"{item.Owner} {item.Value}"));
                var applies = having.Any(item => item.Owner == "the host") ? "the host's" : $"{having[0].Owner}'s, the first module's, which join writes in the host's settings,";
                report.Notes.Add(key.Contains(":LogLevel:", StringComparison.OrdinalIgnoreCase) || key.EndsWith(":LogLevel", StringComparison.OrdinalIgnoreCase)
                    ? $"{key}: the host's level applies in one process ({shown})"
                    : $"{key}: one process has one value, and {applies} applies to every module ({shown})");
                continue;
            }

            // One problem a key, with every place and its value: eShop's six keys were 23 lines.
            held = false;
            var (owner, file, value) = having[0];
            var others = string.Join("; ", having.Skip(1).Select(other => $"{other.Value} in {Relative(other.File)}:{line(other.File, key).ToString(CultureInfo.InvariantCulture)} ({other.Owner})"));
            Problem("settings", Relative(file), $"{key} is {value} here ({owner}); {others}. One process has one value of a key", "key-conflict", line(file, key),
                doing: KeyConflictDo(key, difference.OfShape ? "<value as JSON>" : "<value>"));
        }

        return held;
    }

    /// <summary>
    /// What to do with a key of two values, by who reads it. ms-sample, eShop: the one
    /// value first, unwarned — RabbitMq:QueueName_… merged two subscribers' queues, Identity:Audience
    /// broke one module's tokens: a key of each module's own first, where the module's code reads it.
    /// eShop: where only the modules' shared code reads it — EventBus:SubscriptionClientName
    /// by the event bus convert made one a process, Identity:Audience by AddDefaultAuthentication —, a
    /// key of each module's own was no edit of the settings at all, and the one value was forbidden.
    /// </summary>
    private string KeyConflictDo(string key, string value)
    {
        var reads = KeyReads(key);
        var own = reads.Where(read => !read.Shared).Select(read => read.Place).ToList();
        if (own.Count > 0)
        {
            var shared = reads.Where(read => read.Shared).Select(read => read.Place).ToList();
            return $"Make each module read the value of {key} it needs, where it is read ({string.Join(", ", own)}){(shared.Count > 0 ? $" — shared code reads it too ({string.Join(", ", shared)}), one value there" : string.Empty)}; then run join again.";
        }

        // A library of some of the modules each — progcoder's Basket.Infrastructure and Catalog.Infrastructure, one
        // connection string each for their modules: each library's own key, at its read.
        var libraries = reads.Where(read => read.Family is not null).Select(read => ProjectDirectory(Path.Combine(root, read.Place[..read.Place.LastIndexOf(':')])))
            .Distinct(StringComparer.OrdinalIgnoreCase).Count();
        if (libraries > 1)
        {
            return $"Make each library that reads {key} read the value its modules need, where it reads it ({string.Join(", ", reads.Select(read => $"{read.Place} ({string.Join(", ", read.Family ?? [])})"))}); then run join again.";
        }

        // Only the modules' shared code reads it or a section above it — eShop's EventBusRabbitMQ bus, one a process after
        // convert; one JwtBearer registration; AddDefaultOpenApi's GetSection("OpenApi"), where OpenApi:Auth:* itself is read
        // nowhere —: whichever module runs it, it reads one value in one process, and "each module reads its own" was no edit
        // anyone could make (eShop).
        // No reader join sees — a package's (AddNpgsqlDbContext("Db") reads ConnectionStrings:Db), or a name join does not resolve —:
        // which it is join cannot tell, and one value of two databases' would merge them; both, as facts.
        if (reads.Count == 0)
        {
            return $"Make each module read the value of {key} it needs where its code reads it, or, where a package reads it — one value in one process —, give it one: run join again with --setting {key}={value}. No line of the solution's code names {key} or a section above it.";
        }

        return $"Give {key} one value: run join again with --setting {key}={value} — the code that reads it or a section above it is the modules' shared code ({string.Join(", ", reads.Select(read => read.Place))}): it reads one value in one process, whichever module runs it.";
    }

    /// <summary>The keys of --setting a settings file named, and the host got in its file of that name.</summary>
    private readonly HashSet<string> settingsGiven = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The value as the settings had it: a string where they wrote one, else true, false or a number where it is one; a list or a section, as
    /// JSON, where one of them has one. A value alone for a key that is a list everywhere would take the list away: an input error.
    /// </summary>
    private JsonNode? Typed(string key, string value, List<(string File, JsonNode? Node)> having)
    {
        JsonNode? parsed;
        try
        {
            parsed = JsonNode.Parse(value);
        }
        catch (System.Text.Json.JsonException)
        {
            // Then a string, as given.
            parsed = null;
        }

        if (having.Find(item => item.Node is JsonObject or JsonArray) is { Node: { } container } place)
        {
            if (parsed is JsonObject or JsonArray)
            {
                return parsed;
            }

            if (having.TrueForAll(item => item.Node is JsonObject or JsonArray))
            {
                throw new InventoryInputException(container is JsonArray
                    ? $"--setting {key}=…: {key} is a list in {Relative(place.File)}. Give the whole of it as JSON, --setting {key}=[…], or one item, --setting {key}:0=…"
                    : $"--setting {key}=…: {key} is a section in {Relative(place.File)}. Give the whole of it as JSON, --setting {key}={{…}}, or a key in it, --setting {key}:<name>=…");
            }
        }

        var sample = having.Select(item => item.Node).OfType<JsonValue>().FirstOrDefault();
        return sample is not null && sample.GetValueKind() != System.Text.Json.JsonValueKind.String && parsed is JsonValue ? parsed : JsonValue.Create(value);
    }

    /// <summary>The modules whose settings are being joined: whose own code a key's read is in.</summary>
    private IReadOnlyList<(HostInfo Host, ProjectInfo Project)> settingsModules = [];

    private ConfigReads? configReads;

    private readonly Dictionary<string, string[]> sourceLines = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The lines of the solution's code that read a key — by its name, or its section's — constants
    /// resolved; each a place, and whether it is no module's own code (shared, the host's). Tests' code
    /// is no reader of the process's settings.
    /// </summary>
    private List<(string Place, bool Shared, List<string>? Family)> KeyReads(string key)
    {
        configReads ??= ConfigReads.Of(Markers.Sources(root));
        var owned = settingsModules.Select(module => Path.GetDirectoryName(Path.GetFullPath(Path.Combine(root, module.Project.Path)))! + Path.DirectorySeparatorChar).ToList();
        var reaches = settingsModules.Select(module => (module.Host.Service, Directories: ProjectReferences.Reach(Path.Combine(root, module.Project.Path)).Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase))).ToList();
        var segments = key.Split(':');
        var parent = string.Join(':', segments[..^1]);
        // Every section above the key: eShop's AddDefaultOpenApi reads GetSection("OpenApi") once a process, and
        // OpenApi:Auth:AppName was "no line of the solution's code names" it — a key of each module's own first,
        // which shared code cannot read (eShop).
        var ancestors = Enumerable.Range(1, Math.Max(0, segments.Length - 1)).Select(count => string.Join(':', segments[..count])).ToList();
        var reader = new System.Text.RegularExpressions.Regex(
            $@"""{System.Text.RegularExpressions.Regex.Escape(key)}""" +
            (segments is ["ConnectionStrings", var name] ? $@"|GetConnectionString\(\s*""{System.Text.RegularExpressions.Regex.Escape(name)}""\s*\)" : string.Empty) +
            (ancestors.Count > 0 ? $@"|Get(Required)?Section\(\s*""({string.Join('|', ancestors.Select(System.Text.RegularExpressions.Regex.Escape))})""\s*\)" : string.Empty),
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var found = new List<(string Place, bool Shared, List<string>? Family)>();
        foreach (var file in Markers.Sources(root))
        {
            var full = Path.GetFullPath(file);
            if (InTests(full))
            {
                continue;
            }

            var lines = sourceLines.TryGetValue(full, out var read) ? read : sourceLines[full] = Files.ReadAllLines(full);
            for (var i = 0; i < lines.Length; i++)
            {
                // A section named by a constant of any spelling: eShop's GetRequiredSection(SectionName), "EventBus".
                if (!lines[i].TrimStart().StartsWith("//", StringComparison.Ordinal) &&
                    (reader.IsMatch(configReads.Resolve(lines[i])) ||
                     (parent.Length > 0 && System.Text.RegularExpressions.Regex.Matches(lines[i], @"Get(?:Required)?Section\(\s*([A-Za-z_][\w.]*)\s*\)")
                         .Any(match => ancestors.Contains(configReads.Constant(match.Groups[1].Value) ?? string.Empty, StringComparer.OrdinalIgnoreCase)))))
                {
                    var shared = !owned.Any(directory => full.StartsWith(directory, StringComparison.OrdinalIgnoreCase));
                    var project = shared ? ProjectDirectory(full) : null;
                    var readers = project is null ? [] : reaches.Where(reach => reach.Directories.Contains(project)).Select(reach => reach.Service).ToList();

                    // An application no module reaches — ms-sample's gateways, ProductService's Startup —: another
                    // process, not the modules' shared code.
                    if (project is not null && readers.Count == 0 && (Files.Exists(Path.Combine(project, "Program.cs")) || Files.Exists(Path.Combine(project, "Startup.cs"))))
                    {
                        continue;
                    }

                    found.Add(($"{Relative(full)}:{(i + 1).ToString(CultureInfo.InvariantCulture)}", shared, readers.Count > 0 && readers.Count < reaches.Count ? readers : null));
                }
            }
        }

        return found;
    }

    /// <summary>The directory of the nearest project file above a file, within the solution; null without one.</summary>
    private string? ProjectDirectory(string file) => Path.GetDirectoryName(ProcessFacts.NearestProject(file, root));

    /// <summary>A key's node as a problem's line shows it: a value as below, a list or a section by what it is.</summary>
    private static string Shown(string key, JsonNode? node) => node switch
    {
        JsonArray list => $"a list of {list.Count.ToString(CultureInfo.InvariantCulture)}",
        JsonObject => "a section",
        _ => Shown(key, node?.ToString()),
    };

    /// <summary>
    /// A value as a problem's line shows it: a secret's masked as convert masks it (progcoder's passwords,
    /// arcade's PartnerPublicKey) — with a short digest, so that two secrets that differ read so —, its line
    /// breaks escaped and a long one cut (a PEM key broke the line in twenty).
    /// </summary>
    internal static string Shown(string key, string? value)
    {
        if (value is null)
        {
            return "null";
        }

        var masked = Probe.Secrets.Mask(key, value) ?? value;
        if (masked == Probe.Secrets.Masked)
        {
            var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value)))[..4].ToLowerInvariant();
            return $"'{Probe.Secrets.Masked}' (a secret, #{digest})";
        }

        var line = masked.Replace("\r", string.Empty, StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal);
        return line.Length > 120 ? $"'{line[..100]}…' ({line.Length.ToString(CultureInfo.InvariantCulture)} characters)" : $"'{line}'";
    }

    /// <summary>
    /// A module's SQLite connection at a relative path opens from the process's current directory — the host's, once joined:
    /// run-aspnetcore's `Data Source=discountdb` made src/ModulesHost/discountdb, beside the service's own database in git with
    /// its seeded coupons, and join said nothing. A line at each.
    /// </summary>
    private void RelativeSqlite(string hostDirectory, IReadOnlyList<(HostInfo Host, ProjectInfo Project)> modules)
    {
        foreach (var (service, project) in modules)
        {
            var projectPath = Path.Combine(root, project.Path);
            if (!ProjectReferences.Reach(projectPath).Any(directory => SourceTree.Files(directory, "*.csproj").Any(file => Files.Exists(file) && Files.ReadAllText(file).Contains("Sqlite", StringComparison.OrdinalIgnoreCase))))
            {
                continue;
            }

            var directory = Path.GetDirectoryName(projectPath)!;
            foreach (var file in SettingsFiles(directory).Where(file => Read(file) is not null))
            {
                foreach (var (key, value) in Leaves(Read(file)!).Where(leaf => leaf.Key.StartsWith("ConnectionStrings:", StringComparison.OrdinalIgnoreCase) && leaf.Value is not null))
                {
                    var source = System.Text.RegularExpressions.Regex.Match(value!, @"(?:^|;)\s*(?:Data Source|DataSource|Filename)\s*=\s*(?<path>[^;]+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    var path = source.Success ? source.Groups["path"].Value.Trim().Trim('"', '\'') : null;
                    if (path is null || path.Length == 0 || Path.IsPathRooted(path) || path.Contains(":memory:", StringComparison.OrdinalIgnoreCase) || path.Contains('|', StringComparison.Ordinal) ||
                        System.Text.RegularExpressions.Regex.IsMatch(value!, @"(?:^|;)\s*(?:Server|Host|Initial Catalog|Database|User Id|Integrated Security)\s*=", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                    {
                        continue;
                    }

                    var own = Path.Combine(directory, path);
                    report.Notes.Add($"{Relative(file)}:{SettingsPlace(file, key).ToString(CultureInfo.InvariantCulture)}: {key} of {service.Service} is SQLite at a relative path, '{path}' — opened from the process's current directory, in the host {Relative(hostDirectory)}'s, not {Relative(directory)}'s" +
                                     (Files.Exists(own) ? $": the service's own database, {Relative(own)}, is not the one the host opens" : string.Empty) +
                                     " — give it a path that does not depend on where the process starts (absolute, or built from the content root)");
                }
            }
        }
    }

    /// <summary>The 1-based line of a configuration key in a settings file; 1 where it is not found.</summary>
    private static int SettingsPlace(string file, string key) => Math.Max(0, AppSettingsReader.KeyLine(Files.ReadAllBytes(file), key)) + 1;

    /// <summary>The 1-based line of a variable's name in a launchSettings.json.</summary>
    private static int VariablePlace(string file, string name) =>
        Array.FindIndex(Files.ReadAllLines(file), line => line.Contains($"\"{name}\"", StringComparison.OrdinalIgnoreCase)) + 1 is var found and > 0 ? found : 1;

    /// <summary>The launch profiles' variables — the first profile that runs the project — of the services, into the host's.</summary>
    private bool LaunchVariables(string hostPath, IReadOnlyList<(HostInfo Host, ProjectInfo Project)> modules)
    {
        var hostSettings = Path.Combine(Path.GetDirectoryName(hostPath)!, "Properties", "launchSettings.json");
        var sources = new List<(string Owner, string File, JsonObject Variables)>();
        if (Files.Exists(hostSettings) && ProfileVariables(hostSettings) is { } host)
        {
            sources.Add(("the host", hostSettings, Taken(host.Variables)));
        }

        foreach (var (service, project) in modules)
        {
            var file = Path.Combine(root, Path.GetDirectoryName(project.Path) ?? "", "Properties", "launchSettings.json");
            if (Files.Exists(file) && ProfileVariables(file) is { } variables)
            {
                sources.Add((service.Service, file, Taken(variables.Variables)));
            }
        }

        if (!Conflicts(sources, VariablePlace))
        {
            return false;
        }

        if (!Files.Exists(hostSettings) || ProfileVariables(hostSettings) is not { } target)
        {
            return true;
        }

        var added = new List<string>();
        var addresses = AddressPatterns(modules);
        foreach (var (owner, file, variables) in sources.Where(source => source.Owner != "the host"))
        {
            foreach (var (name, value) in variables.Where(pair => !target.Variables.ContainsKey(pair.Key)).Select(pair => (pair.Key, pair.Value?.ToString())))
            {
                // An address of a service that is a module now is no address in the host: eShop's
                // Identity__Url=http://localhost:5223, identity-api's port, written for WebApp to call itself there.
                if (addresses.FirstOrDefault(address => address.Pattern.IsMatch(value ?? string.Empty)) is { Pattern: not null } at)
                {
                    report.Notes.Add($"{Relative(file)}:{VariablePlace(file, name).ToString(CultureInfo.InvariantCulture)} — points at {at.Service}, which is a module of {Path.GetFileNameWithoutExtension(hostPath)} now: {name} not taken into the host's launch profile ({owner}'s: {value})");
                    continue;
                }

                target.Variables[name] = value;
                target.Json[name] = value;
                added.Add(name);
            }
        }

        if (added.Count > 0)
        {
            Json.Write(hostSettings, target.Root);
            report.Steps.Add($"{Relative(hostSettings)}: the modules' launch variables {string.Join(", ", added)}");
        }

        return true;
    }

    /// <summary>The variables that are not the host's own to say.</summary>
    private static JsonObject Taken(Dictionary<string, string?> variables) =>
        new(variables.Where(pair => !HostVariables.Contains(pair.Key)).Select(pair => KeyValuePair.Create(pair.Key, (JsonNode?)pair.Value)));

    /// <summary>A launchSettings.json's first profile that runs the project: its variables, and the JSON to add to.</summary>
    private static (JsonObject Root, JsonObject Json, Dictionary<string, string?> Variables)? ProfileVariables(string file)
    {
        if (Read(file) is not { } settings ||
            settings["profiles"] is not JsonObject profiles ||
            profiles.Select(pair => pair.Value).OfType<JsonObject>().FirstOrDefault(profile => (string?)profile["commandName"] == "Project") is not { } profile)
        {
            return null;
        }

        if (profile["environmentVariables"] is not JsonObject variables)
        {
            variables = [];
            profile["environmentVariables"] = variables;
        }

        return (settings, variables, variables.ToDictionary(pair => pair.Key, pair => pair.Value?.ToString(), StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>The appsettings*.json files of a project's folder, its own (not below).</summary>
    private static IEnumerable<string> SettingsFiles(string directory)
    {
        // And the ones this run holds in memory that the disk has not yet: a host join makes has all of its settings there, and
        // a context that opened the website's database in it was "the probe's environment" on the first run and a marker on the
        // second (eShopLite, 0.22).
        var own = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar);
        var added = (Files.Overlay?.Added(directory, "appsettings*.json") ?? [])
            .Where(file => string.Equals(Path.GetDirectoryName(Path.GetFullPath(file)), own, StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal);
        return Directory.Exists(directory)
            ? Directory.EnumerateFiles(directory, "appsettings*.json").Where(file => !(Files.Overlay?.IsDeleted(file) ?? false)).Concat(added)
            : added;
    }

    private static JsonObject? Read(string file) => Json.Read(file) as JsonObject;

    /// <summary>Whether a profile of launchSettings.json starts the project with addresses of which none is https.</summary>
    private static bool LaunchesWithoutHttps(string launchSettings) =>
        Read(launchSettings) is { } json && Leaves(json).Any(leaf => leaf.Key.StartsWith("profiles:", StringComparison.OrdinalIgnoreCase) && leaf.Key.EndsWith(":applicationUrl", StringComparison.OrdinalIgnoreCase) &&
                                                                   leaf.Value is { Length: > 0 } urls && !urls.Contains("https://", StringComparison.OrdinalIgnoreCase));

    /// <summary>A settings file's leaves as configuration keys: Logging:LogLevel:Default, Items:0.</summary>
    private static Dictionary<string, string?> Leaves(JsonObject json)
    {
        var leaves = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        void Walk(JsonNode? node, string prefix)
        {
            switch (node)
            {
                case JsonObject obj:
                    // "//", "//Logging", "Provider://": comments by JSON's convention, read by no one (arcade).
                    foreach (var (key, value) in obj.Where(pair => !pair.Key.StartsWith("//", StringComparison.Ordinal)))
                    {
                        Walk(value, prefix.Length == 0 ? key : $"{prefix}:{key}");
                    }

                    break;
                case JsonArray array:
                    for (var index = 0; index < array.Count; index++)
                    {
                        Walk(array[index], $"{prefix}:{index.ToString(CultureInfo.InvariantCulture)}");
                    }

                    break;
                default:
                    leaves[prefix] = node?.ToString();
                    break;
            }
        }

        Walk(json, "");
        return leaves;
    }
}
