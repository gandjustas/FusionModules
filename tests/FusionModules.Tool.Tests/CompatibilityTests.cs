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
    public async Task AModuleFindingFilesByItsContentRoot_IsAMarker_ButItsProgram()
    {
        using var solution = new Solution();
        solution.Write("Alpha/Pictures.cs", "class Pictures(IWebHostEnvironment env)\n{\n    public string Folder => Path.Combine(env.ContentRootPath, \"Pics\");\n}\n");
        solution.Write("Alpha/Program.cs", "var root = builder.Environment.ContentRootPath;\n");

        var card = solution.Find(solution.Inventory(new CollisionsInfo())).Single(card => card.Kind == "content-root");

        await Assert.That(card.Places.Select(place => $"{place.File}:{place.Line}")).IsEquivalentTo(["Alpha/Pictures.cs:3"]);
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
    public async Task TheLinesOfAFile_AreMappedThroughAnEdit()
    {
        string[] then = ["a", "b", "c", "d", "e"];
        string[] now = ["a", "x", "y", "c", "d", "e", "f"];

        var map = Markers.LineMap(then, now);

        await Assert.That(map).IsEquivalentTo([0, -1, 3, 4, 5]);
    }
}
