using static FusionModules.Tool.Tests.TestSupport;

namespace FusionModules.Tool.Tests;

/// <summary>
/// The whole tool over real hosts: restore and build into a scratch directory, then the probe
/// inside each application's runtime. The work directories are kept between runs, so only the
/// first run pays for a full build.
/// </summary>
[NotInParallel("samples")]
public class EndToEndTests
{
    private static Task<InventoryDocument> RunAsync(string path, string workName, params string[] extra)
    {
        var options = CommandLine.Inventory().Of([path, "-q", "--work-dir", WorkDirectory(workName), .. extra.Contains("--timeout") ? extra : [.. extra, "--timeout", "60"]]);
        return new Inventory(options, _ => { }).RunAsync();
    }

    [Test]
    public async Task Sample01_TheBareHost_AndItsModules()
    {
        var host = Path.Combine(Fixture.RepositoryRoot, "samples", "01-minimal-api", "Host", "Host.csproj");

        var document = await RunAsync(host, "sample01", "--env", "HOSTINGSTARTUPASSEMBLIES=WeatherModule;GreetingModule");

        await Assert.That(document.Errors).IsEmpty();
        var runtime = document.Hosts.Single().Runtime!;
        await Assert.That(runtime.Status).IsEqualTo("started");
        await Assert.That(runtime.Runtime).StartsWith(".NET 11");
        await Assert.That(runtime.HostingStartupAssemblies).IsEquivalentTo(["WeatherModule", "GreetingModule"]);

        // Each endpoint is owned by the assembly that mapped it: the host's own, or a module's.
        await Assert.That(runtime.Endpoints!.Select(e => (e.Route!, e.Assembly!))).IsEquivalentTo(
            [("/", "Host"), ("/greeting", "GreetingModule"), ("/weather/", "WeatherModule")]);
        await Assert.That(runtime.Services!).Contains(s => s.ServiceType == "WeatherModule.Forecaster" && s.Assembly == "WeatherModule");

        // Each endpoint asked, eight at a time, its answer on its own line in the paths' order.
        await Assert.That(runtime.Responses!.Select(r => string.Join(' ', r.Split(' ').Take(3)))).IsEquivalentTo(["GET / 200", "GET /greeting 200", "GET /weather/ 200"]);

        // Who registered what, as FusionModules recorded it: the module's own, and nobody's for the host's.
        await Assert.That(runtime.Services!.Single(s => s.ServiceType == "WeatherModule.Forecaster").Module).IsEqualTo("WeatherModule");
        await Assert.That(runtime.Services!.Where(s => s.Module is not null).All(s => s.Module is "WeatherModule" or "GreetingModule")).IsTrue();
        await Assert.That(runtime.HostedServices!.Select(h => h.Type!)).IsEquivalentTo(["Microsoft.AspNetCore.Hosting.GenericWebHostService"]);

        // FusionModules' own wiring is not the application's: the modules are listed apart, and
        // neither their IStartupFilter registrations nor the library's own services are services.
        await Assert.That(runtime.Modules!.Select(m => m.Assembly!)).IsEquivalentTo(["WeatherModule", "GreetingModule"]);
        await Assert.That(runtime.Services!).DoesNotContain(s => s.ServiceType == "Microsoft.AspNetCore.Hosting.IStartupFilter");
        await Assert.That(runtime.Services!).DoesNotContain(s => s.Assembly == "FusionModules" || s.ServiceAssembly == "FusionModules");
        await Assert.That(runtime.ApplicationAssemblies!).DoesNotContain("FusionModules");
    }

    [Test]
    [Arguments("net8.0", ".NET 8")]
    [Arguments("net10.0", ".NET 10")]
    public async Task Sample01_OnAnEarlierFramework_RunsInThatRuntime(string framework, string runtimeName)
    {
        var host = Path.Combine(Fixture.RepositoryRoot, "samples", "01-minimal-api", "Host", "Host.csproj");

        var document = await RunAsync(host, "sample01", "--framework", framework, "--env", "HOSTINGSTARTUPASSEMBLIES=WeatherModule");

        var runtime = document.Hosts.Single().Runtime!;
        await Assert.That(runtime.Status).IsEqualTo("started");
        await Assert.That(runtime.Runtime).StartsWith(runtimeName);
        await Assert.That(runtime.Endpoints!.Select(e => e.Assembly!)).IsEquivalentTo(["Host", "WeatherModule"]);
    }

