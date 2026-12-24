namespace FusionModules.Tool.Tests;

/// <summary>The end of convert's and join's reports: what they verified, what they did not, and the guarantee given.</summary>
public class VerificationTests
{
    [Test]
    public async Task AllChecksHeld_IsStructuralVerification_AndTheRestIsListedAsNotVerified()
    {
        var verification = Verification.Of(new VerifiedStages(true, true, true), [], command: null, differencesFail: false);

        await Assert.That(verification.Guarantee).IsEqualTo("structural");
        await Assert.That(verification.Verdict).IsEqualTo("Structural verification passed.");
        await Assert.That(verification.Items.Where(i => i.Status == "verified").Select(i => i.Check)).IsEquivalentTo(
            ["builds", "host starts", "endpoints", "DI registrations", "middleware order", "hosted services", "health checks", "authentication schemes", "DbContexts"]);
        await Assert.That(verification.Items.Where(i => i.Status == "not-verified").Select(i => i.Check)).Contains("your command").And.Contains("message brokers").And.Contains("data and migrations");
    }

    [Test]
    public async Task ADifference_IsMarkedOnItsCheck_InJoin_AndFailsIt_InConvert()
    {
        string[] differences = ["- endpoint: GET /orders", "+ registration: Scoped IClock -> SystemClock", "+ registration: Scoped IFoo -> Foo"];

        var joined = Verification.Of(new VerifiedStages(true, true, true), differences, null, differencesFail: false);
        await Assert.That(joined.Guarantee).IsEqualTo("structural-with-differences");
        await Assert.That(joined.Items.Single(i => i.Check == "endpoints").Status).IsEqualTo("differs");
        await Assert.That(joined.Items.Single(i => i.Check == "endpoints").Detail).IsEqualTo("endpoint: GET /orders");
        await Assert.That(joined.Items.Single(i => i.Check == "DI registrations").Detail).StartsWith("2 differences, the first: registration: Scoped IClock");
        await Assert.That(joined.Items.Single(i => i.Check == "hosted services").Status).IsEqualTo("verified");

        var converted = Verification.Of(new VerifiedStages(true, true, true), differences, null, differencesFail: true);
        await Assert.That(converted.Guarantee).IsEqualTo("none");
        await Assert.That(converted.Verdict).IsEqualTo("Not verified: endpoints failed, DI registrations failed.");
    }

    [Test]
    [Arguments("- model Shop.ShopContext: Order: ToTable(orders)", "DbContexts")]
    [Arguments("- status timeout", "host starts")]
    [Arguments("+ something new: X", "what the hosts compose otherwise")]
    public async Task NoDifference_IsBesideAVerdictOfPassed(string difference, string check)
    {
        var verification = Verification.Of(new VerifiedStages(true, true, true), [difference], null, differencesFail: true);

        await Assert.That(verification.Guarantee).IsEqualTo("none");
        await Assert.That(verification.Verdict).IsEqualTo($"Not verified: {check} failed.");
    }

    [Test]
    public async Task WhatAHostStoppedShortOf_IsNotVerified_AndTheVerdictSaysSo()
    {
        var verification = Verification.Of(new VerifiedStages(true, true, true), [], null, differencesFail: true,
            inPart: new Dictionary<string, List<string>>(StringComparer.Ordinal) { ["middleware order"] = ["shop"], ["endpoints"] = ["shop", "basket"] });

        await Assert.That(verification.Items.Single(i => i.Check == "endpoints").Status).IsEqualTo("not-verified");
        await Assert.That(verification.Items.Single(i => i.Check == "middleware order").Status).IsEqualTo("not-verified");
        await Assert.That(verification.Items.Single(i => i.Check == "DI registrations").Status).IsEqualTo("verified");
        await Assert.That(verification.Verdict).IsEqualTo("Structural verification passed; compared in part: endpoints of shop, basket; middleware order of shop.");
    }

    [Test]
    public async Task AFailedBuild_LeavesTheRestNotReached()
    {
        var verification = Verification.Of(new VerifiedStages(false, null, null), [], null, differencesFail: false);

        await Assert.That(verification.Guarantee).IsEqualTo("none");
        await Assert.That(verification.Items.Single(i => i.Check == "endpoints").Status).IsEqualTo("not-reached");
        await Assert.That(verification.Verdict).StartsWith("Not verified: builds failed, host starts not reached");
    }

    [Test]
    public async Task TheUsersCommand_IsFunctionalBehaviour_AndItsVerdictIsSaid()
    {
        var passed = Verification.Of(new VerifiedStages(true, true, true), [], new VerifyCommandReport { Command = "dotnet test", ExitCode = 0 }, false);
        await Assert.That(passed.Items.Single(i => i.Check == "your command").Status).IsEqualTo("verified");
        await Assert.That(passed.Verdict).IsEqualTo("Structural verification passed; your command passed.");

        var failed = Verification.Of(new VerifiedStages(true, true, true), [], new VerifyCommandReport { Command = "dotnet test", ExitCode = 1 }, false);
        await Assert.That(failed.Items.Single(i => i.Check == "your command").Detail).IsEqualTo("dotnet test: exit 1");
        await Assert.That(failed.Verdict).EndsWith("; your command failed.");
    }

    [Test]
    [Arguments("- endpoint: GET /x", "endpoint")]
    [Arguments("+ DbContext: Orders", "DbContext")]
    [Arguments("pipeline: A > B -> B > A", "pipeline")]
    [Arguments("registration order of IClock: A, B -> B, A", "registration order of IClock")]
    public async Task ADifferenceLine_HasItsCategoryBeforeTheColon(string line, string category) =>
        await Assert.That(Verification.Category(line)).IsEqualTo(category);

    [Test]
    public async Task TheCommand_RunsInACopyWithTheResult_NotInTheTree()
    {
        using var fixture = new Fixture(("a.txt", "as it is"));
        var overlay = new Overlay();
        overlay.Set(fixture["b.txt"], "the result");
        var command = OperatingSystem.IsWindows() ? "if exist b.txt (exit 0) else (exit 7)" : "test -f b.txt";

        var report = await Verification.RunCommandAsync(command, fixture.Root, overlay, fixture["work"], _ => { }, CancellationToken.None);

        await Assert.That(report.ExitCode).IsEqualTo(0).Because(report.Output);
        await Assert.That(File.Exists(fixture["b.txt"])).IsFalse();
    }
}
