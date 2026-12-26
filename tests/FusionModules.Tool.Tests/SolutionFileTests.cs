namespace FusionModules.Tool.Tests;

/// <summary>The host join makes, added to the solution's text: a .slnx line, or a .sln block built in each configuration.</summary>
public class SolutionFileTests
{
    /// <summary>A folder may be called R&amp;D: written as it is, the solution was no XML any more.</summary>
    [Test]
    public async Task APathWithAnAmpersand_IsWrittenAsXml_AndFoundThere_AndOneThatEndsAlikeIsNotIt()
    {
        var root = Path.GetFullPath("R&D");
        var solution = Path.Combine(root, "Fx.slnx");
        var host = Path.Combine(root, "R&D Host", "Host.csproj");
        var text = SolutionFile.WithProject("<Solution>\n  <Project Path=\"src/R&amp;D Host/Host.csproj\">\n    <Build\n      Solution='Debug|*' Project='false' />\n  </Project>\n</Solution>\n", solution, host);

        await Assert.That(System.Xml.Linq.XDocument.Parse(text).Root!.Elements().Select(project => (string)project.Attribute("Path")!)).IsEquivalentTo(["src/R&D Host/Host.csproj", "R&D Host/Host.csproj"]);
        await Assert.That(SolutionFile.WithProject(text, solution, host)).IsEqualTo(text);
        await Assert.That(SolutionFile.NotBuilt(text, solution)).IsEquivalentTo([(Path.Combine(root, "src", "R&D Host", "Host.csproj"), 3, "Debug|*")]);
    }

    private const string Sln = """
        Microsoft Visual Studio Solution File, Format Version 12.00
        Project("{9A19103F-16F7-4668-BE54-9A1E7A4F7556}") = "Alpha", "Services\Alpha\Alpha.csproj", "{11111111-1111-1111-1111-111111111111}"
        EndProject
        Global
        	GlobalSection(SolutionConfigurationPlatforms) = preSolution
        		Debug|Any CPU = Debug|Any CPU
        		Release|Any CPU = Release|Any CPU
        	EndGlobalSection
        	GlobalSection(ProjectConfigurationPlatforms) = postSolution
        		{11111111-1111-1111-1111-111111111111}.Debug|Any CPU.ActiveCfg = Debug|Any CPU
        	EndGlobalSection
        EndGlobal

        """;

    [Test]
    public async Task ConvertSaysOfAServiceTheSolutionsDebugBuildLeavesOut()
    {
        // simple-store 3 (round 4, 3.3): convert took Checkout with 0; join stopped on it at input, a run later.
        using var fixture = new Fixture(("Shop.slnx", "<Solution>\n  <Project Path=\"src/Catalog/Catalog.csproj\" />\n  <Project Path=\"src/Checkout/Checkout.csproj\">\n    <Build Solution=\"Debug|*\" Project=\"false\" />\n  </Project>\n</Solution>\n"));
        var before = new InventoryDocument { Root = fixture.Root, Input = new InputInfo { Solution = "Shop.slnx" } };

        var notes = Converter.NotBuiltBySolution(before, [new HostInfo { Service = "catalog", Project = "src/Catalog/Catalog.csproj" }, new HostInfo { Service = "checkout", Project = "src/Checkout/Checkout.csproj" }]);

        await Assert.That(notes).IsEquivalentTo(["checkout: not built in the solution's configuration Debug|* (Shop.slnx:4) — convert converts it, and join stops on it: let the solution build it, or leave the service out of the join"]);
    }

