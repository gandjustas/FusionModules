using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace FusionModules.Analyzers;

/// <summary>
/// CA1812, "an internal class that is apparently never instantiated", for the classes a framework makes: a module's types are internal
/// (MOD0001), and no code of the module creates the module itself, its controllers or its entity configurations.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ModuleTypesSuppressor : DiagnosticSuppressor
{
    private static readonly SuppressionDescriptor MadeByTheFramework = new(
        "FMS0001", "CA1812", "ASP.NET Core creates a module and its controllers, and EF Core its entity configurations.");

    /// <inheritdoc />
    public override ImmutableArray<SuppressionDescriptor> SupportedSuppressions { get; } = ImmutableArray.Create(MadeByTheFramework);

    /// <inheritdoc />
    public override void ReportSuppressions(SuppressionAnalysisContext context)
    {
        var moduleBase = ModuleFacts.GetModuleBaseType(context.Compilation);
        if (moduleBase is null)
        {
            return;
        }

        var controller = context.Compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Mvc.ControllerBase");
        var configuration = context.Compilation.GetTypeByMetadataName("Microsoft.EntityFrameworkCore.IEntityTypeConfiguration`1");
        foreach (var diagnostic in context.ReportedDiagnostics)
        {
            if (diagnostic.Location.SourceTree is not { } tree ||
                tree.GetRoot(context.CancellationToken).FindNode(diagnostic.Location.SourceSpan).FirstAncestorOrSelf<TypeDeclarationSyntax>() is not { } declaration ||
                context.GetSemanticModel(tree).GetDeclaredSymbol(declaration, context.CancellationToken) is not INamedTypeSymbol type)
            {
                continue;
            }

            if (ModuleFacts.InheritsFrom(type, moduleBase) ||
                (controller is not null && ModuleFacts.InheritsFrom(type, controller)) ||
                (configuration is not null && type.AllInterfaces.Any(contract => SymbolEqualityComparer.Default.Equals(contract.OriginalDefinition, configuration))))
            {
                context.ReportSuppression(Suppression.Create(MadeByTheFramework, diagnostic));
            }
        }
    }
}
