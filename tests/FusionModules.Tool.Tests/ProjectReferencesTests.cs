namespace FusionModules.Tool.Tests;

/// <summary>What a project references, read without MSBuild: as MSBuild has it.</summary>
public class ProjectReferencesTests
{
    private const string Library = "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <TargetFramework>net10.0</TargetFramework>\n  </PropertyGroup>\n</Project>\n";

    /// <summary>The review of 0.25: an Exclude and a Remove were not read, and a pattern that covers the project itself gave it as its own reference.</summary>
    [Test]
    [Arguments("<ProjectReference Include=\"../**/*.csproj\" Exclude=\"../Shop/Shop.csproj\" />", "")]
    [Arguments("<ProjectReference Include=\"../**/*.csproj\" Exclude=\"../Shop/Shop.csproj;..\\**\\*Tests.csproj\" />", "")]
    [Arguments("<ProjectReference Include=\"../A/A.csproj;../B/B.csproj\" Exclude=\"../B/*.csproj\" />", "")]
    [Arguments("<ProjectReference Include=\"../A/A.csproj\" />\n    <ProjectReference Include=\"../B/B.csproj\" />\n    <ProjectReference Remove=\"..\\A\\A.csproj\" />", "")]
    [Arguments("<ProjectReference Remove=\"../A/A.csproj\" />\n    <ProjectReference Include=\"../A/A.csproj\" />", "")]
    [Arguments("<ProjectReference Remove=\"@(ProjectReference)\" />\n    <ProjectReference Include=\"../A/A.csproj\" />", "<ProjectReference Include=\"../B/B.csproj\" />")]
    [Arguments("<ProjectReference Remove=\"../*/B.csproj\" />\n    <ProjectReference Include=\"../A/A.csproj\" />", "<ProjectReference Include=\"$(MSBuildThisFileDirectory)B/B.csproj\" />")]
    public async Task TheReferences_AreMSBuilds(string items, string above)
    {
        using var fixture = new Fixture(
            ("Directory.Build.props", $"<Project>\n  <ItemGroup Condition=\"'$(MSBuildProjectName)' == 'Shop'\">\n    {above}\n  </ItemGroup>\n</Project>\n"),
            ("A/A.csproj", Library), ("B/B.csproj", Library), ("A.Tests/A.Tests.csproj", Library),
            ("Shop/Shop.csproj", Library.Replace("</Project>", $"  <ItemGroup>\n    {items}\n  </ItemGroup>\n</Project>", StringComparison.Ordinal)));

        var result = await ProcessRunner.RunAsync("dotnet", ["msbuild", fixture["Shop/Shop.csproj"], "-nologo", "-getItem:ProjectReference"], fixture.Root, TimeSpan.FromMinutes(2));
        using var json = System.Text.Json.JsonDocument.Parse(MsBuild.JsonOf(result.StandardOutput)!);
        var expected = json.RootElement.GetProperty("Items").GetProperty("ProjectReference").EnumerateArray().Select(item => Path.GetFileNameWithoutExtension(item.GetProperty("FullPath").GetString()!)!).ToList();

        await Assert.That(expected).IsNotEmpty();
        await Assert.That(ProjectReferences.Direct(fixture["Shop/Shop.csproj"]).Select(reference => Path.GetFileNameWithoutExtension(reference)!)).IsEquivalentTo(expected);
    }

    [Test]
    public async Task APatternThatCoversTheProjectItself_IsNoReferenceToIt()
    {
        using var fixture = new Fixture(("A/A.csproj", Library), ("Shop/Shop.csproj", Library.Replace("</Project>", "  <ItemGroup>\n    <ProjectReference Include=\"../**/*.csproj\" />\n  </ItemGroup>\n</Project>", StringComparison.Ordinal)));

        await Assert.That(ProjectReferences.Own(fixture["Shop/Shop.csproj"]).Select(reference => Path.GetFileNameWithoutExtension(reference)!)).IsEquivalentTo(["A"]);
    }
}
