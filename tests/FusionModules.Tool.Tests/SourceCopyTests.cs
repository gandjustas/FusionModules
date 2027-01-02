namespace FusionModules.Tool.Tests;

public class SourceCopyTests
{
    [Test]
    public async Task ASolutionBelowItsRepositorysRoot_IsCopiedAsDeep_WithTheBuildFilesAboveIt()
    {
        // 0.22: src/Shop.slnx with Directory.Build.props beside src — the copy had src alone, and did not restore
        // ("Project Api does not support any target frameworks").
        using var fixture = new Fixture(
            (".git/HEAD", "ref: refs/heads/main\n"),
            ("Directory.Build.props", "<Project>\n  <Import Project=\"eng/Versions.props\" />\n  <Import Project=\"$(MSBuildThisFileDirectory)eng\\More.props\" />\n  <Import Project=\"$(Elsewhere)/Not.props\" />\n</Project>\n"),
            ("eng/Versions.props", "<Project>\n  <Import Project=\"*.Extra.props\" />\n</Project>\n"),
            ("eng/Some.Extra.props", "<Project />\n"),
            ("eng/More.props", "<Project />\n"),
            ("eng/unrelated.txt", "not a build's\n"),
            ("nuget.config", "<configuration />\n"),
            ("global.json", "{}\n"),
            ("large.bin", new string('x', 1024 * 1024 + 1)),
            ("docs/guide.md", "# Guide\n"),
            ("src/Shop.slnx", "<Solution />\n"),
            ("src/Api/Program.cs", "return;\n"),
            ("src/Api/Old.cs", "class Old;\n"));
        using var work = new Fixture();
        var overlay = new Overlay();
        overlay.Set(fixture["src/Api/Module.cs"], "class Module;\n");
        overlay.Set(fixture["Directory.Packages.props"], "<Project />\n");
        overlay.Delete(fixture["src/Api/Old.cs"]);

        var copy = SourceCopy.Make(fixture["src"], work["join/1"], overlay);

        await Assert.That(copy).IsEqualTo(work["join/1/src"]);
        string[] expected = ["Directory.Build.props", "Directory.Packages.props", "eng/Versions.props", "eng/Some.Extra.props", "eng/More.props", "nuget.config", "global.json", "src/Shop.slnx", "src/Api/Program.cs", "src/Api/Module.cs"];
        foreach (var file in expected)
        {
            await Assert.That(File.Exists(work["join/1/" + file])).IsTrue().Because(file);
        }

        string[] left = ["large.bin", "eng/unrelated.txt", "docs/guide.md", ".git/HEAD", "src/Api/Old.cs"];
        foreach (var file in left)
        {
            await Assert.That(File.Exists(work["join/1/" + file])).IsFalse().Because(file);
        }
    }

    [Test]
    public async Task AFileWithADevicesName_IsNoneOfTheSolutions()
    {
        // "2>nul" of an agent in Git Bash: evaluate stopped with "The parameter is incorrect: the nul device" until the file was found.
        if (!OperatingSystem.IsWindows())
        {
            await Assert.That(SourceTree.IsDevice("nul")).IsFalse();
            return;
        }

        using var fixture = new Fixture((".git/HEAD", "ref: refs/heads/main\n"), ("global.json", "{}\n"), ("src/Shop.slnx", "<Solution />\n"), ("src/Annul.cs", "class Annul;\n"));
        using var work = new Fixture();
        string[] devices = [$@"\\?\{Path.GetFullPath(fixture.Root)}\nul", $@"\\?\{Path.GetFullPath(fixture["src"])}\nul"];
        foreach (var device in devices)
        {
            await File.WriteAllTextAsync(device, "");
        }

        try
        {
            var copy = SourceCopy.Make(fixture["src"], work["join/1"], new Overlay());

            await Assert.That(Directory.EnumerateFiles(copy).Select(file => Path.GetFileName(file)!)).IsEquivalentTo(["Shop.slnx", "Annul.cs"]);
            await Assert.That(SourceTree.Files(fixture["src"], "*").Select(file => Path.GetFileName(file)!)).IsEquivalentTo(["Shop.slnx", "Annul.cs"]);
        }
        finally
        {
            Array.ForEach(devices, File.Delete);
        }
    }

    [Test]
    public async Task ASolutionAtItsRepositorysRoot_OrInNone_IsCopiedWhereTheCopyIsNamed()
    {
        using var fixture = new Fixture(
            ("Shop.slnx", "<Solution />\n"),
            ("Api/Program.cs", "return;\n"));
        using var work = new Fixture();

        var none = SourceCopy.Make(fixture.Root, work["join/1"], new Overlay());
        fixture.Write(".git/HEAD", "ref: refs/heads/main\n");
        var atRoot = SourceCopy.Make(fixture.Root, work["join/2"], new Overlay());

        await Assert.That(none).IsEqualTo(work["join/1"]);
        await Assert.That(atRoot).IsEqualTo(work["join/2"]);
        await Assert.That(File.Exists(work["join/1/Api/Program.cs"])).IsTrue();
        await Assert.That(File.Exists(work["join/2/Api/Program.cs"])).IsTrue();
        await Assert.That(Directory.Exists(work["join/2/.git"])).IsFalse();
    }
}
