using System.Text.Json;
using FusionModules.Tool.Probe;

namespace FusionModules.Tool.Tests;

/// <summary><c>dotnet modules evaluate</c> and <c>history</c>: the report, an evaluation as a step, and a series of them.</summary>
public class EvaluateTests
{
    [Test]
    public async Task TheCommitOfAStep_IsDirtyForATrackedFileChanged_NotForAFileGitDoesNotTrack()
    {
        using var fixture = new Fixture(("a.txt", "one"));
        async Task GitAsync(params string[] arguments) =>
            await Assert.That((await ProcessRunner.RunAsync("git", ["-c", "user.name=test", "-c", "user.email=test@example.com", .. arguments], fixture.Root, TimeSpan.FromSeconds(30))).Succeeded).IsTrue();
        await GitAsync("init", "-q");
        await GitAsync("add", "-A");
        await GitAsync("commit", "-q", "-m", "one");

        var clean = await Analyzer.CommitAsync(fixture.Root, CancellationToken.None);
        fixture.Write("fusion-modules/steps/report.md", "an earlier report of evaluate, written into the tree");
        var withAReport = await Analyzer.CommitAsync(fixture.Root, CancellationToken.None);
        fixture.Write("a.txt", "two");
        var changed = await Analyzer.CommitAsync(fixture.Root, CancellationToken.None);

        await Assert.That(clean).IsNotNull().And.DoesNotContain("-dirty");
        await Assert.That(withAReport).IsEqualTo(clean);
        await Assert.That(changed).IsEqualTo(clean + "-dirty");
    }

    [Test]
    public async Task TwoRuns_GiveTheSameJsonButForGeneratedAtUtc_AndTheSameMarkdown_WhateverOrderTheProjectsCame()
    {
        var first = Code.Evaluation(Shop.Projects(), "main");
        var second = Code.Evaluation([.. Shop.Projects().Reverse()], "main");
        second.GeneratedAtUtc = first.GeneratedAtUtc.AddMinutes(5);

        // The one field that is the run's own: reports are dated.
        await Assert.That(second.GeneratedAtUtc).IsNotEqualTo(first.GeneratedAtUtc);
        string Json(EvaluateDocument document)
        {
            var copy = JsonSerializer.Deserialize<EvaluateDocument>(JsonSerializer.Serialize(document, JsonFormat.Options), JsonFormat.Options)!;
            copy.GeneratedAtUtc = default;
            return JsonSerializer.Serialize(copy, JsonFormat.Options);
        }

        await Assert.That(Json(second)).IsEqualTo(Json(first));
        await Assert.That(Code.Markdown(second)).IsEqualTo(Code.Markdown(first));
        await Assert.That(Code.Markdown(second, "types")).IsEqualTo(Code.Markdown(first, "types"));
    }

    [Test]
    public async Task TheReport_SaysWhatIsEntered_WhatIsMeasured_AndWhatNoEntryReaches()
    {
        var document = Code.Evaluation(Shop.Projects(), "main");

        await Assert.That(document.Kind).IsEqualTo("evaluate");
        await Assert.That(document.Step.Label).IsEqualTo("main");
        await Assert.That(document.Step.Commit).IsEqualTo("abc1234");
        await Assert.That(document.Entries.ByKind.Select(e => (e.Key, e.Value))).IsEquivalentTo([("endpoint", 5), ("event", 1), ("hosted", 1)]);
        await Assert.That(document.Inventory.Source).IsEqualTo("none");
        await Assert.That(document.Totals.Projects).IsEqualTo(1);
        await Assert.That(document.Totals.Links).IsEqualTo(document.Cut.Profile.Internal + document.Cut.Profile.Between);

        // Dead code and wiring are listed, not measured.
        await Assert.That(document.Unreached).Contains("Shop/Legacy/ReportPrinter.cs#Shop.Legacy.ReportPrinter");
        await Assert.That(document.Forest.Any(n => n.Path.Contains("Legacy"))).IsFalse();

        // The cut keeps the project whole, and says why.
        await Assert.That(document.Cut.Modules.Select(m => m.Path)).IsEquivalentTo(["Shop"]);
        await Assert.That(document.Cut.KeptWhole.Single().Node).IsEqualTo("Shop");
        await Assert.That(document.Cut.Diagram).StartsWith("flowchart LR\n  m0[\"Shop<br/>");

        // The classes that fall apart: the context is its sets, the helper its two halves.
        await Assert.That(document.SplitTypes.Select(t => t.Name)).Contains("Shop.Common.Helpers");
        await Assert.That(document.SplitTypes.Single(t => t.Name == "Shop.Common.Helpers").Lcom4).IsEqualTo(2);
    }

