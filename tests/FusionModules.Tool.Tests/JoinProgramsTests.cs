using FusionModules.Tool.Probe;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FusionModules.Tool.Tests;

/// <summary>
/// join's steps 4 and 5 over files, in an overlay, nothing built: the services' settings and programs
/// into the host's. Cases from the seven solutions and the
/// rules of the contract: statements once, rule 11, the owner's choices as problems with places.
/// </summary>
public class JoinProgramsTests
{
    private const string HostProgram = "using FusionModules;\n\nvar builder = WebApplication.CreateBuilder(args);\n\nvar app = builder.Build();\n\napp.UseModuleRouting();\n\nawait app.RunAsync();\n\npublic partial class Program;\n";

    internal static (HostInfo, ProjectInfo) Module(string name) => (new HostInfo { Service = name, Project = $"{name}/{name}.csproj" }, new ProjectInfo { Path = $"{name}/{name}.csproj", Name = name });

    /// <summary>A module joined before: its project a library with its assembly name stated.</summary>
    private static (HostInfo, ProjectInfo) Joined(string name) =>
        (new HostInfo { Service = name, Project = $"{name}/{name}.csproj" }, new ProjectInfo { Path = $"{name}/{name}.csproj", Name = name, AssemblyName = name });

    /// <summary>A step run over the fixture in an overlay: what it returned, the overlay, the joiner's report.</summary>
    internal static (bool Held, Overlay Overlay, JoinReport Report) Run(Fixture fixture, Func<Joiner, bool> step, JoinOptions? options = null)
    {
        var joiner = Joiner.Over(fixture.Root, options);
        var overlay = new Overlay();
        Files.Overlay = overlay;
        try
        {
            var held = step(joiner);

            // Every problem with a file, a line, and one thing to do.
            foreach (var problem in joiner.Report.Problems)
            {
                if (problem.File is not { Length: > 0 } || problem.Line is not > 0 || problem.Do.Length == 0)
                {
                    throw new InvalidOperationException($"A problem without its place or its instruction: {problem.OneLine}");
                }
            }

            return (held, overlay, joiner.Report);
        }
        finally
        {
            Files.Overlay = null;
        }
    }

    [Test]
    public async Task TheServicesStatements_GoBeforeBuildAndRun_Once_UnderTheHostsNames()
    {
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Basket/Program.cs", "using Basket.Data;\nvar web = WebApplication.CreateBuilder(args);\nweb.Services.AddProblemDetails();\nweb.Services.AddHealthChecks();\nvar site = web.Build();\nsite.MapHealthChecks(\"/health\");\nsite.UseModuleRouting();\nsite.Run();\n"),
            ("Ordering/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddProblemDetails();\nvar app = builder.Build();\napp.UseRouting();\napp.MapHealthChecks(\"/ordering/health\");\nawait app.RunAsync();\n"));

        var (held, overlay, report) = Run(fixture, joiner => joiner.Programs(fixture["Host/Host.csproj"], [Module("Basket"), Module("Ordering")]));
        var text = overlay.Text(fixture["Host/Program.cs"])!.Replace("\r\n", "\n");

        await Assert.That(held).IsTrue().Because(string.Join("\n", report.Problems.Select(problem => problem.OneLine)));
        await Assert.That(text).Contains("using Basket.Data;");
        await Assert.That(System.Text.RegularExpressions.Regex.Count(text, @"AddProblemDetails\(")).IsEqualTo(1);
        await Assert.That(text.IndexOf("builder.Services.AddHealthChecks();", StringComparison.Ordinal)).IsLessThan(text.IndexOf("builder.Build()", StringComparison.Ordinal));
        await Assert.That(text.IndexOf("app.MapHealthChecks(\"/health\");", StringComparison.Ordinal)).IsLessThan(text.IndexOf("app.UseModuleRouting();", StringComparison.Ordinal));
        await Assert.That(text).Contains("app.MapHealthChecks(\"/ordering/health\");");
        await Assert.That(text).DoesNotContain("UseRouting").And.DoesNotContain("site.").And.DoesNotContain("web.");
        await Assert.That(System.Text.RegularExpressions.Regex.Count(text, @"UseModuleRouting\(")).IsEqualTo(1);
        await Assert.That(text).Contains("await app.RunAsync();").And.DoesNotContain("app.Run();");
        await Assert.That(overlay.IsDeleted(fixture["Basket/Program.cs"])).IsTrue();
        await Assert.That(overlay.IsDeleted(fixture["Ordering/Program.cs"])).IsTrue();
    }

    [Test]
    public async Task AServicesCall_ThatAMethodTheHostCallsMakesItself_DoesNotGoIntoTheHost()
    {
        // eShop: WebApp (the host) calls AddServiceDefaults, which calls AddBasicServiceDefaults first;
        // basket-api's and order-processor's programs called AddBasicServiceDefaults — join put it into the
        // host's program, two health checks "self", and marked join-health-check at the host's line.
        const string defaults = "namespace Microsoft.Extensions.Hosting;\n\npublic static class Extensions\n{\n    public static IHostApplicationBuilder AddBasicServiceDefaults(this IHostApplicationBuilder builder)\n    {\n        builder.AddDefaultHealthChecks();\n        return builder;\n    }\n\n    public static IHostApplicationBuilder AddServiceDefaults(this IHostApplicationBuilder builder)\n    {\n        builder.AddBasicServiceDefaults();\n        builder.Services.AddServiceDiscovery();\n        return builder;\n    }\n}\n";
        using var fixture = new Fixture(
            ("Host/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.AddServiceDefaults();\nvar app = builder.Build();\napp.UseModuleRouting();\napp.Run();\n"),
            ("ServiceDefaults/Extensions.cs", defaults),
            ("Basket/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.AddBasicServiceDefaults();\nbuilder.Services.AddProblemDetails();\nvar app = builder.Build();\napp.Run();\n"),
            ("OrderProcessor/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.AddBasicServiceDefaults();\nvar app = builder.Build();\napp.Run();\n"));

        var (held, overlay, report) = Run(fixture, joiner => joiner.Programs(fixture["Host/Host.csproj"], [Module("Basket"), Module("OrderProcessor")]));
        var text = overlay.Text(fixture["Host/Program.cs"])!;

        await Assert.That(held).IsTrue();
        await Assert.That(text).DoesNotContain("AddBasicServiceDefaults");
        await Assert.That(text).Contains("builder.Services.AddProblemDetails();");
        await Assert.That(report.Said()).Contains(note => note.EndsWith("AddBasicServiceDefaults — the host's AddServiceDefaults calls it already", StringComparison.Ordinal));
    }

    [Test]
    public async Task APipelineBlock_LosesWhatTheHostsPipelineMakesOnce()
    {
        // ms-sample: basket's and order's Development blocks, Swagger's UI titled each its own; MultiShop's second MapOpenApi.
        static string Service(string block) => $"var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\n{block}\napp.Run();\n";
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Basket/Program.cs", Service("if (app.Environment.IsDevelopment())\n{\n    app.UseSwagger();\n    app.UseSwaggerUI(c => c.SwaggerEndpoint(\"/swagger/v1/swagger.json\", \"BasketService v1\"));\n}")),
            ("Order/Program.cs", Service("if (app.Environment.IsDevelopment())\n{\n    app.UseSwagger();\n    app.UseSwaggerUI(c => c.SwaggerEndpoint(\"/swagger/v1/swagger.json\", \"OrderService v1\"));\n}")),
            ("Discount/Program.cs", Service("if (app.Environment.IsDevelopment())\n{\n    app.MapOpenApi();\n    app.UseSeedData();\n}")),
            ("Images/Program.cs", Service("if (app.Environment.IsDevelopment())\n{\n    app.MapOpenApi();\n}")));

        var (held, overlay, _) = Run(fixture, joiner => joiner.Programs(fixture["Host/Host.csproj"], [Module("Basket"), Module("Order"), Module("Discount"), Module("Images")]));
        var text = overlay.Text(fixture["Host/Program.cs"])!;

        await Assert.That(held).IsTrue();
        await Assert.That(System.Text.RegularExpressions.Regex.Count(text, @"UseSwaggerUI\(")).IsEqualTo(1);
        await Assert.That(System.Text.RegularExpressions.Regex.Count(text, @"MapOpenApi\(")).IsEqualTo(1);
        await Assert.That(text).Contains("app.UseSeedData();");
    }

    /// <summary>A vertical slice solution under StyleCop: SA1513 at an if/else was "names the module's own code, which the host does not see".</summary>
    [Test]
    public async Task AnAnalyzersRule_AtAMovedStatement_IsNotCodeOutOfReach_AndABlankLineFollowsABlock()
    {
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Api/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\nif (app.Environment.IsDevelopment())\n{\n    app.UseSeedData();\n}\n\napp.UseWebSockets();\napp.Run();\n"));

        var joiner = Joiner.Over(fixture.Root);
        var (_, overlay, _) = Run(fixture, step => { joiner = step; return step.Programs(fixture["Host/Host.csproj"], [Module("Api")]); });
        var text = overlay.Text(fixture["Host/Program.cs"])!.ReplaceLineEndings("\n");
        var line = joiner.HostOrigins.First(origin => origin.Value.Origin == "Api/Program.cs:3").Key;
        string Error(string code) => $"{fixture["Host/Program.cs"]}({line},1): error {code}: it is so [{fixture["Host/Host.csproj"]}]";
        joiner.ReportBuildErrors([Error("SA1513"), Error("CS0103")], new ProcessResult(1, string.Empty, string.Empty, false, TimeSpan.Zero), fixture["Host/Host.csproj"], fixture.Root, null, "verify");

        await Assert.That(text).Contains("    app.UseSeedData();\n}\n\napp.UseWebSockets();\n");
        await Assert.That(joiner.Report.Problems[0].OneLine).Contains("SA1513 is an analyzer's rule").And.Contains("[**/Host/Program.cs] with dotnet_diagnostic.SA1513.severity = none").And.DoesNotContain("does not see");
        await Assert.That(joiner.Report.Problems[1].OneLine).Contains("which the host does not see");
    }

    /// <summary>ardalis' template: MSBuild builds the projects at once, and the same errors were listed in another order by each run.</summary>
    [Test]
    public async Task ABuildsErrors_AreListedByFile_WhateverProjectEndedFirst()
    {
        using var fixture = new Fixture(("Api/Program.cs", string.Empty), ("Web/Program.cs", string.Empty));
        string Error(string project, int line) => $"{fixture[$"{project}/Program.cs"]}({line},1): error CS0103: it is so [{fixture[$"{project}/{project}.csproj"]}]";

        foreach (var errors in new[] { new List<string> { Error("Web", 1), Error("Api", 9), Error("Api", 10) }, [Error("Api", 9), Error("Web", 1), Error("Api", 10)] })
        {
            var joiner = Joiner.Over(fixture.Root);
            joiner.ReportBuildErrors(errors, new ProcessResult(1, string.Empty, string.Empty, false, TimeSpan.Zero), fixture["Api/Api.csproj"], fixture.Root, null, "build");
            await Assert.That(string.Join(" ", joiner.Report.Problems.Select(problem => problem.OneLine.Split(':')[0]))).IsEqualTo("Api/Program.cs(9,1) Api/Program.cs(10,1) Web/Program.cs(1,1)");
        }
    }

    [Test]
    public async Task AChainOfMiddleware_AfterACallTheHostMakesOnce_KeepsTheRestOfTheChain_ItselfAndInABlock()
    {
        // app.UseRouting().UseStaticFiles(): join dropped the statement for its first call, UseStaticFiles with it, and said nothing.
        static string Service(string pipeline) => $"var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\n{pipeline}\napp.Run();\n";
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Basket/Program.cs", Service("app.UseRouting().UseStaticFiles();\napp.UseHttpsRedirection()\n    .UseCors(\"basket\") // its own policy\n    .UseResponseCaching();")),
            ("Order/Program.cs", Service("if (app.Environment.IsDevelopment())\n{\n    app.UseSwagger().UseSwaggerUI();\n    app.UseDeveloperExceptionPage().UseDatabaseErrorPage();\n}")));

        var (held, overlay, report) = Run(fixture, joiner => joiner.Programs(fixture["Host/Host.csproj"], [Module("Basket"), Module("Order")]));
        var text = overlay.Text(fixture["Host/Program.cs"])!.Replace("\r\n", "\n");

        await Assert.That(held).IsTrue().Because(string.Join("\n", report.Problems.Select(problem => problem.OneLine)));
        await Assert.That(text).Contains("app.UseStaticFiles();").And.DoesNotContain("UseRouting");
        await Assert.That(text).Contains("app.UseCors(\"basket\");").And.Contains("app.UseResponseCaching();");
        await Assert.That(text.IndexOf("app.UseCors(", StringComparison.Ordinal)).IsLessThan(text.IndexOf("app.UseResponseCaching();", StringComparison.Ordinal));
        await Assert.That(System.Text.RegularExpressions.Regex.Count(text, @"UseHttpsRedirection\(")).IsEqualTo(1);
        await Assert.That(text).Contains("app.UseSwaggerUI();").And.Contains("app.UseDatabaseErrorPage();");
    }

    [Test]
    public async Task AChainAfterACallTheHostMakesOnce_ThatIsNotMiddlewareOnly_IsAProblemAtItsLine_NotADroppedChain()
    {
        static string Service(string pipeline) => $"var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\n{pipeline}\napp.Run();\n";
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Basket/Program.cs", Service("app.UseRouting().Run(context => Task.CompletedTask);")),
            ("Order/Program.cs", Service("if (app.Environment.IsDevelopment())\n{\n    app.UseSwagger().Run(context => Task.CompletedTask);\n}")));

        var (held, _, report) = Run(fixture, joiner => joiner.Programs(fixture["Host/Host.csproj"], [Module("Basket"), Module("Order")]));
        var chains = report.Problems.Where(problem => problem.Code == "pipeline-chain").ToList();

        await Assert.That(held).IsFalse();
        await Assert.That(chains.Select(problem => $"{problem.File}:{problem.Line}")).IsEquivalentTo(["Basket/Program.cs:3", "Order/Program.cs:5"])
            .Because(string.Join("\n", report.Problems.Select(problem => problem.OneLine)));
    }

    [Test]
    public async Task SplitPipelineChains_IsOneStatementACall_AtEachCallsLine_OnlyForUseCallsOnTheApplication()
    {
        const string program = "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddA().AddB();\nvar app = builder.Build();\napp.UseRouting().UseStaticFiles();\napp.UseA()\n   .UseB(x => x.C().D()); // b\napp.MapGet(\"/\", () => 1).RequireAuthorization();\nother.UseA().UseB();\napp.Run();\n";

        var split = ProgramParts.SplitPipelineChains("Program.cs", program);

        await Assert.That(split).IsEqualTo("var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddA().AddB();\nvar app = builder.Build();\napp.UseRouting(); app.UseStaticFiles();\napp.UseA();\n   app.UseB(x => x.C().D()); // b\napp.MapGet(\"/\", () => 1).RequireAuthorization();\nother.UseA().UseB();\napp.Run();\n");
    }

    [Test]
    [Arguments("if (dev)\n    app.UseRouting().UseStaticFiles();\n", "if (dev)\n    { app.UseRouting(); app.UseStaticFiles(); }\n")]
    [Arguments("if (dev) app.UseA().UseB(); else app.UseC().UseD();\n", "if (dev) { app.UseA(); app.UseB(); } else { app.UseC(); app.UseD(); }\n")]
    [Arguments("if (a)\n    if (b)\n        app.UseA().UseB();\n", "if (a)\n    if (b)\n        { app.UseA(); app.UseB(); }\n")]
    [Arguments("if (a) app.UseA();\nelse if (b) app.UseB().UseC();\n", "if (a) app.UseA();\nelse if (b) { app.UseB(); app.UseC(); }\n")]
    [Arguments("if (a)\n{\n    if (b) app.UseA().UseB();\n    app.UseC().UseD();\n}\n", "if (a)\n{\n    if (b) { app.UseA(); app.UseB(); }\n    app.UseC(); app.UseD();\n}\n")]
    public async Task SplitPipelineChains_UnderAConditionWithoutBraces_KeepsEveryCallUnderIt(string pipeline, string expected)
    {
        // A chain that is an if's statement: split as text, its second call was outside the condition.
        static string Program(string body) => $"var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\nvar dev = app.Environment.IsDevelopment();\n{body}app.Run();\n";

        var split = ProgramParts.SplitPipelineChains("Program.cs", Program(pipeline));

        await Assert.That(split).IsEqualTo(Program(expected));
    }

    [Test]
    public async Task SplitPipelineChains_AfterAUseThatReturnsAnotherBuilder_LeavesTheChain()
    {
        const string program = "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.UseTenant().UseA();\napp.UseB().UseC();\napp.Run();\n";

        var split = ProgramParts.SplitPipelineChains("Program.cs", program, name => name != "UseTenant");

        await Assert.That(split).IsEqualTo("var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.UseTenant().UseA();\napp.UseB(); app.UseC();\napp.Run();\n");
    }

    [Test]
    public async Task AChainUnderADevelopmentConditionWithoutBraces_StaysUnderIt_InTheHost()
    {
        static string Service(string pipeline) => $"var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\n{pipeline}\napp.Run();\n";
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Basket/Program.cs", Service("if (app.Environment.IsDevelopment())\n    app.UseRouting().UseStaticFiles();")));

        var (held, overlay, report) = Run(fixture, joiner => joiner.Programs(fixture["Host/Host.csproj"], [Module("Basket")]));
        var text = overlay.Text(fixture["Host/Program.cs"])!.Replace("\r\n", "\n");
        var all = string.Join("\n", overlay.All().Where(item => item.Path.EndsWith(".cs", StringComparison.Ordinal)).Select(item => item.Text.Replace("\r\n", "\n")));

        await Assert.That(held).IsTrue().Because(string.Join("\n", report.Problems.Select(problem => problem.OneLine)));
        await Assert.That(all).DoesNotContain("UseRouting");
        // UseStaticFiles only under the condition: no statement of its own outside the if.
        await Assert.That(System.Text.RegularExpressions.Regex.IsMatch(all, @"IsDevelopment\(\)\)\s*\{\s*\w+\.UseStaticFiles\(\);\s*\}")).IsTrue().Because(all);
        await Assert.That(System.Text.RegularExpressions.Regex.Count(all, @"UseStaticFiles\(")).IsEqualTo(1).Because(all);
    }

    [Test]
    public async Task TheSolutionsOwnUse_ThatReturnsAnotherBuilder_KeepsItsChain_AndIsAProblemAfterACallTheHostMakesOnce()
    {
        static string Service(string pipeline) => $"var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\n{pipeline}\napp.Run();\n";
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Basket/Tenancy.cs", "public static class Tenancy\n{\n    public static TenantBuilder UseTenant(this IApplicationBuilder app) => new(app);\n}\n"),
            ("Basket/Program.cs", Service("app.UseRouting().UseTenant().UseRules();")));

        var (held, _, report) = Run(fixture, joiner => joiner.Programs(fixture["Host/Host.csproj"], [Module("Basket")]));

        // UseTenant hands back a TenantBuilder, so UseRules is not on the application and the chain is not split; it
        // starts with UseRouting, which the host makes once: a problem at its line, not UseRules dropped or moved alone.
        await Assert.That(held).IsFalse();
        await Assert.That(report.Problems.Select(problem => $"{problem.Code} {problem.File}:{problem.Line}")).Contains("pipeline-chain Basket/Program.cs:3")
            .Because(string.Join("\n", report.Problems.Select(problem => problem.OneLine)));
    }

    [Test]
    public async Task APackagesCall_IsIdempotent_TwoAddCarterOne_TwoAddMassTransitBoth()
    {
        // Rule 11: run-aspnetcore's AddCarter() in each program; simple-store's AddMassTransit, configured each its own way.
        static string Service(string registrations) => $"var builder = WebApplication.CreateBuilder(args);\n{registrations}\nvar app = builder.Build();\napp.Run();\n";
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Basket/Program.cs", Service("builder.Services.AddCarter();\nbuilder.Services.AddMassTransit(x => x.AddConsumers(typeof(Program).Assembly));")),
            ("Catalog/Program.cs", Service("builder.Services.AddCarter();\nbuilder.Services.AddMassTransit(x => x.UsingInMemory());")));

        var (held, overlay, report) = Run(fixture, joiner => joiner.Programs(fixture["Host/Host.csproj"], [Module("Basket"), Module("Catalog")]));
        var text = overlay.Text(fixture["Host/Program.cs"])!;

        await Assert.That(held).IsTrue().Because(string.Join("\n", report.Problems.Select(problem => problem.OneLine)));
        await Assert.That(System.Text.RegularExpressions.Regex.Count(text, @"AddCarter\(")).IsEqualTo(1);
        await Assert.That(System.Text.RegularExpressions.Regex.Count(text, @"AddMassTransit\(")).IsEqualTo(2);
    }

    [Test]
    public async Task TheSolutionsOwnMethod_CalledWithOtherArguments_IsAProblemAtBothPlaces()
    {
        // run-aspnetcore's BuildingBlocks.Messaging: AddMessageBroker, the solution's own, each service its assembly.
        static string Service(string argument) => $"var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddMessageBroker({argument});\nvar app = builder.Build();\napp.Run();\n";
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Messaging/Extensions.cs", "public static class Extensions\n{\n    public static IServiceCollection AddMessageBroker(this IServiceCollection services, string name) => services;\n}\n"),
            ("Basket/Program.cs", Service("\"basket\"")),
            ("Ordering/Program.cs", Service("\"ordering\"")),
            ("Payment/Program.cs", Service("\"payment\"")));
        var before = await File.ReadAllTextAsync(fixture["Host/Program.cs"]);

        var (held, overlay, report) = Run(fixture, joiner => joiner.Programs(fixture["Host/Host.csproj"], [Module("Basket"), Module("Ordering"), Module("Payment")]));

        await Assert.That(held).IsFalse();
        await Assert.That(report.Problems.Select(problem => problem.OneLine)).Contains(line => line.StartsWith("Basket/Program.cs(2,1): join program: AddMessageBroker", StringComparison.Ordinal));
        await Assert.That(report.Problems.Select(problem => problem.OneLine)).Contains(line => line.StartsWith("Ordering/Program.cs(2,1): join program: AddMessageBroker", StringComparison.Ordinal));
        // The host's program made in memory all the same, for the copy's build and probe: without
        // the calls of the problems — the first program's only —, and written nowhere, as join exits 2.
        var host = overlay.Text(fixture["Host/Program.cs"]) ?? before;
        await Assert.That(host).Contains("AddMessageBroker(\"basket\")").And.DoesNotContain("\"ordering\"").And.DoesNotContain("\"payment\"");

        // Each place once (arcade: admin/Program.cs(17,1) fifteen times), and the choice of a call in each module.
        await Assert.That(report.Problems.Select(problem => $"{problem.File}:{problem.Line}")).IsEquivalentTo(["Basket/Program.cs:2", "Ordering/Program.cs:2", "Payment/Program.cs:2"]);
        await Assert.That(report.Problems[0].Do).Contains("called once in the host, with what every module needs of it");
    }

    [Test]
    public async Task OneTextWithALocalEachProgramDeclares_SaysSo_NotOtherArguments()
    {
        // eShop: builder.AddDefaultOpenApi(withApiVersioning) in Catalog and Ordering, each its own withApiVersioning.
        static string Service(string versioning) => $"var builder = WebApplication.CreateBuilder(args);\nvar withApiVersioning = builder.Services.AddApiVersioning({versioning});\nbuilder.AddDefaultOpenApi(withApiVersioning);\nvar app = builder.Build();\napp.Run();\n";
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Defaults/Extensions.cs", "public static class Extensions\n{\n    public static IHostApplicationBuilder AddDefaultOpenApi(this IHostApplicationBuilder builder, IApiVersioningBuilder? versioning = default) => builder;\n}\n"),
            ("Catalog/Program.cs", Service("")),
            ("Ordering/Program.cs", Service("options => options.ReportApiVersions = true")));

        var (held, _, report) = Run(fixture, joiner => joiner.Programs(fixture["Host/Host.csproj"], [Module("Catalog"), Module("Ordering")]));
        var lines = report.Problems.Select(problem => problem.OneLine).ToList();

        await Assert.That(held).IsFalse();
        await Assert.That(lines).Contains(line => line.StartsWith("Ordering/Program.cs(3,1): join program: AddDefaultOpenApi is called here with the same text as at Catalog/Program.cs:3, but 'withApiVersioning' is a local each program declares itself", StringComparison.Ordinal));
        await Assert.That(lines).DoesNotContain(line => line.Contains("other arguments", StringComparison.Ordinal));
        // Other values: each, at its place (eShop).
        await Assert.That(report.Problems[0].Do).Contains("'withApiVersioning' is builder.Services.AddApiVersioning() at Catalog/Program.cs:2, builder.Services.AddApiVersioning(options => options.ReportApiVersions = true) at Ordering/Program.cs:2");
    }

    [Test]
    public async Task OneTextWithALocalThatHoldsTheSameInEachProgram_IsOneLocalAndOneCall()
    {
        // eShop c10 (8): AddDefaultOpenApi(withApiVersioning) in Catalog, Ordering and Webhooks, each 'withApiVersioning' the same
        // AddApiVersioning(…). c8 said "in place of 'withApiVersioning', the expression it holds"; c10 said "with what every module
        // needs of it", and the session wrote a method of ServiceDefaults' own for it — the edit that made join build without end.
        const string Service = "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddProblemDetails();\n\nvar withApiVersioning = builder.Services.AddApiVersioning(options =>\n{\n    // Include \"api-supported-versions\" and \"api-deprecated-versions\" headers in all responses\n    options.ReportApiVersions = true;\n});\n\nbuilder.AddDefaultOpenApi(withApiVersioning);\nvar app = builder.Build();\napp.Run();\n";
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("eShop.ServiceDefaults/OpenApi.Extensions.cs", "public static class Extensions\n{\n    public static IHostApplicationBuilder AddDefaultOpenApi(this IHostApplicationBuilder builder, IApiVersioningBuilder? apiVersioning = default) => builder;\n}\n"),
            ("Catalog.API/Program.cs", Service),
            ("Ordering.API/Program.cs", Service),
            ("Webhooks.API/Program.cs", Service));

        var (held, overlay, report) = Run(fixture, joiner => joiner.Programs(fixture["Host/Host.csproj"], [Module("Catalog.API"), Module("Ordering.API"), Module("Webhooks.API")]));
        var text = overlay.Text(fixture["Host/Program.cs"])!;

        // The edit c10's Do asked for, by hand, in three programs. The same declaration is one value: join keeps one.
        await Assert.That(held).IsTrue().Because(string.Join("\n", report.Problems.Select(problem => problem.OneLine)));
        await Assert.That(System.Text.RegularExpressions.Regex.Count(text, @"var withApiVersioning\w* = ")).IsEqualTo(1).Because(text);
        await Assert.That(System.Text.RegularExpressions.Regex.Count(text, @"AddDefaultOpenApi\(withApiVersioning\)")).IsEqualTo(1).Because(text);
        await Assert.That(report.Said()).Contains(note => note.StartsWith("Ordering.API/Program.cs:4: 'withApiVersioning' is declared as at Catalog.API/Program.cs:4, the same value — one local in the host", StringComparison.Ordinal))
            .Because(string.Join("\n", report.Said()));
    }

    [Test]
    public async Task TheSameArguments_OtherCallsChained_SaysSo_NotOtherArguments()
    {
        // progcoder, J19: the workers' builder.Services.AddApplicationServices(builder.Configuration), each chaining
        // its own consumers after it — "with other arguments", and the Do "the same arguments" led to verify's ambiguity.
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Application/Extensions.cs", "public static class Extensions\n{\n    public static IServiceCollection AddApplicationServices(this IServiceCollection services, IConfiguration configuration) => services;\n}\n"),
            ("CatalogWorker/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddApplicationServices(builder.Configuration)\n    .AddCatalogConsumers();\nvar app = builder.Build();\napp.Run();\n"),
            ("OrderWorker/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddApplicationServices(builder.Configuration)\n    .AddOrderConsumers();\nvar app = builder.Build();\napp.Run();\n"));

        var (held, _, report) = Run(fixture, joiner => joiner.Programs(fixture["Host/Host.csproj"], [Module("CatalogWorker"), Module("OrderWorker")]));
        var lines = report.Problems.Select(problem => problem.OneLine).ToList();

        await Assert.That(held).IsFalse();
        await Assert.That(lines).Contains(line => line.StartsWith("OrderWorker/Program.cs(2,1): join program: AddApplicationServices is called here with the same arguments as at CatalogWorker/Program.cs:2, but other calls chained to it", StringComparison.Ordinal));
        await Assert.That(lines).DoesNotContain(line => line.Contains("other arguments", StringComparison.Ordinal));
        await Assert.That(report.Problems[0].Do).Contains("called once in the host, with what every module needs of it");
    }

    [Test]
    public async Task AModulesOwnMiddlewareBetweenRoutingAndAuthentication_GoesIntoItsConfigureRouting_SharedStaysInTheHost()
    {
        // eShop's second migration: Identity's UseIdentityServer went into the host's program, between routing and authentication,
        // unconditionally — and the host started with Catalog alone, as join's own test fixtures start it, failed for want of
        // IdentityServerOptions. Into Identity's module, which the host's UseModuleRouting() calls while the module is there.
        // UseSerilogRequestLogging, in both programs, is the host's: once, where it was.
        const string Host = "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\nawait app.RunAsync();\n";
        const string Identity = "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddAuthentication();\nvar app = builder.Build();\napp.UseStaticFiles();\napp.UseRouting();\napp.UseSerilogRequestLogging();\napp.UseIdentityServer();\napp.UseAuthorization();\napp.MapGet(\"/account\", () => 1);\napp.Run();\n";
        const string Catalog = "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddAuthentication();\nvar app = builder.Build();\napp.UseRouting();\napp.UseSerilogRequestLogging();\napp.UseAuthentication();\napp.UseAuthorization();\napp.MapGet(\"/items\", () => 2);\napp.Run();\n";
        const string IdentityModule = "using FusionModules;\n\nnamespace Identity;\n\ninternal sealed class Module : ModuleBase\n{\n}\n";
        const string CatalogModule = "using FusionModules;\n\nnamespace Catalog;\n\ninternal sealed class Module : ModuleBase\n{\n}\n";

        using var fixture = new Fixture(("Host/Program.cs", Host), ("Identity/Program.cs", Identity), ("Identity/Module.cs", IdentityModule),
            ("Catalog/Program.cs", Catalog), ("Catalog/Module.cs", CatalogModule));
        var (held, overlay, report) = Run(fixture, joiner => joiner.Programs(fixture["Host/Host.csproj"], [Module("Identity"), Module("Catalog")]));
        await Assert.That(held).IsTrue().Because(string.Join("\n", report.Problems.Select(problem => problem.OneLine)));

        var module = overlay.Text(fixture["Identity/Module.cs"])!;
        await Assert.That(module).Contains("    protected override void ConfigureRouting(IApplicationBuilder app)\n    {\n        app.UseIdentityServer();\n    }\n").Because(module);
        await Assert.That(overlay.Text(fixture["Catalog/Module.cs"]) ?? CatalogModule).DoesNotContain("ConfigureRouting");

        var text = overlay.Text(fixture["Host/Program.cs"])!;
        int At(string what) => text.IndexOf(what, StringComparison.Ordinal);
        await Assert.That(text).DoesNotContain("UseIdentityServer").Because(text);
        await Assert.That(System.Text.RegularExpressions.Regex.Count(text, @"UseSerilogRequestLogging\(")).IsEqualTo(1).Because(text);
        await Assert.That(At("app.UseModuleRouting(authentication: false, authorization: false, antiforgery: false);")).IsGreaterThan(0)
            .And.IsLessThan(At("app.UseSerilogRequestLogging();")).Because(text);
        await Assert.That(At("app.UseSerilogRequestLogging();")).IsLessThan(At("app.UseAuthentication();")).Because(text);
        await Assert.That(report.Said()).Contains(note => note.StartsWith("Identity/Program.cs:7: into a new override of ConfigureRouting in Module, Identity/Module.cs", StringComparison.Ordinal));
    }

    [Test]
    public async Task EachMiddleware_StandsOnTheSideOfRoutingAndAuthentication_ItStoodOnInItsProgram()
    {
        // arcade: UseModuleRouting() was written after every service's middleware; promo's UseRPS, after UseAuthentication in
        // its program, limited by IP in the host, not by the player. progcoder's UseSerilogReqLogging and eShop's UseIdentityServer
        // stood between UseRouting and UseAuthentication: they stay between.
        const string Host = "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\nawait app.RunAsync();\n";
        const string Promo = "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddAuthentication();\nvar app = builder.Build();\napp.UseHttpsRedirection();\napp.UseRouting();\napp.UseAuthentication();\napp.UseAuthorization();\napp.UseRateLimiter();\napp.MapGet(\"/promo\", () => 1);\napp.Run();\n";
        const string Basket = "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddAuthentication();\nvar app = builder.Build();\napp.UseModuleRouting(authentication: false, authorization: false);\napp.UseRequestTimeouts();\napp.UseAuthentication();\napp.UseAuthorization();\napp.MapGet(\"/basket\", () => 2);\napp.Run();\n";
        const string Plain = "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.UseCors();\napp.MapGet(\"/plain\", () => 3);\napp.Run();\n";

        using (var fixture = new Fixture(("Host/Program.cs", Host), ("Promo/Program.cs", Promo), ("Basket/Program.cs", Basket), ("Plain/Program.cs", Plain)))
        {
            var (held, overlay, report) = Run(fixture, joiner => joiner.Programs(fixture["Host/Host.csproj"], [Module("Promo"), Module("Basket"), Module("Plain")]));
            var text = overlay.Text(fixture["Host/Program.cs"])!;
            int At(string what) => text.IndexOf(what, StringComparison.Ordinal);

            await Assert.That(held).IsTrue().Because(string.Join("\n", report.Problems.Select(problem => problem.OneLine)));
            await Assert.That(At("app.UseHttpsRedirection();")).IsGreaterThan(0).And.IsLessThan(At("app.UseModuleRouting(authentication: false, authorization: false, antiforgery: false);")).Because(text);
            await Assert.That(At("app.UseModuleRouting(authentication: false, authorization: false, antiforgery: false);")).IsLessThan(At("app.UseRequestTimeouts();")).Because(text);
            await Assert.That(At("app.UseRequestTimeouts();")).IsLessThan(At("app.UseAuthentication();")).Because(text);
            await Assert.That(At("app.UseAuthentication();")).IsLessThan(At("app.UseAuthorization();")).Because(text);
            await Assert.That(At("app.UseAuthorization();")).IsLessThan(At("app.UseRateLimiter();")).Because(text);
            await Assert.That(At("app.UseRateLimiter();")).IsLessThan(At("app.UseCors();")).Because(text);
            await Assert.That(text).DoesNotContain("app.UseModuleRouting();").And.DoesNotContain("UseAntiforgery");
        }

        // Nothing between them: the one call, at routing's place.
        using (var simple = new Fixture(("Host/Program.cs", Host), ("Promo/Program.cs", Promo), ("Plain/Program.cs", Plain)))
        {
            var (_, overlay, _) = Run(simple, joiner => joiner.Programs(simple["Host/Host.csproj"], [Module("Promo"), Module("Plain")]));
            var text = overlay.Text(simple["Host/Program.cs"])!;
            await Assert.That(text.IndexOf("app.UseHttpsRedirection();", StringComparison.Ordinal)).IsLessThan(text.IndexOf("app.UseModuleRouting();", StringComparison.Ordinal)).Because(text);
            await Assert.That(text.IndexOf("app.UseModuleRouting();", StringComparison.Ordinal)).IsLessThan(text.IndexOf("app.UseRateLimiter();", StringComparison.Ordinal)).Because(text);
            await Assert.That(text).DoesNotContain("authentication: false").And.DoesNotContain("app.UseAuthentication();");
        }

        // What registers antiforgery — Razor Pages here —: UseAntiforgery() after UseAuthorization(), never before authentication.
        using (var pages = new Fixture(("Host/Program.cs", Host), ("Basket/Program.cs", Basket.Replace("AddAuthentication();", "AddAuthentication();\nbuilder.Services.AddRazorPages();", StringComparison.Ordinal)), ("Plain/Program.cs", Plain)))
        {
            var (_, overlay, _) = Run(pages, joiner => joiner.Programs(pages["Host/Host.csproj"], [Module("Basket"), Module("Plain")]));
            var text = overlay.Text(pages["Host/Program.cs"])!;
            await Assert.That(text.IndexOf("app.UseAuthorization();", StringComparison.Ordinal)).IsGreaterThan(0).And.IsLessThan(text.IndexOf("app.UseAntiforgery();", StringComparison.Ordinal)).Because(text);
        }

        // The host join made in this run: its UseModuleRouting() is join's own, and the three-part form takes its place
        // (progcoder's Monolith). A host's own stays, and the middleware between is a line.
        const string Made = "using FusionModules;\n\nvar builder = WebApplication.CreateBuilder(args);\n\nvar app = builder.Build();\n\napp.UseModuleRouting();\n\nawait app.RunAsync();\n";
        foreach (var created in new[] { true, false })
        {
            using var made = new Fixture(("Host/Program.cs", Made), ("Promo/Program.cs", Promo), ("Basket/Program.cs", Basket));
            var (held, overlay, report) = Run(made, joiner =>
            {
                joiner.Report.HostCreated = created;
                return joiner.Programs(made["Host/Host.csproj"], [Module("Promo"), Module("Basket")]);
            });
            await Assert.That(held).IsTrue().Because(string.Join("\n", report.Problems.Select(problem => problem.OneLine)));
            var text = overlay.Text(made["Host/Program.cs"])!;
            await Assert.That(System.Text.RegularExpressions.Regex.Count(text, @"UseModuleRouting\(")).IsEqualTo(1).Because(text);
            if (created)
            {
                await Assert.That(text.IndexOf("app.UseModuleRouting(authentication: false, authorization: false, antiforgery: false);", StringComparison.Ordinal)).IsGreaterThan(0)
                    .And.IsLessThan(text.IndexOf("app.UseRequestTimeouts();", StringComparison.Ordinal)).Because(text);
                await Assert.That(text.IndexOf("app.UseRequestTimeouts();", StringComparison.Ordinal)).IsLessThan(text.IndexOf("app.UseAuthentication();", StringComparison.Ordinal)).Because(text);
                await Assert.That(text.IndexOf("app.UseAuthorization();", StringComparison.Ordinal)).IsLessThan(text.IndexOf("app.UseRateLimiter();", StringComparison.Ordinal)).Because(text);
                await Assert.That(text).Contains("app.UseAuthorization();\napp.UseRateLimiter();").Because(text);
            }
            else
            {
                await Assert.That(text).Contains("app.UseModuleRouting();").And.DoesNotContain("app.UseAuthentication();").Because(text);
                await Assert.That(report.Said()).Contains(note => note.Contains("stood between routing and authentication in its program; the host's own UseModuleRouting() authenticates before it", StringComparison.Ordinal));
            }
        }

        // One middleware on two sides: a problem at both places, nothing written.
        using (var sides = new Fixture(("Host/Program.cs", Host), ("Promo/Program.cs", Promo.Replace("app.UseHttpsRedirection();", "app.UseCors();", StringComparison.Ordinal)), ("Plain/Program.cs", Plain)))
        {
            var (held, _, report) = Run(sides, joiner => joiner.Programs(sides["Host/Host.csproj"], [Module("Promo"), Module("Plain")]));
            await Assert.That(held).IsFalse();
            var problem = report.Problems.Single(found => found.Code == "pipeline-side");
            await Assert.That(problem.OneLine).Contains("UseCors stands after routing, in a program without authentication, here and before routing and authentication at Promo/Program.cs:4").Because(problem.OneLine);
            await Assert.That(problem.File).IsEqualTo("Plain/Program.cs");
        }

        // What the host writes first anyway — run-aspnetcore's UseExceptionHandler, before UseRouting in Ordering, in Basket with no
        // routing —: no side, no problem.
        using (var front = new Fixture(("Host/Program.cs", Host), ("Promo/Program.cs", Promo.Replace("app.UseHttpsRedirection();", "app.UseExceptionHandler(options => { });", StringComparison.Ordinal)), ("Plain/Program.cs", Plain.Replace("app.UseCors();", "app.UseExceptionHandler(options => { });", StringComparison.Ordinal))))
        {
            var (held, overlay, report) = Run(front, joiner => joiner.Programs(front["Host/Host.csproj"], [Module("Promo"), Module("Plain")]));
            await Assert.That(held).IsTrue().Because(string.Join("\n", report.Problems.Select(problem => problem.OneLine)));
            var text = overlay.Text(front["Host/Program.cs"])!;
            await Assert.That(text.IndexOf("app.UseExceptionHandler(", StringComparison.Ordinal)).IsGreaterThan(0).And.IsLessThan(text.IndexOf("app.UseModuleRouting();", StringComparison.Ordinal)).Because(text);
        }

        // Endpoints are no middleware — simple-store's MapDefaultEndpoints and MapOpenApi, between routing and authentication in Cart
        // (by hand), after them in Checkout —: no problem, no three-part form for them; after the modules' routing.
        const string Mapped = "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddAuthentication();\nvar app = builder.Build();\napp.UseModuleRouting(authentication: false, authorization: false);\napp.MapDefaultEndpoints();\nif (app.Environment.IsDevelopment())\n{\n    app.MapOpenApi();\n}\napp.UseAuthentication();\napp.UseAuthorization();\napp.Run();\n";
        using (var endpoints = new Fixture(("Host/Program.cs", Host), ("Cart/Program.cs", Mapped), ("Plain/Program.cs", Plain.Replace("app.UseCors();", "app.MapDefaultEndpoints();", StringComparison.Ordinal))))
        {
            var (held, overlay, report) = Run(endpoints, joiner => joiner.Programs(endpoints["Host/Host.csproj"], [Module("Cart"), Module("Plain")]));
            await Assert.That(held).IsTrue().Because(string.Join("\n", report.Problems.Select(problem => problem.OneLine)));
            var text = overlay.Text(endpoints["Host/Program.cs"])!;
            await Assert.That(text).DoesNotContain("authentication: false").And.DoesNotContain("app.UseAuthentication();").Because(text);
            await Assert.That(text.IndexOf("app.UseModuleRouting();", StringComparison.Ordinal)).IsGreaterThan(0).And.IsLessThan(text.IndexOf("app.MapDefaultEndpoints();", StringComparison.Ordinal)).Because(text);
            await Assert.That(text.IndexOf("app.MapDefaultEndpoints();", StringComparison.Ordinal)).IsEqualTo(text.LastIndexOf("app.MapDefaultEndpoints();", StringComparison.Ordinal)).Because(text);
        }

        // A log line is no middleware either (arcade: app.Logger.LogInformation before routing in admin, after it in game-dice).
        const string Logged = "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.Logger.LogInformation(\"started\");\napp.UseRouting();\napp.MapGet(\"/logged\", () => 5);\napp.Run();\n";
        using (var logged = new Fixture(("Host/Program.cs", Host), ("Logged/Program.cs", Logged), ("Plain/Program.cs", Plain.Replace("app.UseCors();", "app.Logger.LogInformation(\"started\");", StringComparison.Ordinal))))
        {
            var (held, _, report) = Run(logged, joiner => joiner.Programs(logged["Host/Host.csproj"], [Module("Logged"), Module("Plain")]));
            await Assert.That(held).IsTrue().Because(string.Join("\n", report.Problems.Select(problem => problem.OneLine)));
        }

        // After routing in a program without authentication (progcoder's gRPC services) is either side of authentication: the
        // middleware stays where the program that has it between them put it, before authorization rejects a request.
        const string Grpc = "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.UseRequestTimeouts();\napp.MapGet(\"/grpc\", () => 6);\napp.Run();\n";
        // Its own UseModuleRouting() authenticates only where authentication is registered: the same (Catalog.Grpc).
        var routed = Grpc.Replace("app.UseRequestTimeouts();", "app.UseModuleRouting();\napp.UseRequestTimeouts();", StringComparison.Ordinal);
        foreach (var (order, grpc) in new[] { (new[] { "Basket", "Grpc" }, Grpc), (["Grpc", "Basket"], Grpc), (["Basket", "Grpc"], routed), (["Grpc", "Basket"], routed) })
        {
            using var flexible = new Fixture(("Host/Program.cs", Host), ("Basket/Program.cs", Basket), ("Grpc/Program.cs", grpc));
            var (held, overlay, report) = Run(flexible, joiner => joiner.Programs(flexible["Host/Host.csproj"], [.. order.Select(Module)]));
            await Assert.That(held).IsTrue().Because(string.Join("\n", report.Problems.Select(problem => problem.OneLine)));
            var text = overlay.Text(flexible["Host/Program.cs"])!;
            await Assert.That(text.IndexOf("app.UseModuleRouting(authentication: false, authorization: false, antiforgery: false);", StringComparison.Ordinal)).IsGreaterThan(0)
                .And.IsLessThan(text.IndexOf("app.UseRequestTimeouts();", StringComparison.Ordinal)).Because(text);
            await Assert.That(text.IndexOf("app.UseRequestTimeouts();", StringComparison.Ordinal)).IsLessThan(text.IndexOf("app.UseAuthentication();", StringComparison.Ordinal)).Because(text);
        }

        // A program that routes itself and leaves authentication to WebApplication authenticated first (arcade auth): what stood
        // before its UseRouting saw the user, and in the host it does not — a line.
        // Also where a program before it had the same statement before its explicit authentication (arcade admin's UseTraceResponse).
        const string Admin = "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddAuthentication();\nvar app = builder.Build();\napp.UseRequestLocalization();\napp.UseRouting();\napp.UseAuthentication();\napp.MapGet(\"/admin\", () => 7);\napp.Run();\n";
        foreach (var modules in new[] { new[] { "Auth", "Plain" }, ["Admin", "Auth", "Plain"] })
        {
            using var first = new Fixture(("Host/Program.cs", Host), ("Admin/Program.cs", Admin), ("Auth/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddAuthentication();\nvar app = builder.Build();\napp.UseRequestLocalization();\napp.UseRouting();\napp.MapGet(\"/auth\", () => 4);\napp.Run();\n"), ("Plain/Program.cs", Plain));
            var (_, _, report) = Run(first, joiner => joiner.Programs(first["Host/Host.csproj"], [.. modules.Select(Module)]));
            await Assert.That(report.Said()).Contains(note => note.StartsWith("Auth/Program.cs:4: UseRequestLocalization stood before UseRouting in Auth's program, after the authentication WebApplication adds first there", StringComparison.Ordinal))
                .Because(string.Join("\n", report.Said()));
        }
    }

    [Test]
    public async Task TheHostsPipeline_HandlesErrorsFirst_RoutesTheModules_BeforeOcelotAndUseEndpoints()
    {
        // MultiShop: the gateway's UseOcelot, then WebUI's exception handler and UseEndpoints — every request answered by Ocelot.
        using var fixture = new Fixture(
            ("Host/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\nawait app.RunAsync();\n"),
            ("OcelotGateway/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddOcelot();\nvar app = builder.Build();\napp.UseModuleRouting();\napp.MapControllers();\nawait app.UseOcelot();\napp.Run();\n"),
            ("WebUI/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\nif (!app.Environment.IsDevelopment())\n{\n    app.UseExceptionHandler(\"/Home/Error\");\n    app.UseHsts();\n}\napp.UseStaticFiles();\napp.UseEndpoints(endpoints => endpoints.MapControllerRoute(\"areas\", \"{area:exists}/{controller=Home}/{action=Index}/{id?}\"));\napp.Run();\n"));

        var (held, overlay, report) = Run(fixture, joiner => joiner.Programs(fixture["Host/Host.csproj"], [Module("OcelotGateway"), Module("WebUI")]));
        var text = overlay.Text(fixture["Host/Program.cs"])!;
        int At(string what) => text.IndexOf(what, StringComparison.Ordinal);

        await Assert.That(held).IsTrue().Because(string.Join("\n", report.Problems.Select(problem => problem.OneLine)));
        await Assert.That(At("UseExceptionHandler")).IsLessThan(At("app.MapControllers();"));
        // WebUI routes and authenticates as WebApplication does, first: its UseStaticFiles stood after them (arcade).
        await Assert.That(At("app.UseModuleRouting();")).IsLessThan(At("app.UseStaticFiles();"));
        await Assert.That(At("app.UseStaticFiles();")).IsLessThan(At("app.UseEndpoints("));
        await Assert.That(At("app.UseEndpoints(")).IsLessThan(At("await app.UseOcelot();"));
        await Assert.That(At("await app.UseOcelot();")).IsLessThan(At("await app.RunAsync();"));
    }

    [Test]
    public async Task ACallOneProcessAllowsOnce_IsAtTheServicesLines_WithConvertsOwnAdvice()
    {
        // run-aspnetcore: AddMessageBroker in Basket's program and Ordering.Application's code; the
        // problem stood at src/ModulesHost/Program.cs(19,1), not on disk, and its advice was not convert's.
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Messaging/Extensions.cs", "public static class Extensions\n{\n    public static IServiceCollection AddMessageBroker(this IServiceCollection services)\n    {\n        services.AddMassTransit(x => { });\n        return services;\n    }\n}\n"),
            ("Basket/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddMessageBroker();\nvar app = builder.Build();\napp.Run();\n"),
            ("Ordering/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.Run();\n"),
            ("Ordering/DependencyInjection.cs", "public static class DependencyInjection\n{\n    public static IServiceCollection AddApplication(this IServiceCollection services) => services.AddMessageBroker();\n}\n"));
        var joiner = Joiner.Over(fixture.Root);
        joiner.Report.Host = "Host/Host.csproj";
        joiner.Report.Convert = new ConvertReport { Behaviour = ["one-per-process: MassTransitHostedService: basket and ordering each start one. Not made by convert; recommended: The one registration is AddMessageBroker in Basket/Program.cs. The others are removed."] };
        var overlay = new Overlay();
        Files.Overlay = overlay;
        try
        {
            await Assert.That(joiner.Programs(fixture["Host/Host.csproj"], [Module("Basket"), Module("Ordering")])).IsTrue();
            joiner.StartProblems(
                new FusionModules.Tool.Probe.ProbeError { Stage = "startup", Message = "AddMassTransit() was already called and may only be called once per container.", Detail = $"   at Extensions.AddMessageBroker(IServiceCollection services) in {fixture["Messaging/Extensions.cs"]}:line 5" },
                fixture.Root,
                fixture["Host/Host.csproj"]);
        }
        finally
        {
            Files.Overlay = null;
        }

        var lines = joiner.Report.Problems.Select(problem => problem.OneLine).ToList();
        await Assert.That(lines).Contains(line => line.StartsWith("Basket/Program.cs(2,1): join start: the host does not start: AddMassTransit() was already called", StringComparison.Ordinal));
        await Assert.That(lines).Contains(line => line.StartsWith("Ordering/DependencyInjection.cs(3,1): join start:", StringComparison.Ordinal));
        await Assert.That(lines).DoesNotContain(line => line.StartsWith("Host/Program.cs", StringComparison.Ordinal));
        await Assert.That(joiner.Report.Problems[0].Do).Contains("called once in the process, for every module's consumers");
    }

    [Test]
    public async Task OneTextOfTwoDeclarations_IsTwoStatements_TwoMethodsOfOneName_AreNoOwnCall()
    {
        // eShop: MapRazorComponents<App>() of WebApp and of WebhookClient, two Apps, were made one.
        // progcoder: AddApplicationServices() of Basket.Application and of Catalog.Application, one text,
        // was "called here with other arguments". ms-sample: a host of its own got UseModuleRouting without its using.
        static string Project(params string[] references) =>
            $"<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <ItemGroup>\n{string.Concat(references.Select(reference => $"    <ProjectReference Include=\"{reference}\" />\n"))}  </ItemGroup>\n</Project>\n";
        static string Extension(string ns) => $"namespace {ns};\n\npublic static class DependencyInjection\n{{\n    public static IServiceCollection AddApplicationServices(this IServiceCollection services) => services;\n}}\n";
        const string Service = "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddApplicationServices();\nvar app = builder.Build();\napp.MapRazorComponents<App>();\napp.Run();\n";
        using var fixture = new Fixture(
            ("Host/Host.csproj", Project()),
            ("Host/Program.cs", "var builder = WebApplication.CreateBuilder(args);\n\nvar app = builder.Build();\n\nawait app.RunAsync();\n"),
            ("Basket/Basket.csproj", Project("../Basket.Application/Basket.Application.csproj")),
            ("Basket/Program.cs", Service),
            ("Basket/App.razor", "<Routes />\n"),
            ("Basket.Application/Basket.Application.csproj", Project()),
            ("Basket.Application/DependencyInjection.cs", Extension("Basket.Application")),
            ("Catalog/Catalog.csproj", Project("../Catalog.Application/Catalog.Application.csproj")),
            ("Catalog/Program.cs", Service),
            ("Catalog/App.razor", "<Routes />\n"),
            ("Catalog.Application/Catalog.Application.csproj", Project()),
            ("Catalog.Application/DependencyInjection.cs", Extension("Catalog.Application")));

        var (held, overlay, report) = Run(fixture, joiner => joiner.Programs(fixture["Host/Host.csproj"], [Module("Basket"), Module("Catalog")]));
        var text = overlay.Text(fixture["Host/Program.cs"]) ?? string.Empty;

        await Assert.That(held).IsTrue().Because(string.Join("\n", report.Problems.Select(problem => problem.OneLine)));
        await Assert.That(report.Problems).DoesNotContain(problem => problem.Code == "own-call");
        await Assert.That(System.Text.RegularExpressions.Regex.Count(text, @"MapRazorComponents<App>\(\)")).IsEqualTo(2).Because(text);
        await Assert.That(System.Text.RegularExpressions.Regex.Count(text, @"AddApplicationServices\(\)")).IsEqualTo(2).Because(text);
        await Assert.That(text).Contains("using FusionModules;").And.Contains("app.UseModuleRouting();");
    }

    [Test]
    public async Task TheOnlyBlazorApp_GoesIntoItsModule_WhereItsComponentIsSeen()
    {
        // eShopLite's Store, converted and joined into a new host: "'App' could not be found" in the host's program.
        const string Module = "using FusionModules;\n\n[assembly: HostingStartup(typeof(Store.Module))]\n\nnamespace Store;\n\ninternal sealed class Module : ModuleBase\n{\n}\n";
        using var fixture = new Fixture(
            ("Host/Host.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Host/Program.cs", HostProgram),
            ("Store/Program.cs", "using Store.Components;\n\nvar builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.MapStaticAssets();\napp.MapRazorComponents<App>()\n    .AddInteractiveServerRenderMode();\napp.Run();\n"),
            ("Store/Module.cs", Module),
            ("Store/Components/App.razor", "<Routes />\n"),
            ("Catalog/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.Run();\n"));

        var (held, overlay, report) = Run(fixture, joiner => joiner.Programs(fixture["Host/Host.csproj"], [JoinProgramsTests.Module("Store"), JoinProgramsTests.Module("Catalog")]));

        await Assert.That(held).IsTrue().Because(string.Join("\n", report.Problems.Select(problem => problem.OneLine)));
        await Assert.That(overlay.Text(fixture["Host/Program.cs"])!).Contains("app.MapStaticAssets();").And.DoesNotContain("MapRazorComponents");
        await Assert.That(overlay.Text(fixture["Store/Module.cs"])!).Contains("using Store.Components;").And.Contains(
            "    protected override void Configure(IApplicationBuilder app)\n    {\n        app.UseEndpoints(endpoints => endpoints.MapRazorComponents<App>()\n            .AddInteractiveServerRenderMode());\n    }\n");
    }

    [Test]
    public async Task AnOwnCall_WithALocalThatNamesTheBuildersMember_IsTheSameArguments_AsTheMember()
    {
        // progcoder: Discount.Grpc's `var cfg = builder.Configuration; … AddDistributedTracing(cfg)` against
        // Catalog.Api's AddDistributedTracing(builder.Configuration) — one value — was "called here with other arguments".
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Shared/Shared.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />\n"),
            ("Shared/Tracing.cs", "public static class Tracing\n{\n    public static IServiceCollection AddDistributedTracing(this IServiceCollection services, IConfiguration configuration) => services;\n}\n"),
            ("Catalog/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddDistributedTracing(builder.Configuration);\nvar app = builder.Build();\napp.Run();\n"),
            ("Discount/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar cfg = builder.Configuration;\nbuilder.Services.AddDistributedTracing(cfg);\nvar app = builder.Build();\napp.Run();\n"));

        var (_, overlay, report) = Run(fixture, joiner => joiner.Programs(fixture["Host/Host.csproj"], [Module("Catalog"), Module("Discount")]));
        var text = overlay.Text(fixture["Host/Program.cs"]) ?? string.Empty;

        await Assert.That(report.Problems).DoesNotContain(problem => problem.Message.Contains("AddDistributedTracing", StringComparison.Ordinal)).Because(string.Join("\n", report.Problems.Select(problem => problem.OneLine)));
        await Assert.That(System.Text.RegularExpressions.Regex.Count(text, @"AddDistributedTracing\(")).IsEqualTo(1).Because(text);
    }

    [Test]
    public async Task AStatementNamingTheModulesOwnType_ThatTheHostDeclaresToo_IsAProblem_NotTheHostsType()
    {
        // eShop: WebhookClient's app.MapRazorComponents<App>() in the host's program (WebApp,
        // its own App) mapped the store's App twice and WebhookClient's not at all — silently.
        using var fixture = new Fixture(
            ("Host/Host.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <ItemGroup>\n    <ProjectReference Include=\"../Hooks/Hooks.csproj\" Aliases=\"modules\" />\n  </ItemGroup>\n</Project>\n"),
            ("Host/Program.cs", "var builder = WebApplication.CreateBuilder(args);\n\nvar app = builder.Build();\n\napp.MapRazorComponents<App>();\n\nawait app.RunAsync();\n"),
            ("Host/Components/App.razor", "<Routes />\n"),
            ("Hooks/Hooks.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Hooks/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.MapRazorComponents<App>().AddInteractiveServerRenderMode();\napp.Run();\n"),
            ("Hooks/Components/App.razor", "<Routes />\n"));

        var (held, _, report) = Run(fixture, joiner => joiner.Programs(fixture["Host/Host.csproj"], [Module("Hooks")]));

        await Assert.That(held).IsFalse();
        var problem = report.Problems.Single();
        await Assert.That($"{problem.File}:{problem.Line}").IsEqualTo("Hooks/Program.cs:3");
        // eShop: "move it into Configure" mapped a second /_blazor hub; one host is one Blazor app.
        await Assert.That(problem.Message).Contains("maps Hooks's Blazor app (App), and the host maps its own (Host/Components/App.razor): one host is one Blazor app");
        // eShop: the reference alone did not build — convert had written the project its Module.cs.
        await Assert.That(problem.Do).IsEqualTo("Make the host map one Blazor app; then run join again.");

        // Another type of the module's own, the host's too: into Configure, as before.
        using var other = new Fixture(
            ("Host/Host.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Host/Program.cs", "var builder = WebApplication.CreateBuilder(args);\n\nvar app = builder.Build();\n\nawait app.RunAsync();\n"),
            ("Host/Hub.cs", "public sealed class Hub;\n"),
            ("Hooks/Hooks.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Hooks/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.MapHub<Hub>(\"/hub\");\napp.Run();\n"),
            ("Hooks/Hub.cs", "public sealed class Hub;\n"));
        var (_, _, otherReport) = Run(other, joiner => joiner.Programs(other["Host/Host.csproj"], [Module("Hooks")]));
        await Assert.That(otherReport.Problems.Single().Do).StartsWith("Move the statement into Hooks's module, its class Module");
    }

    [Test]
    public async Task AServicesBlock_AddsNothingTheHostsBlockMakesAlready()
    {
        // MultiShop: the host had `if (IsDevelopment) { MapOpenApi(); MapScalarApiReference(); }`; joining
        // Images and Payment, each `if (IsDevelopment) { MapOpenApi(); }`, wrote a second MapOpenApi.
        const string Service = "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddOpenApi();\nvar app = builder.Build();\nif (app.Environment.IsDevelopment())\n{\n    app.MapOpenApi();\n}\napp.MapControllers();\napp.Run();\n";
        using var fixture = new Fixture(
            ("Host/Program.cs", "using FusionModules;\n\nvar builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddOpenApi();\nvar app = builder.Build();\nif (app.Environment.IsDevelopment())\n{\n    app.MapOpenApi();\n    app.MapScalarApiReference();\n}\napp.UseModuleRouting();\nawait app.RunAsync();\n"),
            ("Images/Program.cs", Service),
            ("Payment/Program.cs", Service));

        var (held, overlay, report) = Run(fixture, joiner => joiner.Programs(fixture["Host/Host.csproj"], [Module("Images"), Module("Payment")]));
        var text = overlay.Text(fixture["Host/Program.cs"]) ?? string.Empty;

        await Assert.That(held).IsTrue().Because(string.Join("\n", report.Problems.Select(problem => problem.OneLine)));
        await Assert.That(System.Text.RegularExpressions.Regex.Count(text, @"MapOpenApi\(\)")).IsEqualTo(1).Because(text);
    }

    [Test]
    public async Task SettingsCommentKeys_AreNoKeys_ASecretIsMasked_AMultilineValueStaysOneLine()
    {
        // arcade: "//", "//Logging" and "Provider://" were keys of their own; PartnerPublicKey, a PEM,
        // broke the problem's line in twenty. progcoder: a connection string's password printed whole.
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Dice/appsettings.json", """
              {
                "//": "local overrides",
                "//Logging": "see below",
                "Provider": { "//": "signing key of the provider", "PartnerPublicKey": "-----BEGIN PUBLIC KEY-----\nAAAA\n-----END PUBLIC KEY-----" },
                "ConnectionStrings": { "Game": "Host=db;Username=game;Password=dice-secret" }
              }
              """),
            ("Fall/appsettings.json", """
              {
                "//": "other overrides",
                "//Logging": "see above",
                "Provider": { "//": "signing key of the partner", "PartnerPublicKey": "-----BEGIN PUBLIC KEY-----\nBBBB\n-----END PUBLIC KEY-----" },
                "ConnectionStrings": { "Game": "Host=db;Username=game;Password=fall-secret" }
              }
              """));

        var (held, _, report) = Run(fixture, joiner => joiner.Settings(fixture["Host/Host.csproj"], [Module("Dice"), Module("Fall")]));
        var lines = report.Problems.Select(problem => problem.OneLine).ToList();

        await Assert.That(held).IsFalse();
        await Assert.That(lines).DoesNotContain(line => line.Contains("//", StringComparison.Ordinal) && line.Contains(" is '", StringComparison.Ordinal) && line.Contains("overrides", StringComparison.Ordinal));
        await Assert.That(lines.Count).IsEqualTo(2).Because(string.Join("\n", lines));
        await Assert.That(lines).All(line => !line.Contains('\n', StringComparison.Ordinal));
        await Assert.That(string.Join("\n", lines)).DoesNotContain("dice-secret").And.DoesNotContain("fall-secret").And.DoesNotContain("AAAA");
        await Assert.That(lines).Contains(line => line.Contains("ConnectionStrings:Game is 'Host=db;Username=game;Password=***'", StringComparison.Ordinal));

        // ms-sample, eShop: a key of each module's own first; one value only where the modules may share it.
        await Assert.That(report.Problems[0].Do).StartsWith("Make each module read the value of ");
    }

    [Test]
    public async Task TheHostsLaunchProfiles_AllNameTheModules_InOneOrder()
    {
        // ms-sample: only 'http' named the modules, 'https' and 'IIS Express' ran the host without them.
        // MultiShop: the order changed between runs, as the modules were found.
        using var fixture = new Fixture(
            ("ModulesHost/Properties/launchSettings.json", """
              {
                "profiles": {
                  "http": { "commandName": "Project", "applicationUrl": "http://localhost:5080" },
                  "https": { "commandName": "Project", "applicationUrl": "https://localhost:7080;http://localhost:5080" },
                  "IIS Express": { "commandName": "IISExpress", "environmentVariables": { "ASPNETCORE_ENVIRONMENT": "Development" } },
                  "Docker": { "commandName": "Docker" }
                }
              }
              """));
        var overlay = new Overlay();
        Files.Overlay = overlay;
        try
        {
            Joiner.LaunchProfile(fixture["ModulesHost/ModulesHost.csproj"], [Module("OrderService"), Module("BasketService")]);
        }
        finally
        {
            Files.Overlay = null;
        }

        var settings = System.Text.Json.Nodes.JsonNode.Parse(overlay.Text(fixture["ModulesHost/Properties/launchSettings.json"])!)!["profiles"]!;
        foreach (var name in new[] { "http", "https", "IIS Express" })
        {
            await Assert.That((string?)settings[name]!["environmentVariables"]!["ASPNETCORE_HOSTINGSTARTUPASSEMBLIES"]).IsEqualTo("BasketService;OrderService");
        }

        await Assert.That(settings["Docker"]!["environmentVariables"]).IsNull();
    }

    [Test]
    public async Task ACollisionAPackagesMethodMakes_NamesTheAllowance_ARegistrationOfTheModules_IsAtItsLine()
    {
        // simple-store: MassTransit's AddEntityFrameworkOutbox registers IAgentRegistration, a ready object, in
        // each module — "Register … keyed (AddKeyed…)" could not be done. arcade: "registered here" stood on a
        // parameter that named the type, not on the line that registers it.
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Catalog/Module.cs", "namespace Catalog;\n\ninternal sealed class Module : ModuleBase\n{\n    protected override void ConfigureServices(IHostApplicationBuilder builder)\n    {\n        builder.Services.AddMassTransit(x => x.AddEntityFrameworkOutbox<CatalogDbContext>());\n    }\n}\n"),
            ("Order/Module.cs", "namespace Order;\n\ninternal sealed class Module : ModuleBase\n{\n    protected override void ConfigureServices(IHostApplicationBuilder builder)\n    {\n        builder.Services.AddMassTransit(x => x.AddEntityFrameworkOutbox<OrderDbContext>());\n    }\n}\n"),
            ("Catalog/Games.cs", "namespace Catalog;\n\ninternal static class Games\n{\n    public static void Use(IClock clock) { }\n\n    public static void Add(IServiceCollection services) => services.AddSingleton<IClock, CatalogClock>();\n}\n"),
            ("Order/Games.cs", "namespace Order;\n\ninternal static class Games\n{\n    public static void Add(IServiceCollection services) => services.AddSingleton<IClock, OrderClock>();\n}\n"));
        var joiner = Joiner.Over(fixture.Root);
        joiner.Joining = [Module("Catalog"), Module("Order")];
        joiner.StartProblems(
            new FusionModules.Tool.Probe.ProbeError
            {
                Stage = "startup",
                Message = "Modules register the same services (2) with different implementations. Only the last registration is resolved, so a module may be given another module's implementation:\n" +
                          "  MassTransit.IAgentRegistration\n    Catalog: EntityFrameworkInboxCleanupRegistration<CatalogDbContext>\n    Order: EntityFrameworkInboxCleanupRegistration<OrderDbContext>\n" +
                          "  Shared.IClock\n    Catalog: CatalogClock\n    Order: OrderClock\n",
            },
            fixture.Root,
            fixture["Host/Host.csproj"]);
        var problems = joiner.Report.Problems;

        var agent = problems.First(problem => problem.Message.Contains("IAgentRegistration", StringComparison.Ordinal));
        await Assert.That(agent.File).IsEqualTo("Catalog/Module.cs");
        await Assert.That(agent.Message).Contains("registered by a package's method this module calls");
        await Assert.That(agent.Do).StartsWith("Make MassTransit.IAgentRegistration listed under FusionModules:AllowedServiceCollisions in Host/appsettings.json (made by join: put it now in Catalog/appsettings.json");
        await Assert.That(agent.Do).DoesNotContain("AddKeyed");
        var clock = problems.First(problem => problem.Message.Contains("Shared.IClock", StringComparison.Ordinal) && problem.File == "Catalog/Games.cs");
        await Assert.That(clock.Line).IsEqualTo(7);
        await Assert.That(clock.Do).Contains("resolve its own IClock");
    }

    [Test]
    public async Task ASchemeThatAlreadyExists_IsAProblemAtEachRegistrationOfIt_NotAtTheHostsRun()
    {
        // eShop: WebApp's and WebhookClient's AddCookie — "Scheme already exists: Cookies" at
        // the blank line before app.Run(), with "make that line work".
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("WebApp/Extensions.cs", "static class Extensions\n{\n    public static void AddAuth(IServiceCollection services) =>\n        services.AddAuthentication()\n            .AddCookie(options => options.ExpireTimeSpan = TimeSpan.FromHours(1))\n            .AddOpenIdConnect();\n}\n"),
            ("WebhookClient/Extensions.cs", "static class Extensions\n{\n    public static void AddAuth(IServiceCollection services) =>\n        services.AddAuthentication().AddCookie(CookieAuthenticationDefaults.AuthenticationScheme, null);\n}\n"),
            ("WebhookClient.Tests/AuthTests.cs", "class AuthTests { void M(IServiceCollection s) => s.AddAuthentication().AddCookie(); }\n"));
        var joiner = Joiner.Over(fixture.Root);
        joiner.Joining = [Module("WebApp"), Module("WebhookClient")];
        joiner.StartProblems(new FusionModules.Tool.Probe.ProbeError { Stage = "startup", Message = "Scheme already exists: Cookies" }, fixture.Root, fixture["Host/Host.csproj"]);

        await Assert.That(joiner.Report.Problems.Select(problem => $"{problem.Code} {problem.File}:{problem.Line}")).IsEquivalentTo(["auth-scheme WebApp/Extensions.cs:5", "auth-scheme WebhookClient/Extensions.cs:4"]);
        await Assert.That(joiner.Report.Problems[0].Message).Contains("registered here and at WebhookClient/Extensions.cs:4");
        await Assert.That(joiner.Report.Problems[0].Do).Contains("a name of its own");
    }

    [Test]
    public async Task ASingletonOneMethodOfTheSolutionsMakesWithEachModulesValues_IsAtTheModulesCall_AndAtItsRegistration()
    {
        // arcade: each game's Module calls AddFairRounds(configuration, "<game>") of shared/fair, which calls
        // AddFairSeedProtection(game) — CreateProtector(Purpose(game)) as IDataProtector — and registers
        // new FairGame(game). The start's check names the method and the values; join places them where
        // the module calls into shared/fair and where shared/fair registers, and the Do is one a person can do.
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("shared/fair/FairSeedProtection.cs", "namespace Fair;\n\npublic static class FairSeedProtection\n{\n    public static IServiceCollection AddFairSeedProtection(this IServiceCollection services, string game)\n    {\n        services.AddSingleton(sp => sp.GetRequiredService<IDataProtectionProvider>().CreateProtector(\"fair:\" + game));\n        return services;\n    }\n}\n"),
            ("shared/fair/FairServiceCollectionExtensions.cs", "namespace Fair;\n\npublic static class FairServiceCollectionExtensions\n{\n    public static IServiceCollection AddFairRounds(this IServiceCollection services, string game)\n    {\n        services.AddFairSeedProtection(game);\n        services.AddSingleton(new FairGame(game));\n        return services;\n    }\n}\n"),
            ("Coinflip/Module.cs", "namespace Coinflip;\n\ninternal sealed class Module : ModuleBase\n{\n    protected override void ConfigureServices(IHostApplicationBuilder builder)\n    {\n        builder.Services.AddFairRounds(\"coinflip\");\n    }\n}\n"),
            ("Dice/Module.cs", "namespace Dice;\n\ninternal sealed class Module : ModuleBase\n{\n    protected override void ConfigureServices(IHostApplicationBuilder builder)\n    {\n        builder.Services.AddFairRounds(\"dice\");\n    }\n}\n"));
        var joiner = Joiner.Over(fixture.Root);
        joiner.Joining = [Module("Coinflip"), Module("Dice")];
        joiner.StartProblems(
            new FusionModules.Tool.Probe.ProbeError
            {
                Stage = "startup",
                Message = "Modules register the same services (2) with different implementations. Only the last registration is resolved, so a module may be given another module's implementation:\n" +
                          "  Microsoft.AspNetCore.DataProtection.IDataProtector\n    Coinflip: factory in AddFairSeedProtection (game = coinflip)\n    Dice: factory in AddFairSeedProtection (game = dice)\n" +
                          "  Fair.FairGame\n    Coinflip: FairGame (Code = coinflip)\n    Dice: FairGame (Code = dice)\n",
            },
            fixture.Root,
            fixture["Host/Host.csproj"]);
        var problems = joiner.Report.Problems;

        var protector = problems.Where(problem => problem.Message.Contains("IDataProtector", StringComparison.Ordinal)).ToList();
        await Assert.That(protector.Select(problem => $"{problem.File}:{problem.Line}")).Contains("Coinflip/Module.cs:7").And.Contains("Dice/Module.cs:7").And.Contains("shared/fair/FairSeedProtection.cs:5");
        await Assert.That(protector[0].Message).Contains("made by AddFairSeedProtection with the module's own values (Coinflip: game = coinflip)");
        await Assert.That(protector[0].Do).Contains("resolve its own").And.DoesNotContain("AllowedServiceCollisions");
        var game = problems.Where(problem => problem.Message.Contains("Fair.FairGame", StringComparison.Ordinal)).ToList();
        await Assert.That(game.Select(problem => $"{problem.File}:{problem.Line}")).Contains("Coinflip/Module.cs:7").And.Contains("shared/fair/FairServiceCollectionExtensions.cs:8");
    }

    [Test]
    public async Task ABuilderAMethodOfTheSolutionsMakes_IsItsBodyInPlaceOfTheCall_OnItsLine_OrAProblemThatListsIt()
    {
        // arcade: 19 programs began var builder = ArcadeHost.CreateBuilder(args[, DbTlsMode.VerifyServerCertificate]);
        // and join said "Build the application with var builder = WebApplication.CreateBuilder(args)" — which
        // would lose the UTF-8 console, the partners' configuration, ValidateOnBuild and the service defaults.
        using var fixture = new Fixture(
            ("shared/utils/Platform/Hosting/ArcadeHost.cs", """
                using Microsoft.AspNetCore.Builder;
                using Microsoft.Extensions.Hosting;
                using arcade.utils.Platform.Config;
                using System.Text;

                namespace arcade.utils.Platform.Hosting;

                public static class ArcadeHost
                {
                    // sharedDbTls: most services Permissive; auth checks the certificate.
                    public static WebApplicationBuilder CreateBuilder(
                        string[] args, DbTlsMode sharedDbTls = DbTlsMode.Permissive)
                    {
                        Console.OutputEncoding = Encoding.UTF8;

                        var builder = WebApplication.CreateBuilder(args);
                        PartnerRegistry.AddSources(builder.Configuration);

                        // A lost registration fails the start, not the first request.
                        builder.Host.UseDefaultServiceProvider(o => o.ValidateOnBuild = true);

                        builder.AddArcadeServiceDefaults(sharedDbTls);

                        return builder;
                    }

                    public static WebApplicationBuilder CreateTwice(string[] args)
                    {
                        var builder = WebApplication.CreateBuilder(args);
                        if (args.Length > 0)
                        {
                            return builder;
                        }

                        return builder;
                    }
                }
                """));
        var sources = () => (IEnumerable<string>)[fixture["shared/utils/Platform/Hosting/ArcadeHost.cs"]];
        const string Auth = "using arcade.utils.Platform.Hosting;\n\nvar builder = ArcadeHost.CreateBuilder(args, DbTlsMode.VerifyServerCertificate);\nbuilder.Services.AddAuth();\nvar app = builder.Build();\napp.Run();\n";

        var inlined = OwnBuilder.Inline(Auth, sources);

        await Assert.That(inlined.Refused).IsNull();
        await Assert.That(inlined.Note!).Contains("ArcadeHost.CreateBuilder(args, sharedDbTls)'s body in place of its call");
        var lines = inlined.Text.Split('\n');
        await Assert.That(lines.Length).IsEqualTo(Auth.Split('\n').Length).Because("every later line keeps its number");
        await Assert.That(lines[0]).StartsWith("using Microsoft.AspNetCore.Builder; using Microsoft.Extensions.Hosting; using arcade.utils.Platform.Config; using System.Text; using arcade.utils.Platform.Hosting;");
        await Assert.That(lines[2]).IsEqualTo("Console.OutputEncoding = Encoding.UTF8; var builder = WebApplication.CreateBuilder(args); PartnerRegistry.AddSources(builder.Configuration); builder.Host.UseDefaultServiceProvider(o => o.ValidateOnBuild = true); builder.AddArcadeServiceDefaults(DbTlsMode.VerifyServerCertificate);");
        var (parts, _, why) = ProgramParts.Parse("Program.cs", inlined.Text);
        await Assert.That(why).IsNull();
        await Assert.That(parts!.Before.Select(statement => statement.ToString())).IsEquivalentTo(["Console.OutputEncoding = Encoding.UTF8;"]);
        await Assert.That(parts.Registrations.Select(statement => statement.ToString())).Contains("builder.AddArcadeServiceDefaults(DbTlsMode.VerifyServerCertificate);");

        // The default where the call gives none; a program of its own name for the builder.
        var admin = OwnBuilder.Inline("var web = ArcadeHost.CreateBuilder(args);\nvar app = web.Build();\napp.Run();\n", sources);
        await Assert.That(admin.Text).Contains("web.AddArcadeServiceDefaults(DbTlsMode.Permissive);").And.Contains("var web = WebApplication.CreateBuilder(args);");

        // Two returns: not plain — a problem at the call, its Do the method's statements, nothing lost.
        var twice = OwnBuilder.Inline("var builder = ArcadeHost.CreateTwice(args);\nvar app = builder.Build();\napp.Run();\n", sources);
        await Assert.That(twice.Refused).IsNotNull();
        await Assert.That(twice.Line).IsEqualTo(1);
        await Assert.That(twice.Refused!.Value.Do).Contains("write its builder as CreateTwice makes it, in place of the call");

        // A program of WebApplication.CreateBuilder is left as it is.
        const string Plain = "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.Run();\n";
        await Assert.That(OwnBuilder.Inline(Plain, sources).Text).IsEqualTo(Plain);

        // arcade, 11: a body that calls an internal method of its library — in the program it does not
        // build; verify said so a run later, "the module's own code", its Do moving the builder's line into a module.
        using var hidden = new Fixture(
            ("shared/Host.cs", "public static class Host2\n{\n    public static WebApplicationBuilder CreateBuilder(string[] args)\n    {\n        var builder = WebApplication.CreateBuilder(args);\n        builder.AddDefaults();\n        return builder;\n    }\n}\n"),
            ("shared/Defaults.cs", "public static class Defaults\n{\n    internal static WebApplicationBuilder AddDefaults(this WebApplicationBuilder builder) => builder;\n}\n"));
        var refused = OwnBuilder.Inline("var builder = Host2.CreateBuilder(args);\nvar app = builder.Build();\napp.Run();\n", () => [hidden["shared/Host.cs"], hidden["shared/Defaults.cs"]]);
        await Assert.That(refused.Refused).IsNotNull();
        await Assert.That(refused.Line).IsEqualTo(1);
        await Assert.That(refused.Refused!.Value.Why).Contains("whose body calls AddDefaults — internal (Defaults.cs)");
        await Assert.That(refused.Refused!.Value.Do).StartsWith("Make the builder's body reach AddDefaults from this program");

        // progcoder: a worker's Host.CreateApplicationBuilder(args) is read as WebApplication.CreateBuilder(args), not a problem.
        const string Worker = "var builder = Host.CreateApplicationBuilder(args);\nbuilder.Services.AddHostedService<Outbox>();\nvar host = builder.Build();\nhost.Run();\n";
        var worker = OwnBuilder.Inline(Worker, sources);
        await Assert.That(worker.Refused).IsNull();
        await Assert.That(worker.Text).StartsWith("var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddHostedService<Outbox>();");
        await Assert.That(worker.Note!).Contains("read as WebApplication.CreateBuilder(args)");
        await Assert.That(OwnBuilder.Inline("var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { Args = args });\nvar host = builder.Build();\nhost.Run();\n", sources).Refused).IsNotNull()
            .Because("settings of its own are not read so");
    }

    [Test]
    public async Task AnOwnCall_WithOtherArguments_NamesEachParameterThatDiffers_ItsValues_AndTheirPlaces()
    {
        // arcade: "ConfigureArcadeServices is called here with other arguments than at game-dice/Program.cs:10" —
        // not which argument (serviceName) nor its values; the session compared the calls and read the method itself.
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("shared/Shared.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />\n"),
            ("shared/Services.cs", "public static class Services\n{\n    public static IServiceCollection ConfigureShop(this IServiceCollection services, string serviceName, int port = 80, bool verbose = false) => services;\n}\n"),
            ("admin/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.ConfigureShop(\"admin\", 80);\nvar app = builder.Build();\napp.Run();\n"),
            ("dice/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.ConfigureShop(serviceName: \"dice\", verbose: true);\nvar app = builder.Build();\napp.Run();\n"));

        var (_, _, report) = Run(fixture, joiner => joiner.Programs(fixture["Host/Host.csproj"], [Module("admin"), Module("dice")]));
        var dice = report.Problems.Single(problem => problem.Code == "own-call" && problem.File == "dice/Program.cs");

        await Assert.That(dice.Message).Contains("ConfigureShop is called here with other arguments than at admin/Program.cs:2 (serviceName: \"dice\" at dice/Program.cs:2, \"admin\" at admin/Program.cs:2; verbose: true at dice/Program.cs:2, its default false at admin/Program.cs:2)");
        // The same value — 80 given, 80 by default — is no difference.
        await Assert.That(dice.Message).DoesNotContain("port:");
        await Assert.That(dice.Do).DoesNotContain("serviceName");
    }

    [Test]
    public async Task AnOwnCall_FromTheBuildersBody_SaysItIsInThatBody_NotInTheLinesText()
    {
        // arcade: "AddArcadeServiceDefaults is called here with other arguments" stood at
        // auth/Program.cs:3, var builder = ArcadeHost.CreateBuilder(args, DbTlsMode.VerifyServerCertificate); — no such call there.
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("shared/Hosting/ArcadeHost.cs", """
                using Microsoft.AspNetCore.Builder;

                public static class ArcadeHost
                {
                    public static WebApplicationBuilder CreateBuilder(string[] args, DbTlsMode sharedDbTls = DbTlsMode.Permissive)
                    {
                        var builder = WebApplication.CreateBuilder(args);
                        builder.AddArcadeServiceDefaults(sharedDbTls);
                        return builder;
                    }

                    public static WebApplicationBuilder AddArcadeServiceDefaults(this WebApplicationBuilder builder, DbTlsMode tls) => builder;
                }
                """),
            ("admin/Program.cs", "var builder = ArcadeHost.CreateBuilder(args);\nvar app = builder.Build();\napp.Run();\n"),
            ("auth/Program.cs", "using System;\n\nvar builder = ArcadeHost.CreateBuilder(args, DbTlsMode.VerifyServerCertificate);\nvar app = builder.Build();\napp.Run();\n"));

        var (_, _, report) = Run(fixture, joiner => joiner.Programs(fixture["Host/Host.csproj"], [Module("admin"), Module("auth")]));
        var own = report.Problems.Where(problem => problem.Code == "own-call" && problem.Message.Contains("AddArcadeServiceDefaults", StringComparison.Ordinal)).ToList();

        await Assert.That(own).IsNotEmpty();
        var auth = own.Single(problem => problem.File == "auth/Program.cs");
        await Assert.That(auth.Line).IsEqualTo(3);
        await Assert.That(auth.Message).Contains("not in this line's text: in the body of the builder method it calls (var builder = ArcadeHost.CreateBuilder(args, DbTlsMode.VerifyServerCertificate);)");
        await Assert.That(own.Where(problem => problem.File == "admin/Program.cs")).All(problem => problem.Message.Contains("(var builder = ArcadeHost.CreateBuilder(args);)", StringComparison.Ordinal));
    }

    [Test]
    public async Task ABuildersBody_ThatWouldNotMeanInTheProgramWhatItMeansInTheMethod_IsNotWritten_ButAProblemAtTheCall()
    {
        // arcade: CreateBuilder assigned its parameter, sharedDbTls = builder.Configuration.GetValue(…, sharedDbTls);
        // inlined, the default stood left of '=' — DbTlsMode.Permissive = …, CS0131 in the program join wrote, a
        // verify Do that moved the builder's line, and "DbTlsMode.Permissive is the process's". With a local of its
        // own instead, five programs each declared 'dbTls' and the own-call problem said so five times.
        static string Host(string body) => $$"""
            using Microsoft.AspNetCore.Builder;

            public static class ArcadeHost
            {
                public static WebApplicationBuilder CreateBuilder(string[] args, DbTlsMode sharedDbTls = DbTlsMode.Permissive)
                {
                    var builder = WebApplication.CreateBuilder(args);
            {{body}}
                    builder.AddArcadeServiceDefaults(sharedDbTls);
                    return builder;
                }

                public static WebApplicationBuilder AddArcadeServiceDefaults(this WebApplicationBuilder builder, DbTlsMode tls) => builder;
            }
            """;
        foreach (var (body, why) in new[]
                 {
                     ("        sharedDbTls = builder.Configuration.GetValue(\"DB_SHARED_TLS_MODE\", sharedDbTls);", "assigns its parameter 'sharedDbTls' (sharedDbTls = builder.Configuration.GetValue(\"DB_SHARED_TLS_MODE\", sharedDbTls);, at ArcadeHost.cs:8)"),
                     ("        var dbTls = builder.Configuration.GetValue(\"DB_SHARED_TLS_MODE\", sharedDbTls);", "declares a local of its own, 'dbTls'"),
                     ("        builder.Services.Configure<Tls>(tls => tls.Mode = sharedDbTls);", "captures its parameter 'sharedDbTls' in a lambda"),
                 })
        {
            using var fixture = new Fixture(
                ("Host/Program.cs", HostProgram),
                ("shared/Hosting/ArcadeHost.cs", Host(body)),
                ("admin/Program.cs", "var builder = ArcadeHost.CreateBuilder(args);\nvar app = builder.Build();\napp.Run();\n"),
                ("auth/Program.cs", "using System;\n\nvar builder = ArcadeHost.CreateBuilder(args, DbTlsMode.VerifyServerCertificate);\nvar app = builder.Build();\napp.Run();\n"));

            var (held, overlay, report) = Run(fixture, joiner => joiner.Programs(fixture["Host/Host.csproj"], [Module("admin"), Module("auth")]));

            await Assert.That(held).IsFalse();
            var problems = report.Problems.Where(problem => problem.Stage == "program").ToList();
            await Assert.That(problems.Select(problem => $"{problem.File}:{problem.Line}")).IsEquivalentTo(["admin/Program.cs:1", "auth/Program.cs:3"]);
            await Assert.That(problems).All(problem => problem.Message.Contains($"whose body {why}", StringComparison.Ordinal));
            await Assert.That(problems.Select(problem => problem.Do).Distinct(StringComparer.Ordinal)).IsEquivalentTo(["Make this program write its builder as CreateBuilder makes it, in place of the call; then run join again."]);
            await Assert.That(report.Problems.Where(problem => problem.Code == "own-call")).IsEmpty();
            await Assert.That(report.Said()).All(note => !note.Contains("is the process's", StringComparison.Ordinal));
            await Assert.That(overlay.Text(fixture["Host/Program.cs"]) ?? HostProgram).IsEqualTo(HostProgram).Because("nothing of the builder's body is written");
        }
    }

    [Test]
    public async Task WhatTheProgramsRegister_CollidingOnceTheyAreTheModules_IsAProblemOfTheProgramStep_AtTheLineThatRegistersIt()
    {
        // progcoder: Inventory's and Order's programs call AddInfrastructureServices(configuration), each its
        // own, each registering an ISaveChangesInterceptor of its own. convert counts what a program keeps as
        // the program's; join moved the calls into the modules, and its inner convert found the collision a
        // round later (05). Now join's program step says so, at the lines that register it.
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Inventory/Inventory.Api/Inventory.Api.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <ItemGroup>\n    <ProjectReference Include=\"../Inventory.Infrastructure/Inventory.Infrastructure.csproj\" />\n  </ItemGroup>\n</Project>\n"),
            ("Inventory/Inventory.Infrastructure/Inventory.Infrastructure.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />\n"),
            ("Inventory/Inventory.Infrastructure/DependencyInjection.cs", "namespace Inventory.Infrastructure;\n\npublic static class DependencyInjection\n{\n    public static IServiceCollection AddInfrastructureServices(this IServiceCollection services)\n    {\n        services.AddScoped<ISaveChangesInterceptor, AuditableEntityInterceptor>();\n        return services;\n    }\n}\n"),
            ("Order/Order.Api/Order.Api.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <ItemGroup>\n    <ProjectReference Include=\"../Order.Infrastructure/Order.Infrastructure.csproj\" />\n  </ItemGroup>\n</Project>\n"),
            ("Order/Order.Infrastructure/Order.Infrastructure.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />\n"),
            ("Order/Order.Infrastructure/DependencyInjection.cs", "namespace Order.Infrastructure;\n\npublic static class DependencyInjection\n{\n    public static IServiceCollection AddInfrastructureServices(this IServiceCollection services)\n    {\n        services.AddScoped<IMediator, Mediator>();\n        services.AddScoped<ISaveChangesInterceptor, DispatchDomainEventsInterceptor>();\n        return services;\n    }\n}\n"));
        static (HostInfo, ProjectInfo) Service(string name, string project, params (string Type, string Assembly, string Implementation, string ImplementationAssembly, string? Module)[] registered) =>
            (new HostInfo
            {
                Service = name,
                Project = project,
                Runtime = new ProbeOutput
                {
                    Modules = [new ProbeModule()],
                    Services = [.. registered.Select(item => new ProbeService { ServiceType = item.Type, ServiceAssembly = item.Assembly, Lifetime = "Scoped", Implementation = "type", ImplementationType = item.Implementation, Assembly = item.ImplementationAssembly, Module = item.Module })],
                },
            }, new ProjectInfo { Path = project, Name = Path.GetFileNameWithoutExtension(project), AssemblyName = Path.GetFileNameWithoutExtension(project) });
        // run-aspnetcore, progcoder: AddCarter()'s ICarterModule and IValidator — join makes AddCarter()
        // once in the host's program, for every module — were problems asking for AllowedServiceCollisions.
        var inventory = Service("inventory-api", "Inventory/Inventory.Api/Inventory.Api.csproj",
            ("Microsoft.EntityFrameworkCore.Diagnostics.ISaveChangesInterceptor", "Microsoft.EntityFrameworkCore", "Inventory.Infrastructure.AuditableEntityInterceptor", "Inventory.Infrastructure", null),
            ("Shared.IClock", "Shared", "Inventory.Api.InventoryClock", "Inventory.Api", "Inventory"),
            ("Carter.ICarterModule", "Carter", "Inventory.Api.StockEndpoints", "Inventory.Api", null),
            ("FluentValidation.IValidator", "FluentValidation", "Inventory.Api.StockValidator", "Inventory.Api", null));
        var order = Service("order-api", "Order/Order.Api/Order.Api.csproj",
            ("Microsoft.EntityFrameworkCore.Diagnostics.ISaveChangesInterceptor", "Microsoft.EntityFrameworkCore", "Order.Infrastructure.DispatchDomainEventsInterceptor", "Order.Infrastructure", null),
            ("Shared.IClock", "Shared", "Order.Api.OrderClock", "Order.Api", "Order"),
            ("Carter.ICarterModule", "Carter", "Order.Api.OrderEndpoints", "Order.Api", null),
            ("FluentValidation.IValidator", "FluentValidation", "Order.Api.OrderValidator", "Order.Api", null));
        var after = new InventoryDocument
        {
            Root = fixture.Root,
            Projects = [.. new[] { "Inventory.Api", "Inventory.Infrastructure", "Order.Api", "Order.Infrastructure", "Shared" }.Select(name => new ProjectInfo { Path = $"{name}/{name}.csproj", Name = name, AssemblyName = name })],
        };
        var joiner = Joiner.Over(fixture.Root);

        var held = joiner.ProgramCollisions([inventory, order], after, fixture["Host/Host.csproj"]);

        await Assert.That(held).IsFalse();
        var problems = joiner.Report.Problems;
        await Assert.That(problems.Select(problem => $"{problem.Stage} {problem.File}:{problem.Line}")).IsEquivalentTo([
            "program Inventory/Inventory.Infrastructure/DependencyInjection.cs:7",
            "program Order/Order.Infrastructure/DependencyInjection.cs:8",
        ]).Because("Shared.IClock is two modules' already: convert's marker, not join's");
        await Assert.That(problems[0].Message).Contains("by what its program calls — join puts the program's statements into the host's program and its module —").And.Contains("order-api: Order.Infrastructure.DispatchDomainEventsInterceptor");
        await Assert.That(problems[0].Do).Contains("resolve its own").And.DoesNotContain("run convert");
        await Assert.That(joiner.Report.Said()).Contains("Carter.ICarterModule: registered by AddCarter(), which join makes once in the host's program for every module — one sequence of every module's, no collision");
        await Assert.That(joiner.Report.Said()).Contains(note => note.StartsWith("FluentValidation.IValidator: registered by AddCarter()", StringComparison.Ordinal));

        // Allowed in the services' settings: the startup check would let it pass, and so does join.
        inventory.Item1.Configuration = new(StringComparer.Ordinal) { ["Inventory/Inventory.Api/appsettings.json"] = new(StringComparer.Ordinal) { ["FusionModules:AllowedServiceCollisions"] = "ISaveChangesInterceptor" } };
        var allowing = Joiner.Over(fixture.Root);
        await Assert.That(allowing.ProgramCollisions([inventory, order], after, fixture["Host/Host.csproj"])).IsTrue();

        // A service the probe did not read is not checked, and a line says so (run-aspnetcore: basket.api's
        // IValidator came up only on the run it first started).
        var basket = (new HostInfo { Service = "basket-api", Project = "Basket/Basket.Api/Basket.Api.csproj", Runtime = new ProbeOutput { Status = "failed" } }, new ProjectInfo { Path = "Basket/Basket.Api/Basket.Api.csproj", Name = "Basket.Api" });
        var unread = Joiner.Over(fixture.Root);
        unread.ProgramCollisions([inventory, basket], after, fixture["Host/Host.csproj"]);
        await Assert.That(unread.Report.Said()).Contains(note => note.StartsWith("basket-api: not probed after convert (failed)", StringComparison.Ordinal));
    }

    [Test]
    public async Task ACollisionNoLineNames_IsAtTheCallThatRegistersIt_ItsAllowanceInThePartiesFiles()
    {
        // run-aspnetcore, D8 (Carter's ICarterModule then; a package's type of the same shape now — AddCarter() join
        // makes once in the host): ICarterModule (AddCarter() at Catalog's Program.cs:6 and Ordering's
        // DependencyInjection.cs) stood at Program.cs(1,1); the Do named Basket's appsettings.json — no party
        // to it — and not the value's shape.
        using var fixture = new Fixture(
            ("Host/Host.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Catalog/Catalog.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Catalog/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar assembly = typeof(Program).Assembly;\nbuilder.Services.AddHangfire();\nvar app = builder.Build();\napp.Run();\n"),
            ("Ordering/Ordering.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Ordering/DependencyInjection.cs", "namespace Ordering;\n\npublic static class DependencyInjection\n{\n    public static IServiceCollection AddApiServices(this IServiceCollection services)\n    {\n        services.AddHangfire();\n        return services;\n    }\n}\n"),
            ("Ordering/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddApiServices();\nvar app = builder.Build();\napp.Run();\n"),
            ("Basket/Basket.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Basket/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.Run();\n"));
        static (HostInfo, ProjectInfo) Service(string name, string folder, params string[] modules) =>
            (new HostInfo
            {
                Service = name,
                Project = $"{folder}/{folder}.csproj",
                Runtime = new ProbeOutput
                {
                    Modules = [new ProbeModule()],
                    Services = [.. modules.Select(module => new ProbeService { ServiceType = "Hangfire.IHangfireJob", ServiceAssembly = "Hangfire", Lifetime = "Singleton", Implementation = "type", ImplementationType = $"{folder}.{module}", Assembly = folder })],
                },
            }, new ProjectInfo { Path = $"{folder}/{folder}.csproj", Name = folder, AssemblyName = folder });
        var catalog = Service("catalog-api", "Catalog", "Products");
        var ordering = Service("ordering-api", "Ordering", "Orders");
        var basket = Service("basket-api", "Basket");
        var after = new InventoryDocument { Root = fixture.Root, Projects = [catalog.Item2, ordering.Item2, basket.Item2] };
        var joiner = Joiner.Over(fixture.Root);
        joiner.Joining = [basket, catalog, ordering];

        var held = joiner.ProgramCollisions([basket, catalog, ordering], after, fixture["Host/Host.csproj"]);

        await Assert.That(held).IsFalse();
        await Assert.That(joiner.Report.Problems.Select(problem => $"{problem.File}:{problem.Line}")).IsEquivalentTo(["Catalog/Program.cs:3", "Ordering/DependencyInjection.cs:7"]);
        var doing = joiner.Report.Problems[0].Do;
        await Assert.That(doing).IsEqualTo("Make each module resolve its own IHangfireJob in the host; then run join again.");
        // The same problem said again is one (simple-store: Identity's Program.cs(35,1) twice, word for word).
        joiner.ProgramCollisions([basket, catalog, ordering], after, fixture["Host/Host.csproj"]);
        await Assert.That(joiner.Report.Problems.Count).IsEqualTo(2);

        // In a run, the programs step has taken Catalog's program out before the collisions
        // are found — AddCarter() in it stood at Program.cs(1,1) again.
        await File.WriteAllTextAsync(fixture["Host/Program.cs"], HostProgram);
        var (_, overlay, run) = Run(fixture, step =>
        {
            step.Joining = [basket, catalog, ordering];
            step.Programs(fixture["Host/Host.csproj"], [basket, catalog, ordering]);
            return step.ProgramCollisions([basket, catalog, ordering], after, fixture["Host/Host.csproj"]);
        });
        await Assert.That(overlay.Removed()).Contains(fixture["Catalog/Program.cs"]).Because("the programs step took it out");
        await Assert.That(run.Problems.Where(problem => problem.Code == "service-collision").Select(problem => $"{problem.File}:{problem.Line}")).Contains("Catalog/Program.cs:3");
    }

    /// <summary>eShopOnWeb: "cannot convert from IConfigurationManager to ConfigurationManager" and IHostEnvironment, at five places of two modules.</summary>
    [Test]
    public async Task AStatementThatGoesIntoTheModule_TakesWhatTheModulesBuilderHas()
    {
        const string Methods = """
            namespace Web;

            public static class Registrations
            {
                public static void AddDatabaseContexts(this IServiceCollection services, IWebHostEnvironment environment, ConfigurationManager configuration) =>
                    services.AddLocal(configuration);

                public static void AddLocal(this IServiceCollection services, Microsoft.Extensions.Configuration.ConfigurationManager? configuration) { }

                public static void AddOther(this IServiceCollection services, ConfigurationManager configuration) { }
            }
            """;
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Web/Module.cs", "using FusionModules;\n\nnamespace Web;\n\ninternal sealed class Module : ModuleBase\n{\n}\n"),
            ("Web/Registrations.cs", Methods),
            ("Web/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddDatabaseContexts(builder.Environment, builder.Configuration);\nvar app = builder.Build();\napp.Run();\n"));

        var (held, overlay, report) = Run(fixture, joiner => joiner.Programs(fixture["Host/Host.csproj"], [Module("Web")]));

        await Assert.That(held).IsTrue().Because(string.Join("\n", report.Problems.Select(problem => problem.OneLine)));
        await Assert.That(overlay.Text(fixture["Web/Module.cs"])!).Contains("AddDatabaseContexts((Microsoft.AspNetCore.Hosting.IWebHostEnvironment)builder.Environment, builder.Configuration);");
        await Assert.That(overlay.Text(fixture["Web/Registrations.cs"])!).Contains("IWebHostEnvironment environment, IConfigurationManager configuration)")
            .And.Contains("Microsoft.Extensions.Configuration.IConfigurationManager? configuration)").And.Contains("AddOther(this IServiceCollection services, ConfigurationManager configuration)");
    }

    /// <summary>eShopOnWeb's builder.Configuration.AddConfigurationFile("appsettings.test.json"): its module could not add it, and the host cannot name it.</summary>
    [Test]
    public async Task TheServicesOwnConfigurationSource_IsAProblem_WithWhereItGoes()
    {
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Web/Module.cs", "using FusionModules;\n\nnamespace Web;\n\ninternal sealed class Module : ModuleBase\n{\n}\n"),
            ("Web/Sources.cs", "namespace Web;\n\npublic static class Sources\n{\n    public static void AddTestFile(this ConfigurationManager configuration) => configuration.AddJsonFile(\"test.json\", true);\n}\n"),
            ("Web/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.Configuration.AddTestFile();\nvar app = builder.Build();\napp.Run();\n"));

        var (held, _, report) = Run(fixture, joiner => joiner.Programs(fixture["Host/Host.csproj"], [Module("Web")]));

        await Assert.That(held).IsFalse();
        await Assert.That(report.Problems.Single().OneLine).StartsWith("Web/Program.cs(2,1): join program: AddTestFile, ").And.Contains("Do: Call AddTestFile in ").And.Contains("ConfigureAppConfiguration(");
    }

    [Test]
    public async Task ARegistrationNamingTheServicesOwnCode_GoesIntoItsModule_OneWithAProgramsLocalStays()
    {
        // run-aspnetcore's AddApiServices and eShop's AddIdentity<ApplicationUser, …>: convert said "stays",
        // join's verify then asked to move them by hand. simple-store's AddAuthentication used the program's jwtKey.
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Ordering/Module.cs", "using FusionModules;\n\nnamespace Ordering;\n\ninternal sealed class Module : ModuleBase\n{\n    protected override void ConfigureServices(IHostApplicationBuilder builder)\n    {\n        builder.Services.AddApplicationServices(builder.Configuration);\n    }\n}\n"),
            ("Ordering/DependencyInjection.cs", "namespace Ordering;\n\npublic static class DependencyInjection\n{\n    public static IServiceCollection AddApiServices(this IServiceCollection services, IConfiguration configuration) => services;\n}\n"),
            ("Ordering/Program.cs", "var web = WebApplication.CreateBuilder(args);\nvar jwtKey = web.Configuration[\"Jwt:Key\"];\nweb.Services.AddApiServices(web.Configuration);\nweb.Services.AddSingleton(new Ordering.Signing(jwtKey));\nweb.Services.AddProblemDetails();\nvar app = web.Build();\napp.Run();\n"),
            ("Ordering/Signing.cs", "namespace Ordering;\n\npublic sealed record Signing(string? Key);\n"),
            ("Identity/Module.cs", "using FusionModules;\n\nnamespace Identity;\n\ninternal sealed class Module : ModuleBase\n{\n}\n"),
            ("Identity/ApplicationUser.cs", "namespace Identity;\n\npublic sealed class ApplicationUser : IdentityUser;\n"),
            ("Identity/Program.cs", "using Microsoft.AspNetCore.Identity;\n\nvar builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddIdentity<ApplicationUser, IdentityRole>(options =>\n{\n    options.User.RequireUniqueEmail = true;\n});\nvar app = builder.Build();\napp.Run();\n"));

        var (held, overlay, report) = Run(fixture, joiner => joiner.Programs(fixture["Host/Host.csproj"], [Module("Ordering"), Module("Identity")]));
        var host = overlay.Text(fixture["Host/Program.cs"])!;
        var ordering = overlay.Text(fixture["Ordering/Module.cs"])!.Replace("\r\n", "\n");
        var identity = overlay.Text(fixture["Identity/Module.cs"])!.Replace("\r\n", "\n");

        await Assert.That(held).IsTrue().Because(string.Join("\n", report.Problems.Select(problem => problem.OneLine)));
        await Assert.That(host).DoesNotContain("AddApiServices").And.DoesNotContain("AddIdentity").And.Contains("AddProblemDetails");
        await Assert.That(ordering).Contains("        builder.Services.AddApplicationServices(builder.Configuration);\n\n        builder.Services.AddApiServices(builder.Configuration);\n    }\n}");
        // simple-store: every line at the method's level, not the first only.
        await Assert.That(identity).Contains("    protected override void ConfigureServices(IHostApplicationBuilder builder)\n    {\n        builder.Services.AddIdentity<ApplicationUser, IdentityRole>(options =>\n        {\n            options.User.RequireUniqueEmail = true;\n        });\n    }\n}");

        // With the program's usings (simple-store's AddMassTransit came without `using MassTransit;`).
        await Assert.That(identity).StartsWith("using FusionModules;\nusing Microsoft.AspNetCore.Identity;\n\nnamespace Identity;");
        await Assert.That(host).Contains("new Ordering.Signing(jwtKey)").Because("a local of the program's: the host's, as before");
        await Assert.That(report.Said()).Contains(note => note.StartsWith("Ordering/Program.cs:3: into Module.ConfigureServices in Ordering/Module.cs:7", StringComparison.Ordinal));
    }

    [Test]
    public async Task APackagesClientOnlyOneServiceUses_GoesIntoItsModule()
    {
        // eShop: AddRedisClient("redis") of the basket's alone stood in the host's Program.cs, where the migration by hand had it in the module.
        // The billing's infrastructure names a namespace below the library's, and the host reaches it by the module: not the host's code.
        using var fixture = Clients(("Billing/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.Run();\n"));
        fixture.Write("Host/Host.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <ItemGroup>\n    <ProjectReference Include=\"..\\Billing\\Billing.csproj\" />\n  </ItemGroup>\n</Project>\n");
        fixture.Write("Billing/Billing.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <ItemGroup>\n    <ProjectReference Include=\"..\\Billing.Infrastructure\\Billing.Infrastructure.csproj\" />\n  </ItemGroup>\n</Project>\n");
        fixture.Write("Billing.Infrastructure/Billing.Infrastructure.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />\n");
        fixture.Write("Billing.Infrastructure/Json.cs", "using StackExchange.Redis.Extensions.Core;\n");
        var (held, overlay, report) = Run(fixture, joiner => joiner.Programs(fixture["Host/Host.csproj"], [Probed(fixture, "Basket"), Probed(fixture, "Billing")]));

        await Assert.That(held).IsTrue().Because(string.Join("\n", report.Problems.Select(problem => problem.OneLine)));
        await Assert.That(overlay.Text(fixture["Host/Program.cs"])!).DoesNotContain("AddRedisClient").And.Contains("builder.Services.AddGrpc();");
        await Assert.That(overlay.Text(fixture["Basket/Module.cs"])!.Replace("\r\n", "\n")).Contains("    protected override void ConfigureServices(IHostApplicationBuilder builder)\n    {\n        builder.AddRedisClient(\"redis\");\n    }\n}");
        await Assert.That(report.Said()).Contains(note => note.StartsWith("Basket/Program.cs:2: into ", StringComparison.Ordinal) &&
            note.EndsWith("only Basket's code uses StackExchange.Redis, so its module connects to it, not the host", StringComparison.Ordinal));
    }

    [Test]
    [Arguments("another service makes the same call", "Billing/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.AddRedisClient(\"cache\");\nvar app = builder.Build();\napp.Run();\n")]
    [Arguments("a method of another module's makes it", "Billing/Cache.cs", "public static class Cache\n{\n    public static void AddCache(this IHostApplicationBuilder builder) => builder.AddRedisClient(\"cache\");\n}\n")]
    [Arguments("another service registers of the library otherwise", "Billing/Registers.txt", "StackExchange.Redis")]
    [Arguments("the host's own code uses the library", "Host/Sessions.cs", "using StackExchange.Redis;\n\npublic sealed class Sessions(IConnectionMultiplexer redis);\n")]
    [Arguments("a configuration source is added first", "Basket/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.Configuration.AddJsonFile(\"more.json\");\nbuilder.AddRedisClient(\"redis\");\nvar app = builder.Build();\napp.Run();\n")]
    [Arguments("it is given a local of the program", "Basket/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar name = args[0];\nbuilder.AddRedisClient(name);\nvar app = builder.Build();\napp.Run();\n")]
    [Arguments("the service's code does not name the library", "Basket/Repository.cs", "public sealed class Repository;\n")]
    public async Task APackagesClient_StaysInTheHost_Where(string why, string file, string content)
    {
        using var fixture = Clients((file, content));
        if (!File.Exists(fixture["Billing/Program.cs"]))
        {
            fixture.Write("Billing/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.Run();\n");
        }

        var (_, overlay, _) = Run(fixture, joiner => joiner.Programs(fixture["Host/Host.csproj"], [Probed(fixture, "Basket"), Probed(fixture, "Billing")]));

        await Assert.That(overlay.Text(fixture["Host/Program.cs"]) ?? "").Contains("AddRedisClient").Because(why);
        await Assert.That(overlay.Text(fixture["Basket/Module.cs"]) ?? "").DoesNotContain("AddRedisClient").Because(why);
    }

    /// <summary>A basket that keeps its data in Redis, beside another service, and a host; with this file of the test's own.</summary>
    private static Fixture Clients((string Path, string Content) file)
    {
        var fixture = new Fixture(
            ("Host/Host.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Host/Program.cs", HostProgram),
            ("Basket/Basket.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Basket/Module.cs", "using FusionModules;\n\nnamespace Basket;\n\ninternal sealed class Module : ModuleBase\n{\n}\n"),
            ("Basket/Repository.cs", "using StackExchange.Redis;\n\nnamespace Basket;\n\ninternal sealed class Repository(IConnectionMultiplexer redis);\n"),
            ("Basket/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.AddRedisClient(\"redis\");\nbuilder.Services.AddGrpc();\nvar app = builder.Build();\napp.Run();\n"),
            ("Billing/Billing.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Billing/Module.cs", "using FusionModules;\n\nnamespace Billing;\n\ninternal sealed class Module : ModuleBase\n{\n}\n"));
        fixture.Write(file.Path, file.Content);
        return fixture;
    }

    /// <summary>A service as its probe had it: AddRedisClient registers the library's types, as does what Registers.txt stands for.</summary>
    private static (HostInfo, ProjectInfo) Probed(Fixture fixture, string name)
    {
        var program = fixture[$"{name}/Program.cs"];
        var statements = CSharpSyntaxTree.ParseText(File.ReadAllText(program), path: program).GetRoot().DescendantNodes().OfType<StatementSyntax>().Select(statement => new ProbeStatement
        {
            Id = StatementFacts.Id(statement),
            FrameworkServices = statement.ToString().Contains("AddRedisClient", StringComparison.Ordinal) ? new(StringComparer.Ordinal) { ["StackExchange.Redis"] = 1, ["Aspire.StackExchange.Redis"] = 2, ["Microsoft.Extensions.Options"] = 3, ["OpenTelemetry.Api.ProviderBuilderExtensions"] = 4 }
                : statement.ToString().Contains("AddGrpc", StringComparison.Ordinal) ? new(StringComparer.Ordinal) { ["Grpc.AspNetCore.Server"] = 9 } : null,
        }).ToList();
        var registered = statements.SelectMany(statement => statement.FrameworkServices?.Keys ?? Enumerable.Empty<string>()).ToHashSet(StringComparer.Ordinal);
        if (File.Exists(fixture[$"{name}/Registers.txt"]))
        {
            registered.Add(File.ReadAllText(fixture[$"{name}/Registers.txt"]));
        }

        var services = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var assembly in registered)
        {
            services[assembly] = 1;
        }

        var (host, project) = Module(name);
        host.Runtime = new ProbeOutput { Status = "started", Statements = statements, FrameworkServices = services };
        return (host, project);
    }

    [Test]
    public async Task AOncePerHostCallInAMovedMethod_TheHostMakesToo_IsTakenOut_InALine()
    {
        // run-aspnetcore: Ordering.API's AddApiServices (services.AddCarter()) went into its module, the host's
        // program had builder.Services.AddCarter() of Catalog's: each Carter endpoint mapped twice, 16 join-endpoint
        // markers at the Map… lines, the cause named nowhere. join takes it out.
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Catalog/Catalog.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Catalog/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddCarter();\nbuilder.Services.AddHealthChecks().AddNpgSql(builder.Configuration.GetConnectionString(\"Database\")!);\nvar app = builder.Build();\napp.MapCarter();\napp.Run();\n"),
            ("Ordering/Ordering.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Ordering/Module.cs", "using FusionModules;\n\nnamespace Ordering;\n\ninternal sealed class Module : ModuleBase\n{\n}\n"),
            ("Ordering/DependencyInjection.cs", "namespace Ordering;\n\npublic static class DependencyInjection\n{\n    public static IServiceCollection AddApiServices(this IServiceCollection services, IConfiguration configuration)\n    {\n        services.AddCarter();\n        services.AddExceptionHandler<CustomExceptionHandler>();\n        services.AddHealthChecks().AddSqlServer(configuration.GetConnectionString(\"Database\")!);\n        return services;\n    }\n}\n"),
            ("Ordering/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddApiServices(builder.Configuration);\nvar app = builder.Build();\napp.Run();\n"));

        var joiner = Joiner.Over(fixture.Root);
        var (held, overlay, report) = Run(fixture, step => { joiner = step; return step.Programs(fixture["Host/Host.csproj"], [Module("Catalog"), Module("Ordering")]); });

        await Assert.That(held).IsTrue().Because(string.Join("\n", report.Problems.Select(problem => problem.OneLine)));
        await Assert.That(joiner.LeftOut.Any(card => card.Kind.EndsWith("twice", StringComparison.Ordinal))).IsFalse();
        var method = overlay.Text(fixture["Ordering/DependencyInjection.cs"])!;
        await Assert.That(method).DoesNotContain("AddCarter").And.Contains("        services.AddExceptionHandler<CustomExceptionHandler>();\n").And.Contains("return services;");
        await Assert.That(report.Said()).Contains(note => note.StartsWith("Ordering/DependencyInjection.cs:7: AddCarter() taken out of AddApiServices, which Ordering's module calls — the host's program calls it once for every module (builder.Services.AddCarter();)", StringComparison.Ordinal));
        // AddHealthChecks() heads Ordering's chain of its own SQL Server check: taking it out takes the check
        // out too, and the host's AddHealthChecks() is TryAdd — no marker (run-aspnetcore).
        await Assert.That(joiner.LeftOut.Any(card => card.Title.StartsWith("AddHealthChecks()", StringComparison.Ordinal))).IsFalse();

        // In a chain, or returned: the receiver stays.
        using var chained = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Catalog/Catalog.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Catalog/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddCarter();\nvar app = builder.Build();\napp.Run();\n"),
            ("Ordering/Ordering.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Ordering/Module.cs", "using FusionModules;\n\nnamespace Ordering;\n\ninternal sealed class Module : ModuleBase\n{\n}\n"),
            ("Ordering/DependencyInjection.cs", "namespace Ordering;\n\npublic static class DependencyInjection\n{\n    public static IServiceCollection AddApiServices(this IServiceCollection services) =>\n        services.AddCarter();\n}\n"),
            ("Ordering/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddApiServices();\nvar app = builder.Build();\napp.Run();\n"));
        var (_, chainedOverlay, _) = Run(chained, step => step.Programs(chained["Host/Host.csproj"], [Module("Catalog"), Module("Ordering")]));
        await Assert.That(chainedOverlay.Text(chained["Ordering/DependencyInjection.cs"])!).Contains("=>\n        services;\n");
    }

    [Test]
    public async Task AMethodTheUserMovedIntoTheModule_IsCheckedAsOneJoinMoves()
    {
        // run-aspnetcore: the Do moved AddApiServices into Ordering's Module.ConfigureServices by hand —
        // join no longer took its AddCarter() out (16 join-endpoint markers at the Map… lines, the cause named nowhere)
        // nor marked its AddExceptionHandler, the host's program's too: twice in one host, silent, exit 0.
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Catalog/Catalog.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Catalog/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddCarter();\nbuilder.Services.AddExceptionHandler<CustomExceptionHandler>();\nvar app = builder.Build();\napp.MapCarter();\napp.Run();\n"),
            ("Ordering/Ordering.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Ordering/Module.cs", "using FusionModules;\n\nnamespace Ordering;\n\ninternal sealed class Module : ModuleBase\n{\n    protected override void ConfigureServices(IHostApplicationBuilder builder)\n    {\n        builder.Services.AddApiServices(builder.Configuration);\n    }\n}\n"),
            ("Ordering/DependencyInjection.cs", "namespace Ordering;\n\npublic static class DependencyInjection\n{\n    public static IServiceCollection AddApiServices(this IServiceCollection services, IConfiguration configuration)\n    {\n        services.AddCarter();\n        services.AddExceptionHandler<CustomExceptionHandler>();\n        return services;\n    }\n}\n"),
            ("Ordering/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.Run();\n"));

        var joiner = Joiner.Over(fixture.Root);
        var (held, overlay, report) = Run(fixture, step => { joiner = step; return step.Programs(fixture["Host/Host.csproj"], [Module("Catalog"), Module("Ordering")]); });

        await Assert.That(held).IsTrue().Because(string.Join("\n", report.Problems.Select(problem => problem.OneLine)));
        var method = overlay.Text(fixture["Ordering/DependencyInjection.cs"])!;
        await Assert.That(method).DoesNotContain("AddCarter").And.Contains("        services.AddExceptionHandler<CustomExceptionHandler>();\n");
        await Assert.That(Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(method).GetDiagnostics().Any()).IsFalse().Because(method);
        await Assert.That(report.Said()).Contains(note => note.StartsWith("Ordering/DependencyInjection.cs:7: AddCarter() taken out of AddApiServices, which Ordering's module calls", StringComparison.Ordinal));
        var twice = joiner.LeftOut.Single(card => card.Kind.EndsWith("twice", StringComparison.Ordinal));
        await Assert.That(twice.Title).StartsWith("AddExceptionHandler<CustomExceptionHandler>() is called here and in the host's program");
        await Assert.That(twice.Places.Single().Line).IsEqualTo(8).Because("the line in the user's tree");
    }

    [Test]
    public async Task AMethodOfTheSolutionsOwnInAMovedMethod_TheHostsProgramCallsToo_IsAMarkerAtItsLine()
    {
        // progcoder: AddSwaggerServices in eight modules' AddApiServices and in the host's
        // program — SwaggerDoc("v1") nine times, an ArgumentException at the first /swagger — said nowhere.
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Shared/Shared.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />\n"),
            ("Shared/Swagger.cs", "public static class Swagger\n{\n    public static IServiceCollection AddSwaggerServices(this IServiceCollection services, IConfiguration configuration) =>\n        services.AddSwaggerGen(options => options.SwaggerDoc(\"v1\", new()));\n}\n"),
            ("Catalog/Catalog.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <ItemGroup>\n    <ProjectReference Include=\"../Shared/Shared.csproj\" />\n  </ItemGroup>\n</Project>\n"),
            ("Catalog/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddSwaggerServices(builder.Configuration);\nvar app = builder.Build();\napp.Run();\n"),
            ("Ordering/Ordering.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <ItemGroup>\n    <ProjectReference Include=\"../Shared/Shared.csproj\" />\n  </ItemGroup>\n</Project>\n"),
            ("Ordering/Module.cs", "using FusionModules;\n\nnamespace Ordering;\n\ninternal sealed class Module : ModuleBase\n{\n}\n"),
            ("Ordering/DependencyInjection.cs", "namespace Ordering;\n\npublic static class DependencyInjection\n{\n    public static IServiceCollection AddApiServices(this IServiceCollection services, IConfiguration configuration)\n    {\n        services.AddSwaggerServices(configuration);\n        return services;\n    }\n}\n"),
            ("Ordering/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddApiServices(builder.Configuration);\nvar app = builder.Build();\napp.Run();\n"));

        var joiner = Joiner.Over(fixture.Root);
        var (held, _, report) = Run(fixture, step => { joiner = step; return step.Programs(fixture["Host/Host.csproj"], [Module("Catalog"), Module("Ordering")]); });

        await Assert.That(held).IsTrue().Because(string.Join("\n", report.Problems.Select(problem => problem.OneLine)));
        var card = joiner.LeftOut.Single(card => card.Kind.EndsWith("twice", StringComparison.Ordinal));
        await Assert.That($"{card.Places.Single().File}:{card.Places.Single().Line}").IsEqualTo("Ordering/DependencyInjection.cs:7");
        await Assert.That(card.Title).Contains("AddSwaggerServices(configuration)").And.Contains("builder.Services.AddSwaggerServices(builder.Configuration);");

        // run-aspnetcore: on a run that stops, the marker is not written — its line says what to do, in that run.
        await Assert.That(report.Said()).Contains(note => note.StartsWith("Ordering/DependencyInjection.cs:7: AddSwaggerServices(configuration) in ", StringComparison.Ordinal) &&
                                                          note.Contains("the host's program calls it too: take AddSwaggerServices(configuration) out of", StringComparison.Ordinal));
    }

    [Test]
    public async Task EachOwnMethodOfAChain_IntoTheModule_IsSeen_NotItsFirstOnly()
    {
        // progcoder: builder.Services.AddApplicationServices().AddApiServices(cfg), each
        // module's own — into each module, its AddApiServices unseen: AddCarter() stayed in 7 modules (69 false
        // join-endpoint), AddSwaggerServices too (SwaggerDoc("v1") eight times, exit 0).
        static string Methods(string module) =>
            $"namespace {module};\n\npublic static class DependencyInjection\n{{\n    public static IServiceCollection AddApplicationServices(this IServiceCollection services) => services;\n\n    public static IServiceCollection AddApiServices(this IServiceCollection services, IConfiguration cfg)\n    {{\n        services.AddCarter();\n        services.AddSwaggerServices(cfg);\n        return services;\n    }}\n}}\n";
        const string Program = "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services\n    .AddApplicationServices()\n    .AddApiServices(builder.Configuration);\nvar app = builder.Build();\napp.Run();\n";
        using var fixture = new Fixture(
            ("Host/Program.cs", "using FusionModules;\n\nvar builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddCarter();\nbuilder.Services.AddSwaggerServices(builder.Configuration);\n\nvar app = builder.Build();\n\napp.UseModuleRouting();\n\nawait app.RunAsync();\n\npublic partial class Program;\n"),
            ("Shared/Shared.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />\n"),
            ("Shared/Swagger.cs", "public static class Swagger\n{\n    public static IServiceCollection AddSwaggerServices(this IServiceCollection services, IConfiguration configuration) =>\n        services.AddSwaggerGen(options => options.SwaggerDoc(\"v1\", new()));\n}\n"),
            ("Basket/Basket.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <ItemGroup>\n    <ProjectReference Include=\"../Shared/Shared.csproj\" />\n  </ItemGroup>\n</Project>\n"),
            ("Basket/Module.cs", "using FusionModules;\n\nnamespace Basket;\n\ninternal sealed class Module : ModuleBase\n{\n}\n"),
            ("Basket/DependencyInjection.cs", Methods("Basket")),
            ("Basket/Program.cs", Program),
            ("Catalog/Catalog.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <ItemGroup>\n    <ProjectReference Include=\"../Shared/Shared.csproj\" />\n  </ItemGroup>\n</Project>\n"),
            ("Catalog/Module.cs", "using FusionModules;\n\nnamespace Catalog;\n\ninternal sealed class Module : ModuleBase\n{\n}\n"),
            ("Catalog/DependencyInjection.cs", Methods("Catalog")),
            ("Catalog/Program.cs", Program));

        var joiner = Joiner.Over(fixture.Root);
        var (held, overlay, report) = Run(fixture, step => { joiner = step; return step.Programs(fixture["Host/Host.csproj"], [Module("Basket"), Module("Catalog")]); });

        await Assert.That(held).IsTrue().Because(string.Join("\n", report.Problems.Select(problem => problem.OneLine)));
        foreach (var module in new[] { "Basket", "Catalog" })
        {
            await Assert.That(overlay.Text(fixture[$"{module}/DependencyInjection.cs"])!).DoesNotContain("AddCarter");
            await Assert.That(report.Said()).Contains(note => note.StartsWith($"{module}/DependencyInjection.cs:9: AddCarter() taken out of AddApiServices", StringComparison.Ordinal));
        }

        var twice = joiner.LeftOut.Where(card => card.Kind.EndsWith("twice", StringComparison.Ordinal)).Select(card => $"{card.Places.Single().File}:{card.Places.Single().Line}").ToList();
        await Assert.That(twice).IsEquivalentTo(["Basket/DependencyInjection.cs:10", "Catalog/DependencyInjection.cs:10"]);
    }

    [Test]
    public async Task AReferenceOfDirectoryBuildTargets_IsReached_OneStatementOfTwoServices_IsOneInTheHost()
    {
        // arcade: admin reaches shared/utils by Directory.Build.targets only
        // (`Condition="'$(ArcadeService)' == 'true'"`), dice by shared/fair too. The same ConfigureArcadeServices
        // statement was two — admin's named no declaration join saw — and stood twice in the host's program, the
        // first before the game was known: the game's hosted services were not registered.
        const string Program = "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.ConfigureShared(builder.Configuration);\nvar app = builder.Build();\napp.Run();\n";
        const string Service = "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <PropertyGroup>\n    <SharedService>true</SharedService>\n  </PropertyGroup>\n";
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Directory.Build.targets", "<Project>\n  <ItemGroup Condition=\"'$(SharedService)' == 'true'\">\n    <ProjectReference Include=\"$(MSBuildThisFileDirectory)shared\\utils\\utils.csproj\" />\n  </ItemGroup>\n</Project>\n"),
            ("shared/utils/utils.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />\n"),
            ("shared/utils/Startup.cs", "public static class Startup\n{\n    public static IServiceCollection ConfigureShared(this IServiceCollection services, IConfiguration configuration) => services;\n}\n"),
            ("shared/fair/fair.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n    <ProjectReference Include=\"..\\utils\\utils.csproj\" />\n  </ItemGroup>\n</Project>\n"),
            ("admin/admin.csproj", Service + "</Project>\n"),
            ("admin/Module.cs", "using FusionModules;\n\nnamespace Admin;\n\ninternal sealed class Module : ModuleBase\n{\n}\n"),
            ("admin/Program.cs", Program),
            ("dice/dice.csproj", Service + "  <ItemGroup>\n    <ProjectReference Include=\"..\\shared\\fair\\fair.csproj\" />\n  </ItemGroup>\n</Project>\n"),
            ("dice/Module.cs", "using FusionModules;\n\nnamespace Dice;\n\ninternal sealed class Module : ModuleBase\n{\n}\n"),
            ("dice/Program.cs", Program));

        var (held, overlay, report) = Run(fixture, step => step.Programs(fixture["Host/Host.csproj"], [Module("admin"), Module("dice")]));

        await Assert.That(held).IsTrue().Because(string.Join("\n", report.Problems.Select(problem => problem.OneLine)));
        var host = overlay.Text(fixture["Host/Program.cs"])!;
        await Assert.That(host.Split("ConfigureShared(").Length - 1).IsEqualTo(1).Because(host);
    }

    [Test]
    public async Task TheHostsProgram_KeepsEveryProgramsOrder_AStatementAfterAllThatCameBeforeItInAny()
    {
        // arcade: dice called AddGameHealthChecker("dice") before ConfigureArcadeServices, which
        // admin's program had placed first — in the host it came after, and the shared method took the host for no game.
        static string Program(string registrations) => $"var builder = WebApplication.CreateBuilder(args);\n{registrations}var app = builder.Build();\napp.Run();\n";
        static Fixture Of(string admin, string dice) => new(("Host/Program.cs", HostProgram), ("admin/Program.cs", Program(admin)), ("dice/Program.cs", Program(dice)));
        static List<string> Registrations(string text) => [.. text.Split('\n').Where(line => line.StartsWith("builder.Services.", StringComparison.Ordinal))];

        using var arcade = Of(
            "builder.Services.AddArcadeServiceDefaults();\nbuilder.Services.ConfigureArcadeServices(builder.Configuration);\nbuilder.Services.AddLevelGeneratorClient();\n",
            "builder.Services.AddArcadeServiceDefaults();\nbuilder.Services.AddGameHealthChecker(\"dice\");\nbuilder.Services.ConfigureArcadeServices(builder.Configuration);\n");
        var (held, overlay, report) = Run(arcade, joiner => joiner.Programs(arcade["Host/Host.csproj"], [Module("admin"), Module("dice")]));
        await Assert.That(held).IsTrue();
        await Assert.That(Registrations(overlay.Text(arcade["Host/Program.cs"])!)).IsEquivalentTo([
            "builder.Services.AddArcadeServiceDefaults();", "builder.Services.AddGameHealthChecker(\"dice\");",
            "builder.Services.ConfigureArcadeServices(builder.Configuration);", "builder.Services.AddLevelGeneratorClient();"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(report.Said()).Contains(note => note.StartsWith("the host's program keeps each service's order", StringComparison.Ordinal) && note.EndsWith(": builder.Services.AddGameHealthChecker(\"dice\"); (dice/Program.cs:3) before builder.Services.ConfigureArcadeServices(builder.Configuration); (admin/Program.cs:3) and 1 more", StringComparison.Ordinal));

        // Programs that agree: the order they gave before, no line.
        using var agree = Of("builder.Services.AddA();\nbuilder.Services.AddB();\n", "builder.Services.AddB();\nbuilder.Services.AddC();\n");
        var (_, agreeOverlay, agreeReport) = Run(agree, joiner => joiner.Programs(agree["Host/Host.csproj"], [Module("admin"), Module("dice")]));
        await Assert.That(Registrations(agreeOverlay.Text(agree["Host/Program.cs"])!)).IsEquivalentTo(["builder.Services.AddA();", "builder.Services.AddB();", "builder.Services.AddC();"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(agreeReport.Said()).DoesNotContain(note => note.StartsWith("the host's program keeps each service's order", StringComparison.Ordinal) || note.Contains("opposite orders", StringComparison.Ordinal));

        // Opposite orders: the first program's stands, and a line names them.
        using var opposite = Of("builder.Services.AddA();\nbuilder.Services.AddB();\n", "builder.Services.AddB();\nbuilder.Services.AddA();\n");
        var (_, oppositeOverlay, oppositeReport) = Run(opposite, joiner => joiner.Programs(opposite["Host/Host.csproj"], [Module("admin"), Module("dice")]));
        await Assert.That(Registrations(oppositeOverlay.Text(opposite["Host/Program.cs"])!)).IsEquivalentTo(["builder.Services.AddA();", "builder.Services.AddB();"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        // MultiShop: both places were one program's, the other program unnamed — now the statements and whose order is whose.
        await Assert.That(oppositeReport.Said()).Contains(note => note.StartsWith("builder.Services.AddA(); (admin/Program.cs:2) and builder.Services.AddB(); (admin/Program.cs:3): admin's program has the first ahead, dice's the second — opposite orders; the host's program has builder.Services.AddA(); (admin/Program.cs:2) first", StringComparison.Ordinal))
            .Because(string.Join("\n", oppositeReport.Said()));

        // run-aspnetcore: basket's MapCarter() before UseExceptionHandler(…), ordering's the other way. The
        // first program's order stands, but what handles every module's errors goes to the front: the line said MapCarter()
        // first, and the host's program had UseExceptionHandler ahead.
        static string Pipeline(string statements) => $"var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\n{statements}app.Run();\n";
        using var pipeline = new Fixture(("Host/Program.cs", HostProgram), ("admin/Program.cs", Pipeline("app.MapCarter();\napp.UseExceptionHandler(options => { });\n")), ("dice/Program.cs", Pipeline("app.UseExceptionHandler(options => { });\napp.MapCarter();\n")));
        var (_, pipelineOverlay, pipelineReport) = Run(pipeline, joiner => joiner.Programs(pipeline["Host/Host.csproj"], [Module("admin"), Module("dice")]));
        var written = pipelineOverlay.Text(pipeline["Host/Program.cs"])!;
        await Assert.That(written.IndexOf("UseExceptionHandler", StringComparison.Ordinal)).IsLessThan(written.IndexOf("MapCarter", StringComparison.Ordinal)).Because(written);
        await Assert.That(pipelineReport.Said()).Contains(note => note.Contains("opposite orders; the host's program has app.UseExceptionHandler(options => { }); (admin/Program.cs:4) first", StringComparison.Ordinal))
            .Because(string.Join("\n", pipelineReport.Said()));
    }

    [Test]
    public async Task ALocalThatNamesTheBuildersMember_IsThatMember_InTheModule_AnotherLocalIsAProblem()
    {
        // progcoder: `var cfg = builder.Configuration;` and AddInfrastructureServices(cfg), declared by
        // more than one module's code, went into Discount's module as it was: "'cfg' does not exist", at verify.
        static string Methods(string module) =>
            $"namespace {module};\n\npublic static class DependencyInjection\n{{\n    public static IServiceCollection AddInfrastructureServices(this IServiceCollection services, IConfiguration cfg) => services;\n}}\n";
        static Fixture Of(string discount) => new(
            ("Host/Program.cs", HostProgram),
            ("Discount/Discount.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Discount/Module.cs", "using FusionModules;\n\nnamespace Discount;\n\ninternal sealed class Module : ModuleBase\n{\n}\n"),
            ("Discount/DependencyInjection.cs", Methods("Discount")),
            ("Discount/Program.cs", discount),
            ("Report/Report.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Report/Module.cs", "using FusionModules;\n\nnamespace Report;\n\ninternal sealed class Module : ModuleBase\n{\n}\n"),
            ("Report/DependencyInjection.cs", Methods("Report")),
            ("Report/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddInfrastructureServices(builder.Configuration);\nvar app = builder.Build();\napp.Run();\n"));

        using var fixture = Of("var builder = WebApplication.CreateBuilder(args);\nvar cfg = builder.Configuration;\nbuilder.Services.AddInfrastructureServices(cfg);\nvar app = builder.Build();\napp.Run();\n");
        var (held, overlay, report) = Run(fixture, step => step.Programs(fixture["Host/Host.csproj"], [Module("Discount"), Module("Report")]));

        await Assert.That(held).IsTrue().Because(string.Join("\n", report.Problems.Select(problem => problem.OneLine)));
        await Assert.That(overlay.Text(fixture["Discount/Module.cs"])!).Contains("builder.Services.AddInfrastructureServices(builder.Configuration);").And.DoesNotContain("(cfg)");

        // A local of another value: the module has not it — a problem at the statement, the local named.
        using var other = Of("var builder = WebApplication.CreateBuilder(args);\nvar section = builder.Configuration.GetSection(\"Discount\");\nbuilder.Services.AddInfrastructureServices(section);\nvar app = builder.Build();\napp.Run();\n");
        var (otherHeld, _, otherReport) = Run(other, step => step.Programs(other["Host/Host.csproj"], [Module("Discount"), Module("Report")]));
        await Assert.That(otherHeld).IsFalse();
        var problem = otherReport.Problems.Single();
        await Assert.That($"{problem.File}:{problem.Line}").IsEqualTo("Discount/Program.cs:3");
        await Assert.That(problem.Message).Contains("uses 'section', a local of the program");
    }

    [Test]
    public async Task TheApplicationsServices_AreItsProvider_AnOwnMethodOfIServiceProvider_IsNoPackages()
    {
        // progcoder: `await host.Services.RegisterJobsAsync();`, App.Job's own (this IServiceProvider,
        // CancellationToken = default), was "a package's — the solution's takes IServiceProvider and other arguments".
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Job/Job.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Job/Jobs.cs", "namespace Job;\n\npublic static class Jobs\n{\n    public static async Task RegisterJobsAsync(this IServiceProvider services, CancellationToken cancellationToken = default) => await Task.Yield();\n}\n"),
            ("Job/Program.cs", "var builder = Host.CreateApplicationBuilder(args);\nvar host = builder.Build();\nawait host.Services.RegisterJobsAsync();\nhost.Run();\n"));

        var joiner = Joiner.Over(fixture.Root);
        var (_, _, report) = Run(fixture, step => { joiner = step; return step.Programs(fixture["Host/Host.csproj"], [Module("Job")]); });

        await Assert.That(report.Said()).DoesNotContain(note => note.Contains("RegisterJobsAsync is a package's", StringComparison.Ordinal));

        // progcoder: verify's Do said "into Configure" — not how to await there, nor when it runs.
        var into = joiner.HostOrigins.Values.Single(origin => origin.Origin == "Job/Program.cs:3").Into;
        await Assert.That(into).Contains("Configure");
    }

    [Test]
    public async Task APackagesCallInAMovedMethod_WithALocalOfTheMethodsOwn_IsNoJoinTwice_ThoughTheHostsProgramSpellsItTheSame()
    {
        // progcoder: catalog-api's block with AddSqlServer(connectionString: conn!) in the host's
        // program; each module's AddApiServices checks its own database by a conn of its own — 21 false markers.
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Catalog/Catalog.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Catalog/Program.cs", "var builder = WebApplication.CreateBuilder(args);\n{\n    var conn = builder.Configuration[\"ConnectionStrings:CatalogDatabase\"];\n    builder.Services.AddHealthChecks().AddSqlServer(connectionString: conn!);\n}\nbuilder.Services.AddCarter();\nvar app = builder.Build();\napp.Run();\n"),
            ("Ordering/Ordering.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Ordering/Module.cs", "using FusionModules;\n\nnamespace Ordering;\n\ninternal sealed class Module : ModuleBase\n{\n}\n"),
            ("Ordering/DependencyInjection.cs", "namespace Ordering;\n\npublic static class DependencyInjection\n{\n    public static IServiceCollection AddApiServices(this IServiceCollection services, IConfiguration configuration)\n    {\n        var conn = configuration[\"ConnectionStrings:OrderingDatabase\"];\n        services.AddHealthChecks()\n            .AddSqlServer(connectionString: conn!);\n        services.AddCarter();\n        return services;\n    }\n}\n"),
            ("Ordering/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddApiServices(builder.Configuration);\nvar app = builder.Build();\napp.Run();\n"));

        var joiner = Joiner.Over(fixture.Root);
        var (held, _, report) = Run(fixture, step => { joiner = step; return step.Programs(fixture["Host/Host.csproj"], [Module("Catalog"), Module("Ordering")]); });

        await Assert.That(held).IsTrue().Because(string.Join("\n", report.Problems.Select(problem => problem.OneLine)));
        var twice = joiner.LeftOut.Where(card => card.Kind.EndsWith("twice", StringComparison.Ordinal)).Select(card => card.Title).ToList();
        await Assert.That(twice).IsEmpty().Because(string.Join("\n", twice));

        // AddCarter(), once per host, is taken out; the check of its own conn stays.
        await Assert.That(report.Said()).Contains(note => note.StartsWith("Ordering/DependencyInjection.cs:10: AddCarter() taken out of AddApiServices", StringComparison.Ordinal));
    }

    [Test]
    public async Task AMethodOfTheSolutionsOwnThatAnotherModuleDeclaresToo_GoesIntoEachModule_NotOneAmbiguousCallInTheHost()
    {
        // progcoder: AddApplicationServices of Basket.Application and of Catalog.Application — "make the
        // two statements one", then CS0121 at verify, its Do naming one program of several.
        // progcoder: nine services' UseApi, each its own method of the same middleware.
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Basket/Basket.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Basket/Module.cs", "using FusionModules;\n\nnamespace Basket;\n\ninternal sealed class Module : ModuleBase\n{\n}\n"),
            ("Basket/DependencyInjection.cs", "namespace Basket;\n\npublic static class DependencyInjection\n{\n    public static IServiceCollection AddApplicationServices(this IServiceCollection services) => services;\n    public static WebApplication UseApi(this WebApplication app) { app.UseHealthChecks(\"/health\"); return app; }\n}\n"),
            ("Basket/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddApplicationServices();\nvar app = builder.Build();\napp.UseApi();\napp.Run();\n"),
            ("Catalog/Catalog.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Catalog/Module.cs", "using FusionModules;\n\nnamespace Catalog;\n\ninternal sealed class Module : ModuleBase\n{\n}\n"),
            ("Catalog/DependencyInjection.cs", "namespace Catalog;\n\npublic static class DependencyInjection\n{\n    public static IServiceCollection AddApplicationServices(this IServiceCollection services) => services;\n    public static WebApplication UseApi(this WebApplication app) { app.UseHealthChecks(\"/health\"); return app; }\n}\n"),
            ("Catalog/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddApplicationServices();\nvar app = builder.Build();\napp.UseApi();\napp.Run();\n"));

        var joiner = Joiner.Over(fixture.Root);
        var (held, overlay, report) = Run(fixture, step => { joiner = step; return step.Programs(fixture["Host/Host.csproj"], [Module("Basket"), Module("Catalog")]); });

        await Assert.That(held).IsTrue().Because(string.Join("\n", report.Problems.Select(problem => problem.OneLine)));
        await Assert.That(overlay.Text(fixture["Host/Program.cs"])).DoesNotContain("AddApplicationServices");
        await Assert.That(overlay.Text(fixture["Basket/Module.cs"])).Contains("builder.Services.AddApplicationServices();");
        await Assert.That(overlay.Text(fixture["Catalog/Module.cs"])).Contains("builder.Services.AddApplicationServices();");
        await Assert.That(report.Said()).Contains(note => note.Contains("AddApplicationServices is declared by more than one module's code", StringComparison.Ordinal));
    }

    [Test]
    public async Task APipelineMethodThatMapsCarter_ItsDoKeepsMapCarterInTheHostsProgram()
    {
        // run-aspnetcore: Ordering's UseApiServices (app.MapCarter(); …) — verify's Do sent it into
        // Module.Configure, where MapCarter maps every module's Carter endpoints once more: 82 endpoints.
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Ordering/Ordering.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Ordering/Module.cs", "using FusionModules;\n\nnamespace Ordering;\n\ninternal sealed class Module : ModuleBase\n{\n}\n"),
            ("Ordering/DependencyInjection.cs", "namespace Ordering;\n\npublic static class DependencyInjection\n{\n    public static IApplicationBuilder UseApiServices(this IApplicationBuilder app)\n    {\n        app.MapCarter();\n        app.UseExceptionHandler(options => { });\n        app.UseSwaggerApi();\n        return app;\n    }\n\n    public static IApplicationBuilder UseSwaggerApi(this IApplicationBuilder app)\n    {\n        app.UseSwagger();\n        app.UseAuthentication();\n        return app;\n    }\n}\n"),
            ("Ordering/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.UseApiServices();\napp.Run();\n"),
            ("Basket/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.UseExceptionHandler(options => { });\napp.Run();\n"));

        var joiner = Joiner.Over(fixture.Root);
        var (held, _, _) = Run(fixture, step => { joiner = step; return step.Programs(fixture["Host/Host.csproj"], [Module("Ordering"), Module("Basket")]); });

        await Assert.That(held).IsTrue();
        var into = joiner.HostOrigins.Values.Single(origin => origin.Origin.StartsWith("Ordering/Program.cs:", StringComparison.Ordinal)).Into;
        // The: the Do names the place only — what the host makes once is the twice-in-the-pipeline line's.
        await Assert.That(into).Contains("override of Configure in Module").And.DoesNotContain("The service's program");

        // run-aspnetcore: one service's middleware in the host's pipeline is every module's — a line says so.
        await Assert.That(joiner.Report.Said()).Contains(note => note.StartsWith("Basket/Program.cs:3: UseExceptionHandler is the host's pipeline now — every module's requests go through it, not Basket's only", StringComparison.Ordinal));
    }

    [Test]
    public async Task RoutingAMethodOfTheSolutionsMakes_IsALine_AsAProgramsOwnUseRoutingIs()
    {
        // arcade: UseArcadeGameDefaults runs UseRouting, UseAuthentication, UseAuthorization and stood before
        // the host's app.UseModuleRouting(); for admin's own UseRouting join said "the host's UseModuleRouting() makes it",
        // for the method's nothing.
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Shared/GameDefaults.cs", "public static class GameDefaults\n{\n    public static WebApplication UseGameDefaults(this WebApplication app, bool rateLimiting = true)\n    {\n        app.UseRouting();\n        if (rateLimiting)\n        {\n            app.UseRateLimiter();\n        }\n\n        app.UseAuthentication();\n        app.UseAuthorization();\n        return app;\n    }\n}\n"),
            ("Dice/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.UseGameDefaults();\napp.Run();\n"),
            ("Admin/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.UseRouting();\napp.Run();\n"));

        var (held, _, report) = Run(fixture, joiner => joiner.Programs(fixture["Host/Host.csproj"], [Module("Dice"), Module("Admin")]));

        await Assert.That(held).IsTrue();
        await Assert.That(report.Said()).Contains("Admin/Program.cs:3: UseRouting — the host's UseModuleRouting() makes it");
        await Assert.That(report.Said()).Contains(note => note.StartsWith("Dice/Program.cs:3: UseGameDefaults runs UseRouting, UseAuthentication, UseAuthorization (in the method at Shared/GameDefaults.cs:5, Shared/GameDefaults.cs:11, Shared/GameDefaults.cs:12), which the host's UseModuleRouting() makes: in one host they run twice", StringComparison.Ordinal))
            .Because(string.Join("\n", report.Said()));
        await Assert.That(report.Said().Count(note => note.Contains("which the host's UseModuleRouting() makes", StringComparison.Ordinal))).IsEqualTo(1).Because(string.Join("\n", report.Said()));
    }

    [Test]
    public async Task ABlockThatOnlyMapsEndpoints_IsTheHostsEndpoints_NotThePipelineEveryRequestGoesThrough()
    {
        // MultiShop: Basket's `if (IsDevelopment()) { MapOpenApi(); MapScalarApiReference(); }` was "the host's
        // pipeline now — every module's requests go through it"; a block that maps endpoints runs no module's requests.
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Basket/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\nif (app.Environment.IsDevelopment())\n{\n    app.MapOpenApi();\n    app.MapScalarApiReference(options => options.WithTitle(\"Basket\"));\n}\nif (app.Environment.IsDevelopment())\n{\n    app.UseDeveloperExceptionPage();\n}\napp.Run();\n"),
            ("Ordering/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.Run();\n"));

        var (held, _, report) = Run(fixture, joiner => joiner.Programs(fixture["Host/Host.csproj"], [Module("Basket"), Module("Ordering")]));

        await Assert.That(held).IsTrue();
        await Assert.That(report.Said()).Contains("Basket/Program.cs:3: its block maps MapOpenApi(), MapScalarApiReference() — endpoints, which the host maps now, once for every module; no module's requests go through it")
            .Because(string.Join("\n", report.Said()));
        await Assert.That(report.Said()).DoesNotContain(note => note.StartsWith("Basket/Program.cs:3: its block is the host's pipeline", StringComparison.Ordinal));
        await Assert.That(report.Said()).Contains(note => note.StartsWith("Basket/Program.cs:8: its block is the host's pipeline now — every module's requests go through it", StringComparison.Ordinal));
    }

    [Test]
    public async Task AMoveIntoConfigure_NamesNoRegistrationAheadOfIt_AndOnlyTheUsingsItNeeds()
    {
        // run-aspnetcore's UseApiServices, progcoder's RegisterJobsAsync and UseApi, arcade's AutotestAccessDiagnostics —
        // the Do said to move the registrations before them "ahead of it … into a new override of Configure" (an
        // IApplicationBuilder: they do not compile there, and ConfigureServices runs first anyway), listed eight usings where one
        // was needed (the module's own namespace, System.Text, what the project imports implicitly), and did not say
        // using FusionModules; for UseModuleRouting(), using Microsoft.AspNetCore.Builder; for a Worker SDK's Configure, nor what an
        // IApplicationBuilder has in place of app.Configuration, app.Services, app.Logger.
        const string Web = "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <PropertyGroup>\n    <ImplicitUsings>enable</ImplicitUsings>\n  </PropertyGroup>\n</Project>\n";
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("BuildingBlocks/Messaging.cs", "namespace BuildingBlocks.Messaging.MassTransit;\n\npublic static class Extensions\n{\n    public static IServiceCollection AddMessageBroker(this IServiceCollection services, IConfiguration configuration) => services;\n}\n"),
            ("Ordering/Ordering.csproj", Web),
            ("Ordering/Module.cs", "using FusionModules;\n\nnamespace Ordering.API;\n\ninternal sealed class Module : ModuleBase\n{\n}\n"),
            ("Ordering/DependencyInjection.cs", "namespace Ordering.API;\n\npublic static class DependencyInjection\n{\n    public static IServiceCollection AddApiServices(this IServiceCollection services, IConfiguration configuration) => services;\n    public static WebApplication UseApiServices(this WebApplication app) { using var scope = app.Services.CreateScope(); app.UseHealthChecks(\"/health\"); return app; }\n}\n"),
            ("Ordering/Program.cs", "using Ordering.API;\nusing Microsoft.FeatureManagement;\nusing BuildingBlocks.Messaging.MassTransit;\nusing System.Text;\nvar builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddApiServices(builder.Configuration);\nbuilder.Services.AddMessageBroker(builder.Configuration);\nvar app = builder.Build();\napp.UseApiServices();\napp.Run();\n"),
            ("Admin/Admin.csproj", Web),
            ("Admin/Module.cs", "using FusionModules;\n\nnamespace Admin;\n\ninternal sealed class Module : ModuleBase\n{\n}\n"),
            ("Admin/Diagnostics/AutotestAccessDiagnostics.cs", "namespace Admin.Diagnostics;\n\npublic static class AutotestAccessDiagnostics\n{\n    public static void Warn(IConfiguration configuration, object options, ILogger logger) { }\n}\n"),
            ("Admin/AdminOptions.cs", "namespace Admin;\n\npublic sealed class AdminOptions { }\n"),
            ("Admin/Program.cs", "using System.Text;\nusing Microsoft.Extensions.Hosting;\nusing Microsoft.Extensions.Options;\nusing Admin.Diagnostics;\nvar builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddOptions<AdminOptions>();\nvar app = builder.Build();\nAutotestAccessDiagnostics.Warn(app.Configuration, app.Services.GetRequiredService<IOptions<AdminOptions>>(), app.Logger);\napp.Run();\n"),
            ("Job/Job.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Worker\">\n  <PropertyGroup>\n    <ImplicitUsings>enable</ImplicitUsings>\n  </PropertyGroup>\n</Project>\n"),
            ("Job/Module.cs", "using FusionModules;\n\nnamespace JobHost;\n\ninternal sealed class Module : ModuleBase\n{\n}\n"),
            ("Job/Jobs.cs", "namespace Job;\n\npublic static class Jobs\n{\n    public static IServiceCollection AddWorkerServices(this IServiceCollection services) => services;\n    public static Task RegisterJobsAsync(this IServiceProvider services) => Task.CompletedTask;\n}\n"),
            ("Job/Program.cs", "using FusionModules;\nusing Job;\nvar builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddWorkerServices();\nvar app = builder.Build();\nawait app.Services.RegisterJobsAsync();\napp.Run();\n"));

        var joiner = Joiner.Over(fixture.Root);
        var (held, _, report) = Run(fixture, step => { joiner = step; return step.Programs(fixture["Host/Host.csproj"], [Module("Ordering"), Module("Admin"), Module("Job")]); });
        await Assert.That(held).IsTrue().Because(string.Join("\n", report.Problems.Select(problem => problem.OneLine)));

        string DoOf(string origin) => joiner.MoveDo(origin, joiner.HostOrigins.Values.Single(moved => moved.Origin == origin).Into);

        var ordering = DoOf("Ordering/Program.cs:9");
        // The second case: Module.Configure has an IApplicationBuilder, and UseApiServices(this WebApplication) does not compile there;
        // its scope ends with the method, so join does not write its statements in the program itself.
        await Assert.That(ordering).IsEqualTo("Configure has no WebApplication, which UseApiServices takes: write the statements of UseApiServices (Ordering/DependencyInjection.cs:6) in the service's program, in place of its call at Ordering/Program.cs:9 — join puts each where it belongs —; then run join again.");
        await Assert.That(ordering).DoesNotContain("ahead of it").And.DoesNotContain("AddApiServices");

        var admin = DoOf("Admin/Program.cs:8");
        await Assert.That(admin).DoesNotContain("using ").And.DoesNotContain("ahead of it");

        var job = DoOf("Job/Program.cs:6");
        await Assert.That(job).DoesNotContain("using ").And.DoesNotContain("AddWorkerServices").And.DoesNotContain("GetAwaiter");

        // Into ConfigureServices, what join puts there before it is still named (simple-store's Identity).
        await Assert.That(joiner.MoveDo("Ordering/Program.cs:7", "Module.ConfigureServices in Ordering/Module.cs:5")).DoesNotContain("ahead of");
    }

    [Test]
    public async Task AServiceWithFusionModulesAndNoModule_IsAMarkerAtItsProgram_NotSilence()
    {
        // MultiShop's Images and Payment: convert "unchanged — nothing to move", join took neither and said nothing.
        using var fixture = new Fixture(
            ("Host/Host.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Images/Images.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <ItemGroup>\n    <PackageReference Include=\"FusionModules\" />\n  </ItemGroup>\n</Project>\n"),
            ("Images/Program.cs", "using Images;\nvar builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.Run();\n"),
            ("Legacy/Legacy.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Legacy/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.Run();\n"));
        var after = new InventoryDocument
        {
            Hosts = [new HostInfo { Service = "images", Project = "Images/Images.csproj" }, new HostInfo { Service = "legacy", Project = "Legacy/Legacy.csproj" }],
            Projects = [new ProjectInfo { Path = "Images/Images.csproj", OutputType = "Exe" }, new ProjectInfo { Path = "Legacy/Legacy.csproj", OutputType = "Exe" }],
        };
        var converted = new ConvertReport { Services = [new ServiceConversion { Project = "Images/Images.csproj", Outcome = "unchanged", Reason = "nothing of the program's is the service's own to move" }] };
        var joiner = Joiner.Over(fixture.Root);

        joiner.NotJoined(after, fixture["Host/Host.csproj"], converted);

        var marker = joiner.LeftOut.Single();
        await Assert.That(marker.Kind).IsEqualTo("join-not-joined");
        await Assert.That(marker.Title).StartsWith("images is not joined: it references FusionModules and has no module (nothing of the program's is the service's own to move)");
        await Assert.That(marker.Places.Single().File + ":" + marker.Places.Single().Line).IsEqualTo("Images/Program.cs:2");
        await Assert.That(marker.Choice).IsEqualTo("Make images a module (a Module class in Images); then run convert and join again.");
    }

    [Test]
    public async Task AServiceWithAModule_TheAppHostDoesNotRun_IsAProblem_NotAJoinOfTheOthersWithExitZero()
    {
        // arcade: admin, dice, l18n and promo — FusionModules and Module.cs each — out of the AppHost by the
        // letter of an apphost problem: "Joined 1 modules", exit 0, no line. Now a problem at each one's program.
        using var fixture = new Fixture(
            ("Host/Host.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Auth/Auth.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <ItemGroup>\n    <PackageReference Include=\"FusionModules\" />\n  </ItemGroup>\n</Project>\n"),
            ("Auth/Module.cs", "namespace Auth;\ninternal sealed class Module : FusionModules.ModuleBase { }\n"),
            ("Admin/Admin.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <ItemGroup>\n    <PackageReference Include=\"FusionModules\" />\n  </ItemGroup>\n</Project>\n"),
            ("Admin/Module.cs", "namespace Admin;\ninternal sealed class Module : FusionModules.ModuleBase { }\n"),
            ("Admin/Program.cs", "using Admin;\nvar builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.Run();\n"),
            ("Tool/Tool.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />\n"),
            ("Tool/Program.cs", "System.Console.WriteLine();\n"));
        var after = new InventoryDocument
        {
            Deployment = new DeploymentInfo { Kind = "aspire", Sources = ["AppHost/AppHost.csproj"] },
            Hosts = [new HostInfo { Service = "auth", Project = "Auth/Auth.csproj" }],
            Projects =
            [
                new ProjectInfo { Path = "Auth/Auth.csproj", Name = "Auth", OutputType = "Exe" },
                new ProjectInfo { Path = "Admin/Admin.csproj", Name = "Admin", OutputType = "Exe" },
                new ProjectInfo { Path = "Tool/Tool.csproj", Name = "Tool", OutputType = "Exe" },
            ],
        };
        var joiner = Joiner.Over(fixture.Root);

        joiner.NotDeployed(after, fixture["Host/Host.csproj"]);

        var problem = joiner.Report.Problems.Single();
        await Assert.That(problem.Code).IsEqualTo("not-deployed");
        await Assert.That($"{problem.File}:{problem.Line}").IsEqualTo("Admin/Program.cs:2");
        await Assert.That(problem.Message).StartsWith("Admin has a module and references FusionModules, and the AppHost (AppHost/AppHost.csproj) does not run it");
        await Assert.That(problem.Do).IsEqualTo("Make the AppHost and Admin/Admin.csproj agree on whether Admin is joined; then run join again.");
    }

    [Test]
    public async Task AGlobalAuthorizeFilter_IsAProblemAtItsLine()
    {
        // MultiShop's Basket: every controller of the process behind Basket's policy once joined.
        // Its Do (MultiShop): the scheme was "...", though the policy names it; the controllers, the filter's
        // own line and the policy's local — dead once the filter goes, and moved into the host's program — were not named.
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Basket/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar requireAuthorizePolicy = new AuthorizationPolicyBuilder(\"MultiShopBasketBearer\").RequireAuthenticatedUser().Build();\nbuilder.Services.AddControllers(opt =>\n{\n    opt.Filters.Add(new AuthorizeFilter(requireAuthorizePolicy));\n});\nvar app = builder.Build();\napp.Run();\n"),
            ("Basket/Controllers/BasketsController.cs", "namespace Basket.Controllers;\n\n[ApiController]\n[Route(\"api/[controller]\")]\npublic class BasketsController : ControllerBase\n{\n}\n"),
            ("Basket/Controllers/HealthController.cs", "namespace Basket.Controllers;\n\n[AllowAnonymous]\npublic class HealthController : Controller\n{\n}\n"));

        var (held, _, report) = Run(fixture, joiner => joiner.Programs(fixture["Host/Host.csproj"], [Module("Basket")]));

        await Assert.That(held).IsFalse();
        var problem = report.Problems.Single();
        await Assert.That(problem.OneLine).StartsWith("Basket/Program.cs(3,1): join program: an AuthorizeFilter in MVC's options applies to every controller of the process");
        await Assert.That(problem.Do).IsEqualTo("Make this service's controllers (Basket/Controllers/BasketsController.cs:5) authorize as the filter did, and take the filter out of the statement at Basket/Program.cs:5; then run join again.");
    }

    [Test]
    public async Task AProgramInMain_IsAProblemAtItsMain()
    {
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Legacy/Program.cs", "public static class Program\n{\n    public static void Main(string[] args)\n    {\n        var builder = WebApplication.CreateBuilder(args);\n        builder.Build().Run();\n    }\n}\n"));

        var (held, _, report) = Run(fixture, joiner => joiner.Programs(fixture["Host/Host.csproj"], [Module("Legacy")]));

        await Assert.That(held).IsFalse();
        await Assert.That(report.Problems.Single().OneLine).StartsWith("Legacy/Program.cs(3,1): join program: the program is not in top-level statements");
    }

    [Test]
    public async Task ALocalTheHostHasToo_IsTheServicesOwnName()
    {
        using var fixture = new Fixture(
            ("Host/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar configuration = builder.Configuration.GetSection(\"Host\");\nvar app = builder.Build();\napp.UseModuleRouting();\napp.Run();\n"),
            ("Basket/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar configuration = builder.Configuration;\nbuilder.Services.AddSingleton(configuration[\"Basket:Name\"] ?? \"\");\nvar app = builder.Build();\napp.Run();\n"),
            ("Catalog/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar names = new List<string>();\nnames.Add(\"catalog\");\nvar configuration = builder.Configuration;\nbuilder.Services.AddSingleton(names);\nvar app = builder.Build();\napp.Run();\n"),
            ("Ordering/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar names = new List<string>();\nnames.Add(\"ordering\");\nbuilder.Services.AddSingleton(names);\nvar app = builder.Build();\napp.Run();\n"));

        var (held, overlay, _) = Run(fixture, joiner => joiner.Programs(fixture["Host/Host.csproj"], [Module("Basket"), Module("Catalog"), Module("Ordering")]));
        var text = overlay.Text(fixture["Host/Program.cs"])!;

        await Assert.That(held).IsTrue();
        await Assert.That(text).Contains("var configurationBasket = builder.Configuration;");
        await Assert.That(text).Contains("builder.Services.AddSingleton(configurationBasket[\"Basket:Name\"] ?? \"\");");

        // The same text of the builder's is one value: Catalog's configuration is Basket's. A new object is each its own.
        await Assert.That(text).DoesNotContain("configurationCatalog").Because(text);
        await Assert.That(text).Contains("var namesOrdering = new List<string>();").And.Contains("namesOrdering.Add(\"ordering\");").Because(text);
    }

    [Test]
    public async Task AModulesLaunchVariable_ThatPointsAtAnotherModule_IsNotTheHosts_ALineAtItsPlace()
    {
        // eShop: join wrote Identity__Url=http://localhost:5223 — identity-api's port, no one's after join —
        // into WebApp's launch profile; under `dotnet run` the host's JWT and OIDC looked at an empty port.
        static string Profile(string url, string variables) =>
            $"{{\n  \"profiles\": {{\n    \"http\": {{\n      \"commandName\": \"Project\",\n      \"applicationUrl\": \"{url}\",\n      \"environmentVariables\": {{ {variables} }}\n    }}\n  }}\n}}\n";
        using var fixture = new Fixture(
            ("Host/Properties/launchSettings.json", Profile("http://localhost:5045", "\"ASPNETCORE_ENVIRONMENT\": \"Development\"")),
            ("Identity/Properties/launchSettings.json", Profile("http://localhost:5223", "\"ASPNETCORE_ENVIRONMENT\": \"Development\"")),
            ("Webhooks/Properties/launchSettings.json", Profile("http://localhost:5062", "\"Identity__Url\": \"http://localhost:5223\", \"Webhooks__Retries\": \"3\"")));

        var (held, overlay, report) = Run(fixture, joiner => joiner.Settings(fixture["Host/Host.csproj"], [Module("Identity"), Module("Webhooks")]));
        var host = overlay.Text(fixture["Host/Properties/launchSettings.json"]) ?? string.Empty;

        await Assert.That(held).IsTrue().Because(string.Join("\n", report.Problems.Select(problem => problem.OneLine)));
        await Assert.That(host).Contains("Webhooks__Retries").And.DoesNotContain("Identity__Url");
        await Assert.That(report.Said()).Contains(note => note.StartsWith("Webhooks/Properties/launchSettings.json:6 — points at Identity, which is a module of Host now: Identity__Url not taken", StringComparison.Ordinal));
    }

    [Test]
    public async Task TheDefaultSchemes_OfTheSolutionsMethods_AndTheModules_AndAddIdentity_AreOneLine()
    {
        // eShop: AddDefaultAuthentication's Bearer (shared code), WebApp's AddApplicationServices
        // (DefaultScheme cookies) and Identity's AddIdentity — three defaults in one host, not a line; simple-store:
        // AddAuthentication in a module's ConfigureServices was not counted.
        using var fixture = new Fixture(
            ("Host/Program.cs", "using FusionModules;\n\nvar builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddApplicationServices();\n\nvar app = builder.Build();\n\napp.UseModuleRouting();\n\nawait app.RunAsync();\n\npublic partial class Program;\n"),
            ("Host/Extensions.cs", "public static class Extensions\n{\n    public static void AddApplicationServices(this IServiceCollection services)\n    {\n        services.AddAuthentication(options =>\n        {\n            options.DefaultScheme = \"WebAppCookies\";\n            options.DefaultChallengeScheme = \"WebAppOpenIdConnect\";\n        }).AddCookie(\"WebAppCookies\");\n    }\n}\n"),
            ("Shared/Shared.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />\n"),
            ("Shared/Authentication.cs", "public static class Authentication\n{\n    public static IServiceCollection AddDefaultAuthentication(this IServiceCollection services)\n    {\n        services.AddAuthentication().AddJwtBearer();\n        return services;\n    }\n}\n"),
            ("Basket/Basket.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Basket/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddDefaultAuthentication();\nvar app = builder.Build();\napp.Run();\n"),
            ("Identity/Identity.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Identity/Module.cs", "using FusionModules;\n\nnamespace Identity;\n\ninternal sealed class Module : ModuleBase\n{\n    protected override void ConfigureServices(IHostApplicationBuilder builder)\n    {\n        builder.Services.AddIdentity<ApplicationUser, IdentityRole>();\n    }\n}\n"),
            ("Identity/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.Run();\n"));

        var (_, _, report) = Run(fixture, joiner => joiner.Programs(fixture["Host/Host.csproj"], [Module("Basket"), Module("Identity")]));

        var line = report.Said().SingleOrDefault(note => note.Contains("registrations make a default authentication scheme", StringComparison.Ordinal));
        await Assert.That(line).IsNotNull().Because(string.Join("\n", report.Said()));
        await Assert.That(line!).StartsWith("3 registrations make a default authentication scheme")
            .And.Contains("\"WebAppCookies\" at Host/Extensions.cs:5")
            .And.Contains("its service's one scheme by AddAuthentication() at Shared/Authentication.cs:5")
            .And.Contains("Identity.Application by AddIdentity at Identity/Module.cs:9")
            .And.Contains("authenticates with IdentityConstants.ApplicationScheme (DefaultAuthenticateScheme at Identity/Module.cs:9)");

        // eShop: a module registers by its HostingStartup, before the host's program — WebApp's
        // DefaultChallengeScheme comes after AddIdentity's, and the line said "challenged with IdentityConstants.ApplicationScheme".
        await Assert.That(line!).Contains("is challenged with \"WebAppOpenIdConnect\" (DefaultChallengeScheme at Host/Extensions.cs:8)");
        await Assert.That(line!.IndexOf("Identity.Application by AddIdentity", StringComparison.Ordinal)).IsLessThan(line.IndexOf("\"WebAppCookies\"", StringComparison.Ordinal));

        // simple-store: a rerun — Identity joined before, its program gone — lost AddIdentity of the module and named another default.
        File.Delete(fixture["Identity/Program.cs"]);
        var (_, _, rerun) = Run(fixture, joiner =>
        {
            joiner.Joining = [Module("Identity")];
            return joiner.Programs(fixture["Host/Host.csproj"], [Module("Basket")]);
        });
        await Assert.That(rerun.Notes).Contains(note => note.Contains("Identity.Application by AddIdentity at Identity/Module.cs:9", StringComparison.Ordinal)).Because(string.Join("\n", rerun.Notes));
    }

    [Test]
    public async Task AHostsOwnUseAntiforgery_BeforeTheUseModuleRoutingJoinWrites_IsTakenOut()
    {
        // eShop's WebApp: its UseAntiforgery() stood before the UseModuleRouting() join wrote — before routing it
        // sees no endpoint — and UseModuleRouting() added antiforgery again: two in one pipeline.
        using var fixture = new Fixture(
            ("Host/Host.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Host/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddRazorComponents();\nvar app = builder.Build();\n\napp.UseAntiforgery();\n\napp.UseStaticFiles();\napp.MapRazorComponents<App>();\n\napp.Run();\n"),
            ("Ordering/Ordering.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Ordering/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.MapGet(\"/orders\", () => \"o\");\napp.Run();\n"));

        var (_, overlay, report) = Run(fixture, step => step.Programs(fixture["Host/Host.csproj"], [Module("Ordering")]));
        var text = overlay.Text(fixture["Host/Program.cs"])!;

        await Assert.That(text).DoesNotContain("UseAntiforgery").And.Contains("app.UseModuleRouting();").And.Contains("\n\napp.UseStaticFiles();");
        await Assert.That(report.Said()).Contains(note => note.StartsWith("Host/Program.cs:5: app.UseAntiforgery() taken out", StringComparison.Ordinal)).Because(string.Join("\n", report.Said()));
    }

    [Test]
    public async Task TheHostsDefaultScheme_OtherThanAModulesService_IsAMarkerAtItsRegistration_NamingTheEndpointsThatNameNone()
    {
        // eShop, D6: WebApp's DefaultScheme cookies in the host, Ordering's Bearer by its
        // Module.cs — its endpoints that name no scheme authenticate with cookies in the host; a line at exit 0.
        using var fixture = new Fixture(
            ("Host/Program.cs", "using FusionModules;\n\nvar builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddApplicationServices();\n\nvar app = builder.Build();\n\napp.UseModuleRouting();\n\nawait app.RunAsync();\n\npublic partial class Program;\n"),
            ("Host/Extensions.cs", "public static class Extensions\n{\n    public static void AddApplicationServices(this IServiceCollection services)\n    {\n        services.AddAuthentication(options =>\n        {\n            options.DefaultScheme = \"WebAppCookies\";\n        }).AddCookie(\"WebAppCookies\");\n    }\n}\n"),
            ("Ordering/Ordering.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Ordering/Module.cs", "using FusionModules;\n\nnamespace Ordering;\n\ninternal sealed class Module : ModuleBase\n{\n    protected override void ConfigureServices(IHostApplicationBuilder builder)\n    {\n        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();\n    }\n}\n"),
            ("Ordering/OrdersApi.cs", "public static class OrdersApi\n{\n    public static void MapOrders(this IEndpointRouteBuilder app)\n    {\n        app.MapGet(\"/orders\", () => \"o\").RequireAuthorization();\n        app.MapGet(\"/named\", () => \"n\").RequireAuthorization(policy => policy.AddAuthenticationSchemes(\"Bearer\"));\n    }\n}\n"),
            ("Ordering/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.Run();\n"));

        var joiner = Joiner.Over(fixture.Root);
        Run(fixture, step => { joiner = step; return step.Programs(fixture["Host/Host.csproj"], [Module("Ordering")]); });

        var card = joiner.LeftOut.SingleOrDefault(card => card.Kind == "join-default-scheme");
        await Assert.That(card).IsNotNull().Because(string.Join("\n", joiner.Report.Said()));
        await Assert.That(card!.Title).StartsWith("The host's default authentication scheme is WebAppCookies (Host/Extensions.cs:5), Ordering's was Bearer (Ordering/Module.cs:9)");
        await Assert.That(card.Places.Select(place => $"{place.File}:{place.Line}")).IsEquivalentTo(["Host/Extensions.cs:5", "Ordering/OrdersApi.cs:5"]);
        await Assert.That(card.Choice).StartsWith("Make Ordering's places listed below authenticate with Bearer, as in its service; then run join again.")
            .And.Contains("policy schemes (AddPolicyScheme with a ForwardDefaultSelector), in the host's own code (Host/Program.cs or a method it calls, not in a module), that forward Ordering's requests to Bearer");

        // The host's default a policy scheme of its own code: which scheme it chooses for Ordering's requests join does not read — the marker stays.
        await File.WriteAllTextAsync(fixture["Host/Extensions.cs"], "public static class Extensions\n{\n    public static void AddApplicationServices(this IServiceCollection services)\n    {\n        services.AddAuthentication(\"Smart\")\n            .AddPolicyScheme(\"Smart\", \"Smart\", options => options.ForwardDefaultSelector = context => \"WebAppCookies\")\n            .AddCookie(\"WebAppCookies\");\n    }\n}\n");
        var policy = Joiner.Over(fixture.Root);
        Run(fixture, step => { policy = step; return step.Programs(fixture["Host/Host.csproj"], [Module("Ordering")]); });
        await Assert.That(policy.LeftOut.Single(card => card.Kind == "join-default-scheme").Title).StartsWith("The host's default authentication scheme is Smart (Host/Extensions.cs:5), a policy scheme that chooses each request's, Ordering's was Bearer");
    }

    [Test]
    public async Task AnExistingHostsSchemeInItsMethodsMethod_AModulesAddIdentity_AndServicesOfOneHandler_AreMarkers()
    {
        // eShop: WebApp's AddAuthentication is in AddAuthenticationServices, which AddApplicationServices calls —
        // one level of bodies did not see it, and the line said "challenged with IdentityConstants.ApplicationScheme" where
        // WebApp's OIDC comes last; Ordering's and Basket's AddDefaultAuthentication — AddAuthentication().AddJwtBearer(…), one
        // handler — was no scheme, and no module was compared: exit 0. Nor were Basket's gRPC reading HttpContext.User without
        // [Authorize], and the storefront's GetTokenAsync("access_token") of the default scheme, now AddIdentity's.
        using var fixture = new Fixture(
            ("Host/Host.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Host/Program.cs", "using FusionModules;\n\nvar builder = WebApplication.CreateBuilder(args);\nbuilder.AddApplicationServices();\n\nvar app = builder.Build();\n\napp.UseModuleRouting();\n\nawait app.RunAsync();\n"),
            ("Host/Extensions.cs", "public static class Extensions\n{\n    public static void AddApplicationServices(this IHostApplicationBuilder builder)\n    {\n        builder.AddAuthenticationServices();\n    }\n\n    public static void AddAuthenticationServices(this IHostApplicationBuilder builder)\n    {\n        builder.Services.AddAuthentication(options =>\n        {\n            options.DefaultScheme = \"WebAppCookies\";\n            options.DefaultChallengeScheme = OpenIdConnectDefaults.AuthenticationScheme;\n        })\n        .AddCookie(\"WebAppCookies\")\n        .AddOpenIdConnect(options => options.SaveTokens = true);\n    }\n}\n"),
            ("Host/TokenHandler.cs", "public sealed class TokenHandler(IHttpContextAccessor accessor)\n{\n    public async Task<string?> Token() => await accessor.HttpContext!.GetTokenAsync(\"access_token\");\n}\n"),
            ("ServiceDefaults/AuthenticationExtensions.cs", "public static class AuthenticationExtensions\n{\n    public static IServiceCollection AddDefaultAuthentication(this IHostApplicationBuilder builder)\n    {\n        builder.Services.AddAuthentication().AddJwtBearer(options =>\n        {\n            options.Authority = \"http://identity\";\n        });\n        return builder.Services;\n    }\n}\n"),
            ("Identity/Identity.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Identity/Module.cs", "using FusionModules;\n\nnamespace Identity;\n\ninternal sealed class Module : ModuleBase\n{\n    protected override void ConfigureServices(IHostApplicationBuilder builder)\n    {\n        builder.Services.AddIdentity<ApplicationUser, IdentityRole>();\n        builder.Services.AddIdentityServer(options => { });\n    }\n}\n"),
            ("Identity/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.Run();\n"),
            ("Ordering/Ordering.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Ordering/OrdersApi.cs", "public static class OrdersApi\n{\n    public static void MapOrders(this IEndpointRouteBuilder app)\n    {\n        app.MapGet(\"/orders\", () => \"o\").RequireAuthorization();\n    }\n}\n"),
            ("Ordering/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.AddDefaultAuthentication();\nvar app = builder.Build();\napp.Run();\n"),
            ("Basket/Basket.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Basket/Extensions/ServerCallContextIdentityExtensions.cs", "public static class ServerCallContextIdentityExtensions\n{\n    public static string? GetUserIdentity(this ServerCallContext context) => context.GetHttpContext().User.FindFirst(\"sub\")?.Value;\n}\n"),
            ("Basket/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.AddDefaultAuthentication();\nvar app = builder.Build();\napp.Run();\n"));

        var joiner = Joiner.Over(fixture.Root);
        var (held, _, report) = Run(fixture, step => { joiner = step; return step.Programs(fixture["Host/Host.csproj"], [Module("Identity"), Module("Ordering"), Module("Basket")]); });
        await Assert.That(held).IsTrue().Because(string.Join("\n", report.Problems.Select(problem => problem.OneLine)));

        // The host's registration counts, last: challenged with its OIDC, not with Identity's.
        await Assert.That(report.Said()).Contains(note => note.Contains("authenticates with IdentityConstants.ApplicationScheme (DefaultAuthenticateScheme at Identity/Module.cs:9) and is challenged with OpenIdConnectDefaults.AuthenticationScheme (DefaultChallengeScheme at Host/Extensions.cs:13)", StringComparison.Ordinal)).Because(string.Join("\n", report.Said().Where(note => note.Contains("scheme", StringComparison.Ordinal))));

        var cards = joiner.LeftOut.Where(card => card.Kind == "join-default-scheme").ToList();
        await Assert.That(cards.Select(card => card.Services.Single())).IsEquivalentTo(["Ordering", "Basket", "Host (the host's own code)"]).Because(string.Join("\n", report.Said()));
        foreach (var card in cards)
        {
            await Assert.That(card.Title).StartsWith("The host's default authentication scheme is Identity.Application (Identity/Module.cs:9)");
            await Assert.That(card.Places[0].File).IsEqualTo("Identity/Module.cs");
            // A local model did these markers with policy schemes, and nobody could sign in: IdentityServer's login page was the default scheme's cookie's.
            await Assert.That(card.Choice).EndsWith("When you change the host's default scheme, set options.Authentication.CookieAuthenticationScheme = IdentityConstants.ApplicationScheme in AddIdentityServer's options (Identity/Module.cs:10) too: Identity's IdentityServer takes its login page from the default scheme's cookie, and a policy scheme has none.");
        }

        var ordering = cards.Single(card => card.Services.Contains("Ordering"));
        await Assert.That(ordering.Title).Contains("Ordering's was Bearer (ServiceDefaults/AuthenticationExtensions.cs:5)");
        await Assert.That(ordering.Places.Skip(1).Select(place => $"{place.File}:{place.Line}")).IsEquivalentTo(["Ordering/OrdersApi.cs:5"]);
        var basket = cards.Single(card => card.Services.Contains("Basket"));
        await Assert.That(basket.Places.Skip(1).Select(place => $"{place.File}:{place.Line}")).IsEquivalentTo(["Basket/Extensions/ServerCallContextIdentityExtensions.cs:3"]);
        await Assert.That(basket.Choice).Contains("Tell its requests by their path, not by the Authorization header: by the header, a request without a token gets the host's login page in place of 401, and a browser signed in to the host is let in by its cookie.");
        await Assert.That(basket.Choice).Contains("A gRPC call's path is the package and the service of the .proto");
        var host = cards.Single(card => card.Services.Contains("Host (the host's own code)"));
        await Assert.That(host.Choice).DoesNotContain("Authorization header");
        await Assert.That(host.Title).Contains("was WebAppCookies (Host/Extensions.cs:10)");
        await Assert.That(host.Places.Skip(1).Select(place => $"{place.File}:{place.Line}")).IsEquivalentTo(["Host/TokenHandler.cs:3"]);
        await Assert.That(host.Choice).StartsWith("Make Host (the host's own code)'s places listed below authenticate with WebAppCookies, as in its service; then run join again.");
    }

    [Test]
    public async Task ARerun_ComparesEveryJoinedModulesDefaultScheme_WhateverTheHostsDefaultIsNow()
    {
        // eShop, join 06: after the marker's "give the host's own registration DefaultAuthenticateScheme = WebAppCookies",
        // the rerun — every module joined before, none joined in it — compared the host's own code only: Identity.API's
        // [Authorize] controllers, Identity.Application in its service, under the storefront's cookies, and exit 0.
        // Basket's default came with its program (AddDefaultAuthentication, now the host's): its probe's one scheme.
        static string Host(string authentication) => $$"""
            public static class Extensions
            {
                public static void AddApplicationServices(this IHostApplicationBuilder builder)
                {
                    builder.Services.AddAuthentication(options =>
                    {
            {{authentication}}
                    }).AddCookie("WebAppCookies");
                }
            }
            """;
        using var fixture = new Fixture(
            ("Host/Host.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Host/Program.cs", "using FusionModules;\n\nvar builder = WebApplication.CreateBuilder(args);\nbuilder.AddApplicationServices();\nbuilder.Services.AddAuthentication().AddJwtBearer();\n\nvar app = builder.Build();\n\napp.UseModuleRouting();\n\nawait app.RunAsync();\n"),
            ("Host/Extensions.cs", Host("            options.DefaultScheme = \"WebAppCookies\";\n            options.DefaultAuthenticateScheme = \"WebAppCookies\";")),
            ("Identity/Identity.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Identity/Module.cs", "using FusionModules;\n\nnamespace Identity;\n\ninternal sealed class Module : ModuleBase\n{\n    protected override void ConfigureServices(IHostApplicationBuilder builder)\n    {\n        builder.Services.AddIdentity<ApplicationUser, IdentityRole>();\n    }\n}\n"),
            ("Identity/Quickstart/ConsentController.cs", "[Authorize]\npublic sealed class ConsentController : Controller\n{\n}\n"),
            ("Basket/Basket.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Basket/Module.cs", "using FusionModules;\n\nnamespace Basket;\n\ninternal sealed class Module : ModuleBase\n{\n}\n"),
            ("Basket/Extensions/ServerCallContextIdentityExtensions.cs", "public static class ServerCallContextIdentityExtensions\n{\n    public static string? GetUserIdentity(this ServerCallContext context) => context.GetHttpContext().User.FindFirst(\"sub\")?.Value;\n}\n"));
        static (HostInfo, ProjectInfo) Joined(string name, params string[] schemes) =>
            (new HostInfo { Service = name, Project = $"{name}/{name}.csproj", Runtime = new ProbeOutput { AuthenticationSchemes = [.. schemes] } },
             new ProjectInfo { Path = $"{name}/{name}.csproj", Name = name, AssemblyName = name });
        (HostInfo, ProjectInfo)[] joined =
        [
            Joined("Identity", "Identity.Application (Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationHandler)", "idsrv (Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationHandler)"),
            Joined("Basket", "Bearer (Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerHandler)"),
        ];

        List<Card> Markers()
        {
            var joiner = Joiner.Over(fixture.Root);
            Run(fixture, step =>
            {
                joiner = step;
                step.Joining = joined;
                return step.Programs(fixture["Host/Host.csproj"], []);
            });
            return [.. joiner.LeftOut.Where(card => card.Kind == "join-default-scheme")];
        }

        var cards = Markers();
        await Assert.That(cards.Select(card => card.Services.Single())).IsEquivalentTo(["Identity", "Basket"]).Because(string.Join(" | ", cards.Select(card => card.Title)));
        var identity = cards.Single(card => card.Services.Contains("Identity"));
        await Assert.That(identity.Title).IsEqualTo("The host's default authentication scheme is WebAppCookies (Host/Extensions.cs:8), Identity's was Identity.Application (Identity/Module.cs:9): its endpoints that name no scheme authenticate with WebAppCookies in the host");
        await Assert.That(identity.Places.Skip(1).Select(place => $"{place.File}:{place.Line}")).IsEquivalentTo(["Identity/Quickstart/ConsentController.cs:1"]);
        await Assert.That(identity.Choice).StartsWith("Make Identity's places listed below authenticate with Identity.Application, as in its service; then run join again.");
        var basket = cards.Single(card => card.Services.Contains("Basket"));
        await Assert.That(basket.Title).Contains("Basket's was Bearer (its service as convert's inventory read it)");
        await Assert.That(basket.Places.Skip(1).Select(place => $"{place.File}:{place.Line}")).IsEquivalentTo(["Basket/Extensions/ServerCallContextIdentityExtensions.cs:3"]);

        // A policy scheme of the host's own code: which scheme it chooses for a module's requests join does not read — the markers stay.
        await File.WriteAllTextAsync(fixture["Host/Extensions.cs"], Host("            options.DefaultScheme = \"WebAppCookies\";\n            options.DefaultAuthenticateScheme = \"Smart\";\n        }).AddPolicyScheme(\"Smart\", \"Smart\", policy => policy.ForwardDefaultSelector = context => \"WebAppCookies\").AddAuthentication(options =>\n        {"));
        cards = Markers();
        await Assert.That(cards.Select(card => card.Services.Single())).IsEquivalentTo(["Identity", "Basket"]);
        await Assert.That(cards).All(card => card.Title.Contains("is Smart (Host/Extensions.cs:8), a policy scheme that chooses each request's", StringComparison.Ordinal) &&
                                             card.Title.EndsWith("authenticate with the scheme Smart chooses in the host", StringComparison.Ordinal));

        // A module whose places name its scheme has none left to the default: no marker.
        await File.WriteAllTextAsync(fixture["Identity/Quickstart/ConsentController.cs"], "[Authorize(AuthenticationSchemes = \"Identity.Application\")]\npublic sealed class ConsentController : Controller\n{\n}\n");
        await Assert.That(Markers().Select(card => card.Services.Single())).IsEquivalentTo(["Basket"]);

        // eShop's second migration: a policy whose selector — through a method of the host's — forwards to the modules' own schemes is
        // the owner's decision for their requests; the rerun wrote the markers again. Lines, no marker.
        await File.WriteAllTextAsync(fixture["Identity/Quickstart/ConsentController.cs"], "[Authorize]\npublic sealed class ConsentController : Controller\n{\n}\n");
        await File.WriteAllTextAsync(fixture["Host/Extensions.cs"], Host("            options.DefaultScheme = \"WebAppCookies\";\n            options.DefaultAuthenticateScheme = \"eShop\";\n        }).AddPolicyScheme(\"eShop\", \"eShop\", policy => policy.ForwardDefaultSelector = context => SchemeOf(context, \"WebAppCookies\")).AddAuthentication(options =>\n        {")
            .Replace("\n}", "\n\n    private static string SchemeOf(HttpContext context, string storefront) =>\n        context.Request.Path.StartsWithSegments(\"/api\") ? JwtBearerDefaults.AuthenticationScheme\n        : context.Request.Path.StartsWithSegments(\"/Account\") ? IdentityConstants.ApplicationScheme : storefront;\n}", StringComparison.Ordinal));
        var forwarded = Joiner.Over(fixture.Root);
        var (_, _, said) = Run(fixture, step => { forwarded = step; step.Joining = joined; return step.Programs(fixture["Host/Host.csproj"], []); });
        await Assert.That(forwarded.LeftOut.Where(card => card.Kind == "join-default-scheme").Select(card => card.Services.Single())).IsEmpty()
            .Because(string.Join(" | ", forwarded.LeftOut.Select(card => card.Title)));
        await Assert.That(said.Notes).Contains(note => note.StartsWith("Identity's default scheme was Identity.Application (Identity/Module.cs:9); the host's is the policy scheme eShop", StringComparison.Ordinal));
        await Assert.That(said.Notes).Contains(note => note.StartsWith("Basket's default scheme was Bearer", StringComparison.Ordinal) && note.Contains("which forwards to Bearer", StringComparison.Ordinal));

        // The pilot on eShop: the policy chose Bearer by the Authorization header alone. /api/orders without a token answered with the
        // storefront's login page, not 401, and the storefront's cookie was let in; every test passed.
        var byPath = await File.ReadAllTextAsync(fixture["Host/Extensions.cs"]);
        await File.WriteAllTextAsync(fixture["Host/Extensions.cs"], byPath.Replace("context.Request.Path.StartsWithSegments(\"/api\")", "context.Request.Headers.ContainsKey(\"Authorization\")", StringComparison.Ordinal).Replace("context.Request.Path.StartsWithSegments(\"/Account\")", "storefront.Length == 0", StringComparison.Ordinal));
        var byHeader = Markers().Single();
        await Assert.That(byHeader.Services.Single()).IsEqualTo("Basket");
        await Assert.That(byHeader.Title).StartsWith("The host's policy scheme eShop (Host/Extensions.cs:8) chooses Bearer by the Authorization header alone");
        await Assert.That(byHeader.Choice).StartsWith("Make the policy choose Bearer for Basket's requests by their path, with a token or without");
        await File.WriteAllTextAsync(fixture["Host/Extensions.cs"], byPath);

        // IdentityServer's own scheme is the default one: its login page needs the scheme's cookie, whatever the policy forwards.
        var module = await File.ReadAllTextAsync(fixture["Identity/Module.cs"]);
        await File.WriteAllTextAsync(fixture["Identity/Module.cs"], module.Replace("IdentityRole>();", "IdentityRole>();\n        builder.Services.AddIdentityServer(options =>\n        {\n        });", StringComparison.Ordinal));
        List<Card> Server()
        {
            var joiner = Joiner.Over(fixture.Root);
            Run(fixture, step => { joiner = step; step.Joining = joined; return step.Programs(fixture["Host/Host.csproj"], []); });
            return [.. joiner.LeftOut.Where(card => card.Kind == "join-identity-server-scheme")];
        }

        var server = Server().Single();
        await Assert.That(server.Places.Select(place => $"{place.File}:{place.Line}")).IsEquivalentTo(["Identity/Module.cs:10"]);
        await Assert.That(server.Choice).Contains("options.Authentication.CookieAuthenticationScheme = IdentityConstants.ApplicationScheme;");
        await File.WriteAllTextAsync(fixture["Identity/Module.cs"], module.Replace("IdentityRole>();", "IdentityRole>();\n        builder.Services.AddIdentityServer(options =>\n        {\n            options.Authentication.CookieAuthenticationScheme = IdentityConstants.ApplicationScheme;\n        });", StringComparison.Ordinal));
        await Assert.That(Server()).IsEmpty();
        await File.WriteAllTextAsync(fixture["Identity/Module.cs"], module);

        // The same policy with its schemes named by the host's own constants, as a local model wrote it on eShop: the selector returned
        // IdentityScheme, join read no scheme of that name, and the marker came back until the controllers named the scheme.
        await File.WriteAllTextAsync(fixture["Host/Schemes.cs"], "internal static class Schemes\n{\n    internal static readonly string Api = JwtBearerDefaults.AuthenticationScheme;\n}\n");
        await File.WriteAllTextAsync(fixture["Host/Extensions.cs"], Host("            options.DefaultScheme = \"WebAppCookies\";\n            options.DefaultAuthenticateScheme = PolicyScheme;\n        }).AddPolicyScheme(PolicyScheme, \"eShop\", policy => policy.ForwardDefaultSelector = context => SchemeOf(context)).AddAuthentication(options =>\n        {")
            .Replace("\n}", "\n\n    private const string PolicyScheme = \"eShop.Default\";\n    private const string IdentityScheme = \"Identity.Application\";\n\n    private static string SchemeOf(HttpContext context)\n    {\n        if (context.Request.Path.StartsWithSegments(\"/Account\"))\n        {\n            return IdentityScheme;\n        }\n\n        return Schemes.Api;\n    }\n}", StringComparison.Ordinal));
        await Assert.That(Markers().Select(card => card.Title)).IsEmpty();

        // A local model made eShop's policy schemes where the marker stood, in Identity's module: join did not know them for the host's,
        // and the same four markers came back. They are read there too, with a line that says where they belong.
        await File.WriteAllTextAsync(fixture["Host/Extensions.cs"], Host("            options.DefaultScheme = \"WebAppCookies\";"));
        const string AddIdentity = "builder.Services.AddIdentity<ApplicationUser, IdentityRole>();";
        string Policy(string selector) => module.Replace(AddIdentity, AddIdentity + "\n        builder.Services.AddAuthentication(options => options.DefaultAuthenticateScheme = ModulePolicy)\n            .AddPolicyScheme(ModulePolicy, \"Modules\", policy => policy.ForwardDefaultSelector = context => " + selector + ");", StringComparison.Ordinal)
            .Replace(": ModuleBase\n{\n", ": ModuleBase\n{\n    private const string ModulePolicy = \"Modules\";\n\n", StringComparison.Ordinal);
        await File.WriteAllTextAsync(fixture["Identity/Module.cs"], Policy("context.Request.Path.StartsWithSegments(\"/api\") ? \"Bearer\" : IdentityConstants.ApplicationScheme"));
        var inModule = Joiner.Over(fixture.Root);
        var (_, _, told) = Run(fixture, step => { inModule = step; step.Joining = joined; return step.Programs(fixture["Host/Host.csproj"], []); });
        await Assert.That(inModule.LeftOut.Where(card => card.Kind == "join-default-scheme").Select(card => card.Title)).IsEmpty();
        await Assert.That(told.Notes).Contains(note => note.Contains("is made in Identity's module — the decision is the host's: move it, with where it is made the default, into Host", StringComparison.Ordinal));
        await Assert.That(told.Notes).Contains(note => note.StartsWith("Identity's default scheme was Identity.Application", StringComparison.Ordinal));

        // One that does not forward to Identity's own scheme: its [Authorize] is another's user, and the marker names where a policy goes.
        await File.WriteAllTextAsync(fixture["Identity/Module.cs"], Policy("context.Request.Path.StartsWithSegments(\"/api\") ? \"Bearer\" : \"WebAppCookies\""));
        var left = Markers().Single();
        await Assert.That(left.Services.Single()).IsEqualTo("Identity");
        await Assert.That(left.Choice).Contains("in the host's own code (Host/Program.cs or a method it calls, not in a module)");

        // A policy its service had before the join decides for its own requests, not for Basket's.
        joined[0].Item1.Runtime!.AuthenticationSchemes!.Add("Modules (Microsoft.AspNetCore.Authentication.PolicySchemeHandler)");
        await Assert.That(Markers().Select(card => card.Services.Single())).IsEquivalentTo(["Basket"]);
    }

    [Test]
    public async Task APolicySchemeWrittenIntoAModule_IsNoDifference_OneItsServiceHad_Is()
    {
        using var fixture = new Fixture(
            ("Host/Host.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Ordering/Ordering.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Ordering/Module.cs", "internal sealed class Module : ModuleBase\n{\n    private const string Policy = \"Modules\";\n\n    protected override void ConfigureServices(IHostApplicationBuilder builder) =>\n        builder.Services.AddAuthentication()\n            .AddPolicyScheme(Policy, \"…\", options => { })\n            .AddJwtBearer(\"Partner\");\n}\n"));
        const string Made = "+ authentication scheme Modules (Microsoft.AspNetCore.Authentication.PolicySchemeHandler)";
        const string Partner = "+ authentication scheme Partner (Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerHandler)";
        Joiner Compared(params string[] schemes)
        {
            var joiner = Joiner.Over(fixture.Root);
            joiner.Report.Differences.AddRange([Made, Partner]);
            var (host, project) = Module("Ordering");
            host.Runtime = new ProbeOutput { AuthenticationSchemes = [.. schemes] };
            joiner.HostsOwnSchemes(fixture["Host/Host.csproj"], [(host, project)]);
            return joiner;
        }

        // Only the policy: another handler a module adds is still a difference.
        var made = Compared("Bearer (Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerHandler)");
        await Assert.That(made.Report.Differences).IsEquivalentTo([Partner]);
        await Assert.That(made.Report.Said()).Contains(note => note.StartsWith("Ordering/Module.cs:7: Ordering's module registers the policy scheme Modules, which its service had not", StringComparison.Ordinal) && note.Contains("move it into Host", StringComparison.Ordinal));

        await Assert.That(Compared("Own (Microsoft.AspNetCore.Authentication.PolicySchemeHandler)").Report.Differences).IsEquivalentTo([Made, Partner]);
    }

    [Test]
    public async Task ADeveloperSigningKeyOfAModule_TheHostDoesNotRead_IsAMarker_UntilItIsTheHosts()
    {
        // eShop: the host made src/WebApp/tempkey.jwk at its first start, Identity.API's committed key was read no more, and nothing said so.
        static string Code(string arguments) => $"internal sealed class Module : ModuleBase\n{{\n    protected override void ConfigureServices(IHostApplicationBuilder builder)\n    {{\n        builder.Services.AddIdentityServer()\n            .AddDeveloperSigningCredential({arguments});\n    }}\n}}\n";
        using var fixture = new Fixture(
            ("Host/Host.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Identity/Identity.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Identity/Module.cs", Code("")),
            ("Identity/tempkey.jwk", "{\"kid\":\"old\"}"));
        List<Card> Keys()
        {
            var joiner = Joiner.Over(fixture.Root);
            joiner.SigningKeys(fixture["Host/Host.csproj"], [Module("Identity")]);
            return joiner.LeftOut;
        }

        var card = Keys().Single();
        await Assert.That(card.Kind).IsEqualTo("join-signing-key");
        await Assert.That(card.Places.Select(place => $"{place.File}:{place.Line}")).IsEquivalentTo(["Identity/Module.cs:6"]);
        await Assert.That(card.Choice).StartsWith("Move Identity/tempkey.jwk to Host/tempkey.jwk, over the one");

        // The key a start of the host made there is another; the service's, copied, is the same.
        await File.WriteAllTextAsync(fixture["Host/tempkey.jwk"], "{\"kid\":\"new\"}");
        await Assert.That(Keys()).Count().IsEqualTo(1);
        await File.WriteAllTextAsync(fixture["Host/tempkey.jwk"], "{\"kid\":\"old\"}\n");
        await Assert.That(Keys()).IsEmpty();
        File.Delete(fixture["Host/tempkey.jwk"]);

        // The project that names the key does not build without it (eShop): the item goes with the file.
        await File.WriteAllTextAsync(fixture["Identity/Identity.csproj"], "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <ItemGroup>\n    <Content Include=\"tempkey.jwk\" CopyToOutputDirectory=\"PreserveNewest\" />\n  </ItemGroup>\n</Project>\n");
        var named = Keys().Single();
        await Assert.That(named.Choice).EndsWith("made there already, and the item that names it (Identity/Identity.csproj:3) to the host's project; then run join again.");
        await Assert.That(named.Places.Select(place => $"{place.File}:{place.Line}")).IsEquivalentTo(["Identity/Module.cs:6", "Identity/Identity.csproj:3"]);

        // persistKey alone names no file; a file name does, by place or by name.
        await File.WriteAllTextAsync(fixture["Identity/Module.cs"], Code("true"));
        await Assert.That(Keys()).Count().IsEqualTo(1);
        await File.WriteAllTextAsync(fixture["Identity/Module.cs"], Code("true, KeyFile"));
        await Assert.That(Keys()).IsEmpty();
        await File.WriteAllTextAsync(fixture["Identity/Module.cs"], Code("filename: KeyFile"));
        await Assert.That(Keys()).IsEmpty();

        // No key kept with the service: nothing is lost.
        await File.WriteAllTextAsync(fixture["Identity/Module.cs"], Code(""));
        File.Delete(fixture["Identity/tempkey.jwk"]);
        await Assert.That(Keys()).IsEmpty();
    }

    [Test]
    public async Task ASchemeTheHostsOwnCodeRegisters_IsNoDifference_ALine()
    {
        // eShop: the owner's policy schemes in the host after the first join — two
        // join-authentication-scheme markers at UseModuleRouting, exit 1 for good.
        using var fixture = new Fixture(
            ("Host/Host.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Host/Extensions.cs", "public static class Extensions\n{\n    public static void AddSchemes(this IServiceCollection services)\n    {\n        services.AddAuthentication(\"Smart\")\n            .AddPolicyScheme(\"Smart\", \"Smart\", options => { });\n    }\n}\n"));
        var joiner = Joiner.Over(fixture.Root);
        joiner.Report.Differences.Add("+ authentication scheme Smart (Microsoft.AspNetCore.Authentication.PolicySchemeHandler)");
        joiner.Report.Differences.Add("- authentication scheme Bearer (Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerHandler)");

        joiner.HostsOwnSchemes(fixture["Host/Host.csproj"], []);

        await Assert.That(joiner.Report.Differences).IsEquivalentTo(["- authentication scheme Bearer (Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerHandler)"]);
        await Assert.That(joiner.Report.Said()).Contains(note => note.StartsWith("Host/Extensions.cs:6: the host's own code registers the authentication scheme Smart — the host's decision", StringComparison.Ordinal));
    }

    [Test]
    public async Task AnEntryAssemblyMarker_NamesTheTypesSeveralModulesHave_AndAsksForTheFullName()
    {
        // The pilot on eShop: the marker proposed AppDomain's assemblies, the event log looks the type up by its short name, and
        // found the storefront's OrderAwaitingValidation, which has no OrderStockItems. The event went out without them, the
        // order never left AwaitingValidation; 127 tests and the exit code said nothing.
        using var fixture = new Fixture(
            ("Host/Host.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <ItemGroup>\n    <ProjectReference Include=\"..\\Ordering\\Ordering.csproj\" />\n  </ItemGroup>\n</Project>\n"),
            ("Host/Events.cs", "namespace Host;\n\npublic record OrderAwaitingValidation(int OrderId) : IntegrationEvent;\npublic record OrderPaid(int OrderId) : IntegrationEvent;\npublic class Settings;\n"),
            ("Ordering/Ordering.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <ItemGroup>\n    <ProjectReference Include=\"..\\EventLog\\EventLog.csproj\" />\n  </ItemGroup>\n</Project>\n"),
            ("Ordering/Events.cs", "namespace Ordering;\n\npublic record OrderAwaitingValidation : IntegrationEvent\n{\n    public int OrderId { get; }\n    public List<int> OrderStockItems { get; }\n}\npublic record OrderPaid(int OrderId) : IntegrationEvent;\npublic record OrderStarted(string UserId) : IntegrationEvent;\npublic class Settings;\n"),
            ("EventLog/EventLog.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />\n"),
            ("EventLog/IntegrationEvent.cs", "namespace EventBus;\n\npublic record IntegrationEvent;\n"),
            ("EventLog/LogService.cs", "class LogService\n{\n    private readonly Type[] _types = Assembly.GetEntryAssembly().GetTypes().Where(t => t.Name.EndsWith(nameof(IntegrationEvent))).ToArray();\n}\n"));
        var joiner = Joiner.Over(fixture.Root);

        joiner.EntryAssemblyUses(fixture["Host/Host.csproj"], [Module("Ordering")]);

        var card = joiner.LeftOut.Single();
        await Assert.That(card.Why).Contains("2 names of IntegrationEvent's types are each several types in this host: " +
            "OrderAwaitingValidation (Host/Events.cs:3, Ordering/Events.cs:3; OrderStockItems not in each), OrderPaid (Host/Events.cs:4, Ordering/Events.cs:8)");
        await Assert.That(card.Choice).Contains("AppDomain.CurrentDomain.GetAssemblies() by the type's full name (Type.FullName)");
        await Assert.That(card.Choice).Contains("a short name finds the first module's type");
    }

    [Test]
    public async Task ASchemeTheHostsOwnCodeRegistersByAConstant_IsNoDifference_ALine()
    {
        // The second migration: AddPolicyScheme(AuthenticateScheme, …), const string AuthenticateScheme = "eShop.Authenticate" —
        // the literal was not in the line, and two join-authentication-scheme markers stood at UseModuleRouting.
        using var fixture = new Fixture(
            ("Host/Host.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Host/Extensions.cs", "public static class Extensions\n{\n    public static void AddSchemes(this IServiceCollection services)\n    {\n        services.AddAuthentication()\n            .AddPolicyScheme(AuthenticateScheme, \"…\", options => { });\n    }\n\n    private const string AuthenticateScheme = \"eShop.Authenticate\";\n}\n"));
        var joiner = Joiner.Over(fixture.Root);
        joiner.Report.Differences.Add("+ authentication scheme eShop.Authenticate (Microsoft.AspNetCore.Authentication.PolicySchemeHandler)");

        joiner.HostsOwnSchemes(fixture["Host/Host.csproj"], []);

        await Assert.That(joiner.Report.Differences).IsEmpty();
        await Assert.That(joiner.Report.Said()).Contains(note => note.StartsWith("Host/Extensions.cs:6: the host's own code registers the authentication scheme eShop.Authenticate", StringComparison.Ordinal));
    }

    [Test]
    public async Task GetEntryAssembly_InCodeAModuleReaches_IsAMarker_TheHostsOwnIsNot()
    {
        // The second migration: eShop's event log, a library of Catalog's and Ordering's, looked the event types up in the entry
        // assembly — WebApp in one host — and placing an order failed; join's verification passed.
        using var fixture = new Fixture(
            ("Host/Host.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Host/Version.cs", "static class Version { public static string Of() => System.Reflection.Assembly.GetEntryAssembly()!.FullName!; }\n"),
            ("Ordering/Ordering.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <ItemGroup>\n    <ProjectReference Include=\"..\\EventLog\\EventLog.csproj\" />\n  </ItemGroup>\n</Project>\n"),
            ("Catalog/Catalog.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <ItemGroup>\n    <ProjectReference Include=\"..\\EventLog\\EventLog.csproj\" />\n  </ItemGroup>\n</Project>\n"),
            ("EventLog/EventLog.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />\n"),
            ("EventLog/LogService.cs", "class LogService\n{\n    // Assembly.GetEntryAssembly() was here once\n    private readonly System.Type[] _types = Assembly.GetEntryAssembly().GetTypes();\n}\n"));
        var joiner = Joiner.Over(fixture.Root);

        joiner.EntryAssemblyUses(fixture["Host/Host.csproj"], [Module("Ordering"), Module("Catalog")]);

        var card = joiner.LeftOut.Single();
        await Assert.That(card.Kind).IsEqualTo("join-entry-assembly");
        await Assert.That(card.Places.Single().File).IsEqualTo("EventLog/LogService.cs");
        await Assert.That(card.Places.Single().Line).IsEqualTo(4);
        await Assert.That(card.Title).StartsWith("Assembly.GetEntryAssembly() in code Catalog, Ordering run: in one host it is the host's assembly");

        // Compared with a name, it asks which process runs (eShop's Catalog, OpenAPI's build-time tool): convert leaves it, and it is no marker.
        await File.WriteAllTextAsync(fixture["EventLog/LogService.cs"], "class Build\n{\n    static bool Is() => Assembly.GetEntryAssembly()?.GetName().Name == \"GetDocument.Insider\";\n}\n");
        var asking = Joiner.Over(fixture.Root);
        asking.EntryAssemblyUses(fixture["Host/Host.csproj"], [Module("Ordering")]);
        await Assert.That(asking.LeftOut).IsEmpty();
    }

    private const string ApiErrors = "public class ApiErrors(ILogger<ApiErrors> logger) : IExceptionHandler\n{\n    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken token)\n    {\n        Func<bool> unrelated = () => { return false; };\n        await context.Response.WriteAsJsonAsync(exception.Message, token);\n        return true;\n    }\n}\n";

    private static List<Card> ExceptionHandlersOf(out List<string> notes, string host, params (string Path, string Content)[] files)
    {
        using var fixture = new Fixture([
            ("Host/Host.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Host/Program.cs", host),
            ("Catalog/Catalog.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <ItemGroup>\n    <ProjectReference Include=\"..\\Blocks\\Blocks.csproj\" />\n  </ItemGroup>\n</Project>\n"),
            ("Shopping/Shopping.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Blocks/Blocks.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />\n"),
            .. files]);
        var joiner = Joiner.Over(fixture.Root);
        joiner.ExceptionHandlers(fixture["Host/Host.csproj"], [Module("Catalog"), Module("Shopping")]);
        notes = joiner.Report.Said();
        return joiner.LeftOut;
    }

    [Test]
    public async Task AnExceptionHandlerThatAnswersEverything_BesideAnotherModulesErrorPage_IsAMarker()
    {
        // The second case: Catalog's CustomExceptionHandler answered the storefront's failing page with JSON where its
        // /Error page was — "middleware order ✓", and "keep one" of the two UseExceptionHandler, which does not help.
        const string Both = "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddExceptionHandler<ApiErrors>();\nvar app = builder.Build();\napp.UseExceptionHandler(options => { });\nif (!app.Environment.IsDevelopment())\n{\n    app.UseExceptionHandler(\"/Error\");\n}\napp.Run();\n";

        var card = ExceptionHandlersOf(out _, Both, ("Blocks/ApiErrors.cs", ApiErrors)).Single();

        await Assert.That(card.Kind).IsEqualTo("join-exception-handler");
        await Assert.That(card.Key).IsEqualTo("join-exception-handler|Blocks/ApiErrors.cs: ApiErrors");
        await Assert.That(card.Title).IsEqualTo("ApiErrors answers every module's exceptions in one host, so this never answers: UseExceptionHandler(\"/Error\") at ⟦Host/Program.cs:7⟧");
        await Assert.That($"{card.Places.Single().File}:{card.Places.Single().Line}").IsEqualTo("Blocks/ApiErrors.cs:3");
        await Assert.That(card.Services).IsEquivalentTo(["Catalog"]);

        // Registered in a module, and answered by an expression: the same.
        var inModule = ExceptionHandlersOf(out _, Both.Replace("builder.Services.AddExceptionHandler<ApiErrors>();\n", string.Empty, StringComparison.Ordinal),
            ("Catalog/Module.cs", "internal sealed class Module : ModuleBase\n{\n    public override void ConfigureServices(IHostApplicationBuilder builder)\n    {\n        builder.Services.AddExceptionHandler<ApiErrors>();\n    }\n}\n"),
            ("Blocks/ApiErrors.cs", "public class ApiErrors : IExceptionHandler\n{\n    public ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken token) => ValueTask.FromResult(true);\n}\n"));
        await Assert.That(inModule.Single().Title).Contains("UseExceptionHandler(\"/Error\") at ⟦Host/Program.cs:6⟧");
    }

    [Test]
    public async Task AnExceptionHandler_IsNoMarker_OnceItLeavesWhatIsNotItsOwn_OrIsAlone()
    {
        const string Both = "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddExceptionHandler<ApiErrors>();\nvar app = builder.Build();\napp.UseExceptionHandler(\"/Error\");\napp.Run();\n";

        // The marker's own instruction, done.
        await Assert.That(ExceptionHandlersOf(out _, Both, ("Blocks/ApiErrors.cs", ApiErrors.Replace("        await ", "        if (context.Request.Path.StartsWithSegments(\"/shop\"))\n            return false;\n        await ", StringComparison.Ordinal)))).IsEmpty();

        // No other answer: the handler's options, as every sample writes them.
        await Assert.That(ExceptionHandlersOf(out _, Both.Replace("\"/Error\"", "options => { }", StringComparison.Ordinal), ("Blocks/ApiErrors.cs", ApiErrors))).IsEmpty();

        // A package's handler: what it returns is not read, and that is said.
        await Assert.That(ExceptionHandlersOf(out var notes, Both)).IsEmpty();
        await Assert.That(notes.Single()).StartsWith("Host/Program.cs:2: ApiErrors gets every module's exceptions in one host, before UseExceptionHandler(\"/Error\") at Host/Program.cs:4; its TryHandleAsync is not in the solution's sources");
    }

    [Test]
    public async Task ASecondExceptionHandler_AfterOneThatAnswersEverything_IsInItsMarker()
    {
        var card = ExceptionHandlersOf(out _, "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddExceptionHandler<ApiErrors>();\nbuilder.Services.AddExceptionHandler<ShopErrors>();\nvar app = builder.Build();\napp.UseExceptionHandler(options => { });\napp.Run();\n",
            ("Blocks/ApiErrors.cs", ApiErrors), ("Shopping/ShopErrors.cs", ApiErrors.Replace("ApiErrors", "ShopErrors", StringComparison.Ordinal))).Single();

        await Assert.That(card.Key).EndsWith(": ApiErrors");
        await Assert.That(card.Title).EndsWith("so this never answers: ShopErrors, registered at ⟦Host/Program.cs:3⟧");
    }

    [Test]
    public async Task AReadOfASetting_InAModulesMethodAndInTheHost_IsNotMadeTwice()
    {
        // The second case: Ordering's AddInfrastructureServices reads the connection string the host's health check reads too —
        // a join-twice marker, "what it registers is registered twice".
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Ordering/Ordering.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Ordering/Module.cs", "using FusionModules;\n\nnamespace Ordering;\n\ninternal sealed class Module : ModuleBase\n{\n    protected override void ConfigureServices(IHostApplicationBuilder builder)\n    {\n    }\n}\n"),
            ("Ordering/DependencyInjection.cs", "namespace Ordering;\n\npublic static class DependencyInjection\n{\n    internal static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)\n    {\n        var connectionString = configuration.GetConnectionString(\"Database\");\n        services.AddScoped<Orders>();\n        services.AddMemoryCache();\n        return services;\n    }\n}\n"),
            ("Ordering/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddInfrastructure(builder.Configuration);\nvar app = builder.Build();\napp.Run();\n"),
            ("Basket/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddHealthChecks().AddSqlServer(builder.Configuration.GetConnectionString(\"Database\"));\nbuilder.Services.AddMemoryCache();\nvar app = builder.Build();\napp.Run();\n"));

        var joiner = Joiner.Over(fixture.Root);
        Run(fixture, step => { joiner = step; return step.Programs(fixture["Host/Host.csproj"], [Module("Ordering"), Module("Basket")]); });

        await Assert.That(joiner.LeftOut).DoesNotContain(card => card.Key.Contains("GetConnectionString", StringComparison.Ordinal));
        await Assert.That(joiner.Report.Said()).DoesNotContain(note => note.Contains("GetConnectionString(\"Database\") in AddInfrastructure", StringComparison.Ordinal));
    }

    [Test]
    public async Task TwoBranchesOfOneIfElse_AreOneAddAuthentication()
    {
        // arcade: "the last of 2 AddAuthentication calls (… StartupExtension.cs:82, … :146)" — one if/else.
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Shared/Shared.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />\n"),
            ("Shared/Startup.cs", "public static class Startup\n{\n    public static void AddPlatform(this IServiceCollection services, bool tls)\n    {\n        if (tls)\n        {\n            services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();\n        }\n        else\n        {\n            services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options => options.RequireHttpsMetadata = false);\n        }\n    }\n}\n"),
            ("Dice/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddPlatform(true);\nvar app = builder.Build();\napp.Run();\n"),
            ("Other/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddAuthentication(\"OtherBearer\").AddJwtBearer(\"OtherBearer\");\nvar app = builder.Build();\napp.Run();\n"));

        var (_, _, report) = Run(fixture, joiner => joiner.Programs(fixture["Host/Host.csproj"], [Module("Dice"), Module("Other")]));

        await Assert.That(report.Said()).Contains(note => note.StartsWith("the default authentication scheme is \"OtherBearer\", the last of 2 AddAuthentication calls", StringComparison.Ordinal) &&
                                                          note.Contains("JwtBearerDefaults.AuthenticationScheme at Shared/Startup.cs:11", StringComparison.Ordinal) &&
                                                          note.Contains("with JwtBearerDefaults.AuthenticationScheme at Shared/Startup.cs:7, the other branch of one if/else", StringComparison.Ordinal)).Because(string.Join("\n", report.Said()));
    }

    [Test]
    public async Task TwoModulesConsumers_DeclaredOverSeveralLines_AddedByScanningAssemblies_AreAMarker()
    {
        // progcoder: OrderCreatedIntegrationEventHandler of Communication.Api and Inventory.Worker.Consumer,
        // UpsertedProductIntegrationEventHandler of Notification and Search — their primary constructors' parameters on lines of
        // their own, ": IConsumer<…>" below, added by AddConsumers(assemblies): no marker, no line.
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Communication/Communication.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Communication/EventHandlers/OrderCreatedIntegrationEventHandler.cs", "#region using\n\nusing MassTransit;\n\n#endregion\n\nnamespace Communication.Api.EventHandlers.Integrations;\n\npublic sealed class OrderCreatedIntegrationEventHandler(\n    INotificationHubService notificationHubService,\n    ILogger<OrderCreatedIntegrationEventHandler> logger)\n    : IConsumer<OrderCreatedIntegrationEvent>\n{\n}\n"),
            ("Communication/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddMessageBroker(builder.Configuration, \"Communication.Api\", \"Inventory.Worker.Consumer\");\nvar app = builder.Build();\napp.Run();\n"),
            ("Inventory/Inventory.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Worker\" />\n"),
            ("Inventory/EventHandlers/OrderCreatedIntegrationEventHandler.cs", "namespace Inventory.Worker.Consumer.EventHandlers.Integrations;\n\npublic sealed class OrderCreatedIntegrationEventHandler(\n    ISender sender,\n    ILogger<OrderCreatedIntegrationEventHandler> logger)\n    : MassTransit.IConsumer<OrderCreatedIntegrationEvent>\n{\n}\n"),
            ("Inventory/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddMessageBroker(builder.Configuration, \"Communication.Api\", \"Inventory.Worker.Consumer\");\nvar app = builder.Build();\napp.Run();\n"));

        var joiner = Joiner.Over(fixture.Root);
        Run(fixture, step => { joiner = step; return step.Programs(fixture["Host/Host.csproj"], [Module("Communication"), Module("Inventory")]); });

        var consumer = joiner.LeftOut.Single(card => card.Kind == "join-consumer-endpoint");
        await Assert.That(consumer.Key).IsEqualTo("join-consumer-endpoint|OrderCreatedIntegrationEventHandler");
        await Assert.That(consumer.Places.Select(place => $"{place.File}:{place.Line} {place.Quote}")).IsEquivalentTo([
            "Communication/EventHandlers/OrderCreatedIntegrationEventHandler.cs:9 public sealed class OrderCreatedIntegrationEventHandler(",
            "Inventory/EventHandlers/OrderCreatedIntegrationEventHandler.cs:3 public sealed class OrderCreatedIntegrationEventHandler(",
        ]);
    }

    [Test]
    public async Task TwoModulesTypesOfOneName_InARegistryKeyedByTypeName_AreAMarker_OneSharedTypeIsNot()
    {
        // eShop's second migration: AddSubscription<T, TH> keeps EventTypes[typeof(T).Name] = typeof(T); Catalog and Webhooks each
        // declare their own OrderStatusChangedToPaidIntegrationEvent. In one process the last one wins, and the other module's
        // handler is never called. join said nothing.
        const string Bus = "namespace EventBus;\n\npublic static class EventBusBuilderExtensions\n{\n    public static IEventBusBuilder AddSubscription<T, TH>(this IEventBusBuilder builder)\n        where TH : class, IIntegrationEventHandler<T>\n    {\n        builder.Services.AddKeyedTransient<IIntegrationEventHandler, TH>(typeof(T));\n        builder.Services.Configure<EventBusSubscriptionInfo>(o =>\n        {\n            o.EventTypes[typeof(T).Name] = typeof(T);\n        });\n        return builder;\n    }\n}\n";
        const string Referencing = "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <ItemGroup>\n    <ProjectReference Include=\"..\\EventBus\\EventBus.csproj\" />\n  </ItemGroup>\n</Project>\n";
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Host/Host.csproj", Referencing.Replace("</ItemGroup>", "  <ProjectReference Include=\"..\\Catalog\\Catalog.csproj\" />\n  </ItemGroup>", StringComparison.Ordinal)),
            ("Host/Events.cs", "namespace Host;\n\npublic record OrderShippedIntegrationEvent(int OrderId);\n\npublic static class HostEvents\n{\n    public static void AddHostEvents(this IEventBusBuilder bus) =>\n        bus.AddSubscription<OrderShippedIntegrationEvent, ShippedToast>();\n}\n"),
            ("EventBus/EventBus.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />\n"),
            ("EventBus/EventBusBuilderExtensions.cs", Bus),
            ("Catalog/Catalog.csproj", Referencing),
            ("Catalog/Events/OrderStatusChangedToPaidIntegrationEvent.cs", "namespace Catalog.Events;\n\npublic record OrderStatusChangedToPaidIntegrationEvent(int OrderId);\n"),
            ("Catalog/Extensions.cs", "public static class Extensions\n{\n    public static void AddEvents(this IEventBusBuilder bus)\n    {\n        bus.AddSubscription<Events.OrderStatusChangedToPaidIntegrationEvent, PaidHandler>()\n           .AddSubscription<OrderCancelled, CancelledHandler>();\n    }\n}\n"),
            ("Catalog/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.Run();\n"),
            ("Webhooks/Webhooks.csproj", Referencing),
            ("Webhooks/Events/OrderStatusChangedToPaidIntegrationEvent.cs", "namespace Webhooks.Events;\n\npublic record OrderStatusChangedToPaidIntegrationEvent(int OrderId, string BuyerName);\n"),
            ("Webhooks/Events/OrderShippedIntegrationEvent.cs", "namespace Webhooks.Events;\n\npublic record OrderShippedIntegrationEvent(int OrderId, string Address);\n"),
            ("Webhooks/Extensions.cs", "public static class Extensions\n{\n    public static void AddEvents(this IEventBusBuilder bus)\n    {\n        bus.AddSubscription<OrderStatusChangedToPaidIntegrationEvent, PaidWebhook>();\n        bus.AddSubscription<OrderShippedIntegrationEvent, ShippedWebhook>();\n    }\n}\n"),
            ("Webhooks/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.Run();\n"));

        var joiner = Joiner.Over(fixture.Root);
        Run(fixture, step => { joiner = step; return step.Programs(fixture["Host/Host.csproj"], [Module("Catalog"), Module("Webhooks")]); });

        // The host's own code subscribes too (eShop's WebApp): its OrderShippedIntegrationEvent and Webhooks' are two types.
        var shipped = joiner.LeftOut.Single(found => found.Key == "join-name-registry|OrderShippedIntegrationEvent");
        await Assert.That(shipped.Title).StartsWith("OrderShippedIntegrationEvent is a type of Webhooks and Host (the host):");
        await Assert.That(shipped.Places.Select(place => $"{place.File}:{place.Line}")).IsEquivalentTo(["Webhooks/Extensions.cs:6", "Host/Events.cs:8"]);

        var card = joiner.LeftOut.Single(found => found.Key == "join-name-registry|OrderStatusChangedToPaidIntegrationEvent");
        await Assert.That(card.Title).IsEqualTo("OrderStatusChangedToPaidIntegrationEvent is a type of Catalog and Webhooks: AddSubscription keys its registry by typeof(T).Name (EventBus/EventBusBuilderExtensions.cs:11), and one process holds one type of a name");
        await Assert.That(card.Places.Select(place => $"{place.File}:{place.Line}")).IsEquivalentTo(["Catalog/Extensions.cs:5", "Webhooks/Extensions.cs:5"]);
        await Assert.That(card.Why).Contains("is never called");
        // The first choice, made by a local model on eShop, stopped the host at its start: one key, two handlers.
        await Assert.That(card.Choice).Contains("mark the handlers' interface [MultipleImplementations]");

        // The registry keeps every type of a name, as its marker asks: eShop's own fix, and the shorter ones. The marker came back with each run.
        const string Assigned = "o.EventTypes[typeof(T).Name] = typeof(T);";
        foreach (var (registration, found) in new[]
                 {
                     ("if (!o.EventTypes.TryGetValue(typeof(T).Name, out var types)) { o.EventTypes[typeof(T).Name] = types = []; } types.Add(typeof(T));", false),
                     ("o.EventTypes[typeof(T).Name].Add(typeof(T));", false),
                     ("var types = o.EventTypes[typeof(T).Name] ??= []; types.Add(typeof(T));", false),
                     ("o.EventTypes[typeof(T).Name] = typeof(T); o.All.Add(typeof(T));", true),
                     ("if (!o.EventTypes.TryGetValue(typeof(T).Name, out var types)) { o.EventTypes[typeof(T).Name] = types = []; } o.All.Add(typeof(T));", true),
                 })
        {
            await File.WriteAllTextAsync(fixture["EventBus/EventBusBuilderExtensions.cs"], Bus.Replace(Assigned, registration, StringComparison.Ordinal));
            var again = Joiner.Over(fixture.Root);
            Run(fixture, step => { again = step; return step.Programs(fixture["Host/Host.csproj"], [Module("Catalog"), Module("Webhooks")]); });
            await Assert.That(again.LeftOut.Any(left => left.Kind == "join-name-registry")).IsEqualTo(found).Because(registration);
        }

        // One type both modules use — a contracts project, as the manual migration made eShop.Contracts —: no marker.
        File.Delete(fixture["Webhooks/Events/OrderStatusChangedToPaidIntegrationEvent.cs"]);
        File.Delete(fixture["Catalog/Events/OrderStatusChangedToPaidIntegrationEvent.cs"]);
        File.Delete(fixture["Webhooks/Events/OrderShippedIntegrationEvent.cs"]);
        File.Delete(fixture["Host/Events.cs"]);
        await File.WriteAllTextAsync(fixture["EventBus/Contracts.cs"], "namespace Contracts;\n\npublic record OrderStatusChangedToPaidIntegrationEvent(int OrderId);\n");
        var shared = Joiner.Over(fixture.Root);
        Run(fixture, step => { shared = step; return step.Programs(fixture["Host/Host.csproj"], [Module("Catalog"), Module("Webhooks")]); });
        await Assert.That(shared.LeftOut).DoesNotContain(found => found.Kind == "join-name-registry");
    }

    [Test]
    public async Task TwoModulesConsumersOfOneName_AndOneTypedGrpcClient_AndHttpsRedirectionWithoutHttps_AreLines()
    {
        // progcoder, MultiShop, found by reading the code: one bus names a queue by the consumer's
        // class name; AddGrpcClient<T> adds T with TryAddTransient; UseHttpsRedirection with no https address.
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Ordering/Ordering.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Basket/Basket.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Ordering/OrderCreatedConsumer.cs", "public sealed class OrderCreatedConsumer : IConsumer<OrderCreated>\n{\n}\n"),
            ("Ordering/Clients.cs", "public static class Clients\n{\n    public static void AddClients(this IServiceCollection services) =>\n        services.AddGrpcClient<Discount.DiscountClient>(\"discount-ordering\");\n}\n"),
            ("Ordering/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.UseHttpsRedirection();\napp.Run();\n"),
            ("Basket/Consumers/OrderCreatedConsumer.cs", "namespace Basket.Consumers;\n\npublic class OrderCreatedConsumer(ILogger<OrderCreatedConsumer> logger) : IConsumer<OrderCreated>\n{\n}\n"),
            ("Basket/Clients.cs", "public static class BasketClients\n{\n    public static void AddBasketClients(this IServiceCollection services) =>\n        services.AddGrpcClient<Discount.DiscountClient>(\"discount-basket\");\n}\n"),
            ("Basket/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.Run();\n"));

        // An authority's https:// in the host's settings is no address the host serves — on a later run the
        // modules' settings were the host's, and the line was gone.
        await File.WriteAllTextAsync(fixture["Host/appsettings.json"], "{\n  \"Identity\": { \"Authority\": \"https://identity.local\" }\n}\n");
        var joiner = Joiner.Over(fixture.Root);
        var (_, overlay, report) = Run(fixture, step =>
        {
            joiner = step;
            var held = step.Programs(fixture["Host/Host.csproj"], [Module("Ordering"), Module("Basket")]);
            step.HttpsRedirection(fixture["Host/Program.cs"], [Module("Ordering"), Module("Basket")]);
            return held;
        });

        // A marker at both classes — exit 1 —, not a line at exit 0.
        static string Shown(Card card) => $"{card.Key} {string.Join(", ", card.Places.Select(place => $"{place.File}:{place.Line}"))}";
        var consumer = joiner.LeftOut.Single(card => card.Kind == "join-consumer-endpoint");
        await Assert.That(Shown(consumer)).IsEqualTo("join-consumer-endpoint|OrderCreatedConsumer Ordering/OrderCreatedConsumer.cs:1, Basket/Consumers/OrderCreatedConsumer.cs:3");
        await Assert.That(consumer.Choice).IsEqualTo("Give each module's OrderCreatedConsumer an endpoint name of its own; then run join again.");
        await Assert.That(report.Said()).DoesNotContain(note => note.StartsWith("the consumer OrderCreatedConsumer", StringComparison.Ordinal));

        // The same tree again: the same marker.
        var again = Joiner.Over(fixture.Root);
        Run(fixture, step => { again = step; return step.Programs(fixture["Host/Host.csproj"], [Module("Ordering"), Module("Basket")]); });
        await Assert.That(again.LeftOut.Where(card => card.Kind == "join-consumer-endpoint").Select(Shown)).IsEquivalentTo([Shown(consumer)]);

        // Done as the Do says — Basket names its consumer's endpoint —: no marker.
        await File.WriteAllTextAsync(fixture["Basket/Bus.cs"], "public static class Bus\n{\n    public static void AddBus(this IServiceCollection services) => services.AddMassTransit(x =>\n    {\n        x.AddConsumer<Consumers.OrderCreatedConsumer>()\n            .Endpoint(e => e.Name = \"basket-order-created\");\n    });\n}\n");
        var done = Joiner.Over(fixture.Root);
        Run(fixture, step => { done = step; return step.Programs(fixture["Host/Host.csproj"], [Module("Ordering"), Module("Basket")]); });
        await Assert.That(done.LeftOut).DoesNotContain(card => card.Kind == "join-consumer-endpoint");

        await Assert.That(report.Said()).Contains(note => note.StartsWith("the typed gRPC client DiscountClient is added by Ordering at Ordering/Clients.cs:4 and Basket at Basket/Clients.cs:4 — AddGrpcClient<T> adds T with TryAddTransient", StringComparison.Ordinal));
        // At the line of the program as written (ms-sample: :70 for the call at :64, the fixes having changed it after).
        var written = overlay.Text(fixture["Host/Program.cs"])!.Split('\n');
        var at = Array.FindIndex(written, line => line.Contains("UseHttpsRedirection(", StringComparison.Ordinal)) + 1;
        await Assert.That(report.Said()).Contains(note => note.StartsWith($"Host/Program.cs:{at}: UseHttpsRedirection, and the host serves no https address", StringComparison.Ordinal)).Because(string.Join("\n", report.Said()));
    }

    [Test]
    public async Task TheHostsHttpsRedirection_OverModulesThatHadNone_IsAMarker_UntilItIsConfined()
    {
        // The pilot on eShop: the storefront redirects to https, its APIs never did. In one host the mobile gateway got a 307 to
        // an address of the development machine, and WebhookClient lost its token on the way; all tests passed.
        static (HostInfo, ProjectInfo) Served(string name, string[]? pipeline, params string[] routes) =>
            (new HostInfo
            {
                Service = name,
                Project = $"{name}/{name}.csproj",
                Runtime = new ProbeOutput { Pipeline = pipeline is null ? null : [.. pipeline], Endpoints = [new ProbeEndpoint { Route = "/health", Assembly = "Microsoft.AspNetCore.Diagnostics.HealthChecks" }, .. routes.Select(route => new ProbeEndpoint { Route = route, Assembly = name })] },
            }, new ProjectInfo { Path = $"{name}/{name}.csproj", Name = name, AssemblyName = name });
        (HostInfo, ProjectInfo)[] modules =
        [
            Served("Catalog", ["Microsoft.AspNetCore.Routing.EndpointRoutingMiddleware"], "/api/catalog/items"),
            Served("Orders", [], "/api/orders"),
            Served("Admin", ["Microsoft.AspNetCore.HttpsPolicy.HttpsRedirectionMiddleware"], "/admin"), // redirected before
            Served("Worker", []), // serves its health checks only
            Served("Unread", null, "/unread"), // its pipeline was not read
        ];
        const string Redirects = "using FusionModules;\n\nvar builder = WebApplication.CreateBuilder(args);\n\nvar app = builder.Build();\n\napp.UseHttpsRedirection();\n\napp.UseModuleRouting();\n\nawait app.RunAsync();\n";
        using var fixture = new Fixture(
            ("Host/Host.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Host/Program.cs", Redirects),
            ("Host/Properties/launchSettings.json", "{ \"profiles\": { \"https\": { \"applicationUrl\": \"https://localhost:7298;http://localhost:5045\" } } }\n"));

        (List<Card> Cards, JoinReport Report) Checked()
        {
            var joiner = Joiner.Over(fixture.Root);
            var (_, _, report) = Run(fixture, step => { joiner = step; step.HttpsRedirection(fixture["Host/Program.cs"], modules); return true; });
            return (joiner.LeftOut, report);
        }

        var (cards, _) = Checked();
        var card = cards.Single();
        await Assert.That(card.Kind).IsEqualTo("join-https-redirection");
        await Assert.That(card.Title).IsEqualTo("The host redirects http to https, and Catalog, Orders did not: a client that calls them over http gets a 307");
        await Assert.That(card.Why).Contains("Catalog /api/catalog/items; Orders /api/orders");
        await Assert.That(card.Choice).StartsWith("Redirect the host's own pages only, app.UseWhen(context => …, branch => branch.UseHttpsRedirection()), with a condition that leaves out these modules' paths; then run join again.");
        await Assert.That(card.Choice).Contains("--accept join-https-redirection");
        await Assert.That($"{card.Places.Single().File}:{card.Places.Single().Line}").IsEqualTo("Host/Program.cs:7");

        // Done as it says.
        await File.WriteAllTextAsync(fixture["Host/Program.cs"], Redirects.Replace("app.UseHttpsRedirection();", "app.UseWhen(\n    context => !context.Request.Path.StartsWithSegments(\"/api\"),\n    branch => branch.UseHttpsRedirection());", StringComparison.Ordinal));
        await Assert.That(Checked().Cards).IsEmpty();

        // Without an https address the host redirects nobody: the line, no marker.
        await File.WriteAllTextAsync(fixture["Host/Program.cs"], Redirects);
        File.Delete(fixture["Host/Properties/launchSettings.json"]);
        var (none, report) = Checked();
        await Assert.That(none).IsEmpty();
        await Assert.That(report.Said()).Contains(note => note.Contains("the host serves no https address", StringComparison.Ordinal));
    }

    [Test]
    public async Task AMiddlewareOfAModulesConfigure_AndTheHostsProgram_RunsTwice_ALine()
    {
        // run-aspnetcore: UseApiServices, moved by hand into Ordering's Module.Configure, runs UseHealthChecks("/health"), and the
        // host's program runs it too (Basket's) — the line "UseHealthChecks runs twice" came while the call stood in Ordering's
        // program and was gone once it stood in Configure: the check read the host's program and ConfigureServices, not Configure.
        using var fixture = new Fixture(
            ("Host/Program.cs", "using FusionModules;\n\nvar builder = WebApplication.CreateBuilder(args);\n\nvar app = builder.Build();\n\napp.UseHealthChecks(\"/health\");\n\napp.UseModuleRouting();\n\nawait app.RunAsync();\n\npublic partial class Program;\n"),
            ("Ordering/Ordering.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />\n"),
            ("Ordering/DependencyInjection.cs", "public static class DependencyInjection\n{\n    public static IApplicationBuilder UseApiServices(this IApplicationBuilder app)\n    {\n        app.UseHealthChecks(\"/health\");\n        return app;\n    }\n}\n"),
            ("Ordering/Module.cs", "using FusionModules;\n\nnamespace Ordering;\n\ninternal sealed class Module : ModuleBase\n{\n    protected override void Configure(IApplicationBuilder app)\n    {\n        app.UseApiServices();\n    }\n}\n"),
            ("Catalog/Catalog.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />\n"),
            ("Catalog/Module.cs", "using FusionModules;\n\nnamespace Catalog;\n\ninternal sealed class Module : ModuleBase\n{\n    protected override void Configure(IApplicationBuilder app) => app.UseHealthChecks(\"/health\");\n}\n"));

        var (_, _, report) = Run(fixture, joiner =>
        {
            joiner.Joining = [Joined("Ordering"), Joined("Catalog")];
            return joiner.Programs(fixture["Host/Host.csproj"], []);
        });

        var line = report.Said().SingleOrDefault(note => note.StartsWith("UseHealthChecks runs twice in the host — ", StringComparison.Ordinal));
        await Assert.That(line).IsNotNull().Because(string.Join("\n", report.Said()));
        await Assert.That(line!).Contains("at Host/Program.cs:7")
            .And.Contains("in the method at Ordering/DependencyInjection.cs:5, called at Ordering/Module.cs:9, in the module's Configure")
            .And.Contains("at Catalog/Module.cs:7, in the module's Configure");
    }

    [Test]
    public async Task EachModulesOwnUseEndpoints_InItsConfigure_IsNotTwice()
    {
        // simple-store: "UseEndpoints runs twice in the host — at …Cart.API/Module.cs:60, in the module's Configure, …
        // keep one" — the app.UseEndpoints(e => e.Map<X>Endpoints()) convert writes in each module's Configure, six modules'
        // own endpoints; keeping one leaves five without theirs.
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Cart/Cart.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />\n"),
            ("Cart/Module.cs", "using FusionModules;\n\nnamespace Cart;\n\ninternal sealed class Module : ModuleBase\n{\n    protected override void Configure(IApplicationBuilder app)\n    {\n        app.UseEndpoints(e => e.MapCartEndpoints());\n    }\n}\n"),
            ("Catalog/Catalog.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />\n"),
            ("Catalog/Module.cs", "using FusionModules;\n\nnamespace Catalog;\n\ninternal sealed class Module : ModuleBase\n{\n    protected override void Configure(IApplicationBuilder app)\n    {\n        app.UseHealthChecks(\"/health\");\n        app.UseEndpoints(e => e.MapCatalogEndpoints());\n    }\n}\n"),
            ("Order/Order.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />\n"),
            ("Order/Module.cs", "using FusionModules;\n\nnamespace Order;\n\ninternal sealed class Module : ModuleBase\n{\n    protected override void Configure(IApplicationBuilder app)\n    {\n        app.UseHealthChecks(\"/health\");\n        app.UseEndpoints(e => e.MapOrderEndpoints());\n    }\n}\n"));

        var (_, _, report) = Run(fixture, joiner =>
        {
            joiner.Joining = [Joined("Cart"), Joined("Catalog"), Joined("Order")];
            return joiner.Programs(fixture["Host/Host.csproj"], []);
        });

        await Assert.That(report.Said()).DoesNotContain(note => note.Contains("UseEndpoints runs twice", StringComparison.Ordinal)).Because(string.Join("\n", report.Said()));
        // A middleware of two modules' Configure is still twice.
        await Assert.That(report.Said()).Contains(note => note.StartsWith("UseHealthChecks runs twice in the host — at Catalog/Module.cs:9, in the module's Configure, at Order/Module.cs:9", StringComparison.Ordinal))
            .Because(string.Join("\n", report.Said()));
    }

    [Test]
    public async Task TheModulesOwnMapApis_InTheirConfigure_AreNotTwice()
    {
        // eShop c10 (2): "MapGet runs twice in the host — in the method at …/CatalogApi.cs:22, called at …/Catalog.API/Module.cs:34,
        // in the module's Configure, in the method at …/OrdersApi.cs:12, … keep one" — and MapPut, MapPost, MapDelete: the
        // modules' own APIs, other routes in other methods; keeping one would delete the others'. None on c8, before join read
        // the modules' Configure (98acf45); the Map… exception held for direct calls only, not through a method's body.
        static string ModuleCode(string name, string api) => $"using FusionModules;\n\nnamespace eShop.{name}.API;\n\ninternal sealed class Module : ModuleBase\n{{\n    protected override void Configure(IApplicationBuilder app)\n    {{\n        app.UseEndpoints(endpoints =>\n        {{\n            var group = endpoints.NewVersionedApi(\"{name}\");\n\n            group.{api}()\n                  .RequireAuthorization();\n        }});\n    }}\n}}\n";
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Ordering/Ordering.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />\n"),
            ("Ordering/Module.cs", ModuleCode("Ordering", "MapOrdersApiV1")),
            ("Ordering/Apis/OrdersApi.cs", "public static class OrdersApi\n{\n    public static RouteGroupBuilder MapOrdersApiV1(this IEndpointRouteBuilder app)\n    {\n        var api = app.MapGroup(\"api/orders\").HasApiVersion(1.0);\n\n        api.MapPut(\"/cancel\", CancelOrderAsync);\n        api.MapGet(\"{orderId:int}\", GetOrderAsync);\n        api.MapPost(\"/\", CreateOrderAsync);\n\n        return api;\n    }\n}\n"),
            ("Webhooks/Webhooks.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />\n"),
            ("Webhooks/Module.cs", ModuleCode("Webhooks", "MapWebHooksApiV1")),
            ("Webhooks/Apis/WebHooksApi.cs", "public static class WebHooksApi\n{\n    public static RouteGroupBuilder MapWebHooksApiV1(this IEndpointRouteBuilder app)\n    {\n        var api = app.MapGroup(\"api/webhooks\").HasApiVersion(1.0);\n\n        api.MapGet(\"/\", ListAsync);\n        api.MapPost(\"/\", CreateAsync);\n        api.MapPut(\"/{id:int}\", UpdateAsync);\n        api.MapDelete(\"/{id:int}\", DeleteAsync);\n\n        return api;\n    }\n}\n"));

        var (_, _, report) = Run(fixture, joiner =>
        {
            joiner.Joining = [Joined("Ordering"), Joined("Webhooks")];
            return joiner.Programs(fixture["Host/Host.csproj"], []);
        });

        await Assert.That(report.Said()).DoesNotContain(note => note.Contains("runs twice", StringComparison.Ordinal)).Because(string.Join("\n", report.Said()));
    }

    [Test]
    public async Task AMiddlewareOfASharedMethod_AndAnotherProgramsOwn_RunsTwice_ALine()
    {
        // arcade: dice's UseArcadeGameDefaults runs UseCors and MapControllerRoute("default"); admin's program
        // ran them beside it — twice in the host's pipeline, and two ConfigureResource of AddOpenTelemetry, without a line.
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Shared/Shared.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />\n"),
            // arcade: `if (rateLimiting) app.UseRPS();`, and dice passes rateLimiting: false — no line.
            ("Shared/Defaults.cs", "public static class Defaults\n{\n    public static WebApplication UseGameDefaults(this WebApplication app, bool rateLimiting = true)\n    {\n        app.UseCors();\n        app.MapControllerRoute(\"default\", \"{controller}\");\n        if (rateLimiting)\n            app.UseRateLimiter();\n        return app;\n    }\n}\n"),
            ("Dice/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddOpenTelemetry().ConfigureResource(resource => resource.AddService(\"dice\"));\nvar app = builder.Build();\napp.UseGameDefaults(rateLimiting: false);\napp.Run();\n"),
            ("Admin/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddOpenTelemetry().ConfigureResource(resource => resource.AddService(\"admin\"));\nvar app = builder.Build();\napp.UseCors();\napp.UseRateLimiter();\napp.Run();\n"));

        var (_, _, report) = Run(fixture, joiner => joiner.Programs(fixture["Host/Host.csproj"], [Module("Admin"), Module("Dice")]));

        await Assert.That(report.Said()).Contains(note => note.StartsWith("UseCors runs twice in the host — ", StringComparison.Ordinal) &&
                                                          note.Contains("at Admin/Program.cs:4", StringComparison.Ordinal) &&
                                                          note.Contains("in the method at Shared/Defaults.cs:5, called at Dice/Program.cs:4", StringComparison.Ordinal)).Because(string.Join("\n", report.Said()));
        await Assert.That(report.Said()).DoesNotContain(note => note.StartsWith("MapControllerRoute runs twice", StringComparison.Ordinal));
        await Assert.That(report.Said()).DoesNotContain(note => note.StartsWith("UseRateLimiter runs twice", StringComparison.Ordinal)).Because(string.Join("\n", report.Said()));
        await Assert.That(report.Said()).Contains(note => note.StartsWith("ConfigureResource runs twice in the host — at Admin/Program.cs:2, at Dice/Program.cs:2", StringComparison.Ordinal));

        // run-aspnetcore: on a later run the two are the host's own statements, of other arguments — the line
        // came on 03 and was gone on 04–06 with the same two UseExceptionHandler in the host's program. Two of one text are one.
        using var again = new Fixture(
            ("Host/Program.cs", "using FusionModules;\n\nvar builder = WebApplication.CreateBuilder(args);\n\nvar app = builder.Build();\n\napp.UseExceptionHandler(options => { });\nif (!app.Environment.IsDevelopment())\n{\n    app.UseExceptionHandler(\"/Error\");\n}\napp.MapGet(\"/a\", () => 1);\napp.MapGet(\"/b\", () => 2);\n\napp.UseModuleRouting();\n\nawait app.RunAsync();\n\npublic partial class Program;\n"),
            ("Admin/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.Run();\n"),
            ("Dice/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.Run();\n"));
        var (_, _, rerun) = Run(again, joiner => joiner.Programs(again["Host/Host.csproj"], [Module("Admin"), Module("Dice")]));
        await Assert.That(rerun.Notes).Contains(note => note.StartsWith("UseExceptionHandler runs twice in the host — at Host/Program.cs:7, at Host/Program.cs:8", StringComparison.Ordinal)).Because(string.Join("\n", rerun.Notes));
        await Assert.That(rerun.Notes).DoesNotContain(note => note.StartsWith("MapGet runs twice", StringComparison.Ordinal));
    }

    [Test]
    public async Task AMiddlewareUnderAConditionOfAnd_ThatTheCallTurnsOff_IsNotTwice()
    {
        // arcade: `if (!inModuleHost && app.Environment.IsDevelopment()) { app.UseSwagger(); app.UseSwaggerUI(); }`, the
        // call passing inModuleHost: true — "UseSwagger runs twice … keep one", as `if (!inModuleHost)` alone was not.
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Shared/Shared.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />\n"),
            ("Shared/Defaults.cs", "public static class Defaults\n{\n    public static WebApplication UseGameDefaults(this WebApplication app, bool inModuleHost = false)\n    {\n        app.UseCors();\n        if (!inModuleHost && (app.Environment.IsDevelopment() && app.Environment.IsStaging() == false))\n        {\n            app.UseSwagger();\n        }\n\n        if (app.Environment.IsDevelopment() && !inModuleHost)\n            app.UseSwaggerUI();\n        return app;\n    }\n}\n"),
            ("Dice/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.UseGameDefaults(inModuleHost: true);\napp.Run();\n"),
            ("Admin/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.UseCors();\napp.UseSwagger();\napp.UseSwaggerUI();\napp.Run();\n"));

        var (_, _, report) = Run(fixture, joiner => joiner.Programs(fixture["Host/Host.csproj"], [Module("Admin"), Module("Dice")]));

        await Assert.That(report.Said()).DoesNotContain(note => note.StartsWith("UseSwagger runs twice", StringComparison.Ordinal)).Because(string.Join("\n", report.Said()));
        await Assert.That(report.Said()).DoesNotContain(note => note.StartsWith("UseSwaggerUI runs twice", StringComparison.Ordinal)).Because(string.Join("\n", report.Said()));
        // What the call does not turn off is still twice.
        await Assert.That(report.Said()).Contains(note => note.StartsWith("UseCors runs twice in the host — ", StringComparison.Ordinal)).Because(string.Join("\n", report.Said()));
    }

    [Test]
    public async Task MethodsOfOneName_EachModulesOwn_AreBoundToTheirDeclarations_NotByTheName()
    {
        // progcoder: each module has a UseApi and an AddInfrastructureServices of its own, and a
        // CatalogGrpcClient its own project generates. Bound by the name, Basket's UseApi was Search's ("runs twice … in the
        // method at Search.Api/…"), the line about one library's AddInfrastructureServices listed every module, and five
        // client types of one name were "the first one's client".
        static string Project(string protobuf) => $"<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <ItemGroup>\n    <Protobuf Include=\"{protobuf}\" GrpcServices=\"Client\" />\n  </ItemGroup>\n</Project>\n";
        static string ModuleText(string name) => $"using FusionModules;\n\nnamespace {name}Api;\n\ninternal sealed class Module : ModuleBase\n{{\n    protected override void ConfigureServices(IHostApplicationBuilder builder)\n    {{\n        builder.Services.AddInfrastructureServices();\n    }}\n}}\n";
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Basket/Basket.csproj", Project("catalog.proto")),
            ("Basket/Api.cs", "public static class Api\n{\n    public static IApplicationBuilder UseApi(this IApplicationBuilder app)\n    {\n        app.UseCors();\n        return app;\n    }\n}\n"),
            ("Basket/Infrastructure.cs", "public static class Infrastructure\n{\n    public static IServiceCollection AddInfrastructureServices(this IServiceCollection services)\n    {\n        services.Decorate<IBasketRepository, CachedBasketRepository>();\n        services.AddGrpcClient<CatalogGrpc.CatalogGrpcClient>(\"Basket.Catalog\", o => { });\n        return services;\n    }\n}\n"),
            ("Basket/Module.cs", ModuleText("Basket")),
            ("Basket/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.UseApi();\napp.Run();\n"),
            ("Search/Search.csproj", Project("catalog.proto")),
            ("Search/Api.cs", "public static class Api\n{\n    public static IApplicationBuilder UseApi(this IApplicationBuilder app)\n    {\n        app.UseOutputCache();\n        app.UseCors();\n        return app;\n    }\n}\n"),
            ("Search/Infrastructure.cs", "public static class Infrastructure\n{\n    public static IServiceCollection AddInfrastructureServices(this IServiceCollection services)\n    {\n        services.Decorate<ISearchRepository, CachedSearchRepository>();\n        services.AddGrpcClient<CatalogGrpc.CatalogGrpcClient>(\"Search.Catalog\", o => { });\n        return services;\n    }\n}\n"),
            ("Search/Module.cs", ModuleText("Search")),
            ("Search/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.UseApi();\napp.Run();\n"));

        var (_, _, report) = Run(fixture, joiner => joiner.Programs(fixture["Host/Host.csproj"], [Module("Basket"), Module("Search")]));

        var notes = string.Join("\n", report.Said());
        await Assert.That(report.Said()).Contains(note => note.StartsWith("UseCors runs twice in the host — ", StringComparison.Ordinal) &&
                                                          note.Contains("in the method at Basket/Api.cs:5, called at Basket/Program.cs:3", StringComparison.Ordinal) &&
                                                          note.Contains("in the method at Search/Api.cs:6, called at Search/Program.cs:3", StringComparison.Ordinal) &&
                                                          !note.Contains("Search/Api.cs:6, called at Basket", StringComparison.Ordinal)).Because(notes);
        await Assert.That(report.Said()).DoesNotContain(note => note.StartsWith("UseOutputCache runs twice", StringComparison.Ordinal)).Because(notes);
        await Assert.That(report.Said()).DoesNotContain(note => note.Contains("AddInfrastructureServices is called by", StringComparison.Ordinal)).Because(notes);
        await Assert.That(report.Said()).DoesNotContain(note => note.StartsWith("the typed gRPC client CatalogGrpcClient", StringComparison.Ordinal)).Because(notes);
    }

    [Test]
    public async Task ALibrarysMethod_TwoModulesCall_WithADecorator_RunsTwice_ALineAtItsMethod()
    {
        // progcoder: Basket.Infrastructure's AddInfrastructure, of basket-api's and basket-worker-outbox's
        // modules: Decorate wrapped the cache in the cache, AddInterceptor gave one client its interceptor twice — no line.
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Lib/Lib.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />\n"),
            ("Lib/DependencyInjection.cs", "public static class DependencyInjection\n{\n    public static IServiceCollection AddInfrastructure(this IServiceCollection services)\n    {\n        services.AddScoped<IRepository, Repository>();\n        services.Decorate<IRepository, CachedRepository>();\n        return services;\n    }\n}\n"),
            ("Api/Module.cs", "using FusionModules;\n\nnamespace Api;\n\ninternal sealed class Module : ModuleBase\n{\n    protected override void ConfigureServices(IHostApplicationBuilder builder)\n    {\n        builder.Services.AddInfrastructure();\n    }\n}\n"),
            ("Api/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.Run();\n"),
            ("Worker/Module.cs", "using FusionModules;\n\nnamespace Worker;\n\ninternal sealed class Module : ModuleBase\n{\n    protected override void ConfigureServices(IHostApplicationBuilder builder)\n    {\n        builder.Services.AddInfrastructure();\n    }\n}\n"),
            ("Worker/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.Run();\n"));

        var (_, _, report) = Run(fixture, joiner => joiner.Programs(fixture["Host/Host.csproj"], [Module("Api"), Module("Worker")]));

        await Assert.That(report.Said()).Contains(note => note.StartsWith("Lib/DependencyInjection.cs:3: AddInfrastructure is called by Api and Worker — in one host twice", StringComparison.Ordinal) &&
                                                          note.Contains("Decorate<IRepository, CachedRepository>() at Lib/DependencyInjection.cs:6", StringComparison.Ordinal) &&
                                                          !note.Contains("AddScoped", StringComparison.Ordinal)).Because(string.Join("\n", report.Said()));

        // arcade: a CA bundle read from Assembly.GetEntryAssembly() — the host's assembly in one host.
        await File.WriteAllTextAsync(fixture["Lib/Certificates.cs"], "public static class Certificates\n{\n    public static System.IO.Stream? Bundle() => System.Reflection.Assembly.GetEntryAssembly()!.GetManifestResourceStream(\"ca.pem\");\n}\n");
        await File.WriteAllTextAsync(fixture["Api/Api.csproj"], "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <ItemGroup>\n    <ProjectReference Include=\"../Lib/Lib.csproj\" />\n  </ItemGroup>\n</Project>\n");
        var (_, _, entry) = Run(fixture, joiner => joiner.Programs(fixture["Host/Host.csproj"], [Module("Api"), Module("Worker")]));
        await Assert.That(entry.Notes).Contains(note => note.StartsWith("Lib/Certificates.cs:3: Assembly.GetEntryAssembly() is the host's assembly in one host", StringComparison.Ordinal)).Because(string.Join("\n", entry.Notes));
    }

    [Test]
    public async Task AServicesStaticState_AndTheDefaultScheme_InTheHost_AreLines()
    {
        // MultiShop: Basket's JwtSecurityTokenHandler.DefaultInboundClaimTypeMap.Remove("sub") went into the host's
        // program without a line, and of five AddAuthentication("<module's scheme>") the last one's is the default.
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Basket/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nJwtSecurityTokenHandler.DefaultInboundClaimTypeMap.Remove(\"sub\");\nbuilder.Services.AddAuthentication(\"BasketBearer\").AddJwtBearer(\"BasketBearer\");\nvar app = builder.Build();\napp.Run();\n"),
            ("Order/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar settings = new Settings();\nsettings.Value.Clear();\nbuilder.Services.AddAuthentication(\"OrderBearer\").AddJwtBearer(\"OrderBearer\");\nvar app = builder.Build();\napp.Run();\n"));

        var (held, _, report) = Run(fixture, joiner => joiner.Programs(fixture["Host/Host.csproj"], [Module("Basket"), Module("Order")]));

        await Assert.That(held).IsTrue().Because(string.Join("\n", report.Problems.Select(problem => problem.OneLine)));
        await Assert.That(report.Said()).Contains(note => note.StartsWith("Basket/Program.cs:2: JwtSecurityTokenHandler.DefaultInboundClaimTypeMap is the process's", StringComparison.Ordinal));
        await Assert.That(report.Said()).DoesNotContain(note => note.Contains("settings.Value is the process's", StringComparison.Ordinal)).Because("a local's, not a type's");
        await Assert.That(report.Said()).Contains(note => note.StartsWith("the default authentication scheme is \"OrderBearer\", the last of 2 AddAuthentication calls (\"BasketBearer\" at Basket/Program.cs:3, \"OrderBearer\" at Order/Program.cs:4)", StringComparison.Ordinal));

        // simple-store: Identity's DefaultAuthenticateScheme and DefaultChallengeScheme come before
        // the others' DefaultScheme — the line named Payment's, and took Identity's options lambda for a scheme.
        Directory.CreateDirectory(fixture["Identity"]);
        await File.WriteAllTextAsync(fixture["Identity/Program.cs"], "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddAuthentication(options =>\n{\n    options.DefaultAuthenticateScheme = \"IdentityBearer\";\n    options.DefaultChallengeScheme = \"IdentityBearer\";\n}).AddJwtBearer(\"IdentityBearer\");\nvar app = builder.Build();\napp.Run();\n");
        var (_, _, identity) = Run(fixture, joiner => joiner.Programs(fixture["Host/Host.csproj"], [Module("Identity"), Module("Basket"), Module("Order")]));
        await Assert.That(identity.Notes).Contains(note => note.StartsWith("the default authentication scheme is \"OrderBearer\", the last of 2 AddAuthentication calls", StringComparison.Ordinal) &&
                                                            note.Contains("authenticates with \"IdentityBearer\" (DefaultAuthenticateScheme at Identity/Program.cs:2) and is challenged with \"IdentityBearer\" (DefaultChallengeScheme at Identity/Program.cs:2)", StringComparison.Ordinal));

        // ms-sample, MultiShop: on a rerun the schemes are the host's own statements — each at its line.
        await File.WriteAllTextAsync(fixture["Host/Program.cs"], "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddAuthentication(\"BasketBearer\").AddJwtBearer(\"BasketBearer\");\nbuilder.Services.AddAuthentication(\"OrderBearer\").AddJwtBearer(\"OrderBearer\");\nvar app = builder.Build();\napp.UseModuleRouting();\napp.Run();\n");
        var (_, _, rerun) = Run(fixture, joiner => joiner.Programs(fixture["Host/Host.csproj"], []));
        await Assert.That(rerun.Notes).Contains(note => note.Contains("(\"BasketBearer\" at Host/Program.cs:2, \"OrderBearer\" at Host/Program.cs:3)", StringComparison.Ordinal));
    }

    [Test]
    public async Task AKeyOfTwoValues_ReadOnlyBySharedCode_HasOneValueForDo_ReadByAModule_AKeyOfItsOwnAtItsRead()
    {
        // eShop: EventBus:SubscriptionClientName, read by the event bus convert made one a process —
        // "a key of each module's own" was no edit of the settings, and the one value was forbidden.
        using var fixture = new Fixture(
            ("Basket/appsettings.json", "{\n  \"EventBus\": { \"SubscriptionClientName\": \"Basket\" }\n}\n"),
            ("Ordering/appsettings.json", "{\n  \"EventBus\": { \"SubscriptionClientName\": \"Ordering\" }\n}\n"),
            ("EventBus/Bus.cs", "static class Bus\n{\n    private const string SectionName = \"EventBus\";\n    public static void Add(IConfiguration configuration) => configuration.GetRequiredSection(SectionName).Bind(new object());\n}\n"),
            ("EventBus.Tests/BusTests.cs", "class BusTests { string key = \"EventBus:SubscriptionClientName\"; }\n"));

        var (_, _, report) = Run(fixture, joiner => joiner.Settings(fixture["Host/Host.csproj"], [Module("Basket"), Module("Ordering")]));
        var shared = report.Problems.Single().Do;

        await Assert.That(shared).StartsWith("Give EventBus:SubscriptionClientName one value: run join again with --setting EventBus:SubscriptionClientName=<value> — the code that reads it or a section above it is the modules' shared code (").And.Contains("EventBus/Bus.cs:4").And.DoesNotContain("BusTests");

        // A module's own code reads it: a key of its own, at that read.
        await File.WriteAllTextAsync(fixture["Ordering/Consumer.cs"], "class Consumer\n{\n    string Name(IConfiguration c) => c[\"EventBus:SubscriptionClientName\"];\n}\n");
        var (_, _, own) = Run(fixture, joiner => joiner.Settings(fixture["Host/Host.csproj"], [Module("Basket"), Module("Ordering")]));
        await Assert.That(own.Problems.Single().Do).StartsWith("Make each module read the value of EventBus:SubscriptionClientName it needs, where it is read (").And.Contains("Ordering/Consumer.cs:3");


        // progcoder: "and 5 more" — every reader named, the sixth too.
        for (var i = 1; i <= 6; i++)
        {
            await File.WriteAllTextAsync(fixture[$"Ordering/Reader{i}.cs"], $"class Reader{i}\n{{\n    string Name(IConfiguration c) => c[\"EventBus:SubscriptionClientName\"];\n}}\n");
        }

        var (_, _, many) = Run(fixture, joiner => joiner.Settings(fixture["Host/Host.csproj"], [Module("Basket"), Module("Ordering")]));
        await Assert.That(many.Problems.Single().Do).Contains("Ordering/Reader6.cs:3").And.DoesNotContain(" more)");
    }

    [Test]
    public async Task EShopsKeysReadBySharedCode_OneBusAProcess_OneJwtBearer_ASectionOnly_AreOneValue()
    {
        // eShop c10 (3): "Make each module read the value of … it needs, where it is read" for EventBus:SubscriptionClientName (one
        // bus a process after convert), Identity:Audience (one JwtBearer, ValidateAudience = false) and OpenApi:Auth:AppName (read
        // nowhere itself — GetSection("OpenApi") only): no module's code reads them, and no edit makes it; c8's "Write one value
        // at each place named here" was the one that could be done.
        static string Referencing(params string[] libraries) => "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <ItemGroup>\n" + string.Concat(libraries.Select(library => $"    <ProjectReference Include=\"../{library}/{library}.csproj\" />\n")) + "  </ItemGroup>\n</Project>\n";
        static string Settings(string name, string audience) => "{\n  \"EventBus\": { \"SubscriptionClientName\": \"" + name + "\" },\n  \"Identity\": { \"Audience\": \"" + audience + "\" },\n  \"OpenApi\": { \"Auth\": { \"AppName\": \"" + name + " Swagger UI\" } }\n}\n";
        using var fixture = new Fixture(
            ("EventBusRabbitMQ/EventBusRabbitMQ.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />\n"),
            ("EventBusRabbitMQ/RabbitMqDependencyInjectionExtensions.cs", "public static class RabbitMqDependencyInjectionExtensions\n{\n    private const string SectionName = \"EventBus\";\n\n    public static IEventBusBuilder AddRabbitMqEventBus(this IHostApplicationBuilder builder, string connectionName)\n    {\n        builder.Services.Configure<EventBusOptions>(builder.Configuration.GetSection(SectionName));\n        return null!;\n    }\n}\n"),
            ("eShop.ServiceDefaults/eShop.ServiceDefaults.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />\n"),
            ("eShop.ServiceDefaults/AuthenticationExtensions.cs", "public static class AuthenticationExtensions\n{\n    public static IServiceCollection AddDefaultAuthentication(this IHostApplicationBuilder builder)\n    {\n        var identitySection = builder.Configuration.GetSection(\"Identity\");\n        var audience = identitySection.GetRequiredValue(\"Audience\");\n        return builder.Services;\n    }\n}\n"),
            ("eShop.ServiceDefaults/OpenApi.Extensions.cs", "public static class OpenApiExtensions\n{\n    public static IHostApplicationBuilder AddDefaultOpenApi(this IHostApplicationBuilder builder)\n    {\n        var openApi = builder.Configuration.GetSection(\"OpenApi\");\n        return builder;\n    }\n}\n"),
            ("Ordering.API/Ordering.API.csproj", Referencing("EventBusRabbitMQ", "eShop.ServiceDefaults")),
            ("Ordering.API/appsettings.json", Settings("Ordering", "orders")),
            ("Webhooks.API/Webhooks.API.csproj", Referencing("EventBusRabbitMQ", "eShop.ServiceDefaults")),
            ("Webhooks.API/appsettings.json", Settings("Webhooks", "webhooks")));

        var (held, _, report) = Run(fixture, joiner => joiner.Settings(fixture["Host/Host.csproj"], [Module("Ordering.API"), Module("Webhooks.API")]));

        await Assert.That(held).IsFalse();
        foreach (var (key, place) in new[]
                 {
                     ("EventBus:SubscriptionClientName", "EventBusRabbitMQ/RabbitMqDependencyInjectionExtensions.cs:7"),
                     ("Identity:Audience", "eShop.ServiceDefaults/AuthenticationExtensions.cs:5"),
                     ("OpenApi:Auth:AppName", "eShop.ServiceDefaults/OpenApi.Extensions.cs:5"),
                 })
        {
            var problem = report.Problems.Single(candidate => candidate.Message.StartsWith(key, StringComparison.Ordinal));
            await Assert.That(problem.Do).StartsWith($"Give {key} one value: run join again with --setting {key}=<value> — the code that reads it or a section above it is the modules' shared code (")
                .And.Contains(place).And.Contains("it reads one value in one process, whichever module runs it").And.DoesNotContain("Make each module");
        }

        // As the Do says (the redo, 0.12: seven keys, 23 places by hand): each key given once, the host's settings have it, the
        // modules' values are no conflict. A key the settings have as a boolean stays one; a key no file names is written too.
        await File.WriteAllTextAsync(fixture["Webhooks.API/appsettings.json"], Settings("Webhooks", "webhooks").Replace("\"Identity\": {", "\"Identity\": { \"ValidateAudience\": true,", StringComparison.Ordinal));
        var options = new JoinOptions();
        options.Settings["EventBus:SubscriptionClientName"] = "eShop";
        options.Settings["identity:audience"] = "eshop";
        options.Settings["OpenApi:Auth:AppName"] = "eShop";
        options.Settings["Identity:ValidateAudience"] = "false";
        options.Settings["Storefront:Title"] = "eShop";
        var (given, overlay, joined) = Run(fixture, joiner => joiner.Settings(fixture["Host/Host.csproj"], [Module("Ordering.API"), Module("Webhooks.API")]), options);

        await Assert.That(given).IsTrue().Because(string.Join("\n", joined.Problems.Select(problem => problem.OneLine)));
        var host = System.Text.Json.Nodes.JsonNode.Parse(overlay.Text(fixture["Host/appsettings.json"])!)!;
        await Assert.That((string?)host["EventBus"]!["SubscriptionClientName"]).IsEqualTo("eShop");
        await Assert.That((string?)host["Identity"]!["Audience"]).IsEqualTo("eshop");
        await Assert.That((string?)host["OpenApi"]!["Auth"]!["AppName"]).IsEqualTo("eShop");
        await Assert.That(host["Identity"]!["ValidateAudience"]!.GetValueKind()).IsEqualTo(System.Text.Json.JsonValueKind.False);
        await Assert.That((string?)host["Storefront"]!["Title"]).IsEqualTo("eShop");
        await Assert.That(joined.Notes).Contains(note => note.Contains("EventBus:SubscriptionClientName 'eShop', given with --setting — Ordering.API had 'Ordering', Webhooks.API had 'Webhooks'", StringComparison.Ordinal)).Because(string.Join("\n", joined.Notes));
        await Assert.That(joined.Notes).Contains(note => note.Contains("Identity:Audience 'eshop', given with --setting", StringComparison.Ordinal));
        await Assert.That(joined.Notes).Contains(note => note.Contains("Storefront:Title 'eShop', given with --setting — no settings file", StringComparison.Ordinal));
    }

    [Test]
    public async Task TheSettingOption_TakesKeyEqualsValue_AsConfigurationReadsTheKey()
    {
        var options = CommandLine.Join().Of(["--host", "Host", "--setting", "Identity__Audience=eshop", "--setting", "A:B=x=y"]);
        await Assert.That(options.Settings["Identity:Audience"]).IsEqualTo("eshop");
        await Assert.That(options.Settings["a:b"]).IsEqualTo("x=y");
        await Assert.That(() => CommandLine.Join().Of(["--host", "Host", "--setting", "novalue"])).Throws<Program.UsageException>();
    }

    [Test]
    public async Task AKeyReadByALibraryOfSomeModules_IsAKeyOfThatLibrarys_AnotherProcesssCodeIsNoReader()
    {
        // progcoder: ConnectionStrings:Database, read by Basket.Infrastructure (basket-api, basket-worker)
        // and Catalog.Infrastructure (catalog-api) — "shared code reads it too, one value for the process there" was one
        // connection string for four databases. ms-sample: ProductService's Startup, a process join does not take,
        // was named as "shared code".
        static string Reads(string name) => $"namespace {name};\n\npublic static class DependencyInjection\n{{\n    public static string Database(IConfiguration configuration) => configuration.GetConnectionString(\"Database\")!;\n}}\n";
        static string Referencing(string library) => $"<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <ItemGroup>\n    <ProjectReference Include=\"../{library}/{library}.csproj\" />\n  </ItemGroup>\n</Project>\n";
        static string Settings(string database) => "{\n  \"ConnectionStrings\": { \"Database\": \"Server=db;Database=" + database + "\" }\n}\n";
        using var fixture = new Fixture(
            ("Basket.Infrastructure/Basket.Infrastructure.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />\n"),
            ("Basket.Infrastructure/DependencyInjection.cs", Reads("Basket.Infrastructure")),
            ("Catalog.Infrastructure/Catalog.Infrastructure.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />\n"),
            ("Catalog.Infrastructure/DependencyInjection.cs", Reads("Catalog.Infrastructure")),
            ("Basket.Api/Basket.Api.csproj", Referencing("Basket.Infrastructure")),
            ("Basket.Api/appsettings.json", Settings("basket")),
            ("Basket.Worker/Basket.Worker.csproj", Referencing("Basket.Infrastructure")),
            ("Basket.Worker/appsettings.json", Settings("basket")),
            ("Catalog.Api/Catalog.Api.csproj", Referencing("Catalog.Infrastructure")),
            ("Catalog.Api/appsettings.json", Settings("catalog")),
            ("Product/Product.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Product/Program.cs", "var app = WebApplication.CreateBuilder(args).Build();\napp.Run();\n"),
            ("Product/Startup.cs", "class Startup\n{\n    string Database(IConfiguration configuration) => configuration.GetConnectionString(\"Database\")!;\n}\n"));

        var (held, _, report) = Run(fixture, joiner => joiner.Settings(fixture["Host/Host.csproj"], [Module("Basket.Api"), Module("Basket.Worker"), Module("Catalog.Api")]));

        await Assert.That(held).IsFalse();
        var problem = report.Problems.Single();
        await Assert.That(problem.Do).Contains("Basket.Infrastructure/DependencyInjection.cs:5").And.Contains("Catalog.Infrastructure/DependencyInjection.cs:5").And.DoesNotContain("Product");
    }

    [Test]
    public async Task AKeyReadByOneLibrary_OrBySharedCodeThroughASectionAbove_IsOneValueFirst()
    {
        // eShop: EventBus:SubscriptionClientName, read by EventBusRabbitMQ alone — "Give each library
        // that reads it a key of its own" was no help; OpenApi:Auth:AppName, read by AddDefaultOpenApi through
        // GetSection("OpenApi") — "no line of the solution's code names" it, a key of each module's own first.
        static string Referencing(params string[] libraries) => "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <ItemGroup>\n" + string.Concat(libraries.Select(library => $"    <ProjectReference Include=\"../{library}/{library}.csproj\" />\n")) + "  </ItemGroup>\n</Project>\n";
        static string Settings(string name) => "{\n  \"EventBus\": { \"SubscriptionClientName\": \"" + name + "\" },\n  \"OpenApi\": { \"Auth\": { \"AppName\": \"" + name + " UI\" } }\n}\n";
        using var fixture = new Fixture(
            ("EventBus/EventBus.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />\n"),
            ("EventBus/Bus.cs", "namespace EventBus;\n\npublic static class Bus\n{\n    public static string Name(IConfiguration configuration) => configuration[\"EventBus:SubscriptionClientName\"]!;\n}\n"),
            ("Defaults/Defaults.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />\n"),
            ("Defaults/OpenApi.cs", "namespace Defaults;\n\npublic static class OpenApi\n{\n    public static IConfigurationSection Section(IConfiguration configuration) => configuration.GetSection(\"OpenApi\");\n}\n"),
            ("Ordering/Ordering.csproj", Referencing("EventBus", "Defaults")),
            ("Ordering/appsettings.json", Settings("Ordering")),
            ("Webhooks/Webhooks.csproj", Referencing("EventBus", "Defaults")),
            ("Webhooks/appsettings.json", Settings("Webhooks")),
            ("Catalog/Catalog.csproj", Referencing("Defaults")),
            ("Catalog/appsettings.json", "{\n  \"OpenApi\": { \"Auth\": { \"AppName\": \"Catalog UI\" } }\n}\n"));

        var (held, _, report) = Run(fixture, joiner => joiner.Settings(fixture["Host/Host.csproj"], [Module("Ordering"), Module("Webhooks"), Module("Catalog")]));

        await Assert.That(held).IsFalse();
        var bus = report.Problems.Single(problem => problem.Message.StartsWith("EventBus:SubscriptionClientName", StringComparison.Ordinal));
        await Assert.That(bus.Do).StartsWith("Give EventBus:SubscriptionClientName one value: run join again with --setting EventBus:SubscriptionClientName=<value> — ").And.Contains("EventBus/Bus.cs:5");
        var openApi = report.Problems.Single(problem => problem.Message.StartsWith("OpenApi:Auth:AppName", StringComparison.Ordinal));
        await Assert.That(openApi.Do).Contains("Defaults/OpenApi.cs:5").And.DoesNotContain("no line of the solution's code names");
    }

    [Test]
    public async Task AKeyOfASectionBoundToOptions_ItsDoNamesThePropertyItsReaders_AndHowAModuleGetsItsOwn()
    {
        // ms-sample: "read that key where the module reads this one (Module.cs:32)" named
        // Configure<RabbitMqConfiguration>(GetSection("RabbitMq")) — not the property, nor how to read a key of its own.
        static string ModuleCode(string name) => $"namespace {name};\n\ninternal sealed class Module\n{{\n    void Add(IServiceCollection services, IConfiguration configuration) => services.Configure<RabbitMqConfiguration>(configuration.GetSection(\"RabbitMq\"));\n}}\n";
        static string Consumer(string name) => $"namespace {name};\n\nclass Consumer(IOptions<RabbitMqConfiguration> options)\n{{\n    string Queue => options.Value.QueueName_Update;\n}}\n";
        using var fixture = new Fixture(
            ("Basket/Basket.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Basket/Module.cs", ModuleCode("Basket")),
            ("Basket/Consumer.cs", Consumer("Basket")),
            ("Basket/appsettings.json", "{\n  \"RabbitMq\": { \"QueueName_Update\": \"Basket_Update\" }\n}\n"),
            ("Order/Order.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Order/Module.cs", ModuleCode("Order")),
            ("Order/Consumer.cs", Consumer("Order")),
            ("Order/appsettings.json", "{\n  \"RabbitMq\": { \"QueueName_Update\": \"Order_Update\" }\n}\n"));

        var (held, _, report) = Run(fixture, joiner => joiner.Settings(fixture["Host/Host.csproj"], [Module("Basket"), Module("Order")]));

        await Assert.That(held).IsFalse();
        await Assert.That(report.Problems.Single().Do).StartsWith("Make each module read the value of ").And.Contains("Basket/").And.Contains("Order/");
    }

    [Test]
    public async Task AStatementOfTheContentRoot_ItsDoNamesTheModulesClass()
    {
        // eShop: "typeof(<the module's class>)" — convert's content-root marker names global::Catalog.API.Module.
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Catalog/Catalog.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Catalog/Module.cs", "using FusionModules;\n\nnamespace Catalog.API;\n\ninternal sealed class Module : ModuleBase\n{\n}\n"),
            ("Catalog/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar pictures = Path.Combine(builder.Environment.ContentRootPath, \"Pics\");\nvar app = builder.Build();\napp.Run();\n"));

        var (held, _, report) = Run(fixture, step => step.Programs(fixture["Host/Host.csproj"], [Module("Catalog")]));

        await Assert.That(held).IsFalse();
        await Assert.That(report.Problems.Single(problem => problem.Code == "content-root").Do).Contains("find the service's files from its module's own assembly folder");
    }

    [Test]
    public async Task OneKeyWithTwoValues_IsAProblemAtEveryPlace_LoggingIsTheHosts_TheRestIsMerged()
    {
        using var fixture = new Fixture(
            ("Host/appsettings.json", "{\n  \"Logging\": { \"LogLevel\": { \"Default\": \"Information\" } }\n}\n"),
            ("Basket/appsettings.json", "{\n  \"Logging\": { \"LogLevel\": { \"Default\": \"Warning\" } },\n  \"ConnectionStrings\": {\n    \"Db\": \"Host=basket\"\n  },\n  \"Basket\": { \"Ttl\": 5 }\n}\n"),
            ("Ordering/appsettings.json", "{\n  \"ConnectionStrings\": {\n    \"Db\": \"Host=ordering\"\n  },\n  \"Logging\": { \"Serilog\": { \"ServiceName\": \"ordering\" } }\n}\n"),
            ("Report/appsettings.json", "{\n  \"Logging\": { \"Serilog\": { \"ServiceName\": \"report\" } }\n}\n"));

        var (held, overlay, report) = Run(fixture, joiner => joiner.Settings(fixture["Host/Host.csproj"], [Module("Basket"), Module("Ordering"), Module("Report")]));
        var lines = report.Problems.Select(problem => problem.OneLine).ToList();

        // progcoder: a key of Logging that is no level was "the host's level applies".
        await Assert.That(report.Said()).Contains(note => note.StartsWith("Logging:Serilog:ServiceName: one process has one value, and Ordering's, the first module's, which join writes in the host's settings, applies to every module", StringComparison.Ordinal)).Because(string.Join("\n", report.Said()));

        await Assert.That(held).IsFalse();
        await Assert.That(lines).Contains(line => line.StartsWith("Basket/appsettings.json(4,1): join settings: ConnectionStrings:Db is 'Host=basket' here", StringComparison.Ordinal) && line.Contains("Ordering/appsettings.json:3", StringComparison.Ordinal));
        await Assert.That(lines).HasSingleItem().Because("one problem a key, every place in it");
        await Assert.That(report.Problems.Single().Do).StartsWith("Make each module read the value of ");
        await Assert.That(report.Said()).Contains(note => note.StartsWith("Logging:LogLevel:Default: the host's level applies", StringComparison.Ordinal));
        await Assert.That(overlay.Text(fixture["Host/appsettings.json"])).IsNull().Because("a file whose keys conflict is not merged");

        // Without the conflict: Basket's keys in the host's file, the host's Logging as it was.
        await File.WriteAllTextAsync(fixture["Ordering/appsettings.json"], "{ \"Ordering\": { \"Retries\": 3 } }\n");
        var (merged, mergedOverlay, _) = Run(fixture, joiner => joiner.Settings(fixture["Host/Host.csproj"], [Module("Basket"), Module("Ordering")]));
        var host = mergedOverlay.Text(fixture["Host/appsettings.json"])!;

        await Assert.That(merged).IsTrue();
        await Assert.That(host).Contains("\"Db\": \"Host=basket\"").And.Contains("\"Ttl\": 5").And.Contains("\"Retries\": 3").And.Contains("\"Default\": \"Information\"");
    }

    [Test]
    public async Task AFileJoinWritesThatGitIgnores_IsALine_WithTheRule()
    {
        // run-aspnetcore's .gitignore: **/Properties/launchSettings.json — the host's modules gone from every clone.
        using var fixture = new Fixture((".gitignore", "**/Properties/launchSettings.json\n"), ("Host/Program.cs", HostProgram));
        var init = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("git", ["init", "-q", fixture.Root]) { UseShellExecute = false })!;
        await init.WaitForExitAsync();
        var joiner = Joiner.Over(fixture.Root);

        await joiner.IgnoredAsync([fixture["Host/Properties/launchSettings.json"], fixture["Host/Program.cs"]], CancellationToken.None);

        await Assert.That(joiner.Report.Said()).HasSingleItem();
        await Assert.That(joiner.Report.Said()[0]).StartsWith("Host/Properties/launchSettings.json: git ignores it (").And.Contains("**/Properties/launchSettings.json").And.Contains("git add -f");
    }

    [Test]
    public async Task AGrpcModule_UnderAHostWithAnHttpsEndpoint_IsAProblemOfItsPlainHttpClientsOnly()
    {
        // eShop's WebApp has an https endpoint, which serves HTTP/2 by TLS. Its client called http://basket-api;
        // made https://basket-api, join still asked for "an endpoint that serves the modules' gRPC over HTTP/2" — Basket's
        // Protocols Http2 in its settings —, and the owner took Basket's Kestrel section out by hand.
        using var fixture = new Fixture(
            ("Host/appsettings.json", "{\n  \"AllowedHosts\": \"*\"\n}\n"),
            ("Host/Properties/launchSettings.json", "{\n  \"profiles\": {\n    \"https\": { \"commandName\": \"Project\", \"applicationUrl\": \"https://localhost:7298;http://localhost:5045\" }\n  }\n}\n"),
            ("Host/Extensions.cs", "public static class Extensions\n{\n    public static void AddClients(this IServiceCollection services)\n    {\n        services.AddGrpcClient<Basket.BasketClient>(o => o.Address = new(\"http://basket-api\"));\n    }\n}\n"),
            ("Basket/appsettings.json", "{\n  \"Kestrel\": { \"EndpointDefaults\": { \"Protocols\": \"Http2\" } }\n}\n"));

        var joiner = Joiner.Over(fixture.Root);
        var (held, _, _) = Run(fixture, step => { joiner = step; return step.Settings(fixture["Host/Host.csproj"], [(new HostInfo { Service = "basket-api", Project = "Basket/Basket.csproj" }, new ProjectInfo { Path = "Basket/Basket.csproj", Name = "Basket" })]); });

        await Assert.That(held).IsFalse();
        var problem = joiner.Report.Problems.Single();
        await Assert.That($"{problem.Stage} {problem.Code} {problem.File}:{problem.Line}").IsEqualTo("settings grpc-endpoint Host/Extensions.cs:5");
        await Assert.That(problem.Do).IsEqualTo("Make the client at Host/Extensions.cs:5 call https://basket-api; then run join again.");

        // eShop's WebApp starts by http alone too, for its browser tests: https://basket-api failed there.
        var launch = await File.ReadAllTextAsync(fixture["Host/Properties/launchSettings.json"]);
        await File.WriteAllTextAsync(fixture["Host/Properties/launchSettings.json"], launch.Replace("\"profiles\": {", "\"profiles\": {\n    \"http\": { \"commandName\": \"Project\", \"applicationUrl\": \"http://localhost:5045\" },", StringComparison.Ordinal));
        var (_, _, both) = Run(fixture, step => step.Settings(fixture["Host/Host.csproj"], [(new HostInfo { Service = "basket-api", Project = "Basket/Basket.csproj" }, new ProjectInfo { Path = "Basket/Basket.csproj", Name = "Basket" })]));
        await Assert.That(both.Problems.Single().Do).EndsWith("then run join again. Started without https, as a profile of Host/Properties/launchSettings.json does, the host has no HTTP/2 endpoint, and the call fails: what works in both is calling the module in the process");

        // By https: the host's https endpoint serves it — a line, no problem, the module's Protocols not taken as before.
        await File.WriteAllTextAsync(fixture["Host/Extensions.cs"], "public static class Extensions\n{\n    public static void AddClients(this IServiceCollection services)\n    {\n        services.AddGrpcClient<Basket.BasketClient>(o => o.Address = new(\"https://basket-api\"));\n    }\n}\n");
        var https = Joiner.Over(fixture.Root);
        var (served, _, report) = Run(fixture, step => { https = step; return step.Settings(fixture["Host/Host.csproj"], [(new HostInfo { Service = "basket-api", Project = "Basket/Basket.csproj" }, new ProjectInfo { Path = "Basket/Basket.csproj", Name = "Basket" })]); });
        await Assert.That(served).IsTrue().Because(string.Join("\n", report.Problems.Select(item => item.OneLine)));
        await Assert.That(report.Said()).Contains(note => note.StartsWith("basket-api served gRPC over HTTP/2 without TLS; the host serves it at its https endpoint", StringComparison.Ordinal));
    }

    [Test]
    [Arguments("https+http://basket-api")]
    [Arguments("http+https://basket-api")]
    public async Task AGrpcClientAtAnAddressOfTwoSchemes_IsAProblem_ThatNamesTheAddress(string address)
    {
        // The pilot on eShop: join said "call basket-api by https", and a local model wrote https+http://basket-api, which an
        // HttpClient takes. join exited 0, and every page of the storefront was a 500: "No address resolver configured for the
        // scheme 'https+http'".
        using var fixture = new Fixture(
            ("Host/appsettings.json", "{\n  \"AllowedHosts\": \"*\"\n}\n"),
            ("Host/Properties/launchSettings.json", "{\n  \"profiles\": {\n    \"https\": { \"commandName\": \"Project\", \"applicationUrl\": \"https://localhost:7298;http://localhost:5045\" }\n  }\n}\n"),
            ("Host/Extensions.cs", $"public static class Extensions\n{{\n    public static void AddClients(this IServiceCollection services)\n    {{\n        services.AddGrpcClient<Basket.BasketClient>(o =>\n        {{\n            o.Address = new(\"{address}\");\n        }});\n        services.AddHttpClient<BasketPages>(o => o.BaseAddress = new(\"{address}\"));\n    }}\n}}\n"));

        // Whether the module is joined now or was before: its name is all that is read.
        var (held, _, report) = Run(fixture, joiner => joiner.GrpcAddressesResolve(fixture["Host/Host.csproj"], [(new HostInfo { Service = "basket-api", Project = "Basket/Basket.csproj" }, new ProjectInfo { Path = "Basket/Basket.csproj", Name = "Basket" })]));

        await Assert.That(held).IsFalse();
        var problem = report.Problems.Single();
        await Assert.That($"{problem.Stage} {problem.Code} {problem.File}:{problem.Line}").IsEqualTo("settings grpc-endpoint Host/Extensions.cs:7").Because("the HttpClient below may have both");
        await Assert.That(problem.Message).Contains("No address resolver configured for the scheme");
        await Assert.That(problem.Do).IsEqualTo("Make the client at Host/Extensions.cs:7 call https://basket-api; then run join again.");

        await File.WriteAllTextAsync(fixture["Host/Extensions.cs"], (await File.ReadAllTextAsync(fixture["Host/Extensions.cs"])).Replace($"o.Address = new(\"{address}", "o.Address = new(\"https://basket-api", StringComparison.Ordinal));
        var (one, _, _) = Run(fixture, joiner => joiner.GrpcAddressesResolve(fixture["Host/Host.csproj"], [(new HostInfo { Service = "basket-api", Project = "Basket/Basket.csproj" }, new ProjectInfo { Path = "Basket/Basket.csproj", Name = "Basket" })]));
        await Assert.That(one).IsTrue();
    }

    [Test]
    public async Task AModulesKestrelSection_StaysOutOfTheHostsSettings_InALine_AndAGrpcModuleWithoutTheHostsHttp2_IsAProblem()
    {
        // run-aspnetcore's Discount.Grpc: Kestrel:EndpointDefaults:Protocols Http2 would make the whole host HTTP/2 only.
        // progcoder: five gRPC modules, ten such lines, no Do, the host without Http2 — exit 0. eShop's basket-api
        // over http://basket-api: the marker never reached the JSON file, a line and exit 0 again (Р2: a problem).
        using var fixture = new Fixture(
            ("Host/appsettings.json", "{\n  \"AllowedHosts\": \"*\"\n}\n"),
            ("Discount/appsettings.json", "{\n  \"ConnectionStrings\": { \"Database\": \"Data Source=discountdb\" },\n  \"Kestrel\": { \"EndpointDefaults\": { \"Protocols\": \"Http2\" } }\n}\n"),
            ("Basket/appsettings.json", "{\n  \"GrpcSettings\": {\n    \"DiscountUrl\": \"https://localhost:5052\"\n  }\n}\n"));

        var joiner = Joiner.Over(fixture.Root);
        var (held, overlay, report) = Run(fixture, step => { joiner = step; return step.Settings(fixture["Host/Host.csproj"], [Module("Discount"), Module("Basket")]); });
        var host = overlay.Text(fixture["Host/appsettings.json"])!;

        await Assert.That(held).IsFalse();
        await Assert.That(host).Contains("discountdb").And.DoesNotContain("Kestrel").And.DoesNotContain("Http2");
        await Assert.That(report.Said()).Contains(note => note.StartsWith("Discount/appsettings.json: Kestrel:EndpointDefaults:Protocols 'Http2' — Discount's, not taken", StringComparison.Ordinal));
        await Assert.That(joiner.LeftOut).IsEmpty();
        var problem = joiner.Report.Problems.Single();
        await Assert.That($"{problem.Stage} {problem.File}:{problem.Line}").IsEqualTo("settings Discount/appsettings.json:3");
        await Assert.That(problem.Message).Contains("Basket/appsettings.json:3 GrpcSettings:DiscountUrl https://localhost:5052");
        await Assert.That(problem.Do).IsEqualTo("Give the host an endpoint that serves the modules' gRPC over HTTP/2, and point the clients' addresses at it; then run join again.");

        // Under an AppHost (eShop): Aspire makes an endpoint of each Kestrel:Endpoints entry,
        // and join's edit points the gRPC service's name at the Http2 one — the Do says so, by its name.
        await File.WriteAllTextAsync(fixture["AppHost.csproj"], "<Project Sdk=\"Aspire.AppHost.Sdk/9.0.0\" />\n");
        var underAppHost = Joiner.Over(fixture.Root);
        Run(fixture, step => { underAppHost = step; return step.Settings(fixture["Host/Host.csproj"], [Module("Discount"), Module("Basket")]); });
        await Assert.That(underAppHost.Report.Problems.Single().Do).DoesNotContain("AppHost");

        // The host with an endpoint of Http2 (eShop's WebApp, by its owner): nothing to do, and under an
        // AppHost the module's name answers at it — by its entry's name, two http entries; "http", one.
        using var served = new Fixture(
            ("Host/appsettings.json", "{\n  \"Kestrel\": { \"Endpoints\": { \"Http\": { \"Url\": \"http://localhost:5045\" }, \"Grpc\": { \"Url\": \"http://localhost:5081\", \"Protocols\": \"Http2\" } } }\n}\n"),
            ("Discount/appsettings.json", "{\n  \"Kestrel\": { \"EndpointDefaults\": { \"Protocols\": \"Http2\" } }\n}\n"));
        var servedJoiner = Joiner.Over(served.Root);
        var (servedHeld, _, _) = Run(served, step => { servedJoiner = step; return step.Settings(served["Host/Host.csproj"], [Module("Discount")]); });
        await Assert.That(servedHeld).IsTrue();
        await Assert.That(servedJoiner.GrpcEndpointOf["Discount"]).IsEqualTo("Grpc");
    }

    [Test]
    public async Task AGrpcModule_AHostJoinMakes_GetsItsHttp2EndpointFromJoin_AtTheServicesOwnAddress_NotAProblem()
    {
        // run-aspnetcore, progcoder: the Do put Kestrel:Endpoints in the new host's appsettings.json —
        // not there on exit 2, and a directory of it alone was "holds files and no project", exit 4.
        using var fixture = new Fixture(
            ("Discount/appsettings.json", "{\n  \"Kestrel\": { \"EndpointDefaults\": { \"Protocols\": \"Http2\" } }\n}\n"),
            ("Discount/Properties/launchSettings.json", "{ \"profiles\": { \"https\": { \"commandName\": \"Project\", \"applicationUrl\": \"https://localhost:7052;http://localhost:6062\" } } }\n"),
            ("Basket/appsettings.json", "{\n  \"GrpcSettings\": {\n    \"DiscountUrl\": \"http://localhost:6062\"\n  }\n}\n"));

        var (held, overlay, report) = Run(fixture, step => { step.HostMade = true; return step.Settings(fixture["Host/Host.csproj"], [Module("Discount"), Module("Basket")]); });
        var host = System.Text.Json.Nodes.JsonNode.Parse(overlay.Text(fixture["Host/appsettings.json"])!)!;

        await Assert.That(held).IsTrue();
        await Assert.That(report.Problems).IsEmpty();
        await Assert.That((string?)host["Kestrel"]!["Endpoints"]!["http"]!["Url"]).IsEqualTo("http://localhost:5080");
        await Assert.That((string?)host["Kestrel"]!["Endpoints"]!["grpc"]!["Url"]).IsEqualTo("http://localhost:6062");
        await Assert.That((string?)host["Kestrel"]!["Endpoints"]!["grpc"]!["Protocols"]).IsEqualTo("Http2");
        await Assert.That(report.Said()).Contains(note => note.StartsWith("Host/appsettings.json: Kestrel:Endpoints made by join", StringComparison.Ordinal) &&
                                                          note.Contains("Discount at http://localhost:6062 (its launch profile's", StringComparison.Ordinal) &&
                                                          note.Contains("The clients' addresses: Host/appsettings.json:", StringComparison.Ordinal) &&
                                                          note.Contains(" GrpcSettings:DiscountUrl http://localhost:6062", StringComparison.Ordinal));
    }

    [Test]
    public async Task AModulesSqliteAtARelativePath_IsALine_ASqlServersIsNot()
    {
        // run-aspnetcore: Discount's `Data Source=discountdb` opened src/ModulesHost/discountdb in the host, beside
        // the service's own database in git with its seeded coupons — silent.
        using var fixture = new Fixture(
            ("Discount/Discount.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <ItemGroup>\n    <PackageReference Include=\"Microsoft.EntityFrameworkCore.Sqlite\" />\n  </ItemGroup>\n</Project>\n"),
            ("Discount/appsettings.json", "{\n  \"ConnectionStrings\": {\n    \"Database\": \"Data Source=discountdb\"\n  }\n}\n"),
            ("Discount/discountdb", "sqlite"),
            ("Ordering/Ordering.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <ItemGroup>\n    <PackageReference Include=\"Microsoft.EntityFrameworkCore.Sqlite\" />\n  </ItemGroup>\n</Project>\n"),
            ("Ordering/appsettings.json", "{\n  \"ConnectionStrings\": {\n    \"Orders\": \"Data Source=localhost;Initial Catalog=Orders;Integrated Security=true\",\n    \"Cache\": \"Data Source=:memory:\"\n  }\n}\n"));

        var (_, _, report) = Run(fixture, step => step.Settings(fixture["Host/Host.csproj"], [Module("Discount"), Module("Ordering")]));

        var lines = report.Said().Where(note => note.Contains("is SQLite at a relative path", StringComparison.Ordinal)).ToList();
        await Assert.That(lines).Count().IsEqualTo(1).Because(string.Join("\n", report.Said()));
        await Assert.That(lines[0]).StartsWith("Discount/appsettings.json:3: ConnectionStrings:Database of Discount is SQLite at a relative path, 'discountdb' — opened from the process's current directory, in the host Host's")
            .And.Contains("the service's own database, Discount/discountdb, is not the one the host opens");
    }

    [Test]
    public async Task AModuleThatMapsGrpc_ItsHttp2OfItsCodeOrTheAppHost_IsAGrpcEndpointProblem_OrTheNewHostsEndpoint()
    {
        // arcade: auth's HTTP/2 came of the AppHost (WithArcadeEndpoints: Http1AndHttp2 and a
        // "grpc" endpoint), not of its settings — join wrote the new host no Http2 endpoint and said nothing.
        using var fixture = new Fixture(
            ("Auth/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddGrpc();\nvar app = builder.Build();\napp.MapGrpcService<AuthService>();\napp.Run();\n"),
            ("Auth/appsettings.json", "{\n  \"Jwt\": { \"Issuer\": \"auth\" }\n}\n"),
            ("Auth/Properties/launchSettings.json", "{ \"profiles\": { \"http\": { \"commandName\": \"Project\", \"applicationUrl\": \"http://localhost:6070\" } } }\n"),
            ("Admin/appsettings.json", "{\n  \"Admin\": { \"Title\": \"a\" }\n}\n"));

        var existing = Joiner.Over(fixture.Root);
        var (held, _, _) = Run(fixture, step => { existing = step; return step.Settings(fixture["Host/Host.csproj"], [Module("Auth"), Module("Admin")]); });
        await Assert.That(held).IsFalse();
        var problem = existing.Report.Problems.Single();
        await Assert.That($"{problem.Stage} {problem.Code} {problem.File}:{problem.Line}").IsEqualTo("settings grpc-endpoint Auth/Program.cs:4");
        await Assert.That(problem.Message).Contains("gRPC services mapped with HTTP/2 set by their code or the AppHost");
        await Assert.That(problem.Do).IsEqualTo("Give the host an endpoint that serves the modules' gRPC over HTTP/2, and point the clients' addresses at it; then run join again.");

        // eShop: a host whose launch profile serves https too, a module of Kestrel Protocols Http2 (basket-api's).
        // 0.12: its https endpoint serves HTTP/2 by TLS — no client here calls by http: a line, no problem.
        var authSettings = await File.ReadAllTextAsync(fixture["Auth/appsettings.json"]);
        await File.WriteAllTextAsync(fixture["Auth/appsettings.json"], "{\n  \"Kestrel\": { \"EndpointDefaults\": { \"Protocols\": \"Http2\" } }\n}\n");
        fixture.Write("Host/Properties/launchSettings.json", "{ \"profiles\": { \"https\": { \"commandName\": \"Project\", \"applicationUrl\": \"https://localhost:7298;http://localhost:5045\" } } }\n");
        var https = Joiner.Over(fixture.Root);
        Run(fixture, step => { https = step; return step.Settings(fixture["Host/Host.csproj"], [Module("Auth"), Module("Admin")]); });
        await Assert.That(https.Report.Problems).IsEmpty();
        await Assert.That(https.Report.Said()).Contains(note => note.Contains("the host serves it at its https endpoint", StringComparison.Ordinal));
        // The pilot on eShop: the mobile application called the basket at its own address, and there was none any more. join cannot see such a client.
        await Assert.That(https.Report.Said()).Contains(note => note.Contains("A client outside this solution (a mobile application) that called Auth at http://localhost:6070 finds nothing there", StringComparison.Ordinal)).Because(string.Join("\n", https.Report.Said()));
        File.Delete(fixture["Host/Properties/launchSettings.json"]);
        await File.WriteAllTextAsync(fixture["Auth/appsettings.json"], authSettings);

        // A host join makes: its Http2 endpoint, at the module's own address.
        var (madeHeld, overlay, report) = Run(fixture, step => { step.HostMade = true; return step.Settings(fixture["Host/Host.csproj"], [Module("Auth"), Module("Admin")]); });
        var host = System.Text.Json.Nodes.JsonNode.Parse(overlay.Text(fixture["Host/appsettings.json"])!)!;
        await Assert.That(madeHeld).IsTrue();
        await Assert.That(report.Problems).IsEmpty();
        await Assert.That((string?)host["Kestrel"]!["Endpoints"]!["grpc"]!["Url"]).IsEqualTo("http://localhost:6070");
        await Assert.That((string?)host["Kestrel"]!["Endpoints"]!["grpc"]!["Protocols"]).IsEqualTo("Http2");
    }

    [Test]
    public async Task AStartThatThrows_AfterSettingsProblems_SaysTheCopyWasProbedWithoutThem()
    {
        // ms-sample, eShop: with two settings problems the copy was probed without the host's
        // appsettings.json — AddPolicy(null) threw, "make that line work" led into %TEMP%; it passed once the
        // settings were done.
        using var fixture = new Fixture(("Host/Program.cs", HostProgram));
        var joiner = Joiner.Over(fixture.Root);
        joiner.Report.Problems.Add(new Problem("settings", "Basket/appsettings.json", 3, null, "settings", "Identity:Audience differs", "Give it a key of its own, then run join again."));
        joiner.StartProblems(new FusionModules.Tool.Probe.ProbeError { Stage = "startup", Message = "Value cannot be null. (Parameter 'name')" }, fixture.Root, fixture["Host/Host.csproj"]);

        var start = joiner.Report.Problems.Single(problem => problem.Stage == "start");
        await Assert.That(start.Message).EndsWith("the copy was probed without the settings the settings problems hold back, so this may be their consequence");
        await Assert.That(start.Do).StartsWith("After the settings problems: Make the joined host start (join's copy of it: ");

        // Without a settings problem: as before.
        using var alone = new Fixture(("Host/Program.cs", HostProgram));
        var aloneJoiner = Joiner.Over(alone.Root);
        aloneJoiner.StartProblems(new FusionModules.Tool.Probe.ProbeError { Stage = "startup", Message = "Value cannot be null. (Parameter 'name')" }, alone.Root, alone["Host/Host.csproj"]);
        await Assert.That(aloneJoiner.Report.Problems.Single().Do).StartsWith("Make the joined host start (join's copy of it: ");
    }

    [Test]
    public async Task AStartThatThrowsInALambdaOfTheHostsProgram_IsAProblemAtTheStatementJoinMovedThere()
    {
        // ms-sample: "<<Main>$>b__4" threw — the AddPolicy of OrderService/Program.cs:37 in the host's
        // program —, and the problem stood at UseModuleRouting of the host's Program.cs, a file the tree has not.
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Order/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddCors();\nbuilder.Services.AddAuthorization(options => options.AddPolicy(null!, policy => policy.RequireAuthenticatedUser()));\nvar app = builder.Build();\napp.Run();\n"));
        var joiner = Joiner.Over(fixture.Root);
        var (_, overlay, _) = Run(fixture, step => { joiner = step; return step.Programs(fixture["Host/Host.csproj"], [Module("Order")]); });

        // The copy join probes: the host's program as join wrote it.
        using var copy = new Fixture(("Host/Program.cs", overlay.Text(fixture["Host/Program.cs"])!));
        var program = overlay.Text(fixture["Host/Program.cs"])!.ReplaceLineEndings("\n").Split('\n');
        var lambdas = ((Microsoft.CodeAnalysis.CSharp.Syntax.CompilationUnitSyntax)await Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(string.Join("\n", program)).GetRootAsync()).Members
            .OfType<Microsoft.CodeAnalysis.CSharp.Syntax.GlobalStatementSyntax>()
            .SelectMany(statement => statement.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.AnonymousFunctionExpressionSyntax>()).ToList();
        var ordinal = lambdas.FindIndex(lambda => lambda.ToString().StartsWith("options => options.AddPolicy", StringComparison.Ordinal));
        await Assert.That(ordinal).IsGreaterThanOrEqualTo(0);

        joiner.StartProblems(new FusionModules.Tool.Probe.ProbeError { Stage = "startup", Message = "Value cannot be null. (Parameter 'name')", Detail = $"   at Program.<>c__DisplayClass0_0.<<Main>$>b__{ordinal}(AuthorizationOptions options)" }, copy.Root, fixture["Host/Host.csproj"]);

        var start = joiner.Report.Problems.Single(problem => problem.Stage == "start");
        await Assert.That($"{start.File}:{start.Line}").IsEqualTo("Order/Program.cs:3");
        await Assert.That(start.Message).Contains("in a lambda of this statement, which join moved into the host's program");
    }

    [Test]
    public async Task WhatALibraryOfTwoServicesRegisters_CollidingOnceJoined_IsKeyedByTheLibrary_NotByTheModule()
    {
        // progcoder: discount-api's and discount-grpc's programs call Discount.Infrastructure's
        // AddInfrastructure, one factory of IMongoClient, and report-api's Report.Infrastructure another. The library's code does not
        // know which module calls it: "keyed by the module (AddKeyed…("discount-api"))" is no edit there.
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Discount/Discount.Api/Discount.Api.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <ItemGroup>\n    <ProjectReference Include=\"../Discount.Infrastructure/Discount.Infrastructure.csproj\" />\n  </ItemGroup>\n</Project>\n"),
            ("Discount/Discount.Grpc/Discount.Grpc.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <ItemGroup>\n    <ProjectReference Include=\"../Discount.Infrastructure/Discount.Infrastructure.csproj\" />\n  </ItemGroup>\n</Project>\n"),
            ("Discount/Discount.Infrastructure/Discount.Infrastructure.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />\n"),
            ("Discount/Discount.Infrastructure/DependencyInjection.cs", "namespace Discount.Infrastructure;\n\npublic static class DependencyInjection\n{\n    public static IServiceCollection AddInfrastructure(this IServiceCollection services, string connectionString)\n    {\n        services.AddSingleton<IMongoClient>(_ => new MongoClient(connectionString));\n        return services;\n    }\n}\n"),
            ("Report/Report.Api/Report.Api.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <ItemGroup>\n    <ProjectReference Include=\"../Report.Infrastructure/Report.Infrastructure.csproj\" />\n  </ItemGroup>\n</Project>\n"),
            ("Report/Report.Infrastructure/Report.Infrastructure.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />\n"),
            ("Report/Report.Infrastructure/DependencyInjection.cs", "namespace Report.Infrastructure;\n\npublic static class DependencyInjection\n{\n    public static IServiceCollection AddInfrastructure(this IServiceCollection services, string connectionString)\n    {\n        services.AddSingleton<IMongoClient>(_ => new MongoClient(connectionString));\n        return services;\n    }\n}\n"));
        static (HostInfo, ProjectInfo) Service(string name, string project, string library) =>
            (new HostInfo
            {
                Service = name,
                Project = project,
                Runtime = new ProbeOutput
                {
                    Modules = [new ProbeModule()],
                    Services = [new ProbeService { ServiceType = "MongoDB.Driver.IMongoClient", ServiceAssembly = "MongoDB.Driver", Lifetime = "Singleton", Implementation = "factory", Factory = $"{library}.DependencyInjection.<AddInfrastructure>b__0_0", Assembly = library }],
                },
            }, new ProjectInfo { Path = project, Name = Path.GetFileNameWithoutExtension(project), AssemblyName = Path.GetFileNameWithoutExtension(project) });
        var after = new InventoryDocument
        {
            Root = fixture.Root,
            Projects = [.. new[] { "Discount.Api", "Discount.Grpc", "Discount.Infrastructure", "Report.Api", "Report.Infrastructure" }.Select(name => new ProjectInfo { Path = $"{name}/{name}.csproj", Name = name, AssemblyName = name })],
        };
        var joiner = Joiner.Over(fixture.Root);

        await Assert.That(joiner.ProgramCollisions([Service("discount-api", "Discount/Discount.Api/Discount.Api.csproj", "Discount.Infrastructure"), Service("discount-grpc", "Discount/Discount.Grpc/Discount.Grpc.csproj", "Discount.Infrastructure"), Service("report-api", "Report/Report.Api/Report.Api.csproj", "Report.Infrastructure")], after, fixture["Host/Host.csproj"])).IsFalse();

        var problems = joiner.Report.Problems;
        await Assert.That(problems.Select(problem => $"{problem.File}:{problem.Line}").Distinct(StringComparer.Ordinal)).IsEquivalentTo(["Discount/Discount.Infrastructure/DependencyInjection.cs:7", "Report/Report.Infrastructure/DependencyInjection.cs:7"]);
        await Assert.That(problems.Single(problem => problem.File!.StartsWith("Report", StringComparison.Ordinal)).Do).StartsWith("Make each module resolve its own");
        await Assert.That(problems[0].Do).StartsWith("Make Discount.Infrastructure's code resolve its own").And.Contains("discount-api and discount-grpc");
        // One line of a library two services call is one problem, which names both, and the third service it differs from.
        await Assert.That(problems.Count).IsEqualTo(2);
        await Assert.That(problems[0].Message).Contains("is registered here for 2 services, for each its own").And.Contains("discount-api: ").And.Contains("; discount-grpc: ").And.Contains(", and otherwise by report-api: ");
    }

    [Test]
    public async Task ALongValue_IsShownFromWhereTheTwoDiffer()
    {
        var start = "x => { x.AddInbox(storage => storage.UseEntityFrameworkCore<";
        var end = ">(), transport => transport.UseKafka(settings => settings.BootstrapServers = servers)); }";

        var (one, other) = Joiner.FromTheDifference(start + "Orders" + end, start + "Loans" + end);

        await Assert.That(one).StartsWith("…").And.Contains("<Orders>").And.EndsWith("…");
        await Assert.That(other).Contains("<Loans>");
        await Assert.That(one.Length).IsLessThan(90);
        await Assert.That(Joiner.FromTheDifference("80", "8080")).IsEqualTo(("80", "8080"));
    }

    [Test]
    public async Task TwoGrpcClientsOfOneTypeName_AreAProblemAtEachUnnamedCall_AllAtOnce()
    {
        // progcoder: "already has a registered client with the name 'CatalogGrpcClient'" named the first
        // frame's line; nine more AddGrpcClient of the same names, in five libraries, came one run at a time.
        static string Clients(string body) => "public static class GrpcClientExtension\n{\n    public static IServiceCollection AddGrpcClients(this IServiceCollection services)\n    {\n" + body + "        return services;\n    }\n}\n";
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Basket.Infrastructure/Basket.Infrastructure.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />\n"),
            ("Basket.Infrastructure/GrpcClientExtension.cs", Clients("        services.AddGrpcClient<Catalog.Grpc.CatalogGrpc.CatalogGrpcClient>(o => { });\n        services.AddGrpcClient<DiscountGrpc.DiscountGrpcClient>(o => { });\n")),
            ("Order.Infrastructure/GrpcClientExtension.cs", Clients("        services.AddGrpcClient<CatalogGrpc.CatalogGrpcClient>(o => { });\n        services.AddGrpcClient<DiscountGrpc.DiscountGrpcClient>(\"Order.Discount\", o => { });\n")),
            ("Report.Infrastructure/GrpcClientExtension.cs", Clients("        services.AddGrpcClient<DiscountGrpc.DiscountGrpcClient>(o => { });\n        services.AddGrpcClient<InventoryGrpc.InventoryGrpcClient>(o => { });\n")),
            ("Basket.Tests/Clients.cs", Clients("        services.AddGrpcClient<CatalogGrpc.CatalogGrpcClient>(o => { });\n")));
        var joiner = Joiner.Over(fixture.Root);
        joiner.StartProblems(new FusionModules.Tool.Probe.ProbeError { Stage = "startup", Message = "The gRPC client factory already has a registered client with the name 'CatalogGrpcClient', bound to the type 'Catalog.Grpc.CatalogGrpc+CatalogGrpcClient'." }, fixture.Root, fixture["Host/Host.csproj"]);

        var places = joiner.Report.Problems.Select(problem => $"{problem.Code} {problem.File}:{problem.Line}").ToList();
        await Assert.That(places).IsEquivalentTo([
            "grpc-client-name Basket.Infrastructure/GrpcClientExtension.cs:5", "grpc-client-name Order.Infrastructure/GrpcClientExtension.cs:5",
            "grpc-client-name Basket.Infrastructure/GrpcClientExtension.cs:6", "grpc-client-name Report.Infrastructure/GrpcClientExtension.cs:5"]);
        var problem = joiner.Report.Problems.First();
        await Assert.That(problem.Message).Contains("AddGrpcClient names its client by the type's name, 'CatalogGrpcClient', here and at Order.Infrastructure/GrpcClientExtension.cs:5");
        await Assert.That(problem.Do).IsEqualTo("Give each of these clients a name of its own, here and where the code asks the factory for it; then run join again.");

        // The Discount clients' lines quote their own name, not the exception's 'CatalogGrpcClient'.
        var discount = joiner.Report.Problems.Single(problem => problem.File == "Report.Infrastructure/GrpcClientExtension.cs");
        await Assert.That(discount.Message).Contains("already has a registered client with the name 'DiscountGrpcClient'");
        await Assert.That(discount.Message).Contains("(the start threw at the first such name; this one is the same)");
        await Assert.That(discount.Message).DoesNotContain("'CatalogGrpcClient'");
    }

    [Test]
    public async Task AGrpcClientOfTheHost_AtALocalAddressTheHostServesNot_IsPointedAtItsEndpoint_OrAProblemAtItsKey()
    {
        // run-aspnetcore: the address a line named in Basket's file, edited there, did not come into
        // the host's — the host kept GrpcSettings:DiscountUrl https://localhost:5052, and the line was gone: exit 0.
        // Where the endpoint is known — the host's only Http2 one, or the one named for the
        // module the key names —, join writes it in place; where not, a problem at the key.
        static Fixture Of(string url, string endpoints = "\"grpc\": { \"Url\": \"http://localhost:5081\", \"Protocols\": \"Http2\" }") => new(
            ("Host/appsettings.json", "{\n  \"Kestrel\": { \"Endpoints\": { \"http\": { \"Url\": \"http://localhost:5080\" }, " + endpoints + " } },\n  // the basket's client\n  \"GrpcSettings\": {\n    \"DiscountUrl\": \"" + url + "\"\n  }\n}\n"),
            ("Discount/appsettings.json", "{\n  \"Kestrel\": { \"EndpointDefaults\": { \"Protocols\": \"Http2\" } }\n}\n"),
            ("Basket/appsettings.json", "{\n  \"GrpcSettings\": {\n    \"DiscountUrl\": \"" + url + "\"\n  }\n}\n"));

        using var stale = Of("https://localhost:5052");
        var (held, overlay, report) = Run(stale, step => step.Settings(stale["Host/Host.csproj"], [Module("Discount"), Module("Basket")]));
        await Assert.That(held).IsTrue().Because(string.Join("\n", report.Problems.Select(problem => problem.OneLine)));
        await Assert.That(overlay.Text(stale["Host/appsettings.json"])!).Contains("  // the basket's client\n  \"GrpcSettings\": {\n    \"DiscountUrl\": \"http://localhost:5081\"\n");
        await Assert.That(report.Said()).Contains(note => note.StartsWith("Host/appsettings.json:5: GrpcSettings:DiscountUrl pointed by join at the host's Http2 endpoint grpc (http://localhost:5081) — it was https://localhost:5052", StringComparison.Ordinal));

        // Two Http2 endpoints, one named for the module the key names: that one.
        const string Two = "\"grpc-discount\": { \"Url\": \"http://localhost:5081\", \"Protocols\": \"Http2\" }, \"grpc-ordering\": { \"Url\": \"http://localhost:5082\", \"Protocols\": \"Http2\" }";
        using var named = Of("https://localhost:5052", Two);
        var (namedHeld, namedOverlay, _) = Run(named, step => step.Settings(named["Host/Host.csproj"], [Module("Discount"), Module("Basket")]));
        await Assert.That(namedHeld).IsTrue();
        await Assert.That(namedOverlay.Text(named["Host/appsettings.json"])!).Contains("\"DiscountUrl\": \"http://localhost:5081\"");

        // Two, neither named for it: which, the key does not say — a problem at it, nothing written.
        using var neither = Of("https://localhost:5052", Two.Replace("grpc-discount", "grpc-pricing", StringComparison.Ordinal));
        var (neitherHeld, neitherOverlay, neitherReport) = Run(neither, step => step.Settings(neither["Host/Host.csproj"], [Module("Discount"), Module("Basket")]));
        await Assert.That(neitherHeld).IsFalse();
        var problem = neitherReport.Problems.Single();
        await Assert.That($"{problem.Stage} {problem.File}:{problem.Line}").IsEqualTo("settings Host/appsettings.json:5");
        await Assert.That(problem.Message).Contains("grpc-pricing http://localhost:5081");
        await Assert.That(neitherOverlay.Text(neither["Host/appsettings.json"])).IsNull();

        // At the host's endpoint, or another host's name (a compose service's — the points-at lines'): nothing.
        using var served = Of("http://localhost:5081");
        await Assert.That(Run(served, step => step.Settings(served["Host/Host.csproj"], [Module("Discount"), Module("Basket")])).Held).IsTrue();
        using var compose = Of("http://discount.grpc:8080");
        await Assert.That(Run(compose, step => step.Settings(compose["Host/Host.csproj"], [Module("Discount"), Module("Basket")])).Held).IsTrue();
    }

    [Test]
    public async Task TwoModulesMartenStores_EachWithItsOwnOptions_AreAProblemAtEachCall_TheSameCallIsNot()
    {
        // run-aspnetcore: convert moved Basket's AddMarten (ShoppingCart's identity UserName) into its module,
        // Catalog's stayed in its program and join put it in the host's, last: Basket got Catalog's
        // IDocumentStore, POST /basket 500 InvalidDocumentException — and join said nothing, exit 1.
        using var fixture = new Fixture(
            ("Basket/Basket.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Basket/Module.cs", "internal sealed class Module : ModuleBase\n{\n    public override void ConfigureServices(IHostApplicationBuilder builder)\n    {\n        builder.Services.AddMarten(opts =>\n        {\n            opts.Connection(builder.Configuration.GetConnectionString(\"Database\")!);\n            opts.Schema.For<ShoppingCart>().Identity(x => x.UserName);\n        }).UseLightweightSessions();\n    }\n}\n"),
            ("Basket/BasketRepository.cs", "public sealed class BasketRepository(IDocumentSession session)\n{\n}\n"),
            ("Catalog/Catalog.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Catalog/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddMarten(opts => opts.Connection(builder.Configuration.GetConnectionString(\"Database\")!)).UseLightweightSessions().InitializeMartenWith<CatalogInitialData>();\nvar app = builder.Build();\napp.Run();\n"));
        // As the probe has it (run-aspnetcore): Marten's own registrations — IDocumentStore among
        // them, made by its factory — are a count under "Marten", not in the list; the list has the
        // solution's only (Catalog's IInitialData). A filter on the list skipped both: exit 0, one store.
        static (HostInfo, ProjectInfo) Store(string name) => (new HostInfo
        {
            Service = name,
            Project = $"{name}/{name}.csproj",
            Runtime = new ProbeOutput
            {
                Services = name == "Catalog" ? [new ProbeService { ServiceType = "Marten.Schema.IInitialData", Lifetime = "Singleton", Implementation = "type", Assembly = "Catalog", ServiceAssembly = "Marten" }] : [],
                FrameworkServices = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["Marten"] = 31, ["Microsoft.Extensions.Hosting.Abstractions"] = 4 },
            },
        }, new ProjectInfo { Path = $"{name}/{name}.csproj", Name = name });
        var joiner = Joiner.Over(fixture.Root);

        await Assert.That(joiner.PackageStores([Store("Basket"), Store("Catalog")])).IsFalse();
        await Assert.That(joiner.Report.Problems.Select(problem => $"{problem.Stage} {problem.File}:{problem.Line}")).IsEquivalentTo(["program Basket/Module.cs:5", "program Catalog/Program.cs:2"]);
        await Assert.That(joiner.Report.Problems[0].Message).Contains("one process has one IDocumentStore").And.Contains("Catalog at Catalog/Program.cs:2");
        await Assert.That(joiner.Report.Problems[0].Do).Contains("keep its documents in a store of its own, taken where its sessions are taken (Basket/BasketRepository.cs:1)");

        // run-aspnetcore: Catalog's InitializeMartenWith<T>, and its call in the program, bound for the host's.
        await Assert.That(joiner.Report.Problems[1].Do).StartsWith("Make Catalog's module keep its documents in a store of its own");

        // As join runs it: after the programs moved — Catalog's program deleted in memory, its
        // AddMarten bound for the host's program — the two stores are found all the same.
        using var joined = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Basket/Basket.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Basket/Module.cs", await File.ReadAllTextAsync(fixture["Basket/Module.cs"])),
            ("Catalog/Catalog.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Catalog/Program.cs", await File.ReadAllTextAsync(fixture["Catalog/Program.cs"])));
        var (afterHeld, afterOverlay, afterReport) = Run(joined, step =>
        {
            step.Programs(joined["Host/Host.csproj"], [Store("Basket"), Store("Catalog")]);
            return step.PackageStores([Store("Basket"), Store("Catalog")]);
        });
        await Assert.That(afterOverlay.Text(joined["Catalog/Program.cs"])).IsNull();
        await Assert.That(afterHeld).IsFalse();
        await Assert.That(afterReport.Problems.Where(problem => problem.Code == "package-store").Select(problem => $"{problem.File}:{problem.Line}")).IsEquivalentTo(["Basket/Module.cs:5", "Catalog/Program.cs:2"]);

        // One module's store: nothing.
        var single = Joiner.Over(fixture.Root);
        await Assert.That(single.PackageStores([Store("Catalog")])).IsTrue();

        // A service the probe read with nothing of Marten's does not register a store, whatever its code says.
        var (basket, basketProject) = Store("Basket");
        basket.Runtime!.FrameworkServices!.Remove("Marten");
        var without = Joiner.Over(fixture.Root);
        await Assert.That(without.PackageStores([(basket, basketProject), Store("Catalog")])).IsTrue();

        // run-aspnetcore: Catalog's InitializeMartenWith<T>() a statement of its own, under IsDevelopment() —
        // the Do named none of it, and done as said the catalog was seeded into a default store no longer there.
        using var apart = new Fixture(
            ("Basket/Basket.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Basket/Module.cs", await File.ReadAllTextAsync(fixture["Basket/Module.cs"])),
            ("Catalog/Catalog.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Catalog/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddMarten(opts => opts.Connection(builder.Configuration.GetConnectionString(\"Database\")!)).UseLightweightSessions();\nif (builder.Environment.IsDevelopment())\n    builder.Services.InitializeMartenWith<CatalogInitialData>();\nvar app = builder.Build();\napp.Run();\n"));
        var separate = Joiner.Over(apart.Root);
        await Assert.That(separate.PackageStores([Store("Basket"), Store("Catalog")])).IsFalse();
        var catalogDo = separate.Report.Problems.Single(problem => problem.File == "Catalog/Program.cs").Do;
        await Assert.That(catalogDo).Contains("seeded where it seeds Marten's default store (Catalog/Program.cs:4)");
        await Assert.That(separate.Report.Problems.Single(problem => problem.File == "Basket/Module.cs").Do).DoesNotContain("InitializeMartenWith");
    }

    [Test]
    public async Task OnlyTheSolutionsRegistrationsCollide_APackagesOwnAreLines()
    {
        // simple-store's MultiBus: MassTransit registers IAgentRegistration and its outbox's and inbox's in each module's bus.
        var solution = new HashSet<string>(["SimpleStore.Catalog.API", "SimpleStore.Order.API", "SimpleStore.Shared"], StringComparer.OrdinalIgnoreCase);
        static ServiceCollision Collision(string type, string assembly, params string[] implementations) => new()
        {
            ServiceType = type,
            ServiceAssembly = assembly,
            ByModules = true,
            Sites = [.. implementations.Select((implementation, index) => new ServiceSite { Service = $"module{index}", Implementations = [implementation] })],
        };

        // MassTransit's agents, outbox and inbox registrations: the package's type, the package's implementations.
        await Assert.That(Collisions.PackageMade(Collision("MassTransit.IAgentRegistration", "MassTransit.Abstractions",
            "MassTransit.Configuration.EntityFrameworkInboxCleanupRegistration<SimpleStore.Catalog.API.Data.CatalogDbContext> (MassTransit.EntityFrameworkCoreIntegration)",
            "MassTransit.Configuration.EntityFrameworkInboxCleanupRegistration<SimpleStore.Order.API.Data.OrderDbContext> (MassTransit.EntityFrameworkCoreIntegration)"), solution)).IsTrue();

        // eShop's IIntegrationEventLogService: contract and implementation in a project of the solution's — a collision.
        await Assert.That(Collisions.PackageMade(Collision("SimpleStore.Shared.IIntegrationEventLogService", "SimpleStore.Shared",
            "SimpleStore.Shared.IntegrationEventLogService<CatalogContext> (SimpleStore.Shared)", "SimpleStore.Shared.IntegrationEventLogService<OrderContext> (SimpleStore.Shared)"), solution)).IsFalse();

        // simple-store's IMongoClient by a factory of the service's code: the package's type, the solution's factory — a collision.
        await Assert.That(Collisions.PackageMade(Collision("MongoDB.Driver.IMongoClient", "MongoDB.Driver",
            "factory SimpleStore.Catalog.API.Data.Mongo.Create (SimpleStore.Catalog.API)", "MongoDB.Driver.MongoClient (MongoDB.Driver)"), solution)).IsFalse();

        // Ready objects of the package's type: the package's by the assemblies; whose they are, Split says —
        // the solution's where a line of its code registers them (new MongoClient(...)), a collision and a
        // marker in convert; the package's where none does (MassTransit's under AddEntityFrameworkOutbox);
        // without the source to go by, the solution's, as before.
        var objects = Collision("MongoDB.Driver.IMongoClient", "MongoDB.Driver", "MongoDB.Driver.MongoClient (MongoDB.Driver)", "MongoDB.Driver.MongoClient (MongoDB.Driver)");
        objects.Instances = true;
        await Assert.That(Collisions.PackageMade(objects, solution)).IsTrue();
        foreach (var (written, packages) in new (Func<ServiceCollision, bool>?, int)[] { (null, 0), (_ => true, 0), (_ => false, 1) })
        {
            var split = new CollisionsInfo { Services = [objects] };
            Collisions.Split(split, solution, written);
            await Assert.That(split.PackageServices.Count).IsEqualTo(packages);
        }

        // Split: only the package's out of the collisions, into the lines.
        var info = new CollisionsInfo
        {
            Services =
            [
                Collision("MassTransit.IAgentRegistration", "MassTransit.Abstractions", "A (MassTransit)", "B (MassTransit)"),
                Collision("MongoDB.Driver.IMongoClient", "MongoDB.Driver", "factory X.Create (SimpleStore.Catalog.API)", "MongoDB.Driver.MongoClient (MongoDB.Driver)"),
            ],
        };
        Collisions.Split(info, solution);
        await Assert.That(info.Services.Select(collision => collision.ServiceType)).IsEquivalentTo(["MongoDB.Driver.IMongoClient"]);
        await Assert.That(info.PackageServices.Select(collision => collision.ServiceType)).IsEquivalentTo(["MassTransit.IAgentRegistration"]);

        // A host without FusionModules' build targets (generator false) still checks every registration: join allows the package's there.
        using var fixture = new Fixture(("Host/appsettings.json", "{\n  \"FusionModules\": { \"AllowedServiceCollisions\": \"Shop.IClock\" }\n}\n"));
        var joiner = Joiner.Over(fixture.Root);
        joiner.PackageSequences.AddRange(["MassTransit.IAgentRegistration", "MassTransit.Configuration.IEntityFrameworkOutboxDeliveryRegistration"]);
        var overlay = new Overlay();
        bool held;
        Files.Overlay = overlay;
        try
        {
            held = joiner.Settings(fixture["Host/Host.csproj"], []);
        }
        finally
        {
            Files.Overlay = null;
        }

        await Assert.That(held).IsTrue();
        await Assert.That(overlay.Text(fixture["Host/appsettings.json"])!).Contains("\"AllowedServiceCollisions\": \"Shop.IClock;MassTransit.IAgentRegistration;MassTransit.Configuration.IEntityFrameworkOutboxDeliveryRegistration\"");
        await Assert.That(joiner.Report.Said()).Contains(note => note.Contains("rule 11", StringComparison.Ordinal));
    }

    [Test]
    public async Task APackagesTypeTheSolutionsCodeRegistersItself_StillCollides()
    {
        // services.AddSingleton<IMongoClient>(new MongoClient(...)) in a service, AddSingleton(new MongoUrl(...))
        // in another: the package's types, ready objects, but the solution's own calls — a collision each;
        // MassTransit's ready objects, which no line of the solution registers, stay a line (simple-store).
        using var fixture = new Fixture(
            ("Catalog/Data.cs", "static class Data\n{\n    static void Add(IServiceCollection services) => services.AddSingleton<IMongoClient>(new MongoClient(\"mongodb://catalog\"));\n}\n"),
            ("Order/Data.cs", "static class Data\n{\n    static void Add(IServiceCollection services) => services.AddSingleton(new MongoUrl(\"mongodb://order\"));\n}\n"));
        ServiceCollision Collision(string type, string assembly, string implementation) => new()
        {
            ServiceType = type,
            ServiceAssembly = assembly,
            ByModules = true,
            Instances = true,
            Sites = [new ServiceSite { Service = "catalog", Implementations = [$"{implementation} ({assembly})"] }, new ServiceSite { Service = "order", Implementations = [$"{implementation}2 ({assembly})"] }],
        };
        var before = new InventoryDocument
        {
            Root = fixture.Root,
            Projects = [new ProjectInfo { Path = "Catalog/Catalog.csproj", Name = "Catalog", AssemblyName = "Catalog" }],
            Collisions = new CollisionsInfo { Services = [Collision("MongoDB.Driver.IMongoClient", "MongoDB.Driver", "MongoDB.Driver.MongoClient"), Collision("MongoDB.Driver.MongoUrl", "MongoDB.Driver", "MongoDB.Driver.MongoUrl"), Collision("MassTransit.IAgentRegistration", "MassTransit", "MassTransit.Agent")] },
        };

        Converter.SplitPackageServices(before);

        await Assert.That(before.Collisions.Services.Select(collision => collision.ServiceType)).IsEquivalentTo(["MongoDB.Driver.IMongoClient", "MongoDB.Driver.MongoUrl"]);
        await Assert.That(before.Collisions.PackageServices.Select(collision => collision.ServiceType)).IsEquivalentTo(["MassTransit.IAgentRegistration"]);
    }

    [Test]
    public async Task WhatJoinComposesItself_OrOnlyTheProbesEnvironmentChanged_IsALine_NotAMarker()
    {
        // MultiShop: 41 controllers registered as services by join's MOD0011 fix, Basket's endpoints
        // authenticated by its default scheme before and by its own after; run-aspnetcore: Ordering's
        // context probed with compose's connection after convert, with the host's settings joined.
        var joiner = Joiner.Over(Path.GetTempPath());
        List<string> differences =
        [
            "+ registration Transient MultiShop.Comment.Controllers.CommentsController -> MultiShop.Comment.Controllers.CommentsController (MultiShop.Comment)",
            "+ registration Transient MultiShop.Basket.Services.BasketService -> MultiShop.Basket.Services.BasketService (MultiShop.Basket)",
            "- DbContext Ordering.Infrastructure.Data.ApplicationDbContext (Microsoft.EntityFrameworkCore.SqlServer: Server=orderdb;Database=OrderDb; Scoped; migrations - -)",
            "+ DbContext Ordering.Infrastructure.Data.ApplicationDbContext (Microsoft.EntityFrameworkCore.SqlServer: Server=localhost;Database=OrderDb; Scoped; migrations - -)",
            "- endpoint GET /api/Baskets (controller, MultiShop.Basket; authenticated)",
            "+ endpoint GET /api/Baskets (controller, MultiShop.Basket; schemes=MultiShopBasketBearer)",
            "- endpoint GET /api/Discounts (controller, MultiShop.Discount; no authorization)",
            "+ endpoint GET /api/Discounts (controller, MultiShop.Discount; schemes=MultiShopBasketBearer)",

            // The second migration: Basket's gRPC anonymous by Bearer in the module, no authorization in the service — 8 markers.
            "- endpoint POST /BasketApi.Basket/GetBasket (gRPC, Basket.API; no authorization)",
            "+ endpoint POST /BasketApi.Basket/GetBasket (gRPC, Basket.API; anonymous)",
        ];

        var kept = joiner.WhatDiffers(differences);

        await Assert.That(kept).IsEquivalentTo(
        [
            "+ registration Transient MultiShop.Basket.Services.BasketService -> MultiShop.Basket.Services.BasketService (MultiShop.Basket)",
            "- endpoint GET /api/Discounts (controller, MultiShop.Discount; no authorization)",
            "+ endpoint GET /api/Discounts (controller, MultiShop.Discount; schemes=MultiShopBasketBearer)",
        ]);
        await Assert.That(joiner.Report.Said()).Contains(note => note.StartsWith("1 controller(s) registered as services in the host", StringComparison.Ordinal));
        await Assert.That(joiner.Report.Said()).Contains(note => note.StartsWith("endpoint POST /BasketApi.Basket/GetBasket: no authorization in the service, anonymous in the host", StringComparison.Ordinal));
        await Assert.That(joiner.Report.Said()).Contains(note => note.StartsWith("DbContext Ordering.Infrastructure.Data.ApplicationDbContext: the host composes it with other options", StringComparison.Ordinal));
    }

    [Test]
    public async Task AModuleThatOpensTheHostsDatabase_ByAKeyItNeverHad_IsAMarker_NotALine()
    {
        // Each service opened the file its code names without ConnectionStrings:DefaultConnection; the host's
        // appsettings.json has the key, for a context of its own — both modules opened one database, and join said it was the probe's.
        using var fixture = new Fixture(
            ("Host/Program.cs", "var app = WebApplication.CreateBuilder(args).Build();\napp.UseModuleRouting();\napp.Run();\n"),
            ("Host/appsettings.json", "{\n  \"ConnectionStrings\": {\n    \"DefaultConnection\": \"Data Source=store.db\"\n  }\n}\n"),
            ("Stock/Stock.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />"),
            ("Stock/Module.cs", "class Module\n{\n    void Add(WebHostBuilderContext context, IServiceCollection services) =>\n        services.AddDbContext<StockContext>(options => options.UseSqlite(context.Configuration.GetConnectionString(\"DefaultConnection\") ?? \"Data Source=stock.db\"));\n}\n"));
        List<string> differences =
        [
            "- DbContext Stock.StockContext (Microsoft.EntityFrameworkCore.Sqlite: Data Source=stock.db; Scoped; migrations - -)",
            "+ DbContext Stock.StockContext (Microsoft.EntityFrameworkCore.Sqlite: Data Source=store.db; Scoped; migrations - -)",
        ];
        (HostInfo Host, ProjectInfo Project) Stock(SortedDictionary<string, string>? environment = null) =>
            (new HostInfo { Service = "stock", Project = "Stock/Stock.csproj", Environment = environment, Runtime = new() { DbContexts = [new() { Type = "Stock.StockContext" }] } },
             new ProjectInfo { Path = "Stock/Stock.csproj", Name = "Stock", AssemblyName = "Stock" });

        List<string> kept = [];
        List<Card> cards = [];
        var (held, _, report) = Run(fixture, joiner =>
        {
            var settled = joiner.Settings(fixture["Host/Host.csproj"], [Stock()]);
            kept = joiner.WhatDiffers(differences, hostPath: fixture["Host/Host.csproj"], modules: [Stock()]);
            cards = joiner.DifferenceCards(kept, [Stock()], fixture["Host/Host.csproj"]);
            return settled;
        });

        await Assert.That(held).IsTrue();
        await Assert.That(kept).IsEquivalentTo([differences[0]]);
        await Assert.That(cards.Single().Kind).IsEqualTo("join-dbcontext");
        await Assert.That(cards.Single().Title).IsEqualTo("StockContext opens another database in the host than stock did: ConnectionStrings:DefaultConnection, the host's own setting");
        await Assert.That(cards.Single().Why).Contains("Host/appsettings.json:3 has the key, 'Data Source=store.db'");
        await Assert.That(report.Said()).DoesNotContain(note => note.Contains("the host composes it with other options", StringComparison.Ordinal));

        // The service's deployment gave it the key: what differs is the probe's environment, a line as before.
        var (_, _, deployed) = Run(fixture, joiner =>
        {
            var given = Stock(new(StringComparer.Ordinal) { ["ConnectionStrings__DefaultConnection"] = "Data Source=stock.db" });
            kept = joiner.WhatDiffers(differences, hostPath: fixture["Host/Host.csproj"], modules: [given]);
            return true;
        });
        await Assert.That(kept).IsEmpty();
        await Assert.That(deployed.Said()).Contains(note => note.Contains("the host composes it with other options", StringComparison.Ordinal));
    }

    [Test]
    public async Task AModuleThatOpensAnotherModulesDatabase_InAHostJoinMakes_IsAMarkerOnTheFirstRun()
    {
        // eShopLite, 0.22: the website had ConnectionStrings:DefaultConnection, the two services read it and had none. In the host
        // join made, whose settings the disk has not yet, the first run said "the probe's environment" and exited 0; the second, a marker.
        using var fixture = new Fixture(
            ("Store/Store.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />"),
            ("Store/appsettings.json", "{\n  \"ConnectionStrings\": {\n    \"DefaultConnection\": \"Data Source=store.db\"\n  }\n}\n"),
            ("Stock/Stock.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />"),
            ("Stock/Module.cs", "class Module\n{\n    void Add(WebHostBuilderContext context, IServiceCollection services) =>\n        services.AddDbContext<StockContext>(options => options.UseSqlite(context.Configuration.GetConnectionString(\"DefaultConnection\") ?? \"Data Source=stock.db\"));\n}\n"));
        List<string> differences =
        [
            "- DbContext Stock.StockContext (Microsoft.EntityFrameworkCore.Sqlite: Data Source=stock.db; Scoped; migrations - -)",
            "+ DbContext Stock.StockContext (Microsoft.EntityFrameworkCore.Sqlite: Data Source=store.db; Scoped; migrations - -)",
        ];
        List<(HostInfo Host, ProjectInfo Project)> modules =
        [
            (new HostInfo { Service = "store", Project = "Store/Store.csproj", Configuration = new(StringComparer.Ordinal) { ["appsettings.json"] = new(StringComparer.Ordinal) { ["ConnectionStrings:DefaultConnection"] = "Data Source=store.db" } } },
             new ProjectInfo { Path = "Store/Store.csproj", Name = "Store", AssemblyName = "Store" }),
            (new HostInfo { Service = "stock", Project = "Stock/Stock.csproj", Runtime = new() { DbContexts = [new() { Type = "Stock.StockContext" }] } },
             new ProjectInfo { Path = "Stock/Stock.csproj", Name = "Stock", AssemblyName = "Stock" }),
        ];

        List<string> kept = [];
        List<Card> cards = [];
        var (held, overlay, report) = Run(fixture, joiner =>
        {
            var settled = joiner.Settings(fixture["Host/Host.csproj"], modules);
            kept = joiner.WhatDiffers(differences, hostPath: fixture["Host/Host.csproj"], modules: modules);
            cards = joiner.DifferenceCards(kept, modules, fixture["Host/Host.csproj"]);
            return settled;
        });

        await Assert.That(held).IsTrue();
        await Assert.That(File.Exists(fixture["Host/appsettings.json"])).IsFalse();
        await Assert.That(overlay.Text(fixture["Host/appsettings.json"])!).Contains("Data Source=store.db");
        await Assert.That(kept).IsEquivalentTo([differences[0]]);
        await Assert.That(cards.Single().Kind).IsEqualTo("join-dbcontext");
        await Assert.That(cards.Single().Title).IsEqualTo("StockContext opens another database in the host than stock did: ConnectionStrings:DefaultConnection, store's setting");
        await Assert.That(cards.Single().Choice).EndsWith("ConnectionStrings:DefaultConnection stays store's.");
        await Assert.That(report.Said()).DoesNotContain(note => note.Contains("the host composes it with other options", StringComparison.Ordinal));
    }

    [Test]
    public async Task AKeyOfTheHostsOwn_ThatAModuleReads_AndItsServiceRanWithout_IsSaid()
    {
        using var fixture = new Fixture(
            ("Host/appsettings.json", "{\n  \"Paging\": { \"Size\": 50, \"Other\": 1 }\n}\n"),
            ("Stock/Stock.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />"),
            ("Stock/Module.cs", "class Module\n{\n    int Size(IConfiguration configuration) => configuration.GetValue<int?>(\"Paging:Size\") ?? 10;\n}\n"));

        var (held, _, report) = Run(fixture, joiner => joiner.Settings(fixture["Host/Host.csproj"], [Module("Stock")]));

        await Assert.That(held).IsTrue();
        await Assert.That(report.Said()).Contains(note => note.StartsWith("Host/appsettings.json:2: Paging:Size is the host's own, '50', and Stock reads it (Stock/Module.cs:3", StringComparison.Ordinal));
        await Assert.That(report.Said()).DoesNotContain(note => note.Contains("Paging:Other", StringComparison.Ordinal));
    }

    [Test]
    public async Task AnEndpointOfNoModulesCode_IsMarkedAtTheHostsMappingLine_AndTheMarkerReadsRight()
    {
        // MultiShop: Ocelot's controllers by the host's MapControllers, the static assets by MapStaticAssets — not app.UseModuleRouting().
        using var fixture = new Fixture(("Host/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.MapStaticAssets();\napp.MapControllers();\napp.UseModuleRouting();\napp.Run();\n"));
        var joiner = Joiner.Over(fixture.Root);

        var cards = joiner.DifferenceCards(
            ["+ endpoint GET /configuration (controller, Ocelot; authenticated)", "+ endpoint * 2126 static asset endpoints (MapStaticAssets) (static-assets, Microsoft.AspNetCore.StaticAssets; no authorization)", "+ registration Transient Shop.Clock -> Shop.Clock (Shop)"],
            [],
            fixture["Host/Host.csproj"]);

        await Assert.That(cards.Select(card => $"{card.Places[0].File}:{card.Places[0].Line}")).IsEquivalentTo(["Host/Program.cs:4", "Host/Program.cs:3", "Host/Program.cs:5"]);
        await Assert.That(cards[2].Choice).Contains("(the line below: where the service is registered).");
    }

    [Test]
    public async Task ADecoratedRegistrationsMarker_IsAtTheDecorateLine_InALibraryTheModuleReferences()
    {
        // progcoder: Decorate<IBasketRepository, …> in Basket.Infrastructure — the marker stood at UseModuleRouting.
        using var fixture = new Fixture(
            ("Host/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.UseModuleRouting();\napp.Run();\n"),
            ("Basket/Basket.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <ItemGroup>\n    <ProjectReference Include=\"..\\Basket.Infrastructure\\Basket.Infrastructure.csproj\" />\n  </ItemGroup>\n</Project>\n"),
            ("Basket/Module.cs", "namespace Basket;\n\ninternal sealed class Module : ModuleBase\n{\n}\n"),
            // progcoder: a consumer of the type in the module's own code came first — the marker stood at its constructor.
            ("Basket/DeleteBasketCommandHandler.cs", "internal sealed class DeleteBasketCommandHandler(IBasketRepository repository)\n{\n}\n"),
            ("Basket.Infrastructure/Basket.Infrastructure.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />\n"),
            ("Basket.Infrastructure/DependencyInjection.cs", "public static class DependencyInjection\n{\n    public static IServiceCollection AddInfrastructure(this IServiceCollection services)\n    {\n        services.AddScoped<IBasketRepository, BasketRepository>();\n        services.Decorate<IBasketRepository, CachedBasketRepository>();\n        return services;\n    }\n}\n"));
        var joiner = Joiner.Over(fixture.Root);

        var cards = joiner.DifferenceCards(
            ["+ registration Singleton Basket.Infrastructure.IBasketRepository [Decorated] -> factory lambda (Basket)"],
            [(new HostInfo { Service = "basket", Project = "Basket/Basket.csproj" }, new ProjectInfo { Path = "Basket/Basket.csproj", Name = "Basket", AssemblyName = "Basket" })],
            fixture["Host/Host.csproj"]);

        await Assert.That(cards.Select(card => $"{card.Places[0].File}:{card.Places[0].Line}")).IsEquivalentTo(["Basket.Infrastructure/DependencyInjection.cs:6"]);
    }

    [Test]
    public async Task AnEndpointsMarker_IsAtTheLineThatMapsItsMethodAndPath()
    {
        // run-aspnetcore: GET and PUT /products were put on CreateProductEndpoint's MapPost("/products") — 6 of 16 in another file.
        using var fixture = new Fixture(
            ("Host/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.UseModuleRouting();\napp.Run();\n"),
            ("Catalog/Catalog.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Catalog/Products/CreateProduct/CreateProductEndpoint.cs", "public class CreateProductEndpoint : ICarterModule\n{\n    public void AddRoutes(IEndpointRouteBuilder app)\n    {\n        app.MapPost(\"/products\", () => 1);\n    }\n}\n"),
            ("Catalog/Products/GetProducts/GetProductsEndpoint.cs", "public class GetProductsEndpoint : ICarterModule\n{\n    public void AddRoutes(IEndpointRouteBuilder app)\n    {\n        app.MapGet(\"/products\", () => 1);\n    }\n}\n"),
            ("Catalog/Products/UpdateProduct/UpdateProductEndpoint.cs", "public class UpdateProductEndpoint : ICarterModule\n{\n    public void AddRoutes(IEndpointRouteBuilder app)\n    {\n        app.MapPut(\"/products\", () => 1);\n    }\n}\n"));
        var joiner = Joiner.Over(fixture.Root);

        var cards = joiner.DifferenceCards(
            ["+ endpoint GET /products (minimal, Catalog; no authorization)", "+ endpoint PUT /products (minimal, Catalog; no authorization)", "+ endpoint DELETE /products (minimal, Catalog; no authorization)"],
            [(new HostInfo { Service = "catalog", Project = "Catalog/Catalog.csproj" }, new ProjectInfo { Path = "Catalog/Catalog.csproj", Name = "Catalog", AssemblyName = "Catalog" })],
            fixture["Host/Host.csproj"]);

        await Assert.That(cards.Select(card => $"{card.Places[0].File}:{card.Places[0].Line}")).IsEquivalentTo(
        [
            "Catalog/Products/GetProducts/GetProductsEndpoint.cs:5",
            "Catalog/Products/UpdateProduct/UpdateProductEndpoint.cs:5",
            "Catalog/Products/CreateProduct/CreateProductEndpoint.cs:5",
        ]).Because("DELETE has no mapping of its own: the path's first line, as before");

        // eShop: a gRPC method's endpoint at MapGrpcService<T>(), not the class Module line; arcade: /alive, mapped
        // by the host's own MapArcadeHealthChecks(), at that statement, not UseModuleRouting.
        await File.WriteAllTextAsync(fixture["Catalog/Module.cs"], "internal sealed class Module : ModuleBase\n{\n    protected override void Configure(IApplicationBuilder app)\n    {\n        app.UseEndpoints(endpoints => endpoints.MapGrpcService<CatalogService>());\n    }\n}\n");
        await File.WriteAllTextAsync(fixture["Host/Program.cs"], "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.MapPlatformHealthChecks();\napp.UseModuleRouting();\napp.Run();\n");
        await File.WriteAllTextAsync(fixture["Host/Health.cs"], "public static class Health\n{\n    public static WebApplication MapPlatformHealthChecks(this WebApplication app)\n    {\n        app.MapHealthChecks(\"/alive\");\n        return app;\n    }\n}\n");
        var more = Joiner.Over(fixture.Root).DifferenceCards(
            ["+ endpoint POST /CatalogApi.Catalog/GetItem (grpc, Catalog; schemes=Bearer)", "+ endpoint * /alive (HealthChecks; no authorization)" + Comparison.MoreOften],
            [(new HostInfo { Service = "catalog", Project = "Catalog/Catalog.csproj" }, new ProjectInfo { Path = "Catalog/Catalog.csproj", Name = "Catalog", AssemblyName = "Catalog" })],
            fixture["Host/Host.csproj"]);
        await Assert.That(more.Select(card => $"{card.Places[0].File}:{card.Places[0].Line}")).IsEquivalentTo(["Catalog/Module.cs:5", "Host/Program.cs:3"]);
    }

    [Test]
    public async Task WhatTheHostsOwnCodeRegisters_IsALine_WithoutTheHostAmongTheModulesToo()
    {
        // The pilot on eShop, the website taken as the host without convert: its BasketService, changed on purpose, was two
        // markers at Basket's MapGrpcService<BasketService>(), another class of that name.
        using var fixture = new Fixture(
            ("WebApp/WebApp.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("WebApp/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.UseModuleRouting();\napp.Run();\n"),
            ("Basket/Basket.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Basket/Module.cs", "internal sealed class Module : ModuleBase\n{\n    void Map(IEndpointRouteBuilder endpoints) => endpoints.MapGrpcService<BasketService>();\n}\n"),
            ("WebApp/Services/BasketService.cs", "namespace Shop.WebApp.Services;\n\npublic class BasketService;\n"));
        var joiner = Joiner.Over(fixture.Root);

        var cards = joiner.DifferenceCards(
            ["- registration Singleton Shop.WebApp.Services.BasketService -> Shop.WebApp.Services.BasketService (WebApp)", "+ registration Scoped Shop.WebApp.Services.BasketService -> factory lambda (WebApp)"],
            [(new HostInfo { Service = "basket", Project = "Basket/Basket.csproj" }, new ProjectInfo { Path = "Basket/Basket.csproj", Name = "Basket", AssemblyName = "Basket" })],
            fixture["WebApp/WebApp.csproj"]);

        await Assert.That(cards).IsEmpty();
        await Assert.That(joiner.Report.Said().Count(note => note.StartsWith("WebApp, the host: ", StringComparison.Ordinal) && note.Contains("its owner's decision", StringComparison.Ordinal))).IsEqualTo(2);
    }

    [Test]
    public async Task ARegistrationsMarker_IsAtItsOwnType_NotAtAnotherOfThatName()
    {
        using var fixture = new Fixture(
            ("Host/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.UseModuleRouting();\napp.Run();\n"),
            ("Basket/Basket.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Basket/Grpc/Clock.cs", "namespace Shop.Basket.Grpc;\n\npublic class Clock;\n"),
            ("Basket/A.cs", "using Shop.Basket.Grpc;\n\nstatic class A\n{\n    static void Add(IServiceCollection services) => services.AddSingleton<Clock>();\n}\n"),
            ("Orders/Orders.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Orders/Clock.cs", "namespace Shop.Orders.Time;\n\npublic class Clock;\n"),
            ("Orders/GlobalUsings.cs", "global using Shop.Orders.Time;\n"),
            ("Orders/B.cs", "static class B\n{\n    static void Add(IServiceCollection services) => services.AddSingleton<Clock>();\n}\n"));
        static (HostInfo, ProjectInfo) Of(string name) => (new HostInfo { Service = name, Project = $"{name}/{name}.csproj" }, new ProjectInfo { Path = $"{name}/{name}.csproj", Name = name, AssemblyName = name });

        // Of a shared assembly's name, so that no module is named: the line says which type it is.
        var cards = Joiner.Over(fixture.Root).DifferenceCards(
            ["- registration Singleton Shop.Orders.Time.Clock -> Shop.Orders.Time.Clock (Shared)", "- registration Singleton Shop.Basket.Grpc.Clock -> Shop.Basket.Grpc.Clock (Shared)", "- registration Singleton Shop.Gone.Clock -> Shop.Gone.Clock (Shared)"],
            [Of("Basket"), Of("Orders")], fixture["Host/Host.csproj"]);

        await Assert.That(cards.Select(card => $"{card.Places[0].File}:{card.Places[0].Line}")).IsEquivalentTo(["Orders/B.cs:3", "Basket/A.cs:5", "Host/Program.cs:3"]);

        // What was changed on purpose has a way out in the marker itself: the pilot's asked to undo it.
        await Assert.That(cards[0].Choice).EndsWith("(the line below: where the service is registered). If you changed it on purpose, leave the code and run join with --accept join-registration --subject \"*Shop.Orders.Time.Clock*\" --why \"<the reason>\".");
    }

    [Test]
    public async Task WhatTheHostsOwnServiceComposesOtherwise_IsALine_AndItsEmptyModuleIsSaid()
    {
        // eShop: WebApp, a service taken as the host, moved to AddAuthToken(scheme) — the owner's edit —, and a
        // join-registration marker "which a service composed" asked to undo it; the empty Module.cs convert made it stood unsaid.
        using var fixture = new Fixture(
            ("WebApp/WebApp.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("WebApp/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.UseModuleRouting();\napp.Run();\n"),
            ("WebApp/Module.cs", "using FusionModules;\nusing Microsoft.AspNetCore.Hosting;\n\n[assembly: HostingStartup(typeof(WebApp.Module))]\n\nnamespace WebApp;\n\ninternal sealed class Module : ModuleBase\n{\n}\n"),
            ("Shared/Shared.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />\n"),
            ("Shared/HttpClientExtensions.cs", "public static class HttpClientExtensions\n{\n    public static IServiceCollection AddAuthToken(this IServiceCollection services)\n    {\n        services.TryAddTransient<HttpClientAuthorizationDelegatingHandler>();\n        return services;\n    }\n}\n"),
            ("Basket/Basket.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Basket/Module.cs", "internal sealed class Module : ModuleBase\n{\n}\n"));
        static ProbeOutput Composed(params string[] types) => new() { Services = [.. types.Select(type => new ProbeService { ServiceType = type, Lifetime = "Transient", Implementation = "type", ImplementationType = type })] };
        var webApp = (new HostInfo { Service = "webapp", Project = "WebApp/WebApp.csproj", Runtime = Composed("Shared.HttpClientAuthorizationDelegatingHandler") }, new ProjectInfo { Path = "WebApp/WebApp.csproj", Name = "WebApp", AssemblyName = "WebApp" });
        var basket = (new HostInfo { Service = "basket", Project = "Basket/Basket.csproj", Runtime = Composed("Basket.BasketService") }, new ProjectInfo { Path = "Basket/Basket.csproj", Name = "Basket", AssemblyName = "Basket" });
        var joiner = Joiner.Over(fixture.Root);

        var cards = joiner.DifferenceCards(
            ["- registration Transient Shared.HttpClientAuthorizationDelegatingHandler -> Shared.HttpClientAuthorizationDelegatingHandler (Shared)", "- registration Transient Basket.BasketService -> Basket.BasketService (Basket)"],
            [webApp, basket], fixture["WebApp/WebApp.csproj"]);
        joiner.EmptyHostModule(fixture["WebApp/WebApp.csproj"]);

        await Assert.That(cards.Select(card => card.Services.Single())).IsEquivalentTo(["basket"]);
        await Assert.That(joiner.Report.Said()).Contains(note => note.StartsWith("webapp, the host's own service: - registration Transient Shared.HttpClientAuthorizationDelegatingHandler", StringComparison.Ordinal) &&
                                                                note.Contains("its owner's decision", StringComparison.Ordinal));
        await Assert.That(joiner.Report.Said()).Contains(note => note.StartsWith("WebApp/Module.cs: an empty module of the host's own project", StringComparison.Ordinal));

        // A module of its own, with what it adds: not said.
        await File.WriteAllTextAsync(fixture["WebApp/Module.cs"], "internal sealed class Module : ModuleBase\n{\n    protected override void ConfigureServices(IHostApplicationBuilder builder) => builder.Services.AddAuthToken();\n}\n");
        var full = Joiner.Over(fixture.Root);
        full.EmptyHostModule(fixture["WebApp/WebApp.csproj"]);
        await Assert.That(full.Report.Said()).IsEmpty();
    }

    [Test]
    public async Task EndpointsTheHostComposesTwice_ByAMovedMethodsAddCarter_AreSaidAtItsJoinTwiceMarker_NotMarkersOfTheirOwn()
    {
        // run-aspnetcore, progcoder: "+ endpoint …, which no service composed after convert" — the
        // services composed them; the host twice, by AddApiServices' AddCarter() besides the host's program's.
        using var fixture = new Fixture(("Host/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.UseModuleRouting();\napp.Run();\n"));
        var joiner = Joiner.Over(fixture.Root);
        var twice = new Card
        {
            Kind = Markers.JoinKind + "twice",
            Title = "AddCarter() is called here and in the host's program (builder.Services.AddCarter();): one host makes it twice",
            Why = "join moved the call of AddApiServices into ordering.api's module.",
            Services = [with(StringComparer.Ordinal), "ordering.api"],
            Places = [new CardPlace { File = "Ordering/DependencyInjection.cs", Line = 12 }],
        };
        joiner.LeftOut.Add(twice);

        var cards = joiner.DifferenceCards(
            ["+ endpoint GET /orders (minimal, Ordering; no authorization)", "+ endpoint POST /orders (minimal, Ordering; no authorization)", "+ registration Transient Shop.Clock -> Shop.Clock (Shop)"],
            [(new HostInfo { Service = "ordering.api", Project = "Ordering/Ordering.csproj" }, new ProjectInfo { Path = "Ordering/Ordering.csproj", Name = "Ordering", AssemblyName = "Ordering" })],
            fixture["Host/Host.csproj"]);

        await Assert.That(cards.Select(card => card.Kind)).IsEquivalentTo([Markers.JoinKind + "registration"]);
        await Assert.That(twice.Why).Contains("composes 2 endpoint(s) twice so (GET /orders (minimal, Ordering; no authorization); POST /orders");
        await Assert.That(joiner.Report.Said()).Contains(note => note.Contains("AddCarter() of Ordering/DependencyInjection.cs:12", StringComparison.Ordinal));
    }

    [Test]
    public async Task ARegistrationsMarker_IsAtTheLineThatRegistersIt_AFactorysByItsService()
    {
        // ms-sample: "IVerifyProductService -> factory lambda" was put on `var factory = new ConnectionFactory()`,
        // IDiscountService on its class's file, not where the module registers them.
        using var fixture = new Fixture(
            ("Host/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.UseModuleRouting();\napp.Run();\n"),
            ("Order/Order.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Order/Messaging/Received.cs", "internal sealed class Received\n{\n    public void Start(IVerifyProductService verify)\n    {\n        var factory = new ConnectionFactory();\n    }\n}\n"),
            ("Order/Services/DiscountService.cs", "internal sealed class DiscountService(IDiscountService inner) : IDiscountService\n{\n}\n"),
            ("Order/Module.cs", "internal sealed class Module : ModuleBase\n{\n    protected override void ConfigureServices(IHostApplicationBuilder builder)\n    {\n        builder.Services.AddSingleton<IVerifyProductService>(sp => new VerifyProductService());\n        builder.Services.AddScoped<IDiscountService, DiscountService>();\n    }\n}\n"));
        var joiner = Joiner.Over(fixture.Root);

        var cards = joiner.DifferenceCards(
            ["+ registration Singleton Order.IVerifyProductService -> factory lambda (Order)", "+ registration Scoped Order.IDiscountService -> Order.DiscountService (Order)"],
            [(new HostInfo { Service = "order", Project = "Order/Order.csproj" }, new ProjectInfo { Path = "Order/Order.csproj", Name = "Order", AssemblyName = "Order" })],
            fixture["Host/Host.csproj"]);

        await Assert.That(cards.Select(card => $"{card.Places[0].File}:{card.Places[0].Line}")).IsEquivalentTo(["Order/Module.cs:5", "Order/Module.cs:6"]);
    }

    [Test]
    public async Task ALineOfAFileJoinRewrote_IsItsLineOnDisk()
    {
        // eShop: AppHost.cs(57,30) of the AppHost join rewrote in memory was line 81 on disk.
        using var fixture = new Fixture(("AppHost/AppHost.cs", "var builder = DistributedApplication.CreateBuilder(args);\nvar redis = builder.AddRedis(\"redis\");\nvar catalog = builder.AddProject<Projects.Catalog_API>(\"catalog-api\");\nif (Extensions.IsFoundryEnabled(builder)) { }\nbuilder.Build().Run();\n"));
        var joiner = Joiner.Over(fixture.Root);
        Files.Overlay = new Overlay();
        try
        {
            Files.Write(fixture["AppHost/AppHost.cs"], "var builder = DistributedApplication.CreateBuilder(args);\nvar redis = builder.AddRedis(\"redis\");\nvar host = builder.AddProject<Projects.Host>(\"host\")\n    .WithReference(redis);\nif (Extensions.IsFoundryEnabled(builder)) { }\nbuilder.Build().Run();\n");

            await Assert.That(joiner.InUserTree("AppHost/AppHost.cs", 5)).IsEqualTo(("AppHost/AppHost.cs", 4));
            await Assert.That(joiner.InUserTree("AppHost/AppHost.cs", 4)).IsEqualTo(("AppHost/AppHost.cs", 2)).Because("a line only join writes: the nearest line before it on disk");
        }
        finally
        {
            Files.Overlay = null;
        }
    }

    [Test]
    public async Task AStatementFindingFilesByTheContentRoot_IsAProblemAtItsLine()
    {
        // eShop's Catalog.API: PhysicalFileProvider(Path.Combine(builder.Environment.ContentRootPath, "Pics")) — the host's folder in one host.
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Catalog/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.Configuration.SetBasePath(builder.Environment.ContentRootPath);\nbuilder.Services.AddKeyedSingleton<IFileProvider>(\"pics\", new PhysicalFileProvider(Path.Combine(builder.Environment.ContentRootPath, \"Pics\")));\nvar app = builder.Build();\napp.Run();\n"));

        var (held, _, report) = Run(fixture, joiner => joiner.Programs(fixture["Host/Host.csproj"], [Module("Catalog")]));

        await Assert.That(held).IsFalse();
        await Assert.That(report.Problems.Single().OneLine).StartsWith("Catalog/Program.cs(3,1): join program: the statement finds files by the content root");
    }

    [Test]
    public async Task Exit2AfterConvertHadAResult_TheLastLineSaysNeitherIsWritten()
    {
        // progcoder: "Wrote 30 files" (convert's, in join), then exit 2 — the tree had changed. Now
        // convert's result is held with join's: on 2 neither is written, and the last line says so.
        var report = new JoinReport { Solution = "ProgCoder.slnx", ExitCode = 2, ConvertExitCode = 0, Convert = new ConvertReport { Written = false, Changed = ["a.cs", "b.cs"] } };
        report.Problems.Add(new Problem("program", "A/Program.cs", 3, 1, "program", "a problem", "do it"));
        report.Notes.Add("a note");
        using var writer = new StringWriter();

        await Joiner.WriteAsync(report, writer);

        // run-aspnetcore, ms-sample: the last line, after the problems — not the first.
        var lines = writer.ToString().TrimEnd().Split(Environment.NewLine);
        await Assert.That(lines[^1]).IsEqualTo("Not joined: ProgCoder.slnx (nothing written; nor convert's result, 2 files: the next run converts again).");
        await Assert.That(lines.Count(line => line.StartsWith("Not joined", StringComparison.Ordinal))).IsEqualTo(1);

        // run-aspnetcore, ms-sample: the solution's path was absolute — from the current folder, as the others.
        var absolute = new JoinReport { Solution = Path.Combine(Environment.CurrentDirectory, "src", "Shop.slnx"), ExitCode = 2 };
        using var absoluteWriter = new StringWriter();
        await Joiner.WriteAsync(absolute, absoluteWriter);
        await Assert.That(absoluteWriter.ToString().TrimEnd().Split(Environment.NewLine)[^1]).IsEqualTo("Not joined: src/Shop.slnx (nothing written).");
        await Assert.That(Converter.FromHere(Path.GetFullPath(Path.Combine(Environment.CurrentDirectory, "..", "Other.slnx")))).IsEqualTo(Path.GetFullPath(Path.Combine(Environment.CurrentDirectory, "..", "Other.slnx")));
    }


    [Test]
    public async Task JoinedWithNothingLeft_TheLastLineSaysWhatKeepsTheModulesApart_UnlessABaselineIsThere()
    {
        using var fixture = new Fixture(("Shop.slnx", "<Solution />"));
        async Task<string> SaidAsync(JoinReport report)
        {
            using var writer = new StringWriter();
            await Joiner.WriteAsync(report, writer);
            return writer.ToString();
        }

        JoinReport Joined(int exitCode = 0, bool written = true) => new() { Solution = fixture["Shop.slnx"], ExitCode = exitCode, Written = written, Modules = ["Basket", "Orders"] };

        var solution = Converter.FromHere(fixture["Shop.slnx"]);
        await Assert.That((await SaidAsync(Joined())).TrimEnd().Split(Environment.NewLine)[^1])
            .IsEqualTo($"Next: record what the modules use of each other, commit it, and let CI compare: dotnet modules baseline create {solution} --level modules, then dotnet modules check {solution}");
        await Assert.That(await SaidAsync(Joined(written: false))).DoesNotContain("Next:");
        await Assert.That(await SaidAsync(Joined(exitCode: 1))).DoesNotContain("Next:");

        Directory.CreateDirectory(fixture[".fusionmodules"]);
        await File.WriteAllTextAsync(fixture[".fusionmodules/baseline.json"], "{}");
        await Assert.That(await SaidAsync(Joined())).DoesNotContain("Next:");
    }

    [Test]
    public async Task ConvertedWithNothingLeft_TheLastLineNamesJoinAndTheBaseline()
    {
        async Task<string> SaidAsync(ConvertReport report)
        {
            using var writer = new StringWriter();
            await Converter.WriteAsync(report, writer);
            return writer.ToString();
        }

        ConvertReport Converted(bool written = true) => new() { Solution = "Shop.slnx", Written = written, Services = [new ServiceConversion { Project = "Basket/Basket.csproj" }, new ServiceConversion { Project = "Orders/Orders.csproj" }] };

        await Assert.That((await SaidAsync(Converted())).TrimEnd().Split(Environment.NewLine)[^1]).StartsWith("Next: dotnet modules join Shop.slnx --host <new folder>").And.Contains("dotnet modules baseline create Shop.slnx --level modules");
        await Assert.That(await SaidAsync(Converted(written: false))).DoesNotContain("Next:");
        var failed = Converted();
        failed.Failures.Add("does not compile");
        await Assert.That(await SaidAsync(failed)).DoesNotContain("Next:");
    }

    [Test]
    public async Task AnAppHostOfTheDeprecatedWorkload_IsAnAppHost_ItsCopyReferencesTheHost()
    {
        // ms-sample, 2: Microservices.AppHost (IsAspireHost, Aspire.Hosting 8 preview, NETSDK1228) was left
        // unbuilt; in the copy only an "Aspire.AppHost" text got the host's reference, so the inventory of
        // the joined solution had no host — exit 2 with a Do that could not be done.
        const string deprecated = "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <OutputType>Exe</OutputType>\n    <TargetFramework>net8.0</TargetFramework>\n    <IsAspireHost>true</IsAspireHost>\n  </PropertyGroup>\n  <ItemGroup>\n    <PackageReference Include=\"Aspire.Hosting\" Version=\"8.0.0-preview.1.23557.2\" />\n  </ItemGroup>\n</Project>\n";

        await Assert.That(Joiner.IsAppHost(deprecated)).IsTrue();
        await Assert.That(Joiner.IsAppHost("<Project Sdk=\"Aspire.AppHost.Sdk/9.1.0\" />")).IsTrue();
        await Assert.That(Joiner.IsAppHost("<Project Sdk=\"Microsoft.NET.Sdk.Web\"><ItemGroup><PackageReference Include=\"Aspire.Hosting.Redis\" /></ItemGroup></Project>")).IsFalse();
    }


    [Test]
    public async Task ALocalsStatementToMove_ItsDoTakesTheStatementsThatReadIt()
    {
        // simple-store: Identity's `var jwt = …Get<JwtOptions>()` (35) — the Do moved it alone, and
        // AddAuthentication(…).AddJwtBearer(…) (37), which reads jwt, stayed: the service did not build.
        using var fixture = new Fixture(
            ("Identity/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar jwt = builder.Configuration.GetSection(\"Jwt\").Get<JwtOptions>()!;\nbuilder.Services.AddProblemDetails();\nbuilder.Services.AddAuthentication()\n    .AddJwtBearer(options => options.Authority = jwt.Authority);\nvar app = builder.Build();\napp.Run();\n"));
        var joiner = Joiner.Over(fixture.Root);

        await Assert.That(joiner.Readers("Identity/Program.cs:2")).IsEqualTo(" and the statements that read 'jwt' (at Identity/Program.cs:4)");
        await Assert.That(joiner.Readers("Identity/Program.cs:3")).IsEqualTo(string.Empty);

        // At verify, join has taken the program out of the service — the program as join read it still names its readers.
        using var moved = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Identity/Identity.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Identity/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar jwt = builder.Configuration.GetSection(\"Jwt\").Get<JwtOptions>()!;\nbuilder.Services.AddProblemDetails();\nbuilder.Services.AddAuthentication()\n    .AddJwtBearer(options => options.Authority = jwt.Authority);\nvar app = builder.Build();\napp.Run();\n"));
        var later = Joiner.Over(moved.Root);
        Run(moved, step => { later = step; step.Programs(moved["Host/Host.csproj"], [Module("Identity")]); Files.Overlay!.Delete(moved["Identity/Program.cs"]); return true; });
        await Assert.That(later.Readers("Identity/Program.cs:2")).IsEqualTo(" and the statements that read 'jwt' (at Identity/Program.cs:4)");

        // simple-store: AddIdentity (line 2, the module's ApplicationUser) is join's to put into the module;
        // `var jwt` (3) moved by hand to the end of ConfigureServices, AddIdentity came after it, and the defaults changed.
        using var ordered = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Identity/Identity.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Identity/ApplicationUser.cs", "namespace Identity;\npublic sealed class ApplicationUser { }\n"),
            ("Identity/Module.cs", "using FusionModules;\n\nnamespace Identity;\n\ninternal sealed class Module : ModuleBase\n{\n}\n"),
            ("Identity/Program.cs", "using Identity;\nvar builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddIdentity<ApplicationUser, IdentityRole>();\nvar jwt = builder.Configuration.GetSection(\"Jwt\").Get<JwtOptions>()!;\nvar app = builder.Build();\napp.Run();\n"));
        var orderedJoiner = Joiner.Over(ordered.Root);
        Run(ordered, step => { orderedJoiner = step; step.Programs(ordered["Host/Host.csproj"], [Module("Identity")]); return true; });
        // The: a Do is what must become true and where — no statements ahead, no usings to copy.
        await Assert.That(orderedJoiner.MoveDo("Identity/Program.cs:4", "Module.ConfigureServices in Identity/Module.cs:5"))
            .DoesNotContain("ahead of").And.DoesNotContain("using ");

        // simple-store: the whole Do read "— at …:37 — — and ahead of it" and "program; With it", and its
        // place was ConfigureServices' header line, with four statements already in the method.
        using var jwtShop = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Identity/Identity.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Identity/ApplicationUser.cs", "namespace Identity;\npublic sealed class ApplicationUser { }\npublic sealed class JwtOptions { public string Issuer { get; set; } = \"\"; }\npublic interface IIdentityService { }\npublic sealed class IdentityService : IIdentityService { }\n"),
            ("Identity/Module.cs", "using FusionModules;\n\nnamespace Identity;\n\ninternal sealed class Module : ModuleBase\n{\n    protected override void ConfigureServices(IHostApplicationBuilder builder)\n    {\n        builder.Services.AddScoped<IIdentityService,\n            IdentityService>();\n    }\n}\n"),
            ("Identity/Program.cs", "using Microsoft.IdentityModel.Tokens;\nusing Identity;\nvar builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddIdentity<ApplicationUser, IdentityRole>();\nvar jwt = builder.Configuration.GetSection(\"Jwt\").Get<JwtOptions>()!;\nbuilder.Services.AddAuthentication()\n    .AddJwtBearer(options => options.TokenValidationParameters = new TokenValidationParameters { ValidIssuer = jwt.Issuer });\nvar app = builder.Build();\napp.Run();\n"));
        var jwtJoiner = Joiner.Over(jwtShop.Root);
        Run(jwtShop, step => { jwtJoiner = step; step.Programs(jwtShop["Host/Host.csproj"], [Module("Identity")]); return true; });
        var jwtDo = jwtJoiner.MoveDo("Identity/Program.cs:5", "Module.ConfigureServices in Identity/Module.cs:7");
        await Assert.That(jwtDo).IsEqualTo(
            "Move the statements at Identity/Program.cs:4 — join moves it there too — and at Identity/Program.cs:5 and the statements that read 'jwt' (at Identity/Program.cs:6) into Module.ConfigureServices in Identity/Module.cs:7, at its end (after Identity/Module.cs:10), in the program's order, out of the service's program; then run join again.");
    }


    [Test]
    public async Task TheSolutionsGenericMethod_OfATypeParameterReceiver_IsTheSolutions_NotAPackages()
    {
        // simple-store: "AddServiceDefaults is a package's — the solution's AddServiceDefaults takes TBuilder and
        // other arguments (rule 11: idempotent)" — SimpleStore.ServiceDefaults' AddServiceDefaults<TBuilder>(this TBuilder builder).
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("ServiceDefaults/Extensions.cs", "public static class Extensions\n{\n    public static TBuilder AddServiceDefaults<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder => builder;\n}\n"),
            ("Catalog/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.AddServiceDefaults();\nvar app = builder.Build();\napp.Run();\n"));

        var (held, _, report) = Run(fixture, joiner => joiner.Programs(fixture["Host/Host.csproj"], [Module("Catalog")]));

        await Assert.That(held).IsTrue();
        await Assert.That(report.Said()).DoesNotContain(note => note.Contains("AddServiceDefaults is a package's", StringComparison.Ordinal));
    }

    [Test]
    public async Task TheSolutionsMethodWithAParamsArray_CalledWithMoreArguments_IsTheSolutions_NotAPackages()
    {
        // progcoder: AddMessageBroker(this IServiceCollection services, IConfiguration cfg, params string[] names)
        // called with six names was "a package's (rule 11: idempotent)" — its second AddMassTransit stops the start.
        using var fixture = new Fixture(
            ("Host/Program.cs", HostProgram),
            ("Shared/Extentions.cs", "public static class Extentions\n{\n    public static IServiceCollection AddMessageBroker(\n        this IServiceCollection services,\n        IConfiguration cfg,\n        params string[] consumerAssemblyNames) => services;\n}\n"),
            ("Catalog/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddMessageBroker(builder.Configuration, \"Catalog.Worker\", \"Catalog.Api\");\nvar app = builder.Build();\napp.Run();\n"));

        var (held, _, report) = Run(fixture, joiner => joiner.Programs(fixture["Host/Host.csproj"], [Module("Catalog")]));

        await Assert.That(held).IsTrue();
        await Assert.That(report.Said()).DoesNotContain(note => note.Contains("AddMessageBroker is a package's", StringComparison.Ordinal));
    }
}
