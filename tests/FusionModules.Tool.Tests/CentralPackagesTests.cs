using FusionModules.Tool.Modularize;

namespace FusionModules.Tool.Tests;

/// <summary>Central package management as MSBuild finds it: modularize, its phase 1 and join read it one way.</summary>
public class CentralPackagesTests
{
    /// <summary>The review of 0.25, in the other reader: an item is one however its attributes are written, and one in a comment is none.</summary>
    [Test]
    [Arguments("<PackageVersion Include='AutoMapper' Version='12.0.1' />", "12.0.1")]
    [Arguments("<PackageVersion Version=\"12.0.1\" Include=\"AutoMapper\" />", "12.0.1")]
    [Arguments("<PackageVersion Include=\"AutoMapper\" Condition=\"'$(A)' != ''\"><Version>12.0.1</Version></PackageVersion>", "12.0.1")]
    [Arguments("<!-- <PackageVersion Include=\"AutoMapper\" Version=\"12.0.1\" /> -->", null)]
    public async Task AVersion_IsReadHoweverItIsWritten(string item, string? version)
    {
        using var fixture = new Fixture(("Directory.Packages.props", $"<Project>\n  <!-- <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally> -->\n  <ItemGroup>\n    {item}\n  </ItemGroup>\n</Project>\n"));

        var central = CentralPackages.For(fixture.Root);
        await Assert.That(central.Versions.GetValueOrDefault("AutoMapper")).IsEqualTo(version);
        await Assert.That(central.On).IsFalse();
    }

    private const string Managed = """
        <Project>
          <PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally></PropertyGroup>
          <ItemGroup><PackageVersion Include="AutoMapper" Version="12.0.1" /></ItemGroup>
        </Project>
        """;

    [Test]
    public async Task ADirectoryPackagesPropsAboveTheSolution_ManagesItsVersions()
    {
        // modularize looked only in the solution's folder: a repository with src/App.slnx and Directory.Packages.props at its root
        // got references with a Version (NU1008).
        using var fixture = new Fixture(("Directory.Packages.props", Managed), ("src/App.slnx", "<Solution />"));

        var central = CentralPackages.For(fixture["src"]);
        await Assert.That(central.On).IsTrue();
        await Assert.That(central.Versions["AutoMapper"]).IsEqualTo("12.0.1");
        await Assert.That(Repository.Read(fixture["src"]).Central).IsTrue();
    }

    [Test]
    public async Task ADirectoryPackagesPropsThatDoesNotTurnItOn_ManagesNothing()
    {
        // Any Directory.Packages.props was taken for management on, and references lost their Version (NU1015 then).
        using var fixture = new Fixture(("Directory.Packages.props", "<Project><ItemGroup><PackageVersion Include=\"AutoMapper\" Version=\"12.0.1\" /></ItemGroup></Project>"));

        await Assert.That(CentralPackages.For(fixture.Root).On).IsFalse();
        await Assert.That(Repository.Read(fixture.Root).Central).IsFalse();
        await Assert.That(Repository.Read(fixture.Root).CentralVersions.Count).IsEqualTo(0);
    }

    [Test]
    public async Task TheFlagInDirectoryBuildProps_TurnsItOn_AndARootStopsTheWalk()
    {
        using var fixture = new Fixture(
            ("Directory.Build.props", "<Project><PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally></PropertyGroup></Project>"),
            ("Directory.Packages.props", "<Project><ItemGroup><PackageVersion Include=\"AutoMapper\" Version=\"12.0.1\" /></ItemGroup></Project>"),
            ("work/Host/Host.csproj", "<Project />"));

        await Assert.That(CentralPackages.For(fixture["work/Host"]).On).IsTrue();
        await Assert.That(CentralPackages.For(fixture["work/Host"], root: fixture["work"]).File).IsNull();
    }

    /// <summary>food-delivery: the modules' folder has central versions, the host's beside it none (NU1015), and the other way round (NU1008).</summary>
    [Test]
    [Arguments("<PackageReference Include=\"FusionModules\" />", "Host", "<PackageReference Include=\"FusionModules\" Version=\"1.2.3\" />")]
    [Arguments("<PackageReference Include=\"FusionModules\" VersionOverride=\"1.4.0\" />", "Host", "<PackageReference Include=\"FusionModules\" Version=\"1.4.0\" />")]
    [Arguments("<PackageReference Include=\"FusionModules\" />", "src/Host", "<PackageReference Include=\"FusionModules\" />")]
    [Arguments("<PackageReference Include=\"FusionModules\" Version=\"1.0.0\" />", "Host", "<PackageReference Include=\"FusionModules\" Version=\"1.0.0\" />")]
    [Arguments("<PackageReference Include=\"FusionModules\" Version=\"1.0.0\" />", "src/Host", "<PackageReference Include=\"FusionModules\" />")]
    public async Task AReferenceInAnotherFolder_HasTheVersionThatFolderNeeds(string reference, string host, string expected)
    {
        using var fixture = new Fixture(
            ("src/Directory.Packages.props", "<Project><PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally><Fusion>1.2.3</Fusion></PropertyGroup><ItemGroup><PackageVersion Include=\"FusionModules\" Version=\"$(Fusion)\" /></ItemGroup></Project>"),
            ("src/Shop/Shop.csproj", $"<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup>{reference}</ItemGroup></Project>"));

        await Assert.That(CentralPackages.Move(System.Xml.Linq.XElement.Parse(reference), fixture["src/Shop/Shop.csproj"], fixture[host], fixture.Root).ToString()).IsEqualTo(expected);
    }
}
