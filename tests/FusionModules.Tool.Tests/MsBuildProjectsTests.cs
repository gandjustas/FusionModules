namespace FusionModules.Tool.Tests;

/// <summary>Projects as MSBuild evaluates them, the files a run holds in place of the disk's.</summary>
public class MsBuildProjectsTests
{
    private const string Library = "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>";

    private static string With(string content, string frameworks = "<TargetFramework>net10.0</TargetFramework>") => $"<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup>{frameworks}</PropertyGroup>{content}</Project>";

    private static List<string> Names(IEnumerable<string> paths) => [.. paths.Select(path => Path.GetFileNameWithoutExtension(path)!)];

    [Test]
    public async Task WhatARunHolds_IsRead_AndTheDiskAgainAfterIt()
    {
        using var fixture = new Fixture(("A/A.csproj", Library), ("Shop/Shop.csproj", Library));
        var shop = fixture["Shop/Shop.csproj"];

        await Assert.That(MsBuildProjects.Read(shop).Error).IsNull();
        await Assert.That(ProjectReferences.Direct(shop)).IsEmpty();

        // The project changed, a Directory.Build.props and a project made: none is on the disk.
        Files.Overlay = new Overlay();
        Files.Write(shop, With("<ItemGroup><ProjectReference Include=\"../A/A.csproj\" /></ItemGroup>"));
        Files.Write(fixture["Directory.Build.props"], "<Project><ItemGroup Condition=\"'$(MSBuildProjectName)' == 'Shop'\"><ProjectReference Include=\"../M*/*.csproj\" /></ItemGroup></Project>");
        Files.Write(fixture["Made/Made.csproj"], With("<ItemGroup><ProjectReference Include=\"../A/A.csproj\" /></ItemGroup>"));
        await Assert.That(Names(ProjectReferences.Direct(shop))).IsEquivalentTo(["A", "Made"]);
        await Assert.That(Names(ProjectReferences.Direct(fixture["Made/Made.csproj"]))).IsEquivalentTo(["A"]);

        Files.Overlay = null;
        await Assert.That(ProjectReferences.Direct(shop)).IsEmpty();

        // Changed on the disk by another program.
        fixture.Write("Shop/Shop.csproj", With("<ItemGroup><ProjectReference Include=\"../A/A.csproj\" />  </ItemGroup>"));
        await Assert.That(Names(ProjectReferences.Direct(shop))).IsEquivalentTo(["A"]);
    }

    /// <summary>A file made on the disk after a project was read: nothing the project had imported by then changed.</summary>
    [Test]
    public async Task AFileMadeOnTheDisk_IsImported_AndOneHeldAndLetGo_IsNot()
    {
        using var fixture = new Fixture(("A/A.csproj", Library), ("B/B.csproj", Library), ("Shop/Shop.csproj", Library));
        var shop = fixture["Shop/Shop.csproj"];
        static string To(string name) => $"<Project><ItemGroup><ProjectReference Include=\"../{name}/{name}.csproj\" /></ItemGroup></Project>";
        await Assert.That(ProjectReferences.Direct(shop)).IsEmpty();

        Files.Overlay = new Overlay();
        Files.Write(fixture["Shop/Directory.Build.targets"], To("A"));
        await Assert.That(Names(ProjectReferences.Direct(shop))).IsEquivalentTo(["A"]);

        // Not written; and then another of the name is.
        Files.Overlay = null;
        await Assert.That(ProjectReferences.Direct(shop)).IsEmpty();
        var changes = new FileChanges();
        changes.Make(fixture["Shop/Directory.Build.targets"], () => File.WriteAllText(fixture["Shop/Directory.Build.targets"], To("B")));
        await Assert.That(Names(ProjectReferences.Direct(shop))).IsEquivalentTo(["B"]);

        changes.PutBack(out _, out _);
        await Assert.That(ProjectReferences.Direct(shop)).IsEmpty();

        // What a restore writes: no one tells of it.
        fixture.Write("Shop/obj/Shop.csproj.nuget.g.targets", To("A"));
        await Assert.That(Names(ProjectReferences.Direct(shop))).IsEquivalentTo(["A"]);
    }

    [Test]
    public async Task EveryConfiguration_AndEachFramework_IsABuild()
    {
        using var fixture = new Fixture(("A/A.csproj", Library), ("Shop/Shop.csproj", With(
            "<PropertyGroup><Configurations>Debug;Release;Slim</Configurations><V Condition=\"'$(Configuration)|$(TargetFramework)' == 'Slim|net9.0'\">1</V></PropertyGroup><ItemGroup Condition=\"'$(TargetFramework)' == 'net9.0'\"><ProjectReference Include=\"../A/A.csproj\" /></ItemGroup>",
            "<TargetFrameworks>net9.0;net10.0</TargetFrameworks>")));

        var project = MsBuildProjects.ReadEvery(fixture["Shop/Shop.csproj"], "V");

        await Assert.That(project.Builds.Select(build => $"{build.Configuration} {build.Framework} {build.Properties["V"]}".TrimEnd()))
            .IsEquivalentTo(["Debug net9.0", "Debug net10.0", "Release net9.0", "Release net10.0", "Slim net9.0 1", "Slim net10.0"]);
        await Assert.That(ProjectReferences.Direct(fixture["Shop/Shop.csproj"]).Count).IsEqualTo(1);
        await Assert.That(ProjectReferences.Always(fixture["Shop/Shop.csproj"])).IsEmpty();
    }

