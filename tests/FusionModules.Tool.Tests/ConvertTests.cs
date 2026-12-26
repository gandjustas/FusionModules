using FusionModules.Tool.Probe;
using Meziantou.Framework;

namespace FusionModules.Tool.Tests;

/// <summary>What `dotnet modules convert` decides before it opens a solution.</summary>
public class ConvertTests
{
    [Test]
    public async Task ConvertsOwnOptions_AreTakenOut_AndTheRestAreTheInventorys()
    {
        var options = CommandLine.Convert().Of(["src/App.sln", "--before", "before.json", "--verify", "--dry-run", "--report", "r.json", "--no-docker", "-q"]);

        await Assert.That(options.Before).IsEqualTo("before.json");
        await Assert.That(options.Verify).IsTrue();
        await Assert.That(options.DryRun).IsTrue();
        await Assert.That(options.Report).IsEqualTo("r.json");
        await Assert.That(options.Inventory.Path).IsEqualTo("src/App.sln");
        await Assert.That(options.Inventory.UseDockerCli).IsFalse();
        await Assert.That(options.Inventory.Quiet).IsTrue();
    }

    [Test]
    public async Task TheInventoryAfter_IsTakenWithEveryOptionTheRunWasGiven()
    {
        // --all-services was not passed on: the inventory after listed fewer registrations than the one before.
        var given = CommandLine.Inventory().Of(["x.sln", "-c", "Release", "-f", "net9.0", "--work-dir", "w", "--environment", "Staging", "--launch-profile", "p", "--compose-file", "c.yml",
            "--no-docker", "--all-services", "--env", "A=1", "--env", "h:B=2", "--timeout", "9", "--parallel", "3", "-q", "-o", "out.json", "--compare", "b.json", "--statements"]);

        var after = Converter.After(given, "y.sln");

        string[] own = ["Path", "Output", "Compare", "Static", "Statements", "StatementsForModulesOnly", "Earlier", "Targets"];
        foreach (var property in typeof(InventoryOptions).GetProperties().Where(property => !own.Contains(property.Name)))
        {
            await Assert.That(property.GetValue(after)).IsEqualTo(property.GetValue(given)).Because(property.Name);
        }

        await Assert.That((after.Path, after.Output, after.Compare, after.Statements)).IsEqualTo(("y.sln", (string?)null, (string?)null, false));
    }

    [Test]
    [Arguments(new[] { "net8.0" }, true)]
    [Arguments(new[] { "net6.0", "net10.0" }, true)]
    [Arguments(new[] { "net6.0" }, false)]
    [Arguments(new[] { "net5.0" }, false)]
    [Arguments(new[] { "netcoreapp3.1" }, false)]
    [Arguments(new[] { "net48" }, false)]
    [Arguments(new[] { "netstandard2.1" }, false)]
    public async Task AModule_NeedsNet8OrLater(string[] frameworks, bool can) =>
        await Assert.That(Frameworks.CanBeModule(frameworks)).IsEqualTo(can);

    [Test]
    public async Task ANamedArgument_IsWrittenAsOneWouldWriteIt()
    {
        // progcoder: "databaseNameFactory: sp => dbName!,name:"mongodb-basket-api")" before.
        static string Named(string call) =>
            Microsoft.CodeAnalysis.CSharp.SyntaxFactory.ParseExpression(call).DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ArgumentListSyntax>().First() is var list
                ? call.Replace(list.ToFullString(), Converter.WithNamedArgument(list, "name", "\"x\"").ToFullString())
                : call;

        await Assert.That(Named("AddNpgSql(cs)")).IsEqualTo("AddNpgSql(cs, name: \"x\")");
        await Assert.That(Named("AddNpgSql()")).IsEqualTo("AddNpgSql(name: \"x\")");
        await Assert.That(Named("AddMongoDb(\n    cs,\n    databaseNameFactory: sp => db\n)")).IsEqualTo("AddMongoDb(\n    cs,\n    databaseNameFactory: sp => db, name: \"x\"\n)");
    }

    [Test]
    public async Task AModuleClass_IsOneWhoseBaseListNamesModuleBase()
    {
        // A primary constructor and another base type first were missed; a comment or a string naming it is not a module.
        await Assert.That(ProcessFacts.ModuleClassLine("// class Fake : ModuleBase\ninternal sealed class Module(IConfiguration c) : ModuleBase\n{\n}\n")).IsEqualTo(1);
        await Assert.That(ProcessFacts.ModuleClassLine("using X;\n\ninternal sealed class Module\n    : IMarker, FusionModules.ModuleBase\n{\n}\n")).IsEqualTo(2);
        await Assert.That(ProcessFacts.ModuleClassLine("var s = \"class M : ModuleBase\";\n")).IsEqualTo(-1);
        await Assert.That(ProcessFacts.ModuleClassLine("class Program { }")).IsEqualTo(-1);
    }

    [Test]
    public async Task ALineConvertAdds_EndsAsTheFilesLinesDo()
    {
        var lf = await Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText("var a = 1;\nvar b = 2;\n").GetRootAsync();
        var crlf = await Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText("var a = 1;\r\nvar b = 2;\r\n").GetRootAsync();

        await Assert.That(Converter.LineBreak(lf).ToFullString()).IsEqualTo("\n");
        await Assert.That(Converter.LineBreak(crlf).ToFullString()).IsEqualTo("\r\n");
    }

    [Test]
    public async Task APolicyBuiltBeforeTheRegistrations_DoesNotBuildTheApplication()
    {
        // MultiShop's Basket (round 6, 3.4): new AuthorizationPolicyBuilder()…Build() before its registrations, and
        // convert told them as "the pipeline: AddAuthentication" — the other services' same calls "configures the whole application".
        var tree = Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText("""
            var requireAuthorizePolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
            var builder = WebApplication.CreateBuilder(args);
            var app = builder.Build();
            CreateHostBuilder(args).Build().Run();
            Host.CreateDefaultBuilder(args).ConfigureWebHostDefaults(web => { }).Build().Run();
            """);
        var model = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create("Program", [tree]).GetSemanticModel(tree);
        var statements = ((Microsoft.CodeAnalysis.CSharp.Syntax.CompilationUnitSyntax)await tree.GetRootAsync()).Members
            .OfType<Microsoft.CodeAnalysis.CSharp.Syntax.GlobalStatementSyntax>().Select(global => global.Statement).ToList();

        await Assert.That(string.Join(" ", statements.Select(statement => Converter.BuildsTheApplication(statement, model, CancellationToken.None))))
            .IsEqualTo("False False True True True");
    }

    [Test]
    [Arguments("-o")]
    [Arguments("--output")]
    [Arguments("--compare")]
    [Arguments("--statements")]
    [Arguments("--static")]
    public async Task TheInventorysOptionsConvertWouldIgnore_AreAnInputError(string option)
    {
        var exception = Assert.Throws<Program.UsageException>(() => CommandLine.Convert().Of(["src/App.sln", option, "x.json"]));

        await Assert.That(exception.Message).StartsWith($"convert does not take {option}:");
    }

