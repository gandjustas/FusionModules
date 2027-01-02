using System.Globalization;

namespace FusionModules.Tool;

/// <summary>
/// The summary of an evaluation, from its own document and nothing else: what a first-time reader should change, said before the
/// metrics. The findings are those a person acts on — cycles between projects, references that name nothing or one type, types many
/// projects name, how far a change travels — each with the places it shows at, and the cheapest safe one is the first step.
/// </summary>
internal static class EvaluateSummary
{
    private const int MaxFindings = 5;

    /// <summary>The fewest projects a change must reach to be worth a line.</summary>
    private const int MinWide = 5;

    public static ReportSummary Of(EvaluateDocument document)
    {
        var totals = document.Totals;
        var entries = document.Entries.ByKind.Values.Sum();
        var summary = new ReportSummary
        {
            Size = $"{Plural(totals.Projects, "project")}, {Plural(totals.Types, "type")} reached from {Plural(entries, "entry", "entries")}"
                // Without the inventory no host runs: the hosts are found in the source, not probed ("1 host probed
                // (no inventory: the source alone)" said the one thing that is not done without --probe).
                + (document.Inventory.Hosts.Count == 0 ? ""
                    : document.Inventory.Source == "none" ? $", {Plural(document.Inventory.Hosts.Count, "host")} found and not run"
                    : document.Inventory.Source == "file" ? $", {Plural(document.Inventory.Hosts.Count, "host")} as the inventory file has them"
                    : $", {Plural(document.Inventory.Hosts.Count, "host")} probed")
                + (document.Inventory.Source == "none" ? " (no inventory: the source alone)" : "")
                + "."
                // The first question asked of this report, and the good answer was nowhere in the summary: a model searched the whole report for it.
                + (totals.Projects > 1 && document.Levels.Any(l => l.Level == "projects" && l.CycleLinks is not { Links.Count: > 0 }) ? " No cycles between the projects." : ""),
        };

        var candidates = new List<(int Rank, Finding Finding)>();
        // Read from the source, the entries are those of the frameworks this tool knows: where they lead to less than half of the code, what follows is of the smaller part.
        if (document.Inventory.Source == "none" && document.Unreached.Count > totals.Types && document.Unreached.Count >= 20)
        {
            var byProject = document.Unreached.GroupBy(u => u.Split('/')[0], StringComparer.Ordinal).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).ToList();
            candidates.Add((-1, new Finding
            {
                Kind = "entries-unknown",
                Text = $"{Plural(document.Unreached.Count, "type")} of {document.Unreached.Count + totals.Types} are reached by no entry the source shows: what is measured below is the smaller part of the code.",
                Do = "run it again with --probe: the hosts are built and started, and say themselves which endpoints, consumers and services they have.",
                Evidence = [.. byProject.Take(5).Select(g => $"{g.Key}: {Plural(g.Count(), "type")}")],
            }));
        }

        var projects = document.Levels.FirstOrDefault(l => l.Level == "projects");
        if (projects?.CycleLinks is { Links.Count: > 0 } projectCycle)
        {
            var parts = projectCycle.Links.SelectMany(l => new[] { l.From, l.To }).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            candidates.Add((0, new Finding
            {
                Kind = "project-cycle",
                Text = $"Projects use each other in a cycle: {string.Join(", ", parts.Take(6))}{(parts.Count > 6 ? ", …" : "")}. None of them can be built, tested or moved into a module without the others.",
                Do = $"take out the {Plural(projectCycle.Links.Count, "link")} that hold it — {projectCycle.Weight} of the {projectCycle.Between} between its parts: invert the dependency behind an interface, or move the type used to the project that uses it.",
                Evidence = [.. CycleEvidence(projectCycle)],
            }));
        }

        if (document.Boundaries is { Violations.Count: > 0 } declared)
        {
            var first = declared.Violations[0];
            candidates.Add((0, new Finding
            {
                Kind = "boundary-violation",
                Text = $"The code crosses {Plural(declared.Violations.Count, "declared separation")}: {first.From} uses {first.To} ({Plural((int)first.Links, "link")}){(first.Why is { } why ? $", declared separate because {why}" : "")}.",
                Do = $"remove those uses, or change {declared.File} if the separation no longer holds.",
                Evidence = [.. declared.Violations.SelectMany(v => v.Places.Take(2).Select(p => $"{v.From} → {v.To}: {p}")).Take(5)],
            }));
        }

