namespace FusionModules.Tool.Tests;

/// <summary>What convert and join print without --details: short, the user's part first, the rest in a file it names.</summary>
public class ReportTextTests
{
    private static ConvertReport Converted(string solution)
    {
        var report = new ConvertReport { Solution = solution, Root = Path.GetDirectoryName(solution)!, Written = true, Changed = ["Basket/Module.cs", "Orders/Module.cs"] };
        report.Services.Add(new ServiceConversion { Project = "Basket/Basket.csproj", Service = "basket", Outcome = "converted" });
        report.Services.Add(new ServiceConversion { Project = "Orders/Orders.csproj", Service = "orders", Outcome = "converted" });
        report.Services.Add(new ServiceConversion { Project = "Web/Web.csproj", Service = "web", Outcome = "not taken", Reason = "it does not start" });
        report.Markers.Add(new MarkerRecord { File = "Orders/Program.cs", Line = 7, Kind = "auth-scheme", Summary = "name the scheme", Text = "name the scheme\nthe long why of it" });
        report.Behaviour.Add("a line of " + string.Join(' ', Enumerable.Repeat("words", 200)));
        return report;
    }

    [Test]
    public async Task ConvertsShortReport_IsWhatIsLeft_AndNoLineLongerThanThreeOfAConsole()
    {
        using var writer = new StringWriter();

        await Converter.WriteBriefAsync(Converted("Shop.slnx"), writer);

        var text = writer.ToString();
        await Assert.That(text).Contains("2 modules: basket, orders").And.Contains("2 files written").And.Contains("web: not taken — it does not start")
            .And.Contains("Left to you before join, 1 edit.").And.Contains("Orders/Program.cs:7 auth-scheme — name the scheme").And.DoesNotContain("the long why of it");
        await Assert.That(text.Split(Environment.NewLine).Max(line => line.Length)).IsLessThanOrEqualTo(262);
    }

    [Test]
    public async Task AProjectTheDeploymentDoesNotRun_IsCalledByItsName_NotByItsPath()
    {
        var report = Converted("Shop.slnx");
        report.Services.Add(new ServiceConversion { Project = "src/ApiGateway/YarpApiGateway/YarpApiGateway.csproj", Outcome = "converted" });
        using var writer = new StringWriter();

        await Converter.WriteBriefAsync(report, writer);

        await Assert.That(writer.ToString()).Contains("3 modules: basket, orders, YarpApiGateway");
    }

    [Test]
    public async Task TheWholeReport_IsInTheFileTheShortOneNames_OrInTheConsoleWithDetails()
    {
        using var fixture = new Fixture(("Shop.slnx", "<Solution />"));
        var report = Converted(fixture["Shop.slnx"]);
        var file = ReportText.FileOf("convert", new InventoryOptions { WorkDirectory = fixture["work"] }, report.Solution);
        async Task<string> PrintedAsync(string? to, bool details)
        {
            using var console = new StringWriter();
            await ReportText.PrintAsync(console, report.Root, to, details, writer => Converter.WriteAsync(report, writer), writer => Converter.WriteBriefAsync(report, writer));
            return console.ToString();
        }

        var brief = await PrintedAsync(file, details: false);

        await Assert.That(brief.TrimEnd().Split(Environment.NewLine)[^1]).IsEqualTo($"The whole report, statement by statement: {file}");
        await Assert.That(await File.ReadAllTextAsync(file!)).Contains("the long why of it");
        await Assert.That(brief).DoesNotContain("the long why of it");
        await Assert.That(await PrintedAsync(file, details: true)).Contains("the long why of it").And.DoesNotContain("The whole report");

        // No solution, or nowhere to write: the whole is printed, and nothing named that is not there.
        await Assert.That(ReportText.FileOf("convert", new InventoryOptions(), fixture["None.slnx"])).IsNull();
        await Assert.That(await PrintedAsync(null, details: false)).Contains("the long why of it").And.DoesNotContain("The whole report");
        await Assert.That(await PrintedAsync(Path.Combine(fixture["Shop.slnx"], "convert-report.txt"), details: false)).Contains("the long why of it").And.DoesNotContain("The whole report");
    }