    [Test]
    public async Task Sample06_ServicesEndpointsAndOwners_OfATopology()
    {
        var host = Path.Combine(Fixture.RepositoryRoot, "samples", "06-transports", "Host", "Host.csproj");

        var document = await RunAsync(host, "sample06", "--env", "HOSTINGSTARTUPASSEMBLIES=CheckoutModule;PricingModule;PricingApiModule");

        await Assert.That(document.Errors).IsEmpty();
        var hostInfo = document.Hosts.Single();
        await Assert.That(hostInfo.LaunchProfiles!).Contains("PricingService");
        var runtime = hostInfo.Runtime!;
        await Assert.That(runtime.Status).IsEqualTo("started");

        await Assert.That(runtime.Endpoints!.Select(e => (e.Route!, e.Kind, e.Assembly!))).IsEquivalentTo(
        [
            ("/", "minimal", "Host"),
            ("/checkout/quote", "minimal", "CheckoutModule"),
            ("/pricing/quote", "minimal", "PricingApiModule"),
        ]);

        // The contract lives in one assembly, its implementation in the module that registers it.
        var pricing = runtime.Services!.Single(s => s.ServiceType == "Pricing.Contracts.IPricing");
        await Assert.That(pricing.ServiceAssembly).IsEqualTo("Pricing.Contracts");
        await Assert.That(pricing.Assembly).IsEqualTo("PricingModule");

        var project = document.Projects.Single(p => p.Path == "Host.csproj");
        await Assert.That(project.TransitiveProjectReferences).Contains(r => r.EndsWith("Pricing.Contracts.csproj", StringComparison.Ordinal));
    }

    [Test]
    public async Task Sample02_ControllersAndPages_AreOwnedByTheirModules_UnderALaunchProfile()
    {
        var host = Path.Combine(Fixture.RepositoryRoot, "samples", "02-mvc-razor", "Host", "Host.csproj");

        var document = await RunAsync(host, "sample02", "--launch-profile", "AllModules");

        var service = document.Deployment.Services.Single();
        await Assert.That(service.LaunchProfile).IsEqualTo("AllModules");
        await Assert.That(service.Environment!["HOSTINGSTARTUPASSEMBLIES"]).IsEqualTo("DashboardModule;StatusModule");

        var endpoints = document.Hosts.Single().Runtime!.Endpoints!;
        // A conventional route, filled in with the values that select the action.
        var controller = endpoints.Single(e => e.Kind == "controller");
        await Assert.That(controller.Route).IsEqualTo("/Dashboard/Home/Index/{id?}");
        await Assert.That(controller.Template).IsEqualTo("{area:exists}/{controller=Home}/{action=Index}/{id?}");
        await Assert.That(controller.Assembly).IsEqualTo("DashboardModule");

        var page = endpoints.Single(e => e.Kind == "page");
        await Assert.That(page.Handler).IsEqualTo("/Status");
        await Assert.That(page.Assembly).IsEqualTo("StatusModule");

        // MVC's link-generation-only routes answer nothing, and are not listed.
        await Assert.That(endpoints).DoesNotContain(e => e.Route == "/{id?}");
    }

    [Test]
    public async Task AHostThatThrowsBeforeRun_StillReportsWhatItRegistered()
    {
        using var fixture = new Fixture(
            ("Api/Api.csproj", Fixture.Executable()),
            ("Api/Program.cs", """
                var builder = WebApplication.CreateBuilder(args);
                builder.Services.AddSingleton<Api.Clock>();
                builder.Services.AddHostedService<Api.Poller>();
                var app = builder.Build();
                app.MapGet("/now", (Api.Clock clock) => clock.Now);
                // What a migration does without its database, logged in the machine's language first.
                Console.WriteLine("Не удалось подключиться к серверу — ошибка сокета");
                throw new InvalidOperationException("No database at Host=db.");

                namespace Api
                {
                    public sealed class Clock { public DateTime Now => DateTime.UtcNow; }
                    public sealed class Poller : BackgroundService
                    {
                        protected override Task ExecuteAsync(CancellationToken stoppingToken) => throw new InvalidOperationException("must never run");
                    }
                }
                """));

        var document = await RunAsync(fixture["Api/Api.csproj"], $"throws-{Path.GetFileName(fixture.Root)}");

        var runtime = document.Hosts.Single().Runtime!;
        await Assert.That(runtime.Status).IsEqualTo("built");
        await Assert.That(runtime.Services!).Contains(s => s.ServiceType == "Api.Clock");
        await Assert.That(runtime.HostedServices!).Contains(h => h.Type == "Api.Poller" && h.Application);
        await Assert.That(runtime.Errors).Contains(e => e.Stage == "startup" && e.Message == "No database at Host=db.");
        await Assert.That(document.Errors).Contains(e => e.Stage == "probe" && e.Subject == "Api" && e.Message.Contains("after Build() threw"));

        // What Program.cs mapped before it threw, read off the WebApplication: no pipeline was built.
        await Assert.That(runtime.Endpoints!.Select(e => e.Route!)).IsEquivalentTo(["/now"]);
        await Assert.That(runtime.EndpointsReadFrom).IsEqualTo("application");

        // What the application wrote reaches the document as written, whatever the console's code page.
        await Assert.That(runtime.Errors.Single(e => e.Stage == "output").Detail!).Contains("Не удалось подключиться к серверу — ошибка сокета");
    }

