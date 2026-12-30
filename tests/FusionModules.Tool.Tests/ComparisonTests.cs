using FusionModules.Tool.Probe;
using static FusionModules.Tool.Tests.TopologyTests;

namespace FusionModules.Tool.Tests;

/// <summary><c>dotnet modules compare</c>: what a step changed in what each host composes, and only that.</summary>
public class ComparisonTests
{
    [Test]
    public async Task MovingProgramCsIntoAModule_ComparesEqual()
    {
        // The lambda moves from Program to Module and is renumbered; the module brings FusionModules' own.
        var before = Document(Converted("Program.<Main>$b__0_1", module: null));
        var after = Document(Converted("Catalog.Module.<ConfigureServices>b__3_0", module: "Catalog"));
        after.Hosts[0].Runtime!.Services!.Add(new() { ServiceType = "FusionModules.ModuleLedger", ServiceAssembly = "FusionModules", Assembly = "FusionModules", Implementation = "instance", Lifetime = "Singleton" });
        after.Hosts[0].Runtime!.Modules = [new() { Type = "Catalog.Module", Assembly = "Catalog" }];

        var result = Comparison.Compare(before, after);

        await Assert.That(result.Same).IsTrue();
        await Assert.That(result.Hosts.Single().Notes).IsEquivalentTo(["+ module Catalog.Module"]);
    }

    [Test]
    public async Task ARegistrationOrEndpointChange_IsADifference_AndAWinnerToo()
    {
        var before = Document(Host("catalog", [], Service("Catalog.IStore", "Catalog.Store", assembly: "Catalog")));
        before.Hosts[0].Runtime!.Endpoints = [new() { Route = "/items", Methods = ["GET"], Kind = "minimal", Assembly = "Catalog" }];
        var after = Document(Host("catalog", [], Service("Catalog.IStore", "Catalog.CachedStore", assembly: "Catalog")));
        after.Hosts[0].Runtime!.Endpoints = [new() { Route = "items", Methods = ["GET"], Kind = "minimal", Assembly = "Catalog", Authorization = ["Bearer"] }];

        var differences = Comparison.Compare(before, after).Hosts.Single().Differences;

        await Assert.That(differences).IsEquivalentTo(
        [
            "- endpoint GET /items (minimal, Catalog; no authorization)",
            "+ endpoint GET /items (minimal, Catalog; Bearer)",
            "- registration Singleton Catalog.IStore -> Catalog.Store (Catalog)",
            "+ registration Singleton Catalog.IStore -> Catalog.CachedStore (Catalog)",
        ]);
    }

    [Test]
    public async Task WhatAHostMapsAfterTheStatementItStoppedAt_IsNotCompared_AndNotADifference()
    {
        // Program.cs migrates the database between Build() and MapGet: under the probe it stops there; the module maps in both.
        static ProbeEndpoint Get(string route) => new() { Route = route, Methods = ["GET"], Kind = "minimal", Assembly = "Catalog" };
        var before = Document(Host("catalog", []));
        before.Hosts[0].Runtime!.Status = "built";
        before.Hosts[0].Runtime!.EndpointsReadFrom = "application";
        before.Hosts[0].Runtime!.Endpoints = [Get("/health")];
        before.Hosts[0].Runtime!.Errors = [ProbeError.Of("startup", "no database")];
        var after = Document(Host("catalog", []));
        after.Hosts[0].Runtime!.Status = "built";
        after.Hosts[0].Runtime!.EndpointsReadFrom = "application+startup-filters";
        after.Hosts[0].Runtime!.Endpoints = [Get("/health"), Get("/items")];
        after.Hosts[0].Runtime!.Errors = [ProbeError.Of("startup", "no database"), ProbeError.Of("endpoints", "Read before the request pipeline was built")];

        var host = Comparison.Compare(before, after).Hosts.Single();

        await Assert.That(host.Differences).IsEmpty();
        await Assert.That(host.Unseen).Count().IsEqualTo(1);
        await Assert.That(host.InPart).IsEquivalentTo(["endpoints", "middleware order"]);
        await Assert.That(host.Notes).Contains(note => note.StartsWith("1 endpoint(s) not compared (GET /items): catalog stopped before mapping them, before (no database)", StringComparison.Ordinal));

        // SampleBank: what these routes collide with, only another run of convert sees.
        await Assert.That(Converter.ReadLate(Comparison.Compare(before, after))).IsEquivalentTo(["catalog"]);
        await Assert.That(Converter.ReadLate(Comparison.Compare(after, after))).IsEmpty();

        // One it had mapped, with another authorization now, is a difference both ways: convert pairs the two by the scheme it renamed.
        after.Hosts[0].Runtime!.Endpoints = [new() { Route = "/health", Methods = ["GET"], Kind = "minimal", Assembly = "Catalog", Authorization = ["Bearer"] }, Get("/items")];
        await Assert.That(Comparison.Compare(before, after).Hosts.Single().Differences).IsEquivalentTo(
            ["- endpoint GET /health (minimal, Catalog; no authorization)", "+ endpoint GET /health (minimal, Catalog; Bearer)"]);

        // An endpoint it had mapped and has no more is a difference; so is a new one of a host whose endpoints were all read.
        after.Hosts[0].Runtime!.Endpoints = [Get("/items")];
        await Assert.That(Comparison.Compare(before, after).Hosts.Single().Differences).IsEquivalentTo(["- endpoint GET /health (minimal, Catalog; no authorization)"]);
        before.Hosts[0].Runtime!.EndpointsReadFrom = "pipeline";
        await Assert.That(Comparison.Compare(before, after).Hosts.Single().Differences).Contains("+ endpoint GET /items (minimal, Catalog; no authorization)");
    }

