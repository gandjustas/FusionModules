using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FusionModules.Tool.Probe;

namespace FusionModules.Tool;

/// <summary>
/// What a host's probe found, kept between runs by what decides it: the tool, the options that change
/// a probe, the host and the environment it is probed with, the projects' evaluation inputs, and every
/// file of the host's project and of the projects it references — C# without MODULE-JOIN markers,
/// which change nothing a host composes. The same key, the same probe: it is not run again.
/// </summary>
/// <remarks>
/// convert's inventory after keys what it probes by the text it writes, so the run after it finds
/// its hosts here: what an edit by a marker did not touch is not probed again.
/// </remarks>
internal sealed class ProbeCache(string directory)
{
    /// <summary>Folders below a project that hold none of what a probe reads from it.</summary>
    private static readonly HashSet<string> Skipped = new(StringComparer.OrdinalIgnoreCase) { "bin", "obj", ".git", ".vs", ".idea", ".claude", "node_modules", "TestResults" };

    /// <summary>The tool's and the probe's builds: another build may probe otherwise.</summary>
    private static readonly string Tool =
        typeof(ProbeCache).Assembly.ManifestModule.ModuleVersionId + "|" +
        (File.Exists(HostProber.ProbeAssembly) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(HostProber.ProbeAssembly))) : "no probe");

    private readonly Dictionary<string, string> folders = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A probe as it was taken, with what the probe added to the host's environment to start it.</summary>
    internal sealed record Entry(ProbeOutput Runtime, SortedDictionary<string, string>? Environment, List<string>? FakedEnvironment);

    /// <summary>
    /// The key of a host's probe. <paramref name="host"/>'s environment as the inventory gives it, before
    /// a probe adds to it; the address of the fake services the probe points at left out, a port that
    /// may differ from one run to the next.
    /// </summary>
    public string Key(HostInfo host, ProjectInfo project, string root, string evaluationInputs, InventoryOptions options)
    {
        var text = new StringBuilder()
            .Append(Tool).Append('\n')
            .Append(System.Globalization.CultureInfo.InvariantCulture, $"{options.Configuration}|{options.Framework}|{options.EnvironmentName}|{options.LaunchProfile}|{options.ProbeTimeout}").Append('\n')
            // The root as it is: a probe's statements name their files by full path.
            .Append(Path.GetFullPath(root)).Append('\n')
            .Append(System.Globalization.CultureInfo.InvariantCulture, $"{host.Service}|{project.Path}|{host.TargetFramework}").Append('\n')
            .Append(evaluationInputs).Append('\n');
        foreach (var (name, value) in host.Environment ?? [with(global::System.StringComparer.Ordinal)])
        {
            text.Append(name).Append('=').Append(value.Replace(FakeConfiguration.Address, "{fake}", StringComparison.Ordinal)).Append('\n');
        }

        foreach (var folder in new[] { project.Path }.Concat(project.TransitiveProjectReferences)
                     .Select(path => Path.GetDirectoryName(Path.GetFullPath(Path.Combine(root, path)))!)
                     .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
        {
            text.Append(ProcessFacts.Relative(root, folder)).Append(':').Append(Folder(folder)).Append('\n');
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())))[..32].ToLowerInvariant();
    }

    public Entry? Get(string key)
    {
        try
        {
            return File.Exists(FileOf(key)) ? JsonSerializer.Deserialize<Entry>(File.ReadAllText(FileOf(key)), JsonFormat.Options) : null;
        }
        catch (Exception exception) when (exception is JsonException or IOException)
        {
            return null;
        }
    }

    /// <summary>
    /// A probe kept: one with the statements' facts is not replaced by one without; one the probe's process did not
    /// finish (<see cref="ProbeOutput.Interrupted"/>) is not kept at all, whatever the tool wrote in its place — a host
    /// that failed in its own words is a finding about the host, a probe that was cut off is not.
    /// </summary>
    public void Put(string key, HostInfo host)
    {
        if (host.Runtime is not { } runtime || runtime.Interrupted || (Get(key) is { } kept && HasStatements(kept.Runtime) && !HasStatements(runtime)))
        {
            return;
        }

        Directory.CreateDirectory(directory);
        var entry = new Entry(runtime, host.Environment, host.FakedEnvironment);
        var temporary = FileOf(key) + $".{Guid.NewGuid():N}.tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(entry, JsonFormat.Options));
        File.Move(temporary, FileOf(key), overwrite: true);
    }

    /// <summary>Whether a probe carries what the instrumented probe of its program found, or why it did not.</summary>
    public static bool HasStatements(ProbeOutput runtime) => runtime.Statements is not null || runtime.StatementsNote is not null;

    /// <summary>A copy of a kept probe, for a host of its own.</summary>
    public static ProbeOutput Copy(ProbeOutput runtime) =>
        JsonSerializer.Deserialize<ProbeOutput>(JsonSerializer.Serialize(runtime, JsonFormat.Options), JsonFormat.Options)!;

    private string FileOf(string key) => System.IO.Path.Combine(directory, key + ".json");

    /// <summary>Every file of a project's folder, read through <see cref="Files"/> — convert's changes too —, its C# without markers.</summary>
    private string Folder(string folder)
    {
        if (folders.TryGetValue(folder, out var known))
        {
            return known;
        }

        var files = Directory.Exists(folder) ? Walk(folder).ToList() : [];
        files.AddRange(Files.Overlay?.Added(folder, "*") ?? []);
        var text = new StringBuilder();
        foreach (var file in files.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
        {
            // Text as text — no byte order mark, one kind of line end: what convert writes keeps the
            // file's own, what it holds in memory may not; C# without markers.
            var extension = Path.GetExtension(file);
            var bytes = TextFiles.Contains(extension)
                ? Encoding.UTF8.GetBytes(Normalized(extension.Equals(".cs", StringComparison.OrdinalIgnoreCase) ? Markers.Strip(Files.ReadAllText(file)).Text : Files.ReadAllText(file)))
                : Files.ReadAllBytes(file);
            text.Append(ProcessFacts.Relative(folder, file)).Append('=').Append(Convert.ToHexString(SHA256.HashData(bytes))).Append('\n');        }

        return folders[folder] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    /// <summary>The files hashed as text.</summary>
    private static readonly HashSet<string> TextFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".csproj", ".props", ".targets", ".json", ".razor", ".cshtml", ".config", ".xml", ".yml", ".yaml", ".resx", ".txt", ".md", ".proto", ".sql", ".css", ".js", ".html",
    };

    private static string Normalized(string text) => text.TrimStart('﻿').Replace("\r\n", "\n", StringComparison.Ordinal);

    private static IEnumerable<string> Walk(string folder)
    {
        foreach (var file in Directory.EnumerateFiles(folder))
        {
            yield return file;
        }

        foreach (var child in Directory.EnumerateDirectories(folder).Where(child => !Skipped.Contains(Path.GetFileName(child))))
        {
            foreach (var file in Walk(child))
            {
                yield return file;
            }
        }
    }
}