    /// <summary>A program that throws in its own code before it calls Build() did not fail to build: the error is the program's, and says so.</summary>
    [Test]
    public async Task AProgramThatThrowsBeforeBuild_IsAnErrorOfTheProgram_NotOfTheBuild()
    {
        using var fixture = new Fixture(
            ("Api/Api.csproj", Fixture.Executable()),
            ("Api/Program.cs", """
                var builder = WebApplication.CreateBuilder(args);
                var key = builder.Configuration["Jwt:Key"];
                builder.Services.AddSingleton(Convert.FromBase64String(key!));
                var app = builder.Build();
                app.Run();
                """));

        var document = await RunAsync(fixture["Api/Api.csproj"], $"before-build-{Path.GetFileName(fixture.Root)}");

        var runtime = document.Hosts.Single().Runtime!;
        await Assert.That(runtime.Status).IsEqualTo("failed");
        var error = runtime.Errors.Single(e => e.Stage is "program" or "build");
        await Assert.That(error.Stage).IsEqualTo("program");
        await Assert.That(error.Type).IsEqualTo("System.ArgumentNullException");
    }

    /// <summary>Build() itself throwing is the build's error.</summary>
    [Test]
    public async Task AHostWhoseBuildThrows_IsAnErrorOfTheBuild()
    {
        using var fixture = new Fixture(
            ("Api/Api.csproj", Fixture.Executable()),
            ("Api/Program.cs", """
                var builder = WebApplication.CreateBuilder(args);
                builder.Host.UseDefaultServiceProvider(options => options.ValidateOnBuild = true);
                builder.Services.AddSingleton<Api.Needs>();
                var app = builder.Build();
                app.Run();

                namespace Api
                {
                    public interface IMissing;
                    public sealed class Needs(IMissing missing) { public IMissing Missing => missing; }
                }
                """));

        var document = await RunAsync(fixture["Api/Api.csproj"], $"build-throws-{Path.GetFileName(fixture.Root)}");

        var runtime = document.Hosts.Single().Runtime!;
        await Assert.That(runtime.Status).IsEqualTo("failed");
        await Assert.That(runtime.Errors.Single(e => e.Stage is "program" or "build").Stage).IsEqualTo("build");
    }

    /// <summary>The inventory of a fixture's host twice, in one work directory: the progress lines of each run.</summary>
    private static async Task<(InventoryDocument First, List<string> FirstLog, InventoryDocument Second, List<string> SecondLog)> TwiceAsync(Fixture fixture, string workName)
    {
        var path = fixture["Api/Api.csproj"];
        var work = WorkDirectory($"{workName}-{Path.GetFileName(fixture.Root)}");
        async Task<(InventoryDocument, List<string>)> RunOnceAsync()
        {
            var lines = new List<string>();
            var document = await new Inventory(CommandLine.Inventory().Of([path, "-q", "--work-dir", work, "--timeout", "60"]), lines.Add).RunAsync();
            return (document, lines);
        }

        var (first, firstLog) = await RunOnceAsync();
        var (second, secondLog) = await RunOnceAsync();
        return (first, firstLog, second, secondLog);
    }

