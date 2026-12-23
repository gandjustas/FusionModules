using static FusionModules.Tool.Tests.Code;

namespace FusionModules.Tool.Tests;

/// <summary>The modules read from the project references: a ModuleBase and the libraries no one else uses; and what a module needs that only another gives.</summary>
public class ModuleCompositionTests
{
    internal const string Attribute = "[assembly: Microsoft.AspNetCore.Hosting.HostingStartup(typeof(Module))] class Module : FusionModules.ModuleBase { }";

    internal static Project Module(string name, string[] references, params (string File, string Source)[] files) =>
        Library(name, references, [("Module.cs", Attribute), .. files]);

    internal static (string, string) Endpoint(string name, string body = "") =>
        ($"{name}Controller.cs", $"public class {name}Controller : Microsoft.AspNetCore.Mvc.ControllerBase {{ public void Get() {{ {body} }} }}");

    /// <summary>The solution of the review of 0.13: two verticals of several projects, one with a library only a library of it uses, and a kernel.</summary>
    internal static Project[] Shop(params string[] catalogApp) =>
    [
        Library("Common", [], ("Clock.cs", "public class Clock { public int Now() => 1; }")),
        Library("Legacy", [], ("Old.cs", "public class Old { public int Price() => 1; }")),
        Library("Orders.Infra", ["Common", "Legacy"], ("Store.cs", "public class OrderStore { public int All() => new Clock().Now() + new Old().Price(); }")),
        Library("Orders.App", ["Orders.Infra", "Common"], ("Place.cs", "public class PlaceOrder { public int Run() => new OrderStore().All(); }")),
        Module("Orders.Module", ["Orders.App", "Orders.Infra"], Endpoint("Orders", "new PlaceOrder().Run();")),
        Library("Catalog.App", ["Common", .. catalogApp], ("Items.cs", "public class Items { public int All() => new Clock().Now(); }")),
        Module("Catalog.Module", ["Catalog.App"], Endpoint("Catalog", "new Items().All();")),
        Program("Host", ["Orders.Module", "Catalog.Module"], ("Program.cs", "return;")),
    ];

    private static string Roles(ModuleComposition composition) =>
        string.Join("; ", composition.Projects.Values.Select(p => $"{p.Name}: {p.Role}{(p.UsedBy.Count > 0 ? $" of {string.Join(", ", p.UsedBy)}" : "")}"));

    [Test]
    public async Task AModule_IsItsModuleBaseAndTheLibrariesNoOneElseUses()
    {
        var composition = Analyze(Shop()).Composition!;

        await Assert.That(composition.Modules).IsEquivalentTo(["Catalog.Module", "Orders.Module"]);
        await Assert.That(composition.LibrariesOf("Orders.Module")).IsEquivalentTo(["Legacy", "Orders.App", "Orders.Infra"]);
        await Assert.That(composition.LibrariesOf("Catalog.Module")).IsEquivalentTo(["Catalog.App"]);
        await Assert.That(composition.Projects["Common"]).IsEqualTo(composition.Projects["Common"] with { Role = ProjectRole.Shared });
        await Assert.That(composition.Projects["Common"].UsedBy).IsEquivalentTo(["Catalog.Module", "Orders.Module"]);
        await Assert.That(composition.Projects["Host"].Role).IsEqualTo(ProjectRole.Host);
        await Assert.That(composition.References).IsEmpty();
    }

    [Test]
    public async Task AReferenceToAnothersLibrary_MakesIt_AndWhatIsBehindIt_Shared()
    {
        var composition = Analyze(Shop("Orders.Infra")).Composition!;

        await Assert.That(Roles(composition)).IsEqualTo(
            "Catalog.App: Library of Catalog.Module; Catalog.Module: Module; Common: Shared of Catalog.Module, Orders.Module; Host: Host; "
            + "Legacy: Shared of Catalog.Module, Orders.Module; Orders.App: Library of Orders.Module; Orders.Infra: Shared of Catalog.Module, Orders.Module; Orders.Module: Module");
        await Assert.That(composition.Through[("Catalog.Module", "Orders.Infra")]).IsEquivalentTo(["Catalog.App"]);
    }

