using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FusionModules.Tool;

/// <summary>
/// What happens when every module of the solution runs in one process, read without a host: by
/// the inventory's facts and the sources, never by trying. Each conflict is a card: convert's own
/// edit where it has one; a MODULE-JOIN marker where code is to change before join — an
/// authentication scheme several register, a route or an endpoint name two give, an entity several
/// contexts map; else a line of the report — a settings key the modules value otherwise, which join
/// takes into the host.
/// </summary>
internal static partial class Compatibility
{
    /// <summary>Keys whose difference one process settles otherwise: the host's log levels, Kestrel's protocols (the host's endpoints).</summary>
    private static bool Ignored(string key) =>
        key.StartsWith("Logging:", StringComparison.OrdinalIgnoreCase) || key.Equals("AllowedHosts", StringComparison.OrdinalIgnoreCase) ||
        key.StartsWith("Kestrel:", StringComparison.OrdinalIgnoreCase) || key.StartsWith("FusionModules:", StringComparison.OrdinalIgnoreCase) ||
        key.Equals("DetailedErrors", StringComparison.OrdinalIgnoreCase);

    public static List<Card> Find(InventoryDocument before, List<HostInfo> modules, ISolutionView view, string root)
    {
        var cards = new List<Card>();
        if (modules.Count < 2)
        {
            return cards;
        }

        var files = new SourceFiles(before, view, root);
        var reads = ConfigReads.Of(Markers.Sources(root));
        cards.AddRange(OneCardPerKey(Settings(before, modules, view, root, reads, files)));
        cards.AddRange(ContentRoots(modules, view, files));
        cards.AddRange(Schemes(before, modules, view, files, reads));
        cards.AddRange(Routes(before, modules, view, files));
        cards.AddRange(EndpointNames(before, modules, view, files, reads));
        cards.AddRange(Tables(modules, view, root, files));
        cards.AddRange(Stores(modules, view, files));
        if (UserSecrets(before, modules, view, root) is { } secrets)
        {
            cards.Add(secrets);
        }

        return cards;
    }

    /// <summary>
    /// The solution's C# sources as the cards read them, walked and read once a run: each service's
    /// own, the shared ones — no service's own, no test's —, and every line read once.
    /// </summary>
    private sealed class SourceFiles(InventoryDocument before, ISolutionView view, string root)
    {
        private readonly Dictionary<string, List<string>> own = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string[]> lines = new(StringComparer.OrdinalIgnoreCase);
        private List<string>? all;
        private List<string>? shared;

        /// <summary>Every source but a test project's.</summary>
        public List<string> All => all ??= [.. Markers.Sources(root).Where(file => !IsTestCode(before, root, file))];

        /// <summary>The sources no service owns: shared libraries', which every service that references them runs.</summary>
        public List<string> Shared => shared ??= SharedOf();

        public List<string> Own(string service) =>
            own.TryGetValue(service, out var files) ? files : own[service] = [.. SourceTree.Files(view.OwnDirectories(service))];

        public string[] Lines(string file) =>
            lines.TryGetValue(file, out var read) ? read : lines[file] = Files.ReadAllLines(file);

        public SyntaxTree Tree(string file) =>
            trees.TryGetValue(file, out var tree) ? tree : trees[file] = CSharpSyntaxTree.ParseText(Files.ReadAllText(file), path: file);

        private readonly Dictionary<string, SyntaxTree> trees = new(StringComparer.OrdinalIgnoreCase);

        private List<string> SharedOf()
        {
            var owned = before.Hosts.SelectMany(host => Own(host.Service)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return [.. All.Where(file => !owned.Contains(file))];
        }
    }

    /// <summary>The line of a module's class declaration: where a marker about the module as a whole stands.</summary>
    internal static CardPlace? ModuleClass(ISolutionView view, string service)
    {
        foreach (var file in SourceTree.Files(view.OwnDirectories(service).Take(1)))
        {
            var at = ProcessFacts.ModuleClassLine(Files.ReadAllText(file));
            if (at >= 0)
            {
                var quote = Files.ReadAllLines(file)[at].Trim();
                return new CardPlace { File = view.Relative(file), Line = at + 1, Quote = quote, Was = quote };
            }
        }

        return null;
    }

    /// <summary>A file of a test project, or of a project named as tests' (fair.Testing, X.Tests).</summary>
    private static bool IsTestCode(InventoryDocument before, string root, string file) =>
        Owner(before, root, file) is { } info && (info.IsTestProject || TestProjectSuffix.IsMatch(Path.GetFileNameWithoutExtension(info.Path)));

    /// <summary>The project of the inventory a file belongs to: the one whose folder is the nearest above it.</summary>
    private static ProjectInfo? Owner(InventoryDocument before, string root, string file) => before.Projects
        .Select(info => (Info: info, Directory: Path.GetDirectoryName(Path.GetFullPath(Path.Combine(root, info.Path)))! + Path.DirectorySeparatorChar))
        .Where(item => file.StartsWith(item.Directory, StringComparison.OrdinalIgnoreCase))
        .OrderByDescending(item => item.Directory.Length).FirstOrDefault().Info;