    /// <summary>A reference that this machine's build has, and one started otherwise may not: join gives the host one of its own. Not by the name of CI, which a CI sets.</summary>
    [Test]
    [Arguments("Condition=\"'$(SET_ELSEWHERE)' != 'true'\"", "", false)]
    [Arguments("Condition=\"'$(OS)' != ''\"", "", false)]
    [Arguments("Condition=\"'$(InShop)' == 'true'\"", "<InShop>true</InShop>", true)]
    [Arguments("Condition=\"'$(InShop)' == 'true'\"", "<InShop>true</InShop><InShop Condition=\"'$(SET_ELSEWHERE)' == 'true'\">false</InShop>", false)]
    [Arguments("Condition=\"Exists('../A/A.csproj')\"", "", true)]
    public async Task AConditionOnTheEnvironment_IsNotEveryBuilds(string condition, string properties, bool always)
    {
        using var fixture = new Fixture(("A/A.csproj", Library), ("Shop/Shop.csproj", With($"<PropertyGroup>{properties}</PropertyGroup><ItemGroup {condition}><ProjectReference Include=\"../A/A.csproj\" /></ItemGroup>")));

        await Assert.That(ProjectReferences.Direct(fixture["Shop/Shop.csproj"]).Count).IsEqualTo(1);
        await Assert.That(ProjectReferences.Always(fixture["Shop/Shop.csproj"]).Count).IsEqualTo(always ? 1 : 0);
    }

    [Test]
    public async Task AProjectOfAnSdkThatIsNotHere_IsWhatItsFileSays_AndOneThatIsNone_KeepsNoOtherBack()
    {
        using var fixture = new Fixture(
            ("A/A.csproj", Library),
            ("Old/Old.csproj", "<Project Sdk=\"No.Such.Sdk\"><ItemGroup><ProjectReference Include=\"../A/A.csproj;$(More)\" /></ItemGroup></Project>"),
            ("Broken/Broken.csproj", "<Project"),
            ("Shop/Shop.csproj", With("<ItemGroup><ProjectReference Include=\"../A/A.csproj\" /></ItemGroup>")));

        var all = MsBuildProjects.Read([fixture["Old/Old.csproj"], fixture["Broken/Broken.csproj"], fixture["None/None.csproj"], fixture["Shop/Shop.csproj"]]);

        await Assert.That(all.Select(project => project.Error is null)).IsEquivalentTo([true, false, false, true]);
        await Assert.That(Names(ProjectReferences.Direct(fixture["Old/Old.csproj"]))).IsEquivalentTo(["A"]);
        await Assert.That(ProjectReferences.Always(fixture["Old/Old.csproj"])).IsEmpty();
        await Assert.That(ProjectReferences.Direct(fixture["Broken/Broken.csproj"])).IsEmpty();
        await Assert.That(ProjectReferences.Own(fixture["None/None.csproj"])).IsEmpty();
    }

    /// <summary>food-delivery: a library's folder has a global.json of its own, whose SDK is not here; a build of the solution takes the SDK of its own folder.</summary>
    [Test]
    public async Task TheSolutionsFolder_ChoosesTheSdk_NotAProjects()
    {
        using var fixture = new Fixture(
            ("A/A.csproj", Library), ("Blocks/global.json", "{ \"sdk\": { \"version\": \"6.0.999\", \"rollForward\": \"disable\" } }"),
            ("Blocks/Core/Core.csproj", With("<ItemGroup><ProjectReference Include=\"../../A/A.csproj\" /></ItemGroup>")));
        var core = fixture["Blocks/Core/Core.csproj"];

        await Assert.That(() => MsBuildProjects.Read(core)).Throws<InventoryInputException>();
        MsBuildProjects.For("Debug", fixture.Root);
        await Assert.That(Names(ProjectReferences.Direct(core))).IsEquivalentTo(["A"]);
    }

    [Test]
    public async Task ADirectoryBuildRsp_GivesItsProperties()
    {
        using var fixture = new Fixture(("Directory.Build.rsp", "# all builds\n-p:V=7;W=8 /nologo\n"), ("Shop/Shop.csproj", Library));

        var build = MsBuildProjects.ReadEvery(fixture["Shop/Shop.csproj"], "V", "W").Builds[0];

        await Assert.That(build.Properties["V"] + build.Properties["W"]).IsEqualTo("78");
    }
}
