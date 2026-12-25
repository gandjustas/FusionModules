namespace FusionModules.Tool;

/// <summary>What git could not take back of a run that writes to the solution, said as the run begins: it writes minutes later.</summary>
internal static class Uncommitted
{
    /// <summary>A line when a folder has changes git has not committed, or is in no repository; null when git has it all, or does not answer.</summary>
    public static async Task<string?> NoteAsync(string directory, CancellationToken cancellationToken)
    {
        const string stop = "It writes at its end: Ctrl+C before that leaves everything as it is.";
        try
        {
            var status = await ProcessRunner.RunAsync("git", ["-c", "core.quotePath=false", "-C", directory, "status", "--porcelain", "--", "."], directory, TimeSpan.FromMinutes(1), cancellationToken: cancellationToken);
            if (!status.Succeeded)
            {
                return status.StandardError.Contains("not a git repository", StringComparison.OrdinalIgnoreCase)
                    ? $"note: the solution is in no git repository: what this run writes cannot be undone. {stop}"
                    : null;
            }

            // "XY path"; the path of a rename is "old -> new".
            var changed = status.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r')).Where(line => line.Length > 3).Select(line => line[3..].Trim('"')).ToList();
            return changed.Count == 0
                ? null
                : $"note: {changed.Count} {(changed.Count == 1 ? "file has" : "files have")} changes not committed ({string.Join(", ", changed.Take(3))}{(changed.Count > 3 ? ", …" : "")}): commit them first, and git can undo what this run writes. {stop}";
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            // No git here: nothing to say of it.
            return null;
        }
    }
}
