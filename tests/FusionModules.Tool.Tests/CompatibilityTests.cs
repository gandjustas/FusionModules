using FusionModules.Tool.Probe;
using Meziantou.Framework;

namespace FusionModules.Tool.Tests;

/// <summary>
/// convert's rules for what two modules collide on, read from sources and the inventory's facts —
/// no build, no probe: which collision is convert's edit, which a marker, and where it stands.
/// </summary>
public class CompatibilityTests
{
    /// <summary>A solution's folder: Alpha and Beta, each a module in its own project, and Shared.</summary>
    private sealed class Solution : IDisposable
    {
        private readonly TemporaryDirectory _directory = TemporaryDirectory.Create();

        public string Root => _directory.FullPath.Value;

        public Solution()
        {
            foreach (var project in new[] { "Alpha", "Beta", "Shared" })
            {
                Write($"{project}/{project}.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />");
            }

            foreach (var module in new[] { "Alpha", "Beta" })
            {
                Write($"{module}/Module.cs", $"namespace {module};\n\ninternal sealed class Module : ModuleBase\n{{\n}}\n");
            }
        }

        public void Write(string path, string text)
        {
            var full = Path.Combine(Root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, text);
        }

        public InventoryDocument Inventory(CollisionsInfo collisions, Dictionary<string, SortedDictionary<string, SortedDictionary<string, string?>>>? configuration = null) => new()
        {
            Root = Root,
            Projects = [.. new[] { "Alpha", "Beta", "Shared" }.Select(project => new ProjectInfo { Path = $"{project}/{project}.csproj", TransitiveProjectReferences = project == "Shared" ? [] : ["Shared/Shared.csproj"] })],
            Hosts = [.. new[] { "Alpha", "Beta" }.Select(service => new HostInfo { Service = service, Project = $"{service}/{service}.csproj", Configuration = configuration?.GetValueOrDefault(service) })],
            Collisions = collisions,
        };

        public List<Card> Find(InventoryDocument inventory) =>
            Compatibility.Find(inventory, inventory.Hosts, new View(Root), Root);

        public void Dispose() => _directory.Dispose();
    }

    /// <summary>Each service owns its own folder.</summary>
    private sealed class View(string root) : ISolutionView
    {
        public string Relative(string path) => Path.GetRelativePath(root, path).Replace('\\', '/');

        public List<string> OwnDirectories(string service) => [Path.Combine(root, service)];
    }

    private static NameCollision Scheme(string name, string handler) => new()
    {
        Name = name,
        Sites = [new NameSite { Service = "Alpha", Where = $"{name} ({handler})" }, new NameSite { Service = "Beta", Where = $"{name} ({handler})" }],
    };

    [Test]
    public async Task AScheme_SharedCodeRegistersForEachModule_IsAMarkerThere_NotWhereACommentSaysSo()
    {
        using var solution = new Solution();
        solution.Write("Shared/Auth.cs", """
            public static class Auth
            {
                public static void AddSharedCookies(IServiceCollection services)
                {
                    // services.AddAuthentication().AddCookie();
                    services
                        .AddAuthentication()
                        .AddCookie(options => options.LoginPath = "/login");
                }
            }
            """);

        var cards = solution.Find(solution.Inventory(new CollisionsInfo { AuthenticationSchemes = [Scheme("Cookies", "Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationHandler")] }));

        var scheme = cards.Single(card => card.Kind == "auth-scheme");
        await Assert.That(scheme.Title).Contains("registered by shared code that Alpha, Beta each call");
        await Assert.That(Settle.Of(scheme)).IsEqualTo(Settlement.Mark);
        await Assert.That(scheme.Places.Select(place => $"{place.File}:{place.Line}")).IsEquivalentTo(["Shared/Auth.cs:8"]);
    }

