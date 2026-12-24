using System.Text;
using FusionModules.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace FusionModules.Tool;

/// <summary>
/// A program written as local functions — <c>ConfigureServices(builder);</c>, <c>await ConfigureMiddlewareAsync(app);</c>, and
/// below them the functions —, read as the statements they hold. MOD0015 takes a program's statements one by one, and a call of the
/// program's own function given the builder is one statement that has everything in it: the trial of 0.19 (eShopLite) made
/// an empty module of each such service. A function called once, as a statement, with the builder or the application, goes in place of its call.
/// </summary>
internal static class LocalFunctions
{
    private static readonly HashSet<string> Given = new(StringComparer.Ordinal)
    {
        "WebApplicationBuilder", "WebApplication", "IHostApplicationBuilder", "HostApplicationBuilder", "IServiceCollection", "IApplicationBuilder", "IEndpointRouteBuilder", "IHost", "IServiceProvider", "RouteGroupBuilder",
    };

    /// <summary>Every program of the solution so read, and the documents this changed, each with the functions that went into its program.</summary>
    public static async Task<(Solution Solution, Dictionary<DocumentId, List<string>> Unfolded)> UnfoldAsync(Solution solution, CancellationToken cancellationToken)
    {
        var unfolded = new Dictionary<DocumentId, List<string>>();
        foreach (var project in solution.Projects.Where(project => project.Language == LanguageNames.CSharp))
        {
            foreach (var id in project.DocumentIds)
            {
                var (document, functions) = await UnfoldAsync(solution.GetDocument(id)!, cancellationToken);
                if (functions.Count > 0)
                {
                    solution = document.Project.Solution;
                    unfolded[id] = functions;
                }
            }
        }

        return (solution, unfolded);
    }

    /// <summary>The project so read.</summary>
    public static async Task<Project> UnfoldAsync(Project project, CancellationToken cancellationToken)
    {
        foreach (var id in project.DocumentIds)
        {
            project = (await UnfoldAsync(project.GetDocument(id)!, cancellationToken)).Document.Project;
        }

        return project;
    }

    private static async Task<(Document Document, List<string> Functions)> UnfoldAsync(Document document, CancellationToken cancellationToken)
    {
        var functions = new List<string>();

        // A function may call another: MapProductEndpoints(app) in ConfigureMiddlewareAsync(app). Each pass takes one away.
        while (await document.GetSyntaxRootAsync(cancellationToken) is CompilationUnitSyntax root && ProgramConversion.MightApply(root) && Functions(root).Any(MayUnfold) &&
               await document.GetSemanticModelAsync(cancellationToken) is { } model)
        {
            var text = await document.GetTextAsync(cancellationToken);
            var taken = false;
            foreach (var function in Functions(root).Where(MayUnfold))
            {
                if (Replaced(text.ToString(), root, model, function, cancellationToken) is not { } replaced)
                {
                    continue;
                }

                // What it means there is what the compiler says of it: no error it did not have.
                var next = document.WithText(SourceText.From(replaced, text.Encoding ?? Encoding.UTF8));
                if (Errors(await next.GetSemanticModelAsync(cancellationToken), cancellationToken) > Errors(model, cancellationToken))
                {
                    continue;
                }

                document = next;
                functions.Add(function.Identifier.ValueText);
                taken = true;
                break;
            }

            if (!taken)
            {
                break;
            }
        }

        return (document, functions);
    }

    private static int Errors(SemanticModel? model, CancellationToken cancellationToken) =>
        model?.GetDiagnostics(cancellationToken: cancellationToken).Count(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error) ?? int.MaxValue;

    private static IEnumerable<LocalFunctionStatementSyntax> Functions(CompilationUnitSyntax root) =>
        root.Members.OfType<GlobalStatementSyntax>().Select(member => member.Statement).OfType<LocalFunctionStatementSyntax>();

    /// <summary>Whether its statements can stand elsewhere: it returns nothing, but at its end; it is given the builder, the application or a part of them.</summary>
    private static bool MayUnfold(LocalFunctionStatementSyntax function) =>
        function.TypeParameterList is null && function.AttributeLists.Count == 0 && !function.ContainsDirectives &&
        function.ParameterList.Parameters.All(parameter => parameter.Modifiers.Count == 0 && parameter.AttributeLists.Count == 0) &&
        function.ParameterList.Parameters.Any(parameter => parameter.Type is { } type && Given.Contains(type.ToString().Split('.')[^1])) &&
        (function.Modifiers.Any(SyntaxKind.AsyncKeyword) ? function.ReturnType.ToString() is "Task" or "ValueTask" or "System.Threading.Tasks.Task" : function.ReturnType.ToString() == "void") &&
        (function.Body is { Statements.Count: > 0 } body
            ? !OfTheFunction(body).Any(node => node is ReturnStatementSyntax or YieldStatementSyntax or LocalFunctionStatementSyntax or LabeledStatementSyntax or GotoStatementSyntax)
            : function.ExpressionBody is { Expression: InvocationExpressionSyntax or AwaitExpressionSyntax });

