using System.Text;

namespace FusionModules.Tool.Evaluator;

/// <summary>
/// The properties the nearest Directory.Build.rsp gives every `dotnet build` below it, its quotes read as MSBuild reads them. MSBuild's own
/// reader is of its command line alone, and nothing it makes of a project names the properties that came from there.
/// </summary>
internal static class ResponseFile
{
    private const string Name = "Directory.Build.rsp";

    /// <param name="project">The project's full path.</param>
    /// <param name="start">The folder the build is started in: a file named in another, <c>@flags.rsp</c>, is looked for there, not beside the one that names it.</param>
    /// <param name="files">Gets the files read, and one that is not there.</param>
    /// <param name="exists">Whether a file is there: asked of each folder up to the nearest.</param>
    /// <exception cref="InvalidDataException">A file that is not there, or is named twice: no build starts with it.</exception>
    public static Dictionary<string, string> Properties(string project, string start, ICollection<string> files, Func<string, bool> exists)
    {
        var properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var folder = Path.GetDirectoryName(project); folder is not null; folder = Path.GetDirectoryName(folder))
        {
            if (exists(Path.Combine(folder, Name)))
            {
                Take(Path.Combine(folder, Name), start, properties, files);
                break;
            }
        }

        return properties;
    }

    private static void Take(string file, string start, Dictionary<string, string> properties, ICollection<string> files)
    {
        if (files.Contains(file, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"MSB1013: the response file {file} is named twice, by a {Name} and the files it names.");
        }

        files.Add(file);
        if (!File.Exists(file))
        {
            throw new InvalidDataException($"MSB1022: there is no response file {file}, which a {Name} names: a build started in {start} looks for it there.");
        }

        var folder = Path.GetDirectoryName(file)!;
        foreach (var line in File.ReadLines(file).Select(line => line.Trim()).Where(line => !line.StartsWith('#')))
        {
            var expanded = Environment.ExpandEnvironmentVariables(line.Replace("%MSBuildThisFileDirectory%", folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
            foreach (var word in Split(expanded, char.IsWhiteSpace))
            {
                var bare = Unquoted(word);
                if (bare.StartsWith('@'))
                {
                    Take(Path.GetFullPath(bare[1..], start), start, properties, files);
                    continue;
                }

                // The quotes of a whole switch are not those of its value: "-p:A=b c" is one property.
                var whole = word.StartsWith('"') ? bare : word;
                var name = whole.TrimStart('-', '/');
                var colon = name.IndexOf(':', StringComparison.Ordinal);
                if (name.Length == whole.Length || colon < 0 || name[..colon].ToUpperInvariant() is not ("P" or "PROPERTY"))
                {
                    continue;
                }

                foreach (var pair in Split(name[(colon + 1)..], separator => separator is ';' or ',').Select(pair => Unquoted(pair).Split('=', 2)).Where(pair => pair.Length == 2))
                {
                    properties[pair[0].Trim()] = pair[1];
                }
            }
        }
    }

    /// <summary>The pieces between separators outside of quotes, the quotes kept; a quote after an odd number of backslashes is a character.</summary>
    private static List<string> Split(string text, Func<char, bool> isSeparator)
    {
        var pieces = new List<string>();
        var (start, quoted, backslashes) = (0, false, 0);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '"' && backslashes % 2 == 0)
            {
                // Two of them within quotes are one, and the quotes go on.
                if (quoted && i + 1 < text.Length && text[i + 1] == '"')
                {
                    i++;
                }
                else
                {
                    quoted = !quoted;
                }
            }
            else if (!quoted && isSeparator(text[i]))
            {
                pieces.Add(text[start..i]);
                start = i + 1;
            }

            backslashes = text[i] == '\\' ? backslashes + 1 : 0;
        }

        pieces.Add(text[start..]);
        pieces.RemoveAll(piece => piece.Length == 0);
        return pieces;
    }

    private static string Unquoted(string text)
    {
        var result = new StringBuilder(text.Length);
        var (quoted, backslashes) = (false, 0);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '"')
            {
                backslashes = text[i] == '\\' ? backslashes + 1 : 0;
                result.Append(text[i]);
                continue;
            }

            // Before a quote, two backslashes are one.
            var escaped = backslashes % 2 == 1;
            result.Length -= (backslashes + 1) / 2;
            backslashes = 0;
            if (escaped)
            {
                result.Append('"');
            }
            else if (quoted && i + 1 < text.Length && text[i + 1] == '"')
            {
                result.Append('"');
                i++;
            }
            else
            {
                quoted = !quoted;
            }
        }

        return result.ToString();
    }
}
