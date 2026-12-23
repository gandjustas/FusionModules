using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FusionModules.Tool;

/// <summary>
/// A program whose builder a method of the solution's makes — mgms' <c>var builder =
/// MinigmzHost.CreateBuilder(args, DbTlsMode.VerifyServerCertificate);</c>, which calls
/// <c>WebApplication.CreateBuilder(args)</c> and then sets the console's encoding, adds configuration
/// sources, turns on ValidateOnBuild and adds the service defaults. join reads a program that makes its
/// builder with <c>WebApplication.CreateBuilder</c>; the method's statements are what the builder is,
/// and they must not be lost. Where the method is the solution's and plain — one
/// <c>WebApplication.CreateBuilder</c> of its <c>string[]</c> parameter, <c>return builder;</c> last,
/// parameters used by name, arguments simple —, join puts its body in place of the call, on that
/// call's line, so that every later line keeps its number; otherwise a problem says what to write.
/// </summary>
internal static class OwnBuilder
{
    /// <summary>What became of the program's text: the same, the method inlined with a note, or a refusal with its line.</summary>
    internal sealed record Result(string Text, string? Note, (string Why, string Do)? Refused, int Line);

    public static Result Inline(string text, Func<IEnumerable<string>> sources)
    {
        var root = CSharpSyntaxTree.ParseText(text).GetCompilationUnitRoot();
        var statements = root.Members.OfType<GlobalStatementSyntax>().Select(global => global.Statement).ToList();
        if (statements.Count == 0 || statements.Any(statement => statement.DescendantNodes().OfType<MemberAccessExpressionSyntax>()
                .Any(access => access.Expression.ToString() == "WebApplication" && access.Name.Identifier.ValueText is "CreateBuilder" or "CreateSlimBuilder" or "CreateEmptyBuilder")))
        {
            return new(text, null, null, 0);
        }

        // var builder = Something.CreateBuilder(args, …); … var app = builder.Build();
        var create = statements.OfType<LocalDeclarationStatementSyntax>().FirstOrDefault(declaration =>
            declaration.Declaration.Variables.Count == 1 &&
            declaration.Declaration.Variables[0].Initializer?.Value is InvocationExpressionSyntax &&
            statements.OfType<LocalDeclarationStatementSyntax>().Any(build => build.Declaration.Variables.Count == 1 &&
                build.Declaration.Variables[0].Initializer?.Value is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Build" } access } &&
                access.Expression.ToString() == declaration.Declaration.Variables[0].Identifier.ValueText));
        if (create is null)
        {
            return new(text, null, null, 0);
        }

        var variable = create.Declaration.Variables[0];
        var call = (InvocationExpressionSyntax)variable.Initializer!.Value;
        var name = call.Expression switch
        {
            MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
            SimpleNameSyntax simple => simple.Identifier.ValueText,
            _ => null,
        };
        var line = create.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
        if (name is null)
        {
            return new(text, null, null, 0);
        }

        // A worker's Host.CreateApplicationBuilder(args): WebApplication.CreateBuilder(args) sets up the same
        // configuration, logging and services, and a web host besides — join reads it so, on the call's line
        // (progcoder 2, round 4: "write what Host.CreateApplicationBuilder does … every statement of it" was
        // not the solution's code to write, eleven times).
        if (call.Expression.ToString() is "Host.CreateApplicationBuilder" or "Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder" &&
            call.ArgumentList.Arguments is { Count: 0 } or [{ NameColon: null, Expression: IdentifierNameSyntax }])
        {
            var span = call.Span;
            var replaced = $"WebApplication.CreateBuilder{call.ArgumentList}";
            return new(text[..span.Start] + replaced + text[span.End..],
                $"{call}: read as {replaced} — the same configuration, logging and services, and a web host besides",
                null, 0);
        }

        var found = Find(name, sources());
        if (found is null && call.Expression.ToString().EndsWith("Host.CreateApplicationBuilder", StringComparison.Ordinal))
        {
            return new(text, null, (
                $"the builder is made by {call}, with settings join does not read as WebApplication.CreateBuilder's",
                $"Make this program's builder WebApplication.CreateBuilder's, with what the settings of {call.Expression} set; then run join again."), line);
        }

        if (found is null)
        {
            return new(text, null, (
                $"the builder is made by {call.Expression}(…), which is not the solution's code join can read: join reads a program that makes its builder with WebApplication.CreateBuilder(...)",
                $"Make this program's builder WebApplication.CreateBuilder's, with what {call.Expression} does to it; then run join again."), line);
        }

        var (method, usings, methodFile) = found.Value;

        // A body whose text in the program would not mean what it means in the method — a parameter assigned,
        // passed by ref or out, or captured by a lambda; a local of its own beside the program's —: join does not
        // write it. mgms' sharedDbTls = builder.Configuration.GetValue(…, sharedDbTls) became
        // DbTlsMode.Permissive = …, CS0131 in the program join wrote.
        if (Unsafe(method, Path.GetFileName(methodFile)) is { } unsafeWhy)
        {
            return new(text, null, (
                $"the builder is made by {call.Expression}(…), whose body {unsafeWhy}: put in the program in place of the call, its text would not mean what it means in the method, so join does not put it there",
                $"Make this program write its builder as {name} makes it, in place of the call; then run join again."), line);
        }

        if (Plain(method, call, variable.Identifier.ValueText) is not { } body)
        {
            return new(text, null, (
                $"the builder is made by {call.Expression}(…), whose body join cannot put in the program as it stands (not one WebApplication.CreateBuilder of its string[] parameter and return of it, or an argument that is not a name or a literal)",
                $"Make this program write its builder as {name} makes it, in place of the call; then run join again."), line);
        }

        // A method the body calls that only its own assembly reaches — mgms' internal AddMinigmzServiceDefaults —:
        // in the program, another assembly, the body does not build; verify said so a run later, "the module's own
        // code", and its Do moved the builder's line into a module (round 5, 1.7).
        if (Hidden(method, sources()) is { } hidden)
        {
            return new(text, null, (
                $"the builder is made by {call.Expression}(…), whose body calls {hidden.Name} — {hidden.Why} ({hidden.File}): in this program, another assembly, it is not reachable, so join does not put the body here",
                $"Make the builder's body reach {hidden.Name} from this program; then run join again."), line);
        }

        // On the call's line: every later line keeps its number. The method's usings, and its namespace,
        // go before the program's first line.
        var lines = text.Split('\n');
        var start = create.GetLocation().GetLineSpan();
        var first = start.StartLinePosition.Line;
        var last = start.EndLinePosition.Line;
        var indent = lines[first][..(lines[first].Length - lines[first].TrimStart().Length)];
        lines[first] = indent + body + (lines[last].EndsWith('\r') ? "\r" : "");
        for (var index = first + 1; index <= last; index++)
        {
            lines[index] = lines[index].EndsWith('\r') ? "\r" : "";
        }

        var present = root.Usings.Select(directive => directive.ToString().Trim()).ToHashSet(StringComparer.Ordinal);
        var missing = usings.Where(directive => !present.Contains(directive)).ToList();
        if (missing.Count > 0)
        {
            lines[0] = string.Join(" ", missing) + " " + lines[0];
        }

        var arguments = string.Join(", ", method.ParameterList.Parameters.Select(parameter => parameter.Identifier.ValueText));
        return new(string.Join('\n', lines),
            $"{call.Expression}({arguments})'s body in place of its call — WebApplication.CreateBuilder and {method.Body!.Statements.Count - 2} statement(s) of the builder's, with this program's arguments",
            null, 0);
    }

