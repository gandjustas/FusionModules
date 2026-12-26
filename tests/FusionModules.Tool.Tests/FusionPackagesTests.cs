using System.Text;

namespace FusionModules.Tool.Tests;

/// <summary>FusionModules' packages of a solution brought to the tool's version before convert and join, and put back when nothing is written.</summary>
public class FusionPackagesTests
{
    private const string Web = "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <PropertyGroup>\n    <TargetFramework>net8.0</TargetFramework>\n  </PropertyGroup>\n</Project>\n";

    private static string WithPackage(string item) => $"<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <ItemGroup>\n    {item}\n  </ItemGroup>\n</Project>\n";

    /// <summary>As convert and join do it: their edits are in an overlay until the end; this one is on the disk, where MSBuild reads it.</summary>
    private static async Task<FusionPackages> BringAsync(Fixture fixture, string? leave = null, string restored = "", string version = "0.17.0", params string[] projects)
    {
        var overlay = new Overlay();
        Files.Overlay = overlay;
        var packages = await FusionPackages.BringAsync(fixture.Root, [.. projects.Select(project => fixture[project])], leave is null ? null : fixture[leave], version, "Debug", (_, _, _) => Task.FromResult(restored), _ => { }, CancellationToken.None);
        await Assert.That(overlay.Changed()).IsEmpty();
        await Assert.That(Files.Overlay).IsSameReferenceAs(overlay);
        return packages;
    }

    [Test]
    [Arguments("<PackageReference Include=\"FusionModules\" Version=\"0.5.0-join.c8\" />", "<PackageReference Include=\"FusionModules\" Version=\"0.17.0\" />")]
    [Arguments("<PackageReference Version=\"0.15.0\" Include=\"FusionModules.Testing\" />", "<PackageReference Version=\"0.17.0\" Include=\"FusionModules.Testing\" />")]
    [Arguments("<PackageReference Include=\"FusionModules.EntityFrameworkCore\">\n      <Version>0.15.0</Version>\n    </PackageReference>", "<PackageReference Include=\"FusionModules.EntityFrameworkCore\">\n      <Version>0.17.0</Version>\n    </PackageReference>")]
    [Arguments("<PackageReference Include=\"FusionModules\" Version=\"0.*\" />", "<PackageReference Include=\"FusionModules\" Version=\"0.17.0\" />")]
    [Arguments("<PackageReference Include=\"FusionModules\" Version=\"0.17.0-preview.0.3\" />", "<PackageReference Include=\"FusionModules\" Version=\"0.17.0\" />")]
    [Arguments("<PackageReference Include=\"FusionModules\" Version=\"0.17.0\" />", null)]
    [Arguments("<PackageReference Include=\"FusionModules\" Version=\"0.17\" />", null)]
    [Arguments("<PackageReference Include=\"FusionModules\" Version=\"[0.9.0]\" />", "<PackageReference Include=\"FusionModules\" Version=\"0.17.0\" />")]
    [Arguments("<PackageReference Include=\"FusionModules\" Version=\"0.18.0\" />", null)]
    [Arguments("<PackageReference Include=\"FusionModulesOfAnother\" Version=\"0.1.0\" />", null)]
    [Arguments("<!-- <PackageReference Include=\"FusionModules\" Version=\"0.1.0\" /> --><PackageReference Include=\"FusionModules\" Version=\"0.17.0\" />", null)]
    [Arguments("<PackageReference Include=\"FusionModules\" />\n    <PackageReference Include=\"Marten\" Version=\"6.4.1\" />", null)]
    public async Task AVersionBelowTheTools_IsTheTools_AndNoOtherChanges(string item, string? raised)
    {
        using var fixture = new Fixture(("Shop/Shop.csproj", WithPackage(item)));
        var packages = await BringAsync(fixture, projects: "Shop/Shop.csproj");

        await Assert.That(await File.ReadAllTextAsync(fixture["Shop/Shop.csproj"])).IsEqualTo(WithPackage(raised ?? item));
        await Assert.That(packages.Changed.Count).IsEqualTo(raised is null ? 0 : 1);
        await Assert.That(packages.Notes.Any(note => note.Contains("newer than this tool", StringComparison.Ordinal))).IsEqualTo(item.Contains("0.18.0", StringComparison.Ordinal));
    }

