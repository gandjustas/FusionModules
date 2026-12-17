namespace FusionModules.Tool.Tests;

/// <summary>
/// The footprint of an entry — the modules the code it runs is in, and the links that run between
/// them — on code small enough to count by hand, and the walk from one entry against the walk from all.
/// </summary>
public class FootprintTests
{
    /// <summary>Three endpoints: one that stays in its own file, one that goes to one more, one that goes to two more.</summary>
    private static Analysis Endpoints() => Code.Analyze(
    [
        Code.Program("App", [],
            ("Program.cs", "return;"),
            ("Api.cs", """
                using Microsoft.AspNetCore.Mvc;

                public class Api : ControllerBase
                {
                    public int Alone() => Twice(1);

                    private int Twice(int x) => x * 2;

                    public int Two() => new A().Go();

                    public int Three() => new A().Go() + new B().Go();
                }
                """),
            ("A.cs", "public class A { public int Go() => 1; }"),
            ("B.cs", "public class B { public int Go() => 2; }")),
    ]);

    private static (EntryFootprint Summary, List<(EntryWalk Walk, int[] Modules, long Crossings)> Entries) Footprint(Analysis analysis, string level)
    {
        var modules = analysis.Levels.Single(l => l.Level == level).Modules;
        var moduleOf = Footprints.ModuleOfNodes(analysis.Graph, analysis.Forest, analysis.Forest.ModuleOfLeaf(modules));
        return Footprints.Measure(
            analysis.Walks, node => moduleOf[node], (from, to, count) => moduleOf[from] >= 0 && moduleOf[to] >= 0 && moduleOf[from] != moduleOf[to] ? count : 0)!.Value;
    }

    [Test]
    public async Task AnEntry_IsInTheModulesOfWhatItReaches_SoOneStaysInOneAndOthersGoThroughMore()
    {
        var analysis = Endpoints();
        var (summary, entries) = Footprint(analysis, "files");

        var byName = entries.ToDictionary(e => analysis.Graph[e.Walk.Entry].Name, e => e.Modules.Length, StringComparer.Ordinal);
        await Assert.That(byName["Api.Alone"]).IsEqualTo(1);
        await Assert.That(byName["Api.Two"]).IsEqualTo(2);
        await Assert.That(byName["Api.Three"]).IsEqualTo(3);

        // 1, 2, 3 modules: the median is the middle, p95 is the last (⌈0.95 · 3⌉ = 3), one in three stays in one module, two in three within two.
        await Assert.That(summary.Entries).IsEqualTo(3);
        await Assert.That(summary.Median).IsEqualTo(2.0);
        await Assert.That(summary.P95).IsEqualTo(3.0);
        await Assert.That(Math.Round(summary.Within1, 6)).IsEqualTo(Math.Round(1.0 / 3, 6));
        await Assert.That(Math.Round(summary.Within2, 6)).IsEqualTo(Math.Round(2.0 / 3, 6));
    }

    [Test]
    public async Task WhatCrossesBetweenModules_IsTheWeightOfTheLinksTheEntryReachesAcrossTheirEdges()
    {
        var analysis = Endpoints();
        var (summary, entries) = Footprint(analysis, "files");

        // new A().Go() is two links, to A's constructor and to Go, each across the edge of Api.cs; Twice is in Api.cs, and crosses nothing.
        var crossings = entries.ToDictionary(e => analysis.Graph[e.Walk.Entry].Name, e => e.Crossings, StringComparer.Ordinal);
        await Assert.That(crossings["Api.Alone"]).IsEqualTo(0);
        await Assert.That(crossings["Api.Two"]).IsEqualTo(2);
        await Assert.That(crossings["Api.Three"]).IsEqualTo(4);
        await Assert.That(summary.CrossingMedian).IsEqualTo(2.0);
        await Assert.That(summary.CrossingP95).IsEqualTo(4.0);
    }

    [Test]
    public async Task OneModule_IsTheFootprintOfEveryEntry_AndTheTypesLevelCountsTheTypesTheyRun()
    {
        var analysis = Endpoints();

        var (projects, _) = Footprint(analysis, "projects");
        await Assert.That(projects.Median).IsEqualTo(1.0);
        await Assert.That(projects.P95).IsEqualTo(1.0);
        await Assert.That(projects.Within1).IsEqualTo(1.0);
        await Assert.That(projects.CrossingP95).IsEqualTo(0.0);

        // Api, A and B: Alone runs Api alone; Two Api and A; Three all of them. The same as by files, for a type to a file.
        var (types, _) = Footprint(analysis, "types");
        await Assert.That(types.Median).IsEqualTo(2.0);
        await Assert.That(types.P95).IsEqualTo(3.0);
    }

    [Test]
    public async Task TheFootprintIsInTheReport_ForEveryLevelAndTheCut_WithTheLargestEntriesOfTheCut()
    {
        var analysis = Endpoints();
        var document = Evaluate.Report(analysis, new EvaluateOptions());

        await Assert.That(document.Levels.All(l => l.Profile.Footprint is { Entries: 3 })).IsTrue();
        await Assert.That(document.Cut.Profile.Footprint).IsNotNull();
        var largest = document.Cut.LargestFootprints!;
        await Assert.That(largest.Count).IsEqualTo(3);
        await Assert.That(largest.Select(l => l.Modules).Reverse().ToList()).IsOrderedBy(m => m);
        await Assert.That(largest.Select(l => l.Name).Order(StringComparer.Ordinal).ToList()).IsEquivalentTo(["Api.Alone", "Api.Three", "Api.Two"]);
        await Assert.That(largest[0].Via.Count).IsEqualTo(largest[0].Modules);

        using var writer = new StringWriter();
        EvaluateWriter.Write(writer, document, "folders");
        await Assert.That(writer.ToString()).Contains("Modules per entry: median");
        await Assert.That(writer.ToString()).Contains("entries that run through the most modules");
    }

    [Test]
    public async Task WithNoEntry_TheFootprintIsAbsent_AndTheNotesSayWhy()
    {
        var analysis = Code.Analyze([Code.Library("Lib", [], ("Lib.cs", "public class Lib { public int Go() => 1; }"))]);
        var document = Evaluate.Report(analysis, new EvaluateOptions());

        await Assert.That(document.Cut.Profile.Footprint).IsNull();
        await Assert.That(document.Cut.LargestFootprints).IsNull();
        await Assert.That(document.Notes.Any(n => n.Contains("footprint", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task WhatEachEntryReachesAlone_AddsUpToWhatAllReachTogether_WithTheLinksCountedAlike()
    {
        var analysis = Code.Analyze(Shop.Projects());
        var (graph, reach) = (analysis.Graph, analysis.Reach);

        var union = new bool[graph.Count];
        var links = new Dictionary<(int, int), int>();
        foreach (var walk in analysis.Walks.All)
        {
            // The nodes are those the walk marked, once each, in the order of the graph.
            await Assert.That(walk.Nodes.SequenceEqual(walk.Nodes.Order().Distinct())).IsTrue();
            foreach (var node in walk.Nodes)
            {
                union[node] = true;
            }

            foreach (var (from, to, count) in walk.Links)
            {
                await Assert.That(reach.Links[(from, to)]).IsEqualTo(count);
                links[(from, to)] = count;
            }
        }

        await Assert.That(analysis.Walks.All.Count).IsEqualTo(reach.Entries.Count);
        await Assert.That(union.SequenceEqual(reach.Reached)).IsTrue();
        await Assert.That(links.Count).IsEqualTo(reach.Links.Count);
    }
}