        if (document.Underused is { } usage)
        {
            var unused = usage.References.Where(r => r.Status == "unused").ToList();
            if (unused.Count > 0)
            {
                // One line of the project brings them all (booking-microservices' BuildingBlocks\src\**\*.csproj, 47): there is none to remove.
                var patterns = unused.Where(r => r.Pattern is not null).Select(r => (r.From, r.Pattern)).Distinct().ToList();
                var byPattern = patterns.Count == 0 ? "" : $" {(unused.TrueForAll(r => r.Pattern is not null) ? "They come" : "Some come")} from a pattern in {string.Join(", ", patterns.Take(3).Select(p => p.From))}{(patterns.Count > 3 ? ", …" : "")} ({patterns[0].Pattern}): write the projects used in its place, by name.";
                unused = [.. unused.OrderBy(r => r.Pattern is null ? 0 : 1)];
                candidates.Add((1, new Finding
                {
                    Kind = "unused-reference",
                    Text = $"{Plural(unused.Count, "project reference")} name{(unused.Count == 1 ? "s" : "")} no type of the project referenced and bring{(unused.Count == 1 ? "s" : "")} in nothing else that is used.{(unused.Count > 10 ? " The first ten are here, all of them under \"Use of the project references\" in the report." : "")}",
                    Do = "remove them: each one rebuilds a project for nothing, and makes the change radius wider than the code." + byPattern,
                    Evidence = [.. unused.Take(10).Select(r => $"{r.From} → {r.To}")],
                }));
            }

            // A reference for one static class is the dependency's wiring (AddServiceDefaults, AddRabbitMqEventBus): by design, not a contract to extract.
            var thin = usage.References.Where(r => r.Status == "used" && r.Used == 1 && r.Visible >= 4 && r.Wiring != true).ToList();
            if (thin.Count > 0)
            {
                candidates.Add((2, new Finding
                {
                    Kind = "thin-reference",
                    Text = $"{Plural(thin.Count, "project reference")} {(thin.Count == 1 ? "is" : "are")} there for one type of the project referenced{(thin.Count == 1 ? $" ({thin[0].Visible} visible)" : "")}.",
                    Do = "move that type to a small contract project both can reference, or to the project that uses it — or keep the reference knowingly.",
                    Evidence = [.. thin.Take(5).Select(r => $"{r.From} → {r.To}: {string.Join(", ", r.UsedTypes ?? [])} of {r.Visible}")],
                }));
            }

            var threshold = Math.Max(3, (int)Math.Ceiling(totals.Projects * 0.25));
            var shared = usage.Shared.Where(s => s.NamedBy.Count >= threshold && !s.Static).ToList();
            if (shared.Count > 0)
            {
                candidates.Add((3, new Finding
                {
                    Kind = "shared-type",
                    Text = $"{Plural(shared.Count, "type")} {(shared.Count == 1 ? "is" : "are")} named by {(shared.Count > 1 && shared[^1].NamedBy.Count != shared[0].NamedBy.Count ? $"{shared[^1].NamedBy.Count} to " : "")}{shared[0].NamedBy.Count} other projects: a change to {(shared.Count == 1 ? "it" : "one")} touches all of them.",
                    Do = "treat them as contracts: keep them small and stable, in a project of their own, and add to them rather than change them.",
                    Evidence = [.. shared.Take(5).Select(s => $"{Short(s.Type)} ({s.Project}/{s.File}) — {s.NamedBy.Count} projects")],
                }));
            }
        }

        if (document.Radius is { } radius)
        {
            var t = radius.Totals;
            // Not a library the modules share: that is what it is for. Nor one that every reference takes for its wiring (ServiceDefaults).
            // And in a solution of a few projects a third of them is one or two (the first thing said of a
            // healthy shop of four was its contracts).
            var forAll = (document.Modules?.Shared.Select(s => s.Name) ?? []).Concat((document.Underused?.References ?? [])
                .GroupBy(r => r.To, StringComparer.Ordinal).Where(g => g.All(r => r.Wiring == true)).Select(g => g.Key)).ToHashSet(StringComparer.Ordinal);
            var wide = radius.Projects.Where(p => p.DependentsTotal >= MinWide && p.DependentsTotal * 10 >= t.Projects * 3 && !forAll.Contains(p.Project))
                .OrderByDescending(p => p.DependentsTotal).ThenBy(p => p.Project, StringComparer.Ordinal).ToList();
            if (wide.Count > 0)
            {
                var reached = wide.Select(p => $"{p.Project}: {p.DependentsTotal} dependents, {p.TestsTotal} test projects").Take(5).ToList();
                candidates.Add((4, new Finding
                {
                    Kind = "wide-radius",
                    Text = $"A change to {wide[0].Project} reaches {wide[0].DependentsTotal} of the {t.Projects} projects (the mean is {t.MeanRadius.ToString("0.0", CultureInfo.InvariantCulture)}).",
                    Do = "keep what those projects take from it to the types they name (see the use of the references), and test it where it is rather than through its dependents.",
                    Evidence = reached,
                }));
            }

            if (t.TestProjects > 0 && t.WithoutTests > 0)
            {
                var untested = radius.Projects.Where(p => p.TestsTotal == 0).Select(p => p.Project).Take(5).ToList();
                candidates.Add((6, new Finding
                {
                    Kind = "untested",
                    Text = $"{Plural(t.WithoutTests, "project")} {(t.WithoutTests == 1 ? "is" : "are")} reached by no test project.",
                    Do = "a step that moves their code has nothing to check it: add a test that reaches them first.",
                    Evidence = untested,
                }));
            }
        }

        var folders = document.Levels.FirstOrDefault(l => l.Level.StartsWith("folders", StringComparison.Ordinal));
        if (folders?.CycleLinks is { Links.Count: > 0 } folderCycle && projects?.CycleLinks is null)
        {
            var within = folderCycle.Links.Select(l => l.From.Split('/')[0]).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            candidates.Add((5, new Finding
            {
                Kind = "folder-cycle",
                Text = $"Inside {string.Join(", ", within.Take(5))}{(within.Count > 5 ? ", …" : "")}, folders use each other in cycles: such a project cannot be split along its folders as they are.",
                Do = $"before cutting it, take out the links that hold the cycles — {Plural(folderCycle.Links.Count, "link")}, {folderCycle.Weight} of the {folderCycle.Between} between the folders, the heaviest first.",
                Evidence = [.. CycleEvidence(folderCycle)],
            }));
        }

        summary.Findings = [.. candidates.OrderBy(c => c.Rank).Take(MaxFindings).Select(c => c.Finding)];
        // Over the number of them: they take the place of none.
        if (ReportSummary.Stale(document.Notes) is { } stale)
        {
            summary.Findings.Insert(0, stale);
        }

        if (ReportSummary.Unread(document.Notes) is { } unread)
        {
            summary.Findings.Insert(0, unread);
        }

        summary.FirstStep = First(document, summary.Findings);
        return summary;
    }

    /// <summary>The first step: the cheapest safe change among the findings, or the next command when none asks for one.</summary>
    private static FirstStep First(EvaluateDocument document, List<Finding> findings)
    {
        if (findings.Exists(f => f.Kind == "entries-unknown"))
        {
            return new FirstStep { Text = "evaluate with the inventory: the entries are what the rest of the report rests on.", Command = NextCommand("evaluate", document) + " --probe" };
        }

        foreach (var kind in new[] { "unused-reference", "project-cycle", "thin-reference", "folder-cycle" })
        {
            if (findings.FirstOrDefault(f => f.Kind == kind) is { } finding)
            {
                var subject = finding.Evidence.FirstOrDefault();
                return kind switch
                {
                    "unused-reference" when document.Underused!.References.Find(r => r.Status == "unused" && $"{r.From} → {r.To}" == subject) is { Pattern: { } pattern } first => new FirstStep { Text = $"in {first.From}, write the projects it uses by name in place of the pattern {pattern}, take out the usings left without a reference, build, and run the tests: it is the change that costs least and proves the rest of the report." },
                    "unused-reference" => new FirstStep { Text = $"remove the reference {subject} and the usings left without it, build, and run the tests: it is the change that costs least and proves the rest of the report." },
                    "project-cycle" => new FirstStep { Text = $"take out the lightest link of the cycle between projects, {subject}: a module cannot leave a cycle." },
                    "thin-reference" => new FirstStep { Text = $"decide where the one type of {subject?.Split(':')[0]} belongs; then evaluate again with --compare." },
                    _ => new FirstStep { Text = $"take out the heaviest link of the folders' cycles, {subject}, before any split along the folders." },
                };
            }
        }

        // It has its modules already: what is next is to keep them, not to look for others.
        if (document.Modules is not null)
        {
            return new FirstStep
            {
                Text = "nothing here asks to be fixed first, and the solution has its modules: record what they use of each other, commit the file, and let check tell in each pull request what is new.",
                Command = NextCommand("baseline create", document),
            };
        }

        return new FirstStep
        {
            Text = "nothing here asks to be fixed first: see what modules the code could have, and the steps to them.",
            Command = NextCommand("modularize", document),
        };
    }

    /// <summary>
    /// A command to run next, on the input as this run read it: its path from the current folder — its file name alone was not found from
    /// the folder above the project (Host/Host.csproj gave "modularize Host.csproj", exit 4) — and with the probe if this run had it.
    /// </summary>
    internal static string NextCommand(string command, EvaluateDocument document)
    {
        var input = Path.GetRelativePath(Environment.CurrentDirectory, Path.GetFullPath(document.Input));
        return Invocation.Command(command, input) + (document.Inventory.Source == "probe" ? " --probe" : "");
    }

    private static IEnumerable<string> CycleEvidence(CycleBreakReport cycle) =>
        cycle.Links.Take(3).Select(l => $"{l.From} → {l.To}, weight {l.Weight}" + (l.Places is { Count: > 0 } places ? $": {places[0]}" : ""));

    /// <summary>A type's name without its namespace, type parameters kept.</summary>
    private static string Short(string name)
    {
        var generic = name.IndexOf('<', StringComparison.Ordinal);
        var dot = (generic < 0 ? name : name[..generic]).LastIndexOf('.');
        return dot < 0 ? name : name[(dot + 1)..];
    }

    private static string Plural(int count, string one, string? many = null) =>
        $"{count.ToString(CultureInfo.InvariantCulture)} {(count == 1 ? one : many ?? one + "s")}";
}
