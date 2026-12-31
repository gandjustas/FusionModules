using System.Text.Json;
using System.Text.Json.Nodes;
using FusionModules.Tool.Check;
using FusionModules.Tool.Probe;

namespace FusionModules.Tool.Tests;

/// <summary>baseline create and check: what fails, what only informs, and how a pull request reads it.</summary>
public class CheckTests
{
    private static Snapshot Snapshot(params (string From, string To, long Links)[] links) => Snapshot([], links);

    private static Snapshot Snapshot((string From, string To, string File, int Line)[] places, params (string From, string To, long Links)[] links)
    {
        var modules = links.SelectMany(l => new[] { l.From, l.To }).Append("Lonely").Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        return new Snapshot
        {
            Level = "projects",
            Modules = modules,
            Links = links.ToDictionary(l => (l.From, l.To), l => l.Links),
            Places = places.GroupBy(p => (p.From, p.To)).ToDictionary(g => g.Key, g => g.Select(p => (1L, new CodePlace { File = p.File, Line = p.Line })).ToList()),
            Measures = new CheckMeasures { Modules = modules.Count, Dependencies = links.Length, Coupling = 0.1, CohesiveLinks = 0.5 },
        };
    }

    private static BaselineDocument Baseline(Snapshot snapshot) => snapshot.Baseline("test", "abc1234", "none");

    [Test]
    public async Task NothingChanged_Passes_WithNoFindings()
    {
        var before = Snapshot(("Web", "Core", 3), ("Core", "Data", 2));
        var report = Checker.Compare(before, Baseline(before), new CheckConfig(), "test", null);

        await Assert.That(report.Passed).IsTrue();
        await Assert.That(report.Findings).IsEmpty();
        await Assert.That(report.Added).IsEmpty();
        await Assert.That(report.Removed).IsEmpty();
    }

    [Test]
    public async Task ABaselineOfProjectsWithNoRules_SaysThatCheckHasLittleToFailFor()
    {
        var projects = Baseline(Snapshot(("Web", "Core", 3)));
        projects.Level = "projects";
        await Assert.That(Checker.LittleToFail(projects, new CheckConfig(), hasFolders: true)).Contains("--level folders");

        // A rule, a limit, a cycle to grow, or another level: check has something to fail for.
        await Assert.That(Checker.LittleToFail(projects, new CheckConfig { Forbid = [new ForbiddenDependency { From = "Core", To = "*" }] }, hasFolders: true)).IsNull();
        await Assert.That(Checker.LittleToFail(projects, new CheckConfig { Thresholds = new CheckThresholds() }, hasFolders: true)).IsNull();
        projects.Level = "folders, depth 1";
        await Assert.That(Checker.LittleToFail(projects, new CheckConfig(), hasFolders: true)).IsNull();
        var cycle = Baseline(Snapshot(("A", "B", 1), ("B", "A", 1)));
        cycle.Level = "projects";
        await Assert.That(Checker.LittleToFail(cycle, new CheckConfig(), hasFolders: true)).IsNull();

        // One project: there is no other for a rule to name.
        var one = Baseline(Snapshot());
        one.Level = "projects";
        await Assert.That(Checker.LittleToFail(one, new CheckConfig(), hasFolders: false)).StartsWith("There is one project").And.DoesNotContain("orbid").And.DoesNotContain("--level");
        await Assert.That(Checker.LittleToFail(one, new CheckConfig(), hasFolders: true)).StartsWith("There is one project").And.Contains("--level folders");
    }

    [Test]
    public async Task ANewDependency_IsADelta_NotAFailure()
    {
        var baseline = Baseline(Snapshot(("Web", "Core", 3)));
        var now = Snapshot([("Web", "Data", "src/Web/Orders.cs", 12)], ("Web", "Core", 3), ("Web", "Data", 1));

        var report = Checker.Compare(now, baseline, new CheckConfig(), "test", null);

        await Assert.That(report.Passed).IsTrue();
        await Assert.That(report.Added.Select(a => $"{a.From}->{a.To}")).IsEquivalentTo(["Web->Data"]);
        await Assert.That(report.Added[0].Places.Select(p => $"{p.File}:{p.Line}")).IsEquivalentTo(["src/Web/Orders.cs:12"]);
    }

