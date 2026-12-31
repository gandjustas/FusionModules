using FusionModules.Tool.Modularize;
using static FusionModules.Tool.Tests.Code;

namespace FusionModules.Tool.Tests;

/// <summary>What the report says when there is nothing to propose, and which variants it shows.</summary>
public class ModularizeReportTests
{
    private static (string File, string Source)[] Features() =>
    [
        ("Program.cs", "return;"),
        ("Orders/OrdersController.cs", "namespace App.Orders; public class OrdersController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => new OrderService().Run(); }"),
        ("Orders/OrderService.cs", "namespace App.Orders; public class OrderService { public string Run() => App.Core.Clock.Now() + new App.Core.Calendar().Day; }"),
        ("Billing/BillingController.cs", "namespace App.Billing; public class BillingController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => new Invoices().Run(); }"),
        ("Billing/Invoices.cs", "namespace App.Billing; public class Invoices { public string Run() => App.Core.Clock.Now() + new App.Core.Calendar().Day; }"),
        ("Core/Clock.cs", "namespace App.Core; public static class Clock { public static string Now() => \"now\"; }"),
        ("Core/Calendar.cs", "namespace App.Core; public class Calendar { public string Day => \"day\"; }"),
    ];

    private static Task<ModularizeDocument> ReportAsync(ConstructionOptions construction, string? variant = null, int shown = 6) =>
        Modularizer.RunAsync(Analyze([Program("App", [], Features())]), new ModularizeOptions { Construction = construction, NoHistory = true, Variant = variant, Variants = shown }, _ => { }, CancellationToken.None);

    private static string Markdown(ModularizeDocument document)
    {
        using var writer = new StringWriter();
        ModularizeWriter.Write(writer, document);
        return writer.ToString();
    }

    private static Analysis ThreeFeatures() => Analyze([Program("App", [], [.. Features(),
        ("Shipping/ShippingController.cs", "namespace App.Shipping; public class ShippingController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => new Parcels().Run(); }"),
        ("Shipping/Parcels.cs", "namespace App.Shipping; public class Parcels { public string Run() => new App.Billing.Invoices().Run(); }")])]);

    [Test]
    [Arguments(1)]
    [Arguments(2)]
    [Arguments(6)]
    public async Task HowManyVariantsTheMarkdownShows_LeavesTheChoiceAlone(int shown)
    {
        // MyWarehouse: the default chose merge-0, --variants 1 chose merge+overlap-1 and gave the steps for it.
        var analysis = ThreeFeatures();
        var all = await Modularizer.RunAsync(analysis, new ModularizeOptions { NoHistory = true, Variants = 100 }, _ => { }, CancellationToken.None);
        var some = await Modularizer.RunAsync(analysis, new ModularizeOptions { NoHistory = true, Variants = shown }, _ => { }, CancellationToken.None);

        await Assert.That(some.Chosen).IsEqualTo(all.Chosen);
        await Assert.That(some.Shown).Contains(some.Chosen!);
    }

    [Test]
    public async Task TheChoice_IsTheFirstMergeOfTheFront_BeforeAnOverlap()
    {
        // MyWarehouse: with room for one point the Markdown shows merge+overlap-1, and the steps were for it.
        (string, string, int, bool)[] variants = [("now-projects", "now", 1, true), ("merge+overlap-1", "merge+overlap", 2, true), ("merge-0", "merge", 3, true), ("merge-1", "merge", 2, false)];

        await Assert.That(Modularizer.Choose(variants)).IsEqualTo(2);
        await Assert.That(Modularizer.Choose([("now-projects", "now", 1, true), ("merge-0", "merge", 3, false)])).IsEqualTo(-1);
    }

    [Test]
    public async Task AVariantAskedFor_HasItsRowInTheTable_AndTheModulesDependOnByTheirShownNames()
    {
        // --variant of a variant not shown marked "←" and had no row; "depends on" mixed proposed names with function keys.
        var analysis = Analyze([Program("App", [], [.. Features(),
            ("Shipping/ShippingController.cs", "namespace App.Shipping; public class ShippingController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => new Parcels().Run(); }"),
            ("Shipping/Parcels.cs", "namespace App.Shipping; public class Parcels { public string Run() => new App.Billing.Invoices().Run(); }")])]);
        Task<ModularizeDocument> RunAsync(string? variant) => Modularizer.RunAsync(analysis, new ModularizeOptions { NoHistory = true, Variant = variant, Variants = 1 }, _ => { }, CancellationToken.None);
        var all = await RunAsync(null);
        var hidden = all.Variants.Select(v => v.Id).First(id => !all.Shown.Contains(id));
        var document = await RunAsync(hidden);

        await Assert.That(document.Shown).Contains(hidden);
        await Assert.That(Markdown(document)).Contains($"| {hidden}");
        var names = document.Variants.SelectMany(v => v.Modules).Select(m => m.Proposed).ToHashSet(StringComparer.Ordinal);
        await Assert.That(document.Variants.SelectMany(v => v.Modules).SelectMany(m => m.DependsOn.Keys).All(names.Contains)).IsTrue();
    }

