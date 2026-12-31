using System.Globalization;

namespace FusionModules.Tool.Modularize;

/// <summary>
/// The summary of a modularize report, from its document: where the solution stands (phase 1 or not), what is proposed and why, what is
/// left for a person to decide, and the one step to take first — before the table of variants.
/// </summary>
internal static class ModularizeSummary
{
    public static ReportSummary Of(ModularizeDocument document)
    {
        var (facts, phase) = (document.Facts, document.Phase1);
        var summary = new ReportSummary
        {
            Size = $"{ReportText.Count(facts.Types, "type")} reached from {ReportText.Count(facts.Entries, "entry", "entries")}, in {ReportText.Count(phase.Programs.Count, "program")} and {ReportText.Count(phase.Modules.Count, "module")}; {ReportText.Count(document.Variants.Count, "variant")} measured, {document.Variants.Count(v => v.OnFront)} on the front.",
        };

        var findings = summary.Findings;
        if (ReportSummary.Unread(document.Notes) is { } unread)
        {
            findings.Add(unread);
        }

        if (ReportSummary.Stale(document.Notes) is { } stale)
        {
            findings.Add(stale);
        }

        if (phase.Kind is "services" or "converted-services")
        {
            findings.Add(new Finding
            {
                Kind = "phase1",
                Text = phase.Kind == "services"
                    ? $"The solution is {phase.Programs.Count} services{(phase.Modules.Count == 0 ? ", none a module yet" : ", not one host")}: modules are proposed within one host, so the services are joined into one first (phase 1). Until then the variants are a preview."
                    : $"The services are modules already but run in {phase.Programs.Count} programs: join them into one host first (phase 1).",
                Do = "follow phase 1, then run modularize again on the joined solution.",
                Evidence = [.. phase.Programs.Take(10)],
            });
        }

        foreach (var check in phase.Checks.Take(2))
        {
            findings.Add(new Finding { Kind = "phase1", Text = $"{check.Kind} in {check.Where}: {check.What}.", Do = "fix it before phase 2: the host would not load the module as the variants assume." });
        }

        if (phase.Topology is { } topology && topology.FailsStartup == true)
        {
            findings.Add(new Finding
            {
                Kind = "topology",
                Text = "One host composing the services as they are would fail at startup.",
                Do = "run convert --dry-run: each collision becomes an edit it makes or a MODULE-JOIN marker for you.",
                Evidence = [.. (topology.Counts ?? []).Take(5)],
            });
        }

        var chosen = document.Chosen is { } id ? document.Variants.SingleOrDefault(v => v.Id == id) : null;
        var best = chosen ?? document.Variants.Where(v => v.OnFront && v.Family != "now").OrderBy(v => v.Modules.Count).FirstOrDefault();
        if (best is not null)
        {
            var modules = best.Modules.Where(m => m.Kind != "host").ToList();
            var verticals = modules.Count(m => m.Kind == "vertical");
            findings.Add(new Finding
            {
                Kind = "proposal",
                Text = $"{(chosen is not null ? "Proposed" : "Best on the front, a preview")}: {best.Id} — {modules.Count} modules, {verticals} of them verticals holding {Percent(best.Values.GetValueOrDefault("verticalShare"))} of the types; {Number(best.Values.GetValueOrDefault("moved"))} types to move, {Number(best.Values.GetValueOrDefault("contractWork"))} to extract or invert as contracts, {Number(best.Values.GetValueOrDefault("inCycles"))} modules left in cycles.",
                Do = chosen is not null ? "read each module's reasons below, then take the steps one at a time." : null,
                Evidence = [.. modules.OrderByDescending(m => m.Types).Take(5).Select(m => $"{m.Proposed}: {m.Kind}, {m.Types} types, {m.Entries} entries")],
            });

            if (best.SharedEntities is { Count: > 0 } entities)
            {
                findings.Add(new Finding
                {
                    Kind = "shared-entity",
                    Text = $"{entities.Count} entit{(entities.Count == 1 ? "y is" : "ies are")} reached by two verticals or more: which module owns each is yours to decide — the others then reach it through a contract.",
                    Evidence = [.. entities.Take(5)],
                });
            }
        }
        else if (document.Variants.FirstOrDefault(v => v.OnFront) is { } front)
        {
            findings.Add(new Finding
            {
                Kind = "proposal",
                Text = $"No variant built from the features is on the front: the code as it is ({front.Id}, {front.Modules.Count(m => m.Kind != "host")} modules) is as good as any on every axis.",
                Evidence = [.. document.Notes.Where(n => n.StartsWith("nothing to propose", StringComparison.Ordinal)).Take(1)],
            });
        }
        else if (document.Variants.Count > 0)
        {
            // None is on the front only when each has a module over the ceiling, the code as it is too.
            findings.Add(new Finding
            {
                Kind = "proposal",
                Text = $"Nothing to propose: every division measured, the code as it is too, has a module over the ceiling of {facts.Ceiling} types.",
                Evidence = [.. document.Notes.Where(n => n.StartsWith("nothing to propose", StringComparison.Ordinal)).Take(1)],
            });
        }

        if (document.Notes.FirstOrDefault(n => n.Contains("--group-by folder", StringComparison.Ordinal) && n.StartsWith("more than half", StringComparison.Ordinal)) is { } floor)
        {
            findings.Add(new Finding
            {
                Kind = "under-floor",
                Text = "Most verticals are smaller than the floor: a feature here is one file of a use case, not a module.",
                Do = "run again with --group-by folder, so that a feature is a folder.",
                Evidence = [floor],
            });
        }

        if (document.Decisions.Count > 0 && findings.Count < 5)
        {
            findings.Add(new Finding
            {
                Kind = "decisions",
                Text = $"{document.Decisions.Count} decision(s) are yours: the report proposes, it does not choose for you.",
                Evidence = [.. document.Decisions.Take(3)],
            });
        }

        summary.Findings = [.. findings.Take(5)];
        summary.FirstStep = phase.Path.FirstOrDefault() is { } first
            ? new FirstStep { Text = $"phase 1, step {first.Order} of {phase.Path.Count} — what to expect of it is under Phase 1.", Command = first.Command }
            : document.Steps.FirstOrDefault() is { } step
            ? new FirstStep { Text = $"step 1 of {document.Steps.Count}, {step.Title}: {step.Why}." }
            : null;
        return summary;
    }

    private static string Number(double? value) => value is { } v ? v.ToString("0.##", CultureInfo.InvariantCulture) : "—";

    private static string Percent(double? value) => value is { } v ? (v * 100).ToString("0.0", CultureInfo.InvariantCulture) + " %" : "—";
}