    [Test]
    public async Task TheVersion_IsRaisedWhereTheSolutionKeepsIt_AndPutBack()
    {
        // Central versions, one read from a property that Directory.Build.props sets; CRLF and the byte order mark stay.
        const string Central = "<Project>\r\n  <ItemGroup>\r\n    <PackageVersion Include=\"FusionModules\" Version=\"$(FusionVersion)\" />\r\n    <PackageVersion Include=\"FusionModules.Testing\" Version=\"0.14.0\" />\r\n    <PackageVersion Include=\"Marten\" Version=\"0.14.0\" />\r\n  </ItemGroup>\r\n</Project>\r\n";
        using var fixture = new Fixture(
            (".git/HEAD", "ref\n"),
            ("Directory.Build.props", "<Project>\n  <PropertyGroup>\n    <FusionVersion>0.14.0</FusionVersion>\n  </PropertyGroup>\n</Project>\n"),
            ("src/Shop/Shop.csproj", WithPackage("<PackageReference Include=\"FusionModules\" />")));
        await File.WriteAllTextAsync(fixture["Directory.Packages.props"], Central, new UTF8Encoding(true));
        var before = await File.ReadAllBytesAsync(fixture["Directory.Packages.props"]);

        var packages = await BringAsync(fixture, projects: "src/Shop/Shop.csproj");

        await Assert.That(await File.ReadAllTextAsync(fixture["Directory.Build.props"])).Contains("<FusionVersion>0.17.0</FusionVersion>");
        await Assert.That(await File.ReadAllTextAsync(fixture["Directory.Packages.props"])).IsEqualTo(Central.Replace("FusionModules.Testing\" Version=\"0.14.0", "FusionModules.Testing\" Version=\"0.17.0", StringComparison.Ordinal));
        await Assert.That((await File.ReadAllBytesAsync(fixture["Directory.Packages.props"]))[0]).IsEqualTo((byte)0xEF);
        await Assert.That(packages.Notes.Single()).Contains("0.14.0 → 0.17.0").And.Contains("Directory.Build.props, Directory.Packages.props");

        packages.Undo();
        await Assert.That((await File.ReadAllBytesAsync(fixture["Directory.Packages.props"])).AsSpan().SequenceEqual(before)).IsTrue();
        await Assert.That(await File.ReadAllTextAsync(fixture["Directory.Build.props"])).Contains("<FusionVersion>0.14.0</FusionVersion>");
    }

    /// <summary>join --dry-run takes minutes: a package the user added meanwhile was gone with the version put back.</summary>
    [Test]
    public async Task AFileTheUserChangedMeanwhile_StaysAsTheyHaveIt_TheOthersArePutBack()
    {
        var item = WithPackage("<PackageReference Include=\"FusionModules\" Version=\"0.15.0\" />");
        using var fixture = new Fixture(("Shop/Shop.csproj", item), ("Basket/Basket.csproj", item));
        var packages = await BringAsync(fixture, projects: ["Shop/Shop.csproj", "Basket/Basket.csproj"]);
        var edited = (await File.ReadAllTextAsync(fixture["Shop/Shop.csproj"])).Replace("</ItemGroup>", "  <PackageReference Include=\"Marten\" Version=\"7.0.0\" />\n  </ItemGroup>", StringComparison.Ordinal);
        await File.WriteAllTextAsync(fixture["Shop/Shop.csproj"], edited);

        packages.Undo();

        await Assert.That(await File.ReadAllTextAsync(fixture["Shop/Shop.csproj"])).IsEqualTo(edited);
        await Assert.That(await File.ReadAllTextAsync(fixture["Basket/Basket.csproj"])).IsEqualTo(item);
    }

