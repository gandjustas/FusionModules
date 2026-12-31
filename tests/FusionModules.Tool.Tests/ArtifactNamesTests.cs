using System.Text.Json;

namespace FusionModules.Tool.Tests;

/// <summary>
/// The restore evaluate and improve take for themselves goes into the work directory, one <c>obj</c> directory to a project. Projects of
/// one name — a <c>Host</c> in each of the solution's samples — must not share it: they shared one project.assets.json, which the last of
/// the parallel restores wrote, so a project was read with the packages of another, and which one was not the same twice.
/// </summary>
[ParallelLimiter<EndToEndLimit>]
public class ArtifactNamesTests
{
    private static Fixture TwoHosts() => new(
        ("Samples.slnx", "<Solution>\n  <Folder Name=\"/a/\">\n    <Project Path=\"a/Host/Host.csproj\" />\n  </Folder>\n  <Folder Name=\"/b/\">\n    <Project Path=\"b/Host/Host.csproj\" />\n  </Folder>\n</Solution>\n"),
        ("a/Host/Host.csproj", Fixture.Executable()),
        ("a/Host/Program.cs", "var app = WebApplication.CreateBuilder(args).Build(); app.MapGet(\"/\", () => \"a\"); app.Run();"),
        ("b/Host/Host.csproj", Fixture.Executable()),
        ("b/Host/Program.cs", "var app = WebApplication.CreateBuilder(args).Build(); app.MapGet(\"/\", () => \"b\"); app.Run();"));

    [Test]
    public async Task ProjectsOfOneName_EachGetADirectoryOfTheirOwn_ForTheirRestore()
    {
        using var fixture = TwoHosts();
        var work = TestSupport.WorkDirectory("names-" + Path.GetFileName(fixture.Root));
        var options = CommandLine.Evaluate().Of([fixture["Samples.slnx"], "--no-inventory", "-q", "--work-dir", work]);

        await Analyzer.RunAsync(options, _ => { }, _ => { });

        // Each project's restore is its own: one assets file per project, and each says whose it is.
        var assets = Directory.EnumerateFiles(Path.Combine(work, Workspace.ArtifactsDirectory, "obj"), "project.assets.json", SearchOption.AllDirectories).ToList();
        var owners = assets.Select(a =>
        {
            using var document = JsonDocument.Parse(File.ReadAllText(a));
            return Path.GetFullPath(document.RootElement.GetProperty("project").GetProperty("restore").GetProperty("projectPath").GetString()!);
        }).ToList();
        await Assert.That(owners).IsEquivalentTo([Path.GetFullPath(fixture["a/Host/Host.csproj"]), Path.GetFullPath(fixture["b/Host/Host.csproj"])]);
    }

    /// <summary>
    /// What an earlier run of the tool left in the work directory — its restore's files in the SDK's own <c>artifacts/obj/&lt;name&gt;</c> —
    /// must not be read for a project: the SDK imports <c>obj/&lt;name&gt;/&lt;name&gt;.csproj.nuget.g.props</c> before any file of the tool's can move the
    /// directory, and takes the project's assets file from it. Which of a solution's <c>Host</c>s it described was whichever restored last.
    /// </summary>
    [Test]
    public async Task WhatAnEarlierRunLeftInTheWorkDirectory_IsNotReadForAProject()
    {
        using var fixture = TwoHosts();
        var work = TestSupport.WorkDirectory("names-stale-" + Path.GetFileName(fixture.Root));
        var stale = Path.Combine(work, "artifacts", "obj", "Host");
        Directory.CreateDirectory(stale);
        var bogus = Path.Combine(stale, "project.assets.json");
        await File.WriteAllTextAsync(Path.Combine(stale, "Host.csproj.nuget.g.props"), $"<Project><PropertyGroup><ProjectAssetsFile>{bogus}</ProjectAssetsFile></PropertyGroup></Project>");
        var workspace = new Workspace(work, "Debug", artifactsOutput: true, audit: false);

        await HostBuilder.RestoreAsync(fixture["Samples.slnx"], workspace, CancellationToken.None);
        var project = (await ProjectEvaluator.EvaluateAsync([fixture["a/Host/Host.csproj"]], workspace.GlobalProperties, null, work, CancellationToken.None))[0];

        await Assert.That(project.ProjectAssetsFile).IsNotNull();
        await Assert.That(project.ProjectAssetsFile!.Replace('\\', '/')).Contains("/artifacts-named/obj/Host-");
        await Assert.That(File.Exists(project.ProjectAssetsFile)).IsTrue();
    }

    /// <summary>
    /// The props a restore writes for the packages (<c>&lt;project&gt;.nuget.g.props</c>: where the packages are, what they ship) are imported:
    /// the project's own directory is in place before the SDK reads them, not after.
    /// </summary>
    [Test]
    public async Task ThePropsOfThePackages_AreImportedForAProjectOfTheRestore()
    {
        using var fixture = TwoHosts();
        var work = TestSupport.WorkDirectory("names-props-" + Path.GetFileName(fixture.Root));
        var workspace = new Workspace(work, "Debug", artifactsOutput: true, audit: false);
        await HostBuilder.RestoreAsync(fixture["Samples.slnx"], workspace, CancellationToken.None);

        var arguments = new List<string> { "msbuild", fixture["a/Host/Host.csproj"], "-nologo", "-getProperty:NuGetPackageRoot" };
        arguments.AddRange(workspace.GlobalProperties.Select(p => $"-p:{p}"));
        var result = await ProcessRunner.RunAsync("dotnet", arguments, fixture.Root, TimeSpan.FromMinutes(2));

        await Assert.That(result.Succeeded).IsTrue();
        // One property asked for: MSBuild prints its value alone.
        await Assert.That(result.StandardOutput.Trim()).IsNotEmpty();
    }

    [Test]
    public async Task AProjectThatNamesItsOwnIntermediateDirectory_KeepsIt()
    {
        using var fixture = new Fixture(
            ("Shop.slnx", Fixture.Solution("Web/Web.csproj")),
            ("Directory.Build.props", "<Project><PropertyGroup><BaseIntermediateOutputPath>$(MSBuildThisFileDirectory)own/$(MSBuildProjectName)/</BaseIntermediateOutputPath></PropertyGroup></Project>"),
            ("Web/Web.csproj", Fixture.Executable()),
            ("Web/Program.cs", "var app = WebApplication.CreateBuilder(args).Build(); app.Run();"));
        var work = TestSupport.WorkDirectory("names-own-" + Path.GetFileName(fixture.Root));
        var workspace = new Workspace(work, "Debug", artifactsOutput: true, audit: false);

        await HostBuilder.RestoreAsync(fixture["Shop.slnx"], workspace, CancellationToken.None);
        var project = (await ProjectEvaluator.EvaluateAsync([fixture["Web/Web.csproj"]], workspace.GlobalProperties, null, work, CancellationToken.None))[0];

        await Assert.That(project.ProjectAssetsFile).IsNotNull();
        await Assert.That(project.ProjectAssetsFile!.Replace('\\', '/')).Contains("/own/Web/");
    }
}
