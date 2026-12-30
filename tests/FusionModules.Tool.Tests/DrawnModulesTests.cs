using FusionModules.Tool.Modularize;
using static FusionModules.Tool.Tests.Code;
using static FusionModules.Tool.Tests.ModuleCompositionTests;

namespace FusionModules.Tool.Tests;

/// <summary>The modules a solution's projects draw before any of them has a ModuleBase, and the steps that say so in the code.</summary>
public class DrawnModulesTests
{
    private static readonly (string, string) Main = ("Program.cs", "return;");

    /// <summary>A modular monolith as most are laid out: a group of projects for each module, a kernel, and a program that puts them together.</summary>
    private static Project[] Monolith(params string[] modules)
    {
        // The project that is to be, or is, the module.
        Project Api(string name, string reference, string type) => modules.Contains(name)
            ? Module(name, [reference], Endpoint(name.Split('.')[1], $"new {type}().Run();"))
            : Library(name, [reference], Endpoint(name.Split('.')[1], $"new {type}().Run();"));
        return
        [
            Library("Shop.Shared.Infrastructure", [], ("Outbox.cs", "public class Clock { public int Now() => 1; } public class Outbox : Microsoft.Extensions.Hosting.BackgroundService { protected override System.Threading.Tasks.Task ExecuteAsync(System.Threading.CancellationToken token) => null!; }")),
            Library("Shop.Orders.Infrastructure", ["Shop.Shared.Infrastructure"], ("Store.cs", "public class Store { public int All() => new Clock().Now(); }")),
            Library("Shop.Orders.Application", ["Shop.Orders.Infrastructure"], ("Place.cs", "public class Place { public int Run() => new Store().All(); }")),
            Api("Shop.Orders.Api", "Shop.Orders.Application", "Place"),
            Library("Shop.Catalog.Core", ["Shop.Shared.Infrastructure"], ("Items.cs", "public class Items { public int Run() => new Clock().Now(); }")),
            Api("Shop.Catalog.Api", "Shop.Catalog.Core", "Items"),
            Program("Shop.Host", ["Shop.Orders.Api", "Shop.Catalog.Api", "Shop.Shared.Infrastructure"], Main),
        ];
    }

    private static List<string>? Drawn(params Project[] projects) => Analyze(projects).Drawn?.Modules;

    private static async Task<ModularizeDocument> RunAsync(Project[] projects, string? variant = null) =>
        await Modularizer.RunAsync(Analyze(projects), new ModularizeOptions { NoHistory = true, Variant = variant }, _ => { }, CancellationToken.None);

    private static (string, string) Handler(string name) => ($"{name}Worker.cs", $"public class {name}Worker : Microsoft.Extensions.Hosting.BackgroundService {{ protected override System.Threading.Tasks.Task ExecuteAsync(System.Threading.CancellationToken token) => null!; }}");

    [Test]
    public async Task AGroupOfProjects_IsAModule_AndItsRootIsTheOneNothingElseOfItReferences()
    {
        var drawn = Analyze(Monolith()).Drawn!;

        await Assert.That(drawn.Modules).IsEquivalentTo(["Shop.Catalog.Api", "Shop.Orders.Api"]);
        await Assert.That(drawn.ProjectsOf("Shop.Orders.Api")).IsEquivalentTo(["Shop.Orders.Api", "Shop.Orders.Application", "Shop.Orders.Infrastructure"]);
        // It has an entry of its own, the worker, and is what both use.
        await Assert.That(drawn.Projects["Shop.Shared.Infrastructure"].Role).IsEqualTo(ProjectRole.Shared);
    }

    [Test]
    public async Task TheVariant_MovesNothing_IsTheOneProposed_AndMakesEachRootAModule()
    {
        var document = await RunAsync(Monolith());

        await Assert.That(document.Chosen).IsEqualTo("project-modules");
        var variant = document.Variants.Single(v => v.Id == "project-modules");
        await Assert.That(variant.Values["moved"]).IsEqualTo(0);
        await Assert.That(variant.Values["contractWork"]).IsEqualTo(0);
        await Assert.That(variant.Modules.Where(m => m.Kind == "vertical").Select(m => m.Proposed)).IsEquivalentTo(["Shop.Catalog.Api", "Shop.Orders.Api"]);
        await Assert.That(variant.Modules.Single(m => m.Proposed == "Shop.Orders.Api").MemberProjects!).IsEquivalentTo(["Shop.Orders.Api", "Shop.Orders.Application", "Shop.Orders.Infrastructure"]);
        await Assert.That(document.Steps.Select(s => s.Kind)).IsEquivalentTo(["introduce", "module", "module"]);
        await Assert.That(document.Steps.SelectMany(s => s.Edits).Where(e => e.Do is "move" or "create-project" or "host-reference")).IsEmpty();
        var orders = document.Steps.Single(s => s.Id == "module-shop-orders-api");
        await Assert.That(orders.Edits.Select(e => e.Do)).Contains("module-class").And.Contains("activate").And.Contains("mvc");
        await Assert.That(orders.Edits.Single(e => e.Do == "internal").Items!).IsEquivalentTo(["OrdersController"]);
    }

