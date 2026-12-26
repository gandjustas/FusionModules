using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FusionModules.Tool.Probe;

namespace FusionModules.Tool;

/// <summary>
/// The build is the solution's own, in place — its bin/ and obj/, restore included — as `dotnet build`
/// makes it; this directory holds only what the run itself writes: the traversal project, the probes'
/// results and working directories, the programs compiled in the tool's process, Aspire's manifest.
/// </summary>
internal sealed class Workspace
{
    /// <param name="artifactsOutput">
    /// Everything MSBuild writes for the projects — restore's obj/ included — goes to <c>artifacts/</c> in
    /// the directory, not into the solution's tree. Off, as inventory, convert and join have it: their
    /// builds are the solution's own. On for evaluate's own restore, which has nothing to build.
    /// </param>
    /// <param name="audit">
    /// NuGet's audit of the packages, as the solution has it. Off for the analysis: evaluate reads
    /// someone else's solution, it does not build it, and a vulnerable package it references — a warning its own
    /// TreatWarningsAsErrors turns to an error — must not stop the reading. Inventory, convert and join keep it:
    /// they build the solution as it is.
    /// </param>
    public Workspace(string directory, string configuration, bool artifactsOutput = false, bool audit = true)
    {
        Directory = directory;
        System.IO.Directory.CreateDirectory(directory);
        GlobalProperties =
        [
            .. artifactsOutput ? (string[])["UseArtifactsOutput=true", $"ArtifactsPath={Path.Combine(directory, ArtifactsDirectory)}", $"CustomBeforeDirectoryBuildProps={WriteArtifactNames(directory)}"] : [],
            $"Configuration={configuration}",
            .. audit ? (string[])[] : ["NuGetAudit=false"],
            // Build-time OpenAPI generation writes its document into the project directory, not the
            // output: the one common build step that would change the solution's own files.
            "OpenApiGenerateDocuments=false",
            "OpenApiGenerateDocumentsOnBuild=false",
            // What source generators made, written beside the build: an instrumented build of a
            // program takes it from there, where the tool's own Roslyn could not load a generator
            // of a newer SDK's — Razor's, for one.
            "EmitCompilerGeneratedFiles=true",
        ];
    }

    /// <summary>
    /// The directory under the work directory that the restore's output goes to. It is not <c>artifacts</c>, which earlier versions of the tool
    /// used with the SDK's own naming (<c>obj/&lt;project name&gt;</c>, shared by projects of one name): the SDK reads
    /// <c>obj/&lt;project name&gt;/&lt;project&gt;.nuget.g.props</c> — and takes <c>ProjectAssetsFile</c> from it — before any file this tool can give it
    /// a different directory in, so what an old run left there would be read for the project, and another project's packages with it.
    /// A directory of a name no old run used has nothing in it but what this version wrote.
    /// </summary>
    internal const string ArtifactsDirectory = "artifacts-named";

    /// <summary>
    /// What gives each project a directory of its own under <c>artifacts-named/obj</c>: the SDK names it after the project, and projects of one
    /// name — a <c>Host</c> in each of a solution's samples, say — would share one directory, and one project.assets.json, which
    /// whichever restore ran last in the parallel restore wrote: a project read with another's packages, from one run to the next
    /// another's. The path of the project's file is in the name too. Imported as <c>CustomBeforeDirectoryBuildProps</c> (a global property, no file of
    /// the solution's is changed): that is before the SDK reads <c>&lt;obj&gt;/&lt;project&gt;.nuget.g.props</c> — the props of the packages, and
    /// where they are — which a later import would leave read from a directory nothing was restored into. Where the solution's own
    /// Directory.Build.props names the directory, that is kept: it is read after this.
    /// </summary>
    private static string WriteArtifactNames(string directory)
    {
        var path = Path.Combine(directory, "artifacts-names.props");
        var props = new XElement("Project",
            new XElement("PropertyGroup",
                new XAttribute("Condition", "'$(BaseIntermediateOutputPath)' == ''"),
                new XElement("BaseIntermediateOutputPath", @"$(ArtifactsPath)\obj\$(MSBuildProjectName)-$([MSBuild]::StableStringHash('$(MSBuildProjectFullPath)'))\"))).ToString();
        if (!File.Exists(path) || File.ReadAllText(path) != props)
        {
            File.WriteAllText(path, props);
        }

        return path;
    }

    public string Directory { get; }

    public IReadOnlyList<string> GlobalProperties { get; }

    public static string DefaultFor(string input)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(input).ToLowerInvariant())))[..10];
        return Path.Combine(Path.GetTempPath(), "fusion-modules-inventory", $"{Path.GetFileNameWithoutExtension(input)}-{hash}".ToLowerInvariant());
    }
}

