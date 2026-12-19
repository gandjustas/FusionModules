using FusionModules.Tool.Modularize;
using static FusionModules.Tool.Tests.Code;

namespace FusionModules.Tool.Tests;

/// <summary>The axes of a variant, the front over them, and the history as a check (design.md, sections 5 and 6).</summary>
public class MeasuresTests
{
    private static (string File, string Source)[] Features(string ordersCalls = "") =>
    [
        ("Program.cs", "return;"),
        ("Orders/OrdersController.cs", $"namespace App.Orders; public class OrdersController : Microsoft.AspNetCore.Mvc.ControllerBase {{ public string Get() => new OrderService().Run(){ordersCalls}; }}"),
        ("Orders/OrderService.cs", "namespace App.Orders; public class OrderService { public string Run() => App.Core.Clock.Now() + new App.Core.Order().Id; }"),
        ("Billing/BillingController.cs", "namespace App.Billing; public class BillingController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => new Invoices().Run(); }"),
        ("Billing/Invoices.cs", "namespace App.Billing; public class Invoices { public string Run() => App.Core.Clock.Now() + new App.Core.Order().Id; }"),
        ("Core/Clock.cs", "namespace App.Core; public static class Clock { public static string Now() => \"now\"; }"),
        ("Core/Order.cs", "namespace App.Core; public class Order { public int Id { get; set; } }"),
        ("Core/OrderConfiguration.cs", "namespace App.Core; public class OrderConfiguration : Microsoft.EntityFrameworkCore.IEntityTypeConfiguration<Order> { public void Configure(Microsoft.EntityFrameworkCore.EntityTypeBuilder<Order> builder) { } }"),
    ];

    [Test]
    public async Task TwoVerticalsOverACore_AreWorkOfMovesOnly_AndShareTheirEntity()
    {
        var facts = Construction.Facts(Analyze([Program("App", [], Features())]), new ConstructionOptions());
        var variant = Construction.Merge(facts, "merge").First();

        var measures = Measures.Of(facts, variant);

        // The program is the host's: no module keeps it, so every type of a module moves to a new project.
        var vertical = variant.Modules.Select((m, i) => (m, i)).Where(x => x.m.Kind == "vertical").Select(x => measures.Modules[x.i]).ToList();
        await Assert.That(measures.Modules.Any(m => m.Home == "App")).IsFalse();
        await Assert.That(measures.Moved).IsEqualTo(facts.Tops.Count(variant.Of.ContainsKey));
        await Assert.That(measures.NewProjects).IsEqualTo(variant.Modules.Count(m => m.Kind != "host"));
        await Assert.That((measures.Extracted, measures.ToInvert, measures.InCycles)).IsEqualTo((0, 0, 0));
        await Assert.That(measures.VerticalShare).IsEqualTo(4.0 / facts.Tops.Count);
        await Assert.That(measures.PerEntryP95).IsEqualTo(2);
        await Assert.That(measures.SharedEntities.Select(e => facts.Graph[e].Name)).IsEquivalentTo(["App.Core.Order"]);
        await Assert.That((measures.AcrossPrograms, measures.OverCeiling)).IsEqualTo((0, 0));
    }

    [Test]
    public async Task ATypeTwoFunctionsReach_IsNoVerticals_AndNoContract()
    {
        // Orders calls Invoices too: both functions reach it, so it is horizontal, and no vertical names another.
        var facts = Construction.Facts(Analyze([Program("App", [], Features(" + new App.Billing.Invoices().Run()"))]), new ConstructionOptions());
        var variant = Construction.Merge(facts, "merge").First();

        var measures = Measures.Of(facts, variant);

        var invoices = facts.Tops.Single(t => facts.Graph[t].Name == "App.Billing.Invoices");
        await Assert.That(variant.Modules[variant.Of[invoices]].Kind).IsNotEqualTo("vertical");
        await Assert.That(variant.Modules.Count(m => m.Kind == "vertical")).IsEqualTo(2);
        await Assert.That(measures.Extracted).IsEqualTo(0);
    }