    /// <summary>A place whose line convert does not change: where a marker stands.</summary>
    private static CardPlace Waiting(ISolutionView view, string file, int index, string text) =>
        new() { File = view.Relative(file), Line = index + 1, Quote = text.Trim(), Was = text.Trim() };

    private static CardPlace Place(ISolutionView view, string file, int index, string text, string became) =>
        new() { File = view.Relative(file), Line = index + 1, Quote = text.Trim(), Was = text.Trim(), Became = became.Trim() };

    /// <summary>The statement a line is in, from that line to the statement's end, as the compiler reads it: a parenthesis in a string or a comment is no parenthesis.</summary>
    private static string Statement(SyntaxTree tree, int line)
    {
        var text = tree.GetText();
        var start = text.Lines[line].Start;
        var first = start + (text.Lines[line].ToString().Length - text.Lines[line].ToString().TrimStart().Length);
        return tree.GetRoot().FindToken(first).Parent?.FirstAncestorOrSelf<StatementSyntax>() is { } statement && statement.Span.End > first
            ? text.ToString(Microsoft.CodeAnalysis.Text.TextSpan.FromBounds(first, statement.Span.End))
            : text.Lines[line].ToString();
    }

    /// <summary>A statement with no whitespace, its lambdas' parameter names one name.</summary>
    private static string Normalized(string statement)
    {
        var text = statement;
        foreach (Match parameter in LambdaParameter.Matches(statement))
        {
            text = Regex.Replace(text, $@"\b{Regex.Escape(parameter.Groups[1].Value)}\b", "_");
        }

        return Whitespace.Replace(text, "");
    }

    private static string ProjectName(List<string> directories, string file) =>
        ProcessFacts.NearestProject(file) is { } project ? Path.GetFileNameWithoutExtension(project) : Path.GetFileName(directories.FirstOrDefault() ?? "Module");

    [GeneratedRegex(@"[^A-Za-z0-9]")]
    private static partial Regex NotAlphanumeric { get; }

    [GeneratedRegex(@"""[^""]+""\s*:\s*(""(?:[^""\\]|\\.)*""|[^,\s}]+)")]
    private static partial Regex JsonValue { get; }

    [GeneratedRegex(@"[.\-](Tests?|Testing|IntegrationTests|UnitTests|FunctionalTests)$", RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture)]
    private static partial Regex TestProjectSuffix { get; }

    [GeneratedRegex(@"\(([^)]*)\)")]
    private static partial Regex Parenthesized { get; }

    [GeneratedRegex(@"^\s*@attribute\s+\[Authorize\b")]
    private static partial Regex AuthorizeDirective { get; }

    [GeneratedRegex(@"\(?\s*(\w+)\s*\)?\s*=>")]
    private static partial Regex LambdaParameter { get; }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace { get; }

    [GeneratedRegex(@"""([A-Za-z][\w.]*(?::[\w.]+)*)""")]
    private static partial Regex ConfigurationKeyLiteral { get; }

    [GeneratedRegex(@"^\s*\)")]
    private static partial Regex ClosingParenthesis { get; }

    // SignInScheme, ForwardChallenge… too (eShop D2, round 5, 1.11): OIDC's SignInScheme stayed "Cookies" after the
    // cookie scheme was named WebAppCookies — a scheme no longer there.
    [GeneratedRegex(@"\b(Default\w*Scheme|SignInScheme|SignOutScheme|Forward(Default|Authenticate|Challenge|Forbid|SignIn|SignOut))\s*=|AddAuthentication\s*\(|Challenge\w*\(|SignInAsync\(|SignOutAsync\(|AuthenticateAsync\(")]
    private static partial Regex SchemeUse { get; }

    [GeneratedRegex(@"\[Authorize\]")]
    private static partial Regex BareAuthorize { get; }

    [GeneratedRegex(@"\[Authorize\(((?:(?!AuthenticationSchemes)[^\]])*)\)\]")]
    private static partial Regex AuthorizeWithoutSchemes { get; }

    [GeneratedRegex(@"\.RequireAuthorization\(\s*\)")]
    private static partial Regex BareRequireAuthorization { get; }

    [GeneratedRegex(@"\.RequireAuthorization\(\s*(""[^""]*""|\w+(?:\.\w+)*)\s*\)")]
    private static partial Regex RequireAuthorizationPolicy { get; }

    [GeneratedRegex(@"new AuthorizationPolicyBuilder\(\s*\)")]
    private static partial Regex BarePolicyBuilder { get; }

    [GeneratedRegex(@"^.*\.")]
    private static partial Regex Qualifier { get; }

    [GeneratedRegex(@"Relational:TableName:\s*(\S+)")]
    private static partial Regex TableNameAnnotation { get; }

    [GeneratedRegex(@"Relational:Schema:\s*(\S+)")]
    private static partial Regex SchemaAnnotation { get; }
}
