using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace FusionModules.Tool;

/// <summary>A project file edited as XML, its layout kept: items and properties added where they belong.</summary>
internal sealed partial class ProjectFile
{
    private readonly string path;
    private readonly XDocument document;
    private readonly string original;

    private ProjectFile(string path, string text)
    {
        this.path = path;
        original = text;
        document = XDocument.Parse(original, LoadOptions.PreserveWhitespace);
    }

    public static ProjectFile Load(string path) => new(path, Files.ReadAllText(path));

    /// <summary>A project's text as another step has it, not written yet; <see cref="Text"/> is that text edited.</summary>
    public static ProjectFile Of(string path, string text) => new(path, text);

    private XElement Root => document.Root!;

    private string NewLine => Markers.NewLineOf(original);

    /// <summary>A property at one value whatever the build: every place that sets it, and one without a condition where none is.</summary>
    public void SetProperty(string name, string value)
    {
        var existing = Root.Descendants().Where(element => element.Name.LocalName == name && element.Parent?.Name.LocalName == "PropertyGroup").ToList();
        foreach (var element in existing)
        {
            element.Value = value;
        }

        if (existing.Exists(element => element.AncestorsAndSelf().All(place => place.Attribute("Condition") is null)))
        {
            return;
        }

        var group = Root.Elements().FirstOrDefault(element => element.Name.LocalName == "PropertyGroup" && !element.HasAttributes) ?? AddGroup("PropertyGroup");
        Append(group, new XElement(Root.Name.Namespace + name, value));
    }

    public bool RemoveProperty(string name)
    {
        var found = Root.Descendants().Where(element => element.Name.LocalName == name && element.Parent?.Name.LocalName == "PropertyGroup").ToList();
        foreach (var element in found)
        {
            Remove(element);
        }

        return found.Count > 0;
    }

