using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FusionModules.Tool;

/// <summary>
/// Part of <see cref="Compatibility"/>: what the syntax of a source says about authentication schemes
/// and endpoint names — calls and arguments as the compiler reads them, not text: a comment or a
/// string is no registration, an argument on the next line is still the argument, and a name given by
/// nameof or a constant has its value.
/// </summary>
internal static partial class Compatibility
{
    /// <summary>The handlers' registration methods, by the handler each registers.</summary>
    private static readonly Dictionary<string, string> SchemeMethods = new(StringComparer.Ordinal)
    {
        ["AddJwtBearer"] = "JwtBearer",
        ["AddCookie"] = "Cookie",
        ["AddOpenIdConnect"] = "OpenIdConnect",
        ["AddNegotiate"] = "Negotiate",
        ["AddCertificate"] = "Certificate",
        ["AddScheme"] = "Scheme",
    };

    /// <summary>The methods that name an endpoint.</summary>
    private static readonly HashSet<string> NamingMethods = new(StringComparer.Ordinal) { "WithName" };

    /// <summary>The methods that link to an endpoint by its name.</summary>
    private static readonly HashSet<string> LinkingMethods = new(StringComparer.Ordinal)
    {
        "CreatedAtRoute", "AcceptedAtRoute", "RedirectToRoute", "RedirectToRoutePermanent", "RedirectToRoutePreserveMethod",
        "RedirectToRoutePermanentPreserveMethod", "RouteUrl", "Link", "GetPathByName", "GetUriByName",
    };

    /// <summary>
    /// The lines of a file (0-based) whose call registers the scheme of this name: by the name, by a
    /// constant of that value, by the handler's Defaults constant, or as the handler's default.
    /// </summary>
    private static IEnumerable<int> SchemeRegistrations(SourceFiles files, string file, string name, ConfigReads reads)
    {
        var tree = files.Tree(file);
        foreach (var call in tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (MethodName(call) is not { } method || !SchemeMethods.TryGetValue(method.Identifier.ValueText, out var handler))
            {
                continue;
            }

            var first = call.ArgumentList.Arguments.FirstOrDefault()?.Expression;
            var registers = first switch
            {
                null or LambdaExpressionSyntax => PackageRules.DefaultScheme(handler, name),
                MemberAccessExpressionSyntax access when access.ToString().EndsWith("Defaults.AuthenticationScheme", StringComparison.Ordinal) =>
                    PackageRules.SchemeConstant(access.ToString().Split('.')[^2] + ".AuthenticationScheme", name),
                _ when Value(first, reads) is { } value => value == name,
                // An options instance or a delegate by name: the handler's default.
                IdentifierNameSyntax => PackageRules.DefaultScheme(handler, name),
                _ => false,
            };
            if (registers)
            {
                yield return method.GetLocation().GetLineSpan().StartLinePosition.Line;
            }
        }
    }

    /// <summary>Whether a file's text calls one of the registration methods at all: no tree for the others.</summary>
    private static bool MayRegister(SourceFiles files, string file) =>
        files.Lines(file).Any(line => SchemeMethods.Keys.Any(method => line.Contains(method, StringComparison.Ordinal)));

    /// <summary>Whether a file's text names or links by a name at all: no tree for the others.</summary>
    private static bool MayName(SourceFiles files, string file) =>
        files.Lines(file).Any(line => line.Contains("Name", StringComparison.Ordinal) || LinkingMethods.Any(method => line.Contains(method, StringComparison.Ordinal)));

    /// <summary>A use of an endpoint name: naming the endpoint, or linking to it; its value where it has one.</summary>
    /// <param name="Line">The line (0-based) the name's expression starts on.</param>
    /// <param name="Column">Where in the line it starts, and its length; -1 where it spans lines.</param>
    private sealed record NameUse(int Line, int Column, int Length, string? Value, bool Naming);

    /// <summary>Every use of an endpoint name in a file: WithName, Name = in an attribute, and the calls that link by name.</summary>
    private static List<NameUse> EndpointNameUses(SourceFiles files, string file, ConfigReads reads)
    {
        var uses = new List<NameUse>();
        var root = files.Tree(file).GetRoot();
        foreach (var call in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            var method = MethodName(call)?.Identifier.ValueText;
            if (method is null || (!NamingMethods.Contains(method) && !LinkingMethods.Contains(method)))
            {
                continue;
            }

            var arguments = call.ArgumentList.Arguments;
            // The name: by its parameter's name, else the first argument that is a name (GetPathByName's first is the HttpContext).
            var argument = arguments.FirstOrDefault(argument => argument.NameColon?.Name.Identifier.ValueText is "endpointName" or "routeName")
                           ?? (NamingMethods.Contains(method) ? arguments.FirstOrDefault() : arguments.FirstOrDefault(argument => Value(argument.Expression, reads) is not null));
            if (argument is not null)
            {
                uses.Add(Use(argument.Expression, NamingMethods.Contains(method), reads));
            }
        }

        foreach (var attribute in root.DescendantNodes().OfType<AttributeArgumentSyntax>())
        {
            if (attribute.NameEquals?.Name.Identifier.ValueText == "Name" && attribute.Parent?.Parent is AttributeSyntax owner &&
                (owner.Name.ToString().StartsWith("Http", StringComparison.Ordinal) || owner.Name.ToString().EndsWith("Route", StringComparison.Ordinal)))
            {
                uses.Add(Use(attribute.Expression, true, reads));
            }
        }

        return uses;
    }

    private static NameUse Use(ExpressionSyntax expression, bool naming, ConfigReads reads)
    {
        var span = expression.GetLocation().GetLineSpan();
        var oneLine = span.StartLinePosition.Line == span.EndLinePosition.Line;
        return new NameUse(span.StartLinePosition.Line, oneLine ? span.StartLinePosition.Character : -1, oneLine ? expression.Span.Length : 0, Value(expression, reads), naming);
    }

    /// <summary>The string an expression is, where its syntax tells: a literal, nameof, a string constant of the solution.</summary>
    private static string? Value(ExpressionSyntax expression, ConfigReads reads) => expression switch
    {
        LiteralExpressionSyntax literal when literal.IsKind(SyntaxKind.StringLiteralExpression) => literal.Token.ValueText,
        InvocationExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "nameof" } } nameOf when nameOf.ArgumentList.Arguments.Count == 1 =>
            nameOf.ArgumentList.Arguments[0].Expression switch
            {
                IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
                MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
                _ => null,
            },
        IdentifierNameSyntax or MemberAccessExpressionSyntax => reads.Constant(expression.ToString()),
        _ => null,
    };

    /// <summary>The name of the method a call calls: x.Method(...), Method(...), x.Method&lt;T&gt;(...).</summary>
    private static SimpleNameSyntax? MethodName(InvocationExpressionSyntax call) => call.Expression switch
    {
        MemberAccessExpressionSyntax access => access.Name,
        SimpleNameSyntax name => name,
        _ => null,
    };
}
