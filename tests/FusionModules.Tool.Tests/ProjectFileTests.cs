namespace FusionModules.Tool.Tests;

/// <summary>A project file edited: what is asked for changes, and nothing else does.</summary>
public class ProjectFileTests
{
    [Test]
    [Arguments("<Project Sdk=\"Microsoft.NET.Sdk.Web\" />")]
    [Arguments("<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n</Project>\n<!-- was: </Project> -->\n")]
    [Arguments("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<!-- Owned by orders -->\n<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <PropertyGroup>\n    <A>1 &gt; 0</A>\n  </PropertyGroup>\n</Project>\n")]
    [Arguments("<Project xmlns=\"http://schemas.microsoft.com/developer/msbuild/2003\">\r\n  <PropertyGroup>\n    <A>1</A>\r\n  </PropertyGroup>\r\n</Project>")]
    public async Task ItemsAdded_AreAllThatChanges_WhateverTheFileIsLike(string text)
    {
        var edit = ProjectFile.Of("Orders.csproj", text);
        edit.AddItems(["    <PackageReference Include=\"FusionModules\" Version=\"1.0.0\" />", "<ProjectReference Include=\"../Shop/Shop.csproj\" Aliases=\"module\" />"]);
        var edited = edit.Text();

        var project = System.Xml.Linq.XDocument.Parse(edited);
        await Assert.That(project.Descendants(project.Root!.Name.Namespace + "ItemGroup").Single().Elements().Select(item => $"{item.Name.LocalName} {item.Attribute("Include")!.Value}"))
            .IsEquivalentTo(["PackageReference FusionModules", "ProjectReference ../Shop/Shop.csproj"]);
        // Every line the file had, with its ending, is in it in the same order.
        var at = 0;
        foreach (var line in text.Replace(" />", ">", StringComparison.Ordinal).Split('\n').Where(line => line.Trim().Length > 0))
        {
            at = edited.IndexOf(line, at, StringComparison.Ordinal);
            await Assert.That(at).IsGreaterThanOrEqualTo(0).Because(line);
        }

        await Assert.That(edited.EndsWith('\n')).IsEqualTo(text.EndsWith('\n'));
    }

    [Test]
    public async Task APropertySetOnlyForOneConfiguration_GetsItsValueInEveryOne()
    {
        var edit = ProjectFile.Of("Orders.csproj", """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup Condition="'$(Configuration)' == 'Release'">
                <AssemblyName>Orders.Release</AssemblyName>
              </PropertyGroup>
              <PropertyGroup>
                <Nullable>enable</Nullable>
              </PropertyGroup>
            </Project>
            """);
        edit.SetProperty("AssemblyName", "Orders");

        await Assert.That(edit.Text().ReplaceLineEndings("\n")).IsEqualTo("""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup Condition="'$(Configuration)' == 'Release'">
                <AssemblyName>Orders</AssemblyName>
              </PropertyGroup>
              <PropertyGroup>
                <Nullable>enable</Nullable>
                <AssemblyName>Orders</AssemblyName>
              </PropertyGroup>
            </Project>
            """.ReplaceLineEndings("\n"));
    }

    [Test]
    [Arguments("..", true)]
    [Arguments("../Shop", true)]
    [Arguments("..\\Shop", true)]
    [Arguments("..generated/A.cs", false)]
    [Arguments("Shop/..x", false)]
    public async Task OnlyTheFolderAbove_IsOutside(string relative, bool outside) =>
        await Assert.That(ProcessFacts.IsOutside(relative)).IsEqualTo(outside);

    /// <summary>A file written anew: a table of its lines by its lines took gigabytes.</summary>
    [Test]
    public async Task TheLinesOfALargeFileWrittenAnew_AreMappedInLittleMemory()
    {
        var then = Enumerable.Range(0, 12_000).Select(i => i % 3 == 0 ? $"kept {i}" : $"old {i}").ToArray();
        var now = Enumerable.Range(0, 12_000).Select(i => i % 3 == 0 ? $"kept {i}" : $"new {i}").ToArray();
        var before = GC.GetAllocatedBytesForCurrentThread();

        var map = Markers.LineMap(then, now);

        await Assert.That(GC.GetAllocatedBytesForCurrentThread() - before).IsLessThan(200_000_000);
        await Assert.That(Enumerable.Range(0, then.Length).All(i => map[i] == (i % 3 == 0 ? i : -1))).IsTrue();
    }
}
