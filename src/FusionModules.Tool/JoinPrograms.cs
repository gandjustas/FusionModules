using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FusionModules.Tool;

/// <summary>
/// A program of top-level statements as join reads it: the builder's creation, the registrations up
/// to Build(), the pipeline up to Run, what follows Run; and what else the file declares.
/// </summary>
internal sealed class ProgramParts
{
    public required string File { get; init; }

    public required CompilationUnitSyntax Root { get; init; }

    /// <summary>The builder's local: <c>builder</c> in <c>var builder = WebApplication.CreateBuilder(args);</c>.</summary>
    public required string Builder { get; init; }

    /// <summary>The application's local: <c>app</c> in <c>var app = builder.Build();</c>.</summary>
    public required string App { get; init; }

    public List<StatementSyntax> Before { get; } = [];

    public required StatementSyntax Create { get; init; }

    public List<StatementSyntax> Registrations { get; } = [];

    public required StatementSyntax Build { get; init; }

    public List<StatementSyntax> Pipeline { get; } = [];

    public required StatementSyntax Run { get; init; }

    public List<StatementSyntax> After { get; } = [];

    /// <summary>What the file declares besides its statements and <c>partial class Program</c>: types of the service's own.</summary>
    public List<MemberDeclarationSyntax> Types { get; } = [];

    /// <summary>Every statement that is not the builder's creation, Build() or Run.</summary>
    public IEnumerable<StatementSyntax> Kept => Before.Concat(Registrations).Concat(Pipeline).Concat(After);

    /// <summary>
    /// What a pipeline does once per process however many call it — the developer exception page,
    /// Swagger's middleware and UI, OpenAPI's document, Scalar's reference, /metrics: a second call
    /// maps the same endpoints again (AmbiguousMatchException) or answers from the first.
    /// </summary>
    public static readonly HashSet<string> OncePerPipeline = new(StringComparer.Ordinal)
    {
        "UseDeveloperExceptionPage", "UseSwagger", "UseSwaggerUI", "MapOpenApi", "MapScalarApiReference", "UseMigrationsEndPoint", "UseHsts", "UseHttpsRedirection", "MapMetrics", "UseReDoc",
    };

    /// <summary>
    /// A package's registration that is once per host however many call it: each scans every assembly
    /// it can — Carter's AddCarter() registers every module's ICarterModule, and a second call maps each
    /// endpoint twice (run-aspnetcore, progcoder). In a method join moved into a module while the host's
    /// program calls it too, join takes it out of the method, in a line (round 4, 2.1).
    /// </summary>
    public static readonly HashSet<string> OncePerHost = new(StringComparer.Ordinal) { "AddCarter" };

    /// <summary>What the host's UseModuleRouting() makes itself: a service's own call of it is the host's once.</summary>
    public static readonly HashSet<string> ModuleRouting = new(StringComparer.Ordinal)
    {
        "UseModuleRouting", "UseRouting", "UseAuthentication", "UseAuthorization", "UseAntiforgery",
    };

    /// <summary>What handles every module's errors and requests first: before the services' other middleware.</summary>
    private static readonly HashSet<string> First = new(StringComparer.Ordinal)
    {
        "UseExceptionHandler", "UseDeveloperExceptionPage", "UseHsts", "UseForwardedHeaders", "UseStatusCodePages", "UseStatusCodePagesWithReExecute", "UseStatusCodePagesWithRedirects", "UseMigrationsEndPoint",
    };

    /// <summary>What needs routing before it: after the modules' routing.</summary>
    private static readonly HashSet<string> AfterRouting = new(StringComparer.Ordinal) { "UseEndpoints" };

    /// <summary>What ends the pipeline — a request it takes goes no further: last.</summary>
    private static readonly HashSet<string> Terminal = new(StringComparer.Ordinal) { "UseOcelot", "UseSpa", "Run" };

