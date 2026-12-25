using System.Globalization;
using System.Text.RegularExpressions;

namespace FusionModules.Tool;

/// <summary>
/// Part of <see cref="Joiner"/>: the keys a module reads and never had. A service whose settings have
/// no ConnectionStrings:DefaultConnection opens the database its code names; in a host whose
/// appsettings.json has the key, it opens the host's. No key has two values, so no conflict says it.
/// </summary>
internal sealed partial class Joiner
{
    /// <summary>A setting of the host's that a module's code reads now, and its service ran without.</summary>
    private sealed record HostKey(string Service, string Key, string? Value, string File, int Line)
    {
        /// <summary>The line said of it when the settings were joined: a marker says it better.</summary>
        public string? Note { get; set; }

        /// <summary>The services whose settings gave the host the key, where it is not the host's own.</summary>
        public string? Brought { get; init; }
    }

    private readonly List<HostKey> hostKeys = [];

    /// <summary>The contexts that open another database in the host, by their type: the key of the host's that says so.</summary>
    private readonly Dictionary<string, HostKey> hostConnections = new(StringComparer.Ordinal);

    /// <summary>Whether the service ran with a value of the key: its settings files', or its environment's.</summary>
    private static bool Had(HostInfo service, string key) =>
        (service.Configuration?.Values.Any(leaves => leaves.Keys.Any(leaf => leaf.Equals(key, StringComparison.OrdinalIgnoreCase))) ?? false) ||
        (service.Environment?.Keys.Any(name => name.Replace("__", ":", StringComparison.Ordinal).Equals(key, StringComparison.OrdinalIgnoreCase)) ?? false);

    /// <summary>
    /// The host's own keys — before the modules' are written beside them — that a module's own code
    /// reads by name, and its service had no value of: a line at each, with the place that reads it.
    /// </summary>
    private void KeysOfTheHost(string hostDirectory, IReadOnlyList<(HostInfo Host, ProjectInfo Project)> modules)
    {
        foreach (var file in SettingsFiles(hostDirectory).Where(file => Read(file) is not null))
        {
            foreach (var (key, value) in Leaves(Read(file)!).Where(leaf => leaf.Value is not null && !leaf.Key.StartsWith("Logging:", StringComparison.OrdinalIgnoreCase)))
            {
                foreach (var (service, project) in modules.Where(module => !Had(module.Host, key)))
                {
                    if (hostKeys.Any(known => known.Service == service.Service && known.Key.Equals(key, StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }

                    var own = Relative(Path.GetDirectoryName(Path.GetFullPath(Path.Combine(root, project.Path)))!) + "/";
                    var read = KeyReads(key).Where(place => !place.Shared && place.Place.StartsWith(own, StringComparison.OrdinalIgnoreCase)).Select(place => place.Place).FirstOrDefault();
                    if (read is null)
                    {
                        continue;
                    }

                    var known = new HostKey(service.Service, key, value, Relative(file), SettingsPlace(file, key))
                    {
                        Note = $"{Relative(file)}:{SettingsPlace(file, key).ToString(CultureInfo.InvariantCulture)}: {key} is the host's own, {Shown(key, value)}, and {service.Service} reads it ({read}) — it ran without the key, on what its code does then",
                    };
                    hostKeys.Add(known);
                    report.Notes.Add(known.Note);
                }
            }
        }
    }

    /// <summary>
    /// Whether a context's other connection is the host's own setting: the connection the host composes it with is a
    /// ConnectionStrings value of the host's settings files, and the service had no value of that key. A service probed with
    /// its deployment's connection had one: that difference is the probe's (run-aspnetcore's Ordering).
    /// </summary>
    private HostKey? HostsConnection(string type, string connection, string hostPath, IReadOnlyList<(HostInfo Host, ProjectInfo Project)> modules)
    {
        var service = modules.FirstOrDefault(module => module.Host.Runtime?.DbContexts?.Any(context => context.Type == type) == true).Host;
        if (service is null)
        {
            return null;
        }

        foreach (var file in SettingsFiles(Path.GetDirectoryName(hostPath)!).Where(file => Read(file) is not null))
        {
            foreach (var (key, value) in Leaves(Read(file)!).Where(leaf => leaf.Key.StartsWith("ConnectionStrings:", StringComparison.OrdinalIgnoreCase)))
            {
                if (value is not null && !Had(service, key) && string.Equals(Probe.Secrets.MaskConnectionString(value), connection, StringComparison.Ordinal))
                {
                    return hostKeys.FirstOrDefault(known => known.Service == service.Service && known.Key.Equals(key, StringComparison.OrdinalIgnoreCase)) ??
                           new HostKey(service.Service, key, value, Relative(file), SettingsPlace(file, key))
                           {
                               Brought = modules.Where(module => Had(module.Host, key)).Select(module => module.Host.Service).Distinct(StringComparer.Ordinal).ToList() is { Count: > 0 } from ? string.Join(", ", from) : null,
                           };
                }
            }
        }

        return null;
    }

    /// <summary>The words of a marker at a context that opens the host's database; the card as it was for any other.</summary>
    private void SayHostsConnection(Card card, string type)
    {
        if (!hostConnections.TryGetValue(type, out var key))
        {
            return;
        }

        var place = $"{key.File}:{key.Line.ToString(CultureInfo.InvariantCulture)}";
        card.Title = $"{type.Split('.')[^1]} opens another database in the host than {key.Service} did: {key.Key}, {(key.Brought is null ? "the host's own setting" : $"{key.Brought}'s setting")}";
        card.Why = $"{key.Service} had no {key.Key}, and opened what its code names without it; {place} has the key, {Shown(key.Key, key.Value)}{(key.Brought is null ? "" : $", as {key.Brought} had it")}, and one process has one value of a key. " +
                   "Where two modules read it so, both open one database.";
        card.Choice = key.Brought is null
            ? $"Make {key.Service} open its own database: read a key of its own here and set it in the host's settings, or take the host's key out of {key.File} if no code of the host reads it."
            : $"Make {key.Service} open its own database: read a key of its own here and set it in the host's settings. {key.Key} stays {key.Brought}'s.";
        card.StopsStart = false;
    }

    [GeneratedRegex(@"^\+ DbContext (?<type>[\w.]+) \([^:]*: (?<connection>.*); (?:Scoped|Transient|Singleton)(?:, pooled)?; migrations ")]
    private static partial Regex DbContextConnection();
}