    [Test]
    public async Task AModuleBehindAModule_IsNotItsLibrary_AndItsLibrariesAreItsOwn()
    {
        var composition = Analyze(
        [
            Library("Orders.Infra", [], ("Store.cs", "public class Store { }")),
            Module("Orders", ["Orders.Infra"]),
            Module("Billing", ["Orders"]),
            Program("Host", ["Orders", "Billing"], ("Program.cs", "return;")),
        ]).Composition!;

        await Assert.That(composition.LibrariesOf("Orders")).IsEquivalentTo(["Orders.Infra"]);
        await Assert.That(composition.LibrariesOf("Billing")).IsEmpty();
        await Assert.That(composition.References).IsEquivalentTo([("Billing", "Orders")]);
    }

    [Test]
    public async Task AHost_ThatReferencesALibraryPastTheModule_UsesIt_AndAMigratorOrAClientDoesNot()
    {
        var composition = Analyze(
        [
            Library("Contracts", [], ("Dto.cs", "public class Dto { }")),
            Library("Orders.Data", [], ("Store.cs", "public class Store { public void Migrate() { } }")),
            Library("Host.Parts", [], ("Part.cs", "public class Part { }")),
            Module("Orders", ["Contracts", "Orders.Data"]),
            Module("Catalog", []),
            Program("Host", ["Orders", "Catalog", "Contracts", "Host.Parts"], ("Program.cs", "return;")),
            Program("Migrator", ["Orders.Data"], ("Program.cs", "new Store().Migrate();")) with { Console = true },
            Program("Desktop", ["Orders.Data"], ("Program.cs", "return;")) with { Client = true },
        ]).Composition!;

        // samples/05-startup: the host reads what the module's startup work wrote, and the contract of it is not the module's alone.
        await Assert.That(Roles(composition)).IsEqualTo(
            "Catalog: Module; Contracts: Shared of Host, Orders; Desktop: Outside; Host: Host; Host.Parts: Host of Host; Migrator: Outside; Orders: Module; Orders.Data: Library of Orders");
    }

    [Test]
    public async Task OneModule_OrNone_IsNoComposition()
    {
        await Assert.That(Analyze([Module("Orders", []), Program("Host", ["Orders"], ("Program.cs", "return;"))]).Composition).IsNull();
        await Assert.That(Evaluation([Module("Orders", []), Program("Host", ["Orders"], ("Program.cs", "return;"))]).Modules).IsNull();
    }

    [Test]
    public async Task TheReport_CountsSharedLibrariesApart()
    {
        var modules = Evaluation(Shop()).Modules!;

        var orders = modules.Modules.Single(m => m.Name == "Orders.Module");
        await Assert.That(orders.Types).IsEqualTo(4);
        await Assert.That(orders.Uses).IsEmpty();
        await Assert.That(orders.Shared.Single().Library).IsEqualTo("Common");
        await Assert.That(orders.Shared.Single().Links).IsGreaterThan(0);
        await Assert.That(modules.Shared.Single().UsedBy).IsEquivalentTo(["Catalog.Module", "Orders.Module"]);
        await Assert.That(Markdown(Evaluation(Shop()))).Contains("| Orders.Module | 4 | Legacy, Orders.App, Orders.Infra | Common (");
    }