    [Test]
    public async Task TheDocument_ReadsBackAsItWasWritten()
    {
        var document = Code.Evaluation(Shop.Projects(), "main");

        var json = JsonSerializer.Serialize(document, JsonFormat.Options);
        var read = JsonSerializer.Deserialize<EvaluateDocument>(json, JsonFormat.Options)!;

        await Assert.That(read.Cut.Profile).IsEqualTo(document.Cut.Profile);
        await Assert.That(read.Levels.Select(l => l.Profile)).IsEquivalentTo(document.Levels.Select(l => l.Profile));
        await Assert.That(read.Forest.Count).IsEqualTo(document.Forest.Count);
        await Assert.That(JsonSerializer.Serialize(read, JsonFormat.Options)).IsEqualTo(json);
    }

    [Test]
    public async Task TheMarkdown_GoesAsFarDownTheForestAsAsked()
    {
        var document = Code.Evaluation(Shop.Projects());

        var folders = Code.Markdown(document);
        var types = Code.Markdown(document, "types");

        await Assert.That(folders).Contains("## Levels");
        await Assert.That(folders).Contains("```mermaid");
        await Assert.That(folders).Contains("Kept whole — their parts use each other in a cycle");
        await Assert.That(folders).Contains("&nbsp;&nbsp;Billing |");
        await Assert.That(folders).DoesNotContain("InvoiceService.cs |");
        await Assert.That(types).Contains("Shop.Billing.InvoiceService |");
    }

    [Test]
    public async Task ComparedWithAnEarlierEvaluation_TheReportSaysWhatChanged()
    {
        var before = Code.Evaluation(Shop.Projects(), "before");
        // The step: Billing leaves for a project of its own, with what it needs of the others in contracts.
        var after = Code.Evaluation(Split(), "billing out");

        var comparison = Evaluate.Compare(before, after);

        await Assert.That(comparison.ProjectsAdded).IsEquivalentTo(["Shop.Billing", "Shop.Contracts"]);
        await Assert.That(comparison.ProjectsRemoved).IsEmpty();
        await Assert.That(comparison.ProjectsBefore.Modules).IsEqualTo(1);
        await Assert.That(comparison.ProjectsAfter.Modules).IsEqualTo(3);
        await Assert.That(comparison.ProjectsAfter.Coupling).IsGreaterThan(0);
        await Assert.That(comparison.EntriesBefore).IsEquivalentTo(comparison.EntriesAfter);
        var same = Evaluate.Compare(before, before);
        await Assert.That(same.ProjectsAdded.Count + same.ProjectsRemoved.Count + same.ModulesAdded.Count + same.ModulesRemoved.Count + same.CyclesAdded.Count + same.CyclesRemoved.Count).IsEqualTo(0);

        after.Comparison = comparison;
        var markdown = Code.Markdown(after);
        await Assert.That(markdown).Contains("## Since before (abc1234)");
        await Assert.That(markdown).Contains("Projects added: `Shop.Billing`, `Shop.Contracts`.");
        await Assert.That(markdown).Contains("| Projects, before | 1 | 0.0 % |");
    }