    [Test]
    public async Task OnceTheStepsAreDone_TheSolutionReadsAsTheVariant_AndNothingIsLeft()
    {
        // One module done: the other is still to do. Both: it is now-modules, and the variant is gone.
        var half = await RunAsync(Monolith("Shop.Orders.Api"));
        await Assert.That(half.Chosen).IsEqualTo("project-modules");
        await Assert.That(half.Steps.Where(s => s.Kind == "module").Select(s => s.Id)).IsEquivalentTo(["module-shop-catalog-api"]);

        var analysis = Analyze(Monolith("Shop.Orders.Api", "Shop.Catalog.Api"));
        await Assert.That(analysis.Drawn).IsNull();
        await Assert.That(analysis.Composition!.ProjectsOf("Shop.Orders.Api")).IsEquivalentTo(Analyze(Monolith()).Drawn!.ProjectsOf("Shop.Orders.Api"));
        var done = await RunAsync(Monolith("Shop.Orders.Api", "Shop.Catalog.Api"));
        await Assert.That(done.Variants.Select(v => v.Id)).Contains("now-modules").And.DoesNotContain("project-modules");
    }

    private const string Hosting = "public interface IModule { string Name { get; } void Register(Microsoft.Extensions.DependencyInjection.IServiceCollection services); void Use(Microsoft.AspNetCore.Builder.WebApplication app); }";

    private static (string, string) Own(string name) =>
        ($"{name}Module.cs", $"public class {name}Module : IModule {{ public string Name => \"{name}\"; public void Register(Microsoft.Extensions.DependencyInjection.IServiceCollection services) {{ }} public void Use(Microsoft.AspNetCore.Builder.WebApplication app) {{ }} }}");

    private static (string, string) Registrations(string name) =>
        ($"{name}Registrations.cs", $"public static class {name}Registrations {{ public static Microsoft.Extensions.DependencyInjection.IServiceCollection Add{name}(this Microsoft.Extensions.DependencyInjection.IServiceCollection services) => services; }}");

    [Test]
    public async Task ASolutionsOwnModuleClass_GoesIntoTheModuleBase_OrItsLoaderRegistersItTwice()
    {
        var document = await RunAsync(
        [
            Library("Shop.Shared.Abstractions", [], ("IModule.cs", Hosting)),
            Library("Orders", ["Shop.Shared.Abstractions"], Endpoint("Orders"), Own("Orders")),
            Library("Files", ["Shop.Shared.Abstractions"], Endpoint("Files"), Own("Files")),
            Program("Host", ["Orders", "Files"], Main),
        ]);

        var own = document.Steps.Single(s => s.Id == "module-orders").Edits.Single(e => e.Do == "own-module");
        await Assert.That((own.File, own.To, own.Type)).IsEqualTo(("OrdersModule.cs", "Orders", "OrdersModule"));
        await Assert.That(own.Text!).Contains("IModule: the bodies of Register, Use go into");
    }