    /// <summary>R2.14: an inventory older than the sources names the file that changed, and never bin or obj.</summary>
    [Test]
    public async Task TheFingerprint_NamesWhatChanged_AddedAndRemoved()
    {
        using var temporary = TemporaryDirectory.Create();
        var root = temporary.FullPath.Value;
        Directory.CreateDirectory(Path.Combine(root, "src", "obj"));
        await File.WriteAllTextAsync(Path.Combine(root, "src", "Program.cs"), "var a = 1;");
        await File.WriteAllTextAsync(Path.Combine(root, "src", "Old.cs"), "class Old { }");
        await File.WriteAllTextAsync(Path.Combine(root, "src", "obj", "Generated.cs"), "class G { }");
        var before = SourceFingerprint.Of(root);

        await File.WriteAllTextAsync(Path.Combine(root, "src", "Program.cs"), "var a = 2;");
        File.Delete(Path.Combine(root, "src", "Old.cs"));
        await File.WriteAllTextAsync(Path.Combine(root, "src", "New.cs"), "class New { }");
        await File.WriteAllTextAsync(Path.Combine(root, "src", "obj", "Generated.cs"), "class G2 { }");

        await Assert.That(before.Keys).DoesNotContain("src/obj/Generated.cs");
        await Assert.That(SourceFingerprint.Changed(before, root)).IsEquivalentTo(["src/New.cs", "src/Old.cs", "src/Program.cs"]);
    }

    [Test]
    public async Task KeepContexts_AfterAConvertWithoutIt_SaysTheContextsWerePreparedAlready()
    {
        // ms-sample in round 6, README §6: convert without --keep-contexts made Basket's DbSets
        // extension members, then join --keep-contexts said "left as they are (no MOD0016)".
        using var temporary = TemporaryDirectory.Create();
        var root = temporary.FullPath.Value;
        Directory.CreateDirectory(Path.Combine(root, "src", "Basket", "Data"));
        await File.WriteAllTextAsync(Path.Combine(root, "src", "Basket", "Data", "BasketDataBaseContextExtensions.cs"), """
            using Microsoft.EntityFrameworkCore;

            namespace BasketService.Data;

            public static class BasketDataBaseContextExtensions
            {
                public static DbSet<Product> Products(this DbContext context) => context.Set<Product>();
            }
            """);
        await File.WriteAllTextAsync(Path.Combine(root, "src", "Basket", "Data", "BasketDataBaseContext.cs"), """
            public class BasketDataBaseContext(DbContextOptions<BasketDataBaseContext> options) : DbContext(options)
            {
                protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyConfigurationsFromAssembly(typeof(BasketDataBaseContext).Assembly);
            }
            """);

        var prepared = Converter.PreparedContexts(root);
        await Assert.That(prepared).IsEquivalentTo(["src/Basket/Data/BasketDataBaseContextExtensions.cs"]);
        await Assert.That(Converter.KeepContextsNote(prepared)).Contains("an earlier convert without the flag made the DbSets extension members already (src/Basket/Data/BasketDataBaseContextExtensions.cs)");
        await Assert.That(Converter.KeepContextsNote([])).IsEqualTo("--keep-contexts: the services' DbContexts are left as they are (no MOD0016)");
    }

    /// <summary>A registration of the service's own that convert kept back is a marker in Program.cs, read back as one.</summary>
    [Test]
    public async Task Convert_ARegistrationOfItsOwnKeptBack_IsAMarkerAboveIt()
    {
        using var temporary = TemporaryDirectory.Create();
        var root = temporary.FullPath.Value;
        var service = Path.Combine(root, "Basket");
        Directory.CreateDirectory(service);
        const string program = "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddBasketCache();\nvar app = builder.Build();\napp.Run();\n";
        const string module = "using FusionModules;\n\ninternal sealed class Module : ModuleBase\n{\n    protected override void ConfigureServices(IHostApplicationBuilder builder)\n    {\n        builder.Services.AddBasketStore();\n    }\n}\n";
        await File.WriteAllTextAsync(Path.Combine(service, "Program.cs"), program);
        await File.WriteAllTextAsync(Path.Combine(service, "Module.cs"), module);
        var report = new ConvertReport { Root = root };
        var conversion = new ServiceConversion { Project = "Basket/Basket.csproj", Service = "basket", Outcome = "converted" };
        conversion.Remaining.Add(new RemainingStatement("Program.cs:2", "builder.Services.AddBasketCache();", "AddBasketCache: added the service's own (inventory), and stays for another reason: it shares a statement with what may not move, or comes after a contract that stays", OwnKeptBack: true));
        conversion.Remaining.Add(new RemainingStatement("Program.cs:1", "builder.Services.AddServiceDefaults();", "AddServiceDefaults: the whole application's"));
        report.Services.Add(conversion);

        Markers.Insert(root, Cards.ConvertStatements(report));
        var markers = Markers.Read(root);

        await Assert.That(markers.Count).IsEqualTo(1);
        await Assert.That(markers[0].File).IsEqualTo("Basket/Program.cs");
        await Assert.That(markers[0].Line).IsEqualTo(2);
        await Assert.That(markers[0].Text).Contains("builder.Services.AddBasketCache();");
        var lines = await File.ReadAllLinesAsync(Path.Combine(service, "Program.cs"));
        await Assert.That(lines[markers[0].EndLine]).IsEqualTo("builder.Services.AddBasketCache();");

        // Its reason gone — the statement moved as the marker says —, it is not written again.
        Markers.StripAll(root);
        await File.WriteAllTextAsync(Path.Combine(service, "Program.cs"), program.Replace("builder.Services.AddBasketCache();\n", "", StringComparison.Ordinal));
        await Assert.That(Cards.ConvertStatements(report).Count).IsEqualTo(0);
    }

    [Test]
    public async Task TheRegisteringCall_IsOnTheStatementsOwnChain_NotInItsArguments()
    {
        // simple-store: AddMassTransit(x => { … TimeSpan.FromSeconds(30) … }) — FromSeconds is no registration.
        const string statement = """
            builder.Services.AddMassTransit(x =>
            {
                x.UsingRabbitMq((context, cfg) => cfg.Host("h", h => h.Heartbeat(TimeSpan.FromSeconds(30))));
            });
            """;

        await Assert.That(Cards.ChainNames(statement)).IsEquivalentTo(new[] { "AddMassTransit" });
        await Assert.That(Cards.ChainNames("builder.Services.AddMessageBroker(builder.Configuration, Assembly.GetExecutingAssembly()).AddOther();")).IsEquivalentTo(new[] { "AddOther", "AddMessageBroker" });
    }

