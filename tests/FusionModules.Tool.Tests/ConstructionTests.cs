using FusionModules.Tool.Modularize;
using static FusionModules.Tool.Tests.Code;

namespace FusionModules.Tool.Tests;

/// <summary>The modules built from functions (design.md, section 4): each hard condition, and the three defects stage A found.</summary>
public class ConstructionTests
{
    private static readonly (string File, string Source)[] TwoFeatures =
    [
        ("Program.cs", "return;"),
        ("Orders/OrdersController.cs", "namespace App.Orders; public class OrdersController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => new OrderService().Run(); }"),
        ("Orders/OrderService.cs", "namespace App.Orders; public class OrderService { public string Run() => App.Core.Clock.Now(); }"),
        ("Billing/BillingController.cs", "namespace App.Billing; public class BillingController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => new Invoices().Run(); }"),
        ("Billing/Invoices.cs", "namespace App.Billing; public class Invoices { public string Run() => App.Core.Clock.Now(); }"),
        ("Core/Clock.cs", "namespace App.Core; public static class Clock { public static string Now() => \"now\"; }"),
    ];

    private static ConstructionFacts FactsOf(Project[] projects, ConstructionOptions? options = null) =>
        Construction.Facts(Analyze(projects), options ?? new ConstructionOptions());

    /// <summary>The counts of two groups are kept from merge to merge: each choice is the one that counting every type and every two of its groups anew comes to.</summary>
    [Test]
    [Arguments(1)]
    [Arguments(2)]
    [Arguments(3)]
    public async Task TheNextMerge_IsTheOneThatCountingAnewFinds(int seed)
    {
        var random = new Random(seed);
        var types = string.Join("\n", Enumerable.Range(0, 40).Select(t => $"public class T{t} {{ public int Run() => 1; }}"));
        var controllers = Enumerable.Range(0, 14).Select(c => ($"C{c}Controller.cs",
            $"public class C{c}Controller : Microsoft.AspNetCore.Mvc.ControllerBase {{ public int Get() => {string.Join(" + ", Enumerable.Range(0, random.Next(1, 7)).Select(_ => $"new T{random.Next(40)}().Run()"))}; }}"));
        var facts = FactsOf([Program("App", [], [("Types.cs", types), ("Program.cs", "return;"), .. controllers])], new ConstructionOptions { Ceiling = 25 });
        await Assert.That(facts.Functions.Count).IsGreaterThan(8);

        (int, int)? Anew(Merging merging, bool gainOnly, bool flooring)
        {
            var groups = Enumerable.Range(0, facts.Tops.Count).Select(t => merging.GroupsOf(t).ToList()).ToList();
            int Alone(int g) => groups.Count(of => of.Count == 1 && of[0] == g);
            return (from a in Enumerable.Range(0, facts.Functions.Count)
                    from b in Enumerable.Range(a + 1, facts.Functions.Count - a - 1)
                    let overlap = groups.Count(of => of.Contains(a) && of.Contains(b))
                    let gain = groups.Count(of => of.Count == 2 && of.Contains(a) && of.Contains(b))
                    let size = Alone(a) + Alone(b) + gain
                    where overlap > 0 && size <= facts.Ceiling && (!gainOnly || gain > 0) && !facts.Functions[a].Host && !facts.Functions[b].Host
                        && (!flooring || Math.Min(Alone(a), Alone(b)) < facts.Floor)
                    orderby flooring ? 0 : gain descending, overlap descending, size, a, b
                    select ((int, int)?)(a, b)).FirstOrDefault();
        }

        async Task<int> AllAsync(Merging merging, bool gainOnly, bool flooring)
        {
            var steps = 0;
            for (; merging.Best(gainOnly, flooring) is { } pair; steps++)
            {
                await Assert.That(((int, int)?)pair).IsEqualTo(Anew(merging, gainOnly, flooring));
                merging.Join(pair);
            }

            await Assert.That(Anew(merging, gainOnly, flooring)).IsNull();
            return steps;
        }

        var merged = new Merging(facts);
        var gaining = await AllAsync(merged, gainOnly: true, flooring: false);
        var apart = new Merging(merged);
        await Assert.That(gaining + await AllAsync(apart, gainOnly: false, flooring: false)).IsGreaterThan(2);
        // Going on from the copy left the first as it was.
        await AllAsync(merged, gainOnly: false, flooring: true);
    }