    [Test]
    public async Task ConvertOnAFilter_SaysWhichProjectsOutsideItUseWhatItChanged_AndOfTheAppHost()
    {
        // The trial of 0.19: a filter of a few services — exit 1, and three test projects outside it no longer built.
        const string Library = "<Project Sdk=\"Microsoft.NET.Sdk\" />";
        static string Referencing(string to, string sdk = "Microsoft.NET.Sdk") => $"<Project Sdk=\"{sdk}\">\n  <ItemGroup>\n    <ProjectReference Include=\"{to}\" />\n  </ItemGroup>\n</Project>";
        using var fixture = new Fixture(
            ("Shop.slnx", "<Solution>\n  <Project Path=\"src/Catalog/Catalog.csproj\" />\n  <Project Path=\"src/Data/Data.csproj\" />\n  <Project Path=\"src/Other/Other.csproj\" />\n  <Project Path=\"src/AppHost/AppHost.csproj\" />\n  <Project Path=\"tests/Data.Tests/Data.Tests.csproj\" />\n</Solution>"),
            ("filters/Part.slnf", "{ \"solution\": { \"path\": \"..\\\\Shop.slnx\", \"projects\": [ \"src\\\\Catalog\\\\Catalog.csproj\", \"src\\\\Data\\\\Data.csproj\" ] } }"),
            ("src/Catalog/Catalog.csproj", Referencing("../Data/Data.csproj", "Microsoft.NET.Sdk.Web")),
            ("src/Data/Data.csproj", Library),
            ("src/Other/Other.csproj", Library),
            ("src/AppHost/AppHost.csproj", "<Project Sdk=\"Aspire.AppHost.Sdk/9.0.0\" />"),
            ("tests/Data.Tests/Data.Tests.csproj", Referencing("../../src/Data/Data.csproj")));

        var leftOut = await SolutionReader.LeftOutAsync(fixture["filters/Part.slnf"], CancellationToken.None);

        await Assert.That(leftOut).IsNotNull();
        await Assert.That(leftOut!.Value.Projects.Select(project => Path.GetFileNameWithoutExtension(project))).IsEquivalentTo(["Other", "AppHost", "Data.Tests"]);
        await Assert.That(Converter.UsersOutside(fixture.Root, leftOut.Value, ["src/Data/ShopContext.cs"])).StartsWith("1 project(s) outside the filter reference what convert changed: tests/Data.Tests/Data.Tests.csproj");
        await Assert.That(Converter.UsersOutside(fixture.Root, leftOut.Value, ["src/Catalog/Module.cs"])).IsNull();
        await Assert.That(Converter.OutsideFilter(new InventoryDocument { Root = fixture.Root }, leftOut.Value, ["other"])).Count().IsEqualTo(2);
        await Assert.That(await SolutionReader.LeftOutAsync(fixture["Shop.slnx"], CancellationToken.None)).IsNull();
    }

    [Test]
    [Arguments("{\"solution\":{\"path\":\"Shop.sln\",\"projects\":[ \"src\\\\A\\\\A.csproj\" ]}}", "{\"solution\":{\"path\":\"Shop.sln\",\"projects\":[ \"src\\\\A\\\\A.csproj\", \"src\\\\Host\\\\Host.csproj\" ]}}")]
    [Arguments("{ // ours\n  \"solution\": {\n    \"projects\": [\n      \"src/A/A.csproj\",\n      \"src/B/B.csproj\"\n    ],\n    \"path\": \"Shop.sln\"\n  }\n}\n", "{ // ours\n  \"solution\": {\n    \"projects\": [\n      \"src/A/A.csproj\",\n      \"src/B/B.csproj\",\n      \"src/Host/Host.csproj\"\n    ],\n    \"path\": \"Shop.sln\"\n  }\n}\n")]
    [Arguments("{\"solution\":{\"path\":\"Shop.sln\",\"projects\":[]}}", "{\"solution\":{\"path\":\"Shop.sln\",\"projects\":[\"src\\\\Host\\\\Host.csproj\"]}}")]
    public async Task TheHost_IsAddedToAFilter_AsItsOtherProjectsAreWritten(string filter, string expected)
    {
        var directory = Path.GetTempPath();
        var added = SolutionFile.WithProjectInFilter(filter, Path.Combine(directory, "Shop.slnf"), Path.Combine(directory, "Shop.sln"), Path.Combine(directory, "src", "Host", "Host.csproj"));

        await Assert.That(added).IsEqualTo(expected);
        await Assert.That(SolutionFile.WithProjectInFilter(added, Path.Combine(directory, "Shop.slnf"), Path.Combine(directory, "Shop.sln"), Path.Combine(directory, "src", "Host", "Host.csproj"))).IsEqualTo(expected);
    }

    [Test]
    public async Task OfAFilter_TheProjectsItsSolutionDoesNotBuild_AreItsOwnOnly()
    {
        const string NotBuilt = "\">\n    <Build Solution=\"Debug|*\" Project=\"false\" />\n  </Project>\n";
        using var fixture = new Fixture(
            ("Shop.slnx", $"<Solution>\n  <Project Path=\"src/A/A.csproj{NotBuilt}  <Project Path=\"src/B/B.csproj{NotBuilt}</Solution>\n"),
            ("Part.slnf", "{ \"solution\": { \"path\": \"Shop.slnx\", \"projects\": [ \"src\\\\A\\\\A.csproj\" ] } }"));

        await Assert.That(SolutionFile.NotBuiltInDebug(fixture["Part.slnf"]).Select(entry => (Path.GetFileName(entry.Project), entry.Line))).IsEquivalentTo([("A.csproj", 3)]);
    }

