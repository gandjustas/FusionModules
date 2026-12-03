using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FusionModules.Tool;

/// <summary>
/// Settings reads as the code writes them, constants included: <c>cfg[$"{Cfg.Section}:{Cfg.Database}"]</c>
/// and <c>GetConnectionString(Keys.COMMON_DB)</c> read a key as plainly as <c>"ConnectionStrings:Database"</c>
/// does. The <c>const string</c> values of the solution resolve them; a read so resolved can also be
/// renamed for a module, in the code's own form.
/// </summary>
internal sealed partial class ConfigReads
{
    private readonly Dictionary<string, string> constants;

    private ConfigReads(Dictionary<string, string> constants) => this.constants = constants;

    /// <summary>The string constants of the files: by Type.Name, and by Name where one type has it.</summary>
    public static ConfigReads Of(IEnumerable<string> files)
    {
        var qualified = new Dictionary<string, string>(StringComparer.Ordinal);
        var bare = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var aliases = new List<(string Qualified, string Name, string Target)>();
        foreach (var file in files)
        {
            string text;
            try
            {
                text = Files.ReadAllText(file);
            }
            catch (IOException)
            {
                continue;
            }

            if (!text.Contains("const string", StringComparison.Ordinal))
            {
                continue;
            }

            // Each const string as the compiler reads it: its value unescaped, verbatim or not, its
            // type the one it is declared in — a nested type's own, not the last one above it.
            foreach (var (declaration, variable) in ConstantStrings(CSharpSyntaxTree.ParseText(text).GetRoot()))
            {
                var type = declaration.FirstAncestorOrSelf<TypeDeclarationSyntax>()?.Identifier.ValueText;
                var name = variable.Identifier.ValueText;
                switch (variable.Initializer?.Value)
                {
                    case LiteralExpressionSyntax literal when literal.IsKind(SyntaxKind.StringLiteralExpression):
                        var value = literal.Token.ValueText;
                        if (type is not null)
                        {
                            qualified[$"{type}.{name}"] = value;
                        }

                        (bare.TryGetValue(name, out var values) ? values : bare[name] = [with(global::System.StringComparer.Ordinal)]).Add(value);
                        break;

                    // A constant made of another: const string COMMON_DB = CommonDbContext.ConnectionName.
                    case MemberAccessExpressionSyntax target when type is not null:
                        aliases.Add(($"{type}.{name}", name, target.ToString()));
                        break;
                }
            }
        }

        // Resolved by the last two names of what they point at, as many times as chains are long.
        for (var round = 0; round < 4; round++)
        {
            foreach (var (qualifiedName, name, target) in aliases)
            {
                var segments = target.Split('.');
                var key = segments.Length >= 2 ? $"{segments[^2]}.{segments[^1]}" : target;
                if (!qualified.ContainsKey(qualifiedName) && qualified.TryGetValue(key, out var value))
                {
                    qualified[qualifiedName] = value;
                    (bare.TryGetValue(name, out var values) ? values : bare[name] = [with(global::System.StringComparer.Ordinal)]).Add(value);
                }
            }
        }

        foreach (var (name, values) in bare)
        {
            if (values.Count == 1)
            {
                qualified.TryAdd(name, values.First());
            }
        }

        return new ConfigReads(qualified);
    }

    /// <summary>The value of a string constant named as code names it — Type.Name, Namespace.Type.Name or Name —, or null.</summary>
    public string? Constant(string expression)
    {
        var segments = expression.Split('.');
        return segments.Length >= 2 && constants.TryGetValue($"{segments[^2]}.{segments[^1]}", out var qualified) ? qualified
            : constants.GetValueOrDefault(segments[^1]) is { } bare && segments.Length == 1 ? bare
            : null;
    }

    /// <summary>The line with what its constants stand for: interpolation holes, arguments and indexers.</summary>
    public string Resolve(string line)
    {
        var resolved = Interpolated.Replace(line, match =>
        {
            var body = Hole.Replace(match.Groups[1].Value, hole => constants.TryGetValue(hole.Groups[1].Value, out var value) ? value : hole.Value);
            return body.Contains('{', StringComparison.Ordinal) ? "$\"" + body + "\"" : "\"" + body + "\"";
        });
        return Argument.Replace(resolved, match => constants.TryGetValue(match.Groups[2].Value, out var value) ? $"{match.Groups[1].Value}\"{value}\"{match.Groups[3].Value}" : match.Value);
    }

