using System.Text.Json;
using FusionModules.Tool.Probe;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace FusionModules.Tool.Tests;

/// <summary>
/// evaluate over every kind of project: a solution of libraries only, a console program beside a web host, a client
/// application, Azure Functions, a language that is not C#, a host the probe cannot run, a solution of tests only.
/// What is entered and where that is said, never an empty report and never a project dropped without a word.
/// </summary>
[ParallelLimiter<EndToEndLimit>]
public class AnyProjectTests
{
    private const string Library = """
        namespace Offer;

        public class Greeter
        {
            public string Greet(string name) => Format(name);

            private static string Format(string name) => $"Hello, {name}";
        }

        public record Greeting(string Text);

        internal class Unseen
        {
            public void Hidden() { }
        }
        """;

    private static async Task<(Analysis Analysis, EvaluateOptions Options)> AnalyseAsync(Fixture fixture, string solution, params string[] more)
    {
        var options = CommandLine.Evaluate().Of([fixture[solution], .. more.Contains("--inventory") ? [] : (string[])["--no-inventory"], "-q", "--work-dir", TestSupport.WorkDirectory("any-" + Path.GetFileName(fixture.Root)), .. more]);
        return (await Analyzer.RunAsync(options, _ => { }, _ => { }), options);
    }

    private static (string Markdown, string Json) Written(Analysis analysis, EvaluateOptions options)
    {
        var document = Evaluate.Report(analysis, options);
        document.GeneratedAtUtc = default;
        using var writer = new StringWriter { NewLine = "\n" };
        EvaluateWriter.Write(writer, document, options.Detail);
        return (writer.ToString(), JsonSerializer.Serialize(document, JsonFormat.Options));
    }

    private static IEnumerable<string> EntriesOf(Analysis analysis, string kind) =>
        analysis.Reach.Entries.Select(e => analysis.Graph[e]).Where(n => n.Entry == kind).Select(n => n.Name).Order(StringComparer.Ordinal);

    [Test]
    public async Task LibrariesOnly_TheOpenMembersOfTheLibrariesNothingReferences_AreTheEntries_AndTheReportSaysSo()
    {
        using var fixture = new Fixture(
            ("Libs.slnx", Fixture.Solution("Offer/Offer.csproj", "Core/Core.csproj", "Offer.Tests/Offer.Tests.csproj")),
            ("Offer/Offer.csproj", Fixture.Project(body: """<ItemGroup><ProjectReference Include="../Core/Core.csproj" /></ItemGroup>""")),
            ("Offer/Greeter.cs", Library),
            ("Core/Core.csproj", Fixture.Project()),
            ("Core/Words.cs", "namespace Core; public static class Words { public static string Join(string a, string b) => a + b; public static void Unused() { } }"),
            ("Offer.Tests/Offer.Tests.csproj", Fixture.Project(body: """<PropertyGroup><IsTestProject>true</IsTestProject></PropertyGroup><ItemGroup><ProjectReference Include="../Offer/Offer.csproj" /></ItemGroup>""")),
            ("Offer.Tests/Tests.cs", "public class Tests { }"));

        var (analysis, options) = await AnalyseAsync(fixture, "Libs.slnx");

        // Offer is the surface: nothing but its own test references it. Core is referenced by Offer, and is not.
        await Assert.That(analysis.Surface).IsEquivalentTo(["Offer"]);
        await Assert.That(EntriesOf(analysis, "public-api")).IsEquivalentTo(["Offer.Greeter.Greet", "Offer.Greeting.ctor"]);
        await Assert.That(analysis.Graph.Projects.Keys).IsEquivalentTo(["Core", "Offer"]);
        // What the open member reaches is measured; what nobody reaches is not.
        await Assert.That(analysis.Reach.Reached[analysis.Graph.Node("Offer.Greeter.Format")]).IsTrue();
        await Assert.That(analysis.Reach.Reached[analysis.Graph.Node("Core.Words.Unused")]).IsFalse();
        await Assert.That(analysis.Forest.LeafOf.Count).IsGreaterThan(0);

        var (markdown, json) = Written(analysis, options);
        await Assert.That(markdown).Contains("public-api: the open members of the open types of Offer");
        await Assert.That(markdown).Contains("By project: Offer 2.");
        await Assert.That(json).Contains("\"public-api\"");
    }

    [Test]
    public async Task OfTheLibrariesNothingUses_OnlyThePackableOnesOfferEntries_TheOthersAreReadAndTheReportSaysSo()
    {
        using var fixture = new Fixture(
            ("Libs.slnx", Fixture.Solution("Offer/Offer.csproj", "Tools/Tools.csproj")),
            ("Offer/Offer.csproj", Fixture.Project()),
            ("Offer/Greeter.cs", Library),
            ("Tools/Tools.csproj", Fixture.Project(body: "<PropertyGroup><IsPackable>false</IsPackable></PropertyGroup>")),
            ("Tools/Scripts.cs", "namespace Tools; public static class Scripts { public static int Run() => Helper.Value(); }\ninternal static class Helper { public static int Value() => 1; }"));

        var (analysis, options) = await AnalyseAsync(fixture, "Libs.slnx");
        var (markdown, _) = Written(analysis, options);

        // The one that is shipped is the surface. The one that is not is read, has no entry of its own, and its types are not reached.
        await Assert.That(analysis.Surface).IsEquivalentTo(["Offer"]);
        await Assert.That(EntriesOf(analysis, "public-api").Where(e => e.StartsWith("Tools.", StringComparison.Ordinal))).IsEmpty();
        await Assert.That(analysis.Graph.Projects.Keys).IsEquivalentTo(["Offer", "Tools"]);
        await Assert.That(analysis.Reach.Reached[analysis.Graph.Node("Tools.Scripts.Run")]).IsFalse();
        await Assert.That(markdown).Contains("Tools: a library that is not packable and that nothing in the solution uses");
        await Assert.That(markdown).Contains("Tools/Scripts.cs#Tools.Scripts");
    }

    [Test]
    public async Task ASolutionOfLibrariesNoneOfWhichIsPackable_HasNoEntry_AndSaysWhatThatMeans()
    {
        using var fixture = new Fixture(
            ("Libs.slnx", Fixture.Solution("Tools/Tools.csproj")),
            ("Tools/Tools.csproj", Fixture.Project(body: "<PropertyGroup><IsPackable>false</IsPackable></PropertyGroup>")),
            ("Tools/Scripts.cs", "namespace Tools; public static class Scripts { public static int Run() => 1; }"));

        var (analysis, options) = await AnalyseAsync(fixture, "Libs.slnx");
        var (markdown, json) = Written(analysis, options);

        // Not an error: no entry, and the report says why, and the code is not reached.
        await Assert.That(analysis.Reach.Entries).IsEmpty();
        await Assert.That(markdown).Contains("None: nothing in the code is entered. A solution with no program is entered at the open members of its libraries that are packable (IsPackable), and Tools is not.");
        await Assert.That(markdown).Contains("Tools/Scripts.cs#Tools.Scripts");
        await Assert.That(json).Contains("\"notPackable\"");
    }

