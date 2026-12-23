namespace FusionModules.Tool.Tests;

/// <summary>The links that hold a cycle: the lightest set a greedy ordering finds, on graphs small enough to count by hand, and where evaluate reports it.</summary>
public class CycleLinksTests
{
    private static readonly IReadOnlyDictionary<(int From, int To), List<(long Weight, string Place)>> NoPlaces = new Dictionary<(int, int), List<(long, string)>>();

    private static CycleBreak? Break(params (int From, int To, long Weight)[] edges) =>
        CycleLinks.Of(edges.ToDictionary(e => (e.From, e.To), e => e.Weight), NoPlaces);

    private static bool Acyclic(IEnumerable<(int From, int To)> edges, int count) => Components.Cycles(count, edges).Cycles == 0;

    [Test]
    public async Task OfTwoNodesWithLinks5And1_TheLinkOfWeight1IsTheOneCut()
    {
        var broken = Break((0, 1, 5), (1, 0, 1))!;

        await Assert.That(broken.Links.Select(l => (l.From, l.To, l.Weight))).IsEquivalentTo([(1, 0, 1L)]);
        await Assert.That(broken.Weight).IsEqualTo(1);
        await Assert.That(broken.Between).IsEqualTo(6);
    }

    [Test]
    public async Task OfACycleOfThree_TheLightestLinkIsCut_AndALinkNoCycleUsesIsNeverCounted()
    {
        // 0 → 1 (5) → 2 (4) → 0 (1) is the cycle; 2 → 3 (9) leads out of it, and 4 → 0 (9) into it.
        var broken = Break((0, 1, 5), (1, 2, 4), (2, 0, 1), (2, 3, 9), (4, 0, 9))!;

        await Assert.That(broken.Links.Select(l => (l.From, l.To, l.Weight))).IsEquivalentTo([(2, 0, 1L)]);
        await Assert.That(broken.Between).IsEqualTo(10);
    }

    [Test]
    public async Task WithNoCycle_ThereIsNothingToCut_AndASelfLinkIsNotACycle()
    {
        await Assert.That(Break((0, 1, 5), (1, 2, 4), (0, 2, 1))).IsNull();
        await Assert.That(Break((0, 0, 3), (0, 1, 1))).IsNull();
    }

    [Test]
    public async Task EqualLinksBothWays_ArePutInTheOrderOfTheNumbers_SoTheLaterToTheEarlierIsCut()
    {
        var broken = Break((3, 7, 2), (7, 3, 2))!;

        await Assert.That(broken.Links.Select(l => (l.From, l.To))).IsEquivalentTo([(7, 3)]);
    }

    [Test]
    public async Task SeveralCycles_AreEachBrokenOnTheirOwn_AndTheSetIsHeaviestFirst()
    {
        // Two cycles apart: 0 ⇄ 1 (3, 2) and 2 ⇄ 3 (1, 7).
        var broken = Break((0, 1, 3), (1, 0, 2), (2, 3, 1), (3, 2, 7))!;

        await Assert.That(broken.Links.Select(l => (l.From, l.To, l.Weight))).IsEquivalentTo([(1, 0, 2L), (2, 3, 1L)]);
        await Assert.That(broken.Links[0].Weight).IsEqualTo(2);
        await Assert.That(broken.Weight).IsEqualTo(3);
    }

    [Test]
    public async Task OnRandomGraphs_WhatIsLeftIsAcyclic_AndNoLinkCanBeGivenBackWithoutClosingACycle()
    {
        var random = new Random(7);
        for (var round = 0; round < 300; round++)
        {
            var count = random.Next(2, 9);
            var edges = new Dictionary<(int, int), long>();
            for (var i = 0; i < count * 2; i++)
            {
                var (from, to) = (random.Next(count), random.Next(count));
                if (from != to)
                {
                    edges[(from, to)] = random.Next(1, 10);
                }
            }

            var broken = CycleLinks.Of(edges, NoPlaces);
            var cut = (broken?.Links ?? []).Select(l => (l.From, l.To)).ToHashSet();
            var left = edges.Keys.Where(e => !cut.Contains(e)).ToList();

            await Assert.That(Acyclic(left, count)).IsTrue();
            foreach (var link in cut)
            {
                // Given back, it would close a cycle: the set is minimal, no link of it is spare.
                await Assert.That(Acyclic([.. left, link], count)).IsFalse();
            }

            await Assert.That(broken?.Weight ?? 0).IsEqualTo(cut.Sum(e => edges[e]));
        }
    }

    [Test]
    public async Task OnSmallGraphs_TheSetIsNeverHeavierThanTheWholeOfTheLighterDirection()
    {
        // Every link one way is a set that leaves no cycle between two parts: the greedy set weighs no more than the lighter way.
        var random = new Random(11);
        for (var round = 0; round < 200; round++)
        {
            var (forward, back) = (random.Next(1, 20), random.Next(1, 20));
            var broken = Break((0, 1, forward), (1, 0, back))!;

            await Assert.That(broken.Weight).IsEqualTo(Math.Min(forward, back));
        }
    }

    private static Analysis Cycle() => Code.Analyze(
    [
        Code.Program("App", [],
            ("Program.cs", "return;"),
            ("Api.cs", "using Microsoft.AspNetCore.Mvc;\n\npublic class Api : ControllerBase\n{\n    public int Go() => A.Go() + B.Back();\n}\n"),
            ("A.cs", "public static class A\n{\n    public static int Go() => B.One() + B.One() + B.One() + B.One() + B.One();\n}\n"),
            ("B.cs", "public static class B\n{\n    public static int One() => 1;\n\n    public static int Back() => A.Go();\n}\n")),
    ]);