    [Test]
    public async Task AHostedServiceAddedOnce_IsGuardedByItsImplementationType()
    {
        // mgms: ConfigureMinigmzServices calls AddHostedService<AccessListSubscriber>(), whose
        // descriptor's ServiceType is IHostedService: a guard on ServiceType never returns.
        using var temporary = TemporaryDirectory.Create();
        var root = temporary.FullPath.Value;
        var file = Path.Combine(root, "StartupExtension.cs");
        await File.WriteAllTextAsync(file, "public static class StartupExtension\n{\n    public static IServiceCollection ConfigureMinigmzServices(this IServiceCollection services)\n    {\n        services.AddAuthentication().AddJwtBearer();\n        services.AddHostedService<AccessListSubscriber>();\n        return services;\n    }\n}\n");

        var card = Cards.SharedHostedOnce(new View(root), "minigmz.utils", "ConfigureMinigmzServices", ["game-dice", "game-coinflip"], root);

        await Assert.That(card).IsNotNull();
        await Assert.That(card!.Places[0].Became).Contains("services.Any(d => d.ImplementationType == typeof(AccessListSubscriber))");
        await Assert.That(card.Why).Contains("once however often");
        await Assert.That(card.Choice).DoesNotContain("other parameters").And.DoesNotContain("is registered only when");

        // mgms (round 4, 2.6): what the first caller passes decides for every module, and a conditional registration may never guard.
        await File.WriteAllTextAsync(file, "public static class StartupExtension\n{\n    public static IServiceCollection ConfigureMinigmzServices(this IServiceCollection services, string serviceName)\n    {\n        services.AddAuthentication().AddJwtBearer();\n        if (redis is not null)\n        {\n            services.AddHostedService<AccessListSubscriber>();\n        }\n        return services;\n    }\n}\n");
        var conditional = Cards.SharedHostedOnce(new View(root), "minigmz.utils", "ConfigureMinigmzServices", ["game-dice", "game-coinflip"], root);
        await Assert.That(conditional!.Choice).Contains("its other parameters (serviceName) is the first caller's for every module")
            .And.Contains("AccessListSubscriber is registered only when redis is not null: where it is not, the guard does not return");
    }

    [Test]
    public async Task WhatOneProcessHasOne_StartedBySeveralServices_IsAMarker_NotALineOfExit0()
    {
        // run-aspnetcore: "differs in one host one-per-process: MassTransitHostedService … Not made by convert;
        // recommended: …" — convert 0, join's host then stopped: "AddMassTransit() was already called", 2.
        using var temporary = TemporaryDirectory.Create();
        var root = temporary.FullPath.Value;
        await File.WriteAllTextAsync(Path.Combine(root, "Basket.cs"), "builder.Services.AddMassTransit(x => x.AddConsumers(typeof(Program).Assembly));\n");
        await File.WriteAllTextAsync(Path.Combine(root, "Ordering.cs"), "builder.Services.AddMassTransit(x => x.AddConsumers(typeof(Program).Assembly));\n");

        var card = Cards.OnePerProcess(new View(root), "MassTransit.MassTransitHostedService", [("basket.api", "builder.Services.AddMassTransit(x => x.AddConsumers(typeof(Program).Assembly));"), ("ordering.api", "builder.Services.AddMassTransit(x => x.AddConsumers(typeof(Program).Assembly));")], root);

        await Assert.That(card!.StopsStart).IsTrue();
        await Assert.That(Settle.Unmade(card)).IsEqualTo(Settlement.Mark);
    }

    [Test]
    public async Task TheBus_WithoutAnOutbox_IsOneBusOfEveryModulesConsumers_AtTheCallsOfTheMethodThatRegistersIt_NoServiceLosesIt()
    {
        // progcoder: each worker's AddWorkerServices calls AddMessageBroker (BuildingBlocks), which calls
        // AddMassTransit; the programs call AddInfrastructureServices. The marker said "The one registration is
        // AddInfrastructureServices … The others are removed" at 22 lines, communication-api not among them.
        // run-aspnetcore: an overload's "return services.AddMessageBroker(configuration, assembly);" was a
        // place to remove (CS0161).
        using var temporary = TemporaryDirectory.Create();
        var root = temporary.FullPath.Value;
        Directory.CreateDirectory(Path.Combine(root, "BuildingBlocks"));
        await File.WriteAllTextAsync(Path.Combine(root, "BuildingBlocks", "Extensions.cs"), "public static class Extensions\n{\n    public static IServiceCollection AddMessageBroker(this IServiceCollection services, IConfiguration configuration, Assembly? assembly = null)\n    {\n        services.AddMassTransit(config =>\n        {\n            if (assembly != null) config.AddConsumers(assembly);\n            config.UsingRabbitMq((context, configurator) => configurator.ConfigureEndpoints(context));\n        });\n        return services;\n    }\n\n    public static IServiceCollection AddMessageBroker(this IServiceCollection services, IConfiguration configuration, string assemblyName)\n    {\n        var assembly = Assembly.Load(assemblyName);\n        return services.AddMessageBroker(configuration, assembly);\n    }\n}\n");
        foreach (var service in new[] { "Basket.Worker", "Order.Worker", "Communication.Api" })
        {
            Directory.CreateDirectory(Path.Combine(root, service));
            await File.WriteAllTextAsync(Path.Combine(root, service, "Program.cs"), "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddInfrastructureServices(builder.Configuration);\nbuilder.Services.AddWorkerServices(builder.Configuration);\n");
            await File.WriteAllTextAsync(Path.Combine(root, service, "DependencyInjection.cs"), "public static class DependencyInjection\n{\n    public static IServiceCollection AddWorkerServices(this IServiceCollection services, IConfiguration cfg)\n    {\n        services.AddMessageBroker(cfg, typeof(DependencyInjection).Assembly);\n        return services;\n    }\n}\n");
        }

        var card = Cards.OnePerProcess(new OwnView(root), "MassTransit.MassTransitHostedService", [("Basket.Worker", "builder.Services.AddInfrastructureServices(builder.Configuration);"), ("Order.Worker", "builder.Services.AddInfrastructureServices(builder.Configuration);")], root, ["Basket.Worker", "Order.Worker", "Communication.Api"]);

        await Assert.That(card).IsNotNull();
        await Assert.That(card!.Places.Select(place => $"{place.File}:{place.Line}")).IsEquivalentTo([
            "Basket.Worker/DependencyInjection.cs:5",
            "Communication.Api/DependencyInjection.cs:5",
            "Order.Worker/DependencyInjection.cs:5",
            "BuildingBlocks/Extensions.cs:3",
        ]).Because("the calls of the method that calls AddMassTransit, and it — not the layer's method, not the overload's return");
        await Assert.That(card.Places.Any(place => place.Removed || place.Became is not null)).IsFalse();
        await Assert.That(card.Services).Contains("Communication.Api");
        await Assert.That(card.Choice).Contains("One bus for the process, with every module's consumers").And.Contains("same text").And.Contains("keeps its bus").And.DoesNotContain("removed");
        await Assert.That(card.Why).Contains("AddMessageBroker").And.DoesNotContain("AddInfrastructureServices");
    }