    [Test]
    public async Task AProjectAConfigurationDoesNotBuild_IsFound_InASlnxAndASln()
    {
        // simple-store: Checkout excluded from Debug in SimpleStore.slnx; the host started without it.
        const string Slnx = """
            <Solution>
              <Folder Name="/src/">
                <Project Path="src/Catalog/Catalog.csproj" />
                <Project Path="src/Checkout/Checkout.csproj">
                  <Build Solution="Debug|*" Project="false" />
                </Project>
              </Folder>
            </Solution>
            """;
        var slnx = SolutionFile.NotBuilt(Slnx.ReplaceLineEndings("\n"), Path.GetFullPath("Shop.slnx"));
        await Assert.That(slnx).IsEquivalentTo([(Path.GetFullPath("src/Checkout/Checkout.csproj"), 5, "Debug|*")]);

        const string Excluding = """
            Microsoft Visual Studio Solution File, Format Version 12.00
            Project("{9A19103F-16F7-4668-BE54-9A1E7A4F7556}") = "Catalog", "src\Catalog\Catalog.csproj", "{11111111-1111-1111-1111-111111111111}"
            EndProject
            Project("{9A19103F-16F7-4668-BE54-9A1E7A4F7556}") = "Checkout", "src\Checkout\Checkout.csproj", "{22222222-2222-2222-2222-222222222222}"
            EndProject
            Global
            	GlobalSection(ProjectConfigurationPlatforms) = postSolution
            		{11111111-1111-1111-1111-111111111111}.Debug|Any CPU.ActiveCfg = Debug|Any CPU
            		{11111111-1111-1111-1111-111111111111}.Debug|Any CPU.Build.0 = Debug|Any CPU
            		{22222222-2222-2222-2222-222222222222}.Debug|Any CPU.ActiveCfg = Debug|Any CPU
            	EndGlobalSection
            EndGlobal
            """;
        var sln = SolutionFile.NotBuilt(Excluding.ReplaceLineEndings("\n"), Path.GetFullPath("Shop.sln"));
        await Assert.That(sln).IsEquivalentTo([(Path.GetFullPath("src/Checkout/Checkout.csproj"), 10, "Debug|Any CPU")]);
    }

    [Test]
    public async Task ASln_GetsTheProjectBeforeGlobal_BuiltInEachConfiguration()
    {
        var root = Path.GetFullPath("/solution");
        var text = SolutionFile.WithProject(Sln, Path.Combine(root, "Shop.sln"), Path.Combine(root, "Host", "Host.csproj"));

        await Assert.That(text).Contains("= \"Host\", \"Host\\Host.csproj\", \"{");
        await Assert.That(text.IndexOf("\"Host\"", StringComparison.Ordinal)).IsLessThan(text.IndexOf("\nGlobal", StringComparison.Ordinal));
        await Assert.That(text.Split('\n').Count(line => line.Contains(".Debug|Any CPU.Build.0 = Debug|Any CPU", StringComparison.Ordinal))).IsEqualTo(1);
        await Assert.That(text.Split('\n').Count(line => line.Contains(".Release|Any CPU.ActiveCfg = Release|Any CPU", StringComparison.Ordinal))).IsEqualTo(1);
        await Assert.That(SolutionFile.WithProject(text, Path.Combine(root, "Shop.sln"), Path.Combine(root, "Host", "Host.csproj"))).IsEqualTo(text);
    }

    [Test]
    public async Task ASlnx_GetsAProjectLine()
    {
        var root = Path.GetFullPath("/solution");
        var text = SolutionFile.WithProject("<Solution>\n  <Project Path=\"Alpha/Alpha.csproj\" />\n</Solution>\n", Path.Combine(root, "Fx.slnx"), Path.Combine(root, "Host", "Host.csproj"));

        await Assert.That(text).IsEqualTo("<Solution>\n  <Project Path=\"Alpha/Alpha.csproj\" />\n  <Project Path=\"Host/Host.csproj\" />\n</Solution>\n");
    }
}
