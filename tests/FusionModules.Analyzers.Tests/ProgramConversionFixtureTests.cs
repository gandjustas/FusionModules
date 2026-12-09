using FusionModules.Analyzers.Tests.Fixtures;
using static FusionModules.Analyzers.Tests.Fixtures.FixtureSolution;

namespace FusionModules.Analyzers.Tests;

/// <summary>
/// MOD0015 on code cut from the trial solutions and from eShop before its manual migration — the
/// fixtures of 0.5.0's stage 1, written before it. Each says what the fix is to do with a real
/// program, and asserts only that: what ends up in the module, what stays in the program, what
/// leaves a method, and that the whole solution still compiles. Layout is not asserted.
/// </summary>
/// <remarks>
/// The requirement each one checks is named by its number in the stage 0 list
/// (<c>release-0.5.0-stage0-requirements.md</c>).
/// </remarks>
public class ProgramConversionFixtureTests
{
    /// <summary>
    /// R1.04, R1.06. eShop's Ordering.API: <c>AddApplicationServices</c> mixes the whole
    /// application's <c>AddDefaultAuthentication</c> into the service's own registrations.
    /// <c>b0c6dad</c> took that one call out of the method into Program.cs, and the call of the
    /// method into the module; the private <c>AddEventBusSubscriptions</c> stays where it is, with
    /// the bus that uses it.
    /// </summary>
    [Test]
    public async Task eShopOrdering_TheAuthenticationLeavesAddApplicationServicesForTheProgram_AndTheCallMoves()
    {
        var after = await (await FixtureSolution.CreateAsync(EShop.Ordering)).FixAsync("Ordering.API");
        var program = Flat(await after.TextAsync("Ordering.API", "Program.cs"));
        var module = Flat(await after.TextAsync("Ordering.API", "Module.cs"));
        var extensions = Flat(await after.TextAsync("Ordering.API", "Extensions/Extensions.cs"));

        await Assert.That(module).Contains("builder.AddApplicationServices();");
        await Assert.That(program).DoesNotContain("AddApplicationServices");

        // Where the call was, in the program's order. b0c6dad took out AddDefaultAuthentication
        // alone; the rule takes out every call that is the whole application's and names nothing
        // of the service's, AddHttpContextAccessor too — as progcoder's AddApiServices gives it up.
        await Assert.That(program).Contains("builder.AddServiceDefaults();builder.AddDefaultAuthentication();builder.Services.AddHttpContextAccessor();builder.Services.AddProblemDetails();");
        await Assert.That(extensions).DoesNotContain("AddDefaultAuthentication");
        await Assert.That(extensions).DoesNotContain("AddHttpContextAccessor");

        // The rest of the method is the service's, the bus with its private helper included.
        await Assert.That(extensions).Contains("builder.AddRabbitMqEventBus(\"eventbus\").AddEventBusSubscriptions();");
        await Assert.That(extensions).Contains("private static void AddEventBusSubscriptions(this IEventBusBuilder eventBus)");
        await Assert.That(extensions).Contains("services.AddMigration<OrderingContext,OrderingContextSeed>();");

        // The whole application's stays: service defaults, problem details, versioning, OpenAPI.
        foreach (var kept in new[] { "AddProblemDetails()", "AddApiVersioning(", "AddDefaultOpenApi(withApiVersioning)", "app.MapDefaultEndpoints()", "app.UseDefaultOpenApi()" })
        {
            await Assert.That(program).Contains(kept);
        }

        // The versioned group moves with its mapping, as in b0c6dad.
        await Assert.That(module).Contains("NewVersionedApi(\"Orders\")");
        await Assert.That(module).Contains("MapOrdersApiV1().RequireAuthorization();");
        await Assert.That(program).DoesNotContain("MapOrdersApiV1");
    }

