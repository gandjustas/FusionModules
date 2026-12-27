using System.Text.Json;
using System.Text.RegularExpressions;

namespace FusionModules.Tool;

/// <summary>
/// Part of <see cref="Joiner"/>: what join builds of the solution — the services (the projects that
/// reference FusionModules), the host, every project that references one of them (tests, an AppHost),
/// and what those reference. The rest is not built, and a line says so: eShop's MAUI ClientApp failed
/// in the copy's build, which join does not touch. A project that references the services and does
/// not build as it is (ms-sample's ContractTests, an AppHost of a deprecated workload) is left as it
/// is, not built and not edited, a line with its first error.
/// </summary>
internal sealed partial class Joiner
{
    /// <summary>The projects join builds, relative to the solution's directory; null for every project of the solution.</summary>
    private HashSet<string>? scope;

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>Every project of the solution, relative to its directory.</summary>
    private List<string> solutionProjects = [];

    /// <summary>The services and the host, relative to the solution's directory: what must build.</summary>
    private readonly HashSet<string> core = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The projects that reference the services and did not build as they were: neither built nor edited.</summary>
    private readonly HashSet<string> unbuilt = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The solution's projects that reference each project by a ProjectReference of their file, keys both.</summary>
    private readonly Dictionary<string, HashSet<string>> referencedBy = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What a build left unbuilt and built again (by a reference join does not read): the place and the fact; null while none.</summary>
    private (string Project, string Message)? builtAgain;

    /// <summary>Whether a project file's text is an Aspire AppHost's: the SDK, its package, or the deprecated workload's flag.</summary>
    internal static bool IsAppHost(string projectText) =>
        Regex.IsMatch(projectText, @"Aspire\.AppHost\.Sdk|[""']Aspire\.Hosting\.AppHost[""']|<IsAspireHost>\s*true", RegexOptions.IgnoreCase);

    /// <summary>A project join leaves as it is because it did not build before join: by its path, relative to the solution's directory.</summary>
    private bool Unbuilt(string relative) => unbuilt.Contains(Path.GetRelativePath(root, Path.GetFullPath(Path.Combine(root, relative))).Replace('\\', '/'));

    /// <summary>The scope, from the solution's project files: the host's project in it whether it is there yet or join makes it.</summary>
    private async Task ScopeAsync(string solution, string hostPath, CancellationToken cancellationToken)
    {
        var projects = await SolutionReader.ProjectsAsync(solution, cancellationToken);
        solutionProjects = [.. projects.Select(Key).Append(Key(Path.GetFullPath(hostPath))).Distinct(StringComparer.OrdinalIgnoreCase)];
        var references = projects.Zip(ProjectReferences.Direct(projects)).ToDictionary(pair => pair.First, pair => pair.Second, StringComparer.OrdinalIgnoreCase);
        referencedBy.Clear();
        foreach (var (project, referenced) in references)
        {
            foreach (var target in referenced.Select(Key))
            {
                (referencedBy.TryGetValue(target, out var list) ? list : referencedBy[target] = new HashSet<string>(StringComparer.OrdinalIgnoreCase)).Add(Key(project));
            }
        }

        MsBuildProjects.ReadEvery(projects);

        // FusionModules from a Directory.Build.props is every project's below it: those that can be services are.
        bool IsService(string project) => ProjectReferences.NamesFusionModules(project) ||
            (ProjectReferences.HasFusionModules(project) && (ProcessFacts.HasModule(project) || FusionPackages.HasServiceSdk(project)));
        var services = projects.Where(project => IsService(project) || string.Equals(project, Path.GetFullPath(hostPath), StringComparison.OrdinalIgnoreCase))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        core.UnionWith(services.Select(Key));
        core.Add(Key(Path.GetFullPath(hostPath)));

        // Up: what references them; then down: what those reference, which their build builds anyway.
        // An AppHost too, which join edits where it runs the services: eShop's names them by path, no
        // reference — "not built … join does not touch it" was said of the file join had just edited.
        var taken = new HashSet<string>(services.Concat(projects.Where(project => Files.Exists(project) &&
            IsAppHost(Files.ReadAllText(project)))), StringComparer.OrdinalIgnoreCase);
        for (var grew = true; grew;)
        {
            grew = false;
            foreach (var project in projects.Where(project => !taken.Contains(project) && references[project].Any(taken.Contains)))
            {
                grew |= taken.Add(project);
            }
        }

        foreach (var project in taken.ToList())
        {
            Below(project);
        }

        void Below(string project)
        {
            foreach (var referenced in references.GetValueOrDefault(project) ?? ProjectReferences.Direct(project))
            {
                if (taken.Add(referenced))
                {
                    Below(referenced);
                }
            }
        }

        if (services.Count == 0 || projects.All(taken.Contains))
        {
            return;
        }

        scope = new HashSet<string>(projects.Where(taken.Contains).Select(Key), StringComparer.OrdinalIgnoreCase) { Key(Path.GetFullPath(hostPath)) };
        foreach (var project in projects.Where(project => !taken.Contains(project)))
        {
            report.Steps.Add($"{Relative(project)}: not built — it references none of the services, and join does not touch it");
        }
    }