    [Test]
    public async Task WhenEveryMergeIsOverTheCeiling_NothingIsProposed_AndTheReportSaysWhy()
    {
        // Each feature and the core both share hold 2 types, over a ceiling of 1: no variant past the code as it is is modular.
        var document = await ReportAsync(new ConstructionOptions { Ceiling = 1 });

        await Assert.That(document.Chosen).IsNull();
        await Assert.That(document.Steps).IsEmpty();
        await Assert.That(document.Notes.Single(n => n.StartsWith("nothing to propose", StringComparison.Ordinal)))
            .Contains("every merge variant has a module over the ceiling (1 types) — App/Billing/BillingController.cs (2 types), App/Orders/OrdersController.cs (2 types), [h] App (2 types);");
        // The summary said "Nothing stands out", and the reason was in the notes alone.
        var said = document.Summary!.Findings.Single(f => f.Kind == "proposal");
        await Assert.That(said.Text).IsEqualTo("Nothing to propose: every division measured, the code as it is too, has a module over the ceiling of 1 types.");
        await Assert.That(said.Evidence.Single()).StartsWith("nothing to propose past the code as it is: every merge variant");
    }

    [Test]
    public async Task WithinTheCeiling_TheFirstPointOfTheFrontIsChosen_AndTheCodeAsItIsIsAlwaysShown()
    {
        var document = await ReportAsync(new ConstructionOptions());

        // Cut along the folders, the one project is its folders: now-cut is now-folders' division, one row under the first's name.
        await Assert.That(document.Shown).IsEquivalentTo(["now-projects", "now-folders", "merge-0"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(document.Chosen).IsEqualTo("merge-0");
        await Assert.That(document.Variants.Single(v => v.Id == document.Chosen).OnFront).IsTrue();
        await Assert.That(document.Steps).IsNotEmpty();
    }

    [Test]
    public async Task WhenOnlyTheSharedCodeIsOverTheCeiling_TheReportSaysTheApplicationIsOneModule()
    {
        // VSA: [h] Application held most of the code and each feature a type or two; --ceiling and --group-by changed nothing of that.
        var analysis = Analyze([Program("App", [],
            ("Program.cs", "return;"),
            ("Orders/OrdersController.cs", "namespace App.Orders; public class OrdersController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => App.Core.Clock.Now() + new App.Core.Calendar().Day + new App.Core.Money().Sum; }"),
            ("Billing/BillingController.cs", "namespace App.Billing; public class BillingController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => App.Core.Clock.Now() + new App.Core.Calendar().Day + new App.Core.Money().Sum; }"),
            ("Core/Clock.cs", "namespace App.Core; public static class Clock { public static string Now() => \"now\"; }"),
            ("Core/Calendar.cs", "namespace App.Core; public class Calendar { public string Day => \"day\"; }"),
            ("Core/Money.cs", "namespace App.Core; public class Money { public string Sum => \"0\"; }"))]);

        var document = await Modularizer.RunAsync(analysis, new ModularizeOptions { Construction = new ConstructionOptions { Ceiling = 2 }, NoHistory = true }, _ => { }, CancellationToken.None);

        await Assert.That(document.Chosen).IsNull();
        await Assert.That(document.Notes.Single(n => n.StartsWith("nothing to propose", StringComparison.Ordinal)))
            .Contains("the features share 3 of").And.Contains("[h] App (3 types)").And.Contains("at this grouping the application is one module");
    }

    [Test]
    public async Task BeforePhaseOne_TheVariantsAreAPreview_WithoutAChoiceOrSteps()
    {
        // eShop: the steps of a variant built over services that convert and join make anew were a 134 KB report to throw away.
        static Project Service(string name) => Program(name, [], ("Program.cs", "return;"),
            ($"Orders/{name}OrdersController.cs", $"namespace {name}.Orders; public class {name}OrdersController : Microsoft.AspNetCore.Mvc.ControllerBase {{ public string Get() => \"o\"; }}"),
            ($"Billing/{name}BillingController.cs", $"namespace {name}.Billing; public class {name}BillingController : Microsoft.AspNetCore.Mvc.ControllerBase {{ public string Get() => \"b\"; }}"));
        var analysis = Analyze([Service("Basket"), Service("Ordering")]);

        var preview = await Modularizer.RunAsync(analysis, new ModularizeOptions { NoHistory = true }, _ => { }, CancellationToken.None);
        var merge = preview.Variants.First(v => v.Id.StartsWith("merge", StringComparison.Ordinal)).Id;
        var asked = await Modularizer.RunAsync(analysis, new ModularizeOptions { NoHistory = true, Variant = merge }, _ => { }, CancellationToken.None);

        await Assert.That(preview.Phase1.Kind).IsEqualTo("services");
        await Assert.That(preview.Variants).IsNotEmpty();
        await Assert.That(preview.Chosen).IsNull();
        await Assert.That(preview.Steps).IsEmpty();
        await Assert.That(preview.Notes).Contains(n => n.StartsWith("phase 1 comes first: the variants are a preview", StringComparison.Ordinal));

        // A preview with nothing in it says why, as a plan does: the finding had no evidence.
        var none = await Modularizer.RunAsync(analysis, new ModularizeOptions { NoHistory = true, Construction = new ConstructionOptions { Ceiling = 1 } }, _ => { }, CancellationToken.None);
        await Assert.That(none.Variants.Where(v => v.Family != "now" && v.OnFront)).IsEmpty();
        await Assert.That(none.Summary!.Findings.Single(f => f.Kind == "proposal").Evidence.Single()).StartsWith("nothing to propose past the code as it is: ");
        await Assert.That(asked.Chosen).IsEqualTo(merge);
        await Assert.That(asked.Notes).DoesNotContain(n => n.StartsWith("phase 1 comes first", StringComparison.Ordinal));
    }

    [Test]
    public async Task AModuleTheStepsHold_IsALibraryInTheTable()
    {
        // MyWarehouse: the table said horizontal-module for the data the steps keep a library others reference.
        var analysis = Analyze([
            Library("Data", [], ("Shop.cs", "namespace Data; public class Order { public int Id { get; set; } } public class ShopContext : Microsoft.EntityFrameworkCore.DbContext { public Microsoft.EntityFrameworkCore.DbSet<Order> Orders => Set<Order>(); }")),
            Program("App", ["Data"],
                ("Program.cs", "return;"),
                ("Orders/OrdersController.cs", "namespace App.Orders; public class OrdersController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => new OrderService().Run(); }"),
                ("Orders/OrderService.cs", "namespace App.Orders; public class OrderService { public string Run() => new Data.ShopContext().Orders.ToList().Count.ToString(); }"),
                ("Billing/BillingController.cs", "namespace App.Billing; public class BillingController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => new Invoices().Run(); }"),
                ("Billing/Invoices.cs", "namespace App.Billing; public class Invoices { public string Run() => new Data.ShopContext().Orders.Find(1)?.Id.ToString() ?? \"\"; }"))]);

        var document = await Modularizer.RunAsync(analysis, new ModularizeOptions { NoHistory = true }, _ => { }, CancellationToken.None);

        var data = document.Variants.Single(v => v.Id == document.Chosen).Modules.Single(m => m.Name == "[h] Data");
        await Assert.That(data.Kind).IsEqualTo("library");
        await Assert.That(document.Decisions).Contains(d => d.StartsWith("hold-[h] Data:", StringComparison.Ordinal));
    }

    [Test]
    public async Task TheVerificationEveryStepShares_IsSaidOnce()
    {
        var document = await ReportAsync(new ConstructionOptions());

        var markdown = Markdown(document);

        await Assert.That(document.Steps.Count).IsGreaterThan(1);
        await Assert.That(markdown.Split('\n').Count(l => l.StartsWith("Verify each step: `dotnet build", StringComparison.Ordinal))).IsEqualTo(1);
        await Assert.That(markdown.Split('\n').Count(l => l.StartsWith("- verify as above; then ", StringComparison.Ordinal))).IsEqualTo(document.Steps.Count);
        await Assert.That(markdown).DoesNotContain("- verify: `");
    }
}