    /// <summary>The shop with Billing in a project of its own: the event it handles and the context's part it needs go to a contracts project.</summary>
    private static Code.Project[] Split()
    {
        var shop = Shop.Projects()[0];
        (string File, string Source) File(string path) => shop.Files.Single(f => f.File == path);
        return
        [
            Code.Library("Shop.Contracts", [],
                ("OrderPlaced.cs", "namespace Shop.Orders; public record OrderPlaced(int OrderId, decimal Total);"),
                ("Invoice.cs", File("Billing/Invoice.cs").Source),
                ("IInvoices.cs", """
                    using Shop.Billing;

                    namespace Shop.Contracts;

                    public interface IInvoices { void Add(Invoice invoice); List<Invoice> All(); }
                    """)),
            Code.Library("Shop.Billing", ["Shop.Contracts"],
                ("InvoiceService.cs", """
                    using Shop.Contracts;

                    namespace Shop.Billing;

                    public class InvoiceService(IInvoices invoices)
                    {
                        public void Issue(int orderId, decimal amount) => invoices.Add(new Invoice { OrderId = orderId, Amount = amount });

                        public List<Invoice> Unreminded() => invoices.All().Where(i => !i.Reminded).ToList();
                    }
                    """),
                File("Billing/OrderPlacedHandler.cs"),
                File("Billing/InvoiceReminder.cs")),
            Code.Program("Shop", ["Shop.Contracts", "Shop.Billing"],
            [
                .. shop.Files.Where(f => !f.File.StartsWith("Billing/", StringComparison.Ordinal) && f.File != "Orders/Order.cs"),
                ("Orders/Order.cs", File("Orders/Order.cs").Source.Replace("public record OrderPlaced(int OrderId, decimal Total);", "")),
                ("Data/Invoices.cs", """
                    using Shop.Billing;
                    using Shop.Contracts;

                    namespace Shop.Data;

                    public class Invoices(ShopContext context) : IInvoices
                    {
                        public void Add(Invoice invoice)
                        {
                            context.Invoices.Add(invoice);
                            context.SaveChanges();
                        }

                        public List<Invoice> All() => context.Invoices.ToList();
                    }
                    """),
            ]),
        ];
    }

    [Test]
    public async Task AnEvaluationIsTakenByFileOrByTheDirectoryThatHoldsIt_AndAnythingElseSaysWhatToDo()
    {
        using var fixture = new Fixture();
        fixture.Write("one/evaluate.json", JsonSerializer.Serialize(Code.Evaluation(Shop.Projects(), "one"), JsonFormat.Options));
        fixture.Write("empty/readme.txt", "");
        fixture.Write("inventory.json", JsonSerializer.Serialize(new InventoryDocument { Tool = "test" }, JsonFormat.Options));

        var byFile = await Evaluate.ReadAsync(fixture["one/evaluate.json"]);
        var byDirectory = await Evaluate.ReadAsync(fixture["one"]);

        await Assert.That(byFile.Step.Label).IsEqualTo("one");
        await Assert.That(byDirectory.Step.Label).IsEqualTo("one");
        await Assert.That(async () => await Evaluate.ReadAsync(fixture["empty"])).Throws<InventoryInputException>();
        await Assert.That(async () => await Evaluate.ReadAsync(fixture["missing"])).Throws<InventoryInputException>();
        // An inventory is not an evaluation, and the message says what to do.
        await Assert.That(async () => await Evaluate.ReadAsync(fixture["inventory.json"])).Throws<InventoryInputException>();
    }