    [Test]
    public async Task WhatAProgramNamesOnlyForItsAssembly_IsNoContract_AndGoesFromTheProgram()
    {
        // starter-kit: a list of the module classes for the loader, one of handlers for a generator, and nothing else of either.
        Project[] projects =
        [
            Library("Shop.Shared.Abstractions", [], ("IModule.cs", Hosting)),
            Library("Orders", ["Shop.Shared.Abstractions"], Endpoint("Orders", "new PlaceOrder();"), Own("Orders"), ("PlaceOrder.cs", "public class PlaceOrder { }")),
            Library("Files", ["Shop.Shared.Abstractions"], Endpoint("Files"), Own("Files"), ("Limits.cs", "public class Limits { public static int Of() => 1; }")),
            Program("Host", ["Orders", "Files"], ("Program.cs", """
                System.Reflection.Assembly[] loaded = [typeof(OrdersModule).Assembly, typeof(FilesModule).Assembly];
                System.Type[] scanned = [typeof(PlaceOrder), typeof(Limits)];
                Limits.Of();
                """)),
        ];

        var document = await RunAsync(projects);

        var marker = document.Steps.Single(s => s.Id == "module-orders").Edits.Single(e => e.Do == "marker");
        await Assert.That(marker.Items!).IsEquivalentTo(["OrdersModule", "PlaceOrder"]);
        await Assert.That(marker.Lines!).IsEquivalentTo([1, 2]);
        // Limits is used beside: a contract, and the only one.
        await Assert.That(document.Steps.Where(s => s.Kind == "contracts").SelectMany(s => s.Edits).Where(e => e.Do == "move").Select(e => e.File!)).IsEquivalentTo(["Limits.cs"]);
    }

    [Test]
    public async Task ARegistrationTheProgramMakesItself_MovesIntoTheModule()
    {
        Project[] projects =
        [
            Library("Orders", [], Endpoint("Orders", "new Orders.Stock();"), ("Stock.cs", "namespace Orders { public class Stock { } }"), ("Limits.cs", "namespace Orders { public class Limits { public static int Of() => 1; } }")),
            Library("Files", [], Endpoint("Files")),
            Program("Host", ["Orders", "Files"], ("Program.cs", """
                using Microsoft.Extensions.DependencyInjection;
                IHostBuilder host = null!;
                host.ConfigureServices(services => { services.AddScoped<Orders.Stock>(); Orders.Limits.Of(); });
                public interface IHostBuilder { void ConfigureServices(System.Action<IServiceCollection> configure); }
                namespace Microsoft.Extensions.DependencyInjection { public static class Lifetimes { public static IServiceCollection AddScoped<T>(this IServiceCollection services) => services; } }
                """)),
        ];

        var document = await RunAsync(projects);

        var call = document.Steps.Single(s => s.Id == "module-orders").Edits.Single(e => e.Do == "registration");
        await Assert.That((call.Text, call.File, call.Lines![0])).IsEqualTo(("services.AddScoped<Orders.Stock>()", "Program.cs", 3));
        // ConfigureServices only says where: what is used in it besides is a use.
        await Assert.That(document.Steps.Single(s => s.Kind == "contracts").Edits.Where(e => e.Do == "move").Select(e => e.File!)).IsEquivalentTo(["Limits.cs"]);
    }

    [Test]
    public async Task ACallInAChain_IsNamedItself_OnItsOwnLine()
    {
        var document = await RunAsync(
        [
            Library("Orders", [], Endpoint("Orders"), Registrations("Orders")),
            Library("Files", [], Endpoint("Files"), Registrations("Files")),
            Program("Host", ["Orders", "Files"], ("Program.cs", """
                Microsoft.Extensions.DependencyInjection.IServiceCollection services = null!;
                services.AddOrders()
                    .AddFiles();
                """)),
        ]);

        StepEdit Call(string step) => document.Steps.Single(s => s.Id == step).Edits.Single(e => e.Do == "registration");
        await Assert.That((Call("module-orders").Text, Call("module-orders").Lines![0])).IsEqualTo(("services.AddOrders()", 2));
        await Assert.That((Call("module-files").Text, Call("module-files").Lines![0])).IsEqualTo(("services.AddFiles()", 3));
    }

    [Test]
    public async Task AProgramOnAGenericHost_LoadsNoModules_AndTheFirstStepSaysSo()
    {
        var document = await RunAsync([.. Monolith(), Program("Shop.Worker", ["Shop.Orders.Api", "Shop.Catalog.Api"], Main) with { Console = true }]);

        await Assert.That(document.Steps.Single(s => s.Kind == "introduce").Edits.Where(e => e.Do == "web-host").Select(e => e.Project!)).IsEquivalentTo(["Shop.Worker"]);
    }

