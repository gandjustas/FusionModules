using System.Text;
using Meziantou.Framework;

namespace FusionModules.Tool.Tests;

/// <summary>Convert's edits held in memory, and written only at the end, each as the solution writes C#.</summary>
public class OverlayTests
{
    [Test]
    public async Task AFileOnDisk_IsReadAsTheOverlayHoldsIt_AndUnchangedTillWritten()
    {
        using var temporary = TemporaryDirectory.Create();
        var directory = temporary.FullPath.Value;
        var program = Path.Combine(directory, "Program.cs");
        await File.WriteAllTextAsync(program, "var app = 1;\n");
        var overlay = new Overlay();
        overlay.Set(program, "var app = 2;\n");

        await Assert.That(overlay.Changed().Select(change => change.Path)).IsEquivalentTo([program]);
        await Assert.That(await File.ReadAllTextAsync(program)).IsEqualTo("var app = 1;\n");

        await Assert.That(overlay.WriteToDisk()).IsEquivalentTo([program]);
        await Assert.That(await File.ReadAllTextAsync(program)).IsEqualTo("var app = 2;\n");
        await Assert.That(overlay.Changed()).IsEmpty();
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ANewFile_HasAByteOrderMark_AsTheProgramBesideItHas(bool marked)
    {
        using var temporary = TemporaryDirectory.Create();
        var directory = temporary.FullPath.Value;
        await File.WriteAllTextAsync(Path.Combine(directory, "Program.cs"), "var app = 1;\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: marked));
        var module = Path.Combine(directory, "Module.cs");
        var overlay = new Overlay();
        overlay.Set(module, "class Module;\n");

        overlay.WriteToDisk();

        var bytes = await File.ReadAllBytesAsync(module);
        await Assert.That(bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble)).IsEqualTo(marked);
        await Assert.That(Encoding.UTF8.GetString(bytes).TrimStart('﻿')).IsEqualTo("class Module;\n");
    }

    /// <summary>dev-store's MessageBusConfig.cs is UTF-16; convert wrote it back as UTF-8.</summary>
    [Test]
    [Arguments("utf-16")]
    [Arguments("utf-16BE")]
    [Arguments("iso-8859-1")]
    public async Task AFileInAnotherEncoding_StaysInIt(string name)
    {
        using var temporary = TemporaryDirectory.Create();
        var program = Path.Combine(temporary.FullPath.Value, "Program.cs");
        var encoding = Encoding.GetEncoding(name);
        byte[] Bytes(string text) => [.. encoding.Preamble, .. encoding.GetBytes(text)];
        await File.WriteAllBytesAsync(program, Bytes("// é\nvar app = 1;\n"));
        var overlay = new Overlay();
        overlay.Set(program, Files.FromDisk(program).Replace("1;", "2;", StringComparison.Ordinal));

        overlay.WriteToDisk();

        await Assert.That(await File.ReadAllBytesAsync(program)).IsEquivalentTo(Bytes("// é\nvar app = 2;\n"));
        await Assert.That(overlay.Changed()).IsEmpty();
    }

    [Test]
    public async Task OneFileThatCannotBeWritten_LeavesEveryFileAsItWas_AndNamesIt()
    {
        using var fixture = new Fixture(("A/Program.cs", "var a = 1;\n"), ("B/Old.cs", "class Old;\n"), ("C/Program.cs", "var c = 1;\n"));
        var overlay = new Overlay();
        overlay.Set(fixture["A/Program.cs"], "var a = 2;\n");
        overlay.Set(fixture["Host/Properties/New.cs"], "class New;\n");
        overlay.Delete(fixture["B/Old.cs"]);
        overlay.Set(fixture["C/Program.cs"], "var c = 2;\n");
        // A folder where a file is to be: no system writes that, whoever runs the test.
        Directory.CreateDirectory(fixture["D/Module.cs"]);
        overlay.Set(fixture["D/Module.cs"], "class Module;\n");

        var exception = await Assert.That(overlay.WriteToDisk).Throws<NotWrittenException>();

        await Assert.That(exception!.File).IsEqualTo(fixture["D/Module.cs"]);
        await Assert.That(exception.Why).Contains("Nothing was changed");
        await Assert.That(await File.ReadAllTextAsync(fixture["A/Program.cs"])).IsEqualTo("var a = 1;\n");
        await Assert.That(await File.ReadAllTextAsync(fixture["B/Old.cs"])).IsEqualTo("class Old;\n");
        await Assert.That(await File.ReadAllTextAsync(fixture["C/Program.cs"])).IsEqualTo("var c = 1;\n");
        await Assert.That(Directory.Exists(fixture["Host"])).IsFalse();
    }

    [Test]
    public async Task AFileChangedWhileTheRunWorked_IsNotWrittenOver_AndNothingIsWritten()
    {
        using var fixture = new Fixture(("A.cs", "1\n"), ("B.cs", "1\n"));
        var overlay = new Overlay();
        overlay.Set(fixture["A.cs"], "2\n");
        overlay.Set(fixture["B.cs"], "2\n");
        await File.WriteAllTextAsync(fixture["B.cs"], "the user's\n");
        File.SetLastWriteTimeUtc(fixture["B.cs"], DateTime.UtcNow.AddSeconds(1));

        var exception = await Assert.That(overlay.WriteToDisk).Throws<NotWrittenException>();

        await Assert.That(exception!.File).IsEqualTo(fixture["B.cs"]);
        await Assert.That(await File.ReadAllTextAsync(fixture["A.cs"])).IsEqualTo("1\n");
        await Assert.That(await File.ReadAllTextAsync(fixture["B.cs"])).IsEqualTo("the user's\n");
    }

    /// <summary>The time of a file says nothing of one deleted, copied over with its old time, or made where the run makes its own.</summary>
    [Test]
    [Arguments("deleted")]
    [Arguments("copied")]
    [Arguments("made")]
    public async Task WhatSomeoneDidToAFileMeanwhile_IsFoundByItsContent(string what)
    {
        using var fixture = new Fixture(("A.cs", "1\n"), ("B.cs", "1\n"));
        var overlay = new Overlay();
        overlay.Set(fixture["A.cs"], "2\n");
        overlay.Set(fixture["B.cs"], "2\n");
        overlay.Set(fixture["New.cs"], "2\n");
        // The run opens the solution again: what it made its texts of was read before.
        overlay.ReadFromNow();
        var file = fixture[what == "made" ? "New.cs" : "B.cs"];
        var old = File.GetLastWriteTimeUtc(fixture["A.cs"]);
        if (what == "deleted")
        {
            File.Delete(file);
        }
        else
        {
            await File.WriteAllTextAsync(file, "the user's\n");
            File.SetLastWriteTimeUtc(file, old);
        }

        var exception = await Assert.That(overlay.WriteToDisk).Throws<NotWrittenException>();

        await Assert.That(exception!.File).IsEqualTo(file);
        await Assert.That(File.Exists(file)).IsEqualTo(what != "deleted");
        await Assert.That(await File.ReadAllTextAsync(fixture["A.cs"])).IsEqualTo("1\n");
    }

    /// <summary>A build of the solution that regenerates a source, before the sources are read, is no one else's change.</summary>
    [Test]
    public async Task AFileABuildRewroteBeforeItWasRead_IsWritten()
    {
        using var fixture = new Fixture(("A.cs", "1\n"));
        var overlay = new Overlay();
        await File.WriteAllTextAsync(fixture["A.cs"], "generated\n");
        await Task.Delay(50);
        overlay.ReadFromNow();
        overlay.Set(fixture["A.cs"], "2\n");

        await Assert.That(overlay.WriteToDisk()).IsEquivalentTo([fixture["A.cs"]]);
        await Assert.That(await File.ReadAllTextAsync(fixture["A.cs"])).IsEqualTo("2\n");
    }
}
