using System.Text.Json;
using FusionModules.Tool.Probe;

namespace FusionModules.Tool.Tests;

/// <summary>The radius of a change and the width of the contract over the modules of each level of the tree: fixtures with a known answer.</summary>
public class CutMeasuresTests
{
    private static ModuleMeasuresReport Measures(params Code.Project[] projects) => CutMeasures.Of(Code.Analyze(projects))!;

    private static ModuleLevelReport Level(ModuleMeasuresReport measures, string name) => measures.Levels.Single(l => l.Level == name);

    private static EvaluateDocument Evaluation(params Code.Project[] projects) =>
        Evaluate.Report(Code.Analyze(projects), new EvaluateOptions { NoInventory = true });

    private static string Markdown(EvaluateDocument document)
    {
        using var writer = new StringWriter();
        EvaluateWriter.Write(writer, document, "folders");
        return writer.ToString().Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    private static string Distances(List<int> counts) => string.Join("/", counts);

    /// <summary>App calls Mid, Mid calls Core; App has a type of its own to name.</summary>
    private static Code.Project[] Chain() =>
    [
        Code.Library("Core", [], ("Core.cs", "namespace Core; public class Thing { public static int Value() => 1; } public class Other { public static int Value() => 2; }")),
        Code.Library("Mid", ["Core"], ("Wrapper.cs", "namespace Mid; public static class Wrapper { public static int Run() => Core.Thing.Value(); }")),
        Code.Program("App", ["Mid"], ("Program.cs", "App.Runner.Go();"), ("Runner.cs", "namespace App; public static class Runner { public static int Go() => Mid.Wrapper.Run(); }")),
    ];

    [Test]
    public async Task Chain_EachModuleIsReachedByThoseAbove_AtTheirDistance()
    {
        var measures = Measures(Chain());

        var level = Level(measures, "projects");
        await Assert.That(level.Modules).IsEqualTo(3);
        await Assert.That(level.Dependencies).IsEqualTo(2);
        await Assert.That(level.MeanRadius).IsEqualTo(1.0);
        await Assert.That(level.LargestRadius).IsEqualTo(2);
        await Assert.That(level.LargestRadiusModule).IsEqualTo("Core");
        // The distances of Core (1, 2), Mid (1): one, one, two.
        await Assert.That(level.MedianDistance).IsEqualTo(1.0);
        await Assert.That(level.LargestDistance).IsEqualTo(2);
        await Assert.That(level.TestProjects).IsEqualTo(0);
    }

    [Test]
    public async Task Diamond_TheShortestWayCounts_AndAModuleIsCountedOnce()
    {
        var measures = Measures(
            Code.Library("Core", [], ("Core.cs", "namespace Core; public class Thing { public static int Value() => 1; } public class Other { public static int Value() => 2; }")),
            Code.Library("Left", ["Core"], ("L.cs", "namespace Left; public static class L { public static int Run() => Core.Thing.Value(); }")),
            Code.Library("Right", ["Core"], ("R.cs", "namespace Right; public static class R { public static int Run() => Core.Other.Value(); }")),
            Code.Program("App", ["Left", "Right"], ("Program.cs", "Left.L.Run(); Right.R.Run();")));

        var level = Level(measures, "projects");
        await Assert.That(level.Modules).IsEqualTo(4);
        await Assert.That(level.MeanRadius).IsEqualTo((3 + 1 + 1 + 0) / 4.0);
        await Assert.That(level.LargestRadius).IsEqualTo(3);
        await Assert.That(level.LargestDistance).IsEqualTo(2);
    }

    [Test]
    public async Task ModulesThatUseEachOther_TheWalkIsFinite_AndEachIsInTheOthersRadius()
    {
        // At the level of types: A and B call each other, the program calls A.
        var measures = Measures(Code.Program("App", [],
            ("Program.cs", "App.A.Run(1);"),
            ("Cycle.cs", "namespace App; public static class A { public static int Run(int n) => n == 0 ? 0 : B.Run(n - 1); } public static class B { public static int Run(int n) => n == 0 ? 0 : A.Run(n - 1); }")));

        var level = Level(measures, "types");
        // The program's own type, A and B; the program depends on A, and A and B on each other.
        await Assert.That(level.Modules).IsEqualTo(3);
        await Assert.That(level.Dependencies).IsEqualTo(3);
        // A is reached by B (1) and the program (1), B by A (1) and the program, through A (2): the cycle's members are each in the other's radius, and no module in its own.
        await Assert.That(level.MeanRadius).IsEqualTo(4 / 3.0);
        await Assert.That(level.LargestRadius).IsEqualTo(2);
        await Assert.That(level.LargestDistance).IsEqualTo(2);
    }

    [Test]
    public async Task AModuleNobodyNames_HasNoOutsideUsers_AndAModuleWhoseTypesAllAreNamed_IsNamedEntirely()
    {
        var measures = Measures(
            Code.Library("Lib", [], ("L.cs", "namespace Lib; public static class A { public static int V() => 1; } public static class B { public static int V() => 2; }")),
            Code.Library("Hidden", [], ("H.cs", "namespace Hidden; public static class Inner { public static int V() => 3; } public static class Outer { public static int V() => Inner.V(); }")),
            Code.Program("App", ["Lib", "Hidden"], ("Program.cs", "Lib.A.V(); Lib.B.V(); Hidden.Outer.V();")));

        var level = Level(measures, "projects");
        // Lib: both of its types are named from outside. Hidden: one of two (Inner is used by Outer only). App: nobody names it.
        await Assert.That(level.AllNamed).IsEqualTo(1);
        await Assert.That(level.NoneNamed).IsEqualTo(1);
        await Assert.That(level.WithOutsideUsers).IsEqualTo(2);
        await Assert.That(level.MedianNamedShare).IsEqualTo(0.5);
        await Assert.That(level.MedianNamedShareUsed).IsEqualTo(0.75);
    }

    [Test]
    public async Task TheDependenciesOfTheCut_SayHowManyTypesOfTheOneTheOtherNames()
    {
        var measures = Measures(
            Code.Library("Lib", [], ("L.cs", "namespace Lib; public static class A { public static int V() => 1; } public static class B { public static int V() => 2; } public static class C { public static int V() => B.V(); }")),
            Code.Program("App", ["Lib"], ("Program.cs", "Lib.A.V(); Lib.C.V();")));

        // The cut here is the two projects: App names two of the three types of Lib (A, and C which calls B — B is named by C only).
        await Assert.That(Level(measures, "cut").Modules).IsEqualTo(2);
        var edge = measures.Edges.Single();
        await Assert.That((edge.From, edge.To, edge.Named, edge.Types)).IsEqualTo(("App", "Lib", 2, 3));
        await Assert.That(edge.Share).IsEqualTo(2.0 / 3);
        var lib = measures.Modules.Single(m => m.Module == "Lib");
        await Assert.That((lib.Types, lib.Named, lib.DependentsTotal)).IsEqualTo((3, 2, 1));

        // At the level of projects the same pair is one dependency of App on Lib; its width is read from the level's own table of modules.
        var level = Level(measures, "projects");
        await Assert.That(level.Dependencies).IsEqualTo(1);
        await Assert.That(level.MedianNamedShareUsed).IsEqualTo(2.0 / 3);
    }

    [Test]
    public async Task ATestIsAtDistanceZeroFromTheModuleItNames_AndFurtherFromWhatThatDependsOn()
    {
        var measures = Measures([
            .. Chain(),
            Code.Library("Mid.Tests", ["Mid"], ("T.cs", "namespace T1; public class A { public int V() => Mid.Wrapper.Run(); }")),
        ]);

        // The test names Mid: Mid is at distance 0, Core, which Mid uses, at 1; App uses Mid, and nothing in a test reaches it.
        var level = Level(measures, "projects");
        await Assert.That(level.TestProjects).IsEqualTo(1);
        await Assert.That(level.WithoutTests).IsEqualTo(1);
        await Assert.That(level.MedianNearestTest).IsEqualTo(0.5);
    }

    [Test]
    public async Task TheMeanRadiusAtTheLevelOfTypes_IsThePropagationCostOverTheSameLinks_Less_One()
    {
        // Calls only (no base type, interface or attribute): the links are the ones the propagation cost is over.
        var document = Evaluation(Chain());

        var level = document.LevelMeasures!.Levels.Single(l => l.Level == "types");
        var cost = document.Totals.PropagationCost!.Value;
        await Assert.That(level.Modules).IsEqualTo(document.Totals.Types);
        await Assert.That(level.MeanRadius).IsEqualTo(cost * document.Totals.Types - 1).Within(1e-9);
    }

    [Test]
    public async Task ADeclarationNamesATypeToo_ABaseTypeAnInterfaceAnAttribute()
    {
        var measures = Measures(
            Code.Library("Lib", [], ("L.cs", """
                namespace Lib;
                public class Base { }
                public interface IShape { }
                public sealed class MarkAttribute : System.Attribute { }
                """)),
            Code.Program("App", ["Lib"], ("Program.cs", "new App.Derived(); new App.Tagged();"), ("Types.cs", """
                namespace App;
                public class Derived : Lib.Base, Lib.IShape { }
                [Lib.Mark] public class Tagged { }
                """)));

        // No member of App calls a member of Lib: what makes it depend on Lib, and names all three of its types, is what the declarations say.
        var level = Level(measures, "projects");
        await Assert.That(level.Dependencies).IsEqualTo(1);
        await Assert.That(level.AllNamed).IsEqualTo(1);
        await Assert.That(level.NoneNamed).IsEqualTo(1);
    }

    [Test]
    public async Task TwoRuns_GiveTheSameNumbers_AndTheOldLinesAreInPlace()
    {
        var first = Evaluation(Chain());
        var second = Evaluation(Chain());
        await Assert.That(JsonSerializer.Serialize(first.LevelMeasures, JsonFormat.Options)).IsEqualTo(JsonSerializer.Serialize(second.LevelMeasures, JsonFormat.Options));

        // What the section adds is the section: with it taken out the report is what it was.
        var with = Markdown(first);
        first.LevelMeasures = null;
        var without = Markdown(first);
        var start = with.IndexOf("\n## Radius and contract by level", StringComparison.Ordinal);
        var end = with.IndexOf("\n## ", start + 1, StringComparison.Ordinal);
        await Assert.That(start).IsGreaterThan(0);
        await Assert.That(with.Remove(start, (end < 0 ? with.Length : end) - start)).IsEqualTo(without);
    }

    [Test]
    public async Task TheComparison_ShowsTheCut()
    {
        var before = Evaluation(Chain());
        var after = Evaluation(Chain());

        var comparison = Evaluate.Compare(before, after);
        await Assert.That(comparison.CutMeasuresBefore).IsNotNull();
        await Assert.That(comparison.CutMeasuresAfter).IsNotNull();

        // An evaluation from before they were measured has none: the comparison shows nothing of them.
        before.LevelMeasures = null;
        var old = Evaluate.Compare(before, after);
        await Assert.That(old.CutMeasuresBefore).IsNull();
        await Assert.That(old.CutMeasuresAfter).IsNull();
    }

    [Test]
    public async Task AnEvaluationWithoutAnyOfIt_HasNoField()
    {
        var document = Evaluation(Chain());
        document.LevelMeasures = null;

        await Assert.That(JsonSerializer.Serialize(document, JsonFormat.Options)).DoesNotContain("levelMeasures");
    }
}
