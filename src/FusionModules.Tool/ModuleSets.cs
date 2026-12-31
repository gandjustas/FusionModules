using System.Text.Json.Serialization;
using FusionModules.Tool.Probe;

namespace FusionModules.Tool;

/// <summary>
/// <c>dotnet modules topology --modules</c>: the modules of the solution as a deployment chooses them, by name. What a chosen set lacks,
/// and the smallest set each module works in — read from the code, before anyone starts a host with it.
/// </summary>
internal sealed class ModuleSetsReport
{
    public string Kind { get; init; } = "module-sets";

    public int SchemaVersion { get; init; } = 1;

    public string Tool { get; init; } = Program.Version;

    /// <summary>The inventory read, where one was given.</summary>
    public string? Inventory { get; set; }

    /// <summary>The set asked about; absent when every module is.</summary>
    public ChosenSet? Set { get; set; }

    /// <summary>Each module and the smallest set it works in; absent for a chosen set.</summary>
    public List<ModuleSet>? Modules { get; set; }

    /// <summary>What the hosts' own code takes of modules: a page that does not work without one, and no reason for the host not to start.</summary>
    public List<Requirement> Hosts { get; set; } = [];

    /// <summary>What modules take and do without: nothing asks for the module that gives it.</summary>
    public List<Requirement> Optional { get; set; } = [];

    public List<string> Notes { get; set; } = [];

    public string Serialize() => System.Text.Json.JsonSerializer.Serialize(this, JsonFormat.Options) + "\n";

    [JsonIgnore]
    public bool Lacks => Set is { Missing.Count: > 0 };
}

internal sealed class ChosenSet
{
    public List<string> Modules { get; set; } = [];

    /// <summary>What the set does not give: what its own modules need first, then what the modules that complete it need in turn.</summary>
    public List<Requirement> Missing { get; set; } = [];

    /// <summary>The smallest set that has these modules and lacks nothing.</summary>
    public List<string> Complete { get; set; } = [];

    /// <summary><see cref="Complete"/> as the deployment writes it.</summary>
    public string HostingStartupAssemblies { get; set; } = "";
}

internal sealed class ModuleSet
{
    public string Module { get; set; } = "";

    /// <summary>The smallest set, the module itself among them.</summary>
    public List<string> Set { get; set; } = [];

    public string HostingStartupAssemblies { get; set; } = "";

    /// <summary>Why it is no smaller.</summary>
    public List<Requirement> Because { get; set; } = [];
}

/// <summary>A module, or a host's project, needs one of others: what for, and what happens without it.</summary>
internal sealed class Requirement
{
    public string By { get; set; } = "";

    /// <summary>The modules that give it: any one will do.</summary>
    public List<string> AnyOf { get; set; } = [];

    public List<RequirementReason> Reasons { get; set; } = [];
}

internal sealed class RequirementReason
{
    /// <summary>types: the module's own project uses that module's; service; entity.</summary>
    public string Kind { get; set; } = "";

    /// <summary>The service or the entity; absent for types.</summary>
    public string? Name { get; set; }

    /// <summary>When it fails without: startup | resolve | query.</summary>
    public string Fails { get; set; } = "";

    /// <summary>For a service: whether a host of the inventory had it registered; absent without a probed host.</summary>
    public bool? Registered { get; set; }

    /// <summary>For a service: where the source registers it; absent where it is known by who implements it alone.</summary>
    public List<string>? RegisteredAt { get; set; }

    [JsonIgnore]
    public bool ClassElsewhere { get; set; }

    public List<string> Places { get; set; } = [];

    [JsonIgnore]
    public bool OnlyTaken { get; set; }

