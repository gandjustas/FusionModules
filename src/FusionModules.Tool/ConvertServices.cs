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

/// <summary>Part of <see cref="Converter"/>: convert, each service: its program as a module, the statements it keeps and why, its own edits of the service's code.</summary>
internal sealed partial class Converter
{
    /// <summary>One service's project converted in the solution held in memory, or why it was not taken.</summary>
    private static async Task<Solution> ConvertProjectAsync(Solution solution, ProjectInfo info, InventoryDocument before, ServiceConversion conversion, CancellationToken cancellationToken)
    {
        if (!Frameworks.CanBeModule(info.TargetFrameworks))
        {
            conversion.Outcome = "not taken";
            conversion.Reason = $"targets {string.Join(", ", info.TargetFrameworks)}: FusionModules needs net8.0 or later";
            return solution;
        }

        var full = System.IO.Path.GetFullPath(System.IO.Path.Combine(before.Root, info.Path));
        var project = solution.Projects.FirstOrDefault(candidate => string.Equals(candidate.FilePath, full, StringComparison.OrdinalIgnoreCase));
        if (project is null || await project.GetCompilationAsync(cancellationToken) is not { } compilation)
        {
            conversion.Outcome = "not taken";
            conversion.Reason = "MSBuild did not load the project";
            return solution;
        }

        if (compilation.GetTypeByMetadataName("FusionModules.ModuleBase") is null)
        {
            conversion.Outcome = "not taken";
            conversion.Reason = "the project does not reference FusionModules";
            return solution;
        }

        // What this service's conversion edited, wherever: its own Application project's methods too.
        var unconverted = solution;
        var host = before.Hosts.FirstOrDefault(candidate => candidate.Project == info.Path);
        var (_, ownProjects, _) = await ProgramToModule.OwnCodeAsync(project, compilation, cancellationToken);
        var own = new HashSet<string>(ownProjects.Select(id => solution.GetProject(id)!.AssemblyName).Append(project.AssemblyName), StringComparer.OrdinalIgnoreCase);
        var facts = Facts(host, own);
        conversion.FactsNote = facts is null ? host?.Runtime?.StatementsNote ?? (host?.Runtime?.Statements is null ? "the inventory did not take the statements" : null) : null;
        ProgramToModule.Facts.Value = facts is null ? null : facts.Decide;
        ProgramToModule.SolutionWide.Value = true;
        ProgramToModule.Stays.Value = conversion.KeptBack?.Services is { } staying && facts is not null ? node => facts.Registers(node, staying) is not null : null;
        try
        {
            if (conversion.KeptBack is not { Services: null })
            {
                (solution, project) = await DivideMixedIfsAsync(solution, project, before.Root, conversion, cancellationToken);
            }

            solution = await ConvertServiceAsync(solution, project, conversion, facts, cancellationToken);
        }
        finally
        {
            ProgramToModule.Facts.Value = null;
            ProgramToModule.Stays.Value = null;
            ProgramToModule.SolutionWide.Value = false;
        }

        if (conversion.Outcome == "converted")
        {
            solution = await AssemblyIdentityAsync(solution, project.Id, before.Root, conversion, cancellationToken);
        }

        if (conversion.Service is { } service && before.Collisions.HealthChecks.Where(collision => collision.Sites.Any(site => site.Service == service)).Select(collision => collision.Name).ToList() is { Count: > 0 } colliding)
        {
            solution = await NameHealthChecksAsync(solution, project.Id, ownProjects, colliding, service, before.Root, conversion, cancellationToken);
        }

        var changes = await ChangesAsync(unconverted, solution, cancellationToken);
        conversion.EditedFiles = [.. changes.Select(change => ProcessFacts.Relative(before.Root, change.Path))];

        // Where each statement the inventory saw stands in the files as convert writes them — the
        // program's, or the module's it moved into: the places the report gives, as a run over this
        // result reads them.
        if (conversion.Outcome == "converted" && facts is not null)
        {
            foreach (var (path, text) in changes.Where(change => change.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)))
            {
                var tree = CSharpSyntaxTree.ParseText(text, path: path, cancellationToken: cancellationToken);
                foreach (var statement in (await tree.GetRootAsync(cancellationToken)).DescendantNodes().OfType<StatementSyntax>()
                    .Where(statement => statement.Parent is GlobalStatementSyntax || statement.Parent is BlockSyntax { Parent: BaseMethodDeclarationSyntax }))
                {
                    if (facts.Of(statement) is { } seen)
                    {
                        conversion.StatementPlaces.TryAdd(seen.Id, (path, statement.Line()));
                    }
                }
            }
        }

