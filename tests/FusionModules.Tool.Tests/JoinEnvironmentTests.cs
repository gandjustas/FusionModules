namespace FusionModules.Tool.Tests;

/// <summary>
/// join's step 7 over files, nothing built or run: the AppHost runs the host (run-aspnetcore's and
/// eShop's AppHosts), and what join only names — a compose file's service, a gateway's address.
/// </summary>
public class JoinEnvironmentTests
{
    private static (HostInfo, ProjectInfo) Module(string service, string name) =>
        (new HostInfo { Service = service, Project = $"{name}/{name}.csproj" }, new ProjectInfo { Path = $"{name}/{name}.csproj", Name = name, AssemblyName = name });

    /// <summary>The AppHost with each chain on one line, as its calls are written on lines of their own.</summary>
    private static string OneLine(string text) => System.Text.RegularExpressions.Regex.Replace(text, @"\r?\n[ \t]+\.", ".");

    [Test]
    public async Task TheAppHost_RunsTheHost_WithWhatTheServicesResourcesHad_AndTheirResourcesGo()
    {
        using var fixture = new Fixture(
            ("AppHost/AppHost.csproj", "<Project Sdk=\"Aspire.AppHost.Sdk/9.0.0\">\n  <ItemGroup>\n    <ProjectReference Include=\"../Basket.API/Basket.API.csproj\" />\n  </ItemGroup>\n</Project>\n"),
            ("AppHost/Program.cs", """
                var builder = DistributedApplication.CreateBuilder(args);
                var cache = builder.AddRedis("cache");
                var basket = builder.AddProject<Projects.Basket_API>("basket-api")
                    .WithReference(cache)
                    .WaitFor(cache);
                var catalog = builder.AddProject<Projects.Catalog_API>("catalog-api");
                builder.AddProject<Projects.Web>("web")
                    .WithReference(basket)
                    .WithReference(catalog);
                builder.Build().Run();

                """),
            ("ModulesHost/ModulesHost.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"));
        var after = new InventoryDocument { Projects = [new ProjectInfo { Path = "AppHost/AppHost.csproj", Name = "AppHost", Kind = "aspire-host" }] };
        var joiner = Joiner.Over(fixture.Root);
        var overlay = new Overlay();
        Files.Overlay = overlay;
        bool held;
        try
        {
            held = joiner.Surroundings(fixture["ModulesHost/ModulesHost.csproj"], [Module("basket-api", "Basket.API"), Module("catalog-api", "Catalog.API")], after);
        }
        finally
        {
            Files.Overlay = null;
        }

        var text = overlay.Text(fixture["AppHost/Program.cs"]) ?? "";
        await Assert.That(held).IsTrue().Because(string.Join("\n", joiner.Report.Problems.Select(problem => problem.OneLine)));
        await Assert.That(text).Contains("AddProject<Projects.ModulesHost>(\"moduleshost\")");
        await Assert.That(text).Contains("ASPNETCORE_HOSTINGSTARTUPASSEMBLIES").And.Contains("Basket.API;Catalog.API");
        await Assert.That(text).DoesNotContain("AddProject<Projects.Basket_API>").And.DoesNotContain("AddProject<Projects.Catalog_API>");
        await Assert.That(text).Contains("WaitFor(cache)");
        await Assert.That(overlay.Text(fixture["AppHost/AppHost.csproj"]) ?? "").Contains("../ModulesHost/ModulesHost.csproj");
    }

    [Test]
    public async Task AServiceThatWaitedForAnother_BothModulesNow_IsSaid()
    {
        // The pilot on eShop: order-processor waited for ordering-api, whose start runs the migrations. In one process it asked
        // the database before them: relation "ordering.orders" does not exist, and join had taken the wait out without a word.
        using var fixture = new Fixture(
            ("AppHost/AppHost.csproj", "<Project Sdk=\"Aspire.AppHost.Sdk/9.0.0\" />\n"),
            ("AppHost/Program.cs", """
                var builder = DistributedApplication.CreateBuilder(args);
                var db = builder.AddPostgres("db");
                var ordering = builder.AddProject<Projects.Ordering>("ordering-api")
                    .WaitFor(db);
                builder.AddProject<Projects.Processor>("order-processor")
                    .WaitFor(ordering);
                var web = builder.AddProject<Projects.Web>("web")
                    .WithReference(ordering);
                web.WaitFor(ordering);
                builder.Build().Run();

                """),
            ("Web/Web.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"));
        var after = new InventoryDocument { Projects = [new ProjectInfo { Path = "AppHost/AppHost.csproj", Name = "AppHost", Kind = "aspire-host" }] };
        var joiner = Joiner.Over(fixture.Root);
        Files.Overlay = new Overlay();
        try
        {
            joiner.Surroundings(fixture["Web/Web.csproj"], [Module("ordering-api", "Ordering"), Module("order-processor", "Processor")], after);
        }
        finally
        {
            Files.Overlay = null;
        }

        var said = joiner.Report.Said().Where(note => note.Contains(" waited for ", StringComparison.Ordinal)).ToList();
        await Assert.That(said.Select(note => note[..note.IndexOf(" — ", StringComparison.Ordinal)])).IsEquivalentTo([
            "AppHost/Program.cs: order-processor waited for ordering-api (.WaitFor(ordering)), and nothing waits now: they are one process",
            "AppHost/Program.cs: web waited for ordering-api (.WaitFor(ordering)), and nothing waits now: they are one process",
        ]);
        await Assert.That(said[0]).Contains("its migrations");
    }

    [Test]
    public async Task AHostsResourceWithNoVariable_IsGivenOne_AndTheModulesReferences()
    {
        // The storefront taken as the host, builder.AddProject<Projects.Store>("store")… — a statement, as nothing
        // named it —, and join said the AppHost had no resource for the host.
        using var fixture = new Fixture(
            ("AppHost/AppHost.csproj", "<Project Sdk=\"Aspire.AppHost.Sdk/9.0.0\" />\n"),
            ("AppHost/Program.cs", """
                var builder = DistributedApplication.CreateBuilder(args);
                var cache = builder.AddRedis("cache");
                var stock = builder.AddProject<Projects.Stock>("stock")
                    .WithReference(cache);
                builder.AddProject<Projects.Store>("store")
                    .WithExternalHttpEndpoints()
                    .WithReference(stock);
                builder.Build().Run();

                """),
            ("Store/Store.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"));
        var after = new InventoryDocument { Projects = [new ProjectInfo { Path = "AppHost/AppHost.csproj", Name = "AppHost", Kind = "aspire-host" }] };
        var joiner = Joiner.Over(fixture.Root);
        var overlay = new Overlay();
        Files.Overlay = overlay;
        bool held;
        try
        {
            held = joiner.Surroundings(fixture["Store/Store.csproj"], [Module("stock", "Stock")], after);
        }
        finally
        {
            Files.Overlay = null;
        }

        var text = overlay.Text(fixture["AppHost/Program.cs"]) ?? "";
        await Assert.That(held).IsTrue().Because(string.Join("\n", joiner.Report.Problems.Select(problem => problem.OneLine)));
        await Assert.That(text).Contains("var store = builder.AddProject<Projects.Store>(\"store\")").And.Contains(".WithReference(cache)").And.Contains("ASPNETCORE_HOSTINGSTARTUPASSEMBLIES").Because(text);
        await Assert.That(text).DoesNotContain("AddProject<Projects.Stock>").Because(text);
    }

