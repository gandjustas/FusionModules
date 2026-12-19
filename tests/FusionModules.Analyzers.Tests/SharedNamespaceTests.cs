using Microsoft.CodeAnalysis.Testing;

namespace FusionModules.Analyzers.Tests;

/// <summary>
/// A module whose types share a namespace with what the host imports (0.8 stage B, defect 5 of design.md section 7:
/// the MyWarehouse probe's MOD0004 that went away only when both groups changed namespace).
/// The compiler counts an assembly as used when an extension method of the name the host calls, in a namespace
/// the host imports, is a candidate of the call — whatever its receiver, and whichever method wins. MOD0004 asks
/// the compiler, so it reports it. modularize's steps move such a method out of the shared namespace.
/// </summary>
public class SharedNamespaceTests
{
    private const string Host = """
        using App.Application;
        class Host { static void Main() { new object().Register(); } }
        namespace App.Application { public static class HostExtensions { public static void Register(this object o) { } } }
        """;

    private static DiagnosticResult Mod0004() =>
        new DiagnosticResult(Diagnostics.HostMustNotUseModuleTypesId, Microsoft.CodeAnalysis.DiagnosticSeverity.Error).WithNoLocation().WithArguments("OrdersModule");

    [Test]
    public Task AnExtensionOfTheNameTheHostCalls_InANamespaceItImports_IsReported() =>
        AnalyzerTest.VerifyHostInOrdinaryBuildAsync<HostAnalyzer>(Host, """
            namespace App.Application
            {
                public static class OrdersExtensions { public static void Register(this string s) { } }
            }
            """,
            Mod0004());

    [Test]
    public Task AnExtensionThatCannotWin_IsReportedToo() =>
        AnalyzerTest.VerifyHostInOrdinaryBuildAsync<HostAnalyzer>(Host, """
            namespace App.Application
            {
                public static class OrdersExtensions { public static void Register(this object o, int x) { } }
            }
            """,
            Mod0004());

    [Test]
    public Task TypesInANamespaceTheHostImports_AreFine() =>
        AnalyzerTest.VerifyHostInOrdinaryBuildAsync<HostAnalyzer>("""
            using App.Application;
            class Host { static void Main() { _ = new Clock(); } }
            namespace App.Application { public class Clock { } }
            """,
            """
            namespace App.Application
            {
                public class OrderService { }
            }
            """);

    [Test]
    public Task AnExtensionOfAnotherName_IsFine() =>
        AnalyzerTest.VerifyHostInOrdinaryBuildAsync<HostAnalyzer>(Host, """
            namespace App.Application
            {
                public static class OrdersExtensions { public static void RegisterOrders(this object o) { } }
            }
            """);

    [Test]
    public Task AnExtensionOfTheNameInTheModulesOwnNamespace_IsFine() =>
        AnalyzerTest.VerifyHostInOrdinaryBuildAsync<HostAnalyzer>(Host, """
            namespace App.Orders
            {
                public static class OrdersExtensions { public static void Register(this object o, int x) { } }
            }
            """);
}
