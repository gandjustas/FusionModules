using FusionModules.Tool.Modularize;
using static FusionModules.Tool.Tests.Code;

namespace FusionModules.Tool.Tests;

/// <summary>What the summary puts first, what it leaves out, and that every proposed module says why it is one.</summary>
public class SummaryTests
{
    private static Project App(params string[] references) => Program("App", references, ("Program.cs", "N1.A.V(); Core.Clock.Now(); Core.Clock.Now();"));

    [Test]
    public async Task AnUnusedReference_IsTheFirstFinding_AndTheFirstStep()
    {
        var document = Evaluation([
            Library("L1", [], ("A.cs", "namespace N1; public class A { public static int V() => 1; }")),
            Library("Core", [], ("Clock.cs", "namespace Core; public static class Clock { public static string Now() => \"now\"; }")),
            Library("Unused", [], ("U.cs", "namespace U; public class X { } public class Y { }")),
            App("L1", "Core", "Unused")]);

        var summary = document.Summary!;
        await Assert.That(summary.Findings[0].Kind).IsEqualTo("unused-reference");
        await Assert.That(summary.Findings[0].Evidence).Contains("App → Unused");
        await Assert.That(summary.Findings[0].Do).IsNotNull();
        await Assert.That(summary.FirstStep!.Text).Contains("Unused");
        await Assert.That(summary.Findings.Count).IsLessThanOrEqualTo(5);
        await Assert.That(Markdown(document)).Contains("## Summary");
        await Assert.That(Markdown(document).IndexOf("## Summary", StringComparison.Ordinal)).IsLessThan(Markdown(document).IndexOf("## Levels", StringComparison.Ordinal));
    }

    [Test]
    public async Task AReferenceUsedForItsStaticWiring_IsNotAThinReference()
    {
        // Core is there for one static class of four types: wiring, like UseX(); not a type to move into a contract.
        var document = Evaluation([
            Library("Core", [], ("Clock.cs", "namespace Core; public static class Clock { public static string Now() => \"now\"; } public class A { } public class B { } public class C { }")),
            Library("L1", [], ("A.cs", "namespace N1; public class A { public static int V() => 1; }")),
            App("L1", "Core")]);

        await Assert.That(document.Underused!.References.Single(r => r.To == "Core").Wiring == true).IsTrue();
        await Assert.That(document.Summary!.Findings.Any(f => f.Kind == "thin-reference" && f.Evidence.Any(e => e.Contains("Core", StringComparison.Ordinal)))).IsFalse();
    }

    [Test]
    public async Task ACleanSolution_SaysSo_AndSuggestsModularize()
    {
        var document = Evaluation([Library("L1", [], ("A.cs", "namespace N1; public class A { public static int V() => 1; }")), Program("App", ["L1"], ("Program.cs", "N1.A.V();"))]);

        await Assert.That(document.Summary!.Findings.Select(f => f.Kind)).DoesNotContain("unused-reference");
        await Assert.That(document.Summary!.FirstStep!.Command).Contains("modularize");
    }

    [Test]
    public async Task TheNextCommand_NamesTheInputFromTheCurrentFolder_AndKeepsNoInventory()
    {
        // A review of 0.12: evaluate Host/Host.csproj --no-inventory suggested "modularize Host.csproj" — not found, exit 4.
        var document = Evaluation([Library("L1", [], ("A.cs", "namespace N1; public class A { public static int V() => 1; }")), Program("App", ["L1"], ("Program.cs", "N1.A.V();"))]);
        document.Input = Path.Combine(Environment.CurrentDirectory, "Host", "Host.csproj");

        await Assert.That(EvaluateSummary.NextCommand("modularize", document)).IsEqualTo($"dotnet modules modularize {Path.Combine("Host", "Host.csproj")} --no-inventory");

        document.Input = Path.Combine(Environment.CurrentDirectory, "My Shop", "Shop.slnx");
        document.Inventory.Source = "probe";
        await Assert.That(EvaluateSummary.NextCommand("modularize", document)).IsEqualTo($"dotnet modules modularize \"{Path.Combine("My Shop", "Shop.slnx")}\"");
    }

    [Test]
    public async Task HostsWithoutTheInventory_AreFoundAndNotRun_NotProbed()
    {
        var document = Evaluation([Program("App", [], ("Program.cs", "return;"))]);
        document.Inventory.Hosts = [new HostState("app", "App", "ok", null)];

        await Assert.That(EvaluateSummary.Of(document).Size).Contains("1 host found and not run (no inventory: the source alone)").And.DoesNotContain("probed");

        document.Inventory.Source = "probe";
        await Assert.That(EvaluateSummary.Of(document).Size).Contains("1 host probed").And.DoesNotContain("no inventory");
    }

    private static (string File, string Source)[] Features() =>
    [
        ("Program.cs", "return;"),
        ("Orders/OrdersController.cs", "namespace App.Orders; public class OrdersController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => new OrderService().Run(); }"),
        ("Orders/OrderService.cs", "namespace App.Orders; public class OrderService { public string Run() => App.Core.Clock.Now() + new App.Core.Calendar().Day + new App.Billing.Invoices().Run(); }"),
        ("Billing/BillingController.cs", "namespace App.Billing; public class BillingController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => new Invoices().Run(); }"),
        ("Billing/Invoices.cs", "namespace App.Billing; public class Invoices { public string Run() => App.Core.Clock.Now() + new App.Core.Calendar().Day; }"),
        ("Core/Clock.cs", "namespace App.Core; public static class Clock { public static string Now() => \"now\"; }"),
        ("Core/Calendar.cs", "namespace App.Core; public class Calendar { public string Day => \"day\"; }"),
    ];

    [Test]
    public async Task EveryModuleOfTheChosenVariant_SaysWhy_WithItsEntriesAndWhatItDependsOn()
    {
        var document = await Modularizer.RunAsync(Analyze([Program("App", [], Features())]), new ModularizeOptions { NoHistory = true, Variant = "merge-0" }, _ => { }, CancellationToken.None);

        var chosen = document.Variants.Single(v => v.Id == document.Chosen);
        foreach (var module in chosen.Modules.Where(m => m.Kind != "host"))
        {
            await Assert.That(module.Reasons).IsNotNull().Because(module.Proposed);
            await Assert.That(module.Reasons!.Why).IsNotEmpty();
            await Assert.That(module.Reasons.Entries.Count).IsEqualTo(Math.Min(module.Entries, module.Reasons.Entries.Count));
        }

        // Every module a module depends on is a contract need, with the work it takes and the types.
        foreach (var module in chosen.Modules.Where(m => m.Reasons is not null))
        {
            await Assert.That(module.Reasons!.Contracts.Select(c => c.To).Order(StringComparer.Ordinal))
                .IsEquivalentTo(module.DependsOn.Keys.Order(StringComparer.Ordinal));
            foreach (var need in module.Reasons.Contracts)
            {
                await Assert.That(need.Work).IsIn(["extract", "invert", "reference"]);
                await Assert.That(need.Types).IsNotEmpty();
            }
        }

        await Assert.That(document.Summary!.Findings.Any(f => f.Kind == "proposal")).IsTrue();
        using var writer = new StringWriter();
        ModularizeWriter.Write(writer, document);
        await Assert.That(writer.ToString()).Contains("## Summary");
    }
}