    /// <summary>A probe whose process ended without its own result (here the application exits before the probe can write one) is taken again by the next run.</summary>
    [Test]
    public async Task AProbeThatEndedWithoutItsOwnResult_IsNotKept_TheNextRunProbesAgain()
    {
        using var fixture = new Fixture(
            ("Api/Api.csproj", Fixture.Executable()),
            ("Api/Program.cs", """
                Environment.Exit(7);
                var app = WebApplication.Create(args);
                app.Run();
                """));

        var (first, firstLog, second, secondLog) = await TwiceAsync(fixture, "cutoff");

        var runtime = first.Hosts.Single().Runtime!;
        await Assert.That(runtime.Status).IsEqualTo("failed");
        await Assert.That(runtime.Errors).Contains(e => e.Message.Contains("exited with 7 and wrote nothing", StringComparison.Ordinal));
        await Assert.That(firstLog.Any(line => line.Contains("as probed before", StringComparison.Ordinal))).IsFalse();
        await Assert.That(secondLog.Any(line => line.Contains("as probed before", StringComparison.Ordinal))).IsFalse();
        await Assert.That(second.Hosts.Single().Runtime!.Status).IsEqualTo("failed");
    }

    /// <summary>A host that failed in the probe's own words is a finding about the host: kept, as documented.</summary>
    [Test]
    public async Task AHostThatFailedInTheProbesOwnWords_IsKept_TheNextRunTakesItFromTheCache()
    {
        using var fixture = new Fixture(
            ("Api/Api.csproj", Fixture.Executable()),
            ("Api/Program.cs", """
                var builder = WebApplication.CreateBuilder(args);
                var app = builder.Build();
                throw new InvalidOperationException("No database at Host=db.");
                """));

        var (first, firstLog, second, secondLog) = await TwiceAsync(fixture, "own-words");

        await Assert.That(first.Hosts.Single().Runtime!.Status).IsEqualTo("built");
        await Assert.That(firstLog.Any(line => line.Contains("as probed before", StringComparison.Ordinal))).IsFalse();
        await Assert.That(secondLog.Any(line => line.Contains("(as probed before, cached)", StringComparison.Ordinal))).IsTrue();
        await Assert.That(second.Hosts.Single().Runtime!.Status).IsEqualTo("built");
    }

    private const string TwoFrameworks = """
        <Project Sdk="Microsoft.NET.Sdk.Web">
          <PropertyGroup>
            <TargetFrameworks>net8.0;net10.0;net11.0</TargetFrameworks>
            <ImplicitUsings>enable</ImplicitUsings>
            <Nullable>enable</Nullable>
          </PropertyGroup>
        </Project>
        """;

