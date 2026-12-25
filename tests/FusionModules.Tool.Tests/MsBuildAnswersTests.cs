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

    private static readonly string[] Everything = ["-t:Compile", "-p:ProvideCommandLineArgs=true", "-p:DesignTimeBuild=true", "-p:SkipCompilerExecution=true", "-p:BuildProjectReferences=false", @"-p:NonExistentFile=__NonExistentSubDir__\__NonExistentFile__", "-getItem:CscCommandLineArgs"];

    private readonly string work = TestSupport.WorkDirectory("answers-" + Guid.NewGuid().ToString("N"));

    private static Fixture OneProject() => new(("Shop/Shop.csproj", Project), ("Shop/Order.cs", "namespace Shop; public class Order;"));

    /// <summary>A command's run: whether the answer was an earlier one's, and what it says.</summary>
    private async Task<(bool Kept, string Answer)> AskAsync(Fixture fixture, params string[] arguments)
    {
        var answers = await MsBuildAnswers.ForAsync(work, fixture.Root, noCache: false, CancellationToken.None);
        var project = fixture["Shop/Shop.csproj"];
        var result = await answers!.AskAsync(project, ["msbuild", project, "-nologo", .. arguments], [Path.Combine(fixture.Root, "Shop", "obj", "project.assets.json")], TimeSpan.FromMinutes(2), CancellationToken.None);
        await Assert.That(result.Succeeded).IsTrue().Because(result.Output);
        return (answers.Taken == 1, MsBuild.JsonOf(result.StandardOutput)!);
    }

    [Test]
    public async Task AnAnswer_IsKept_UntilWhatMSBuildReadsChanges()
    {
        using var fixture = OneProject();
        string[] question = ["-getProperty:TargetFramework,RootNamespace", "-getItem:Compile"];
        var first = await AskAsync(fixture, question);
        await Assert.That(first.Kept).IsFalse();

        // The text of a source is not MSBuild's to read, nor is the report evaluate leaves in the repository.
        await File.WriteAllTextAsync(fixture["Shop/Order.cs"], "namespace Shop; public class Order { public int Number { get; set; } }");
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "evaluate.json"), "{}");
        await Assert.That(await AskAsync(fixture, question)).IsEqualTo((true, first.Answer));

        // One more source is one more item.
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "Shop", "Line.cs"), "namespace Shop; public class Line;");
        var added = await AskAsync(fixture, question);
        await Assert.That(added.Kept).IsFalse();
        await Assert.That(added.Answer).Contains("Line.cs");

        // A file above the project that was not there.
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "Directory.Build.props"), "<Project><PropertyGroup><RootNamespace>Other</RootNamespace></PropertyGroup></Project>");
        var props = await AskAsync(fixture, question);
        await Assert.That(props.Kept).IsFalse();
        await Assert.That(props.Answer).Contains("\"RootNamespace\": \"Other\"");

        await Assert.That((await AskAsync(fixture, question)).Kept).IsTrue();
        await Assert.That((await AskAsync(fixture, "-getProperty:TargetFramework,AssemblyName")).Kept).IsFalse();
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
}
