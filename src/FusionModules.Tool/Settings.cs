using System.Text.Json;

namespace FusionModules.Tool;

internal static class AppSettingsReader
{
    /// <summary>
    /// appsettings.json and appsettings.*.json beside the project, flattened to configuration keys
    /// (Logging:LogLevel:Default) — the same keys IConfiguration and the environment use, so a
    /// value from compose or Aspire can be compared with a value from a file.
    /// </summary>
    public static SortedDictionary<string, SortedDictionary<string, string?>>? Read(string projectDirectory)
    {
        var files = Directory.EnumerateFiles(projectDirectory, "appsettings*.json")
            .Where(f => Path.GetFileName(f).StartsWith("appsettings", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (files.Count == 0)
        {
            return null;
        }

        var result = new SortedDictionary<string, SortedDictionary<string, string?>>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            var keys = new SortedDictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using var document = JsonDocument.Parse(Files.ReadAllText(file), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                Flatten(document.RootElement, "", keys);
            }
            catch (JsonException exception)
            {
                keys["(unreadable)"] = exception.Message;
            }

            result[Path.GetFileName(file)] = keys;
        }

        return result;
    }

    private static void Flatten(JsonElement element, string prefix, SortedDictionary<string, string?> keys)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                // A "//" property is a comment by convention, and $schema is for the editor: neither is
                // configuration anything reads.
                foreach (var property in element.EnumerateObject().Where(property => !property.Name.StartsWith("//", StringComparison.Ordinal) && property.Name != "$schema"))
                {
                    Flatten(property.Value, prefix.Length == 0 ? property.Name : $"{prefix}:{property.Name}", keys);
                }

                break;
            case JsonValueKind.Array:
                var index = 0;
                foreach (var item in element.EnumerateArray())
                {
                    Flatten(item, $"{prefix}:{index++}", keys);
                }

                break;
            case JsonValueKind.Null:
                keys[prefix] = null;
                break;
            default:
                keys[prefix] = element.ToString();
                break;
        }
    }

    /// <summary>
    /// The line (0-based) of a settings file's property at a configuration key, found by its whole
    /// path — ConnectionStrings:Default, not the first "Default" of the file, which is often
    /// Logging:LogLevel:Default — or -1 where the file has none or does not parse. An array's items
    /// are keyed by their index, as configuration keys them.
    /// </summary>
    public static int KeyLine(ReadOnlySpan<byte> json, string key)
    {
        if (json.StartsWith("\uFEFF"u8))
        {
            json = json[3..];
        }

        var reader = new Utf8JsonReader(json, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var frames = new List<Frame>();
        try
        {
            while (reader.Read())
            {
                var top = frames.Count > 0 ? frames[^1] : null;
                string? at = null;
                switch (reader.TokenType)
                {
                    case JsonTokenType.PropertyName:
                        top!.Name = reader.GetString();
                        at = top.Name;
                        break;
                    case JsonTokenType.StartObject or JsonTokenType.StartArray:
                        var segment = top is null ? null : top.Array ? (top.Index++).ToString(System.Globalization.CultureInfo.InvariantCulture) : top.Name;
                        at = top is { Array: true } ? segment : null;
                        frames.Add(new Frame { Array = reader.TokenType == JsonTokenType.StartArray, Segment = segment });
                        break;
                    case JsonTokenType.EndObject or JsonTokenType.EndArray:
                        frames.RemoveAt(frames.Count - 1);
                        break;
                    default:
                        at = top is { Array: true } ? (top.Index++).ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
                        break;
                }

                // The path of the container the token is in — its own frame left out when it opened one — and the token's name.
                if (at is not null && string.Equals(string.Join(':', frames.Skip(1).Take(frames.Count - 1 - (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray ? 1 : 0)).Select(frame => frame.Segment).Append(at)), key, StringComparison.OrdinalIgnoreCase))
                {
                    return json[..(int)reader.TokenStartIndex].Count((byte)'\n');
                }
            }
        }
        catch (JsonException)
        {
            // Settings that are not JSON have no keys to read: nothing found.
        }

        return -1;
    }

    private sealed class Frame
    {
        public bool Array { get; init; }

        public string? Segment { get; init; }

        public string? Name { get; set; }

        public int Index { get; set; }
    }

    /// <summary>An environment variable name as a configuration key: ConnectionStrings__db is ConnectionStrings:db.</summary>
    public static string KeyOf(string environmentVariable) => environmentVariable.Replace("__", ":", StringComparison.Ordinal);
}

internal sealed record LaunchProfile(string Name, Dictionary<string, string> Environment, string? ApplicationUrl);

internal static class LaunchSettingsReader
{
    /// <summary>Properties/launchSettings.json: the profiles `dotnet run` would offer, "Project" ones only.</summary>
    public static List<LaunchProfile> Read(string projectDirectory)
    {
        var path = Path.Combine(projectDirectory, "Properties", "launchSettings.json");
        var profiles = new List<LaunchProfile>();
        if (!File.Exists(path))
        {
            return profiles;
        }

        try
        {
            using var document = JsonDocument.Parse(Files.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (!document.RootElement.TryGetProperty("profiles", out var elements))
            {
                return profiles;
            }

            foreach (var profile in elements.EnumerateObject())
            {
                if (profile.Value.TryGetProperty("commandName", out var command) && command.GetString() != "Project")
                {
                    continue;
                }

                var environment = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (profile.Value.TryGetProperty("environmentVariables", out var variables) && variables.ValueKind == JsonValueKind.Object)
                {
                    foreach (var variable in variables.EnumerateObject())
                    {
                        environment[variable.Name] = variable.Value.ToString();
                    }
                }

                profiles.Add(new LaunchProfile(
                    profile.Name,
                    environment,
                    profile.Value.TryGetProperty("applicationUrl", out var url) ? url.GetString() : null));
            }
        }
        catch (JsonException)
        {
            // Settings that are not JSON have no keys to read: nothing found.
        }

        return profiles;
    }
}