    [Test]
    public async Task WhatAGeneratorWrote_IsInNoCycle_AndNoLinkToItIsToBeCut()
    {
        // The second case (0.15): Refit writes the client of Services/IBasket into obj — "take out Shopping.Web/Services →
        // Shopping.Web/obj". The same two files by hand are a cycle.
        static Analysis Clients(string client) => Code.Analyze(
        [
            Code.Program("Shop", [],
                ("Program.cs", "return;"),
                ("Pages/Cart.cs", "using Microsoft.AspNetCore.Mvc;\n\npublic class Cart : ControllerBase\n{\n    public int Go() => Basket.Load();\n}\n"),
                ("Services/Basket.cs", "public static class Basket\n{\n    public static int Load() => Client.Send();\n\n    public static int Retry() => 1;\n}\n"),
                (client, "public static class Client\n{\n    public static int Send() => Basket.Retry();\n}\n")),
        ]);

        foreach (var (client, cyclic) in new[] { ("obj/generated/Client.g.cs", false), ("Clients/Client.cs", true) })
        {
            var analysis = Clients(client);
            var document = Evaluate.Report(analysis, new EvaluateOptions());
            var folders = document.Levels.First(l => l.Level.StartsWith("folders", StringComparison.Ordinal));

            await Assert.That(folders.Profile.Cycles).IsEqualTo(cyclic ? 1 : 0).Because(client);
            await Assert.That(folders.CycleLinks is not null).IsEqualTo(cyclic).Because(client);
            await Assert.That(document.Cut.KeptWhole.Count).IsEqualTo(cyclic ? 1 : 0).Because(client);
            await Assert.That(document.Summary!.Findings.Any(f => f.Kind == "folder-cycle")).IsEqualTo(cyclic).Because(client);
            await Assert.That(FusionModules.Tool.Check.Snapshot.Of(analysis, "folders", null).Cycles.Count).IsEqualTo(cyclic ? 1 : 0).Because(client);
        }
    }

    [Test]
    public async Task ANodeKeptWholeForACycle_SaysTheLinksThatHoldItAndWhereTheyAreMade()
    {
        var document = Evaluate.Report(Cycle(), new EvaluateOptions());

        // A.Go calls B.One five times; B.Back calls A.Go once: the one link of weight 1 is the one to take out, made at B.cs line 5.
        var kept = document.Cut.KeptWhole.Single();
        await Assert.That(kept.Node).IsEqualTo("App");
        await Assert.That(kept.Cycle).IsEquivalentTo(["A.cs", "B.cs"]);
        var link = kept.CycleLinks!.Links.Single();
        await Assert.That((link.From, link.To, link.Weight)).IsEqualTo(("App/B.cs", "App/A.cs", 1L));
        await Assert.That(link.Places).IsEquivalentTo(["App/B.cs:5"]);
        await Assert.That(kept.CycleLinks.Weight).IsEqualTo(1);
        await Assert.That(kept.CycleLinks.Between).IsEqualTo(6);

        using var writer = new StringWriter();
        EvaluateWriter.Write(writer, document, "folders");
        await Assert.That(writer.ToString()).Contains("Taking out 1 link(s), 1 of the 6 that run between the parts of the cycle");
        await Assert.That(writer.ToString()).Contains("`App/B.cs` → `App/A.cs`, weight 1 — `App/B.cs:5`");
    }

    [Test]
    public async Task ALevelWhoseModulesUseEachOtherInACycle_SaysTheLinksToo_AndALevelWithoutOneSaysNothing()
    {
        var document = Evaluate.Report(Cycle(), new EvaluateOptions());

        var files = document.Levels.Single(l => l.Level == "files");
        await Assert.That(files.Profile.Cycles).IsEqualTo(1);
        await Assert.That(files.CycleLinks!.Links.Select(l => (l.From, l.To, l.Weight))).IsEquivalentTo([("App/B.cs", "App/A.cs", 1L)]);
        await Assert.That(document.Levels.Single(l => l.Level == "projects").CycleLinks).IsNull();
        await Assert.That(document.Cut.CycleLinks).IsNull();
    }

    [Test]
    public async Task TheLinksAreTheSameWhateverTheOrderOfTheProjectsAndFiles()
    {
        var first = Evaluate.Report(Cycle(), new EvaluateOptions());
        var shuffled = Evaluate.Report(
            Code.Analyze([.. new[] { Code.Program("App", [], [.. new (string, string)[]
            {
                ("B.cs", "public static class B\n{\n    public static int One() => 1;\n\n    public static int Back() => A.Go();\n}\n"),
                ("A.cs", "public static class A\n{\n    public static int Go() => B.One() + B.One() + B.One() + B.One() + B.One();\n}\n"),
                ("Api.cs", "using Microsoft.AspNetCore.Mvc;\n\npublic class Api : ControllerBase\n{\n    public int Go() => A.Go() + B.Back();\n}\n"),
                ("Program.cs", "return;"),
            }]) }]),
            new EvaluateOptions());

        await Assert.That(System.Text.Json.JsonSerializer.Serialize(shuffled.Cut.KeptWhole)).IsEqualTo(System.Text.Json.JsonSerializer.Serialize(first.Cut.KeptWhole));
    }
}
