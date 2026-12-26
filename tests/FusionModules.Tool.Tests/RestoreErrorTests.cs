namespace FusionModules.Tool.Tests;

/// <summary>
/// NuGet's errors of several lines: join on eShop, minutes after a release, said "Versions from library-packs were
/// not considered" and not which package was missing — the lines sort by their spaces, and the last ones were warnings.
/// </summary>
public class RestoreErrorTests
{
    private const string Output = """
        Determining projects to restore...
        C:\eShop\tests\A\A.csproj : error NU1102: Unable to find package FusionModules.Testing with version (>= 0.23.0) [C:\eShop\eShop.slnx]
        C:\eShop\tests\B\B.csproj : error NU1102: Unable to find package FusionModules.Testing with version (>= 0.23.0) [C:\eShop\eShop.slnx]
        C:\eShop\tests\A\A.csproj : error NU1102:   - Found 24 version(s) in nuget.org [ Nearest version: 0.22.0 ] [C:\eShop\eShop.slnx]
        C:\eShop\tests\A\A.csproj : error NU1102:   - Versions from C:\Program Files\dotnet\library-packs were not considered [C:\eShop\eShop.slnx]
        C:\eShop\tests\B\B.csproj : error NU1102:   - Found 24 version(s) in nuget.org [ Nearest version: 0.22.0 ] [C:\eShop\eShop.slnx]
        C:\eShop\tests\B\B.csproj : error NU1102:   - Versions from C:\Program Files\dotnet\library-packs were not considered [C:\eShop\eShop.slnx]
        C:\eShop\tests\A\A.csproj : warning NU1903: Package 'YamlDotNet' 18.1.0 has a known high severity vulnerability [C:\eShop\eShop.slnx]
        """;

    [Test]
    public async Task AnErrorOfSeveralLines_IsOne_WithWhatTheSourceHas_BesideItsOwnProject()
    {
        var errors = HostBuilder.FirstErrors(Output);

        await Assert.That(errors).Count().IsEqualTo(2);
        await Assert.That(errors[0]).IsEqualTo(@"C:\eShop\tests\A\A.csproj : error NU1102: Unable to find package FusionModules.Testing with version (>= 0.23.0); Found 24 version(s) in nuget.org [ Nearest version: 0.22.0 ] [C:\eShop\eShop.slnx]");
        await Assert.That(errors[1]).StartsWith(@"C:\eShop\tests\B\B.csproj : error NU1102: Unable to find package");
        await Assert.That(HostBuilder.ErrorProject(errors[0])).IsEqualTo(@"C:\eShop\tests\A\A.csproj");
    }

    [Test]
    public async Task ItIsAPackageOfOurs_ThatTheSourcesLack_SoTheSourcesAreAskedAgain()
    {
        await Assert.That(FusionPackages.Missing(Output)).IsTrue();
        await Assert.That(FusionPackages.Missing(Output.Replace("FusionModules.Testing", "YamlDotNet", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task ATaskThatThrew_IsOneError_WithItsException_AndNoStack()
    {
        const string Task = """
            C:\n\GitVersioning.targets(17,5): error MSB4018: The "GetBuildVersion" task failed unexpectedly. [C:\n\P.proj]
            C:\n\GitVersioning.targets(17,5): error MSB4018: GitVersioning.GitException: Shallow clone lacks the objects required. [C:\n\P.proj]
            C:\n\GitVersioning.targets(17,5): error MSB4018:  ---> GitVersioning.GitException: A commit could not be found. [C:\n\P.proj]
            C:\n\GitVersioning.targets(17,5): error MSB4018:    at GitVersioning.GitRepository.GetCommit(GitObjectId sha) [C:\n\P.proj]
            C:\n\GitVersioning.targets(17,5): error MSB4018:    --- End of inner exception stack trace --- [C:\n\P.proj]
            """;

        await Assert.That(string.Join('\n', HostBuilder.FirstErrors(Task))).IsEqualTo(
            """C:\n\GitVersioning.targets(17,5): error MSB4018: The "GetBuildVersion" task failed unexpectedly.; GitVersioning.GitException: Shallow clone lacks the objects required. [C:\n\P.proj]""");
    }

    [Test]
    public async Task AnSdkThatIsNotInstalled_IsNamed_WithTheFileThatAsksForIt()
    {
        const string Refusal = """
            A compatible .NET SDK was not found.

            Requested SDK version: 8.0.413
            global.json file: C:\s\global.json

            Installed SDKs:
            10.0.405 [C:\Program Files\dotnet\sdk]
            11.0.101 [C:\Program Files\dotnet\sdk]

            Install the [8.0.413] .NET SDK or update [C:\s\global.json] to match an installed SDK.

            Learn about SDK resolution:
            https://aka.ms/dotnet/sdk-not-found
            """;

        await Assert.That(ProcessRunner.Tail(Refusal, 5)).IsEqualTo(
            @"C:\s\global.json asks for the .NET SDK 8.0.413, which is not installed here (installed: 10.0.405, 11.0.101). Install it, or let that file take another: its version, or its rollForward.");
    }

    [Test]
    public async Task ALineWithoutItsError_AndACompilersError_AreKept()
    {
        await Assert.That(HostBuilder.ErrorLines("A.csproj : error NU1102:   - Found 1 version(s) in x")).Count().IsEqualTo(1);
        await Assert.That(HostBuilder.ErrorLines("P.cs(1,2): error CS1002: ; expected [A.csproj]\nP.cs(1,2): warning CS1: x [A.csproj]")).Count().IsEqualTo(1);
    }
}