    [Test]
    [Arguments("Debug", 0)]
    [Arguments("Release", 1)]
    public async Task AReferenceOnACondition_CountsWhereItHolds(string on, int added)
    {
        using var fixture = new Fixture(
            ("Orders/Orders.csproj", WithPackage("<PackageReference Include=\"FusionModules\" Version=\"0.17.0\" />").Replace("<ItemGroup>", $"<ItemGroup Condition=\"'$(Configuration)' == '{on}'\">", StringComparison.Ordinal)), ("Orders/Program.cs", "\n"),
            ("Client/Client.csproj", Web), ("Client/Program.cs", "\n"));

        var packages = await BringAsync(fixture, projects: ["Orders/Orders.csproj", "Client/Client.csproj"]);

        await Assert.That(packages.Changed.Count).IsEqualTo(added);
        await Assert.That(packages.Notes.Exists(note => note.StartsWith("Orders/Orders.csproj: references FusionModules on a condition", StringComparison.Ordinal))).IsEqualTo(added == 1);
    }

    [Test]
    public async Task AVersionNoSourceHas_IsAnInputError_AndNothingIsChanged()
    {
        var item = WithPackage("<PackageReference Include=\"FusionModules\" Version=\"0.15.0\" />");
        using var fixture = new Fixture(("Shop/Shop.csproj", item));

        var error = await Assert.That(async () => _ = await BringAsync(fixture, restored: "Shop.csproj : error NU1102: Unable to find package FusionModules with version (>= 0.17.0)", projects: "Shop/Shop.csproj")).Throws<InventoryInputException>();

        await Assert.That(error!.Message).Contains("have no FusionModules 0.17.0").And.Contains("nuget.config");
        await Assert.That(await File.ReadAllTextAsync(fixture["Shop/Shop.csproj"])).IsEqualTo(item);
    }

    [Test]
    public async Task AVersionNuGetsCachedListDoesNotHaveYet_IsAskedOfTheSources_ForEachPackageOnce()
    {
        // 0.20.0, minutes after its release: nuget.org had it, the list NuGet had cached had not, and convert said to add nuget.org.
        const string Missing = "error NU1102: Unable to find package FusionModules with version (>= 0.17.0)";
        using var fixture = new Fixture(
            ("Shop/Shop.csproj", WithPackage("<PackageReference Include=\"FusionModules\" Version=\"0.15.0\" />")),
            ("Basket/Basket.csproj", WithPackage("<PackageReference Include=\"FusionModules\" Version=\"0.15.0\" />")),
            ("Data/Data.csproj", WithPackage("<PackageReference Include=\"FusionModules.EntityFrameworkCore\" Version=\"0.15.0\" />")));
        var restored = new List<string>();

        var packages = await FusionPackages.BringAsync(fixture.Root, [fixture["Shop/Shop.csproj"], fixture["Basket/Basket.csproj"], fixture["Data/Data.csproj"]], null, "0.17.0", "Debug", (project, fresh, _) =>
        {
            restored.Add($"{Path.GetFileNameWithoutExtension(project)} {fresh}");
            return Task.FromResult(fresh ? string.Empty : Missing);
        }, _ => { }, CancellationToken.None);

        await Assert.That(restored).IsEquivalentTo(["Shop False", "Shop True", "Data True"]);
        await Assert.That(packages.Notes.Single()).Contains("0.15.0 → 0.17.0");
    }