    /// <summary>A project's path as the scope keeps it: relative to the solution's directory, '/'-separated.</summary>
    private string Key(string project) => Path.GetRelativePath(root, project).Replace('\\', '/');

    /// <summary>
    /// Whether join's build of a solution, here or in a copy, built a project, given by its full path: one the solution's Debug
    /// configuration builds, in the scope and not left unbuilt. Of another configuration, none is said to be.
    /// </summary>
    private Func<string, bool> BuiltHere(string solution)
    {
        if (!string.Equals(options.Inventory.Configuration, "Debug", StringComparison.OrdinalIgnoreCase))
        {
            return _ => false;
        }

        var directory = Path.GetDirectoryName(solution)!;
        var built = Listed(solution).ToHashSet(StringComparer.OrdinalIgnoreCase);
        built.ExceptWith(SolutionFile.NotBuiltInDebug(solution).Select(entry => Path.GetRelativePath(directory, entry.Project).Replace('\\', '/')));
        return project => built.Contains(Path.GetRelativePath(directory, project).Replace('\\', '/'));
    }

    /// <summary>The projects of the scope, less the unbuilt, that a solution file lists: the host is in it once join added it.</summary>
    private List<string> Listed(string solution)
    {
        if (SolutionReader.FilteredSolution(solution) is not null)
        {
            var directory = Path.GetDirectoryName(solution)!;
            var filtered = SolutionReader.FilterProjects(solution).Select(project => Path.GetRelativePath(directory, project).Replace('\\', '/')).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return [.. (scope ?? (IEnumerable<string>)solutionProjects).Where(project => !unbuilt.Contains(project) && filtered.Contains(project)).Order(StringComparer.Ordinal)];
        }

        var listed = File.ReadAllText(solution);
        return [.. (scope ?? (IEnumerable<string>)solutionProjects)
            .Where(project => !unbuilt.Contains(project) &&
                              (listed.Contains(project, StringComparison.OrdinalIgnoreCase) || listed.Contains(project.Replace('/', '\\'), StringComparison.OrdinalIgnoreCase)))
            .Order(StringComparer.Ordinal)];
    }

    /// <summary>
    /// The solution as join builds it: a solution filter of the scope's projects less the unbuilt, in
    /// the workspace, for the solution here or in a copy; the solution itself when the scope is all of it.
    /// </summary>
    private string Scoped(string solution, Workspace workspace)
    {
        if (scope is null && unbuilt.Count == 0)
        {
            return solution;
        }

        // Only what the solution file lists: a filter naming another project fails the build.
        // Of a filter, its solution: MSBuild takes no filter of a filter, and reads the projects from the solution's folder.
        var whole = SolutionReader.FilteredSolution(solution) ?? solution;
        var projects = Listed(solution).Select(project => Path.GetRelativePath(Path.GetDirectoryName(whole)!, Path.Combine(Path.GetDirectoryName(solution)!, project)).Replace('\\', '/')).ToList();
        var filter = Path.Combine(workspace.Directory, "join", $"scope-{Guid.NewGuid():N}.slnf");
        Directory.CreateDirectory(Path.GetDirectoryName(filter)!);
        File.WriteAllText(filter, JsonSerializer.Serialize(new { solution = new { path = whole, projects } }, Indented));
        return filter;
    }

    /// <summary>
    /// Each module, and the host, that a configuration of the solution file does not build — a problem
    /// at the line that leaves it out; false when there is one.
    /// </summary>
    private bool BuiltBySolution(string solution, IEnumerable<(HostInfo Host, ProjectInfo Project)> modules, string hostPath)
    {
        var held = true;
        foreach (var (project, line, configuration) in SolutionFile.NotBuiltInDebug(solution))
        {
            var full = Path.GetFullPath(project);
            var module = modules.FirstOrDefault(candidate => string.Equals(Path.GetFullPath(Path.Combine(root, candidate.Project.Path)), full, StringComparison.OrdinalIgnoreCase));
            var isHost = string.Equals(full, Path.GetFullPath(hostPath), StringComparison.OrdinalIgnoreCase);
            if (module.Project is null && !isHost)
            {
                continue;
            }

            held = false;
            var name = isHost ? "the host" : $"{module.Host.Service}'s project";
            Problem("input", Relative(SolutionReader.FilteredSolution(solution) ?? solution), $"{name} {Relative(full)} is not built in the solution's configuration {configuration}: a build of the solution leaves it out, and the host runs without {(isHost ? "its modules" : "the module")}", "not-built", line,
                doing: $"Make the solution build {Path.GetFileName(full)} in {configuration}; then run join again.");
        }

        return held;
    }

