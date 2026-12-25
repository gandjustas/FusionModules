using static FusionModules.Tool.Tests.Code;
using static FusionModules.Tool.Tests.ModuleCompositionTests;

namespace FusionModules.Tool.Tests;

/// <summary>topology --modules: what a chosen set of modules lacks, and the smallest set each works in.</summary>
public class ModuleSetsTests
{
    private const string Contracts = "public interface IPricing { int Of(int id); } public interface IStock { int Left(int id); } public interface ITax { int On(int sum); }";

    /// <summary>Orders asks a price, which two modules give; one of those asks for the tax, and so a module more.</summary>
    private static Project[] Shop(string orders = "public class OrdersController(IPricing pricing) : Microsoft.AspNetCore.Mvc.ControllerBase { public int Get() => pricing.Of(1); }", string host = "return;") =>
    [
        Library("Contracts", [], ("Contracts.cs", Contracts)),
        Module("Orders", ["Contracts"], ("OrdersController.cs", orders)),
        Module("APricing", ["Contracts"], ("Pricing.cs", "public class TaxedPricing(ITax tax) : IPricing { public int Of(int id) => tax.On(id); }")),
        Module("BPricing", ["Contracts"], ("Pricing.cs", "public class PlainPricing : IPricing { public int Of(int id) => id; }")),
        Module("Tax", ["Contracts"], ("Tax.cs", "public class Tax : ITax { public int On(int sum) => sum; }")),
        Module("Stock", ["Contracts"], ("Stock.cs", "public class Stock : IStock { public int Left(int id) => id; }")),
        Program("Host", ["Orders", "APricing", "BPricing", "Tax", "Stock", "Contracts"], ("Program.cs", host)),
    ];

    private static ModuleSetsReport Sets(Project[] projects, params string[] chosen) => ModuleSets.Of(Analyze(projects), chosen);

    private static string Text(ModuleSetsReport report)
    {
        var writer = new StringWriter { NewLine = "\n" };
        ModuleSets.Write(writer, report);
        return writer.ToString();
    }

    private static string Each(ModuleSetsReport report) => string.Join("; ", report.Modules!.Select(m => $"{m.Module}: {string.Join("+", m.Set)}"));

    [Test]
    public async Task TheSmallestSet_TakesTheGiverThatNeedsNothingMore()
    {
        // By name APricing is first; it brings Tax with it, and BPricing nothing.
        await Assert.That(Each(Sets(Shop()))).IsEqualTo("APricing: APricing+Tax; BPricing: BPricing; Orders: BPricing+Orders; Stock: Stock; Tax: Tax");
    }

    [Test]
    public async Task AChosenSet_SaysWhatItLacks_WhoGivesIt_AndTheCompleteOne()
    {
        var report = Sets(Shop(), "orders", "Stock");

        await Assert.That(report.Lacks).IsTrue();
        var missing = report.Set!.Missing.Single();
        await Assert.That((missing.By, string.Join(" or ", missing.AnyOf))).IsEqualTo(("Orders", "APricing or BPricing"));
        await Assert.That((missing.Reasons.Single().Kind, missing.Reasons.Single().Name, missing.Reasons.Single().Fails)).IsEqualTo(("service", "IPricing", "resolve"));
        await Assert.That(report.Set.HostingStartupAssemblies).IsEqualTo("BPricing;Orders;Stock");
        await Assert.That(Text(report)).IsEqualTo("""
            Orders, Stock: 1 module missing.

              APricing or BPricing
                Orders calls IPricing, and fails when it is resolved — Orders/OrdersController.cs:1

            Complete: HOSTINGSTARTUPASSEMBLIES=BPricing;Orders;Stock
            BPricing is one choice; APricing would do too.

            """.ReplaceLineEndings("\n"));
    }

    [Test]
    public async Task WhatCompletesASet_NeedsItsOwn_AndASetWithAGiverKeepsIt()
    {
        var report = Sets(Shop(), "Orders", "APricing");

        await Assert.That(report.Set!.Missing.Select(m => $"{m.By}: {string.Join(" or ", m.AnyOf)}")).IsEquivalentTo(["APricing: Tax"]);
        await Assert.That(report.Set.Complete).IsEquivalentTo(["APricing", "Orders", "Tax"]);
        await Assert.That(Sets(Shop(), "Orders", "BPricing").Lacks).IsFalse();
        await Assert.That(Text(Sets(Shop(), "Orders", "BPricing"))).IsEqualTo("BPricing, Orders: nothing is missing that the code shows.\n");
    }