    private static Dictionary<string, List<string>> Layout(ConstructionFacts facts, Variant variant) =>
        variant.Modules.Select((module, m) => (module, m)).ToDictionary(
            x => $"{x.module.Name} ({x.module.Kind})",
            x => facts.Tops.Where(t => variant.Of.TryGetValue(t, out var of) && of == x.m).Select(t => facts.Graph[t].Name).Order(StringComparer.Ordinal).ToList(),
            StringComparer.Ordinal);

    [Test]
    public async Task AnEnumsMembers_AreReadAsTheEnumIsUsed_AVerticalsOwnStaysVertical()
    {
        // Review claim B9: enum members are constants (IsConst), so ConstantReads would turn vertical enums horizontal. An enum read
        // in one vertical stays in it; one another vertical reads is reached by that vertical's walk anyway — the reads add no pair.
        var facts = FactsOf([Program("App", [], [.. TwoFeatures.Where(f => f.File is not ("Orders/OrderService.cs" or "Billing/Invoices.cs")),
            ("Orders/OrderService.cs", "namespace App.Orders; public enum OrderStatus { New, Paid } public class OrderService { public string Run() => App.Core.Clock.Now() + OrderStatus.Paid; }"),
            ("Billing/Invoices.cs", "namespace App.Billing; public class Invoices { public string Run() => App.Core.Clock.Now(); }")])]);
        var layout = Layout(facts, Construction.Merge(facts, "merge").First());
        await Assert.That(layout["App/Orders/OrdersController.cs (vertical)"]).Contains("App.Orders.OrderStatus");

        var shared = FactsOf([Program("App", [], [.. TwoFeatures.Where(f => f.File is not ("Orders/OrderService.cs" or "Billing/Invoices.cs")),
            ("Orders/OrderService.cs", "namespace App.Orders; public enum OrderStatus { New, Paid } public class OrderService { public string Run() => App.Core.Clock.Now() + OrderStatus.Paid; }"),
            ("Billing/Invoices.cs", "namespace App.Billing; public class Invoices { public string Run() => App.Core.Clock.Now() + App.Orders.OrderStatus.Paid; }")])]);
        var status = shared.Graph.Node("App.Orders.OrderStatus");
        await Assert.That(shared.Entries.Where(e => shared.Graph[e.Node].Name.StartsWith("App.Billing", StringComparison.Ordinal)).Any(e => e.Tops.Contains(status))).IsTrue();
    }

    [Test]
    public async Task ATypeThatMoves_NamesWhatItsMembersNoEntryReachesName()
    {
        // One method of the type is reached, another (an EF interceptor calls it) names a feature: the type moves whole, and the report
        // said that its module names nothing.
        var facts = FactsOf([Program("App", [], [.. TwoFeatures.Where(f => f.File != "Core/Clock.cs"),
            ("Core/Clock.cs", "namespace App.Core; public static class Clock { public static string Now() => \"now\"; public static string Describe() => new App.Billing.Invoices().Run(); }")])]);
        var (clock, invoices) = (facts.Graph.Node("App.Core.Clock"), facts.Graph.Node("App.Billing.Invoices"));
        await Assert.That(facts.Pairs).Contains((clock, invoices));

        var folders = Construction.Now(facts).Single(v => v.Id == "now-folders");
        var measures = Measures.Of(facts, folders);
        await Assert.That(measures.Modules[folders.Of[clock]].DependsOn.Keys).Contains(folders.Of[invoices]);

        // Who a type serves is still the entries' to say: Clock is shared, and Invoices Billing's.
        await Assert.That(facts.FunctionsOf[invoices].Count).IsEqualTo(1);
    }

