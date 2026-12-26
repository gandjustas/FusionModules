using System.Text.Json.Serialization;

using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FusionModules.Tool.Modularize;

/// <summary>A finding of phase 1 about the modules the solution already has.</summary>
internal sealed record PhaseOneCheck(string Kind, string Where, string What);

/// <summary>A command of the path to one host, and what it should show.</summary>
internal sealed record PhaseOneStep(int Order, string Command, List<string> Expect);

/// <summary>Phase 1 (design.md section 2): what kind of solution this is, and the way to one host.</summary>
internal sealed class PhaseOne
{
    /// <summary>libraries | services | converted-services | one-host-with-modules | one-host-without-modules</summary>
    public required string Kind { get; init; }

    public required List<string> Programs { get; init; }

    public required List<string> Modules { get; init; }

    public required List<string> Clients { get; init; }

    /// <summary>Beside one host with modules, the programs that load none: a sample receiver, a worker. No host for modules.</summary>
    [JsonIgnore]
    public List<string> Apart { get; init; } = [];

    /// <summary>Whether phase 1 has work before phase 2: hosts to join, or modules that are not activated or validated.</summary>
    public bool Needed => Kind is "services" or "converted-services" || Checks.Count > 0;

    public List<PhaseOneCheck> Checks { get; } = [];

    /// <summary>What one host composing the services would say, when the inventory probed them.</summary>
    public TopologyDocument? Topology { get; set; }

    public List<PhaseOneStep> Path { get; } = [];

    public List<string> Notes { get; } = [];
}

/// <summary>
/// The kind of a solution and phase 1's work. Several services are two programs or more that do not load
/// one set of modules (a web app and its migrator are one application); the path is convert, then join,
/// with the markers topology predicts. One host with modules is checked: each module it references is
/// loaded (the inventory says what the host loaded), and the host validates them (MOD0012).
/// </summary>
internal static class PhaseOnes
{
    public static PhaseOne Of(ConstructionFacts facts, string? host)
    {
        var (analysis, graph) = (facts.Analysis, facts.Graph);
        var inventory = analysis.Inventory;
        var programs = graph.Mains.Keys.Where(p => !facts.Clients.Contains(p)).Order(StringComparer.Ordinal).ToList();
        var modules = graph.Projects.Values.Where(p => p.IsModule).Select(p => p.Name).Order(StringComparer.Ordinal).ToList();
        var moduleSet = modules.ToHashSet(StringComparer.Ordinal);
        // A program whose only entry is its Main that reaches only what a program with other entries reaches is part of that
        // application — a web app's migrator or seeder (the mig fixture of the review: Web and Migrator over Core were "services").
        var reached = programs.ToDictionary(p => p, p => Reached(graph, p), StringComparer.Ordinal);
        var withEntries = facts.Entries.Where(e => e.Kind != "main").Select(e => e.Project).ToHashSet(StringComparer.Ordinal);
        // A web program that reaches no project but its own shares nothing with any: a reverse proxy, whose routes are its settings
        // (run-aspnetcore's YARP gateway was "a migrator, a seeder" of Basket's), is a service of its own.
        var web = inventory.Projects.Where(p => Analyzer.KindOf(inventory, p) == "web").Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        var partOf = programs.Where(p => !withEntries.Contains(p) && !(web.Contains(p) && reached[p].All(x => x == p)))
            .Select(p => (Program: p, Host: programs.FirstOrDefault(h => h != p && withEntries.Contains(h) && reached[p].All(x => x == p || reached[h].Contains(x)))))
            .Where(x => x.Host is not null).ToList();
        var hosts = programs.Where(p => partOf.All(x => x.Program != p)).ToList();
        // The modules the projects draw count as the modules they are to be: a modular monolith with a service taken out of it is a
        // host and a program beside it, not two services to join (found on Confab).
        var drawn = analysis.Drawn is { } composition ? composition.Modules.Where(m => !graph.Mains.ContainsKey(m)).Union(moduleSet, StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal) : moduleSet;
        var loads = hosts.ToDictionary(p => p, p => string.Join(",", reached[p].Where(drawn.Contains).Order(StringComparer.Ordinal)), StringComparer.Ordinal);
        // One host with modules and programs that load none: the services are joined already, and what is beside them is an application
        // of its own (found on the joined eShop: its WebhookClient made the host and its seven modules "2 services, none a module yet").
        var modular = hosts.Where(p => loads[p].Length > 0).ToList();
        List<string> apart = modular.Count == 1 && !moduleSet.Contains(modular[0]) ? [.. hosts.Where(p => p != modular[0])] : [];
        var kind = programs.Count == 0 ? "libraries"
            : apart.Count > 0 ? modules.Count > 0 ? "one-host-with-modules" : "one-host-without-modules"
            : loads.Values.Distinct(StringComparer.Ordinal).Count() > 1 || (hosts.Count > 1 && loads.Values.All(l => l.Length == 0))
                ? hosts.All(moduleSet.Contains) ? "converted-services" : "services"
            : modules.Count > 0 ? "one-host-with-modules" : "one-host-without-modules";
        var phase = new PhaseOne { Kind = kind, Programs = programs, Modules = modules, Clients = [.. facts.Clients.Order(StringComparer.Ordinal)], Apart = apart };
        foreach (var client in phase.Clients)
        {
            phase.Notes.Add($"{client}: a client program, not a host for modules; its entries seed no module");
        }

        foreach (var program in apart)
        {
            phase.Notes.Add($"{program}: a program that loads no module, beside {modular[0]} — it stays a process of its own; to make it a module of {modular[0]}, run convert and join for it first");
        }

        foreach (var (program, of) in partOf)
        {
            phase.Notes.Add($"{program}: a program whose only entry is its Main, and that reaches only what {of} reaches — part of {of}'s application (a migrator, a seeder), not a service of its own");
        }

        var solution = inventory.Input?.Path is { Length: > 0 } input ? input : ".";
        var stem = System.IO.Path.GetFileNameWithoutExtension(solution);
        var hostName = host ?? (stem is { Length: > 0 } && stem != "." ? stem : "App") + ".Host";
        switch (kind)
        {
            case "libraries":
                phase.Notes.Add("no program: a modular monolith is an application, and there is none to modularize");
                break;
            case "services" or "converted-services":
                Services(phase, inventory, solution, hostName, host is null, kind == "services");
                break;
            case "one-host-with-modules":
                Checks(phase, facts, moduleSet);
                break;
            default:
                phase.Notes.Add("no module yet: the first step of phase 2 introduces FusionModules (the package, ValidateModules, the activation of each module)");
                break;
        }

        return phase;
    }

