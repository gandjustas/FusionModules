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

    /// <summary>The review of 0.28: a file that is no project any more was read as the one before it, and join decided on what was gone.</summary>
    [Test]
    [Arguments("Shop/Shop.csproj", true)]
    [Arguments("Shop/Shop.csproj", false)]
    [Arguments("Directory.Build.props", true)]
    [Arguments("Directory.Build.props", false)]
    [Arguments("Shop/Own.props", true)]
    [Arguments("Shop/Own.props", false)]
    public async Task AFileThatIsNoProjectAnyMore_IsAnError_UntilItIsOneAgain(string file, bool held)
    {
        static string Text(string file, string value) => file.EndsWith(".props", StringComparison.Ordinal) ? $"<Project><PropertyGroup><V>{value}</V></PropertyGroup></Project>" : With($"<PropertyGroup><V>{value}</V></PropertyGroup>");
        using var fixture = new Fixture(("Shop/Shop.csproj", With("<Import Project=\"Own.props\" />")), (file, Text(file, "disk")));
        var shop = fixture["Shop/Shop.csproj"];
        if (held)
        {
            Files.Overlay = new Overlay();
        }

        void Write(string text)
        {
            if (held)
            {
                Files.Write(fixture[file], text);
            }
            else
            {
                fixture.Write(file, text);
            }
        }

        foreach (var (value, broken) in new[] { ("first", "<Project><bad"), ("second", "<Project><NoSuch /></Project>"), ("third", "") })
        {
            Write(Text(file, value));
            await Assert.That(MsBuildProjects.ReadEvery(shop, "V").Builds.Select(build => build.Properties["V"]).Distinct(StringComparer.Ordinal)).IsEquivalentTo([value]);

            Write(broken);
            var read = MsBuildProjects.ReadEvery(shop, "V");
            await Assert.That(read.Error).IsNotNull().And.Contains(Path.GetFileName(file));
            await Assert.That(read.Builds).IsEmpty();
        }

        Files.Overlay = null;
        fixture.Write(file, Text(file, "again"));
        await Assert.That(MsBuildProjects.ReadEvery(shop, "V").Builds[0].Properties["V"]).IsEqualTo("again");
    }

    /// <summary>The review of 0.28: Release's net10.0, which Debug has not, was no build.</summary>
    [Test]
    public async Task TheFrameworks_AreThoseOfEachConfiguration()
    {
        using var fixture = new Fixture(("Shop/Shop.csproj", With(
            "<PropertyGroup><V>1</V><V Condition=\"'$(TargetFramework)' == 'net10.0'\">2</V></PropertyGroup>",
            "<Configurations>Debug;Release;One</Configurations><TargetFrameworks>net8.0</TargetFrameworks><TargetFrameworks Condition=\"'$(Configuration)' == 'Release'\">net8.0;net10.0</TargetFrameworks><TargetFrameworks Condition=\"'$(Configuration)' == 'One'\" /><TargetFramework Condition=\"'$(Configuration)' == 'One'\">net9.0</TargetFramework>")));

        var project = MsBuildProjects.ReadEvery(fixture["Shop/Shop.csproj"], "V");

        await Assert.That(project.Builds.Select(build => $"{build.Configuration} {build.Framework} {build.Properties["V"]}")).IsEquivalentTo(["Debug net8.0 1", "Release net8.0 1", "Release net10.0 2", "One  1"]);
    }

    /// <summary>Each line of a Directory.Build.rsp gives A and B what `dotnet msbuild` said it gives them.</summary>
    [Test]
    [Arguments("-p:A=\"North America\"", "North America", "")]
    [Arguments("\"-p:A=quoted all\" /p:B=1", "quoted all", "1")]
    [Arguments("-property:A=1;B=2", "1", "2")]
    [Arguments("--P:A=1,B=2", "1", "2")]
    [Arguments("-p:\"A=1;B=2\"", "1;B=2", "")]
    [Arguments("-p:\"A=1\";\"B=2\"", "1", "2")]
    [Arguments("-p:A=\"a;b\"\t-p:B=x=y", "a;b", "x=y")]
    [Arguments("-p:A=\"C:\\a b\\\\\" -p:B=2", "C:\\a b\\", "2")]
    [Arguments("-p:A=a\\\"b -p:B=back\\slash\\", "a\"b", "back\\slash\\")]
    [Arguments("-p:A=\"un closed -p:B=2", "un closed -p:B=2", "")]
    [Arguments("# -p:A=1\n  -p:A=1 -p:A=2\n-nologo -m:1", "2", "")]
    [Arguments("-p:A=%4041;B=%NO_SUCH_VARIABLE%z", "@41", "%NO_SUCH_VARIABLE%z")]
    [Arguments("-p:A=%PATH_%\n@\"%MSBuildThisFileDirectory%in it.rsp\"", "%PATH_%", "nested")]
    public async Task ADirectoryBuildRsp_IsReadAsMSBuildReadsIt(string text, string a, string b)
    {
        using var fixture = new Fixture(("Directory.Build.rsp", text), ("in it.rsp", "-p:B=nested"), ("Shop/Shop.csproj", Library));

        var project = MsBuildProjects.ReadEvery(fixture["Shop/Shop.csproj"], "A", "B");

        await Assert.That(project.Error).IsNull();
        await Assert.That(project.Builds[0].Properties["A"]).IsEqualTo(a);
        await Assert.That(project.Builds[0].Properties["B"]).IsEqualTo(b);
    }

    /// <summary>`dotnet msbuild` looks for the file a Directory.Build.rsp names in the folder it is started in.</summary>
    [Test]
    public async Task AResponseFileNamedInAnother_IsTheOneOfTheFolderTheBuildIsStartedIn()
    {
        using var fixture = new Fixture(("flags.rsp", "-p:V=root"), ("Shop/flags.rsp", "-p:V=beside"), ("Shop/Directory.Build.rsp", "@flags.rsp"), ("Shop/Shop.csproj", Library));
        string Value() => MsBuildProjects.ReadEvery(fixture["Shop/Shop.csproj"], "V").Builds[0].Properties["V"];

        await Assert.That(Value()).IsEqualTo("beside");
        MsBuildProjects.For(null, fixture.Root);
        await Assert.That(Value()).IsEqualTo("root");
    }

    /// <summary>`dotnet msbuild` starts no build then: MSB1022, MSB1013.</summary>
    [Test]
    public async Task AResponseFileThatIsNotThere_OrIsNamedTwice_IsAnError()
    {
        using var fixture = new Fixture(("Directory.Build.rsp", "@flags.rsp"), ("Shop/Shop.csproj", Library));
        MsBuildProjects.For(null, fixture.Root);
        FusionModules.Tool.Evaluator.Evaluated Shop() => MsBuildProjects.ReadEvery(fixture["Shop/Shop.csproj"], "V");
        await Assert.That(Shop().Error).Contains("MSB1022");

        fixture.Write("flags.rsp", "-p:V=made");
        await Assert.That(Shop().Error).IsNull();
        await Assert.That(Shop().Builds[0].Properties["V"]).IsEqualTo("made");
        fixture.Write("flags.rsp", "@Directory.Build.rsp");
        await Assert.That(Shop().Error).Contains("MSB1013");
    }

    /// <summary>An import of a file that is not there, on a condition or not: it is looked for again.</summary>
    [Test]
    [Arguments("<Import Project=\"Local.props\" Condition=\"Exists('Local.props')\" />")]
    [Arguments("<Import Project=\"$(MSBuildThisFileDirectory)Local.props\" />")]
    [Arguments("<ImportGroup Condition=\"Exists('$(MSBuildThisFileDirectory)Local.props')\"><Import Project=\"$(MSBuildThisFileDirectory)Local.props\" /></ImportGroup>")]
    public async Task AFileThatAnImportNames_AndAnotherProgramMakesLater_IsImported(string import)
    {
        using var fixture = new Fixture(("Directory.Build.props", $"<Project>{import}</Project>"), ("Shop/Shop.csproj", Library));
        string Value() => MsBuildProjects.ReadEvery(fixture["Shop/Shop.csproj"], "V").Builds[0].Properties["V"];
        await Assert.That(Value()).IsEqualTo("");

        // The first condition is relative to the project's folder, its import to the file's.
        fixture.Write("Shop/Local.props", "<Project />");
        fixture.Write("Local.props", "<Project><PropertyGroup><V>made</V></PropertyGroup></Project>");
        await Assert.That(Value()).IsEqualTo("made");
    }

    /// <summary>An import only one framework has, one whose name is another by the end of the project, and files a condition asks for: each is looked for as MSBuild does.</summary>
    [Test]
    [Arguments("<TargetFrameworks>net8.0;net10.0</TargetFrameworks>", "<Import Project=\"$(TargetFramework).props\" Condition=\"Exists('$(TargetFramework).props')\" />", "Shop/net8.0.props")]
    [Arguments("<TargetFramework>net10.0</TargetFramework><F>Local.props</F>", "<Import Project=\"$(F)\" Condition=\"Exists('$(F)')\" /><PropertyGroup><F>Other.props</F></PropertyGroup>", "Shop/Local.props")]
    [Arguments("<TargetFramework>net10.0</TargetFramework>", "<PropertyGroup><V Condition=\"Exists('made.flag')\">made</V></PropertyGroup>", "Shop/made.flag")]
    [Arguments("<TargetFramework>net10.0</TargetFramework>", "<PropertyGroup><V Condition=\"Exists('made')\">made</V></PropertyGroup>", "Shop/made/file.txt")]
    [Arguments("<TargetFramework>net10.0</TargetFramework>", "<PropertyGroup><P>$([MSBuild]::GetPathOfFileAbove('made.flag', '$(MSBuildThisFileDirectory)'))</P><V Condition=\"'$(P)' != ''\">made</V></PropertyGroup>", "made.flag")]
    public async Task AFileTheEvaluationLooksFor_IsLookedForAgain(string properties, string looks, string made)
    {
        using var fixture = new Fixture((".git/HEAD", "ref\n"), ("Shop/Shop.csproj", $"<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup>{properties}</PropertyGroup>{looks}</Project>"));
        string Value() => MsBuildProjects.ReadEvery(fixture["Shop/Shop.csproj"], "V").Builds[0].Properties["V"];
        await Assert.That(MsBuildProjects.ReadEvery(fixture["Shop/Shop.csproj"], "V").Error).IsNull();
        await Assert.That(Value()).IsEqualTo("");
        fixture.Write(made, "<Project><PropertyGroup><V>made</V></PropertyGroup></Project>");
        await Assert.That(Value()).IsEqualTo("made");
        File.Delete(fixture[made]);
        if (Path.GetDirectoryName(fixture[made]) is { } folder && !Directory.EnumerateFileSystemEntries(folder).Any())
        {
            Directory.Delete(folder);
        }

        await Assert.That(Value()).IsEqualTo("");
    }

    /// <summary>A condition asks whether a file is there, not what is in it: the answer kept stands when a restore writes the file again. By itself: a project another test makes is one that any may import.</summary>
    [Test]
    [NotInParallel]
    public async Task AFileOnlyLookedFor_WrittenAgain_ChangesNothing()
    {
        using var fixture = new Fixture(("Shop/made.flag", "1"), ("Shop/Shop.csproj", With("<PropertyGroup><V Condition=\"Exists('made.flag')\">made</V></PropertyGroup>")));
        var first = MsBuildProjects.ReadEvery(fixture["Shop/Shop.csproj"], "V");
        fixture.Write("Shop/made.flag", "another");
        await Assert.That(MsBuildProjects.ReadEvery(fixture["Shop/Shop.csproj"], "V")).IsSameReferenceAs(first);
        File.Delete(fixture["Shop/made.flag"]);
        await Assert.That(MsBuildProjects.ReadEvery(fixture["Shop/Shop.csproj"], "V").Builds[0].Properties["V"]).IsEqualTo("");
    }

    /// <summary>The review of 0.30: what only the project without a framework imports, its list of them, was no file of the project's, and a change of it was not seen.</summary>
    [Test]
    public async Task AnImportOfTheOuterBuildAlone_IsReadAgain()
    {
        static string Frameworks(string list) => $"<Project><PropertyGroup><TargetFrameworks>{list}</TargetFrameworks></PropertyGroup></Project>";
        using var fixture = new Fixture(("Shop/outer.props", Frameworks("net8.0;net10.0")),
            ("Shop/Shop.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><Import Project=\"outer.props\" Condition=\"'$(TargetFramework)' == ''\" /></Project>"));
        List<string> Read() => [.. MsBuildProjects.Read(fixture["Shop/Shop.csproj"]).Builds.Select(build => build.Framework ?? "")];
        await Assert.That(Read()).IsEquivalentTo(["net8.0", "net10.0"]);
        fixture.Write("Shop/outer.props", Frameworks("net8.0;net9.0;net10.0"));
        await Assert.That(Read()).IsEquivalentTo(["net8.0", "net9.0", "net10.0"]);
    }

    /// <summary>The review of 0.30: a broken file three imports down, mended by an import taken out above it: MSBuild kept the files between as they were. By itself: with others at work MSBuild may drop them of its own.</summary>
    [Test]
    [NotInParallel]
    [Arguments("A.props")]
    [Arguments("B.props")]
    public async Task AnImportThatIsBroken_TakenOutAbove_IsNoError(string mended)
    {
        using var fixture = new Fixture(("Shop/Shop.csproj", With("<Import Project=\"A.props\" />")), ("Shop/A.props", "<Project><Import Project=\"B.props\" /></Project>"),
            ("Shop/B.props", "<Project><Import Project=\"C.props\" /></Project>"), ("Shop/C.props", "<Project><bad"));
        await Assert.That(MsBuildProjects.ReadEvery(fixture["Shop/Shop.csproj"], "V").Error).Contains("C.props");
        fixture.Write("Shop/" + mended, "<Project><PropertyGroup><V>mended</V></PropertyGroup></Project>");
        var read = MsBuildProjects.ReadEvery(fixture["Shop/Shop.csproj"], "V");
        await Assert.That(read.Error).IsNull();
        await Assert.That(read.Builds[0].Properties["V"]).IsEqualTo("mended");
    }

    /// <summary>The review of 0.30: a file made where a pattern of an import finds it, in a folder that was there. Each framework's patterns, and one that a pattern of items looked through before it.</summary>
    [Test]
    [Arguments("<Import Project=\"parts/*.props\" />", "Shop/parts/new.props")]
    [Arguments("<Import Project=\"parts/**/*.props\" />", "Shop/parts/deep/new.props")]
    [Arguments("<Import Project=\"parts/*/own.settings\" />", "Shop/parts/deep/own.settings")]
    [Arguments("<PropertyGroup><P>parts</P></PropertyGroup><Import Project=\"$(P)/*.props\" /><PropertyGroup><P>other</P></PropertyGroup>", "Shop/parts/new.props")]
    [Arguments("<Import Project=\"parts/*.props\" Condition=\"'$(TargetFramework)' == 'net8.0'\" />", "Shop/parts/new.props")]
    [Arguments("", "Shop/obj/Shop.csproj.own.props")]
    public async Task AFileThatAPatternOfAnImportFinds_IsImported(string import, string made)
    {
        using var fixture = new Fixture(("Shop/parts/readme.txt", ""), ("Shop/obj/readme.txt", ""), ("Shop/Shop.csproj", With(import, "<TargetFrameworks>net8.0;net10.0</TargetFrameworks>")));
        string Value() => MsBuildProjects.ReadEvery(fixture["Shop/Shop.csproj"], "V").Builds[0].Properties["V"];
        await Assert.That(Value()).IsEqualTo("");
        fixture.Write(made, "<Project><PropertyGroup><V>made</V></PropertyGroup></Project>");
        await Assert.That(Value()).IsEqualTo("made");
        fixture.Write(made, "<Project><PropertyGroup><V>changed</V></PropertyGroup></Project>");
        await Assert.That(Value()).IsEqualTo("changed");
        File.Delete(fixture[made]);
        await Assert.That(Value()).IsEqualTo("");
    }

    /// <summary>Projects read together share a pattern of the file above them: each has its folder.</summary>
    [Test]
    public async Task APatternThatProjectsShare_IsEachOnes()
    {
        using var fixture = new Fixture(("parts/readme.txt", ""), ("Directory.Build.props", "<Project><Import Project=\"$(MSBuildThisFileDirectory)parts/*.props\" /></Project>"),
            ("A/A.csproj", Library), ("B/B.csproj", Library), ("C/C.csproj", Library));
        string[] projects = [fixture["A/A.csproj"], fixture["B/B.csproj"], fixture["C/C.csproj"]];
        List<string> Names() => [.. MsBuildProjects.Read(projects).Select(project => project.Builds[0].Properties["AssemblyName"])];
        await Assert.That(Names()).IsEquivalentTo(["A", "B", "C"]);
        fixture.Write("parts/new.props", "<Project><PropertyGroup><AssemblyName>Shop.$(MSBuildProjectName)</AssemblyName></PropertyGroup></Project>");
        await Assert.That(Names()).IsEquivalentTo(["Shop.A", "Shop.B", "Shop.C"]);
    }

    /// <summary>A source file made is no import's: the SDK's patterns look through the whole project for one. By itself: a project another test makes is one that any may import.</summary>
    [Test]
    [NotInParallel]
    public async Task ASourceFileMade_ChangesNothing()
    {
        using var fixture = new Fixture(("Shop/Code/One.cs", ""), ("Shop/Shop.csproj", With("", "<TargetFrameworks>net8.0;net10.0</TargetFrameworks>")));
        var first = MsBuildProjects.ReadEvery(fixture["Shop/Shop.csproj"], "V");
        fixture.Write("Shop/Code/Two.cs", "");
        fixture.Write("Shop/More/Three.cs", "");
        await Assert.That(MsBuildProjects.ReadEvery(fixture["Shop/Shop.csproj"], "V")).IsSameReferenceAs(first);
    }

    /// <summary>What a condition leaves out is not asked for: its name may be a function that makes a file.</summary>
    [Test]
    public async Task AnImportItsConditionLeavesOut_IsNotLookedFor()
    {
        using var fixture = new Fixture(("Shop/Shop.csproj", Library.Replace("</Project>", "<Import Project=\"Off.props\" Condition=\"false\" /><Import Project=\"On.props\" /></Project>", StringComparison.Ordinal)));
        var looked = MsBuildProjects.ReadEvery(fixture["Shop/Shop.csproj"]).Looked.Select(Path.GetFileName).ToList();
        await Assert.That(looked).Contains("On.props");
        await Assert.That(looked).DoesNotContain("Off.props");
    }

    /// <summary>Another program makes, changes and deletes them while a run works: no file read before tells of it.</summary>
    [Test]
    public async Task AFileAnotherProgramMade_IsImported_AndOneItDeleted_IsNot()
    {
        using var fixture = new Fixture((".git/HEAD", "ref\n"), ("Shop/Shop.csproj", Library));
        string Value() => MsBuildProjects.ReadEvery(fixture["Shop/Shop.csproj"], "V").Builds[0].Properties["V"];
        await Assert.That(Value()).IsEqualTo("");

        fixture.Write("Directory.Build.rsp", "-p:V=rsp");
        await Assert.That(Value()).IsEqualTo("rsp");
        fixture.Write("Directory.Build.rsp", "-p:V=changed");
        await Assert.That(Value()).IsEqualTo("changed");
        File.Delete(fixture["Directory.Build.rsp"]);
        await Assert.That(Value()).IsEqualTo("");

        foreach (var name in new[] { "Directory.Build.props", "Directory.Build.targets", "Shop/Directory.Build.props", "Directory.Packages.props" })
        {
            fixture.Write(name, $"<Project><PropertyGroup><V>{name}</V></PropertyGroup></Project>");
            await Assert.That(Value()).IsEqualTo(name);
            File.Delete(fixture[name]);
            await Assert.That(Value()).IsEqualTo("");
        }
    }

    /// <summary>Two runs over the same project at once, each with its own edits: each has the answer to its own.</summary>
    [Test]
    public async Task RunsAtOnce_EachHaveTheirOwn()
    {
        using var fixture = new Fixture(("Shop/Shop.csproj", Library));
        var shop = fixture["Shop/Shop.csproj"];

        await Task.WhenAll(Enumerable.Range(0, 4).Select(run => Task.Run(async () =>
        {
            for (var turn = 0; turn < 10; turn++)
            {
                Files.Overlay = new Overlay();
                Files.Write(shop, With($"<PropertyGroup><V>{run}-{turn}</V></PropertyGroup>"));
                await Assert.That(MsBuildProjects.ReadEvery(shop, "V").Builds[0].Properties["V"]).IsEqualTo($"{run}-{turn}");
            }
        })));
    }
}
