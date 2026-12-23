using System.Globalization;
using System.Text.RegularExpressions;

namespace FusionModules.Tool;

/// <summary>
/// FusionModules' packages of a solution at this tool's version, before convert and join read it: what they write needs
/// that version — a solution of FusionModules 0.5 got a <c>ConfigureRouting</c> no package of it has, CS0115 of join's own
/// code (0.16's trial solutions). MSBuild loads the projects from disk, so the edit is on disk while the run works;
/// <see cref="Undo"/> puts every file back, byte for byte, when the run writes nothing.
/// </summary>
internal sealed partial class FusionPackages
{
    /// <summary>The packages a solution references; released together, at one version.</summary>
    private static readonly string[] Ids = ["FusionModules", "FusionModules.EntityFrameworkCore", "FusionModules.Testing"];

    private readonly Dictionary<string, byte[]> originals = new(StringComparer.OrdinalIgnoreCase);

    private readonly string root;

    private readonly string version;

    private FusionPackages(string root, string version) => (this.root, this.version) = (root, version);

    /// <summary>The files changed, full paths.</summary>
    public IReadOnlyCollection<string> Changed => originals.Keys;

    /// <summary>What was changed and what was left, each a line.</summary>
    public List<string> Notes { get; } = [];

    /// <summary>
    /// Every version of the packages the solution's projects name, lower than <paramref name="version"/> or not one version (a
    /// range, 0.*), made <paramref name="version"/>: in the project, in Directory.Packages.props, or in the property it reads.
    /// A higher one stays, a line. With no service that references FusionModules, each web program and worker gets the
    /// reference; where one does, the rest are left out on purpose. <paramref name="leave"/>: the host, which join gives its own.
    /// </summary>
    public static async Task<FusionPackages> BringAsync(string root, IReadOnlyList<string> projects, string? leave, string version, Func<string, CancellationToken, Task<string>> restore, Action<string> log, CancellationToken cancellationToken)
    {
        var packages = new FusionPackages(Path.GetFullPath(root), version);
        if (Parse(version) is not { } parsed || parsed.Numbers.All(number => number == 0))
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
            packages.Add(there, leave);
            foreach (var note in packages.Notes)
            {
                log(note);
            }

            // One project says whether the version can be had: restored alone, in seconds, before the solution is built.
            if (packages.originals.Count > 0 && there.FirstOrDefault(Names) is { } first)
            {
                var output = await restore(first, cancellationToken);
                if (NotFound().Match(output) is { Success: true } error)
                {
                    throw new InventoryInputException(
                        $"the solution's package sources have no FusionModules {version}, the version of this tool, which what it writes needs ({error.Value.Trim()}). " +
                        $"Add a source that has it (nuget.org) to nuget.config, or run the tool of the version the solution uses: dotnet tool update FusionModules.Tool --version <version>",
                        Shown(packages.root, first));
                }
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
        }
    }

    /// <summary>`dotnet restore` of a project, what it printed.</summary>
    public static async Task<string> RestoreAsync(string project, CancellationToken cancellationToken) =>
        (await ProcessRunner.RunAsync("dotnet", ["restore", project, "-nologo"], Path.GetDirectoryName(project)!, TimeSpan.FromMinutes(10), cancellationToken: cancellationToken)).Output;

    /// <summary>Every file as it was before the run.</summary>
    public void Undo()
    {
        foreach (var (file, bytes) in originals)
        {
            File.WriteAllBytes(file, bytes);
        }

        originals.Clear();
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
        var order = Parse(written.Trim()) is { } was ? Compare(was, Parse(version)!) : -1;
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

        Keep(file);
        Markers.Write(file, text);
    }

    private void Keep(string file)
    {
        if (!originals.ContainsKey(file))
        {
            originals[file] = File.ReadAllBytes(file);
        }
    }

    private void Add(List<string> projects, string? leave)
    {
        if (projects.Any(project => References(project) && !(leave is not null && string.Equals(Path.GetFullPath(leave), project, StringComparison.OrdinalIgnoreCase))))
        {
            return;
        }

        var added = new List<string>();
        foreach (var project in projects.Where(project => !(leave is not null && string.Equals(Path.GetFullPath(leave), project, StringComparison.OrdinalIgnoreCase)) && IsService(project)))
        {
            var central = CentralPackages.For(Path.GetDirectoryName(project)!);
            Keep(project);
            var edit = ProjectFile.Load(project);
            edit.AddItem("PackageReference", "FusionModules", central.On ? [] : [("Version", version)]);
            edit.Save();
            if (central is { On: true, File: { } props } && !central.Versions.ContainsKey("FusionModules"))
            {
                Keep(props);
                var versions = ProjectFile.Load(props);
                versions.AddItem("PackageVersion", "FusionModules", ("Version", version));
                versions.Save();
            }

            added.Add(Shown(root, project));
        }

        if (added.Count > 0)
        {
            Notes.Add($"no project referenced FusionModules: {version} added to {string.Join(", ", added)} — a service to be left out has its reference removed, and the next run adds none");
        }
    }

