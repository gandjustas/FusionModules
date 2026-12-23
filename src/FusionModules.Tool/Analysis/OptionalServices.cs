using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FusionModules.Tool;

/// <summary>
/// Whether code takes a service in a way that does without it: <c>GetService&lt;T&gt;()</c>, <c>IEnumerable&lt;T&gt;</c>, a constructor's
/// parameter with a default, a handler's nullable one. A module that takes a contract only so works where no module gives it.
/// </summary>
internal static class OptionalServices
{
    private enum Way
    {
        Unknown,
        Optional,
        Required,
    }

    /// <summary>True when the projects take the service, and every way they take it does without one. A way this does not know is no evidence of either.</summary>
    public static bool Only(IEnumerable<SourceProject> projects, CodeNode service)
    {
        var name = service.Name[(service.Name.Split('<')[0].LastIndexOf('.') + 1)..].Split('<')[0];
        var optional = false;
        foreach (var project in projects)
        {
            foreach (var tree in project.Compilation.SyntaxTrees)
            {
                SemanticModel? model = null;
                foreach (var use in tree.GetRoot().DescendantNodes().OfType<SimpleNameSyntax>().Where(n => n.Identifier.ValueText == name))
                {
                    var way = WayOf(use);
                    if (way == Way.Unknown)
                    {
                        continue;
                    }

                    model ??= project.Compilation.GetSemanticModel(tree);
                    if (model.GetSymbolInfo(use).Symbol is not INamedTypeSymbol type || CodeFacts.Id(type.OriginalDefinition) != service.Id)
                    {
                        continue;
                    }

                    if (way == Way.Required)
                    {
                        return false;
                    }

                    optional = true;
                }
            }
        }

        return optional;
    }

    private static Way WayOf(SimpleNameSyntax use)
    {
        SyntaxNode type = use;
        while (type.Parent is QualifiedNameSyntax or AliasQualifiedNameSyntax)
        {
            type = type.Parent;
        }

        var nullable = type.Parent is NullableTypeSyntax;
        if (nullable)
        {
            type = type.Parent!;
        }

        switch (type.Parent)
        {
            case ParameterSyntax parameter:
                return Taken(parameter, nullable);
            case PropertyDeclarationSyntax property when property.AttributeLists.SelectMany(l => l.Attributes).Any(a => a.Name.ToString().Split('.')[^1] is "Inject" or "InjectAttribute"):
                return Way.Required;
            case TypeArgumentListSyntax { Parent: GenericNameSyntax generic }:
                return generic.Identifier.ValueText switch
                {
                    "GetService" or "GetServices" or "GetKeyedService" or "GetKeyedServices" => Way.Optional,
                    "GetRequiredService" or "GetRequiredKeyedService" => Way.Required,
                    // The container gives an empty one when nothing is registered.
                    "IEnumerable" when Parameter(generic) is not null => Way.Optional,
                    _ => Way.Unknown,
                };
            default:
                return Way.Unknown;
        }
    }

    private static ParameterSyntax? Parameter(SyntaxNode type)
    {
        while (type.Parent is QualifiedNameSyntax or AliasQualifiedNameSyntax or NullableTypeSyntax)
        {
            type = type.Parent;
        }

        return type.Parent as ParameterSyntax;
    }

    /// <summary>A constructor's parameter is resolved whatever its annotation says, unless it has a default; a minimal API's handler may do without a nullable one.</summary>
    private static Way Taken(ParameterSyntax parameter, bool nullable)
    {
        if (parameter.Default is not null)
        {
            return Way.Optional;
        }

        return nullable && parameter.Parent?.Parent is not (ConstructorDeclarationSyntax or TypeDeclarationSyntax) ? Way.Optional : Way.Required;
    }
}
