using FusionModules.Tool.Probe;
using Meziantou.Framework;

namespace FusionModules.Tool.Tests;

/// <summary>The probes kept between runs: what makes a host's key, and what a kept probe gives back.</summary>
public class ProbeCacheTests
{
    /// <summary>Alpha referencing Shared, and Other that neither does.</summary>
    private sealed class Solution : IDisposable
    {
        private readonly TemporaryDirectory _directory = TemporaryDirectory.Create();

        public string Root => _directory.FullPath.Value;

        public Solution()
        {
            Write("Alpha/Alpha.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />");
            Write("Alpha/Program.cs", "var app = WebApplication.Create(args);\napp.Run();\n");
            Write("Alpha/appsettings.json", "{ \"Greeting\": \"hi\" }");
            Write("Shared/Shared.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />");
            Write("Shared/Clock.cs", "public sealed class Clock;\n");
            Write("Other/Other.cs", "public sealed class Other;\n");
        }

        public void Write(string path, string text)
        {
            var full = Path.Combine(Root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, text);
        }

        public string Key(Dictionary<string, string>? environment = null) =>
            new ProbeCache(Path.Combine(Root, "cache")).Key(
                new HostInfo { Service = "alpha", TargetFramework = "net10.0", Environment = new(environment ?? new(StringComparer.Ordinal) { ["ASPNETCORE_ENVIRONMENT"] = "Development" }, StringComparer.OrdinalIgnoreCase) },
                new ProjectInfo { Path = "Alpha/Alpha.csproj", TransitiveProjectReferences = ["Shared/Shared.csproj"] },
                Root, "inputs", new InventoryOptions());

        public void Dispose() => _directory.Dispose();
    }

    [Test]
    public async Task AMarker_InTheCode_ChangesNoKey()
    {
        using var solution = new Solution();
        var key = solution.Key();

        solution.Write("Alpha/Program.cs", "// MODULE-JOIN(route-collision): The route / is served by alpha, beta.\n// Then delete this comment.\nvar app = WebApplication.Create(args);\napp.Run();\n");

        await Assert.That(solution.Key()).IsEqualTo(key);
    }

    [Test]
    public async Task AFileOfTheHost_OrOfAProjectItReferences_ChangesTheKey_AnotherProjectsDoesNot()
    {
        using var solution = new Solution();
        var key = solution.Key();

        solution.Write("Other/Other.cs", "public sealed class Other { }\n");
        await Assert.That(solution.Key()).IsEqualTo(key);

        solution.Write("Shared/Clock.cs", "public sealed class Clock { }\n");
        var shared = solution.Key();
        await Assert.That(shared).IsNotEqualTo(key);

        solution.Write("Alpha/appsettings.json", "{ \"Greeting\": \"hello\" }");
        await Assert.That(solution.Key()).IsNotEqualTo(shared);
    }

    [Test]
    public async Task TheFakeServicesAddress_IsNoPartOfTheKey_TheRestOfTheEnvironmentIs()
    {
        using var solution = new Solution();

        var faked = solution.Key(new(StringComparer.Ordinal) { ["ConnectionStrings__db"] = $"Host={FakeConfiguration.Address}" });

        await Assert.That(solution.Key(new(StringComparer.Ordinal) { ["ConnectionStrings__db"] = "Host={fake}" })).IsEqualTo(faked);
        await Assert.That(solution.Key(new(StringComparer.Ordinal) { ["ConnectionStrings__db"] = "Host=elsewhere" })).IsNotEqualTo(faked);
    }

    [Test]
    public async Task AProbeWithoutStatements_DoesNotReplaceOneWith()
    {
        using var solution = new Solution();
        var cache = new ProbeCache(Path.Combine(solution.Root, "cache"));
        var key = solution.Key();

        cache.Put(key, new HostInfo { Service = "alpha", Runtime = new ProbeOutput { Status = "started", StatementsNote = "instrumented" } });
        cache.Put(key, new HostInfo { Service = "alpha", Runtime = new ProbeOutput { Status = "started" } });

        await Assert.That(cache.Get(key)!.Runtime.StatementsNote).IsEqualTo("instrumented");
    }

    [Test]
    [Arguments("failed")]
    [Arguments("timeout")]
    public async Task AHostThatFailed_IsProbedAgain(string status)
    {
        // What made it fail may be outside the key: a port taken, a file elsewhere, a program not installed.
        using var solution = new Solution();
        var cache = new ProbeCache(Path.Combine(solution.Root, "cache"));

        cache.Put(solution.Key(), new HostInfo { Service = "alpha", Runtime = new ProbeOutput { Status = status } });

        await Assert.That(cache.Get(solution.Key())).IsNull();
    }
}