    [Test]
    public async Task TheCommandLine_KeepsItsOwnOptions_AndGivesTheRestToTheInventory()
    {
        var options = Program.ParseEvaluate(
        [
            "src/Shop.slnx", "--objective", "mq", "--detail", "types", "--label", "step 1", "--compare", "before", "--format", "json", "-o", "out",
            "--exclude", "*.Tests", "--include-tests", "--allow-partial-inventory", "-v", "--environment", "Staging", "--env", "A=1", "--timeout", "5", "-q",
        ]);

        await Assert.That((options.Objective, options.Detail, options.Label, options.Compare, options.Output)).IsEqualTo(("mq", "types", "step 1", "before", "out"));
        await Assert.That(options.Formats).IsEquivalentTo(["json"]);
        await Assert.That(options.Exclude).IsEquivalentTo(["*.Tests"]);
        await Assert.That((options.IncludeTests, options.AllowPartialInventory, options.Verbose)).IsEqualTo((true, true, true));
        // The inventory's: the path, and how its hosts are probed. Its own output and comparison are not set.
        await Assert.That(options.Inventory.Path).IsEqualTo("src/Shop.slnx");
        await Assert.That((options.Inventory.EnvironmentName, options.Inventory.Quiet, options.Inventory.ProbeTimeout)).IsEqualTo(("Staging", true, TimeSpan.FromSeconds(5)));
        await Assert.That(options.Inventory.Environment["A"]).IsEqualTo("1");
        await Assert.That((options.Inventory.Output, options.Inventory.Compare)).IsEqualTo(((string?)null, (string?)null));

        await Assert.That(Program.ParseEvaluate(["--no-inventory"]).NoInventory).IsTrue();
        await Assert.That(() => Program.ParseEvaluate(["--objective", "best"])).Throws<Program.UsageException>();
        await Assert.That(() => Program.ParseEvaluate(["--inventory", "a.json", "--no-inventory"])).Throws<Program.UsageException>();
        await Assert.That(() => Program.ParseEvaluate(["--label"])).Throws<Program.UsageException>();
        // A report that cannot be written as asked is said before the analysis, not after it.
        await Assert.That(() => Program.ParseEvaluate(["-o", "report.md", "--format", "json"])).Throws<Program.UsageException>();
        await Assert.That(() => Program.ParseEvaluate(["--format", "md", "--format", "json"])).Throws<Program.UsageException>();
        await Assert.That(Program.ParseEvaluate(["-o", "report.json", "--format", "json"]).Output).IsEqualTo("report.json");
        await Assert.That(Program.ParseEvaluate(["-o", "out", "--format", "md", "--format", "json"]).Formats).IsEquivalentTo(["md", "json"]);
    }

    [Test]
    public async Task TheAnalysisReadsAndRestoresWithoutNuGetsAudit_TheOtherCommandsKeepIt()
    {
        // A solution's vulnerable package under its own TreatWarningsAsErrors is an error of the restore and of every read after it;
        // the audit needs the network, so the property is checked in the command lines the analysis runs.
        using var fixture = new Fixture();
        var analysis = new Workspace(fixture.Root, "Release", artifactsOutput: true, audit: false);
        var build = new Workspace(fixture.Root, "Release");
        var project = new ProjectInfo { Path = "A/A.csproj", Name = "A", FullPath = Path.Combine(fixture.Root, "A", "A.csproj") };

        await Assert.That(SourceLoader.ArgumentsOf(project, analysis, framework: null)).Contains("-p:NuGetAudit=false");
        await Assert.That(HostBuilder.RestoreArguments(Path.Combine(fixture.Root, "A.slnx"), analysis)).Contains("-p:NuGetAudit=false");
        await Assert.That(SourceLoader.ArgumentsOf(project, build, framework: null)).DoesNotContain("-p:NuGetAudit=false");
        await Assert.That(HostBuilder.RestoreArguments(Path.Combine(fixture.Root, "A.slnx"), build)).DoesNotContain("-p:NuGetAudit=false");
    }

    [Test]
    public async Task WhenProjectsWereNotReadAndNothingWasReached_TheAnalysisIsAnInputError_NamingTheFirstErrors()
    {
        string[] errors =
        [
            "Api: its compiler arguments could not be read: C:\\s\\Api.csproj : error NU1301: 401 (Unauthorized).\nC:\\s\\Api.csproj : error NU1301: second line",
            "Reports: its compiler arguments could not be read: C:\\s\\Reports.csproj : error NU1301: 401 (Unauthorized).",
            "Web: its compiler arguments could not be read: C:\\s\\Web.csproj : error NU1301: 401 (Unauthorized).",
            "Fitnet: its compiler arguments could not be read: C:\\s\\Fitnet.csproj : error NU1301: 401 (Unauthorized).",
        ];

        var said = Analyzer.NothingMeasured(types: 0, errors);

        await Assert.That(said).IsNotNull();
        await Assert.That(said!).Contains("4 project(s) could not be read").And.Contains("Api: its compiler arguments").And.Contains("Reports: its compiler arguments")
            .And.Contains("Web: its compiler arguments").And.DoesNotContain("Fitnet: its").And.DoesNotContain("second line");
        // Part read, something reached: the report, with the notes. All read, nothing to reach: the report says so.
        await Assert.That(Analyzer.NothingMeasured(types: 3, errors)).IsNull();
        await Assert.That(Analyzer.NothingMeasured(types: 0, [])).IsNull();
    }