    /// <summary>
    /// Where a pipeline statement goes in one host's pipeline: before the rest (-1: exception handling,
    /// HSTS, forwarded headers — or a block of only those), with the rest (0), or after the modules'
    /// routing (1: UseEndpoints), or last (2: Ocelot, a SPA, a terminal Run).
    /// </summary>
    public static int Stage(string text)
    {
        var calls = Calls(text);
        if (calls.Count > 0 && calls.All(call => call is not null && First.Contains(call)))
        {
            return -1;
        }

        return calls.Count == 0 ? 0
            : calls.All(call => call is not null && Terminal.Contains(call)) ? 2
            : calls.All(call => call is not null && (AfterRouting.Contains(call) || Terminal.Contains(call))) ? 1 : 0;
    }

    /// <summary>
    /// Whether a pipeline statement adds middleware: <c>Use…</c>, or <c>Map</c> and <c>MapWhen</c>, which branch the pipeline,
    /// itself or in an if's blocks. Endpoints (<c>app.MapDefaultEndpoints()</c>, simple-store) and a log line
    /// (<c>app.Logger.LogInformation(…)</c>, mgms) add none: they have no side of routing and authentication (c9 fixes).
    /// </summary>
    public static bool Middleware(string text) =>
        Calls(text).Any(call => call is not null && (call.StartsWith("Use", StringComparison.Ordinal) || call is "Map" or "MapWhen"));

    /// <summary>The methods a statement calls first: its own, or each statement's of an if's blocks.</summary>
    private static List<string?> Calls(string text)
    {
        var statement = SyntaxFactory.ParseStatement(text);
        return statement is IfStatementSyntax { Statement: BlockSyntax block, Else: null or { Statement: BlockSyntax } }
            ? block.Statements.Concat(((IfStatementSyntax)statement).Else?.Statement is BlockSyntax other ? other.Statements : []).Select(Called).ToList()
            : [Called(statement)];
    }

    /// <summary>The first call of a statement's chain — <c>builder.Services.AddX()</c> in <c>builder.Services.AddX().AddY()</c> —; null when it calls none.</summary>
    public static InvocationExpressionSyntax? FirstCall(StatementSyntax statement)
    {
        var expression = statement is ExpressionStatementSyntax { Expression: var value } ? value is AwaitExpressionSyntax awaited ? awaited.Expression : value : null;
        InvocationExpressionSyntax? first = null;
        while (expression is InvocationExpressionSyntax invocation)
        {
            first = invocation;
            expression = invocation.Expression is MemberAccessExpressionSyntax access ? access.Expression : null;
        }

        return first;
    }