internal static partial class HostBuilder
{
    /// <summary>
    /// MOD0015 and MOD0016 say what can move into a module: advice, and what convert is run for. Where the solution raises every
    /// analyzer diagnostic to an error (fitnet's .editorconfig), its programs do not build with FusionModules until convert has run —
    /// and convert needs them built. Imported after the project, so that its own NoWarn stays.
    /// </summary>
    private static string AdviceIsNoError(Workspace workspace)
    {
        const string Targets = "<Project><PropertyGroup><NoWarn>$(NoWarn);MOD0015;MOD0016</NoWarn></PropertyGroup></Project>";
        var path = Path.Combine(workspace.Directory, "advice.targets");
        if (!File.Exists(path) || File.ReadAllText(path) != Targets)
        {
            File.WriteAllText(path, Targets);
        }

        return path;
    }

    internal static List<string> RestoreArguments(string target, Workspace workspace)
    {
        var arguments = new List<string> { "restore", target, "-nologo", "-v:q" };
        arguments.AddRange(workspace.GlobalProperties.Select(p => $"-p:{p}"));
        return arguments;
    }

    public static async Task<ProcessResult> RestoreAsync(string target, Workspace workspace, CancellationToken cancellationToken)
    {
        var result = await RestoreOnceAsync(target);
        if (result.Succeeded || result.TimedOut || Path.GetExtension(target).ToLowerInvariant() is not (".sln" or ".slnx"))
        {
            return result;
        }

        // A project of no .NET language — Visual Studio's docker-compose.dcproj — can stop NuGet for the whole solution
        // ("Invalid restore input"): the others are restored through a filter of the solution, in the work directory.
        var projects = await SolutionReader.ProjectsAsync(target, cancellationToken);
        var readable = projects.Where(project => Path.GetExtension(project).ToLowerInvariant() is ".csproj" or ".fsproj" or ".vbproj").ToList();
        if (readable.Count == 0 || !await HasOthersAsync(target, readable.Count, cancellationToken))
        {
            return result;
        }

        var filter = Path.Combine(workspace.Directory, Path.GetFileNameWithoutExtension(target) + ".restore.slnf");
        var directory = Path.GetDirectoryName(target)!;
        await File.WriteAllTextAsync(filter, System.Text.Json.JsonSerializer.Serialize(new
        {
            solution = new { path = Path.GetRelativePath(workspace.Directory, target), projects = readable.Select(project => Path.GetRelativePath(directory, project)) },
        }), cancellationToken);
        var filtered = await RestoreOnceAsync(filter);
        return filtered.Succeeded ? filtered : result;

        Task<ProcessResult> RestoreOnceAsync(string what) =>
            ProcessRunner.RunAsync("dotnet", RestoreArguments(what, workspace), Path.GetDirectoryName(target)!, TimeSpan.FromMinutes(15), cancellationToken: cancellationToken);
    }

    /// <summary>Whether the solution lists more than the projects of the .NET languages.</summary>
    private static async Task<bool> HasOthersAsync(string solution, int known, CancellationToken cancellationToken) =>
        AnyProjectFile.Count(await File.ReadAllTextAsync(solution, cancellationToken)) > known;

    [GeneratedRegex(@"\.\w*proj\b", RegexOptions.IgnoreCase)]
    private static partial Regex AnyProjectFile { get; }

