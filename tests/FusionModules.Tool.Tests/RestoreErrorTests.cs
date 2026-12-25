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
    public async Task ALineWithoutItsError_AndACompilersError_AreKept()
    {
        await Assert.That(HostBuilder.ErrorLines("A.csproj : error NU1102:   - Found 1 version(s) in x")).Count().IsEqualTo(1);
        await Assert.That(HostBuilder.ErrorLines("P.cs(1,2): error CS1002: ; expected [A.csproj]\nP.cs(1,2): warning CS1: x [A.csproj]")).Count().IsEqualTo(1);
    }
}