    [Test]
    public async Task TheBus_ThatBindsAnOutbox_IsABusPerModule_ItsOutboxOverloadAndItsPublishers()
    {
        // simple-store: six AddMassTransit(x => { … AddEntityFrameworkOutbox<CatalogDbContext>(…) … }). MultiBus
        // was right, but not that the outbox takes AddEntityFrameworkOutbox<TBus, TDb> on a typed bus, nor that
        // CatalogService's IPublishEndpoint publishes into one bus's outbox (Bind<TBus, IPublishEndpoint>).
        using var temporary = TemporaryDirectory.Create();
        var root = temporary.FullPath.Value;
        foreach (var (service, db) in new[] { ("Catalog", "CatalogDbContext"), ("Order", "OrderDbContext") })
        {
            Directory.CreateDirectory(Path.Combine(root, service));
            await File.WriteAllTextAsync(Path.Combine(root, service, "Program.cs"), $"var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddMassTransit(x =>\n{{\n    x.AddConsumers(typeof(Program).Assembly);\n    x.AddEntityFrameworkOutbox<{db}>(o => o.UseBusOutbox());\n}});\n");
            await File.WriteAllTextAsync(Path.Combine(root, service, $"{service}Service.cs"), $"public sealed class {service}Service(IPublishEndpoint publisher)\n{{\n}}\n");
        }

        var card = Cards.OnePerProcess(new OwnView(root), "MassTransit.MassTransitHostedService", [("Catalog", "builder.Services.AddMassTransit(x => { x.AddEntityFrameworkOutbox<CatalogDbContext>(o => o.UseBusOutbox()); });"), ("Order", "builder.Services.AddMassTransit(x => { x.AddEntityFrameworkOutbox<OrderDbContext>(o => o.UseBusOutbox()); });")], root);

        await Assert.That(card!.Choice).Contains("A bus per module — MassTransit's MultiBus").And.Contains("AddMassTransit<I<Module>Bus>").And.Contains("AddEntityFrameworkOutbox<I<Module>Bus, TDb>").And.Contains("Bind<I<Module>Bus, IPublishEndpoint>").And.Contains("CatalogDbContext");

        // simple-store D5 (round 6, 3.4): where to declare I<Module>Bus — its program's using depends on it.
        await Assert.That(card.Choice).Contains("declared in the service's own project, in the namespace of its Module class, beside it");
        await Assert.That(card.Places.Select(place => $"{place.File}:{place.Line}")).IsEquivalentTo(["Catalog/Program.cs:2", "Order/Program.cs:2", "Catalog/CatalogService.cs:1", "Order/OrderService.cs:1"]);

        // simple-store D4 (round 7, 3.3): the field the constructor's IPublishEndpoint is kept in was a place beside the
        // constructor, and alone on the rerun with the constructor done. A place is where the publisher is taken: a
        // constructor's parameter, a handler's, GetRequiredService<IBus>() — the field may stay IPublishEndpoint.
        await File.WriteAllTextAsync(Path.Combine(root, "Catalog", "CatalogService.cs"), "using MassTransit;\n\npublic sealed class CatalogService\n{\n    private readonly IPublishEndpoint _publishEndpoint;\n    private readonly MassTransit.IBus? _bus = null;\n\n    public CatalogService(CatalogDbContext db,\n        IPublishEndpoint publishEndpoint)\n    {\n        _publishEndpoint = publishEndpoint;\n    }\n\n    public static void Map(WebApplication app) => app.MapPost(\"/\", ([FromServices] IBus bus) => bus.ToString());\n\n    public static object Of(IServiceProvider services) => services.GetRequiredService<IPublishEndpoint>();\n}\n");
        await File.WriteAllTextAsync(Path.Combine(root, "Order", "OrderService.cs"), "using MassTransit;\n\npublic sealed class OrderService\n{\n    private readonly IPublishEndpoint _publishEndpoint;\n\n    public OrderService(Bind<IOrderBus, IPublishEndpoint> publishEndpoint)\n    {\n        _publishEndpoint = publishEndpoint.Value;\n    }\n}\n");
        var again = Cards.OnePerProcess(new OwnView(root), "MassTransit.MassTransitHostedService", [("Catalog", "builder.Services.AddMassTransit(x => { x.AddEntityFrameworkOutbox<CatalogDbContext>(o => o.UseBusOutbox()); });"), ("Order", "builder.Services.AddMassTransit(x => { x.AddEntityFrameworkOutbox<OrderDbContext>(o => o.UseBusOutbox()); });")], root);
        await Assert.That(again!.Places.Select(place => $"{place.File}:{place.Line}")).IsEquivalentTo(["Catalog/Program.cs:2", "Order/Program.cs:2", "Catalog/CatalogService.cs:9", "Catalog/CatalogService.cs:14", "Catalog/CatalogService.cs:16"]);
    }

    [Test]
    public async Task AServiceThatDoesNotStartUnderTheProbe_BeforeConvert_IsAFailure_NotExit0()
    {
        // simple-store's 02: catalog, order, checkout, inventory and payment "failed … MassTransit.ConfigurationException:
        // Call AddEntityFrameworkOutbox<TBus, …>()", then "Every host composes what it did before" and 0 —
        // their failure compared with their failure. run-aspnetcore's 02 and 08 the same.
        HostInfo Probed(string service, string status, ProbeError? error = null) => new()
        {
            Service = service,
            Runtime = new ProbeOutput { Status = status, Errors = error is null ? [] : [error] },
        };

        var failures = Converter.NotStarted([
            Probed("catalog", "failed", new ProbeError { Stage = "build", Type = "MassTransit.ConfigurationException", Message = "Call AddEntityFrameworkOutbox<TBus, CatalogDbContext>() when configuring the entity framework outbox on bus type ICatalogBus.\nat …" }),
            Probed("cart", "started"),
            Probed("orders", "failed", new ProbeError { Stage = "build", Type = "System.Exception", Message = "No queue" }),
            Probed("payment", "failed", new ProbeError { Stage = "build", Type = "System.Exception", Message = "No queue" }),
        ]);

        await Assert.That(failures.Count).IsEqualTo(3);
        await Assert.That(failures[1]).IsEqualTo("orders and payment do not start as they are, before convert: System.Exception: No queue");
        await Assert.That(failures[2]).Contains("then run convert again").And.Contains("--env <service>:NAME=VALUE");
        await Assert.That(failures[0]).StartsWith("catalog does not start as it is, before convert: MassTransit.ConfigurationException: Call AddEntityFrameworkOutbox<TBus, CatalogDbContext>()");
        await Assert.That(failures[0]).DoesNotContain("at …");
    }