    /// <summary>
    /// A method the body calls whose every declaration in the solution's code is not public — internal or
    /// private itself, or in a type that is not public —, with why and its file's name; null otherwise.
    /// </summary>
    private static (string Name, string Why, string File)? Hidden(MethodDeclarationSyntax method, IEnumerable<string> sources)
    {
        var names = method.Body?.DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Select(invocation => invocation.Expression switch
            {
                MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
                SimpleNameSyntax simple => simple.Identifier.ValueText,
                _ => null,
            })
            .OfType<string>().ToHashSet(StringComparer.Ordinal) ?? new HashSet<string>(StringComparer.Ordinal);
        static bool Public(SyntaxTokenList modifiers) => modifiers.Any(SyntaxKind.PublicKeyword);
        var declared = new Dictionary<string, List<(bool Public, string Why, string File)>>(StringComparer.Ordinal);
        foreach (var file in sources)
        {
            var text = Files.ReadAllText(file);
            if (!names.Any(name => text.Contains(name, StringComparison.Ordinal)))
            {
                continue;
            }

            foreach (var candidate in CSharpSyntaxTree.ParseText(text).GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>().Where(candidate => names.Contains(candidate.Identifier.ValueText)))
            {
                var type = candidate.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault();
                var open = Public(candidate.Modifiers) && (type is null || type.Ancestors().OfType<TypeDeclarationSyntax>().Prepend(type).All(outer => Public(outer.Modifiers)));
                var why = !Public(candidate.Modifiers) ? $"{(candidate.Modifiers.Any(SyntaxKind.InternalKeyword) ? "internal" : "not public")}" : $"in {type!.Identifier.ValueText}, a type that is not public";
                (declared.TryGetValue(candidate.Identifier.ValueText, out var list) ? list : declared[candidate.Identifier.ValueText] = []).Add((open, why, Path.GetFileName(file)));
            }
        }

        return declared.Where(pair => pair.Value.All(item => !item.Public)).Select(pair => ((string Name, string Why, string File)?)(pair.Key, pair.Value[0].Why, pair.Value[0].File)).FirstOrDefault();
    }

