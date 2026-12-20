namespace FusionModules.Tool;

/// <summary>What .fusionmodules/boundaries.json declares, measured: each declared module's size, and what crosses a separation.</summary>
internal sealed class BoundariesReport
{
    /// <summary>The file, relative to the solution's directory.</summary>
    public string File { get; set; } = "";

    public List<DeclaredModuleReport> Modules { get; set; } = [];

    /// <summary>Reached top-level types of shared projects or namespaces.</summary>
    public int Shared { get; set; }

    /// <summary>Reached top-level types no declaration covers.</summary>
    public int Undeclared { get; set; }

    /// <summary>The namespaces of those, the largest first, at most ten: what to declare next.</summary>
    public List<string> UndeclaredNamespaces { get; set; } = [];

    /// <summary>The links that cross a separation, each pair one way: what the declarations forbid and the code does.</summary>
    public List<BoundaryViolation> Violations { get; set; } = [];
}

internal sealed class DeclaredModuleReport
{
    public string Name { get; set; } = "";

    /// <summary>Reached top-level types.</summary>
    public int Types { get; set; }
}

internal sealed class BoundaryViolation
{
    public string From { get; set; } = "";

    public string To { get; set; } = "";

    public long Links { get; set; }

    public string? Why { get; set; }

    /// <summary>Where the code makes it, the heaviest first, at most five: Project/File.cs:line.</summary>
    public List<string> Places { get; set; } = [];
}

internal static class BoundariesMeasure
{
    public static BoundariesReport? Of(Analysis analysis)
    {
        if (analysis.Boundaries is not { } boundaries)
        {
            return null;
        }

        var graph = analysis.Graph;
        var declared = analysis.DeclaredOf;
        var names = boundaries.Names;
        var tops = analysis.Forest.LeafOf.Keys.Where(n => graph[n].Kind == NodeKind.Type && graph[n].Top == n).ToList();
        var report = new BoundariesReport
        {
            File = Path.GetRelativePath(analysis.Inventory.Root, boundaries.File).Replace('\\', '/'),
            Modules = [.. names.Select((name, i) => new DeclaredModuleReport { Name = name, Types = tops.Count(t => declared[t] == i) })],
            Shared = tops.Count(t => declared[t] == Boundaries.Shared),
            Undeclared = tops.Count(t => declared[t] == Boundaries.Undeclared),
            UndeclaredNamespaces = [.. tops.Where(t => declared[t] == Boundaries.Undeclared)
                .GroupBy(t => Boundaries.NamespaceOf(graph[t].Name) is { Length: > 0 } ns ? ns : "(global)", StringComparer.Ordinal)
                .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).Take(10).Select(g => $"{g.Key} ({g.Count()})")],
        };

        var separated = boundaries.Separated;
        var links = new Dictionary<(int, int), long>();
        foreach (var ((from, to), count) in analysis.Reach.Links)
        {
            if (separated.Contains((declared[from], declared[to])))
            {
                links.AddTo((declared[from], declared[to]), count);
            }
        }

        var places = links.Count == 0 ? [] : CycleLinks.Places(graph, analysis.Reach, node => declared[node] >= 0 ? declared[node] : -1);
        string? WhyOf(int a, int b) => boundaries.Config.Separate.FirstOrDefault(s => s.Between.Contains(names[a]) && s.Between.Contains(names[b]))?.Why;
        report.Violations = [.. links.OrderByDescending(l => l.Value).ThenBy(l => names[l.Key.Item1], StringComparer.Ordinal)
            .Select(l => new BoundaryViolation
            {
                From = names[l.Key.Item1],
                To = names[l.Key.Item2],
                Links = l.Value,
                Why = WhyOf(l.Key.Item1, l.Key.Item2),
                Places = [.. (places.GetValueOrDefault(l.Key) ?? []).OrderByDescending(p => p.Weight).Select(p => p.Place).Distinct(StringComparer.Ordinal).Take(5)],
            })];
        return report;
    }

    public static void Write(TextWriter writer, BoundariesReport boundaries)
    {
        writer.WriteLine();
        writer.WriteLine("## Declared boundaries");
        writer.WriteLine();
        writer.WriteLine($"From {boundaries.File}: {string.Join(", ", boundaries.Modules.Select(m => $"{m.Name} ({m.Types})"))}; shared {boundaries.Shared}, undeclared {boundaries.Undeclared} type(s).");
        if (boundaries.UndeclaredNamespaces.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine($"Undeclared, by namespace: {string.Join(", ", boundaries.UndeclaredNamespaces)}.");
        }

        writer.WriteLine();
        if (boundaries.Violations.Count == 0)
        {
            writer.WriteLine("No link crosses a separation.");
            return;
        }

        writer.WriteLine("| From | To | Links | Why separate | Where |");
        writer.WriteLine("|---|---|---:|---|---|");
        foreach (var violation in boundaries.Violations)
        {
            writer.WriteLine($"| {Format.Cell(violation.From)} | {Format.Cell(violation.To)} | {violation.Links} | {Format.Cell(violation.Why ?? "")} | {Format.Cell(string.Join(", ", violation.Places))} |");
        }
    }
}