    /// <summary>R1.16. Converted once, the program has nothing more to give: MOD0015 is not reported again.</summary>
    [Test]
    public async Task eShopOrdering_Converted_IsNotReportedAgain()
    {
        var after = await (await FixtureSolution.CreateAsync(EShop.Ordering)).FixAsync("Ordering.API");

        await Assert.That(await after.Mod0015Async("Ordering.API")).IsEmpty();
    }

    /// <summary>
    /// R1.05, R1.07, R1.15. eShop's Catalog.API: <c>AddApplicationServices</c> returns early when
    /// the build-time OpenAPI document is made. What is not the service's — the AI clients'
    /// if/else — leaves it under that condition; the bus with the service's subscriptions is the
    /// service's and stays in it; the method's call moves. The middleware stays in the program.
    /// </summary>
    [Test]
    public async Task eShopCatalog_WhatLeavesAfterTheEarlyReturn_IsWrittenUnderItsCondition_AndTheCallMoves()
    {
        var after = await (await FixtureSolution.CreateAsync(EShop.Catalog)).FixAsync("Catalog.API");
        var program = Flat(await after.TextAsync("Catalog.API", "Program.cs"));
        var module = Flat(await after.TextAsync("Catalog.API", "Module.cs"));
        var extensions = Flat(await after.TextAsync("Catalog.API", "Extensions/Extensions.cs"));

        await Assert.That(module).Contains("builder.AddApplicationServices();");
        await Assert.That(module).Contains("MapCatalogApi()");
        await Assert.That(program).DoesNotContain("AddApplicationServices");
        await Assert.That(program).DoesNotContain("MapCatalogApi");

        // The if/else left the method, under the early return's condition, where the call was.
        await Assert.That(extensions).DoesNotContain("OllamaEnabled");
        var condition = program.IndexOf("IsBuild()", StringComparison.Ordinal);
        var ollama = program.IndexOf("builder.Configuration[\"OllamaEnabled\"]", StringComparison.Ordinal);
        var pics = program.IndexOf("AddKeyedSingleton<IFileProvider>(\"pics\"", StringComparison.Ordinal);
        await Assert.That(condition).IsGreaterThan(-1);
        await Assert.That(ollama).IsGreaterThan(condition);
        await Assert.That(pics).IsGreaterThan(ollama);

        // What is the service's stays in the method, the early return with it.
        await Assert.That(extensions).Contains("return;");
        await Assert.That(extensions).Contains("builder.AddRabbitMqEventBus(\"eventbus\").AddSubscription<");
        await Assert.That(extensions).Contains("builder.Services.AddScoped<ICatalogAI,CatalogAI>();");

        await Assert.That(program).Contains("app.UseStatusCodePages();");
    }

    /// <summary>
    /// R1.07. eShop's PaymentProcessor: the solution's bus, subscribed with the service's own event
    /// and handler, is the service's registration. <c>b0c6dad</c> moved it by hand: "the analyzer
    /// left it, because AddRabbitMqEventBus comes from a shared library".
    /// </summary>
    [Test]
    public async Task eShopPaymentProcessor_TheBusWithTheServicesSubscription_Moves()
    {
        var after = await (await FixtureSolution.CreateAsync(EShop.PaymentProcessor)).FixAsync("PaymentProcessor");
        var program = Flat(await after.TextAsync("PaymentProcessor", "Program.cs"));
        var module = Flat(await after.TextAsync("PaymentProcessor", "Module.cs"));

        await Assert.That(module).Contains("builder.AddRabbitMqEventBus(\"EventBus\").AddSubscription<OrderStatusChangedToStockConfirmedIntegrationEvent,OrderStatusChangedToStockConfirmedIntegrationEventHandler>();");
        await Assert.That(module).Contains("builder.Services.AddOptions<PaymentOptions>().BindConfiguration(nameof(PaymentOptions));");
        await Assert.That(program).DoesNotContain("AddRabbitMqEventBus");
        await Assert.That(program).Contains("builder.AddServiceDefaults();");
        await Assert.That(program).Contains("app.MapDefaultEndpoints();");
    }