    [Test]
    public async Task CodeThatPutsTheApplicationTogether_NamesNoFeature()
    {
        // Main, a Startup and the registration methods, those of a type parameter and of C# 14's extension blocks too (BookWorm), name
        // every feature, and their calls go to the modules' classes.
        const string Registers = "services = null; _ = new App.Billing.Invoices();";
        var facts = FactsOf([Program("App", [], [.. TwoFeatures.Where(f => f.File is not ("Program.cs" or "Core/Clock.cs")),
            ("Program.cs", "public class Program { public static void Main() { _ = new App.Billing.Invoices(); } public static string Version() => \"1\"; }"),
            ("Startup.cs", $"namespace App; public class Startup {{ public void ConfigureServices(Microsoft.Extensions.DependencyInjection.IServiceCollection services) {{ {Registers} }} public static string Name() => Program.Version(); }}"),
            ("Core/Clock.cs", $"namespace App.Core; public static class Clock {{ public static string Now() => App.Startup.Name(); public static void AddClock(Microsoft.Extensions.DependencyInjection.IServiceCollection services) {{ {Registers} }} "
                + $"public static void MapClock<TApp>(TApp services) where TApp : class, Microsoft.AspNetCore.Routing.IEndpointRouteBuilder {{ {Registers} }} "
                + $"public static void AddParts(Microsoft.Extensions.DependencyInjection.IMvcBuilder services) {{ {Registers} }} "
                + $"public static void Build(Microsoft.AspNetCore.Builder.WebApplicationBuilder services) {{ {Registers} }} "
                + $"extension(Microsoft.Extensions.DependencyInjection.IServiceCollection services) {{ public void AddClocks() {{ {Registers} }} }} "
                + $"extension<TApp>(TApp services) where TApp : class, Microsoft.AspNetCore.Routing.IEndpointRouteBuilder {{ public void MapClocks() {{ {Registers} }} }} }}")])]);
        var invoices = facts.Graph.Node("App.Billing.Invoices");

        await Assert.That(facts.Pairs.Where(p => p.To == invoices).Select(p => facts.Graph[p.From].Name)).IsEquivalentTo(["App.Billing.BillingController"]);
        await Assert.That(facts.Tops.Select(t => facts.Graph[t].Name)).Contains("App.Startup");
        await Assert.That(facts.Tops.Select(t => facts.Graph[t].Name)).Contains("Program");
    }

    /// <summary>The framework's builders of a tag and of a query string: whatever ended in Builder was taken for the application's.</summary>
    [Test]
    [Arguments("Microsoft.AspNetCore.Mvc.Rendering.TagBuilder")]
    [Arguments("Microsoft.AspNetCore.Http.Extensions.QueryBuilder")]
    public async Task ABuilderOfSomethingElse_IsGivenToCodeLikeAnyOther(string builder)
    {
        var facts = FactsOf([Program("App", [], [.. TwoFeatures.Where(f => f.File is not "Core/Clock.cs"),
            ("Core/Clock.cs", $"namespace App.Core; public static class Clock {{ public static string Now() => \"now\"; public static void Write({builder} to) {{ _ = new App.Billing.Invoices(); }} }}")])]);

        await Assert.That(facts.Pairs).Contains((facts.Graph.Node("App.Core.Clock"), facts.Graph.Node("App.Billing.Invoices")));
    }

    [Test]
    public async Task TwoFeaturesAndACommonCore_AreTwoVerticalsAndALibrary()
    {
        var facts = FactsOf([Program("App", [], TwoFeatures)]);

        var variants = Construction.Merge(facts, "merge").ToList();

        // Clock is all the two share: a merge would gain it, but the merged module would hold five of five types, over the ceiling.
        await Assert.That(variants.Select(v => v.Id)).IsEquivalentTo(["merge-0"]);
        var layout = Layout(facts, variants[0]);
        await Assert.That(layout["App/Orders/OrdersController.cs (vertical)"]).IsEquivalentTo(["App.Orders.OrderService", "App.Orders.OrdersController"]);
        await Assert.That(layout["App/Billing/BillingController.cs (vertical)"]).IsEquivalentTo(["App.Billing.BillingController", "App.Billing.Invoices"]);
        await Assert.That(layout["[h] App (library)"]).IsEquivalentTo(["App.Core.Clock"]);
    }

