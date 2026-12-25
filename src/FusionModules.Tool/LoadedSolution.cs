using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.MSBuild;

namespace FusionModules.Tool;

/// <summary>
/// The solution (or the project) as MSBuild loads it with the build's own properties, opened once for a run, when it is
/// first needed: convert's inventory before instruments the programs from it, and convert converts it. A load is half a
/// minute on eShop.
/// </summary>
internal sealed class LoadedSolution(string path, Workspace workspace) : IDisposable
{
    private readonly SemaphoreSlim gate = new(1);
    private Solution? solution;
    private Solution? asOnDisk;

    /// <summary>The programs read with their local functions' statements in place of the calls, and those functions.</summary>
    public Dictionary<DocumentId, List<string>> Unfolded { get; private set; } = [];

    /// <summary>The workspace it is loaded in: of no project before <see cref="OpenAsync"/>.</summary>
    public MSBuildWorkspace Loaded { get; } = Create(workspace);

    public async Task<Solution> OpenAsync(CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (solution is null)
            {
                // The builds are behind, and what they regenerate among the sources is on the disk: only a change from here on is someone else's.
                Files.Overlay?.ReadFromNow();
                asOnDisk = path.EndsWith("proj", StringComparison.OrdinalIgnoreCase)
                    ? (await Loaded.OpenProjectAsync(path, cancellationToken: cancellationToken)).Solution
                    : await Loaded.OpenSolutionAsync(path, cancellationToken: cancellationToken);
                (solution, Unfolded) = await LocalFunctions.UnfoldAsync(asOnDisk, cancellationToken);
            }

            return solution;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>The solution with this project's programs as they are on disk: what the project's conversion is written over.</summary>
    public async Task<Solution> AsOnDiskAsync(Solution original, ProjectId project, CancellationToken cancellationToken)
    {
        foreach (var id in Unfolded.Keys.Where(id => id.ProjectId == project))
        {
            original = original.WithDocumentText(id, await asOnDisk!.GetDocument(id)!.GetTextAsync(cancellationToken));
        }

        return original;
    }

    public void Dispose()
    {
        Loaded.Dispose();
        gate.Dispose();
    }

    /// <summary>
    /// NuGet's audit of a package (NU1901–NU1904), its word on a reference it would not prune (NU1510), Aspire's on its CLI:
    /// warnings of the restore, which MSBuildWorkspace reports as a project that failed to load ("Msbuild failed when
    /// processing the file …"), and nothing failed.
    /// </summary>
    internal static bool IsAudit(string message) =>
        (message.Contains(" has a known ", StringComparison.Ordinal) && message.Contains(" severity vulnerability", StringComparison.Ordinal)) ||
        message.Contains(" will not be pruned", StringComparison.Ordinal) || message.Contains("AspireUseCliBundle", StringComparison.Ordinal);

    /// <summary>A workspace of the build's properties: its intermediate files, generated ones included, are what a project is compiled from.</summary>
    internal static MSBuildWorkspace Create(Workspace workspace) => MSBuildWorkspace.Create(workspace.GlobalProperties
        .Select(property => property.Split('=', 2)).ToDictionary(pair => pair[0], pair => pair[1], StringComparer.OrdinalIgnoreCase));
}
