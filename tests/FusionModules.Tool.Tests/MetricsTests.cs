namespace FusionModules.Tool.Tests;

/// <summary>
/// The measures themselves, on code small enough to count by hand: LCOM4, TCC and LCC of a class,
/// the forest's links and Martin's coupling, the levels, the front and the cut.
/// </summary>
public class MetricsTests
{
    [Test]
    public async Task AModuleWithNoMethod_IsNotInTheMeanOfTccAndLcc_NorAddsToTheCohesiveLinks()
    {
        var cohesive = new CohesionMetrics(2, 2, 1, 1, 1);
        var none = new CohesionMetrics(0, 0, 0, null, null);
        var empty = new CohesionMetrics(3, 0, 3, null, null);

        var profile = Cuts.Profile(100, [new Cuts.Measured(cohesive, 10, 0, 0, 0), new Cuts.Measured(none, 80, 0, 0, 0)], []);
        var withMethodsButNoneVisible = Cuts.Profile(100, [new Cuts.Measured(cohesive, 10, 0, 0, 0), new Cuts.Measured(empty, 80, 0, 0, 0)], []);
        var onlyNone = Cuts.Profile(100, [new Cuts.Measured(none, 80, 0, 0, 0)], []);

        // The ten links of the module that has methods are all there is to average; the eighty of the other are not.
        await Assert.That(profile.Tcc).IsEqualTo(1.0);
        await Assert.That(profile.Lcc).IsEqualTo(1.0);
        await Assert.That(profile.CohesiveLinks).IsEqualTo(0.1);
        // A module with methods and none visible has a cohesion of 0 and weighs.
        await Assert.That(withMethodsButNoneVisible.Tcc).IsEqualTo(10.0 / 90);
        await Assert.That(onlyNone.Tcc).IsNull();
    }

    /// <summary>A program whose Main calls everything named, so that all of it is reached.</summary>
    private static Analysis Reached(string source, string calls, params (string File, string Source)[] more) =>
        Code.Analyze([Code.Program("App", [], [("Program.cs", calls), ("Code.cs", source), .. more])]);

    [Test]
    public async Task ACohesiveClass_IsOneGroup_AndItsPairsAreCountedAsAivostoCountsThem()
    {
        // A and B share x; C uses y; D calls C and A. One group. Of the six pairs of visible methods,
        // A–B, A–D, B–D and C–D reach common state directly; through D, all do.
        var analysis = Reached("""
            public class K
            {
                private int x, y;

                public void A() { x++; }

                public void B() { x--; }

                public void C() { y++; }

                public void D() { C(); A(); }
            }
            """,
            "var k = new K(); k.A(); k.B(); k.C(); k.D();");

        var cohesion = analysis.CohesionOf("App/Code.cs#K");

        await Assert.That(cohesion.Methods).IsEqualTo(4);
        await Assert.That(cohesion.VisibleMethods).IsEqualTo(4);
        await Assert.That(cohesion.Lcom4).IsEqualTo(1);
        await Assert.That(Math.Round(cohesion.Tcc!.Value, 3)).IsEqualTo(0.667);
        await Assert.That(cohesion.Lcc).IsEqualTo(1.0);
    }

    [Test]
    public async Task MethodsThatShareNothing_AreAsManyGroups_AndConstructorsAndEmptyMethodsAreNotMethods()
    {
        var analysis = Reached("""
            public class Odds
            {
                private int a, b;

                public Odds() { a = 1; b = 2; }

                public int First() => a;

                public int Second() => b;

                public void Nothing() { }

                private int Hidden() => a + 1;

                public int Third() => Hidden();
            }
            """,
            "var o = new Odds(); o.First(); o.Second(); o.Nothing(); o.Third();");

        var cohesion = analysis.CohesionOf("App/Code.cs#Odds");

        // First, Hidden and Third hold together through a; Second is alone. The constructor that sets both does not join them.
        await Assert.That(cohesion.Methods).IsEqualTo(4);
        await Assert.That(cohesion.Lcom4).IsEqualTo(2);
        // Visible: First, Second, Third. Only First–Third is connected.
        await Assert.That(cohesion.VisibleMethods).IsEqualTo(3);
        await Assert.That(Math.Round(cohesion.Tcc!.Value, 3)).IsEqualTo(0.333);
        await Assert.That(Math.Round(cohesion.Lcc!.Value, 3)).IsEqualTo(0.333);
    }