    /// <summary>
    /// Hosts that stop on the way to Run(), each differently, on net8, net10 and net11 — the WebApplication
    /// is reached through framework internals that must hold on both.
    /// </summary>
    [Test]
    [Arguments("net11.0")]
    [Arguments("net10.0")]
    [Arguments("net8.0")]
    public async Task HostsThatStopBeforeRun_StillReportTheirEndpoints(string framework)
    {
        using var fixture = new Fixture(
            ("Shop.slnx", Fixture.Solution("Disposing/Disposing.csproj", "Hanging/Hanging.csproj", "Pipeline/Pipeline.csproj", "Controllers/Controllers.csproj", "Health/Health.csproj")),
            ("Disposing/Disposing.csproj", TwoFrameworks),
            ("Disposing/Program.cs", """
                await using var app = WebApplication.CreateBuilder(args).Build();
                app.MapGet("/disposing", () => "a");
                // A seed with no database, inside `await using`: the container is gone when the entry point ends.
                throw new InvalidOperationException("No database.");
                """),
            ("Hanging/Hanging.csproj", TwoFrameworks),
            ("Hanging/Program.cs", """
                var app = WebApplication.CreateBuilder(args).Build();
                app.MapGet("/hanging", () => "c");
                // A migration retrying forever.
                Thread.Sleep(Timeout.Infinite);
                app.Run();
                """),
            ("Pipeline/Pipeline.csproj", TwoFrameworks),
            ("Pipeline/Program.cs", """
                var app = WebApplication.CreateBuilder(args).Build();
                app.UseMiddleware<Broken>();
                app.MapGet("/pipeline", () => "d");
                app.Run();

                // A rate limiter that needs Redis in its constructor: the pipeline fails to build, and Run() disposes the host.
                sealed class Broken
                {
                    public Broken(RequestDelegate next) => throw new InvalidOperationException("No Redis.");
                    public Task InvokeAsync(HttpContext context) => Task.CompletedTask;
                }
                """),
            ("Controllers/Controllers.csproj", TwoFrameworks),
            ("Controllers/Program.cs", """
                using Microsoft.AspNetCore.Mvc;

                var builder = WebApplication.CreateBuilder(args);
                builder.Services.AddControllers();
                var app = builder.Build();
                if (args.Length >= 0) throw new InvalidOperationException("No database.");
                app.MapControllers();
                app.Run();

                [ApiController, Route("api/items")]
                public sealed class ItemsController : ControllerBase
                {
                    [HttpGet("{id:int}")] public int Get(int id) => id;
                }
                """),
            ("Health/Health.csproj", TwoFrameworks),
            ("Health/Program.cs", """
                using Microsoft.Extensions.Diagnostics.HealthChecks;

                var builder = WebApplication.CreateBuilder(args);
                // What MassTransit's health check does: building the checks creates the bus, which needs a license.
                builder.Services.AddHealthChecks();
                builder.Services.Configure<HealthCheckServiceOptions>(_ => throw new InvalidOperationException("No license."));
                var app = builder.Build();
                app.MapHealthChecks("/health");
                app.MapGet("/health-app", () => "e");
                app.Run();
                """));

        var document = await RunAsync(fixture["Shop.slnx"], $"stop-{framework}-{Path.GetFileName(fixture.Root)}", "--framework", framework, "--timeout", "15");
        var hosts = document.Hosts.ToDictionary(h => h.Service, h => h.Runtime!, StringComparer.Ordinal);

        // What the probe said of each host, where an assertion fails: ubuntu, net11.0 once had no endpoints of Disposing, and
        // Endpoints!.Select said only "Value cannot be null".
        string Said(string host) => string.Join("; ", hosts[host].Errors.Select(e => $"{e.Stage}: {e.Message}"));

        await Assert.That(hosts["Disposing"].Status).IsEqualTo("built");
        await Assert.That(hosts["Disposing"].Endpoints).IsNotNull().Because(Said("Disposing"));
        await Assert.That(hosts["Disposing"].Endpoints!.Select(e => e.Route!)).IsEquivalentTo(["/disposing"]);

        await Assert.That(hosts["Hanging"].Status).IsEqualTo("timeout");
        await Assert.That(hosts["Hanging"].Endpoints).IsNotNull().Because(Said("Hanging"));
        await Assert.That(hosts["Hanging"].Endpoints!.Select(e => e.Route!)).IsEquivalentTo(["/hanging"]);
        await Assert.That(hosts["Hanging"].EndpointsReadFrom).IsEqualTo("application");

        await Assert.That(hosts["Pipeline"].Status).IsEqualTo("built");
        await Assert.That(hosts["Pipeline"].Endpoints).IsNotNull().Because(Said("Pipeline"));
        await Assert.That(hosts["Pipeline"].Endpoints!.Select(e => e.Route!)).IsEquivalentTo(["/pipeline"]);

        await Assert.That(hosts["Controllers"].Status).IsEqualTo("built");
        await Assert.That(hosts["Controllers"].Endpoints).IsNotNull().Because(Said("Controllers"));
        var action = hosts["Controllers"].Endpoints!.Single();
        await Assert.That((action.Kind, action.Route, action.Handler)).IsEqualTo(("controller", "/api/items/{id:int}", "ItemsController.Get"));
        await Assert.That(action.Methods!).IsEquivalentTo(["GET"]);
        await Assert.That(hosts["Controllers"].EndpointsReadFrom).IsEqualTo("action-descriptors");

        await Assert.That(hosts["Health"].Status).IsEqualTo("started");
        await Assert.That(hosts["Health"].Endpoints!.Select(e => e.Route!)).IsEquivalentTo(["/health", "/health-app"]);
    }