    [Test]
    public async Task TheHostJoinMade_ItsProgramRoutingTheModules_IsNoServiceOfConverts()
    {
        // progcoder 2: convert after join edited src/Monolith/Program.cs and Module.cs and could not compile
        // them (UseModuleRouting, CS1061) — every convert after the first join was 2.
        using var temporary = TemporaryDirectory.Create();
        var root = temporary.FullPath.Value;
        foreach (var (name, program) in new[] { ("Monolith", "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.UseModuleRouting();\napp.Run();\n"), ("Basket", "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.UseModuleRouting();\napp.Run();\n") })
        {
            Directory.CreateDirectory(Path.Combine(root, name));
            await File.WriteAllTextAsync(Path.Combine(root, name, "Program.cs"), program);
        }

        var before = new InventoryDocument
        {
            Root = root,
            Projects = [new ProjectInfo { Path = "Monolith/Monolith.csproj", Name = "Monolith", OutputType = "Exe" }, new ProjectInfo { Path = "Basket/Basket.csproj", Name = "Basket", OutputType = "Exe" }],
        };

        // A converted service routes its own module too (the full suite's Convert_TwoServicesThatCollide…): it has a module.
        await File.WriteAllTextAsync(Path.Combine(root, "Basket", "Module.cs"), "namespace Basket;\n\ninternal sealed class Module : ModuleBase\n{\n}\n");

        await Assert.That(Converter.HostsOfModules(before)).IsEquivalentTo(["Monolith/Monolith.csproj"]);
    }

    [Test]
    public async Task TheBus_TheSameStatementInEachProgram_IsNoMarker_JoinMakesItOnce()
    {
        // run-aspnetcore's own answer: AddMessageBroker(builder.Configuration, "Ordering.Application") in each
        // program, an overload loading the consumers' assembly where the process has it. convert marked it again.
        using var temporary = TemporaryDirectory.Create();
        var root = temporary.FullPath.Value;
        const string Statement = "builder.Services.AddMessageBroker(builder.Configuration, \"Ordering.Application\");";
        Directory.CreateDirectory(Path.Combine(root, "BuildingBlocks"));
        await File.WriteAllTextAsync(Path.Combine(root, "BuildingBlocks", "Extensions.cs"), "public static class Extensions\n{\n    public static IServiceCollection AddMessageBroker(this IServiceCollection services, IConfiguration configuration, string name)\n    {\n        services.AddMassTransit(config => config.UsingRabbitMq());\n        return services;\n    }\n}\n");
        foreach (var service in new[] { "Basket", "Ordering" })
        {
            Directory.CreateDirectory(Path.Combine(root, service));
            await File.WriteAllTextAsync(Path.Combine(root, service, "Program.cs"), $"var builder = WebApplication.CreateBuilder(args);\n{Statement}\n");
        }

        var card = Cards.OnePerProcess(new OwnView(root), "MassTransit.MassTransitHostedService", [("Basket", Statement), ("Ordering", Statement)], root);

        await Assert.That(card).IsNull();
    }

    [Test]
    public async Task ACollisionOfALibrarySharedByTwoModules_ItsDoKeysItByTheLibrary_AndNamesTheServicesSettingsForTheAllowList()
    {
        // progcoder 5–6 (round 4, 2.5): IMongoClient by Notification.Infrastructure for two modules — a key "of the
        // module" its code cannot know; and AllowedServiceCollisions "in the host's settings" before there is a host.
        using var temporary = TemporaryDirectory.Create();
        var collision = new ServiceCollision { ServiceType = "MongoDB.Driver.IMongoClient", ServiceAssembly = "MongoDB.Driver" };
        List<ServiceSite> sites =
        [
            new() { Service = "basket-worker-outbox", Implementations = ["factory lambda (Basket.Infrastructure)"] },
            new() { Service = "notification-worker-consumer", Implementations = ["factory lambda (Notification.Infrastructure)"] },
            new() { Service = "notification-worker-processor", Implementations = ["factory lambda (Notification.Infrastructure)"] },
        ];

        var card = Cards.UnplacedCollision(new View(temporary.FullPath.Value), collision, sites);

        await Assert.That(card.Choice).Contains("notification-worker-consumer and notification-worker-processor by Notification.Infrastructure — share that library's registration")
            .And.DoesNotContain("basket-worker-outbox and");

        List<ServiceSite> sets =
        [
            new() { Service = "inventory", Implementations = ["Inventory.Audit (Inventory.Infrastructure)", "Inventory.Dispatch (Inventory.Infrastructure)"] },
            new() { Service = "order", Implementations = ["Order.Audit (Order.Infrastructure)", "Order.Dispatch (Order.Infrastructure)"] },
        ];
        var set = Cards.UnplacedCollision(new View(temporary.FullPath.Value), new ServiceCollision { ServiceType = "Microsoft.EntityFrameworkCore.Diagnostics.ISaveChangesInterceptor" }, sets);
        await Assert.That(set.Choice).Contains("in the appsettings.json of inventory, order — `\"FusionModules\": { \"AllowedServiceCollisions\": [ \"ISaveChangesInterceptor\" ] }`, which join carries into the host's settings")
            .And.DoesNotContain("in the host's settings where").And.DoesNotContain("share that library's");
    }

    private sealed class View(string root) : ISolutionView
    {
        public string Relative(string path) => Path.GetRelativePath(root, path).Replace('\\', '/');

        public List<string> OwnDirectories(string service) => [];
    }

    [Test]
    public async Task UserSecretIds_AreTheEvaluatedOnes_AndTheirLineIsWhereverItIsSet()
    {
        // B sets its id in a Directory.Build.props of its own: the project file has none to read.
        using var temporary = TemporaryDirectory.Create();
        var root = temporary.FullPath.Value;
        foreach (var (service, project, props) in new[] { ("A", "<Project><PropertyGroup><UserSecretsId>id-a</UserSecretsId></PropertyGroup></Project>", null), ("B", "<Project />", "<Project>\n  <PropertyGroup>\n    <UserSecretsId>id-b</UserSecretsId>\n  </PropertyGroup>\n</Project>") })
        {
            Directory.CreateDirectory(Path.Combine(root, service));
            await File.WriteAllTextAsync(Path.Combine(root, service, $"{service}.csproj"), project);
            await File.WriteAllTextAsync(Path.Combine(root, service, "Module.cs"), "internal sealed class Module : ModuleBase\n{\n}\n");
            if (props is not null)
            {
                await File.WriteAllTextAsync(Path.Combine(root, service, "Directory.Build.props"), props);
            }
        }

        var before = new InventoryDocument
        {
            Tool = "test",
            Root = root,
            Projects =
            [
                new ProjectInfo { Path = "A/A.csproj", Name = "A", Properties = new(StringComparer.Ordinal) { ["UserSecretsId"] = "id-a" } },
                new ProjectInfo { Path = "B/B.csproj", Name = "B", Properties = new(StringComparer.Ordinal) { ["UserSecretsId"] = "id-b" } },
            ],
        };
        List<HostInfo> modules = [new() { Service = "a", Project = "A/A.csproj" }, new() { Service = "b", Project = "B/B.csproj" }];

        var card = Compatibility.UserSecrets(before, modules, new OwnView(root), root);

        await Assert.That(card).IsNotNull();
        await Assert.That(card!.Why).Contains("a id-a").And.Contains("b id-b");
        await Assert.That(card.Places.Select(place => $"{place.File}:{place.Line}")).IsEquivalentTo(["A/Module.cs:1", "A/A.csproj:1", "B/Directory.Build.props:3"]);
    }