    /// <summary>EcommerceDDD's product catalog under load: the time ran out before its builder was made, and everything after was "composed otherwise".</summary>
    [Test]
    public async Task AHostNothingWasReadOf_IsOneDifference_ThatSaysSo()
    {
        var before = Document(Host("catalog", []));
        before.Hosts[0].Runtime!.Status = "timeout";
        var after = Document(Host("catalog", []));
        after.Hosts[0].Runtime!.EnvironmentName = "Development";

        await Assert.That(Comparison.Compare(before, after).Hosts.Single().Differences).IsEquivalentTo([Comparison.NothingRead]);
    }

    [Test]
    public async Task AHostThatDidNotStartInTimeBefore_AndDoesAfter_IsNoDifference_ButSaid()
    {
        var before = Document(Host("catalog", []));
        before.Hosts[0].Runtime!.Status = "timeout";
        before.Hosts[0].Runtime!.Errors = [ProbeError.Of("startup", "The host did not start within 60s")];
        var after = Document(Host("catalog", []));

        var host = Comparison.Compare(before, after).Hosts.Single();
        await Assert.That(host.Differences).IsEmpty();
        await Assert.That(host.Notes).Contains(note => note.Contains("did not start in time before, and started after", StringComparison.Ordinal) && note.Contains("--timeout", StringComparison.Ordinal));

        await Assert.That(host.InPart).IsEquivalentTo(["middleware order"]);

        // The other way round is a change: it started, and does not in the time given.
        await Assert.That(Comparison.Compare(after, before).Hosts.Single().Differences).Contains("+ status timeout");
    }

    [Test]
    public async Task TheSameHostedServicesInAnotherOrder_AreADifference()
    {
        static ProbeHostedService Hosted(string type) => new() { Type = type, Assembly = "Catalog", Application = true };
        var before = Document(Host("catalog", []));
        before.Hosts[0].Runtime!.HostedServices = [Hosted("Catalog.Seed"), Hosted("Catalog.Worker")];
        var after = Document(Host("catalog", []));
        after.Hosts[0].Runtime!.HostedServices = [Hosted("Catalog.Worker"), Hosted("Catalog.Seed")];

        await Assert.That(Comparison.Compare(before, after).Hosts.Single().Differences).IsEquivalentTo(
            ["start order of the application's hosted services: Catalog.Seed, Catalog.Worker -> Catalog.Worker, Catalog.Seed"]);
    }

