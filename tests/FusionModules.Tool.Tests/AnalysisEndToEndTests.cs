namespace FusionModules.Tool.Tests;

/// <summary>
/// evaluate over real projects: MSBuild's compiler arguments read into compilations,
/// and, for the samples, the probe's inventory under the walk.
/// </summary>
[NotInParallel("samples")]
public class AnalysisEndToEndTests
{
    private static string WorkDirectory(string name) => TestSupport.WorkDirectory(name);

    private static string Sample06 => Path.Combine(Fixture.RepositoryRoot, "samples", "06-transports", "Host", "Host.csproj");

    /// <summary>
    /// The notes, but those on the SDK's own generators (Razor, the ASP.NET Core ones): whether the tool's Roslyn loads them
    /// depends on the SDK the machine has, and what the tests look at is the rest.
    /// </summary>
    private static IEnumerable<string> NotesButTheSdksGenerators(Analysis analysis) =>
        analysis.Notes.Where(note => !note.Contains("source generator Microsoft.", StringComparison.Ordinal));

    [Test]
    public async Task FromTheSourceAlone_NothingIsBuilt_AndAProjectReferenceIsTheOtherProjectsSource()
    {
        using var fixture = new Fixture(
            ("Shop.slnx", Fixture.Solution("Web/Web.csproj", "Core/Core.csproj", "Web.Tests/Web.Tests.csproj")),
            ("Core/Core.csproj", Fixture.Project()),
            ("Core/Pricing/PriceList.cs", """
                namespace Core.Pricing;

                public class PriceList
                {
                    private readonly Dictionary<string, decimal> prices = new();

                    public decimal Of(string item) => prices.GetValueOrDefault(item);

                    public void Set(string item, decimal price) => prices[item] = price;
                }
                """),
            ("Shared/Tags.cs", """
                namespace Shared;

                internal static class Tags
                {
                    public static string Of(string item) => item.ToUpperInvariant();
                }
                """),
            ("Web/Web.csproj", Fixture.Executable(body: """
                  <ItemGroup>
                    <ProjectReference Include="../Core/Core.csproj" />
                    <Compile Include="../Shared/Tags.cs" Link="Linked/Tags.cs" />
                  </ItemGroup>
                """)),
            ("Web/Program.cs", """
                using Core.Pricing;

                var builder = WebApplication.CreateBuilder(args);
                builder.Services.AddSingleton<PriceList>();
                var app = builder.Build();
                app.MapGet("/prices/{item}", (PriceList prices, string item) => $"{Shared.Tags.Of(item)}: {prices.Of(item)}");
                app.Run();
                """),
            ("Web.Tests/Web.Tests.csproj", Fixture.Project(body: """
                  <PropertyGroup>
                    <IsTestProject>true</IsTestProject>
                  </PropertyGroup>
                  <ItemGroup>
                    <ProjectReference Include="../Web/Web.csproj" />
                  </ItemGroup>
                """)),
            ("Web.Tests/Tests.cs", "public class Tests { }"));

        var options = CommandLine.Evaluate().Of([fixture["Shop.slnx"], "--no-inventory", "-q", "--work-dir", fixture["work"]]);
        var analysis = await Analyzer.RunAsync(options, _ => { }, _ => { });

        // The test project is left out, and said: whether it is an Exe (after its restore) or not (before) makes no difference.
        await Assert.That(NotesButTheSdksGenerators(analysis)).IsEquivalentTo(["Web.Tests is left out: a test project (--include-tests reads it)."]);
        await Assert.That(analysis.Graph.Projects.Keys).IsEquivalentTo(["Core", "Web"]);
        await Assert.That(analysis.Graph.Projects["Web"].References).IsEquivalentTo(["Core"]);
        await Assert.That(analysis.Hosts.Single().State).IsEqualTo("static");

        // The lambda is the entry, and it reaches Core's method: Core was never built, its source is the reference.
        var graph = analysis.Graph;
        await Assert.That(analysis.Reach.Entries.Select(e => graph[e].Name)).IsEquivalentTo(["Program.<Main>$ → MapGet /prices/{item}"]);
        await Assert.That(analysis.Reach.Reached[graph.Node("Core.Pricing.PriceList.Of")]).IsTrue();
        await Assert.That(analysis.Reach.Reached[graph.Node("Core.Pricing.PriceList.Set")]).IsFalse();
        await Assert.That(File.Exists(fixture["Core/bin/Debug/net10.0/Core.dll"])).IsFalse();
        await Assert.That(Directory.Exists(fixture["Core/obj"])).IsFalse();

        // A file compiled from outside the project is where the project shows it; what the build writes declares no type here, so no node is in it.
        await Assert.That(analysis.Forest.Nodes.Select(n => n.Path)).Contains("Web/Linked/Tags.cs#Shared.Tags");
        await Assert.That(analysis.Forest.Nodes.Select(n => n.Path)).Contains("Core/Pricing/PriceList.cs#Core.Pricing.PriceList");
        await Assert.That(graph.GeneratedFiles).IsGreaterThan(0);
        await Assert.That(graph.Nodes.Any(n => n.File.Contains("obj/") || n.File.EndsWith(".g.cs", StringComparison.Ordinal))).IsFalse();

        // The projects' level has both; the report is written where it is asked.
        var document = Evaluate.Report(analysis, options);
        await Assert.That(document.Levels[0].Profile.Modules).IsEqualTo(2);
        await Reports.WriteAsync([], fixture["out"], Evaluate.FileName, document, writer => EvaluateWriter.Write(writer, document, options.Detail), _ => { });
        await Assert.That((await Evaluate.ReadAsync(fixture["out"])).Totals.Links).IsEqualTo(document.Totals.Links);
        await Assert.That(await File.ReadAllTextAsync(fixture["out/evaluate.md"])).StartsWith("# Evaluation of Shop.slnx");
    }

