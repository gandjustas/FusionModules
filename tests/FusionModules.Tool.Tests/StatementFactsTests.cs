using FusionModules.Tool.Probe;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using static FusionModules.Tool.Tests.TopologyTests;

namespace FusionModules.Tool.Tests;

/// <summary>0.5.0's stage 2b in the tool: the instrumented program, the pipeline and the registration order compared.</summary>
public class StatementFactsTests
{
    /// <summary>
    /// A mark after each top-level statement and one before them, each handing over the builder and
    /// the application declared so far; and the program still compiles, a return before its end included.
    /// </summary>
    [Test]
    public async Task TheProgram_IsMarkedAfterEachStatement_AndStillCompiles()
    {
        var program = CSharpSyntaxTree.ParseText("""
            using System;
            using System.Collections.Generic;

            var builder = new List<int>();
            builder.Add(1);
            var app = builder.Count;
            if (app > 5) return;
            Console.WriteLine(app);
            """, path: "/svc/Program.cs");
        var compilation = CSharpCompilation.Create(
            "Svc",
            [program],
            [.. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Where(path => Path.GetFileName(path) is "System.Runtime.dll" or "System.Private.CoreLib.dll" or "System.Collections.dll" or "System.Console.dll").Select(path => MetadataReference.CreateFromFile(path))],
            new CSharpCompilationOptions(OutputKind.ConsoleApplication));

        var (instrumented, marks) = StatementFacts.Instrument(compilation, CancellationToken.None);
        var text = instrumented.SyntaxTrees.Single().ToString();

        await Assert.That(marks).IsEqualTo(5);
        await Assert.That(text).Contains("Invoke(\"/svc/Program.cs|begin\"");
        await Assert.That(text.Split("FusionModules.Mark").Length - 1).IsEqualTo(6);
        await Assert.That(instrumented.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)).IsEmpty();
    }

    [Test]
    public async Task ThePipelineInAnotherOrder_IsADifference()
    {
        var before = Document(Host("catalog", []));
        before.Hosts[0].Runtime!.Pipeline = ["Cors", "Authentication"];
        var after = Document(Host("catalog", []));
        after.Hosts[0].Runtime!.Pipeline = ["Authentication", "Cors"];

        await Assert.That(Comparison.Compare(before, after).Hosts.Single().Differences).IsEquivalentTo(["pipeline: Cors > Authentication -> Authentication > Cors"]);
    }

    [Test]
    public async Task TheSameRegistrationsInAnotherOrder_AreADifference()
    {
        var before = Document(Host("catalog", [], Service("Catalog.IStep", "Catalog.First", assembly: "Catalog"), Service("Catalog.IStep", "Catalog.Second", assembly: "Catalog")));
        var after = Document(Host("catalog", [], Service("Catalog.IStep", "Catalog.Second", assembly: "Catalog"), Service("Catalog.IStep", "Catalog.First", assembly: "Catalog")));

        await Assert.That(Comparison.Compare(before, after).Hosts.Single().Differences).Contains(
            "registration order of Catalog.IStep: Singleton Catalog.First (Catalog), Singleton Catalog.Second (Catalog) -> Singleton Catalog.Second (Catalog), Singleton Catalog.First (Catalog)");
    }

    /// <summary>The routing WebApplication added by itself, written out by the conversion at the pipeline's head, is no difference; anywhere else it is.</summary>
    [Test]
    [Arguments("pipeline: Cors -> Microsoft.AspNetCore.Routing.EndpointRoutingMiddleware > Microsoft.AspNetCore.Authorization.AuthorizationMiddlewareInternal > Cors", true)]
    [Arguments("pipeline:  -> Microsoft.AspNetCore.Routing.EndpointRoutingMiddleware", true)]
    [Arguments("pipeline: Cors > Microsoft.AspNetCore.Authentication.AuthenticationMiddleware -> Microsoft.AspNetCore.Routing.EndpointRoutingMiddleware > Cors > Microsoft.AspNetCore.Authentication.AuthenticationMiddleware", true)]
    [Arguments("pipeline: Cors > Microsoft.AspNetCore.Authentication.AuthenticationMiddleware -> Microsoft.AspNetCore.Routing.EndpointRoutingMiddleware > Microsoft.AspNetCore.Authentication.AuthenticationMiddleware > Cors", false)]
    [Arguments("pipeline: Cors -> Cors > Microsoft.AspNetCore.Routing.EndpointRoutingMiddleware", false)]
    [Arguments("pipeline: Microsoft.AspNetCore.Routing.EndpointRoutingMiddleware > Cors -> Microsoft.AspNetCore.Routing.EndpointRoutingMiddleware > Cors > Gzip", false)]
    public async Task RoutingMadeExplicit_OnlyAtTheHead(string difference, bool expected) =>
        await Assert.That(Converter.RoutingMadeExplicit(difference)).IsEqualTo(expected);

    /// <summary>booking-modular-monolith: its migrations stopped it; now it starts, and its routing is written out as well.</summary>
    [Test]
    [Arguments("pipeline: Cors -> Microsoft.AspNetCore.Routing.EndpointRoutingMiddleware > Cors > Gzip", true)]
    [Arguments("pipeline: Cors -> Microsoft.AspNetCore.Routing.EndpointRoutingMiddleware > Gzip > Cors", false)]
    public async Task RoutingMadeExplicit_OfAProgramThatGrewOn_IsToldApart(string difference, bool expected)
    {
        await Assert.That(Converter.RoutingMadeExplicit(difference, grewOn: true)).IsEqualTo(expected);
        await Assert.That(Converter.RoutingMadeExplicit(difference)).IsFalse();
    }

    /// <summary>A host that now starts runs the program on past where it stopped: only more after the same pipeline.</summary>
    [Test]
    [Arguments("pipeline: Swagger -> Swagger > HttpsRedirection", true)]
    [Arguments("pipeline: Swagger > Cors -> Swagger > HttpsRedirection > Cors", false)]
    public async Task APipelineThatGrewOn_IsToldApart(string difference, bool expected) =>
        await Assert.That(Converter.PipelineGrewOn(difference)).IsEqualTo(expected);
}
