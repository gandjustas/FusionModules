using System.Text.RegularExpressions;
using FusionModules.Analyzers;
using FusionModules.Tool.Probe;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FusionModules.Tool;

/// <summary>
/// Part of <see cref="Joiner"/>: a registration of a service's program that names the service's own
/// code — its extension method (run-aspnetcore's AddApiServices), its types (eShop's
/// AddIdentity&lt;ApplicationUser, …&gt;) — goes into the module's ConfigureServices, where that code is
/// in reach; the host's program does not see a module's internals. convert leaves it in the program
/// ("stays") and says join moves it; join moves it, and a line says so. One that uses a local of the
/// program stays a problem at its place, with the locals named.
/// </summary>
internal sealed partial class Joiner
{
    /// <summary>The names a service's own code declares: its types and its extension methods.</summary>
    private HashSet<string> OwnNames(string directory)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in SourceTree.Files(directory, "*.cs").Where(file => !string.Equals(Path.GetFileName(file), "Program.cs", StringComparison.OrdinalIgnoreCase)))
        {
            names.UnionWith(Code.NamesOf(file));
        }

        names.Remove("Program");
        return names;
    }

    /// <summary>
    /// A statement with each local of the program that only names a member of its builder — progcoder's
    /// `var cfg = builder.Configuration;` — written as that member: moved into the module, `cfg` was
    /// "does not exist in the current context", and two programs' AddX(cfg) and
    /// AddX(builder.Configuration) were "other arguments". A local assigned again is not such a name.
    /// </summary>
    private static StatementSyntax WithBuilderMembers(StatementSyntax statement, ProgramParts parts)
    {
        var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var variable in parts.Kept.OfType<LocalDeclarationStatementSyntax>().SelectMany(declaration => declaration.Declaration.Variables))
        {
            if (variable.Initializer?.Value is MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax receiver, Name: IdentifierNameSyntax } member &&
                receiver.Identifier.ValueText == parts.Builder)
            {
                aliases[variable.Identifier.ValueText] = member.ToString();
            }
        }

        foreach (var assigned in parts.Kept.SelectMany(kept => kept.DescendantNodes().OfType<AssignmentExpressionSyntax>()).Select(assignment => assignment.Left).OfType<IdentifierNameSyntax>())
        {
            aliases.Remove(assigned.Identifier.ValueText);
        }

        var uses = statement.DescendantNodes().OfType<IdentifierNameSyntax>()
            .Where(name => aliases.ContainsKey(name.Identifier.ValueText) &&
                           !(name.Parent is MemberAccessExpressionSyntax access && access.Name == name) && name.Parent is not NameColonSyntax)
            .ToList();
        return uses.Count == 0
            ? statement
            : statement.ReplaceNodes(uses, (use, _) => SyntaxFactory.ParseExpression(aliases[use.Identifier.ValueText]).WithTriviaFrom(use));
    }

    /// <summary>Whether a registration names the service's own code, and uses no local of the program but the builder.</summary>
    private static bool IntoModule(StatementSyntax statement, ProgramParts parts, HashSet<string> own)
    {
        var identifiers = statement.DescendantTokens().Where(token => token.IsKind(SyntaxKind.IdentifierToken)).Select(token => token.ValueText).ToHashSet(StringComparer.Ordinal);
        var locals = Declared(parts.Kept).ToHashSet(StringComparer.Ordinal);
        return identifiers.Overlaps(own) && !identifiers.Overlaps(locals) && !identifiers.Contains(parts.App);
    }

    /// <summary>
    /// A statement as it builds in the module, whose builder is an IHostApplicationBuilder: its environment, passed for an
    /// IWebHostEnvironment, is cast — it is one —; its configuration, passed to a method of the solution's for a ConfigurationManager,
    /// is an IConfigurationManager, and that is what the method takes from now on (eShopOnWeb's AddDatabaseContexts(builder.Environment,
    /// builder.Configuration): "cannot convert", at five places). A body that needs the class does not build, and join says so.
    /// </summary>
    private StatementSyntax AsTheModuleHasIt(StatementSyntax statement, string builder, IReadOnlyList<string> reach)
    {
        var casts = new HashSet<ExpressionSyntax>();
        var types = new Dictionary<string, SortedDictionary<int, TypeSyntax>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (argument, parameter, method) in Passed(statement, reach))
        {
            if (argument is not MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: var receiver }, Name.Identifier.ValueText: var member } || receiver != builder)
            {
                continue;
            }

            switch (member, ExtensionMethod.Bare(parameter.Type))
            {
                case ("Environment", "IWebHostEnvironment"):
                    casts.Add(argument);
                    break;
                case ("Configuration", "ConfigurationManager"):
                    TakesTheInterface(method, parameter, reach, types);
                    break;
            }
        }

        foreach (var (file, places) in types)
        {
            var text = Files.ReadAllText(file);
            foreach (var type in places.Values.Reverse())
            {
                text = text.Insert(type.Span.End - (type is NullableTypeSyntax ? 1 : 0) - "ConfigurationManager".Length, "I");
            }

            Files.Write(file, text);
            report.Steps.Add($"{Relative(file)}: {(places.Count == 1 ? "a parameter that was a ConfigurationManager is" : "parameters that were a ConfigurationManager are")} an IConfigurationManager, what a module's builder has");
        }

        return casts.Count == 0
            ? statement
            : statement.ReplaceNodes(casts, (argument, _) => SyntaxFactory.ParseExpression($"(Microsoft.AspNetCore.Hosting.IWebHostEnvironment){argument.WithoutTrivia()}").WithTriviaFrom(argument));
    }

    /// <summary>A ConfigurationManager parameter to be written as the interface, with those its method hands it on to.</summary>
    private void TakesTheInterface(ExtensionMethod method, ParameterSyntax parameter, IReadOnlyList<string> reach, Dictionary<string, SortedDictionary<int, TypeSyntax>> types)
    {
        if (!(types.TryGetValue(method.File, out var places) ? places : types[method.File] = []).TryAdd(parameter.Type!.SpanStart, parameter.Type))
        {
            return;
        }

        foreach (var (argument, next, called) in Passed((SyntaxNode?)method.Method.Body ?? method.Method.ExpressionBody, reach))
        {
            if (argument is IdentifierNameSyntax name && name.Identifier.ValueText == parameter.Identifier.ValueText && ExtensionMethod.Bare(next.Type) == "ConfigurationManager")
            {
                TakesTheInterface(called, next, reach, types);
            }
        }
    }

    /// <summary>What the calls of the solution's own extension methods below a node pass: each argument with the parameter it is for.</summary>
    private IEnumerable<(ExpressionSyntax Argument, ParameterSyntax Parameter, ExtensionMethod Method)> Passed(SyntaxNode? node, IReadOnlyList<string> reach)
    {
        foreach (var call in node?.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>() ?? [])
        {
            if (call.Expression is not MemberAccessExpressionSyntax access)
            {
                continue;
            }

            var arguments = call.ArgumentList.Arguments;
            foreach (var method in Code.Reached(access.Name.Identifier.ValueText, reach).Where(method => arguments.Count <= method.MostArguments))
            {
                for (var index = 0; index < arguments.Count; index++)
                {
                    var parameter = arguments[index].NameColon is { Name.Identifier.ValueText: var named }
                        ? method.Parameters.FirstOrDefault(candidate => candidate.Identifier.ValueText == named)
                        : method.Parameters.ElementAtOrDefault(index);
                    if (parameter is not null)
                    {
                        yield return (arguments[index].Expression, parameter, method);
                    }
                }
            }
        }
    }

    /// <summary>
    /// The service's own method a statement calls on the builder's configuration: it adds a source, and the module's configuration takes
    /// none — the host's is built by then (eShopOnWeb's builder.Configuration.AddConfigurationFile("appsettings.test.json")).
    /// </summary>
    private static string? AddsSource(StatementSyntax statement, string builder) =>
        statement is ExpressionStatementSyntax { Expression: InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: var called, Expression: MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax receiver, Name.Identifier.ValueText: "Configuration" } } } } &&
        receiver.Identifier.ValueText == builder
            ? called
            : null;

    /// <summary>
    /// A package's client that one service's code uses — eShop's builder.AddRedisClient("redis"), whose IConnectionMultiplexer only the basket's
    /// repository takes: its module's, as written by hand. In the host's program every host connected to the basket's Redis, with the
    /// basket's module or without it. The probe says what the statement registers: the types of a library, none of the framework's that
    /// shape the application, none of the solution's. Where another program, another module or the host's own code makes the same call, or
    /// registers of the library by another, it is the host's; so it is where the inventory has no facts for the statement.
    /// </summary>
    private bool ClientOfTheModule(HostMove move, ServiceMove service, StatementSyntax written, string? name, string origin, string into)
    {
        if (name is null || ProgramConversion.IsApplicationWide(name) || service.Facts?.Of(written) is not { } facts || Library(facts) is not { } libraries || Own(written, service.Parts, move.Own, origin))
        {
            return false;
        }

        // builder.AddX(…) or builder.Services.AddX(…), and nothing chained: what a chain goes on to configure is not read.
        var statement = WithBuilderMembers(written, service.Parts);
        if (statement is not ExpressionStatementSyntax { Expression: InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Expression: var receiver } } } ||
            receiver.ToString() is var on && on != service.Parts.Builder && on != $"{service.Parts.Builder}.Services")
        {
            return false;
        }

        var locals = Declared(service.Parts.Kept).Append(service.Parts.App).ToHashSet(StringComparer.Ordinal);
        if (statement.DescendantTokens().Any(token => token.IsKind(SyntaxKind.IdentifierToken) && locals.Contains(token.ValueText)) || SourceAddedBefore(service, origin))
        {
            return false;
        }

        // Each service ran alone, so one whose program never made the call does not wait for what it registers. The programs moved
        // already are gone from the overlay: as they were read.
        var others = move.Modules.Concat(joining).Where(module => module.Project.Path != service.Project.Path).DistinctBy(module => module.Project.Path, StringComparer.OrdinalIgnoreCase)
            .Select(module => (module.Host.Runtime, Reach: FullPaths(ProjectReferences.Reach(Path.Combine(root, module.Project.Path))))).ToList();
        var hosts = FullPaths(move.HostWithoutModules);
        var shared = others.SelectMany(other => other.Reach).Concat(hosts).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var call = new Regex($@"\.\s*{Regex.Escape(name)}\s*[<(]");
        var program = Path.GetFullPath(service.File);
        if (Sources(shared).Concat(programTexts.Where(read => !string.Equals(read.Key, program, StringComparison.OrdinalIgnoreCase)).Select(read => read.Value)).Any(call.IsMatch))
        {
            return false;
        }

        // What another service registers of the library by another call (AddRedisOutputCache beside AddRedisClient) is the last one's in
        // one host: in the host's program they keep their order. Where no probe says, and in the host, a name of the library is enough.
        bool Shared(string library) => Sources(hosts).Any(Names(library).IsMatch) ||
            others.Any(other => other.Runtime?.FrameworkServices is { } theirs ? theirs.ContainsKey(library) : Sources(other.Reach).Any(Names(library).IsMatch));
        var its = Sources(FullPaths(service.Reach).Where(directory => !shared.Contains(directory)), program)
            .Append(string.Join('\n', GlobalUsings(Path.Combine(root, service.Project.Path)))).ToList();
        if (libraries.FirstOrDefault(library => its.Any(Names(library).IsMatch)) is not { } used || libraries.Any(Shared))
        {
            return false;
        }

        var text = Renamed(statement, service.Renames);
        var moved = new Moved(text, origin, Normalize(text), into);
        service.IntoModule.Add((statement, moved));
        service.Clients.Add(moved, used);
        return true;

        // `using Npgsql;`, `using static Npgsql.X;`, `Npgsql.NpgsqlDataSource`: a library's namespace is its assembly's name, or below it.
        static Regex Names(string library) => new($@"(?<![\w.]){Regex.Escape(library)}(?=\s*;|\.\w)");

        static List<string> FullPaths(IEnumerable<string> directories) => [.. directories.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase)];

        static IEnumerable<string> Sources(IEnumerable<string> directories, string? but = null) =>
            directories.SelectMany(directory => SourceTree.Files(directory).Concat(SourceTree.Files(directory, "*.razor"))).Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(file => Files.Exists(file) && !string.Equals(Path.GetFullPath(file), but, StringComparison.OrdinalIgnoreCase)).Select(Files.ReadAllText);
    }

    /// <summary>
    /// The libraries whose types a statement registers, as its probe saw; null where it does more: registers or removes what is the
    /// application's — ASP.NET Core's, logging's —, or the solution's own types, or adds middleware or endpoints.
    /// </summary>
    private static List<string>? Library(ProbeStatement facts)
    {
        if (facts.FrameworkServices is not { Count: > 0 } registered || facts.Application is { Count: > 0 } || facts.Removed is > 0 || facts.Middleware is { Count: > 0 } || facts.Endpoints is { Count: > 0 } ||
            registered.Keys.Any(assembly => assembly.StartsWith("Microsoft.AspNetCore.", StringComparison.OrdinalIgnoreCase) || assembly.StartsWith("Microsoft.Extensions.Logging", StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        var libraries = registered.Keys.Where(assembly => !assembly.StartsWith("Microsoft.Extensions.", StringComparison.OrdinalIgnoreCase) &&
                !assembly.StartsWith("System.", StringComparison.OrdinalIgnoreCase) && !assembly.StartsWith("OpenTelemetry", StringComparison.OrdinalIgnoreCase) && assembly is not ("netstandard" or "mscorlib")).ToList();
        return libraries.Count > 0 ? libraries : null;
    }

    /// <summary>
    /// Whether the program adds a source to its configuration before the statement: a client reads its connection string as it is
    /// registered, and the module registers before the host's program adds anything.
    /// </summary>
    private bool SourceAddedBefore(ServiceMove service, string origin)
    {
        var line = int.Parse(origin[(origin.LastIndexOf(':') + 1)..], System.Globalization.CultureInfo.InvariantCulture);
        List<(string Text, string Origin)> before = [.. service.Parts.Before.Concat(service.Parts.Registrations).Where(statement => statement.Line() < line).Select(statement => (statement.ToString(), origin))];
        return before.Concat(OwnBodies(before, deep: true)).Any(item => SourceAdded().IsMatch(item.Text));
    }

    [GeneratedRegex(@"\b[Cc]onfiguration\w*\s*\.\s*(Add\w+|Sources)\b|\bConfigureAppConfiguration\b|\bIConfigurationBuilder\b")]
    private static partial Regex SourceAdded();

    /// <summary>The statements of the module's ConfigureServices(IHostApplicationBuilder builder), each with its line; none where it has none.</summary>
    private static (string File, List<(string Text, int Line)> Statements) ModuleRegistrations(string directory)
    {
        if (ModuleClass.Below(directory).FirstOrDefault() is not { File: { } file, Class: { } module })
        {
            return (string.Empty, []);
        }

        var target = module.Members.OfType<MethodDeclarationSyntax>().FirstOrDefault(method => method.Identifier.ValueText == "ConfigureServices" &&
                method.ParameterList.Parameters is [{ Type: { } type }] && type.ToString().EndsWith("IHostApplicationBuilder", StringComparison.Ordinal) && method.Body is not null);
        return (file, target is null ? [] : [.. target.Body!.Statements.Select(statement => (statement.ToString(), statement.Line()))]);
    }

    /// <summary>
    /// The statements into the module's ConfigureServices(IHostApplicationBuilder builder) — or another
    /// of its methods of one parameter, ConfigureRouting(IApplicationBuilder app) — in the overlay: at the
    /// end of the method, or in a new override. False where the module has none of that shape to add to
    /// (another overload of its own): the statements go to the host as before.
    /// </summary>
    private static bool AddToModule(string directory, string builder, List<StatementSyntax> statements, IReadOnlyList<UsingDirectiveSyntax> usings,
        string method = "ConfigureServices", string parameterType = "IHostApplicationBuilder", string parameterName = "builder")
    {
        if (ModuleClass.Below(directory).FirstOrDefault() is not { File: { } file, Class: { } module })
        {
            return false;
        }

        var unit = (CompilationUnitSyntax)module.SyntaxTree.GetRoot();
        var text = unit.ToFullString();

        var methods = module.Members.OfType<MethodDeclarationSyntax>().Where(declared => declared.Identifier.ValueText == method).ToList();
        var target = methods.FirstOrDefault(declared => declared.ParameterList.Parameters is [{ Type: { } type }] && type.ToString().EndsWith(parameterType, StringComparison.Ordinal) && declared.Body is not null);
        if (target is null && methods.Count > 0)
        {
            return false;
        }

        var newLine = Markers.NewLineOf(text);
        var parameter = target?.ParameterList.Parameters[0].Identifier.ValueText ?? parameterName;
        var renames = new Dictionary<string, string>(StringComparer.Ordinal) { [builder] = parameter };
        // Every line at the method's level, as it stood under the statement's first (simple-store:
        // only the first line moved — AddMassTransit<ICartBus>'s lambda stayed at four spaces, its "});" too).
        string Indented(StatementSyntax statement)
        {
            var column = statement.SyntaxTree is { } tree && statement.Span.Length > 0 && tree.Length >= statement.Span.End ? statement.GetLocation().GetLineSpan().StartLinePosition.Character : 0;
            var lines = Renamed(statement, renames).Trim().ReplaceLineEndings("\n").Split('\n');
            return string.Join(newLine, lines.Select((line, index) =>
                index == 0 ? "        " + line
                : line.Trim().Length == 0 ? string.Empty
                : "        " + (line.Length - line.TrimStart().Length >= column ? line[column..] : line.TrimStart())));
        }

        var body = string.Concat(statements.Select(statement => Indented(statement) + newLine));
        // At the start of the closing brace's line: the statements before it, the brace as it was.
        int LineOf(int position) => text.LastIndexOf('\n', Math.Max(0, position - 1)) + 1;
        text = target is not null
            ? text.Insert(LineOf(target.Body!.CloseBraceToken.SpanStart), (target.Body.Statements.Count > 0 ? newLine : string.Empty) + body)
            : text.Insert(LineOf(module.CloseBraceToken.SpanStart), $"{(module.Members.Count > 0 ? newLine : string.Empty)}    protected override void {method}({parameterType} {parameter}){newLine}    {{{newLine}{body}    }}{newLine}");

        // With what the program imported for them: simple-store's AddMassTransit, eShop's IFileProvider
        // and arcade's IOptions<> came without their usings, and join's own build refused them.
        var present = unit.Usings.Select(directive => directive.ToString().Trim()).ToHashSet(StringComparer.Ordinal);
        var missing = usings.Select(directive => directive.ToString().Trim())
            .Where(directive => !present.Contains(directive) && !directive.StartsWith("global ", StringComparison.Ordinal)).Distinct(StringComparer.Ordinal).ToList();
        if (missing.Count > 0)
        {
            var at = unit.Usings.Count > 0 ? unit.Usings.Last().FullSpan.End : 0;
            text = text.Insert(at, string.Concat(missing.Select(directive => directive + newLine)) + (unit.Usings.Count > 0 ? string.Empty : newLine));
        }

        Files.Write(file, text);
        return true;
    }
}
