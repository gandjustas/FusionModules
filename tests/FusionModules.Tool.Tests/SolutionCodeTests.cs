namespace FusionModules.Tool.Tests;

/// <summary>What join reads of the solution's own code: its extension methods, module classes, tests, and the project a file is in.</summary>
public class SolutionCodeTests
{
    [Test]
    public async Task AnExtensionMethod_IsFound_HoweverItIsWritten()
    {
        using var fixture = new Fixture(("Shop/Extensions.cs", """
            namespace Shop;

            public static class Extensions
            {
                // static void Commented(this string text)
                public static void Plain(this IServiceCollection services, string name) { }
                public static IDictionary<string, object> OfTwo(this IDictionary<string, object> values) => values;
                public static (int First, int Second) Pair([NotNull] this Microsoft.AspNetCore.Builder.WebApplication? app, params string[] names) => (1, 2);
                public static void NotOne(IServiceCollection services) { }

                extension(IHostApplicationBuilder builder)
                {
                    public void InABlock(int port) { }
                }
            }
            """));
        var code = new SolutionCode(fixture.Root);

        await Assert.That(code.Extensions.SelectMany(named => named).Select(method => $"{method.Name} {method.ReceiverType} {method.MostArguments} {method.OfThisParameter}")).IsEquivalentTo(
            ["Plain IServiceCollection 1 True", "OfTwo IDictionary 0 True", $"Pair WebApplication {int.MaxValue} True", "InABlock IHostApplicationBuilder 1 False"]);
        await Assert.That(code.Extensions["Plain"].Single().Line).IsEqualTo(6);
    }

    [Test]
    public async Task ACommentAfterThis_DoesNotHideAnExtensionMethod()
    {
        using var fixture = new Fixture(("Extensions.cs", "public static class E { public static void Configure(this /* host */ WebApplication app) { } }"), ("Plain.cs", "class A { void B() => this.C(this); }"));

        await Assert.That(new SolutionCode(fixture.Root).Extensions.SelectMany(named => named).Select(method => method.Name)).IsEquivalentTo(["Configure"]);
    }

    /// <summary>MSBuild reads a relative path of an imported file from the project's folder, and $(MSBuildThisFileDirectory) is the file's.</summary>
    [Test]
    public async Task AReferenceOfABuildFileAbove_IsRelativeToTheProject()
    {
        using var fixture = new Fixture(
            ("Directory.Build.targets", """<Project><ItemGroup><ProjectReference Include="Shared/Shared.csproj" /><ProjectReference Include="$(MSBuildThisFileDirectory)Common/*.csproj" /></ItemGroup></Project>"""),
            ("Api/Api.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />"), ("Api/Shared/Shared.csproj", "<Project />"), ("Shared/Shared.csproj", "<Project />"), ("Common/Common.csproj", "<Project />"));

        await Assert.That(ProjectReferences.Direct(fixture["Api/Api.csproj"])).IsEquivalentTo([fixture["Api/Shared/Shared.csproj"], fixture["Common/Common.csproj"]]);
    }

    [Test]
    public async Task ProjectReferencesOfAPattern_AreTheProjectsItMatches()
    {
        using var fixture = new Fixture(
            ("Blocks/src/Core/Core.csproj", "<Project />"), ("Blocks/src/Data/Sql/Sql.csproj", "<Project />"), ("Blocks/src/Core/Core.cs", ""), ("Blocks/tests/T.csproj", "<Project />"),
            ("Api/Named/Named.csproj", "<Project />"),
            ("Api/Api.csproj", """<Project><ItemGroup><ProjectReference Include="..\Blocks\src\**\*.csproj" /><ProjectReference Include="Named\Named.csproj" /></ItemGroup></Project>"""));

        await Assert.That(ProjectReferences.Own(fixture["Api/Api.csproj"]).Select(file => Path.GetFileName(file)!)).IsEquivalentTo(["Core.csproj", "Sql.csproj", "Named.csproj"]);
        await Assert.That(ProjectReferences.PatternOf(fixture["Api/Api.csproj"], fixture["Blocks/src/Data/Sql/Sql.csproj"])).IsEqualTo(@"..\Blocks\src\**\*.csproj");
        await Assert.That(ProjectReferences.PatternOf(fixture["Api/Api.csproj"], fixture["Api/Named/Named.csproj"])).IsNull();
    }

    [Test]
    public async Task WhatTheRunWrites_IsReadAgain()
    {
        using var fixture = new Fixture(("Shop/Extensions.cs", "static class Extensions { static void First(this string text) { } }"));
        var code = new SolutionCode(fixture.Root);
        await Assert.That(code.Extensions.Contains("First")).IsTrue();
        try
        {
            Files.Overlay = new Overlay();
            Files.Write(fixture["Shop/Extensions.cs"], "static class Extensions { static void Second(this string text) { } }");
            await Assert.That(code.Extensions.Contains("First")).IsFalse();
            await Assert.That(code.Extensions.Contains("Second")).IsTrue();
        }
        finally
        {
            Files.Overlay = null;
        }
    }

