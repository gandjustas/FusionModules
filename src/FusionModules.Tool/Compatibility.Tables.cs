using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FusionModules.Tool;

/// <summary>Part of <see cref="Compatibility"/>: tables.</summary>
internal static partial class Compatibility
{
    /// <summary>
    /// The database a module's context reaches: server, port and database of the connection string the
    /// probe saw; else the connection's name in the registration, as the AppHost maps it to a database.
    /// Null where neither says.
    /// </summary>
    /// <summary>A connection string's keys, in lower case, each with its last value; empty for none.</summary>
    internal static Dictionary<string, string> ConnectionPairs(string? connection) =>
        (connection ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(pair => pair.Split('=', 2)).Where(pair => pair.Length == 2)
            .GroupBy(pair => pair[0].Trim().ToLowerInvariant(), StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.Last()[1].Trim(), StringComparer.Ordinal);

    /// <summary>The first of the keys with a value in a connection string's pairs.</summary>
    internal static string? ConnectionValue(Dictionary<string, string> pairs, params string[] names) =>
        names.Select(name => pairs.GetValueOrDefault(name)).FirstOrDefault(value => value is { Length: > 0 });

    /// <summary>"server|port|database", in lower case, where the connection string names a database; else null.</summary>
    internal static string? ServerDatabase(Dictionary<string, string> pairs) =>
        ConnectionValue(pairs, "database", "initial catalog") is { } database
            ? $"{ConnectionValue(pairs, "host", "server", "data source", "address") ?? "?"}|{ConnectionValue(pairs, "port") ?? ""}|{database}".ToLowerInvariant()
            : null;

    private static string? DatabaseOf(string service, Probe.ProbeDbContext context, List<string> deployment, SourceFiles files)
    {
        if (ServerDatabase(ConnectionPairs(context.ConnectionString)) is { } server)
        {
            return server;
        }

        // AddNpgsqlDbContext<CatalogDbContext>("catalogdb"): the connection's name; an AppHost's
        // AddDatabase("catalogdb") is its database, or WithReference(database, "catalogdb") another's.
        var type = Qualifier.Replace(context.Type, "");
        var registration = new Regex($@"Add\w*DbContext\w*<\s*{Regex.Escape(type)}\b[^>]*>\s*\(\s*""([^""]+)""");
        var name = files.Own(service).Select(file => registration.Match(Files.ReadAllText(file))).FirstOrDefault(match => match.Success)?.Groups[1].Value;
        if (name is null)
        {
            return null;
        }

        foreach (var text in deployment)
        {
            if (Regex.IsMatch(text, $@"AddDatabase\(\s*""{Regex.Escape(name)}"""))
            {
                return $"apphost|{name}".ToLowerInvariant();
            }

            if (Regex.Match(text, $@"WithReference\(\s*(\w+)\s*,\s*""{Regex.Escape(name)}""") is { Success: true } reference &&
                Regex.Match(text, $@"\b{Regex.Escape(reference.Groups[1].Value)}\s*=\s*[^;]*AddDatabase\(\s*""([^""]+)""") is { Success: true } database)
            {
                return $"apphost|{database.Groups[1].Value}".ToLowerInvariant();
            }
        }

        return null;
    }

    private static IEnumerable<Card> Tables(List<HostInfo> modules, ISolutionView view, string root, SourceFiles files)
    {
        // Each table the modules' contexts map, by its schema and name as the model has them, with
        // the database the context reaches: one name in two databases is two tables.
        var byTable = new Dictionary<string, List<(string Service, string Context, string Entity, string? Database)>>(StringComparer.OrdinalIgnoreCase);
        var deployment = Markers.Sources(root).Select(Files.ReadAllText).Where(text => text.Contains("AddDatabase(", StringComparison.Ordinal)).ToList();
        foreach (var module in modules)
        {
            foreach (var context in module.Runtime?.DbContexts ?? [])
            {
                foreach (var entity in context.Model?.Entities ?? [])
                {
                    var view2 = string.Join("\n", entity.Lines);
                    var table = TableNameAnnotation.Match(view2) is { Success: true } named ? named.Groups[1].Value : Qualifier.Replace(entity.Name, "");
                    var schema = SchemaAnnotation.Match(view2) is { Success: true } owned ? owned.Groups[1].Value + "." : "";
                    var key = schema + table;
                    if (!byTable.TryGetValue(key, out var list))
                    {
                        byTable[key] = list = [];
                    }

                    list.Add((module.Service, context.Type, entity.Name, DatabaseOf(module.Service, context, deployment, files)));
                }
            }
        }

        // A module maps it itself where its own code names the entity — as MOD0017 records what a
        // module's code maps; shared code that maps it for every caller (an event log) is no clash.
        bool Names(string service, string entity)
        {
            var name = Qualifier.Replace(entity, "");
            var word = new Regex($@"\b{Regex.Escape(name)}\b|Add{Regex.Escape(name)}Entity");
            return files.Own(service)
                .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                .Any(file => Files.ReadAllLines(file).Any(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal) && word.IsMatch(line)));
        }

        // Two modules clash on a table in one database; where each context reaches a database of its
        // own (--keep-contexts keeps a context and its connection a module), one name is two tables.
        static bool OneDatabase(List<(string Service, string Context, string Entity, string? Database)> sites) =>
            sites.Any(site => site.Database is null) ||
            sites.GroupBy(site => site.Database, StringComparer.OrdinalIgnoreCase).Any(group => group.Select(site => site.Service).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1);

        var clashes = byTable
            .Select(pair => (Table: pair.Key, Sites: pair.Value.Where(site => Names(site.Service, site.Entity)).ToList()))
            .Where(item => item.Sites.Select(site => site.Service).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1 && OneDatabase(item.Sites))
            .ToList();

        // One marker for the contexts that clash together.
        foreach (var group in clashes.GroupBy(item => string.Join("|", item.Sites.Select(site => site.Context).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)), StringComparer.Ordinal))
        {
            var tables = group.Select(item => item.Table).ToList();
            var contexts = group.First().Sites;
            var places = new List<CardPlace>();
            foreach (var (service, context, _, _) in contexts.DistinctBy(item => item.Context, StringComparer.Ordinal))
            {
                var name = Qualifier.Replace(context, "");
                foreach (var file in files.Own(service))
                {
                    var lines = Files.ReadAllLines(file);
                    var at = Array.FindIndex(lines, line => Regex.IsMatch(line, $@"class\s+{Regex.Escape(name)}\b"));
                    if (at >= 0)
                    {
                        var quote = lines[at].Trim();
                        places.Add(new CardPlace { File = view.Relative(file), Line = at + 1, Quote = quote, Was = quote });
                        break;
                    }
                }
            }

            if (places.Count == 0)
            {
                continue;
            }

            yield return new Card
            {
                Kind = "shared-table",
                StopsStart = true,
                Key = $"shared-table|{string.Join(",", tables)}",
                Title = $"The table{(tables.Count > 1 ? "s" : "")} {string.Join(", ", tables.Take(4))}{(tables.Count > 4 ? $" and {tables.Count - 4} more" : "")} mapped by the contexts of {string.Join(", ", contexts.Select(item => item.Service).Distinct(StringComparer.Ordinal))}",
                Why = $"Each module's own code maps {string.Join(", ", tables)} ({string.Join(", ", contexts.Select(item => Qualifier.Replace(item.Entity, "")).Distinct(StringComparer.Ordinal))}). In one host a table and an entity have one owning module (MOD0017): the host's build stops.",
                Choice = "One module owns them and the others use its context, or each module's copy gets a table of its own (a schema or a name per module). No edit is chosen here.",
                Services = [with(global::System.StringComparer.Ordinal), .. contexts.Select(item => item.Service).Distinct(StringComparer.Ordinal)],
                Places = places,
            };
        }
    }
}