    [Test]
    public async Task ASchemeBelowTheGuardConvertWroteARunBefore_ItsMarkerSaysTheGuard_NotThatNoneIsSeen()
    {
        // arcade 7 (round 6, 2.9): convert 01 wrote the one-per-process guard and its auth-scheme marker said "keep it so
        // only where that one scheme is right"; convert 02, the guard in the file and no card for it, said "a guard …
        // is not seen" — a run more, two rounds running.
        using var solution = new Solution();
        solution.Write("Shared/Startup.cs", """
            public static class Startup
            {
                public static IServiceCollection ConfigureShared(this IServiceCollection services)
                {
                    if (services.Any(d => d.ImplementationType == typeof(AccessListSubscriber)))
                    {
                        return services;
                    }

                    services.AddHostedService<AccessListSubscriber>();
                    services.AddAuthentication().AddJwtBearer(options => options.Audience = "api");
                    return services;
                }
            }
            """);
        foreach (var module in new[] { "Alpha", "Beta" })
        {
            solution.Write($"{module}/Module.cs", $"namespace {module};\n\ninternal sealed class Module : ModuleBase\n{{\n    public override void ConfigureServices(IServiceCollection services, IConfiguration configuration) => services.ConfigureShared();\n}}\n");
        }

        var cards = solution.Find(solution.Inventory(new CollisionsInfo { AuthenticationSchemes = [Scheme("Bearer", "Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerHandler")] }));
        var scheme = cards.Single(card => card.Kind == "auth-scheme");
        await Assert.That(scheme.Choice).Contains("A guard that registers it once at run time is not seen");

        // progcoder (round 6, 2.9): the marker named none of the modules' seven calls of the shared code.
        await Assert.That(scheme.Choice).Contains("The services call it at Alpha/Module.cs:5, Beta/Module.cs:5.");

        FusionModules.Tool.Converter.GuardsWritten(cards, solution.Root);

        await Assert.That(scheme.Choice).Contains("convert's one-per-process guard at Shared/Startup.cs:5, written a run before, returns before this registration for every module after the first in one host")
            .And.DoesNotContain("is not seen")
            // arcade (round 7, 2.6): "keep it so only where that one scheme is right" was read as a way out of the marker.
            .And.Contains("is no way out of this marker: convert writes it again while the calls differ").And.DoesNotContain("keep it so");

        // Without the guard: as before.
        solution.Write("Shared/Startup.cs", "public static class Startup\n{\n    public static IServiceCollection ConfigureShared(this IServiceCollection services)\n    {\n        services.AddAuthentication().AddJwtBearer(options => options.Audience = \"api\");\n        return services;\n    }\n}\n");
        var plain = solution.Find(solution.Inventory(new CollisionsInfo { AuthenticationSchemes = [Scheme("Bearer", "Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerHandler")] }));
        FusionModules.Tool.Converter.GuardsWritten(plain, solution.Root);
        await Assert.That(plain.Single(card => card.Kind == "auth-scheme").Choice).Contains("is not seen");
    }

    [Test]
    public async Task AScheme_SharedCodeEachProgramCallsAlike_IsALine_FromAModule_AMarkerThatSaysTheProgram()
    {
        // progcoder: AddAuthenticationAndAuthorization(builder.Configuration) moved into each API's
        // Program.cs; arcade: AddArcadeJwtBearer(…) in its 16 programs. The marker came back after both.
        using var solution = new Solution();
        solution.Write("Shared/Auth.cs", "public static class Auth\n{\n    public static IServiceCollection AddJwt(this IServiceCollection services, IConfiguration configuration)\n    {\n        services.AddAuthentication().AddJwtBearer(options => options.Audience = configuration[\"Auth:Audience\"]);\n        return services;\n    }\n\n    public static IServiceCollection AddApi(this IServiceCollection services, IConfiguration configuration) => services.AddJwt(configuration);\n}\n");
        foreach (var module in new[] { "Alpha", "Beta" })
        {
            solution.Write($"{module}/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddApi(builder.Configuration);\nvar app = builder.Build();\napp.Run();\n");
        }

        var inventory = solution.Inventory(new CollisionsInfo { AuthenticationSchemes = [Scheme("Bearer", "Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerHandler")] });
        var line = solution.Find(inventory).Single(card => card.Kind == "auth-scheme");

        await Assert.That(Settle.Of(line)).IsEqualTo(Settlement.Difference);
        await Assert.That(line.Title).Contains("each call from their program alike: builder.Services.AddApi(builder.Configuration);");

        // From a module's code — convert's Module.ConfigureServices — it is the marker, and it says the program is the place.
        solution.Write("Beta/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.Run();\n");
        solution.Write("Beta/Module.cs", "namespace Beta;\n\ninternal sealed class Module : ModuleBase\n{\n    public override void ConfigureServices(IServiceCollection services, IConfiguration configuration) => services.AddApi(configuration);\n}\n");
        var marker = solution.Find(inventory).Single(card => card.Kind == "auth-scheme");

        await Assert.That(Settle.Of(marker)).IsEqualTo(Settlement.Mark);
        await Assert.That(marker.Choice).Contains("from each service's Program.cs, and from nowhere in the module's code").And.DoesNotContain("in the host —");
    }

    [Test]
    public async Task AScheme_EveryModuleRegistersAlike_IsAMarker_AtEachRegistration()
    {
        using var solution = new Solution();
        foreach (var module in new[] { "Alpha", "Beta" })
        {
            solution.Write($"{module}/Setup.cs", "static class Setup\n{\n    static void Add(IServiceCollection services) => services.AddAuthentication().AddCookie();\n}\n");
        }

        var cards = solution.Find(solution.Inventory(new CollisionsInfo { AuthenticationSchemes = [Scheme("Cookies", "Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationHandler")] }));

        var scheme = cards.Single(card => card.Kind == "auth-scheme");
        await Assert.That(scheme.Title).Contains("registered alike by Alpha, Beta");
        await Assert.That(Settle.Of(scheme)).IsEqualTo(Settlement.Mark);
        await Assert.That(scheme.Places.Select(place => place.File)).IsEquivalentTo(["Alpha/Setup.cs", "Beta/Setup.cs"]);
    }