    [Test]
    public async Task ANet6Host_IsProbedRolledForward()
    {
        using var fixture = new Fixture(
            ("Legacy/Legacy.csproj", """
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <PropertyGroup>
                    <TargetFramework>net6.0</TargetFramework>
                    <ImplicitUsings>enable</ImplicitUsings>
                    <CheckEolTargetFramework>false</CheckEolTargetFramework>
                  </PropertyGroup>
                </Project>
                """),
            ("Legacy/Program.cs", """
                var builder = WebApplication.CreateBuilder(args);
                builder.Services.AddSingleton<Legacy.Clock>();
                var app = builder.Build();
                app.MapGet("/legacy", () => "old");
                app.Run();

                namespace Legacy { public sealed class Clock { } }
                """));

        var document = await RunAsync(fixture["Legacy/Legacy.csproj"], $"net6-{Path.GetFileName(fixture.Root)}");

        var runtime = document.Hosts.Single().Runtime!;
        await Assert.That(runtime.Status).IsEqualTo("started");
        await Assert.That(runtime.RolledForwardFrom).IsEqualTo("net6.0");
        await Assert.That(runtime.Runtime).DoesNotStartWith(".NET 6");
        await Assert.That(runtime.Services!).Contains(s => s.ServiceType == "Legacy.Clock");
        await Assert.That(runtime.Endpoints!.Select(e => e.Route!)).IsEquivalentTo(["/legacy"]);
    }

    [Test]
    public async Task AnAppHostThatDoesNotBuild_GivesWayToTheComposeFiles()
    {
        using var fixture = new Fixture(
            ("Shop.slnx", Fixture.Solution("AppHost/AppHost.csproj", "Api/Api.csproj")),
            ("AppHost/AppHost.csproj", Fixture.Executable("Microsoft.NET.Sdk", "  <PropertyGroup><IsAspireHost>true</IsAspireHost></PropertyGroup>")),
            // An AppHost that does not build: on SDK 10, IsAspireHost alone is NETSDK1228 (the Aspire
            // workload is gone) — what an Aspire 8 preview AppHost amounts to; on others, the code.
            ("AppHost/Program.cs", "this does not compile"),
            ("Api/Api.csproj", Fixture.Executable()),
            ("Api/Program.cs", "var app = WebApplication.CreateBuilder(args).Build();\napp.MapGet(\"/\", () => \"api\");\napp.Run();\n"),
            ("Api/Dockerfile", "FROM mcr.microsoft.com/dotnet/aspnet:10.0\nENTRYPOINT [\"dotnet\", \"Api.dll\"]\n"),
            ("docker-compose.yml", "services:\n  api:\n    build: ./Api\n  db:\n    image: postgres:16\n"));
        var log = new List<string>();

        var options = CommandLine.Inventory().Of([fixture["Shop.slnx"], "--work-dir", WorkDirectory($"apphost-{Path.GetFileName(fixture.Root)}"), "--no-docker"]);
        var document = await new Inventory(options, log.Add).RunAsync();

        await Assert.That(document.Deployment.Kind).IsEqualTo("compose");
        // The reason, as the first error's code and message.
        var reason = new System.Text.RegularExpressions.Regex(@"could not be built \((NETSDK|CS)\d+: ");
        await Assert.That(document.Deployment.Notes).Contains(n => reason.IsMatch(n) && n.Contains("compose files"));
        await Assert.That(log).Contains(l => l.StartsWith("The AppHost AppHost could not be built (", StringComparison.Ordinal) && reason.IsMatch(l));
        await Assert.That(document.Errors).Contains(e => e.Stage == "build" && e.Subject == "AppHost/AppHost.csproj");
        await Assert.That(document.Hosts.Single().Runtime!.Status).IsEqualTo("started");
    }