    /// <summary>
    /// R1.02. eShop's Identity.API: its <c>IProfileService</c> wins because it is registered after
    /// Duende's <c>AddAspNetIdentity</c>; wherever each ends up, it must still come after it, and
    /// Duende's chain after the <c>AddIdentity</c> it decorates.
    /// </summary>
    [Test]
    public async Task eShopIdentity_TheProfileServiceStaysAfterAddAspNetIdentity_WhereverEachGoes()
    {
        var after = await (await FixtureSolution.CreateAsync(EShop.Identity)).FixAsync("Identity.API");
        var program = Flat(await after.TextAsync("Identity.API", "Program.cs"));
        var module = Flat(await after.TextAsync("Identity.API", "Module.cs"));

        var duende = ".AddAspNetIdentity<ApplicationUser>()";
        var identity = "AddIdentity<ApplicationUser,IdentityRole>()";
        var profile = "AddTransient<IProfileService,ProfileService>()";
        var withDuende = module.Contains(duende, StringComparison.Ordinal) ? module : program;

        await Assert.That(withDuende).Contains(profile);
        await Assert.That(withDuende.IndexOf(profile, StringComparison.Ordinal)).IsGreaterThan(withDuende.IndexOf(duende, StringComparison.Ordinal));
        await Assert.That(withDuende).Contains(identity);
        await Assert.That(withDuende.IndexOf(identity, StringComparison.Ordinal)).IsLessThan(withDuende.IndexOf(duende, StringComparison.Ordinal));

        // The service's own contracts move whatever happens to Duende's.
        await Assert.That(module).Contains("AddTransient<ILoginService<ApplicationUser>,EFLoginService>()");
        await Assert.That(module).Contains("AddTransient<IRedirectService,RedirectService>()");

        // The middleware is the host's.
        await Assert.That(program).Contains("app.UseCookiePolicy(");
        await Assert.That(program).Contains("app.UseIdentityServer();");
    }

    /// <summary>
    /// R1.03, R1.04, R1.10. run-aspnetcore's Ordering.API: the chain of the service's three
    /// methods is taken a call at a time; the Application project's method gives the whole
    /// application's <c>AddFeatureManagement</c> back to the program and moves; the
    /// Infrastructure's moves whole; <c>AddApiServices</c> (Carter, a shared exception handler,
    /// health checks) stays. The seeding before <c>Run()</c> becomes the module's startup work,
    /// and its method, the service's own, takes an <c>IHost</c>.
    /// </summary>
    [Test]
    public async Task runAspNetCoreOrdering_TheChainIsTakenACallAtATime_AndTheSeedingIsStartupWork()
    {
        var after = await (await FixtureSolution.CreateAsync(TrialSolutions.RunAspNetCoreOrdering)).FixAsync("Ordering.API");
        var program = Flat(await after.TextAsync("Ordering.API", "Program.cs"));
        var module = Flat(await after.TextAsync("Ordering.API", "Module.cs"));
        var application = Flat(await after.TextAsync("Ordering.Application", "DependencyInjection.cs"));
        var database = Flat(await after.TextAsync("Ordering.Infrastructure", "Data/Extensions/DatabaseExtentions.cs"));

        await Assert.That(module).Contains("AddApplicationServices(builder.Configuration)");
        await Assert.That(module).Contains("AddInfrastructureServices(builder.Configuration)");
        await Assert.That(program).DoesNotContain("AddApplicationServices");
        await Assert.That(program).DoesNotContain("AddInfrastructureServices");
        await Assert.That(program).Contains("builder.Services.AddFeatureManagement();");
        // Given back once, though the chain's next link holds the call that gave it.
        await Assert.That(program.Split("AddFeatureManagement").Length).IsEqualTo(2);
        await Assert.That(program).Contains("AddApiServices(builder.Configuration)");
        await Assert.That(program).Contains("app.UseApiServices();");

        await Assert.That(application).DoesNotContain("AddFeatureManagement");
        await Assert.That(application).Contains("services.AddMessageBroker(configuration,Assembly.GetExecutingAssembly());");

        await Assert.That(program).DoesNotContain("InitialiseDatabaseAsync");
        await Assert.That(module).Contains("StartupWork");
        await Assert.That(module).Contains("IHostedLifecycleService");
        await Assert.That(module).Contains("InitialiseDatabaseAsync()");
        await Assert.That(module).Contains("IsDevelopment()");
        await Assert.That(database).Contains("InitialiseDatabaseAsync(this IHost app)");
    }

