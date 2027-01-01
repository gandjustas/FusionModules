using FusionModules.Tool.Evaluator;

namespace FusionModules.Tool;

/// <summary>
/// What a project references, as MSBuild evaluates it with the files a run holds in memory: conditions, imports, patterns, an Exclude and a
/// Remove are MSBuild's to read. One reader for every step that asks.
/// </summary>
internal static class ProjectReferences
{
    /// <summary>The projects a project's own file references, in one build or in all, as full paths; none for a file that is not there or is not XML.</summary>
    public static List<string> Own(string projectFile) => Paths(projectFile, OwnReferences(projectFile).Select(item => item.Path!));

    /// <summary>
    /// The projects a project's own file references whatever the build: in every configuration, for every framework, and on no property that
    /// the environment or the command line may set.
    /// </summary>
    public static List<string> Always(string projectFile)
    {
        var builds = Builds(MsBuildProjects.ReadEvery(projectFile), projectFile);
        return Paths(projectFile, OwnReferences(projectFile).Select(item => item.Path!)
            .Where(path => builds.TrueForAll(build => build.Items.Exists(item => item.Active && item.Settled && IsOwnReference(item, projectFile) && Same(item.Path!, path)))));
    }

    /// <summary>The names a project's own file references another by, on a condition or not: its Aliases; null for none.</summary>
    public static string? AliasesOf(string projectFile, string referenced) =>
        OwnReferences(projectFile).FirstOrDefault(item => Same(item.Path!, Path.GetFullPath(referenced)))?.Metadata.GetValueOrDefault("Aliases");

    /// <summary>
    /// The projects a project references in the run's configuration: its own file's first, then those the files it imports add — a
    /// Directory.Build.props may give each service a shared project on a property the service sets. Unseen, the services' calls into it were not
    /// one call, and stood twice in the host's program.
    /// </summary>
    public static List<string> Direct(string projectFile) => Direct(MsBuildProjects.Read(projectFile), projectFile);

    /// <summary>The same of several projects, read together.</summary>
    public static List<List<string>> Direct(IReadOnlyList<string> projectFiles) => [.. MsBuildProjects.Read(projectFiles).Zip(projectFiles, Direct)];

    private static List<string> Direct(Evaluated project, string projectFile)
    {
        var references = Builds(project, projectFile).SelectMany(build => build.Items).Where(item => item.Active && item.Type == "ProjectReference").ToList();
        return Paths(projectFile, references.OrderBy(item => Same(item.File, Path.GetFullPath(projectFile)) ? 0 : 1).Select(item => item.Path!));
    }

    /// <summary>The directories a project's code reaches: its own and its project references', transitively.</summary>
    public static List<string> Reach(string projectFile) => Reach(projectFile, []);

    /// <summary>As <see cref="Reach(string)"/>, without these projects and what only they reach.</summary>
    public static List<string> Reach(string projectFile, IEnumerable<string> without)
    {
        var reached = new List<string>();
        var visited = without.Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<string> next = [Path.GetFullPath(projectFile)];
        while (next.Where(project => visited.Add(project) && Files.Exists(project)).ToList() is { Count: > 0 } level)
        {
            reached.AddRange(level.Select(project => Path.GetDirectoryName(project)!));
            next = [.. Direct(level).SelectMany(references => references)];
        }

        return reached;
    }

    /// <summary>
    /// Whether a project has FusionModules by any way — the package, or the one for EF Core which brings it, its project, its
    /// assembly —, from its own file or one it imports, in the run's configuration.
    /// </summary>
    public static bool HasFusionModules(string projectFile) =>
        Builds(MsBuildProjects.Read(projectFile), projectFile).Exists(build => build.Items.Exists(item => item.Active && IsFusionModules(item.Type, item.Include)));

