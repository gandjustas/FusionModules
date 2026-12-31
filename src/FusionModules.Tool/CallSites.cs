using System.Text.RegularExpressions;

namespace FusionModules.Tool;

/// <summary>
/// Where a method of the solution's is declared and where a module's code calls it, by the source:
/// how join's start problems and convert's markers place one method of the solution's that each
/// module calls with its own arguments (arcade's AddFairRounds(game)).
/// </summary>
internal static partial class CallSites
{
    /// <summary>The line that declares a method of the solution's, by its name.</summary>
    public static CardPlace? Declaration(IEnumerable<string> sources, string method, Func<string, string> relative)
    {
        var declaration = new Regex($@"\b(?:static|void|public|private|internal|protected)\b[^=;()]*\b{Regex.Escape(method)}\s*(?:<[^>]*>)?\s*\(");
        foreach (var file in sources)
        {
            var lines = Files.ReadAllLines(file);
            for (var index = 0; index < lines.Length; index++)
            {
                if (declaration.IsMatch(lines[index]) && !lines[index].TrimStart().StartsWith("//", StringComparison.Ordinal))
                {
                    return new CardPlace { File = relative(file), Line = index + 1, Quote = lines[index].Trim() };
                }
            }
        }

        return null;
    }

    /// <summary>The method a line is written in: the nearest declaration above it.</summary>
    public static string? Enclosing(string file, int line)
    {
        var lines = Files.ReadAllLines(file);
        for (var index = Math.Min(line, lines.Length) - 1; index >= 0; index--)
        {
            if (MethodDeclaration().Match(lines[index]) is { Success: true } declared)
            {
                return declared.Groups["name"].Value;
            }
        }

        return null;
    }

    /// <summary>
    /// A module's line that calls one of <paramref name="names"/> — or a method of the solution's that
    /// calls one, followed up to three calls back (AddFairRounds → AddFairSeedProtection).
    /// </summary>
    public static CardPlace? CallerIn(IReadOnlyList<string> modules, IReadOnlyList<string> sources, HashSet<string> names, Func<string, string> relative, out string? called)
    {
        called = null;
        var inModules = modules.SelectMany(directory => SourceTree.Files(directory, "*.cs")).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        for (var round = 0; round < 4 && names.Count > 0; round++)
        {
            var calling = new Regex($@"(?<![\w.])(?:[\w.]*\.)?(?<name>{string.Join("|", names.Select(Regex.Escape))})\s*(?:<[^>()]*>)?\s*\(");
            foreach (var file in inModules)
            {
                var lines = Files.ReadAllLines(file);
                for (var index = 0; index < lines.Length; index++)
                {
                    if (Call(lines[index], calling) is { } name)
                    {
                        called = name;
                        return new CardPlace { File = relative(file), Line = index + 1, Quote = lines[index].Trim() };
                    }
                }
            }

            var callers = new HashSet<string>(StringComparer.Ordinal);
            foreach (var file in sources)
            {
                var lines = Files.ReadAllLines(file);
                for (var index = 0; index < lines.Length; index++)
                {
                    if (Call(lines[index], calling) is not null && Enclosing(file, index + 1) is { } enclosing && !names.Contains(enclosing))
                    {
                        callers.Add(enclosing);
                    }
                }
            }

            names = callers;
        }

        return null;
    }

    /// <summary>
    /// The name a line calls, not the one it declares: an expression-bodied method declares one name
    /// and calls another on one line (<c>AddFairRounds(…) =&gt; services.AddFairSeedProtection(game)</c>).
    /// </summary>
    private static string? Call(string line, Regex calling)
    {
        if (line.TrimStart().StartsWith("//", StringComparison.Ordinal))
        {
            return null;
        }

        var declared = MethodDeclaration().Match(line);
        return calling.Matches(line)
            .Where(match => !declared.Success || match.Groups["name"].Index != declared.Groups["name"].Index)
            .Select(match => match.Groups["name"].Value)
            .FirstOrDefault();
    }

    [GeneratedRegex(@"^\s*(?:(?:public|private|internal|protected|static|async|override|virtual|sealed|partial|extern|unsafe|new)\s+)+[\w<>\[\],.? ]+\s+(?<name>\w+)\s*(?:<[^>()]*>)?\s*\(")]
    private static partial Regex MethodDeclaration();
}