    /// <summary>
    /// Builds the given projects in one MSBuild invocation through a generated traversal project, so
    /// that shared libraries are built once and in parallel. Returns, per project, the build errors
    /// that concern it or anything it references; an empty list means it built.
    /// </summary>
    public static async Task<Dictionary<string, List<string>>> BuildAsync(
        IReadOnlyList<ProjectInfo> projects, IReadOnlyDictionary<string, ProjectInfo> all, string root, Workspace workspace, string? framework, CancellationToken cancellationToken,
        IReadOnlyList<string>? restoreErrors = null)
    {
        var errors = projects.ToDictionary(p => p.FullPath, _ => new List<string>(), StringComparer.OrdinalIgnoreCase);
        if (projects.Count == 0)
        {
            return errors;
        }

        var traversal = new XElement("Project",
            new XElement("ItemGroup", projects.Select(p =>
            {
                var item = new XElement("HostProject", new XAttribute("Include", p.FullPath));
                if (p.TargetFrameworks.Count > 1)
                {
                    item.Add(new XAttribute("AdditionalProperties", $"TargetFramework={Frameworks.Choose(p.TargetFrameworks, framework)}"));
                }

                return item;
            })),
            new XElement("Target", new XAttribute("Name", "Build"),
                new XElement("MSBuild",
                    new XAttribute("Projects", "@(HostProject)"),
                    new XAttribute("Targets", "Build"),
                    new XAttribute("BuildInParallel", "true"),
                    new XAttribute("ContinueOnError", "true"))));

        var path = Path.Combine(workspace.Directory, $"build-{Guid.NewGuid():N}.proj");
        await File.WriteAllTextAsync(path, traversal.ToString(), cancellationToken);

        var arguments = new List<string> { "msbuild", path, "-nologo", "-m", "-v:m", "-clp:NoSummary;ErrorsOnly" };
        arguments.AddRange(workspace.GlobalProperties.Select(p => $"-p:{p}"));
        arguments.Add($"-p:CustomAfterMicrosoftCommonTargets={AdviceIsNoError(workspace)}");
        ProcessResult result;
        try
        {
            // The solution's directory, so that its global.json chooses the SDK.
            result = await ProcessRunner.RunAsync("dotnet", arguments, root, TimeSpan.FromMinutes(20), cancellationToken: cancellationToken);
        }
        finally
        {
            File.Delete(path);
        }

        // The restore's errors with the build's: a host does not build when its own project or one it
        // references did not restore — another's (a test project's NU1201) is not its own.
        var failed = (restoreErrors ?? []).Concat(ErrorLines(result.Output))
            .Select(l => (Line: l, Project: ErrorProject(l)))
            .ToList();

        foreach (var project in projects)
        {
            var scope = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { project.FullPath };
            foreach (var reference in project.TransitiveProjectReferences)
            {
                scope.Add(Path.GetFullPath(Path.Combine(root, reference)));
            }

            errors[project.FullPath].AddRange(failed
                .Where(f => f.Project is not null && scope.Contains(f.Project))
                .Select(f => f.Line)
                .Distinct(StringComparer.Ordinal)
                .Take(10));

            if (errors[project.FullPath].Count == 0 && (project.TargetPath is null || !File.Exists(project.TargetPath)))
            {
                errors[project.FullPath].Add(result.Succeeded
                    ? $"The build succeeded but produced no {project.TargetPath}."
                    : $"The build failed: {(FirstError(result.Output) ?? ProcessRunner.Tail(result.Output, 8))}");
            }
        }

        return errors;
    }

    /// <summary>An error of the build that names no project of the solution — a package's task that fails for all of them — before the last lines of the output, which are its stack.</summary>
    private static string? FirstError(string output) => ProcessRunner.MissingSdk(output) is null ? ErrorLines(output).FirstOrDefault() : null;

    /// <summary>The first three error lines of an output, distinct and in ordinal order: what the same failure says, whichever project's restore wrote it first.</summary>
    public static List<string> FirstErrors(string output) =>
        [.. ErrorLines(output).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Take(3)];