    [Test]
    public async Task WhyAProjectWasNotRead_DoesNotDependOnWhereMSBuildPrintedItsErrorsAmongTheJson()
    {
        string[] lines =
        [
            @"C:\s\A\A.csproj : error NU1301: no feed [C:\s\s.slnx]",
            "}",
            @"C:\s\A\A.csproj : error NU1101: no package [C:\s\s.slnx]",
            "}",
            @"C:\s\A\A.csproj : warning NU1801: not an error",
        ];
        string[] other = [lines[1], lines[3], lines[2], lines[4], lines[0]];

        var one = SourceLoader.ReadFailure(string.Join('\n', lines));
        var again = SourceLoader.ReadFailure(string.Join('\n', other));

        await Assert.That(again).IsEqualTo(one);
        await Assert.That(one).IsEqualTo("C:\\s\\A\\A.csproj : error NU1101: no package [C:\\s\\s.slnx]\nC:\\s\\A\\A.csproj : error NU1301: no feed [C:\\s\\s.slnx]");
        // No error line: the last lines, as before.
        await Assert.That(SourceLoader.ReadFailure("one\ntwo")).IsEqualTo("one\ntwo");
    }

    [Test]
    public async Task TheRestoreNote_DoesNotDependOnTheOrderTheParallelRestoreFinishedIn()
    {
        string[] lines =
        [
            @"C:\s\B\B.csproj : error NU1301: no feed [C:\s\s.slnx]",
            @"C:\s\D\D.csproj : error NU1301: no feed [C:\s\s.slnx]",
            @"C:\s\A\A.csproj : error NU1301: no feed [C:\s\s.slnx]",
            @"C:\s\C\C.csproj : error NU1301: no feed [C:\s\s.slnx]",
            @"C:\s\A\A.csproj : error NU1301: no feed [C:\s\s.slnx]",
        ];

        var one = Analyzer.RestoreNote(string.Join('\n', lines));
        var other = Analyzer.RestoreNote(string.Join('\n', lines.Reverse()));

        await Assert.That(other).IsEqualTo(one);
        await Assert.That(one).Contains(@"C:\s\A\A.csproj").And.Contains(@"C:\s\B\B.csproj").And.Contains(@"C:\s\C\C.csproj");
        await Assert.That(one).DoesNotContain(@"C:\s\D\D.csproj");
    }

    [Test]
    public async Task TheProjectsLeftOut_AreSaidTheSameBeforeAndAfterTheirRestore()
    {
        // Before the restore a test project has no OutputType Exe (the test SDK's props are not generated yet); after, it has.
        var before = new List<string>();
        var after = new List<string>();
        Analyzer.Scope(Inventory(outputType: null), new EvaluateOptions(), before);
        Analyzer.Scope(Inventory(outputType: "Exe"), new EvaluateOptions(), after);

        await Assert.That(before).IsEquivalentTo(after);
        await Assert.That(before).Contains("Web.Tests is left out: a test project (--include-tests reads it).");
        await Assert.That(before).Contains("AppHost is left out: an Aspire app host.");

        static InventoryDocument Inventory(string? outputType) => new()
        {
            Tool = "test",
            Projects =
            [
                new ProjectInfo { Path = "Web/Web.csproj", Name = "Web", Kind = "web", InSolution = true, OutputType = "Exe" },
                new ProjectInfo { Path = "Web.Tests/Web.Tests.csproj", Name = "Web.Tests", Kind = "test", InSolution = true, OutputType = outputType },
                new ProjectInfo { Path = "AppHost/AppHost.csproj", Name = "AppHost", Kind = "aspire-host", InSolution = true, OutputType = outputType },
            ],
        };
    }

