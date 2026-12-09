using System.Text.Json;
using Meziantou.Framework.Language;
using Meziantou.Framework.Language.Json;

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

        // Comments and trailing commas are read as configuration reads them; a file that does not parse
        // still has a tree, and the keys before what is wrong in it are found.
        var tree = JsonSyntaxTree.ParseText(System.Text.Encoding.UTF8.GetString(json));
        return Find(tree.GetRoot().Value, prefix: null, key) is { } span ? tree.GetLineSpan(span).Start.Line : -1;
    }

    /// <summary>The span of the member or array item at <paramref name="key"/> in a value whose own key is <paramref name="prefix"/>.</summary>
    private static TextSpan? Find(JsonValueSyntax? value, string? prefix, string key)
    {
        switch (value)
        {
            case JsonObjectSyntax container:
                foreach (var member in container.Members)
                {
                    if (Match(prefix, member.Name ?? "", key, member.NameToken.Span, member.Value) is { } span)
                    {
                        return span;
                    }
                }

                break;
            case JsonArraySyntax array:
                for (var index = 0; index < array.Elements.Count; index++)
                {
                    var element = array.Elements[index];
                    if (Match(prefix, index.ToString(System.Globalization.CultureInfo.InvariantCulture), key, element.Span, element) is { } span)
                    {
                        return span;
                    }
                }

                break;
        }

        return null;
    }

    private static TextSpan? Match(string? prefix, string segment, string key, TextSpan at, JsonValueSyntax? value)
    {
        var path = prefix is null ? segment : prefix + ":" + segment;
        if (string.Equals(path, key, StringComparison.OrdinalIgnoreCase))
        {
            return at;
        }

        return key.StartsWith(path + ":", StringComparison.OrdinalIgnoreCase) ? Find(value, path, key) : null;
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
        if (!Files.Exists(path))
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