    /// <summary>A web program or a worker FusionModules runs on; no library, test, AppHost, or host of modules.</summary>
    private static bool IsService(string project)
    {
        var text = File.ReadAllText(project);
        if (!ServiceSdk().IsMatch(text) || NoService().IsMatch(text) || Joiner.IsAppHost(text))
        {
            return false;
        }

        var frameworks = Above(project).Prepend(project).Select(file => Framework().Match(File.ReadAllText(file))).FirstOrDefault(match => match.Success)?.Groups["value"].Value;
        if (frameworks is not null && !frameworks.Contains("$(", StringComparison.Ordinal) && !Frameworks.CanBeModule(frameworks.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)))
        {
            return false;
        }

        var program = Path.Combine(Path.GetDirectoryName(project)!, "Program.cs");
        return File.Exists(program) && !File.ReadAllText(program).Contains("UseModuleRouting", StringComparison.Ordinal);
    }

    /// <summary>Whether a project has FusionModules by any way: a package, a project, an assembly; its own file or one above it.</summary>
    private static bool References(string project) => Above(project).Prepend(project).Any(file => AnyReference().IsMatch(File.ReadAllText(file)));

    /// <summary>Whether a project's own file names one of the packages.</summary>
    private static bool Names(string project) => Item().Matches(File.ReadAllText(project)).Any(item => Ids.Contains(item.Groups["id"].Value, StringComparer.OrdinalIgnoreCase));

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

    /// <summary>A version as NuGet orders it: the numbers, then the labels of a pre-release.</summary>
    internal sealed record Parsed(int[] Numbers, string[] Labels);

    internal static Parsed? Parse(string text) =>
        Exact().Match(text) is { Success: true } match
            ? new Parsed(
                [.. match.Groups["numbers"].Value.Split('.').Select(number => int.Parse(number, CultureInfo.InvariantCulture)).Concat([0, 0, 0]).Take(4)],
                match.Groups["labels"].Success ? match.Groups["labels"].Value.Split('.') : [])
            : null;

    internal static int Compare(Parsed left, Parsed right)
    {
        for (var i = 0; i < 4; i++)
        {
            if (left.Numbers[i] != right.Numbers[i])
            {
                return left.Numbers[i].CompareTo(right.Numbers[i]);
            }
        }

        // A release is above its pre-releases; labels by number where both are, else by text; the longer list is above.
        if (left.Labels.Length == 0 || right.Labels.Length == 0)
        {
            return right.Labels.Length.CompareTo(left.Labels.Length);
        }

        foreach (var (one, other) in left.Labels.Zip(right.Labels))
        {
            var numbers = (int.TryParse(one, NumberStyles.None, CultureInfo.InvariantCulture, out var a), int.TryParse(other, NumberStyles.None, CultureInfo.InvariantCulture, out var b));
            var order = numbers switch
            {
                (true, true) => a.CompareTo(b),
                (true, false) => -1,
                (false, true) => 1,
                _ => string.Compare(one, other, StringComparison.OrdinalIgnoreCase),
            };
            if (order != 0)
            {
                return order;
            }
        }

        return left.Labels.Length.CompareTo(right.Labels.Length);
    }

    [GeneratedRegex(@"^\[?(?<numbers>\d{1,9}(\.\d{1,9}){0,3})(-(?<labels>[0-9A-Za-z.-]+))?(\+[0-9A-Za-z.-]+)?\]?$", RegexOptions.ExplicitCapture)]
    private static partial Regex Exact();

    /// <summary>A package item with the version it names, an attribute or an element: Version, VersionOverride.</summary>
    [GeneratedRegex("""<(PackageReference|PackageVersion|GlobalPackageReference)\b(?=[^>]*?\b(Include|Update)\s*=\s*"(?<id>[^"]+)")(?=[^>]*?\bVersion(Override)?\s*=\s*"(?<version>[^"]*)"|[^>]*[^/>]>\s*<Version(Override)?>(?<version>[^<]*)<|)""", RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture)]
    private static partial Regex Item();

    [GeneratedRegex(@"^\s*\$\((?<name>\w+)\)\s*$")]
    private static partial Regex Property();

    [GeneratedRegex("<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex Comment();

    [GeneratedRegex("""<(PackageReference|GlobalPackageReference|Reference)\s[^>]*Include\s*=\s*"FusionModules["',]|<ProjectReference\s[^>]*Include\s*=\s*"([^"]*[\\/])?FusionModules\.csproj""", RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture)]
    private static partial Regex AnyReference();

    [GeneratedRegex(@"Sdk\s*=\s*""Microsoft\.NET\.Sdk\.(Web|Worker)\b", RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture)]
    private static partial Regex ServiceSdk();

    [GeneratedRegex(@"<OutputType>\s*Library|<IsTestProject>\s*true|""(Microsoft\.NET\.Test\.Sdk|TUnit|xunit(\.v3)?|NUnit|MSTest(\.TestFramework)?)""", RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture)]
    private static partial Regex NoService();

    [GeneratedRegex(@"<TargetFrameworks?>(?<value>[^<]+)<", RegexOptions.ExplicitCapture)]
    private static partial Regex Framework();

    [GeneratedRegex(@"NU110[123]:[^\r\n]*FusionModules[^\r\n]*")]
    private static partial Regex NotFound();
}
