using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace FusionModules.Tool;

/// <summary>An edit join makes to a file's text: the new text, or why it does not (then a card says what to do).</summary>
internal readonly record struct TextEdit(string? Text, string? Refused, List<string> Steps)
{
    /// <summary>What a service waited for in the AppHost, and the host's process does not: a line for the owner each.</summary>
    public IReadOnlyList<string> Waits { get; init; } = [];

    public static TextEdit Refuse(string why) => new(null, why, []);
}

/// <summary>Text edits on C# files join makes itself, by spans of the parsed file.</summary>
internal static class SpanEdits
{
    public static string Apply(string text, IEnumerable<(int Start, int Length, string With)> edits)
    {
        var builder = new StringBuilder(text);
        foreach (var (start, length, with) in edits.OrderByDescending(edit => edit.Start).ThenByDescending(edit => edit.Length))
        {
            builder.Remove(start, length).Insert(start, with);
        }

        return builder.ToString();
    }

    /// <summary>The whitespace a line starts with, for the line holding <paramref name="position"/>.</summary>
    public static string IndentAt(string text, int position)
    {
        var start = text.LastIndexOf('\n', Math.Max(0, position - 1)) + 1;
        var end = start;
        while (end < text.Length && text[end] is ' ' or '\t')
        {
            end++;
        }

        return text[start..end];
    }

    /// <summary>The span of a whole statement's lines: from its line's start to the end of its last line, with the line break.</summary>
    public static (int Start, int Length) Lines(string text, TextSpan span)
    {
        var start = text.LastIndexOf('\n', Math.Max(0, span.Start - 1)) + 1;
        var end = text.IndexOf('\n', span.End);
        end = end < 0 ? text.Length : end + 1;
        return (start, end - start);
    }
}

/// <summary>
/// A test that started the service's own program starts the host with this module:
/// WebApplicationFactory&lt;Program&gt; subclassed becomes ModularWebApplicationFactory&lt;host::Program&gt;
/// given the module's assembly, with the settings the host's start needs that the deployment gave it.
/// </summary>
internal static class TestFixtureEdit
{
    public const string Alias = "host";

    private static bool IsFactoryOfProgram(GenericNameSyntax name) =>
        name.Identifier.ValueText == "WebApplicationFactory" && name.TypeArgumentList.Arguments is [IdentifierNameSyntax { Identifier.ValueText: "Program" }];

    /// <summary>The classes of a file deriving from WebApplicationFactory&lt;Program&gt;, and its other uses of it.</summary>
    public static (List<ClassDeclarationSyntax> Fixtures, List<GenericNameSyntax> Uses) Find(SyntaxNode root)
    {
        var fixtures = new List<ClassDeclarationSyntax>();
        var uses = new List<GenericNameSyntax>();
        foreach (var name in root.DescendantNodes().OfType<GenericNameSyntax>().Where(IsFactoryOfProgram))
        {
            if (name.Parent is SimpleBaseTypeSyntax { Parent: BaseListSyntax { Parent: ClassDeclarationSyntax type } })
            {
                fixtures.Add(type);
            }
            else
            {
                uses.Add(name);
            }
        }

        return (fixtures, uses);
    }