    [Test]
    public async Task AModuleLargerThanAType_SharesItsTypesToo_AndItsVisibleMethodsAreThoseUsedFromOutside()
    {
        var analysis = Reached("""
            namespace Billing
            {
                public class Invoice { public decimal Amount { get; set; } }

                public class Issuer { public Invoice Issue() => new Invoice { Amount = 1 }; }

                public class Reminder { public bool Due(Invoice invoice) => invoice.Amount > 0; }
            }
            """,
            "var invoice = new Billing.Issuer().Issue(); new Billing.Reminder().Due(invoice);",
            ("Other/Clock.cs", "public static class Clock { public static int Tick() => 1; }"));

        // As types, Issuer and Reminder have a method each. As a file, the two methods both name
        // Invoice: one group, both visible (Main calls them), connected.
        var file = analysis.CohesionOf("App/Code.cs");
        await Assert.That(file.Methods).IsEqualTo(2);
        await Assert.That(file.Lcom4).IsEqualTo(1);
        await Assert.That(file.Tcc).IsEqualTo(1.0);
    }

    [Test]
    public async Task ATypeWithoutMethods_IsPartOfTheTypeThatUsesItMost_ButAContractStaysApart()
    {
        var analysis = Reached("""
            public record Line(int Quantity, decimal Price);

            public interface IPricing { decimal Price(Line line); }

            public class Pricing : IPricing
            {
                public decimal Price(Line line) => line.Quantity * line.Price;

                public decimal Double(Line line) => 2 * line.Quantity * line.Price;
            }
            """,
            "IPricing pricing = new Pricing(); pricing.Price(new Line(1, 2m));");

        var forest = analysis.Forest;

        await Assert.That(forest.At("App/Code.cs#Pricing").Absorbed).IsEquivalentTo(["Line"]);
        await Assert.That(forest.Nodes.Any(n => n.Path == "App/Code.cs#Line")).IsFalse();
        await Assert.That(forest.Nodes.Any(n => n.Path == "App/Code.cs#IPricing")).IsTrue();
        await Assert.That(forest.At("App/Code.cs").Types).IsEqualTo(3);
        await Assert.That(forest.At("App/Code.cs").Abstractness).IsEqualTo(1.0 / 3);
    }

    [Test]
    public async Task TheForest_SumsTheLinksAtEveryNode_AndCountsMartinsCouplingInTypes()
    {
        var forest = Code.Analyze(Shop.Projects()).Forest;

        var project = forest.At("Shop");
        var billing = forest.At("Shop/Billing");
        // A project nothing else is read with: every link is inside it.
        await Assert.That((project.Internal, project.External)).IsEqualTo((forest.Total, 0L));
        // A folder's links are its files' links, less those between its files.
        var files = billing.Children.Select(c => forest.Nodes[c]).ToList();
        var between = forest.Between.Where(b => files.Any(f => Under(forest, b.Key.From, f.Index)) && Under(forest, b.Key.To, billing.Index) && Under(forest, b.Key.From, billing.Index)).Sum(b => b.Value);
        await Assert.That(billing.Internal).IsEqualTo(files.Sum(f => f.Internal) + between);
        // Billing depends on the context and on Orders' event; only the context depends on it.
        await Assert.That((billing.Ca, billing.Ce)).IsEqualTo((1, 2));
        await Assert.That(Math.Round(billing.Instability, 3)).IsEqualTo(0.667);
    }

    private static bool Under(Forest forest, int node, int ancestor)
    {
        for (var n = node; n >= 0; n = forest.Nodes[n].Parent)
        {
            if (n == ancestor)
            {
                return true;
            }
        }

        return false;
    }

    [Test]
    public async Task TheLevels_CutEveryBranchTheSameWay_AndCouplingOnlyGrowsFromOneToTheNext()
    {
        var analysis = Code.Analyze(Shop.Projects());

        await Assert.That(analysis.Levels.Select(l => l.Level).SequenceEqual(["projects", "folders, depth 1", "files", "types"], StringComparer.Ordinal)).IsTrue();
        var coupling = analysis.Levels.Select(l => Code.ProfileOf(analysis.Forest, analysis.Cohesion, l.Modules).Coupling).ToList();
        await Assert.That(coupling.SequenceEqual(coupling.Order())).IsTrue();
        // Program.cs is directly in the project: at the folders' level, a branch that ends sooner is cut at its file.
        await Assert.That(analysis.Levels[1].Modules.Select(m => analysis.Forest.Nodes[m].Path)).Contains("Shop/Program.cs");
    }

    [Test]
    public async Task PartsThatUseEachOtherInACycle_AreNeverCutApart_AndTheReportSaysWhichTheyAre()
    {
        // One context with every feature's entities, and every feature using the context: a cycle of folders.
        var analysis = Code.Analyze(Shop.Projects());
        var forest = analysis.Forest;

        var project = forest.At("Shop");
        await Assert.That(forest.Splittable[project.Index]).IsFalse();
        await Assert.That(forest.CyclicChildren[project.Index].Select(c => forest.Nodes[c].Name)).IsEquivalentTo(["Billing", "Catalog", "Data", "Orders"]);
        await Assert.That(analysis.Cut.Select(m => forest.Nodes[m].Path)).IsEquivalentTo(["Shop"]);
        await Assert.That(Code.ProfileOf(forest, analysis.Cohesion, analysis.Cut).Cycles).IsEqualTo(0);
        // The folders' level, which does cut them apart, has the cycle.
        await Assert.That(Code.ProfileOf(forest, analysis.Cohesion, analysis.Levels[1].Modules).Cycles).IsEqualTo(1);
    }

