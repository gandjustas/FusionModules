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

    /// <summary>The workspace it is loaded in: of no project before <see cref="OpenAsync"/>.</summary>
    public MSBuildWorkspace Loaded { get; } = Create(workspace);

    public async Task<Solution> OpenAsync(CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            return solution ??= path.EndsWith("proj", StringComparison.OrdinalIgnoreCase)
                ? (await Loaded.OpenProjectAsync(path, cancellationToken: cancellationToken)).Solution
                : await Loaded.OpenSolutionAsync(path, cancellationToken: cancellationToken);
        }
        finally
        {
            gate.Release();
        }
    }

    public void Dispose()
    {
        Loaded.Dispose();
        gate.Dispose();
    }

    /// <summary>A workspace of the build's properties: its intermediate files, generated ones included, are what a project is compiled from.</summary>
    /// <summary>
    /// NuGet's audit of a package (NU1901–NU1904), a warning of the restore: MSBuildWorkspace reports it as a project that
    /// failed to load ("Msbuild failed when processing the file …"), and nothing failed.
    /// </summary>
    internal static bool IsAudit(string message) =>
        message.Contains(" has a known ", StringComparison.Ordinal) && message.Contains(" severity vulnerability", StringComparison.Ordinal);

    internal static MSBuildWorkspace Create(Workspace workspace) => MSBuildWorkspace.Create(workspace.GlobalProperties
        .Select(property => property.Split('=', 2)).ToDictionary(pair => pair[0], pair => pair[1], StringComparer.OrdinalIgnoreCase));
}