    [Test]
    public async Task AServiceOnlyAConstructorTakes_IsNeededToo()
    {
        // The first run of 0.21: "nothing is missing that the code shows", and the host did not start — it checks its services in Development.
        var taken = Sets(Shop("public class OrdersController(IStock stock) : Microsoft.AspNetCore.Mvc.ControllerBase { public int Get() => 1; private int Unused() => stock.Left(1); }"), "Orders");

        await Assert.That(taken.Set!.HostingStartupAssemblies).IsEqualTo("Orders;Stock");
        await Assert.That(Text(taken)).Contains("Orders takes IStock, and fails when it is resolved — Orders/OrdersController.cs:1");

        // One the code creates itself is given its arguments there: the container is not asked.
        var created = Sets(Shop("public class Shelf(IStock? stock) { public int Size => 1; } public class OrdersController : Microsoft.AspNetCore.Mvc.ControllerBase { public int Get() => new Shelf(null).Size; }"), "Orders");
        await Assert.That(created.Lacks).IsFalse();
    }

    [Test]
    [Arguments("public class OrdersController(IPricing? pricing = null) : Microsoft.AspNetCore.Mvc.ControllerBase { public int Get() => pricing?.Of(1) ?? 0; }", true)]
    [Arguments("public class OrdersController(System.Collections.Generic.IEnumerable<IPricing> all) : Microsoft.AspNetCore.Mvc.ControllerBase { public int Get() { foreach (var one in all) { return one.Of(1); } return 0; } }", true)]
    [Arguments("public class Services { public T? GetService<T>() => default; } public class OrdersController(Services services) : Microsoft.AspNetCore.Mvc.ControllerBase { public int Get() => services.GetService<IPricing>()?.Of(1) ?? 0; }", true)]
    // The container does not read the annotation of a constructor's parameter: it throws.
    [Arguments("public class OrdersController(IPricing? pricing) : Microsoft.AspNetCore.Mvc.ControllerBase { public int Get() => pricing?.Of(1) ?? 0; }", false)]
    // One way that needs it is enough.
    [Arguments("public class Other(IPricing pricing) { public int Do() => pricing.Of(2); } public class OrdersController(IPricing? pricing = null) : Microsoft.AspNetCore.Mvc.ControllerBase { public int Get() => pricing?.Of(1) ?? 0; }", false)]
    public async Task AServiceDoneWithout_IsNotMissing_AndIsSaid(string orders, bool optional)
    {
        var report = Sets(Shop(orders), "Orders");

        await Assert.That(report.Lacks).IsEqualTo(!optional);
        await Assert.That(report.Optional.Select(o => $"{o.By}: {string.Join(" or ", o.AnyOf)}")).IsEquivalentTo((string[])(optional ? ["Orders: APricing or BPricing"] : []));
    }

    [Test]
    public async Task AUseOfAnothersTypes_StopsTheStart_InTheModulesOwnProject_AndNotFromALibraryOfIt()
    {
        Project[] projects(string billing, string library) =>
        [
            Module("Orders", [], ("Order.cs", "public static class Order { public static int Total() => 1; }")),
            Library("Billing.App", ["Orders"], ("App.cs", $"public static class App {{ public static int Run() => {library}; }}")),
            Module("Billing", ["Orders", "Billing.App"], Endpoint("Billing", $"App.Run(); {billing}")),
            Program("Host", ["Orders", "Billing"], ("Program.cs", "return;")),
        ];

        // The compiler writes a reference to an assembly the code names, and the module reads its own at startup.
        var own = Sets(projects("Order.Total();", "1"), "Billing");
        await Assert.That(own.Set!.Missing.Single().Reasons.Select(r => (r.Kind, r.Fails))).IsEquivalentTo([("types", "startup")]);
        await Assert.That(Text(own)).Contains("  Orders\n    Billing does not start without it: it uses its types — Billing/BillingController.cs:1\n");

        await Assert.That(Sets(projects("", "Order.Total()"), "Billing").Lacks).IsFalse();
        await Assert.That(Sets(projects("", "1"), "Billing").Lacks).IsFalse();
    }

    [Test]
    public async Task AnEntity_WhoseModuleIsLeftOut_IsMissing()
    {
        const string Ef = "using Microsoft.EntityFrameworkCore; ";
        var report = Sets(
        [
            Library("Model", [], ("Stock.cs", "public class Stock { }")),
            Module("Warehouse", ["Model"], ("Config.cs", Ef + "public class StockConfiguration : IEntityTypeConfiguration<Stock> { public void Configure(EntityTypeBuilder<Stock> b) { } }")),
            Module("Billing", ["Model"], ("BillingController.cs", Ef + "public class BillingController(DbContext db) : Microsoft.AspNetCore.Mvc.ControllerBase { public void Get() { db.Set<Stock>().ToList(); } }")),
            Program("Host", ["Warehouse", "Billing"], ("Program.cs", "return;")),
        ], "Billing");

        var reason = report.Set!.Missing.Single().Reasons.Single();
        await Assert.That((reason.Kind, reason.Name, reason.Fails)).IsEqualTo(("entity", "Stock", "query"));
        await Assert.That(report.Set.HostingStartupAssemblies).IsEqualTo("Billing;Warehouse");
    }