    [Test]
    public async Task AGrpcModulesName_AnswersAtTheHostsHttp2Endpoint_TheOthersAtHttp()
    {
        // eShop: join pointed services__basket-api__http__0 at the host's "http" endpoint,
        // HTTP/1.1, and the storefront's gRPC client of http://basket-api reached no Http2. Aspire makes the
        // host's resource an endpoint of each Kestrel:Endpoints entry — "grpc", Http2 — and that is where it goes.
        using var fixture = new Fixture(
            ("AppHost/AppHost.csproj", "<Project Sdk=\"Aspire.AppHost.Sdk/9.0.0\" />\n"),
            ("AppHost/Program.cs", """
                var builder = DistributedApplication.CreateBuilder(args);
                var basket = builder.AddProject<Projects.Basket_API>("basket-api");
                var catalog = builder.AddProject<Projects.Catalog_API>("catalog-api");
                var webApp = builder.AddProject<Projects.WebApp>("webapp")
                    .WithReference(basket)
                    .WithReference(catalog);
                builder.Build().Run();

                """),
            ("WebApp/WebApp.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"));
        var after = new InventoryDocument { Projects = [new ProjectInfo { Path = "AppHost/AppHost.csproj", Name = "AppHost", Kind = "aspire-host" }] };
        var joiner = Joiner.Over(fixture.Root);
        joiner.GrpcEndpointOf["basket-api"] = "grpc";
        var overlay = new Overlay();
        Files.Overlay = overlay;
        try
        {
            joiner.Surroundings(fixture["WebApp/WebApp.csproj"], [Module("basket-api", "Basket.API"), Module("catalog-api", "Catalog.API")], after);
        }
        finally
        {
            Files.Overlay = null;
        }

        var text = overlay.Text(fixture["AppHost/Program.cs"]) ?? "";
        await Assert.That(text).Contains(".WithEnvironment(\"services__basket-api__http__0\", webApp.GetEndpoint(\"grpc\"))").Because(text)
            .And.Contains(".WithEnvironment(\"services__catalog-api__http__0\", webApp.GetEndpoint(\"http\"))");
        await Assert.That(joiner.Report.Said()).Contains(note => note.Contains("services__basket-api__http__0 is the host's endpoint \"grpc\" — HTTP/2 for basket-api's gRPC", StringComparison.Ordinal));

        // The second migration: with an http entry alone https://basket-api fell back to DNS, and https+http://ordering-api took
        // the http entry, which the host redirected to https without the Bearer token. Each name answers at the host's https
        // too, where it has one.
        await Assert.That(text).Contains("context.EnvironmentVariables[\"services__basket-api__https__0\"]")
            .And.Contains("if (webApp.GetEndpoint(\"https\") is { Exists: true } https) context.EnvironmentVariables[\"services__catalog-api__https__0\"] = https;");
    }

    [Test]
    public async Task TheModulesResourcesOwnCalls_AreTheHostsOnce_TheirEndpointsNot_AndANameTheyCalled_AnswersAtTheHost()
    {
        // arcade: WithRelaxedLimits()/WithFastTimeouts() — environment, by the AppHost's own
        // extensions — went as "endpoints and checks"; the games' auth address was services__arcade-auth__http__0 alone,
        // no grpc; dice called auth by its name, and the host had no variable of it.
        using var fixture = new Fixture(
            ("AppHost/AppHost.csproj", "<Project Sdk=\"Aspire.AppHost.Sdk/9.0.0\" />\n"),
            ("AppHost/Program.cs", """
                var builder = DistributedApplication.CreateBuilder(args);
                var auth = builder.AddProject<Projects.Auth>("arcade-auth")
                    .WithRelaxedLimits()
                    .WithArcadeEndpoints()
                    .WithHttpHealthCheck("/health");
                var dice = builder.AddProject<Projects.Dice>("arcade-game-dice")
                    .WithRelaxedLimits()
                    .WithFastTimeouts()
                    .WithReference(auth);
                var monolith = builder.AddProject<Projects.Monolith>("monolith");
                var slots = builder.AddProject<Projects.Slots>("arcade-game-slots")
                    .WithReference(auth);
                builder.Build().Run();

                """),
            ("Monolith/Monolith.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"));
        var after = new InventoryDocument { Projects = [new ProjectInfo { Path = "AppHost/AppHost.csproj", Name = "AppHost", Kind = "aspire-host" }] };
        var joiner = Joiner.Over(fixture.Root);
        joiner.GrpcEndpointOf["arcade-auth"] = "grpc";
        var overlay = new Overlay();
        Files.Overlay = overlay;
        try
        {
            joiner.Surroundings(fixture["Monolith/Monolith.csproj"], [Module("arcade-auth", "Auth"), Module("arcade-game-dice", "Dice")], after);
        }
        finally
        {
            Files.Overlay = null;
        }

        var text = overlay.Text(fixture["AppHost/Program.cs"]) ?? "";
        await Assert.That(joiner.Report.Problems).IsEmpty().Because(string.Join("\n", joiner.Report.Problems.Select(problem => problem.OneLine)));
        await Assert.That(System.Text.RegularExpressions.Regex.Count(text, @"\.WithRelaxedLimits\(\)")).IsEqualTo(1).Because(text);
        await Assert.That(text).Contains(".WithFastTimeouts()").And.DoesNotContain("WithArcadeEndpoints").And.DoesNotContain("WithHttpHealthCheck");
        await Assert.That(OneLine(text)).Contains(".WithEnvironment(\"services__arcade-auth__http__0\", monolith.GetEndpoint(\"grpc\")).WithEnvironment(\"services__arcade-auth__grpc__0\", monolith.GetEndpoint(\"grpc\"))");
        await Assert.That(OneLine(text)).Contains("monolith.WithEnvironment(\"services__arcade-auth__http__0\", monolith.GetEndpoint(\"grpc\"))");
        await Assert.That(joiner.Report.Said()).Contains(note => note.Contains("arcade-auth's resource removed; not given the host's resource: .WithArcadeEndpoints() (endpoints and health checks are the host's own); .WithHttpHealthCheck(\"/health\") (endpoints and health checks are the host's own)", StringComparison.Ordinal));
        await Assert.That(joiner.Report.Said()).Contains(note => note.Contains("arcade-game-dice's resource removed; not given the host's resource: .WithReference(auth) (a module's of the host now: one process)", StringComparison.Ordinal));
        // Each call on a line of its own: they were one line of 600 characters.
        await Assert.That(text.Split('\n')).DoesNotContain(line => System.Text.RegularExpressions.Regex.Count(line, "services__") > 1);
        await Assert.That(joiner.Report.Said()).Contains(note => note.Contains("the host's resource monolith calls arcade-auth by name", StringComparison.Ordinal));
    }

