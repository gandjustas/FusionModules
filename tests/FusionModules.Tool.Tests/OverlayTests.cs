using System.Text;

namespace FusionModules.Tool.Tests;

/// <summary>Convert's edits held in memory, and written only at the end, each as the solution writes C#.</summary>
public class OverlayTests
{
    [Test]
    public async Task AFileOnDisk_IsReadAsTheOverlayHoldsIt_AndUnchangedTillWritten()
    {
        var directory = Directory.CreateTempSubdirectory("fm-overlay-").FullName;
        try
        {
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
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task ANewFile_HasAByteOrderMark_AsTheProgramBesideItHas(bool marked)
    {
        var directory = Directory.CreateTempSubdirectory("fm-overlay-").FullName;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory, "Program.cs"), "var app = 1;\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: marked));
            var module = Path.Combine(directory, "Module.cs");
            var overlay = new Overlay();
            overlay.Set(module, "class Module;\n");

            overlay.WriteToDisk();

            var bytes = await File.ReadAllBytesAsync(module);
            await Assert.That(bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble)).IsEqualTo(marked);
            await Assert.That(Encoding.UTF8.GetString(bytes).TrimStart('﻿')).IsEqualTo("class Module;\n");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
