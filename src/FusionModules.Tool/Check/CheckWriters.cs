using System.Globalization;
using System.Text.Json.Nodes;

namespace FusionModules.Tool.Check;

/// <summary>The check as a pull request reads it: Markdown for a comment or a job summary, SARIF for annotations on the lines.</summary>
internal static class CheckWriters
{
    public static void Markdown(TextWriter writer, CheckReport report)
    {
        var errors = report.Findings.Count(f => f.Severity == "error");
        var warnings = report.Findings.Count(f => f.Severity == "warning");
        writer.WriteLine($"## Architecture check: {(report.Passed ? "passed" : "failed")}");
        writer.WriteLine();
        writer.WriteLine($"{report.Level} against the baseline{(report.BaselineCommit is { } c ? $" of {c}" : "")}: {Count(errors, "error")}, {Count(warnings, "warning")}; "
            + $"{Count(report.Added.Count, "dependency", "dependencies")} added, {report.Removed.Count} removed.");
        writer.WriteLine();

        foreach (var finding in report.Findings.OrderBy(f => f.Severity == "error" ? 0 : 1))
        {
            writer.WriteLine($"- **{(finding.Severity == "error" ? "Error" : "Warning")}** ({finding.Rule}): {finding.Text}");
            foreach (var dependency in finding.Dependencies)
            {
                Places(writer, dependency, "  ");
            }
        }

        if (report.Findings.Count > 0)
        {
            writer.WriteLine();
        }

        if (report.Libraries is { } libraries)
        {
            writer.WriteLine("### Libraries with another user");
            writer.WriteLine();
            foreach (var change in libraries)
            {
                writer.WriteLine($"- {change.Text}");
                foreach (var place in change.Places.Concat(change.UsedAt))
                {
                    writer.WriteLine($"  - `{place.File}:{place.Line.ToString(CultureInfo.InvariantCulture)}`");
                }
            }

            writer.WriteLine();
            writer.WriteLine("No fault in itself: contracts and common code are there to be shared. Look whether the new user reaches a module's data or rules past the module.");
            writer.WriteLine();
        }

        writer.WriteLine("| Measure | Baseline | Now | Δ |");
        writer.WriteLine("|---|---:|---:|---:|");
        foreach (var m in report.Measures)
        {
            var share = m.Name is "coupling" or "cohesiveLinks" or "propagationCost";
            string Value(double? v) => v is not { } x ? "–" : share ? (x * 100).ToString("0.00", CultureInfo.InvariantCulture) + " %" : x.ToString("0", CultureInfo.InvariantCulture);
            var delta = m.Before is { } b && m.After is { } a ? a - b : (double?)null;
            var d = delta is not { } dd ? "" : dd == 0 ? "0" : (dd > 0 ? "+" : "") + (share ? (dd * 100).ToString("0.00", CultureInfo.InvariantCulture) + " pp" : dd.ToString("0", CultureInfo.InvariantCulture));
            writer.WriteLine($"| {m.Name} | {Value(m.Before)} | {Value(m.After)} | {d} |");
        }

        if (report.Added.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine("### Dependencies added");
            writer.WriteLine();
            foreach (var dependency in report.Added)
            {
                writer.WriteLine($"- {dependency.From} → {dependency.To} ({Count((int)dependency.Links, "link")})");
                Places(writer, dependency, "  ");
            }
        }

        if (report.Removed.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine("### Dependencies removed");
            writer.WriteLine();
            foreach (var dependency in report.Removed)
            {
                writer.WriteLine($"- {dependency.From} → {dependency.To}");
            }
        }

        foreach (var note in report.Notes)
        {
            writer.WriteLine();
            writer.WriteLine($"> {note}");
        }
    }

