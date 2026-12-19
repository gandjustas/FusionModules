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
    public async Task AskedWithQuestionMarkOrH_TheHelpIsTheOneOfDoubleHelp_WithItsExitCode(string command)
    {
        string[] Of(string flag) => command.Length == 0 ? [flag] : [command, flag];

        var expected = await RunAsync(Of("--help"));

        await Assert.That(expected.ExitCode).IsEqualTo(0);
        await Assert.That(expected.Output).Contains("Usage: dotnet modules");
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
        await Assert.That(output).Contains("  -?, -h, --help           Show this help; every command takes it.");
    }

    [Test]
    public async Task AskedAfterOtherArguments_JoinAnswersWithTheHelp_NotWithAnError()
    {
        var (exitCode, output, error) = await RunAsync("join", "Solution.slnx", "--help");

        await Assert.That(exitCode).IsEqualTo(0);
        await Assert.That(output).Contains("Usage: dotnet modules");
        await Assert.That(error).IsEmpty();
    }

    /// <summary>The tool as the tests were built with it, in a directory with nothing in it to read.</summary>
    private static Task<(int ExitCode, string Output, string Error)> RunAsync(params string[] arguments) => TestSupport.RunToolAsync(Path.GetTempPath(), arguments);
}