    /// <summary>
    /// R1.10. run-aspnetcore's Discount.Grpc: <c>app.UseMigration()</c>, an <c>IApplicationBuilder</c>
    /// extension of the service's that only migrates, is startup work.
    /// </summary>
    [Test]
    public async Task runAspNetCoreDiscount_AnApplicationBuilderExtensionThatOnlyMigrates_IsStartupWork()
    {
        var after = await (await FixtureSolution.CreateAsync(TrialSolutions.RunAspNetCoreDiscount)).FixAsync("Discount.Grpc");
        var program = Flat(await after.TextAsync("Discount.Grpc", "Program.cs"));
        var module = Flat(await after.TextAsync("Discount.Grpc", "Module.cs"));

        await Assert.That(program).DoesNotContain("UseMigration");
        await Assert.That(module).Contains("StartupWork");
        await Assert.That(module).Contains("UseMigration(");
        await Assert.That(module).Contains("AddDbContext<DiscountContext>(");
        await Assert.That(module).Contains("MapGrpcService<DiscountService>()");
        await Assert.That(program).Contains("builder.Services.AddGrpc();");
    }

    /// <summary>
    /// R1.10, R1.14. simple-store's Catalog.API: the migration a shared runner does with the
    /// application as an <c>IHost</c> is startup work, and is given the token of the host's start;
    /// the locals the authentication reads stay with it; MassTransit stays, one per process.
    /// </summary>
    [Test]
    public async Task simpleStoreCatalog_TheRunnersMigrationIsStartupWork_AndTheAuthenticationsLocalsStay()
    {
        var after = await (await FixtureSolution.CreateAsync(TrialSolutions.SimpleStoreCatalog)).FixAsync("SimpleStore.Catalog.API");
        var program = Flat(await after.TextAsync("SimpleStore.Catalog.API", "Program.cs"));
        var module = Flat(await after.TextAsync("SimpleStore.Catalog.API", "Module.cs"));

        await Assert.That(module).Contains("AddNpgsqlDbContext<CatalogDbContext>(\"catalogdb\"");
        await Assert.That(module).Contains("AddScoped<ICatalogService,CatalogService>()");
        await Assert.That(module).Contains("MapCatalogEndpoints()");

        await Assert.That(program).DoesNotContain("StartupMigrationRunner");
        await Assert.That(module).Contains("StartupWork");
        await Assert.That(module).Contains("StartupMigrationRunner.RunAsync(");
        await Assert.That(module).Contains("CatalogSeeder.SeedAsync(context)");
        // The runner takes a token it was not given; the start's is given to it after the lambda.
        await Assert.That(System.Text.RegularExpressions.Regex.IsMatch(module, @"StartupMigrationRunner\.RunAsync\(.*?\},(cancellationToken:)?\w+\);")).IsTrue();

        foreach (var kept in new[] { "AddMassTransit(", "var jwtIssuer=", "var jwtAudience=", "AddAuthentication(JwtBearerDefaults.AuthenticationScheme)", "AddAuthorization(", "app.UseAuthentication();", "app.MapOpenApi();" })
        {
            await Assert.That(program).Contains(kept);
        }
    }