    [Test]
    public async Task WithTheInventoryOff_EvaluateWritesNothingIntoTheSolutionsTree_NotEvenTheRestores()
    {
        using var fixture = new Fixture(
            ("Shop.slnx", Fixture.Solution("Web/Web.csproj", "Core/Core.csproj")),
            ("Core/Core.csproj", Fixture.Project()),
            ("Core/Prices.cs", "namespace Core; public class Prices { public decimal Of(string item) => 1m; }"),
            ("Web/Web.csproj", Fixture.Executable(body: """<ItemGroup><ProjectReference Include="../Core/Core.csproj" /></ItemGroup>""")),
            ("Web/Program.cs", "var app = WebApplication.CreateBuilder(args).Build(); app.MapGet(\"/\", (Core.Prices prices) => prices.Of(\"a\").ToString()); app.Run();"));
        string[] Tree() => [.. Directory.EnumerateFileSystemEntries(fixture.Root, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(fixture.Root, f)).Order(StringComparer.Ordinal)];
        var before = Tree();
        var options = CommandLine.Evaluate().Of([fixture["Shop.slnx"], "--no-inventory", "-q", "--work-dir", WorkDirectory("tree-" + Path.GetFileName(fixture.Root))]);

        var analysis = await Analyzer.RunAsync(options, _ => { }, _ => { });

        await Assert.That(analysis.Graph.Projects.Keys).IsEquivalentTo(["Core", "Web"]);
        await Assert.That(Tree()).IsEquivalentTo(before);
    }

    [Test]
    public async Task WithAnInventory_TheContainerSaysWhereAnInterfaceCallGoes_AndGeneratedCodeIsCompiledIn()
    {
        var options = CommandLine.Evaluate().Of([Sample06, "--probe", "-q", "--work-dir", WorkDirectory("sample06-evaluate"), "--launch-profile", "Merged", "--timeout", "60"]);

        var analysis = await Analyzer.RunAsync(options, _ => { }, _ => { });
        var graph = analysis.Graph;

        await Assert.That(analysis.Hosts.Single().State).IsEqualTo("complete");
        await Assert.That(NotesButTheSdksGenerators(analysis)).IsEmpty();
        // Checkout asks IPricing; with CheckoutModule;PricingModule loaded, the container gives it Pricing, not the HTTP client.
        await Assert.That(analysis.Reach.ResolvedByContainer).IsEqualTo(1);
        await Assert.That(analysis.Reach.Reached[graph.Node("PricingModule.Pricing.QuoteAsync")]).IsTrue();
        await Assert.That(graph.Nodes.Where(n => n.Project == "PricingClientModule" && n.Kind != NodeKind.Type).Any(n => analysis.Reach.Reached[graph.Nodes.IndexOf(n)] && n.Entry is null)).IsFalse();
        // The host's Program calls ValidateModules(), which FusionModules' generator writes: without it the
        // host's own endpoint would not resolve, and the inventory's entry for it would land on Main.
        await Assert.That(analysis.Reach.Entries.Select(e => graph[e].Name)).Contains("Program.<Main>$ → MapGet /");
        await Assert.That(graph[graph.Node("Program.<Main>$")].Entry).IsNull();
        await Assert.That(graph.Projects.Values.Where(p => p.IsModule).Select(p => p.Name)).Contains("CheckoutModule");
    }
}