    [Test]
    public async Task WhatTheHostsCodeTakes_IsSaid_AndTheSetIsNotAtFault()
    {
        var projects = Shop();
        projects[^1] = Program("Host", ["Orders", "APricing", "BPricing", "Tax", "Stock", "Contracts"], ("Program.cs", "return;"),
            ("HomeController.cs", "public class HomeController(IStock stock) : Microsoft.AspNetCore.Mvc.ControllerBase { public int Get() => stock.Left(1); }"));

        var report = Sets(projects, "Tax");

        await Assert.That(report.Lacks).IsFalse();
        await Assert.That(report.Hosts.Select(h => $"{h.By}: {string.Join(" or ", h.AnyOf)}")).IsEquivalentTo(["Host: Stock"]);
        await Assert.That(Text(report)).Contains("The host starts, but its own code fails where it takes these:\n  Stock: Host — IStock\n");
        await Assert.That(Sets(projects, "Stock").Hosts).IsEmpty();
    }

    [Test]
    public async Task AHostThatIsAModule_IsInEverySet_AndInNoList()
    {
        var report = Sets(
        [
            Library("Contracts", [], ("Contracts.cs", Contracts)),
            Module("Orders", ["Contracts"], ("OrdersController.cs", "public class OrdersController(IStock stock) : Microsoft.AspNetCore.Mvc.ControllerBase { public int Get() => stock.Left(1); }")),
            Module("Tax", ["Contracts"], ("Tax.cs", "public class Tax : ITax { public int On(int sum) => sum; }")),
            Program("Host", ["Orders", "Tax", "Contracts"], ("Module.cs", ModuleCompositionTests.Attribute), ("Program.cs", "return;"), ("Stock.cs", "public class Stock : IStock { public int Left(int id) => id; }")),
        ]);

        await Assert.That(Each(report)).IsEqualTo("Orders: Orders; Tax: Tax");
    }

    [Test]
    public async Task AnUnknownModule_OrASolutionOfOne_IsAnInputError()
    {
        await Assert.That(() => Sets(Shop(), "Ordres")).Throws<InventoryInputException>().WithMessageContaining("No module 'Ordres' here. The modules: APricing, BPricing, Orders, Stock, Tax.", StringComparison.Ordinal);
        await Assert.That(() => Sets([Module("Orders", []), Program("Host", ["Orders"], ("Program.cs", "return;"))])).Throws<InventoryInputException>().WithMessageContaining("Orders is the only one here", StringComparison.Ordinal);
    }

    [Test]
    public async Task TheCommandLine_TakesNamesAsADeploymentWritesThem_AndEvaluatesInput()
    {
        var options = CommandLine.Topology().Of(["Shop.slnx", "--modules", "Orders;Stock", "Tax,Billing", "--no-inventory", "-o", "t.json"]);
        await Assert.That(options.Modules!).IsEquivalentTo(["Orders", "Stock", "Tax", "Billing"]);
        await Assert.That((options.Analysis.Inventory.Path, options.Analysis.NoInventory, options.Output)).IsEqualTo(("Shop.slnx", true, "t.json"));

        var all = CommandLine.Topology().Of(["before.json", "--modules"]);
        await Assert.That(all.Modules!).IsEmpty();
        await Assert.That(all.Analysis.InventoryFile).IsEqualTo("before.json");
        await Assert.That(CommandLine.Topology().Of(["before.json"]).Modules).IsNull();

        await Assert.That(() => CommandLine.Topology().Of(["before.json", "--modules", "--pairs"])).Throws<Program.UsageException>();
        await Assert.That(() => CommandLine.Topology().Of(["before.json", "--modules", "--no-inventory"])).Throws<Program.UsageException>();
        await Assert.That(() => CommandLine.Topology().Of(["--modules", "--detail", "types"])).Throws<Program.UsageException>();
    }

    [Test]
    public async Task TheJson_IsADocumentOfItsOwn()
    {
        var json = System.Text.Json.Nodes.JsonNode.Parse(Sets(Shop(), "Orders").Serialize())!;

        await Assert.That(json["kind"]!.GetValue<string>()).IsEqualTo("module-sets");
        await Assert.That(json["inventory"]).IsNull();
        await Assert.That(json["modules"]).IsNull();
        await Assert.That(json["set"]!["hostingStartupAssemblies"]!.GetValue<string>()).IsEqualTo("BPricing;Orders");
        await Assert.That(json["set"]!["missing"]!.AsArray().Count).IsEqualTo(1);
    }
}