    /// <summary>
    /// R1.08. mgms-mono's game-dice: the builder comes from the solution's own factory; the shared
    /// projects' generic methods given the game's own context, log, state and decision are the
    /// game's registrations. What names nothing of the game's stays, the shared startup work too
    /// (its method is used by 55 projects: see the stage 0 list's open question 3). 0.4.1 already
    /// does this on the real solution, where auth's own code names <c>WebApplication</c> and so
    /// makes the shared projects shared: a guard.
    /// </summary>
    [Test]
    public async Task mgmsDice_SharedMethodsGivenTheGamesOwnTypes_Move()
    {
        var after = await (await FixtureSolution.CreateAsync(TrialSolutions.MgmsDice)).FixAsync("minigmz-game-dice");
        var program = Flat(await after.TextAsync("minigmz-game-dice", "Program.cs"));
        var module = Flat(await after.TextAsync("minigmz-game-dice", "Module.cs"));

        foreach (var moved in new[]
                 {
                     "builder.AddMinigmzDbContext<DiceDbContext>(\"dice\");",
                     "builder.Services.AddFairRounds<DiceDbContext,DiceRoundLog>(builder.Configuration,DiceProvablyFair.Game,legacyClaimPrefix:\"dice-cashout-\");",
                     "builder.Services.AddFairRoundState<DiceGameState>();",
                     "builder.Services.AddScoped<IFairRoundDecision<DiceRoundLog>,DiceRoundDecision>();",
                 })
        {
            await Assert.That(module).Contains(moved);
            await Assert.That(program).DoesNotContain(moved);
        }

        foreach (var kept in new[] { "MinigmzHost.CreateBuilder(args)", "AddGameHealthChecker(\"dice\")", "ConfigureMinigmzServices(", "UseMinigmzGameDefaults(", "EnsureSchemaUpToDateAsync<DiceDbContext>()", "SeedGameAsync(" })
        {
            await Assert.That(program).Contains(kept);
        }
    }

    /// <summary>
    /// R1.04, R1.12. progcoder's Communication.Api: <c>AddApiServices</c> gives the whole
    /// application's calls back to the program and moves with the service's own; <c>UseApi</c>
    /// keeps the middleware and gives up the service's hub, which moves with the program's own
    /// <c>GET /</c>.
    /// </summary>
    [Test]
    public async Task progcoderCommunication_TheMixedRegistrationsAndThePipelineMethod_GiveUpWhatIsTheServices()
    {
        var after = await (await FixtureSolution.CreateAsync(TrialSolutions.ProgcoderCommunication)).FixAsync("Communication.Api");
        var program = Flat(await after.TextAsync("Communication.Api", "Program.cs"));
        var module = Flat(await after.TextAsync("Communication.Api", "Module.cs"));
        var methods = Flat(await after.TextAsync("Communication.Api", "DependencyInjection.cs"));

        await Assert.That(module).Contains("AddApiServices(builder.Configuration)");
        await Assert.That(methods).Contains("services.AddMessageBroker(cfg,Assembly.GetExecutingAssembly());");
        await Assert.That(methods).Contains("services.AddScoped<INotificationHubService,NotificationHubService>();");
        foreach (var leaving in new[] { "AddDistributedTracing(builder.Configuration)", "AddSerilogLogging(builder.Configuration)", "AddHttpContextAccessor()", "AddAuthenticationAndAuthorization(builder.Configuration)", "AddSignalR()" })
        {
            await Assert.That(program).Contains(leaving);
        }

        await Assert.That(methods).DoesNotContain("AddSignalR");
        await Assert.That(methods).DoesNotContain("MapHub");
        await Assert.That(methods).Contains("app.UseHealthChecks(\"/health\"");
        await Assert.That(module).Contains("MapHub<NotificationHub>(ApiRoutes.Hub.NotificationHub)");
        await Assert.That(module).Contains("MapGet(\"/\"");
        await Assert.That(program).Contains("app.UseApi();");

        // progcoder 8 (round 7, 3.5): MapHub, from UseApi's body eight columns in, stood indented past MapGet, from the program.
        var lines = (await after.TextAsync("Communication.Api", "Module.cs"))!.Replace("\r\n", "\n").Split('\n');
        static int Column(string line) => line.Length - line.TrimStart().Length;
        var hub = lines.Single(line => line.Contains("MapHub<", StringComparison.Ordinal));
        var get = lines.Single(line => line.Contains("MapGet(", StringComparison.Ordinal));
        await Assert.That(Column(hub)).IsEqualTo(Column(get)).Because(string.Join("\n", lines));
        await Assert.That(lines).Contains(line => line.Trim() == "});" && Column(line) == Column(get)).Because(string.Join("\n", lines));
    }