    /// <summary>Whether a project has a library of this name in the run's configuration: the package, the project or the assembly.</summary>
    public static bool Has(string projectFile, string name) =>
        Builds(MsBuildProjects.Read(projectFile), projectFile).Exists(build => build.Items.Exists(item => item.Active && item.Type != "PackageVersion" && NameOf(item.Type, item.Include).Equals(name, StringComparison.OrdinalIgnoreCase)));

    private static string NameOf(string type, string include) => type == "ProjectReference" ? Path.GetFileNameWithoutExtension(include.Replace('\\', '/')) : include.Split(',')[0].Trim();

    /// <summary>Whether a project's own file names FusionModules in some build.</summary>
    public static bool NamesFusionModules(string projectFile) =>
        Builds(MsBuildProjects.ReadEvery(projectFile), projectFile).Exists(build => build.Items.Exists(item => Same(item.File, Path.GetFullPath(projectFile)) && IsFusionModules(item.Type, item.Include)));

    /// <summary>Whether an item is FusionModules or its package for EF Core, which brings it: the package, the project or the assembly.</summary>
    public static bool IsFusionModules(string type, string include) =>
        type is "PackageReference" or "GlobalPackageReference" or "Reference" or "ProjectReference" &&
        NameOf(type, include) is var name &&
        (name.Equals("FusionModules", StringComparison.OrdinalIgnoreCase) || name.Equals("FusionModules.EntityFrameworkCore", StringComparison.OrdinalIgnoreCase));

    /// <summary>The pattern a project's own file references another by — `..\BuildingBlocks\src\**\*.csproj` —; null where it names it.</summary>
    public static string? PatternOf(string projectFile, string referenced) =>
        OwnReferences(projectFile).Where(item => Same(item.Path!, Path.GetFullPath(referenced)))
            .SelectMany(item => item.Written.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).FirstOrDefault(name => name.IndexOfAny(Wildcards) >= 0);

    private static readonly char[] Wildcards = ['*', '?'];

    private static List<EvaluatedItem> OwnReferences(string projectFile) =>
        [.. Builds(MsBuildProjects.ReadEvery(projectFile), projectFile).SelectMany(build => build.Items).Where(item => IsOwnReference(item, projectFile))];

    private static bool IsOwnReference(EvaluatedItem item, string projectFile) => item.Type == "ProjectReference" && Same(item.File, Path.GetFullPath(projectFile));

    private static bool Same(string path, string other) => path.Equals(other, StringComparison.OrdinalIgnoreCase);

    /// <summary>Each once, and not the project itself: a pattern that covers it gives no reference to it, MSBuild would refuse one.</summary>
    private static List<string> Paths(string projectFile, IEnumerable<string> paths) =>
        [.. paths.Where(path => !Same(path, Path.GetFullPath(projectFile))).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>
    /// The builds of a project; of one MSBuild cannot evaluate, what its file spells out, none of it settled: the
    /// build of such a project says what is wrong with it.
    /// </summary>
    private static List<EvaluatedBuild> Builds(Evaluated project, string projectFile)
    {
        if (project.Error is null)
        {
            return project.Builds;
        }

        if (!Files.Exists(projectFile) || ProjectXml.Parse(Files.ReadAllText(projectFile)) is not { } document)
        {
            return [];
        }

        var full = Path.GetFullPath(projectFile);
        return
        [
            new EvaluatedBuild
            {
                Items =
                [
                    .. ProjectXml.Items(document, "ProjectReference", "PackageReference", "Reference")
                        .SelectMany(item => ProjectXml.Names(item, "Include").Where(name => !name.Contains("$(", StringComparison.Ordinal) && !name.Contains("@(", StringComparison.Ordinal) && name.IndexOfAny(Wildcards) < 0)
                            .Select(name => new EvaluatedItem
                            {
                                Type = item.Name.LocalName,
                                Include = name,
                                Written = name,
                                Path = item.Name.LocalName == "ProjectReference" ? Path.GetFullPath(name.Replace('\\', '/'), Path.GetDirectoryName(full)!) : null,
                                File = full,
                                Active = true,
                            })),
                ],
            },
        ];
    }
}
