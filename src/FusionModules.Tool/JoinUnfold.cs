using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FusionModules.Tool;

/// <summary>
/// Part of <see cref="Joiner"/>: a service's own method that is given the application itself — run-aspnetcore's
/// <c>UseApiServices(this WebApplication app)</c>. The host names none of a module's code, and a module's methods are given an
/// IApplicationBuilder and an IHostApplicationBuilder: its call compiles in neither. So the statements of such a method go in
/// place of its call, where join then puts each where it belongs; the method goes with its only call. What was an edit by
/// hand of the second case (0.15), done where the text means in the program what it means in the method.
/// </summary>
internal sealed partial class Joiner
{
    /// <summary>The lines of the services' programs that hold a method's statements: several of one place, each its own.</summary>
    private readonly HashSet<string> unfolded = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What a statement is told from another by: its place, and its text where the place holds several.</summary>
    private string PlaceOf((string Text, string Origin) item) =>
        unfolded.Contains(item.Origin) ? $"{item.Origin}\u0002{item.Text}" : item.Origin;

    /// <summary>
    /// The program's text with each call of a method of the service's own that takes the application, or its builder, replaced
    /// by the method's statements, on the call's line: every later line keeps its number. One whose statements would not mean
    /// the same there stays as it is, and a build error's Do says what to write.
    /// </summary>
    private string Unfolded(string program, string text)
    {
        // A method may call another such one: a few times over, never without end.
        for (var pass = 0; pass < 5; pass++)
        {
            if (ProgramParts.Parse(program, text).Parts is not { } parts)
            {
                return text;
            }

            var next = parts.Registrations.Concat(parts.Pipeline).Concat(parts.After)
                .Select(statement => UnfoldedAt(program, text, parts, statement)).FirstOrDefault(replaced => replaced is not null);
            if (next is null)
            {
                return text;
            }

            text = next;
        }

        return text;
    }

