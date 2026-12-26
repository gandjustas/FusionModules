using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FusionModules.Tool;

/// <summary>
/// The solution's own declarations, read from its sources as the run has them: its types by name and its extension
/// methods — which decide whether a statement calls the solution's code or a package's. A file is read again only
/// where its text changed.
/// </summary>
internal sealed partial class SolutionCode(string root)
{
    private readonly Dictionary<string, (string Text, List<string> Types, List<ExtensionMethod> Extensions)> files = new(StringComparer.OrdinalIgnoreCase);
    private ILookup<string, ExtensionMethod>? extensions;
    private long readAt = -1;

    /// <summary>The solution's extension methods, by name, in the order of its files.</summary>
    public ILookup<string, ExtensionMethod> Extensions
    {
        get
        {
            // What the run wrote since: read again, each file whose text is another.
            var version = Files.Version;
            if (extensions is null || readAt != version)
            {
                extensions = SourceTree.Files(root).SelectMany(ExtensionsOf).ToLookup(method => method.Name, StringComparer.Ordinal);
                readAt = version;
            }

            return extensions;
        }
    }

    /// <summary>The extension methods of a name, those in these directories, or all of them where none is there.</summary>
    public List<ExtensionMethod> Reached(string name, IEnumerable<string> directories)
    {
        var all = Extensions[name].ToList();
        var reached = Within(all, directories);
        return reached.Count > 0 ? reached : all;
    }

    /// <summary>The methods declared below one of these directories.</summary>
    public static List<ExtensionMethod> Within(IEnumerable<ExtensionMethod> methods, IEnumerable<string> directories)
    {
        var below = directories.Select(directory => Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar).ToList();
        return [.. methods.Where(method => below.Any(directory => Path.GetFullPath(method.File).StartsWith(directory, StringComparison.OrdinalIgnoreCase)))];
    }

    /// <summary>The extension methods a file declares.</summary>
    public List<ExtensionMethod> ExtensionsOf(string file) => Read(file).Extensions;

    /// <summary>The names a file declares: its types' and its extension methods'.</summary>
    public IEnumerable<string> NamesOf(string file)
    {
        var (_, types, methods) = Read(file);
        return types.Concat(methods.Select(method => method.Name)).Distinct(StringComparer.Ordinal);
    }

    private (string Text, List<string> Types, List<ExtensionMethod> Extensions) Read(string file)
    {
        var text = Files.ReadAllText(file);
        if (files.TryGetValue(file, out var known) && known.Text == text)
        {
            return known;
        }

        return files[file] = (text, [.. TypeDeclaration().Matches(text).Select(match => match.Groups["name"].Value)], MayExtend().IsMatch(text) ? ExtensionMethod.In(file, text) : []);
    }

    /// <summary>A text worth parsing for extension methods: a `this` that is no member access, or the word of C# 14's extension block. What it is, the parser says.</summary>
    [GeneratedRegex(@"\bthis\b(?!\s*[.;,)\]])|\bextension\b")]
    private static partial Regex MayExtend();

    [GeneratedRegex(@"\b(?:class|record|struct|interface|enum)\s+(?:struct\s+|class\s+)?(?<name>\w+)")]
    private static partial Regex TypeDeclaration();
}

/// <summary>An extension method the solution declares: of a `this` parameter, or in an extension block.</summary>
internal sealed record ExtensionMethod(string File, MethodDeclarationSyntax Method, ParameterSyntax Receiver, IReadOnlyList<ParameterSyntax> Parameters)
{
    public string Name => Method.Identifier.ValueText;

    /// <summary>The receiver's type without its namespace, its type arguments and its question mark: IServiceCollection.</summary>
    public string ReceiverType => Bare(Receiver.Type);

    /// <summary>Whether the receiver is the method's own `this` parameter, not an extension block's.</summary>
    public bool OfThisParameter => Method.ParameterList.Parameters.FirstOrDefault() == Receiver;

    /// <summary>
    /// How many arguments it takes at most. A params array takes any number: progcoder's AddMessageBroker(cfg, params string[] …)
    /// called with six names was "a package's (rule 11: idempotent)" — its second AddMassTransit stops the start (2.3).
    /// </summary>
    public int MostArguments => Parameters.Any(parameter => parameter.Modifiers.Any(SyntaxKind.ParamsKeyword)) ? int.MaxValue : Parameters.Count;

    /// <summary>The line (1-based) its name is on.</summary>
    public int Line => Method.Identifier.Line();

    internal static string Bare(TypeSyntax? type) => (type?.ToString() ?? string.Empty).Split('<')[0].Split('.')[^1].TrimEnd('?').Trim();

    internal static List<ExtensionMethod> In(string file, string text)
    {
        var found = new List<ExtensionMethod>();
        foreach (var method in CSharpSyntaxTree.ParseText(text, path: file).GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>())
        {
            var parameters = method.ParameterList.Parameters;
            if (parameters.FirstOrDefault() is { } first && first.Modifiers.Any(SyntaxKind.ThisKeyword))
            {
                found.Add(new ExtensionMethod(file, method, first, [.. parameters.Skip(1)]));
            }
            else if (method.Parent is ExtensionBlockDeclarationSyntax { ParameterList.Parameters: [var receiver] })
            {
                found.Add(new ExtensionMethod(file, method, receiver, [.. parameters]));
            }
        }

        return found;
    }
}

/// <summary>The class of a module: one whose base list names ModuleBase, also after a primary constructor or beside an interface.</summary>
internal static class ModuleClass
{
    public static ClassDeclarationSyntax? In(string text) =>
        text.Contains("ModuleBase", StringComparison.Ordinal) ? In((CompilationUnitSyntax)CSharpSyntaxTree.ParseText(text).GetRoot()) : null;

    public static ClassDeclarationSyntax? In(CompilationUnitSyntax unit) =>
        unit.DescendantNodes().OfType<ClassDeclarationSyntax>().FirstOrDefault(type => type.BaseList?.Types.Any(baseType => baseType.Type is
            IdentifierNameSyntax { Identifier.ValueText: "ModuleBase" } or
            QualifiedNameSyntax { Right.Identifier.ValueText: "ModuleBase" } or
            AliasQualifiedNameSyntax { Name.Identifier.ValueText: "ModuleBase" }) == true);

    /// <summary>The module classes of a directory's C#, each with its file.</summary>
    public static IEnumerable<(string File, ClassDeclarationSyntax Class)> Below(string directory) =>
        SourceTree.Files(directory).Where(Files.Exists).Select(file => (File: file, Class: In(Files.ReadAllText(file)))).Where(pair => pair.Class is not null).Select(pair => (pair.File, pair.Class!));
}