    [Test]
    public async Task AnErrorGone_IsANote_AndOneAdded_IsADifference()
    {
        var before = Document(Host("catalog", []));
        before.Hosts[0].Runtime!.Errors = [ProbeError.Of("endpoints", "could not read")];
        var after = Document(Host("catalog", []));
        after.Hosts[0].Runtime!.Errors = [ProbeError.Of("services", "broken")];

        var host = Comparison.Compare(before, after).Hosts.Single();

        await Assert.That(host.Differences).IsEquivalentTo(["+ error services: error — broken"]);
        await Assert.That(host.Notes).IsEquivalentTo(["endpoint not compared: not read in catalog (could not read)", "registration not compared: not read in catalog (broken)", "- error endpoints: error — could not read"]);
    }

    [Test]
    public async Task KeysMadeUniquePerRun_AndHostsOnOneSide_AreReported()
    {
        static ProbeService Keyed(string guid) => new() { ServiceType = "Catalog.IStore", Key = $"decorated-{guid}", ServiceAssembly = "Catalog", ImplementationType = "Catalog.Store", Implementation = "type", Lifetime = "Singleton" };
        var before = Document(Host("catalog", [], Keyed("0f8fad5b-d9cb-469f-a165-70867728950e")), Host("basket", []));
        var after = Document(Host("catalog", [], Keyed("7c9e6679-7425-40de-944b-e07fc1f90ae7")), Host("ordering", []));

        var result = Comparison.Compare(before, after);
        var writer = new StringWriter();
        result.Write(writer, "before.json", "after.json");

        await Assert.That(result.Hosts.Single().Differences).IsEmpty();
        await Assert.That(result.Same).IsFalse();
        await Assert.That(writer.ToString()).Contains("1 host compared: 1 the same, 0 different; 1 only before, 1 only after.");
    }

    [Test]
    public async Task AMergedHost_HasWhatItsServicesHad_TheirSharedRegistrationsOnce()
    {
        // Both programs registered the same validator; the host registers it once. Basket's endpoint is missing.
        var shared = Service("Shared.IClock", "Shared.SystemClock", assembly: "Shared");
        var before = Document(Host("catalog-api", [], shared, Service("Catalog.IStore", "Catalog.Store", assembly: "Catalog")), Host("basket-api", [], shared));
        before.Hosts[1].Runtime!.Endpoints = [new() { Route = "/basket", Methods = ["GET"], Kind = "minimal", Assembly = "Basket" }];
        // Two modules that call one shared library's registration: twice in the host, and no difference.
        var after = Document(Host("webapp", ["Catalog", "Basket"], shared, shared, Service("Catalog.IStore", "Catalog.Store", assembly: "Catalog")));

        var host = Comparison.CompareMerged(before, ["catalog-api", "basket-api"], after, "webapp").Hosts.Single();

        await Assert.That(host.Service).IsEqualTo("webapp = catalog-api + basket-api");
        await Assert.That(host.Differences).IsEquivalentTo(["- endpoint GET /basket (minimal, Basket; no authorization)"]);
        await Assert.That(() => Comparison.CompareMerged(before, ["basket"], after, "webapp")).Throws<InventoryInputException>();

        // One a service composed, the host twice: said so — not "which no service composed" (round 5, 2.5: /alive, /health).
        after.Hosts[0].Runtime!.Endpoints = [.. before.Hosts[1].Runtime!.Endpoints!, .. before.Hosts[1].Runtime!.Endpoints!];
        var twice = Comparison.CompareMerged(before, ["catalog-api", "basket-api"], after, "webapp").Hosts.Single();
        await Assert.That(twice.Differences).IsEquivalentTo(["+ endpoint GET /basket (minimal, Basket; no authorization)" + Comparison.MoreOften]);
    }

