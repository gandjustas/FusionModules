using System.Collections.Immutable;
using System.Composition;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Editing;
using FusionModules.Analyzers;

namespace FusionModules.CodeFixes;

/// <summary>
/// Makes a hub's client interface reachable from SignalR's generated proxy (MOD0010).
/// </summary>
/// <remarks>
/// Two ways out, and the order matters. Granting the proxy's assembly access to internals is one
/// line, ends there, and leaves the module's surface exactly as MOD0001 wants it. Making the
/// interface public is the other, and it is deliberately incomplete: the compiler then walks you
/// through the interface's signatures with CS0050 and CS0051, and every type it names goes public
/// with it.
/// </remarks>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(HubClientReachableCodeFixProvider)), Shared]
public sealed class HubClientReachableCodeFixProvider : CodeFixProvider
{
    private const string InternalsVisibleToAttributeName = "System.Runtime.CompilerServices.InternalsVisibleTo";

    /// <inheritdoc />
    public override ImmutableArray<string> FixableDiagnosticIds => ImmutableArray.Create(Diagnostics.HubClientTypeMustBeReachableId);

    /// <inheritdoc />
    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    /// <inheritdoc />
    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return;
        }

        foreach (var diagnostic in context.Diagnostics)
        {
            if (root.FindNode(diagnostic.Location.SourceSpan) is not BaseTypeDeclarationSyntax declaration)
            {
                continue;
            }

            context.RegisterCodeFix(
                CodeAction.Create(
                    "Grant SignalR's proxy access to internals",
                    cancellationToken => GrantAccessAsync(context.Document, cancellationToken),
                    equivalenceKey: nameof(GrantAccessAsync)),
                diagnostic);

            // The whole chain, not just the reported type. MOD0010 reports a public interface nested
            // in an internal one, because the proxy outside the assembly cannot see it either way —
            // and there the type to change is the container.
            var solution = context.Document.Project.Solution;
            var chain = new List<ISymbol>();
            for (var type = (await context.Document.GetSemanticModelAsync(context.CancellationToken).ConfigureAwait(false))?.GetDeclaredSymbol(declaration, context.CancellationToken);
                 type is not null;
                 type = type.ContainingType)
            {
                if (type.DeclaredAccessibility != Accessibility.Public)
                {
                    chain.Add(type);
                }
            }

            if (chain.Count == 0 ||
                await SyntaxEditing.AccessibilityPartsAsync(solution, declaration, chain, context.CancellationToken).ConfigureAwait(false) is not { } parts)
            {
                continue;
            }

            context.RegisterCodeFix(
                CodeAction.Create(
                    "Make public",
                    cancellationToken => SyntaxEditing.WithAccessibilityAsync(solution, parts, Accessibility.Public, cancellationToken),
                    equivalenceKey: "MakePublicAsync"),
                diagnostic);
        }
    }

    private static async Task<Document> GrantAccessAsync(Document document, CancellationToken cancellationToken)
    {
        if (await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false) is not CompilationUnitSyntax unit)
        {
            return document;
        }

        var generator = SyntaxGenerator.GetGenerator(document);
        var attribute = generator.Attribute(
            InternalsVisibleToAttributeName,
            generator.LiteralExpression(ModuleFacts.TypedClientBuilderAssemblyName));

        return SyntaxEditing.AddAssemblyAttribute(document, unit, attribute);
    }
}