    [Test]
    public async Task OneMethodOfTheSolutions_EachServiceCallsWithItsOwnValues_IsAMarkerAtTheCallsAndTheMethod_TheSameValuesAreNot()
    {
        // mgms: each game calls AddFairRounds(configuration, "<game>") of shared/fair, whose
        // AddFairSeedProtection(game) registers CreateProtector(Purpose(game)) as IDataProtector: the same
        // lambda in each, its captured game the service's own. One host keeps the last game's protector.
        // AddPlatformDefaults("verify-full") in each holds the same values: no collision.
        using var temporary = TemporaryDirectory.Create();
        var root = temporary.FullPath.Value;
        Directory.CreateDirectory(Path.Combine(root, "shared", "fair"));
        await File.WriteAllTextAsync(Path.Combine(root, "shared", "fair", "FairSeedProtection.cs"), "namespace Fair;\n\npublic static class FairSeedProtection\n{\n    public static IServiceCollection AddFairSeedProtection(this IServiceCollection services, string game)\n    {\n        services.AddSingleton(sp => sp.GetRequiredService<IDataProtectionProvider>().CreateProtector(\"fair:\" + game));\n        return services;\n    }\n}\n");
        await File.WriteAllTextAsync(Path.Combine(root, "shared", "fair", "Fair.cs"), "namespace Fair;\n\npublic static class Fair\n{\n    public static IServiceCollection AddFairRounds(this IServiceCollection services, string game) => services.AddFairSeedProtection(game);\n}\n");
        foreach (var game in new[] { "COINFLIP", "DICE" })
        {
            Directory.CreateDirectory(Path.Combine(root, game));
            await File.WriteAllTextAsync(Path.Combine(root, game, "Program.cs"), $"var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddFairRounds(\"{game.ToLowerInvariant()}\");\nbuilder.Services.AddPlatformDefaults(\"verify-full\");\nbuilder.Build().Run();\n");
        }

        static HostInfo Game(string game) => new()
        {
            Service = game,
            Runtime = new ProbeOutput
            {
                Services =
                [
                    new ProbeService { ServiceType = "Microsoft.AspNetCore.DataProtection.IDataProtector", ServiceAssembly = "Mgms.Protection", Lifetime = "Singleton", Implementation = "factory", Factory = "Fair.FairSeedProtection.<AddFairSeedProtection>b__0_0", Assembly = "minigmz.fair", Values = $"game = {game}" },
                    new ProbeService { ServiceType = "Platform.PlatformSettings", ServiceAssembly = "minigmz.utils", Lifetime = "Singleton", Implementation = "instance", ImplementationType = "Platform.PlatformSettings", Assembly = "minigmz.utils", Values = "Tls = verify-full" },
                ],
            },
        };

        var collisions = Collisions.Services([Game("coinflip"), Game("dice")], null);
        var info = new CollisionsInfo { Services = collisions };
        Collisions.Split(info, new HashSet<string>(["minigmz.fair", "minigmz.utils", "coinflip", "dice"], StringComparer.OrdinalIgnoreCase));

        var collision = await Assert.That(info.Services).HasSingleItem();
        await Assert.That(collision!.OwnValues).IsTrue();
        await Assert.That(collision.Method).IsEqualTo("AddFairSeedProtection");
        await Assert.That(collision.Sites[0].Implementations[0]).EndsWith("[game = coinflip]");

        var card = Cards.OwnValuesCollision(new OwnView(root), collision, collision.Sites, root);
        await Assert.That(card.StopsStart).IsTrue();
        await Assert.That(card.Places.Select(place => $"{place.File}:{place.Line}")).IsEquivalentTo(["COINFLIP/Program.cs:2", "DICE/Program.cs:2", "shared/fair/FairSeedProtection.cs:5"]);
        await Assert.That(card.Choice).Contains("keyed by the module in AddFairSeedProtection").And.Contains("call AddFairRounds in one module only").And.DoesNotContain("AllowedServiceCollisions");

        // A package's lambda with each service's values is left alone, as the startup check leaves it.
        var package = new CollisionsInfo { Services = Collisions.Services([Game("coinflip"), Game("dice")], null) };
        Collisions.Split(package, new HashSet<string>(["coinflip", "dice"], StringComparer.OrdinalIgnoreCase));
        await Assert.That(package.Services).IsEmpty();
    }