    [Test]
    public async Task AServiceTheAppHostGaveANamedGrpcEndpoint_ItsHttpAddressIsTheHostsHttp_AndAReferenceToItselfIsSaid()
    {
        // arcade: WithArcadeEndpoints(grpc: true) gave arcade-auth an endpoint "grpc" of its own beside http —
        // services__arcade-auth__http__0, JWT's authority, went to the host's Http2 endpoint "grpc"; and dice.WithReference(dice),
        // a statement of its own, was taken out without a line.
        using var fixture = new Fixture(
            ("AppHost/AppHost.csproj", "<Project Sdk=\"Aspire.AppHost.Sdk/9.0.0\" />\n"),
            ("AppHost/Extensions/ArcadeResourceExtensions.cs", """
                public static class ArcadeResourceExtensions
                {
                    public static IResourceBuilder<ProjectResource> WithArcadeEndpoints(this IResourceBuilder<ProjectResource> svc, bool grpc = false)
                    {
                        if (grpc) svc.WithHttpEndpoint(name: "grpc");
                        return svc;
                    }
                }

                """),
            ("AppHost/Program.cs", """
                var builder = DistributedApplication.CreateBuilder(args);
                var auth = builder.AddProject<Projects.Auth>("arcade-auth")
                    .WithArcadeEndpoints(grpc: true);
                var dice = builder.AddProject<Projects.Dice>("arcade-game-dice")
                    .WithReference(auth);
                dice.WithReference(dice);
                var monolith = builder.AddProject<Projects.Monolith>("monolith");
                var slots = builder.AddProject<Projects.Slots>("arcade-game-slots")
                    .WithReference(auth);
                builder.Build().Run();

                """),
            ("Monolith/Monolith.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"));
        var after = new InventoryDocument { Projects = [new ProjectInfo { Path = "AppHost/AppHost.csproj", Name = "AppHost", Kind = "aspire-host" }] };
        var joiner = Joiner.Over(fixture.Root);
        joiner.GrpcEndpointOf["arcade-auth"] = "grpc";
        var overlay = new Overlay();
        Files.Overlay = overlay;
        try
        {
            joiner.Surroundings(fixture["Monolith/Monolith.csproj"], [Module("arcade-auth", "Auth"), Module("arcade-game-dice", "Dice")], after);
        }
        finally
        {
            Files.Overlay = null;
        }

        var text = overlay.Text(fixture["AppHost/Program.cs"]) ?? "";
        await Assert.That(joiner.Report.Problems).IsEmpty().Because(string.Join("\n", joiner.Report.Problems.Select(problem => problem.OneLine)));
        await Assert.That(OneLine(text)).Contains(".WithEnvironment(\"services__arcade-auth__http__0\", monolith.GetEndpoint(\"http\")).WithEnvironment(\"services__arcade-auth__grpc__0\", monolith.GetEndpoint(\"grpc\"))").Because(text);
        await Assert.That(text).DoesNotContain("monolith.WithReference(monolith)");
        await Assert.That(joiner.Report.Said()).Contains(note => note.Contains("services__arcade-auth__http__0 is the host's endpoint \"http\", services__arcade-auth__grpc__0 its \"grpc\"", StringComparison.Ordinal));
        await Assert.That(joiner.Report.Said()).Contains(note => note.Contains("WithReference(monolith) on the host's resource taken out: a reference or wait of its own", StringComparison.Ordinal));
        await Assert.That(Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(text).GetDiagnostics().Any()).IsFalse().Because(text);
    }

