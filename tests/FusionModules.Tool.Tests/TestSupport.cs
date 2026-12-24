using System.Diagnostics;

namespace FusionModules.Tool.Tests;

/// <summary>What the end-to-end tests share: where a run keeps its work, the library as built, and the tool as its own process.</summary>
internal static class TestSupport
{
    /// <summary>The checkout, in eight characters: two checkouts of the repository must not share a work directory.</summary>
    private static readonly string Checkout = Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(Fixture.RepositoryRoot).ToLowerInvariant())))[..8].ToLowerInvariant();

    public static string WorkDirectory(string name) => Path.Combine(Path.GetTempPath(), "fusion-modules-tool-tests", $"work-{name}-{Checkout}");

    /// <summary>The fixture with FusionModules, and the other libraries named, in lib/, where its projects' HintPath is.</summary>
    public static Fixture WithLibraries(this Fixture fixture, params string[] names)
    {
        Directory.CreateDirectory(fixture["lib"]);
        foreach (var name in names.Prepend("FusionModules"))
        {
            File.Copy(LibraryAssembly(name), fixture[$"lib/{name}.dll"]);
        }

        return fixture;
    }

    /// <summary>The library as this build of the repository made it, in the tests' own configuration.</summary>
    public static string LibraryAssembly(string name)
    {
        var configuration = Path.GetFileName(Path.GetDirectoryName(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)))!;
        var path = Path.Combine(Fixture.RepositoryRoot, "src", name, "bin", configuration, "net10.0", $"{name}.dll");
        return File.Exists(path) ? path : throw new FileNotFoundException($"Build src/{name} first: the fixture references its assembly.", path);
    }

    public static Task<(int ExitCode, string Output, string Error)> RunToolAsync(string directory, params string[] arguments) => RunToolAsync(directory, null, arguments);

    /// <summary>All join says of a run: what it did, and what the owner is to know.</summary>
    public static List<string> Said(this JoinReport report) => [.. report.Steps, .. report.Notes];

    /// <summary>The tool as the tests were built with it, in <paramref name="directory"/>; every problem join prints has its place and one thing to do.</summary>
    public static async Task<(int ExitCode, string Output, string Error)> RunToolAsync(string directory, (string Name, string Value)? variable, params string[] arguments)
    {
        var start = new ProcessStartInfo("dotnet") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = System.Text.Encoding.UTF8, StandardErrorEncoding = System.Text.Encoding.UTF8, UseShellExecute = false };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "dotnet-modules.dll"));
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        if (variable is var (name, value))
        {
            start.Environment[name] = value;
        }

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(20));
        await process.WaitForExitAsync(timeout.Token);
        var printed = await output;

        // What, where, why, and what to do. The help of join describes the format of its problems in a line of its own, which is not one.
        if (arguments.Length > 0 && arguments[0] == "join" && !arguments.Any(argument => argument is "-?" or "-h" or "--help"))
        {
            foreach (var line in printed.Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.Contains(": join ", StringComparison.Ordinal)))
            {
                if (!System.Text.RegularExpressions.Regex.IsMatch(line, @"^\S[^(]*\(\d+,\d+\): join [a-z-]+: .+ Do: \S.+$"))
                {
                    throw new InvalidOperationException($"A problem without its place or its instruction: {line}");
                }
            }
        }

        return (process.ExitCode, printed, await error);
    }

    public static async Task CommitAsync(string directory, string message)
    {
        await GitAsync(directory, "add", "-A");
        await GitAsync(directory, "-c", "user.name=test", "-c", "user.email=test@localhost", "-c", "commit.gpgsign=false", "commit", "-q", "-m", message);
    }

    public static async Task<string> GitAsync(string directory, params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        var output = await process.StandardOutput.ReadToEndAsync();
        var error = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return process.ExitCode == 0 ? output.Trim() : throw new InvalidOperationException($"git {string.Join(' ', arguments)}: {error}");
    }
}
