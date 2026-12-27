using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Editing;

namespace FusionModules.CodeFixes;

/// <summary>
/// The edits more than one fix makes.
/// </summary>
internal static class SyntaxEditing
{
    /// <summary>
    /// The declarations that say how accessible the types are, in every file: the parts of a partial type have to say the same (CS0262), and
    /// one that says nothing follows them. Null where such a part is generated, and no edit reaches it.
    /// </summary>
    public static async Task<ILookup<DocumentId, SyntaxNode>?> AccessibilityPartsAsync(
        Solution solution, SyntaxNode reported, IEnumerable<ISymbol> types, CancellationToken cancellationToken)
    {
        var parts = new List<(DocumentId Document, SyntaxNode Part)>();
        foreach (var type in types)
        {
            var declared = new List<SyntaxNode>();
            foreach (var reference in type.DeclaringSyntaxReferences)
            {
                declared.Add(await reference.GetSyntaxAsync(cancellationToken).ConfigureAwait(false));
            }

            var saying = declared.FindAll(part => part is MemberDeclarationSyntax { Modifiers: var modifiers } &&
                modifiers.Any(modifier => modifier.Kind() is SyntaxKind.PublicKeyword or SyntaxKind.InternalKeyword or SyntaxKind.ProtectedKeyword or SyntaxKind.PrivateKeyword or SyntaxKind.FileKeyword));
            if (saying.Count == 0)
            {
                saying.Add(declared.Find(part => part == reported) ?? declared[0]);
            }

            foreach (var part in saying)
            {
                if (solution.GetDocument(part.SyntaxTree) is not { } document)
                {
                    return null;
                }

                parts.Add((document.Id, part));
            }
        }

        return parts.ToLookup(part => part.Document, part => part.Part);
    }

    /// <summary>
    /// The solution with each of the declarations of that accessibility. Through the generator rather than by swapping tokens: it knows every
    /// spelling of accessibility, and keeps the doc comment and the blank line above it where they were.
    /// </summary>
    public static async Task<Solution> WithAccessibilityAsync(Solution solution, ILookup<DocumentId, SyntaxNode> parts, Accessibility accessibility, CancellationToken cancellationToken)
    {
        foreach (var group in parts)
        {
            if (solution.GetDocument(group.Key) is not { } document || await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false) is not { } root)
            {
                continue;
            }

            // The rewritten node, not the original: a container's rewrite has to carry the nested type's along with it.
            var generator = SyntaxGenerator.GetGenerator(document);
            solution = solution.WithDocumentSyntaxRoot(group.Key, root.ReplaceNodes(group, (_, rewritten) => generator.WithAccessibility(rewritten, accessibility)));
        }

        return solution;
    }

    /// <summary>Where the comments directly above a statement or a declaration begin, its documentation among them: those with no blank line between.</summary>
    public static int CommentsStart(SyntaxNode node)
    {
        var start = node.SpanStart;
        var trivia = node.GetLeadingTrivia();
        var commented = true;
        for (var i = trivia.Count - 1; i >= 0; i--)
        {
            var current = trivia[i];
            if (current.IsKind(SyntaxKind.WhitespaceTrivia))
            {
                continue;
            }

            if (current.IsKind(SyntaxKind.EndOfLineTrivia))
            {
                if (!commented)
                {
                    break;
                }

                commented = false;
            }
            else if (current.IsKind(SyntaxKind.SingleLineCommentTrivia) || current.IsKind(SyntaxKind.MultiLineCommentTrivia) ||
                     current.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia) || current.IsKind(SyntaxKind.MultiLineDocumentationCommentTrivia))
            {
                start = current.FullSpan.Start;
                commented = true;
            }
            else
            {
                break;
            }
        }

        return start;
    }

    /// <summary>
    /// Adds <c>[assembly: <paramref name="attribute"/>]</c> after the usings, before everything
    /// else, which is where a reader expects it.
    /// </summary>
    /// <param name="document">The document to change.</param>
    /// <param name="unit">Its root.</param>
    /// <param name="attribute">An attribute list from <see cref="SyntaxGenerator.Attribute(string, SyntaxNode[])"/>,
    /// whose name is fully qualified: an assembly-level attribute sits above any file-scoped
    /// namespace, where a bare name would not bind.</param>
    public static Document AddAssemblyAttribute(Document document, CompilationUnitSyntax unit, SyntaxNode attribute)
    {
        var list = ((AttributeListSyntax)attribute)
            .WithTarget(SyntaxFactory.AttributeTargetSpecifier(SyntaxFactory.Token(SyntaxKind.AssemblyKeyword)))
            .NormalizeWhitespace(elasticTrivia: true)
            // Set after normalisation, which discards trivia applied before it. One line break:
            // whatever separated the usings from the first declaration is still there below.
            // Taken from the document rather than left to the formatter, whose default is the
            // machine's: a line feed injected into a carriage-return line feed file, or the other
            // way round, leaves a mixed-ending line nobody asked for.
            .WithTrailingTrivia(SyntaxFactory.EndOfLine(ModuleEditing.LineBreakOf(unit)));

        return document.WithSyntaxRoot(unit.AddAttributeLists(list));
    }

    /// <summary>
    /// Adds <c>using <paramref name="namespaceName"/>;</c> after the existing usings, unless the
    /// namespace is already in scope at <paramref name="position"/> — by a using in the file, a
    /// global using or an implicit one.
    /// </summary>
    /// <param name="unit">The root to change.</param>
    /// <param name="model">A semantic model of the document <paramref name="unit"/> came from.</param>
    /// <param name="position">Where the namespace's members are used, in that document.</param>
    /// <param name="namespaceName">The namespace to import.</param>
    public static CompilationUnitSyntax AddUsingIfMissing(
        CompilationUnitSyntax unit,
        SemanticModel model,
        int position,
        string namespaceName) =>
        ModuleEditing.EnsureUsings(unit, model, position, [namespaceName]);
}