    [Test]
    public async Task AMergedHost_ServesTheStaticFilesItsServicesDid()
    {
        // eShopLite (0.22): "The joined host composes endpoint * 332 static asset endpoints", where the service had 338, said nothing
        // of what was wrong: no Blazor script in the host.
        static void Serves(HostInfo host, int endpoints, params string[] files)
        {
            host.Runtime!.Endpoints = [new() { Kind = "static-assets", DisplayName = $"{endpoints} static asset endpoints (MapStaticAssets)", Assembly = "Microsoft.AspNetCore.StaticAssets" }];
            host.Runtime.StaticAssetEndpoints = endpoints;
            host.Runtime.StaticFiles = files.Length == 0 ? null : [.. files];
        }

        var before = Document(Host("store", []), Host("admin", []));
        Serves(before.Hosts[0], 338, "Site.css", "Store.styles.css", "Store.modules.json", "_framework/blazor.web.js", "_framework/Microsoft.NET.Sdk.BlazorWeb.HotReload.js");
        Serves(before.Hosts[1], 12, "lib/grid.css");
        var after = Document(Host("webapp", ["Store", "Admin"]));

        // The program's own names are the host's now, a file under the module's path is where join put it, and more files are no difference.
        Serves(after.Hosts[0], 332, "Site.css", "Host.styles.css", "Store.bundle.scp.css", "_framework/blazor.web.js", "admin/lib/grid.css");
        await Assert.That(Merged().Differences).IsEmpty();

        Serves(after.Hosts[0], 320, "Site.css");
        await Assert.That(Merged().Differences).IsEquivalentTo(["- static file _framework/blazor.web.js, lib/grid.css"]);

        // A baseline of 0.21, committed beside the host: their number alone.
        Serves(before.Hosts[0], 338);
        await Assert.That(Merged().Differences).IsEmpty();
        await Assert.That(Merged().Notes).Contains(note => note.StartsWith("static files not compared", StringComparison.Ordinal));

        HostComparison Merged() => Comparison.CompareMerged(before, ["store", "admin"], after, "webapp").Hosts.Single();
    }

    [Test]
    [Arguments("Program.<Main>$b__0_1", "lambda")]
    [Arguments("Catalog.Module.<ConfigureServices>b__3_0", "lambda")]
    [Arguments("Catalog.Extensions.<>c__DisplayClass3_0.<AddStore>b__1", "lambda")]
    [Arguments("Catalog.Extensions.CreateStore", "Catalog.Extensions.CreateStore")]
    public async Task CompilerNames_AreMadeComparable(string name, string expected) =>
        await Assert.That(Names.Method(name)).IsEqualTo(expected);

    [Test]
    public async Task ALambdaMovedIntoAMethodOfItsOwn_IsTheSameRegistration()
    {
        // eShop's catalog: the keyed file provider moved from Program.cs into AddApplicationServices.
        var before = Document(Converted("Program.<Main>$b__0_1", module: null));
        var after = Document(Converted("Catalog.Extensions.<AddApplicationServices>b__2_0", module: null));

        await Assert.That(Comparison.Compare(before, after).Same).IsTrue();
    }

    [Test]
    public async Task AServicesLambdaJoinMovedIntoTheHostsProgram_IsTheSameRegistration_ANote()
    {
        // simple-store: convert left AddSingleton<KurrentDBClient>(sp => …) in Inventory's program, join moved
        // it into the host's — the lambda the host's assembly's now — and marked it as the host's and as gone.
        static ProbeService Kurrent(string assembly) => new() { ServiceType = "KurrentDB.Client.KurrentDBClient", Factory = "Program.<Main>$b__0_3", Assembly = assembly, Lifetime = "Singleton" };
        var before = Document(Host("inventory-api", [], Kurrent("SimpleStore.Inventory.API")), Host("catalog-api", []));
        var after = Document(Host("host", ["SimpleStore.Inventory.API", "SimpleStore.Catalog.API"], Kurrent("SimpleStore.Host")));

        var host = Comparison.CompareMerged(before, ["inventory-api", "catalog-api"], after, "host", "SimpleStore.Host").Hosts.Single();
        var unknown = Comparison.CompareMerged(before, ["inventory-api", "catalog-api"], after, "host").Hosts.Single();

        await Assert.That(host.Differences).IsEmpty();
        await Assert.That(host.Notes).Contains(note => note.StartsWith("registration Singleton KurrentDB.Client.KurrentDBClient -> factory lambda (SimpleStore.Inventory.API): the host's program makes it now", StringComparison.Ordinal));
        await Assert.That(unknown.Differences).Count().IsEqualTo(2);
    }

