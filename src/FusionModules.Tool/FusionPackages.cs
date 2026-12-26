using System.Text.Json;
using System.Text.RegularExpressions;
using NuGet.Versioning;

namespace FusionModules.Tool;

/// <summary>
/// FusionModules' packages of a solution at this tool's version, before convert and join read it: what they write needs
/// that version — a solution of FusionModules 0.5 got a <c>ConfigureRouting</c> no package of it has, CS0115 of join's own
/// code (0.16's trial solutions). MSBuild loads the projects from disk, so the edit is on disk while the run works;
/// <see cref="Undo"/> puts every file back, byte for byte, when the run writes nothing — but for one the user changed meanwhile.
/// </summary>
internal sealed partial class FusionPackages
{
    /// <summary>The packages a solution references; released together, at one version.</summary>
    private static readonly string[] Ids = ["FusionModules", "FusionModules.EntityFrameworkCore", "FusionModules.Testing"];

    private readonly FileChanges changes = new();

    /// <summary>The edits of a run that has not ended: what the process puts back when it is stopped before the run can.</summary>
    private static FusionPackages? pending;

    /// <summary>The run ended and wrote: its edits stay.</summary>
    public void Kept() => Interlocked.CompareExchange(ref pending, null, this);

    /// <summary>The process ends with a run unfinished: its edits put back.</summary>
    public static void UndoPending() => pending?.Undo();

    private readonly string root;

    private readonly string version;

    private FusionPackages(string root, string version) => (this.root, this.version) = (root, version);

    /// <summary>The files changed, full paths.</summary>
    public IReadOnlyCollection<string> Changed => changes.Paths;

    /// <summary>What was changed and what was left, each a line.</summary>
    public List<string> Notes { get; } = [];

