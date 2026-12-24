using System.Globalization;

namespace FusionModules.Tool;

/// <summary>
/// Part of <see cref="Joiner"/>: the joined host published in the copy, as its deployment will be. The build passes where
/// `dotnet publish` does not: two projects' files at one path (NETSDK1152, run-aspnetcore's appsettings.json — found by hand,
/// after join's 0).
/// </summary>
internal sealed partial class Joiner
{
    /// <summary>Whether the host was published: null when the run did not get there, or the solution's own programs do not publish here either.</summary>
    private bool? publishedHost;

    /// <summary>The host published from what the copy built; false, with the errors as problems, when join's result is what stops it.</summary>
    private async Task<bool> PublishAsync(string hostPath, bool hostExists, string copy, List<(HostInfo Host, ProjectInfo Project)> movers, Workspace workspace, CancellationToken cancellationToken)
    {
        log("Publishing the host, in the copy");
        var copiedHost = Path.Combine(copy, Path.GetRelativePath(root, hostPath));
        var output = Path.Combine(workspace.Directory, "publish", Guid.NewGuid().ToString("N"));
        try
        {
            var result = await RunPublishAsync(copiedHost, Path.Combine(output, "host"), workspace, cancellationToken);
            if (result.Succeeded)
            {
                publishedHost = true;
                return true;
            }

            // A solution that did not publish on this machine before join — a runtime pack not to be had, a target of its
            // own — is not join's to stop on: asked of its programs as they are on disk, built by step 1.
            var errors = HostBuilder.ErrorLines(result.Output).Distinct(StringComparer.Ordinal).ToList();
            var codes = Codes(errors);
            foreach (var project in movers.Select(mover => Path.Combine(root, mover.Project.Path)).Concat(hostExists ? [hostPath] : []))
            {
                var alone = await RunPublishAsync(project, Path.Combine(output, "service"), workspace, cancellationToken);
                if (!alone.Succeeded && Codes([.. HostBuilder.ErrorLines(alone.Output)]).Overlaps(codes))
                {
                    report.Notes.Add($"{Relative(hostPath)}: not published here, and nor was {Relative(project)} before join — {(errors.Count > 0 ? errors[0].Replace(copy, root, StringComparison.OrdinalIgnoreCase) : ProcessRunner.Tail(result.Output, 1))}");
                    return true;
                }
            }

            publishedHost = false;
            foreach (var line in errors.DefaultIfEmpty($"dotnet publish exited {result.ExitCode.ToString(CultureInfo.InvariantCulture)}: {ProcessRunner.Tail(result.Output, 6)}"))
            {
                var match = ErrorLine.Match(line);
                var code = match.Success ? match.Groups["code"].Value : "publish";
                var message = (match.Success ? match.Groups["message"].Value.Trim() : line).Replace(copy + Path.DirectorySeparatorChar, string.Empty, StringComparison.OrdinalIgnoreCase);
                Problem("publish", Relative(hostPath), $"dotnet publish of the joined host: {(match.Success ? code + ": " : string.Empty)}{message}", code, 1, doing: PublishDo(code));
            }

            return false;
        }
        finally
        {
            try
            {
                Directory.Delete(output, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Not there, or held by a node still: the work directory is a temporary one.
            }
        }
    }

    internal static string PublishDo(string code) => code == "NETSDK1152"
        ? "Two projects publish a file at one path: in the module's project, <Content Update=\"<the file>\" CopyToPublishDirectory=\"Never\" /> — <None Update=…> for a file of Microsoft.NET.Sdk's — unless the host needs it, then under a path of its own; then run join again."
        : "Make dotnet publish of the host pass with its modules as libraries; then run join again.";

    private static HashSet<string> Codes(List<string> errors) =>
        errors.Select(line => ErrorLine.Match(line)).Where(match => match.Success).Select(match => match.Groups["code"].Value).DefaultIfEmpty("none").ToHashSet(StringComparer.Ordinal);

    private static async Task<ProcessResult> RunPublishAsync(string project, string output, Workspace workspace, CancellationToken cancellationToken) =>
        await ProcessRunner.RunAsync("dotnet",
            ["publish", project, "--no-build", "-o", output, "-nologo", "-v:q", "-clp:NoSummary;ErrorsOnly", .. workspace.GlobalProperties.Select(property => $"-p:{property}")],
            Path.GetDirectoryName(project)!, TimeSpan.FromMinutes(10), cancellationToken: cancellationToken);
}