    [Test]
    public async Task AServiceTakenOutOfTheMonolith_StaysBesideIt()
    {
        var document = await RunAsync([.. Monolith(), Program("Shop.Tickets.Service", ["Shop.Shared.Infrastructure"], Main, Endpoint("Tickets"))]);

        await Assert.That(document.Phase1.Kind).IsEqualTo("one-host-without-modules");
        await Assert.That(document.Chosen).IsEqualTo("project-modules");
        await Assert.That(document.Notes.Any(n => n.StartsWith("Shop.Tickets.Service: a program that loads no module, beside Shop.Host", StringComparison.Ordinal))).IsTrue();
        await Assert.That(document.Steps.SelectMany(s => s.Edits).Where(e => e.Project == "Shop.Tickets.Service")).IsEmpty();
    }

    [Test]
    public async Task TheLayersOfOneApplication_AreNotModules()
    {
        // Two layers with entries of their own over a third: Shop.Infrastructure has a worker, Shop.Presentation the controllers.
        await Assert.That(Drawn(
            Library("Shop.Application", [], ("Place.cs", "public class Place { }")),
            Library("Shop.Infrastructure", ["Shop.Application"], ("Worker.cs", "public class Worker : Microsoft.Extensions.Hosting.BackgroundService { protected override System.Threading.Tasks.Task ExecuteAsync(System.Threading.CancellationToken token) => null!; }")),
            Library("Shop.Presentation", ["Shop.Application"], Endpoint("Orders", "new Place();")),
            Program("Shop.Host", ["Shop.Infrastructure", "Shop.Presentation"], Main))).IsNull();
    }

    [Test]
    public async Task WhatServicesShare_IsNoModuleOfTheirs()
    {
        // eShop: the health checks of ServiceDefaults and the worker of EventBusRabbitMQ, behind services that hold their own endpoints.
        Project[] shared =
        [
            Library("ServiceDefaults", [], Endpoint("Health")),
            Library("EventBus", [], Handler("Bus")),
            Program("Orders.Service", ["ServiceDefaults", "EventBus"], Main, Endpoint("Orders")),
        ];

        // A service with one of the two; then both in every service, and the entries in the services.
        await Assert.That(Drawn([.. shared, Program("Identity.Service", ["ServiceDefaults"], Main, Endpoint("Identity"))])).IsNull();
        await Assert.That(Drawn([.. shared, Program("Catalog.Service", ["ServiceDefaults", "EventBus"], Main,
            Endpoint("Catalog"), Endpoint("Brands"), Endpoint("Types"), Endpoint("Pictures"), Endpoint("Prices"), Endpoint("Stock"))])).IsNull();
        // A worker that runs one module of an application does not take it from the application.
        await Assert.That(Drawn([.. shared, Program("Worker", ["EventBus"], Main)])).IsNotNull();
    }

    [Test]
    public async Task ServicesOfTheirOwn_AreNotTheModulesOfOneProgram()
    {
        await Assert.That(Drawn(
            Library("Orders.Features", [], Endpoint("Orders")),
            Program("Orders.Service", ["Orders.Features"], Main),
            Library("Catalog.Features", [], Endpoint("Catalog")),
            Program("Catalog.Service", ["Catalog.Features"], Main))).IsNull();
    }

    [Test]
    public async Task AModuleAnotherCalls_IsAModule_AndAMigratorOverAll_ChangesNothing()
    {
        // Billing reaches into Orders; the migrations' project references all three, and the program two: Files is there by the migrations alone.
        await Assert.That(Drawn(
            Library("Orders", [], Endpoint("Orders")),
            Library("Billing", ["Orders"], Endpoint("Billing")),
            Library("Files", [], Endpoint("Files")),
            Library("Host.Schema", ["Orders", "Billing", "Files"], ("Schema.cs", "public class Schema { }")),
            Program("Host", ["Orders", "Billing", "Host.Schema"], Main))!).IsEquivalentTo(["Billing", "Files", "Orders"]);
    }

    [Test]
    public async Task AModuleTheOthersKnowByItsEvents_IsNoKernel()
    {
        // Each handles the other's events, and requests come to neither: MyMeetings has its controllers in the program.
        await Assert.That(Drawn(
            Library("Orders.IntegrationEvents", [], ("Placed.cs", "public record Placed;")),
            Library("Billing.IntegrationEvents", [], ("Paid.cs", "public record Paid;")),
            Library("Orders.Infrastructure", ["Orders.IntegrationEvents", "Billing.IntegrationEvents"], Handler("Orders")),
            Library("Billing.Infrastructure", ["Billing.IntegrationEvents", "Orders.IntegrationEvents"], Handler("Billing")),
            Program("Host", ["Orders.Infrastructure", "Billing.Infrastructure"], Main, Endpoint("Orders")))!).IsEquivalentTo(["Billing.Infrastructure", "Orders.Infrastructure"]);
    }