    [Test]
    public async Task AControllerNamingAnotherVerticalsController_IsAPairOfVerticals()
    {
        // A type that declares entries stays its function's: naming it from another vertical is contract work.
        var facts = Construction.Facts(Analyze([Program("App", [], Features(" + nameof(App.Billing.BillingController)"))]), new ConstructionOptions());
        var variant = Construction.Merge(facts, "merge").First();

        var measures = Measures.Of(facts, variant);

        await Assert.That(measures.Extracted).IsGreaterThanOrEqualTo(1);
        await Assert.That(measures.ContractWork).IsEqualTo(measures.Extracted + measures.ToInvert);
    }

    [Test]
    public async Task TwoVerticalsNamingEachOther_AreContractWork_NotACycle()
    {
        // Every merge variant had a cycle on every input: the contracts it prices were counted again as a risk.
        var facts = Construction.Facts(Analyze([Program("App", [], [.. Features(" + nameof(App.Billing.BillingController)").Where(f => f.File != "Billing/BillingController.cs"),
            ("Billing/BillingController.cs", "namespace App.Billing; public class BillingController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => new Invoices().Run() + nameof(App.Orders.OrdersController); }")])]),
            new ConstructionOptions());
        var variant = Construction.Merge(facts, "merge").First();

        var measures = Measures.Of(facts, variant);

        await Assert.That(measures.Extracted).IsGreaterThanOrEqualTo(2);
        await Assert.That(measures.InCycles).IsEqualTo(0);
    }