    [Test]
    public async Task AServicesLambdaJoinMovedIntoTheHostsProgram_OnALaterRun_TheHostComposedItBefore_IsNoDifference()
    {
        // simple-store D2: the second join on an unchanged tree compared the host with Inventory as the
        // first run found it and with the host as it is — the host's KurrentDBClient was expected, and
        // Inventory's was gone: exit 1 and a marker on KurrentEventStore's constructor.
        static ProbeService Kurrent(string assembly) => new() { ServiceType = "KurrentDB.Client.KurrentDBClient", Factory = "Program.<Main>$b__0_3", Assembly = assembly, Lifetime = "Singleton" };
        var before = Document(Host("inventory-api", [], Kurrent("SimpleStore.Inventory.API")), Host("simplestore-host", ["SimpleStore.Inventory.API"], Kurrent("SimpleStore.Host")));
        var after = Document(Host("host", ["SimpleStore.Inventory.API"], Kurrent("SimpleStore.Host")));

        var host = Comparison.CompareMerged(before, ["inventory-api", "simplestore-host"], after, "host", "SimpleStore.Host").Hosts.Single();

        await Assert.That(host.Differences).IsEmpty();
    }

    [Test]
    public async Task AModelThatChanged_IsADifferenceForEachThingThatDid_AndTheSameModelIsNone()
    {
        var before = Document(WithContext("shop", Model(
            ["Annotations:", "  Relational:DefaultSchema: shop"],
            ("Shop.Order", ["EntityType: Order", "  Properties:", "    Id (int) Required PK", "    Total (decimal) Required", "      Annotations:", "        Precision: 18", "  Seed: Id=1"]),
            ("Shop.Customer", ["EntityType: Customer", "  Properties:", "    Id (int) Required PK"]))));
        var same = Document(WithContext("shop", before.Hosts[0].Runtime!.DbContexts![0].Model!));
        var after = Document(WithContext("shop", Model(
            ["Annotations:", "  Relational:DefaultSchema: store"],
            ("Shop.Order", ["EntityType: Order", "  Properties:", "    Id (int) Required PK", "    Total (decimal) Required", "      Annotations:", "        Precision: 10", "  QueryFilter: o => o.Total > 0"]),
            ("Shop.Product", ["EntityType: Product"]))));

        await Assert.That(Comparison.Compare(before, same).Same).IsTrue();
        await Assert.That(Comparison.Compare(before, after).Hosts.Single().Differences).IsEquivalentTo(
        [
            "- model Shop.ShopContext: Annotations / Relational:DefaultSchema: shop",
            "+ model Shop.ShopContext: Annotations / Relational:DefaultSchema: store",
            "- model Shop.ShopContext: Shop.Customer",
            "- model Shop.ShopContext: Shop.Order: EntityType / Properties / Total / Annotations / Precision: 18",
            "- model Shop.ShopContext: Shop.Order: EntityType / Seed: Id=1",
            "+ model Shop.ShopContext: Shop.Order: EntityType / Properties / Total / Annotations / Precision: 10",
            "+ model Shop.ShopContext: Shop.Order: EntityType / QueryFilter: o => o.Total > 0",
            "+ model Shop.ShopContext: Shop.Product",
        ]);
    }

    [Test]
    public async Task AModelNotReadOnOneSide_IsANote_NotADifference()
    {
        // An inventory taken before models were read, against one taken now.
        var before = Document(WithContext("shop", model: null));
        var after = Document(WithContext("shop", Model([], ("Shop.Order", ["EntityType: Order"]))));
        var failed = Document(WithContext("shop", model: null));
        failed.Hosts[0].Runtime!.DbContexts![0].ModelError = "System.InvalidOperationException: no tenant";

        var result = Comparison.Compare(before, after);
        await Assert.That(result.Same).IsTrue();
        await Assert.That(result.Hosts.Single().Notes).IsEquivalentTo(["model of Shop.ShopContext not compared: not read before"]);
        await Assert.That(Comparison.Compare(after, failed).Hosts.Single().Notes).IsEquivalentTo(
            ["model of Shop.ShopContext not compared: not read after (System.InvalidOperationException: no tenant)"]);
        await Assert.That(Comparison.Compare(before, failed).Hosts.Single().Notes).IsEmpty();
    }