    [Test]
    public async Task TheProjectsRead_AreTheStartupProjectsWithWhatTheyReference_LessTestsAndBenchmarks()
    {
        var inventory = new InventoryDocument
        {
            Tool = "test",
            Projects =
            [
                new ProjectInfo { Path = "Web/Web.csproj", Name = "Web", Kind = "web", InSolution = true, OutputType = "Exe", ProjectReferences = ["Core/Core.csproj"], TransitiveProjectReferences = ["Core/Core.csproj"] },
                new ProjectInfo { Path = "Core/Core.csproj", Name = "Core", Kind = "library", InSolution = true },
                new ProjectInfo { Path = "Orphan/Orphan.csproj", Name = "Orphan", Kind = "library", InSolution = true },
                new ProjectInfo { Path = "Web.Tests/Web.Tests.csproj", Name = "Web.Tests", Kind = "test", InSolution = true, OutputType = "Exe", TransitiveProjectReferences = ["Web/Web.csproj", "Core/Core.csproj"] },
                new ProjectInfo { Path = "Bench/Bench.csproj", Name = "Bench", Kind = "console", InSolution = true, OutputType = "Exe", ProjectReferences = ["Offered/Offered.csproj"], PackageReferences = [new PackageInfo { Id = "BenchmarkDotNet" }] },
                new ProjectInfo { Path = "AppHost/AppHost.csproj", Name = "AppHost", Kind = "aspire-host", InSolution = true, OutputType = "Exe" },
                new ProjectInfo { Path = "Offered/Offered.csproj", Name = "Offered", Kind = "library", InSolution = true, ProjectReferences = ["Base/Base.csproj"], TransitiveProjectReferences = ["Base/Base.csproj"] },
                new ProjectInfo { Path = "Base/Base.csproj", Name = "Base", Kind = "library", InSolution = true },
                new ProjectInfo { Path = "Legacy/Legacy.vbproj", Name = "Legacy", Kind = "library", InSolution = true },
            ],
        };
        var notes = new List<string>();

        var read = Analyzer.Scope(inventory, new EvaluateOptions(), notes).Select(p => p.Name).ToList();

        // Orphan is a library nothing references, and Offered one that only a benchmark (left out) references: read, for what they offer.
        await Assert.That(read).IsEquivalentTo(["Base", "Core", "Offered", "Orphan", "Web"]);
        await Assert.That(notes).Contains("Legacy is not read: its language is Visual Basic, and only C# is read.");
        await Assert.That(notes).Contains("Web.Tests is left out: a test project (--include-tests reads it).");
        await Assert.That(notes).Contains("Bench is left out: it references BenchmarkDotNet.");
        await Assert.That(notes).Contains("AppHost is left out: an Aspire app host.");

        await Assert.That(Analyzer.Scope(inventory, new EvaluateOptions { IncludeTests = true }, []).Select(p => p.Name)).IsEquivalentTo(["Base", "Core", "Offered", "Orphan", "Web", "Web.Tests"]);
        await Assert.That(Analyzer.Scope(inventory, new EvaluateOptions { Exclude = ["Co*"] }, []).Select(p => p.Name)).IsEquivalentTo(["Base", "Offered", "Orphan", "Web"]);
        await Assert.That(Analyzer.Scope(inventory, new EvaluateOptions { Include = ["Core/*"] }, []).Select(p => p.Name)).IsEquivalentTo(["Core"]);

        // No startup project: the solution is read whole.
        inventory.Projects.RemoveAll(p => p.Kind is not "library");
        await Assert.That(Analyzer.Scope(inventory, new EvaluateOptions(), []).Select(p => p.Name)).IsEquivalentTo(["Base", "Core", "Offered", "Orphan"]);
    }
}
