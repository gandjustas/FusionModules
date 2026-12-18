using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FusionModules.Tool.Modularize;

/// <summary>What the source of the hosts and the test projects says, read for the steps: none of it needs a <see cref="Declarations"/>.</summary>
internal static class SourceScans
{
    /// <summary>A test's own host: a WebApplicationFactory or TestServer it builds, or a host's Startup whose ConfigureServices it calls.</summary>
    internal sealed record TestHost(string Project, string File, int Line, string Name, string Kind);

    /// <summary>
    /// The test hosts of the test projects. A factory runs the hosting startups its settings name, and none other; a Startup called by
    /// hand runs none: either way a module the host stops registering is gone from the test until the test says otherwise.
    /// </summary>
    public static List<TestHost> TestHosts(Analysis analysis)
    {
        var solution = analysis.Sources.Select(s => s.AssemblyName).ToHashSet(StringComparer.Ordinal);
        var programs = analysis.Sources.Where(s => analysis.Graph.Mains.ContainsKey(s.Name)).Select(s => s.AssemblyName).ToHashSet(StringComparer.Ordinal);
        var hosts = new List<TestHost>();
        foreach (var test in analysis.TestSources)
        {
            foreach (var (tree, file) in test.Files.Where(f => !f.Value.Generated))
            {
                var model = test.Compilation.GetSemanticModel(tree);
                var path = file.Display.Replace('\\', '/');
                int Line(SyntaxNode node) => node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                foreach (var node in tree.GetRoot().DescendantNodes())
                {
                    switch (node)
                    {
                        case ClassDeclarationSyntax declaration when model.GetDeclaredSymbol(declaration) is INamedTypeSymbol type && Factory(type.BaseType) is { } kind:
                            hosts.Add(new TestHost(test.Name, path, Line(declaration), type.Name, kind));
                            break;
                        case BaseObjectCreationExpressionSyntax creation when model.GetSymbolInfo(creation).Symbol is IMethodSymbol { ContainingType: var type } && Factory(type) is { } kind
                                && !(type.Name == "TestServer" && creation.FirstAncestorOrSelf<ClassDeclarationSyntax>() is { } owner && model.GetDeclaredSymbol(owner) is INamedTypeSymbol ownerType && Factory(ownerType.BaseType) is not null):
                            hosts.Add(new TestHost(test.Name, path, Line(creation), type.Name, kind));
                            break;
                        // A host's Startup: of a program, or named so — not any Configure of the solution's (an IEntityTypeConfiguration's was one).
                        case InvocationExpressionSyntax invocation when model.GetSymbolInfo(invocation).Symbol is IMethodSymbol { Name: "ConfigureServices" or "Configure" } method
                                && solution.Contains(method.ContainingAssembly?.Name ?? "") && !ImplementsInterface(method)
                                && (programs.Contains(method.ContainingAssembly?.Name ?? "") || method.ContainingType.Name.EndsWith("Startup", StringComparison.Ordinal)):
                            hosts.Add(new TestHost(test.Name, path, Line(invocation), method.ContainingType.Name, "startup"));
                            break;
                    }
                }
            }
        }

        return [.. hosts.DistinctBy(h => (h.Project, h.File, h.Kind, h.Name)).OrderBy(h => h.Project, StringComparer.Ordinal).ThenBy(h => h.File, StringComparer.Ordinal).ThenBy(h => h.Line)];

        static bool ImplementsInterface(IMethodSymbol method) =>
            method.ContainingType.AllInterfaces.SelectMany(i => i.GetMembers(method.Name)).Any(m => SymbolEqualityComparer.Default.Equals(method.ContainingType.FindImplementationForInterfaceMember(m), method.OriginalDefinition));

        static string? Factory(INamedTypeSymbol? type)
        {
            for (var t = type; t is not null; t = t.BaseType)
            {
                switch (t.Name)
                {
                    case "ModularWebApplicationFactory":
                        return null;
                    case "WebApplicationFactory":
                        return "factory";
                    case "TestServer":
                        return "server";
                }
            }

            return null;
        }
    }