    /// <summary>
    /// R1.13. MultiShop's Catalog: the service's mapping profiles are found by
    /// <c>Assembly.GetExecutingAssembly()</c> in Program.cs. In the module the statement names the
    /// module's assembly by a type instead, so that it still means this service's assembly wherever
    /// the module's code ends up; the authentication, the whole application's, stays.
    /// </summary>
    [Test]
    public async Task multiShopCatalog_TheExecutingAssemblyMovesAsTheModulesAssembly()
    {
        var after = await (await FixtureSolution.CreateAsync(MultiShopAndMsSample.MultiShopCatalog)).FixAsync("MultiShop.Catalog");
        var program = Flat(await after.TextAsync("MultiShop.Catalog", "Program.cs"));
        var module = Flat(await after.TextAsync("MultiShop.Catalog", "Module.cs"));

        await Assert.That(module).DoesNotContain("GetExecutingAssembly");
        await Assert.That(module).Matches(@"AddAutoMapper\(typeof\(\w+\)\.Assembly\);");
        await Assert.That(program).DoesNotContain("AddAutoMapper");
        await Assert.That(module).Contains("AddScoped<ICategoryService,CategoryService>();");
        await Assert.That(module).Contains("Configure<DatabaseSettings>(");
        await Assert.That(program).Contains("AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(");
        await Assert.That(program).Contains("app.MapControllers();");
    }

    /// <summary>
    /// R1.14, R1.15. MultiShop's Basket: a process-wide static changed before the builder is used,
    /// and a global authorization filter given to <c>AddControllers</c> through a local, stay in the
    /// program with the local; the service's own registrations, a factory reading options among
    /// them, move.
    /// </summary>
    [Test]
    public async Task multiShopBasket_TheProcessStaticAndTheGlobalFilterStay_TheServicesMove()
    {
        var after = await (await FixtureSolution.CreateAsync(MultiShopAndMsSample.MultiShopBasket)).FixAsync("MultiShop.Basket");
        var program = Flat(await after.TextAsync("MultiShop.Basket", "Program.cs"));
        var module = Flat(await after.TextAsync("MultiShop.Basket", "Module.cs"));

        foreach (var kept in new[] { "JwtSecurityTokenHandler.DefaultInboundClaimTypeMap.Remove(\"sub\");", "var requireAuthorizePolicy=", "opt.Filters.Add(new AuthorizeFilter(requireAuthorizePolicy));" })
        {
            await Assert.That(program).Contains(kept);
            await Assert.That(module).DoesNotContain(kept);
        }

        foreach (var moved in new[] { "AddScoped<ILoginService,LoginService>();", "AddScoped<IBasketService,BasketService>();", "Configure<RedisSettings>(", "AddSingleton<RedisService>(" })
        {
            await Assert.That(module).Contains(moved);
            await Assert.That(program).DoesNotContain(moved);
        }
    }

