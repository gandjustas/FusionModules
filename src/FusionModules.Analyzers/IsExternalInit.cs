namespace System.Runtime.CompilerServices;

/// <summary>Lets netstandard2.0 code declare <c>init</c> accessors; the compiler only needs the type to exist.</summary>
#pragma warning disable S2094 // The compiler needs the type for init accessors on netstandard2.0; it has no members.
internal static class IsExternalInit
{
}
