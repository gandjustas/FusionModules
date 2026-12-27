using System.Xml.Linq;

namespace FusionModules.Tool.Tests;

/// <summary>The host's references to its modules, in a host join makes and in one it is given.</summary>
public class JoinHostReferencesTests
{
    private const string Service = "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <PropertyGroup>\n    <TargetFramework>net10.0</TargetFramework>\n  </PropertyGroup>\n  <ItemGroup>\n    <PackageReference Include=\"FusionModules\" Version=\"1.0.0\" />\n  </ItemGroup>\n</Project>\n";

    private static IEnumerable<string> References(string text) =>
        XDocument.Parse(text).Descendants().Where(item => item.Name.LocalName is "ProjectReference" or "PackageReference")
            .Select(item => $"{(string?)item.Attribute("Include")} {(string?)item.Attribute("Aliases") ?? "-"}{(item.Attribute("Condition") is null ? "" : " on a condition")}{(item.Name.Namespace == XNamespace.None ? "" : " in a namespace")}");

    /// <summary>The review of 0.25: a folder called R&amp;D made a host that is no XML.</summary>
    [Test]
    public async Task AModulesPathWithAnAmpersand_IsWrittenAsXml_InAHostMade_AndInOneGiven()
    {
        using var fixture = new Fixture(("R&D/R&D.csproj", Service), ("Host/Host.csproj", Service));

        var made = JoinProgramsTests.Run(fixture, joiner =>
        {
            joiner.MakeHost(fixture["New/New.csproj"], [JoinProgramsTests.Module("R&D")], programs: 0);
            return true;
        }).Overlay;
        await Assert.That(References(made.Changed().Single(file => file.Path.EndsWith("New.csproj", StringComparison.Ordinal)).Text!)).IsEquivalentTo(["FusionModules -", "../R&D/R&D.csproj modules"]);

        var given = JoinProgramsTests.Run(fixture, joiner =>
        {
            joiner.ReferenceModules(fixture["Host/Host.csproj"], [JoinProgramsTests.Module("R&D")]);
            return true;
        }).Overlay;
        await Assert.That(References(given.Changed().Single().Text!)).IsEquivalentTo(["FusionModules -", "../R&D/R&D.csproj modules"]);
    }

    /// <summary>fullstackhero's starter kit: the host's Program class, written by join, was CA1515 and S1118 of the solution's analyzers. ASP.NET Core 10 generates it.</summary>
    [Test]
    [Arguments("net9.0", true)]
    [Arguments("net10.0", false)]
    public async Task TheHostsProgramClass_IsWrittenOnlyWhereTheFrameworkDoesNotGenerateIt(string framework, bool written)
    {
        using var fixture = new Fixture(("Orders/Orders.csproj", Service));
        var module = JoinProgramsTests.Module("Orders");
        module.Item2.TargetFrameworks = [framework];
        var made = JoinProgramsTests.Run(fixture, joiner =>
        {
            joiner.MakeHost(fixture["Host/Host.csproj"], [module], programs: 0);
            return true;
        }).Overlay;
        var program = made.Changed().Single(file => file.Path.EndsWith("Program.cs", StringComparison.Ordinal)).Text!;
        await Assert.That(program.Contains("public partial class Program;", StringComparison.Ordinal)).IsEqualTo(written);
        await Assert.That(program).EndsWith(written ? "Program;\n" : "await app.RunAsync();\n");
    }

    /// <summary>Eight solutions of the field run lie in src/, and `--host MonolithHost` was said from the repository's root: the refusal names the path that works.</summary>
    [Test]
    public async Task AHostOutsideTheSolutionsDirectory_IsRefused_WithThePathToSay()
    {
        using var fixture = new Fixture(("src/Orders/Orders.csproj", Service));
        var joiner = Joiner.Over(fixture["src"], new JoinOptions { Host = fixture["MonolithHost"] });
        await Assert.That(() => joiner.HostPath()).Throws<InventoryInputException>()
            .WithMessageContaining($"Say --host {fixture["src/MonolithHost"].Replace('\\', '/')}", StringComparison.Ordinal);
    }

    /// <summary>The review of 0.25: a module referenced in Debug only was one referenced, and the Release build of the host had no module.</summary>
    [Test]
    [Arguments("<ProjectReference Include=\"../Orders/Orders.csproj\" Condition=\"'$(Configuration)' == 'Debug'\" />", new[] { "../Orders/Orders.csproj - on a condition", "../Orders/Orders.csproj -" })]
    [Arguments("<ProjectReference Include=\"../Orders/Orders.csproj\" /><ProjectReference Remove=\"../Orders/Orders.csproj\" Condition=\"'$(Configuration)' == 'Release'\" />", new[] { "../Orders/Orders.csproj -", " - on a condition", "../Orders/Orders.csproj -" })]
    [Arguments("<ProjectReference Include=\"../Orders/*.csproj\" Aliases=\"orders\" Condition=\"'$(Configuration)' == 'Debug'\" />", new[] { "../Orders/*.csproj orders on a condition", "../Orders/Orders.csproj orders" })]
    [Arguments("<ProjectReference Include=\"..\\Orders\\Orders.csproj\" />", new[] { "..\\Orders\\Orders.csproj -" })]
    [Arguments("<ProjectReference Include=\"../**/*.csproj\" Exclude=\"../Orders/Orders.csproj\" />", new[] { "../**/*.csproj -", "../Orders/Orders.csproj modules" })]
    public async Task AModuleReferencedOnACondition_IsReferencedInEveryBuild_Once(string written, string[] expected)
    {
        using var fixture = new Fixture(("Orders/Orders.csproj", Service), ("Host/Host.csproj", Service.Replace("  <ItemGroup>\n", $"  <ItemGroup>\n    {written}\n", StringComparison.Ordinal)));
        string Referenced() => JoinProgramsTests.Run(fixture, joiner =>
        {
            joiner.ReferenceModules(fixture["Host/Host.csproj"], [JoinProgramsTests.Module("Orders")]);
            return true;
        }).Overlay.Changed().Select(file => file.Text).SingleOrDefault() ?? File.ReadAllText(fixture["Host/Host.csproj"]);

        var text = Referenced();
        await Assert.That(References(text).Where(reference => !reference.StartsWith("FusionModules", StringComparison.Ordinal))).IsEquivalentTo(expected);

        // Once more: nothing changes.
        await File.WriteAllTextAsync(fixture["Host/Host.csproj"], text);
        await Assert.That(Referenced()).IsEqualTo(text);
    }
}