    [Test]
    public async Task AScheme_ItsModulesName_IsWhereOpenIdConnectSignsIn_Too()
    {
        // eShop D2 (round 5, 1.11): the cookie scheme became WebAppCookies, OIDC's SignInScheme stayed "Cookies" —
        // a scheme no longer there.
        using var solution = new Solution();
        foreach (var module in new[] { "Alpha", "Beta" })
        {
            solution.Write($"{module}/Setup.cs", $"static class Setup\n{{\n    static void Add(IServiceCollection services)\n    {{\n        services.AddAuthentication().AddCookie(options => options.LoginPath = \"/{module}\");\n        services.AddAuthentication().AddOpenIdConnect(\"{module}Oidc\", options =>\n        {{\n            options.SignInScheme = CookieAuthenticationDefaults.AuthenticationScheme;\n        }});\n    }}\n}}\n");
        }

        var cards = solution.Find(solution.Inventory(new CollisionsInfo { AuthenticationSchemes = [Scheme("Cookies", "Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationHandler")] }));

        var scheme = cards.Single(card => card.Kind == "auth-scheme");
        await Assert.That(scheme.Places.Select(place => place.Became)).Contains("options.SignInScheme = \"AlphaCookies\";").And.Contains("options.SignInScheme = \"BetaCookies\";");
    }

    [Test]
    [Arguments("OpenIdConnect", true)]
    [Arguments("Cookies", false)]
    public async Task AScheme_OfAModuleSentToSignInByAnother_IsAMarker_AtNoPageNamed(string challenge, bool marker)
    {
        // eShop's storefront: its pages read the cookie and send to Identity by OpenID Connect. [Authorize] with the
        // cookie's name sent to /Account/Login instead, which the application does not have.
        using var solution = new Solution();
        foreach (var module in new[] { "Alpha", "Beta" })
        {
            solution.Write($"{module}/Setup.cs", $"static class Setup\n{{\n    static void Add(IServiceCollection services) => services.AddAuthentication().AddCookie(options => options.LoginPath = \"/{module}\");\n}}\n");
        }

        solution.Write("Alpha/Pages/Cart.razor", "@page \"/cart\"\n@attribute [Authorize]\n");
        var inventory = solution.Inventory(new CollisionsInfo { AuthenticationSchemes = [Scheme("Cookies", "Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationHandler")] });
        foreach (var host in inventory.Hosts)
        {
            host.Runtime = new ProbeOutput { DefaultAuthenticateScheme = "Cookies", DefaultChallengeScheme = challenge };
        }

        var scheme = solution.Find(inventory).Single(card => card.Kind == "auth-scheme");

        await Assert.That(Settle.Of(scheme)).IsEqualTo(marker ? Settlement.Mark : Settlement.Apply);
        if (marker)
        {
            await Assert.That(scheme.Why).Contains("Alpha: Cookies, then OpenIdConnect").And.Contains("Alpha/Pages/Cart.razor:2");
            await Assert.That(scheme.Places.Select(place => place.File)).IsEquivalentTo(["Alpha/Setup.cs", "Beta/Setup.cs"]);
        }
        else
        {
            await Assert.That(scheme.Places.Select(place => place.Became)).Contains("@attribute [Authorize(AuthenticationSchemes = \"AlphaCookies\")]");
        }
    }

    private static NameCollision EndpointName(string name) => new()
    {
        Name = name,
        Sites = [new NameSite { Service = "Alpha", Where = "GET /alpha" }, new NameSite { Service = "Beta", Where = "GET /beta" }],
    };

    [Test]
    public async Task AnEndpointName_ByALiteral_Nameof_OrAConstant_IsRenamed_WhereItIsNamedAndLinkedBy()
    {
        using var solution = new Solution();
        solution.Write("Alpha/Endpoints.cs", """
            static class Endpoints
            {
                static void Map(IEndpointRouteBuilder app)
                {
                    app.MapGet("/alpha/{id}", (int id) => id).WithName("GetItem");
                    app.MapPost("/alpha", () => Results.CreatedAtRoute("GetItem", new { id = 1 }));
                }
            }
            """);
        solution.Write("Beta/Endpoints.cs", """
            static class BetaNames
            {
                public const string Get = "GetItem";
            }

            static class Endpoints
            {
                static void Map(IEndpointRouteBuilder app, LinkGenerator links, HttpContext context)
                {
                    app.MapGet("/beta/{id}", (int id) => id).WithName(BetaNames.Get);
                    app.MapGet("/beta/link", () => links.GetPathByName(context, BetaNames.Get, new { id = 1 }));
                }
            }
            """);

        var card = solution.Find(solution.Inventory(new CollisionsInfo { EndpointNames = [EndpointName("GetItem")] })).Single(card => card.Kind == "endpoint-name");

        await Assert.That(Settle.Of(card)).IsEqualTo(Settlement.Apply);
        await Assert.That(card.Places.Select(place => place.Became ?? "")).IsEquivalentTo(
        [
            "app.MapGet(\"/alpha/{id}\", (int id) => id).WithName(\"AlphaGetItem\");",
            "app.MapPost(\"/alpha\", () => Results.CreatedAtRoute(\"AlphaGetItem\", new { id = 1 }));",
            "app.MapGet(\"/beta/{id}\", (int id) => id).WithName(\"BetaGetItem\");",
            "app.MapGet(\"/beta/link\", () => links.GetPathByName(context, \"BetaGetItem\", new { id = 1 }));",
        ]);
    }