    /// <summary>
    /// A converted host whose own code fails after Build(): its modules map in their IStartupFilter,
    /// which only runs when the pipeline is built — so the probe runs the filters itself.
    /// </summary>
    [Test]
    public async Task AModulesEndpoints_AreReported_WhenItsHostStopsBeforeRun()
    {
        var library = Path.Combine(Fixture.RepositoryRoot, "src", "FusionModules", "FusionModules.csproj");
        using var fixture = new Fixture(
            ("Host/Host.csproj", Fixture.Executable(body: $"""
                  <ItemGroup>
                    <ProjectReference Include="{library}" />
                    <ProjectReference Include="../Shop/ShopModule.csproj" />
                  </ItemGroup>
                """)),
            ("Host/Program.cs", """
                using Microsoft.AspNetCore.Hosting;

                var builder = WebApplication.CreateBuilder(args);
                // A filter of the application's own that fails while the pipeline is configured: the modules' endpoints are still collected.
                builder.Services.AddSingleton<IStartupFilter, Broken>();
                var app = builder.Build();
                app.MapGet("/host", () => "host");
                // The seeder, without its database.
                throw new InvalidOperationException("No database.");

                sealed class Broken : IStartupFilter
                {
                    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => _ => throw new InvalidOperationException("Broken filter.");
                }
                """),
            ("Shop/ShopModule.csproj", Fixture.Project(body: $"""
                  <PropertyGroup><AssemblyName>ShopModule</AssemblyName></PropertyGroup>
                  <ItemGroup>
                    <FrameworkReference Include="Microsoft.AspNetCore.App" />
                    <ProjectReference Include="{library}" />
                  </ItemGroup>
                """)),
            ("Shop/Module.cs", """
                using FusionModules;
                using Microsoft.AspNetCore.Builder;
                using Microsoft.AspNetCore.Hosting;

                [assembly: HostingStartup(typeof(ShopModule.Module))]

                namespace ShopModule;

                sealed class Module : ModuleBase
                {
                    protected override void Configure(IApplicationBuilder app) =>
                        app.UseEndpoints(endpoints => endpoints.MapGet("/shop/orders", () => "orders"));
                }
                """));

        var document = await RunAsync(fixture["Host/Host.csproj"], $"module-{Path.GetFileName(fixture.Root)}", "--env", "HOSTINGSTARTUPASSEMBLIES=ShopModule");

        var runtime = document.Hosts.Single().Runtime!;
        await Assert.That(runtime.Status).IsEqualTo("built");
        await Assert.That(runtime.Modules!.Select(m => m.Type)).IsEquivalentTo(["ShopModule.Module"]);
        await Assert.That(runtime.Endpoints!.Select(e => (e.Route!, e.Assembly!))).IsEquivalentTo([("/host", "Host"), ("/shop/orders", "ShopModule")]);
        await Assert.That(runtime.EndpointsReadFrom).IsEqualTo("application+startup-filters");
        await Assert.That(runtime.Errors).Contains(e => e.Stage == "startup-filter" && e.Message.StartsWith("Warning:", StringComparison.Ordinal) && e.Message.Contains("Broken filter."));
    }

    /// <summary>TaskoMask's and EcommerceDDD's gateways: the routes read from a folder of the project by a path relative to the working directory.</summary>
    [Test]
    public async Task AFileReadByAPathRelativeToTheProject_IsFound_AndTheProjectGetsNothingWritten()
    {
        using var fixture = new Fixture(
            ("Gate/Gate.csproj", Fixture.Executable()),
            ("Gate/Routes/routes.json", """{ "Route": "/orders" }"""),
            ("Gate/Program.cs", """
                var builder = WebApplication.CreateBuilder(args);
                var route = System.Text.Json.JsonDocument.Parse(File.ReadAllText("Routes/routes.json")).RootElement.GetProperty("Route").GetString()!;
                File.WriteAllText("written.txt", route);
                var app = builder.Build();
                app.MapGet(route, () => "orders");
                app.Run();
                """));

        var document = await RunAsync(fixture["Gate/Gate.csproj"], $"relative-{Path.GetFileName(fixture.Root)}");

        await Assert.That(document.Hosts.Single().Runtime!.Status).IsEqualTo("started");
        await Assert.That(document.Hosts.Single().Runtime!.Endpoints!.Select(e => e.Route!)).IsEquivalentTo(["/orders"]);
        await Assert.That(File.Exists(fixture["Gate/written.txt"])).IsFalse();
    }

    /// <summary>ABP's template: the whole program in a try, the exception logged, "return 1". What stopped it is said, not only that it ended.</summary>
    [Test]
    public async Task AProgramThatCatchesItsOwnFailure_IsSaidToFailWithIt()
    {
        using var fixture = new Fixture(
            ("Caught/Caught.csproj", Fixture.Executable()),
            ("Caught/Program.cs", """
                try
                {
                    var builder = WebApplication.CreateBuilder(args);
                    _ = builder.Configuration["Redis"] ?? throw new InvalidOperationException("Redis is not configured");
                    builder.Build().Run();
                    return 0;
                }
                catch (Exception exception)
                {
                    Console.Error.WriteLine(exception.Message);
                    return 1;
                }
                """));

        var document = await RunAsync(fixture["Caught/Caught.csproj"], $"caught-{Path.GetFileName(fixture.Root)}");
        var error = document.Hosts.Single().Runtime!.Errors.Single(e => e.Stage == "program");

        await Assert.That(error.Message).IsEqualTo("Redis is not configured");
        await Assert.That(error.Type).IsEqualTo("System.InvalidOperationException");
    }
}