    /// <summary>
    /// Every version of the packages the solution's projects name, lower than <paramref name="version"/> or not one version (a
    /// range, 0.*), made <paramref name="version"/>: in the project, in Directory.Packages.props, or in the property it reads.
    /// A higher one stays, a line. With no service that references FusionModules, each web program and worker gets the
    /// reference; where one does, the rest are left out on purpose. <paramref name="leave"/>: the host, which join gives its own.
    /// </summary>
    public static async Task<FusionPackages> BringAsync(string root, IReadOnlyList<string> projects, string? leave, string version, string configuration, Func<string, bool, CancellationToken, Task<string>> restore, Action<string> log, CancellationToken cancellationToken)
    {
        var packages = new FusionPackages(Path.GetFullPath(root), version);
        pending = packages;
        if (!NuGetVersion.TryParse(version, out var parsed) || parsed.Version == new Version(0, 0, 0, 0))
        {
            // A tool built without a version (no git tags) has no package of its own to ask for.
            return packages;
        }

        // On the disk, not in the overlay convert and join keep their edits in: MSBuild and the restore read the files there.
        var overlay = Files.Overlay;
        Files.Overlay = null;
        try
        {
            var there = projects.Where(File.Exists).ToList();
            packages.Raise(there);
            await packages.AddAsync(there, leave, configuration, cancellationToken);
            // One project says whether the version can be had: restored alone, in seconds, before the solution is built.
            if (packages.Changed.Count > 0 && there.FirstOrDefault(Names) is { } first)
            {
                var output = await restore(first, false, cancellationToken);
                if (NotFound().IsMatch(output))
                {
                    // NuGet keeps a source's list of versions for half an hour: right after a release, one without it (0.20.0's own).
                    // What is asked for once goes into the packages folder, and every later restore finds it there.
                    output = await restore(first, true, cancellationToken);
                    foreach (var other in Ids.Select(id => there.FirstOrDefault(project => Names(project, id))).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)
                                 .Where(project => project != first && !NotFound().IsMatch(output)).ToList())
                    {
                        output += await restore(other, true, cancellationToken);
                    }
                }

                if (NotFound().Match(output) is { Success: true } error)
                {
                    throw new InventoryInputException(
                        $"the solution's package sources have no FusionModules {version}, the version of this tool, which what it writes needs ({error.Value.Trim()}). " +
                        $"Add a source that has it (nuget.org) to nuget.config, or run the tool of the version the solution uses: dotnet tool update FusionModules.Tool --version <version>",
                        Shown(packages.root, first));
                }
            }

            foreach (var note in packages.Notes)
            {
                log(note);
            }

            return packages;
        }
        catch
        {
            packages.Undo();
            throw;
        }
        finally
        {
            Files.Overlay = overlay;
            overlay?.ReadFromNow();
        }
    }

    /// <summary>`dotnet restore` of a project, what it printed; <paramref name="fresh"/>: the sources asked, not NuGet's HTTP cache — by both its properties, the older SDKs' and the newer ones'.</summary>
    public static async Task<string> RestoreAsync(string project, bool fresh, CancellationToken cancellationToken) =>
        (await ProcessRunner.RunAsync("dotnet", ["restore", project, "-nologo", .. fresh ? Fresh : []], Path.GetDirectoryName(project)!, TimeSpan.FromMinutes(10), cancellationToken: cancellationToken)).Output;

    /// <summary>What makes a restore ask the sources themselves, not NuGet's HTTP cache.</summary>
    public static readonly string[] Fresh = ["-p:RestoreNoCache=true", "-p:RestoreNoHttpCache=true"];

    /// <summary>Whether a restore failed for one of the packages, which its sources have not, or not yet as NuGet's cache knows them.</summary>
    public static bool Missing(string output) => NotFound().IsMatch(output);

    /// <summary>
    /// Every file as it was before the run. One that cannot be written does not keep the others from it, and is said; one the user changed while
    /// the run worked stays as they have it: join --dry-run took ten minutes, and what was written in Directory.Packages.props meanwhile was gone.
    /// </summary>
    public void Undo()
    {
        changes.PutBack(out var edited, out var failed);
        foreach (var (file, why) in failed)
        {
            Console.Error.WriteLine($"{Shown(root, file)}: what this run changed in it, FusionModules {version}, could not be put back ({why}): git checkout -- {Shown(root, file)}");
        }

        foreach (var file in edited)
        {
            Console.Error.WriteLine($"{Shown(root, file)}: changed while the tool worked, and left as it is now. FusionModules {version}, which this run had written in it, is still there: git diff -- {Shown(root, file)}");
        }

        Kept();
    }

    private void Raise(List<string> projects)
    {
        var raised = new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        foreach (var file in projects.SelectMany(project => Above(project).Prepend(project)).Distinct(StringComparer.OrdinalIgnoreCase).ToList())
        {
            var text = File.ReadAllText(file);
            if (!text.Contains("FusionModules", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var comments = Comment().Matches(text);
            var edits = new List<(string File, int Start, int Length)>();
            foreach (var item in Item().Matches(text).Where(item => Ids.Contains(item.Groups["id"].Value, StringComparer.OrdinalIgnoreCase)
                                                                    && !comments.Any(comment => comment.Index < item.Index && item.Index < comment.Index + comment.Length)))
            {
                var value = item.Groups["version"];
                if (!value.Success)
                {
                    continue;
                }

                if (Property().Match(value.Value) is { Success: true } property)
                {
                    RaiseProperty(file, property.Groups["name"].Value, raised);
                }
                else if (Lower(file, value.Value, raised))
                {
                    edits.Add((file, value.Index, value.Length));
                }
            }

            Replace(file, text, edits);
        }

        foreach (var (was, files) in raised)
        {
            Notes.Add($"FusionModules {was} → {version}, the version of this tool, in {string.Join(", ", files)}");
        }
    }

    /// <summary>The version read from a property — $(FusionModulesVersion) —: where the solution sets it.</summary>
    private void RaiseProperty(string file, string name, SortedDictionary<string, SortedSet<string>> raised)
    {
        foreach (var place in Above(file).Prepend(file))
        {
            var text = File.ReadAllText(place);
            var values = Regex.Matches(text, $@"<{Regex.Escape(name)}\b[^>]*>(?<value>[^<]*)</{Regex.Escape(name)}\s*>").Select(match => match.Groups["value"]).ToList();
            if (values.Count == 0)
            {
                continue;
            }

            Replace(place, text, [.. values.Where(value => Lower(place, value.Value, raised)).Select(value => (place, value.Index, value.Length))]);
            return;
        }

        Notes.Add($"{Shown(root, file)}: the version of FusionModules is $({name}), which no file here sets: make it {version}, the version of this tool");
    }

    /// <summary>Whether a version is to be raised, and the place it is in, noted; a higher one is a line.</summary>
    private bool Lower(string file, string written, SortedDictionary<string, SortedSet<string>> raised)
    {
        // [1.2.3] is that version alone; a range or 0.* is none.
        var order = NuGetVersion.TryParse(written.Trim().TrimStart('[').TrimEnd(']'), out var was) ? was.CompareTo(NuGetVersion.Parse(version)) : -1;
        if (order > 0)
        {
            Notes.Add($"{Shown(root, file)}: FusionModules {written.Trim()} is newer than this tool, {version}: dotnet tool update FusionModules.Tool");
        }

        if (order >= 0)
        {
            return false;
        }

        (raised.TryGetValue(written.Trim(), out var files) ? files : raised[written.Trim()] = new SortedSet<string>(StringComparer.Ordinal)).Add(Shown(root, file));
        return true;
    }

    private void Replace(string file, string text, List<(string File, int Start, int Length)> edits)
    {
        if (edits.Count == 0)
        {
            return;
        }

        foreach (var (_, start, length) in edits.OrderByDescending(edit => edit.Start))
        {
            text = string.Concat(text.AsSpan(0, start), version, text.AsSpan(start + length));
        }

        changes.Make(file, () => Markers.Write(file, text));
    }

    private async Task AddAsync(List<string> projects, string? leave, string configuration, CancellationToken cancellationToken)
    {
        projects = [.. projects.Where(project => leave is null || !string.Equals(Path.GetFullPath(leave), project, StringComparison.OrdinalIgnoreCase))];
        var unmet = new List<string>();
        foreach (var project in projects.Where(ProjectReferences.HasFusionModules))
        {
            // A reference under a condition is one where MSBuild, in this configuration, says so.
            if (!ProjectReferences.HasFusionModulesOnCondition(project) || await EvaluateAsync(project, configuration, cancellationToken) is not { } evaluated || evaluated.HasFusionModules)
            {
                return;
            }

            unmet.Add(project);
            Notes.Add($"{Shown(root, project)}: references FusionModules on a condition that does not hold in {configuration}: take the condition away for the service to be a module");
        }

        var candidates = projects.Except(unmet, StringComparer.OrdinalIgnoreCase).Where(MayBeService).ToList();
        var takes = await Task.WhenAll(candidates.Select(project => CanBeModuleAsync(project, configuration, cancellationToken)));
        var added = new List<string>();
        foreach (var project in candidates.Where((_, index) => takes[index]))
        {
            var central = CentralPackages.ForProject(project);
            changes.Make(project, () =>
            {
                var edit = ProjectFile.Load(project);
                edit.AddItem("PackageReference", "FusionModules", central.On ? [] : [("Version", version)]);
                edit.Save();
            });
            if (central is { On: true, File: { } props } && !central.Versions.ContainsKey("FusionModules"))
            {
                changes.Make(props, () =>
                {
                    var versions = ProjectFile.Load(props);
                    versions.AddItem("PackageVersion", "FusionModules", ("Version", version));
                    versions.Save();
                });
            }

            added.Add(Shown(root, project));
        }

        if (added.Count > 0)
        {
            Notes.Add($"no project referenced FusionModules: {version} added to {string.Join(", ", added)} — a service to be left out has its reference removed, and the next run adds none");
        }
    }

    /// <summary>A project as MSBuild evaluates it.</summary>
    private sealed record Evaluated(string Frameworks, bool HasFusionModules);

    /// <summary>What MSBuild makes of a project's conditions, imports and properties; null where it cannot read it, which the build says next.</summary>
    private static async Task<Evaluated?> EvaluateAsync(string project, string configuration, CancellationToken cancellationToken)
    {
        await Evaluations.WaitAsync(cancellationToken);
        try
        {
            var result = await MsBuild.RunAsync(
                ["msbuild", project, "-nologo", $"-p:Configuration={configuration}", "-getProperty:TargetFramework", "-getProperty:TargetFrameworks", "-getItem:PackageReference", "-getItem:ProjectReference", "-getItem:Reference"],
                Path.GetDirectoryName(project)!, TimeSpan.FromMinutes(3), cancellationToken);
            if (!result.Succeeded || MsBuild.JsonOf(result.StandardOutput) is not { } json)
            {
                return null;
            }

            using var document = JsonDocument.Parse(json);
            string Property(string name) => document.RootElement.GetProperty("Properties").GetProperty(name).GetString() ?? string.Empty;
            return new Evaluated(
                Property("TargetFrameworks") is { Length: > 0 } several ? several : Property("TargetFramework"),
                document.RootElement.GetProperty("Items").EnumerateObject()
                    .SelectMany(items => items.Value.EnumerateArray().Select(item => (Type: items.Name, Include: item.GetProperty("Identity").GetString() ?? string.Empty)))
                    .Any(item => ProjectReferences.IsFusionModules(item.Type, item.Include)));
        }
        finally
        {
            Evaluations.Release();
        }
    }

    /// <summary>How many `dotnet msbuild` run at once.</summary>
    private static readonly SemaphoreSlim Evaluations = new(Math.Clamp(Environment.ProcessorCount / 2, 1, 8));

    /// <summary>Whether a project file is of the web's or a worker's SDK.</summary>
    internal static bool HasServiceSdk(string projectText) => ServiceSdk().IsMatch(projectText);

    /// <summary>A web program or a worker by its file; no library, test, AppHost, or host of modules.</summary>
    private static bool MayBeService(string project)
    {
        var text = File.ReadAllText(project);
        if (!HasServiceSdk(text) || TestCode.IsProject(project) || Joiner.IsAppHost(text) || ProjectFile.Load(project).Property("OutputType")?.Trim().Equals("Library", StringComparison.OrdinalIgnoreCase) == true)
        {
            return false;
        }

        var program = Path.Combine(Path.GetDirectoryName(project)!, "Program.cs");
        return File.Exists(program) && !File.ReadAllText(program).Contains("UseModuleRouting", StringComparison.Ordinal);
    }

    /// <summary>Whether FusionModules runs on a project's framework: the one its file spells out, else — a property's, a Directory.Build.props' — what MSBuild says.</summary>
    private static async Task<bool> CanBeModuleAsync(string project, string configuration, CancellationToken cancellationToken)
    {
        var written = Framework().Matches(await File.ReadAllTextAsync(project, cancellationToken));
        var frameworks = written.Count == 1 && !written[0].Groups["value"].Value.Contains("$(", StringComparison.Ordinal)
            ? written[0].Groups["value"].Value
            : (await EvaluateAsync(project, configuration, cancellationToken))?.Frameworks;
        return string.IsNullOrEmpty(frameworks) || Frameworks.CanBeModule(frameworks.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    /// <summary>Whether a project's own file names one of the packages.</summary>
    private static bool Names(string project) => Ids.Any(id => Names(project, id));

    private static bool Names(string project, string id) => Item().Matches(File.ReadAllText(project)).Any(item => string.Equals(item.Groups["id"].Value, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>The files MSBuild reads for a project from its folder up, no further than the repository's root.</summary>
    private static IEnumerable<string> Above(string project)
    {
        var top = Markers.Base(Path.GetDirectoryName(project)!);
        for (var directory = Path.GetDirectoryName(Path.GetFullPath(project)); directory is not null; directory = Path.GetDirectoryName(directory))
        {
            foreach (var name in new[] { "Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props" })
            {
                var file = Path.Combine(directory, name);
                if (File.Exists(file) && !string.Equals(file, project, StringComparison.OrdinalIgnoreCase))
                {
                    yield return file;
                }
            }

            if (string.Equals(directory, top, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }
        }
    }

    private static string Shown(string root, string file) => Markers.Shown(root, file);

    /// <summary>A package item with the version it names, an attribute or an element: Version, VersionOverride.</summary>
    [GeneratedRegex("""<(PackageReference|PackageVersion|GlobalPackageReference)\b(?=[^>]*?\b(Include|Update)\s*=\s*"(?<id>[^"]+)")(?=[^>]*?\bVersion(Override)?\s*=\s*"(?<version>[^"]*)"|[^>]*[^/>]>\s*<Version(Override)?>(?<version>[^<]*)<|)""", RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture)]
    private static partial Regex Item();

    [GeneratedRegex(@"^\s*\$\((?<name>\w+)\)\s*$")]
    private static partial Regex Property();

    [GeneratedRegex("<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex Comment();

    [GeneratedRegex(@"Sdk\s*=\s*""Microsoft\.NET\.Sdk\.(Web|Worker)\b", RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture)]
    private static partial Regex ServiceSdk();

    [GeneratedRegex(@"<TargetFrameworks?>(?<value>[^<]+)<", RegexOptions.ExplicitCapture)]
    private static partial Regex Framework();


    [GeneratedRegex(@"NU110[123]:[^\r\n]*FusionModules[^\r\n]*")]
    private static partial Regex NotFound();
}
