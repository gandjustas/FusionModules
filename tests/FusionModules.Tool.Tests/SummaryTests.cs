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

    /// <summary>booking-microservices: 47 unused references, and no line for any: each project has one, `BuildingBlocks\src\**\*.csproj`.</summary>
    [Test]
    public async Task AnUnusedReferenceOfAPattern_IsNotALineToRemove()
    {
        var document = Evaluation([
            Library("L1", [], ("A.cs", "namespace N1; public class A { public static int V() => 1; }")),
            Library("Core", [], ("Clock.cs", "namespace Core; public static class Clock { public static string Now() => \"now\"; }")),
            Library("Unused", [], ("U.cs", "namespace U; public class X { } public class Y { }")),
            App("L1", "Core", "Unused")]);
        document.Underused!.References.Single(r => r.Status == "unused").Pattern = @"..\Blocks\**\*.csproj";

        var summary = EvaluateSummary.Of(document);

        await Assert.That(summary.Findings[0].Do).EndsWith(@"They come from a pattern in App (..\Blocks\**\*.csproj): write the projects used in its place, by name.");
        await Assert.That(summary.FirstStep!.Text).StartsWith(@"in App, write the projects it uses by name in place of the pattern ..\Blocks\**\*.csproj");
    }

    [Test]
    public async Task ProjectsThatWereNotRead_AreTheFirstFinding_OfAPlanToo()
    {
        // eShop: 11 projects of 16 were not read, and modularize wrote the plan of the other five without a word of it.
        var analysis = Analyze([
            Library("L1", [], ("A.cs", "namespace N1; public class A { public static int V() => 1; }")),
            Library("Core", [], ("Clock.cs", "namespace Core; public static class Clock { public static string Now() => \"now\"; }")),
            App("L1", "Core")]);
        analysis.Notes.AddRange([
            "Not read — Basket.API: its compiler arguments could not be read: C:\\s\\Basket.API.csproj : error NU1301: 401.\nC:\\s\\Basket.API.csproj : error NU1301: second line",
            "Not read — Catalog.API: its compiler arguments could not be read: C:\\s\\Catalog.API.csproj : error NU1301: 401."]);

        var evaluation = Evaluate.Report(analysis, new EvaluateOptions());
        var plan = await Modularizer.RunAsync(analysis, new ModularizeOptions { NoHistory = true }, _ => { }, CancellationToken.None);

        foreach (var first in new[] { evaluation.Summary!.Findings[0], plan.Summary!.Findings[0] })
        {
            await Assert.That(first.Kind).IsEqualTo("not-read");
            await Assert.That(first.Text).IsEqualTo("2 projects could not be read: all that follows is of the others.");
            await Assert.That(first.Evidence).IsEquivalentTo(["Basket.API", "Catalog.API"]);
        }

        // A line each, the reason in it.
        await Assert.That(plan.Notes.Where(n => n.StartsWith("Not read", StringComparison.Ordinal)).Select(n => n.Contains('\n') || !n.Contains("NU1301", StringComparison.Ordinal))).IsEquivalentTo([false, false]);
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
    public async Task ASolutionWithModules_IsToldToKeepThem_AndNothingOfItsContracts()
    {
        // The package's own example: its one finding was that Shop.Contracts reaches the others, and its first step modularize.
        Project[] Modules(int count) => [.. Enumerable.Range(1, count).Select(i => ModuleCompositionTests.Module($"M{i}", ["Shop.Contracts"], ModuleCompositionTests.Endpoint($"M{i}", "Shop.Contracts.Clock.Now();")))];
        var small = Evaluation([
            Library("Shop.Contracts", [], ("Clock.cs", "namespace Shop.Contracts; public class Clock { public static string Now() => \"now\"; }")),
            .. Modules(2),
            Program("Host", ["M1", "M2"], ("Program.cs", "return;"))]);

        await Assert.That(small.Summary!.Findings.Select(f => f.Kind)).DoesNotContain("wide-radius");
        await Assert.That(small.Summary!.FirstStep!.Command).StartsWith("dotnet modules baseline create ");

        // A library the modules share is meant to be used by them all, however many.
        var large = Evaluation([
            Library("Shop.Contracts", [], ("Clock.cs", "namespace Shop.Contracts; public class Clock { public static string Now() => \"now\"; }")),
            .. Modules(8),
            Program("Host", [.. Enumerable.Range(1, 8).Select(i => $"M{i}")], ("Program.cs", "return;"))]);
        await Assert.That(large.Summary!.Findings.Select(f => f.Kind)).DoesNotContain("wide-radius");
    }

    [Test]
    public async Task ALibraryManyProjectsStandOn_IsAFinding_WhereThereAreNoModules()
    {
        var document = Evaluation([
            Library("Core", [], ("Clock.cs", "namespace Core; public class Clock { public static string Now() => \"now\"; }")),
            .. Enumerable.Range(1, 5).Select(i => Library($"L{i}", ["Core"], ($"A{i}.cs", $"namespace N{i}; public class A {{ public static string V() => Core.Clock.Now(); }}"))),
            Program("App", [.. Enumerable.Range(1, 5).Select(i => $"L{i}")], ("Program.cs", string.Join(' ', Enumerable.Range(1, 5).Select(i => $"N{i}.A.V();"))))]);

        await Assert.That(document.Summary!.Findings.Single(f => f.Kind == "wide-radius").Text).StartsWith("A change to Core reaches 6 of the 7 projects");
    }

    [Test]
    public async Task TheNextCommand_NamesTheInputFromTheCurrentFolder_AndKeepsTheProbe()
    {
        // evaluate Host/Host.csproj suggested "modularize Host.csproj" — not found, exit 4.
        var document = Evaluation([Library("L1", [], ("A.cs", "namespace N1; public class A { public static int V() => 1; }")), Program("App", ["L1"], ("Program.cs", "N1.A.V();"))]);
        document.Input = Path.Combine(Environment.CurrentDirectory, "Host", "Host.csproj");

        await Assert.That(EvaluateSummary.NextCommand("modularize", document)).IsEqualTo($"dotnet modules modularize {Path.Combine("Host", "Host.csproj")}");

        document.Input = Path.Combine(Environment.CurrentDirectory, "My Shop", "Shop.slnx");
        document.Inventory.Source = "probe";
        await Assert.That(EvaluateSummary.NextCommand("modularize", document)).IsEqualTo($"dotnet modules modularize \"{Path.Combine("My Shop", "Shop.slnx")}\" --probe");
    }

    [Test]
    [Arguments(4)]
    [Arguments(12)]
    public async Task TheUnusedReferences_AreAllOnTheConsole_TenAtMost(int count)
    {
        var names = Enumerable.Range(1, count).Select(i => $"L{i}").ToArray();
        var document = Evaluation([.. names.Select(name => Library(name, [], ("A.cs", $"namespace {name}; public class A;"))), Program("App", names, ("Program.cs", "return;"))]);
        using var console = new StringWriter();

        SummaryWriter.Console(console, document.Summary!);

        var text = console.ToString();
        await Assert.That(text).Contains($"{count} project references name no type");
        await Assert.That(text.Split("- App → L").Length - 1).IsEqualTo(Math.Min(count, 10));
        await Assert.That(text.Contains("The first ten are here", StringComparison.Ordinal)).IsEqualTo(count > 10);
    }

    [Test]
    public async Task ThatNoProjectsAreInACycle_IsSaid()
    {
        var two = Evaluation([Library("L1", [], ("A.cs", "namespace N1; public class A { public static int V() => 1; }")), Program("App", ["L1"], ("Program.cs", "N1.A.V();"))]);
        await Assert.That(two.Summary!.Size).EndsWith(" No cycles between the projects.");

        // One project has no other to be in a cycle with.
        await Assert.That(Evaluation([Program("App", [], ("Program.cs", "return;"))]).Summary!.Size).DoesNotContain("cycles");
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
