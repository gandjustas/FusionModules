using System.Collections.Immutable;
using System.Composition;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using FusionModules.Analyzers;

namespace FusionModules.CodeFixes;

/// <summary>
/// Makes a public type in a module internal (MOD0001).
/// </summary>
/// <remarks>
/// The fix that matters most during a migration. A service converted into a module has every one
/// of its types public, and Fix All turns that into one operation rather than a hundred.
/// </remarks>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(MakeTypeInternalCodeFixProvider)), Shared]
public sealed class MakeTypeInternalCodeFixProvider : CodeFixProvider
{
    /// <inheritdoc />
    public override ImmutableArray<string> FixableDiagnosticIds => ImmutableArray.Create(Diagnostics.ModuleMustNotExposePublicTypesId);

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
            if (root.FindNode(diagnostic.Location.SourceSpan) is not MemberDeclarationSyntax declaration ||
                declaration is not (BaseTypeDeclarationSyntax or DelegateDeclarationSyntax))
            {
                continue;
            }

            // Every part of a partial type, in whichever file: one left public does not compile beside an internal one.
            var solution = context.Document.Project.Solution;
            if ((await context.Document.GetSemanticModelAsync(context.CancellationToken).ConfigureAwait(false))?.GetDeclaredSymbol(declaration, context.CancellationToken) is not { } type ||
                await SyntaxEditing.AccessibilityPartsAsync(solution, declaration, [type], context.CancellationToken).ConfigureAwait(false) is not { } parts)
            {
                continue;
            }

            context.RegisterCodeFix(
                CodeAction.Create(
                    "Make internal",
                    cancellationToken => SyntaxEditing.WithAccessibilityAsync(solution, parts, Accessibility.Internal, cancellationToken),
                    equivalenceKey: nameof(MakeTypeInternalCodeFixProvider)),
                diagnostic);
        }
    }
}