    [Test]
    public async Task AnEndpointName_ByAnExpression_IsAMarker_AtTheNamingLine()
    {
        using var solution = new Solution();
        foreach (var module in new[] { "Alpha", "Beta" })
        {
            solution.Write($"{module}/Endpoints.cs", "static class Endpoints\n{\n    static void Map(IEndpointRouteBuilder app) => app.MapGet(\"/x\", () => 1).WithName(\"Find\" + \"Item\");\n}\n");
        }

        var card = solution.Find(solution.Inventory(new CollisionsInfo { EndpointNames = [EndpointName("FindItem")] })).Single(card => card.Kind == "endpoint-name");

        await Assert.That(Settle.Of(card)).IsEqualTo(Settlement.Mark);
        await Assert.That(card.Why).Contains("names it by nothing of its own code the syntax gives");
    }

    [Test]
    public async Task ARoute_TwoModulesServe_WithLambdasOfTheirOwn_IsAMarker_InTheModuleClasses()
    {
        using var solution = new Solution();
        var collisions = new CollisionsInfo
        {
            Routes =
            [
                new RouteCollision
                {
                    Route = "/",
                    Sites =
                    [
                        new RouteSite { Service = "Alpha", Route = "/", Methods = ["GET"], Handler = "Program.<<Main>$>b__0_0", Assembly = "Alpha" },
                        new RouteSite { Service = "Beta", Route = "/", Methods = ["GET"], Handler = "Beta.Module.<Configure>b__1_0", Assembly = "Beta" },
                    ],
                },
            ],
        };

        var card = solution.Find(solution.Inventory(collisions)).Single(card => card.Kind == "route-collision");

        await Assert.That(Settle.Of(card)).IsEqualTo(Settlement.Mark);
        await Assert.That(card.Places.Select(place => $"{place.File}:{place.Line}")).IsEquivalentTo(["Alpha/Module.cs:3", "Beta/Module.cs:3"]);
        // The compiled names change between runs; the marker's text does not.
        await Assert.That(card.Why).Contains("Alpha: GET a lambda of its own; Beta: GET a lambda of its own");
    }

    [Test]
    public async Task ARoutesMarker_StandsAtTheLineThatMapsIt_WhereTheModuleMapsItByItsLiteral()
    {
        // progcoder's MapGet("/", …) and eShop's WebhookClient @page "/": the markers stood at class Module.
        using var solution = new Solution();
        solution.Write("Alpha/Module.cs", "namespace Alpha;\n\ninternal sealed class Module : ModuleBase\n{\n    public override void Configure(IApplicationBuilder app)\n    {\n        app.UseEndpoints(endpoints => endpoints.MapGet(\"/\", () => \"alpha\"));\n    }\n}\n");
        solution.Write("Beta/Components/Pages/Home.razor", "@page \"/\"\n<h1>Beta</h1>\n");
        var collisions = new CollisionsInfo
        {
            Routes =
            [
                new RouteCollision
                {
                    Route = "/",
                    Sites =
                    [
                        new RouteSite { Service = "Alpha", Route = "/", Methods = ["GET"], Handler = "Alpha.Module.<Configure>b__1_0", Assembly = "Alpha" },
                        new RouteSite { Service = "Beta", Route = "/", Methods = ["GET"], Handler = "Beta.Components.Pages.Home", Assembly = "Beta" },
                    ],
                },
            ],
        };

        var card = solution.Find(solution.Inventory(collisions)).Single(card => card.Kind == "route-collision");

        await Assert.That(card.Places.Select(place => $"{place.File}:{place.Line}")).IsEquivalentTo(["Alpha/Module.cs:7", "Beta/Components/Pages/Home.razor:1"]);
    }

