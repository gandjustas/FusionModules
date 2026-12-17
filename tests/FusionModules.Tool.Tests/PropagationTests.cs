using System.Text.Json;
using FusionModules.Tool.Probe;

namespace FusionModules.Tool.Tests;

/// <summary>The propagation cost on types small enough to count by hand, and where it is reported.</summary>
public class PropagationTests
{
    private const string Controller = "using Microsoft.AspNetCore.Mvc;\n";

    [Test]
    public async Task AChain_ReachesTheTypesBelowEachOfItsTypes_AndItself()
    {
        // Api → A → B → C: Api reaches 4 types, A 3, B 2, C 1 — 10 of 4 · 4 pairs.
        var analysis = Code.Of(
            ("Api.cs", Controller + "public class Api : ControllerBase { public int Go() => new A().Go(); }"),
            ("A.cs", "public class A { public int Go() => new B().Go(); }"),
            ("B.cs", "public class B { public int Go() => new C().Go(); }"),
            ("C.cs", "public class C { public int Go() => 1; }"));

        var (cost, types) = Propagation.Of(analysis.Graph, analysis.Reach)!.Value;

        await Assert.That(types).IsEqualTo(4);
        await Assert.That(cost).IsEqualTo(10.0 / 16);
    }

    [Test]
    public async Task TypesInACycle_ReachEachOther_SoTheyAreOneStepAndTheirComponentReachesAsOne()
    {
        // Api → A ⇄ B, and Solo, which depends on nothing: Api reaches 3, A and B reach each other (2 each), Solo itself — 8 of 16.
        var analysis = Code.Of(
            ("Api.cs", Controller + "public class Api : ControllerBase { public int Go() => new A().Go(); }"),
            ("A.cs", "public class A { public int Go() => new B().Go(); }"),
            ("B.cs", "public class B { public int Go() => new A().Go(); }"),
            ("Solo.cs", Controller + "public class Solo : ControllerBase { public int Go() => 1; }"));

        var (cost, types) = Propagation.Of(analysis.Graph, analysis.Reach)!.Value;

        await Assert.That(types).IsEqualTo(4);
        await Assert.That(cost).IsEqualTo(8.0 / 16);
    }

    [Test]
    public async Task TypesThatDependOnNothing_EachReachOnlyThemselves_SoTheCostIsOneInN()
    {
        var analysis = Code.Of(
            ("One.cs", Controller + "public class One : ControllerBase { public int Go() => 1; }"),
            ("Two.cs", Controller + "public class Two : ControllerBase { public int Go() => 2; }"),
            ("Three.cs", Controller + "public class Three : ControllerBase { public int Go() => 3; }"));

        var (cost, types) = Propagation.Of(analysis.Graph, analysis.Reach)!.Value;

        await Assert.That(types).IsEqualTo(3);
        await Assert.That(cost).IsEqualTo(3.0 / 9);
    }

    [Test]
    public async Task ManyTypes_AreCountedInPasses_AsOneRowOfBitsHoldsOnlySomeOfThem()
    {
        // A chain of 5000 types, more than one pass of 4096 columns: the type i reaches the 5000 − i below it, and itself.
        const int n = 5000;
        var files = Enumerable.Range(0, n).Select(i => ($"T{i}.cs", i == 0
            ? Controller + $"public class T0 : ControllerBase {{ public int Go() => new T1().Go(); }}"
            : i == n - 1 ? $"public class T{i} {{ public int Go() => 1; }}" : $"public class T{i} {{ public int Go() => new T{i + 1}().Go(); }}")).ToArray();
        var analysis = Code.Of(files);

        var (cost, types) = Propagation.Of(analysis.Graph, analysis.Reach)!.Value;

        await Assert.That(types).IsEqualTo(n);
        await Assert.That(cost).IsEqualTo((n * (n + 1) / 2.0) / ((double)n * n));
    }

    [Test]
    public async Task TheReport_HasItOnceWithTheNumberOfTypes_AndAnEarlierEvaluationWithoutItReadsAsNone()
    {
        var analysis = Code.Of(
            ("Api.cs", Controller + "public class Api : ControllerBase { public int Go() => new A().Go(); }"),
            ("A.cs", "public class A { public int Go() => 1; }"));
        var document = Evaluate.Report(analysis, new EvaluateOptions { Label = "now" });

        await Assert.That(document.Totals.PropagationCost).IsEqualTo(3.0 / 4);
        await Assert.That(document.Totals.PropagationTypes).IsEqualTo(2);
        using var writer = new StringWriter();
        EvaluateWriter.Write(writer, document, "folders");
        await Assert.That(writer.ToString()).Contains("Propagation cost: 75.0 % of the pairs of the 2 types reached are pairs in which the first depends on the second, directly or through others (a type's pair with itself counts).");

        // An evaluation taken before the measure had no field for it: it reads as none, not as an error.
        var json = JsonSerializer.Serialize(document, JsonFormat.Options);
        var old = JsonSerializer.Deserialize<EvaluateDocument>(
            json.Replace("\"propagationCost\"", "\"unknownBefore\"", StringComparison.Ordinal).Replace("\"propagationTypes\"", "\"unknownTypes\"", StringComparison.Ordinal), JsonFormat.Options)!;
        await Assert.That(old.Totals.PropagationCost).IsNull();
    }
}