    [Test]
    public async Task UnderAHigherCeiling_TheTwoMerge_AndEachStepIsAVariant()
    {
        var facts = FactsOf([Program("App", [], TwoFeatures)], new ConstructionOptions { Ceiling = 10 });

        var variants = Construction.Merge(facts, "merge").ToList();

        await Assert.That(variants.Select(v => v.Id)).IsEquivalentTo(["merge-0", "merge-1"]);
        var merged = variants[1];
        await Assert.That(merged.Modules.Single().Kind).IsEqualTo("vertical");
        await Assert.That(merged.Modules.Single().Name).EndsWith("(+1)");
        await Assert.That(merged.Of.Count).IsEqualTo(5);
    }

    [Test]
    public async Task GroupsOfTwoPrograms_NeverMerge()
    {
        var shared = Library("Shared", [], ("Clock.cs", "namespace Shared; public static class Clock { public static string Now() => \"now\"; }"));
        var a = Program("A", ["Shared"], ("Program.cs", "return;"), ("OrdersController.cs", "public class OrdersController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => Shared.Clock.Now(); }"));
        var b = Program("B", ["Shared"], ("Program.cs", "return;"), ("BillingController.cs", "public class BillingController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => Shared.Clock.Now(); }"));
        var facts = FactsOf([shared, a, b], new ConstructionOptions { Ceiling = 100 });

        var variants = Construction.Merges(facts).ToList();

        // Nothing merges, by any family: merge-0, and merge+floor's one variant, which is the same.
        await Assert.That(variants.Select(v => v.Id)).IsEquivalentTo(["merge-0", "merge+floor-0"]);
        await Assert.That(facts.ProgramOf.GetValueOrDefault("Shared")).IsNull();
        await Assert.That(variants[0].Modules.Count(m => m.Kind == "vertical")).IsEqualTo(2);
    }

    [Test]
    public async Task ACrossCuttingEntry_IsTheHosts_AndNeverMerges()
    {
        var facts = FactsOf([Program("App", [], [.. TwoFeatures, ("Timing.cs", """
            namespace App;
            public class Timing
            {
                private readonly Microsoft.AspNetCore.Http.RequestDelegate next;
                public Timing(Microsoft.AspNetCore.Http.RequestDelegate next) => this.next = next;
                public Task InvokeAsync(Microsoft.AspNetCore.Http.HttpContext context) { App.Core.Clock.Now(); return next(context); }
            }
            """)])], new ConstructionOptions { Ceiling = 100 });

        var last = Construction.Merges(facts).Last(v => v.Family != "merge+floor");

        var host = facts.Functions.Single(f => f.Host);
        await Assert.That(host.Key).IsEqualTo("[host] App");
        var layout = Layout(facts, last);
        await Assert.That(layout["[host] App (host)"]).IsEquivalentTo(["App.Timing"]);
        await Assert.That(last.Modules.Count(m => m.Kind == "vertical")).IsEqualTo(1);
    }

    [Test]
    public async Task AControllerAnotherCalls_StaysWithItsOwnModels()
    {
        // eShop's Identity Quickstart: ExternalController calls into AccountController, which went horizontal in stage A.
        var facts = FactsOf([Program("App", [], ("Program.cs", "return;"),
            ("AccountController.cs", "namespace App; public class AccountController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Login() => new LoginModel().Name; public static string Options() => \"o\"; }"),
            ("LoginModel.cs", "namespace App; public class LoginModel { public string Name => \"n\"; }"),
            ("ExternalController.cs", "namespace App; public class ExternalController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Callback() => AccountController.Options() + new Provider().Name; }"),
            ("Provider.cs", "namespace App; public class Provider { public string Name => \"p\"; }"))]);

        var layout = Layout(facts, Construction.Merge(facts, "merge").First());

        await Assert.That(layout["App/AccountController.cs (vertical)"]).IsEquivalentTo(["App.AccountController", "App.LoginModel"]);
        await Assert.That(layout["App/ExternalController.cs (vertical)"]).IsEquivalentTo(["App.ExternalController", "App.Provider"]);
    }

