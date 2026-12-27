using System.Xml;
using System.Xml.Linq;

namespace FusionModules.Tool;

/// <summary>
/// A project, props or targets file read as the XML it is, for the readers that do not evaluate it. A regex over its text took one
/// spelling for the only one: single quotes, a Version after the Include or in an element of its own, a line break between two attributes.
/// </summary>
internal static class ProjectXml
{
    /// <summary>The file's XML with the place of each element and attribute; null for text that is not XML, which the build says.</summary>
    public static XDocument? Parse(string text)
    {
        try
        {
            return XDocument.Parse(text, LoadOptions.SetLineInfo | LoadOptions.PreserveWhitespace);
        }
        catch (XmlException)
        {
            return null;
        }
    }

    /// <summary>The items of these types in a file, and in no comment; MSBuild tells no A from an a in a name.</summary>
    public static IEnumerable<XElement> Items(XContainer document, params string[] types) =>
        document.Descendants().Where(element => types.Contains(element.Name.LocalName, StringComparer.OrdinalIgnoreCase) && Is(element.Parent, "ItemGroup"));

    /// <summary>The places a file sets a property at.</summary>
    public static IEnumerable<XElement> Properties(XContainer document, string name) =>
        document.Descendants().Where(element => Is(element, name) && Is(element.Parent, "PropertyGroup"));

    /// <summary>Whether a file sets a property to true, on a condition or not.</summary>
    public static bool IsTrue(XContainer document, string name) => Properties(document, name).Any(property => property.Value.Trim().Equals("true", StringComparison.OrdinalIgnoreCase));

    /// <summary>What an item's Include, or its Update, names, one by one.</summary>
    public static string[] Names(XElement item, params string[] attributes) =>
        attributes.Select(name => Attribute(item, name)).OfType<XAttribute>().FirstOrDefault()?.Value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];

    /// <summary>An item's metadata, an attribute or an element, whichever the file has.</summary>
    public static IEnumerable<XObject> Metadata(XElement item, string name) =>
        item.Attributes().Where(attribute => attribute.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase)).Cast<XObject>()
            .Concat(item.Elements().Where(element => Is(element, name)));

    /// <summary>The value of an attribute or an element.</summary>
    public static string ValueOf(XObject metadata) => metadata is XAttribute attribute ? attribute.Value : ((XElement)metadata).Value;

    private static XAttribute? Attribute(XElement item, string name) => item.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static bool Is(XElement? element, string name) => element is not null && element.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Where in a file's text its XML's values are, for an edit that changes them and nothing else.</summary>
internal sealed class XmlPlaces(string text)
{
    private readonly int[] lines = LineStarts(text);

    /// <summary>A value as an XML reader gives it — 0.30.&amp;#48; is 0.30.0 —, with its place in the text.</summary>
    public readonly record struct Value(int Index, int Length, string Text)
    {
        public int End => Index + Length;
    }

    /// <summary>Where an element's tag or an attribute's name begins.</summary>
    public int StartOf(XObject item)
    {
        var place = (IXmlLineInfo)item;
        // The place of an element is its name's.
        return lines[place.LineNumber - 1] + place.LinePosition - 1 - (item is XElement ? 1 : 0);
    }

    /// <summary>
    /// An attribute's value between its quotes, or an element's text between its tags, from its first piece to its last: a comment before it
    /// stays, one inside it — 0.3&lt;!-- --&gt;0.0 — is of its place. Null for an element that has none, or has elements in it.
    /// </summary>
    public Value? ValueOf(XObject item)
    {
        var at = StartOf(item);
        if (item is XAttribute attribute)
        {
            var open = text.IndexOfAny(Quotes, at);
            return new(open + 1, text.IndexOf(text[open], open + 1) - open - 1, attribute.Value);
        }

        for (; text[at] != '>'; at++)
        {
            if (Quotes.Contains(text[at]))
            {
                at = text.IndexOf(text[at], at + 1);
            }
        }

        var element = (XElement)item;
        if (text[at - 1] == '/' || element.HasElements)
        {
            return null;
        }

        at++;
        (int Start, int End)? found = null;
        var (first, last) = (at, at);
        while (!At("</"))
        {
            // A comment, an instruction, a CDATA section, or the text up to the next of them.
            var start = at;
            var isText = text[at] != '<';
            at = isText ? text.IndexOf('<', at) : After(At("<!--") ? "-->" : At("<?") ? "?>" : "]]>", at);
            if (isText ? !text.AsSpan(start, at - start).IsWhiteSpace() : text.AsSpan(start).StartsWith("<![CDATA[", StringComparison.Ordinal))
            {
                found = (found?.Start ?? start, at);
            }

            last = isText && found is null ? at : last;
        }

        // Nothing but spaces: an empty value, set all the same.
        var (from, to) = found ?? (first, last);
        return new(from, to - from, element.Value);

        bool At(string what) => string.CompareOrdinal(text, at, what, 0, what.Length) == 0;
        int After(string what, int from) => text.IndexOf(what, from, StringComparison.Ordinal) + what.Length;
    }

    private static readonly char[] Quotes = ['"', '\''];

    /// <summary>Where each line begins, as an XML reader counts them: after \n, \r\n or a \r alone.</summary>
    private static int[] LineStarts(string text)
    {
        var starts = new List<int> { 0 };
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n' || (text[i] == '\r' && (i + 1 == text.Length || text[i + 1] != '\n')))
            {
                starts.Add(i + 1);
            }
        }

        return [.. starts];
    }
}