    [Test]
    public async Task ARoutesMarker_StandsAtADefaultPathsMapper_TheSharedCodes_AndAGroupsRoute()
    {
        // arcade 1: /metrics — auth's MapPrometheusScrapingEndpoint() and the games' MapMetrics() in the shared
        // GamePipeline.cs:60 — stood at 17 lines of class Module. run-aspnetcore D8, eShop Д2: a route inside MapGroup.
        using var solution = new Solution();
        solution.Write("Alpha/Module.cs", "namespace Alpha;\n\ninternal sealed class Module : ModuleBase\n{\n    public override void Configure(IApplicationBuilder app)\n    {\n        app.UseEndpoints(endpoints => endpoints.MapPrometheusScrapingEndpoint());\n    }\n}\n");
        solution.Write("Shared/GamePipeline.cs", "namespace Shared;\n\npublic static class GamePipeline\n{\n    public static WebApplication UseGameDefaults(this WebApplication app)\n    {\n        app.MapMetrics();\n        return app;\n    }\n}\n");
        solution.Write("Beta/Module.cs", "namespace Beta;\n\ninternal sealed class Module : ModuleBase\n{\n}\n");
        solution.Write("Alpha/Products.cs", "namespace Alpha;\n\npublic static class Products\n{\n    public static void Map(IEndpointRouteBuilder app)\n    {\n        var api = app.MapGroup(\"/api\");\n        api.MapGet(\"/products\", () => 1);\n    }\n}\n");
        solution.Write("Beta/Products.cs", "namespace Beta;\n\npublic static class Products\n{\n    public static void Map(IEndpointRouteBuilder app) => app.MapGet(\"/api/products\", () => 2);\n}\n");
        var collisions = new CollisionsInfo
        {
            Routes =
            [
                new RouteCollision
                {
                    Route = "/metrics",
                    Sites =
                    [
                        new RouteSite { Service = "Alpha", Route = "/metrics", Methods = ["GET"], Handler = "OpenTelemetry.Exporter.PrometheusExporterMiddleware.InvokeAsync", Assembly = "OpenTelemetry.Exporter.Prometheus.AspNetCore" },
                        new RouteSite { Service = "Beta", Route = "/metrics", Methods = ["GET"], Handler = "Prometheus.MetricServerMiddleware.Invoke", Assembly = "Prometheus.AspNetCore" },
                    ],
                },
                new RouteCollision
                {
                    Route = "/api/products",
                    Sites =
                    [
                        new RouteSite { Service = "Alpha", Route = "/api/products", Methods = ["GET"], Handler = "Alpha.Products.<Map>b__0_0", Assembly = "Alpha" },
                        new RouteSite { Service = "Beta", Route = "/api/products", Methods = ["GET"], Handler = "Beta.Products.<Map>b__0_0", Assembly = "Beta" },
                    ],
                },
            ],
        };

        var cards = solution.Find(solution.Inventory(collisions)).Where(card => card.Kind == "route-collision").ToList();

        var metrics = cards.Single(card => card.Title.Contains("/metrics", StringComparison.Ordinal));
        await Assert.That(metrics.Places.Select(place => $"{place.File}:{place.Line}")).IsEquivalentTo(["Alpha/Module.cs:7", "Shared/GamePipeline.cs:7"]);
        var products = cards.Single(card => card.Title.Contains("/api/products", StringComparison.Ordinal));
        await Assert.That(products.Places.Select(place => $"{place.File}:{place.Line}")).IsEquivalentTo(["Alpha/Products.cs:8", "Beta/Products.cs:5"]);
    }

    [Test]
    public async Task AnActionsMarker_IsInItsOwnController_NotAtAnotherActionOfTheSameEnding()
    {
        // The trial of 0.19: [HttpPost("check")] under one controller's [Route], and the marker stood at another's "check".
        using var solution = new Solution();
        foreach (var service in new[] { "Alpha", "Beta" })
        {
            solution.Write($"{service}/AdminController.cs", $"namespace {service};\n\n[Route(\"admin\")]\npublic class AdminController : ControllerBase\n{{\n    [HttpGet(\"check\")]\n    public IActionResult Check() => Ok();\n}}\n");
            solution.Write($"{service}/StockController.cs", $"namespace {service};\n\n[Route(\"stock\")]\npublic class StockController : ControllerBase\n{{\n    [HttpGet(\"check\")]\n    public IActionResult Check() => Ok();\n}}\n");
        }

        RouteSite Site(string service) => new() { Service = service, Route = "/stock/check", Methods = ["GET"], Handler = $"{service}.StockController.Check", Assembly = service };
        var collisions = new CollisionsInfo { Routes = [new RouteCollision { Route = "/stock/check", Sites = [Site("Alpha"), Site("Beta")] }] };

        var card = solution.Find(solution.Inventory(collisions)).Single(card => card.Kind == "route-collision");

        await Assert.That(card.Places.Select(place => $"{place.File}:{place.Line}")).IsEquivalentTo(["Alpha/StockController.cs:7", "Beta/StockController.cs:7"]);
    }