        return solution;
    }

    private static bool IsService(ProjectInfo project) =>
        project.OutputType is "Exe" or "WinExe" && !project.IsTestProject && project.Kind is not "aspire-host";

    /// <summary>One program: the fix's plan and conversion, and what stays in it.</summary>
    private static async Task<Solution> ConvertServiceAsync(Solution solution, Project project, ServiceConversion conversion, ProgramFacts? facts, CancellationToken cancellationToken)
    {
        // convert reads every program of the project itself.
        var converted = false;
        foreach (var documentId in conversion.KeptBack is { Services: null } ? [] : project.DocumentIds)
        {
            var document = solution.GetDocument(documentId)!;
            if (await document.GetSyntaxRootAsync(cancellationToken) is not CompilationUnitSyntax root || !ProgramConversion.MightApply(root))
            {
                continue;
            }

            // More than once: a method of the service's that a mapping has left may be startup work and nothing else now, and moves whole
            // (booking-modular-monolith's UseFlightModules: the second run of convert moved what the first had made ready).
            var tries = 0;
            for (; tries < 4 && await ProgramToModule.PlanAsync(document, cancellationToken) is { } plan; tries++)
            {
                var next = await ProgramToModule.ConvertAsync(document, cancellationToken);
                if (tries > 0 && !next.GetChanges(solution).GetProjectChanges().Any())
                {
                    break;
                }

                conversion.Moved += plan.Count;
                conversion.StartupWork += plan.StartupWork.Count;
                var moved = plan.Registrations.Concat(plan.Mappings).Select(statement => statement.Node).ToList();
                foreach (var (node, name, ownCode) in plan.Facts.DistinctBy(fact => (fact.Node.SpanStart, fact.Name)))
                {
                    var place = $"{System.IO.Path.GetFileName(node.SyntaxTree.FilePath)}:{node.Line()}";
                    var went = moved.Any(statement => statement.Span.Contains(node.Span));
                    if (went || tries == 0)
                    {
                        conversion.DecidedByFacts.Add($"{name} at {place}: {(ownCode ? "added the service's own" : "added nothing of the service's own")}, {(went ? "moved" : "stays")}");
                    }
                }

                solution = next;
                document = solution.GetDocument(documentId)!;
            }

            if (tries == 0)
            {
                continue;
            }

            await ExplainAsync(document, conversion, facts, cancellationToken);
            converted = true;
        }

        if (!converted)
        {
            await ExplainAsync(project.Documents.FirstOrDefault(document => document.Name == "Program.cs"), conversion, facts, cancellationToken);
        }

        conversion.Outcome = conversion.Moved > 0 ? "converted" : "unchanged";
        if (conversion.Moved == 0)
        {
            conversion.Reason = conversion.KeptBack is null
                ? "nothing of the program's is the service's own to move, with the solution in view"
                : "with what convert moves it composes something else, so its program keeps it";

            // A module all the same, empty, with its hosting startup: join takes the services that are
            // modules — MultiShop's D1 and progcoder's 14 were not joined, and a class written by hand
            // lacked the attribute (MOD0003). One with a module class already stays as it is.
            if (solution.GetProject(project.Id) is { } current && await ModuleEditing.FindAsync(current, cancellationToken) is null)
            {
                solution = await ProgramToModule.EmptyModuleAsync(current, cancellationToken);
                conversion.Outcome = "converted";
                conversion.Reason += ": an empty module made, for join to take";
            }
        }

        return solution;
    }

    /// <summary>
    /// The project's assembly, named by the module from now on where the service's own code named it
    /// by its program or its entry point: <c>typeof(Program)</c> as an assembly marker — its
    /// <c>.Assembly</c>, an argument of an <c>…AssemblyContaining</c> — and
    /// <c>Assembly.GetEntryAssembly()</c>. The same assembly while the service runs alone; the
    /// service's, not the host's, once modules share a process. A test of the process itself —
    /// the entry assembly's name against another's, as eShop's <c>IsBuild()</c> asks whether
    /// GetDocument.Insider runs it — is not the service's identity and stays.
    /// </summary>
    private static async Task<Solution> AssemblyIdentityAsync(Solution solution, ProjectId projectId, string root, ServiceConversion conversion, CancellationToken cancellationToken)
    {
        var project = solution.GetProject(projectId)!;
        if (await project.GetCompilationAsync(cancellationToken) is not { } compilation ||
            compilation.GetTypeByMetadataName("FusionModules.ModuleBase") is not { } moduleBase ||
            compilation.GetEntryPoint(cancellationToken)?.ContainingType is not { } program)
        {
            return solution;
        }

        var module = compilation.GetSymbolsWithName(_ => true, SymbolFilter.Type, cancellationToken).OfType<INamedTypeSymbol>()
            .FirstOrDefault(type => !type.IsAbstract && SymbolEqualityComparer.Default.Equals(type.BaseType, moduleBase));
        if (module is null)
        {
            return solution;
        }

        var programFiles = program.DeclaringSyntaxReferences.Select(reference => reference.SyntaxTree.FilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var documentId in project.DocumentIds)
        {
            var document = solution.GetDocument(documentId)!;
            if (document.FilePath is null || programFiles.Contains(document.FilePath) ||
                await document.GetSyntaxRootAsync(cancellationToken) is not { } documentRoot ||
                await document.GetSemanticModelAsync(cancellationToken) is not { } model)
            {
                continue;
            }

            var name = model.LookupSymbols(documentRoot.SpanStart > 0 ? documentRoot.SpanStart : 0).Contains(module, SymbolEqualityComparer.Default) ||
                       model.LookupNamespacesAndTypes(DeepestPosition(documentRoot)).Contains(module, SymbolEqualityComparer.Default)
                ? module.Name
                : module.ToDisplayString();
            var replacements = new Dictionary<SyntaxNode, SyntaxNode>();
            foreach (var node in documentRoot.DescendantNodes())
            {
                var place = $"{ProcessFacts.Relative(root, document.FilePath)}:{node.Line()}";
                switch (node)
                {
                    case TypeOfExpressionSyntax typeOf when SymbolEqualityComparer.Default.Equals(model.GetTypeInfo(typeOf.Type, cancellationToken).Type, program) && MarksAssembly(typeOf, model, cancellationToken):
                        replacements[typeOf.Type] = SyntaxFactory.ParseTypeName(name).WithTriviaFrom(typeOf.Type);
                        conversion.AssemblyIdentity.Add($"{place}: typeof({typeOf.Type}) -> typeof({name})");
                        break;
                    case GenericNameSyntax generic when generic.Identifier.ValueText.EndsWith("Containing", StringComparison.Ordinal) && generic.TypeArgumentList.Arguments.Count == 1 &&
                                                        SymbolEqualityComparer.Default.Equals(model.GetTypeInfo(generic.TypeArgumentList.Arguments[0], cancellationToken).Type, program):
                        replacements[generic.TypeArgumentList.Arguments[0]] = SyntaxFactory.ParseTypeName(name).WithTriviaFrom(generic.TypeArgumentList.Arguments[0]);
                        conversion.AssemblyIdentity.Add($"{place}: {generic.Identifier.ValueText}<{generic.TypeArgumentList.Arguments[0]}> -> <{name}>");
                        break;
                    case InvocationExpressionSyntax invocation when model.GetSymbolInfo(invocation, cancellationToken).Symbol is IMethodSymbol { Name: "GetEntryAssembly", ContainingType: { Name: "Assembly", ContainingNamespace: { Name: "Reflection", ContainingNamespace.Name: "System" } } }:
                        if (TestsTheProcess(invocation))
                        {
                            conversion.AssemblyIdentity.Add($"{place}: Assembly.GetEntryAssembly() stays — it asks which process runs the code, not which service it is");
                        }
                        else
                        {
                            replacements[invocation] = SyntaxFactory.ParseExpression($"typeof({name}).Assembly").WithTriviaFrom(invocation);
                            conversion.AssemblyIdentity.Add($"{place}: Assembly.GetEntryAssembly() -> typeof({name}).Assembly");
                        }

                        break;
                }
            }

            if (replacements.Count > 0)
            {
                solution = solution.WithDocumentSyntaxRoot(documentId, documentRoot.ReplaceNodes(replacements.Keys, (original, _) => replacements[original]));
            }
        }

        return solution;
    }

    /// <summary>A position inside the document's namespace, where its usings and namespace are in scope.</summary>
    private static int DeepestPosition(SyntaxNode root) =>
        root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>().FirstOrDefault()?.SpanStart ?? root.SpanStart;

    /// <summary><c>typeof(T)</c> for its assembly: its <c>.Assembly</c>, or an argument of an <c>…Containing</c> call.</summary>
    private static bool MarksAssembly(TypeOfExpressionSyntax typeOf, SemanticModel model, CancellationToken cancellationToken) =>
        typeOf.Parent is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Assembly" } ||
        (typeOf.Parent is ArgumentSyntax { Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax invocation } } &&
         model.GetSymbolInfo(invocation, cancellationToken).Symbol is IMethodSymbol { Name: var called } &&
         called.EndsWith("Containing", StringComparison.Ordinal));

    /// <summary>
    /// The entry assembly compared with something by name or identity — <c>GetEntryAssembly()?.GetName().Name == "GetDocument.Insider"</c>:
    /// a question about the process, which a module asks of the host as the service did.
    /// </summary>
    internal static bool TestsTheProcess(InvocationExpressionSyntax invocation) =>
        invocation.Ancestors().TakeWhile(ancestor => ancestor is not StatementSyntax).OfType<BinaryExpressionSyntax>()
            .Any(binary => binary.IsKind(SyntaxKind.EqualsExpression) || binary.IsKind(SyntaxKind.NotEqualsExpression));

    /// <summary>
    /// An argument list with a named argument added last, written as one would write it:
    /// <c>(a, name: "x")</c>. Tokens SyntaxFactory makes carry no spaces until a formatter runs,
    /// and convert runs none: the comma and the colon get theirs here.
    /// </summary>
    internal static ArgumentListSyntax WithNamedArgument(ArgumentListSyntax list, string name, string expression)
    {
        var argument = SyntaxFactory.Argument(
            SyntaxFactory.NameColon(
                SyntaxFactory.IdentifierName(name),
                SyntaxFactory.Token(SyntaxKind.ColonToken).WithTrailingTrivia(SyntaxFactory.Space)),
            default,
            SyntaxFactory.ParseExpression(expression));
        if (list.Arguments.Count == 0)
        {
            return list.WithArguments(list.Arguments.Add(argument));
        }

        // What followed the last argument — a line break before the parenthesis — follows the new one.
        var last = list.Arguments[^1];
        var arguments = list.Arguments.Replace(last, last.WithoutTrailingTrivia());
        var comma = SyntaxFactory.Token(SyntaxKind.CommaToken).WithTrailingTrivia(SyntaxFactory.Space);
        return list.WithArguments(SyntaxFactory.SeparatedList(
            arguments.Append(argument.WithTrailingTrivia(last.GetTrailingTrivia())), arguments.GetSeparators().Append(comma)));
    }

    /// <summary>
    /// A health check another service registers by the same name, named after this service where
    /// the service's own code adds it without a name: <c>AddNpgSql(…)</c> is "npgsql" in every
    /// service, and the composed host's health check service refuses the second.
    /// </summary>
    private static async Task<Solution> NameHealthChecksAsync(
        Solution solution, ProjectId programId, IReadOnlyCollection<ProjectId> ownProjects, List<string> colliding, string service, string root, ServiceConversion conversion, CancellationToken cancellationToken)
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var projectId in ownProjects.Append(programId).Distinct())
        {
            foreach (var documentId in solution.GetProject(projectId)!.DocumentIds)
            {
                var document = solution.GetDocument(documentId)!;
                if (await document.GetSyntaxRootAsync(cancellationToken) is not { } documentRoot ||
                    await document.GetSemanticModelAsync(cancellationToken) is not { } model)
                {
                    continue;
                }

                var replacements = new Dictionary<SyntaxNode, SyntaxNode>();
                foreach (var invocation in documentRoot.DescendantNodes().OfType<InvocationExpressionSyntax>())
                {
                    if (model.GetSymbolInfo(invocation, cancellationToken).Symbol is not IMethodSymbol { ReducedFrom: { } extension } method ||
                        extension.Parameters.FirstOrDefault()?.Type.Name != "IHealthChecksBuilder" ||
                        !method.Name.StartsWith("Add", StringComparison.Ordinal) ||
                        !method.Parameters.Any(parameter => parameter.Name == "name") ||
                        invocation.ArgumentList.Arguments.Any(argument => argument.NameColon?.Name.Identifier.ValueText == "name") ||
                        colliding.FirstOrDefault(name => string.Equals(name, method.Name[3..], StringComparison.OrdinalIgnoreCase)) is not { } collided)
                    {
                        continue;
                    }

                    // A positional argument in the name's place names it already.
                    var nameIndex = method.Parameters.IndexOf(method.Parameters.First(parameter => parameter.Name == "name"));
                    if (invocation.ArgumentList.Arguments.Count > nameIndex && invocation.ArgumentList.Arguments.Take(nameIndex + 1).All(argument => argument.NameColon is null))
                    {
                        continue;
                    }

                    var named = $"{collided}-{service}";
                    replacements[invocation.ArgumentList] = WithNamedArgument(invocation.ArgumentList, "name", $"\"{named}\"");
                    found.Add(collided);
                    conversion.HealthChecksRenamed.Add((collided, named));
                    conversion.HealthCheckNames.Add($"{ProcessFacts.Relative(root, document.FilePath ?? document.Name)}:{invocation.Line()}: {method.Name} \"{collided}\" -> name: \"{named}\"");
                }

                if (replacements.Count > 0)
                {
                    solution = solution.WithDocumentSyntaxRoot(documentId, documentRoot.ReplaceNodes(replacements.Keys, (original, _) => replacements[original]));
                }
            }
        }

        foreach (var name in colliding.Where(name => !found.Contains(name)))
        {
            conversion.HealthCheckNames.Add($"\"{name}\" stays: not added without a name in the service's own code (a shared library's, or named there already)");
        }

        return solution;
    }

    /// <summary>
    /// An <c>if</c> after <c>Build()</c> whose block adds middleware and does startup work — ms-sample's
    /// <c>if (IsDevelopment()) { UseSwagger(); …; db.Database.Migrate(); }</c> — written as two of the
    /// same condition, the middleware's first: the condition only reads the environment, the two
    /// parts share no local, and what each does is independent of the other. Kept only when the
    /// fix then takes the startup work's half; otherwise the program is left as it was.
    /// </summary>
    private static async Task<(Solution, Project)> DivideMixedIfsAsync(
        Solution solution, Project project, string root, ServiceConversion conversion, CancellationToken cancellationToken)
    {
        if (project.Documents.FirstOrDefault(document => document.Name == "Program.cs") is not { } document ||
            await document.GetSyntaxRootAsync(cancellationToken) is not CompilationUnitSyntax unit ||
            await document.GetSemanticModelAsync(cancellationToken) is not { } model)
        {
            return (solution, project);
        }

        var statements = unit.Members.OfType<GlobalStatementSyntax>().Select(global => global.Statement).ToList();
        var app = statements.OfType<LocalDeclarationStatementSyntax>()
            .SelectMany(declaration => declaration.Declaration.Variables)
            .Select(variable => model.GetDeclaredSymbol(variable, cancellationToken) as ILocalSymbol)
            .FirstOrDefault(local => local?.Type.Name == "WebApplication");
        if (app is null)
        {
            return (solution, project);
        }

        foreach (var conditional in statements.OfType<IfStatementSyntax>())
        {
            if (conditional.Else is not null || conditional.Statement is not BlockSyntax block || !ReadsOnlyTheEnvironment(conditional.Condition))
            {
                continue;
            }

            var middleware = new List<StatementSyntax>();
            var work = new List<StatementSyntax>();
            foreach (var statement in block.Statements)
            {
                (IsMiddleware(statement, app, model, cancellationToken) ? middleware : work).Add(statement);
            }

            if (middleware.Count == 0 || work.Count == 0 || SharesLocals(middleware, work, model, cancellationToken))
            {
                continue;
            }

            var first = conditional.WithStatement(block.WithStatements(SyntaxFactory.List(middleware)));
            var second = conditional.WithStatement(block.WithStatements(SyntaxFactory.List(work)))
                .WithLeadingTrivia(LineBreak(unit));
            var global = (GlobalStatementSyntax)conditional.Parent!;
            var divided = unit.ReplaceNode(global, new[] { global.WithStatement(first), SyntaxFactory.GlobalStatement(second) });
            var trial = solution.WithDocumentSyntaxRoot(document.Id, divided);
            var trialDocument = trial.GetDocument(document.Id)!;
            var place = $"{ProcessFacts.Relative(root, document.FilePath!)}:{conditional.Line()}";
            if (await ProgramToModule.PlanAsync(trialDocument, cancellationToken) is { } plan &&
                plan.StartupWork.Any(moved => moved.Node is IfStatementSyntax { Statement: BlockSyntax moving } && moving.Statements.Count == work.Count &&
                                              moving.Statements[0].ToString() == work[0].ToString()))
            {
                conversion.Divided.Add($"{place}: if ({conditional.Condition}) divided: {middleware.Count} middleware statement(s) stay, {work.Count} of startup work move");
                solution = trial;
                project = trial.GetProject(project.Id)!;
                (document, unit, model) = (project.GetDocument(document.Id)!, (CompilationUnitSyntax)(await trialDocument.GetSyntaxRootAsync(cancellationToken))!, (await project.GetDocument(document.Id)!.GetSemanticModelAsync(cancellationToken))!);
                break;
            }

            conversion.Divided.Add($"{place}: if ({conditional.Condition}) would divide, but its startup work still could not move: left whole");
        }

        return (solution, project);
    }

    /// <summary>The line break a file uses, its first, as trivia: a line convert adds ends as the file's lines do.</summary>
    internal static SyntaxTrivia LineBreak(SyntaxNode root) =>
        root.DescendantTrivia().FirstOrDefault(trivia => trivia.IsKind(SyntaxKind.EndOfLineTrivia)) is { RawKind: not 0 } found
            ? found
            : SyntaxFactory.CarriageReturnLineFeed;

    /// <summary>A condition with no effect: the environment's Is…() and names, literals, and logic.</summary>
    private static bool ReadsOnlyTheEnvironment(ExpressionSyntax condition) =>
        condition.DescendantNodesAndSelf().All(node => node is
            BinaryExpressionSyntax or PrefixUnaryExpressionSyntax or ParenthesizedExpressionSyntax or LiteralExpressionSyntax or
            IdentifierNameSyntax or MemberAccessExpressionSyntax or ArgumentListSyntax or ArgumentSyntax ||
            (node is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: var name } } && name.StartsWith("Is", StringComparison.Ordinal)));

    /// <summary>A statement that adds to the application's pipeline: a call on the application itself, not its services or environment.</summary>
    private static bool IsMiddleware(StatementSyntax statement, ILocalSymbol app, SemanticModel model, CancellationToken cancellationToken)
    {
        if (statement is not ExpressionStatementSyntax { Expression: InvocationExpressionSyntax invocation })
        {
            return false;
        }

        ExpressionSyntax expression = invocation;
        while (expression is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access })
        {
            expression = access.Expression;
        }

        return expression is IdentifierNameSyntax name && SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(name, cancellationToken).Symbol, app);
    }

    /// <summary>Whether a local one part declares is used by the other.</summary>
    private static bool SharesLocals(List<StatementSyntax> one, List<StatementSyntax> other, SemanticModel model, CancellationToken cancellationToken)
    {
        HashSet<ISymbol> Declared(List<StatementSyntax> part) => part.SelectMany(statement => statement.DescendantNodesAndSelf())
            .Select(node => node is VariableDeclaratorSyntax or SingleVariableDesignationSyntax ? model.GetDeclaredSymbol(node, cancellationToken) : null)
            .OfType<ISymbol>().ToHashSet(SymbolEqualityComparer.Default);
        bool Uses(List<StatementSyntax> part, HashSet<ISymbol> locals) => part.SelectMany(statement => statement.DescendantNodes().OfType<IdentifierNameSyntax>())
            .Any(name => model.GetSymbolInfo(name, cancellationToken).Symbol is { } symbol && locals.Contains(symbol));
        return Uses(other, Declared(one)) || Uses(one, Declared(other));
    }

    /// <summary>
    /// The services convert took, and every project of the solution they reach by project references: where a
    /// context is taken apart. A service that was not taken (a program FusionModules does not run on) reaches nothing.
    /// </summary>
    private static HashSet<ProjectId> ReferencedBy(Solution solution, ConvertReport report, string root)
    {
        var reached = new HashSet<ProjectId>();
        var pending = new Stack<ProjectId>();
        foreach (var conversion in report.Services.Where(conversion => conversion.Outcome is "converted" or "unchanged"))
        {
            var full = System.IO.Path.GetFullPath(System.IO.Path.Combine(root, conversion.Project));
            if (solution.Projects.FirstOrDefault(project => string.Equals(project.FilePath, full, StringComparison.OrdinalIgnoreCase)) is { } service && reached.Add(service.Id))
            {
                pending.Push(service.Id);
            }
        }

        while (pending.Count > 0)
        {
            foreach (var reference in solution.GetProject(pending.Pop())!.ProjectReferences)
            {
                if (reached.Add(reference.ProjectId))
                {
                    pending.Push(reference.ProjectId);
                }
            }
        }

        return reached;
    }

    /// <summary>Whether a project of a kind convert does not take has a class that could be a context: by its text, before it is compiled.</summary>
    private static async Task<bool> MightHaveContextAsync(Project project, CancellationToken cancellationToken)
    {
        foreach (var document in project.Documents)
        {
            if (document.FilePath is null ||
                document.FilePath.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) ||
                !document.FilePath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var text = (await document.GetTextAsync(cancellationToken)).ToString();
            if (text.Contains("OnModelCreating", StringComparison.Ordinal) || text.Contains("DbSet<", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// MOD0016's fix on every project that reports it, one diagnostic at a time: the services convert took,
    /// and the libraries of the solution they reference, a context kept in a library of its own being usual.
    /// A project of neither kind that has a context to take apart is said, not edited.
    /// </summary>
    private static async Task<Solution> EntityConfigurationsAsync(Solution solution, ConvertReport report, string root, CancellationToken cancellationToken)
    {
        var provider = new EntityConfigurationCodeFixProvider();
        var reached = ReferencedBy(solution, report, root);
        foreach (var id in solution.ProjectIds)
        {
            for (var round = 0; round < 50; round++)
            {
                var project = solution.GetProject(id)!;
                var taken = reached.Contains(id);
                if (!taken && !await MightHaveContextAsync(project, cancellationToken))
                {
                    break;
                }

                if (await project.GetCompilationAsync(cancellationToken) is not { } compilation)
                {
                    break;
                }

                // A test project's context is its fixture: Common.Tests' was taken apart, and an analyzer of the solution's stopped its build.
                if (!taken && project.FilePath is { } tests && TestCode.IsProject(tests))
                {
                    break;
                }

                // Taken apart: a project of a service convert took, a library one references, and a project that references FusionModules already.
                var eligible = taken || compilation.GetTypeByMetadataName("FusionModules.ModuleBase") is not null;

                var diagnostic = (await compilation
                        .WithAnalyzers([new EntityConfigurationAnalyzer()], project.AnalyzerOptions)
                        .GetAnalyzerDiagnosticsAsync(cancellationToken))
                    .FirstOrDefault(found => found.Id == Diagnostics.EntityConfigurationCanMoveId && found.Location.SourceTree is not null);
                if (diagnostic is null || solution.GetDocument(diagnostic.Location.SourceTree) is not { } document)
                {
                    break;
                }

                if (!eligible)
                {
                    // Neither a service of this run nor a library one references: not its to edit.
                    var notTaken = report.Services.FirstOrDefault(conversion => conversion.Outcome == "not taken" &&
                        string.Equals(System.IO.Path.GetFullPath(System.IO.Path.Combine(root, conversion.Project)), project.FilePath, StringComparison.OrdinalIgnoreCase));
                    var why = notTaken is null
                        ? $"{project.Name} is neither a service convert took nor a library of one: no service convert took references it"
                        : $"{project.Name} is a service convert did not take ({notTaken.Reason})";
                    report.Notes.Add($"MOD0016 left {project.Name} as it is: {diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture)} — {why}");
                    break;
                }

                var actions = new List<CodeAction>();
                await provider.RegisterCodeFixesAsync(new CodeFixContext(document, diagnostic, (action, _) => actions.Add(action), cancellationToken));
                if (actions.FirstOrDefault() is not { } action ||
                    (await action.GetOperationsAsync(cancellationToken)).OfType<ApplyChangesOperation>().FirstOrDefault() is not { } apply ||
                    apply.ChangedSolution == solution)
                {
                    report.Notes.Add($"MOD0016 in {document.FilePath}: the fix offers no change");
                    break;
                }

                solution = apply.ChangedSolution;
                report.EntityConfigurations.Add($"{project.Name}: {diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}");
            }
        }

        return solution;
    }

    /// <summary>The documents a solution changed or added against another, as files and their text.</summary>
    private static async Task<List<(string Path, Microsoft.CodeAnalysis.Text.SourceText Text)>> ChangesAsync(Solution original, Solution changed, CancellationToken cancellationToken)
    {
        var result = new List<(string, Microsoft.CodeAnalysis.Text.SourceText)>();
        foreach (var project in changed.Projects)
        {
            foreach (var document in project.Documents)
            {
                // Edited through its syntax, a document has no text until asked for it.
                if (document.FilePath is not { } file)
                {
                    continue;
                }

                var text = await document.GetTextAsync(cancellationToken);
                if (original.GetDocument(document.Id) is { } previous && (await previous.GetTextAsync(cancellationToken)).ContentEquals(text))
                {
                    continue;
                }

                if (!result.Any(change => string.Equals(change.Item1, file, StringComparison.OrdinalIgnoreCase)))
                {
                    result.Add((file, text));
                }
            }
        }

        return result;
    }

    /// <summary>
    /// What the converted program keeps, a statement at a time, with the reason the conversion
    /// left it: read with the program's semantic model, by the same rules MOD0015 applies.
    /// </summary>
    private static async Task ExplainAsync(Document? document, ServiceConversion conversion, ProgramFacts? facts, CancellationToken cancellationToken)
    {
        if (document is null ||
            await document.GetSyntaxRootAsync(cancellationToken) is not CompilationUnitSyntax root ||
            await document.GetSemanticModelAsync(cancellationToken) is not { } model)
        {
            return;
        }

        var statements = root.Members.OfType<GlobalStatementSyntax>().Select(global => global.Statement).ToList();
        if (statements.Count == 0)
        {
            statements = [.. root.DescendantNodes().OfType<MethodDeclarationSyntax>()
                .Where(method => method.Identifier.Text == "Main" && method.Body is not null)
                .SelectMany(method => method.Body!.Statements)];
        }

        // The statements of the program as it was that it keeps whole.
        var seen = facts is null ? [with(global::System.StringComparer.Ordinal)] : statements.Select(facts.Of).OfType<ProbeStatement>().Select(found => found.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var built = false;
        foreach (var statement in statements)
        {
            var text = statement.ToString();
            var line = statement.Line();
            var place = $"{System.IO.Path.GetFileName(document.FilePath)}:{line}";

            // What it registered stays the program's: it does not move into the module. A chain convert
            // divided is no statement the inventory saw: its part is told by the assemblies of its calls.
            foreach (var index in KeptRegistrations(statement, model, facts, seen, cancellationToken))
            {
                conversion.KeptRegistrations.TryAdd(index, (document.FilePath ?? "", line));
            }

            var reason = conversion.KeptBack?.Services is { } staying && facts?.Registers(statement, staying) is { } registered
                ? new Why($"registers {registered}, and stays for its place: moved, the service composed something else", OwnKeptBack: facts.Decide(statement) == true)
                : Reason(statement, model, built, facts, cancellationToken);
            if (BuildsTheApplication(statement, model, cancellationToken))
            {
                built = true;
            }

            if (reason is not null)
            {
                conversion.Remaining.Add(new RemainingStatement(place, Whitespace.Replace(text, " ").Trim(), reason.Text, facts?.Describe(statement), reason.OwnKeptBack));
            }
        }
    }

    /// <summary>
    /// The statement builds the application: Build() of the host's builder — not any Build(): MultiShop's Basket made an
    /// AuthorizationPolicyBuilder's policy before its registrations, and they were told as "the pipeline" (round 6, 3.4).
    /// </summary>
    internal static bool BuildsTheApplication(StatementSyntax statement, SemanticModel model, CancellationToken cancellationToken) =>
        statement.DescendantNodes().OfType<InvocationExpressionSyntax>().Any(call =>
            call is { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Build" } access, ArgumentList.Arguments.Count: 0 } &&
            (model.GetTypeInfo(access.Expression, cancellationToken).Type is { TypeKind: not TypeKind.Error } type
                ? IsHostBuilder(type) || type.AllInterfaces.Any(IsHostBuilder)
                : ChainRoot(access.Expression) is IdentifierNameSyntax { Identifier.ValueText: "builder" } ||
                  access.Expression.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>().Any(made => made.Expression switch
                  {
                      MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText is "CreateBuilder" or "CreateSlimBuilder" or "CreateEmptyBuilder" or "CreateApplicationBuilder" or "CreateDefaultBuilder",
                      IdentifierNameSyntax function => function.Identifier.ValueText is "CreateHostBuilder" or "CreateWebHostBuilder",
                      _ => false,
                  })));

    private static bool IsHostBuilder(ITypeSymbol type) =>
        type.Name is "WebApplicationBuilder" or "HostApplicationBuilder" or "IHostApplicationBuilder" or "IHostBuilder" or "IWebHostBuilder";

    /// <summary>The start of a chain of calls and member accesses: its first identifier, or what else it starts from.</summary>
    private static ExpressionSyntax ChainRoot(ExpressionSyntax expression)
    {
        while (true)
        {
            switch (expression)
            {
                case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access }:
                    expression = access.Expression;
                    break;
                case MemberAccessExpressionSyntax access:
                    expression = access.Expression;
                    break;
                default:
                    return expression;
            }
        }
    }

    /// <summary>
    /// The registrations a statement the program keeps made, by their index in the host's
    /// <c>Services</c>: the statement's own, where the inventory saw it whole; where convert divided
    /// its chain, those of the statement it came from whose implementations are in the assemblies of
    /// the calls that stay; none where neither is known.
    /// </summary>
    private static IEnumerable<int> KeptRegistrations(StatementSyntax statement, SemanticModel model, ProgramFacts? facts, IReadOnlySet<string> seen, CancellationToken cancellationToken)
    {
        if (facts is null)
        {
            return [];
        }

        if (facts.Of(statement) is { } whole)
        {
            return whole.Services ?? [];
        }

        var calls = new List<string>();
        var assemblies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var expression = (statement as ExpressionStatementSyntax)?.Expression;
        while (expression is InvocationExpressionSyntax call && call.Expression is MemberAccessExpressionSyntax access)
        {
            calls.Add(ProgramFacts.Call(access, call));
            if (model.GetSymbolInfo(call, cancellationToken).Symbol is IMethodSymbol { ContainingAssembly.Identity.Name: var assembly })
            {
                assemblies.Add(assembly);
            }

            expression = access.Expression;
        }

        return calls.Count == 0 ? [] : facts.Divided(calls, assemblies, seen);
    }

    /// <summary>
    /// Why a statement stays; with whether the inventory says it adds the service's own all the same —
    /// kept back only for its place.
    /// </summary>
    private sealed record Why(string Text, bool OwnKeptBack = false)
    {
        public static implicit operator Why(string text) => new(text);
    }

    /// <summary>Why a statement stays, or null for what is no question: the builder, Build(), Run().</summary>
    private static Why? Reason(StatementSyntax statement, SemanticModel model, bool afterBuild, ProgramFacts? facts, CancellationToken cancellationToken)
    {
        var text = statement.ToString();
        if (HostLifecycleCall.IsMatch(text))
        {
            return null;
        }

        if (statement is LocalDeclarationStatementSyntax)
        {
            return "a local the program's statements use";
        }

        // The chain's first call: what the statement starts from the builder or the application with.
        InvocationExpressionSyntax? invocation = null;
        var expression = (statement as ExpressionStatementSyntax)?.Expression;
        if (expression is AwaitExpressionSyntax awaited)
        {
            expression = awaited.Expression;
        }

        while (expression is InvocationExpressionSyntax call && call.Expression is MemberAccessExpressionSyntax access)
        {
            invocation = call;
            expression = access.Expression;
            while (expression is MemberAccessExpressionSyntax property)
            {
                expression = property.Expression;
            }
        }

        var first = invocation is not null && model.GetSymbolInfo(invocation, cancellationToken).Symbol is IMethodSymbol method ? method : null;
        if (statement is IfStatementSyntax conditional)
        {
            if (!afterBuild)
            {
                return "an if whose condition or body uses what a module could not";
            }

            // What the body does with the application: adds to its pipeline, works with its services, logs.
            var members = conditional.Statement.DescendantNodes().OfType<MemberAccessExpressionSyntax>().Select(access => access.Name.Identifier.ValueText).ToHashSet(StringComparer.Ordinal);
            var pipeline = members.Any(name => name.StartsWith("Use", StringComparison.Ordinal) || name.StartsWith("Map", StringComparison.Ordinal));
            var work = members.Contains("Services") || members.Contains("CreateScope") || members.Contains("Migrate") || members.Contains("MigrateAsync");
            return (pipeline, work) switch
            {
                (true, true) => "an if after Build() with middleware and startup work under one condition that convert could not divide (see 'divided')",
                (true, false) => "the pipeline, under a condition",
                (false, true) => "startup work under a condition that cannot move whole: it awaits code another program shares, or uses what the module would not have",
                _ => members.Contains("Logger") ? "logs with the application's logger under a condition: no registration, mapping or startup work to move" : "an if after Build() that adds nothing a module takes",
            };
        }

        if (afterBuild)
        {
            // Awaited by the statement itself, not by a middleware's or a handler's lambda; and not a Use or a Map.
            if (first?.Name.StartsWith("Use", StringComparison.Ordinal) != true && first?.Name.StartsWith("Map", StringComparison.Ordinal) != true &&
                statement.DescendantNodes().OfType<AwaitExpressionSyntax>().Any(awaited => !awaited.Ancestors().TakeWhile(ancestor => ancestor != statement).Any(ancestor => ancestor is AnonymousFunctionExpressionSyntax)))
            {
                return "startup work that cannot move whole: it awaits code another program shares, or the program keeps a local it uses";
            }

            if (first is not null && first.Name.StartsWith("Map", StringComparison.Ordinal))
            {
                if (ProgramConversion.ApplicationWideMappings.Contains(first.Name))
                {
                    return ListReason(first.Name, statement, facts, "a mapping of the whole application");
                }

                return $"a mapping of code another program shares or a package's ({first.Name})";
            }

            return first is null ? "the pipeline" : $"the pipeline: {first.Name}";
        }

        if (first is null)
        {
            return "nothing MOD0015 reads as a registration";
        }

        if (ProgramConversion.IsApplicationWide(first.Name))
        {
            return ListReason(first.Name, statement, facts, "configures the whole application");
        }

        var assembly = first.ContainingAssembly?.Identity.Name ?? "?";
        if (SymbolEqualityComparer.Default.Equals(first.ContainingAssembly, model.Compilation.Assembly))
        {
            // join takes it into the module's ConfigureServices, where the service's own code is in reach: the same words in both (run-aspnetcore's AddApiServices).
            return $"{first.Name}: the program's own method — nothing of the service's stays in it once the whole application's calls leave, another program calls it, or it registers someone else's contract after what stays; join moves it into Module.ConfigureServices, unless it uses a local of the program";
        }

        if (facts?.Decide(statement) == true)
        {
            // Pitstop's AddDbContext<VehicleManagementDBContext>: "names nothing of the service's" beside "registrations 4 of its own".
            return new Why($"{first.Name}: adds the service's own (inventory), and stays for its place: it reads the configuration after the program adds a source to it, uses a local that stays, or comes after a contract that stays", OwnKeptBack: true);
        }

        return model.Compilation.References.OfType<CompilationReference>().Any(reference => reference.Compilation.AssemblyName == assembly) ||
               SymbolEqualityComparer.Default.Equals(first.ContainingAssembly, model.Compilation.Assembly)
            ? $"{first.Name}: the solution's code ({assembly}) — shared with another program, someone else's contract after what stays, or a method that does not split"
            : $"{first.Name}: a package's ({assembly}) that names nothing of the service's, or names it after a package's call";
    }

    /// <summary>Why a call of the application-wide lists stays: by the inventory's fact where it decides, else by the list.</summary>
    private static Why ListReason(string name, StatementSyntax statement, ProgramFacts? facts, string what)
    {
        if (ProgramConversion.NotDecidedByFacts.TryGetValue(name, out var why))
        {
            return $"{name}: {what} — {why} (a name the facts do not decide)";
        }

        return facts?.Decide(statement) switch
        {
            false => $"{name}: {what} — the inventory says it added nothing of the service's own",
            true => new Why($"{name}: added the service's own (inventory), and stays for another reason: it shares a statement with what may not move, or comes after a contract that stays", OwnKeptBack: true),
            null => $"{name}: {what} (the list: the inventory has no facts for this statement — it was not one of the program's, but given back from the service's method, or the host had no facts)",
        };
    }

    /// <summary>
    /// The inventory's facts about one host's program for this service: a statement decides by what
    /// it added, whose code that is, by the service's own assemblies.
    /// </summary>
    internal static ProgramFacts? Facts(HostInfo? host, HashSet<string> own)
    {
        if (host?.Runtime is not { Statements: { Count: > 0 } statements, StatementsNote: null } runtime)
        {
            return null;
        }

        var byId = new Dictionary<string, ProbeStatement>(StringComparer.OrdinalIgnoreCase);
        foreach (var statement in statements)
        {
            byId.TryAdd(statement.Id, statement);
        }

        return new ProgramFacts(byId, runtime, own);
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace { get; }

    [GeneratedRegex(@"\b(CreateBuilder|CreateSlimBuilder|CreateEmptyBuilder)\(|\.Build\(\)|\.Run(Async)?\(\)|UseModuleRouting\(|UseRouting\(\)")]
    private static partial Regex HostLifecycleCall { get; }
}