    [Test]
    public async Task AService_OnlyOtherModulesImplement_IsNeeded_WhicheverOfThemGivesIt()
    {
        var modules = Evaluation(
        [
            Library("Contracts", [], ("Contracts.cs", "public interface IPricing { int Of(int id); } public interface IClock { int Now(); } public interface IOwn { void Do(); } public class SystemClock : IClock { public int Now() => 1; }")),
            Module("Orders", ["Contracts"], ("OrdersController.cs", """
                public class OrdersController(IPricing pricing, IClock clock, IOwn own) : Microsoft.AspNetCore.Mvc.ControllerBase
                {
                    public int Get() { own.Do(); return pricing.Of(clock.Now()); }
                }
                public class Own : IOwn { public void Do() { } }
                """)),
            Module("Pricing", ["Contracts"], ("Local.cs", "public class LocalPricing : IPricing { public int Of(int id) => id; }")),
            Module("Pricing.Http", ["Contracts"], ("Remote.cs", "public class RemotePricing : IPricing { public int Of(int id) => id; } public class OtherOwn : IOwn { public void Do() { } }")),
            Program("Host", ["Orders", "Pricing", "Pricing.Http"], ("Program.cs", "return;")),
        ]).Modules!;

        // The clock is in the library both have, and IOwn in the module itself, whoever else implements it.
        var need = modules.Modules.Single(m => m.Name == "Orders").Requires.Single();
        await Assert.That((need.Kind, need.Name, need.Referenced, need.Registered)).IsEqualTo(("service", "IPricing", false, null));
        await Assert.That(need.ProvidedBy).IsEquivalentTo(["Pricing", "Pricing.Http"]);
        await Assert.That(need.Places).IsEquivalentTo(["Orders/OrdersController.cs:3"]);
        await Assert.That(modules.Modules.Single(m => m.Name == "Pricing").Provides.Single().RequiredBy).IsEquivalentTo(["Orders"]);
        await Assert.That(modules.Modules.Where(m => m.Name != "Orders").SelectMany(m => m.Requires)).IsEmpty();
    }

    [Test]
    public async Task AnEntity_OnlyAnotherModuleConfigures_IsNeeded_ThoughThisOneAddsToIt()
    {
        const string Ef = "using Microsoft.EntityFrameworkCore; ";
        var modules = Evaluation(
        [
            Library("Kernel", [], ("Country.cs", Ef + "public class Country { } public class CountryConfiguration : IEntityTypeConfiguration<Country> { public void Configure(EntityTypeBuilder<Country> b) { } }"), ("Stock.cs", "public class Stock { }")),
            Module("Orders", ["Kernel"], ("Order.cs", Ef + "public class Order { } public class OrderConfiguration : IEntityTypeConfiguration<Order> { public void Configure(EntityTypeBuilder<Order> b) { } }")),
            Module("Warehouse", ["Kernel"], ("Model.cs", Ef + "public class WarehouseContext : DbContext { protected override void OnModelCreating(ModelBuilder modelBuilder) { modelBuilder.Entity<Stock>(); } }")),
            Module("Billing", ["Orders", "Kernel"], ("BillingController.cs", Ef + """
                public class OrderKey : IEntityTypeConfiguration<Order> { public void Configure(EntityTypeBuilder<Order> b) { } }
                public class Invoice { }
                public class InvoiceConfiguration : IEntityTypeConfiguration<Invoice> { public void Configure(EntityTypeBuilder<Invoice> b) { } }
                public class BillingController(DbContext db) : Microsoft.AspNetCore.Mvc.ControllerBase
                {
                    public void Get()
                    {
                        db.Set<Order>().ToList();
                        db.Set<Country>().ToList();
                        db.Set<Invoice>().ToList();
                        db.Set<Stock>().ToList();
                    }
                }
                """)),
            Program("Host", ["Orders", "Billing", "Warehouse"], ("Program.cs", "return;")),
        ]).Modules!;

        // The order is of a module Billing references, which the host checks at startup; the stock is of one nothing names.
        var needs = modules.Modules.Single(m => m.Name == "Billing").Requires;
        await Assert.That(needs.Select(n => $"{n.Kind} {n.Name} of {string.Join(", ", n.ProvidedBy)}{(n.Referenced ? ", referenced" : "")} at {string.Join(", ", n.Places)}")).IsEquivalentTo(
        [
            "entity Order of Orders, referenced at Billing/BillingController.cs:8",
            "entity Stock of Warehouse at Billing/BillingController.cs:11",
        ]);
    }
}
