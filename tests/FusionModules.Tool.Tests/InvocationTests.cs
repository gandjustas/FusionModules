using System.Text.RegularExpressions;

namespace FusionModules.Tool.Tests;

/// <summary>A command the tool advises is one the reader can run: evaluate run by dnx advised `dotnet modules modularize`, and nothing was installed.</summary>
public partial class InvocationTests
{
    private const string Cached = "D:\\packages\\fusionmodules.tool\\0.31.0\\tools\\net10.0\\any\\";

    [Test]
    [Arguments(Cached, "dnx FusionModules.Tool")]
    [Arguments("/home/me/.nuget/packages/fusionmodules.tool/0.31.0/tools/net10.0/any/", "dnx FusionModules.Tool")]
    [Arguments("/home/me/.dotnet/tools/.store/fusionmodules.tool/0.31.0/fusionmodules.tool/0.31.0/tools/net10.0/any/", "dotnet modules")]
    [Arguments("/src/FusionModules.Tool/bin/Release/net10.0/", "dotnet modules")]
    public async Task TheCommand_IsAsTheToolWasStarted(string toolDirectory, string expected)
    {
        using var fixture = new Fixture(("Shop.slnx", Fixture.Solution()));

        await Assert.That(Invocation.Of(toolDirectory, fixture.Root)).IsEqualTo(expected);
    }

    /// <summary>A tool of a manifest runs from the package cache too, and `dotnet modules` is there, from any folder below.</summary>
    [Test]
    [Arguments(".config/dotnet-tools.json")]
    [Arguments("dotnet-tools.json")]
    public async Task AToolOfAManifest_IsInstalled(string manifest)
    {
        using var fixture = new Fixture((manifest, """{ "version": 1, "tools": { "fusionmodules.tool": { "version": "0.31.0", "commands": ["dotnet-modules"] } } }"""), ("src/Shop/Shop.csproj", "<Project />"));
        using var other = new Fixture((manifest, """{ "version": 1, "tools": { "dotnet-ef": { "version": "10.0.0", "commands": ["dotnet-ef"] } } }"""));

        await Assert.That(Invocation.Of(Cached, fixture["src/Shop"])).IsEqualTo("dotnet modules");
        await Assert.That(Invocation.Of(Cached, other.Root)).IsEqualTo("dnx FusionModules.Tool");
    }

    [Test]
    public async Task APathWithASpace_IsInQuotes()
    {
        await Assert.That(Invocation.Command("check", "Shop.slnx")).IsEqualTo("dotnet modules check Shop.slnx");
        await Assert.That(Invocation.Command("check", "My Shop/Shop.slnx")).IsEqualTo("dotnet modules check \"My Shop/Shop.slnx\"");
    }

    /// <summary>What the tool prints takes the command from <see cref="Invocation"/>; the schemas name the tool, and advise nothing.</summary>
    [Test]
    public async Task NoOtherCode_WritesTheCommandItself()
    {
        var source = Path.Combine(Fixture.RepositoryRoot, "src", "FusionModules.Tool");
        var written = Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories)
            .Where(file => !BuildFolder().IsMatch(Path.GetRelativePath(source, file)) && Path.GetFileName(file) is not ("Invocation.cs" or "ReportSchemas.cs"))
            .SelectMany(file => File.ReadLines(file).Select((line, index) => (Line: line.TrimStart(), At: $"{Path.GetRelativePath(source, file)}:{index + 1}")))
            .Where(line => !line.Line.StartsWith("//", StringComparison.Ordinal) && line.Line.Contains("dotnet modules", StringComparison.Ordinal))
            .Select(line => line.At);

        await Assert.That(string.Join("\n", written)).IsEmpty();
    }

    [GeneratedRegex(@"(^|[\\/])(bin|obj)[\\/]")]
    private static partial Regex BuildFolder();
}
