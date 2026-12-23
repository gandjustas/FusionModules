using FusionModules.Tool.Modularize;
using static FusionModules.Tool.Tests.Code;

namespace FusionModules.Tool.Tests;

/// <summary>modularize on a solution that has its modules: they are what it starts from, and what it does not take apart.</summary>
public class ModulesModularizeTests
{
    private static async Task<ModularizeDocument> RunAsync(Project[] projects, string? variant = null) =>
        await Modularizer.RunAsync(Analyze(projects), new ModularizeOptions { NoHistory = true, Variant = variant }, _ => { }, CancellationToken.None);

    [Test]
    public async Task TheModulesAsTheyAre_MoveNothing_AndNothingIsProposed()
    {
        var document = await RunAsync(ModuleCompositionTests.Shop());

        var now = document.Variants.Single(v => v.Id == "now-modules");
        await Assert.That(now.Values["moved"]).IsEqualTo(0);
        await Assert.That(now.Modules.Where(m => m.Kind == "vertical").Select(m => m.Proposed)).IsEquivalentTo(["Catalog.Module", "Orders.Module"]);
        await Assert.That(now.Modules.Single(m => m.Proposed == "Orders.Module").MemberProjects!).IsEquivalentTo(["Orders.Module", "Legacy", "Orders.App", "Orders.Infra"]);
        await Assert.That(now.Modules.Single(m => m.Kind == "library").Home).IsEqualTo("Common");
        await Assert.That(document.Chosen).IsNull();
        await Assert.That(document.Steps).IsEmpty();
        await Assert.That(document.Notes).Contains("nothing to propose past the code as it is: the features make the modules the solution has (Catalog.Module, Orders.Module); the libraries they share stay as they are");
    }

    [Test]
    public async Task AProgramBesideTheHost_IsNamedAProgram_AndGetsNoStep()
    {
        var receiver = Program("Receiver", [], ("Program.cs", "return;"), ("HooksController.cs", "public class Hook { } public class HooksController : Microsoft.AspNetCore.Mvc.ControllerBase { public void Post() => new Hook(); }"));

        var document = await RunAsync([.. ModuleCompositionTests.Shop(), receiver]);

        await Assert.That(document.Summary!.Findings.Where(f => f.Kind == "phase1" && f.Text.Contains("services", StringComparison.Ordinal))).IsEmpty();
        var now = document.Variants.Single(v => v.Id == "now-modules");
        await Assert.That(now.Modules.Single(m => m.Proposed == "Receiver").Reasons!.Why).IsEqualTo("a program as it is, not a module: it has no ModuleBase");
        await Assert.That(now.Modules.Single(m => m.Proposed == "Orders.Module").Reasons!.Why).StartsWith("a module the solution has");
        await Assert.That(now.Modules.Single(m => m.Kind == "library").Reasons!.Why).EndsWith("a library 2 modules use");
        await Assert.That(document.Steps.SelectMany(s => s.Edits).Where(e => e.Project == "Receiver" && e.Do is "package" or "validate")).IsEmpty();
    }

    [Test]
    public async Task AModule_KeepsWhatOnlyAnothersEntriesReach_AndIsThereWithoutAnEntry()
    {
        // Pricing has no entry: Orders calls it through the contract, and its code was Orders' to take.
        Project[] projects =
        [
            Library("Contracts", [], ("IPricing.cs", "public interface IPricing { int Of(int id); }")),
            Library("Pricing.Rules", [], ("Rule.cs", "public class Rule { public int Apply(int id) => id; }")),
            ModuleCompositionTests.Module("Pricing", ["Contracts", "Pricing.Rules"], ("Local.cs", "public class LocalPricing : IPricing { public int Of(int id) => new Rule().Apply(id); }")),
            Library("Orders.App", ["Contracts"], ("Place.cs", "public class PlaceOrder(IPricing pricing) { public int Run() => pricing.Of(1); }")),
            ModuleCompositionTests.Module("Orders", ["Orders.App", "Contracts"], ModuleCompositionTests.Endpoint("Orders", "new PlaceOrder(null!).Run();")),
            Program("Host", ["Orders", "Pricing"], ("Program.cs", "return;")),
        ];

        var document = await RunAsync(projects);

        var now = document.Variants.Single(v => v.Id == "now-modules");
        await Assert.That(now.Modules.Where(m => m.Kind == "vertical").Select(m => $"{m.Proposed}: {m.Types}")).IsEquivalentTo(["Orders: 2", "Pricing: 2"]);
        await Assert.That(document.Variants.Where(v => v.Family != "now")).IsEmpty();
        await Assert.That(document.Steps).IsEmpty();
    }

    [Test]
    public async Task AModuleOfSeveralFeatures_MayBeTakenApart_AndItsLibrariesStayLibraries()
    {
        // Asked for by its id, the split makes one new module: the other feature keeps the module and its libraries, none becomes a module.
        const string Ef = "using Microsoft.EntityFrameworkCore; ";
        Project[] projects =
        [
            Library("Orders.Infra", [], ("Store.cs", Ef + "public class Order { } public class OrdersContext : DbContext { public DbSet<Order> Orders => Set<Order>(); }")),
            Library("Orders.App", ["Orders.Infra"], ("Place.cs", "public class PlaceOrder { public object Run() => new OrdersContext().Orders; } public class Discount { } public class Taxes { public Discount D() => new(); }")),
            ModuleCompositionTests.Module("Orders", ["Orders.App", "Orders.Infra"],
                ModuleCompositionTests.Endpoint("Orders", "new PlaceOrder().Run(); new Taxes().D();"),
                ("ReturnsController.cs", "public class Refund { } public class ReturnsController : Microsoft.AspNetCore.Mvc.ControllerBase { public void Get() { new Refund(); _ = new OrdersContext().Orders; } }")),
            ModuleCompositionTests.Module("Catalog", [], ("CatalogController.cs", "public class Items { } public class CatalogController : Microsoft.AspNetCore.Mvc.ControllerBase { public void Get() => new Items(); }")),
            Program("Host", ["Orders", "Catalog"], ("Program.cs", "return;")),
        ];

        var document = await RunAsync(projects, "merge-0");

        var split = document.Variants.Single(v => v.Id == "merge-0");
        var orders = split.Modules.Single(m => m.Home == "Orders");
        await Assert.That(orders.MemberProjects!).IsEquivalentTo(["Orders", "Orders.App"]);
        await Assert.That(split.Modules.Single(m => m.Home == "Orders.Infra").Kind).IsEqualTo("library");
        await Assert.That(split.Modules.Single(m => m.Home == "Catalog").MemberProjects).IsNull();
        await Assert.That(split.Values["moved"]).IsEqualTo(2);
        await Assert.That(document.Steps.Where(s => s.Kind == "module").Select(s => s.Edits.Count(e => e.Do == "module-class"))).IsEquivalentTo([1]);
        await Assert.That(document.Steps.Where(s => s.Kind == "library")).IsEmpty();
        await Assert.That(document.Steps.SelectMany(s => s.Edits).Where(e => e.Do == "move").Select(e => e.Project)).DoesNotContain("Orders.App");
    }
}