    /// <summary>
    /// The line reading <paramref name="key"/> for <paramref name="owner"/>'s own name, in the code's form:
    /// the leaf of the key gets the owner's prefix. Null where the line does not read it in a form known here.
    /// </summary>
    public string? Rename(string line, string key, string owner)
    {
        var segments = key.Split(':');
        var leaf = segments[^1];
        var connection = segments.Length == 2 && segments[0].Equals("ConnectionStrings", StringComparison.OrdinalIgnoreCase);
        var renamedKey = string.Join(':', segments[..^1].Append(owner + leaf));
        var changed = false;

        // Literals: the whole key, or a connection string's name.
        var result = line.Replace($"\"{key}\"", $"\"{renamedKey}\"", StringComparison.OrdinalIgnoreCase);
        changed |= result != line;
        if (connection)
        {
            var named = GetConnectionStringLiteral(leaf).Replace(result, match => $"{match.Groups[1].Value}\"{owner}{leaf}\"{match.Groups[2].Value}");
            changed |= named != result;
            result = named;
        }

        // Interpolated: $"{Cfg.Section}:{Cfg.Database}" — the owner before the leaf's part.
        result = Interpolated.Replace(result, match =>
        {
            var body = match.Groups[1].Value;
            var value = Hole.Replace(body, hole => constants.TryGetValue(hole.Groups[1].Value, out var resolved) ? resolved : hole.Value);
            if (!string.Equals(value, key, StringComparison.OrdinalIgnoreCase))
            {
                return match.Value;
            }

            var split = LastColonOutsideHoles(body);
            changed = true;
            return "$\"" + body[..(split + 1)] + owner + body[(split + 1)..] + "\"";
        });

        // A constant argument or indexer: GetConnectionString(Keys.DB), cfg[Keys.Database].
        result = Argument.Replace(result, match =>
        {
            if (!constants.TryGetValue(match.Groups[2].Value, out var value))
            {
                return match.Value;
            }

            var reads = match.Groups[1].Value.StartsWith("GetConnectionString", StringComparison.Ordinal)
                ? connection && string.Equals(value, leaf, StringComparison.OrdinalIgnoreCase)
                : string.Equals(value, key, StringComparison.OrdinalIgnoreCase);
            if (!reads)
            {
                return match.Value;
            }

            changed = true;
            var renamed = match.Groups[1].Value.StartsWith("GetConnectionString", StringComparison.Ordinal) ? $"\"{owner}\" + {match.Groups[2].Value}" : $"\"{renamedKey}\"";
            return $"{match.Groups[1].Value}{renamed}{match.Groups[3].Value}";
        });

        return changed ? result : null;
    }

    /// <summary>The <c>const string</c> declarations of a file, fields and locals, each variable with its declaration.</summary>
    private static IEnumerable<(SyntaxNode Declaration, VariableDeclaratorSyntax Variable)> ConstantStrings(SyntaxNode root) =>
        root.DescendantNodes().SelectMany(node => node switch
        {
            FieldDeclarationSyntax field when field.Modifiers.Any(SyntaxKind.ConstKeyword) => Strings(field, field.Declaration),
            LocalDeclarationStatementSyntax local when local.IsConst => Strings(local, local.Declaration),
            _ => [],
        });

    private static IEnumerable<(SyntaxNode, VariableDeclaratorSyntax)> Strings(SyntaxNode declaration, VariableDeclarationSyntax variables) =>
        variables.Type is PredefinedTypeSyntax { Keyword.RawKind: (int)SyntaxKind.StringKeyword } ? variables.Variables.Select(variable => (declaration, variable)) : [];

    private static int LastColonOutsideHoles(string body)
    {
        var depth = 0;
        var last = -1;
        for (var i = 0; i < body.Length; i++)
        {
            switch (body[i])
            {
                case '{': depth++; break;
                case '}': depth--; break;
                case ':' when depth == 0: last = i; break;
            }
        }

        return last;
    }

    private static Regex GetConnectionStringLiteral(string name) =>
        new($@"(GetConnectionString\(\s*)""{Regex.Escape(name)}""(\s*\))", RegexOptions.IgnoreCase);

    [GeneratedRegex(@"\$""((?:[^""\\]|\\.)*)""")]
    private static partial Regex Interpolated { get; }

    [GeneratedRegex(@"\{([\w.]+)\}")]
    private static partial Regex Hole { get; }

    [GeneratedRegex(@"((?:GetConnectionString|GetSection|GetValue<[^>]+>|\w)\s*[\(\[]\s*)([A-Za-z_][\w]*(?:\.[A-Za-z_]\w*)+|[A-Z][A-Z0-9_]+)(\s*[\)\]])")]
    private static partial Regex Argument { get; }
}