    [Test]
    public async Task ARoutesMarker_OfServicesThatShareAHandler_SaysTheHandlersCollide_NotTheServices()
    {
        // arcade (round 6, 3.1): /metrics of auth, admin, promo, l18n — one OTel handler, one statement in one host — and of the
        // games' prometheus-net read as one collision of seventeen services.
        using var solution = new Solution();
        foreach (var service in new[] { "Alpha", "Gamma" })
        {
            solution.Write($"{service}/Module.cs", $"namespace {service};\n\ninternal sealed class Module : ModuleBase\n{{\n    public override void Configure(IApplicationBuilder app)\n    {{\n        app.UseEndpoints(endpoints => endpoints.MapPrometheusScrapingEndpoint());\n    }}\n}}\n");
        }

        solution.Write("Beta/Module.cs", "namespace Beta;\n\ninternal sealed class Module : ModuleBase\n{\n    public override void Configure(IApplicationBuilder app) => app.UseEndpoints(endpoints => endpoints.MapMetrics());\n}\n");
        static RouteSite Site(string service, bool otel) => otel
            ? new RouteSite { Service = service, Route = "/metrics", Methods = ["GET"], Handler = "OpenTelemetry.Exporter.PrometheusExporterMiddleware.InvokeAsync", Assembly = "OpenTelemetry.Exporter.Prometheus.AspNetCore" }
            : new RouteSite { Service = service, Route = "/metrics", Methods = ["GET"], Handler = "Prometheus.MetricServerMiddleware.Invoke", Assembly = "Prometheus.AspNetCore" };
        var services = new[] { "Alpha", "Beta", "Gamma" };
        var inventory = new InventoryDocument
        {
            Root = solution.Root,
            Projects = [.. services.Select(project => new ProjectInfo { Path = $"{project}/{project}.csproj" })],
            Hosts = [.. services.Select(service => new HostInfo { Service = service, Project = $"{service}/{service}.csproj" })],
            Collisions = new CollisionsInfo { Routes = [new RouteCollision { Route = "/metrics", Sites = [Site("Alpha", true), Site("Beta", false), Site("Gamma", true)] }] },
        };

        var card = Compatibility.Find(inventory, inventory.Hosts, new View(solution.Root), solution.Root).Single(card => card.Kind == "route-collision");

        await Assert.That(card.Why).StartsWith("2 handlers: OpenTelemetry.Exporter.PrometheusExporterMiddleware.InvokeAsync — Alpha, Gamma; Prometheus.MetricServerMiddleware.Invoke — Beta. The services that map one handler are one statement in one host");
        await Assert.That(card.Choice).Contains("the services of one handler keep one path");
    }

    [Test]
    public async Task AConventionalRouteAgainstAPage_ItsMarkerSaysThePageWins_NotThatTheRequestFails()
    {
        // eShop D10 (round 6, 3.4): identity-api's MapDefaultControllerRoute (Order 1 and more) against the WebApp's @page "/"
        // (Order 0) — "the request matched multiple endpoints" was not so: the page wins, identity loses "/" silently.
        using var solution = new Solution();
        solution.Write("Alpha/Module.cs", "namespace Alpha;\n\ninternal sealed class Module : ModuleBase\n{\n}\n");
        solution.Write("Beta/Module.cs", "namespace Beta;\n\ninternal sealed class Module : ModuleBase\n{\n}\n");
        var collisions = new CollisionsInfo
        {
            Routes =
            [
                new RouteCollision
                {
                    Route = "/",
                    Sites =
                    [
                        new RouteSite { Service = "Alpha", Route = "/", Template = "{controller=Home}/{action=Index}/{id?}", Handler = "Alpha.HomeController.Index", Assembly = "Alpha" },
                        new RouteSite { Service = "Beta", Route = "/", Methods = ["GET"], Handler = "Beta.Components.Pages.Home", Assembly = "Beta" },
                    ],
                },
            ],
        };

        var card = solution.Find(solution.Inventory(collisions)).Single(card => card.Kind == "route-collision");

        await Assert.That(card.Why).Contains("Alpha's conventional route ({controller=Home}/{action=Index}/{id?}) has a higher Order than an endpoint mapped to the path itself, which wins: in one host the request goes to Beta, and Alpha loses / without an error.")
            .And.DoesNotContain("matched multiple endpoints");
    }

    [Test]
    public async Task ARoutesMarker_IsNotAtAGroupsRoot_ButAtTheConventionsRoot_AndAtARoutesConstant()
    {
        // eShop (round 4, 3.1): the marker of "/" stood at api.MapGet("/") of OrdersApi, api a MapGroup("api/orders");
        // Identity's MapDefaultControllerRoute() had none; progcoder's route by a constant stood at a handler.
        using var solution = new Solution();
        solution.Write("Alpha/OrdersApi.cs", "namespace Alpha;\n\npublic static class OrdersApi\n{\n    public static void Map(IEndpointRouteBuilder app)\n    {\n        var api = app.MapGroup(\"api/orders\");\n        api.MapGet(\"/\", () => 1);\n    }\n}\n");
        solution.Write("Alpha/Module.cs", "namespace Alpha;\n\ninternal sealed class Module : ModuleBase\n{\n    public override void Configure(IApplicationBuilder app)\n    {\n        app.UseEndpoints(endpoints => endpoints.MapDefaultControllerRoute());\n    }\n}\n");
        solution.Write("Beta/Components/Pages/Home.razor", "@page \"/\"\n<h1>Beta</h1>\n");
        solution.Write("Alpha/ApiRoutes.cs", "namespace Alpha;\n\npublic static class ApiRoutes\n{\n    public const string Base = \"search/products\";\n}\n");
        solution.Write("Beta/Search.cs", "namespace Beta;\n\npublic static class Search\n{\n    public static void Map(IEndpointRouteBuilder app) => app.MapGet(\"/search/products\", () => 2);\n}\n");
        var collisions = new CollisionsInfo
        {
            Routes =
            [
                new RouteCollision
                {
                    Route = "/",
                    Sites =
                    [
                        new RouteSite { Service = "Alpha", Route = "/", Methods = ["GET"], Handler = "Microsoft.AspNetCore.Mvc.ControllerBase", Assembly = "Microsoft.AspNetCore.Mvc.Core" },
                        new RouteSite { Service = "Beta", Route = "/", Methods = ["GET"], Handler = "Beta.Components.Pages.Home", Assembly = "Beta" },
                    ],
                },
                new RouteCollision
                {
                    Route = "/search/products",
                    Sites =
                    [
                        new RouteSite { Service = "Alpha", Route = "/search/products", Methods = ["GET"], Handler = "Alpha.Handlers.Search", Assembly = "Alpha" },
                        new RouteSite { Service = "Beta", Route = "/search/products", Methods = ["GET"], Handler = "Beta.Search.<Map>b__0_0", Assembly = "Beta" },
                    ],
                },
            ],
        };

        var cards = solution.Find(solution.Inventory(collisions)).Where(card => card.Kind == "route-collision").ToList();

        var root = cards.Single(card => card.Title.Contains("\"/\"", StringComparison.Ordinal) || card.Key.EndsWith("|/", StringComparison.Ordinal));
        await Assert.That(root.Places.Select(place => $"{place.File}:{place.Line}")).IsEquivalentTo(["Alpha/Module.cs:7", "Beta/Components/Pages/Home.razor:1"]);
        var search = cards.Single(card => card.Title.Contains("/search/products", StringComparison.Ordinal));
        await Assert.That(search.Places.Select(place => $"{place.File}:{place.Line}")).IsEquivalentTo(["Alpha/ApiRoutes.cs:5", "Beta/Search.cs:5"]);
    }

