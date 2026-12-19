using System.Collections.Immutable;
using System.Composition;
using System.Threading.Tasks;
using FusionModules.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;

namespace FusionModules.CodeFixes;

/// <summary>
/// The fix for MOD0016: the entity configuration of a context's <c>OnModelCreating</c> moves into
/// <c>IEntityTypeConfiguration&lt;T&gt;</c> classes, one file per entity.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(EntityConfigurationCodeFixProvider)), Shared]
public sealed class EntityConfigurationCodeFixProvider : CodeFixProvider
{
    internal const string Title = "Move entity configuration into IEntityTypeConfiguration classes";

    /// <inheritdoc />
    public override ImmutableArray<string> FixableDiagnosticIds => ImmutableArray.Create(Diagnostics.EntityConfigurationCanMoveId);

    private static readonly FixAllProvider FixAll = new DocumentByDocumentFixAll(Title, nameof(EntityConfigurationCodeFixProvider), (document, cancellationToken) => EntityConfigurationSplit.SplitAsync(document, at: null, cancellationToken));

    /// <inheritdoc />
    public override FixAllProvider GetFixAllProvider() => FixAll;

    /// <inheritdoc />
    public override Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        foreach (var diagnostic in context.Diagnostics)
        {
            var span = diagnostic.Location.SourceSpan;
            context.RegisterCodeFix(
                CodeAction.Create(
                    Title,
                    cancellationToken => EntityConfigurationSplit.SplitAsync(context.Document, span, cancellationToken),
                    equivalenceKey: nameof(EntityConfigurationCodeFixProvider)),
                diagnostic);
        }

        return Task.CompletedTask;
    }
}