    /// <summary>Whether the statement's first call has more calls chained after it: <c>app.UseRouting().UseStaticFiles()</c>.</summary>
    public static bool Chained(StatementSyntax statement) =>
        FirstCall(statement) is { Parent: MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax } };

    /// <summary>
    /// The program's text with each chain of middleware on the application in its pipeline — <c>app.UseRouting().UseStaticFiles();</c>,
    /// itself or in an if's blocks — as one statement a call, each at its own line: <c>app.UseRouting(); app.UseStaticFiles();</c>.
    /// Each <c>Use…</c> returns the builder it was called on, so the calls are the same middleware in the same order; join then
    /// sees each, where it saw the first only and dropped the rest with it (UseRouting, which the host's UseModuleRouting() makes,
    /// took UseStaticFiles away). A chain with any call not <c>Use…</c> stays as it is, and so does one with a <c>Use…</c>
    /// that <paramref name="returnsItsBuilder"/> says returns something other than the builder it was called on — the
    /// solution's own <c>UseX</c> that hands back another builder: there the next call is not on the application.
    /// A chain that is an <c>if</c>'s or an <c>else</c>'s statement without braces becomes a block of its calls:
    /// <c>if (dev) app.UseRouting().UseStaticFiles();</c> is <c>if (dev) { app.UseRouting(); app.UseStaticFiles(); }</c>,
    /// not a second call outside the condition.
    /// </summary>
    public static string SplitPipelineChains(string file, string text, Func<string, bool>? returnsItsBuilder = null)
    {
        var (parts, _, _) = Parse(file, text);
        if (parts is null)
        {
            return text;
        }

        var changes = new List<Microsoft.CodeAnalysis.Text.TextChange>();
        foreach (var statement in parts.Pipeline.SelectMany<StatementSyntax, StatementSyntax>(statement => statement is IfStatementSyntax
                     ? statement.DescendantNodesAndSelf(node => node is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)).OfType<ExpressionStatementSyntax>()
                     : [statement]))
        {
            if (statement is not ExpressionStatementSyntax { Expression: InvocationExpressionSyntax outer })
            {
                continue;
            }

            var calls = new List<(MemberAccessExpressionSyntax Access, InvocationExpressionSyntax Call)>();
            ExpressionSyntax? expression = outer;
            while (expression is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access } invocation)
            {
                calls.Add((access, invocation));
                expression = access.Expression;
            }

            if (calls.Count < 2 || expression is not IdentifierNameSyntax { Identifier.ValueText: var receiver } || receiver != parts.App ||
                !calls.All(item => item.Access.Name.Identifier.ValueText.StartsWith("Use", StringComparison.Ordinal)) ||
                (returnsItsBuilder is not null && !calls.Skip(1).All(item => returnsItsBuilder(item.Access.Name.Identifier.ValueText))))
            {
                continue;
            }

            calls.Reverse();
            var split = new System.Text.StringBuilder(parts.App).Append('.');
            for (var i = 0; i < calls.Count; i++)
            {
                var (access, call) = calls[i];
                if (i > 0)
                {
                    // Between two calls: the first's comments and line break, then the second's indentation where the dot had it.
                    var between = calls[i - 1].Call.ArgumentList.GetTrailingTrivia().ToFullString() + access.OperatorToken.LeadingTrivia.ToFullString();
                    split.Append(';').Append(between.Length == 0 ? " " : between).Append(parts.App).Append('.');
                }

                split.Append(access.Name.WithoutTrivia().ToFullString())
                    .Append(i == calls.Count - 1 ? call.ArgumentList.ToString() : call.ArgumentList.WithoutTrailingTrivia().ToFullString());
            }

            // The statement of an if, an else or a loop without braces: the calls stay under it only inside a block.
            if (statement.Parent is not (BlockSyntax or GlobalStatementSyntax or SwitchSectionSyntax))
            {
                changes.Add(new Microsoft.CodeAnalysis.Text.TextChange(statement.Span, "{ " + split.Append("; }").ToString()));
                continue;
            }

            changes.Add(new Microsoft.CodeAnalysis.Text.TextChange(outer.Span, split.ToString()));
        }

        return changes.Count == 0 ? text : Microsoft.CodeAnalysis.Text.SourceText.From(text).WithChanges(changes).ToString();
    }

    /// <summary>The method a statement calls first — <c>app.UseRouting()</c> is UseRouting, <c>builder.Services.AddX().AddY()</c> is AddX —; null when it calls none.</summary>
    public static string? Called(StatementSyntax statement)
    {
        return FirstCall(statement)?.Expression switch
        {
            MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
            IdentifierNameSyntax name => name.Identifier.ValueText,
            _ => null,
        };
    }

    /// <summary>The statements of its own the program keeps: not what the host's pipeline does once already.</summary>
    public IEnumerable<StatementSyntax> Own => Kept.Where(statement => Called(statement) is not { } called || !(OncePerPipeline.Contains(called) || ModuleRouting.Contains(called)));

    /// <summary>The 1-based line a node starts on.</summary>
    public static int Line(SyntaxNode node) => node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

    /// <summary>
    /// The program's parts, or why it has none join can read: no top-level statements (a Main), no
    /// WebApplication builder, no Build() or Run — each with its place, a line of the file.
    /// </summary>
    public static (ProgramParts? Parts, int Line, (string Why, string Do)? Why) Parse(string file, string text)
    {
        var root = CSharpSyntaxTree.ParseText(text, path: file).GetCompilationUnitRoot();
        var statements = root.Members.OfType<GlobalStatementSyntax>().Select(global => global.Statement).ToList();
        if (statements.Count == 0)
        {
            var main = root.DescendantNodes().OfType<MethodDeclarationSyntax>().FirstOrDefault(method => method.Identifier.ValueText == "Main");
            return (null, main is null ? 1 : main.GetLocation().GetLineSpan().StartLinePosition.Line + 1,
                ("the program is not in top-level statements (a Main method): join moves top-level statements only",
                 "Write the program as top-level statements — its Main's body at the file's top, the class gone —, then run join again."));
        }

        var create = statements.FindIndex(statement => statement is LocalDeclarationStatementSyntax declaration &&
            declaration.Declaration.Variables.Count == 1 &&
            declaration.Declaration.Variables[0].Initializer?.Value.DescendantNodesAndSelf().OfType<MemberAccessExpressionSyntax>()
                .Any(access => access.Expression.ToString() == "WebApplication" && access.Name.Identifier.ValueText is "CreateBuilder" or "CreateSlimBuilder" or "CreateEmptyBuilder") == true);
        if (create < 0)
        {
            return (null, statements[0].GetLocation().GetLineSpan().StartLinePosition.Line + 1,
                ("no WebApplication.CreateBuilder(...) in the program: join reads a WebApplication's program only",
                 "Build the application with var builder = WebApplication.CreateBuilder(args); … var app = builder.Build(); … app.Run();, then run join again."));
        }

        var builder = ((LocalDeclarationStatementSyntax)statements[create]).Declaration.Variables[0].Identifier.ValueText;
        var build = statements.FindIndex(create + 1, statement => statement is LocalDeclarationStatementSyntax declaration &&
            declaration.Declaration.Variables.Count == 1 &&
            declaration.Declaration.Variables[0].Initializer?.Value is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Build" } access } &&
            access.Expression.ToString() == builder);
        if (build < 0)
        {
            return (null, statements[create].GetLocation().GetLineSpan().StartLinePosition.Line + 1,
                ($"no 'var app = {builder}.Build();' after the builder: join reads a program that builds its application so",
                 $"Build the application in a statement of its own, var app = {builder}.Build();, then run join again."));
        }

        var app = ((LocalDeclarationStatementSyntax)statements[build]).Declaration.Variables[0].Identifier.ValueText;
        var run = statements.FindIndex(build + 1, statement => statement is ExpressionStatementSyntax expression && IsRun(expression.Expression, app));
        if (run < 0)
        {
            return (null, statements[build].GetLocation().GetLineSpan().StartLinePosition.Line + 1,
                ($"no {app}.Run() or await {app}.RunAsync() after Build(): join reads a program that runs its application so",
                 $"Run the application in a statement of its own, {app}.Run(); or await {app}.RunAsync();, then run join again."));
        }

        var parts = new ProgramParts
        {
            File = file,
            Root = root,
            Builder = builder,
            App = app,
            Create = statements[create],
            Build = statements[build],
            Run = statements[run],
        };
        parts.Before.AddRange(statements.Take(create));
        parts.Registrations.AddRange(statements.Skip(create + 1).Take(build - create - 1));
        parts.Pipeline.AddRange(statements.Skip(build + 1).Take(run - build - 1));
        parts.After.AddRange(statements.Skip(run + 1));
        parts.Types.AddRange(root.Members.Where(member => member is not GlobalStatementSyntax &&
            !(member is ClassDeclarationSyntax { Identifier.ValueText: "Program" } type && type.Modifiers.Any(SyntaxKind.PartialKeyword))));
        return (parts, 0, null);
    }

    /// <summary><c>app.Run(...)</c>, <c>app.RunAsync(...)</c>, awaited or not.</summary>
    private static bool IsRun(ExpressionSyntax expression, string app) =>
        (expression is AwaitExpressionSyntax awaited ? awaited.Expression : expression) is InvocationExpressionSyntax
        {
            Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Run" or "RunAsync" } access,
        } && access.Expression.ToString() == app;
}
