using FusionModules.Tool.Probe;
using static FusionModules.Tool.Tests.Code;
using static FusionModules.Tool.Tests.ModuleCompositionTests;

namespace FusionModules.Tool.Tests;

/// <summary>Who gives a service or an entity: the module that registers it or puts it in the model, wherever its class is.</summary>
public class ProvisionTests
{
    private const string Usings = "using Microsoft.Extensions.DependencyInjection; using Microsoft.Extensions.Hosting; using Microsoft.AspNetCore.Mvc; using Microsoft.AspNetCore.Builder; ";
    private const string Price = "public interface IPrice { int Amount(); } public sealed class Price : IPrice { public int Amount() => 23; }";
    private const string TakesPrice = "public class CatalogController(IPrice price) : Microsoft.AspNetCore.Mvc.ControllerBase { public int Get() => price.Amount(); }";

    /// <summary>A module whose ConfigureServices has these statements.</summary>
    private static Project Registers(string name, string[] references, string statements, params (string File, string Source)[] files) =>
        Library(name, references, [("Module.cs", Usings + $"[assembly: Microsoft.AspNetCore.Hosting.HostingStartup(typeof(Module))] class Module : FusionModules.ModuleBase {{ protected override void ConfigureServices(IHostApplicationBuilder builder) {{ {statements} }} }}"), .. files]);

    /// <summary>Common has what both modules use; Orders registers, Catalog takes.</summary>
    private static Project[] Shop(string orders, string catalog = TakesPrice, string common = Price, string catalogServices = "", string host = "return;") =>
    [
        Library("Common", [], ("Common.cs", Usings + common)),
        Registers("Orders", ["Common"], orders),
        Registers("Catalog", ["Common"], catalogServices, ("CatalogController.cs", Usings + catalog)),
        Program("Host", ["Orders", "Catalog", "Common"], ("Program.cs", Usings + host)),
    ];

    private static string Missing(Project[] projects, string of = "Catalog", params (string Host, ProbeOutput Runtime)[] runtimes) =>
        string.Join("; ", ModuleSets.Of(Analyze(projects, runtimes: runtimes), [of]).Set!.Missing.SelectMany(m => m.Reasons.Select(r => $"{string.Join(" or ", m.AnyOf)}: {r.Kind} {r.Name}")));

    [Test]
    [Arguments("builder.Services.AddSingleton<IPrice, Price>();")]
    [Arguments("builder.Services.AddSingleton<IPrice>(_ => new Price());")]
    [Arguments("builder.Services.AddScoped(typeof(IPrice), typeof(Price));")]
    [Arguments("builder.Services.Add(new ServiceDescriptor(typeof(IPrice), typeof(Price), 0));")]
    public async Task AClassOfASharedLibrary_IsGivenByTheModuleThatRegistersIt(string registration)
    {
        await Assert.That(Missing(Shop(registration))).IsEqualTo("Orders: service IPrice");
        await Assert.That(Missing(Shop(registration, catalogServices: registration))).IsEqualTo("");
        await Assert.That(Missing(Shop(registration), "Orders")).IsEqualTo("");
    }

    [Test]
    public async Task TheReason_SaysWhereItIsRegistered()
    {
        var writer = new StringWriter { NewLine = "\n" };
        ModuleSets.Write(writer, ModuleSets.Of(Analyze(Shop("builder.Services.AddSingleton<IPrice, Price>();")), ["Catalog"]));

        await Assert.That(writer.ToString()).Contains("  Orders\n    Catalog calls IPrice, and fails when it is resolved — Catalog/CatalogController.cs:1; registered in Orders/Module.cs:1\n");
    }

    [Test]
    public async Task WithoutARegistrationInTheSource_TheClassSaysIt_AsItDid()
    {
        await Assert.That(Missing(Shop(""))).IsEqualTo("");
        // Something registers what it finds: the class of the shared library may be there without Orders.
        await Assert.That(Missing(Shop("builder.Services.AddSingleton<IPrice>(_ => null!);", catalogServices: "builder.Services.Scan(_ => { });"))).IsEqualTo("");
        await Assert.That(Missing(Shop("builder.Services.AddSingleton<IPrice>(_ => null!);"))).IsEqualTo("Orders: service IPrice");
    }