    private static void Services(PhaseOne phase, InventoryDocument inventory, string solution, string host, bool hostProposed, bool convert)
    {
        var probed = inventory.Hosts.Count(h => h.Runtime?.Services is not null);
        if (probed >= 2)
        {
            var report = Topology.Preview(inventory, []);
            phase.Topology = TopologyDocument.Of(inventory.Input?.Path ?? solution, report);
        }
        else
        {
            phase.Notes.Add("the inventory probed fewer than two hosts: topology not previewed; take the inventory with its hosts started to see what one host would say");
        }

        var order = 1;
        if (convert)
        {
            // convert takes only the services that reference FusionModules (docs/reference/convert.md, "What a run does"): found on the original eShop.
            var without = phase.Programs.Where(program => inventory.Projects.FirstOrDefault(p => p.Name == program) is not { } project
                || !project.PackageReferences.Any(r => r.Id.Equals("FusionModules", StringComparison.OrdinalIgnoreCase))).ToList();
            if (without.Count > 0)
            {
                var central = CentralPackages.For(inventory.Root).On;
                phase.Path.Add(new PhaseOneStep(order++, $"add <PackageReference Include=\"FusionModules\" /> to {string.Join(", ", without)}",
                    [central ? "central package management: also <PackageVersion Include=\"FusionModules\" Version=\"…\" /> in Directory.Packages.props (NU1010 without it)" : "a Version on each reference",
                     "convert takes a service only when its project references FusionModules; one left without it stays out of join"]));
            }

            phase.Path.Add(new PhaseOneStep(order++, $"dotnet modules convert {solution} --dry-run", Expected(phase.Topology)));
            phase.Path.Add(new PhaseOneStep(order++, $"dotnet modules convert {solution}", ["exit code 1 while MODULE-JOIN markers are left: resolve each, run again until exit code 0"]));
        }

        phase.Path.Add(new PhaseOneStep(order++, $"dotnet modules join {solution} --host {host}",
            [.. phase.Topology?.Collisions?.ConfigurationKeys.Count > 0 ? ["exit code 2, nothing written: a configuration key with two values (problem key-conflict) — give it one value or move each under a section first"] : Array.Empty<string>(),
             "join-* markers where the programs differ: resolve each", .. hostProposed ? [$"{host} is a proposed name: the choice of the host is yours (--host)"] : Array.Empty<string>()]));
        phase.Path.Add(new PhaseOneStep(order, $"dotnet modules modularize {solution}", ["one host: phase 2 runs on the joined solution"]));
    }