    [Test]
    public async Task AnOwnValuesSingleton_TheSharedCodeReadsItself_IsOneMarkerOfOnePerProcess_EveryCallAndRegistration_NoKey()
    {
        // mgms (round 4, 2.6): FairGame's marker named 9 of 13 AddFairRounds calls and offered a key by module, which
        // FairRoundService<,> — the shared code, taking FairGame — rules out; IGameHealthChecker (AddGameHealthChecker("dice")
        // in each program), the seed protector and SetApplicationName in the nested AddFairSeedProtection were named nowhere.
        using var temporary = TemporaryDirectory.Create();
        var root = temporary.FullPath.Value;
        Directory.CreateDirectory(Path.Combine(root, "shared", "fair"));
        await File.WriteAllTextAsync(Path.Combine(root, "shared", "fair", "fair.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />\n");
        await File.WriteAllTextAsync(Path.Combine(root, "shared", "fair", "Fair.cs"), """
            namespace Fair;

            public sealed record FairGame(string Code);

            public static class Fair
            {
                public static IServiceCollection AddFairRounds(this IServiceCollection services, string game)
                {
                    services.AddSingleton(new FairGame(game));
                    services.AddScoped<FairRoundService>();
                    return services.AddFairSeedProtection(game);
                }

                private static IServiceCollection AddFairSeedProtection(this IServiceCollection services, string game)
                {
                    services.AddDataProtection().SetApplicationName("minigmz-" + game);
                    services.AddSingleton(sp => sp.GetRequiredService<IDataProtectionProvider>().CreateProtector(game + ":fair-seed"));
                    return services;
                }

                public static IServiceCollection AddGameHealthChecker(this IServiceCollection services, string game) =>
                    services.AddSingleton<IGameHealthChecker>(sp => new GameHealthChecker(game));
            }

            public sealed class FairRoundService(FairGame game)
            {
            }

            """);
        foreach (var (game, file) in new[] { ("COINFLIP", "Module.cs"), ("DICE", "Module.cs"), ("FALL", "Program.cs") })
        {
            Directory.CreateDirectory(Path.Combine(root, game));
            await File.WriteAllTextAsync(Path.Combine(root, game, $"{game}.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n");
            var call = $"builder.Services.AddFairRounds(\"{game.ToLowerInvariant()}\");\n";
            await File.WriteAllTextAsync(Path.Combine(root, game, "Program.cs"), $"var builder = WebApplication.CreateBuilder(args);\n{(file == "Program.cs" ? call : string.Empty)}builder.Services.AddGameHealthChecker(\"{game.ToLowerInvariant()}\");\nbuilder.Build().Run();\n");
            if (file == "Module.cs")
            {
                await File.WriteAllTextAsync(Path.Combine(root, game, "Module.cs"), $"internal sealed class Module : ModuleBase\n{{\n    public override void ConfigureServices(IHostApplicationBuilder builder)\n    {{\n        {call}    }}\n}}\n");
            }
        }

        // mgms 8 (rounds 5 and 6, 3.1): "159 call(s)", most of them a test's or a project's that calls no AddFairRounds.
        foreach (var (project, file) in new[] { ("DICE.Tests", "GameTests.cs"), ("REPORTS", "Program.cs") })
        {
            Directory.CreateDirectory(Path.Combine(root, project));
            await File.WriteAllTextAsync(Path.Combine(root, project, $"{project}.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />\n");
            await File.WriteAllTextAsync(Path.Combine(root, project, file), $"class Calls\n{{\n    void Make(IServiceCollection services) => services.AddGameHealthChecker(\"{project.ToLowerInvariant()}\");\n}}\n");
        }

        // mgms 9 (round 7, 3.4): fair.Testing — a library of tests, not named "Tests" — called AddFairRounds, a fixture of
        // admin.IntegrationTests registered a singleton of its value, and mines' autotest called MinesRoundEngine.Reveal,
        // its own method, beside the shared code's Reveal: each was counted.
        Directory.CreateDirectory(Path.Combine(root, "fair.Testing"));
        await File.WriteAllTextAsync(Path.Combine(root, "fair.Testing", "minigmz-fair.Testing.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n    <PackageReference Include=\"TUnit.Core\" />\n  </ItemGroup>\n</Project>\n");
        await File.WriteAllTextAsync(Path.Combine(root, "fair.Testing", "FairPostgresFixture.cs"), "class FairPostgresFixture\n{\n    void Make(IServiceCollection services) => services.AddFairRounds(\"test\");\n}\n");
        Directory.CreateDirectory(Path.Combine(root, "admin.Fixtures"));
        await File.WriteAllTextAsync(Path.Combine(root, "admin.Fixtures", "admin.Fixtures.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n    <PackageReference Include=\"Testcontainers.PostgreSql\" />\n  </ItemGroup>\n</Project>\n");
        await File.WriteAllTextAsync(Path.Combine(root, "admin.Fixtures", "PostgresFixture.cs"), "static class PostgresFixture\n{\n    public static IServiceCollection AddGameHealthChecker(this IServiceCollection services, string game) =>\n        services.AddSingleton(new AdminGame(game));\n}\n");
        foreach (var (game, engine) in new[] { ("DICE", "DiceEngine"), ("COINFLIP", "CoinEngine") })
        {
            await File.WriteAllTextAsync(Path.Combine(root, game, "Autotest.cs"), $"static class {engine}\n{{\n    public static int Reveal(string state, int index) => index;\n\n    public static int Run() => {engine}.Reveal(\"{game}-state\", {game.Length});\n}}\n");
        }

        await File.WriteAllTextAsync(Path.Combine(root, "shared", "fair", "Reveal.cs"), "public static class FairReveal\n{\n    public static IServiceCollection Reveal(this IServiceCollection services, string game) => services.AddSingleton(new RevealSeed(game));\n}\n");

        static HostInfo Game(string game) => new()
        {
            Service = game,
            Runtime = new ProbeOutput
            {
                Services = [new ProbeService { ServiceType = "Fair.FairGame", ServiceAssembly = "minigmz.fair", Lifetime = "Singleton", Implementation = "instance", ImplementationType = "Fair.FairGame", Assembly = "minigmz.fair", Values = $"Code = {game}" }],
            },
        };

        var info = new CollisionsInfo { Services = Collisions.Services([Game("coinflip"), Game("dice")], null) };
        Collisions.Split(info, new HashSet<string>(["minigmz.fair", "coinflip", "dice"], StringComparer.OrdinalIgnoreCase));
        var collision = await Assert.That(info.Services).HasSingleItem();
        await Assert.That(collision!.OwnValues).IsTrue();

        var card = Cards.OwnValuesCollision(new OwnView(root), collision, collision.Sites, root);
        var places = card.Places.Select(place => $"{place.File}:{place.Line}").ToList();
        await Assert.That(card.Title).Contains("the services are made for one game per process").And.Contains("AddFairRounds");
        await Assert.That(places).Contains("COINFLIP/Module.cs:5").And.Contains("DICE/Module.cs:5").And.Contains("FALL/Program.cs:2")
            .And.Contains("COINFLIP/Program.cs:2").And.Contains("FALL/Program.cs:3")
            .And.Contains("shared/fair/Fair.cs:9").And.Contains("shared/fair/Fair.cs:16").And.Contains("shared/fair/Fair.cs:17").And.Contains("shared/fair/Fair.cs:22")
            .And.Contains("shared/fair/Fair.cs:25").Because(string.Join(", ", places));
        await Assert.That(card.Why).Contains("AddGameHealthChecker make such singletons");
        await Assert.That(places).DoesNotContain(place => place.StartsWith("DICE.Tests/", StringComparison.Ordinal) || place.StartsWith("REPORTS/", StringComparison.Ordinal)).Because(string.Join(", ", places));
        await Assert.That(card.Why).Contains("6 call(s) of AddFairRounds, AddGameHealthChecker").And.DoesNotContain("Reveal");
        await Assert.That(places).DoesNotContain(place => place.StartsWith("fair.Testing/", StringComparison.Ordinal) || place.StartsWith("admin.Fixtures/", StringComparison.Ordinal) || place.EndsWith("Autotest.cs:5", StringComparison.Ordinal))
            .Because(string.Join(", ", places));
        await Assert.That(card.Choice).Contains("leave all but one of them out of the join").And.DoesNotContain("keyed");

        // mgms 9 (round 5, 2.7): "take FusionModules' reference out" alone broke the build — convert had written them Module.cs.
        await Assert.That(card.Choice).Contains("and with it what convert wrote them: their Module.cs and the statements it moved out of their programs");
    }

    private sealed class OwnView(string root) : ISolutionView
    {
        public string Relative(string path) => Path.GetRelativePath(root, path).Replace('\\', '/');

        public List<string> OwnDirectories(string service) => [Path.Combine(root, service.ToUpperInvariant())];
    }

    [Test]
    public async Task TwoServicesThatEachMapABlazorApp_AreALineOfConvert_BeforeItConvertsThem()
    {
        // eShop D2 (round 6, 1.6): convert made WebhookClient — a second Blazor application — a module with markers, and
        // join then said to leave it out of the join.
        using var fixture = new Fixture(
            ("WebApp/WebApp.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("WebApp/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.MapRazorComponents<App>().AddInteractiveServerRenderMode();\napp.Run();\n"),
            ("WebhookClient/WebhookClient.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("WebhookClient/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\n// app.MapRazorComponents<Old>();\napp.UseAntiforgery();\napp.MapRazorComponents<App>();\napp.Run();\n"),
            ("Basket/Basket.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Basket/Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.Run();\n"));
        HostInfo Service(string name) => new() { Service = name, Project = $"{name}/{name}.csproj" };

        var lines = Converter.BlazorApps(fixture.Root, [Service("WebApp"), Service("WebhookClient"), Service("Basket")]);

        await Assert.That(lines).Count().IsEqualTo(1);
        await Assert.That(lines[0]).StartsWith("WebApp (WebApp/Program.cs:3), WebhookClient (WebhookClient/Program.cs:5) each map a Blazor application (MapRazorComponents<App>): one host runs one")
            .And.Contains("remove its FusionModules reference before convert").And.Contains("an authentication scheme it renamed");
        await Assert.That(Converter.BlazorApps(fixture.Root, [Service("WebApp"), Service("Basket")])).IsEmpty();
    }

    [Test]
    public async Task APackagesRegistrationInEachProgram_IsThePackagesByRule11_NotToReconcile()
    {
        // simple-store D7: MassTransit's IAgentRegistration — EntityFrameworkInboxCleanupRegistration of each
        // service's DbContext — printed "collides … (programs: to reconcile …)", though README §5 calls it no collision.
        var inventory = new InventoryDocument();
        inventory.Collisions.Services.Add(new ServiceCollision
        {
            ServiceType = "MassTransit.IAgentRegistration",
            ServiceAssembly = "MassTransit.Abstractions",
            Sites =
            [
                new ServiceSite { Service = "catalog", Implementations = ["MassTransit.EntityFrameworkCoreIntegration.EntityFrameworkInboxCleanupRegistration`1 (MassTransit.EntityFrameworkCoreIntegration)"] },
                new ServiceSite { Service = "order", Implementations = ["MassTransit.EntityFrameworkCoreIntegration.EntityFrameworkInboxCleanupRegistration`1 (MassTransit.EntityFrameworkCoreIntegration)"] },
            ],
        });
        inventory.Collisions.Services.Add(new ServiceCollision
        {
            ServiceType = "Shop.IClock",
            ServiceAssembly = "Shop.Shared",
            Sites = [new ServiceSite { Service = "catalog", Implementations = ["Catalog.Clock (Catalog)"] }, new ServiceSite { Service = "order", Implementations = ["Order.Clock (Order)"] }],
        });

        var lines = Converter.CollisionPlaces(inventory);

        await Assert.That(lines).Contains(line => line.StartsWith("service MassTransit.IAgentRegistration (programs: the package's — MassTransit registers its own in each module of one host, and the startup check lets it be: rule 11, nothing to do)", StringComparison.Ordinal));
        await Assert.That(lines).Contains(line => line.StartsWith("service Shop.IClock (programs: to reconcile", StringComparison.Ordinal));

        // pitstop: Pitstop.Infrastructure.Messaging is a package to its services, and they begin with the same word; what they register is theirs.
        inventory.Projects.Add(new ProjectInfo { Name = "Shop.Orders", Path = "Orders/Shop.Orders.csproj" });
        inventory.Collisions.Services.Add(new ServiceCollision
        {
            ServiceType = "Shop.Messaging.IOutboxStore",
            ServiceAssembly = "Shop.Messaging",
            Sites = [new ServiceSite { Service = "catalog", Implementations = ["Shop.Orders.OutboxStore (Shop.Orders)"] }, new ServiceSite { Service = "order", Implementations = ["Shop.Orders.OtherStore (Shop.Orders)"] }],
        });
        await Assert.That(Converter.CollisionPlaces(inventory)).Contains(line => line.StartsWith("service Shop.Messaging.IOutboxStore (programs: to reconcile", StringComparison.Ordinal));

        // round 6, 3.2: convert's "to reconcile" for Carter.ICarterModule, where join says "no collision" — now as join says it.
        inventory.Collisions.Services.Add(new ServiceCollision
        {
            ServiceType = "Carter.ICarterModule",
            ServiceAssembly = "Carter",
            Sites = [new ServiceSite { Service = "catalog", Implementations = ["Catalog.Endpoints (Catalog)"] }, new ServiceSite { Service = "order", Implementations = ["Order.Endpoints (Order)"] }],
        });
        await Assert.That(Converter.CollisionPlaces(inventory)).Contains(line => line.StartsWith("service Carter.ICarterModule (programs: registered by AddCarter(), which join makes once in the host's program for every module — one sequence of every module's, no collision)", StringComparison.Ordinal));
    }

    [Test]
    public async Task OneBusPerProcess_SaysWhatTheCallsConfigureBesidesConsumers()
    {
        // simple-store 3: the block said "consumers … and the transport settings of one of them" —
        // nothing of the five EF outboxes, checkout's saga and its EF repository, or Quartz.
        var extras = Cards.BusExtras([
            ("checkout", CheckoutBus),
            ("catalog", "builder.Services.AddMassTransit(x => { x.AddConsumers(typeof(Program).Assembly); x.AddEntityFrameworkOutbox<CatalogDbContext>(o => { o.UsePostgres(); o.UseBusOutbox(); }); x.UsingRabbitMq((ctx, cfg) => cfg.ConfigureEndpoints(ctx)); });"),
            ("payment", "builder.Services.AddMassTransit(x => { x.AddConsumers(typeof(Program).Assembly); x.UsingRabbitMq((ctx, cfg) => cfg.ConfigureEndpoints(ctx)); });"),
        ]);
        await Assert.That(extras.Count).IsEqualTo(4);
        await Assert.That(extras[0]).StartsWith("checkout: a transactional outbox on CheckoutDbContext (UseBusOutbox)");
        await Assert.That(extras[1]).StartsWith("checkout: the saga CheckoutSagaStateMachine (CheckoutSagaState) with its EF repository — added by its type");
        await Assert.That(extras[2]).StartsWith("checkout: a message scheduler (AddQuartzConsumers)");
        await Assert.That(extras[3]).StartsWith("catalog: a transactional outbox on CatalogDbContext");
    }

    private const string CheckoutBus = """
        builder.Services.AddMassTransit(x =>
        {
            // Bus outbox: messages the saga publishes commit atomically with the saga-state change.
            x.AddEntityFrameworkOutbox<CheckoutDbContext>(o =>
            {
                o.UsePostgres();
                o.UseBusOutbox();
            });

            x.AddSagaStateMachine<CheckoutSagaStateMachine, CheckoutSagaState>()
                .EntityFrameworkRepository(r =>
                {
                    r.ConcurrencyMode = ConcurrencyMode.Pessimistic;
                    r.ExistingDbContext<CheckoutDbContext>();
                    r.UsePostgres();
                });

            x.AddQuartzConsumers();
            x.AddPublishMessageScheduler();

            x.UsingRabbitMq((ctx, cfg) =>
            {
                cfg.Host(new Uri(builder.Configuration.GetConnectionString("rabbitmq")!));
                cfg.UsePublishMessageScheduler();
                cfg.ConfigureEndpoints(ctx);
            });
        });
        """;

}
