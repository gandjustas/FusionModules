namespace FusionModules.Tool.Tests;

/// <summary>What stopped the tools on open solutions, and is in many of them: an SDK this machine has not, a project NuGet cannot read.</summary>
public class UnusualSolutionsTests
{
    private const string Program = "var app = WebApplication.CreateBuilder(args).Build();\napp.MapGet(\"/\", () => new Shop.Order().Name);\napp.Run();\nnamespace Shop { public class Order { public string Name => \"one\"; } }";

    /// <summary>A .slnx is read without dotnet: each project then failed for the SDK, and the answer was "the solution's projects are all tests".</summary>
    [Test]
    [Arguments("evaluate")]
    [Arguments("inventory")]
    [Arguments("convert")]
    public async Task AnSdkThatIsNotInstalled_IsSaidOnce_AndFirst(string command)
    {
        using var fixture = new Fixture(
            ("global.json", """{ "sdk": { "version": "1.0.7", "rollForward": "disable" } }"""),
            ("Api/Api.csproj", Fixture.Project("Microsoft.NET.Sdk.Web")), ("Api/Program.cs", Program),
            ("Shop.slnx", """<Solution><Project Path="Api/Api.csproj" /></Solution>"""));

        var (exitCode, output, error) = await TestSupport.RunToolAsync(fixture.Root, command, "Shop.slnx");

        await Assert.That(exitCode).IsEqualTo(4);
        await Assert.That(output.Trim()).IsEqualTo("");
        await Assert.That(error).Contains("global.json asks for the .NET SDK 1.0.7, which is not installed here (installed: ");
        await Assert.That(error).DoesNotContain("aka.ms");
    }

    /// <summary>Visual Studio's docker-compose.dcproj stopped the restore of the whole solution, and the code was read without its packages.</summary>
    [Test]
    public async Task AProjectNuGetCannotRead_DoesNotStopTheRestoreOfTheOthers()
    {
        using var fixture = new Fixture(
            ("docker-compose.dcproj", "<Project>"),
            ("Api/Api.csproj", Fixture.Project("Microsoft.NET.Sdk.Web")), ("Api/Program.cs", Program),
            ("Shop.slnx", """<Solution><Project Path="docker-compose.dcproj" Type="Classic C#" /><Project Path="Api/Api.csproj" /></Solution>"""));

        var (exitCode, output, error) = await TestSupport.RunToolAsync(fixture.Root, "evaluate", "Shop.slnx", "--no-inventory", "-o", "report");

        await Assert.That(exitCode).IsEqualTo(0).Because(output + error);
        await Assert.That(await File.ReadAllTextAsync(fixture["report/evaluate.md"])).DoesNotContain("Restore reported errors");
        await Assert.That(output).Contains("1 project, 2 types reached from 1 entry");
    }
}