    /// <summary>
    /// The lines of MSBuild's output that report an error: "path(1,2): error CS1002: … [project]". NuGet writes some
    /// errors in several lines, each with the code again ("error NU1102: Unable to find package …", then
    /// "error NU1102:   - Found 78 version(s) in nuget.org …"): the first is the error, and of the rest only what a
    /// source has is kept, in it. Alone or sorted, they said less than nothing ("Versions from … were not considered").
    /// </summary>
    public static IEnumerable<string> ErrorLines(string output)
    {
        var errors = new List<string>();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(l => l.Contains(": error ", StringComparison.Ordinal)))
        {
            if (TaskDetail.Match(line) is { Success: true } task)
            {
                // What a task threw goes into the error that says it failed; its stack is not said.
                var failed = errors.FindLastIndex(error => error.StartsWith(task.Groups["start"].Value, StringComparison.Ordinal));
                if (failed < 0)
                {
                    errors.Add(line);
                }
                else if (task.Groups["threw"].Success)
                {
                    Append(failed, task.Groups["threw"].Value, task.Groups["end"].Value);
                }

                continue;
            }

            if (NuGetDetail.Match(line) is not { Success: true } detail)
            {
                errors.Add(line);
                continue;
            }

            // The error it belongs to: the same start, up to the code. Projects restored side by side write theirs in between.
            var of = errors.FindLastIndex(error => error.StartsWith(detail.Groups["start"].Value, StringComparison.Ordinal));
            if (of < 0)
            {
                errors.Add(line);
            }
            else if (detail.Groups["text"].Value is var text && text.StartsWith("Found ", StringComparison.Ordinal))
            {
                Append(of, text, detail.Groups["end"].Value);
            }
        }

        return errors;

        // Before the project in brackets, once.
        void Append(int of, string text, string end)
        {
            if (!errors[of].Contains(text, StringComparison.Ordinal))
            {
                errors[of] = end.Length > 0 && errors[of].EndsWith(end, StringComparison.Ordinal) ? $"{errors[of][..^end.Length]}; {text}{end}" : $"{errors[of]}; {text}";
            }
        }
    }

    /// <summary>
    /// The project an error line concerns: the compiler's and MSBuild's name it in brackets at the end
    /// ("… [D:\src\A\A.csproj]"); NuGet's restore names it first ("D:\src\A\A.csproj : error NU1201: …
    /// [the solution]").
    /// </summary>
    internal static string? ErrorProject(string line) =>
        ProjectSuffix.Match(line) is { Success: true } suffix ? suffix.Groups[1].Value
        : LeadingProject.Match(line) is { Success: true } leading ? leading.Groups[1].Value
        : null;

    [GeneratedRegex(@"\[([^\[\]]+\.(?:csproj|fsproj|vbproj))(?:::[^\]]*)?\]\s*$")]
    private static partial Regex ProjectSuffix { get; }

    /// <summary>A further line of NuGet's error: its start with the code, what it says after the dash, the project in brackets.</summary>
    [GeneratedRegex(@"^(?<start>.*?: error NU\d+:)\s+- (?<text>.*?)(?<end>\s\[[^\[\]]+\.\w+\])?\s*$")]
    private static partial Regex NuGetDetail { get; }

    /// <summary>A further line of a task's failure (MSB4018): the exception with its message, or a line of its stack, which MSBuild indents.</summary>
    [GeneratedRegex(@"^(?<start>.*?: error MSB4018:)(?: (?<threw>[\w.+`]+Exception: .*?)|\s{2,}\S.*?)(?<end>\s\[[^\[\]]+\.\w+\])?\s*$")]
    private static partial Regex TaskDetail { get; }

    [GeneratedRegex(@"^\s*(.+?\.(?:csproj|fsproj|vbproj))\s*:\s*error\s")]
    private static partial Regex LeadingProject { get; }
}

internal static class HostProber
{
    public static string ProbeAssembly => Path.Combine(AppContext.BaseDirectory, "probe", "FusionModules.Tool.Probe.dll");