    [Test]
    public async Task AMethodTheProjectReaches_ComesBeforeTheOthersOfItsName()
    {
        using var fixture = new Fixture(
            ("Basket/Api.cs", "static class Api { static void UseApi(this WebApplication app) { } }"),
            ("Search/Api.cs", "static class Api { static void UseApi(this WebApplication app) { } }"));
        var code = new SolutionCode(fixture.Root);

        await Assert.That(code.Reached("UseApi", [fixture["Search"]]).Single().File).IsEqualTo(fixture["Search/Api.cs"]);
        await Assert.That(code.Reached("UseApi", [fixture["Orders"]]).Count).IsEqualTo(2);
    }

    [Test]
    [Arguments("internal sealed class Module : ModuleBase { }", true)]
    [Arguments("internal sealed class Module(IClock clock) : ModuleBase { }", true)]
    [Arguments("internal sealed class Module : FusionModules.ModuleBase, IDisposable { }", true)]
    [Arguments("internal sealed class Module : global::FusionModules.ModuleBase { }", true)]
    [Arguments("// class Module : ModuleBase", false)]
    [Arguments("class Module : ModuleBaseline { }", false)]
    public async Task AModuleClass_IsOneThatDerivesFromModuleBase(string text, bool module) =>
        await Assert.That(ModuleClass.In(text) is not null).IsEqualTo(module);

    [Test]
    [Arguments("tests", true)]
    [Arguments("Shop.Tests", true)]
    [Arguments("shop-tests", true)]
    [Arguments("fair.Testing", true)]
    [Arguments("Shop.IntegrationTests", true)]
    [Arguments("OrderingTests", true)]
    [Arguments("ShopIntegrationTests", true)]
    [Arguments("Contests", false)]
    [Arguments("Latest", false)]
    [Arguments("Shop", false)]
    public async Task ANameIsTests_ByAWordOfIt(string name, bool tests) => await Assert.That(TestCode.IsName(name)).IsEqualTo(tests);

    [Test]
    public async Task TestCode_IsATestFoldersOrATestProjects()
    {
        using var fixture = new Fixture(
            ("Contests/Contests.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />"),
            ("Fixtures/Fixtures.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup><PackageReference Include=\"Testcontainers.PostgreSql\" /></ItemGroup></Project>"),
            ("Shop/Shop.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />"));
        var tests = new TestCode(fixture.Root);

        await Assert.That(tests.Holds(fixture["Contests/Code.cs"])).IsFalse();
        await Assert.That(tests.Holds(fixture["Fixtures/Data/Postgres.cs"])).IsTrue();
        await Assert.That(tests.Holds(fixture["tests/Shop/Code.cs"])).IsTrue();
        await Assert.That(tests.Holds(fixture["Shop/Code.cs"])).IsFalse();
    }

    [Test]
    public async Task TheNearestProject_IsNotLookedForAboveTheSolution_NorInAFolderNotOnDisk()
    {
        using var fixture = new Fixture(("Outer.csproj", "<Project />"), ("Solution/Shop/Shop.csproj", "<Project />"));

        await Assert.That(ProcessFacts.NearestProject(fixture["Solution/Shop/New/Code.cs"], fixture["Solution"])).IsEqualTo(fixture["Solution/Shop/Shop.csproj"]);
        await Assert.That(ProcessFacts.NearestProject(fixture["Solution/Other/Code.cs"], fixture["Solution"])).IsNull();
        await Assert.That(ProcessFacts.NearestProject(fixture["Solution/Other/Code.cs"])).IsEqualTo(fixture["Outer.csproj"]);
    }

    [Test]
    public async Task ASolutionBelowAFolderNamedBin_HasItsSources_WithoutItsOwnBuildOutputNorOtherWorktrees()
    {
        using var fixture = new Fixture(
            ("bin/Solution/Shop/Code.cs", "class Code { }"),
            ("bin/Solution/Shop/obj/Generated.cs", "class Generated { }"),
            ("bin/Solution/.claude/worktrees/other/Shop/Code.cs", "class Code { }"));

        await Assert.That(SourceTree.Files(fixture["bin/Solution"]).Select(file => Path.GetRelativePath(fixture["bin/Solution"], file).Replace('\\', '/'))).IsEquivalentTo(["Shop/Code.cs"]);
    }

    [Test]
    public async Task FusionModulesFromTheFilesAbove_CountsForAProject()
    {
        using var fixture = new Fixture(
            ("Directory.Build.props", "<Project><ItemGroup><PackageReference Include=\"FusionModules\" /></ItemGroup></Project>"),
            ("Shop/Shop.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />"),
            ("Alone/Directory.Build.props", "<Project />"),
            ("Alone/Alone.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />"));

        await Assert.That(ProjectReferences.HasFusionModules(fixture["Shop/Shop.csproj"])).IsTrue();
        await Assert.That(ProjectReferences.NamesFusionModules(fixture["Shop/Shop.csproj"])).IsFalse();
        await Assert.That(ProjectReferences.HasFusionModules(fixture["Alone/Alone.csproj"])).IsFalse();
    }

    [Test]
    public async Task ASettingsFile_KeepsItsLettersWhenWrittenAgain()
    {
        using var fixture = new Fixture(("launchSettings.json", "{ \"title\": \"Магазин\" } // the shop"));
        var settings = Json.Read(fixture["launchSettings.json"])!;
        Json.Write(fixture["launchSettings.json"], settings);

        await Assert.That(await File.ReadAllTextAsync(fixture["launchSettings.json"])).Contains("Магазин");
    }
}