    [Test]
    public async Task JoinsShortReport_HasTheNotes_NotTheSteps_AndAProblemWhole()
    {
        var report = new JoinReport { Solution = "Shop.slnx", Host = "Host/Host.csproj", ExitCode = 2, Modules = ["basket", "orders"] };
        report.Steps.Add("Basket/Program.cs: 4 of its statement(s) into the host's program");
        report.Notes.Add("compose.yml:3 — points at basket, which is a module of Host now");
        report.Problems.Add(new Problem("program", "A/Program.cs", 3, 1, "program", new string('x', 400), "do it"));
        using var writer = new StringWriter();

        await Joiner.WriteBriefAsync(report, writer);

        var text = writer.ToString();
        await Assert.That(text).Contains("compose.yml:3").And.DoesNotContain("of its statement(s)");
        await Assert.That(text.Split(Environment.NewLine)).Contains(report.Problems[0].OneLine);
    }

    [Test]
    public async Task ShortVerification_IsALineOfWhatHeld_AndOneOfEachThatDidNot()
    {
        var verification = new VerificationReport();
        verification.Items.AddRange([new VerificationItem { Check = "builds", Status = "verified" }, new VerificationItem { Check = "host starts", Status = "verified" },
            new VerificationItem { Check = "endpoints", Status = "differs", Detail = "GET /a" }, new VerificationItem { Check = "publishing", Status = "not-reached" }, new VerificationItem { Check = "DbContexts", Status = "not-reached" }, new VerificationItem { Check = "message brokers", Status = "not-verified", Detail = "no message is sent" }]);
        using var writer = new StringWriter();

        await Verification.WriteBriefAsync(writer, verification);

        await Assert.That(writer.ToString()).Contains("✓ Verified: builds, host starts").And.Contains("≠ endpoints: GET /a").And.Contains("· Not reached: publishing, DbContexts").And.Contains("? Not verified: message brokers").And.DoesNotContain("no message is sent");
    }

    [Test]
    [Arguments("short", "short")]
    [Arguments("two\nlines", "two lines")]
    public async Task Cut_LeavesAShortLine_AsItIs(string text, string expected) => await Assert.That(ReportText.Cut(text)).IsEqualTo(expected);

    [Test]
    public async Task Cut_EndsAtASentence_ElseAtAWord()
    {
        var sentence = string.Join(' ', Enumerable.Repeat("word", 30)) + ".";
        await Assert.That(ReportText.Cut(sentence + " " + new string('y', 300))).IsEqualTo(sentence);
        await Assert.That(ReportText.Cut(string.Join(' ', Enumerable.Repeat("word", 100)))).EndsWith("word …");
        await Assert.That(ReportText.Cut(new string('z', 400)).Length).IsLessThanOrEqualTo(260);
    }

    [Test]
    public async Task NuGetsAudit_IsNoFailureOfAProject()
    {
        await Assert.That(LoadedSolution.IsAudit("Msbuild failed when processing the file 'A.csproj' with message: Package 'YamlDotNet' 18.1.0 has a known high severity vulnerability, https://github.com/advisories/GHSA-r5w3-c3gf-w53h")).IsTrue();
        await Assert.That(LoadedSolution.IsAudit("Msbuild failed when processing the file 'A.csproj' with message: The SDK 'X' specified could not be found.")).IsFalse();
    }

    /// <summary>1 and 2 are answers — markers left, a check failed, a difference; a wrong input is none, whichever command it is given to.</summary>
    [Test]
    [Arguments("inventory None.slnx")]
    [Arguments("topology none.json a b")]
    [Arguments("compare none.json none.json")]
    [Arguments("markers None")]
    [Arguments("markers --nope")]
    [Arguments("evaluate None.slnx")]
    [Arguments("modularize None.slnx")]
    [Arguments("baseline create None.slnx")]
    [Arguments("check None.slnx")]
    [Arguments("convert None.slnx")]
    [Arguments("join None.slnx --host Host")]
    [Arguments("nothing")]
    public async Task AWrongInput_IsExitCode4_OfEveryCommand(string arguments)
    {
        using var fixture = new Fixture(("readme.txt", ""));

        var (exitCode, output, error) = await TestSupport.RunToolAsync(fixture.Root, arguments.Split(' '));

        await Assert.That(exitCode).IsEqualTo(4).Because(output + error);
    }
}