    /// <summary>A nameof of a namespace in a project: where, the expression, and the name it gives.</summary>
    internal sealed record NamespaceNameof(string Project, string File, int Line, string Text, string Value);

    /// <summary>The nameof expressions of a project whose argument is a namespace (MyWarehouse's nameof(MyWarehouse)).</summary>
    public static List<NamespaceNameof> NamespaceNameofs(Analysis analysis, string project)
    {
        var found = new List<NamespaceNameof>();
        if (analysis.Sources.FirstOrDefault(s => s.Name == project) is not { } source)
        {
            return found;
        }

        foreach (var (tree, file) in source.Files.Where(f => !f.Value.Generated))
        {
            var model = source.Compilation.GetSemanticModel(tree);
            foreach (var invocation in tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (invocation.Expression is IdentifierNameSyntax { Identifier.ValueText: "nameof" } && invocation.ArgumentList.Arguments is [{ Expression: var argument }]
                    && model.GetSymbolInfo(argument).Symbol is INamespaceSymbol space)
                {
                    found.Add(new NamespaceNameof(project, file.Display.Replace('\\', '/'), invocation.GetLocation().GetLineSpan().StartLinePosition.Line + 1, invocation.ToString(), space.Name));
                }
            }
        }

        return found;
    }

    /// <summary>For each test project, the graph ids of the solution's types its code names (fitnet: nine test projects were listed for one that names the moved types).</summary>
    public static Dictionary<string, HashSet<string>> NamedByTests(Analysis analysis)
    {
        var solution = analysis.Sources.Select(s => s.AssemblyName).ToHashSet(StringComparer.Ordinal);
        var named = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var test in analysis.TestSources)
        {
            var ids = named[test.Name] = new HashSet<string>(StringComparer.Ordinal);
            foreach (var tree in test.Files.Where(f => !f.Value.Generated).Select(f => f.Key))
            {
                var model = test.Compilation.GetSemanticModel(tree);
                foreach (var name in tree.GetRoot().DescendantNodes().OfType<SimpleNameSyntax>())
                {
                    var info = model.GetSymbolInfo(name);
                    var type = (info.Symbol ?? info.CandidateSymbols.FirstOrDefault()) switch
                    {
                        INamedTypeSymbol t => t,
                        IMethodSymbol { ReducedFrom: { } m } => m.ContainingType,
                        ISymbol { ContainingType: { } t } => t,
                        _ => null,
                    };
                    for (var outer = type?.OriginalDefinition; outer is not null; outer = outer.ContainingType)
                    {
                        if (outer.ContainingType is null && solution.Contains(outer.ContainingAssembly?.Name ?? ""))
                        {
                            ids.Add(CodeFacts.Id(outer));
                        }
                    }
                }
            }
        }

        return named;
    }

    /// <summary>
    /// The extension methods a program calls through a namespace it imports: (namespace, name). A module's extension of such a
    /// name in such a namespace is a candidate of the call, and the compiler counts the module as used — MOD0004 (defect 5).
    /// </summary>
    public static HashSet<(string Namespace, string Name)> ImportedCalls(Analysis analysis, string program)
    {
        var calls = new HashSet<(string, string)>();
        if (analysis.Sources.FirstOrDefault(s => s.Name == program) is not { } project)
        {
            return calls;
        }

        var imported = new HashSet<string>(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tree in project.Files.Keys)
        {
            var root = tree.GetRoot();
            foreach (var directive in root.DescendantNodes().OfType<UsingDirectiveSyntax>().Where(u => u.Alias is null && u.StaticKeyword.ValueText.Length == 0 && u.Name is not null))
            {
                imported.Add(directive.Name!.ToString());
            }

            if (project.Files[tree].Generated)
            {
                continue;
            }

            var model = project.Compilation.GetSemanticModel(tree);
            foreach (var invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (invocation.Expression is MemberAccessExpressionSyntax member && model.GetSymbolInfo(invocation).Symbol is IMethodSymbol { ReducedFrom: not null })
                {
                    names.Add(member.Name.Identifier.ValueText);
                }
            }
        }

        foreach (var space in imported)
        {
            foreach (var name in names)
            {
                calls.Add((space, name));
            }
        }

        return calls;
    }
}
