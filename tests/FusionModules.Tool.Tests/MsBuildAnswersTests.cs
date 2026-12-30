namespace FusionModules.Tool.Tests;

/// <summary>What MSBuild answered is taken by the next command, until something it reads changes.</summary>
public class MsBuildAnswersTests
{
    private const string Project = """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <TargetFramework>net10.0</TargetFramework>
            <ImplicitUsings>enable</ImplicitUsings>
          </PropertyGroup>
        </Project>
        """;

    private static readonly string[] Compiling =
        ["ProvideCommandLineArgs=true", "DesignTimeBuild=true", "SkipCompilerExecution=true", "BuildProjectReferences=false", @"NonExistentFile=__NonExistentSubDir__\__NonExistentFile__"];

    private static ProjectQuestion Everything(string project) => new(project, Compiling, null, "Compile", ["IntermediateOutputPath"], ["CscCommandLineArgs", "Compile"]);

    private readonly string work = TestSupport.WorkDirectory("answers-" + Guid.NewGuid().ToString("N"));

    private static Fixture OneProject() => new(("Shop/Shop.csproj", Project), ("Shop/Order.cs", "namespace Shop; public class Order;"));

    /// <summary>A command's run: whether the answer was an earlier one's, and what it says.</summary>
    private async Task<(bool Kept, string Answer)> AskAsync(Fixture fixture, Func<string, ProjectQuestion> question)
    {
        var answers = await MsBuildAnswers.ForAsync(work, fixture.Root, noCache: false, CancellationToken.None);
        var project = fixture["Shop/Shop.csproj"];
        var result = (await answers!.AskAsync([question(project)], _ => [Path.Combine(fixture.Root, "Shop", "obj", "project.assets.json")], TimeSpan.FromMinutes(2), CancellationToken.None))[0];
        await Assert.That(result.Succeeded).IsTrue().Because(result.Output);
        return (answers.Taken == 1, MsBuild.JsonOf(result.StandardOutput)!);
    }

