namespace FusionModules.Tool.Tests;

/// <summary>What `dotnet modules convert` decides before it opens a solution.</summary>
public class ConvertTests
{
    [Test]
    public async Task ConvertsOwnOptions_AreTakenOut_AndTheRestAreTheInventorys()
    {
        var options = Program.ParseConvert(["src/App.sln", "--before", "before.json", "--verify", "--dry-run", "--report", "r.json", "--no-docker", "-q"]);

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
        var given = Program.Parse(["x.sln", "-c", "Release", "-f", "net9.0", "--work-dir", "w", "--environment", "Staging", "--launch-profile", "p", "--compose-file", "c.yml",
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
    [Arguments("-o")]
    [Arguments("--output")]
    [Arguments("--compare")]
    [Arguments("--statements")]
    [Arguments("--static")]
    public async Task TheInventorysOptionsConvertWouldIgnore_AreAnInputError(string option)
    {
        var exception = Assert.Throws<Program.UsageException>(() => Program.ParseConvert(["src/App.sln", option, "x.json"]));

        await Assert.That(exception.Message).StartsWith($"convert does not take {option}:");
    }

    /// <summary>R2.14: an inventory older than the sources names the file that changed, and never bin or obj.</summary>
    [Test]
    public async Task TheFingerprint_NamesWhatChanged_AddedAndRemoved()
    {
        var root = Directory.CreateTempSubdirectory("fingerprint").FullName;
        try
        {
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
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task KeepContexts_AfterAConvertWithoutIt_SaysTheContextsWerePreparedAlready()
    {
        // ms-sample in round 6, README §6: convert without --keep-contexts made Basket's DbSets
        // extension members, then join --keep-contexts said "left as they are (no MOD0016)".
        var root = Directory.CreateTempSubdirectory("prepared").FullName;
        try
        {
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
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>A registration of the service's own that convert kept back is a marker in Program.cs, read back as one.</summary>
    [Test]
    public async Task Convert_ARegistrationOfItsOwnKeptBack_IsAMarkerAboveIt()
    {
        var root = Directory.CreateTempSubdirectory("convert-marker").FullName;
        try
        {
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
        finally
        {
            Directory.Delete(root, recursive: true);
        }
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
        var root = Directory.CreateTempSubdirectory("convert-hosted").FullName;
        try
        {
            var file = Path.Combine(root, "StartupExtension.cs");
            await File.WriteAllTextAsync(file, "public static class StartupExtension\n{\n    public static IServiceCollection ConfigureMinigmzServices(this IServiceCollection services)\n    {\n        services.AddAuthentication().AddJwtBearer();\n        services.AddHostedService<AccessListSubscriber>();\n        return services;\n    }\n}\n");

            var card = Cards.SharedHostedOnce(new View(root), "minigmz.utils", "ConfigureMinigmzServices", ["game-dice", "game-coinflip"], root);

            await Assert.That(card).IsNotNull();
            await Assert.That(card!.Places[0].Became).Contains("services.Any(d => d.ImplementationType == typeof(AccessListSubscriber))");
            await Assert.That(card.Why).Contains("once however often");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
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
        var root = Directory.CreateTempSubdirectory("secrets").FullName;
        try
        {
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
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class OwnView(string root) : ISolutionView
    {
        public string Relative(string path) => Path.GetRelativePath(root, path).Replace('\\', '/');

        public List<string> OwnDirectories(string service) => [Path.Combine(root, service.ToUpperInvariant())];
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