    [Test]
    public async Task AModuleFindingFilesByItsContentRoot_IsAMarker_ItsProgramToo_ButItsConfiguration()
    {
        // 0.12's trial: eShop's Catalog read its pictures by the content root at Program.cs:20, in a lambda join moved into its
        // module — join's problem, a round after convert's. The program's SetBasePath is the configuration's, join's to take.
        using var solution = new Solution();
        solution.Write("Alpha/Pictures.cs", "class Pictures(IWebHostEnvironment env)\n{\n    public string Folder => Path.Combine(env.ContentRootPath, \"Pics\");\n}\n");
        solution.Write("Alpha/Program.cs", "builder.Configuration.SetBasePath(builder.Environment.ContentRootPath);\nbuilder.Services.AddKeyedSingleton<IFileProvider>(\"pics\", (services, _) =>\n    new PhysicalFileProvider(Path.Combine(services.GetRequiredService<IWebHostEnvironment>().ContentRootPath, \"Pics\")));\n");

        solution.Write("Alpha/Module.cs", "using FusionModules;\n\nnamespace Shop.Alpha;\n\ninternal sealed class Module : ModuleBase\n{\n}\n");

        var card = solution.Find(solution.Inventory(new CollisionsInfo())).Single(card => card.Kind == "content-root");

        await Assert.That(card.Places.Select(place => $"{place.File}:{place.Line}")).IsEquivalentTo(["Alpha/Pictures.cs:3", "Alpha/Program.cs:3"]);
        // eShop (round 4, 3.1): typeof(Module) did not compile in another namespace; the files' copy to the output was not said.
        // Round 5, eShop D4: Catalog.API.Module did not either, in eShop.Catalog.API.Infrastructure — global:: it is.
        await Assert.That(card.Choice).Contains("typeof(global::Shop.Alpha.Module)").And.Contains("CopyToOutputDirectory=\"PreserveNewest\"");

        // eShop D7 (round 6, 1.11): done to the letter, the primary constructor's env was unread — CS9113 under TreatWarningsAsErrors.
        await Assert.That(card.Choice).Contains("(IWebHostEnvironment env of a primary constructor) goes too: unread, it is CS9113");
    }

    [Test]
    public async Task AKey_ValuedOtherwiseInTwoSettingsFiles_IsOneLineOfTheReport_WithEveryFilesPlaces()
    {
        using var solution = new Solution();
        solution.Write("Shared/Site.cs", "public static class Site\n{\n    public static string Title(IConfiguration configuration) => configuration[\"Site:Title\"] ?? \"\";\n}\n");
        var configuration = new Dictionary<string, SortedDictionary<string, SortedDictionary<string, string?>>>(StringComparer.Ordinal);
        foreach (var module in new[] { "Alpha", "Beta" })
        {
            solution.Write($"{module}/appsettings.json", $"{{\n  \"Site\": {{\n    \"Title\": \"{module}\"\n  }}\n}}\n");
            solution.Write($"{module}/appsettings.Development.json", $"{{\n  \"Site\": {{\n    \"Title\": \"{module} dev\"\n  }}\n}}\n");
            configuration[module] = new(StringComparer.Ordinal)
            {
                ["appsettings.json"] = new(StringComparer.Ordinal) { ["Site:Title"] = module },
                ["appsettings.Development.json"] = new(StringComparer.Ordinal) { ["Site:Title"] = $"{module} dev" },
            };
        }

        var keys = solution.Find(solution.Inventory(new CollisionsInfo(), configuration)).Where(card => card.Kind == "settings-key").ToList();

        await Assert.That(keys).Count().IsEqualTo(1);
        // Join's to settle: a line of the report, no marker.
        await Assert.That(Settle.Of(keys[0])).IsEqualTo(Settlement.Difference);
        await Assert.That(keys[0].Title).Contains("'Site:Title' (appsettings.Development.json, appsettings.json)");
        await Assert.That(keys[0].Places.Select(place => place.File)).Contains("Alpha/appsettings.json").And.Contains("Alpha/appsettings.Development.json").And.Contains("Shared/Site.cs");
    }