    [Test]
    public async Task AClientProgram_SeedsNothing()
    {
        var phone = Program("Phone", [], ("Program.cs", "return;"),
            ("CatalogController.cs", "public class CatalogController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => new Animation().Name; }"),
            ("Animation.cs", "public class Animation { public string Name => \"a\"; }")) with { Client = true };
        var facts = FactsOf([Program("App", [], TwoFeatures), phone]);

        var variant = Construction.Merge(facts, "merge").First();

        // Its controller, and its Main: a client is entered at Main.
        await Assert.That(facts.ClientEntries).IsEqualTo(2);
        await Assert.That(facts.Clients).Contains("Phone");
        await Assert.That(facts.Functions.Any(f => f.Key.StartsWith("Phone/", StringComparison.Ordinal))).IsFalse();
        await Assert.That(variant.Of.Keys.Any(t => facts.Graph[t].Project == "Phone")).IsFalse();
    }

    [Test]
    public async Task AFunctionThatReachesOnlyItsOwnFile_IsTheHosts()
    {
        // fitnet's redirect to the documentation, VerticalSliceArchitecture's ErrorController: a vertical of one type in stage A.
        var facts = FactsOf([Program("App", [], [.. TwoFeatures,
            ("ErrorController.cs", "namespace App; public class ErrorController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Error() => \"error\"; }")])]);

        var variant = Construction.Merge(facts, "merge").First();

        await Assert.That(facts.ServiceFunctions).IsEquivalentTo(["App/ErrorController.cs"]);
        await Assert.That(Layout(facts, variant)["[host] App (host)"]).IsEquivalentTo(["App.ErrorController"]);
    }

    [Test]
    public async Task HorizontalTypes_AreGroupedByTheProjectTheyAreIn()
    {
        // Projects cannot reference each other in a cycle, so by project the horizontal modules have none among them.
        var left = Library("Left", [], ("L.cs", "namespace Left; public static class L { public static string A() => \"a\"; }"));
        var right = Library("Right", ["Left"], ("R.cs", "namespace Right; public static class R { public static string C() => Left.L.A(); }"));
        var app = Program("App", ["Left", "Right"], ("Program.cs", "return;"),
            ("OrdersController.cs", "public class OrdersController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => Right.R.C(); }"),
            ("BillingController.cs", "public class BillingController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => Right.R.C(); }"));
        var facts = FactsOf([left, right, app]);

        var layout = Layout(facts, Construction.Merge(facts, "merge").First());

        await Assert.That(layout["[h] Left (library)"]).IsEquivalentTo(["Left.L"]);
        await Assert.That(layout["[h] Right (library)"]).IsEquivalentTo(["Right.R"]);
    }

    [Test]
    public async Task TheConstruction_IsTheSameTwice()
    {
        static string Print(ConstructionFacts facts) => string.Join("\n",
            new[] { "merge", "merge+overlap", "merge+floor" }.SelectMany(family => Construction.Merge(facts, family))
                .Select(v => $"{v.Id}: {string.Join("; ", v.Modules.Select((m, i) => $"{m.Name} {m.Kind} [{string.Join(",", v.Of.Where(p => p.Value == i).Select(p => facts.Graph[p.Key].Name).Order(StringComparer.Ordinal))}]"))}"));

        var first = Print(FactsOf([Program("App", [], TwoFeatures)], new ConstructionOptions { Ceiling = 10 }));
        var second = Print(FactsOf([Program("App", [], TwoFeatures)], new ConstructionOptions { Ceiling = 10 }));

        await Assert.That(second).IsEqualTo(first);
        await Assert.That(first).Contains("merge+floor-");
    }

