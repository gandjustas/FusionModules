namespace FusionModules.Tool.Tests;

/// <summary>
/// A service's own method that is given the application itself: neither the host, which names none of a module's code, nor a
/// module's Configure compiles its call. Its statements go in place of it, where they mean the same.
/// </summary>
public class JoinUnfoldTests
{
    private const string HostProgram = "using FusionModules;\n\nvar builder = WebApplication.CreateBuilder(args);\n\nvar app = builder.Build();\n\napp.UseModuleRouting();\n\nawait app.RunAsync();\n";

    private static async Task<(string Host, string? Extensions, JoinReport Report)> JoinAsync(string call, string members, string? other = null, string top = "")
    {
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Ordering/Ordering.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <PropertyGroup>\n    <ImplicitUsings>enable</ImplicitUsings>\n  </PropertyGroup>\n</Project>\n"),
            ("Ordering/Module.cs", "using FusionModules;\n\nnamespace Ordering.API;\n\ninternal sealed class Module : ModuleBase\n{\n}\n"),
            ("Ordering/DependencyInjection.cs", $"using HealthChecks.UI.Client;\n\nnamespace Ordering.API;\n\npublic static class DependencyInjection\n{{\n    public static IServiceCollection AddApiServices(this IServiceCollection services) => services;\n\n{members}\n}}\n"),
            ("Basket/Basket.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Basket/Api.cs", "public static class Api\n{\n    public static void UseApiServices(this WebApplication app) { }\n\n    public static void Again(WebApplication app) => app.UseApiServices();\n}\n"),
            ("Ordering/Other.cs", $"namespace Ordering.API;\n\npublic static class Other\n{{\n{other}\n}}\n"),
            ("Ordering/Program.cs", $"using Ordering.API;\n{top}\nvar builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddApiServices();\nvar app = builder.Build();\n{call}\napp.MapGet(\"/last\", () => 1);\napp.Run();\n"));

        var joiner = Joiner.Over(fixture.Root);
        var overlay = new Overlay();
        Files.Overlay = overlay;
        try
        {
            var held = joiner.Programs(fixture["Host/Host.csproj"], [(new HostInfo { Service = "Ordering", Project = "Ordering/Ordering.csproj" }, new ProjectInfo { Path = "Ordering/Ordering.csproj", Name = "Ordering" })]);
            await Assert.That(held).IsTrue().Because(string.Join("\n", joiner.Report.Problems.Select(problem => problem.OneLine)));
            return (Files.ReadAllText(fixture["Host/Program.cs"]), Files.ReadAllText(fixture["Ordering/DependencyInjection.cs"]), joiner.Report);
        }
        finally
        {
            Files.Overlay = null;
        }
    }

    [Test]
    public async Task AMethodGivenTheApplication_IsItsStatements_EachInItsPlace_AndIsGone()
    {
        // run-aspnetcore's Ordering.API, the second case (0.15): 16 lines written by hand for 38.
        var (host, extensions, report) = await JoinAsync("app.UseApiServices();", """
                public static WebApplication UseApiServices(this WebApplication web)
                {
                    web.MapCarter();

                    web.UseExceptionHandler(options => { });
                    web.UseHealthChecks("/health",
                        new HealthCheckOptions
                        {
                            ResponseWriter = UIResponseWriter.WriteHealthCheckUIResponse
                        });

                    return web;
                }
            """);

        await Assert.That(host).Contains("\napp.MapCarter();\n").And.Contains("\napp.UseExceptionHandler(options => { });\n").And.Contains("using HealthChecks.UI.Client;")
            .And.Contains("app.UseHealthChecks(\"/health\", new HealthCheckOptions { ResponseWriter = UIResponseWriter.WriteHealthCheckUIResponse });").And.DoesNotContain("UseApiServices").And.DoesNotContain("web.");
        // The exception handler before the rest, as any program's; the method's others in their order.
        await Assert.That(host.IndexOf("UseExceptionHandler", StringComparison.Ordinal)).IsLessThan(host.IndexOf("UseHealthChecks", StringComparison.Ordinal));
        await Assert.That(host.IndexOf("MapCarter", StringComparison.Ordinal)).IsLessThan(host.IndexOf("/last", StringComparison.Ordinal));
        await Assert.That(extensions).DoesNotContain("UseApiServices").And.Contains("AddApiServices");
        await Assert.That(report.Said()).Contains("Ordering/Program.cs:6: UseApiServices is given the WebApplication itself, which a module's methods are not: its 3 statements in place of its call — Ordering/DependencyInjection.cs:9 is gone, nothing else called it");
    }

    [Test]
    public async Task ItsArguments_AreItsParameters_AndAMethodItCalls_IsUnfoldedToo()
    {
        var (host, extensions, _) = await JoinAsync("app.UseApi(\"/v1\");", """
                public static void UseApi(this WebApplication app, string prefix, int limit = 5) => app.UseInner(prefix, limit);

                public static void UseInner(this WebApplication app, string path, int count)
                {
                    app.MapGet(path, () =>
                    {
                        // One more than asked for.
                        var next = count + 1;
                        return next;
                    });
                }
            """);

        await Assert.That(host).Contains("app.MapGet(\"/v1\", () =>\n{ /* One more than asked for. */\n    var next = 5 + 1;\n    return next;\n});");
        await Assert.That(extensions).DoesNotContain("UseApi(").And.DoesNotContain("UseInner");
    }

    [Test]
    [Arguments("a disposal at the method's end", "using var scope = app.Services.CreateScope();\n        app.UseX();", "")]
    [Arguments("a return before its end", "if (app.Environment.IsDevelopment()) { return; }\n        app.UseX();", "")]
    [Arguments("a member of its own type", "app.UseX(Prefix);", "")]
    [Arguments("a name the program has", "var taken = 1;\n        app.UseX(taken);", "var taken = 2;")]
    [Arguments("a parameter given another value", "path = \"/\" + path;\n        app.UseX(path);", "")]
    public async Task WhereItsTextMeansSomethingElse_TheCallStays(string because, string body, string top)
    {
        var (host, extensions, report) = await JoinAsync("app.UseApi(\"v1\");", $"    private const string Prefix = \"/x\";\n\n    public static void UseApi(this WebApplication app, string path)\n    {{\n        {body}\n    }}", top: top);

        await Assert.That(host).Contains("app.UseApi(\"v1\");").Because(because);
        await Assert.That(extensions).Contains("UseApi(this WebApplication app");
        await Assert.That(report.Said()).DoesNotContain(note => note.Contains("in place of its call", StringComparison.Ordinal));
    }

    [Test]
    public async Task AMethodCalledElsewhereToo_Stays()
    {
        var (host, extensions, report) = await JoinAsync("app.UseApi();", "    public static void UseApi(this WebApplication app)\n    {\n        app.UseX();\n    }",
            other: "    public static void Again(WebApplication app) => app.UseApi();");

        await Assert.That(host).Contains("app.UseX();");
        await Assert.That(extensions).Contains("UseApi(this WebApplication app)");
        await Assert.That(report.Said()).Contains(note => note.EndsWith("Ordering/DependencyInjection.cs:9 stays, called elsewhere too", StringComparison.Ordinal));
    }
}
