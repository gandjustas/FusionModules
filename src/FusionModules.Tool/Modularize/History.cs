namespace FusionModules.Tool.Modularize;

/// <summary>How a variant agrees with the history: the share of commits whose files are all in one module, against chance.</summary>
internal sealed record HistoryShare(int Commits, double SingleModule, double Chance, double MeanModules);

/// <summary>What was read of the history, and why nothing was compared when nothing was.</summary>
internal sealed class HistoryFacts
{
    public string? Revision { get; set; }

    public int Commits { get; set; }

    /// <summary>Commits counted: with a .cs file of the tree as it is now that holds a type the entries reach.</summary>
    public int Counted { get; set; }

    public bool Shallow { get; set; }

    /// <summary>Why no variant is compared: no repository, a shallow clone, too few commits.</summary>
    public string? Note { get; set; }

    /// <summary>The files counted commits touched, as paths under the repository: what <see cref="Share"/> reads.</summary>
    internal List<List<string>> Kept { get; } = [];

    internal Dictionary<string, List<int>> TypesOfFile { get; } = new(History.PathComparer);
}

/// <summary>
/// The independent check of design.md section 6. Each commit of the repository without merges, up to HEAD (the most recent
/// <see cref="Most"/>): a file belongs to the module most of its types are in; a commit is in one module when all its counted files are.
/// Chance is the same share with the same files spread over modules of the same sizes at random — a coarse division gathers more
/// commits by itself. Only <c>git rev-parse</c> and <c>git log</c> are run; never a fetch.
/// </summary>
internal static class History
{
    public const int Least = 20;

    /// <summary>The most commits read: a long history says no more than its recent part, and git log of it takes minutes.</summary>
    public const int Most = 10000;

    /// <summary>Paths as the file system compares them: a case apart on Linux, not on Windows or macOS.</summary>
    internal static readonly StringComparer PathComparer = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public static async Task<HistoryFacts> ReadAsync(ConstructionFacts facts, CancellationToken cancellationToken, string git = "git")
    {
        var history = new HistoryFacts();
        var root = Path.GetFullPath(facts.Analysis.Inventory.Root);
        if (!Directory.Exists(root))
        {
            history.Note = "no folder to read the history of";
            return history;
        }

        // Where the folder is in the repository, as git sees it: through a junction, a symbolic link or a subst drive the folder's own
        // path is not under the top git names, and the history was "outside repository".
        ProcessResult top;
        try
        {
            top = await ProcessRunner.RunAsync(git, ["rev-parse", "--show-prefix", "--is-shallow-repository", "HEAD"], root, TimeSpan.FromSeconds(20), cancellationToken: cancellationToken);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            history.Note = "git not found: no history to check against";
            return history;
        }

        var lines = top.StandardOutput.Split('\n').Select(l => l.Trim()).ToList();
        if (!top.Succeeded || lines.Count < 3)
        {
            history.Note = "not in a git repository: no history to check against";
            return history;
        }

        var prefix = lines[0];
        history.Shallow = lines[1] == "true";

        // The whole repository's log, filtered by the files the types are in: the code of a project given as the input is not all under
        // its folder (2 commits were read from src/Api/Api.csproj, 28 from the solution, of the same code).
        var log = await ProcessRunner.RunAsync(
            git, ["-c", "core.quotepath=false", "log", "--no-merges", "--no-renames", "--name-only", "--format=%x01%H", $"--max-count={Most}", "HEAD"],
            root, TimeSpan.FromMinutes(5), cancellationToken: cancellationToken);
        if (!log.Succeeded)
        {
            history.Note = log.TimedOut ? "git log took longer than 5 minutes: no comparison" : "git log failed: " + ProcessRunner.Tail(log.StandardError, 3);
            return history;
        }

        history.Revision = lines[2][..Math.Min(7, lines[2].Length)];

        var commits = new List<List<string>>();
        foreach (var raw in log.StandardOutput.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith('\u0001'))
            {
                commits.Add([]);
            }
            else if (line.Length > 0 && commits.Count > 0 && line.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                commits[^1].Add(line);
            }
        }

        history.Commits = commits.Count;
        var graph = facts.Graph;
        var directories = facts.Analysis.Sources.ToDictionary(p => p.Name, p => p.Directory, StringComparer.Ordinal);
        string Relative(string directory, string file) => InRepository(prefix, Path.GetRelativePath(root, Path.GetFullPath(Path.Combine(directory, file))));
        foreach (var type in facts.Tops)
        {
            var node = graph[type];
            if (!node.Generated && directories.TryGetValue(node.Project, out var directory))
            {
                history.TypesOfFile.GetOrNew(Relative(directory, node.File)).Add(type);
            }
        }

        foreach (var commit in commits)
        {
            var reached = commit.Where(history.TypesOfFile.ContainsKey).Distinct(PathComparer).ToList();
            if (reached.Count > 0)
            {
                history.Kept.Add(reached);
            }
        }

        history.Counted = history.Kept.Count;
        history.Note = history.Shallow ? $"a shallow clone: {history.Counted} commit(s) is not the history; no comparison"
            : history.Counted < Least ? $"too little history: {history.Counted} commit(s) counted, fewer than {Least}; no comparison"
            : null;
        return history;
    }

    /// <summary>The variant against the history; null when the history says nothing (<see cref="HistoryFacts.Note"/>).</summary>
    public static HistoryShare? Share(HistoryFacts history, Variant variant)
    {
        if (history.Note is not null)
        {
            return null;
        }

        var of = variant.Of;
        var fileModule = history.TypesOfFile.ToDictionary(
            f => f.Key,
            f => f.Value.Where(of.ContainsKey).GroupBy(t => of[t]).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).Select(g => g.Key).DefaultIfEmpty(-1).First(),
            PathComparer);
        var counted = history.Kept.Select(c => c.Where(f => fileModule[f] >= 0).ToList()).Where(c => c.Count > 0).ToList();
        if (counted.Count == 0)
        {
            return null;
        }

        var counts = counted.Select(c => c.Select(f => fileModule[f]).Distinct().Count()).ToList();
        var sizes = fileModule.Values.Where(m => m >= 0).GroupBy(m => m).Select(g => g.Count()).ToList();
        var total = sizes.Sum();
        // By the size of the commit, once for each size: there are ten thousand commits and few sizes.
        var chances = counted.Select(c => c.Count).Distinct().ToDictionary(k => k, k => k <= 1 ? 1 : sizes.Sum(size => Choose(size, k)) / Choose(total, k));
        return new HistoryShare(counts.Count, (double)counts.Count(n => n == 1) / counts.Count, counted.Average(c => chances[c.Count]), counts.Average());
    }

    /// <summary>A path under the folder as git names it from the repository's top: the folder's prefix, then the path, its ".." resolved.</summary>
    internal static string InRepository(string prefix, string relative)
    {
        var parts = new List<string>(prefix.Split('/', StringSplitOptions.RemoveEmptyEntries));
        foreach (var part in relative.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == "..")
            {
                if (parts.Count > 0)
                {
                    parts.RemoveAt(parts.Count - 1);
                }
            }
            else if (part != ".")
            {
                parts.Add(part);
            }
        }

        return string.Join('/', parts);
    }

    /// <summary>C(n, k) as a double; 0 when k &gt; n.</summary>
    public static double Choose(int n, int k)
    {
        if (k > n)
        {
            return 0;
        }

        var result = 1.0;
        for (var i = 1; i <= k; i++)
        {
            result *= (double)(n - k + i) / i;
        }

        return result;
    }
}