    /// <summary>
    /// Why the body, put in a program in place of its call, would not mean what it means in the method — with
    /// the statement and its line in the method's file —; null when it would.
    /// </summary>
    private static string? Unsafe(MethodDeclarationSyntax method, string file)
    {
        if (method.Body is not { } body)
        {
            return null;
        }

        var parameters = method.ParameterList.Parameters.Select(parameter => parameter.Identifier.ValueText).ToHashSet(StringComparer.Ordinal);
        var returned = (body.Statements.LastOrDefault() as ReturnStatementSyntax)?.Expression?.ToString();
        string At(SyntaxNode node)
        {
            var statement = node.AncestorsAndSelf().OfType<StatementSyntax>().First();
            return $"({Flat(statement)}, at {file}:{statement.GetLocation().GetLineSpan().StartLinePosition.Line + 1})";
        }

        string? Parameter(ExpressionSyntax? expression) =>
            expression is IdentifierNameSyntax { Identifier.ValueText: var name } && parameters.Contains(name) ? name : null;

        foreach (var node in body.DescendantNodes())
        {
            switch (node)
            {
                case AssignmentExpressionSyntax assignment when Parameter(assignment.Left) is { } assigned:
                    return $"assigns its parameter '{assigned}' {At(node)}";
                case PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.PreIncrementExpression or (int)SyntaxKind.PreDecrementExpression } unary when Parameter(unary.Operand) is { } changed:
                    return $"assigns its parameter '{changed}' {At(node)}";
                case PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.PostIncrementExpression or (int)SyntaxKind.PostDecrementExpression } unary when Parameter(unary.Operand) is { } changed:
                    return $"assigns its parameter '{changed}' {At(node)}";
                case ArgumentSyntax argument when !argument.RefKindKeyword.IsKind(SyntaxKind.None) && Parameter(argument.Expression) is { } passed:
                    return $"passes its parameter '{passed}' by {argument.RefKindKeyword.ValueText} {At(node)}";
                case AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax when node.DescendantNodes().OfType<IdentifierNameSyntax>()
                        .FirstOrDefault(identifier => parameters.Contains(identifier.Identifier.ValueText) && !(identifier.Parent is MemberAccessExpressionSyntax access && access.Name == identifier)) is { } captured:
                    return $"captures its parameter '{captured.Identifier.ValueText}' in a lambda {At(node)}";
                case VariableDeclaratorSyntax declarator when declarator.Identifier.ValueText != returned && !node.Ancestors().Any(ancestor => ancestor is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax):
                    return $"declares a local of its own, '{declarator.Identifier.ValueText}' {At(node)}";
                case SingleVariableDesignationSyntax designation when !node.Ancestors().Any(ancestor => ancestor is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax):
                    return $"declares a local of its own, '{designation.Identifier.ValueText}' {At(node)}";
            }
        }

        return null;
    }

    /// <summary>The method by its name in the solution's code: static, returning a WebApplicationBuilder, with its file's usings and namespace.</summary>
    private static (MethodDeclarationSyntax Method, List<string> Usings, string File)? Find(string name, IEnumerable<string> sources)
    {
        foreach (var file in sources)
        {
            var text = Files.ReadAllText(file);
            if (!text.Contains(name, StringComparison.Ordinal) || !text.Contains("WebApplicationBuilder", StringComparison.Ordinal))
            {
                continue;
            }

            var unit = CSharpSyntaxTree.ParseText(text).GetCompilationUnitRoot();
            var method = unit.DescendantNodes().OfType<MethodDeclarationSyntax>().FirstOrDefault(candidate =>
                candidate.Identifier.ValueText == name && candidate.Modifiers.Any(SyntaxKind.StaticKeyword) &&
                candidate.ReturnType.ToString().EndsWith("WebApplicationBuilder", StringComparison.Ordinal));
            if (method is null)
            {
                continue;
            }

            var usings = unit.Usings.Select(directive => directive.ToString().Trim()).ToList();
            if (method.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().FirstOrDefault() is { } space)
            {
                usings.Add($"using {space.Name};");
            }

            return (method, usings, file);
        }

        return null;
    }

    /// <summary>
    /// The method's body as one line of the program's, the builder named as the program names it and
    /// each parameter replaced by the call's argument — or null when it is not plain.
    /// </summary>
    private static string? Plain(MethodDeclarationSyntax method, InvocationExpressionSyntax call, string builder)
    {
        if (method.Body is not { Statements: { Count: >= 2 } statements } ||
            statements[^1] is not ReturnStatementSyntax { Expression: IdentifierNameSyntax returned } ||
            method.Body.DescendantNodes(node => node is not (LambdaExpressionSyntax or LocalFunctionStatementSyntax or AnonymousMethodExpressionSyntax)).OfType<ReturnStatementSyntax>().Count() != 1)
        {
            return null;
        }

        var creates = statements.OfType<LocalDeclarationStatementSyntax>().Where(declaration => declaration.Declaration.Variables.Count == 1 &&
            declaration.Declaration.Variables[0].Initializer?.Value is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "WebApplication" }, Name.Identifier.ValueText: "CreateBuilder" } }).ToList();
        if (creates.Count != 1 || creates[0].Declaration.Variables[0].Identifier.ValueText != returned.Identifier.ValueText)
        {
            return null;
        }

        // Each parameter's value: the call's argument, by position or by name, or its default.
        var values = new Dictionary<string, ExpressionSyntax>(StringComparer.Ordinal);
        var parameters = method.ParameterList.Parameters;
        if (call.ArgumentList.Arguments.Count > parameters.Count)
        {
            return null;
        }

        for (var index = 0; index < parameters.Count; index++)
        {
            var parameter = parameters[index];
            var argument = call.ArgumentList.Arguments.FirstOrDefault(item => item.NameColon?.Name.Identifier.ValueText == parameter.Identifier.ValueText) ??
                           (index < call.ArgumentList.Arguments.Count && call.ArgumentList.Arguments[index].NameColon is null ? call.ArgumentList.Arguments[index] : null);
            var value = argument?.Expression ?? parameter.Default?.Value;
            if (value is null || !Simple(value) || parameter.Modifiers.Any(modifier => modifier.Kind() is SyntaxKind.RefKeyword or SyntaxKind.OutKeyword or SyntaxKind.ParamsKeyword))
            {
                return null;
            }

            values[parameter.Identifier.ValueText] = value;
        }

        // WebApplication.CreateBuilder of the string[] parameter, passed through as it is.
        var created = (InvocationExpressionSyntax)creates[0].Declaration.Variables[0].Initializer!.Value;
        if (created.ArgumentList.Arguments.Count != 1 || created.ArgumentList.Arguments[0].Expression is not IdentifierNameSyntax passed ||
            parameters.FirstOrDefault(parameter => parameter.Identifier.ValueText == passed.Identifier.ValueText)?.Type?.ToString() != "string[]")
        {
            return null;
        }

        var renames = new Dictionary<string, ExpressionSyntax>(values, StringComparer.Ordinal)
        {
            [returned.Identifier.ValueText] = SyntaxFactory.IdentifierName(builder),
        };
        var rewriter = new Renamer(renames);
        var body = statements.Take(statements.Count - 1).Select(statement => (StatementSyntax)rewriter.Visit(statement)!).ToList();
        body[statements.IndexOf(creates[0])] = SyntaxFactory.ParseStatement($"var {builder} = WebApplication.CreateBuilder({values[passed.Identifier.ValueText]});");
        return string.Join(" ", body.Select(statement => Flat(statement)));
    }

    /// <summary>A literal, a name, or a member access of names (DbTlsMode.VerifyServerCertificate).</summary>
    internal static bool Simple(ExpressionSyntax value) => value switch
    {
        LiteralExpressionSyntax or IdentifierNameSyntax or DefaultExpressionSyntax => true,
        MemberAccessExpressionSyntax access => Simple(access.Expression),
        PrefixUnaryExpressionSyntax { Operand: LiteralExpressionSyntax } => true,
        _ => false,
    };

    /// <summary>A statement on one line, its comments gone but for <c>/* … */</c> of one line inside it.</summary>
    internal static string Flat(SyntaxNode statement)
    {
        var bare = statement.ReplaceTrivia(statement.DescendantTrivia(descendIntoTrivia: true).Where(trivia =>
            trivia.IsKind(SyntaxKind.SingleLineCommentTrivia) ||
            (trivia.IsKind(SyntaxKind.MultiLineCommentTrivia) && (trivia.ToString().Contains('\n', StringComparison.Ordinal) || !statement.Span.Contains(trivia.Span))) ||
            trivia.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia) || trivia.IsKind(SyntaxKind.MultiLineDocumentationCommentTrivia)), (_, _) => default);
        return string.Join(" ", bare.NormalizeWhitespace().ToFullString().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(part => part.Trim()));
    }

    /// <summary>Replaces names by the program's: the builder's local, and each parameter by its argument — not a member's name after a dot.</summary>
    internal sealed class Renamer(Dictionary<string, ExpressionSyntax> renames) : CSharpSyntaxRewriter
    {
        public override SyntaxNode? VisitIdentifierName(IdentifierNameSyntax node) =>
            renames.TryGetValue(node.Identifier.ValueText, out var value) &&
            !(node.Parent is MemberAccessExpressionSyntax access && access.Name == node) &&
            node.Parent is not NameColonSyntax
                ? value.WithTriviaFrom(node)
                : base.VisitIdentifierName(node);
    }
}