    [Test]
    public async Task ARegistrationInALibrarysMethod_IsOfWhoCallsIt()
    {
        const string Common = Price + " public static class Pricing { public static void AddPricing(this IServiceCollection services) => services.AddSingleton<IPrice, Price>(); }";

        await Assert.That(Missing(Shop("builder.Services.AddPricing();", common: Common))).IsEqualTo("Orders: service IPrice");
        await Assert.That(Missing(Shop("builder.Services.AddPricing();", common: Common, catalogServices: "builder.Services.AddPricing();"))).IsEqualTo("");
        // The host's program is in every deployment.
        await Assert.That(Missing(Shop("", common: Common, host: "((IServiceCollection)null!).AddPricing();"))).IsEqualTo("");
    }

    [Test]
    public async Task ABaseModuleOfASharedLibrary_RegistersForWhoeverInheritsIt()
    {
        const string Common = Price + " public abstract class CommonModule : FusionModules.ModuleBase { protected override void ConfigureServices(IHostApplicationBuilder builder) => builder.Services.AddSingleton<IPrice, Price>(); }";

        // Orders calls the base's; Catalog may inherit it and call nothing: not known, and not said.
        await Assert.That(Missing(Shop("", common: Common))).IsEqualTo("");
    }

    [Test]
    public async Task AContractWithNoClassInTheSolution_AndAClassWithNoContract_AreServicesOnceRegistered()
    {
        await Assert.That(Missing(Shop("builder.Services.AddSingleton<IPrice>(_ => null!);", common: "public interface IPrice { int Amount(); }"))).IsEqualTo("Orders: service IPrice");

        const string Clock = "public class Clock { public int Now() => 1; }";
        const string Takes = "public class CatalogController(Clock clock) : ControllerBase { public int Get() => clock.Now(); }";
        await Assert.That(Missing(Shop("builder.Services.AddSingleton<Clock>();", Takes, Clock))).IsEqualTo("Orders: service Clock");
        await Assert.That(Missing(Shop("", Takes, Clock))).IsEqualTo("");
        // Used, and not asked of the container.
        await Assert.That(Missing(Shop("builder.Services.AddSingleton<Clock>();", "public class CatalogController : ControllerBase { public int Get() => new Clock().Now(); }", Clock))).IsEqualTo("");
    }

    [Test]
    [Arguments("public class CatalogController : ControllerBase { public void Get([FromServices] Clock clock) { } }")]
    [Arguments("public class CatalogController(IServiceProvider services) : ControllerBase { public int Get() => services.GetRequiredService<Clock>().Now(); }")]
    [Arguments("public static class Endpoints { public static void Map(WebApplication app) { app.MapGet(\"/\", (Clock clock) => clock.Now()); } }")]
    public async Task EveryWayToAskTheContainer_IsRead(string catalog)
    {
        await Assert.That(Missing(Shop("builder.Services.AddSingleton<Clock>();", catalog, "public class Clock { public int Now() => 1; }"))).IsEqualTo("Orders: service Clock");
    }

    [Test]
    public async Task WhatAClassOfASharedLibraryTakes_IsNeededByWhoRegistersIt()
    {
        const string Common = Price + " public interface IBasket { int Sum(); } public class Basket(IPrice price) : IBasket { public int Sum() => price.Amount(); }";
        const string Takes = "public class CatalogController(IBasket basket) : ControllerBase { public int Get() => basket.Sum(); }";

        await Assert.That(Missing(Shop("builder.Services.AddSingleton<IPrice, Price>();", Takes, Common, "builder.Services.AddSingleton<IBasket, Basket>();"))).IsEqualTo("Orders: service IPrice");
        await Assert.That(Missing(Shop("builder.Services.AddSingleton<IPrice, Price>();", Takes, Common, "builder.Services.AddSingleton<IBasket, Basket>(); builder.Services.AddSingleton<IPrice, Price>();"))).IsEqualTo("");
    }