    [Test]
    public async Task SeveralKindsAtOnce_ADatabaseHostAConsoleToolAndALibraryNobodyUses_AreEntriesOfOneGraph_ByKindAndByProject_AndTwoRunsAreTheSame()
    {
        using var fixture = new Fixture(
            ("Mixed.slnx", Fixture.Solution("Web/Web.csproj", "Tool/Tool.csproj", "Offer/Offer.csproj", "Core/Core.csproj")),
            ("Core/Core.csproj", Fixture.Project()),
            ("Core/Prices.cs", "namespace Core; public class Prices { public decimal Of(string item) => 1m; }"),
            ("Web/Web.csproj", Fixture.Executable(body: """<ItemGroup><ProjectReference Include="../Core/Core.csproj" /></ItemGroup>""")),
            ("Web/Program.cs", "var app = WebApplication.CreateBuilder(args).Build(); app.MapGet(\"/\", (Core.Prices prices) => prices.Of(\"a\").ToString()); app.Run();"),
            ("Tool/Tool.csproj", Fixture.Executable(sdk: "Microsoft.NET.Sdk", body: """<ItemGroup><ProjectReference Include="../Core/Core.csproj" /></ItemGroup>""")),
            ("Tool/Program.cs", "var prices = new Core.Prices(); Console.WriteLine(Report.Of(prices));\npublic static class Report { public static string Of(Core.Prices prices) => prices.Of(\"b\").ToString(); }"),
            ("Offer/Offer.csproj", Fixture.Project()),
            ("Offer/Greeter.cs", Library));

        var (analysis, options) = await AnalyseAsync(fixture, "Mixed.slnx");

        await Assert.That(EntriesOf(analysis, "endpoint")).IsEquivalentTo(["Program.<Main>$ → MapGet /"]);
        // The tool's Main is an entry beside the host's endpoint; the host's own Main is wiring and is not.
        await Assert.That(analysis.Mains.Select(m => analysis.Graph[m].Project)).IsEquivalentTo(["Tool"]);
        await Assert.That(analysis.MainsAlways.Select(m => analysis.Graph[m].Project)).IsEquivalentTo(["Tool"]);
        await Assert.That(analysis.Surface).IsEquivalentTo(["Offer"]);
        await Assert.That(EntriesOf(analysis, "public-api")).IsNotEmpty();
        await Assert.That(analysis.Graph.Projects.Keys).IsEquivalentTo(["Core", "Offer", "Tool", "Web"]);

        var (markdown, json) = Written(analysis, options);
        await Assert.That(markdown).Contains("main: Tool — a console or client program is entered at its Main");
        await Assert.That(markdown).Contains("public-api: the open members of the open types of Offer");
        await Assert.That(markdown).Contains("By project: Offer 2, Tool 1, Web 1.");

        // The inventory taken before, as a file: it has no host for the library, and that is not an error.
        var inventory = await Fixture.StaticInventoryAsync(fixture["Mixed.slnx"]);
        fixture.Write("inventory.json", JsonSerializer.Serialize(inventory, JsonFormat.Options));
        var (fromFile, fileOptions) = await AnalyseAsync(fixture, "Mixed.slnx", "--inventory", fixture["inventory.json"]);
        await Assert.That(fromFile.Hosts.Select(h => h.Project)).IsEquivalentTo(inventory.Hosts.Select(h => h.Project));
        await Assert.That(EntriesOf(fromFile, "public-api")).IsEquivalentTo(EntriesOf(analysis, "public-api"));

        // Two runs give the same report.
        var (again, againOptions) = await AnalyseAsync(fixture, "Mixed.slnx");
        await Assert.That(Written(again, againOptions)).IsEqualTo((markdown, json));
    }

    [Test]
    public async Task AnInventoryFileOlderThanTheCode_IsSaidFirst_ByFile_AndTestsDoNotMakeItOlder()
    {
        using var fixture = new Fixture(
            ("Shop.slnx", Fixture.Solution("Web/Web.csproj", "Core/Core.csproj", "Core.Tests/Core.Tests.csproj")),
            ("Web/Web.csproj", Fixture.Executable(body: """<ItemGroup><ProjectReference Include="../Core/Core.csproj" /></ItemGroup>""")),
            ("Web/Program.cs", "var app = WebApplication.CreateBuilder(args).Build();\napp.MapGet(\"/\", () => Core.Words.Hello());\napp.Run();"),
            ("Core/Core.csproj", Fixture.Project()),
            ("Core/Words.cs", "namespace Core; public static class Words { public static string Hello() => \"Hello\"; }"),
            ("Core.Tests/Core.Tests.csproj", Fixture.Project(body: """<PropertyGroup><IsTestProject>true</IsTestProject></PropertyGroup><ItemGroup><ProjectReference Include="../Core/Core.csproj" /></ItemGroup>""")),
            ("Core.Tests/Tests.cs", "public class Tests { }"));
        // Of the solution, and of one project: Core is beside its folder then, not under it.
        foreach (var input in new[] { "Shop.slnx", "Web/Web.csproj" })
        {
            var inventory = await Fixture.StaticInventoryAsync(fixture[input]);
            fixture.Write("inventory.json", JsonSerializer.Serialize(inventory, JsonFormat.Options));
            fixture.Write("Core.Tests/Tests.cs", $"public class Tests {{ /* {input} */ }}");
            var (fresh, _) = await AnalyseAsync(fixture, input, "--inventory", fixture["inventory.json"]);
            await Assert.That(fresh.Notes.Where(n => n.StartsWith(ReportSummary.StaleInventory, StringComparison.Ordinal))).IsEmpty();

            fixture.Write("Core/Words.cs", $"namespace Core; public static class Words {{ public static string Hello() => \"{input}\"; }}");
            var (stale, options) = await AnalyseAsync(fixture, input, "--inventory", fixture["inventory.json"]);
            var first = Evaluate.Report(stale, options).Summary!.Findings[0];
            await Assert.That(first.Kind).IsEqualTo("stale-inventory");
            await Assert.That(first.Text).Contains(input == "Shop.slnx" ? "1 file changed since (Core/Words.cs)" : "1 file changed since (../Core/Words.cs)");
            await Assert.That(ReportSummary.OfWhatWasNotRead(stale.Notes)).Contains(first.Text);

            // One taken by an earlier version has no hash of a file beside the root: nothing is said of those.
            foreach (var beside in inventory.Sources!.Keys.Where(ProcessFacts.IsOutside).ToList())
            {
                inventory.Sources.Remove(beside);
            }

            await Assert.That(Analyzer.StaleNote(inventory) is null).IsEqualTo(input != "Shop.slnx");
        }
    }