    /// <summary>The nodes of its own, not those of a lambda in it.</summary>
    private static IEnumerable<SyntaxNode> OfTheFunction(SyntaxNode body) => body.DescendantNodes(node => node is not AnonymousFunctionExpressionSyntax);

    /// <summary>The program's text with the function's statements in place of its one call, and the function gone; null where they cannot be.</summary>
    private static string? Replaced(string text, CompilationUnitSyntax root, SemanticModel model, LocalFunctionStatementSyntax function, CancellationToken cancellationToken)
    {
        if (model.GetDeclaredSymbol(function, cancellationToken) is not IMethodSymbol symbol)
        {
            return null;
        }

        var uses = root.DescendantNodes().OfType<IdentifierNameSyntax>()
            .Where(name => name.Identifier.ValueText == symbol.Name && SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(name, cancellationToken).Symbol?.OriginalDefinition, symbol)).ToList();
        if (uses is not [{ Parent: InvocationExpressionSyntax call }])
        {
            return null;
        }

        var async = function.Modifiers.Any(SyntaxKind.AsyncKeyword);
        if ((async ? (call.Parent as AwaitExpressionSyntax)?.Parent : call.Parent) is not ExpressionStatementSyntax statement || statement.ContainsDirectives ||
            statement.Parent is not (GlobalStatementSyntax or BlockSyntax) ||
            statement.Ancestors().Any(node => node is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or MemberDeclarationSyntax and not GlobalStatementSyntax) ||
            Edits(text, model, function, symbol, call, cancellationToken) is not { } edits || Clashes(root, function, statement))
        {
            return null;
        }

        var lines = SourceText.From(SpanEdits.Apply(text, edits));
        var before = SourceText.From(text);
        var newLine = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var callLine = before.Lines.GetLineFromPosition(statement.SpanStart);
        var indent = before.ToString(TextSpan.FromBounds(callLine.Start, statement.SpanStart));
        if (indent.Trim().Length > 0)
        {
            return null;
        }

        string? put;
        if (function.ExpressionBody is { } arrow)
        {
            var (first, last) = (before.Lines.GetLinePosition(arrow.Expression.SpanStart), before.Lines.GetLinePosition(arrow.Expression.Span.End));
            var end = lines.Lines[last.Line].ToString();
            end = end[..^(before.Lines[last.Line].End - arrow.Expression.Span.End)];
            put = indent + (first.Line == last.Line
                ? end[(first.Character)..]
                : string.Join(newLine, [lines.Lines[first.Line].ToString()[first.Character..], .. Enumerable.Range(first.Line + 1, last.Line - first.Line - 1).Select(line => lines.Lines[line].ToString()), end])) + ";" + newLine;
        }
        else
        {
            put = Lay([.. function.Body!.Statements], function.Body, before, lines, indent, newLine);
        }

        if (put is null)
        {
            return null;
        }

        // The function with the comments above it, up to a blank line or to what stands before; its comments go with it, above its statements.
        var member = (GlobalStatementSyntax)function.Parent!;
        var above = string.Concat(member.GetLeadingTrivia().Where(trivia => trivia.IsKind(SyntaxKind.SingleLineCommentTrivia)).Select(trivia => indent + trivia + newLine));
        var changes = new List<(int Start, int Length, string Text)>
        {
            (callLine.Start, callLine.EndIncludingLineBreak - callLine.Start, above + put),
            (member.FullSpan.Start, member.FullSpan.Length, string.Empty),
        };
        var callEnd = before.Lines.GetLineFromPosition(statement.Span.End);
        if (callEnd.LineNumber != callLine.LineNumber || before.ToString(TextSpan.FromBounds(statement.Span.End, callEnd.End)).Trim() is { Length: > 0 } rest && !rest.StartsWith("//", StringComparison.Ordinal) ||
            member.FullSpan.IntersectsWith(callLine.SpanIncludingLineBreak) && member.FullSpan.Start != callLine.EndIncludingLineBreak)
        {
            return null;
        }