    [Test]
    public async Task TheCut_IsThePointOfTheFrontWithTheMostCohesiveLinks_AndNoPointOfTheFrontHasACycle()
    {
        // Two features that share nothing, and a kernel both use: no cycle, so the project can be cut.
        var analysis = Code.Analyze([Code.Program("App", [],
            ("Program.cs", """
                using Microsoft.AspNetCore.Builder;

                var app = WebApplication.Create();
                app.MapGet("/a", (App.Alpha.AlphaService alpha) => alpha.One() + alpha.Two());
                app.MapGet("/b", (App.Beta.BetaService beta) => beta.One() + beta.Two());
                app.Run();
                """),
            ("Alpha/AlphaService.cs", """
                namespace App.Alpha;

                public class AlphaService
                {
                    private int count;

                    public int One() => count++ + App.Kernel.Numbers.Seed();

                    public int Two() => count--;
                }
                """),
            ("Beta/BetaService.cs", """
                namespace App.Beta;

                public class BetaService
                {
                    private int count;

                    public int One() => count++ + App.Kernel.Numbers.Seed();

                    public int Two() => count--;
                }
                """),
            ("Kernel/Numbers.cs", """
                namespace App.Kernel;

                public static class Numbers { public static int Seed() => 42; }
                """))]);
        var forest = analysis.Forest;

        await Assert.That(forest.Splittable[forest.At("App").Index]).IsTrue();
        await Assert.That(analysis.Front.Count).IsGreaterThan(1);
        foreach (var point in analysis.Front)
        {
            await Assert.That(Code.ProfileOf(forest, analysis.Cohesion, point.Modules).Cycles).IsEqualTo(0);
        }

        // The front goes from the least coupled to the most cohesive, and the knee is its last point here.
        await Assert.That(analysis.Front.Select(p => p.Coupling).SequenceEqual(analysis.Front.Select(p => p.Coupling).Order())).IsTrue();
        await Assert.That(analysis.Front[analysis.Knee].CohesiveLinks).IsEqualTo(analysis.Front.Max(p => p.CohesiveLinks));
        var cut = analysis.Cut.Select(m => forest.Nodes[m].Path).ToList();
        await Assert.That(cut).Contains("App/Alpha");
        await Assert.That(cut).Contains("App/Beta");

        // The profile's identity: cohesive links are the links inside, times the modules' TCC.
        var profile = Code.ProfileOf(forest, analysis.Cohesion, analysis.Cut);
        await Assert.That(Math.Round(profile.CohesiveLinks, 9)).IsEqualTo(Math.Round((1 - profile.Coupling) * profile.Tcc!.Value, 9));
        await Assert.That(profile.Internal + profile.Between).IsEqualTo(forest.Total);
    }

    [Test]
    [Arguments("modularity")]
    [Arguments("mq")]
    public async Task AnotherObjective_TakesTheBestAcyclicCutByThatMeasure(string objective)
    {
        var analysis = Code.Analyze(Shop.Projects(), objective);

        // Whatever the measure prefers, the folders in the cycle stay one module.
        await Assert.That(analysis.Cut.Select(m => analysis.Forest.Nodes[m].Path)).IsEquivalentTo(["Shop"]);
    }

    [Test]
    public async Task AFileCompiledFromElsewhere_IsWhereItsProjectShowsIt()
    {
        var analysis = Code.Analyze(
        [
            Code.Program("App", [],
                ("Program.cs", "Shared.Tags.Tag();"),
                ("../Shared/Tags.cs", "namespace Shared; public static class Tags { public static int Tag() => 1; }")),
        ]);

        await Assert.That(analysis.Forest.Nodes.Any(n => n.Path == "App/Tags.cs#Shared.Tags")).IsTrue();
    }

    [Test]
    public async Task StronglyConnectedComponents_AreNumberedAfterWhatTheyPointAt()
    {
        // 0 → 1 ⇄ 2 → 3, and 4 alone.
        var component = Components.Of(5, [(0, 1), (1, 2), (2, 1), (2, 3)]);

        await Assert.That(component[1]).IsEqualTo(component[2]);
        await Assert.That(component.Distinct().Count()).IsEqualTo(4);
        await Assert.That(component[3]).IsLessThan(component[1]);
        await Assert.That(component[1]).IsLessThan(component[0]);
        await Assert.That(Components.Cycles(5, [(0, 1), (1, 2), (2, 1), (2, 3)])).IsEqualTo((1, 2));
    }
}
