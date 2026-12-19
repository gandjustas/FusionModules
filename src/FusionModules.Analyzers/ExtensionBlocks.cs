using System.Reflection;
using Microsoft.CodeAnalysis;

namespace FusionModules.Analyzers;

/// <summary>
/// C# 14's extension blocks, read through the compiler that loaded the analyzers. The analyzers are built
/// against Roslyn 4.8, the oldest compiler a consumer may have (SDK 8.0.100), whose symbols have no
/// <c>IsExtension</c>; a newer compiler's symbols do, and there an extension block is seen as one.
/// Under a compiler without them no code can declare an extension block, and both answers are "none".
/// </summary>
internal static class ExtensionBlocks
{
    private static readonly PropertyInfo? IsExtensionProperty = typeof(INamedTypeSymbol).GetProperty("IsExtension");
    private static readonly PropertyInfo? ExtensionParameterProperty = typeof(INamedTypeSymbol).GetProperty("ExtensionParameter");

    /// <summary>Whether the type is an extension block's marker type.</summary>
    public static bool IsExtension(INamedTypeSymbol? type) => type is not null && IsExtensionProperty?.GetValue(type) is true;

    /// <summary>The parameter an extension block extends — its receiver; null for any other type.</summary>
    public static IParameterSymbol? Parameter(INamedTypeSymbol type) => ExtensionParameterProperty?.GetValue(type) as IParameterSymbol;
}