    /// <summary>On the console, where the report went to files.</summary>
    public static void Summary(TextWriter writer, CheckReport report)
    {
        var libraries = report.Libraries ?? [];
        writer.WriteLine($"Architecture check {(report.Passed ? "passed" : "failed")}: {Count(report.Findings.Count(f => f.Severity == "error"), "error")}, {Count(report.Findings.Count(f => f.Severity == "warning"), "warning")}, "
            + $"{Count(report.Added.Count, "dependency", "dependencies")} added{(libraries.Count > 0 ? $", {Count(libraries.Select(l => l.Library).Distinct(StringComparer.Ordinal).Count(), "library", "libraries")} with another user" : "")}.");
        foreach (var finding in report.Findings)
        {
            writer.WriteLine($"  {finding.Severity}: {finding.Text}");
        }

        foreach (var change in libraries)
        {
            writer.WriteLine($"  note: {change.Text}");
            foreach (var place in change.Places.Concat(change.UsedAt))
            {
                writer.WriteLine($"    {place.File}:{place.Line.ToString(CultureInfo.InvariantCulture)}");
            }
        }
    }

    private static void Places(TextWriter writer, DependencyChange dependency, string indent)
    {
        foreach (var place in dependency.Places)
        {
            writer.WriteLine($"{indent}- `{place.File}:{place.Line.ToString(CultureInfo.InvariantCulture)}`");
        }

        if (dependency.PlacesTotal > dependency.Places.Count)
        {
            writer.WriteLine($"{indent}- and {dependency.PlacesTotal - dependency.Places.Count} more place(s)");
        }
    }

    private static string Count(int n, string one, string? many = null) => $"{n} {(n == 1 ? one : many ?? one + "s")}";

    /// <summary>
    /// SARIF 2.1.0: one result per finding, at each place of its dependencies — where a pull request annotates the line
    /// that added it. A threshold has no line: a result without a location, which a summary still lists.
    /// </summary>
    public static string Sarif(CheckReport report)
    {
        var rules = new JsonArray(
            Rule("new-cycle", "No new dependency cycle", "A dependency between modules that puts them in a cycle, or makes one larger, than the baseline has."),
            Rule("forbidden", "No forbidden dependency", "A dependency the configuration (.fusionmodules/check.json, forbid) does not allow."),
            Rule("threshold", "Measures within their thresholds", "A measure of the level outside the limits the configuration sets."),
            Rule("library-user", "A library with another user", "A library of one module that another uses now, or a shared one with one more user: a note, not a failure."));
        var results = new JsonArray();
        foreach (var finding in report.Findings)
        {
            results.Add(Result(finding.Rule, finding.Severity == "error" ? "error" : "warning", finding.Text, finding.Dependencies.SelectMany(d => d.Places)));
        }

        foreach (var change in report.Libraries ?? [])
        {
            results.Add(Result("library-user", "note", change.Text, change.Places.Concat(change.UsedAt)));
        }

        var sarif = new JsonObject
        {
            ["$schema"] = "https://json.schemastore.org/sarif-2.1.0.json",
            ["version"] = "2.1.0",
            ["runs"] = new JsonArray(new JsonObject
            {
                ["tool"] = new JsonObject
                {
                    ["driver"] = new JsonObject
                    {
                        ["name"] = "dotnet-modules check",
                        ["version"] = report.Tool,
                        ["informationUri"] = "https://github.com/gandjustas/FusionModules/blob/master/docs/check.md",
                        ["rules"] = rules,
                    },
                },
                ["results"] = results,
            }),
        };
        return sarif.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }) + "\n";
    }

    private static JsonObject Result(string rule, string level, string text, IEnumerable<CodePlace> places)
    {
        var locations = new JsonArray();
        foreach (var place in places)
        {
            locations.Add(new JsonObject
            {
                ["physicalLocation"] = new JsonObject
                {
                    ["artifactLocation"] = new JsonObject { ["uri"] = place.File, ["uriBaseId"] = "%SRCROOT%" },
                    ["region"] = new JsonObject { ["startLine"] = Math.Max(1, place.Line) },
                },
            });
        }

        var result = new JsonObject
        {
            ["ruleId"] = rule,
            ["level"] = level,
            ["message"] = new JsonObject { ["text"] = text },
        };
        if (locations.Count > 0)
        {
            result["locations"] = locations;
        }

        return result;
    }

    private static JsonObject Rule(string id, string name, string description) => new()
    {
        ["id"] = id,
        ["name"] = name,
        ["shortDescription"] = new JsonObject { ["text"] = description },
        ["helpUri"] = $"https://github.com/gandjustas/FusionModules/blob/master/docs/check.md#{id}",
    };
}
