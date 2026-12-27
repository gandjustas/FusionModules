using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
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
    /// A higher one stays, a line, and so does one MSBuild cannot say. With no service that references FusionModules, each web program and worker gets the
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
            await packages.RaiseAsync(there, configuration, cancellationToken);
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

    private async Task RaiseAsync(List<string> projects, string configuration, CancellationToken cancellationToken)
    {
        var raised = new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        var files = new Dictionary<string, MsBuildText>(StringComparer.OrdinalIgnoreCase);
        MsBuildText Read(string file) => files.TryGetValue(file, out var known) ? known : files[file] = new MsBuildText(File.ReadAllText(file));

        // Every edit found in the files as they are, then each file written once: a property raised in the file its reader is in was
        // written over by the reader's own text, read before.
        var edits = new Dictionary<string, SortedDictionary<int, int>>(StringComparer.OrdinalIgnoreCase);
        void Edit(string file, XmlPlaces.Value value)
        {
            (edits.TryGetValue(file, out var known) ? known : edits[file] = [])[value.Index] = value.Length;
            Note(raised, value.Text, file);
        }

        var orders = new Dictionary<(string File, string Written), Order>();
        async Task<Order> OrderAsync(string file, string written) => orders.TryGetValue((file, written), out var known) ? known
            : orders[(file, written)] = await OrderOfAsync(file, written, projects, configuration, cancellationToken);

        var properties = new Dictionary<(string Place, string Name), bool>();
        foreach (var file in projects.SelectMany(project => Above(project).Prepend(project)).Distinct(StringComparer.OrdinalIgnoreCase).ToList())
        {
            foreach (var written in Read(file).Items.Where(item => IsOurs(item.Id)).Select(item => item.Version).OfType<XmlPlaces.Value>())
            {
                if (Property().Match(written.Text) is not { Success: true } reference)
                {
                    if (await OrderAsync(file, written.Text) == Order.Lower)
                    {
                        Edit(file, written);
                    }

                    continue;
                }

                var name = reference.Groups["name"].Value;
                if (Above(file).Prepend(file).FirstOrDefault(place => Read(place).ValuesOf(name).Count > 0) is not { } place)
                {
                    // Set in a file another imports: what it is, MSBuild says.
                    if (await OrderAsync(file, written.Text) == Order.Lower)
                    {
                        Notes.Add($"{Shown(root, file)}: the version of FusionModules is $({name}), lower than this tool's and set in a file that another imports: make it {version} there");
                    }

                    continue;
                }

                var key = (place.ToUpperInvariant(), name.ToUpperInvariant());
                if (!properties.TryGetValue(key, out var shared))
                {
                    var values = new List<(XmlPlaces.Value Value, Order Order)>();
                    foreach (var value in Read(place).ValuesOf(name))
                    {
                        values.Add((value, await OrderAsync(place, value.Text)));
                    }

                    var reader = values.Exists(value => value.Order == Order.Lower) ? OtherReader(name, projects, Read) : null;
                    // One of its values is higher, or not known: the version at the reference would take the place of that one too.
                    properties[key] = shared = reader is not null && values.TrueForAll(value => value.Order is Order.Lower or Order.Same);
                    if (shared)
                    {
                        Notes.Add($"$({name}) in {Shown(root, place)} stays as it is: {reader}. FusionModules' version is written at its own reference");
                    }
                    else if (reader is null)
                    {
                        values.Where(value => value.Order == Order.Lower).ToList().ForEach(value => Edit(place, value.Value));
                    }
                }

                if (shared)
                {
                    Edit(file, written);
                }
            }
        }

        foreach (var (file, places) in edits)
        {
            var text = Read(file).Text;
            foreach (var (start, length) in places.Reverse())
            {
                text = string.Concat(text.AsSpan(0, start), version, text.AsSpan(start + length));
            }

            changes.Make(file, () => Markers.Write(file, text));
        }

        foreach (var (was, places) in raised)
        {
            Notes.Add($"FusionModules {was} → {version}, the version of this tool, in {string.Join(", ", places)}");
        }
    }

    /// <summary>
    /// What besides FusionModules' own references reads a property: another package, a condition, the project's own version; null where nothing does.
    /// Raised with them, it would ask for a version of Marten that does not exist, or change the version the solution is released at.
    /// </summary>
    private string? OtherReader(string name, List<string> projects, Func<string, MsBuildText> read)
    {
        if (OwnVersions.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            return "it is the version of what the solution builds";
        }

        // The whole solution's files, and those above it: a property is read by a project of another folder, or an imported file.
        foreach (var file in MsBuildFiles.SelectMany(pattern => SourceTree.Files(root, pattern))
                     .Concat(projects.SelectMany(project => Above(project).Prepend(project))).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (read(file).OtherReader(name) is { } reader)
            {
                return $"{Shown(root, file)} reads it too, for {reader}";
            }
        }

        return null;
    }

    private static readonly string[] MsBuildFiles = ["*.csproj", "*.fsproj", "*.vbproj", "*.props", "*.targets"];

    /// <summary>The properties that are a project's own version, read by the SDK though no file spells it.</summary>
    private static readonly string[] OwnVersions = ["Version", "VersionPrefix", "PackageVersion", "AssemblyVersion", "FileVersion", "InformationalVersion"];

    /// <summary>Whether a package is one this step raises.</summary>
    private static bool IsOurs(string id) => Ids.Contains(id, StringComparer.OrdinalIgnoreCase);

    /// <summary>A project file's or props file's text, with what is read of it: its package items and what sets and reads a property. Comments hold none.</summary>
    private sealed class MsBuildText(string text)
    {
        private readonly Lazy<XDocument?> document = new(() => ProjectXml.Parse(text));

        private readonly XmlPlaces places = new(text);

        public string Text => text;

        /// <summary>The package items with each version they name, by one id each; an item of ours and of others' together is not ours to raise.</summary>
        public List<(string Id, XmlPlaces.Value? Version)> Items => items ??= document.Value is not { } project ? [] :
        [
            .. ProjectXml.Items(project, "PackageReference", "PackageVersion", "GlobalPackageReference")
                .SelectMany(item => (ProjectXml.Names(item, "Include", "Update") is var ids && ids.All(IsOurs) ? ids : [string.Join(';', ids)])
                    .SelectMany(id => ProjectXml.Metadata(item, "Version").Concat(ProjectXml.Metadata(item, "VersionOverride")).Select(places.ValueOf).DefaultIfEmpty().Select(version => (id, version)))),
        ];

        private List<(string Id, XmlPlaces.Value? Version)>? items;

        /// <summary>The values a property is set to here, one a condition.</summary>
        public List<XmlPlaces.Value> ValuesOf(string name) => [.. Setting(name).Select(places.ValueOf).OfType<XmlPlaces.Value>()];

        /// <summary>What reads a property here and is no version of FusionModules': a package's name, or the property itself; null where nothing does.</summary>
        public string? OtherReader(string name)
        {
            var reads = Regex.Matches(text, $@"\$\(\s*{Regex.Escape(name)}\b", RegexOptions.IgnoreCase);
            if (reads.Count == 0)
            {
                return null;
            }

            var own = Items.Where(item => IsOurs(item.Id)).Select(item => item.Version).OfType<XmlPlaces.Value>()
                .Select(version => (version.Index, version.End))
                // `<X Condition="'$(X)' == ''">`: its own default.
                .Concat(Setting(name).Select(set => (Index: places.StartOf(set), End: places.ValueOf(set)?.Index ?? places.StartOf(set))))
                .Concat(Comment().Matches(text).Select(comment => (comment.Index, End: comment.Index + comment.Length))).ToList();
            var read = reads.FirstOrDefault(match => !own.Exists(range => range.Index <= match.Index && match.Index < range.End));
            return read is null ? null
                : Items.Find(item => item.Version is { } version && version.Index <= read.Index && read.Index < version.End).Id ?? "another setting";
        }

        private IEnumerable<XElement> Setting(string name) => document.Value is { } project ? ProjectXml.Properties(project, name) : [];
    }

    /// <summary>A written version beside this tool's.</summary>
    private enum Order
    {
        Lower,
        Same,
        Newer,

        /// <summary>An expression MSBuild gives no version for: taken for a lower one, a newer version would be lowered.</summary>
        Unknown,
    }

    /// <summary>
    /// A written version beside this tool's; a higher one and one that cannot be known are a line. $(Base)-rc.1 is what MSBuild makes of
    /// it in each project that reads the file: higher in one of them, it is higher.
    /// </summary>
    private async Task<Order> OrderOfAsync(string file, string written, List<string> projects, string configuration, CancellationToken cancellationToken)
    {
        string[] values = [written.Trim()];
        if (Expression().IsMatch(written))
        {
            var readers = projects.Where(project => Above(project).Prepend(project).Contains(file, StringComparer.OrdinalIgnoreCase));
            values = [.. (await Task.WhenAll(readers.Select(project => ValueAsync(project, written.Trim(), configuration, cancellationToken)))).Distinct(StringComparer.OrdinalIgnoreCase)];
        }

        var orders = values.Select(value => (Value: value, Order: OrderOf(value))).ToList();
        if (orders.Find(value => value.Order == Order.Newer) is { Value: { } newer })
        {
            Say($"{Shown(root, file)}: FusionModules {(newer == written.Trim() ? newer : $"{written.Trim()}, {newer},")} is newer than this tool, {version}: dotnet tool update FusionModules.Tool");
            return Order.Newer;
        }

        if (orders.Exists(value => value.Order == Order.Unknown))
        {
            Say($"{Shown(root, file)}: the version of FusionModules is {written.Trim()}, which MSBuild gives no version for, and it stays: make it {version}, the version of this tool, if it is lower");
            return Order.Unknown;
        }

        return orders.Exists(value => value.Order == Order.Lower) ? Order.Lower : Order.Same;

        void Say(string line)
        {
            if (!Notes.Contains(line))
            {
                Notes.Add(line);
            }
        }
    }

    private Order OrderOf(string value)
    {
        var tool = NuGetVersion.Parse(version);
        // [1.2.3] is that version alone.
        if (NuGetVersion.TryParse(value.TrimStart('[').TrimEnd(']'), out var one))
        {
            return one.CompareTo(tool) switch { < 0 => Order.Lower, 0 => Order.Same, _ => Order.Newer };
        }

        // A range or 0.* is no one version: made one, but where all of it is higher.
        return value.Length == 0 || Expression().IsMatch(value) ? Order.Unknown
            : VersionRange.TryParse(value, out var range) && range.MinVersion?.CompareTo(tool) > 0 ? Order.Newer : Order.Lower;
    }

    /// <summary>A version with the properties it reads as MSBuild has them in a project; what is left of an expression (a function, an item's metadata) stays in it, and empty is no version.</summary>
    private static async Task<string> ValueAsync(string project, string written, string configuration, CancellationToken cancellationToken)
    {
        var names = Reads().Matches(written).Select(read => read.Groups["name"].Value).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (names.Count == 0 || await PropertiesAsync(project, names, configuration, cancellationToken) is not { } properties)
        {
            return written;
        }

        return Reads().Replace(written, read => properties[read.Groups["name"].Value]).Trim();
    }

    /// <summary>What MSBuild makes of properties in a project; null where it cannot read it.</summary>
    private static async Task<Dictionary<string, string>?> PropertiesAsync(string project, List<string> names, string configuration, CancellationToken cancellationToken)
    {
        await Evaluations.WaitAsync(cancellationToken);
        try
        {
            // Of one property MSBuild prints the bare value, of two and more JSON.
            var result = await MsBuild.RunAsync(
                ["msbuild", project, "-nologo", $"-p:Configuration={configuration}", "-getProperty:MSBuildProjectName", .. names.Select(name => $"-getProperty:{name}")],
                Path.GetDirectoryName(project)!, TimeSpan.FromMinutes(3), cancellationToken);
            if (!result.Succeeded || MsBuild.JsonOf(result.StandardOutput) is not { } json)
            {
                return null;
            }

            using var document = JsonDocument.Parse(json);
            return document.RootElement.GetProperty("Properties").EnumerateObject().ToDictionary(property => property.Name, property => property.Value.GetString() ?? string.Empty, StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            Evaluations.Release();
        }
    }

    private void Note(SortedDictionary<string, SortedSet<string>> raised, string written, string file) =>
        (raised.TryGetValue(written.Trim(), out var files) ? files : raised[written.Trim()] = new SortedSet<string>(StringComparer.Ordinal)).Add(Shown(root, file));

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

    private static bool Names(string project, string id) => new MsBuildText(File.ReadAllText(project)).Items.Exists(item => string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));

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

    [GeneratedRegex(@"^\s*\$\((?<name>\w+)\)\s*$")]
    private static partial Regex Property();

    [GeneratedRegex(@"\$\(\s*(?<name>\w+)\s*\)")]
    private static partial Regex Reads();

    [GeneratedRegex(@"[$%@]\(")]
    private static partial Regex Expression();

    [GeneratedRegex("<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex Comment();

    [GeneratedRegex(@"(Sdk|<Sdk\s+Name)\s*=\s*[""']Microsoft\.NET\.Sdk\.(Web|Worker)\b", RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture)]
    private static partial Regex ServiceSdk();

    [GeneratedRegex(@"<TargetFrameworks?>(?<value>[^<]+)<", RegexOptions.ExplicitCapture)]
    private static partial Regex Framework();

    [GeneratedRegex(@"NU110[123]:[^\r\n]*FusionModules[^\r\n]*")]
    private static partial Regex NotFound();
}
