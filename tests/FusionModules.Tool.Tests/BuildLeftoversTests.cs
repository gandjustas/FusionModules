namespace FusionModules.Tool.Tests;

public sealed class BuildLeftoversTests
{
    private static async Task GitAsync(string directory, params string[] arguments)
    {
        var result = await ProcessRunner.RunAsync("git", ["-C", directory, .. arguments], directory, TimeSpan.FromMinutes(1));
        if (!result.Succeeded)
        {
            throw new InvalidOperationException($"git {string.Join(' ', arguments)}: {result.Output}");
        }
    }

    [Test]
    public async Task AFileABuildRewroteWithOtherLineEndingsOnly_IsRestored_AnEditAndWhatTheRunWroteAndWhatWasChangedBeforeStay()
    {
        // eShop: every convert and join rewrote ClientApp's Protos/Basket.cs (protoc, OutputDir="") with LF.
        using var fixture = new Fixture(
            ("Client/Protos/Basket.cs", "// generated\r\nclass Basket {}\r\n"),
            ("Client/Edited.cs", "class Edited {}\r\n"),
            ("Host/Program.cs", "var a = 1;\r\n"),
            ("Mine.cs", "class Mine {}\r\n"));
        await GitAsync(fixture.Root, "init", "-q");
        await GitAsync(fixture.Root, "config", "core.autocrlf", "false");
        await GitAsync(fixture.Root, "add", ".");
        await GitAsync(fixture.Root, "-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "-m", "x");
        await File.WriteAllTextAsync(fixture["Mine.cs"], "class Mine {}\n");

        var before = await BuildLeftovers.ChangedAsync(fixture.Root, CancellationToken.None);
        await File.WriteAllTextAsync(fixture["Client/Protos/Basket.cs"], "// generated\nclass Basket {}\n");
        await File.WriteAllTextAsync(fixture["Client/Edited.cs"], "class Edited { int x; }\r\n");
        await File.WriteAllTextAsync(fixture["Host/Program.cs"], "var a = 1;\n");
        var restored = await BuildLeftovers.RestoreAsync(fixture.Root, before, [fixture["Host/Program.cs"]], CancellationToken.None);

        await Assert.That(restored).IsEquivalentTo([fixture["Client/Protos/Basket.cs"]]);
        await Assert.That(await File.ReadAllTextAsync(fixture["Client/Protos/Basket.cs"])).IsEqualTo("// generated\r\nclass Basket {}\r\n");
        await Assert.That(await File.ReadAllTextAsync(fixture["Client/Edited.cs"])).Contains("int x;").Because("a change of the text is not the build's line endings");
        await Assert.That(await File.ReadAllTextAsync(fixture["Host/Program.cs"])).IsEqualTo("var a = 1;\n").Because("what the run wrote is the run's");
        await Assert.That(await File.ReadAllTextAsync(fixture["Mine.cs"])).IsEqualTo("class Mine {}\n").Because("changed before the run: the user's");
    }

    [Test]
    public async Task UnderAutoCrlf_AFileABuildRewroteWithLf_WhichGitSeesNoChangeOf_GetsItsCrlfBack()
    {
        // eShop's checkout: core.autocrlf=true, LF in the index — protoc's LF rewrite of Basket.cs is no
        // change to git diff or status, yet the file on disk is not what it was.
        using var fixture = new Fixture(
            ("Client/Protos/Basket.cs", "// generated\r\nclass Basket {}\r\n"),
            ("Host/Program.cs", "var a = 1;\r\n"),
            ("Mine.cs", "class Mine {}\r\n"));
        await GitAsync(fixture.Root, "init", "-q");
        await GitAsync(fixture.Root, "config", "core.autocrlf", "true");
        await GitAsync(fixture.Root, "add", ".");
        await GitAsync(fixture.Root, "-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "-m", "x");
        await File.WriteAllTextAsync(fixture["Mine.cs"], "class Mine {}\n");

        var before = await BuildLeftovers.ChangedAsync(fixture.Root, CancellationToken.None);
        await File.WriteAllTextAsync(fixture["Client/Protos/Basket.cs"], "// generated\nclass Basket {}\n");
        await File.WriteAllTextAsync(fixture["Host/Program.cs"], "var a = 1;\n");
        var restored = await BuildLeftovers.RestoreAsync(fixture.Root, before, [fixture["Host/Program.cs"]], CancellationToken.None);

        await Assert.That(restored).IsEquivalentTo([fixture["Client/Protos/Basket.cs"]]);
        await Assert.That(await File.ReadAllTextAsync(fixture["Client/Protos/Basket.cs"])).IsEqualTo("// generated\r\nclass Basket {}\r\n");
        await Assert.That(await File.ReadAllTextAsync(fixture["Host/Program.cs"])).IsEqualTo("var a = 1;\n").Because("what the run wrote is the run's");
        await Assert.That(await File.ReadAllTextAsync(fixture["Mine.cs"])).IsEqualTo("class Mine {}\n").Because("its endings were LF before the run");
    }
}