    /// <summary>
    /// Whether the build output is something HostFactoryResolver can capture: it has to use
    /// Microsoft.Extensions.Hosting — anything else would simply be run, which the probe must never
    /// do — on a runtime that can load the probe. An application older than the probe (net5.0 to
    /// net7.0, netcoreapp3.x) is run rolled forward onto the newest runtime installed: its shared
    /// frameworks roll forward with it, and Microsoft.Extensions.Hosting is then one that raises the
    /// events the probe listens to. Only .NET Framework cannot run at all.
    /// </summary>
    public static HostCheck Check(string targetPath, string? targetFramework = null)
    {
        if (targetFramework is not null && IsNetFramework(targetFramework))
        {
            return new HostCheck($"It targets {targetFramework}, .NET Framework: the probe runs in .NET's runtime, which cannot load it. Static information only.", null);
        }

        var runtimeConfig = Path.ChangeExtension(targetPath, ".runtimeconfig.json");
        var deps = Path.ChangeExtension(targetPath, ".deps.json");
        if (!File.Exists(targetPath) || !File.Exists(runtimeConfig) || !File.Exists(deps))
        {
            return new HostCheck($"No build output at {targetPath} (with .deps.json and .runtimeconfig.json).", null);
        }

        string? rollForwardFrom = null;
        var runtimeConfigText = File.ReadAllText(runtimeConfig);
        using (var config = JsonDocument.Parse(runtimeConfigText))
        {
            if (config.RootElement.TryGetProperty("runtimeOptions", out var runtimeOptions)
                && runtimeOptions.TryGetProperty("tfm", out var tfm)
                && tfm.GetString() is { } moniker
                && moniker.StartsWith("net", StringComparison.OrdinalIgnoreCase)
                && (moniker.StartsWith("netcoreapp", StringComparison.OrdinalIgnoreCase) || Frameworks.VersionOf(moniker).Major is > 0 and < 8))
            {
                rollForwardFrom = moniker;
            }
        }

        if (runtimeConfigText.Contains("Microsoft.AspNetCore.App", StringComparison.OrdinalIgnoreCase)
            || File.ReadAllText(deps).Contains("\"Microsoft.Extensions.Hosting/", StringComparison.OrdinalIgnoreCase))
        {
            return new HostCheck(null, rollForwardFrom);
        }

        return new HostCheck("It does not use Microsoft.Extensions.Hosting, so there is no host to capture; running it would run the program.", null);
    }

    /// <summary>net48, net472, net20: a .NET Framework moniker has no dot and no "coreapp".</summary>
    internal static bool IsNetFramework(string targetFramework) =>
        targetFramework.StartsWith("net", StringComparison.OrdinalIgnoreCase)
        && targetFramework.Length is 5 or 6
        && targetFramework[3..].All(char.IsDigit);

    /// <summary>
    /// Probes the build output of <paramref name="project"/> as <paramref name="name"/> — the
    /// service, or the AppHost — in a process of its own, in the application's runtime.
    /// </summary>
    public static async Task<ProbeOutput> ProbeAsync(
        ProjectInfo project, string name, string mode, IReadOnlyDictionary<string, string> environment, Workspace workspace, InventoryOptions options, CancellationToken cancellationToken,
        string? instrumented = null, ProbeTarget? target = null)
    {
        // What runs: an instrumented build of the program, a host convert compiled, or the build's output.
        var assembly = instrumented ?? target?.Assembly ?? project.TargetPath!;
        var targetPath = project.TargetPath!;
        var check = Check(targetPath, Frameworks.Choose(project.TargetFrameworks, options.Framework));
        if (check.WhyNot is { } reason)
        {
            return new ProbeOutput { Mode = mode, Status = "skipped", Errors = [ProbeError.Of("probe", reason)] };
        }

        var output = Path.Combine(workspace.Directory, "probes", $"{project.Name}-{Guid.NewGuid():N}.json");
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);

        var arguments = new List<string> { "exec" };
        if (check.RollForwardFrom is not null)
        {
            // The probe needs .NET 8 or later; the newest runtime installed runs it, and the application.
            arguments.AddRange(["--roll-forward", "LatestMajor"]);
        }

        arguments.AddRange(
        [
            "--depsfile", Path.ChangeExtension(assembly, ".deps.json"),
            "--runtimeconfig", Path.ChangeExtension(assembly, ".runtimeconfig.json"),
        ]);
        foreach (var folder in AssetsReader.PackageFolders(project.ProjectAssetsFile))
        {
            arguments.AddRange(["--additionalprobingpath", folder.TrimEnd('\\', '/')]);
        }