    [Test]
    public async Task AHostThatTookServicesIn_HasInOneContextWhatTheirsHad()
    {
        // A context composed from modules: each service had its own entities in a context of that type.
        var orders = WithContext("orders", Model([], ("Shop.Order", ["EntityType: Order", "  Keys:", "    Id PK"])));
        var customers = WithContext("customers", Model([], ("Shop.Customer", ["EntityType: Customer"])));
        var host = WithContext("webapp", Model([],
            ("Shop.Order", ["EntityType: Order", "  Keys:", "    Id PK"]),
            ("Shop.Customer", ["EntityType: Customer"]),
            ("Shop.Audit", ["EntityType: Audit"])));
        var lost = WithContext("webapp", Model([], ("Shop.Order", ["EntityType: Order", "  Keys:", "    Number PK"])));

        var whole = Comparison.CompareMerged(Document(orders, customers), ["orders", "customers"], Document(host), "webapp");
        await Assert.That(whole.Same).IsTrue();
        await Assert.That(whole.Hosts.Single().Notes).Contains("+ model Shop.ShopContext: Shop.Audit");
        await Assert.That(Comparison.CompareMerged(Document(orders, customers), ["orders", "customers"], Document(lost), "webapp").Hosts.Single().Differences).IsEquivalentTo(
        [
            "- model Shop.ShopContext: Shop.Customer",
            "- model Shop.ShopContext: Shop.Order: EntityType / Keys / Id PK",
            "+ model Shop.ShopContext: Shop.Order: EntityType / Keys / Number PK",
        ]);
    }

    [Test]
    public async Task APathThatTimedOutOnOneSide_IsANote_NotADifference()
    {
        // arcade dice: /state timed out before convert and answered 402 after a comment was deleted.
        static HostInfo Answering(params string[] responses)
        {
            var host = Host("dice", []);
            host.Runtime!.Responses = [.. responses];
            return host;
        }

        var before = Document(Answering("GET /api/v1/dice/state timeout", "GET /health 200"));
        var after = Document(Answering("GET /api/v1/dice/state 402", "GET /health 200"));
        var changed = Document(Answering("GET /api/v1/dice/state 402", "GET /health 500"));

        var host = Comparison.Compare(before, after).Hosts.Single();
        await Assert.That(host.Differences).IsEmpty();
        await Assert.That(host.Notes).Contains("response GET /api/v1/dice/state: timed out before, not compared");
        await Assert.That(Comparison.Compare(before, changed).Hosts.Single().Differences).IsEquivalentTo(["- response GET /health 200", "+ response GET /health 500"]);
    }

    [Test]
    public async Task ASectionASideCouldNotRead_IsNotCompared_ButANote()
    {
        // simple-store: catalog and the host failed to read their health checks (MassTransit 9 wanted its
        // licence); identity's two were compared with the host's none — "- health check self", false markers.
        static HostInfo WithChecks(string service, string[] checks, bool unread)
        {
            var host = Host(service, []);
            host.Runtime!.HealthChecks = [.. checks];
            if (unread)
            {
                host.Runtime.Errors.Add(new() { Stage = "health checks", Message = "The bus configuration is invalid:\n[Failure] License must be specified", Hint = "MassTransit 9 needs a license before its bus can be created: pass --env MT_LICENSE=<license> (or MT_LICENSE_PATH)." });
            }

            return host;
        }

        var before = Document(WithChecks("identity", ["self", "IdentityDbContext"], unread: false), WithChecks("catalog", [], unread: true));
        var after = Document(WithChecks("host", [], unread: true));

        var host = Comparison.CompareMerged(before, ["identity", "catalog"], after, "host").Hosts.Single();

        await Assert.That(host.Differences).IsEmpty();
        await Assert.That(host.Notes).Contains(note => note.StartsWith("health check not compared: not read in catalog, host (MassTransit 9 needs a license", StringComparison.Ordinal));
        await Assert.That(Comparison.CompareMerged(before, ["identity"], Document(WithChecks("host", [], unread: false)), "host").Hosts.Single().Differences)
            .IsEquivalentTo(["- health check IdentityDbContext", "- health check self"]);
    }

