using System.Text.Json;
using System.Text.RegularExpressions;
using FusionModules.Analyzers;
using FusionModules.CodeFixes;
using FusionModules.Tool.Probe;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.MSBuild;
using Microsoft.CodeAnalysis;

namespace FusionModules.Tool;

internal sealed partial class ProgramFacts(Dictionary<string, ProbeStatement> statements, ProbeOutput runtime, HashSet<string> own)
{
    private Dictionary<string, ProbeStatement>? byText;

    // Each marked statement's text, by its id: what stood at that place in the program as it was.
    private readonly Dictionary<string, string> idText = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The statement a node is in, as the instrumentation marked it: by its place in the program as
    /// it was, or — in the program as convert left it, where places moved — by its text.
    /// </summary>
    public ProbeStatement? Of(SyntaxNode node)
    {
        // A place counts only where the statement there is still the one marked: in a program
        // convert edited, another statement may stand where a marked one stood.
        StatementSyntax? outermost = null;
        foreach (var statement in node.AncestorsAndSelf().OfType<StatementSyntax>())
        {
            if (statements.TryGetValue(StatementFacts.Id(statement), out var found) &&
                ByText() is not null && idText.TryGetValue(found.Id, out var marked) && marked == Normalized(statement.ToString()))
            {
                return found;
            }

            outermost = statement;
        }

        return outermost is not null && ByText().TryGetValue(Normalized(outermost.ToString()), out var byItsText) ? byItsText : null;
    }

    private Dictionary<string, ProbeStatement> ByText()
    {
        if (byText is not null)
        {
            return byText;
        }

        byText = new Dictionary<string, ProbeStatement>(StringComparer.Ordinal);
        var duplicated = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in statements.Values.GroupBy(statement => statement.Id[..Math.Max(0, statement.Id.LastIndexOf('|'))], StringComparer.OrdinalIgnoreCase))
        {
            if (!File.Exists(group.Key))
            {
                continue;
            }

            var tree = CSharpSyntaxTree.ParseText(File.ReadAllText(group.Key), path: group.Key);
            foreach (var statement in tree.GetRoot().DescendantNodes().OfType<StatementSyntax>())
            {
                if (statements.TryGetValue(StatementFacts.Id(statement), out var found))
                {
                    var key = Normalized(statement.ToString());
                    idText[found.Id] = key;
                    if (!byText.TryAdd(key, found))
                    {
                        duplicated.Add(key);
                    }
                }
            }
        }

        // Two statements of one text are told apart by place only.
        foreach (var key in duplicated)
        {
            byText.Remove(key);
        }

        return byText;
    }

    private static string Normalized(string text) => Whitespace.Replace(text, " ").Trim();

    /// <summary>
    /// What a statement the program keeps registered when the inventory never saw it whole: a chain
    /// convert divided — some calls into the module, the rest staying — or a statement of the
    /// program's own method that convert wrote into the program. Its source is the one statement of
    /// the program as it was that had all its calls; else every statement of it that convert did not
    /// keep whole (<paramref name="seen"/> holds those it kept). Of their registrations, those the
    /// calls that stay make, as far as assemblies tell: the implementation or the service type in the
    /// assembly of one of these calls — AddApiServices() registers its own assembly's endpoints,
    /// AddCarter() Carter's ICarterModule.
    /// </summary>
    public List<int> Divided(IReadOnlyList<string> calls, IReadOnlySet<string> assemblies, IReadOnlySet<string> seen)
    {
        ByText();
        var found = statements.Values.Where(statement => idText.TryGetValue(statement.Id, out var text) && calls.All(call => text.Contains(call, StringComparison.Ordinal))).ToList();
        var sources = found.Count == 1 ? found : found.Count == 0 ? [.. statements.Values.Where(statement => !seen.Contains(statement.Id))] : [];
        return [.. sources.SelectMany(statement => statement.Services ?? []).Distinct()
            .Where(index => runtime.Services?[index] is { } service && (assemblies.Contains(service.Assembly ?? "") || assemblies.Contains(service.ServiceAssembly ?? "")))];
    }

    /// <summary>A call of a chain as <see cref="Divided"/> looks for it in a statement's text: the dot, the name and the arguments.</summary>
    public static string Call(MemberAccessExpressionSyntax access, InvocationExpressionSyntax call) => Normalized($".{access.Name}{call.ArgumentList}");

    /// <summary>Whether the statement added something of the service's own; null when not known.</summary>
    public bool? Decide(SyntaxNode node) => Of(node) is { } statement ? AddsOwn(statement) : null;

    private bool AddsOwn(ProbeStatement statement) =>
        statement.Application?.Keys.Any(own.Contains) == true ||
        statement.Endpoints?.Any(index => runtime.Endpoints?[index].Assembly is { } assembly && own.Contains(assembly)) == true ||
        statement.HostedServices?.Any(index => runtime.HostedServices?[index].Assembly is { } assembly && own.Contains(assembly)) == true;

    /// <summary>Of these services, the first the statement registered; null when none.</summary>
    public string? Registers(SyntaxNode node, IReadOnlySet<string> services) =>
        Of(node)?.Services?.Select(index => runtime.Services?[index]).OfType<ProbeService>().Select(Names.Service).FirstOrDefault(services.Contains);

    /// <summary>What the statement added, in a line: registrations by whose code, hosted services, middleware, endpoints.</summary>
    public string? Describe(SyntaxNode node)
    {
        if (Of(node) is not { } statement)
        {
            return null;
        }

        var parts = new List<string>();
        var registrations = (statement.Application ?? [with(global::System.StringComparer.Ordinal)]).Select(pair => $"{pair.Value} of {pair.Key}{(own.Contains(pair.Key) ? " (own)" : "")}")
            .Concat((statement.FrameworkServices ?? [with(global::System.StringComparer.Ordinal)]).Sum(pair => pair.Value) is > 0 and var framework ? [$"{framework} of packages"] : [])
            .ToList();
        if (registrations.Count > 0)
        {
            parts.Add("registrations " + string.Join(", ", registrations));
        }

        if (statement.HostedServices is { Count: > 0 } hosted)
        {
            parts.Add("hosted " + string.Join(", ", hosted.Select(index => Short(runtime.HostedServices![index].Type ?? "?"))));
        }

        if (statement.Removed is > 0 and var removed)
        {
            parts.Add($"removed {removed}");
        }

        if (statement.Middleware is { Count: > 0 } middleware)
        {
            parts.Add("middleware " + string.Join(", ", middleware.Select(index => Short(runtime.Pipeline![index]))));
        }

        if (statement.Endpoints is { Count: > 0 } endpoints)
        {
            var assemblies = endpoints.Select(index => runtime.Endpoints![index].Assembly ?? "framework").Distinct(StringComparer.Ordinal);
            parts.Add($"{endpoints.Count} endpoints of {string.Join(", ", assemblies)}");
        }

        return parts.Count == 0 ? "nothing the probe sees" : string.Join("; ", parts);
    }

    private static string Short(string name) => name.Contains('(') ? name : name[(name.LastIndexOf('.') + 1)..];

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace { get; }
}