    [Test]
    public async Task AConsoleProgramBesideAWebHost_IsEnteredAtItsMain_AndASolutionOfOneProgramStillSaysSo()
    {
        using var fixture = new Fixture(
            ("Tool.slnx", Fixture.Solution("Tool/Tool.csproj")),
            ("Tool/Tool.csproj", Fixture.Executable(sdk: "Microsoft.NET.Sdk")),
            ("Tool/Program.cs", "Console.WriteLine(Work.Run());\npublic static class Work { public static int Run() => 1; }"));

        var (analysis, options) = await AnalyseAsync(fixture, "Tool.slnx");

        await Assert.That(analysis.Mains.Select(m => analysis.Graph[m].Project)).IsEquivalentTo(["Tool"]);
        await Assert.That(analysis.Reach.Reached[analysis.Graph.Node("Work.Run")]).IsTrue();
        await Assert.That(Written(analysis, options).Markdown).Contains("Entered at Main: Tool.");
    }

    [Test]
    public async Task GeneratedCode_IsMeasuredLikeTheRest_WhatItCallsIsReached_AndTheFrameworkStandInsAreNot()
    {
        var analysis = Code.Analyze(
        [
            Code.Program("App", [],
                ("Program.cs", "System.Console.WriteLine(Maps.Run());"),
                ("Helper.cs", "public static class Helper { public static string Used() => \"a\"; public static string Unused() => \"b\"; }"),
                ("obj/Maps.g.cs", """
                    // <auto-generated/>
                    [System.CodeDom.Compiler.GeneratedCode("gen", "1.0")]
                    public static class Maps { public static string Run() => Helper.Used(); }
                    """),
                ("obj/Polyfill.g.cs", "namespace System.Runtime.CompilerServices { internal static class Polyfill { public static void Touch() { } } }")),
        ]);
        var graph = analysis.Graph;

        await Assert.That(graph.GeneratedFiles).IsGreaterThanOrEqualTo(2);
        await Assert.That(graph[graph.Node("Maps.Run")].File).IsEqualTo("obj/Maps.g.cs");
        await Assert.That(analysis.Reach.Reached[graph.Node("Maps.Run")]).IsTrue();
        await Assert.That(analysis.Reach.Reached[graph.Node("Helper.Used")]).IsTrue();
        await Assert.That(analysis.Reach.Reached[graph.Node("Helper.Unused")]).IsFalse();
        await Assert.That(graph.Nodes.Any(n => n.Name.StartsWith("System.Runtime.CompilerServices.", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task ASourceGeneratorOfTheSolution_IsBuiltIntoTheWorkDirectory_AndWhatItWritesIsMeasured_WithTheInventoryOff()
    {
        using var fixture = new Fixture(
            ("Gen.slnx", Fixture.Solution("App/App.csproj", "Gen/Gen.csproj")),
            ("Gen/Gen.csproj", Fixture.Project(body: """<ItemGroup><PackageReference Include="Microsoft.CodeAnalysis.CSharp" Version="5.3.0" PrivateAssets="all" /></ItemGroup>""")),
            ("Gen/HelloGenerator.cs", """
                using Microsoft.CodeAnalysis;

                namespace Gen;

                [Generator]
                public class HelloGenerator : IIncrementalGenerator
                {
                    public void Initialize(IncrementalGeneratorInitializationContext context) =>
                        context.RegisterPostInitializationOutput(c => c.AddSource("Generated.g.cs", "namespace App { public static class Generated { public static string Hello() => Helper.Used(); } }"));
                }
                """),
            ("App/App.csproj", Fixture.Executable(sdk: "Microsoft.NET.Sdk", body: """<ItemGroup><ProjectReference Include="../Gen/Gen.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" /></ItemGroup>""")),
            ("App/Program.cs", "Console.WriteLine(App.Generated.Hello());"),
            ("App/Helper.cs", "namespace App; public static class Helper { public static string Used() => \"a\"; public static string Unused() => \"b\"; }"));

        var (analysis, _) = await AnalyseAsync(fixture, "Gen.slnx");
        var graph = analysis.Graph;

        await Assert.That(analysis.Notes).IsEmpty();
        await Assert.That(graph.GeneratedFiles).IsGreaterThan(0);
        await Assert.That(graph[graph.Node("App.Generated.Hello")].File).StartsWith("obj/generated/");
        await Assert.That(analysis.Reach.Reached[graph.Node("App.Generated.Hello")]).IsTrue();
        await Assert.That(analysis.Reach.Reached[graph.Node("App.Helper.Used")]).IsTrue();
        await Assert.That(analysis.Reach.Reached[graph.Node("App.Helper.Unused")]).IsFalse();
        // The generator was built where the analysis keeps its own files, not in the solution's tree.
        await Assert.That(Directory.Exists(fixture["Gen/bin"])).IsFalse();
        await Assert.That(Directory.Exists(fixture["Gen/obj"])).IsFalse();
    }

    [Test]
    public async Task ASourceGeneratorWithResources_HasTheirClassAndWhatIsEmbedded_AsTheyAreNow()
    {
        static string Resx(string more) => $"""<root><resheader name="resmimetype"><value>text/microsoft-resx</value></resheader><resheader name="version"><value>2.0</value></resheader><resheader name="reader"><value>System.Resources.ResXResourceReader, System.Windows.Forms</value></resheader><resheader name="writer"><value>System.Resources.ResXResourceWriter, System.Windows.Forms</value></resheader><data name="Name" xml:space="preserve"><value>Hello</value></data>{more}</root>""";
        using var fixture = new Fixture(
            ("Gen.slnx", Fixture.Solution("App/App.csproj", "Gen/Gen.csproj")),
            ("Gen/Gen.csproj", Fixture.Project(body: """
                <ItemGroup>
                  <PackageReference Include="Microsoft.CodeAnalysis.CSharp" Version="5.3.0" PrivateAssets="all" />
                  <EmbeddedResource Include="Template.txt" LogicalName="Template" />
                  <EmbeddedResource Update="Texts.resx" StronglyTypedFileName="$(IntermediateOutputPath)Texts.Designer.cs" StronglyTypedLanguage="CSharp" StronglyTypedNamespace="Gen" StronglyTypedClassName="Texts" />
                </ItemGroup>
                """)),
            ("Gen/Texts.resx", Resx("")),
            ("Gen/Template.txt", "namespace App { public static class Generated { public static string NAME() => Helper.Used(); } }"),
            ("Gen/HelloGenerator.cs", """
                using System.IO;
                using Microsoft.CodeAnalysis;

                namespace Gen;

                [Generator]
                public class HelloGenerator : IIncrementalGenerator
                {
                    public void Initialize(IncrementalGeneratorInitializationContext context) => context.RegisterPostInitializationOutput(c =>
                    {
                        using var template = new StreamReader(typeof(HelloGenerator).Assembly.GetManifestResourceStream("Template")!);
                        c.AddSource("Generated.g.cs", template.ReadToEnd().Replace("NAME", Texts.Name));
                    });
                }
                """),
            ("App/App.csproj", Fixture.Executable(sdk: "Microsoft.NET.Sdk", body: """<ItemGroup><ProjectReference Include="../Gen/Gen.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" /></ItemGroup>""")),
            ("App/Program.cs", "Console.WriteLine(App.Generated.Hello());"),
            ("App/Helper.cs", "namespace App; public static class Helper { public static string Used() => \"a\"; }"));

        var (analysis, _) = await AnalyseAsync(fixture, "Gen.slnx");
        await Assert.That(analysis.Notes).IsEmpty();
        await Assert.That(analysis.Reach.Reached[analysis.Graph.Node("App.Generated.Hello")]).IsTrue();
        await Assert.That(analysis.Reach.Reached[analysis.Graph.Node("App.Helper.Used")]).IsTrue();
        await Assert.That(Directory.Exists(fixture["Gen/obj"])).IsFalse();

        // The answer of the first run is kept, and the .resx has changed: its class is made again.
        fixture.Write("Gen/Texts.resx", Resx("""<data name="Second" xml:space="preserve"><value>x</value></data>"""));
        fixture.Write("Gen/Use.cs", "namespace Gen; public static class Use { public static string It() => Texts.Second; }");
        var (again, _) = await AnalyseAsync(fixture, "Gen.slnx");
        await Assert.That(again.Notes).IsEmpty();
        await Assert.That(again.Reach.Reached[again.Graph.Node("App.Helper.Used")]).IsTrue();
    }

    [Test]
    public async Task ASourceGeneratorOfTheSolutionThatDoesNotCompile_IsSaidWithTheFirstErrorInOrdinalOrder()
    {
        using var fixture = new Fixture(
            ("Gen.slnx", Fixture.Solution("App/App.csproj", "Gen/Gen.csproj")),
            ("Gen/Gen.csproj", Fixture.Project(body: """<ItemGroup><PackageReference Include="Microsoft.CodeAnalysis.CSharp" Version="5.3.0" PrivateAssets="all" /></ItemGroup>""")),
            ("Gen/Z.cs", "namespace Gen; public class Z { public int One() => OnlyInZ(); }"),
            ("Gen/A.cs", "namespace Gen; public class A { public int One() => OnlyInA(); }"),
            ("App/App.csproj", Fixture.Executable(sdk: "Microsoft.NET.Sdk", body: """<ItemGroup><ProjectReference Include="../Gen/Gen.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" /></ItemGroup>""")),
            ("App/Program.cs", "System.Console.WriteLine(1);"));

        var (analysis, _) = await AnalyseAsync(fixture, "Gen.slnx");

        var note = analysis.Notes.Single(n => n.Contains("does not compile", StringComparison.Ordinal));
        await Assert.That(note).Contains("A.cs");
        await Assert.That(note).DoesNotContain("Z.cs");
    }

    [Test]
    public async Task AProjectThatCannotBeRead_IsNotTakenForATestProjectOfTheSameName()
    {
        using var fixture = new Fixture(
            ("Same.slnx", Fixture.Solution("src/Core/Core.csproj", "src/App/App.csproj", "test/Core/Core.csproj")),
            ("src/Core/Core.csproj", Fixture.Executable(sdk: "Microsoft.NET.Sdk", body: """<Target Name="Boom" BeforeTargets="CoreCompile"><Error Text="the build of the project fails" /></Target>""")),
            ("src/Core/Program.cs", "System.Console.WriteLine(1);"),
            ("src/App/App.csproj", Fixture.Executable(sdk: "Microsoft.NET.Sdk")),
            ("src/App/Program.cs", "System.Console.WriteLine(2);"),
            ("test/Core/Core.csproj", Fixture.Executable(sdk: "Microsoft.NET.Sdk", body: """<PropertyGroup><IsTestProject>true</IsTestProject></PropertyGroup>""")),
            ("test/Core/Tests.cs", "public class Tests { }"));

        var (analysis, _) = await AnalyseAsync(fixture, "Same.slnx");

        await Assert.That(analysis.Notes.Any(n => n.StartsWith("Not read — src.Core:", StringComparison.Ordinal))).IsTrue();
        await Assert.That(analysis.TestNotes).IsEmpty();
        await Assert.That(analysis.Graph.Projects.Keys).IsEquivalentTo(["App"]);
    }

    [Test]
    public async Task OneFrameworkInTargetFrameworks_IsReadAsAnyOther()
    {
        // OrchardCore writes <TargetFrameworks>$(CommonTargetFrameworks)</TargetFrameworks>, one framework: none of its 253 projects was read,
        // for the build of such a project without a framework chosen has no Compile target.
        using var fixture = new Fixture(
            ("One.slnx", Fixture.Solution("App/App.csproj", "Core/Core.csproj")),
            ("Core/Core.csproj", Fixture.Project().Replace("<TargetFramework>net10.0</TargetFramework>", "<TargetFrameworks>net10.0</TargetFrameworks>", StringComparison.Ordinal)),
            ("Core/Clock.cs", "namespace Core; public static class Clock { public static int Now() => 1; }"),
            ("App/App.csproj", Fixture.Executable(sdk: "Microsoft.NET.Sdk", body: """<ItemGroup><ProjectReference Include="../Core/Core.csproj" /></ItemGroup>""").Replace("<TargetFramework>net10.0</TargetFramework>", "<TargetFrameworks>net10.0</TargetFrameworks>", StringComparison.Ordinal)),
            ("App/Program.cs", "System.Console.WriteLine(Core.Clock.Now());"));

        var (analysis, _) = await AnalyseAsync(fixture, "One.slnx");

        await Assert.That(analysis.Notes.Where(n => n.StartsWith("Not read", StringComparison.Ordinal))).IsEmpty();
        await Assert.That(analysis.Graph.Projects.Keys).IsEquivalentTo(["App", "Core"]);
    }

    /// <summary>
    /// The SDK's own generators are built for the SDK's compiler, which is newer than the tool's whenever the SDK is: Roslyn then
    /// refuses to load them (ReferencesNewerCompiler). The tool's Roslyn must be at least the SDK's (global.json: 11.0.1xx, Razor
    /// built for 5.12); when this test fails with a note naming a newer Microsoft.CodeAnalysis, the tool's package version is what to raise.
    /// </summary>
    [Test]
    public async Task TheRazorGeneratorOfTheSdk_Loads_AndTheComponentItWritesIsInTheGraph()
    {
        using var fixture = new Fixture(
            ("Web.slnx", Fixture.Solution("Web/Web.csproj")),
            ("Web/Web.csproj", Fixture.Executable()),
            ("Web/Program.cs", "var app = WebApplication.CreateBuilder(args).Build(); app.Run();"),
            ("Web/Pages/Counter.razor", "@page \"/counter\"\n<h1>@Message</h1>\n@code { private string Message => \"counter\"; }\n"));

        var (analysis, _) = await AnalyseAsync(fixture, "Web.slnx");

        await Assert.That(analysis.Notes.Where(n => n.Contains("did not load", StringComparison.Ordinal))).IsEmpty();
        await Assert.That(Enumerable.Range(0, analysis.Graph.Count).Any(n => analysis.Graph[n].Name == "Web.Pages.Counter")).IsTrue();
    }

    [Test]
    public async Task ARazorComponent_IsShownAtItsRazorFile_NotAtWhatTheGeneratorWrote()
    {
        using var fixture = new Fixture(
            ("Web.slnx", Fixture.Solution("Web/Web.csproj")),
            ("Web/Web.csproj", Fixture.Executable()),
            ("Web/Program.cs", "var app = WebApplication.CreateBuilder(args).Build(); app.Run();"),
            ("Web/Components/Pages/Counter.razor", "@page \"/counter\"\n<h1>@Message</h1>\n@code { private string Message => \"counter\"; }\n"));

        var (analysis, options) = await AnalyseAsync(fixture, "Web.slnx");
        var counter = analysis.Graph[analysis.Graph.Node("Web.Components.Pages.Counter")];
        var document = Evaluate.Report(analysis, options);

        await Assert.That(counter.File).IsEqualTo("Components/Pages/Counter.razor");
        await Assert.That(counter.Generated).IsFalse();
        await Assert.That(counter.Line).IsEqualTo(0);
        await Assert.That(document.Entries.List.Where(e => e.Kind == "component").Select(e => $"{e.Project}/{e.File}:{e.Line}")).IsEquivalentTo(["Web/Components/Pages/Counter.razor:0"]);
        // In the forest of folders where the author put it, and what the generator wrote beside it is one file under obj, not a copy of the page's folders.
        await Assert.That(document.Forest.Select(n => n.Path)).Contains("Web/Components/Pages/Counter.razor#Web.Components.Pages.Counter");
        await Assert.That(document.Forest.Where(n => n.Path.StartsWith("Web/obj/", StringComparison.Ordinal)).Select(n => n.Depth).DefaultIfEmpty(0).Max()).IsLessThanOrEqualTo(3);
    }

    [Test]
    public async Task WhatAGeneratorWrites_IsOneFileUnderObjGenerated_WhateverFoldersItsHintNameHas()
    {
        await Assert.That(SourceLoader.GeneratedPlace("obj/generated/Asm/Gen.Name/Pages/X_razor.g.cs")).IsEqualTo("obj/generated/Asm.Gen.Name.Pages.X_razor.g.cs");
        await Assert.That(SourceLoader.GeneratedPlace("obj/Proto/Basket.cs")).IsEqualTo("obj/Proto/Basket.cs");
        await Assert.That(SourceLoader.GeneratedPlace("Services/Protos/Basket.cs")).IsEqualTo("Services/Protos/Basket.cs");
    }

    [Test]
    public async Task TheFilesOfAComponent_AreTheAuthorsRazorFile_WhenTheGeneratorNamesOneInTheProject_AndTheDeclarationGoesWithIt()
    {
        var directory = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "proj"));
        var razor = Path.Combine(directory, "Pages", "Counter.razor");
        var elsewhere = Path.Combine(Path.GetTempPath(), "package", "Index.cshtml");
        static SyntaxTree Tree(string path, string text) => CSharpSyntaxTree.ParseText(text, path: path);
        var component = Tree("Asm/Gen/Pages/Counter_razor.g.cs", $"#pragma checksum \"{razor}\" \"{{guid}}\" \"abc\"\n// <auto-generated/>\nclass Counter {{ }}");
        var declaration = Tree("Asm/Gen/Pages/Counter_razor.decl.g.cs", "// <auto-generated/>\nclass Counter { }");
        var view = Tree("Asm/Gen/Index_cshtml.g.cs", $"#pragma checksum \"{elsewhere}\" \"{{guid}}\" \"abc\"\n// <auto-generated/>\nclass Index {{ }}");
        var plain = Tree("Asm/Gen/Other.g.cs", "// <auto-generated/>\nclass Other { }");
        var files = new Dictionary<SyntaxTree, SourceFile>
        {
            [component] = new SourceFile("obj/generated/a", true),
            [declaration] = new SourceFile("obj/generated/b", true),
            [view] = new SourceFile("obj/generated/c", true),
            [plain] = new SourceFile("obj/generated/d", true),
        };

        SourceLoader.PlaceComponents(files, directory, CancellationToken.None);

        await Assert.That(files[component]).IsEqualTo(new SourceFile("Pages/Counter.razor", false, true));
        await Assert.That(files[declaration]).IsEqualTo(new SourceFile("Pages/Counter.razor", false, true));
        await Assert.That(files[view].Generated).IsTrue();
        await Assert.That(files[plain].Generated).IsTrue();
    }

    [Test]
    public async Task TheGeneratorsThatDidNotLoad_AreOneNoteEach_WithTheProjectsThatUseThem()
    {
        var projects = Code.Compile(Code.Library("B", [], ("B.cs", "class B { }")), Code.Library("A", [], ("A.cs", "class A { }")), Code.Library("C", [], ("C.cs", "class C { }")));
        const string newer = "it is built for Microsoft.CodeAnalysis 9.0.0, and the tool reads with 5.12.0";
        projects.Single(p => p.Name == "B").UnloadedGenerators.Add(("Razor.dll", newer));
        projects.Single(p => p.Name == "A").UnloadedGenerators.Add(("Razor.dll", newer));
        projects.Single(p => p.Name == "A").UnloadedGenerators.Add(("Other.dll", "some other reason"));
        projects.Single(p => p.Name == "C").UnloadedGenerators.Add(("Razor.dll", "some other reason"));

        var notes = Analyzer.UnloadedGeneratorNotes(projects).ToList();

        await Assert.That(notes).IsEquivalentTo(
        [
            "The source generator Other.dll did not load (some other reason): what it writes is not read in project A.",
            $"The source generator Razor.dll did not load ({newer}): what it writes is not read in 2 projects: A, B.",
            "The source generator Razor.dll did not load (some other reason): what it writes is not read in project C.",
        ]);
    }

    [Test]
    public async Task AGeneratorBuiltForANewerCompiler_IsSaidWithTheVersionItWantsAndTheOneTheToolHas()
    {
        var directory = Path.Combine(Path.GetTempPath(), "newer-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var core = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
            var corlib = MetadataReference.CreateFromFile(typeof(object).Assembly.Location);
            // An assembly that is the compiler's by name and a version far ahead, and a generator that refers to it.
            var stub = CSharpCompilation.Create("Microsoft.CodeAnalysis", [CSharpSyntaxTree.ParseText("[assembly: System.Reflection.AssemblyVersion(\"99.0.0.0\")] namespace Microsoft.CodeAnalysis { public class Marker { } }")],
                [corlib, MetadataReference.CreateFromFile(Path.Combine(core, "System.Runtime.dll"))], new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            var stubPath = Path.Combine(directory, "Microsoft.CodeAnalysis.dll");
            await Assert.That(stub.Emit(stubPath).Success).IsTrue();
            var generator = CSharpCompilation.Create("Newer.Generator", [CSharpSyntaxTree.ParseText("namespace Gen { public class G : Microsoft.CodeAnalysis.Marker { } }")],
                [corlib, MetadataReference.CreateFromFile(Path.Combine(core, "System.Runtime.dll")), MetadataReference.CreateFromFile(stubPath)], new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            var generatorPath = Path.Combine(directory, "Newer.Generator.dll");
            await Assert.That(generator.Emit(generatorPath).Success).IsTrue();

            var said = StatementFacts.Why(new AnalyzerLoadFailureEventArgs(AnalyzerLoadFailureEventArgs.FailureErrorCode.ReferencesNewerCompiler, "", null), generatorPath);

            await Assert.That(said).StartsWith("it is built for Microsoft.CodeAnalysis 99.0.0, and the tool reads with 5.");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    public async Task ASourceGeneratorThatChangedBetweenTwoReadsOfTheProcess_WritesWhatItWritesNow()
    {
        string Generator(string method) => $$"""
            using Microsoft.CodeAnalysis;

            namespace Gen;

            [Generator]
            public class HelloGenerator : IIncrementalGenerator
            {
                public void Initialize(IncrementalGeneratorInitializationContext context) =>
                    context.RegisterPostInitializationOutput(c => c.AddSource("Generated.g.cs", "namespace App { public static class Generated { public static string {{method}}() => \"a\"; } }"));
            }
            """;
        using var fixture = new Fixture(
            ("Gen.slnx", Fixture.Solution("App/App.csproj", "Gen/Gen.csproj")),
            ("Gen/Gen.csproj", Fixture.Project(body: """<ItemGroup><PackageReference Include="Microsoft.CodeAnalysis.CSharp" Version="5.3.0" PrivateAssets="all" /></ItemGroup>""")),
            ("Gen/HelloGenerator.cs", Generator("First")),
            ("App/App.csproj", Fixture.Executable(sdk: "Microsoft.NET.Sdk", body: """<ItemGroup><ProjectReference Include="../Gen/Gen.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" /></ItemGroup>""")),
            ("App/Program.cs", "Console.WriteLine(App.Generated.First());"));

        var (first, _) = await AnalyseAsync(fixture, "Gen.slnx");
        fixture.Write("Gen/HelloGenerator.cs", Generator("Second"));
        fixture.Write("App/Program.cs", "Console.WriteLine(App.Generated.Second());");
        var (second, _) = await AnalyseAsync(fixture, "Gen.slnx");

        static bool Has(Analysis analysis, string name) => Enumerable.Range(0, analysis.Graph.Count).Any(n => analysis.Graph[n].Name == name);
        await Assert.That(Has(first, "App.Generated.First")).IsTrue();
        await Assert.That(Has(second, "App.Generated.Second")).IsTrue();
        await Assert.That(Has(second, "App.Generated.First")).IsFalse();
    }

    [Test]
    public async Task AFileTheBuildWrites_HasTheSamePathWhereverTheIntermediateDirectoryIs_InBothModes()
    {
        using var fixture = new Fixture(
            ("Gen.slnx", Fixture.Solution("App/App.csproj")),
            ("App/App.csproj", Fixture.Executable(sdk: "Microsoft.NET.Sdk", body: """
                <Target Name="WriteMade" BeforeTargets="CoreCompile">
                  <WriteLinesToFile File="$(IntermediateOutputPath)Made.cs" Lines="public static class Made { public static int One() =&gt; 1; }" Overwrite="true" />
                  <ItemGroup><Compile Include="$(IntermediateOutputPath)Made.cs" /></ItemGroup>
                </Target>
                """)),
            ("App/Program.cs", "System.Console.WriteLine(Made.One());"));

        // With the work directory's own restore, the build's directory is under the work directory.
        var (own, _) = await AnalyseAsync(fixture, "Gen.slnx");
        // As after a build in the tree: restored there already, and an inventory taken before.
        var restored = await ProcessRunner.RunAsync("dotnet", ["restore", fixture["Gen.slnx"], "-nologo", "-v:q"], fixture.Root, TimeSpan.FromMinutes(3));
        await Assert.That(restored.Succeeded).IsTrue();
        fixture.Write("inventory.json", JsonSerializer.Serialize(await Fixture.StaticInventoryAsync(fixture["Gen.slnx"]), JsonFormat.Options));
        var (inTree, _) = await AnalyseAsync(fixture, "Gen.slnx", "--inventory", fixture["inventory.json"], "--no-restore");

        await Assert.That(own.Graph[own.Graph.Node("Made.One")].File).IsEqualTo("obj/Made.cs");
        await Assert.That(inTree.Graph[inTree.Graph.Node("Made.One")].File).IsEqualTo("obj/Made.cs");
        await Assert.That(own.Reach.Reached[own.Graph.Node("Made.One")]).IsTrue();
    }

    [Test]
    public async Task ASourceGeneratorThatDoesNotLoad_IsSaid_AndTheProjectIsStillRead()
    {
        // The generator needs a library of the solution that is not beside it where the tool loads it from: it does not load.
        using var fixture = new Fixture(
            ("Bad.slnx", Fixture.Solution("App/App.csproj", "Gen/Gen.csproj", "GenLib/GenLib.csproj")),
            ("GenLib/GenLib.csproj", Fixture.Project()),
            ("GenLib/Text.cs", "namespace GenLib; public static class Text { public static string Of() => \"namespace App { public static class Made { } }\"; }"),
            ("Gen/Gen.csproj", Fixture.Project(body: """<ItemGroup><PackageReference Include="Microsoft.CodeAnalysis.CSharp" Version="5.3.0" PrivateAssets="all" /><ProjectReference Include="../GenLib/GenLib.csproj" /></ItemGroup>""")),
            ("Gen/G.cs", """
                using Microsoft.CodeAnalysis;

                [Generator]
                public class G : IIncrementalGenerator
                {
                    private readonly string text = GenLib.Text.Of();

                    public void Initialize(IncrementalGeneratorInitializationContext context) =>
                        context.RegisterPostInitializationOutput(c => c.AddSource("Made.g.cs", text));
                }
                """),
            ("App/App.csproj", Fixture.Executable(sdk: "Microsoft.NET.Sdk", body: """<ItemGroup><ProjectReference Include="../Gen/Gen.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" /></ItemGroup>""")),
            ("App/Program.cs", "Console.WriteLine(Work.Run());\npublic static class Work { public static int Run() => 1; }"));

        var (analysis, _) = await AnalyseAsync(fixture, "Bad.slnx");

        var note = analysis.Notes.Single(n => n.StartsWith("The source generator Gen.dll did not load (", StringComparison.Ordinal));
        await Assert.That(note).EndsWith("): what it writes is not read in project App.");
        // The project is read, and not told as unread.
        await Assert.That(analysis.Notes.Any(n => n.StartsWith("Not read", StringComparison.Ordinal))).IsFalse();
        await Assert.That(analysis.Reach.Reached[analysis.Graph.Node("Work.Run")]).IsTrue();
    }

    [Test]
    public async Task AClientApplication_IsAStartupProject_ItsMainTheRoutedComponentsAndTheHandlersOfItsEventsAreEntries()
    {
        using var fixture = new Fixture(
            ("Client.slnx", Fixture.Solution("Desk/Desk.csproj")),
            ("Desk/Desk.csproj", Fixture.Project(body: "<PropertyGroup><OutputType>WinExe</OutputType></PropertyGroup>")),
            ("Desk/Program.cs", """
                namespace Desk;

                internal static class Program
                {
                    [STAThread]
                    private static void Main() => new MainForm().Show();
                }
                """),
            ("Desk/MainForm.cs", """
                namespace Desk;

                internal class MainForm
                {
                    private readonly Store store = new();

                    public void Show() { }

                    private void SaveButton_Click(object sender, EventArgs e) => store.Save("a");

                    protected async Task OnLoaded(object? sender, EventArgs e) => await Task.Run(store.Load);

                    private void NotAnEvent(object sender, string text) => store.Save(text);

                    private void Helper() { }
                }

                internal class Store
                {
                    public void Save(string text) { }

                    public void Load() { }
                }
                """));

        var (analysis, options) = await AnalyseAsync(fixture, "Client.slnx");

        await Assert.That(EntriesOf(analysis, "ui-handler")).IsEquivalentTo(["Desk.MainForm.OnLoaded", "Desk.MainForm.SaveButton_Click"]);
        await Assert.That(analysis.Mains.Select(m => analysis.Graph[m].Project)).IsEquivalentTo(["Desk"]);
        await Assert.That(analysis.Reach.Reached[analysis.Graph.Node("Desk.Store.Save")]).IsTrue();
        await Assert.That(analysis.Reach.Reached[analysis.Graph.Node("Desk.MainForm.Helper")]).IsFalse();
        await Assert.That(Written(analysis, options).Markdown).Contains("ui-handler: methods taking (object, EventArgs) in the types of a client application");
    }

    [Test]
    public async Task OnlyAClientProjectsMethodsShapedLikeAnEventHandler_AreEntries()
    {
        var analysis = Code.Analyze([Code.Program("Web", [], ("Program.cs", "return;"), ("Handlers.cs", "public class Handlers { public void OnChanged(object sender, EventArgs e) { } }"))]);

        await Assert.That(EntriesOf(analysis, "ui-handler")).IsEmpty();
    }

    [Test]
    public async Task AzureFunctions_TheMethodsWithFunctionOrFunctionName_AreEntries_StaticOnesToo()
    {
        var analysis = Code.Analyze([Code.Program("Fn", [],
            ("Program.cs", "Console.WriteLine(\"host\");"),
            ("Stubs.cs", """
                namespace Microsoft.Azure.Functions.Worker
                {
                    [AttributeUsage(AttributeTargets.Method)]
                    public sealed class FunctionAttribute(string name) : Attribute { }
                }

                namespace Microsoft.Azure.WebJobs
                {
                    [AttributeUsage(AttributeTargets.Method)]
                    public sealed class FunctionNameAttribute(string name) : Attribute { }
                }
                """),
            ("Orders.cs", """
                using Microsoft.Azure.Functions.Worker;
                using Microsoft.Azure.WebJobs;

                namespace Fn;

                public class Orders
                {
                    [Function("Receive")]
                    public Task Receive(string message) => Save(message);

                    [FunctionName("Timer")]
                    public static void Timer(string schedule) => Cleanup();

                    public void NotAFunction() { }

                    private static Task Save(string message) => Task.CompletedTask;

                    private static void Cleanup() { }
                }
                """))]);

        await Assert.That(EntriesOf(analysis, "function")).IsEquivalentTo(["Fn.Orders.Receive", "Fn.Orders.Timer"]);
        await Assert.That(analysis.Reach.Reached[analysis.Graph.Node("Fn.Orders.Save")]).IsTrue();
        await Assert.That(analysis.Reach.Reached[analysis.Graph.Node("Fn.Orders.Cleanup")]).IsTrue();
        await Assert.That(analysis.Reach.Reached[analysis.Graph.Node("Fn.Orders.NotAFunction")]).IsFalse();
        await Assert.That(Code.Markdown(Evaluate.Report(analysis, new EvaluateOptions { NoInventory = true }))).Contains("function: methods with [Function] or [FunctionName]");
    }

    [Test]
    public async Task AProjectInAnotherLanguage_IsSaidNotToBeRead_AndNeverDroppedInSilence()
    {
        using var fixture = new Fixture(
            ("Mixed.slnx", Fixture.Solution("Web/Web.csproj", "Calc/Calc.fsproj", "Old/Old.vbproj")),
            ("Web/Web.csproj", Fixture.Executable()),
            ("Web/Program.cs", "var app = WebApplication.CreateBuilder(args).Build(); app.MapGet(\"/\", () => \"ok\"); app.Run();"),
            ("Calc/Calc.fsproj", """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup><Compile Include="Calc.fs" /></ItemGroup></Project>"""),
            ("Calc/Calc.fs", "module Calc\nlet add a b = a + b\n"),
            ("Old/Old.vbproj", """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>"""),
            ("Old/Class1.vb", "Public Class Class1\nEnd Class\n"));

        var (analysis, _) = await AnalyseAsync(fixture, "Mixed.slnx", "--no-restore");

        await Assert.That(analysis.Notes).Contains("Calc is not read: its language is F#, and only C# is read.");
        await Assert.That(analysis.Notes).Contains("Old is not read: its language is Visual Basic, and only C# is read.");
        await Assert.That(analysis.Graph.Projects.Keys).IsEquivalentTo(["Web"]);
    }

    [Test]
    public async Task ASolutionOfTestsOnly_IsExit4_AndTheMessageNamesIncludeTests_WhichReadsThem()
    {
        using var fixture = new Fixture(
            ("Tests.slnx", Fixture.Solution("Only.Tests/Only.Tests.csproj")),
            ("Only.Tests/Only.Tests.csproj", Fixture.Project(body: "<PropertyGroup><IsTestProject>true</IsTestProject></PropertyGroup>")),
            ("Only.Tests/Tests.cs", "public class Tests { public void Runs() { } }"));

        var thrown = await Assert.That(async () => await AnalyseAsync(fixture, "Tests.slnx")).Throws<AnalysisException>();

        await Assert.That(thrown!.Message).Contains("--include-tests");

        // With the flag the tests are the code to read.
        var (analysis, _) = await AnalyseAsync(fixture, "Tests.slnx", "--include-tests");
        await Assert.That(analysis.Graph.Projects.Keys).IsEquivalentTo(["Only.Tests"]);
    }

    [Test]
    public async Task AClientApplicationTheInventoryCallsALibrary_BecauseItsOutputTypeIsExeForSomeFrameworksOnly_IsStillAClient()
    {
        // eShop's ClientApp: evaluated for the framework that is not a platform's, it has no OutputType Exe, and the inventory says library.
        using var fixture = new Fixture(
            ("Phone/Phone.csproj", """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><UseMaui>true</UseMaui><OutputType Condition="'$(TargetFramework)' != 'net10.0'">Exe</OutputType></PropertyGroup></Project>"""),
            ("Lib/Lib.csproj", """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>"""));
        var inventory = new InventoryDocument
        {
            Tool = "test",
            Root = fixture.Root,
            Projects =
            [
                new ProjectInfo { Path = "Phone/Phone.csproj", Name = "Phone", Kind = "library", InSolution = true },
                new ProjectInfo { Path = "Lib/Lib.csproj", Name = "Lib", Kind = "library", InSolution = true, IsPackable = true },
            ],
        };

        await Assert.That(Analyzer.KindOf(inventory, inventory.Projects[0])).IsEqualTo("client");
        await Assert.That(Analyzer.KindOf(inventory, inventory.Projects[1])).IsEqualTo("library");
        await Assert.That(Analyzer.Surface(inventory).Select(p => p.Name)).IsEquivalentTo(["Lib"]);
        await Assert.That(Analyzer.Scope(inventory, new EvaluateOptions(), []).Select(p => p.Name)).IsEquivalentTo(["Lib", "Phone"]);
    }

    [Test]
    [Arguments("net472", "skipped", null, "platform")]
    [Arguments("net48", "failed", null, "platform")]
    [Arguments("net462", null, "it did not build", "platform")]
    [Arguments("netcoreapp3.1", "failed", null, "platform")]
    [Arguments("net6.0", "timeout", null, "platform")]
    [Arguments("net7.0", null, "it did not build", "platform")]
    [Arguments("net6.0", "started", null, "complete")]
    [Arguments("net10.0", "failed", null, "incomplete")]
    [Arguments("net8.0", "timeout", null, "incomplete")]
    [Arguments("net10.0", "skipped", null, "program")]
    public async Task AHostTheProbeCannotRunForItsPlatform_IsNoIncompleteInventory_ButOneThatFailsOnTheProbesOwnRuntimeIs(string framework, string? status, string? buildError, string expected)
    {
        var inventory = new InventoryDocument
        {
            Tool = "test",
            Projects = [new ProjectInfo { Path = "Host/Host.csproj", Name = "Host", Kind = "web", InSolution = true, OutputType = "Exe", TargetFrameworks = [framework] }],
            Hosts =
            [
                new HostInfo
                {
                    Service = "host",
                    Project = "Host/Host.csproj",
                    BuildError = buildError,
                    Runtime = status is null ? null : new ProbeOutput { Status = status, Errors = status == "started" ? [] : [ProbeError.Of("probe", "no go")] },
                },
            ],
        };

        var state = Analyzer.HostStates(inventory, new EvaluateOptions()).Single();

        await Assert.That(state.State).IsEqualTo(expected);
        if (expected == "platform")
        {
            await Assert.That(state.Why).Contains(framework);
            await Assert.That(Analyzer.PlatformNotes([state])).IsEquivalentTo([$"host was not probed: {state.Why}; its entries are what the source says."]);
        }
    }

    [Test]
    public async Task TheInventoryOfEveryKind_IsTakenWithoutError_AndLosesNoProject()
    {
        using var fixture = new Fixture(
            ("All.slnx", Fixture.Solution("Web/Web.csproj", "Tool/Tool.csproj", "Offer/Offer.csproj", "Desk/Desk.csproj", "Fn/Fn.csproj", "Calc/Calc.fsproj", "Offer.Tests/Offer.Tests.csproj")),
            ("Web/Web.csproj", Fixture.Executable()),
            ("Web/Program.cs", "var app = WebApplication.CreateBuilder(args).Build(); app.MapGet(\"/\", () => \"ok\"); app.Run();"),
            ("Tool/Tool.csproj", Fixture.Executable(sdk: "Microsoft.NET.Sdk")),
            ("Tool/Program.cs", "Console.WriteLine(1);"),
            ("Offer/Offer.csproj", Fixture.Project()),
            ("Offer/Greeter.cs", Library),
            ("Desk/Desk.csproj", Fixture.Project(body: "<PropertyGroup><OutputType>WinExe</OutputType></PropertyGroup>")),
            ("Desk/Program.cs", "internal static class Program { private static void Main() { } }"),
            ("Fn/Fn.csproj", Fixture.Executable(sdk: "Microsoft.NET.Sdk")),
            ("Fn/Program.cs", "Console.WriteLine(2);"),
            ("Calc/Calc.fsproj", """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup><Compile Include="Calc.fs" /></ItemGroup></Project>"""),
            ("Calc/Calc.fs", "module Calc\nlet add a b = a + b\n"),
            ("Offer.Tests/Offer.Tests.csproj", Fixture.Project(body: "<PropertyGroup><IsTestProject>true</IsTestProject></PropertyGroup>")),
            ("Offer.Tests/Tests.cs", "public class Tests { }"));

        var inventory = await Fixture.StaticInventoryAsync(fixture["All.slnx"]);

        await Assert.That(inventory.Projects.Select(p => (p.Name, p.Kind))).IsEquivalentTo(
            [("Web", "web"), ("Tool", "console"), ("Offer", "library"), ("Desk", "client"), ("Fn", "console"), ("Calc", "library"), ("Offer.Tests", "test")]);
        await Assert.That(inventory.Errors).IsEmpty();
        await Assert.That(inventory.Hosts.Select(h => h.Project).Order(StringComparer.Ordinal))
            .IsEquivalentTo(["Fn/Fn.csproj", "Tool/Tool.csproj", "Web/Web.csproj"]);
        await Assert.That(inventory.Deployment.Notes).Contains("Client applications, not services: Desk.");
    }
}
