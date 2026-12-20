using System.Collections.Immutable;
using System.Composition;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using FusionModules.Analyzers;

namespace FusionModules.CodeFixes;

/// <summary>
/// The fix for MOD0015: the program's own registrations and endpoints move into a module of the
/// same project, so that <c>dotnet format</c> can run the conversion.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(ProgramToModuleCodeFixProvider)), Shared]
public sealed class ProgramToModuleCodeFixProvider : CodeFixProvider
{
    internal const string Title = "Move this project's own registrations into a module";

    /// <inheritdoc />
    public override ImmutableArray<string> FixableDiagnosticIds => ImmutableArray.Create(Diagnostics.ProgramCanBecomeModuleId);

    private static readonly FixAllProvider FixAll = new DocumentByDocumentFixAll(Title, nameof(ProgramToModuleCodeFixProvider), (document, cancellationToken) => ProgramToModule.ConvertAsync(document, cancellationToken));

    /// <inheritdoc />
    public override FixAllProvider GetFixAllProvider() => FixAll;

    /// <inheritdoc />
    public override Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        // The diagnostic is the gate; the plan, with the solution in view, is made once, when the
        // fix runs. It may find that a project reference the analyzer counted is shared, and leave
        // the solution as it was.
        foreach (var diagnostic in context.Diagnostics)
        {
            context.RegisterCodeFix(
                CodeAction.Create(
                    Title,
                    cancellationToken => ProgramToModule.ConvertAsync(context.Document, cancellationToken),
                    equivalenceKey: nameof(ProgramToModuleCodeFixProvider)),
                diagnostic);
        }

        return Task.CompletedTask;
    }
}