    [Test]
    public async Task WithNoReferenceInTheSolution_EachServiceGetsOne_AndNothingElse()
    {
        using var fixture = new Fixture(
            ("Orders/Orders.csproj", Web), ("Orders/Program.cs", "\n"),
            ("Jobs/Jobs.csproj", Web.Replace("Sdk.Web", "Sdk.Worker", StringComparison.Ordinal)), ("Jobs/Program.cs", "\n"),
            ("Old/Old.csproj", Web.Replace("net8.0", "net6.0", StringComparison.Ordinal)), ("Old/Program.cs", "\n"),
            ("Tests/Tests.csproj", Web.Replace("</Project>", "  <ItemGroup>\n    <PackageReference Include=\"Microsoft.NET.Test.Sdk\" Version=\"17.0.0\" />\n  </ItemGroup>\n</Project>", StringComparison.Ordinal)), ("Tests/Program.cs", "\n"),
            ("Common/Common.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />\n"),
            ("Host/Host.csproj", Web), ("Host/Program.cs", "\n"));

        var packages = await BringAsync(fixture, leave: "Host/Host.csproj", projects: ["Orders/Orders.csproj", "Jobs/Jobs.csproj", "Old/Old.csproj", "Tests/Tests.csproj", "Common/Common.csproj", "Host/Host.csproj"]);

        await Assert.That(packages.Changed.Select(file => Path.GetFileName(file)).Order(StringComparer.Ordinal)).IsEquivalentTo(["Jobs.csproj", "Orders.csproj"]);
        await Assert.That(await File.ReadAllTextAsync(fixture["Orders/Orders.csproj"])).Contains("<PackageReference Include=\"FusionModules\" Version=\"0.17.0\" />");
    }

    [Test]
    public async Task WhereOneServiceHasTheReference_TheOthersAreLeftOut()
    {
        using var fixture = new Fixture(
            ("Orders/Orders.csproj", WithPackage("<PackageReference Include=\"FusionModules\" Version=\"0.17.0\" />")), ("Orders/Program.cs", "\n"),
            ("Client/Client.csproj", Web), ("Client/Program.cs", "\n"));

        await Assert.That((await BringAsync(fixture, projects: ["Orders/Orders.csproj", "Client/Client.csproj"])).Changed).IsEmpty();
    }

    [Test]
    public async Task UnderCentralVersions_TheAddedReferenceHasNone_AndTheVersionIsCentral()
    {
        using var fixture = new Fixture(
            (".git/HEAD", "ref\n"),
            ("Directory.Packages.props", "<Project>\n  <PropertyGroup>\n    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>\n  </PropertyGroup>\n  <ItemGroup>\n    <PackageVersion Include=\"Marten\" Version=\"6.4.1\" />\n  </ItemGroup>\n</Project>\n"),
            ("Orders/Orders.csproj", Web), ("Orders/Program.cs", "\n"), ("Basket/Basket.csproj", Web), ("Basket/Program.cs", "\n"));

        await BringAsync(fixture, projects: ["Orders/Orders.csproj", "Basket/Basket.csproj"]);

        await Assert.That(await File.ReadAllTextAsync(fixture["Orders/Orders.csproj"])).Contains("<PackageReference Include=\"FusionModules\" />");
        await Assert.That((await File.ReadAllTextAsync(fixture["Directory.Packages.props"])).Split("<PackageVersion Include=\"FusionModules\" Version=\"0.17.0\" />").Length).IsEqualTo(2);
    }

    [Test]
    public async Task UnderCentralVersions_ThatEachProjectTurnsOnItself_TheAddedReferenceHasNone()
    {
        // pitstop: ManagePackageVersionsCentrally in every project, a Directory.Packages.props without it — a Version there is NU1008.
        using var fixture = new Fixture(
            (".git/HEAD", "ref\n"),
            ("Directory.Packages.props", "<Project>\n  <ItemGroup>\n    <PackageVersion Include=\"Marten\" Version=\"6.4.1\" />\n  </ItemGroup>\n</Project>\n"),
            ("Orders/Orders.csproj", Web.Replace("<TargetFramework>", "<ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>\n    <TargetFramework>", StringComparison.Ordinal)), ("Orders/Program.cs", "\n"));

        await BringAsync(fixture, projects: "Orders/Orders.csproj");

        await Assert.That(await File.ReadAllTextAsync(fixture["Orders/Orders.csproj"])).Contains("<PackageReference Include=\"FusionModules\" />");
        await Assert.That(await File.ReadAllTextAsync(fixture["Directory.Packages.props"])).Contains("<PackageVersion Include=\"FusionModules\" Version=\"0.17.0\" />");
    }