    private string? UnfoldedAt(string program, string text, ProgramParts parts, StatementSyntax statement)
    {
        if (statement is not ExpressionStatementSyntax { Expression: var expression } ||
            (expression is AwaitExpressionSyntax awaited ? awaited.Expression : expression) is not InvocationExpressionSyntax
            {
                Expression: MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: var receiver }, Name: IdentifierNameSyntax { Identifier.ValueText: var name } },
            } call ||
            (receiver != parts.App && receiver != parts.Builder))
        {
            return null;
        }

        var takes = receiver == parts.App ? "WebApplication" : "WebApplicationBuilder";
        var directory = Path.GetDirectoryName(program)!;
        var methods = (DeclaredIn(directory).GetValueOrDefault(name) ?? []).Distinct(StringComparer.OrdinalIgnoreCase).Where(Files.Exists)
            .SelectMany(file => CSharpSyntaxTree.ParseText(Files.ReadAllText(file), path: file).GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>())
            .Where(method => method.Identifier.ValueText == name && method.ParameterList.Parameters.FirstOrDefault()?.Modifiers.Any(SyntaxKind.ThisKeyword) == true).ToList();
        if (methods is not [var only] || only.ParameterList.Parameters[0].Type?.ToString().Split('.')[^1].TrimEnd('?') != takes ||
            StatementsFor(only, call, receiver, parts, awaits: expression is AwaitExpressionSyntax) is not { Count: > 0 } statements)
        {
            return null;
        }

        var file = only.SyntaxTree.FilePath;
        var unit = (CompilationUnitSyntax)only.SyntaxTree.GetRoot();
        var usings = unit.Usings.Select(directive => directive.ToString().Trim())
            .Concat(only.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().SelectMany(space => space.Usings.Select(directive => directive.ToString().Trim()).Append($"using {space.Name};")))
            .Except(parts.Root.Usings.Select(directive => directive.ToString().Trim()), StringComparer.Ordinal).ToList();

        var lines = text.Split('\n');
        var span = statement.GetLocation().GetLineSpan();
        var (first, last) = (span.StartLinePosition, span.EndLinePosition);
        var before = lines[first.Line][..first.Character];
        var behind = lines[last.Line][last.Character..].TrimEnd('\r');
        lines[first.Line] = before + string.Join(" ", statements) + behind + (lines[last.Line].EndsWith('\r') ? "\r" : string.Empty);
        for (var index = first.Line + 1; index <= last.Line; index++)
        {
            lines[index] = lines[index].EndsWith('\r') ? "\r" : string.Empty;
        }

        if (usings.Count > 0)
        {
            lines[0] = string.Join(" ", usings) + " " + lines[0];
        }

        var origin = $"{Relative(program)}:{(first.Line + 1).ToString(CultureInfo.InvariantCulture)}";
        unfolded.Add(origin);
        report.Notes.Add($"{origin}: {name} is given the {takes} itself, which a module's methods are not: its {(statements.Count == 1 ? "statement" : $"{statements.Count.ToString(CultureInfo.InvariantCulture)} statements")} in place of its call — {WithoutTheMethod(program, only, file)}");
        return string.Join('\n', lines);
    }

    /// <summary>The method out of its file when the call unfolded was its only one; what the note says of it.</summary>
    private string WithoutTheMethod(string program, MethodDeclarationSyntax method, string file)
    {
        var name = method.Identifier.ValueText;
        var place = $"{Relative(file)}:{(method.Identifier.GetLocation().GetLineSpan().StartLinePosition.Line + 1).ToString(CultureInfo.InvariantCulture)}";
        var uses = 0;

        // A method of the name in another project is that project's (progcoder: UseApi in each service).
        var own = ProjectOf(file);
        var others = (DeclaredIn(root).GetValueOrDefault(name) ?? []).Select(ProjectOf).Where(directory => !string.Equals(directory, own, StringComparison.OrdinalIgnoreCase)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var text in SourceTree.Files(root, "*.cs").Concat(SourceTree.Files(root, "*.razor")).Concat(SourceTree.Files(root, "*.cshtml"))
                     .Where(candidate => !others.Contains(ProjectOf(candidate))).Select(Files.ReadAllText).Where(text => text.Contains(name, StringComparison.Ordinal)))
        {
            uses += CSharpSyntaxTree.ParseText(text).GetRoot().DescendantTokens().Count(token => token.IsKind(SyntaxKind.IdentifierToken) && token.ValueText == name);
        }

        // Its declaration, and its call in the program as it is on disk.
        if (uses > 2)
        {
            return $"{place} stays, called elsewhere too";
        }

        Files.Write(file, method.SyntaxTree.GetRoot().RemoveNode(method, SyntaxRemoveOptions.KeepUnbalancedDirectives)!.ToFullString());
        return $"{place} is gone, nothing else called it";
    }

    /// <summary>The directory of the project a file is in; its own where none is found up to the solution's.</summary>
    private string ProjectOf(string file)
    {
        for (var directory = Path.GetDirectoryName(Path.GetFullPath(file)); directory is not null && directory.Length >= root.Length; directory = Path.GetDirectoryName(directory))
        {
            if (Directory.Exists(directory) && Directory.EnumerateFiles(directory, "*.csproj").Any())
            {
                return directory;
            }
        }

        return Path.GetDirectoryName(Path.GetFullPath(file))!;
    }

    /// <summary>The method's statements as the program's, each on one line, or null where they would mean something else there.</summary>
    private static List<string>? StatementsFor(MethodDeclarationSyntax method, InvocationExpressionSyntax call, string receiver, ProgramParts parts, bool awaits)
    {
        var parameters = method.ParameterList.Parameters;
        if (method.TypeParameterList is not null || awaits != method.Modifiers.Any(SyntaxKind.AsyncKeyword) || call.ArgumentList.Arguments.Count > parameters.Count - 1)
        {
            return null;
        }

        var self = parameters[0].Identifier.ValueText;
        List<StatementSyntax> statements;
        if (method.ExpressionBody is { Expression: InvocationExpressionSyntax or AwaitExpressionSyntax } arrow)
        {
            statements = [SyntaxFactory.ExpressionStatement(arrow.Expression)];
        }
        else if (method.Body is { } block)
        {
            statements = [.. block.Statements];
            if (statements.LastOrDefault() is ReturnStatementSyntax final)
            {
                statements.RemoveAt(statements.Count - 1);
                if (final.Expression is InvocationExpressionSyntax or AwaitExpressionSyntax)
                {
                    statements.Add(SyntaxFactory.ExpressionStatement(final.Expression));
                }
                else if (final.Expression is not (null or IdentifierNameSyntax))
                {
                    return null;
                }
            }
        }
        else
        {
            return null;
        }

        // Each parameter's value: the call's argument, by position or by name, or its default.
        var renames = new Dictionary<string, ExpressionSyntax>(StringComparer.Ordinal) { [self] = SyntaxFactory.IdentifierName(receiver) };
        for (var index = 1; index < parameters.Count; index++)
        {
            var argument = call.ArgumentList.Arguments.FirstOrDefault(item => item.NameColon?.Name.Identifier.ValueText == parameters[index].Identifier.ValueText) ??
                           (index <= call.ArgumentList.Arguments.Count && call.ArgumentList.Arguments[index - 1].NameColon is null ? call.ArgumentList.Arguments[index - 1] : null);
            if ((argument?.Expression ?? parameters[index].Default?.Value) is not { } value || !OwnBuilder.Simple(value) || parameters[index].Modifiers.Count > 0)
            {
                return null;
            }

            renames[parameters[index].Identifier.ValueText] = value;
        }

        // A name the method declares that the program has too, a disposal at the method's end, a return before it, a parameter
        // given another value, a member of the method's own type, a text of several lines: not the same in the program.
        var names = parts.Root.DescendantTokens().Where(token => token.IsKind(SyntaxKind.IdentifierToken)).Select(token => token.ValueText).ToHashSet(StringComparer.Ordinal);
        var siblings = method.Parent is TypeDeclarationSyntax type
            ? type.Members.SelectMany(member => member switch
            {
                MethodDeclarationSyntax other => [other.Identifier.ValueText],
                PropertyDeclarationSyntax property => [property.Identifier.ValueText],
                BaseFieldDeclarationSyntax field => field.Declaration.Variables.Select(variable => variable.Identifier.ValueText),
                BaseTypeDeclarationSyntax nested => [nested.Identifier.ValueText],
                DelegateDeclarationSyntax nested => [nested.Identifier.ValueText],
                _ => (IEnumerable<string>)[],
            }).ToHashSet(StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);
        bool Assigned(ExpressionSyntax? expression) => expression is IdentifierNameSyntax { Identifier.ValueText: var target } && renames.ContainsKey(target);
        var differs = statements.Any(statement => statement is LocalDeclarationStatementSyntax { UsingKeyword.RawKind: not 0 } or LocalFunctionStatementSyntax or LabeledStatementSyntax) ||
            statements.SelectMany(statement => statement.DescendantNodesAndSelf(node => node is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax))).Any(node => node is ReturnStatementSyntax or YieldStatementSyntax) ||
            statements.SelectMany(statement => statement.DescendantNodesAndSelf()).Any(node => node switch
            {
                VariableDeclaratorSyntax declarator => names.Contains(declarator.Identifier.ValueText) || renames.ContainsKey(declarator.Identifier.ValueText),
                SingleVariableDesignationSyntax designation => names.Contains(designation.Identifier.ValueText),
                ForEachStatementSyntax each => names.Contains(each.Identifier.ValueText),
                ParameterSyntax parameter => renames.ContainsKey(parameter.Identifier.ValueText) || parameter.Identifier.ValueText == receiver,
                AssignmentExpressionSyntax assignment => Assigned(assignment.Left),
                PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.PreIncrementExpression or (int)SyntaxKind.PreDecrementExpression } unary => Assigned(unary.Operand),
                PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.PostIncrementExpression or (int)SyntaxKind.PostDecrementExpression } unary => Assigned(unary.Operand),
                ArgumentSyntax argument => !argument.RefKindKeyword.IsKind(SyntaxKind.None) && Assigned(argument.Expression),
                ThisExpressionSyntax => true,
                IdentifierNameSyntax identifier => siblings.Contains(identifier.Identifier.ValueText) && !(identifier.Parent is MemberAccessExpressionSyntax access && access.Name == identifier) &&
                                                   identifier.Parent is not (NameColonSyntax or MemberBindingExpressionSyntax) && !renames.ContainsKey(identifier.Identifier.ValueText),
                _ => false,
            }) ||
            statements.SelectMany(statement => statement.DescendantTokens()).Any(token => token.Text.Contains('\n', StringComparison.Ordinal)) ||
            statements.Any(statement => statement.ContainsDirectives);
        if (differs)
        {
            return null;
        }

        var rewriter = new OwnBuilder.Renamer(renames);
        return [.. statements.Select(statement => OwnBuilder.Flat(InBlocks(rewriter.Visit(statement)!)))];
    }

    /// <summary>
    /// The comments inside a statement as <c>/* … */</c>, which one line can hold: the method goes, and what its owner wrote in it
    /// does not go with it. Those before the statement are left out, as a program's own are.
    /// </summary>
    private static SyntaxNode InBlocks(SyntaxNode statement)
    {
        var inside = statement.DescendantTrivia().Where(trivia => trivia.IsKind(SyntaxKind.SingleLineCommentTrivia) && statement.Span.Contains(trivia.Span)).ToList();
        return statement.ReplaceTrivia(inside, (trivia, _) => SyntaxFactory.Comment($"/* {trivia.ToString().TrimStart('/').Trim().Replace("*/", "* /", StringComparison.Ordinal)} */"));
    }

    /// <summary>A statement unfolded, as the host's program has it: over several lines where it holds a block.</summary>
    private static string Laid(string text)
    {
        var statement = SyntaxFactory.ParseStatement(text);
        return statement.DescendantNodes().OfType<BlockSyntax>().Any(block => block.Statements.Count > 0) ? statement.NormalizeWhitespace("    ", "\n").ToString() : text;
    }
}
