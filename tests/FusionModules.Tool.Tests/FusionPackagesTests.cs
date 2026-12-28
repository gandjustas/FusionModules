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
    // The review of 0.25: single quotes, and a Version that is not the first element, were not read.
    [Arguments("<PackageReference Include='FusionModules' Version='0.15.0' />", "<PackageReference Include='FusionModules' Version='0.17.0' />")]
    [Arguments("<PackageReference Include=\"FusionModules\"\n      Condition=\"'$(A)' > '1'\" Version = \"0.15.0\" />", "<PackageReference Include=\"FusionModules\"\n      Condition=\"'$(A)' > '1'\" Version = \"0.17.0\" />")]
    [Arguments("<PackageReference Include=\"FusionModules\">\n      <PrivateAssets>all</PrivateAssets>\n      <Version><!-- was 0.1 --> 0.15.0 </Version>\n    </PackageReference>", "<PackageReference Include=\"FusionModules\">\n      <PrivateAssets>all</PrivateAssets>\n      <Version><!-- was 0.1 -->0.17.0</Version>\n    </PackageReference>")]
    [Arguments("<PackageReference Include=\"FusionModules; FusionModules.Testing\" Version=\"0.15.0\" />", "<PackageReference Include=\"FusionModules; FusionModules.Testing\" Version=\"0.17.0\" />")]
    [Arguments("<PackageReference Include=\"FusionModules\" Version=\"0.*\" />", "<PackageReference Include=\"FusionModules\" Version=\"0.17.0\" />")]
    [Arguments("<PackageReference Include=\"FusionModules\" Version=\"0.17.0-preview.0.3\" />", "<PackageReference Include=\"FusionModules\" Version=\"0.17.0\" />")]
    [Arguments("<PackageReference Include=\"FusionModules\" Version=\"0.17.0\" />", null)]
    [Arguments("<PackageReference Include=\"FusionModules\" Version=\"0.17\" />", null)]
    [Arguments("<PackageReference Include=\"FusionModules\" Version=\"[0.9.0]\" />", "<PackageReference Include=\"FusionModules\" Version=\"0.17.0\" />")]
    [Arguments("<PackageReference Include=\"FusionModules\" Version=\"0.18.0\" />", null)]
    [Arguments("<PackageReference Include=\"FusionModules\" Version=\"[0.15.0, 1.0.0)\" />", "<PackageReference Include=\"FusionModules\" Version=\"0.17.0\" />")]
    [Arguments("<PackageReference Include=\"FusionModules\" Version=\"0.18.*\" />", null)]
    // The review of 0.27: a range without its lower end, a value in pieces or written with an entity.
    [Arguments("<PackageReference Include=\"FusionModules\" Version=\"(0.17.0,)\" />", null)]
    [Arguments("<PackageReference Include=\"FusionModules\" Version=\"[0.17.0,)\" />", "<PackageReference Include=\"FusionModules\" Version=\"0.17.0\" />")]
    [Arguments("<PackageReference Include=\"FusionModules\" Version=\"0.18.&#48;\" />", null)]
    [Arguments("<PackageReference Include=\"FusionModules\" Version=\"0.1&#x35;.0\" />", "<PackageReference Include=\"FusionModules\" Version=\"0.17.0\" />")]
    [Arguments("<PackageReference Include=\"FusionModules\"><Version>0.1<!--note-->8.0</Version></PackageReference>", null)]
    [Arguments("<PackageReference Include=\"FusionModules\"><Version>0.1<!--note-->5.0</Version></PackageReference>", "<PackageReference Include=\"FusionModules\"><Version>0.17.0</Version></PackageReference>")]
    [Arguments("<PackageReference Include=\"FusionModules\"><Version><!--<a>--><![CDATA[0.15.0]]><!--b--></Version></PackageReference>", "<PackageReference Include=\"FusionModules\"><Version><!--<a>-->0.17.0<!--b--></Version></PackageReference>")]
    [Arguments("<PackageReference Include=\"FusionModules\" Version=\"[0.18.0, )\" />", null)]
    [Arguments("<PackageReference Include=\"FusionModulesOfAnother\" Version=\"0.1.0\" />", null)]
    [Arguments("<!-- <PackageReference Include=\"FusionModules\" Version=\"0.1.0\" /> --><PackageReference Include=\"FusionModules\" Version=\"0.17.0\" />", null)]
    [Arguments("<PackageReference Include=\"FusionModules\" />\n    <PackageReference Include=\"Marten\" Version=\"6.4.1\" />", null)]
    public async Task AVersionBelowTheTools_IsTheTools_AndNoOtherChanges(string item, string? raised)
    {
        using var fixture = new Fixture(("Shop/Shop.csproj", WithPackage(item)));
        var packages = await BringAsync(fixture, projects: "Shop/Shop.csproj");

        await Assert.That(await File.ReadAllTextAsync(fixture["Shop/Shop.csproj"])).IsEqualTo(WithPackage(raised ?? item));
        await Assert.That(packages.Changed.Count).IsEqualTo(raised is null ? 0 : 1);
        await Assert.That(packages.Notes.Any(note => note.Contains("newer than this tool", StringComparison.Ordinal))).IsEqualTo(raised is null && (item.Contains("0.18.", StringComparison.Ordinal) || item.Contains("8.0<", StringComparison.Ordinal) || item.Contains('(', StringComparison.Ordinal)));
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

    private static string WithProperty(string properties, string items) => $"<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <PropertyGroup>\n    {properties}\n  </PropertyGroup>\n  <ItemGroup>\n    {items}\n  </ItemGroup>\n</Project>\n";

    /// <summary>The review of 0.23: the property was raised, and the file written over from the text read before.</summary>
    [Test]
    public async Task APropertyAndALiteralInOneFile_AreBothRaised()
    {
        const string Items = "<PackageReference Include=\"FusionModules\" Version=\"$(SharedVersion)\" />\n    <PackageReference Include=\"FusionModules.Testing\" Version=\"0.1.0\" />\n    <PackageReference Include=\"FusionModules.EntityFrameworkCore\" Version=\"$(sharedversion)\" />";
        using var fixture = new Fixture(("Shop/Shop.csproj", WithProperty("<SharedVersion Condition=\"'$(SharedVersion)' == ''\">0.2.0</SharedVersion>", Items)));

        var packages = await BringAsync(fixture, projects: "Shop/Shop.csproj");

        await Assert.That(await File.ReadAllTextAsync(fixture["Shop/Shop.csproj"])).IsEqualTo(WithProperty("<SharedVersion Condition=\"'$(SharedVersion)' == ''\">0.17.0</SharedVersion>", Items.Replace("0.1.0", "0.17.0", StringComparison.Ordinal)));
        await Assert.That(packages.Notes.Count).IsEqualTo(2);

        packages.Undo();
        await Assert.That(await File.ReadAllTextAsync(fixture["Shop/Shop.csproj"])).Contains("0.2.0").And.Contains("0.1.0");
    }

    /// <summary>The review of 0.23: a property another package reads, or the solution's own version, was raised to FusionModules' version.</summary>
    [Test]
    [Arguments("SharedVersion", "<PackageReference Include=\"Other\" Version=\"$(SharedVersion)\" />", "Shop/Shop.csproj reads it too, for Other")]
    // The review of 0.26: another's package whose name starts as ours do.
    [Arguments("SharedVersion", "<PackageReference Include=\"FusionModules.Custom\" Version=\"$(SharedVersion)\" />", "Shop/Shop.csproj reads it too, for FusionModules.Custom")]
    [Arguments("SharedVersion", "<Compile Include=\"New.cs\" Condition=\"'$(sharedVersion)' == '0.2.0'\" />", "Shop/Shop.csproj reads it too, for another setting")]
    [Arguments("Version", "", "the version of what the solution builds")]
    public async Task APropertyReadByAnother_Stays_AndTheReferenceGetsTheVersion(string property, string other, string reader)
    {
        string Text(string version) => WithProperty($"<{property}>0.2.0</{property}>", $"<PackageReference Include=\"FusionModules\" Version=\"{version}\" />{other}");
        using var fixture = new Fixture(("Shop/Shop.csproj", Text($"$({property})")));

        var packages = await BringAsync(fixture, projects: "Shop/Shop.csproj");

        await Assert.That(await File.ReadAllTextAsync(fixture["Shop/Shop.csproj"])).IsEqualTo(Text("0.17.0"));
        await Assert.That(packages.Notes).Contains(note => note.Contains(reader, StringComparison.Ordinal)).Because(string.Join("\n", packages.Notes));
    }

    /// <summary>The review of 0.26: a version written with a property of a property, or of parts, was taken for a lower one, and a newer package lowered.</summary>
    [Test]
    [Arguments("0.30.0", "$(Base)", "$(Indirect)", null, null, "newer than this tool")]
    [Arguments("0.30.0", "$(Base)", "$(Base)-rc.1", null, null, "newer than this tool")]
    [Arguments("0.30.0", "$(Base)", "[$(Base)]", null, null, "newer than this tool")]
    [Arguments("0.17.0", "$(Base)", "$(Indirect)", null, null, null)]
    [Arguments("0.2.0", "$(Base)", "$(Indirect)", "0.17.0", null, "$(Base) → 0.17.0")]
    [Arguments("0.2.0", "$(Base)", "$(Base)-rc.1", null, "0.17.0", "$(Base)-rc.1 → 0.17.0")]
    [Arguments("0.2.0", "$(Base)", "$([System.String]::Copy('0.30.0'))", null, null, "MSBuild gives no version for")]
    [Arguments("0.2.0", "$(Nowhere)", "$(Indirect)", null, null, "MSBuild gives no version for")]
    [Arguments("0.2.0", "$(Base)", "$(Nowhere)", null, null, "MSBuild gives no version for")]
    public async Task AVersionOfProperties_IsWhatMSBuildMakesOfIt_AndNeverLowered(string set, string indirect, string written, string? indirectNow, string? writtenNow, string? note)
    {
        static string Text(string set, string indirect, string written) => WithProperty($"<Base>{set}</Base>\n    <Indirect>{indirect}</Indirect>", $"<PackageReference Include=\"FusionModules\" Version=\"{written}\" />");
        using var fixture = new Fixture(("Shop/Shop.csproj", Text(set, indirect, written)));

        var packages = await BringAsync(fixture, projects: "Shop/Shop.csproj");

        await Assert.That(await File.ReadAllTextAsync(fixture["Shop/Shop.csproj"])).IsEqualTo(Text(set, indirectNow ?? indirect, writtenNow ?? written));
        await Assert.That(packages.Notes.Count).IsEqualTo(note is null ? 0 : 1).Because(string.Join("\n", packages.Notes));
        await Assert.That(note is null || packages.Notes[0].Contains(note, StringComparison.Ordinal)).IsTrue().Because(string.Join("\n", packages.Notes));
    }

    /// <summary>The review of 0.27: a version of properties, lower in Debug, was written over in every build, and Release got a lower package.</summary>
    [Test]
    [Arguments("Condition=\"'$(Configuration)' == 'Release'\"", "", "0.30.0-rc.1 in Release")]
    [Arguments("Condition=\"'$(Configuration)' == 'Staging'\"", "<Configurations>Debug;Staging</Configurations>", "0.30.0-rc.1 in Staging")]
    [Arguments("Condition=\"'$(TargetFramework)' == 'net9.0'\"", "<TargetFrameworks>net8.0;net9.0</TargetFrameworks>", "0.30.0-rc.1 in Debug for net9.0")]
    public async Task AVersionHigherInAnotherBuild_Stays(string condition, string properties, string note)
    {
        var text = WithProperty($"{properties}<Base>0.1.0</Base>\n    <Base {condition}>\n      0.30.0\n    </Base>", "<PackageReference Include=\"FusionModules\" Version=\"$(Base)-rc.1\" />");
        using var fixture = new Fixture(("Shop/Shop.csproj", text));

        var packages = await BringAsync(fixture, projects: "Shop/Shop.csproj");

        await Assert.That(await File.ReadAllTextAsync(fixture["Shop/Shop.csproj"])).IsEqualTo(text);
        await Assert.That(packages.Notes.Single()).Contains(note).And.Contains("newer than this tool");
    }

    /// <summary>A property another package reads, set lower in the project for Debug and higher above it: the reference, read in both, is not written over.</summary>
    [Test]
    public async Task ASharedPropertyHigherInAFileAbove_Stays_AndSoDoesTheReference()
    {
        var text = WithProperty("<V Condition=\"'$(Configuration)' == 'Debug'\">0.2.0</V>", "<PackageReference Include=\"FusionModules\" Version=\"$(V)\" /><PackageReference Include=\"Other\" Version=\"$(V)\" />");
        using var fixture = new Fixture((".git/HEAD", "ref\n"), ("Directory.Build.props", "<Project>\n  <PropertyGroup>\n    <V>0.30.0</V>\n  </PropertyGroup>\n</Project>\n"), ("Shop/Shop.csproj", text));

        var packages = await BringAsync(fixture, projects: "Shop/Shop.csproj");

        await Assert.That(packages.Changed).IsEmpty();
        await Assert.That(packages.Notes.Single()).Contains("0.30.0 in Release");
    }

    /// <summary>A property that another file sets by an import: what it is, MSBuild says; a central version is higher where it is so in one project.</summary>
    [Test]
    [Arguments("0.30.0", "newer than this tool")]
    [Arguments("0.2.0", "set in a file that another imports: make it 0.17.0 there")]
    public async Task AVersionSetInAnImportedFile_StaysThere(string set, string note)
    {
        const string Central = "<Project>\n  <Import Project=\"eng/Versions.props\" />\n  <ItemGroup>\n    <PackageVersion Include=\"FusionModules\" Version=\"$(FusionVersion)\" />\n  </ItemGroup>\n</Project>\n";
        using var fixture = new Fixture(
            (".git/HEAD", "ref\n"),
            ("Directory.Packages.props", Central),
            ("eng/Versions.props", $"<Project>\n  <PropertyGroup>\n    <FusionVersion>{set}</FusionVersion>\n  </PropertyGroup>\n</Project>\n"),
            ("Shop/Shop.csproj", WithPackage("<PackageReference Include=\"FusionModules\" />")));

        var packages = await BringAsync(fixture, projects: "Shop/Shop.csproj");

        await Assert.That(packages.Changed).IsEmpty();
        await Assert.That(packages.Notes.Single()).Contains(note);
    }

    /// <summary>One value of a property another package reads is newer: neither the property nor the reference is touched.</summary>
    [Test]
    public async Task ASharedPropertyWithOneNewerValue_Stays_AndSoDoesTheReference()
    {
        var text = WithProperty("<V>0.2.0</V>\n    <V Condition=\"'$(Configuration)' == 'Release'\">0.30.0</V>", "<PackageReference Include=\"FusionModules\" Version=\"$(V)\" /><PackageReference Include=\"Other\" Version=\"$(V)\" />");
        using var fixture = new Fixture(("Shop/Shop.csproj", text));

        var packages = await BringAsync(fixture, projects: "Shop/Shop.csproj");

        await Assert.That(await File.ReadAllTextAsync(fixture["Shop/Shop.csproj"])).IsEqualTo(text);
        await Assert.That(packages.Notes.Single()).Contains("newer than this tool");
    }

    [Test]
    public async Task APropertyReadInAProjectOfAnotherFolder_Stays_AndOneReadInACommentIsRaised()
    {
        (string, string)[] Files(string other) =>
        [
            (".git/HEAD", "ref\n"),
            ("Directory.Build.props", "<Project>\n  <PropertyGroup>\n    <SharedVersion>0.2.0</SharedVersion>\n  </PropertyGroup>\n</Project>\n"),
            ("Shop/Shop.csproj", WithPackage("<PackageReference Include=\"FusionModules\" Version=\"$(SharedVersion)\" />")),
            ("Lib/Lib.csproj", WithPackage(other)),
        ];
        const string Other = "<PackageReference Include=\"Other\" Version=\"$(SharedVersion)\" />";
        using var shared = new Fixture(Files(Other));
        await BringAsync(shared, projects: "Shop/Shop.csproj");
        await Assert.That(await File.ReadAllTextAsync(shared["Directory.Build.props"])).Contains("0.2.0");
        await Assert.That(await File.ReadAllTextAsync(shared["Shop/Shop.csproj"])).Contains("Version=\"0.17.0\"");

        using var alone = new Fixture(Files($"<!-- {Other} -->"));
        await BringAsync(alone, projects: "Shop/Shop.csproj");
        await Assert.That(await File.ReadAllTextAsync(alone["Directory.Build.props"])).Contains("0.17.0");
        await Assert.That(await File.ReadAllTextAsync(alone["Shop/Shop.csproj"])).Contains("$(SharedVersion)");
    }

    /// <summary>The review of 0.27 and 0.28: a property two projects read, higher in one of them, was judged by the project that came first, for both.</summary>
    [Test]
    [Arguments("A/A.csproj", "B/B.csproj")]
    [Arguments("B/B.csproj", "A/A.csproj")]
    public async Task ASharedPropertyHigherInOneProject_IsJudgedInEach_InWhicheverOrder(string first, string second)
    {
        const string Ours = "<PackageReference Include=\"FusionModules\" Version=\"$(V)\" />";
        var higher = WithPackage(Ours).Replace("  <ItemGroup>", "  <Import Project=\"../eng/Higher.props\" />\n  <ItemGroup>", StringComparison.Ordinal);
        using var fixture = new Fixture(
            (".git/HEAD", "ref\n"),
            ("Directory.Build.props", "<Project>\n  <PropertyGroup>\n    <V>0.1.0</V>\n  </PropertyGroup>\n</Project>\n"),
            ("eng/Higher.props", "<Project>\n  <PropertyGroup>\n    <V>0.30.0</V>\n  </PropertyGroup>\n</Project>\n"),
            ("A/A.csproj", WithPackage(Ours + "<PackageReference Include=\"Other\" Version=\"$(V)\" />")),
            ("B/B.csproj", higher));

        var packages = await BringAsync(fixture, projects: [first, second]);

        await Assert.That(await File.ReadAllTextAsync(fixture["A/A.csproj"])).Contains("Include=\"FusionModules\" Version=\"0.17.0\"").Because(string.Join("\n", packages.Notes));
        await Assert.That(await File.ReadAllTextAsync(fixture["B/B.csproj"])).IsEqualTo(higher);
        await Assert.That(await File.ReadAllTextAsync(fixture["Directory.Build.props"])).Contains("0.1.0");
        await Assert.That(packages.Notes.Count(note => note.Contains("newer than this tool", StringComparison.Ordinal))).IsEqualTo(1);
        await Assert.That(packages.Notes.Count(note => note.Contains("stays as it is", StringComparison.Ordinal))).IsEqualTo(1);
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
