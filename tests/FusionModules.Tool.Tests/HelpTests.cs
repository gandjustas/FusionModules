namespace FusionModules.Tool.Tests;

/// <summary>The three ways to ask for help, as <c>dotnet</c> takes them: -?, -h and --help, at the top and in each command.</summary>
public class HelpTests
{
    [Test]
    [Arguments("")]
    [Arguments("inventory")]
    [Arguments("compare")]
    [Arguments("topology")]
    [Arguments("convert")]
    [Arguments("join")]
    [Arguments("markers")]
    [Arguments("evaluate")]
    [Arguments("modularize")]
    [Arguments("check")]
    [Arguments("baseline")]
    public async Task AskedWithQuestionMarkOrH_TheHelpIsTheOneOfDoubleHelp_WithItsExitCode(string command)
    {
        string[] Of(string flag) => command.Length == 0 ? [flag] : [command, flag];

        var expected = await RunAsync(Of("--help"));

        await Assert.That(expected.ExitCode).IsEqualTo(0);
        await Assert.That(expected.Output).Contains("dotnet modules");
        foreach (var flag in new[] { "-?", "-h" })
        {
            var actual = await RunAsync(Of(flag));

            await Assert.That(actual.ExitCode).IsEqualTo(expected.ExitCode);
            await Assert.That(actual.Output).IsEqualTo(expected.Output);
            await Assert.That(actual.Error).IsEqualTo(expected.Error);
        }
    }

    [Test]
    public async Task TheHelp_NamesTheThreeFlagsThatAskForIt()
    {
        var (exitCode, output, _) = await RunAsync("--help");

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(output).Contains("-?, -h, --help");
    }

    [Test]
    public async Task AskedAfterOtherArguments_JoinAnswersWithTheHelp_NotWithAnError()
    {
        var (exitCode, output, error) = await RunAsync("join", "Solution.slnx", "--help");

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(output).Contains("dotnet modules");
        await Assert.That(error).IsEmpty();
    }

    [Test]
    public async Task ACommandsHelp_IsItsOwnOptions_AndItsExitCodes()
    {
        var (exitCode, output, _) = await RunAsync("join", "-h");

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(output).Contains("dotnet modules join").And.Contains("--host <project>").And.Contains("Exit code 0 joined").And.DoesNotContain("--objective");
    }

    [Test]
    [Arguments(1, "Unknown command 'nope'.", "nope")]
    [Arguments(1, "markers does not take --jsno.", "markers", "--jsno")]
    [Arguments(4, "convert does not take -o:", "convert", "App.slnx", "-o", "x.json")]
    [Arguments(4, "Option '--host' is required.", "join", "App.slnx")]
    [Arguments(4, "--label is not check's.", "check", "--label", "x")]
    [Arguments(4, "--detail expects folders, files or types, not 'lines'.", "evaluate", "App.slnx", "--detail", "lines")]
    [Arguments(1, "topology does not take --modles.", "topology", "App.slnx", "--modules", "--modles")]
    public async Task AWrongCommandLine_IsALine_AndTheCommandsExitCode(int exit, string message, params string[] arguments)
    {
        var (exitCode, output, error) = await RunAsync(arguments);

        await Assert.That(exitCode).IsEqualTo(exit);
        await Assert.That(error).Contains(message).And.Contains("--help' for ");
        await Assert.That(output).IsEmpty();
    }

    [Test]
    public async Task TheVersion_IsTheTools() => await Assert.That((await RunAsync("--version")).Output.Trim()).IsEqualTo(Program.Version);

    /// <summary>The tool as the tests were built with it, in a directory with nothing in it to read.</summary>
    private static Task<(int ExitCode, string Output, string Error)> RunAsync(params string[] arguments) => TestSupport.RunToolAsync(Path.GetTempPath(), arguments);
}
