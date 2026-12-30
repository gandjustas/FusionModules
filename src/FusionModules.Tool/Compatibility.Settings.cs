using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using YamlDotNet.RepresentationModel;

namespace FusionModules.Tool;

/// <summary>Part of <see cref="Compatibility"/>: settings.</summary>
internal static partial class Compatibility
{
    private static Regex Reader(string key)
    {
        var segments = key.Split(':');
        return segments.Length == 2 && segments[0].Equals("ConnectionStrings", StringComparison.OrdinalIgnoreCase)
            ? new Regex($@"GetConnectionString\(\s*""{Regex.Escape(segments[1])}""\s*\)|""{Regex.Escape(key)}""", RegexOptions.IgnoreCase)
            : new Regex($@"""{Regex.Escape(key)}""|GetSection\(\s*""{Regex.Escape(string.Join(':', segments[..^1]))}""\s*\)", RegexOptions.IgnoreCase);
    }

    /// <summary>
    /// A key the modules value otherwise — a connection string or any other but the host's own
    /// (<see cref="Ignored"/>). Where each module's own code reads it by name, a key per reader is
    /// convert's edit (KeyPerReader). Where shared code reads it, or a name made of constants, one
    /// process reads one value: a marker at the read, else in the module's class — but for a
    /// connection string most modules share, which convert sets for the others.
    /// </summary>
    private static IEnumerable<Card> Settings(InventoryDocument before, List<HostInfo> modules, ISolutionView view, string root, ConfigReads reads, SourceFiles sources)
    {
        var files = modules.SelectMany(module => module.Configuration?.Keys ?? Enumerable.Empty<string>()).Distinct(StringComparer.OrdinalIgnoreCase);
        // Test code sets keys for its fixtures; it is no reader of the process's settings.
        var shared = sources.Shared;
        var handled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            var values = modules.Select(module => (module.Service, Value: module.Configuration?.GetValueOrDefault(file))).Where(item => item.Value is not null).ToList();
            foreach (var key in values.SelectMany(item => item.Value!.Keys).Distinct(StringComparer.OrdinalIgnoreCase).Where(key => !Ignored(key)))
            {
                // Every key the modules value otherwise: one process reads one value — a connection
                // string one database for every module, any other key one setting for all of them.
                var valued = values.Where(item => item.Value!.ContainsKey(key)).Select(item => (item.Service, Value: item.Value![key])).ToList();
                if (valued.Count < 2 || valued.Select(item => item.Value).Distinct(StringComparer.Ordinal).Count() < 2)
                {
                    continue;
                }

                var reader = Reader(key);
                // Each value with readers of its own: a key per value, the reads and the settings both.
                if (handled.Contains(key))
                {
                    continue;
                }

                if (KeyPerReader(before, key, view, root, reads, reader, sources) is { } perReader)
                {
                    handled.Add(key);
                    yield return perReader;
                    continue;
                }

                bool Reads(string source) => sources.Lines(source).Any(line => reader.IsMatch(reads.Resolve(line)));
                var unread = valued.Where(item => !sources.Own(item.Service).Any(Reads)).ToList();

                // Where shared code reads it — by its name or through constants — it reads it once for
                // the process: a key per module is no edit of a value there.
                CardPlace? anchor = null;
                foreach (var source in shared)
                {
                    var lines = sources.Lines(source);
                    var at = Array.FindIndex(lines, line => reader.IsMatch(reads.Resolve(line)));
                    if (at >= 0)
                    {
                        var quote = lines[at].Trim();
                        anchor = new CardPlace { File = view.Relative(source), Line = at + 1, Quote = quote, Was = quote };
                        break;
                    }
                }

                // Each module's own code reads it (constants resolved), and no other value is read: no line.
                if (anchor is null && unread.Count == 0)
                {
                    continue;
                }

                var sharedRead = anchor is not null;
                anchor ??= ModuleClass(view, unread[0].Service);
                if (anchor is null)
                {
                    continue;
                }

                var connection = key.StartsWith("ConnectionStrings:", StringComparison.OrdinalIgnoreCase);
                var counts = valued.GroupBy(item => item.Value, StringComparer.Ordinal).OrderByDescending(group => group.Count()).ToList();
                var majority = counts[0].Count() * 2 > valued.Count ? counts[0].Key : null;

                // The modules' settings lines: the value each has, and the one it gets.
                var settingsPlaces = new List<(string Service, string? Value, CardPlace Place)>();
                foreach (var (service, value) in valued)
                {
                    var settings = Path.Combine(Path.GetDirectoryName(Path.Combine(root, modules.First(module => module.Service == service).Project))!, file);
                    if (!Files.Exists(settings))
                    {
                        continue;
                    }

                    // By the key's path alone: the inventory's values have their secrets masked.
                    var lines = sources.Lines(settings);
                    var at = AppSettingsReader.KeyLine(Files.ReadAllBytes(settings), key);
                    if (at < 0)
                    {
                        continue;
                    }

                    var quote = lines[at].Trim();
                    settingsPlaces.Add((service, value, new CardPlace { File = view.Relative(settings), Line = at + 1, Quote = quote, Was = quote }));
                }

                // Decided where shared code reads it and most modules have one value: that one, set
                // in the settings of each module that has another — named, with what it changes.
                var changing = valued.Where(item => item.Value != majority).ToList();

                // The majority's value as its settings write it — unmasked — from one of its modules' lines.
                var majorityRaw = settingsPlaces.Where(place => place.Value == majority).Select(place => RawValue(place.Place.Quote)).FirstOrDefault(raw => raw is not null);
                // Only a connection string is decided for the modules (most of them keep their database);
                // any other setting is the owner's to choose.
                var decided = connection && sharedRead && majority is not null &&
                              changing.All(item => settingsPlaces.Any(place => place.Service == item.Service)) && majorityRaw is not null;
                var places = new List<CardPlace> { anchor };
                foreach (var (_, value, place) in settingsPlaces)
                {
                    place.Became = !decided || value == majority ? null
                        : RawValue(place.Quote) is { } written && majorityRaw is not null ? place.Quote.Replace(written, majorityRaw, StringComparison.Ordinal) : null;
                    if (!decided || value != majority)
                    {
                        places.Add(place);
                    }
                }

                var list = string.Join(", ", valued.Select(item => $"{item.Service} {Json(item.Value)}"));
                var options = string.Join("; ", counts.Select(group => $"{Json(group.Key)}: {string.Join(", ", group.Select(item => item.Service))} keep what they read, {string.Join(", ", valued.Where(item => item.Value != group.Key).Select(item => item.Service).DefaultIfEmpty("none"))} read another"));
                yield return new Card
                {
                    Kind = "settings-key",
                    Key = $"settings-key|{file}|{key}",
                    Title = $"'{key}' ({file}) is valued otherwise by the modules, and one process reads one value",
                    Why = $"{list}. " + (sharedRead
                        ? $"Shared code reads it at {anchor.File}:{anchor.Line}, once for the process: in one host every module reads one value, and no module can have a key of its own unless that shared code takes it from the module."
                        : $"No code of the solution that {string.Join(", ", unread.Select(item => item.Service))} run reads it by a name the analysis follows — a library reads it (an integration by its connection name, say) — so convert cannot rename it per module."),
                    Choice = decided
                        ? $"One value for the process, the one most modules have: {Json(majority)} ({counts[0].Count()} of {valued.Count}: {string.Join(", ", counts[0].Select(item => item.Service))}). " +
                          // arcade's simulator (round 4, 2.6): "ran with … read it in the host … Set it in their settings below" —
                          // not a sentence, "below" pointed nowhere, and the edit changed what the service reads alone too.
                          $"{string.Join(", ", changing.Select(item => $"{item.Service}, which ran with {Json(item.Value)},"))} {(changing.Count == 1 ? "reads" : "read")} that one in the host — " + (connection ? "another database for " + (changing.Count == 1 ? "that module" : "those modules") + ", as the shared code reads one for the process" : "as the shared code reads one for the process") +
                          $". convert writes it in {(changing.Count == 1 ? "its settings" : "their settings")} at the lines of this marker; run alone, {(changing.Count == 1 ? "that service reads" : "those services read")} it too — to keep {(changing.Count == 1 ? "its own value" : "their own values")} there, set {(changing.Count == 1 ? "it" : "each")} in the service's environment (its launch profile, compose or AppHost), which the settings file does not override."
                        : sharedRead
                            ? (majority is not null ? $"Most modules have {Json(majority)}, but the settings line of {string.Join(", ", changing.Where(item => !settingsPlaces.Any(place => place.Service == item.Service)).Select(item => item.Service).DefaultIfEmpty("a module"))} to set it in is not one this marker can follow. Options — {options}." : $"No value is most of the modules', and shared code reads one for the process. Options — {options}. A key per module needs the shared code above to take the name from each module.")
                            : $"No edit of a value keeps each module's: one value is {(connection ? "one database" : "one setting")} for every module. Options — {options}; or a key per module: each module's registration names its own (its connection name, say) and its settings carry it.",
                    Services = [with(global::System.StringComparer.Ordinal), .. valued.Select(item => item.Service)],
                    Places = places,
                };
            }
        }
    }

    /// <summary>
    /// A key the modules value otherwise, where each value has readers of its own: the services that
    /// share a project reading it (Basket.Api and Basket.Worker.Outbox through Basket.Infrastructure)
    /// share one value. Each such group but the largest gets a key of its own — '<Group><Leaf>' —
    /// in every read of its projects (constants resolved), in its services' settings, and in their
    /// containers' environment: each service reads what it read, in one process too. Null where a
    /// project reading it serves services that value it otherwise: then one process reads one value.
    /// </summary>
    private static Card? KeyPerReader(InventoryDocument before, string key, ISolutionView view, string root, ConfigReads reads, Regex reader, SourceFiles sources)
    {
        // The services that value the key, by settings file: every host, module or not.
        var valuedBy = new Dictionary<string, Dictionary<string, string?>>(StringComparer.OrdinalIgnoreCase);
        foreach (var host in before.Hosts)
        {
            foreach (var (file, settings) in host.Configuration ?? [with(global::System.StringComparer.Ordinal)])
            {
                if (settings.TryGetValue(key, out var value))
                {
                    (valuedBy.TryGetValue(host.Service, out var files) ? files : valuedBy[host.Service] = new(StringComparer.OrdinalIgnoreCase))[file] = value;
                }
            }
        }

        // The services whose project is it or references it.
        HashSet<string> Reaching(string projectPath) => before.Hosts
            .Where(host => host.Project == projectPath || before.Projects.FirstOrDefault(project => project.Path == host.Project)?.TransitiveProjectReferences.Contains(projectPath, StringComparer.OrdinalIgnoreCase) == true)
            .Select(host => host.Service).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Where it is read, and by whom: a group is the services one reading project serves, joined.
        var sites = new List<(string File, int Line, string Text, string Project)>();
        foreach (var source in sources.All)
        {
            var lines = sources.Lines(source);
            for (var i = 0; i < lines.Length; i++)
            {
                if (!lines[i].TrimStart().StartsWith("//", StringComparison.Ordinal) && reader.IsMatch(reads.Resolve(lines[i])) &&
                    Owner(before, root, source) is { } owner)
                {
                    sites.Add((source, i, lines[i], owner.Path));
                }
            }
        }

        if (sites.Count == 0)
        {
            return null;
        }

        var group = valuedBy.Keys.ToDictionary(service => service, service => service, StringComparer.OrdinalIgnoreCase);
        string Find(string service) => group[service] == service ? service : group[service] = Find(group[service]);
        var readersOf = sites.Select(site => site.Project).Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(project => project, project => Reaching(project).Where(valuedBy.ContainsKey).ToList(), StringComparer.OrdinalIgnoreCase);
        foreach (var services in readersOf.Values.Where(services => services.Count > 1))
        {
            foreach (var service in services.Skip(1))
            {
                group[Find(service)] = Find(services[0]);
            }
        }

        var groups = valuedBy.Keys.GroupBy(Find, StringComparer.OrdinalIgnoreCase).Select(members => members.ToList()).ToList();

        // One value in a group, file by file: else a reading project serves two values.
        string Signature(string service) => string.Join("|", valuedBy[service].OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase).Select(pair => $"{pair.Key}={pair.Value}"));
        if (groups.Count < 2 || groups.Any(members => members.Select(Signature).Distinct(StringComparer.Ordinal).Count() > 1))
        {
            return null;
        }

        // The largest group keeps the key; each other one gets its own, named after its projects.
        var keep = groups.OrderByDescending(members => members.Count).ThenBy(members => members[0], StringComparer.OrdinalIgnoreCase).First();
        var leaf = key.Split(':')[^1];
        var places = new List<CardPlace>();
        var named = new List<string>();
        foreach (var members in groups.Where(members => members != keep))
        {
            var memberProjects = before.Hosts.Where(host => members.Contains(host.Service, StringComparer.OrdinalIgnoreCase)).Select(host => Path.GetFileNameWithoutExtension(host.Project)).ToList();
            var prefix = memberProjects.Aggregate((left, right) => new string(left.Zip(right).TakeWhile(pair => pair.First == pair.Second).Select(pair => pair.First).ToArray()));
            var owner = NotAlphanumeric.Replace(prefix.TrimEnd('.', '-', '_').Length >= 3 ? prefix.TrimEnd('.', '-', '_') : memberProjects.Order(StringComparer.Ordinal).First(), "");
            var newKey = string.Join(':', key.Split(':')[..^1].Append(owner + leaf));
            named.Add($"{string.Join(", ", members)}: '{newKey}'");

            // The reads in the projects only this group's services use: none, and its key would be
            // renamed where nothing reads it — no edit then.
            var own = sites.Where(site => readersOf[site.Project].Count > 0 && readersOf[site.Project].All(members.Contains)).ToList();
            if (own.Count == 0)
            {
                return null;
            }

            foreach (var site in own)
            {
                if (reads.Rename(site.Text, key, owner) is not { } became)
                {
                    return null;
                }

                places.Add(new CardPlace { File = view.Relative(site.File), Line = site.Line + 1, Quote = site.Text.Trim(), Was = site.Text.Trim(), Became = became.Trim() });
            }

            // Its services' settings and their containers' environment.
            foreach (var service in members)
            {
                var host = before.Hosts.First(candidate => string.Equals(candidate.Service, service, StringComparison.OrdinalIgnoreCase));
                foreach (var file in valuedBy[service].Keys)
                {
                    var settings = Path.Combine(Path.GetDirectoryName(Path.Combine(root, host.Project))!, file);
                    var lines = Files.Exists(settings) ? sources.Lines(settings) : [];
                    var at = Files.Exists(settings) ? AppSettingsReader.KeyLine(Files.ReadAllBytes(settings), key) : -1;
                    if (at < 0 || !lines[at].Contains($"\"{leaf}\"", StringComparison.Ordinal))
                    {
                        return null;
                    }

                    places.Add(new CardPlace { File = view.Relative(settings), Line = at + 1, Quote = lines[at].Trim(), Was = lines[at].Trim(), Became = lines[at].Trim().Replace($"\"{leaf}\"", $"\"{owner + leaf}\"", StringComparison.Ordinal) });
                }

                var variable = key.Replace(":", "__", StringComparison.Ordinal);
                foreach (var compose in SourceTree.Files(root, "*compose*.y*ml"))
                {
                    var lines = sources.Lines(compose);
                    foreach (var line in ComposeEnvironmentLines(compose, service, variable))
                    {
                        var quote = lines[line].Trim();
                        places.Add(new CardPlace { File = view.Relative(compose), Line = line + 1, Quote = quote, Was = quote, Became = Regex.Replace(quote, $@"{Regex.Escape(variable)}\b", string.Join("__", key.Split(':')[..^1].Append(owner + leaf)), RegexOptions.IgnoreCase) });
                    }
                }
            }
        }

        var values = groups.Select(members => $"{string.Join(", ", members)} {valuedBy[members[0]].Values.FirstOrDefault() ?? "(unset)"}");
        return new Card
        {
            Kind = "settings-key",
            Key = $"settings-key|{key}",
            Title = $"'{key}' is valued otherwise by the services, and one process reads one value",
            Why = $"{string.Join("; ", values)}. Each value has readers of its own — the services that share a project reading it share its value — so each can read its own under a key of its own.",
            Choice = $"A key per value, the read and the settings both: {string.Join("; ", named)}; {string.Join(", ", keep)} keep '{key}'. Each service reads what it read — in its own process, and in one host.",
            Services = [with(global::System.StringComparer.Ordinal), .. valuedBy.Keys],
            Places = places,
        };
    }

    /// <summary>The JSON value of a settings line ("key": value), as written: a string with its quotes.</summary>
    private static string? RawValue(string line) =>
        JsonValue.Match(line) is { Success: true } match ? match.Groups[1].Value : null;

    private static string Json(string? value) => value is null ? "null" : value.StartsWith('"') || value.StartsWith('{') || value.StartsWith('[') || value is "true" or "false" || double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _) ? value : $"\"{value}\"";

    /// <summary>The modules' user-secret stores: one process reads one.</summary>
    internal static Card? UserSecrets(InventoryDocument before, List<HostInfo> modules, ISolutionView view, string root)
    {
        // The id as MSBuild evaluated it — in the project, or in a Directory.Build.props above it.
        var ids = new List<(string Service, string Project, string Id)>();
        foreach (var module in modules)
        {
            if (before.Projects.FirstOrDefault(project => project.Path == module.Project)?.Properties?.GetValueOrDefault("UserSecretsId") is { Length: > 0 } id)
            {
                ids.Add((module.Service, Path.Combine(root, module.Project), id.Trim()));
            }
        }

        if (ids.Select(item => item.Id).Distinct(StringComparer.Ordinal).Count() < 2 || ModuleClass(view, ids[0].Service) is not { } anchor)
        {
            return null;
        }

        var counts = ids.GroupBy(item => item.Id, StringComparer.Ordinal).OrderByDescending(group => group.Count()).ToList();
        var majority = counts[0].Count() * 2 > ids.Count ? counts[0].Key : null;

        // No store of any of them exists here: one id keeps what each module reads (nothing), whichever.
        // Where a store is, as the configuration provider finds it on this OS.
        var empty = majority is null && ids.All(item => !Files.Exists(Microsoft.Extensions.Configuration.UserSecrets.PathHelper.GetSecretsPathFromSecretsId(item.Id)));
        if (empty)
        {
            majority = ids.Select(item => item.Id).Order(StringComparer.Ordinal).First();
        }

        var places = new List<CardPlace> { anchor };
        foreach (var (_, project, id) in ids)
        {
            // The line that sets it: the project's own, else the nearest Directory.Build.props's.
            foreach (var file in DeclaringFiles(project, root))
            {
                var lines = Files.ReadAllLines(file);
                var at = Array.FindIndex(lines, line => line.Contains($"<UserSecretsId>{id}</UserSecretsId>", StringComparison.Ordinal));
                if (at >= 0)
                {
                    var quote = lines[at].Trim();
                    places.Add(new CardPlace { File = view.Relative(file), Line = at + 1, Quote = quote, Was = quote, Became = majority is null || majority == id ? null : quote.Replace(id, majority, StringComparison.Ordinal) });
                    break;
                }
            }
        }

        return new Card
        {
            Kind = "user-secrets",
            Key = "user-secrets",
            Title = "The modules read user secrets of their own, and one process reads one store",
            Why = $"{string.Join(", ", ids.Select(item => $"{item.Service} {item.Id}"))}. In one host every module reads the host's store.",
            Choice = empty
                ? $"One store: {majority}, the first id by name — no store of these ids exists on this machine, so any one keeps what each module reads. In each module's project; where a store exists elsewhere, copy it into this one (`dotnet user-secrets list --project <module>`, then `set` with the new id)."
                : majority is not null
                ? $"One store, the one most modules read: {majority} — in each module's project; copy what another store holds into it (`dotnet user-secrets list --project <module>`, then `set` with the new id)."
                : "One store — no id is the most modules'. Set the same id in each module's project below, and copy what each other store holds into it.",
            Services = [with(global::System.StringComparer.Ordinal), .. ids.Select(item => item.Service)],
            Places = places,
        };
    }

    /// <summary>
    /// The lines (0-based) of a compose file that set an environment variable of a service — in its
    /// environment, a list ("NAME=value") or a map ("NAME: value") — read as YAML, whatever the
    /// indentation; none where the file does not parse or has no such service.
    /// </summary>
    internal static List<int> ComposeEnvironmentLines(string compose, string service, string variable)
    {
        var stream = new YamlStream();
        try
        {
            using var reader = new StringReader(Files.ReadAllText(compose));
            stream.Load(reader);
        }
        catch (YamlDotNet.Core.YamlException)
        {
            return [];
        }

        static YamlNode? Child(YamlNode? node, string name) =>
            (node as YamlMappingNode)?.Children
                .FirstOrDefault(pair => string.Equals((pair.Key as YamlScalarNode)?.Value, name, StringComparison.OrdinalIgnoreCase)).Value;

        var environment = stream.Documents.Count == 0 ? null : Child(Child(Child(stream.Documents[0].RootNode, "services"), service), "environment");
        var entries = environment switch
        {
            YamlSequenceNode list => list.Children.OfType<YamlScalarNode>()
                .Where(item => item.Value?.Split('=')[0].Trim().Equals(variable, StringComparison.OrdinalIgnoreCase) == true).Cast<YamlNode>(),
            YamlMappingNode map => map.Children.Keys.OfType<YamlScalarNode>()
                .Where(name => string.Equals(name.Value, variable, StringComparison.OrdinalIgnoreCase)).Cast<YamlNode>(),
            _ => [],
        };
        return [.. entries.Select(entry => (int)entry.Start.Line - 1)];
    }

    /// <summary>A project file, then each Directory.Build.props from its folder up to the root: where a property it evaluates may be set.</summary>
    private static IEnumerable<string> DeclaringFiles(string project, string root)
    {
        if (Files.Exists(project))
        {
            yield return project;
        }

        var top = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        for (var directory = Path.GetDirectoryName(Path.GetFullPath(project)); directory is not null; directory = Path.GetDirectoryName(directory))
        {
            var props = Path.Combine(directory, "Directory.Build.props");
            if (Files.Exists(props))
            {
                yield return props;
            }

            if (string.Equals(directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), top, StringComparison.OrdinalIgnoreCase))
            {
                yield break;
            }
        }
    }
}