    [Test]
    public async Task TheLayoutsAsTheyAre_AreThreeVariants_WithKindsReadFromThem()
    {
        var facts = FactsOf([Program("App", [], TwoFeatures)]);

        var now = Construction.Now(facts);

        await Assert.That(now.Select(v => v.Id)).IsEquivalentTo(["now-projects", "now-folders", "now-cut"]);
        var folders = Layout(facts, now[1]);
        await Assert.That(folders["App/Orders (vertical)"]).IsEquivalentTo(["App.Orders.OrderService", "App.Orders.OrdersController"]);
        await Assert.That(folders["App/Core (library)"]).IsEquivalentTo(["App.Core.Clock"]);
    }

    [Test]
    public async Task AFloorMerge_JoinsAVerticalUnderTheFloor_AndStopsAtTheCeiling()
    {
        // Review D: three verticals share only the clock, so merge joins nothing; each is under the floor (3). The floor joins two (3
        // types), and the third stays: joined to them it would hold 6, over the ceiling of 3.
        var facts = FactsOf([Program("App", [], [.. TwoFeatures,
            ("Tiny/TinyController.cs", "namespace App.Tiny; public class TinyController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => App.Core.Clock.Now(); }")])],
            new ConstructionOptions { Ceiling = 3 });

        var variants = Construction.Merges(facts).ToList();

        await Assert.That(variants.Where(v => v.Family == "merge").Select(v => v.Id)).IsEquivalentTo(["merge-0"]);
        var floor = variants.Single(v => v.Family == "merge+floor");
        await Assert.That(floor.Id).IsEqualTo("merge+floor-1");
        var verticals = Layout(facts, floor).Where(m => m.Key.EndsWith("(vertical)", StringComparison.Ordinal)).Select(m => m.Value).ToList();
        await Assert.That(verticals.Count).IsEqualTo(2);
        await Assert.That(verticals.All(v => v.Count <= facts.Ceiling)).IsTrue();
        await Assert.That(verticals.Single(v => v.Contains("App.Tiny.TinyController")).Count).IsEqualTo(3);
    }

    [Test]
    public async Task AFolderOfFeatureEntriesAnotherNames_StaysVertical()
    {
        // fitnet's folders: a feature folder another one named was a horizontal module, and its entries left the vertical share (26.7 %).
        var facts = FactsOf([Program("App", [], [.. TwoFeatures.Where(f => f.File != "Orders/OrderService.cs"),
            ("Orders/OrderService.cs", "namespace App.Orders; public class OrderService { public string Run() => new App.Billing.Invoices().Run(); }")])]);

        var folders = Layout(facts, Construction.Now(facts)[1]);

        await Assert.That(folders.Keys).Contains("App/Billing (vertical)");
        await Assert.That(folders.Keys).Contains("App/Orders (vertical)");
    }

    [Test]
    public async Task FeaturesWhoseEntriesAreInTwoModules_NeverMerge()
    {
        // eShop: Webhooks.API's and Catalog.API's features merged into one vertical over twelve projects; the solution drew that line.
        static Project Feature(string name, bool module) => Library(name, ["Shared"], ("Feature.cs", $$"""
            {{(module ? $"[assembly: Microsoft.AspNetCore.Hosting.HostingStartup(typeof({name}.Module))]" : "")}}
            namespace {{name}};
            {{(module ? "public class Module : FusionModules.ModuleBase { }" : "")}}
            public class {{name}}Controller : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => new Shared.Item().Name + new Shared.Tag().Name; }
            """));
        Project[] Solution(bool modules) => [Library("Shared", [], ("Shared.cs", "namespace Shared; public class Item { public string Name => \"i\"; } public class Tag { public string Name => \"t\"; }")),
            Feature("Catalog", modules), Feature("Hooks", modules), Program("Web", ["Catalog", "Hooks"], ("Program.cs", "return;"))];

        var apart = Construction.Merges(FactsOf(Solution(modules: true), new ConstructionOptions { Ceiling = 10 })).Where(v => v.Family == "merge").Select(v => v.Id).ToList();
        var together = Construction.Merges(FactsOf(Solution(modules: false), new ConstructionOptions { Ceiling = 10 })).Where(v => v.Family == "merge").Select(v => v.Id).ToList();

        await Assert.That(apart).IsEquivalentTo(["merge-0"]);
        await Assert.That(together).Contains("merge-1");
    }
}