        return SpanEdits.Apply(text, changes);
    }

    /// <summary>Each use of a parameter replaced by the call's argument: a name, a member of one, a constant — read again and again, the same.</summary>
    private static List<(int Start, int Length, string Text)>? Edits(string text, SemanticModel model, LocalFunctionStatementSyntax function, IMethodSymbol symbol, InvocationExpressionSyntax call, CancellationToken cancellationToken)
    {
        var body = (SyntaxNode?)function.Body ?? function.ExpressionBody!;
        var declared = Declared(body, lambdas: true).ToHashSet(StringComparer.Ordinal);
        var edits = new List<(int Start, int Length, string Text)>();
        for (var index = 0; index < symbol.Parameters.Length; index++)
        {
            var parameter = symbol.Parameters[index];
            var argument = call.ArgumentList.Arguments.FirstOrDefault(item => item.NameColon?.Name.Identifier.ValueText == parameter.Name) ??
                           (index < call.ArgumentList.Arguments.Count && call.ArgumentList.Arguments[index].NameColon is null ? call.ArgumentList.Arguments[index] : null);
            if ((argument?.Expression ?? function.ParameterList.Parameters[index].Default?.Value) is not { } value || !Simple(value, model, cancellationToken))
            {
                return null;
            }

            var named = value.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>().FirstOrDefault()?.Identifier.ValueText;
            var uses = body.DescendantNodes().OfType<IdentifierNameSyntax>()
                .Where(name => name.Identifier.ValueText == parameter.Name && SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(name, cancellationToken).Symbol, parameter)).ToList();
            if (uses.Any(Written) || (named is not null && named != parameter.Name && declared.Contains(named)))
            {
                return null;
            }

            if (value.ToString() != parameter.Name)
            {
                edits.AddRange(uses.Select(use => (use.SpanStart, use.Span.Length, value.ToString())));
            }
        }

        return edits;
    }

    private static bool Written(IdentifierNameSyntax name) => name.Parent switch
    {
        AssignmentExpressionSyntax assignment => assignment.Left == name,
        ArgumentSyntax argument => !argument.RefKindKeyword.IsKind(SyntaxKind.None),
        PrefixUnaryExpressionSyntax or PostfixUnaryExpressionSyntax => !name.Parent.IsKind(SyntaxKind.SuppressNullableWarningExpression) && !name.Parent.IsKind(SyntaxKind.LogicalNotExpression),
        _ => false,
    };

    private static bool Simple(ExpressionSyntax value, SemanticModel model, CancellationToken cancellationToken) => value switch
    {
        LiteralExpressionSyntax literal => !literal.ToString().Contains('\n', StringComparison.Ordinal),
        IdentifierNameSyntax => model.GetSymbolInfo(value, cancellationToken).Symbol is ILocalSymbol or IParameterSymbol,
        MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax } member => Simple(member.Expression, model, cancellationToken) && !member.ToString().Contains('\n', StringComparison.Ordinal) && model.GetSymbolInfo(member, cancellationToken).Symbol is IPropertySymbol { SetMethod: null },
        _ => false,
    };

    /// <summary>Whether a name the function declares is one the program has where its statements would stand, or below.</summary>
    private static bool Clashes(CompilationUnitSyntax root, LocalFunctionStatementSyntax function, StatementSyntax call)
    {
        var program = root.Members.OfType<GlobalStatementSyntax>().Where(member => member.Statement is not LocalFunctionStatementSyntax).ToList();
        var atTop = program.SelectMany(member => Direct([member.Statement])).ToHashSet(StringComparer.Ordinal);
        var anywhere = program.SelectMany(member => Declared(member, lambdas: false)).ToHashSet(StringComparer.Ordinal);
        if (function.Body is not { } body)
        {
            return Declared(function.ExpressionBody!, lambdas: false).Any(anywhere.Contains);
        }

        // What follows a `using var` goes into a block of its own: its names are the block's.
        var blocks = body.Statements.TakeWhile(statement => statement is not LocalDeclarationStatementSyntax { UsingKeyword.RawKind: not 0 });
        var direct = call.Parent is GlobalStatementSyntax ? Direct(blocks).ToHashSet(StringComparer.Ordinal) : new HashSet<string>(StringComparer.Ordinal);
        return direct.Any(anywhere.Contains) || Declared(body, lambdas: false).Any(atTop.Contains) || (call.Parent is BlockSyntax && Declared(body, lambdas: false).Any(anywhere.Contains));
    }

    /// <summary>The names statements declare for those beside them.</summary>
    private static IEnumerable<string> Direct(IEnumerable<StatementSyntax> statements) =>
        statements.Where(statement => statement is LocalDeclarationStatementSyntax or ExpressionStatementSyntax).SelectMany(statement => Declared(statement, lambdas: false));

    private static IEnumerable<string> Declared(SyntaxNode node, bool lambdas) =>
        node.DescendantNodes(inner => lambdas || inner is not AnonymousFunctionExpressionSyntax).Select(inner => inner switch
        {
            VariableDeclaratorSyntax variable => variable.Identifier.ValueText,
            SingleVariableDesignationSyntax designation => designation.Identifier.ValueText,
            ForEachStatementSyntax each => each.Identifier.ValueText,
            CatchDeclarationSyntax caught => caught.Identifier.ValueText,
            ParameterSyntax parameter when lambdas => parameter.Identifier.ValueText,
            _ => null,
        }).OfType<string>().Where(name => name.Length > 0);

    /// <summary>
    /// The statements at another indentation, each with the comments above it; <c>using var</c> as a using statement over those
    /// that follow: what it holds is disposed of where the function ended, not where the program does.
    /// </summary>
    private static string? Lay(List<StatementSyntax> statements, BlockSyntax body, SourceText before, SourceText lines, string indent, string newLine)
    {
        var from = before.Lines.GetLineFromPosition(statements[0].SpanStart);
        var had = before.ToString(TextSpan.FromBounds(from.Start, statements[0].SpanStart));
        if (had.Trim().Length > 0 || body.OpenBraceToken.GetLocation().GetLineSpan().EndLinePosition.Line == from.LineNumber)
        {
            // { app.MapGet(…); } on one line.
            return body.Statements.Count == statements.Count && statements.TrueForAll(statement => before.Lines.GetLineFromPosition(statement.SpanStart).LineNumber == from.LineNumber &&
                                                                                                   before.Lines.GetLineFromPosition(statement.Span.End).LineNumber == from.LineNumber &&
                                                                                                   statement is not LocalDeclarationStatementSyntax { UsingKeyword.RawKind: not 0 }) &&
                   lines.Lines[from.LineNumber].ToString() is var whole && whole.IndexOf('{', StringComparison.Ordinal) is >= 0 and var open && whole.LastIndexOf('}') is var close && close > open
                ? indent + whole[(open + 1)..close].Trim() + newLine
                : null;
        }

        var inText = InsideTokens(body, before);
        var result = new StringBuilder();
        var next = before.Lines.GetLineFromPosition(body.OpenBraceToken.Span.End).LineNumber + 1;
        var closes = new Stack<string>();
        void Take(int through)
        {
            for (; next <= through; next++)
            {
                var line = lines.Lines[next].ToString();
                result.Append(inText.Contains(next) ? line : line.Trim().Length == 0 ? string.Empty : line.StartsWith(had, StringComparison.Ordinal) ? indent + line[had.Length..] : indent + line.TrimStart()).Append(newLine);
            }
        }

        for (var index = 0; index < statements.Count; index++)
        {
            if (statements[index] is not LocalDeclarationStatementSyntax { UsingKeyword.RawKind: not 0 } held)
            {
                continue;
            }

            var first = before.Lines.GetLineFromPosition(held.SpanStart).LineNumber;
            var last = before.Lines.GetLineFromPosition(held.Span.End).LineNumber;
            if (index == statements.Count - 1 || before.Lines.GetLineFromPosition(statements[index + 1].SpanStart).LineNumber == last || (index > 0 && before.Lines.GetLineFromPosition(statements[index - 1].Span.End).LineNumber == first))
            {
                return null;
            }

            Take(first - 1);
            var start = result.Length;
            Take(last);
            var written = result.ToString(start, result.Length - start);
            var at = written.IndexOf("using ", StringComparison.Ordinal);
            var end = written.LastIndexOf(';');
            if (at < 0 || end < at)
            {
                return null;
            }

            result.Length = start;
            result.Append(written[..at]).Append("using (").Append(written[(at + "using ".Length)..end].TrimStart()).Append(')').Append(written[(end + 1)..]).Append(indent).Append('{').Append(newLine);
            closes.Push(indent + "}" + newLine);
            indent += "    ";
        }

        Take(before.Lines.GetLineFromPosition(body.CloseBraceToken.SpanStart).LineNumber - 1);
        foreach (var close in closes)
        {
            result.Append(close);
        }

        return result.ToString();
    }

    /// <summary>The lines that begin inside a string: their spaces are the string's.</summary>
    private static HashSet<int> InsideTokens(SyntaxNode body, SourceText text)
    {
        var lines = new HashSet<int>();
        foreach (var span in body.DescendantTokens().Where(token => token.Text.Contains('\n', StringComparison.Ordinal)).Select(token => token.Span)
                     .Concat(body.DescendantNodes().OfType<InterpolatedStringExpressionSyntax>().Select(node => node.Span)))
        {
            var (first, last) = (text.Lines.GetLineFromPosition(span.Start).LineNumber, text.Lines.GetLineFromPosition(span.End).LineNumber);
            lines.UnionWith(Enumerable.Range(first + 1, last - first));
        }

        return lines;
    }
}