    [Test]
    public async Task TheFront_KeepsWhatNothingBeatsOnEveryAxis()
    {
        var rows = new[] { Row(0, 0, 0.5, 3, 0), Row(10, 0, 0.9, 2, 0), Row(12, 1, 0.8, 3, 1), Row(0, 0, 0.5, 3, 0) };

        Measures.MarkFront(rows);

        // The third is beaten by the second on every axis; equal rows do not beat each other.
        await Assert.That(rows.Select(r => r.OnFront)).IsEquivalentTo([true, true, false, true], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task ARowOverTheCeiling_IsNeverOnTheFront_AndBeatsNothing()
    {
        // Review D: the second is better than the first on every axis, but a module of it is over the ceiling.
        var rows = new[] { Row(10, 2, 0.5, 3, 1), Row(0, 0, 0.9, 1, 0, overCeiling: 1) };

        Measures.MarkFront(rows);

        await Assert.That(rows.Select(r => r.OnFront)).IsEquivalentTo([true, false], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task TheHistory_ComparesTheShareInOneModule_WithChance()
    {
        var history = new HistoryFacts();
        history.TypesOfFile["a.cs"] = [1];
        history.TypesOfFile["b.cs"] = [2];
        history.TypesOfFile["c.cs"] = [3];
        history.Kept.AddRange([["a.cs", "b.cs"], ["a.cs"], ["c.cs", "a.cs"], ["b.cs", "c.cs"]]);
        var variant = new Variant { Id = "v", Family = "now", How = "", Of = new() { [1] = 0, [2] = 0, [3] = 1 }, Modules = [new() { Name = "x" }, new() { Name = "y" }] };

        var share = History.Share(history, variant)!;

        await Assert.That(share.Commits).IsEqualTo(4);
        await Assert.That(share.SingleModule).IsEqualTo(0.5);
        // Two files of three at random in one module of two: C(2,2)/C(3,2) = 1/3; a single file always is.
        await Assert.That(Math.Round(share.Chance, 6)).IsEqualTo(Math.Round((1.0 + 3 * (1.0 / 3)) / 4, 6));
        await Assert.That(History.Choose(5, 2)).IsEqualTo(10);
    }

    [Test]
    public async Task WithoutARepositoryOrWithLittleHistory_NothingIsCompared()
    {
        using var fixture = new Fixture(("App/Program.cs", "return;"));
        var analysis = Analyze([Program("App", [], Features())]);
        analysis.Inventory.Root = fixture.Root;
        var facts = Construction.Facts(analysis, new ConstructionOptions());

        var none = await History.ReadAsync(facts, CancellationToken.None);
        await Assert.That(none.Note).Contains("not in a git repository");

        foreach (var arguments in new[] { new[] { "init", "-q" }, ["add", "-A"], ["-c", "user.name=t", "-c", "user.email=t@localhost", "commit", "-qm", "one"] })
        {
            await ProcessRunner.RunAsync("git", arguments, fixture.Root, TimeSpan.FromSeconds(30));
        }

        var little = await History.ReadAsync(facts, CancellationToken.None);
        await Assert.That(little.Note).Contains("too little history");
        await Assert.That(History.Share(little, Construction.Now(facts)[0])).IsNull();
    }

    [Test]
    public async Task WithoutGit_TheHistoryIsANote_NotAFailure()
    {
        // No git on PATH: the process did not start, and the exception stopped the whole run.
        var analysis = Analyze([Program("App", [], Features())]);
        using var fixture = new Fixture(("App/Program.cs", "return;"));
        analysis.Inventory.Root = fixture.Root;

        var history = await History.ReadAsync(Construction.Facts(analysis, new ConstructionOptions()), CancellationToken.None, git: "git-that-is-not-installed");
        await Assert.That(history.Note).IsEqualTo("git not found: no history to check against");
    }

    [Test]
    public async Task AProjectGivenAsTheInput_ReadsTheHistoryOfItsCode_NotOfItsFolder()
    {
        // The same code: 28 commits read from the solution, 2 from src/Api/Api.csproj — only those under src/Api were logged.
        using var fixture = new Fixture(("src/Api/Api.csproj", "<Project />"), ("README.md", "x"));
        (string, string)[] features = [.. Features().Select(f => f.File == "Program.cs" ? f : (fixture[$"src/Core/{f.File}"], f.Source))];
        foreach (var (file, source) in features.Where(f => f.Item1 != "Program.cs"))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllTextAsync(file, source);
        }

        async Task GitAsync(params string[] arguments) => await ProcessRunner.RunAsync("git", ["-c", "user.name=t", "-c", "user.email=t@localhost", .. arguments], fixture.Root, TimeSpan.FromSeconds(30));
        await GitAsync("init", "-q");
        for (var i = 0; i < History.Least + 1; i++)
        {
            await File.AppendAllTextAsync(fixture["src/Core/Orders/OrderService.cs"], $"\n// {i}");
            await GitAsync("add", "-A");
            await GitAsync("commit", "-qm", $"c{i}");
        }

        var analysis = Analyze([Program("App", [], features)]);
        analysis.Inventory.Root = fixture["src/Api"];
        var history = await History.ReadAsync(Construction.Facts(analysis, new ConstructionOptions()), CancellationToken.None);

        await Assert.That(history.Note).IsNull();
        await Assert.That(history.Counted).IsEqualTo(History.Least + 1);
    }

    [Test]
    public async Task ATypeInTheContractLibraryAModuleReferences_IsNotLeftToMove()
    {
        // After the steps' contracts step: the module's DTO is in App.Contracts, which the module references. The same library under
        // another name is a library like any, and the DTO is left to move into the module.
        int MovedWith(string library)
        {
            var projects = new[]
            {
                Library(library, [], ("OrderDto.cs", $"namespace {library}; public class OrderDto {{ public int Id {{ get; set; }} }}")),
                Library("Orders", [library],
                    ("Module.cs", "[assembly: Microsoft.AspNetCore.Hosting.HostingStartup(typeof(Orders.Module))] namespace Orders; internal sealed class Module : FusionModules.ModuleBase { }"),
                    ("OrdersController.cs", $"namespace Orders; public class OrdersController : Microsoft.AspNetCore.Mvc.ControllerBase {{ public int Get() => new {library}.OrderDto().Id; }}")),
                Program("App", ["Orders"], ("Program.cs", "return;")),
            };
            var facts = Construction.Facts(Analyze(projects), new ConstructionOptions());
            return Measures.Of(facts, Construction.Merge(facts, "merge").First()).Moved;
        }

        await Assert.That(MovedWith("App.Contracts")).IsEqualTo(MovedWith("App.Dtos") - 1);
    }

    private static VariantMeasures Row(int moved, int work, double share, double p95, int cycles, int overCeiling = 0) => new()
    {
        Modules = [], Moved = moved, Extracted = work, ToInvert = 0, VerticalShare = share, PerEntryP95 = p95, InCycles = cycles,
        NewProjects = 0, VerticalsWithoutTests = null, SharedEntities = [],
        AcrossPrograms = 0, OverCeiling = overCeiling, UnderFloor = 0,
    };
}