    /// <summary>MOD0016 writes ToTable for a DbSet's name: a relational provider has it either way, the in-memory one only then, and reads it never.</summary>
    [Test]
    public async Task ATablesName_IsNoDifference_WhereTheProviderHasNoTables()
    {
        var plain = Model([], ("Shop.Order", ["EntityType: Order", "  Properties:", "    Id (int) Required PK"]));
        var named = Model([], ("Shop.Order", ["EntityType: Order", "  Properties:", "    Id (int) Required PK", "  Annotations:", "    Relational:TableName: Orders"]));
        const string InMemory = "Microsoft.EntityFrameworkCore.InMemory";

        await Assert.That(Comparison.Compare(Document(WithContext("shop", plain, InMemory)), Document(WithContext("shop", named, InMemory))).Hosts.Single().Differences).IsEmpty();
        await Assert.That(Comparison.Compare(Document(WithContext("shop", plain)), Document(WithContext("shop", named))).Hosts.Single().Differences).IsNotEmpty();
    }

    /// <summary>NarForum: DbSet&lt;ForumSettings&gt; ForumSettings leaves the table's name on the model, and without the DbSet the table is the same.</summary>
    [Test]
    [Arguments("EntityType: Settings", "Settings", true)]
    [Arguments("EntityType: Settings", "AllSettings", false)]
    [Arguments("EntityType: Settings Base: Order", "Settings", false)]
    public async Task ATableNamedAsEfNamesItAnyway_IsNoDifference(string heading, string table, bool same)
    {
        var named = Model([], ("Shop.Settings", [heading, "  Annotations:", $"    Relational:TableName: {table}"]));
        var plain = Model([], ("Shop.Settings", [heading]));

        await Assert.That(Comparison.Compare(Document(WithContext("shop", named)), Document(WithContext("shop", plain))).Hosts.Single().Differences.Count == 0).IsEqualTo(same);
    }

    /// <summary>NarForum seeds its users with IdentityUser's own ConcurrencyStamp: another GUID in each run.</summary>
    [Test]
    public async Task ASeedRowWithAValueMadeAnew_IsANote_AndAnotherRowIsADifference()
    {
        static HostInfo Seeded(string stamp, string name) => WithContext("shop", Model([], ("Shop.User",
            ["EntityType: User", $"  Seed: ConcurrencyStamp=\"{stamp}\", Id=\"8e445865-a24d-4543-a6c6-9443d048cdb9\", Name=\"{name}\", Since=12/25/2026 21:54:15"])));
        const string First = "6b1c61de-d0cb-43c5-a390-df5554fb3813";
        const string Second = "176abe71-24f5-4432-aa7b-5656455dd869";

        var anew = Comparison.Compare(Document(Seeded(First, "admin")), Document(Seeded(Second, "admin"))).Hosts.Single();
        await Assert.That(anew.Differences).IsEmpty();
        await Assert.That(anew.Notes).Contains(note => note.Contains("Shop.User: seed data not compared in part: ConcurrencyStamp —", StringComparison.Ordinal));
        await Assert.That(Comparison.Compare(Document(Seeded(First, "admin")), Document(Seeded(Second, "root"))).Hosts.Single().Differences).Count().IsEqualTo(2);
    }

    private static HostInfo WithContext(string service, ProbeDbModel? model, string provider = "Npgsql")
    {
        var host = Host(service, []);
        host.Runtime!.DbContexts = [new() { Type = "Shop.ShopContext", Provider = provider, ConnectionString = "Database=shop", Lifetime = "Scoped", Model = model }];
        return host;
    }

    private static ProbeDbModel Model(string[] lines, params (string Name, string[] Lines)[] entities) => new()
    {
        Lines = [.. lines],
        Entities = [.. entities.Select(entity => new ProbeDbEntity { Name = entity.Name, Lines = [.. entity.Lines] })],
    };

    private static HostInfo Converted(string factory, string? module)
    {
        var host = Host("catalog", []);
        host.Runtime!.Services = [new() { ServiceType = "Catalog.IStore", ServiceAssembly = "Catalog", Implementation = "factory", Factory = factory, Assembly = "Catalog", Lifetime = "Scoped", Module = module }];
        return host;
    }
}