    /// <summary>
    /// R1.03, R1.07. MultiShop's Order: an API over the service's own Application and Persistence
    /// projects, which no other program references. The context, the open generic repository,
    /// <c>AddApplicationServices</c> and the handlers move.
    /// </summary>
    [Test]
    public async Task multiShopOrder_TheLayeredServicesRegistrationsMove()
    {
        var after = await (await FixtureSolution.CreateAsync(MultiShopAndMsSample.MultiShopOrder)).FixAsync("MultiShop.Order.WebApi");
        var program = Flat(await after.TextAsync("MultiShop.Order.WebApi", "Program.cs"));
        var module = Flat(await after.TextAsync("MultiShop.Order.WebApi", "Module.cs"));

        foreach (var moved in new[] { "AddDbContext<OrderContext>();", "AddScoped(typeof(IRepository<>),typeof(Repository<>));", "AddApplicationServices(", "AddScoped<RemoveOrderDetailCommandHandler>();" })
        {
            await Assert.That(module).Contains(moved);
            await Assert.That(program).DoesNotContain(moved);
        }

        await Assert.That(program).Contains("AddJwtBearer(");
    }

    /// <summary>
    /// R1.07, R1.11, R1.14. .NET-Microservices-Sample's Basket: the migration shares an <c>if</c>
    /// with the development middleware, so the <c>if</c> stays whole in the program in layer 1; the
    /// registrations that read the local copy of the configuration move and still read it; the
    /// Redis distributed cache, which names nothing of the service's, stays.
    /// </summary>
    [Test]
    public async Task msSampleBasket_TheMixedIfStaysWhole_TheRegistrationsReadingTheLocalMove()
    {
        var after = await (await FixtureSolution.CreateAsync(MultiShopAndMsSample.MsSampleBasket)).FixAsync("BasketService");
        var program = Flat(await after.TextAsync("BasketService", "Program.cs"));
        var module = Flat(await after.TextAsync("BasketService", "Module.cs"));

        await Assert.That(program).Contains("app.UseDeveloperExceptionPage();");
        await Assert.That(program).Contains("db.Database.Migrate();");
        await Assert.That(module).DoesNotContain("Migrate");

        foreach (var moved in new[] { "AddDbContext<BasketDataBaseContext>(", "AddAutoMapper(typeof(BasketMappingProfile));", "AddHostedService<ReceivedUpdateProductNameMessage>();", "AddTransient<IMessageBus,RabbitMqMessageBus>();" })
        {
            await Assert.That(module).Contains(moved);
            await Assert.That(program).DoesNotContain(moved);
        }

        // The distributed cache names none of the service's types: one per process, the host's.
        await Assert.That(program).Contains("AddStackExchangeRedisCache(");

        await Assert.That(module).Contains("[\"BasketConnection\"]");
        await Assert.That(program).Contains("builder.AddServiceDefaults();");
        await Assert.That(program).Contains("AddJwtBearer(");
    }

    /// <summary>
    /// R1.14. .NET-Microservices-Sample's Order: a factory that reads the local copy of the
    /// configuration moves with the service's registrations; the authorization policies, the
    /// whole application's, stay with the authentication.
    /// </summary>
    [Test]
    public async Task msSampleOrder_TheFactoryOverTheLocalMoves_ThePoliciesStay()
    {
        var after = await (await FixtureSolution.CreateAsync(MultiShopAndMsSample.MsSampleOrder)).FixAsync("OrderService");
        var program = Flat(await after.TextAsync("OrderService", "Program.cs"));
        var module = Flat(await after.TextAsync("OrderService", "Module.cs"));

        await Assert.That(module).Contains("AddTransient<IVerifyProductService>(");
        await Assert.That(module).Contains("[\"MicroServiceAddress:Product:Uri\"]");
        await Assert.That(module).Contains("AddHostedService<ReceivedPaymentOfOrderMessage>();");
        await Assert.That(program).DoesNotContain("IVerifyProductService");
        await Assert.That(program).Contains("AddAuthorization(");
        await Assert.That(module).DoesNotContain("AddAuthorization(");
    }
}
