using System.Diagnostics;

namespace FusionModules.Tool.Tests;

/// <summary>
/// `dotnet modules join` as a user runs it, the tool its own process, over a solution of two web
/// services that do not collide: the host it makes, what a second run does, and that a failure in
/// the middle leaves the tree as it was. The fixture is a git repository, so that "as it was" is
/// git's word, not the test's.
/// </summary>
[NotInParallel("end-to-end")]
public class JoinEndToEndTests
{
    private static readonly string Checkout = Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(Fixture.RepositoryRoot).ToLowerInvariant())))[..8].ToLowerInvariant();

    /// <summary>Alpha and Beta, each a web program with a service of its own and an endpoint of its own; FusionModules referenced as the built assembly.</summary>
    private static Fixture TwoServices()
    {
        static string Program(string name) => $$"""
            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddSingleton<{{name}}Clock>();
            var app = builder.Build();
            app.MapGet("/{{name.ToLowerInvariant()}}", ({{name}}Clock clock) => clock.Now());
            app.Run();

            """;

        static string Clock(string name) => $"internal sealed class {name}Clock\n{{\n    public string Now() => \"{name} 12:00\";\n}}\n";

        const string Reference = """
              <ItemGroup>
                <Reference Include="FusionModules" HintPath="../lib/FusionModules.dll" />
              </ItemGroup>
            """;

        var fixture = new Fixture(
            ("Fx.slnx", Fixture.Solution("Alpha/Alpha.csproj", "Beta/Beta.csproj")),
            (".gitignore", "bin/\nobj/\n"),
            ("Alpha/Alpha.csproj", Fixture.Executable(body: Reference)),
            ("Alpha/Program.cs", Program("Alpha")),
            ("Alpha/Clock.cs", Clock("Alpha")),
            ("Beta/Beta.csproj", Fixture.Executable(body: Reference)),
            ("Beta/Program.cs", Program("Beta")),
            ("Beta/Clock.cs", Clock("Beta")));
        Directory.CreateDirectory(fixture["lib"]);
        File.Copy(FusionModulesAssembly(), fixture["lib/FusionModules.dll"]);
        return fixture;
    }

    [Test]
    public async Task Join_MakesTheHost_And0_AndASecondRunWritesNothing_AndIs0()
    {
        using var fixture = TwoServices();
        var workDirectory = WorkDirectory("twice");
        await GitAsync(fixture.Root, "init", "-q");
        await CommitAsync(fixture.Root, "the services");

        var (exitCode, output, error) = await RunToolAsync(fixture.Root, null, "join", "Fx.slnx", "--host", "Host", "--keep-contexts", "--no-docker", "-q", "--work-dir", workDirectory);

        await Assert.That(exitCode).IsEqualTo(0).Because(output + error[..Math.Min(error.Length, 3000)]);
        await Assert.That(output).Contains("Joined 2 modules in Host/Host.csproj");
        await Assert.That(File.Exists(fixture["Host/Host.csproj"])).IsTrue();
        await Assert.That(await File.ReadAllTextAsync(fixture["Fx.slnx"])).Contains("Host.csproj");
        await Assert.That(await File.ReadAllTextAsync(fixture["Host/Properties/launchSettings.json"])).Contains("Alpha;Beta");
        await Assert.That(File.Exists(fixture["Alpha/Module.cs"])).IsTrue();

        // Each service a library now: its program gone, its project no executable, the host's static assets its own again.
        await Assert.That(File.Exists(fixture["Alpha/Program.cs"])).IsFalse().Because(output);
        await Assert.That(await File.ReadAllTextAsync(fixture["Alpha/Alpha.csproj"])).Contains("Sdk=\"Microsoft.NET.Sdk\"").And.DoesNotContain("OutputType").And.Contains("<AssemblyName>Alpha</AssemblyName>");
        await Assert.That(await File.ReadAllTextAsync(fixture["Host/Host.csproj"])).DoesNotContain("StaticWebAssetsEnabled");
        await CommitAsync(fixture.Root, "joined");

        var again = await RunToolAsync(fixture.Root, null, "join", "Fx.slnx", "--host", "Host", "--keep-contexts", "--no-docker", "-q", "--work-dir", workDirectory);

        await Assert.That(again.ExitCode).IsEqualTo(0).Because(again.Output + again.Error[..Math.Min(again.Error.Length, 3000)]);
        await Assert.That(again.Output).Contains("(nothing written)");
        await Assert.That(await GitAsync(fixture.Root, "status", "--porcelain")).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task Join_IntoAnExistingService_ComparesTheHostWithWhatItComposedItself_And0_Again0()
    {
        // eShop's WebApp: a service with FusionModules taken as the host; its own page, registration and
        // health check were 34 markers "which no service composed after convert".
        using var fixture = TwoServices();
        await File.WriteAllTextAsync(fixture["Beta/Program.cs"], """
            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddSingleton<BetaClock>();
            builder.Services.AddHealthChecks();
            var app = builder.Build();
            app.MapGet("/beta", (BetaClock clock) => clock.Now());
            app.MapHealthChecks("/health");
            app.Run();

            """);
        var workDirectory = WorkDirectory("existing");
        await GitAsync(fixture.Root, "init", "-q");
        await CommitAsync(fixture.Root, "the services");

        var (exitCode, output, error) = await RunToolAsync(fixture.Root, null, "join", "Fx.slnx", "--host", "Beta", "--keep-contexts", "--no-docker", "-q", "--work-dir", workDirectory);

        await Assert.That(exitCode).IsEqualTo(0).Because(output + error[..Math.Min(error.Length, 3000)]);
        await Assert.That(output).DoesNotContain("which no service composed");
        await Assert.That(File.Exists(fixture["Alpha/Program.cs"])).IsFalse().Because(output);
        await Assert.That(await File.ReadAllTextAsync(fixture["Beta/Properties/modules-before-join.json"])).Contains("Beta/Beta.csproj");
        await CommitAsync(fixture.Root, "joined");

        // Again: the host is compared with what it composed before join, not with itself joined.
        var again = await RunToolAsync(fixture.Root, null, "join", "Fx.slnx", "--host", "Beta", "--keep-contexts", "--no-docker", "-q", "--work-dir", workDirectory);
        await Assert.That(again.ExitCode).IsEqualTo(0).Because(again.Output);
        await Assert.That(await GitAsync(fixture.Root, "status", "--porcelain")).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task Join_IntoAHostNotInTheSolution_AddsItToTheSolution_And0()
    {
        // run-aspnetcore, progcoder (round 4): a host made by hand and not in the solution was
        // "no host of this project" at verify, after a whole build and probe.
        using var fixture = TwoServices();
        Directory.CreateDirectory(fixture["Gate"]);
        await File.WriteAllTextAsync(fixture["Gate/Gate.csproj"], Fixture.Executable());
        await File.WriteAllTextAsync(fixture["Gate/Program.cs"], "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.Run();\n");
        var workDirectory = WorkDirectory("outside");

        var (exitCode, output, error) = await RunToolAsync(fixture.Root, null, "join", "Fx.slnx", "--host", "Gate/Gate.csproj", "--keep-contexts", "--no-docker", "--work-dir", workDirectory);

        await Assert.That(exitCode).IsEqualTo(0).Because(output + error[..Math.Min(error.Length, 3000)]);
        await Assert.That(output).Contains("Fx.slnx: Gate/Gate.csproj added — the host was not in the solution");
        await Assert.That(await File.ReadAllTextAsync(fixture["Fx.slnx"])).Contains("Gate/Gate.csproj");
    }

    [Test]
    public async Task Join_AFailureInTheMiddle_Is2_AndLeavesTheTreeAsItWas()
    {
        using var fixture = TwoServices();
        var workDirectory = WorkDirectory("fault");
        await GitAsync(fixture.Root, "init", "-q");
        await CommitAsync(fixture.Root, "the services");

        // convert's result is its own step, written before join's begin: the tree from here is that.
        var converted = await RunToolAsync(fixture.Root, null, "convert", "Fx.slnx", "--keep-contexts", "--no-docker", "-q", "--work-dir", workDirectory);
        await Assert.That(converted.ExitCode).IsEqualTo(0).Because(converted.Output);
        await CommitAsync(fixture.Root, "converted");

        var (exitCode, output, error) = await RunToolAsync(fixture.Root, ("FUSION_MODULES_JOIN_TEST_FAULT", "verify"), "join", "Fx.slnx", "--host", "Host", "--keep-contexts", "--no-docker", "-q", "--work-dir", workDirectory);

        await Assert.That(exitCode).IsEqualTo(2).Because(output + error[..Math.Min(error.Length, 3000)]);
        await Assert.That(output).Contains("join internal: InvalidOperationException: a fault at 'verify'");
        await Assert.That(await GitAsync(fixture.Root, "status", "--porcelain")).IsEqualTo(string.Empty);
        await Assert.That(Directory.Exists(fixture["Host"])).IsFalse();
    }

    [Test]
    public async Task Join_OfServicesNotConverted_AFailureAfterConvert_Is2_AndGitStatusIsEmpty()
    {
        // progcoder 19: join ran convert ("Wrote 30 files"), then ended 2 — convert's files stayed on
        // disk. Now convert's result is held with join's: on 2 nothing is written, convert's neither.
        using var fixture = TwoServices();
        var workDirectory = WorkDirectory("held");
        await GitAsync(fixture.Root, "init", "-q");
        await CommitAsync(fixture.Root, "the services");

        var (exitCode, output, error) = await RunToolAsync(fixture.Root, ("FUSION_MODULES_JOIN_TEST_FAULT", "verify"), "join", "Fx.slnx", "--host", "Host", "--keep-contexts", "--no-docker", "-q", "--work-dir", workDirectory);

        await Assert.That(exitCode).IsEqualTo(2).Because(output + error[..Math.Min(error.Length, 3000)]);
        await Assert.That(output).Contains("join internal: InvalidOperationException: a fault at 'verify'");
        await Assert.That(output).DoesNotContain("Wrote ");
        await Assert.That(await GitAsync(fixture.Root, "status", "--porcelain", "--untracked-files=all")).IsEqualTo(string.Empty);
        await Assert.That(File.Exists(fixture["Alpha/Module.cs"])).IsFalse();

        // And the run that holds writes both: convert's module and join's host.
        var joined = await RunToolAsync(fixture.Root, null, "join", "Fx.slnx", "--host", "Host", "--keep-contexts", "--no-docker", "-q", "--work-dir", workDirectory);
        await Assert.That(joined.ExitCode).IsEqualTo(0).Because(joined.Output + joined.Error[..Math.Min(joined.Error.Length, 3000)]);
        await Assert.That(File.Exists(fixture["Alpha/Module.cs"])).IsTrue();
        await Assert.That(File.Exists(fixture["Host/Host.csproj"])).IsTrue();
    }

    [Test]
    public async Task Join_APublicController_IsMadeInternal_AndTheHostStillServesIt()
    {
        // eShop's and MultiShop's controllers: public in a program, internal in a module, and MVC told
        // to find them there (MOD0001's fix, then MOD0011's) — else the host answers 404.
        using var fixture = new Fixture(
            ("Fx.slnx", Fixture.Solution("Orders/Orders.csproj")),
            (".gitignore", "bin/\nobj/\n"),
            ("Orders/Orders.csproj", Fixture.Executable(body: """
                  <ItemGroup>
                    <Reference Include="FusionModules" HintPath="../lib/FusionModules.dll" />
                  </ItemGroup>
                """)),
            ("Orders/Program.cs", """
                using Orders;

                var builder = WebApplication.CreateBuilder(args);
                builder.Services.AddSingleton<OrdersClock>();
                builder.Services.AddControllers();
                var app = builder.Build();
                app.MapControllers();
                app.Run();

                """),
            ("Orders/OrdersController.cs", """
                using Microsoft.AspNetCore.Mvc;

                namespace Orders;

                [ApiController]
                public class OrdersController(OrdersClock clock) : ControllerBase
                {
                    [HttpGet("/orders/count")]
                    public string Count() => clock.Now();
                }

                public sealed class OrdersClock
                {
                    public string Now() => "3";
                }

                """),
            ("Orders/ShipmentsController.cs", """
                using Microsoft.AspNetCore.Mvc;

                namespace Orders;

                [ApiController]
                public class ShipmentsController : ControllerBase
                {
                    [HttpGet("/orders/shipments")]
                    public string Count() => "0";
                }

                """));
        Directory.CreateDirectory(fixture["lib"]);
        File.Copy(FusionModulesAssembly(), fixture["lib/FusionModules.dll"]);
        var workDirectory = WorkDirectory("controller");

        var (exitCode, output, error) = await RunToolAsync(fixture.Root, null, "join", "Fx.slnx", "--host", "Host", "--keep-contexts", "--no-docker", "-q", "--work-dir", workDirectory);

        await Assert.That(exitCode).IsEqualTo(0).Because(output + error[..Math.Min(error.Length, 3000)]);
        await Assert.That(File.Exists(fixture["Orders/Program.cs"])).IsFalse().Because(output);
        await Assert.That(await File.ReadAllTextAsync(fixture["Orders/OrdersController.cs"])).Contains("internal class OrdersController").Because(output);
        await Assert.That(await File.ReadAllTextAsync(fixture["Host/Program.cs"])).Contains("AddControllers()").And.Contains("MapControllers()");

        // MultiShop's WebUI: MOD0011's fix once a module, not once a controller.
        var module = await File.ReadAllTextAsync(fixture["Orders/Module.cs"]);
        await Assert.That(System.Text.RegularExpressions.Regex.Count(module, @"AddApplicationPart\(")).IsEqualTo(1).Because(module);
    }

    [Test]
    public async Task Join_OneKeyWithTwoValues_Is2_WithBothPlaces_AndWritesNothing()
    {
        using var fixture = TwoServices();
        await File.WriteAllTextAsync(fixture["Alpha/appsettings.json"], "{\n  \"Site\": {\n    \"Title\": \"Alpha\"\n  }\n}\n");
        await File.WriteAllTextAsync(fixture["Beta/appsettings.json"], "{\n  \"Site\": { \"Title\": \"Beta\" }\n}\n");
        var workDirectory = WorkDirectory("keys");
        await GitAsync(fixture.Root, "init", "-q");
        await CommitAsync(fixture.Root, "the services");
        var converted = await RunToolAsync(fixture.Root, null, "convert", "Fx.slnx", "--keep-contexts", "--no-docker", "-q", "--work-dir", workDirectory);
        await Assert.That(converted.ExitCode).IsEqualTo(0).Because(converted.Output);
        await CommitAsync(fixture.Root, "converted");

        var (exitCode, output, error) = await RunToolAsync(fixture.Root, null, "join", "Fx.slnx", "--host", "Host", "--keep-contexts", "--no-docker", "-q", "--work-dir", workDirectory);

        await Assert.That(exitCode).IsEqualTo(2).Because(output + error[..Math.Min(error.Length, 3000)]);
        await Assert.That(output).Contains("Alpha/appsettings.json(3,1): join settings: Site:Title is 'Alpha' here");
        await Assert.That(output).Contains("'Beta' in Beta/appsettings.json:2 (Beta)").And.Contains("Make each module read the value of Site:Title it needs");
        await Assert.That(await GitAsync(fixture.Root, "status", "--porcelain")).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task Join_AModulesWwwroot_IsServedByTheHost_AtItsAddress()
    {
        // MultiShop's web front: its wwwroot served where it was, by the host, once the service is a library.
        using var fixture = TwoServices();
        fixture.Write("Alpha/wwwroot/alpha.txt", "alpha");
        await File.WriteAllTextAsync(fixture["Alpha/Program.cs"], (await File.ReadAllTextAsync(fixture["Alpha/Program.cs"])).Replace("var app = builder.Build();\n", "var app = builder.Build();\napp.UseStaticFiles();\n", StringComparison.Ordinal));
        var workDirectory = WorkDirectory("static");

        var (exitCode, output, error) = await RunToolAsync(fixture.Root, null, "join", "Fx.slnx", "--host", "Host", "--keep-contexts", "--no-docker", "-q", "--work-dir", workDirectory);

        await Assert.That(exitCode).IsEqualTo(0).Because(output + error[..Math.Min(error.Length, 3000)]);
        await Assert.That(await File.ReadAllTextAsync(fixture["Alpha/Alpha.csproj"])).Contains("Microsoft.NET.Sdk.Razor").And.Contains("<StaticWebAssetBasePath>/</StaticWebAssetBasePath>");
        await Assert.That(await File.ReadAllTextAsync(fixture["Host/Program.cs"])).Contains("app.UseStaticFiles();");

        var build = await RunAsync("dotnet", fixture.Root, "build", "Fx.slnx", "-nologo", "-v:q");
        await Assert.That(build.ExitCode).IsEqualTo(0).Because(build.Output);
        var port = FreePort();
        var start = new ProcessStartInfo("dotnet") { WorkingDirectory = fixture["Host"], RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        start.ArgumentList.Add(Path.Combine("bin", "Debug", "net10.0", "Host.dll"));
        start.Environment["ASPNETCORE_URLS"] = $"http://127.0.0.1:{port}";
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
        start.Environment["ASPNETCORE_HOSTINGSTARTUPASSEMBLIES"] = "Alpha;Beta";
        using var host = Process.Start(start)!;
        try
        {
            using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
            string? body = null;
            for (var attempt = 0; attempt < 60 && body is null; attempt++)
            {
                try
                {
                    using var response = await client.GetAsync(new Uri("/alpha.txt", UriKind.Relative));
                    body = response.IsSuccessStatusCode ? await response.Content.ReadAsStringAsync() : $"{(int)response.StatusCode}";
                }
                catch (HttpRequestException)
                {
                    await Task.Delay(500);
                }
            }

            await Assert.That(body).IsEqualTo("alpha");
        }
        finally
        {
            host.Kill(entireProcessTree: true);
            await host.WaitForExitAsync();
        }
    }

    [Test]
    public async Task Join_ThatWrites_PlacesItsLinesAtTheHostsProgram_NotAtTheProgramItDeleted()
    {
        // mgms (round 8, Д6; narrow pass 2): "UseMinigmzForwardedHeaders runs twice — at admin/Program.cs:32", a program join
        // had deleted; its statement stood in the host's program join wrote.
        using var fixture = TwoServices();
        await File.WriteAllTextAsync(fixture["Alpha/Program.cs"], (await File.ReadAllTextAsync(fixture["Alpha/Program.cs"])).Replace("var app = builder.Build();\n", "var app = builder.Build();\napp.UseHttpsRedirection();\n", StringComparison.Ordinal));
        var workDirectory = WorkDirectory("places");
        var reportFile = Path.Combine(workDirectory, "join.json");

        var (exitCode, output, error) = await RunToolAsync(fixture.Root, null, "join", "Fx.slnx", "--host", "Host", "--keep-contexts", "--no-docker", "-q", "--work-dir", workDirectory, "--report", reportFile);

        await Assert.That(exitCode).IsEqualTo(0).Because(output + error[..Math.Min(error.Length, 3000)]);
        await Assert.That(File.Exists(fixture["Alpha/Program.cs"])).IsFalse();
        var notes = System.Text.Json.JsonElement.Parse(await File.ReadAllTextAsync(reportFile)).GetProperty("notes").EnumerateArray().Select(note => note.GetString()!).ToList();
        var line = notes.Single(note => note.Contains("UseHttpsRedirection is the host's pipeline now", StringComparison.Ordinal));
        var hostLines = (await File.ReadAllLinesAsync(fixture["Host/Program.cs"])).ToList();
        await Assert.That(line).StartsWith($"Host/Program.cs:{(hostLines.FindIndex(text => text.Contains("app.UseHttpsRedirection();", StringComparison.Ordinal)) + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)}: ");
        await Assert.That(notes).All(note => !System.Text.RegularExpressions.Regex.IsMatch(note, @"Alpha/Program\.cs:\d")).Because(string.Join("\n", notes));
    }

    [Test]
    public async Task Join_WhatTheHostComposesOtherwise_IsAMarker_And1_Again1AndNothingWritten_ConvertKeepsIt_FixedIs0()
    {
        // A registration that depends on the application's name: Alpha's in the service, the host's once joined.
        using var fixture = TwoServices();
        await File.WriteAllTextAsync(fixture["Alpha/Program.cs"], """
            var builder = WebApplication.CreateBuilder(args);
            if (builder.Environment.ApplicationName == "Alpha")
            {
                builder.Services.AddSingleton<AlphaClock>();
            }

            var app = builder.Build();
            app.MapGet("/alpha", (IServiceProvider services) => services.GetService<AlphaClock>()?.Now() ?? "none");
            app.Run();

            """);
        var workDirectory = WorkDirectory("markers");
        await GitAsync(fixture.Root, "init", "-q");
        await CommitAsync(fixture.Root, "the services");

        var (exitCode, output, error) = await RunToolAsync(fixture.Root, null, "join", "Fx.slnx", "--host", "Host", "--keep-contexts", "--no-docker", "-q", "--work-dir", workDirectory);

        await Assert.That(exitCode).IsEqualTo(1).Because(output + error[..Math.Min(error.Length, 3000)]);
        await Assert.That(output).Contains("join-registration");
        var module = await File.ReadAllTextAsync(fixture["Alpha/Module.cs"]);
        await Assert.That(module).Contains("// MODULE-JOIN(join-registration): The joined host does not compose registration");
        await Assert.That(module).Contains("Then delete this comment.");
        await Assert.That(module.IndexOf("MODULE-JOIN(join-registration)", StringComparison.Ordinal)).IsLessThan(module.IndexOf("AddSingleton<AlphaClock>", StringComparison.Ordinal));
        var markers = await RunToolAsync(fixture.Root, null, "markers", "--json");
        await Assert.That(markers.Output).Contains("\"kind\": \"join-registration\"");
        await CommitAsync(fixture.Root, "joined, a marker");

        // Again: the same code, nothing written.
        var again = await RunToolAsync(fixture.Root, null, "join", "Fx.slnx", "--host", "Host", "--keep-contexts", "--no-docker", "-q", "--work-dir", workDirectory);
        await Assert.That(again.ExitCode).IsEqualTo(1).Because(again.Output);
        await Assert.That(again.Output).Contains("(nothing written)");
        await Assert.That(await GitAsync(fixture.Root, "status", "--porcelain")).IsEqualTo(string.Empty);

        // convert over the joined solution leaves join's marker alone.
        await RunToolAsync(fixture.Root, null, "convert", "Fx.slnx", "--keep-contexts", "--no-docker", "-q", "--work-dir", workDirectory);
        await Assert.That(await File.ReadAllTextAsync(fixture["Alpha/Module.cs"])).Contains("MODULE-JOIN(join-registration)");
        await GitAsync(fixture.Root, "checkout", "--", ".");

        // The cause fixed — the registration unconditional —, the marker goes, and join is 0.
        await File.WriteAllTextAsync(fixture["Alpha/Module.cs"], (await File.ReadAllTextAsync(fixture["Alpha/Module.cs"])).Replace("if (builder.Environment.ApplicationName == \"Alpha\")", "if (builder.Environment.ApplicationName.Length > 0)", StringComparison.Ordinal));
        var fixedRun = await RunToolAsync(fixture.Root, null, "join", "Fx.slnx", "--host", "Host", "--keep-contexts", "--no-docker", "-q", "--work-dir", workDirectory);
        await Assert.That(fixedRun.ExitCode).IsEqualTo(0).Because(fixedRun.Output);
        await Assert.That(await File.ReadAllTextAsync(fixture["Alpha/Module.cs"])).DoesNotContain("MODULE-JOIN");
    }

    [Test]
    public async Task Join_WhatTheHostItMadeComposesMoreOften_IsAMarker_And1_Again1WithTheSameMarker_AndNothingWritten()
    {
        // mgms, progcoder (round 8's regression, run 2): the rerun's convert probes the host the first run made — a
        // program of its own now — and took what it composes for a service's, so "more often than any service did"
        // no longer held: the markers went (mgms' /alive and /health, progcoder's IBasketRepository), mgms was 0.
        using var fixture = TwoServices();
        foreach (var name in new[] { "Alpha", "Beta" })
        {
            await File.WriteAllTextAsync(fixture[$"{name}/Program.cs"], (await File.ReadAllTextAsync(fixture[$"{name}/Program.cs"]))
                .Replace("var app", "builder.Services.AddHealthChecks();\nvar app", StringComparison.Ordinal)
                .Replace("app.Run();", name == "Alpha"
                    ? "app.MapHealthChecks(\"/health\");\napp.Run();"
                    : "app.MapHealthChecks(\"/health\", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions());\napp.Run();", StringComparison.Ordinal));
        }

        var workDirectory = WorkDirectory("rerun");
        await GitAsync(fixture.Root, "init", "-q");
        await CommitAsync(fixture.Root, "the services");

        var (exitCode, output, error) = await RunToolAsync(fixture.Root, null, "join", "Fx.slnx", "--host", "Host", "--keep-contexts", "--no-docker", "-q", "--work-dir", workDirectory);

        await Assert.That(exitCode).IsEqualTo(1).Because(output + error[..Math.Min(error.Length, 3000)]);
        await Assert.That(output).Contains("join-endpoint");
        var first = (await RunToolAsync(fixture.Root, null, "markers")).Output;
        await Assert.That(first).Contains("/health");
        await CommitAsync(fixture.Root, "joined, a marker");

        var again = await RunToolAsync(fixture.Root, null, "join", "Fx.slnx", "--host", "Host", "--keep-contexts", "--no-docker", "-q", "--work-dir", workDirectory);

        await Assert.That(again.ExitCode).IsEqualTo(1).Because(again.Output + again.Error[..Math.Min(again.Error.Length, 3000)]);
        await Assert.That(again.Output).Contains("(nothing written)");
        await Assert.That(await GitAsync(fixture.Root, "status", "--porcelain")).IsEqualTo(string.Empty);
        await Assert.That((await RunToolAsync(fixture.Root, null, "markers")).Output).IsEqualTo(first);
    }

    [Test]
    public async Task Join_ADefaultSchemeMarker_NamesTheSchemesPlaceInTheHost_AndTheRerunWritesItWordForWord()
    {
        // eShop (round 8's regression, run 2): the services' programs deleted, the rerun named basket-api's Bearer at "its
        // service as convert's inventory read it" instead of its file and line, and rewrote each default-scheme marker.
        using var fixture = TwoServices();
        await File.WriteAllTextAsync(fixture["Alpha/Program.cs"], """
            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddAuthentication("AlphaCookies").AddCookie("AlphaCookies");
            builder.Services.AddAuthorization();
            builder.Services.AddSingleton<AlphaClock>();
            var app = builder.Build();
            app.MapGet("/alpha", (AlphaClock clock) => clock.Now()).RequireAuthorization();
            app.Run();

            """);
        // Usings the host does not use: join gives them to its program and takes them out — simple-store D3 (c9): each
        // service's place in the baseline was its line before that, 24 lines down.
        await File.WriteAllTextAsync(fixture["Beta/Program.cs"], """
            using System.Globalization;
            using System.Net;
            using System.Text;
            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddAuthentication("BetaCookies").AddCookie("BetaCookies");
            builder.Services.AddSingleton<BetaClock>();
            var app = builder.Build();
            app.MapGet("/beta", (BetaClock clock) => clock.Now());
            app.Run();

            """);
        var workDirectory = WorkDirectory("scheme-rerun");
        await GitAsync(fixture.Root, "init", "-q");
        await CommitAsync(fixture.Root, "the services");

        var (exitCode, output, error) = await RunToolAsync(fixture.Root, null, "join", "Fx.slnx", "--host", "Host", "--keep-contexts", "--no-docker", "-q", "--work-dir", workDirectory);

        await Assert.That(exitCode).IsEqualTo(1).Because(output + error[..Math.Min(error.Length, 3000)]);
        var first = (await RunToolAsync(fixture.Root, null, "markers", "--json")).Output;
        await Assert.That(first).Contains("\"kind\": \"join-default-scheme\"");
        await Assert.That(first).Contains("Alpha's was AlphaCookies (Host/Program.cs:");
        await Assert.That(await File.ReadAllTextAsync(fixture["Host/Properties/modules-before-join.json"])).Contains("Host/Program.cs:");

        // Each place, in the baseline and in the marker, is the line of its statement in the host's program as written.
        var hostLines = await File.ReadAllLinesAsync(fixture["Host/Program.cs"]);
        var baselineText = await File.ReadAllTextAsync(fixture["Host/Properties/modules-before-join.json"]);
        var stored = System.Text.RegularExpressions.Regex.Matches(baselineText, @"""defaultSchemeOrigin"": ""Host/Program.cs:(?<line>\d+)""").Select(match => int.Parse(match.Groups["line"].Value, System.Globalization.CultureInfo.InvariantCulture)).ToList();
        await Assert.That(stored.Count).IsGreaterThan(0).Because(baselineText);
        foreach (var line in stored)
        {
            await Assert.That(hostLines[line - 1]).Contains("AddAuthentication(").Because($"line {line} of {string.Join(" | ", hostLines)}");
        }

        var named = System.Text.RegularExpressions.Regex.Matches(first, @"\(Host/Program.cs:(?<line>\d+)\)").Select(match => int.Parse(match.Groups["line"].Value, System.Globalization.CultureInfo.InvariantCulture)).ToList();
        await Assert.That(named.Count).IsGreaterThan(0).Because(first);
        foreach (var line in named)
        {
            await Assert.That(hostLines[line - 1]).Contains("AddAuthentication(").Because($"line {line} of {string.Join(" | ", hostLines)}");
        }

        await CommitAsync(fixture.Root, "joined, a marker");

        var again = await RunToolAsync(fixture.Root, null, "join", "Fx.slnx", "--host", "Host", "--keep-contexts", "--no-docker", "-q", "--work-dir", workDirectory);

        await Assert.That(again.ExitCode).IsEqualTo(1).Because(again.Output + again.Error[..Math.Min(again.Error.Length, 3000)]);
        await Assert.That(again.Output).Contains("(nothing written)").Because(await GitAsync(fixture.Root, "diff"));
        await Assert.That(await GitAsync(fixture.Root, "status", "--porcelain")).IsEqualTo(string.Empty);
        await Assert.That((await RunToolAsync(fixture.Root, null, "markers", "--json")).Output).IsEqualTo(first);
    }

    [Test]
    public async Task Join_WhatItMovesIntoTheModule_AfterAStatementThatChangesItsScheme_Is2_NamingBoth_AndTheDoNamesItAhead()
    {
        // simple-store D1 (c9): verify's Do put `var jwt` and AddAuthentication(Bearer defaults) "at its end" of Identity's
        // ConfigureServices; the next join wrote AddIdentity (Program.cs:18, before them in the program) after them, and
        // Identity's default scheme became Identity.Application — exit 0, not a line.
        using var fixture = TwoServices();
        await File.WriteAllTextAsync(fixture["Alpha/Program.cs"], """
            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddSingleton<AlphaClock>();
            builder.Services.AddAuthentication(options => options.DefaultAuthenticateScheme = AlphaSchemes.Identity).AddCookie(AlphaSchemes.Identity);
            var alpha = new AlphaOptions();
            builder.Services.AddAuthentication(options =>
            {
                options.DefaultAuthenticateScheme = "AlphaCookies";
                options.DefaultChallengeScheme = "AlphaCookies";
                options.DefaultScheme = "AlphaCookies";
            }).AddCookie("AlphaCookies", cookie => cookie.Cookie.Name = alpha.Cookie);
            builder.Services.AddAuthorization();
            var app = builder.Build();
            app.MapGet("/alpha", (AlphaClock clock) => clock.Now()).RequireAuthorization();
            app.Run();

            """);
        await File.WriteAllTextAsync(fixture["Alpha/Identity.cs"], "internal static class AlphaSchemes\n{\n    public const string Identity = \"AlphaIdentity\";\n}\n\ninternal sealed class AlphaOptions\n{\n    public string Cookie { get; set; } = \"alpha\";\n}\n");
        var workDirectory = WorkDirectory("module-order");
        await GitAsync(fixture.Root, "init", "-q");
        await CommitAsync(fixture.Root, "the services");
        var converted = await RunToolAsync(fixture.Root, null, "convert", "Fx.slnx", "--keep-contexts", "--no-docker", "-q", "--work-dir", workDirectory);
        await Assert.That(converted.ExitCode).IsEqualTo(0).Because(converted.Output);
        await CommitAsync(fixture.Root, "converted");

        // The host does not compile AlphaOptions: its Do names AddIdentity, which join moves into the module, ahead of it.
        var first = await RunToolAsync(fixture.Root, null, "join", "Fx.slnx", "--host", "Host", "--keep-contexts", "--no-docker", "-q", "--work-dir", workDirectory);
        await Assert.That(first.ExitCode).IsEqualTo(2).Because(first.Output);
        await Assert.That(first.Output).Contains("Do: Move the statements at Alpha/Program.cs:4 — join moves it there too — and at Alpha/Program.cs:5 and the statements that read 'alpha' (at Alpha/Program.cs:6)");
        await Assert.That(first.Output).Contains(", in the program's order, out of the service's program; then run join again.");

        // Done as the round's Do said: `var alpha` and AddAuthentication at the end of ConfigureServices, the earlier one left to join.
        var program = await File.ReadAllTextAsync(fixture["Alpha/Program.cs"]);
        var start = program.IndexOf("var alpha", StringComparison.Ordinal);
        var end = program.IndexOf("builder.Services.AddAuthorization", StringComparison.Ordinal);
        var moved = program[start..end].TrimEnd();
        await File.WriteAllTextAsync(fixture["Alpha/Program.cs"], program.Remove(start, end - start));
        var module = await File.ReadAllTextAsync(fixture["Alpha/Module.cs"]);
        var method = module.IndexOf("void ConfigureServices(", StringComparison.Ordinal);
        await Assert.That(method).IsGreaterThan(0).Because(module);
        var close = module.IndexOf("\n    }", method, StringComparison.Ordinal) + 1;
        await File.WriteAllTextAsync(fixture["Alpha/Module.cs"], module.Insert(close, "\n        " + moved.Replace("\n", "\n        ", StringComparison.Ordinal) + "\n"));
        await CommitAsync(fixture.Root, "the scheme in the module");

        var second = await RunToolAsync(fixture.Root, null, "join", "Fx.slnx", "--host", "Host", "--keep-contexts", "--no-docker", "-q", "--work-dir", workDirectory);

        await Assert.That(second.ExitCode).IsEqualTo(2).Because(second.Output);
        await Assert.That(second.Output).Contains("Alpha/Program.cs(4,1): join program: join writes the statement at Alpha/Program.cs:4 into Module.ConfigureServices").Because(second.Output);
        await Assert.That(second.Output).Contains("at its end, after Alpha/Module.cs:").Because(second.Output);
        await Assert.That(await GitAsync(fixture.Root, "status", "--porcelain")).IsEqualTo(string.Empty);

        // Done as it says: AddIdentity ahead of them, by hand; join has nothing of the program to put after them.
        program = await File.ReadAllTextAsync(fixture["Alpha/Program.cs"]);
        const string Identity = "builder.Services.AddAuthentication(options => options.DefaultAuthenticateScheme = AlphaSchemes.Identity).AddCookie(AlphaSchemes.Identity);";
        await File.WriteAllTextAsync(fixture["Alpha/Program.cs"], program.Replace(Identity + "\n", string.Empty, StringComparison.Ordinal));
        module = await File.ReadAllTextAsync(fixture["Alpha/Module.cs"]);
        await File.WriteAllTextAsync(fixture["Alpha/Module.cs"], module.Replace("        var alpha", "        " + Identity + "\n        var alpha", StringComparison.Ordinal));
        await CommitAsync(fixture.Root, "AddIdentity ahead");

        var third = await RunToolAsync(fixture.Root, null, "join", "Fx.slnx", "--host", "Host", "--keep-contexts", "--no-docker", "-q", "--work-dir", workDirectory);

        await Assert.That(third.ExitCode).IsEqualTo(0).Because(third.Output + third.Error[..Math.Min(third.Error.Length, 3000)]);
        var written = await File.ReadAllTextAsync(fixture["Alpha/Module.cs"]);
        await Assert.That(written.IndexOf("AlphaSchemes.Identity", StringComparison.Ordinal)).IsLessThan(written.IndexOf("\"AlphaCookies\"", StringComparison.Ordinal));
    }

    [Test]
    public async Task Join_AnEndpointsPolicyObject_OfTheSameRequirement_IsTheSameEndpoint_And0()
    {
        // eShop, join 06: the module's RequireAuthorization() rewritten as RequireAuthorization(policy =>
        // policy.AddAuthenticationSchemes(…).RequireAuthenticatedUser()) was "(…; authenticated, policy-object)" against the
        // service's "(…; authenticated)": 20 join-endpoint markers, where [Authorize(AuthenticationSchemes = …)] was accepted.
        using var fixture = TwoServices();
        await File.WriteAllTextAsync(fixture["Alpha/Program.cs"], """
            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddSingleton<AlphaClock>();
            builder.Services.AddAuthentication().AddCookie();
            builder.Services.AddAuthorization();
            var app = builder.Build();
            app.MapGet("/alpha", (AlphaClock clock) => clock.Now()).RequireAuthorization();
            app.Run();

            """);
        var workDirectory = WorkDirectory("policy");
        await GitAsync(fixture.Root, "init", "-q");
        await CommitAsync(fixture.Root, "the services");

        var (exitCode, output, error) = await RunToolAsync(fixture.Root, null, "join", "Fx.slnx", "--host", "Host", "--keep-contexts", "--no-docker", "-q", "--work-dir", workDirectory);
        await Assert.That(exitCode).IsEqualTo(0).Because(output + error[..Math.Min(error.Length, 3000)]);
        await CommitAsync(fixture.Root, "joined");

        var endpoint = Directory.EnumerateFiles(fixture.Root, "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Single(file => File.ReadAllText(file).Contains(".RequireAuthorization()", StringComparison.Ordinal));
        await File.WriteAllTextAsync(endpoint, (await File.ReadAllTextAsync(endpoint)).Replace(".RequireAuthorization()",
            ".RequireAuthorization(policy => policy.AddAuthenticationSchemes(\"Cookies\").RequireAuthenticatedUser())", StringComparison.Ordinal));
        await CommitAsync(fixture.Root, "the endpoint's policy object");

        var again = await RunToolAsync(fixture.Root, null, "join", "Fx.slnx", "--host", "Host", "--keep-contexts", "--no-docker", "--work-dir", workDirectory);

        await Assert.That(again.ExitCode).IsEqualTo(0).Because(again.Output + again.Error[..Math.Min(again.Error.Length, 3000)]);
        await Assert.That(again.Output).DoesNotContain("join-endpoint");
        await Assert.That(again.Output).Contains("endpoint GET /alpha: authenticated by the service's default scheme, now by the module's own (schemes=Cookies) — one authentication");
        await Assert.That(await GitAsync(fixture.Root, "status", "--porcelain")).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task Join_AHostThatDoesNotStart_OnACollisionOnlyItHas_Is2_AtBothRegistrations_AndWritesNothing()
    {
        // Alpha registers its greeter only where the application is not Alpha: no collision the services
        // had, so convert has none to settle; in one host, both modules register Shared.IGreeter otherwise.
        const string Reference = """
              <ItemGroup>
                <Reference Include="FusionModules" HintPath="../lib/FusionModules.dll" />
                <ProjectReference Include="../Shared/Shared.csproj" />
              </ItemGroup>
            """;
        static string Program(string name, string condition) => $$"""
            using Shared;

            var builder = WebApplication.CreateBuilder(args);
            {{condition}}{
                builder.Services.AddSingleton<IGreeter, {{name}}Greeter>();
            }

            var app = builder.Build();
            app.MapGet("/{{name.ToLowerInvariant()}}", (IServiceProvider services) => services.GetService<IGreeter>()?.Hello() ?? "none");
            app.Run();

            """;
        static string Greeter(string name) => $"using Shared;\n\ninternal sealed class {name}Greeter : IGreeter\n{{\n    public string Hello() => \"{name}\";\n}}\n";
        using var fixture = new Fixture(
            ("Fx.slnx", Fixture.Solution("Shared/Shared.csproj", "Alpha/Alpha.csproj", "Beta/Beta.csproj")),
            (".gitignore", "bin/\nobj/\n"),
            ("Shared/Shared.csproj", Fixture.Project()),
            ("Shared/IGreeter.cs", "namespace Shared;\n\npublic interface IGreeter\n{\n    string Hello();\n}\n"),
            ("Alpha/Alpha.csproj", Fixture.Executable(body: Reference)),
            ("Alpha/Program.cs", Program("Alpha", "if (builder.Environment.ApplicationName != \"Alpha\")\n")),
            ("Alpha/Greeter.cs", Greeter("Alpha")),
            ("Beta/Beta.csproj", Fixture.Executable(body: Reference)),
            ("Beta/Program.cs", Program("Beta", "if (builder.Environment.ApplicationName.Length > 0)\n")),
            ("Beta/Greeter.cs", Greeter("Beta")));
        Directory.CreateDirectory(fixture["lib"]);
        File.Copy(FusionModulesAssembly(), fixture["lib/FusionModules.dll"]);
        var workDirectory = WorkDirectory("collision");
        await GitAsync(fixture.Root, "init", "-q");
        await CommitAsync(fixture.Root, "the services");
        var converted = await RunToolAsync(fixture.Root, null, "convert", "Fx.slnx", "--keep-contexts", "--no-docker", "-q", "--work-dir", workDirectory);
        await Assert.That(converted.ExitCode).IsEqualTo(0).Because(converted.Output);
        await CommitAsync(fixture.Root, "converted");

        // convert keeps a registration of a framework type in the program; the host cannot compile it, and says where it goes.
        var first = await RunToolAsync(fixture.Root, null, "join", "Fx.slnx", "--host", "Host", "--keep-contexts", "--no-docker", "-q", "--work-dir", workDirectory);
        await Assert.That(first.ExitCode).IsEqualTo(2).Because(first.Output);
        await Assert.That(first.Output).Contains("into a new override of ConfigureServices in Module, Alpha/Module.cs:");

        // Done as it says: each block in its module's ConfigureServices.
        foreach (var name in new[] { "Alpha", "Beta" })
        {
            var program = await File.ReadAllTextAsync(fixture[$"{name}/Program.cs"]);
            var start = program.IndexOf("if (builder.Environment", StringComparison.Ordinal);
            var end = program.IndexOf('}', start) + 1;
            var block = program[start..end];
            await File.WriteAllTextAsync(fixture[$"{name}/Program.cs"], program.Remove(start, end - start));
            var module = await File.ReadAllTextAsync(fixture[$"{name}/Module.cs"]);
            var body = module.IndexOf('{', module.IndexOf("class Module", StringComparison.Ordinal)) + 1;
            await File.WriteAllTextAsync(fixture[$"{name}/Module.cs"], module.Insert(body, "\n    protected override void ConfigureServices(IHostApplicationBuilder builder)\n    {\n        " + block.Replace("\n", "\n        ", StringComparison.Ordinal) + "\n    }\n"));
        }

        // And a key of two values: a settings problem, which does not keep the start's from this run (round 4, 3.3:
        // progcoder 16–19, simple-store 4 — the build's and the start's problems came a run later).
        await File.WriteAllTextAsync(fixture["Alpha/appsettings.json"], "{\n  \"Site\": { \"Title\": \"Alpha\" }\n}\n");
        await File.WriteAllTextAsync(fixture["Beta/appsettings.json"], "{\n  \"Site\": { \"Title\": \"Beta\" }\n}\n");
        await CommitAsync(fixture.Root, "the registrations in the modules");

        var (exitCode, output, error) = await RunToolAsync(fixture.Root, null, "join", "Fx.slnx", "--host", "Host", "--keep-contexts", "--no-docker", "-q", "--work-dir", workDirectory);

        await Assert.That(exitCode).IsEqualTo(2).Because(output + error[..Math.Min(error.Length, 3000)]);
        await Assert.That(output).Contains("join settings: Site:Title is 'Alpha' here").And.Contains("the copy is built and probed all the same");
        await Assert.That(output).Contains("Alpha/Module.cs(").And.Contains("Beta/Module.cs(");
        await Assert.That(output).Contains("join start: the host does not start: Shared.IGreeter is registered here");
        await Assert.That(output).Contains("Do: Make each module resolve its own IGreeter in the host");
        await Assert.That(await GitAsync(fixture.Root, "status", "--porcelain")).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task Join_ATestProjectOfWebApplicationFactoryOfProgram_StartsTheHostWithItsModule_AndItsTestPasses()
    {
        // eShop's and run-aspnetcore's functional tests: WebApplicationFactory<Program> of the service,
        // which is a module of the host now — ModularWebApplicationFactory<host::Program> with its name.
        using var fixture = TwoServices();
        await File.AppendAllTextAsync(fixture["Alpha/Program.cs"], "\npublic partial class Program;\n");
        fixture.Write("Tests/Tests.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <OutputType>Exe</OutputType>
                <IsTestProject>true</IsTestProject>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="TUnit" Version="1.81.10" />
                <PackageReference Include="Microsoft.AspNetCore.Mvc.Testing" Version="10.0.14" />
                <ProjectReference Include="../Alpha/Alpha.csproj" />
              </ItemGroup>
            </Project>
            """);
        fixture.Write("Tests/AlphaTests.cs", """
            using Microsoft.AspNetCore.Mvc.Testing;

            namespace Tests;

            public sealed class AlphaFactory : WebApplicationFactory<Program>
            {
            }

            public class AlphaTests
            {
                [Test]
                public async Task Alpha_Answers()
                {
                    using var factory = new AlphaFactory();
                    using var client = factory.CreateClient();
                    await Assert.That(await client.GetStringAsync("/alpha")).IsEqualTo("Alpha 12:00");
                }
            }
            """);
        await File.WriteAllTextAsync(fixture["Fx.slnx"], Fixture.Solution("Alpha/Alpha.csproj", "Beta/Beta.csproj", "Tests/Tests.csproj"));
        File.Copy(Path.Combine(Path.GetDirectoryName(FusionModulesAssembly())!, "..", "..", "..", "..", "FusionModules.Testing", "bin", Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(FusionModulesAssembly())!)!), "net10.0", "FusionModules.Testing.dll"), fixture["lib/FusionModules.Testing.dll"]);
        var workDirectory = WorkDirectory("tests");

        var (exitCode, output, error) = await RunToolAsync(fixture.Root, null, "join", "Fx.slnx", "--host", "Host", "--keep-contexts", "--no-docker", "-q", "--work-dir", workDirectory);

        await Assert.That(exitCode).IsEqualTo(0).Because(output + error[..Math.Min(error.Length, 3000)]);
        var tests = await File.ReadAllTextAsync(fixture["Tests/AlphaTests.cs"]);
        await Assert.That(tests).Contains("extern alias host;").And.Contains("ModularWebApplicationFactory<host::Program>").And.Contains("base(\"Alpha\")");
        await Assert.That(await File.ReadAllTextAsync(fixture["Tests/Tests.csproj"])).Contains("Aliases=\"host\"").And.Contains("FusionModules.Testing");

        var run = await RunAsync("dotnet", fixture.Root, "run", "--project", "Tests/Tests.csproj");
        await Assert.That(run.ExitCode).IsEqualTo(0).Because(run.Output);
    }

    [Test]
    public async Task Join_WithoutKeepContexts_Is4_AndSaysWhy()
    {
        using var fixture = TwoServices();

        var (exitCode, _, error) = await RunToolAsync(fixture.Root, null, "join", "Fx.slnx", "--host", "Host");

        await Assert.That(exitCode).IsEqualTo(4);
        await Assert.That(error).Contains("join needs --keep-contexts");
    }

    [Test]
    public async Task TheHostsPath_IsRelativeToTheCurrentDirectory_NotTheSolutions()
    {
        // run-aspnetcore: `--host src/ModulesHost` from the repository's root, the solution in src/, made src/src/ModulesHost.
        using var fixture = new Fixture(
            ("src/Fx.slnx", "<Solution>\n</Solution>\n"),
            ("src/ModulesHost/notes.txt", "not a project\n"),
            ("src/Rolled/bin/Debug/net10.0/Rolled.dll", ""),
            ("src/Rolled/obj/project.assets.json", "{}"));

        var (exitCode, output, error) = await RunToolAsync(fixture.Root, null, "join", "src/Fx.slnx", "--host", "src/ModulesHost", "--keep-contexts");

        await Assert.That(exitCode).IsEqualTo(4).Because(output + error);
        await Assert.That(output + error).Contains("ModulesHost holds files and no project");

        // At --host's path, not the solution's (1,1).
        await Assert.That(output).Contains("src/ModulesHost(1,1): join input:");

        // A folder of a build's bin and obj only — a join rolled back — is an empty one.
        var (_, rolled, rolledError) = await RunToolAsync(fixture.Root, null, "join", "src/Fx.slnx", "--host", "src/Rolled", "--keep-contexts");
        await Assert.That(rolled + rolledError).DoesNotContain("holds files and no project");

        // Nor one of the host's settings written ahead of it — appsettings.json, Properties/launchSettings.json —:
        // the host is made around them (run-aspnetcore, progcoder, round 4: exit 4 after a Do put Kestrel there).
        Directory.CreateDirectory(fixture["src/Ahead/Properties"]);
        await File.WriteAllTextAsync(fixture["src/Ahead/appsettings.json"], "{}\n");
        await File.WriteAllTextAsync(fixture["src/Ahead/Properties/launchSettings.json"], "{}\n");
        var (_, ahead, aheadError) = await RunToolAsync(fixture.Root, null, "join", "src/Fx.slnx", "--host", "src/Ahead", "--keep-contexts");
        await Assert.That(ahead + aheadError).DoesNotContain("holds files and no project");
    }

    [Test]
    public async Task Join_BuildsTheServicesAndWhatReferencesThem_LeavesTheRest_AndADependentThatDoesNotBuild()
    {
        // eShop's MAUI ClientApp, which join does not touch, failed the copy's build; ms-sample's
        // ContractTests (a test of a service's that did not build as it was) stopped join at step 1.
        using var fixture = TwoServices();
        await File.WriteAllTextAsync(fixture["Fx.slnx"], Fixture.Solution("Alpha/Alpha.csproj", "Beta/Beta.csproj", "Client/Client.csproj", "Alpha.ContractTests/Alpha.ContractTests.csproj"));
        fixture.Write("Client/Client.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <TargetFramework>net10.0</TargetFramework>\n  </PropertyGroup>\n</Project>\n");
        fixture.Write("Client/Broken.cs", "internal sealed class Broken\n{\n    private int value = ;\n}\n");
        fixture.Write("Alpha.ContractTests/Alpha.ContractTests.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <TargetFramework>net10.0</TargetFramework>\n  </PropertyGroup>\n  <ItemGroup>\n    <ProjectReference Include=\"../Alpha/Alpha.csproj\" />\n  </ItemGroup>\n</Project>\n");
        fixture.Write("Alpha.ContractTests/Pact.cs", "internal sealed class Pact\n{\n    private PactNet.IPactBuilder? builder;\n}\n");
        var workDirectory = WorkDirectory("scope");

        var (exitCode, output, error) = await RunToolAsync(fixture.Root, null, "join", "Fx.slnx", "--host", "Host", "--keep-contexts", "--no-docker", "-q", "--work-dir", workDirectory);

        await Assert.That(exitCode).IsEqualTo(0).Because(output + error[..Math.Min(error.Length, 3000)]);
        await Assert.That(output).Contains("Client/Client.csproj: not built — it references none of the services");
        await Assert.That(output).Contains("Alpha.ContractTests/Alpha.ContractTests.csproj: not built and not edited — it does not build as it is (CS0246");
    }

    [Test]
    public async Task Join_AProjectTheServicesReferenceThatDoesNotBuild_Is2AtItsError_AndBuildsOnce()
    {
        // eShop c10 (697f798): eShop.ServiceDefaults, which every service references and which references no FusionModules,
        // failed on AV0015, a warning as an error. join left it out of the filter, the services built it again, and join built
        // 1,861 times in four hours without returning. What a service needs is the service's to build: its error is the problem.
        using var fixture = TwoServices();
        const string Defaults = "  <ItemGroup>\n    <ProjectReference Include=\"../eShop.ServiceDefaults/eShop.ServiceDefaults.csproj\" />\n  </ItemGroup>\n";
        const string Reference = "  <ItemGroup>\n    <Reference Include=\"FusionModules\" HintPath=\"../lib/FusionModules.dll\" />\n  </ItemGroup>\n";
        await File.WriteAllTextAsync(fixture["Fx.slnx"], Fixture.Solution("Alpha/Alpha.csproj", "Beta/Beta.csproj", "eShop.ServiceDefaults/eShop.ServiceDefaults.csproj"));
        fixture.Write("Alpha/Alpha.csproj", Fixture.Executable(body: Reference + Defaults));
        fixture.Write("Beta/Beta.csproj", Fixture.Executable(body: Reference + Defaults));
        fixture.Write("eShop.ServiceDefaults/eShop.ServiceDefaults.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <TargetFramework>net10.0</TargetFramework>\n    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>\n  </PropertyGroup>\n</Project>\n");
        fixture.Write("eShop.ServiceDefaults/OpenApi.Extensions.cs", "public static class OpenApiExtensions\n{\n    public static int AddDefaultVersionedOpenApi()\n    {\n        var reader = 1;\n        return 0;\n    }\n}\n");
        var workDirectory = WorkDirectory("needed");
        ClearScopes(workDirectory);
        var before = Directory.GetFiles(fixture.Root, "*", SearchOption.AllDirectories).Length;

        var (exitCode, output, error) = await RunToolAsync(fixture.Root, null, "join", "Fx.slnx", "--host", "Host", "--keep-contexts", "--no-docker", "--work-dir", workDirectory);

        await Assert.That(exitCode).IsEqualTo(2).Because(output + error[..Math.Min(error.Length, 3000)]);
        await Assert.That(output).Contains("eShop.ServiceDefaults/OpenApi.Extensions.cs(5,13): join build:");
        await Assert.That(output).DoesNotContain("not built and not edited");
        await Assert.That(output).Contains("nothing written");
        await Assert.That(Directory.Exists(fixture["Host"])).IsFalse();
        await Assert.That(Scopes(workDirectory)).IsLessThanOrEqualTo(1);
        await Assert.That(Directory.GetFiles(fixture.Root, "*", SearchOption.AllDirectories).Count(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
            .IsEqualTo(before);
    }

    [Test]
    public async Task Join_ADependentThatFailsAgainAfterItIsLeftOut_Is2_BuiltAgain_AndTheBuildsAreBounded()
    {
        // A test left out after it failed, and built again by what join does not read (a Directory.Build.props): building
        // once more would fail as it did — the fact is the problem, at the project; no endless build.
        using var fixture = TwoServices();
        await File.WriteAllTextAsync(fixture["Fx.slnx"], Fixture.Solution("Alpha/Alpha.csproj", "Beta/Beta.csproj", "Alpha.ContractTests/Alpha.ContractTests.csproj"));
        fixture.Write("Alpha.ContractTests/Alpha.ContractTests.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <TargetFramework>net10.0</TargetFramework>\n  </PropertyGroup>\n  <ItemGroup>\n    <ProjectReference Include=\"../Alpha/Alpha.csproj\" />\n  </ItemGroup>\n</Project>\n");
        fixture.Write("Alpha.ContractTests/Pact.cs", "internal sealed class Pact\n{\n    private PactNet.IPactBuilder? builder;\n}\n");
        fixture.Write("Beta/Directory.Build.props", "<Project>\n  <ItemGroup>\n    <ProjectReference Include=\"$(MSBuildThisFileDirectory)../Alpha.ContractTests/Alpha.ContractTests.csproj\" ReferenceOutputAssembly=\"false\" />\n  </ItemGroup>\n</Project>\n");
        var workDirectory = WorkDirectory("again");
        ClearScopes(workDirectory);

        var (exitCode, output, error) = await RunToolAsync(fixture.Root, null, "join", "Fx.slnx", "--host", "Host", "--keep-contexts", "--no-docker", "--work-dir", workDirectory);

        await Assert.That(exitCode).IsEqualTo(2).Because(output + error[..Math.Min(error.Length, 3000)]);
        await Assert.That(output).Contains("Alpha.ContractTests/Alpha.ContractTests.csproj(1,1): join build: Alpha.ContractTests.csproj: join left it out of the build after it failed, and the build built it again and failed as before (CS0246");
        await Assert.That(output).Contains("nothing written");
        await Assert.That(Scopes(workDirectory)).IsLessThanOrEqualTo(2);

        // The bound itself: the builds again are no more than the solution's projects; here, one, by the test's variable.
        var (limited, limitedOutput, limitedError) = await RunToolAsync(fixture.Root, (Joiner.BuildPassesVariable, "1"), "join", "Fx.slnx", "--host", "Host", "--keep-contexts", "--no-docker", "--work-dir", workDirectory);
        await Assert.That(limited).IsEqualTo(2).Because(limitedOutput + limitedError[..Math.Min(limitedError.Length, 3000)]);
        await Assert.That(limitedOutput).Contains("Fx.slnx(1,1): join build: the build failed 1 times").And.Contains("the last failed in Alpha.ContractTests/Alpha.ContractTests.csproj");
        await Assert.That(Directory.Exists(fixture["Host"])).IsFalse();
    }

    /// <summary>The solution filters join wrote for its builds in a work directory: one per build.</summary>
    private static int Scopes(string workDirectory) =>
        Directory.Exists(Path.Combine(workDirectory, "join")) ? Directory.GetFiles(Path.Combine(workDirectory, "join"), "scope-*.slnf").Length : 0;

    private static void ClearScopes(string workDirectory)
    {
        foreach (var file in Directory.Exists(Path.Combine(workDirectory, "join")) ? Directory.GetFiles(Path.Combine(workDirectory, "join"), "scope-*.slnf") : [])
        {
            File.Delete(file);
        }
    }

    private static string WorkDirectory(string name) =>
 Path.Combine(Path.GetTempPath(), "fusion-modules-tool-tests", $"work-join-{name}-{Checkout}");

    private static string FusionModulesAssembly()
    {
        var configuration = Path.GetFileName(Path.GetDirectoryName(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)))!;
        var path = Path.Combine(Fixture.RepositoryRoot, "src", "FusionModules", "bin", configuration, "net10.0", "FusionModules.dll");
        return File.Exists(path) ? path : throw new FileNotFoundException("Build src/FusionModules first: the fixture references its assembly.", path);
    }

    private static async Task CommitAsync(string directory, string message)
    {
        await GitAsync(directory, "add", "-A");
        await GitAsync(directory, "-c", "user.name=test", "-c", "user.email=test@localhost", "-c", "commit.gpgsign=false", "commit", "-q", "-m", message);
    }

    private static async Task<string> GitAsync(string directory, params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        var output = await process.StandardOutput.ReadToEndAsync();
        var error = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return process.ExitCode == 0 ? output.Trim() : throw new InvalidOperationException($"git {string.Join(' ', arguments)}: {error}");
    }

    private static int FreePort()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        return ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task<(int ExitCode, string Output)> RunAsync(string file, string directory, params string[] arguments)
    {
        var start = new ProcessStartInfo(file) { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, await output + await error);
    }

    private static async Task<(int ExitCode, string Output, string Error)> RunToolAsync(string directory, (string Name, string Value)? variable, params string[] arguments)
    {
        var start = new ProcessStartInfo("dotnet") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "dotnet-modules.dll"));
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        if (variable is var (name, value))
        {
            start.Environment[name] = value;
        }

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(20));
        await process.WaitForExitAsync(timeout.Token);
        var printed = await output;

        // Every problem join prints has its place and one thing to do: what, where, why, and what to do.
        if (arguments.Length > 0 && arguments[0] == "join")
        {
            foreach (var line in printed.Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.Contains(": join ", StringComparison.Ordinal)))
            {
                if (!System.Text.RegularExpressions.Regex.IsMatch(line, @"^\S[^(]*\(\d+,\d+\): join [a-z-]+: .+ Do: \S.+$"))
                {
                    throw new InvalidOperationException($"A problem without its place or its instruction: {line}");
                }
            }
        }

        return (process.ExitCode, printed, await error);
    }
}
