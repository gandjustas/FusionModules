namespace FusionModules.Tool.Tests;

/// <summary>The share of what runs between modules that goes to an interface or an abstract class, on code small enough to count by hand.</summary>
public class AbstractionTests
{
    private const string Controller = "using Microsoft.AspNetCore.Mvc;\n";

    private static CutProfile Files(Analysis analysis) => Evaluate.Report(analysis, new EvaluateOptions()).Levels.Single(l => l.Level == "files").Profile;

    private static readonly (string, string) Interface = ("IA.cs", "public interface IA { int Run(); }");

    private static readonly (string, string) Implementation = ("Impl.cs", "public class Impl : IA { public int Run() => 1; }");

    [Test]
    public async Task WhatGoesToAConcreteClass_IsNotThroughAnAbstraction()
    {
        // Api.Go → A's constructor and A.Go: two links across files, both to a class.
        var analysis = Code.Of(
            ("Api.cs", Controller + "public class Api : ControllerBase { public int Go() => new A().Go(); }"),
            ("A.cs", "public class A { public int Go() => 1; }"));

        var profile = Files(analysis);

        await Assert.That(profile.Between).IsEqualTo(2);
        await Assert.That(profile.AbstractBetween).IsEqualTo(0);
        await Assert.That(profile.AbstractShare).IsEqualTo(0.0);
    }

    [Test]
    public async Task WhatGoesToAnInterface_IsThroughAnAbstraction_TheCallAndTheImplementationsLinkToTheMemberAlike()
    {
        // Across files: Api.Go → IA.Run, Api.Go → IA (the parameter's type), and the implementation's Run → IA.Run: all to the interface or its member.
        var analysis = Code.Of(
            ("Api.cs", Controller + "public class Api : ControllerBase { public int Go(IA a) => a.Run(); }"),
            Interface, Implementation);

        var profile = Files(analysis);

        await Assert.That(profile.Between).IsEqualTo(3);
        await Assert.That(profile.AbstractBetween).IsEqualTo(3);
        await Assert.That(profile.AbstractShare).IsEqualTo(1.0);
    }

    [Test]
    public async Task OfWhatGoesBetweenModules_TheShareThatGoesToContractsIsTheirWeight_AndAnAbstractClassIsOne()
    {
        // Across files, to the interface IA: Api.Go → IA, → IA.Run, and Impl.Run → IA.Run (3); to the abstract class Base: Api.Go → Base, → Base.Name,
        // and Derived.Name → Base.Name (3); to the class B: its constructor and B.Go (2). Six of eight.
        var analysis = Code.Of(
            ("Api.cs", Controller + "public class Api : ControllerBase { public int Go(IA a, Base b) => a.Run() + b.Name() + new B().Go(); }"),
            Interface, Implementation,
            ("Base.cs", "public abstract class Base { public abstract int Name(); }"),
            ("Derived.cs", "public class Derived : Base { public override int Name() => 2; }"),
            ("B.cs", "public class B { public int Go() => 1; }"));

        var profile = Files(analysis);

        await Assert.That(profile.Between).IsEqualTo(8);
        await Assert.That(profile.AbstractBetween).IsEqualTo(6);
        await Assert.That(profile.AbstractShare).IsEqualTo(0.75);

        // The same share, module by module, for what leaves each: Api's 6 links out, of which the 2 to B are not to a contract.
        var document = Evaluate.Report(analysis, new EvaluateOptions());
        var api = document.Forest.Single(n => n.Path == "App/Api.cs");
        await Assert.That(api.LinksOut).IsEqualTo(6);
        await Assert.That(api.LinksOutAbstract).IsEqualTo(4);
        await Assert.That(api.AbstractOut).IsEqualTo(4.0 / 6);
        var impl = document.Forest.Single(n => n.Path == "App/Impl.cs");
        await Assert.That(impl.AbstractOut).IsEqualTo(1.0);
        await Assert.That(document.Forest.Single(n => n.Path == "App/B.cs").AbstractOut).IsNull();
    }

    [Test]
    public async Task TheLinksCountedBetweenModules_AreTheOnesTheProfileCounts_ForEveryLevelAndTheCut()
    {
        var analysis = Code.Analyze(Shop.Projects());
        var document = Evaluate.Report(analysis, new EvaluateOptions());

        foreach (var profile in document.Levels.Select(l => l.Profile).Append(document.Cut.Profile))
        {
            await Assert.That(profile.AbstractBetween).IsNotNull();
            var abstractBetween = profile.AbstractBetween!.Value;
            await Assert.That(abstractBetween).IsLessThanOrEqualTo(profile.Between);
            await Assert.That(profile.AbstractShare ?? -1).IsEqualTo(profile.Between == 0 ? -1 : (double)abstractBetween / profile.Between);
        }

        // Types as modules: every link between two types runs between modules, so the share is that of all the links between types.
        var types = document.Levels.Single(l => l.Level == "types").Profile;
        var toContracts = analysis.Reach.Links
            .Where(l => analysis.Graph[l.Key.From].Top != analysis.Graph[l.Key.To].Top && analysis.Graph[analysis.Graph[l.Key.To].Type].IsContract)
            .Sum(l => (long)l.Value);
        await Assert.That(types.AbstractBetween ?? -1).IsEqualTo(toContracts);

        using var writer = new StringWriter();
        EvaluateWriter.Write(writer, document, "folders");
        await Assert.That(writer.ToString()).Contains("Across via contracts");
        await Assert.That(writer.ToString()).Contains("Out via contracts");
    }
}
