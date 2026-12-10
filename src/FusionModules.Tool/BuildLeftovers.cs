namespace FusionModules.Tool;

/// <summary>
/// What a build of the tool's in the user's tree rewrote besides what the tool writes: a code
/// generator's output whose text is the same but its line endings — eShop's ClientApp regenerated
/// Basket.cs and BasketGrpc.cs with LF by protoc (OutputDir="") in every convert and join, a project
/// join says it does not build. Such a file, clean in git before the run, is restored after it.
/// </summary>
internal static class BuildLeftovers
{
    /// <summary>What git says of the tree at a moment: the tracked files it sees changed, by full path, and each tracked file's line endings in the working tree (lf, crlf).</summary>
    public sealed record Snapshot(HashSet<string> Changed, Dictionary<string, string> Endings);

    /// <summary>The tracked files git sees changed now and the working tree's line endings; null where git does not answer here.</summary>
    public static async Task<Snapshot?> ChangedAsync(string directory, CancellationToken cancellationToken)
    {
        try
        {
            var top = await ProcessRunner.RunAsync("git", ["-C", directory, "rev-parse", "--show-toplevel"], directory, TimeSpan.FromMinutes(1), cancellationToken: cancellationToken);
            if (!top.Succeeded)
            {
                return null;
            }

            var root = top.StandardOutput.Trim();
            var changed = await ProcessRunner.RunAsync("git", ["-c", "core.quotePath=false", "-C", root, "diff", "--name-only"], root, TimeSpan.FromMinutes(2), cancellationToken: cancellationToken);
            if (!changed.Succeeded)
            {
                return null;
            }

            // With core.autocrlf=true and LF in the index, a file the build rewrote with LF is no change to
            // git (diff and status clean it to the index's text) — only its working-tree endings tell.
            var endings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var eol = await ProcessRunner.RunAsync("git", ["-c", "core.quotePath=false", "-C", root, "ls-files", "--eol"], root, TimeSpan.FromMinutes(2), cancellationToken: cancellationToken);
            if (eol.Succeeded)
            {
                foreach (var line in eol.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    var tab = line.IndexOf('\t', StringComparison.Ordinal);
                    var working = tab < 0 ? null : line[..tab].Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(part => part.StartsWith("w/", StringComparison.Ordinal));
                    if (working is "w/lf" or "w/crlf")
                    {
                        endings[Path.GetFullPath(Path.Combine(root, line[(tab + 1)..].TrimEnd('\r')))] = working[2..];
                    }
                }
            }

            return new Snapshot(
                changed.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(line => Path.GetFullPath(Path.Combine(root, line))).ToHashSet(StringComparer.OrdinalIgnoreCase),
                endings);
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return null;
        }
    }

    /// <summary>
    /// The files changed since <paramref name="before"/> that the run did not write and that differ
    /// from git's only by line endings: restored from git, or — where git sees no change, as with
    /// core.autocrlf — given back the endings they had before the run. Each restored file's path.
    /// </summary>
    public static async Task<List<string>> RestoreAsync(string directory, Snapshot? before, IEnumerable<string> written, CancellationToken cancellationToken)
    {
        if (before is null || await ChangedAsync(directory, cancellationToken) is not { } now)
        {
            return [];
        }

        var restored = new List<string>();
        var ours = written.Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var file in now.Changed.Where(file => !before.Changed.Contains(file) && !ours.Contains(file)).Order(StringComparer.OrdinalIgnoreCase))
        {
            var folder = Path.GetDirectoryName(file)!;
            try
            {
                var endings = await ProcessRunner.RunAsync("git", ["-C", folder, "diff", "--ignore-cr-at-eol", "--quiet", "--", file], folder, TimeSpan.FromMinutes(1), cancellationToken: cancellationToken);
                if (endings.ExitCode == 0 &&
                    (await ProcessRunner.RunAsync("git", ["-C", folder, "checkout", "--", file], folder, TimeSpan.FromMinutes(1), cancellationToken: cancellationToken)).Succeeded)
                {
                    restored.Add(file);
                }
            }
            catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
            {
                // Left as the build made it; git said nothing either way.
            }
        }

        foreach (var (file, ending) in now.Endings.Where(pair => !now.Changed.Contains(pair.Key) && !before.Changed.Contains(pair.Key) && !ours.Contains(pair.Key)
                     && before.Endings.TryGetValue(pair.Key, out var was) && was != pair.Value).OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                await File.WriteAllBytesAsync(file, WithEndings(await File.ReadAllBytesAsync(file, cancellationToken), before.Endings[file]), cancellationToken);
                restored.Add(file);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Left as the build made it.
            }
        }

        return restored;
    }

    /// <summary>The bytes with every line ending made <paramref name="ending"/> (lf or crlf); nothing else changes.</summary>
    private static byte[] WithEndings(byte[] bytes, string ending)
    {
        var result = new List<byte>(bytes.Length + bytes.Length / 32);
        for (var i = 0; i < bytes.Length; i++)
        {
            if (bytes[i] == (byte)'\r' && i + 1 < bytes.Length && bytes[i + 1] == (byte)'\n')
            {
                continue;
            }

            if (bytes[i] == (byte)'\n' && ending == "crlf")
            {
                result.Add((byte)'\r');
            }

            result.Add(bytes[i]);
        }

        return [.. result];
    }

    /// <summary>The directory a command line's path names: the folder of a solution or project file, or the folder itself.</summary>
    public static string DirectoryOf(string path)
    {
        var full = Path.GetFullPath(path.Length == 0 ? "." : path);
        return File.Exists(full) ? Path.GetDirectoryName(full)! : full;
    }
}