    /// <summary>What convert will do and leave, by what topology found (design.md section 2): a prediction that --dry-run checks.</summary>
    internal static List<string> Expected(TopologyDocument? topology)
    {
        if (topology?.Collisions is not { } c)
        {
            return ["the markers convert writes: topology was not previewed, so none is predicted"];
        }

        var expect = new List<string>();
        void Add(int count, string what)
        {
            if (count > 0)
            {
                expect.Add($"{count} × {what}");
            }
        }

        Add(c.Services.Count(s => s.ByModules), "service-collision: edited where the registration is direct, a marker where it is a factory or an enumeration");
        Add(c.EndpointNames.Count, "endpoint-name: edited where the name is a literal, nameof or a constant, else a marker");
        Add(c.Services.Count(s => !s.ByModules), "join problem program/service-collision: choose the host's registration");
        Add(c.Routes.Count(r => !r.SharedHandler), "route-collision marker: a prefix");
        Add(c.Routes.Count(r => r.SharedHandler), "shared handler: join maps it once");
        Add(c.TypeNames.Count, "one type name from two assemblies: a line, yours to decide (share one or rename)");
        Add(c.ConfigurationKeys.Count, "settings-key edit where the module's code reads the key; else join's key-conflict (exit code 2)");
        Add(c.DbContexts.Count, "MOD0016 (without --keep-contexts) and a shared-table marker: who owns the table");
        Add(c.HealthChecks.Count, "health check names: convert names those it finds in the service's code");
        Add(c.AuthenticationSchemes.Count, "auth-scheme edit, and join-default-scheme");
        if (expect.Count == 0)
        {
            expect.Add("nothing collides: convert should leave no marker of collisions");
        }

        return expect;
    }

    private static void Checks(PhaseOne phase, ConstructionFacts facts, HashSet<string> modules)
    {
        var (analysis, graph) = (facts.Analysis, facts.Graph);
        var assemblies = graph.Projects.Values.ToDictionary(p => p.Name, p => p.AssemblyName, StringComparer.Ordinal);
        foreach (var program in phase.Programs)
        {
            var referenced = Reached(graph, program).Where(modules.Contains).Where(m => m != program).Order(StringComparer.Ordinal).ToList();
            if (referenced.Count == 0)
            {
                continue;
            }

            var host = analysis.Inventory.Hosts.FirstOrDefault(h => string.Equals(Names.ProjectOf(analysis.Inventory, h.Project), program, StringComparison.Ordinal));
            if (host?.Runtime?.Modules is { } loaded)
            {
                var names = loaded.Select(m => m.Assembly).OfType<string>().ToHashSet(StringComparer.Ordinal);
                foreach (var module in referenced.Where(m => !names.Contains(assemblies[m])))
                {
                    phase.Checks.Add(new PhaseOneCheck("module-not-activated", program,
                        $"{module} is referenced and not loaded: the build is green and its endpoints are gone — add {assemblies[module]} to ASPNETCORE_HOSTINGSTARTUPASSEMBLIES (launchSettings.json, compose, AppHost) or UseSetting in the program"));
                }
            }
            else
            {
                phase.Notes.Add($"{program}: not probed — whether it loads {string.Join(", ", referenced)} is not checked");
            }

            if (analysis.Sources.FirstOrDefault(s => s.Name == program) is { } source && !Calls(source, "ValidateModules"))
            {
                phase.Checks.Add(new PhaseOneCheck("validate-modules-missing", program, "the host does not call ValidateModules (MOD0012): a module that is not loaded goes unnoticed"));
            }
        }
    }

    /// <summary>Whether the project's own source calls a method of this name.</summary>
    internal static bool Calls(SourceProject project, string method) =>
        project.Files.Where(f => !f.Value.Generated).Any(f => f.Key.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>().Any(i => i.Expression switch
        {
            MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText == method,
            IdentifierNameSyntax name => name.Identifier.ValueText == method,
            _ => false,
        }));

    /// <summary>The projects a project's references reach, itself included.</summary>
    internal static HashSet<string> Reached(CodeGraph graph, string project)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<string>([project]);
        while (stack.TryPop(out var current))
        {
            if (seen.Add(current))
            {
                foreach (var reference in graph.Projects.TryGetValue(current, out var p) ? p.References : [])
                {
                    stack.Push(reference);
                }
            }
        }

        return seen;
    }
}