    /// <summary>
    /// The step-1 build failed: when every project that failed references the services without being
    /// one (a test, an AppHost), each is left as it is — a line with its first error — with what
    /// references it, and the rest is built again. False when a service or the host failed, or needs
    /// what failed; or nothing new is to leave — a project left out failed again (<see cref="builtAgain"/>).
    /// Each true leaves one project more of the solution's, so the builds again are as many as its projects at most.
    /// </summary>
    private bool LeaveUnbuilt(IReadOnlyList<string> errors)
    {
        var failing = errors.Select(HostBuilder.ErrorProject).OfType<string>().Select(project => Key(Path.GetFullPath(project))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (failing.Count == 0 || errors.Any(error => HostBuilder.ErrorProject(error) is null) || failing.Any(core.Contains) || failing.Any(ProcessFacts.IsOutside))
        {
            return false;
        }

        // What references a project that failed builds it too, whether the filter names it or not: eShop's
        // eShop.ServiceDefaults, which every service references, failed (AV0015) — left out of the filter, the
        // services built it again, and join built 1,861 times in four hours, never returning (c10).
        var leaving = new HashSet<string>(failing, StringComparer.OrdinalIgnoreCase);
        for (var queue = new Queue<string>(failing); queue.Count > 0;)
        {
            foreach (var dependent in referencedBy.GetValueOrDefault(queue.Dequeue()) ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase))
            {
                if (leaving.Add(dependent))
                {
                    queue.Enqueue(dependent);
                }
            }
        }

        if (leaving.Any(core.Contains))
        {
            return false;
        }

        var again = failing.Where(unbuilt.Contains).ToList();
        if (again.Count > 0)
        {
            // Left out, and built again: something that stays in the build references it in a way join does not read
            // (a Directory.Build.props, a property in the path). Building again would fail as it did.
            var first = errors.First(error => HostBuilder.ErrorProject(error) is { } named && string.Equals(Key(Path.GetFullPath(named)), again[0], StringComparison.OrdinalIgnoreCase));
            builtAgain = (again[0], $"{Path.GetFileName(again[0])}: join left it out of the build after it failed, and the build built it again and failed as before ({ErrorText(first)}) — " +
                         "a project join builds references it by what join does not read (a Directory.Build.props, a property in the path); it is not left as it is");
            return false;
        }

        foreach (var project in leaving.Where(unbuilt.Add).Order(StringComparer.Ordinal))
        {
            var cause = failing.Contains(project, StringComparer.OrdinalIgnoreCase) ? project : failing.First(failed => Needs(project, failed));
            var first = errors.First(error => HostBuilder.ErrorProject(error) is { } named && string.Equals(Key(Path.GetFullPath(named)), cause, StringComparison.OrdinalIgnoreCase));
            report.Notes.Add(cause == project
                ? $"{project}: not built and not edited — it does not build as it is ({ErrorText(first)}); join leaves it as it is, and it does not run against the host until it builds"
                : $"{project}: not built and not edited — it references {cause}, which does not build as it is ({ErrorText(first)}); join leaves both as they are");
        }

        return true;
    }

    /// <summary>Whether a project references another, itself or through others, by the project files' ProjectReferences.</summary>
    private bool Needs(string project, string referenced)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var queue = new Queue<string>([referenced]); queue.Count > 0;)
        {
            foreach (var dependent in referencedBy.GetValueOrDefault(queue.Dequeue()) ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase))
            {
                if (string.Equals(dependent, project, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                if (seen.Add(dependent))
                {
                    queue.Enqueue(dependent);
                }
            }
        }

        return false;
    }

    /// <summary>An error line's code and message, without its file and project.</summary>
    private static string ErrorText(string line) =>
        Regex.Match(line, @"error\s+(?<rest>[A-Za-z]+\d+\s*:.*?)(?:\s+\[[^\]]+\])?$") is { Success: true } match ? match.Groups["rest"].Value.Trim() : line;
}