    [Test]
    public async Task AModuleNoRequestComesTo_IsAModule_WhenTheOthersCallItByItsPublicProject()
    {
        // Carriers and Stocks have no endpoint: Shipments calls them, and the program registers them.
        static Project[] Called(string name, params string[] references) =>
        [
            Library($"Modules.{name}.PublicApi", [], ("Api.cs", $"public interface I{name}Api {{ int Run(); }}")),
            Library($"Modules.{name}.Infrastructure", [], ("Store.cs", $"public class {name}Store {{ public int All() => 1; }}")),
            Library($"Modules.{name}.Features", [$"Modules.{name}.PublicApi", $"Modules.{name}.Infrastructure", .. references], ("Api.cs", $"class {name}Api : I{name}Api {{ public int Run() => new {name}Store().All(); }}")),
        ];
        Project Shipments(params string[] calls) => Library("Modules.Shipments.Features", calls, Endpoint("Shipments"));
        Project Host(params string[] more) => Program("Host", ["Modules.Shipments.Features", "Modules.Carriers.Features", "Modules.Stocks.Features", .. more], Main);

        await Assert.That(Drawn([.. Called("Carriers"), .. Called("Stocks"), Shipments("Modules.Carriers.PublicApi", "Modules.Stocks.PublicApi"), Host()])!)
            .IsEquivalentTo(["Modules.Carriers.Features", "Modules.Shipments.Features", "Modules.Stocks.Features"]);

        // Referenced past its public project, it is a library of the one that calls it.
        await Assert.That(Drawn([.. Called("Carriers"), .. Called("Stocks"), Shipments("Modules.Carriers.PublicApi", "Modules.Stocks.Infrastructure"), Host()])!)
            .IsEquivalentTo(["Modules.Carriers.Features", "Modules.Shipments.Features"]);

        // Called by every other, it is what they share.
        await Assert.That(Drawn([.. Called("Stocks"), .. Called("Carriers", "Modules.Stocks.PublicApi"), Shipments("Modules.Carriers.PublicApi", "Modules.Stocks.PublicApi"), Host()])!)
            .IsEquivalentTo(["Modules.Carriers.Features", "Modules.Shipments.Features"]);
    }

    [Test]
    public async Task AFeatureOnlyOneModuleReferences_IsPartOfIt()
    {
        await Assert.That(Drawn(
            Library("Emails.Orders", [], Endpoint("OrderMails")),
            Library("Emails.Payments", [], Endpoint("PaymentMails")),
            Library("Emails", ["Emails.Orders", "Emails.Payments"], ("All.cs", "public class All { }"), Endpoint("Emails")),
            Library("Payments", [], Endpoint("Payments")),
            Program("Host", ["Emails", "Payments"], Main))!).IsEquivalentTo(["Emails", "Payments"]);
    }

    [Test]
    public async Task AProgramThatIsAModuleAlready_KeepsItsGroupsApart()
    {
        // After convert: the program has a ModuleBase, and the modules behind it have none.
        var drawn = Drawn(
            Library("Orders", [], Endpoint("Orders")),
            Library("Files", [], Endpoint("Files")),
            Program("Host", ["Orders", "Files"], ("Module.cs", ModuleCompositionTests.Attribute), Main));

        await Assert.That(drawn!).IsEquivalentTo(["Files", "Host", "Orders"]);
    }

    [Test]
    [Arguments("Shop.Orders.Application.Contracts", "Shop.Orders")]
    [Arguments("OrdersInfrastructure", "Orders")]
    [Arguments("Shop.Modules.Orders", "Shop.Modules.Orders")]
    [Arguments("Shop.Orders.API", "Shop.Orders")]
    [Arguments("Modules.Orders.PublicApi", "Modules.Orders")]
    [Arguments("Infrastructure", "")]
    [Arguments("Metadata", "Metadata")]
    // The review of 0.25: the first layer of the list that fits left OrdersWeb.
    [Arguments("OrdersWebApi", "Orders")]
    [Arguments("OrdersWebAPI", "Orders")]
    [Arguments("Shop.OrdersEntityFrameworkCore", "Shop.Orders")]
    public async Task AStem_IsTheNameLessTheLayers(string project, string stem) => await Assert.That(DrawnModules.StemOf(project)).IsEqualTo(stem);
}