    [Test]
    public async Task AnInventory_NamesTheModuleThatRegisters_WhereTheSourceDoesNot()
    {
        static (string, ProbeOutput) Host(string? module) => ("Host", new ProbeOutput { Services = [new ProbeService { ServiceType = "IPrice", Module = module }] });

        await Assert.That(Missing(Shop(""), "Catalog", Host("Orders"))).IsEqualTo("Orders: service IPrice");
        await Assert.That(Missing(Shop(""), "Catalog", Host(null))).IsEqualTo("");
    }

    private const string Ef = "using Microsoft.EntityFrameworkCore; ";
    private const string Queries = "public class CatalogController(Microsoft.EntityFrameworkCore.DbContext db) : ControllerBase { public void Get() { db.Set<Order>().ToList(); } }";

    private static string Configuration(string name, string body) => $"public class {name} : IEntityTypeConfiguration<Order> {{ public void Configure(EntityTypeBuilder<Order> b) {{ {body} }} }}";

    /// <summary>Order is in Common, with a configuration there; Orders and Catalog each have what they are given.</summary>
    private static Project[] Data(string common = "", string orders = "", string catalog = "") =>
    [
        Library("Common", [], ("Order.cs", Ef + "public class Order { } " + common)),
        Module("Orders", ["Common"], ("Model.cs", Ef + orders)),
        Module("Catalog", ["Common"], ("Model.cs", Ef + catalog), ("CatalogController.cs", Usings + Queries)),
        Program("Host", ["Orders", "Catalog"], ("Program.cs", "return;")),
    ];

    [Test]
    public async Task AConfigurationOfASharedLibrary_IsGivenByWhoAppliesIt()
    {
        var shared = Configuration("OrderConfiguration", "b.ToTable(\"orders\");");
        const string Applies = "public class OrdersModel { public void Build(ModelBuilder model) => model.ApplyConfiguration(new OrderConfiguration()); }";

        await Assert.That(Missing(Data(shared, Applies))).IsEqualTo("Orders: entity Order");
        await Assert.That(Missing(Data(shared, Applies, Applies))).IsEqualTo("");
        // An extension method of the library, called by Orders; and a context of the library, which every deployment has.
        await Assert.That(Missing(Data("public static class Model { public static void MapOrders(this ModelBuilder model) => model.Entity<Order>().ToTable(\"orders\"); }",
            "public class OrdersModel { public void Build(ModelBuilder model) => model.MapOrders(); }"))).IsEqualTo("Orders: entity Order");
        await Assert.That(Missing(Data(shared + " public class ShopContext : DbContext { protected override void OnModelCreating(ModelBuilder model) => model.ApplyConfigurationsFromAssembly(typeof(ShopContext).Assembly); }", Applies))).IsEqualTo("");
        // Abstract: it is applied only as what a module makes of it.
        await Assert.That(Missing(Data("public abstract class OrderBase : IEntityTypeConfiguration<Order> { public void Configure(EntityTypeBuilder<Order> b) { } }", "public class OrderConfiguration : OrderBase { }"))).IsEqualTo("Orders: entity Order");
    }

    [Test]
    public async Task WhatAddsToAnothersTable_DoesNotGiveIt()
    {
        var owner = Configuration("OrderConfiguration", "b.ToTable(\"orders\");");
        var adds = Configuration("OrderCustomer", "b.HasKey(\"Id\");");

        await Assert.That(Missing(Data(orders: owner, catalog: adds))).IsEqualTo("Orders: entity Order");
        await Assert.That(Missing(Data(orders: owner, catalog: owner))).IsEqualTo("");
        // Nobody says where it is: whoever configures it has it, under the name EF Core gives it.
        await Assert.That(Missing(Data(orders: adds, catalog: adds))).IsEqualTo("");
        // A context of Catalog's own has the table by its name.
        await Assert.That(Missing(Data(orders: owner, catalog: "public class CatalogContext : DbContext { protected override void OnModelCreating(ModelBuilder model) => model.Entity<Order>().HasKey(\"Id\"); }"))).IsEqualTo("");
    }
}