    public bool RemovePackage(string id)
    {
        var found = Root.Descendants().Where(element => element.Name.LocalName == "PackageReference" && string.Equals((string?)element.Attribute("Include"), id, StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var element in found)
        {
            Remove(element);
        }

        return found.Count > 0;
    }

    /// <summary>Removes the project references to a project file, by its full path; true when one was there.</summary>
    public bool RemoveProjectReference(string projectPath)
    {
        var directory = Path.GetDirectoryName(path)!;
        var found = Root.Descendants().Where(element => element.Name.LocalName == "ProjectReference" &&
            string.Equals(Path.GetFullPath(Path.Combine(directory, ((string?)element.Attribute("Include") ?? "").Replace('\\', '/'))), Path.GetFullPath(projectPath), StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var element in found)
        {
            Remove(element);
        }

        return found.Count > 0;
    }

    /// <summary>Adds an item unless one of the same include is there; true when added.</summary>
    public bool AddItem(string type, string include, params (string Name, string Value)[] attributes)
    {
        if (Root.Descendants().Any(element => element.Name.LocalName == type && string.Equals((string?)element.Attribute("Include"), include, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        var item = new XElement(Root.Name.Namespace + type, new XAttribute("Include", include));
        foreach (var (name, value) in attributes)
        {
            item.Add(new XAttribute(name, value));
        }

        var group = Root.Elements().FirstOrDefault(element => element.Name.LocalName == "ItemGroup" && !element.HasAttributes && element.Elements().Any(child => child.Name.LocalName == type)) ?? AddGroup("ItemGroup");
        Append(group, item);
        return true;
    }

    /// <summary>Items in a group of their own after everything else.</summary>
    public void AddItems(IEnumerable<XElement> items)
    {
        var group = AddGroup("ItemGroup");
        foreach (var item in items)
        {
            Append(group, InNamespace(item, Root.Name.Namespace));
        }
    }

    /// <summary>An item for a project of a namespace: an old project file has one, and an item copied from it, or into it, has the other's.</summary>
    public static XElement InNamespace(XElement item, XNamespace to)
    {
        var copy = new XElement(item);
        foreach (var element in copy.DescendantsAndSelf())
        {
            element.Attributes().Where(attribute => attribute.IsNamespaceDeclaration).Remove();
            element.Name = to + element.Name.LocalName;
        }

        return copy;
    }

    /// <summary>Changes the items the SDK includes: an Update with metadata attributes, after every other item.</summary>
    public void AddUpdate(string type, string update, params (string Name, string Value)[] attributes) =>
        Append(AddGroup("ItemGroup"), new XElement(Root.Name.Namespace + type, [new XAttribute("Update", update), .. attributes.Select(attribute => new XAttribute(attribute.Name, attribute.Value))]));

    /// <summary>Sets a metadata attribute on every item of a type; how many changed.</summary>
    public int SetItemMetadata(string type, string name, string value)
    {
        var changed = 0;
        foreach (var item in Root.Descendants().Where(element => element.Name.LocalName == type && element.Parent?.Name.LocalName == "ItemGroup"))
        {
            if ((string?)item.Attribute(name) != value && item.Elements().All(child => child.Name.LocalName != name))
            {
                item.SetAttributeValue(name, value);
                changed++;
            }
        }

        return changed;
    }

    /// <summary>The Update items of a type become items of another type; their paths.</summary>
    public List<string> RetypeUpdates(string type, string to)
    {
        var retyped = new List<string>();
        foreach (var item in Root.Descendants().Where(element => element.Name.LocalName == type && element.Parent?.Name.LocalName == "ItemGroup" && element.Attribute("Update") is not null).ToList())
        {
            item.Name = item.Name.Namespace + to;
            retyped.Add((string)item.Attribute("Update")!);
        }

        return retyped;
    }

    /// <summary>
    /// Whether an item of the project decides if a file (a path in the project, '\\'-separated) is copied to the output: it takes the file out
    /// (Remove), or gives it a CopyToOutputDirectory.
    /// </summary>
    public bool SaysOfCopying(string file) =>
        Root.Descendants().Any(item => item.Parent?.Name.LocalName == "ItemGroup" && (item.Name.LocalName is "Content" or "None") &&
            (Names(item, "Remove", file) || ((Names(item, "Update", file) || Names(item, "Include", file)) &&
                (item.Attribute("CopyToOutputDirectory") is not null || item.Elements().Any(child => child.Name.LocalName == "CopyToOutputDirectory")))));

    /// <summary>Whether an item's attribute names a file: a path, or MSBuild's pattern (** any folders, * any characters but a folder's end, ? one).</summary>
    private static bool Names(XElement item, string attribute, string file) =>
        ((string?)item.Attribute(attribute) ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Any(pattern =>
            Regex.IsMatch(file, "^" + Regex.Escape(pattern.Replace('/', '\\')).Replace(@"\*\*\\", @"(.*\\)?", StringComparison.Ordinal).Replace(@"\*\*", ".*", StringComparison.Ordinal).Replace(@"\*", @"[^\\]*", StringComparison.Ordinal).Replace(@"\?", @"[^\\]", StringComparison.Ordinal) + "$", RegexOptions.IgnoreCase));

    /// <summary>The project's text as edited, into the run's overlay when it differs; true when it changed.</summary>
    public bool Save()
    {
        var text = Text();
        if (text == original)
        {
            return false;
        }

        Files.Write(path, text);
        return true;
    }

    /// <summary>The project's text as edited: what is before and after the Project element, every tag not edited and every line's ending as the file has them.</summary>
    public string Text()
    {
        var text = AsWritten(Before().Match(original).Value + Root.ToString(SaveOptions.DisableFormatting) + After().Match(original).Value).ReplaceLineEndings("\n");
        if (!original.Contains("\r\n", StringComparison.Ordinal))
        {
            return text;
        }

        // The endings of both kinds in one file: a line keeps its own.
        var then = original.Split('\n');
        var now = text.Split('\n');
        var alone = new bool[now.Length];
        if (then[..^1].Any(line => !line.EndsWith('\r')))
        {
            var map = Markers.LineMap([.. then.Select(line => line.TrimEnd('\r'))], now);
            for (var i = 0; i < then.Length - 1; i++)
            {
                if (map[i] >= 0)
                {
                    alone[map[i]] = !then[i].EndsWith('\r');
                }
            }
        }

        return string.Concat(now.Select((line, i) => i == now.Length - 1 ? line : line + (alone[i] ? "\n" : "\r\n")));
    }

    /// <summary>The declaration and the comments before the Project element.</summary>
    [GeneratedRegex(@"\A(?:\s|<\?.*?\?>|<!--.*?-->)*", RegexOptions.Singleline)]
    private static partial Regex Before();

    /// <summary>The comments and the line breaks after it.</summary>
    [GeneratedRegex(@"(?<=>)(?:\s|<!--(?:(?!-->).)*-->)*\z", RegexOptions.Singleline)]
    private static partial Regex After();

    /// <summary>
    /// The text with every tag the edit did not touch as the file has it: XDocument writes `Include="A"/&gt;` with a space before the slash,
    /// attributes of several lines on one, ' as " — one reference added was a diff of 40 lines.
    /// </summary>
    private string AsWritten(string text)
    {
        // One tag written two ways is one key: its name, and its attributes with the values an XML reader gives. Nothing of a value goes: `A  B` is no `A B`.
        static string Key(string tag) => string.Join('\n', Attribute().Matches(tag)
            .Select(attribute => $"{attribute.Groups["name"].Value}={System.Net.WebUtility.HtmlDecode(LineBreak().Replace(attribute.Groups["value"].Value, " "))}")
            .Prepend(TagName().Match(tag).Value).Append(tag.EndsWith("/>", StringComparison.Ordinal) ? "/" : string.Empty));

        var tags = Tag().Matches(original).GroupBy(match => Key(match.Value), StringComparer.Ordinal)
            .ToDictionary(same => same.Key, same => new Queue<string>(same.Select(match => match.Value)), StringComparer.Ordinal);
        return Tag().Replace(text, match => !tags.TryGetValue(Key(match.Value), out var written) ? match.Value : written.Count > 1 ? written.Dequeue() : written.Peek());
    }

    [GeneratedRegex("""<[A-Za-z_][\w.:-]*(?:\s+[\w.:-]+\s*=\s*(?:"[^"]*"|'[^']*'))*\s*/?>""")]
    private static partial Regex Tag();

    [GeneratedRegex("""(?<name>[\w.:-]+)\s*=\s*(?:"(?<value>[^"]*)"|'(?<value>[^']*)')""")]
    private static partial Regex Attribute();

    [GeneratedRegex(@"^<[\w.:-]+")]
    private static partial Regex TagName();

    /// <summary>What an XML reader makes a space of in an attribute's value, each one of it.</summary>
    [GeneratedRegex(@"\r\n|[\r\n\t]")]
    private static partial Regex LineBreak();

    /// <summary>The SDK the Project element names; null when it imports one otherwise.</summary>
    public string? Sdk => (string?)Root.Attribute("Sdk");

    public void SetSdk(string sdk) => Root.SetAttributeValue("Sdk", sdk);

    /// <summary>A property's value as the project file sets it, the last one; null when it sets none.</summary>
    public string? Property(string name) =>
        Root.Descendants().LastOrDefault(element => element.Name.LocalName == name && element.Parent?.Name.LocalName == "PropertyGroup")?.Value;

    /// <summary>The items of a type, by their Include.</summary>
    public IEnumerable<string> Items(string type) =>
        Root.Descendants().Where(element => element.Name.LocalName == type).Select(element => (string?)element.Attribute("Include") ?? "");

    private XElement AddGroup(string name)
    {
        var group = new XElement(Root.Name.Namespace + name);
        var last = Root.Nodes().LastOrDefault(node => node is XElement);
        if (last is not null)
        {
            last.AddAfterSelf(new XText(NewLine + NewLine + "  "), group);
        }
        else
        {
            Root.Add(new XText(NewLine + "  "), group, new XText(NewLine));
        }

        group.Add(new XText(NewLine + "  "));
        return group;
    }

    private void Append(XElement group, XElement element)
    {
        var lastElement = group.Elements().LastOrDefault();
        var indent = lastElement?.PreviousNode is XText text ? text.Value[(text.Value.LastIndexOf('\n') + 1)..] : "    ";
        if (lastElement is not null)
        {
            lastElement.AddAfterSelf(new XText(NewLine + indent), element);
        }
        else
        {
            group.AddFirst(new XText(NewLine + "    "), element);
        }
    }

    private static void Remove(XElement element)
    {
        if (element.PreviousNode is XText text && string.IsNullOrWhiteSpace(text.Value))
        {
            text.Remove();
        }

        var parent = element.Parent;
        element.Remove();
        if (parent is not null && !parent.Elements().Any() && parent.Name.LocalName is "PropertyGroup" or "ItemGroup")
        {
            if (parent.PreviousNode is XText before && string.IsNullOrWhiteSpace(before.Value))
            {
                before.Remove();
            }

            parent.Remove();
        }
    }
}

/// <summary>Settings files read and written as JSON; compared and merged by <see cref="SettingsTree"/>.</summary>
internal static class Json
{
    /// <summary>How settings files are read: comments and trailing commas are theirs, as .NET's configuration takes them.</summary>
    internal static readonly JsonDocumentOptions Reading = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    public static JsonNode? Read(string path)
    {
        try
        {
            return JsonNode.Parse(Files.ReadAllText(path), documentOptions: Reading);
        }
        catch (JsonException exception)
        {
            throw new InventoryInputException($"{path} is not JSON ({exception.Message}): fix it, then run the command again.");
        }
    }

    public static void Write(string path, JsonNode node) =>
        Files.Write(path, node.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\n");
}
