using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FusionModules.Tool;

/// <summary>
/// Shared code made for one value per process — mgms' AddFairRounds(game): FairGame, the seed
/// protector's purpose, Data Protection's application name, IGameHealthChecker, each a singleton of
/// the caller's game, read by the shared code itself. Keyed by module it cannot be without rewriting
/// that code (round 4, 2.6); one finding names every call and every such registration instead.
/// </summary>
internal static partial class PerProcessValues
{
    /// <summary>Registrations one per process holds: a singleton, or the application's name.</summary>
    private static readonly HashSet<string> Registering = new(StringComparer.Ordinal)
    {
        "AddSingleton", "TryAddSingleton", "SetApplicationName",
    };

    /// <summary>
    /// Whether the code of the project declaring <paramref name="declaration"/> reads the type itself
    /// — a parameter of it, GetRequiredService&lt;T&gt; — besides registering it: then a key by module
    /// is the shared code's rewrite, not the module's.
    /// </summary>
    public static CardPlace? ReadByTheSharedCode(string root, CardPlace declaration, string shortName, Func<string, string> relative)
    {
        var project = ProjectDirectory(Path.Combine(root, declaration.File));
        if (project is null)
        {
            return null;
        }

        var reading = new Regex($@"\bGet(Required)?Service\s*<\s*([\w.]+\.)?{Regex.Escape(shortName)}\s*>|[(,]\s*([\w.]+\.)?{Regex.Escape(shortName)}\s+\w+\s*[,)=]");
        foreach (var file in SourceTree.Files(project, "*.cs"))
        {
            var lines = Files.ReadAllLines(file);
            for (var index = 0; index < lines.Length; index++)
            {
                if (reading.IsMatch(lines[index]) && !(relative(file) == declaration.File && index + 1 == declaration.Line))
                {
                    return new CardPlace { File = relative(file), Line = index + 1, Quote = lines[index].Trim() };
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Every call of <paramref name="method"/>, and of each other method of the solution's that its
    /// callers call with values of their own, with the registrations those values make — in the
    /// method and the methods it passes them to (AddFairRounds → AddFairSeedProtection's
    /// IDataProtector, SetApplicationName; AddGameHealthChecker("dice")'s IGameHealthChecker).
    /// </summary>
    public static (List<CardPlace> Calls, List<CardPlace> Registrations, List<string> Methods) Places(IReadOnlyList<string> sources, string method, Func<string, string> relative)
    {
        var projects = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string ProjectOf(string file) => projects.TryGetValue(file, out var known) ? known : projects[file] = ProjectDirectory(file) ?? file;

        // mgms 9 (round 7, 3.4): "38 call(s)" with fair.Testing's FairPostgresFixture — a library of tests, TUnit.Core and
        // Testcontainers, not named "Tests" — and admin.IntegrationTests' fixture among the singletons: test code makes no
        // singleton of a process, its calls and its registrations alike.
        var tests = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var trees = sources.Where(file => !(tests.TryGetValue(ProjectOf(file), out var known) ? known : tests[ProjectOf(file)] = TestCode(ProjectOf(file))))
            .Select(file => (File: file, Root: CSharpSyntaxTree.ParseText(Files.ReadAllText(file), path: file).GetCompilationUnitRoot())).ToList();
        var declared = trees.SelectMany(tree => tree.Root.DescendantNodes().OfType<MethodDeclarationSyntax>().Select(declaration => (tree.File, Declaration: declaration)))
            .GroupBy(item => item.Declaration.Identifier.ValueText, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
        var calls = trees.SelectMany(tree => tree.Root.DescendantNodes().OfType<InvocationExpressionSyntax>().Select(call => (tree.File, Call: call)))
            .Where(item => Name(item.Call) is { } name && declared.ContainsKey(name))
            .ToList();

        var registrations = new List<CardPlace>();
        var methods = new List<string> { method };
        var callPlaces = new List<CardPlace>();

        var callers = calls.Where(item => Name(item.Call) == method).Select(item => ProjectOf(item.File)).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // A call of a method its own project declares is that method's, not the shared one of the name — mgms' mines autotest,
        // MinesRoundEngine.Reveal(state, index), was counted with FairRoundService's Reveal (round 7, 3.4).
        bool Own((string File, InvocationExpressionSyntax Call) item) =>
            declared.TryGetValue(Name(item.Call)!, out var all) && all.Any(declaration => string.Equals(ProjectOf(declaration.File), ProjectOf(item.File), StringComparison.OrdinalIgnoreCase));

        // The method itself: each parameter its callers give.
        Collect(method, null);

        // Other methods of the solution's that the method's callers call with a value each its own —
        // a literal or a constant differing between callers — where that value makes such a registration.
        // By project: a service's call of the method is in its module, its other calls in its program.
        foreach (var group in calls.Where(item => Name(item.Call) != method && callers.Contains(ProjectOf(item.File)) && !Own(item)).GroupBy(item => Name(item.Call)!, StringComparer.Ordinal))
        {
            var differing = new HashSet<int>();
            if (group.Select(item => ProjectOf(item.File)).Distinct(StringComparer.OrdinalIgnoreCase).Count() < 2)
            {
                continue;
            }

            var arity = group.Max(item => item.Call.ArgumentList.Arguments.Count);
            for (var position = 0; position < arity; position++)
            {
                var values = group.Select(item => item.Call.ArgumentList.Arguments.ElementAtOrDefault(position)?.Expression)
                    .Where(expression => expression is LiteralExpressionSyntax or MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax })
                    .Select(expression => expression!.ToString()).Distinct(StringComparer.Ordinal).Count();
                if (values > 1)
                {
                    differing.Add(position);
                }
            }

            if (differing.Count > 0)
            {
                Collect(group.Key, differing);
            }
        }

        return ([.. callPlaces.DistinctBy(place => $"{place.File}:{place.Line}", StringComparer.Ordinal)],
                [.. registrations.DistinctBy(place => $"{place.File}:{place.Line}", StringComparer.Ordinal)],
                methods);

        void Collect(string name, HashSet<int>? positions)
        {
            if (!declared.TryGetValue(name, out var declarations))
            {
                return;
            }

            var found = new List<CardPlace>();
            foreach (var (file, declaration) in declarations.Where(item => positions is null || !callers.Contains(ProjectOf(item.File))))
            {
                var parameters = declaration.ParameterList.Parameters
                    .Select((parameter, index) => (parameter, index: index - (declaration.ParameterList.Parameters[0].Modifiers.Any(SyntaxKind.ThisKeyword) ? 1 : 0)))
                    .Where(item => !item.parameter.Modifiers.Any(SyntaxKind.ThisKeyword) && (positions is null || positions.Contains(item.index)))
                    .Select(item => item.parameter.Identifier.ValueText).ToHashSet(StringComparer.Ordinal);
                Registrations(file, declaration, parameters, found, new HashSet<string>(StringComparer.Ordinal), 0);
            }

            if (found.Count == 0 && positions is not null)
            {
                return;
            }

            if (positions is not null)
            {
                methods.Add(name);
            }

            // mgms 8 (rounds 5 and 6, 3.1): "159 call(s)", ~120 of them MoveAsync and Reveal in tests and in projects
            // that call no AddFairRounds — a test's call makes no singleton of a process, and another method's
            // calls count only in the projects that call the method.
            registrations.AddRange(found);
            callPlaces.AddRange(calls.Where(item => Name(item.Call) == name && !item.Call.Ancestors().OfType<MethodDeclarationSyntax>().Any(enclosing => enclosing.Identifier.ValueText == name) &&
                                                    (positions is null || callers.Contains(ProjectOf(item.File)) && !Own(item)))
                .Select(item => Place(item.File, item.Call, relative)));
        }

        void Registrations(string file, MethodDeclarationSyntax declaration, HashSet<string> carrying, List<CardPlace> found, HashSet<string> visited, int depth)
        {
            if (carrying.Count == 0 || depth > 4 || !visited.Add($"{file}:{declaration.SpanStart}"))
            {
                return;
            }

            foreach (var call in ((SyntaxNode?)declaration.Body ?? declaration.ExpressionBody)?.DescendantNodes().OfType<InvocationExpressionSyntax>() ?? [])
            {
                var name = Name(call);
                var carried = call.ArgumentList.Arguments.Select((argument, index) => (argument, index))
                    .Where(item => item.argument.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>().Any(identifier => carrying.Contains(identifier.Identifier.ValueText)))
                    .ToList();
                if (name is null || carried.Count == 0)
                {
                    continue;
                }

                if (Registering.Contains(name))
                {
                    found.Add(Place(file, call, relative));
                    continue;
                }

                // A method of the solution's the value goes on to: its parameters at those positions carry it.
                foreach (var (calledFile, called) in declared.GetValueOrDefault(name) ?? [])
                {
                    var offset = called.ParameterList.Parameters.FirstOrDefault()?.Modifiers.Any(SyntaxKind.ThisKeyword) == true && call.Expression is MemberAccessExpressionSyntax ? 1 : 0;
                    var next = carried.Select(item => item.argument.NameColon?.Name.Identifier.ValueText ??
                                                      called.ParameterList.Parameters.ElementAtOrDefault(item.index + offset)?.Identifier.ValueText)
                        .OfType<string>().ToHashSet(StringComparer.Ordinal);
                    Registrations(calledFile, called, next, found, visited, depth + 1);
                }
            }
        }
    }

    /// <summary>The name of what each caller gives, as the registering method calls it: the first of its parameters the registration's line reads ("game").</summary>
    public static string? Value(string root, CardPlace registration)
    {
        var file = Path.Combine(root, registration.File);
        if (!Files.Exists(file))
        {
            return null;
        }

        var tree = CSharpSyntaxTree.ParseText(Files.ReadAllText(file)).GetCompilationUnitRoot();
        var call = tree.DescendantNodes().OfType<InvocationExpressionSyntax>()
            .FirstOrDefault(invocation => invocation.GetLocation().GetLineSpan().StartLinePosition.Line + 1 == registration.Line);
        var parameters = call?.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault()?.ParameterList.Parameters
            .Where(parameter => !parameter.Modifiers.Any(SyntaxKind.ThisKeyword)).Select(parameter => parameter.Identifier.ValueText).ToList();
        return call is null || parameters is null ? null
            : call.ArgumentList.DescendantNodes().OfType<IdentifierNameSyntax>().Select(identifier => identifier.Identifier.ValueText).FirstOrDefault(parameters.Contains);
    }

    private static string? Name(InvocationExpressionSyntax call) => call.Expression switch
    {
        MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
        IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
        GenericNameSyntax generic => generic.Identifier.ValueText,
        _ => null,
    };

    private static CardPlace Place(string file, SyntaxNode node, Func<string, string> relative)
    {
        var line = node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
        return new CardPlace { File = relative(file), Line = line, Quote = Files.ReadAllLines(file).ElementAtOrDefault(line - 1)?.Trim() ?? string.Empty };
    }

    /// <summary>
    /// A project of tests or of their support: one named as tests' (X.Tests, fair.Testing), one marked IsTestProject, or one
    /// that references a test framework or Testcontainers.
    /// </summary>
    private static bool TestCode(string project)
    {
        if (TestName().IsMatch(Path.GetFileName(project)))
        {
            return true;
        }

        return Directory.Exists(project) && Directory.EnumerateFiles(project, "*.csproj").Any(csproj =>
            Files.ReadAllText(csproj) is var text && (TestName().IsMatch(Path.GetFileNameWithoutExtension(csproj)) || TestReference().IsMatch(text)));
    }

    [GeneratedRegex(@"[.\-](?:Tests?|Testing|IntegrationTests|UnitTests|FunctionalTests)$", RegexOptions.IgnoreCase)]
    private static partial Regex TestName();

    [GeneratedRegex(@"<IsTestProject>\s*true\s*</IsTestProject>|Include=""(?:Microsoft\.NET\.Test\.Sdk|xunit|NUnit|MSTest|TUnit|Testcontainers)\b|Sdk=""MSTest\.Sdk", RegexOptions.IgnoreCase)]
    private static partial Regex TestReference();

    private static string? ProjectDirectory(string file)
    {
        for (var directory = Path.GetDirectoryName(file); directory is not null; directory = Path.GetDirectoryName(directory))
        {
            if (Directory.Exists(directory) && Directory.EnumerateFiles(directory, "*.csproj").Any())
            {
                return directory;
            }
        }

        return null;
    }
}