    [Test]
    public async Task AnAnswer_IsKept_UntilWhatMSBuildReadsChanges()
    {
        using var fixture = OneProject();
        ProjectQuestion Question(string project) => new(project, [], null, null, ["TargetFramework", "RootNamespace"], ["Compile"]);
        var first = await AskAsync(fixture, Question);
        await Assert.That(first.Kept).IsFalse();

        // The text of a source is not MSBuild's to read, nor is the report evaluate leaves in the repository.
        await File.WriteAllTextAsync(fixture["Shop/Order.cs"], "namespace Shop; public class Order { public int Number { get; set; } }");
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "evaluate.json"), "{}");
        await Assert.That(await AskAsync(fixture, Question)).IsEqualTo((true, first.Answer));

        // One more source is one more item.
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "Shop", "Line.cs"), "namespace Shop; public class Line;");
        var added = await AskAsync(fixture, Question);
        await Assert.That(added.Kept).IsFalse();
        await Assert.That(added.Answer).Contains("Line.cs");

        // A file above the project that was not there.
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "Directory.Build.props"), "<Project><PropertyGroup><RootNamespace>Other</RootNamespace></PropertyGroup></Project>");
        var props = await AskAsync(fixture, Question);
        await Assert.That(props.Kept).IsFalse();
        await Assert.That(props.Answer).Contains("\"RootNamespace\": \"Other\"");

        await Assert.That((await AskAsync(fixture, Question)).Kept).IsTrue();
        await Assert.That((await AskAsync(fixture, project => new(project, [], null, null, ["TargetFramework", "AssemblyName"], []))).Kept).IsFalse();
    }

    /// <summary>obj holds what the last build generated: an answer kept from before names the same file with another text in it.</summary>
    [Test]
    public async Task AnAnswerThatNamesAGeneratedFile_IsNotTaken_WhenTheFileIsAnother()
    {
        using var fixture = OneProject();
        var restored = await ProcessRunner.RunAsync("dotnet", ["restore", fixture["Shop/Shop.csproj"]], fixture.Root, TimeSpan.FromMinutes(2));
        await Assert.That(restored.Succeeded).IsTrue().Because(restored.Output);
        await Assert.That((await AskAsync(fixture, Everything)).Kept).IsFalse();
        await Assert.That((await AskAsync(fixture, Everything)).Kept).IsTrue();

        var usings = Directory.EnumerateFiles(Path.Combine(fixture.Root, "Shop", "obj"), "*.GlobalUsings.g.cs", SearchOption.AllDirectories).Single();
        await File.AppendAllTextAsync(usings, "// another build's");
        await Assert.That((await AskAsync(fixture, Everything)).Kept).IsFalse();

        File.Delete(usings);
        await Assert.That((await AskAsync(fixture, Everything)).Kept).IsFalse();
    }

    [Test]
    public async Task NoCache_AsksMSBuild()
    {
        using var fixture = OneProject();
        await Assert.That(await MsBuildAnswers.ForAsync(work, fixture.Root, noCache: true, CancellationToken.None)).IsNull();
    }

    /// <summary>
    /// The answers of one MSBuild for all are those of one for each: of a project that references another, one of several frameworks, one with
    /// the properties of a Directory.Build.rsp and a name MSBuild would read as more than a name. What cannot be read stops itself alone, and says why.
    /// </summary>
    [Test]
    public async Task TogetherOrByItself_AProjectAnswersTheSame()
    {
        using var fixture = new Fixture(
            ("Shop/Shop.csproj", Project), ("Shop/Order.cs", "namespace Shop; public class Order;"),
            ("Web/Web.csproj", """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><DefineConstants>$(DefineConstants);A%3BB;C</DefineConstants></PropertyGroup><ItemGroup><ProjectReference Include="../Shop/Shop.csproj" /><Compile Include="../Shop/Order.cs" Link="Linked/Order.cs" /></ItemGroup></Project>"""),
            ("Web/Page.cs", "namespace Web; public class Page;"),
            ("Both/Both.csproj", """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFrameworks>net8.0;net10.0</TargetFrameworks></PropertyGroup></Project>"""),
            ("Both/Both.cs", "namespace Both; public class Both;"),
            ("Flags (a; b)/Directory.Build.rsp", "-p:DefineConstants=\"FROM_RSP;AND_MORE\""),
            ("Flags (a; b)/Flags.csproj", Project), ("Flags (a; b)/Flags.cs", "namespace Flags; public class Flags;"),
            ("Broken/Broken.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><Import Project=\"missing.props\" /></Project>"));
        string[] names = ["Shop/Shop.csproj", "Web/Web.csproj", "Both/Both.csproj", "Flags (a; b)/Flags.csproj"];
        foreach (var name in names)
        {
            var restored = await ProcessRunner.RunAsync("dotnet", ["restore", fixture[name]], fixture.Root, TimeSpan.FromMinutes(2));
            await Assert.That(restored.Succeeded).IsTrue().Because(restored.Output);
        }

        List<ProjectQuestion> compiling = [.. names.Append("Broken/Broken.csproj").Select(name => Everything(fixture[name]) with { Framework = name.StartsWith("Both", StringComparison.Ordinal) ? "net8.0" : null })];
        var together = await MsBuildQuestions.AskAsync(compiling, work, TimeSpan.FromMinutes(2), CancellationToken.None);
        for (var i = 0; i < names.Length; i++)
        {
            var alone = await MsBuild.RunAsync(compiling[i].Arguments, Path.GetDirectoryName(compiling[i].Project)!, TimeSpan.FromMinutes(2), CancellationToken.None);
            // No time of a process of its own: it was of the one for all.
            await Assert.That(together[i].Elapsed).IsEqualTo(TimeSpan.Zero).Because(together[i].Output);
            await Assert.That(Said(together[i])).IsEqualTo(Said(alone)).Because(names[i]);
        }

        await Assert.That(together[^1].Succeeded).IsFalse();
        await Assert.That(together[^1].Output).Contains("missing.props");
        await Assert.That(Directory.EnumerateDirectories(work, "questions-*")).IsEmpty();
    }

    /// <summary>The compiler's arguments, each source with its link, and the properties.</summary>
    private static string Said(ProcessResult result)
    {
        using var document = System.Text.Json.JsonDocument.Parse(MsBuild.JsonOf(result.StandardOutput)!);
        var items = document.RootElement.GetProperty("Items");
        return string.Join('\n', items.GetProperty("CscCommandLineArgs").EnumerateArray().Select(a => a.GetProperty("Identity").GetString())
            .Concat(items.GetProperty("Compile").EnumerateArray().Select(c => c.GetProperty("FullPath").GetString() + " as " + (c.TryGetProperty("Link", out var link) ? link.GetString() : "")))
            .Append(document.RootElement.GetProperty("Properties").GetProperty("IntermediateOutputPath").GetString()));
    }
}