    [Test]
    public async Task GetEndpointOfTheHostsResource_ByANameItsKestrelEndpointsHaveNot_IsALine()
    {
        // eShop: GetEndpoint("http") and GetEndpoint(launchProfileName) of webApp, whose Kestrel:Endpoints
        // are Http and Grpc — with them Aspire makes the resource's endpoints of the entries, the launch profile's go.
        using var fixture = new Fixture(
            ("AppHost/AppHost.csproj", "<Project Sdk=\"Aspire.AppHost.Sdk/9.0.0\" />\n"),
            ("AppHost/Program.cs", """
                var builder = DistributedApplication.CreateBuilder(args);
                var launchProfileName = "https";
                var basket = builder.AddProject<Projects.Basket_API>("basket-api");
                var webApp = builder.AddProject<Projects.WebApp>("webapp", launchProfileName)
                    .WithReference(basket);
                var identity = builder.AddProject<Projects.Identity_API>("identity-api")
                    .WithEnvironment("WebAppClient", webApp.GetEndpoint(launchProfileName))
                    .WithEnvironment("Grpc", webApp.GetEndpoint("grpc"))
                    .WithEnvironment("Plain", webApp.GetEndpoint("http2"))
                    .WithEnvironment("Rest", webApp.GetEndpoint(Names.RestEndpoint))
                    .WithEnvironment("Admin", webApp.GetEndpoint(Names.AdminEndpoint));
                builder.Build().Run();

                """),
            // arcade: GetEndpoint(ArcadeResourceExtensions.RestEndpoint), a constant "http": the line said "a name
            // of a variable may be none of them" — its value is read where the AppHost's code declares it.
            ("AppHost/Names.cs", "internal static class Names\n{\n    public const string RestEndpoint = \"http\";\n    public const string AdminEndpoint = \"admin\";\n}\n"),
            ("WebApp/WebApp.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("WebApp/appsettings.json", "{\n  \"Kestrel\": { \"Endpoints\": { \"Http\": { \"Url\": \"http://localhost:5045\" }, \"Grpc\": { \"Url\": \"http://localhost:5081\", \"Protocols\": \"Http2\" } } }\n}\n"));
        var after = new InventoryDocument { Projects = [new ProjectInfo { Path = "AppHost/AppHost.csproj", Name = "AppHost", Kind = "aspire-host" }] };
        var joiner = Joiner.Over(fixture.Root);
        var overlay = new Overlay();
        Files.Overlay = overlay;
        try
        {
            joiner.Surroundings(fixture["WebApp/WebApp.csproj"], [Module("basket-api", "Basket.API")], after);
        }
        finally
        {
            Files.Overlay = null;
        }

        var lines = joiner.Report.Said().Where(note => note.Contains("GetEndpoint(", StringComparison.Ordinal) && note.Contains("of the host's resource", StringComparison.Ordinal)).ToList();
        await Assert.That(lines).Count().IsEqualTo(3).Because(string.Join("\n", joiner.Report.Said()));
        await Assert.That(lines).DoesNotContain(note => note.Contains("Names.RestEndpoint", StringComparison.Ordinal));
        await Assert.That(lines).Contains(note => note.Contains("GetEndpoint(Names.AdminEndpoint)", StringComparison.Ordinal) && note.Contains("it has no \"admin\"", StringComparison.Ordinal));
        await Assert.That(lines).Contains(note => note.Contains("GetEndpoint(launchProfileName) of the host's resource — with Kestrel:Endpoints in WebApp/appsettings.json its endpoints are those entries, Http, Grpc", StringComparison.Ordinal));
        await Assert.That(lines).Contains(note => note.Contains("GetEndpoint(\"http2\")", StringComparison.Ordinal) && note.Contains("it has no \"http2\"", StringComparison.Ordinal));
    }

    [Test]
    public async Task TwoModulesResources_GivenOneOwnCallOfOtherArguments_IsAProblemAtEach()
    {
        // One process gets one — which is the owner's.
        using var fixture = new Fixture(
            ("AppHost/AppHost.csproj", "<Project Sdk=\"Aspire.AppHost.Sdk/9.0.0\" />\n"),
            ("AppHost/Program.cs", """
                var builder = DistributedApplication.CreateBuilder(args);
                var auth = builder.AddProject<Projects.Auth>("arcade-auth")
                    .WithLimits(10);
                var dice = builder.AddProject<Projects.Dice>("arcade-game-dice")
                    .WithLimits(20);
                var monolith = builder.AddProject<Projects.Monolith>("monolith");
                builder.Build().Run();

                """),
            ("Monolith/Monolith.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"));
        var after = new InventoryDocument { Projects = [new ProjectInfo { Path = "AppHost/AppHost.csproj", Name = "AppHost", Kind = "aspire-host" }] };
        var joiner = Joiner.Over(fixture.Root);
        var overlay = new Overlay();
        Files.Overlay = overlay;
        try
        {
            joiner.Surroundings(fixture["Monolith/Monolith.csproj"], [Module("arcade-auth", "Auth"), Module("arcade-game-dice", "Dice")], after);
        }
        finally
        {
            Files.Overlay = null;
        }

        var problems = joiner.Report.Problems.Where(problem => problem.Stage == "apphost").Select(problem => $"{problem.File}:{problem.Line}").ToList();
        await Assert.That(problems).IsEquivalentTo(["AppHost/Program.cs:2", "AppHost/Program.cs:4"]);
        await Assert.That(joiner.Report.Problems[0].Message).Contains("arcade-game-dice's resource is given .WithLimits(20), and arcade-auth's resource .WithLimits(10)");
    }

    [Test]
    public async Task TheModulesList_IsWrittenOnce_WhereTheHostsResourceHasItAlready()
    {
        // eShop: the host's resource had the list in its declaration's chain; a run that joined one more
        // service wrote a second .WithEnvironment("ASPNETCORE_HOSTINGSTARTUPASSEMBLIES", …).
        using var fixture = new Fixture(
            ("AppHost/AppHost.csproj", "<Project Sdk=\"Aspire.AppHost.Sdk/9.0.0\">\n  <ItemGroup>\n    <ProjectReference Include=\"../WebApp/WebApp.csproj\" />\n    <ProjectReference Include=\"../WebhookClient/WebhookClient.csproj\" />\n  </ItemGroup>\n</Project>\n"),
            ("AppHost/Program.cs", """
                var builder = DistributedApplication.CreateBuilder(args);
                var identityEndpoint = "http://localhost:5223";
                var webApp = builder.AddProject<Projects.WebApp>("webapp")
                    .WithEnvironment("ASPNETCORE_HOSTINGSTARTUPASSEMBLIES", "Basket.API");
                builder.AddProject<Projects.WebhookClient>("webhooksclient")
                    .WithEnvironment("IdentityUrl", identityEndpoint);
                webApp
                    .WithExternalHttpEndpoints()
                    .WithEnvironment("IdentityUrl", identityEndpoint);
                builder.Build().Run();

                """),
            ("WebApp/WebApp.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"));
        var after = new InventoryDocument { Projects = [new ProjectInfo { Path = "AppHost/AppHost.csproj", Name = "AppHost", Kind = "aspire-host" }] };
        var joiner = Joiner.Over(fixture.Root);
        var overlay = new Overlay();
        Files.Overlay = overlay;
        try
        {
            joiner.Surroundings(fixture["WebApp/WebApp.csproj"], [Module("basket-api", "Basket.API"), Module("webhooksclient", "WebhookClient")], after);
        }
        finally
        {
            Files.Overlay = null;
        }

        var text = overlay.Text(fixture["AppHost/Program.cs"]) ?? "";
        await Assert.That(System.Text.RegularExpressions.Regex.Count(text, "ASPNETCORE_HOSTINGSTARTUPASSEMBLIES")).IsEqualTo(1).Because(text + "\n" + string.Join("\n", joiner.Report.Said().Concat(joiner.Report.Problems.Select(problem => problem.OneLine))));
        await Assert.That(text).Contains("\"Basket.API;WebhookClient\"");
    }

    [Test]
    public async Task TheAppHost_ReferencesTheHostOnlyWhereItNamesItsType_AndNoLongerTheModules()
    {
        // eShop: its AppHost names projects by path (AddDotnetProject("webapp", "../WebApp")); join's reference
        // to WebApp brought WebApp's Extensions into it — CS0117. simple-store: the references to the seven
        // modules stayed, libraries now — ASPIRE004 seven times.
        using var fixture = new Fixture(
            ("ByPath/ByPath.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n    <PackageReference Include=\"Aspire.Hosting.AppHost\" />\n  </ItemGroup>\n</Project>\n"),
            ("ByPath/Program.cs", """
                var builder = DistributedApplication.CreateBuilder(args);
                var webApp = builder.AddDotnetProject("webapp", "../WebApp");
                builder.AddDotnetProject("basket-api", "../Basket.API");
                builder.Build().Run();

                """),
            ("ByType/ByType.csproj", "<Project Sdk=\"Aspire.AppHost.Sdk/9.0.0\">\n  <ItemGroup>\n    <ProjectReference Include=\"../Basket.API/Basket.API.csproj\" />\n    <ProjectReference Include=\"../Catalog.API/Catalog.API.csproj\" />\n  </ItemGroup>\n</Project>\n"),
            ("ByType/Program.cs", """
                var builder = DistributedApplication.CreateBuilder(args);
                builder.AddProject<Projects.Basket_API>("basket-api");
                builder.AddProject<Projects.Catalog_API>("catalog-api");
                builder.Build().Run();

                """),
            ("WebApp/WebApp.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"));
        var after = new InventoryDocument
        {
            Projects =
            [
                new ProjectInfo { Path = "ByPath/ByPath.csproj", Name = "ByPath", Kind = "aspire-host" },
                new ProjectInfo { Path = "ByType/ByType.csproj", Name = "ByType", Kind = "aspire-host" },
            ],
        };
        var joiner = Joiner.Over(fixture.Root);
        var overlay = new Overlay();
        Files.Overlay = overlay;
        try
        {
            joiner.Surroundings(fixture["WebApp/WebApp.csproj"], [Module("basket-api", "Basket.API"), Module("catalog-api", "Catalog.API")], after);
        }
        finally
        {
            Files.Overlay = null;
        }

        var notes = string.Join("\n", joiner.Report.Said().Concat(joiner.Report.Problems.Select(problem => problem.OneLine)));
        var byPath = overlay.Text(fixture["ByPath/ByPath.csproj"]) ?? await File.ReadAllTextAsync(fixture["ByPath/ByPath.csproj"]);
        var byType = overlay.Text(fixture["ByType/ByType.csproj"]) ?? await File.ReadAllTextAsync(fixture["ByType/ByType.csproj"]);
        await Assert.That(overlay.Text(fixture["ByPath/Program.cs"])).IsNotNull().Because(notes);
        await Assert.That(byPath).DoesNotContain("ProjectReference").Because(byPath);
        await Assert.That(overlay.Text(fixture["ByType/Program.cs"])).Contains("Projects.WebApp").Because(notes);
        await Assert.That(byType).Contains("<ProjectReference Include=\"../WebApp/WebApp.csproj\" />").And.DoesNotContain("Basket.API").And.DoesNotContain("Catalog.API").Because(byType);
        await Assert.That(notes).Contains("its references to Basket.API, Catalog.API removed");
    }

    [Test]
    public async Task AModulesResource_TheEditLeft_ByTheAppHostsOwnHelper_IsAProblemAtItsLine()
    {
        // arcade: join made auth's resource the host's; admin's — Service<Projects.arcade_admin>, a
        // helper of the AppHost's own — stayed a resource of a library, its references the host's had not: exit 1,
        // no apphost problem. Now a problem at each such resource, nothing written.
        using var fixture = new Fixture(
            ("AppHost/AppHost.csproj", "<Project Sdk=\"Aspire.AppHost.Sdk/9.0.0\">\n  <ItemGroup>\n    <ProjectReference Include=\"../Auth/Auth.csproj\" />\n    <ProjectReference Include=\"../Admin/Admin.csproj\" />\n  </ItemGroup>\n</Project>\n"),
            ("AppHost/Program.cs", """
                var builder = DistributedApplication.CreateBuilder(args);
                var auth = builder.AddProject<Projects.Auth>("auth");
                var admin = Service<Projects.Admin>("admin").WithEnvironment("AdminApi__Secret", "s");
                builder.Build().Run();

                IResourceBuilder<ProjectResource> Service<TProject>(string name) where TProject : IProjectMetadata, new()
                    => builder.AddProject<TProject>(name).WithReference(auth);

                """),
            ("Monolith/Monolith.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"));
        var after = new InventoryDocument { Projects = [new ProjectInfo { Path = "AppHost/AppHost.csproj", Name = "AppHost", Kind = "aspire-host" }] };
        var joiner = Joiner.Over(fixture.Root);
        var overlay = new Overlay();
        Files.Overlay = overlay;
        bool held;
        try
        {
            held = joiner.Surroundings(fixture["Monolith/Monolith.csproj"], [Module("auth", "Auth"), Module("admin", "Admin")], after);
        }
        finally
        {
            Files.Overlay = null;
        }

        await Assert.That(held).IsFalse();
        var problem = joiner.Report.Problems.Single(problem => problem.Stage == "apphost");
        await Assert.That($"{problem.File}:{problem.Line}").IsEqualTo("AppHost/Program.cs:3");
        await Assert.That(problem.Message).Contains("the AppHost runs Projects.Admin still — Admin is a library of Monolith now");
        await Assert.That(problem.Do).IsEqualTo("Make the resource of Projects.Admin one chain on the AppHost's builder, so that join gives what it had to monolith; then run join again.");
        await Assert.That(overlay.Text(fixture["AppHost/Program.cs"])).IsNull();
    }

    [Test]
    public async Task TheHostsResource_DoesNotWaitForAResourceThatWaitsForIt_ThroughAForeachOverItsGames()
    {
        // arcade: the seed waits for every game — dice among them, the host now — and admin waited for the
        // seed's completion; join wrote monolith.WaitForCompletion(seed) and seed.WaitFor(monolith): Aspire starts neither.
        using var fixture = new Fixture(
            ("AppHost/AppHost.csproj", "<Project Sdk=\"Aspire.AppHost.Sdk/9.0.0\" />\n"),
            ("AppHost/Program.cs", """
                var builder = DistributedApplication.CreateBuilder(args);
                var auth = builder.AddProject<Projects.Auth>("auth");
                var dice = builder.AddProject<Projects.Dice>("dice")
                    .WithReference(auth);
                var mines = builder.AddProject<Projects.Mines>("mines");
                var games = new Dictionary<string, IResourceBuilder<ProjectResource>> { ["dice"] = dice, ["mines"] = mines };
                var seed = builder.AddContainer("seed", "seed");
                foreach (var (code, game) in games)
                {
                    seed.WaitFor(game);
                }

                var admin = builder.AddProject<Projects.Admin>("admin")
                    .WithReference(auth);
                admin.WaitForCompletion(seed);
                WithGenerator(dice, waitFor: false).WaitForCompletion(seed);
                builder.Build().Run();

                IResourceBuilder<ProjectResource> WithGenerator(IResourceBuilder<ProjectResource> service, bool waitFor)
                {
                    service.WithEnvironment("GENERATOR", "mock");
                    return waitFor ? service.WaitFor(auth) : service;
                }

                """),
            ("Monolith/Monolith.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"));
        var after = new InventoryDocument { Projects = [new ProjectInfo { Path = "AppHost/AppHost.csproj", Name = "AppHost", Kind = "aspire-host" }] };
        var joiner = Joiner.Over(fixture.Root);
        var overlay = new Overlay();
        Files.Overlay = overlay;
        try
        {
            joiner.Surroundings(fixture["Monolith/Monolith.csproj"], [Module("admin", "Admin"), Module("auth", "Auth"), Module("dice", "Dice")], after);
        }
        finally
        {
            Files.Overlay = null;
        }

        var notes = string.Join("\n", joiner.Report.Said().Concat(joiner.Report.Problems.Select(problem => problem.OneLine)));
        var written = overlay.Text(fixture["AppHost/Program.cs"]);
        await Assert.That(written).IsNotNull().Because(notes);
        await Assert.That(written).DoesNotContain("WaitForCompletion(seed)").Because(written!);
        await Assert.That(written).Contains("seed.WaitFor(game);");

        // arcade on a copy: admin.WaitForCompletion(seed) without its wait was "monolith;", which does not
        // build (CS0201) — the statement goes; and a local function given the host's resource and returning it waits as it.
        await Assert.That(System.Text.RegularExpressions.Regex.IsMatch(written!, @"(?m)^\s*monolith;\s*$")).IsFalse().Because(written!);
        await Assert.That(written).Contains("WithGenerator(monolith, waitFor: false);").Because(written!);
        await Assert.That(notes).Contains("the host's resource does not WaitForCompletion(seed): seed waits for the host's resource — a module's now — and each would wait for the other");
    }

    [Test]
    public async Task AResourceTheEditRefuses_IsAProblemAtThatResourcesLine_NotTheFirstModules()
    {
        // arcade: "arcade-level-generator-mock's resource is not made by one Add…Project call" stood at
        // apphost/AppHost.cs(72,1), auth's resource; the mock's, assigned in an if, was at line 110.
        using var fixture = new Fixture(
            ("AppHost/AppHost.csproj", "<Project Sdk=\"Aspire.AppHost.Sdk/9.0.0\" />\n"),
            ("AppHost/Program.cs", """
                var builder = DistributedApplication.CreateBuilder(args);
                var auth = builder.AddProject<Projects.Auth>("auth");
                IResourceBuilder<ProjectResource>? mock = null;
                if (args.Length == 0)
                {
                    mock = builder.AddProject<Projects.Mock>("mock")
                        .WithHttpHealthCheck("/health");
                }

                builder.Build().Run();

                """),
            ("Monolith/Monolith.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"));
        var after = new InventoryDocument { Projects = [new ProjectInfo { Path = "AppHost/AppHost.csproj", Name = "AppHost", Kind = "aspire-host" }] };
        var joiner = Joiner.Over(fixture.Root);
        Files.Overlay = new Overlay();
        try
        {
            joiner.Surroundings(fixture["Monolith/Monolith.csproj"], [Module("auth", "Auth"), Module("mock", "Mock")], after);
        }
        finally
        {
            Files.Overlay = null;
        }

        var problem = joiner.Report.Problems.Single(problem => problem.Stage == "apphost");
        await Assert.That(problem.Message).Contains("mock's resource is not made by one Add…Project call");
        await Assert.That($"{problem.File}:{problem.Line}").IsEqualTo("AppHost/Program.cs:6");
    }

    [Test]
    public async Task ComposeAndGatewayAddresses_ThatPointAtAService_AreNamed_NotEdited()
    {
        using var fixture = new Fixture(
            ("docker-compose.yml", "services:\n  basket-api:\n    image: basket\n  web:\n    environment:\n      - Basket__Url=http://basket-api:8080\n"),
            ("Gateway/ocelot.json", "{ \"Routes\": [ { \"DownstreamHostAndPorts\": [ { \"Host\": \"basket-api\" } ], \"DownstreamScheme\": \"http\", \"Url\": \"http://basket-api/basket\" } ] }\n"),
            ("ModulesHost/ModulesHost.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"));
        var joiner = Joiner.Over(fixture.Root);
        var overlay = new Overlay();
        Files.Overlay = overlay;
        try
        {
            joiner.Surroundings(fixture["ModulesHost/ModulesHost.csproj"], [Module("basket-api", "Basket.API")], new InventoryDocument());
        }
        finally
        {
            Files.Overlay = null;
        }

        await Assert.That(joiner.Report.Said()).Contains(note => note.StartsWith("docker-compose.yml:2 — points at basket-api, which is a module of ModulesHost now", StringComparison.Ordinal));
        await Assert.That(joiner.Report.Said()).Contains(note => note.StartsWith("docker-compose.yml:6 — points at basket-api", StringComparison.Ordinal));
        await Assert.That(joiner.Report.Said()).Contains(note => note.StartsWith("Gateway/ocelot.json:1 — points at basket-api", StringComparison.Ordinal));
        await Assert.That(overlay.All()).IsEmpty();
    }

    [Test]
    public async Task AddressesByTheServicesPorts_AreNamed_TheirOwnProfileNot()
    {
        // MultiShop: ocelot.json routes to localhost:7070 ("Host": "localhost", "Port": 7070), WebUI's settings to https://localhost:7070.
        using var fixture = new Fixture(
            ("Catalog/Properties/launchSettings.json", "{ \"profiles\": { \"https\": { \"commandName\": \"Project\", \"applicationUrl\": \"https://localhost:7070;http://localhost:5070\" } } }\n"),
            ("Gateway/ocelot.json", "{\n  \"Routes\": [\n    {\n      \"DownstreamHostAndPorts\": [\n        {\n          \"Host\": \"localhost\",\n          \"Port\": 7070\n        }\n      ]\n    }\n  ]\n}\n"),
            ("WebUI/appsettings.json", "{\n  \"ServiceApiSettings\": { \"CatalogUrl\": \"https://localhost:7070\", \"Other\": \"https://localhost:17070\" }\n}\n"),
            ("ModulesHost/ModulesHost.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("ModulesHost/appsettings.json", "{\n  \"Kestrel\": {\n    \"Endpoints\": {\n      \"grpc\": { \"Url\": \"http://localhost:5070\", \"Protocols\": \"Http2\" }\n    }\n  },\n  \"CatalogUrl\": \"http://localhost:5070\"\n}\n"));
        var joiner = Joiner.Over(fixture.Root);
        Files.Overlay = new Overlay();
        try
        {
            joiner.Surroundings(fixture["ModulesHost/ModulesHost.csproj"], [Module("catalog", "Catalog")], new InventoryDocument());
        }
        finally
        {
            Files.Overlay = null;
        }

        await Assert.That(joiner.Report.Said()).Contains(note => note.StartsWith("Gateway/ocelot.json:7 — points at catalog", StringComparison.Ordinal));
        await Assert.That(joiner.Report.Said()).Contains(note => note.StartsWith("WebUI/appsettings.json:2 — points at catalog", StringComparison.Ordinal));
        await Assert.That(joiner.Report.Said()).DoesNotContain(note => note.StartsWith("Catalog/Properties/launchSettings.json", StringComparison.Ordinal));

        // progcoder: the host's own Kestrel endpoint — join's, at the module's address — points at no
        // service; progcoder: nor does another key of the host's files at that address — the host serves it.
        await Assert.That(joiner.Report.Said()).DoesNotContain(note => note.StartsWith("ModulesHost/appsettings.json:4", StringComparison.Ordinal));
        await Assert.That(joiner.Report.Said()).DoesNotContain(note => note.StartsWith("ModulesHost/appsettings.json:7", StringComparison.Ordinal));
    }

    [Test]
    public async Task CSharpAddresses_AreNamedOncePerFile_CommentsAndTheModulesOwnDockerfileNot()
    {
        // MultiShop's WebUI C# (https://localhost:7070/api/… in 25 files), eShop's MapForwarder to
        // https+http://catalog-api, ms-sample's commented-out "Uri", the modules' own Dockerfiles.
        using var fixture = new Fixture(
            ("Catalog/Catalog.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Catalog/Properties/launchSettings.json", "{ \"profiles\": { \"https\": { \"commandName\": \"Project\", \"applicationUrl\": \"https://localhost:7070\" } } }\n"),
            ("Catalog/Dockerfile", "FROM base\nENTRYPOINT [\"dotnet\", \"Catalog.dll\"]\n"),
            ("Catalog/Products.cs", "var self = \"https://localhost:7070\";\n"),
            ("WebUI/Services/CatalogService.cs", "class CatalogService\n{\n    // var old = \"https://localhost:7070/old\";\n    string a = \"https://localhost:7070/api/products\";\n    string b = \"https://localhost:7070/api/categories\";\n}\n"),
            ("WebUI/appsettings.json", "{\n  //  \"Uri\": \"https://localhost:7070\"\n}\n"),
            ("ModulesHost/Program.cs", "app.MapForwarder(\"/product-images/{id}\", \"https+http://catalog\", \"/api/items/{id}/pic\");\n"),
            ("ModulesHost/ModulesHost.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"));
        var joiner = Joiner.Over(fixture.Root);
        Files.Overlay = new Overlay();
        try
        {
            joiner.Surroundings(fixture["ModulesHost/ModulesHost.csproj"], [Module("catalog", "Catalog")], new InventoryDocument());
        }
        finally
        {
            Files.Overlay = null;
        }

        var points = joiner.Report.Said().Where(note => (note.Contains("— points at", StringComparison.Ordinal) || note.Contains("— MapForwarder to", StringComparison.Ordinal))).Select(note => note.Split(" — ")[0]).ToList();
        await Assert.That(points).IsEquivalentTo(["WebUI/Services/CatalogService.cs:4", "ModulesHost/Program.cs:1"]);
        await Assert.That(joiner.Report.Said()).Contains(note => note.StartsWith("WebUI/Services/CatalogService.cs:4", StringComparison.Ordinal) && note.Contains("1 more line(s) of the file too", StringComparison.Ordinal));

        // The forwarder is the host's to itself: what the module's own path answers.
        await Assert.That(joiner.Report.Said()).Contains(note => note.StartsWith("ModulesHost/Program.cs:1 — MapForwarder to catalog, which is a module of ModulesHost now: /product-images/{id} leaves the process and comes back in to /api/items/{id}/pic, which the module answers in the process; where the links point at /api/items/{id}/pic, the forwarder goes", StringComparison.Ordinal))
            .Because(string.Join("\n", joiner.Report.Said()));
    }

    [Test]
    public async Task ANoteAtTheHostsProgram_IsAtTheLineAsWritten_AndAsOnTheDisk_WhereNothingIs()
    {
        // eShop: the forwarder was at Program.cs:143 of a program of 52 lines. The notes about GetEntryAssembly before it were
        // taken out for their marker, and the place was looked for by the note's index.
        const string forwarder = "app.MapForwarder(\"/product-images/{id}\", \"https+http://catalog\", \"/api/items/{id}/pic\");\n";
        using var fixture = new Fixture(
            ("Catalog/Catalog.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("ModulesHost/Program.cs", "using System;\n" + forwarder),
            ("ModulesHost/ModulesHost.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"));
        var joiner = Joiner.Over(fixture.Root);
        var program = fixture["ModulesHost/Program.cs"];
        var host = fixture["ModulesHost/ModulesHost.csproj"];
        string Place() => joiner.Report.Notes.Single(note => note.Contains("— MapForwarder to catalog", StringComparison.Ordinal)).Split(" — ")[0];
        Files.Overlay = new Overlay();
        try
        {
            joiner.Report.Notes.Add("Lib/Log.cs:3: Assembly.GetEntryAssembly() is the host's assembly in one host, not a service's");
            Files.Write(program, "using System;\nusing System.IO;\nusing System.Linq;\n\n" + forwarder);
            joiner.Surroundings(host, [Module("catalog", "Catalog")], new InventoryDocument());
            await Assert.That(Place()).IsEqualTo("ModulesHost/Program.cs:5");

            joiner.EntryAssemblyUses(host, []);
            Files.Write(program, "using System;\n\n" + forwarder);
            joiner.PlaceHostProgramNotes(program);
            await Assert.That(Place()).IsEqualTo("ModulesHost/Program.cs:3");
        }
        finally
        {
            Files.Overlay = null;
        }

        joiner.PlaceHostProgramNotes(program);
        await Assert.That(Place()).IsEqualTo("ModulesHost/Program.cs:2");
    }

    [Test]
    public async Task TheHostsResource_HasANameAspireTakes()
    {
        // simple-store: the host's project SimpleStore.Host made the resource "simplestore.host" (ASPIRE006).
        await Assert.That(AppHostEdit.ResourceName("SimpleStore.Host")).IsEqualTo("simplestore-host");
        await Assert.That(AppHostEdit.ResourceName("ModulesHost")).IsEqualTo("moduleshost");
        await Assert.That(AppHostEdit.ResourceName("1st_Host")).IsEqualTo("host-1st-host");
    }

    [Test]
    public async Task AModulesTestFixture_GivesTheHostWhatItsDeploymentGaveIt_AStringAsItIs_AnEndpointAsLocalhost()
    {
        // eShop's second migration: Catalog's functional tests started WebApp, the host, whose own code read IdentityUrl and
        // CallBackUrl — the AppHost's, by WithEnvironment on its chain and on its variable. The fixture had neither, and
        // all 51 functional tests failed. A secret's parameter has no value a test knows: a line.
        using var fixture = new Fixture(
            ("AppHost/AppHost.csproj", "<Project Sdk=\"Aspire.AppHost.Sdk/9.0.0\" />\n"),
            ("AppHost/AppHost.cs", """
                var builder = DistributedApplication.CreateBuilder(args);
                var launchProfileName = "https";
                var secret = builder.AddParameter("secret", secret: true);
                var identityApi = builder.AddProject<Projects.Identity_API>("identity-api", launchProfileName);
                var identityEndpoint = identityApi.GetEndpoint(launchProfileName);
                var catalogApi = builder.AddProject<Projects.Catalog_API>("catalog-api")
                    .WithEnvironment("Identity__Url", identityEndpoint);
                var webApp = builder.AddDotnetProject("webapp", "../WebApp", o => o.LaunchProfileName = launchProfileName)
                    .WithReference(catalogApi)
                    .WithEnvironment("IdentityUrl", identityEndpoint)
                    .WithEnvironment("Storefront__Title", "eShop")
                    .WithEnvironment("ASPNETCORE_FORWARDEDHEADERS_ENABLED", "true");
                webApp.WithEnvironment("CallBackUrl", webApp.GetEndpoint(launchProfileName));
                webApp.WithEnvironment("Secret", secret);
                builder.Build().Run();

                """),
            ("Catalog.API/Catalog.API.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <ItemGroup>\n    <PackageReference Include=\"FusionModules\" Version=\"0.12.0\" />\n  </ItemGroup>\n</Project>\n"),
            ("Catalog.FunctionalTests/Catalog.FunctionalTests.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n    <ProjectReference Include=\"../Catalog.API/Catalog.API.csproj\" />\n  </ItemGroup>\n</Project>\n"),
            ("Catalog.FunctionalTests/CatalogApiFixture.cs", "using Microsoft.AspNetCore.Mvc.Testing;\n\npublic sealed class CatalogApiFixture : WebApplicationFactory<Program>\n{\n    protected override void ConfigureWebHost(IWebHostBuilder builder)\n    {\n        builder.UseEnvironment(\"Test\");\n    }\n}\n"),
            ("WebApp/WebApp.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"));
        var after = new InventoryDocument
        {
            Projects =
            [
                new ProjectInfo { Path = "AppHost/AppHost.csproj", Name = "AppHost", Kind = "aspire-host" },
                new ProjectInfo { Path = "Catalog.FunctionalTests/Catalog.FunctionalTests.csproj", Name = "Catalog.FunctionalTests", IsTestProject = true, ProjectReferences = ["Catalog.API/Catalog.API.csproj"] },
            ],
        };
        var joiner = Joiner.Over(fixture.Root);
        var overlay = new Overlay();
        Files.Overlay = overlay;
        try
        {
            joiner.Surroundings(fixture["WebApp/WebApp.csproj"], [Module("catalog-api", "Catalog.API")], after);
        }
        finally
        {
            Files.Overlay = null;
        }

        var text = overlay.Text(fixture["Catalog.FunctionalTests/CatalogApiFixture.cs"]) ?? "";
        await Assert.That(text).Contains("ModularWebApplicationFactory<host::Program>").Because(text);
        await Assert.That(text).Contains("""
                    // The host's start needs what the deployment gave it.
                    builder
                        .UseSetting("IdentityUrl", "http://localhost")
                        .UseSetting("Storefront:Title", "eShop")
                        .UseSetting("CallBackUrl", "http://localhost");

                    builder.UseEnvironment("Test");
            """.ReplaceLineEndings("\n")).Because(text);
        await Assert.That(text).DoesNotContain("Identity:Url").And.DoesNotContain("ASPNETCORE_").And.DoesNotContain("\"Secret\"");
        await Assert.That(joiner.Report.Said()).Contains(note => note.StartsWith("AppHost/AppHost.cs:14: the AppHost gives WebApp Secret as secret", StringComparison.Ordinal));
    }

    /// <summary>Beside FusionModules', and as its is written: a property's next value is both packages'.</summary>
    [Test]
    [Arguments("0.5.0-join.c1", false)]
    [Arguments("$(FusionVersion)", false)]
    [Arguments("0.5.0-join.c1", true)]
    public async Task UnderCentralPackageManagement_TheTestingPackagesVersion_IsBesideFusionModules(string version, bool testsHaveTheirOwn)
    {
        // eShop: join referenced FusionModules.Testing from the functional tests, without its PackageVersion (NU1010).
        using var fixture = new Fixture(
            ("Directory.Packages.props", $"<Project>\n  <PropertyGroup>\n    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>\n    <FusionVersion>0.5.0-join.c1</FusionVersion>\n  </PropertyGroup>\n  <ItemGroup>\n    <PackageVersion Include=\"FusionModules\" Version=\"{version}\" />\n  </ItemGroup>\n</Project>\n"),
            ("Basket.API/Basket.API.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n    <PackageReference Include=\"FusionModules\" />\n  </ItemGroup>\n</Project>\n"),
            ("Basket.FunctionalTests/Basket.FunctionalTests.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n    <ProjectReference Include=\"../Basket.API/Basket.API.csproj\" />\n  </ItemGroup>\n</Project>\n"),
            ("Basket.FunctionalTests/BasketApiFixture.cs", "using Microsoft.AspNetCore.Mvc.Testing;\n\npublic sealed class BasketApiFixture : WebApplicationFactory<Program>\n{\n}\n"),
            ("ModulesHost/ModulesHost.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"));
        var after = new InventoryDocument
        {
            Projects = [new ProjectInfo { Path = "Basket.FunctionalTests/Basket.FunctionalTests.csproj", Name = "Basket.FunctionalTests", IsTestProject = true, ProjectReferences = ["Basket.API/Basket.API.csproj"] }],
        };
        var props = testsHaveTheirOwn ? "Basket.FunctionalTests/Directory.Packages.props" : "Directory.Packages.props";
        if (testsHaveTheirOwn)
        {
            // food-delivery's tests: central versions of their own, FusionModules none of them.
            fixture.Write(props, "<Project>\n  <PropertyGroup>\n    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>\n  </PropertyGroup>\n</Project>\n");
        }

        var joiner = Joiner.Over(fixture.Root);
        var overlay = new Overlay();
        Files.Overlay = overlay;
        try
        {
            joiner.Surroundings(fixture["ModulesHost/ModulesHost.csproj"], [Module("basket-api", "Basket.API")], after);
        }
        finally
        {
            Files.Overlay = null;
        }

        await Assert.That(overlay.Text(fixture["Basket.FunctionalTests/Basket.FunctionalTests.csproj"]) ?? "").Contains("<PackageReference Include=\"FusionModules.Testing\" />").Because(string.Join("\n", joiner.Report.Problems.Select(problem => problem.OneLine)));
        await Assert.That(overlay.Text(fixture[props]) ?? "").Contains($"<PackageVersion Include=\"FusionModules.Testing\" Version=\"{version}\" />");
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ModulesThatAskForEachOther_GetTheHostsAddress(bool hostMade)
    {
        // A shop's site asks its services by name (service discovery) and by the port of a launch profile: nothing answers at
        // either once they are the host's modules, and the first page of the first run failed.
        using var fixture = new Fixture(
            ("Defaults/Extensions.cs", "builder.Services.AddServiceDiscovery();\n"),
            ("Products/Products.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Products/Properties/launchSettings.json", "{ \"profiles\": { \"https\": { \"commandName\": \"Project\", \"applicationUrl\": \"https://localhost:7001\" } } }\n"),
            ("Site/Site.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Site/Module.cs", "client.BaseAddress = new(\"https+http://products\");\nvar stock = \"http://stock:8080\";\n"),
            ("Site/appsettings.json", "{ \"ProductsUrl\": \"https://localhost:7001\" }\n"),
            ("Host/Host.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Host/Properties/launchSettings.json", "{ \"profiles\": { \"http\": { \"commandName\": \"Project\", \"applicationUrl\": \"https://localhost:5443;http://localhost:5080\" } } }\n"),
            ("Host/appsettings.json", "{\n  \"ProductsUrl\": \"https://localhost:7001/api/\",\n  \"Other\": \"https://localhost:9000\"\n}\n"));
        var joiner = Joiner.Over(fixture.Root);
        joiner.HostMade = hostMade;
        string settings, development;
        Files.Overlay = new Overlay();
        try
        {
            joiner.Surroundings(fixture["Host/Host.csproj"], [Module("products", "Products"), Module("site", "Site"), Module("stock", "Stock")], new InventoryDocument());
            settings = Files.ReadAllText(fixture["Host/appsettings.json"]);
            development = Files.ReadAllText(fixture["Host/appsettings.Development.json"]);
        }
        finally
        {
            Files.Overlay = null;
        }

        await Assert.That(System.Text.Json.Nodes.JsonNode.Parse(development)!["services"]!["products"]!["http"]![0]!.ToString()).IsEqualTo("http://localhost:5080");
        await Assert.That(development).DoesNotContain("stock");
        await Assert.That(settings).Contains(hostMade ? "\"http://localhost:5080/api/\"" : "\"https://localhost:7001/api/\"").And.Contains("https://localhost:9000");

        // What join could not give an address is left to the owner, before all else; a module's own settings are read by nothing.
        using var writer = new StringWriter();
        await Joiner.WriteBriefAsync(joiner.Report, writer);
        var first = writer.ToString().Split("Before the first run")[1];
        await Assert.That(first).Contains("Site/Module.cs:2 — points at stock").And.DoesNotContain("points at products, which is a module of Host now (not edited: client").And.DoesNotContain("Site/appsettings.json");
        await Assert.That(first.Contains("Host/appsettings.json:2 — points at products", StringComparison.Ordinal)).IsEqualTo(!hostMade);
    }
}
