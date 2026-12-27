using System.Globalization;
using System.Text.Json.Nodes;

namespace FusionModules.Tool;

/// <summary>
/// Settings files as one configuration reads them: what two of them disagree on, a key set in one, one put into another — each
/// by the same rules, keys in any case. A list is one thing: configuration reads its items by index, so [1] and [1, 2] merged
/// item by item would be a list no one wrote. A value is its text there, so 1 and "1" are one value, and the first file's stays as it is written.
/// </summary>
internal static class SettingsTree
{
    /// <summary>A key that settings files have otherwise: each file's node, by its place among the files; null is the JSON null.</summary>
    public sealed record Difference(string Key, List<(int Source, JsonNode? Node)> Having)
    {
        /// <summary>Whether a list or a section is among them: no one value can be said for it but as JSON.</summary>
        public bool OfShape => Having.Any(item => item.Node is JsonObject or JsonArray);
    }

    /// <summary>The keys that differ, the highest one where it is the shape that does; comments by JSON's convention ("//…") are no keys.</summary>
    public static List<Difference> Differences(IReadOnlyList<JsonObject> sources)
    {
        var found = new List<Difference>();
        void Compare(string key, List<(int Source, JsonNode? Node)> having)
        {
            if (having.TrueForAll(item => item.Node is JsonObject))
            {
                var members = having.SelectMany(item => ((JsonObject)item.Node!).Where(pair => !IsComment(pair.Key)).Select(pair => (item.Source, pair.Key, pair.Value)));
                foreach (var member in members.GroupBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
                {
                    Compare(Below(key, member.Key), [.. member.Select(pair => (pair.Source, pair.Value))]);
                }
            }
            else if (having.TrueForAll(item => item.Node is JsonArray && OneShape(having[0].Node, item.Node)))
            {
                for (var index = 0; index < ((JsonArray)having[0].Node!).Count; index++)
                {
                    Compare(Below(key, index.ToString(CultureInfo.InvariantCulture)), [.. having.Select(item => (item.Source, ((JsonArray)item.Node!)[index]))]);
                }
            }
            else if (having.Exists(item => item.Node is JsonObject or JsonArray) || having.Select(item => item.Node?.ToString()).Distinct(StringComparer.Ordinal).Count() > 1)
            {
                found.Add(new Difference(key, having));
            }
        }

        Compare(string.Empty, [.. sources.Select((json, index) => (index, (JsonNode?)json))]);
        return [.. found.OrderBy(difference => difference.Key, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Whether two nodes have the same keys: lists of one length, sections of the same names, down to the values; an empty list or section is a value here.</summary>
    private static bool OneShape(JsonNode? one, JsonNode? other)
    {
        if (one is JsonArray { Count: > 0 } list && other is JsonArray { Count: > 0 } items)
        {
            return list.Count == items.Count && list.Zip(items).All(pair => OneShape(pair.First, pair.Second));
        }

        var (names, others) = (Members(one), Members(other));
        return names.Count == 0 || others.Count == 0
            ? names.Count == others.Count && one is not JsonArray { Count: > 0 } && other is not JsonArray { Count: > 0 }
            : names.Count == others.Count && names.TrueForAll(pair => Member((JsonObject)other!, pair.Key) is { } name && OneShape(pair.Value, ((JsonObject)other!)[name]));
    }

    /// <summary>A section's keys that are no comments; none for what is no section.</summary>
    private static List<KeyValuePair<string, JsonNode?>> Members(JsonNode? node) => node is JsonObject section ? [.. section.Where(pair => !IsComment(pair.Key))] : [];

    /// <summary>The keys of a node's values, in one order; an empty list or section, or one of comments alone, is one itself.</summary>
    public static IEnumerable<string> LeafKeys(JsonNode? node)
    {
        IEnumerable<string> Walk(JsonNode? at, string key) => at switch
        {
            JsonObject when Members(at) is { Count: > 0 } members => members.SelectMany(pair => Walk(pair.Value, Below(key, pair.Key))),
            JsonArray { Count: > 0 } list => list.SelectMany((item, index) => Walk(item, Below(key, index.ToString(CultureInfo.InvariantCulture)))),
            _ => [key],
        };

        return Walk(node, string.Empty).Order(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The node at a key, and the key as the file spells it; false where there is none.</summary>
    public static bool TryFind(JsonObject json, string key, out JsonNode? node, out string spelled)
    {
        node = json;
        spelled = string.Empty;
        foreach (var part in key.Split(':'))
        {
            switch (node)
            {
                case JsonObject section when Member(section, part) is { } name:
                    node = section[name];
                    spelled = Below(spelled, name);
                    break;
                case JsonArray list when Index(part) is { } index && index < list.Count:
                    node = list[index];
                    spelled = Below(spelled, part);
                    break;
                default:
                    node = null;
                    return false;
            }
        }

        return true;
    }

    /// <summary>
    /// A key's value set, the sections on its way made where there are none; an item of a list is that item, and one past the last is
    /// added. Null, or why the file cannot hold it: nothing it has is taken away for it.
    /// </summary>
    public static string? Set(JsonObject json, string key, JsonNode? value)
    {
        var parts = key.Split(':');
        JsonNode current = json;
        for (var i = 0; i < parts.Length; i++)
        {
            var last = i == parts.Length - 1;
            JsonNode? next;
            Action<JsonNode?> put;
            if (current is JsonArray list)
            {
                if (Index(parts[i]) is not { } index || index > list.Count)
                {
                    return $"{string.Join(':', parts[..i])} is a list of {list.Count.ToString(CultureInfo.InvariantCulture)}: {parts[i]} is neither an item of it nor the next, {list.Count.ToString(CultureInfo.InvariantCulture)}";
                }

                if (index == list.Count)
                {
                    list.Add((JsonNode?)null);
                }

                next = list[index];
                put = node => list[index] = node;
            }
            else
            {
                var section = (JsonObject)current;
                var name = Member(section, parts[i]) ?? parts[i];
                next = section[name];
                put = node => section[name] = node;
            }

            if (last)
            {
                put(value);
            }
            else if (next is JsonValue)
            {
                return $"{string.Join(':', parts[..(i + 1)])} is a value";
            }
            else
            {
                if (next is null)
                {
                    put(next = new JsonObject());
                }

                current = next;
            }
        }

        return null;
    }

    /// <summary>
    /// Copies what <paramref name="into"/> lacks from <paramref name="from"/>, <paramref name="added"/> naming it; a value or a list both have
    /// stays as <paramref name="into"/> has it — <see cref="Differences"/> has found the two alike.
    /// </summary>
    public static void Merge(JsonObject from, JsonObject into, List<string> added, string prefix = "")
    {
        foreach (var (key, value) in from)
        {
            if (Member(into, key) is not { } name)
            {
                into[key] = value?.DeepClone();
                added.Add(Below(prefix, key));
            }
            else if (value is JsonObject section && into[name] is JsonObject own)
            {
                Merge(section, own, added, Below(prefix, key));
            }
        }
    }

    /// <summary>
    /// A file's keys written flat ("Db:Name") as the sections configuration reads them for. A flat key beside a nested one of the same path, or
    /// under a value, stays as it is written, and so does an address ("http://…").
    /// </summary>
    public static JsonObject Nested(JsonObject json)
    {
        foreach (var (key, value) in json.ToList())
        {
            Inside(value);
            if (!key.Contains(':', StringComparison.Ordinal) || key.Contains("//", StringComparison.Ordinal) || key.Split(':').Contains(string.Empty) || TryFind(json, key, out _, out _))
            {
                continue;
            }

            // On a copy: a key that cannot be nested leaves no half of its way behind.
            if (Set((JsonObject)json.DeepClone(), key, null) is null && Set(json, key, value?.DeepClone()) is null)
            {
                json.Remove(key);
            }
        }

        return json;

        static void Inside(JsonNode? node)
        {
            if (node is JsonObject section)
            {
                Nested(section);
            }
            else if (node is JsonArray list)
            {
                foreach (var item in list)
                {
                    Inside(item);
                }
            }
        }
    }

    private static bool IsComment(string key) => key.StartsWith("//", StringComparison.Ordinal);

    private static string Below(string key, string part) => key.Length == 0 ? part : $"{key}:{part}";

    private static string? Member(JsonObject section, string name) => section.FirstOrDefault(pair => string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase)).Key;

    /// <summary>A list's index as configuration writes it: 01 is another key than 1 there.</summary>
    private static int? Index(string part) => (part.Length == 1 || !part.StartsWith('0')) && int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var index) ? index : null;
}