    [Test]
    public async Task ADependencyThatClosesACycle_Fails_AndNamesTheDependencyThatMadeIt()
    {
        var baseline = Baseline(Snapshot(("Web", "Core", 3), ("Core", "Data", 2)));
        var now = Snapshot([("Data", "Web", "src/Data/Hack.cs", 7)], ("Web", "Core", 3), ("Core", "Data", 2), ("Data", "Web", 1));

        var report = Checker.Compare(now, baseline, new CheckConfig(), "test", null);

        await Assert.That(report.Passed).IsFalse();
        var finding = report.Findings.Single();
        await Assert.That(finding.Rule).IsEqualTo("new-cycle");
        await Assert.That(finding.Text).StartsWith("A new cycle: Core, Data, Web use each other");
        // The dependency the change added is the one named: the two that were there are in the cycle only because of it.
        await Assert.That(finding.Dependencies.Select(d => $"{d.From}->{d.To}")).IsEquivalentTo(["Data->Web"]);
        await Assert.That(finding.Dependencies.SelectMany(d => d.Places).Select(p => p.File)).IsEquivalentTo(["src/Data/Hack.cs"]);
    }

    [Test]
    public async Task ACycleTheBaselineHasAlready_DoesNotFail_ButOneThatGrows_Does()
    {
        var before = Snapshot(("A", "B", 1), ("B", "A", 1));
        var same = Checker.Compare(before, Baseline(before), new CheckConfig(), "test", null);
        await Assert.That(same.Passed).IsTrue();

        var grown = Snapshot(("A", "B", 1), ("B", "A", 1), ("B", "C", 1), ("C", "A", 1));
        var report = Checker.Compare(grown, Baseline(before), new CheckConfig(), "test", null);

        await Assert.That(report.Passed).IsFalse();
        await Assert.That(report.Findings.Single().Text).StartsWith("A cycle grew: A, B, C");
        await Assert.That(report.Findings.Single().Dependencies.Select(d => $"{d.From}->{d.To}")).IsEquivalentTo(["B->C", "C->A"]);
    }

    [Test]
    public async Task AForbiddenDependency_FailsWhenNew_AndWarnsWhenTheBaselineHasIt()
    {
        var config = new CheckConfig { Forbid = [new ForbiddenDependency { From = "Web*", To = "*.Data", Why = "through the API" }] };
        var baseline = Baseline(Snapshot(("WebAdmin", "Orders.Data", 1)));
        var now = Snapshot(("WebAdmin", "Orders.Data", 1), ("WebShop", "Catalog.Data", 2), ("Api", "Catalog.Data", 2));

        var report = Checker.Compare(now, baseline, config, "test", null);

        await Assert.That(report.Passed).IsFalse();
        await Assert.That(report.Findings.Select(f => $"{f.Severity}: {f.Text}")).IsEquivalentTo([
            "error: WebShop → Catalog.Data is forbidden by \"Web* → *.Data\": through the API.",
            "warning: WebAdmin → Orders.Data, in the baseline already, is forbidden by \"Web* → *.Data\": through the API.",
        ]);
    }

    [Test]
    public async Task Thresholds_AreOffUnlessSet_AndSayWhatTheyCompared()
    {
        var baseline = Baseline(Snapshot(("A", "B", 1)));
        var now = Snapshot(("A", "B", 1));
        now.Measures.Coupling = 0.25;

        await Assert.That(Checker.Compare(now, baseline, new CheckConfig(), "test", null).Passed).IsTrue();

        var config = new CheckConfig { Thresholds = new CheckThresholds { Coupling = new Limit { MaxIncrease = 0.1, Max = 0.3 } } };
        var report = Checker.Compare(now, baseline, config, "test", null);
        await Assert.That(report.Passed).IsFalse();
        await Assert.That(report.Findings.Single().Text).IsEqualTo("coupling is 0.25: up 0.15 from the baseline's 0.1, more than 0.1.");
    }

    [Test]
    [Arguments("Web", "Web", true)]
    [Arguments("Web*", "WebApp", true)]
    [Arguments("*.Data", "Orders.Data", true)]
    [Arguments("*.Data", "Orders.DataAccess", false)]
    [Arguments("Ord?rs", "Orders", true)]
    [Arguments("web", "Web", false)]
    public async Task Globs_MatchTheWholeName(string glob, string name, bool matches) =>
        await Assert.That(Boundaries.Matches(glob, name)).IsEqualTo(matches);