        // An instrumented build of the program alone, its marks read; the rest of the build beside the original.
        arguments.AddRange([ProbeAssembly, "--assembly", assembly, "--output", output, "--mode", mode,
            "--timeout", options.ProbeTimeout.TotalSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--fake-address", FakeConfiguration.Address]);
        if (options.AllServices)
        {
            arguments.Add("--all-services");
        }

        // The marks' run is read for what each statement added; its answers are the ordinary run's.
        if (instrumented is not null)
        {
            arguments.AddRange(["--marks", "--fallback", Path.GetDirectoryName(targetPath)!, "--no-requests"]);
        }

        // The content root is the project directory, as under `dotnet run`, so appsettings.json and
        // user secrets are found; the working directory is a scratch one, so that whatever the
        // application writes to a relative path (a SQLite file, a log) does not land in the solution.
        var scratch = WorkingDirectory(workspace, name);
        Directory.CreateDirectory(scratch);
        var projectDirectory = target?.ContentRoot ?? Path.GetDirectoryName(project.FullPath)!;
        var withContentRoot = new Dictionary<string, string>(environment, StringComparer.OrdinalIgnoreCase)
        {
            ["ASPNETCORE_CONTENTROOT"] = projectDirectory,
            ["DOTNET_CONTENTROOT"] = projectDirectory,
        };

        // What an earlier run was given of the project's files, as they are now.
        ProjectFiles.Refresh(projectDirectory, scratch);
        ProcessResult result;
        ProbeOutput probe;
        for (var again = 0; ; again++)
        {
            result = await ProcessRunner.RunAsync(
                "dotnet", arguments, scratch, options.ProbeTimeout + TimeSpan.FromSeconds(30), withContentRoot, application: true, cancellationToken: cancellationToken);

            // The probe writes its result beside and renames it into place, so a result is whole or not
            // there; a probe killed mid-write leaves only the temporary file.
            File.Delete(output + ".tmp");
            probe = ReadResult(output, mode) ?? new ProbeOutput
            {
                Mode = mode,
                Status = result.TimedOut ? "timeout" : "failed",
                Interrupted = true,
                Errors = [ProbeError.Of("process", result.TimedOut
                    ? $"The probe process did not exit within {options.ProbeTimeout.TotalSeconds + 30:0}s and was killed."
                    : $"The probe process exited with {result.ExitCode} and wrote nothing.")],
            };

            // AddJsonFile("Configuration/Ocelot/…") read from the working directory, as dotnet run has it: a copy of what it asks for.
            if (again == 5 || !ProjectFiles.Give(projectDirectory, scratch, probe.Errors.Select(error => error.Message)))
            {
                break;
            }
        }

        if (probe.Status is not "started" && result.Output.Trim().Length > 0)
        {
            probe.Errors.Add(new ProbeError { Stage = "output", Message = "The last lines the application wrote.", Detail = ProcessRunner.Tail(result.Output, 12) });
        }

        probe.RolledForwardFrom = check.RollForwardFrom;
        if (check.RollForwardFrom is not null && probe.Errors.FirstOrDefault(e => e.Stage == "resolve") is { } resolve)
        {
            resolve.Hint = $"It targets {check.RollForwardFrom} and was rolled forward onto {probe.Runtime ?? "a newer runtime"}, but its Microsoft.Extensions.Hosting "
                           + "is an app-local package older than 6.0, which raises none of the events the probe hooks. Static information only.";
        }

        return probe;
    }

    /// <summary>The probe's result file, deleted once read; null when there is none. A file that is not a result is an error of the probe's, not the run's end.</summary>
    internal static ProbeOutput? ReadResult(string path, string mode)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<ProbeOutput>(File.ReadAllText(path), JsonFormat.Options) ?? throw new JsonException("The result is null.");
        }
        catch (JsonException exception)
        {
            return new ProbeOutput { Mode = mode, Status = "failed", Interrupted = true, Errors = [ProbeError.Of("process", $"The probe's result could not be read: {exception.Message}")] };
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// The probed process's working directory: one per service, by its name — two services built
    /// from one project are probed at the same time, and must not share a SQLite file or a log.
    /// </summary>
    internal static string WorkingDirectory(Workspace workspace, string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var safe = new string(name.Select(c => invalid.Contains(c) || c is '/' or '\\' or ':' ? '_' : c).ToArray()).Trim('.', ' ');
        return Path.Combine(workspace.Directory, "cwd", safe.Length == 0 ? "_" : safe);
    }
}

/// <summary>Why a build output cannot be probed, if it cannot; and the framework it is rolled forward from, if it is.</summary>
internal sealed record HostCheck(string? WhyNot, string? RollForwardFrom);