    [Test]
    [Arguments("net6.0", 0)]
    [Arguments("net9.0", 1)]
    public async Task AFrameworkReadFromAProperty_InAFileTheBuildFileImports_IsReadThere(string framework, int changed)
    {
        using var fixture = new Fixture(
            (".git/HEAD", "ref\n"),
            ("Directory.Build.props", "<Project>\n  <Import Project=\".\\common.props\" />\n</Project>\n"),
            ("common.props", $"<Project>\n  <PropertyGroup>\n    <DefaultTargetFramework>{framework}</DefaultTargetFramework>\n  </PropertyGroup>\n</Project>\n"),
            ("Orders/Orders.csproj", Web.Replace("net8.0", "$(DefaultTargetFramework)", StringComparison.Ordinal)), ("Orders/Program.cs", "\n"));

        await Assert.That((await BringAsync(fixture, projects: "Orders/Orders.csproj")).Changed.Count).IsEqualTo(changed);
    }

    /// <summary>A reference added to a project written `Include="A"/>` was a diff of 40 lines: every tag was written anew.</summary>
    [Test]
    [Arguments("\n")]
    [Arguments("\r\n")]
    public async Task AReferenceAdded_IsOneLineOfTheProject_HoweverTheRestIsWritten(string newLine)
    {
        const string Written = "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <PropertyGroup Condition='&apos;$(A)&apos; != &quot;b&quot;'>\n    <TargetFramework>net10.0</TargetFramework>\n  </PropertyGroup>\n  <ItemGroup>\n    <InternalsVisibleTo Include=\"Host.Tests\"/>\n  </ItemGroup>\n" +
            "  <ItemGroup>\n    <!-- <PackageReference Include=\"Old\"/> -->\n    <PackageReference Include=\"Serilog\"\n                      Version=\"4.0.0\"/>\n  </ItemGroup>\n</Project>\n";
        using var fixture = new Fixture(("Orders.csproj", Written.ReplaceLineEndings(newLine)));

        var edit = ProjectFile.Load(fixture["Orders.csproj"]);
        edit.AddItem("PackageReference", "FusionModules", ("Version", "1.0.0"));
        edit.Save();

        await Assert.That(await File.ReadAllTextAsync(fixture["Orders.csproj"])).IsEqualTo(
            Written.Replace("Version=\"4.0.0\"/>\n", "Version=\"4.0.0\"/>\n    <PackageReference Include=\"FusionModules\" Version=\"1.0.0\" />\n", StringComparison.Ordinal).ReplaceLineEndings(newLine));
    }

    [Test]
    [Arguments("net6.0", 0)]
    [Arguments("net9.0", 1)]
    public async Task AFrameworkReadFromAProperty_IsReadWhereItIsSet(string framework, int changed)
    {
        using var fixture = new Fixture(
            (".git/HEAD", "ref\n"),
            ("Directory.Build.props", $"<Project>\n  <PropertyGroup>\n    <DefaultTargetFramework>{framework}</DefaultTargetFramework>\n  </PropertyGroup>\n</Project>\n"),
            ("Orders/Orders.csproj", Web.Replace("net8.0", "$(DefaultTargetFramework)", StringComparison.Ordinal)), ("Orders/Program.cs", "\n"));

        await Assert.That((await BringAsync(fixture, projects: "Orders/Orders.csproj")).Changed.Count).IsEqualTo(changed);
    }
}