    [Test]
    public async Task AConnectionMostModulesValueAlike_ReadBySharedCode_ItsDoSaysWhatTheEditChanges_InASentence()
    {
        // arcade's simulator (round 4, 2.6): "arcade-simulator ran with … read it in the host — … Set it in their settings below."
        using var solution = new Solution();
        solution.Write("Shared/Db.cs", "public static class Db\n{\n    public static string Common(IConfiguration configuration) => configuration.GetConnectionString(\"common\") ?? \"\";\n}\n");
        var configuration = new Dictionary<string, SortedDictionary<string, SortedDictionary<string, string?>>>(StringComparer.Ordinal);
        foreach (var (module, value) in new[] { ("Alpha", "Host=a"), ("Beta", "Host=a"), ("Gamma", "Host=g") })
        {
            solution.Write($"{module}/appsettings.json", $"{{\n  \"ConnectionStrings\": {{\n    \"common\": \"{value}\"\n  }}\n}}\n");
            configuration[module] = new(StringComparer.Ordinal) { ["appsettings.json"] = new(StringComparer.Ordinal) { ["ConnectionStrings:common"] = value } };
        }

        solution.Write("Gamma/Gamma.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        var inventory = solution.Inventory(new CollisionsInfo(), configuration);
        inventory.Projects.Add(new ProjectInfo { Path = "Gamma/Gamma.csproj", TransitiveProjectReferences = ["Shared/Shared.csproj"] });
        inventory.Hosts.Add(new HostInfo { Service = "Gamma", Project = "Gamma/Gamma.csproj", Configuration = configuration["Gamma"] });

        var card = solution.Find(inventory).Single(card => card.Kind == "settings-key");

        await Assert.That(card.Choice).Contains("Gamma, which ran with \"Host=g\", reads that one in the host — another database for that module")
            .And.Contains("convert writes it in its settings at the lines of this marker; run alone, that service reads it too")
            .And.DoesNotContain("below");
    }

    [Test]
    public async Task TwoModulesMartenStores_AreAMarkerOfConverts_BeforeJoinStopsAtThem()
    {
        // The second case (0.15): convert said nothing of Catalog's and Basket's AddMarten, each with a database of its own;
        // join stopped at them, a step later.
        using var solution = new Solution();
        solution.Write("Alpha/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddMarten(opts => opts.Connection(builder.Configuration.GetConnectionString(\"Alpha\")!)).UseLightweightSessions();\n");
        solution.Write("Alpha/Repository.cs", "class Repository(IDocumentSession session)\n{\n}\n");
        solution.Write("Beta/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddMarten(opts => opts.Connection(builder.Configuration.GetConnectionString(\"Beta\")!)).UseLightweightSessions();\n");

        var card = solution.Find(solution.Inventory(new CollisionsInfo())).Single();

        await Assert.That(card.Key).IsEqualTo("one-per-process|Marten.IDocumentStore");
        await Assert.That(card.Title).IsEqualTo("IDocumentStore: Alpha and Beta each configure one with AddMarten, and one process has one");
        await Assert.That(Settle.Unmade(card)).IsEqualTo(Settlement.Mark);
        await Assert.That(card.Places.Select(place => $"{place.File}:{place.Line}")).IsEquivalentTo(["Alpha/Program.cs:2", "Beta/Program.cs:2", "Alpha/Repository.cs:1"]);

        // A store of its own, as the marker says; or the same store, which the two services share already.
        solution.Write("Beta/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddMartenStore<IBetaStore>(opts => opts.Connection(builder.Configuration.GetConnectionString(\"Beta\")!));\n");
        await Assert.That(solution.Find(solution.Inventory(new CollisionsInfo()))).IsEmpty();
        solution.Write("Beta/Program.cs", await File.ReadAllTextAsync(Path.Combine(solution.Root, "Alpha", "Program.cs")));
        await Assert.That(solution.Find(solution.Inventory(new CollisionsInfo()))).IsEmpty();
    }

    [Test]
    public async Task TheLinesOfAFile_AreMappedThroughAnEdit()
    {
        string[] then = ["a", "b", "c", "d", "e"];
        string[] now = ["a", "x", "y", "c", "d", "e", "f"];

        var map = Markers.LineMap(then, now);

        await Assert.That(map).IsEquivalentTo([0, -1, 3, 4, 5]);
    }
}