    [JsonIgnore]
    public string Text => (Kind switch
    {
        "types" => "does not start without it: it uses its types",
        "service" => $"{(OnlyTaken ? "takes" : "calls")} {Name}, and fails when it is resolved",
        _ => $"queries {Name}, and the query fails: nothing else puts it in the model",
    }) + (Registered == false ? " (no host of the inventory registers it)" : "") + (Places.Count > 0 ? $" — {Places[0]}" : "")
        + (ClassElsewhere && RegisteredAt is [var at, ..] ? $"; registered in {at}{(RegisteredAt.Count > 1 ? $" and {RegisteredAt.Count - 1} more" : "")}" : "");
}

internal static class ModuleSets
{
    /// <summary>States of the search for the smallest set; past them the choice between modules that give the same is the first by name.</summary>
    private const int MostStates = 5000;

    /// <param name="chosen">The modules asked about, by project or by assembly name; empty for a report of each.</param>
    public static ModuleSetsReport Of(Analysis analysis, IReadOnlyCollection<string> chosen)
    {
        if (analysis.Composition is not { } composition)
        {
            throw new InventoryInputException(
                "--modules needs a solution with two modules or more, each a project with a ModuleBase: " +
                (analysis.Graph.Projects.Values.FirstOrDefault(p => p.IsModule) is { } one ? $"{one.Name} is the only one here." : "there is none here."));
        }

        var graph = analysis.Graph;
        string Assembly(string module) => graph.Projects[module].AssemblyName is { Length: > 0 } assembly ? assembly : module;

        // A host that is a module itself is in every deployment of it: nobody writes its name, and nobody lacks what it gives.
        var always = composition.Hosts.Keys.Where(h => composition.Modules.Contains(h) && composition.References.All(r => r.To != h)).ToHashSet(StringComparer.Ordinal);
        var needs = ModulesMeasure.Needs(analysis, composition);
        var startsWith = ModulesMeasure.StartsWith(graph, composition);
        var required = composition.Modules.ToDictionary(m => m, m => Required(m, needs.GetValueOrDefault(m) ?? [], startsWith), StringComparer.Ordinal);
        string Startup(IEnumerable<string> set) => string.Join(';', set.Where(m => !always.Contains(m)).Select(Assembly));

        var report = new ModuleSetsReport();
        // A test project and an app host left out are no news here: neither gives a deployment anything.
        report.Notes.AddRange(analysis.Notes.Where(n => !n.Contains(" is left out: a test project", StringComparison.Ordinal) && !n.Contains(" is left out: an Aspire app host", StringComparison.Ordinal)));
        var hostNeeds = ModulesMeasure.HostNeeds(analysis, composition).Where(h => InAHostOfModules(h.Key))
            .SelectMany(h => Required(h.Key, h.Value, [])).Concat(always.SelectMany(h => required[h])).ToList();
        if (chosen.Count == 0)
        {
            report.Modules = [];
            foreach (var module in composition.Modules.Where(m => !always.Contains(m)))
            {
                var set = Complete([module]);
                report.Modules.Add(new ModuleSet
                {
                    Module = module,
                    Set = set,
                    HostingStartupAssemblies = Startup(set),
                    Because = [.. InOrder([module], set).SelectMany(m => required[m])],
                });
            }

            report.Hosts = hostNeeds;
            report.Optional = OptionalOf(composition.Modules);
            return report;
        }

        List<string> modules = [.. chosen.Select(name =>
            composition.Modules.FirstOrDefault(m => string.Equals(m, name, StringComparison.OrdinalIgnoreCase) || string.Equals(Assembly(m), name, StringComparison.OrdinalIgnoreCase))
            ?? throw new InventoryInputException($"No module '{name}' here. The modules: {string.Join(", ", composition.Modules.Select(Assembly))}.")).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        var complete = Complete(modules);
        report.Set = new ChosenSet
        {
            Modules = modules,
            Missing = [.. InOrder(modules, complete).SelectMany(m => required[m]).Where(r => !Met(r, modules))],
            Complete = complete,
            HostingStartupAssemblies = Startup(complete),
        };
        report.Hosts = [.. hostNeeds.Where(r => !Met(r, complete))];
        report.Optional = [.. OptionalOf(modules).Where(r => !Met(r, complete))];
        return report;

        bool Met(Requirement requirement, ICollection<string> set) => requirement.AnyOf.Any(m => always.Contains(m) || set.Contains(m));

        // A program that runs no module has nobody to give it theirs: what it calls is over the network, or not at all.
        bool InAHostOfModules(string project) =>
            composition.Hosts.ContainsKey(project) || composition.Projects[project].UsedBy.Any(composition.Hosts.ContainsKey);

        List<Requirement> OptionalOf(IEnumerable<string> of) =>
            [.. of.SelectMany(m => (needs.GetValueOrDefault(m) ?? []).Where(n => n.Optional == true).Select(n => new Requirement { By = m, AnyOf = n.ProvidedBy, Reasons = [Reason(n)] }))];

        // The modules asked about, then what they need, then what those do: the order a reader asks why in.
        List<string> InOrder(List<string> from, List<string> set)
        {
            var order = new List<string>(from);
            for (var i = 0; i < order.Count; i++)
            {
                order.AddRange(required[order[i]].SelectMany(r => r.AnyOf).Where(m => set.Contains(m) && !order.Contains(m)).Distinct(StringComparer.Ordinal).ToList());
            }

            return order;
        }

        List<string> Complete(List<string> from)
        {
            List<string>? best = null;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var limited = false;
            Try(new SortedSet<string>(from, StringComparer.Ordinal));
            if (limited)
            {
                report.Notes.Add($"The set of {string.Join(", ", from)} may not be the smallest: too many modules give the same to try each.");
            }

            return best!;

            void Try(SortedSet<string> set)
            {
                // What has one giver is no choice.
                for (var grown = true; grown;)
                {
                    grown = false;
                    foreach (var only in set.SelectMany(m => required[m]).Where(r => r.AnyOf.Count == 1 && !Met(r, set)).Select(r => r.AnyOf[0]).ToList())
                    {
                        grown |= set.Add(only);
                    }
                }

                if ((best is not null && set.Count >= best.Count) || !seen.Add(string.Join('\n', set)))
                {
                    return;
                }

                if (set.SelectMany(m => required[m]).FirstOrDefault(r => !Met(r, set)) is not { } choice)
                {
                    best = [.. set];
                    return;
                }

                foreach (var giver in choice.AnyOf)
                {
                    Try(new SortedSet<string>(set, StringComparer.Ordinal) { giver });
                    if (seen.Count > MostStates)
                    {
                        limited = true;
                        return;
                    }
                }
            }
        }
    }

    /// <summary>What a module needs, one requirement for each set of modules that would do: the types first, for they stop the start.</summary>
    private static List<Requirement> Required(string by, List<ModuleNeed> needs, Dictionary<(string From, string To), List<string>> startsWith)
    {
        var reasons = startsWith.Where(s => s.Key.From == by).OrderBy(s => s.Key.To, StringComparer.Ordinal)
            .Select(s => (AnyOf: (List<string>)[s.Key.To], Reason: new RequirementReason { Kind = "types", Fails = "startup", Places = s.Value }))
            .Concat(needs.Where(n => n.Optional != true).Select(n => (AnyOf: n.ProvidedBy, Reason: Reason(n))));
        return [.. reasons.GroupBy(r => string.Join('\n', r.AnyOf), StringComparer.Ordinal)
            .Select(g => new Requirement { By = by, AnyOf = g.First().AnyOf, Reasons = [.. g.Select(r => r.Reason)] })];
    }

    private static RequirementReason Reason(ModuleNeed need) =>
        new() { Kind = need.Kind, Name = need.Name, Fails = need.Kind == "service" ? "resolve" : "query", Registered = need.Registered, RegisteredAt = need.RegisteredAt, ClassElsewhere = need.ClassElsewhere, Places = need.Places, OnlyTaken = need.OnlyTaken };

    public static void Write(TextWriter writer, ModuleSetsReport report)
    {
        if (report.Set is { } set)
        {
            var name = string.Join(", ", set.Modules);
            if (set.Missing.Count == 0)
            {
                writer.WriteLine($"{name}: nothing is missing that the code shows.");
            }
            else
            {
                writer.WriteLine($"{name}: {ComparisonResult.Count(set.Missing.Select(r => string.Join('\n', r.AnyOf)).Distinct(StringComparer.Ordinal).Count(), "module")} missing.");
                writer.WriteLine();
                foreach (var missing in set.Missing.GroupBy(r => string.Join(" or ", r.AnyOf), StringComparer.Ordinal))
                {
                    writer.WriteLine($"  {missing.Key}");
                    Reasons(writer, missing);
                }

                writer.WriteLine();
                writer.WriteLine($"Complete: HOSTINGSTARTUPASSEMBLIES={set.HostingStartupAssemblies}");
                Choices(writer, "", set.Missing, set.Complete);
            }
        }

        foreach (var module in (report.Modules ?? []).OrderBy(m => m.Because.Count > 0))
        {
            writer.WriteLine($"{module.Module}: {(module.Set.Count == 1 ? "works alone" : $"with {string.Join(", ", module.Set.Where(m => m != module.Module))}")}");
            // Those that work alone one under another; the others apart.
            if (module.Because.Count > 0)
            {
                foreach (var because in module.Because.GroupBy(r => string.Join(" or ", r.AnyOf), StringComparer.Ordinal))
                {
                    writer.WriteLine($"  {because.Key}");
                    Reasons(writer, because);
                }

                writer.WriteLine($"  HOSTINGSTARTUPASSEMBLIES={module.HostingStartupAssemblies}");
                Choices(writer, "  ", module.Because, module.Set);
                writer.WriteLine();
            }
        }

        Section(writer, report.Set is null ? "The hosts' own code takes these from modules; where one is left out, the pages that use it fail:" : "The host starts, but its own code fails where it takes these:", report.Hosts);
        Section(writer, "Taken where there is one, and done without otherwise:", report.Optional);
        if (report.Notes.Count > 0)
        {
            writer.WriteLine();
            foreach (var note in report.Notes)
            {
                writer.WriteLine($"Note: {note}");
            }
        }
    }

    /// <summary>Where several modules give the same, the set has one of them, and which is right only the deployment knows: a call in the process, or one over HTTP.</summary>
    private static void Choices(TextWriter writer, string indent, List<Requirement> requirements, List<string> set)
    {
        foreach (var choice in requirements.Where(r => r.AnyOf.Count > 1).DistinctBy(r => string.Join('\n', r.AnyOf), StringComparer.Ordinal))
        {
            writer.WriteLine($"{indent}{string.Join(", ", choice.AnyOf.Where(set.Contains))} is one choice; {string.Join(" or ", choice.AnyOf.Where(m => !set.Contains(m)))} would do too.");
        }
    }

    private static void Section(TextWriter writer, string title, List<Requirement> requirements)
    {
        if (requirements.Count == 0)
        {
            return;
        }

        writer.WriteLine();
        writer.WriteLine(title);
        foreach (var requirement in requirements.OrderBy(r => string.Join(" or ", r.AnyOf), StringComparer.Ordinal).ThenBy(r => r.By, StringComparer.Ordinal))
        {
            writer.WriteLine($"  {string.Join(" or ", requirement.AnyOf)}: {requirement.By} — {string.Join(", ", requirement.Reasons.Select(r => r.Name ?? "its types"))}");
        }
    }

    private static void Reasons(TextWriter writer, IEnumerable<Requirement> requirements)
    {
        foreach (var requirement in requirements)
        {
            // It does not start: what would fail later is in the JSON.
            foreach (var reason in requirement.Reasons.Where(r => r.Kind == "types" || requirement.Reasons.All(other => other.Kind != "types")))
            {
                writer.WriteLine($"    {requirement.By} {reason.Text}");
            }
        }
    }
}