    public static TextEdit Edit(string text, string assembly, string hostName, IReadOnlyList<(string Key, string Value)> settings, bool projectHasFixture)
    {
        var root = CSharpSyntaxTree.ParseText(text).GetCompilationUnitRoot();
        var (fixtures, uses) = Find(root);
        if (fixtures.Count == 0 && uses.Count == 0)
        {
            return new TextEdit(text, null, []);
        }

        if (!projectHasFixture)
        {
            return TextEdit.Refuse("the tests use WebApplicationFactory<Program> itself, with no class of their own deriving from it: which modules a test starts the host with is a class the owner names");
        }

        var newLine = Markers.NewLineOf(text);
        var edits = new List<(int, int, string)>();
        var steps = new List<string>();
        foreach (var use in uses)
        {
            var argument = use.TypeArgumentList.Arguments[0];
            edits.Add((argument.SpanStart, argument.Span.Length, $"{Alias}::Program"));
        }

        foreach (var fixture in fixtures)
        {
            var baseName = fixture.BaseList!.Types.Select(type => type.Type).OfType<GenericNameSyntax>().First(IsFactoryOfProgram);
            edits.Add((baseName.SpanStart, baseName.Span.Length, $"ModularWebApplicationFactory<{Alias}::Program>"));
            var memberIndent = SpanEdits.IndentAt(text, fixture.SpanStart) + "    ";
            var constructors = fixture.Members.OfType<ConstructorDeclarationSyntax>().Where(constructor => !constructor.Modifiers.Any(SyntaxKind.StaticKeyword)).ToList();
            if (constructors.Any(constructor => constructor.Initializer is { ThisOrBaseKeyword.ValueText: "base" }))
            {
                return TextEdit.Refuse($"{fixture.Identifier.ValueText}'s constructor passes the factory something already: the module's name goes beside it, which is the owner's edit");
            }

            var inserted = new StringBuilder();
            if (constructors.Count == 0)
            {
                inserted.Append(System.Globalization.CultureInfo.InvariantCulture, $"{newLine}{memberIndent}public {fixture.Identifier.ValueText}(){newLine}{memberIndent}    : base(\"{assembly}\"){newLine}{memberIndent}{{{newLine}{memberIndent}}}{newLine}");
            }

            foreach (var constructor in constructors.Where(constructor => constructor.Initializer is null))
            {
                var indent = SpanEdits.IndentAt(text, constructor.SpanStart);
                edits.Add((constructor.ParameterList.Span.End, 0, $"{newLine}{indent}    : base(\"{assembly}\")"));
            }

            var configure = fixture.Members.OfType<MethodDeclarationSyntax>().FirstOrDefault(method => method.Identifier.ValueText == "ConfigureWebHost" && method.ParameterList.Parameters.Count == 1);
            if (configure is { Body: null })
            {
                return TextEdit.Refuse($"{fixture.Identifier.ValueText}.ConfigureWebHost is an expression: the host's settings and the base call go into it, which is the owner's edit");
            }

            if (configure?.Body is { } body)
            {
                var parameter = configure.ParameterList.Parameters[0].Identifier.ValueText;
                var indent = SpanEdits.IndentAt(text, body.OpenBraceToken.SpanStart) + "    ";
                if (settings.Count > 0)
                {
                    edits.Add((body.OpenBraceToken.Span.End, 0, $"{newLine}{indent}// The host's start needs what the deployment gave it.{newLine}{indent}{parameter}{Chain(settings, indent, newLine)};{newLine}"));
                }

                if (!body.ToString().Contains("base.ConfigureWebHost(", StringComparison.Ordinal))
                {
                    var closeIndent = SpanEdits.IndentAt(text, body.CloseBraceToken.SpanStart);
                    edits.Add((body.CloseBraceToken.SpanStart - closeIndent.Length, 0, $"{indent}base.ConfigureWebHost({parameter});{newLine}"));
                }
            }
            else if (settings.Count > 0)
            {
                inserted.Append(System.Globalization.CultureInfo.InvariantCulture, $"{newLine}{memberIndent}// The host is {hostName}: its start needs what the deployment gave it.{newLine}{memberIndent}protected override void ConfigureWebHost(IWebHostBuilder builder){newLine}{memberIndent}{{{newLine}{memberIndent}    builder{Chain(settings, memberIndent + "    ", newLine)};{newLine}{memberIndent}    base.ConfigureWebHost(builder);{newLine}{memberIndent}}}{newLine}");
            }

            if (inserted.Length > 0)
            {
                edits.Add((fixture.OpenBraceToken.Span.End, 0, inserted.ToString()));
            }

            steps.Add($"{fixture.Identifier.ValueText}: ModularWebApplicationFactory<{Alias}::Program> with {assembly}{(settings.Count > 0 ? $", the host's {settings.Count} setting(s) from its deployment" : "")}");
        }

        var edited = SpanEdits.Apply(text, edits);
        var header = new StringBuilder();
        if (!Regex.IsMatch(edited, $@"^\s*extern\s+alias\s+{Alias}\s*;", RegexOptions.Multiline))
        {
            header.Append(System.Globalization.CultureInfo.InvariantCulture, $"extern alias {Alias};{newLine}{newLine}");
        }

        foreach (var directive in fixtures.Count == 0 ? [] : new[] { "FusionModules.Testing", "Microsoft.AspNetCore.Hosting" })
        {
            if (!Regex.IsMatch(edited, $@"^\s*using\s+{Regex.Escape(directive)}\s*;", RegexOptions.Multiline))
            {
                header.Append(System.Globalization.CultureInfo.InvariantCulture, $"using {directive};{newLine}");
            }
        }

        // extern alias goes before every using; the file's own leading comments stay first.
        var first = CSharpSyntaxTree.ParseText(edited).GetCompilationUnitRoot();
        var at = first.Externs.FirstOrDefault()?.SpanStart ?? first.Usings.FirstOrDefault()?.SpanStart ?? first.Members.FirstOrDefault()?.SpanStart ?? 0;
        if (header.Length > 0 && first.Usings.Count == 0 && first.Externs.Count == 0)
        {
            header.Append(newLine);
        }

        return new TextEdit(edited.Insert(at, header.ToString()), null, steps);
    }

    private static string Chain(IReadOnlyList<(string Key, string Value)> settings, string indent, string newLine) =>
        string.Concat(settings.Select(setting => $"{newLine}{indent}    .UseSetting(\"{setting.Key}\", \"{setting.Value.Replace("\\", "\\\\").Replace("\"", "\\\"")}\")"));
}