    [Test]
    public async Task APlace_IsTheFileFromTheRepositorysRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "repo");
        var directories = new Dictionary<string, string>(StringComparer.Ordinal) { ["Ordering.API"] = Path.Combine(root, "src", "Ordering.API") };

        var place = Check.Snapshot.PlaceOf("Ordering.API/Apis/OrdersApi.cs:42", directories, root);

        await Assert.That(place.File).IsEqualTo("src/Ordering.API/Apis/OrdersApi.cs");
        await Assert.That(place.Line).IsEqualTo(42);
    }

    [Test]
    public async Task TheSarif_HasAResultAtEachPlace_AndTheRules()
    {
        var baseline = Baseline(Snapshot(("Web", "Core", 3)));
        var now = Snapshot([("Core", "Web", "src/Core/Back.cs", 9)], ("Web", "Core", 3), ("Core", "Web", 1));
        var report = Checker.Compare(now, baseline, new CheckConfig(), "1.0.0", null);

        var sarif = JsonNode.Parse(CheckWriters.Sarif(report))!;
        var run = sarif["runs"]![0]!;
        await Assert.That((string?)sarif["version"]).IsEqualTo("2.1.0");
        await Assert.That(run["tool"]!["driver"]!["rules"]!.AsArray().Select(r => (string)r!["id"]!)).IsEquivalentTo(["new-cycle", "forbidden", "threshold", "library-user"]);
        var result = run["results"]!.AsArray().Single()!;
        await Assert.That((string?)result["ruleId"]).IsEqualTo("new-cycle");
        await Assert.That((string?)result["level"]).IsEqualTo("error");
        var location = result["locations"]![0]!["physicalLocation"]!;
        await Assert.That((string?)location["artifactLocation"]!["uri"]).IsEqualTo("src/Core/Back.cs");
        await Assert.That((int?)location["region"]!["startLine"]).IsEqualTo(9);
    }

    [Test]
    public async Task TheMarkdown_LeadsWithTheVerdict_ThenTheFindingsWithTheirLines_ThenTheDeltas()
    {
        var baseline = Baseline(Snapshot(("Web", "Core", 3)));
        var now = Snapshot([("Core", "Web", "src/Core/Back.cs", 9)], ("Web", "Core", 3), ("Core", "Web", 1));
        var report = Checker.Compare(now, baseline, new CheckConfig(), "1.0.0", null);

        using var writer = new StringWriter();
        CheckWriters.Markdown(writer, report);
        var text = writer.ToString();

        await Assert.That(text).StartsWith("## Architecture check: failed");
        await Assert.That(text).Contains("- **Error** (new-cycle): A new cycle: Core, Web use each other");
        await Assert.That(text).Contains("  - `src/Core/Back.cs:9`");
        await Assert.That(text).Contains("| dependencies | 1 | 2 | +1 |");
        await Assert.That(text).Contains("### Dependencies added");
    }

    [Test]
    [ParallelLimiter<EndToEndLimit>]
    public async Task BaselineThenCheck_OnASolution_FailsWithExit1WhenAFolderDependencyClosesACycle()
    {
        using var fixture = new Fixture(
            ("Shop.slnx", Fixture.Solution("Shop/Shop.csproj")),
            ("Shop/Shop.csproj", Fixture.Executable()),
            ("Shop/Program.cs", """
                var builder = WebApplication.CreateBuilder(args);
                var app = builder.Build();
                app.MapGet("/order", () => new Shop.Orders.OrderService().Place());
                app.Run();
                """),
            ("Shop/Orders/OrderService.cs", "namespace Shop.Orders; public class OrderService { public decimal Place() => new Shop.Pricing.Prices().Of(\"x\"); }"),
            ("Shop/Pricing/Prices.cs", "namespace Shop.Pricing; public class Prices { public decimal Of(string item) => 1m; }"),
            (".fusionmodules/check.json", """{ "level": "folders" }"""));
        string[] input = [fixture["Shop.slnx"], "--no-inventory", "-q", "--work-dir", fixture["work"]];

        var made = await TestSupport.RunToolAsync(fixture.Root, ["baseline", "create", .. input]);
        await Assert.That(made.ExitCode).IsEqualTo(0).Because(made.Error);
        var baseline = JsonSerializer.Deserialize<BaselineDocument>(await File.ReadAllTextAsync(fixture[".fusionmodules/baseline.json"]), JsonFormat.Options)!;
        await Assert.That(baseline.Level).StartsWith("folders");
        await Assert.That(baseline.Dependencies.Select(d => $"{d.From}->{d.To}")).Contains("Shop/Orders->Shop/Pricing");

        var unchanged = await TestSupport.RunToolAsync(fixture.Root, ["check", .. input]);
        await Assert.That(unchanged.ExitCode).IsEqualTo(0).Because(unchanged.Output + unchanged.Error);
        await Assert.That(unchanged.Output).StartsWith("## Architecture check: passed");

        // Pricing now asks Orders: the folders use each other.
        fixture.Write("Shop/Pricing/Prices.cs", "namespace Shop.Pricing; public class Prices { public decimal Of(string item) => Shop.Orders.Discounts.For(item); }");
        fixture.Write("Shop/Orders/Discounts.cs", "namespace Shop.Orders; public static class Discounts { public static decimal For(string item) => 1m; }");
        var broken = await TestSupport.RunToolAsync(fixture.Root, ["check", .. input, "-o", fixture["out"]]);

        await Assert.That(broken.ExitCode).IsEqualTo(1).Because(broken.Output + broken.Error);
        await Assert.That(broken.Output).Contains("Architecture check failed: 1 error, 0 warnings, 1 dependency added.");
        var sarif = JsonNode.Parse(await File.ReadAllTextAsync(fixture["out/check.sarif"]))!;
        var uri = (string?)sarif["runs"]![0]!["results"]![0]!["locations"]![0]!["physicalLocation"]!["artifactLocation"]!["uri"];
        await Assert.That(uri).IsEqualTo("Shop/Pricing/Prices.cs");
        await Assert.That(await File.ReadAllTextAsync(fixture["out/check.md"])).Contains("Shop/Pricing → Shop/Orders");
    }

    /// <summary>What baseline create advises is a command this solution takes: --level folders was advised, and refused, where there are none.</summary>
    [Test]
    [Arguments("Store/Code.cs", false)]
    [Arguments("Store/Orders/Code.cs", true)]
    [ParallelLimiter<EndToEndLimit>]
    public async Task WhatBaselineCreateAdvises_IsTakenByTheSolution(string file, bool folders)
    {
        using var fixture = new Fixture(
            ("Shop.slnx", Fixture.Solution("Store/Store.csproj", "Common/Common.csproj")),
            ("Common/Common.csproj", """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>"""),
            ("Common/Price.cs", "namespace Common; public class Price { public decimal Value => 1m; }"),
            ("Store/Store.csproj", """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup><ProjectReference Include="../Common/Common.csproj" /></ItemGroup></Project>"""),
            (file, "namespace Store; public class Order { public decimal Total => new Common.Price().Value; }"));
        string[] create = ["baseline", "create", fixture["Shop.slnx"], "-q", "--work-dir", fixture["work"]];

        var made = await TestSupport.RunToolAsync(fixture.Root, create);
        var ofFolders = await TestSupport.RunToolAsync(fixture.Root, [.. create, "--level", "folders"]);

        await Assert.That(made.ExitCode).IsEqualTo(0).Because(made.Error);
        await Assert.That(made.Output).Contains("check will find little to fail here");
        await Assert.That(made.Output.Contains("--level folders", StringComparison.Ordinal)).IsEqualTo(folders).Because(made.Output);
        await Assert.That(ofFolders.ExitCode).IsEqualTo(folders ? 0 : 4).Because(ofFolders.Output + ofFolders.Error);
        if (!folders)
        {
            await Assert.That(ofFolders.Error).Contains("the code is all at the top of its projects");
        }
    }

    /// <summary>
    /// hashFiles sees the files of the workspace alone, and the report is outside it: the steps that annotate and comment were
    /// skipped in every run, with nothing said.
    /// </summary>
    [Test]
    public async Task TheAction_DoesNotLookForItsReport_WithHashFiles()
    {
        var action = await File.ReadAllTextAsync(Path.Combine(Fixture.RepositoryRoot, ".github", "actions", "check", "action.yml"));

        await Assert.That(action).DoesNotContain("hashFiles(");
        await Assert.That(action).Contains("steps.check.outputs.json == 'true'");
        await Assert.That(action).Contains("steps.check.outputs.markdown == 'true'");
    }

    [Test]
    public async Task TheConfiguration_TakesCommentsAndASchema_ButRefusesAKeyItDoesNotKnow()
    {
        using var fixture = new Fixture(
            ("good.json", """
                {
                  "$schema": "https://example.org/check-config.schema.json",
                  // the UI goes through the API
                  "forbid": [ { "from": "Web", "to": "*.Data", "why": "layers" }, ],
                }
                """),
            ("typo.json", """{ "forbidd": [ { "from": "Web", "to": "Data" } ] }"""),
            ("half.json", """{ "forbid": [ { "from": "Web" } ] }"""));

        var good = await Checker.ReadConfigAsync(fixture["good.json"], fixture.Root);
        await Assert.That(good.Forbid.Single().To).IsEqualTo("*.Data");
        await Assert.That(good.Level).IsNull();
        await Assert.That(async () => await Checker.ReadConfigAsync(fixture["typo.json"], fixture.Root)).Throws<CheckInputException>().WithMessageContaining("forbidd", StringComparison.Ordinal);
        await Assert.That(async () => await Checker.ReadConfigAsync(fixture["half.json"], fixture.Root)).Throws<CheckInputException>().WithMessageContaining("needs both from and to", StringComparison.Ordinal);
    }

    [Test]
    public async Task WithoutABaseline_CheckSaysHowToMakeOne_WithExit4()
    {
        using var fixture = new Fixture(("Shop.slnx", Fixture.Solution()));

        var run = await TestSupport.RunToolAsync(fixture.Root, "check", fixture["Shop.slnx"], "--no-inventory");

        await Assert.That(run.ExitCode).IsEqualTo(4);
        await Assert.That(run.Error).Contains("no baseline. Make one with: dotnet modules baseline create");
    }
}
