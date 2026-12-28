namespace FusionModules.Tool.Modularize;

/// <summary>
/// The steps from the code as it is to a variant. One step a module: libraries first, then horizontal
/// modules, then verticals — what a module names exists when it moves — then the contracts and the
/// dependencies to turn around. Each step says the project, the declarations with their lines, the
/// packages, the scans, the visibility, the activation and the tests it needs: the defects the stage-A
/// probes found in improve's prose (design.md section 7) are fields here.
/// </summary>
internal static class Steps
{
    private static readonly string[] Verifications =
    [
        "dotnet build <solution>",
        "dotnet modules inventory <solution> -o after.json && dotnet modules compare before.json after.json",
        "dotnet test <solution>",
        "dotnet modules modularize <solution> --variant <id><options>",
    ];

    private static readonly string[] KindOrder = ["library", "horizontal-module", "vertical"];

    /// <summary>The oldest framework FusionModules targets (src/FusionModules/FusionModules.csproj).</summary>
    internal const string LeastFramework = "net8.0";

    /// <summary>The rules FusionModules reports as Info: suggestions the migration acts on, which a repository raising every diagnostic to error turns into failures.</summary>
    private static readonly string[] InfoRules = ["MOD0015", "MOD0016"];

    public static StepPlan Of(ConstructionFacts facts, Variant variant, VariantMeasures measures, PhaseOne phase, Repository? repository = null, string rerun = "")
    {
        var graph = facts.Graph;
        var declarations = Declarations.Of(facts.Analysis);
        var solution = facts.Analysis.Inventory.Input?.Path is { Length: > 0 } input ? System.IO.Path.GetFileName(input) : "<solution>";
        var solutionDirectory = facts.Analysis.Inventory.Input?.Path is { Length: > 0 } inputPath ? System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(inputPath)) : null;
        var naming = AssemblyNaming.Of(facts.Analysis);
        var steps = new List<Step>();
        var verify = Verifications.Select(v => v.Replace("<solution>", solution, StringComparison.Ordinal).Replace("<id>", variant.Id, StringComparison.Ordinal).Replace("<options>", rerun, StringComparison.Ordinal)).ToList();
        var hosts = phase.Programs.Except(phase.Apart, StringComparer.Ordinal).ToList();
        repository ??= Repository.Read(facts.Analysis.Inventory.Root);
        var central = repository.Central;

        var modules = Enumerable.Range(0, variant.Modules.Count).Where(m => variant.Modules[m].Kind != "host")
            .OrderBy(m => Array.IndexOf(KindOrder, variant.Modules[m].Kind)).ThenByDescending(m => measures.Modules[m].Types).ThenBy(m => m).ToList();

        // What a host already has is not asked again: a run after the first step finds the package and the call (found executing
        // the steps on MyWarehouse, where the second run proposed the introduction once more).
        var withoutPackage = hosts.Where(h => !ReferencesFusionModules(facts.Analysis, h)).ToList();
        var withoutValidation = hosts.Where(h => facts.Analysis.Sources.FirstOrDefault(s => s.Name == h) is not { } source || !PhaseOnes.Calls(source, "ValidateModules")).ToList();
        bool NoWebHost(string host) => facts.Analysis.Inventory.Projects.FirstOrDefault(p => p.Name == host) is { } program && Analyzer.KindOf(facts.Analysis.Inventory, program) != "web";
        if (phase.Kind is "one-host-without-modules" or "one-host-with-modules" && withoutPackage.Count + withoutValidation.Count > 0)
        {
            steps.Add(new Step
            {
                Id = "introduce",
                Kind = "introduce",
                Title = $"FusionModules in {string.Join(", ", withoutPackage.Union(withoutValidation, StringComparer.Ordinal))}: {(withoutPackage.Count > 0 ? "the package and the validation" : "the validation")}, nothing moved",
                Why = "a module is loaded only by a host that knows FusionModules; without ValidateModules a module that is not activated goes unnoticed",
                Edits =
                [
                    .. withoutPackage.Select(h => FusionModulesPackage(h, central)),
                    .. withoutValidation.Select(h => new StepEdit { Do = "validate", Project = h, Text = "builder.ValidateModules() on the host's builder, before Build(): WebApplication.CreateBuilder(args).ValidateModules() — an extension on the builder, not on the app; FusionModules generates it into Microsoft.Extensions.Hosting, so no using", Rule = "MOD0012" }),
                    // Found on ClassifiedAds: its worker and its migrator register the modules on a generic host, which loads none.
                    .. withoutPackage.Where(NoWebHost).Select(h => new StepEdit
                    {
                        Do = "web-host",
                        Project = h,
                        Text = "<Project Sdk=\"Microsoft.NET.Sdk.Web\">, and WebApplication.CreateBuilder(args) in place of the generic host's builder",
                        Why = "a module is a hosting startup, and only a web host loads those: a program on a generic host starts without the modules it references. One that is to stay as it is keeps calling the registrations it needs itself, from a library of the module's",
                    }),
                    // Found on fitnet chapter 2: its .editorconfig raises every analyzer diagnostic to error, and MOD0015 and MOD0016 failed the build.
                    .. repository.RaisedToError.Count > 0
                        ? [new StepEdit
                        {
                            Do = "severity",
                            Path = repository.RaisedToError[0].Split(':')[0],
                            Items = [.. InfoRules.Select(rule => $"dotnet_diagnostic.{rule}.severity = suggestion")],
                            Why = $"{string.Join("; ", repository.RaisedToError)} raises every analyzer diagnostic to error: {string.Join(" and ", InfoRules)} are suggestions the steps act on one module at a time, not failures — the lines go right after that one, in its section",
                        }]
                        : Array.Empty<StepEdit>(),
                ],
                Verify = new StepVerify { Commands = verify, MovedAfter = measures.Moved },
            });
        }

        var typesOf = facts.Tops.Where(variant.Of.ContainsKey).GroupBy(t => variant.Of[t]).ToDictionary(g => g.Key, g => g.ToList());
        var unreached = Unreached(facts, declarations);
        var registrations = declarations.RegistrationCalls();
        var placed = new Dictionary<Step, (HashSet<int> Types, string? Home, string Project, bool MadeModule, int Moving)>();
        var heldSteps = new HashSet<Step>();
        var testHosts = SourceScans.TestHosts(facts.Analysis);
        var topLevel = declarations.TopLevel().ToList();
        var rootSpace = facts.RootNamespace;
        var names = ProposedNames(facts, variant);
        var usedSpaces = new HashSet<string>(StringComparer.Ordinal);
        var projectOfId = topLevel.GroupBy(t => t.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Project, StringComparer.Ordinal);
        // Who names each declaration: with the registration calls, and the code alone.
        var namedBy = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var namedByCode = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var (p, n, _, id) in topLevel)
        {
            foreach (var x in declarations.Named(p, n))
            {
                namedBy.GetOrNew(x).Add(id);
            }

            foreach (var x in declarations.Named(p, n, registrations: false))
            {
                namedByCode.GetOrNew(x).Add(id);
            }
        }

        var namedByTests = SourceScans.NamedByTests(facts.Analysis);

        // The contract library: what other modules, the host or code no entry reaches name of a module's types, with what their
        // public face names, moves there whole and stays public; the rest of a module is internal (MOD0001). Found executing the
        // steps on MyWarehouse and fitnet chapter 2, where "→ contract" named no library and the lists left out types MOD0001 found.
        // Code no entry reaches travels with a module when what it names of the verticals is that module's, and it names at least one
        // type the module moves; a horizontal module's, when all it names is the module's. What it names of shared code or of a
        // horizontal module is a library's or a contract then (found on MyWarehouse: the validators name the domain's invariants).
        bool CompanionOf(Companion u, int m)
        {
            var own = typesOf.GetValueOrDefault(m) ?? [];
            var home = measures.Modules[m].Projects;
            return u.Named.Count > 0 && u.Named.Any(t => own.Contains(t) && !home.Contains(graph[t].Project))
                && (variant.Modules[m].Kind == "vertical"
                    ? u.Named.All(t => own.Contains(t) || !(variant.Of.TryGetValue(t, out var x) && variant.Modules[x].Kind == "vertical"))
                    : u.Named.All(own.Contains));
        }

        // The contract library: the one a run before made, or a new one.
        var (contractsName, contractsExist) = ContractsProject(facts, naming);
        // The projects the steps create, each once: two modules proposed under names one project would take are two projects (found on
        // VSA, where four steps created Application.Scheduling, and on eShop, where two created eShop.eShop.WebhookClient).
        var planned = new HashSet<string>([contractsName], StringComparer.OrdinalIgnoreCase);
        var newProjects = new Dictionary<int, string>();
        string NewProjectOf(int m, bool isModule) => newProjects.TryGetValue(m, out var made) ? made : newProjects[m] = NewProject(graph, naming, names[m], isModule, planned);

        var (contracts, held, heldTypes, forced, contractReferences) = PlanContracts(facts, variant, measures, declarations, unreached, typesOf, modules, hosts, contractsName, NewProjectOf, CompanionOf);
        bool Shared(int m) => variant.Modules[m].Kind is "library" or "host" || held.ContainsKey(m);
        bool MadeModule(string project) => modules.Any(m => !Shared(m) && measures.Modules[m].Home == project);
        // A library of a module of the solution's: its types stay public there, and no other module or contract references it.
        bool ModulesLibrary(string project) => !MadeModule(project) && modules.Any(m => !Shared(m) && measures.Modules[m].Projects.Contains(project));
        // Where a shared module's types are once its step is done: a held module's where they are, a library's in its project.
        string LibraryProject(int m) => measures.Modules[m].Home ?? NewProjectOf(m, false);
        var entryTops = facts.Entries.Select(e => e.Top).ToHashSet();
        var unreachedById = unreached.GroupBy(u => u.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        if (Retarget(facts, measures, modules, m => !Shared(m), hosts, verify, central) is { } framework)
        {
            steps.Insert(0, framework);
        }

        var allContracts = contracts.Values.SelectMany(c => c.Keys).ToHashSet();
        var contractsProject = allContracts.Count == 0 && !contractsExist ? null : contractsName;
        bool NamesContract(int type) => declarations.Named(graph[type].Project, graph[type].Name, registrations: false).Select(graph.Find).OfType<int>().Any(n => allContracts.Contains(graph[n].Top));
        var namesContracts = facts.Tops.Where(NamesContract).ToHashSet();
        // What the contracts step moves that the variant counts as moving: a vertical's type away from the project its module lands in.
        var contractsMoved = allContracts.Where(t => graph[t].Project != contractsProject).Count(t => variant.Of.TryGetValue(t, out var cm) && !measures.Modules[cm].Projects.Contains(graph[t].Project));
        var contractMoves = contractsProject is null ? [] : Moves(facts, declarations, allContracts.Where(t => graph[t].Project != contractsProject).ToHashSet(), _ => contractsProject, t => contracts.Values.First(c => c.ContainsKey(t))[t]);
        var contractExtras = contractsProject is null ? [] : Packages(declarations, allContracts.Where(t => graph[t].Project != contractsProject).Select(t => (graph[t].Project, graph[t].Name)), contractsProject, repository, web: false)
            .Concat(contractReferences.Values.SelectMany(r => r).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
                .Where(l => !(graph.Projects.TryGetValue(contractsProject, out var cp) && cp.References.Contains(l, StringComparer.Ordinal)))
                .Select(l => new StepEdit { Do = "reference", Project = contractsProject, To = l, Why = "the contracts' code names it; it names no contract" }))
            .ToList();
        // Every project whose code names a contract references the library in the step that moves them there.
        var contractIds = allContracts.Select(t => graph[t].Id).ToHashSet(StringComparer.Ordinal);
        var contractNamers = contractIds.SelectMany(id => namedBy.GetValueOrDefault(id)?.AsEnumerable() ?? []).Where(id => !contractIds.Contains(id)).Select(id => projectOfId.GetValueOrDefault(id)).OfType<string>()
            .Where(p => p != contractsProject && graph.Projects.ContainsKey(p) && !(graph.Projects[p].References.Contains(contractsProject!, StringComparer.Ordinal)))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (contractsProject is not null && ContractsStep(facts, contracts, contractsProject, contractsExist, solution, hosts, contractNamers, measures, verify, [.. naming.Property(contractsProject) is { } contractsAssembly ? [contractsAssembly] : Array.Empty<string>(), .. Properties(facts, hosts)], contractMoves, contractExtras) is { } contractsStep)
        {
            steps.Add(contractsStep);
            placed[contractsStep] = ([.. allContracts], null, contractsProject, false, contractsMoved);
        }

        // The dependencies of shared code on verticals that the contracts do not take: a type the shared code's project holds already stays
        // there (the vertical's step leaves it), another is the inversion's.
        var pairs = InvertPairs(facts, variant).Where(p => !allContracts.Contains(p.To)).ToList();
        // Where the shared code is once its step is done: a library's in the library's project.
        string Destination(int t) => variant.Of.TryGetValue(t, out var tm) && Shared(tm) && variant.Modules[tm].Kind != "host" ? LibraryProject(tm) : graph[t].Project;
        foreach (var (from, to) in pairs.Where(p => !entryTops.Contains(p.To) && (Destination(p.From) == graph[p.To].Project || heldTypes.ContainsKey(p.To))))
        {
            heldTypes.TryAdd(to, $"{graph[from].Name}, shared code in {graph[from].Project}, names it");
        }

        pairs = [.. pairs.Where(p => !heldTypes.ContainsKey(p.To))];

        // Who uses each placed type: the modules whose types link to it.
        var usersOf = new Dictionary<int, HashSet<int>>();
        foreach (var (from, to) in graph.Links.Keys)
        {
            var (fromTop, toTop) = (graph[from].Top, graph[to].Top);
            if (fromTop != toTop && variant.Of.TryGetValue(fromTop, out var user))
            {
                usersOf.GetOrNew(toTop).Add(user);
            }
        }

        // The checks that guard a moved call: in the type it is made in, and up the registration calls that reach that type (found on
        // fitnet: AddDatabase in Offers' DataAccessModule, reached from AddOffers, which checks Modules:Offers:Enabled).
        IEnumerable<string> CallerFlags(Declarations.RegistrationCall call)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var queue = new Queue<(string Project, string Type)>([(call.Project, call.Caller)]);
            while (queue.Count > 0)
            {
                var (p, t) = queue.Dequeue();
                if (!seen.Add($"{p}|{t}"))
                {
                    continue;
                }

                foreach (var flag in declarations.FlagChecks(p, t))
                {
                    yield return $"{flag} — guarded {call.Call}";
                }

                if (topLevel.FirstOrDefault(x => x.Project == p && x.Name == t).Id is { } id)
                {
                    foreach (var up in registrations.Where(r => r.Target == id))
                    {
                        queue.Enqueue((up.Project, up.Caller));
                    }
                }
            }
        }

        // What every module's step reads the same: the calls the hosts make with what they import, the simple names of two namespaces.
        var importedCalls = hosts.SelectMany(h => SourceScans.ImportedCalls(facts.Analysis, h).Select(c => (Host: h, Call: c))).ToList();
        var simpleNames = SimpleNames(facts);
        var ownModules = declarations.OwnModules();
        var markers = declarations.Markers();
        var programUses = declarations.ProgramUses();
        foreach (var m in modules)
        {
            var module = variant.Modules[m];
            var isHeld = held.ContainsKey(m);
            var home = measures.Modules[m].Home;
            var homes = measures.Modules[m].Projects;
            var types = typesOf.GetValueOrDefault(m) ?? [];
            var moving = types.Where(t => !homes.Contains(graph[t].Project) && graph[t].Project != contractsProject && !heldTypes.ContainsKey(t) && !allContracts.Contains(t)).ToList();
            var isModule = module.Kind != "library" && !isHeld;
            var homeIsModule = home is not null && graph.Projects.TryGetValue(home, out var homeProject) && homeProject.IsModule;
            // A new project with nothing to move — all the vertical's types went to the contracts or stay — is no module (found on eShop,
            // where IdentityServer's view models, named by its controllers in the host, left two empty modules).
            if (moving.Count == 0 && (!isModule || homeIsModule || home is null) && !isHeld)
            {
                continue;
            }

            var name = home is null ? NewProjectOf(m, isModule) : names[m];
            var project = home ?? name;
            var moduleSpace = ModuleNamespace(facts, types, name, rootSpace, usedSpaces);
            var assembly = home is not null && graph.Projects.TryGetValue(home, out var existing) ? existing.AssemblyName : naming.For(name);
            var edits = new List<StepEdit>();
            if (home is null)
            {
                var properties = Properties(facts, moving.Select(t => graph[t].Project).Distinct(StringComparer.Ordinal).ToList());
                if (naming.Property(name) is { } assemblyName)
                {
                    properties.Insert(0, assemblyName);
                }

                edits.Add(new StepEdit
                {
                    Do = "create-project",
                    Project = name,
                    Path = $"src/{name}/{name}.csproj",
                    Text = $"<Project Sdk=\"{(isModule ? "Microsoft.NET.Sdk.Web" : "Microsoft.NET.Sdk")}\">, TargetFramework {Framework(facts, moving, isModule)}{(isModule ? ", OutputType Library" : "")}{(properties.Count > 0 ? ", " + string.Join(", ", properties) : "")}",
                    Why = naming.Note(name),
                });
                edits.Add(AddToSolution(name, solution));
            }

            if (isModule && !homeIsModule)
            {
                edits.Add(FusionModulesPackage(project, central));
                edits.Add(new StepEdit
                {
                    Do = "module-class",
                    Project = project,
                    // Beside the project file: create-project's src/{name}/ for a new one, the project's own folder for one there already.
                    Path = home is not null && solutionDirectory is not null && graph.Projects.GetValueOrDefault(home) is { } homeCsproj
                        ? $"{System.IO.Path.GetRelativePath(solutionDirectory, System.IO.Path.GetDirectoryName(homeCsproj.Path) ?? solutionDirectory).Replace('\\', '/')}/Module.cs"
                        : $"src/{name}/Module.cs",
                    Text = $"[assembly: Microsoft.AspNetCore.Hosting.HostingStartup(typeof({moduleSpace}.Module))] before the namespace, fully qualified; internal sealed class Module : FusionModules.ModuleBase — ConfigureServices(IHostApplicationBuilder builder): the registration calls this step moves here (Add…, Register…, Configure…) and its scans; Configure(IApplicationBuilder app): the mapping calls it moves here (Map…, Use…) inside app.UseEndpoints(…); ConfigureAppConfiguration(WebHostBuilderContext context, IConfigurationBuilder configuration): the configuration sources it moves here. A module's Configure runs after the host's pipeline: UseRouting, UseAuthentication and UseAuthorization stay in the host",
                    Rule = "MOD0015",
                });
                foreach (var host in hosts.Where(h => variant.Id != Construction.ProjectModules || PhaseOnes.Reached(graph, h).Contains(project)))
                {
                    // A host that puts the solution's projects together references them already.
                    if (!graph.Projects[host].References.Contains(project, StringComparer.Ordinal))
                    {
                        edits.Add(new StepEdit { Do = "host-reference", Project = host, To = project, Rule = "MOD0004", Why = "the reference copies the module next to the host; the host names none of its types" });
                    }

                    edits.Add(new StepEdit { Do = "activate", Project = host, Text = assembly, Items = Activations(facts, host), Rule = "MOD0012", Why = "a module not in HOSTINGSTARTUPASSEMBLIES is not loaded: the build is green and its endpoints are gone — add the name, ';'-separated, in each place listed" });
                }
            }

            var moveList = moving.ToHashSet();
            edits.AddRange(Moves(facts, declarations, moveList, _ => project, _ => null));

            if (isModule)
            {
                edits.AddRange(SharedNamespaces(facts, declarations, moving, importedCalls, moduleSpace));
            }

            // What no entry reaches and names only this module's types travels with them: the validators a scan finds, the migrations
            // of a context, the registrations of its types (found on fitnet chapter 2 and MyWarehouse, where each was left behind). So does
            // what only the moving code names: the options of a moved module, an entity's configuration, a class of paths (found on fitnet).
            var own = types.ToHashSet();
            var (companions, going) = Companions(unreached, u => u.Project != project && !homes.Contains(u.Project) && u.Project != contractsProject, u => CompanionOf(u, m), moveList.Select(t => graph[t].Id), namedBy, namedByCode, namedByTests, projectOfId);

            foreach (var file in companions.GroupBy(c => (c.Project, c.File)).OrderBy(g => g.Key.Project, StringComparer.Ordinal).ThenBy(g => g.Key.File, StringComparer.Ordinal))
            {
                var leaving = file.Select(c => c.Name).Concat(moving.Where(t => graph[t].Project == file.Key.Project && graph[t].File.Replace('\\', '/') == file.Key.File).Select(t => graph[t].Name)).ToList();
                var whole = !declarations.HasOthers(file.Key.Project, file.Key.File, leaving);
                var dependency = file.All(c => c.Kind == "dependency");
                foreach (var companion in whole ? file.Take(1) : file.AsEnumerable())
                {
                    edits.Add(new StepEdit
                    {
                        Do = "move",
                        Project = file.Key.Project,
                        File = file.Key.File,
                        To = project,
                        Type = whole ? null : companion.Name,
                        Lines = whole ? null : declarations.Lines(companion.Project, companion.Name),
                        Text = dependency
                            ? "no entry reaches it, and only the code moving here names it"
                            : $"{string.Join(", ", file.Select(c => c.Kind).Distinct(StringComparer.Ordinal))}: no entry reaches it; it names only this module's types ({string.Join(", ", file.SelectMany(c => c.Named).Distinct().Order().Take(3).Select(t => graph[t].Name))})",
                        Why = whole ? $"the whole file: {string.Join(", ", file.Select(c => c.Name).Order(StringComparer.Ordinal))}" : null,
                    });
                }
            }

            // Code no entry reaches that names an entry this step moves, and does not travel with it: it does not compile where it stays
            // once the entry moves (VSA: SchedulingEndpoints, which only maps, names BookAppointment.Endpoint and its siblings' endpoints).
            var entryNamers = moving.Where(entryTops.Contains)
                .SelectMany(t => (namedByCode.GetValueOrDefault(graph[t].Id) ?? new HashSet<string>(StringComparer.Ordinal)).Where(b => !going.Contains(b) && unreachedById.ContainsKey(b)).Select(b => (Entry: t, By: unreachedById[b])))
                .GroupBy(x => x.By.Id, StringComparer.Ordinal).OrderBy(g => g.First().By.Name, StringComparer.Ordinal).ToList();

            // One file moves once: whole, when its moving types and its companions are all it holds — it moved by the lines of its type
            // and whole for the companion beside it (sample 03: Orders.Entities/Order.cs).
            var wholeFiles = edits.Where(e => e.Do == "move" && e.Type is null && e.File is not null).Select(e => (e.Project, File: e.File!.Replace('\\', '/'))).ToHashSet();
            var byLines = edits.Where(e => e.Do == "move" && e.Type is not null && e.File is not null && wholeFiles.Contains((e.Project, e.File.Replace('\\', '/')))).ToList();
            foreach (var whole in edits.Where(e => e.Do == "move" && e.Type is null && e.Why is not null && byLines.Any(l => l.Project == e.Project && l.File!.Replace('\\', '/') == e.File!.Replace('\\', '/'))).ToList())
            {
                var together = whole.Why!["the whole file: ".Length..].Split(", ").Concat(byLines.Where(l => l.Project == whole.Project && l.File!.Replace('\\', '/') == whole.File!.Replace('\\', '/')).Select(l => l.Type!));
                edits[edits.FindIndex(e => ReferenceEquals(e, whole))] = whole with { Why = $"the whole file: {string.Join(", ", together.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))}" };
            }

            edits.RemoveAll(e => byLines.Any(l => ReferenceEquals(l, e)));

            // The other parts of a partial type move with it: a migration's Designer file (found on fitnet, where the migrations moved
            // without them).
            var listed = edits.Where(e => e.Do == "move").Select(e => (e.Project, File: e.File?.Replace('\\', '/'))).ToHashSet();
            edits.AddRange(Partials(declarations, companions.Select(c => (c.Project, c.Name, project)), listed));

            // The calls that registered or mapped these types where they were: each moves into the module's class and is deleted where
            // it is (found on fitnet chapter 2 — ModulesRegistry, AddDataAccess, UseDataAccess — and MyWarehouse, where the steps said
            // only "the registrations of its types").
            var arriving = moveList.Select(t => graph[t].Id).Concat(companions.Select(c => c.Id))
                .Concat(types.Where(t => homes.Contains(graph[t].Project)).Select(t => graph[t].Id)).Concat(unreached.Where(u => homes.Contains(u.Project)).Select(c => c.Id))
                .ToHashSet(StringComparer.Ordinal);
            var arrivingFiles = moveList.Select(t => (graph[t].Project, File: graph[t].File.Replace('\\', '/'))).Concat(companions.Select(c => (c.Project, c.File))).ToHashSet();
            var moved = registrations.Where(c => isModule && arriving.Contains(c.Target) && c.Project != project && !homes.Contains(c.Project) && !arrivingFiles.Contains((c.Project, c.File))).ToList();
            edits.AddRange(moved.Select(call => Registration(call, project)));
            // The host's own registrations of what the module holds: services.AddScoped<IStock, Stock>().
            var byHost = programUses.Where(u => isModule && u.Registration is not null && arriving.Contains(u.Target) && u.Project != project && !homes.Contains(u.Project)
                && !arrivingFiles.Contains((u.Project, u.Registration.File)) && !moved.Any(c => c.File == u.Registration.File && c.Line == u.Registration.Line)).Select(u => u.Registration!);
            edits.AddRange(byHost.DistinctBy(c => (c.Project, c.File, c.Line)).Select(call => Registration(call, project)));
            if (isModule && !homeIsModule)
            {
                edits.AddRange(ownModules.Where(o => homes.Contains(o.Project)).Select(own => new StepEdit
                {
                    Do = "own-module",
                    Project = own.Project,
                    File = own.File,
                    Lines = own.Lines,
                    Type = own.Name,
                    To = project,
                    Text = $"{own.Name} is a module by the solution's own {own.Interface}: the bodies of {string.Join(", ", own.Members)} go into the Module's ConfigureServices and Configure, and the class goes with them",
                    Why = $"the solution's loader finds every {own.Interface}: left there, it registers the module a second time; what else the loader reads of it (a name, policies, a path) the host needs from elsewhere, and the loader itself goes with the last of them",
                }));
                edits.AddRange(markers.Where(k => projectOfId.TryGetValue(k.Target, out var of) && homes.Contains(of) && k.Project != project).GroupBy(k => (k.Project, k.File)).Select(places => new StepEdit
                {
                    Do = "marker",
                    Project = places.Key.Project,
                    File = places.Key.File,
                    Lines = [.. places.Select(k => k.Line).Distinct().Order()],
                    To = project,
                    Items = [.. places.Select(k => k.Type).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
                    Rule = "MOD0004",
                    Why = "the host names these types only to give the module's assembly away, and the lines go: a scan of it is the module's own now, in its ConfigureServices; the solution's loader finds nothing there; and a source generator that reads the referenced assemblies sees no internal type, so it runs in the module's project",
                }));
            }

            if (isModule)
            {
                // A module is loaded only where HOSTINGSTARTUPASSEMBLIES names it, tests included (found on MyWarehouse, whose TestHost
                // calls Startup.ConfigureServices by hand, and fitnet, whose factory has no hosting startups).
                foreach (var testHost in testHosts)
                {
                    edits.Add(new StepEdit
                    {
                        Do = "test-host",
                        Project = testHost.Project,
                        File = testHost.File,
                        Lines = [testHost.Line],
                        Type = testHost.Name,
                        Text = testHost.Kind == "startup"
                            ? $"{testHost.Name}.ConfigureServices called by hand runs no hosting startup: what moves into {assembly}'s Module.ConfigureServices is gone here — call the same here, right after it, on the same services and configuration (the calls listed), with the usings they need — the test project may have no implicit usings; the test project needs a <ProjectReference> to {project} and <InternalsVisibleTo Include=\"{facts.Analysis.TestSources.FirstOrDefault(t => t.Name == testHost.Project)?.AssemblyName ?? testHost.Project}\" /> in {project}'s project file"
                            : $"name {assembly}: builder.UseSetting(WebHostDefaults.HostingStartupAssembliesKey, \"{assembly};…\") in its ConfigureWebHost, the modules ';'-separated",
                        Items = testHost.Kind == "startup" ? [.. moved.Where(c => c.Receiver != "app" && !c.Method.StartsWith("Use", StringComparison.Ordinal) && !c.Method.StartsWith("Map", StringComparison.Ordinal)).Select(c => c.Call), .. ScanCalls(facts, declarations, moving, companions, moduleSpace)] : null,
                        Rule = "MOD0012",
                        Why = "a test host loads the modules it names and no other: the build is green and the module's endpoints and services are gone from the tests",
                    });
                }

                // A check that a module is enabled (Modules:X:Enabled) moves with the calls into the Module and keeps working there:
                // activation decides whether the module is loaded, the flag still whether it registers anything. So does the check of the
                // method a moved call was made in (found on fitnet, where AddDataAccess left AddPasses and its check).
                var flags = moveList.SelectMany(t => declarations.FlagChecks(graph[t].Project, graph[t].Name)).Concat(companions.SelectMany(c => declarations.FlagChecks(c.Project, c.Name)))
                    .Concat(home is null ? [] : types.Where(t => graph[t].Project == home).SelectMany(t => declarations.FlagChecks(home, graph[t].Name)))
                    .Concat(moved.SelectMany(CallerFlags))
                    .Distinct(StringComparer.Ordinal).ToList();
                if (flags.Count > 0)
                {
                    edits.Add(new StepEdit
                    {
                        Do = "flag",
                        Project = project,
                        Items = flags,
                        Why = "keep each check in the Module's ConfigureServices and Configure, around what it guarded: HOSTINGSTARTUPASSEMBLIES loads the module, the flag still turns it off (tests set it per module)",
                    });
                }
            }

            edits.AddRange(Packages(declarations, moving.Select(t => (graph[t].Project, graph[t].Name)).Concat(companions.Select(c => (c.Project, c.Name))), project, repository, web: isModule));
            // The projects the moved code names that the project does not reference yet (found on fitnet: Common.Api, Common.Infrastructure).
            var references = home is not null && graph.Projects.TryGetValue(home, out var homeNode) ? homeNode.References.ToHashSet(StringComparer.Ordinal) : new HashSet<string>(StringComparer.Ordinal);
            var landing = moveList.Select(t => (graph[t].Project, graph[t].Name)).Concat(companions.Select(c => (c.Project, c.Name))).ToList();
            var needed = landing.SelectMany(l => declarations.Named(l.Project, l.Name)).Where(id => !going.Contains(id) && projectOfId.ContainsKey(id) && !(contractIds.Contains(id) && ModulesLibrary(projectOfId[id]))).Select(id => projectOfId[id])
                .Where(p => p != project && !homes.Contains(p) && p != contractsProject && graph.Projects.ContainsKey(p) && !graph.Mains.ContainsKey(p) && !hosts.Contains(p, StringComparer.Ordinal) && !MadeModule(p) && !references.Contains(p))
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            edits.AddRange(needed.Select(p => new StepEdit { Do = "reference", Project = project, To = p, Why = "the moved code names its types" }));

            // What the moved code names of a project that stays and is internal there: that project lets the new assembly see it (found on
            // MyWarehouse: the registrations moved into Product name Infrastructure's internal repositories — CS0122).
            var hidden = landing.SelectMany(l => declarations.Named(l.Project, l.Name)).Where(id => !going.Contains(id) && projectOfId.ContainsKey(id))
                .Select(id => (Project: projectOfId[id], Name: topLevel.First(t => t.Id == id).Name))
                .Where(x => x.Project != project && graph.Projects.ContainsKey(x.Project) && !graph.Mains.ContainsKey(x.Project) && !MadeModule(x.Project) && !declarations.IsPublic(x.Project, x.Name))
                .Distinct().GroupBy(x => x.Project, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal);
            foreach (var group in hidden)
            {
                edits.Add(new StepEdit
                {
                    Do = "internals",
                    Project = group.Key,
                    Text = $"<InternalsVisibleTo Include=\"{assembly}\" /> in {group.Key}'s project file",
                    Items = [.. group.Select(x => x.Name).Order(StringComparer.Ordinal)],
                    Why = "the moved code names these internal types of a project that stays: CS0122 otherwise",
                });
            }
            if (isModule)
            {
                if (contractsProject is not null && ((contracts.GetValueOrDefault(m)?.Count ?? 0) > 0 || types.Any(t => NamesContract(t))) && !references.Contains(contractsProject) && !(home is not null && contractNamers.Contains(home)))
                {
                    edits.Add(new StepEdit { Do = "reference", Project = project, To = contractsProject, Why = "its contracts are there, or it names another module's" });
                }

                // Everything left in the module's assembly that is public: what moved in, what was there, what travels with it. Its libraries' types are public: it uses them.
                var inAssembly = types.Where(t => (graph[t].Project == home || !homes.Contains(graph[t].Project)) && !allContracts.Contains(t) && !heldTypes.ContainsKey(t)).Select(t => graph[t].Name)
                    .Concat(companions.Select(c => c.Name))
                    .Concat(home is null ? [] : unreached.Where(u => u.Project == home && !(u.Named.Count > 0 && u.Named.Any(n => !own.Contains(n)) && u.Named.All(allContracts.Contains))
                        && !allContracts.Any(c => graph[c].Id == u.Id)).Select(u => u.Name))
                    .Distinct(StringComparer.Ordinal).ToList();
                string ProjectOf(string typeName) => types.Where(t => graph[t].Name == typeName).Select(t => graph[t].Project).FirstOrDefault()
                    ?? companions.Concat(unreached).First(c => c.Name == typeName).Project;
                var open = inAssembly.Where(n => declarations.IsPublic(ProjectOf(n), n)).Order(StringComparer.Ordinal).ToList();
                if (open.Count > 0)
                {
                    edits.Add(new StepEdit
                    {
                        Do = "internal",
                        Project = project,
                        Items = open,
                        Rule = "MOD0001",
                        Why = "public types of a module fail MOD0001: nothing outside names these (what others name went to the contract library)",
                    });
                }

                edits.AddRange(Tests(facts, namedByTests, inAssembly.Select(n => (ProjectOf(n), n)).ToList(), declarations, moving.Select(t => graph[t].Id).Concat(companions.Select(c => c.Id)).ToHashSet(StringComparer.Ordinal), project, assembly));
            }
            else
            {
                edits.AddRange(Tests(facts, namedByTests, [.. moving.Select(t => (graph[t].Project, graph[t].Name))], declarations, moving.Select(t => graph[t].Id).ToHashSet(StringComparer.Ordinal), project, null));
            }

            foreach (var type in types.Where(heldTypes.ContainsKey).Order())
            {
                edits.Add(new StepEdit { Do = "stays", Project = graph[type].Project, Type = graph[type].Name, Why = $"{heldTypes[type]}: it stays in {graph[type].Project}, which the module references, and is not moved" });
            }

            edits.AddRange(BaseVisibility(facts, declarations, moving, types, isModule));
            edits.AddRange(Scans(facts, declarations, moving, companions, project));
            // The controllers that were in the project before it became a module are internal with it, and are found no better.
            if (isModule && moving.Concat(homeIsModule ? [] : types.Where(t => graph[t].Project == home)).Any(t => declarations.Kinds(graph[t]).Contains("controllers")))
            {
                edits.Add(new StepEdit { Do = "mvc", Project = project, Text = "builder.Services.AddControllers().AddApplicationPart(typeof(Module).Assembly).AllowInternalControllers() in Module.ConfigureServices, with using FusionModules; — AllowInternalControllers is FusionModules' extension (CS1061 without it)", Rule = "MOD0011", Why = "MVC finds controllers in the application's assemblies only, and public ones only" });
            }

            edits.AddRange(Ambiguities(facts, simpleNames, moving, project));
            var globals = moving.Select(t => graph[t].Project).Distinct(StringComparer.Ordinal).Where(p => declarations.GlobalUsings(p).Count > 0).ToList();
            if (globals.Count > 0)
            {
                edits.Add(new StepEdit { Do = "global-usings", Project = project, Items = [.. globals.SelectMany(declarations.GlobalUsings).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)], Why = $"what {string.Join(", ", globals)} imports for every file, the moved files need too" });
            }

            var existingHome = home is not null && graph.Projects.ContainsKey(home) ? home : null;
            var shared = measures.SharedEntities.Where(e => variant.Of.TryGetValue(e, out var x) && x == m).Select(e => graph[e].Name).ToList();
            steps.Add(new Step
            {
                Id = $"{(isModule ? "module" : "library")}-{Slug(name)}",
                Kind = isModule ? "module" : "library",
                Title = isHeld
                    ? $"{name}: {(home is null ? "a new project" : home)}, {moving.Count} type(s) moved in, stays a library — not made a module until the decision below"
                    : variant.Id == Construction.ProjectModules && moving.Count == 0 ? $"{name}: the project as it is, made a module"
                    : $"{name}: {(home is null ? "a new project" : home)}, {moving.Count} type(s) moved in{(isModule && !homeIsModule ? ", made a module" : "")}",
                Why = isHeld
                    ? $"{module.Kind} {module.Name} of variant {variant.Id}: others name what cannot be a contract, so it stays a library they reference"
                    : $"{module.Kind} {module.Name} of variant {variant.Id}",
                Edits = edits,
                Unknown = [.. UnknownScans(facts, moving), .. moving.Count + companions.Count + moved.Count > 0 ? [Leftovers] : Array.Empty<string>(),
                    .. isModule && moving.Any(t => Frameworks(facts, graph[t].Project).Any(TooOld)) ? [NewerFramework] : Array.Empty<string>(),
                    .. moving.Select(t => graph[t].Project).Concat(companions.Select(c => c.Project)).Distinct(StringComparer.Ordinal).Where(declarations.Unrestored.Contains).Order(StringComparer.Ordinal).Select(p =>
                        $"the packages: {p} is not restored (no obj/project.assets.json), so the packages its moved code needs are not listed — restore the solution and run modularize again")],
                Verify = new StepVerify
                {
                    Commands = verify,
                    // What is left after the step is counted once the steps are in their order, below.
                    MovedAfter = measures.Moved,
                    Entries = [.. facts.Entries.Where(e => types.Contains(e.Top)).Select(e => graph[e.Node].Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
                },
                Decisions =
                [
                    .. (held.GetValueOrDefault(m) ?? []).Select(r => $"hold-{module.Name}: {r} — one owner and a contract, merge the modules that name it, or a module of shared data; until then {project} stays a library"),
                    .. types.Where(heldTypes.ContainsKey).Order().Select(t => $"stays-{graph[t].Name}: {heldTypes[t]} — it stays in {graph[t].Project}; one owner and a contract, or a module of shared data"),
                    .. types.Where(forced.ContainsKey).Order().Select(t => $"contract-{graph[t].Name}: {forced[t]}; it goes to the contract library whole — an interface or a message instead is the person's choice"),
                    .. shared.Select(e => $"data-{e}: {e} is reached by two verticals — one owner and a contract, merge them, or a module of shared data"),
                    .. entryNamers.Select(g => $"entry-{g.First().By.Name}: no entry reaches it, and it names {string.Join(", ", g.Select(x => graph[x.Entry].Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))}, which this step moves — "
                        + $"it stays in {g.First().By.Project} and does not compile there once they move: what maps or registers them goes into each module's class, the rest is split one part per module, or deleted"),
                    .. companions.Where(c => c.Kind == "registration").Select(c => (c, Others: c.Named.SelectMany(n => usersOf.GetValueOrDefault(n) ?? []).Where(x => x != m && variant.Modules[x].Kind == "vertical").Distinct().Order().ToList()))
                        .Where(x => x.Others.Count > 0).Select(x =>
                            $"registrations-{x.c.Name}: it registers what {string.Join(", ", x.Others.Select(o => names[o]))} use too; moved with {name}, they work only where {name} is loaded — "
                            + $"the plan moves it (it names no other module's own types); keep it in {x.c.Project} for the host to register, or split it, one part per module, instead"),
                ],
            });
            if (isHeld)
            {
                heldSteps.Add(steps[^1]);
            }

            placed[steps[^1]] = (moveList.Concat(companions.Select(c => graph.Find(c.Id)).OfType<int>()).ToHashSet(), existingHome, project, isModule && !homeIsModule, moving.Count);
        }

        if (pairs.Count > 0)
        {
            steps.Add(Invert(facts, pairs, verify, Destination));
        }

        // The contracts follow the library steps whose projects their code names.
        var contractsAfter = contractReferences.Values.SelectMany(r => r).ToHashSet(StringComparer.Ordinal);
        steps = Ordered(steps, placed, pairs, graph, contractsAfter);

        NamespaceNameofs(steps, placed, facts, hosts);
        Clashes(steps);
        EmptiedProjects(steps, placed, contractsProject, topLevel, facts, hosts, solution, solutionDirectory);
        // A held module whose step moves nothing and edits nothing is no step (MyWarehouse's two, fitnet's, sample03's):
        // the module stays as it is, and its decisions are the person's all the same.
        var decisions = steps.SelectMany(step => step.Decisions).Distinct(StringComparer.Ordinal).ToList();
        steps.RemoveAll(step => heldSteps.Contains(step) && placed[step].Moving == 0 && step.Edits.Count == 0);
        var left = measures.Moved;
        for (var i = 0; i < steps.Count; i++)
        {
            steps[i].Order = i + 1;
            // A type the step keeps where it is ("stays") is no longer left to move: the step decided it (VSA merge-0's last step left one).
            left -= (placed.TryGetValue(steps[i], out var p) ? p.Moving : 0) + steps[i].Edits.Count(e => e.Do == "stays");
            if (steps[i].Kind is "module" or "library" or "invert" or "contracts")
            {
                steps[i].Verify.MovedAfter = left;
            }
        }

        return new StepPlan(steps, decisions, held.Keys.ToHashSet());
    }

    /// <summary>The contracts of each module, and what cannot be one, to a fixed point: what is held makes other types contracts or not.</summary>
    private sealed record ContractPlan(
        Dictionary<int, Dictionary<int, string>> Contracts, Dictionary<int, List<string>> Held, Dictionary<int, string> HeldTypes, Dictionary<int, string> Forced,
        Dictionary<int, SortedSet<string>> References);

    private static ContractPlan PlanContracts(ConstructionFacts facts, Variant variant, VariantMeasures measures, Declarations declarations, List<Companion> unreached,
        Dictionary<int, List<int>> typesOf, List<int> modules, List<string> hosts, string contractsName, Func<int, bool, string> newProjectOf, Func<Companion, int, bool> companionOf)
    {
        var graph = facts.Graph;
        // What may be a contract: not an entity or an EF Core context — whose data the modules decide on (one owner, a merge, a module
        // of shared data) — and nothing its code names leads out of the contracts but to a library they may reference. Found executing
        // the steps on MyWarehouse, where ApplicationDbContext in the contracts named the application's services and the infrastructure's
        // converters: a cycle of references. A horizontal module something of which others name and which cannot be a contract stays a
        // library; a vertical's such type stays where it is, in the shared code.
        var held = new Dictionary<int, List<string>>();
        var heldTypes = new Dictionary<int, string>();
        var contractReferences = new Dictionary<int, SortedSet<string>>();
        var forced = new Dictionary<int, string>();
        var referencesOf = new Dictionary<int, (int Module, SortedSet<string> References)>();
        bool IsData(int t) => facts.Entities.Contains(t) || facts.Contexts.Contains(t) || declarations.IsContext(graph[t].Project, graph[t].Name);
        bool Shared(int m) => variant.Modules[m].Kind is "library" or "host" || held.ContainsKey(m);
        IReadOnlySet<string> HomeOf(int m) => held.ContainsKey(m) ? new HashSet<string>(StringComparer.Ordinal) : measures.Modules[m].Projects;
        bool ModulesLibrary(string project) => modules.Any(m => !Shared(m) && measures.Modules[m].Projects.Contains(project));
        bool MadeModule(string project) => modules.Any(m => !Shared(m) && measures.Modules[m].Home == project);
        bool BaseLibrary(string project) => project != contractsName && !hosts.Contains(project, StringComparer.Ordinal) && !graph.Mains.ContainsKey(project) && !MadeModule(project) && !ModulesLibrary(project)
            && graph.Projects.ContainsKey(project);
        // Where a shared module's types are once its step is done: a held module's where they are, a library's in its project.
        string LibraryProject(int m) => measures.Modules[m].Home ?? newProjectOf(m, false);
        var entryTops = facts.Entries.Select(e => e.Top).ToHashSet();
        while (true)
        {
            var contracts = Contracts(facts, variant, declarations, unreached, typesOf, modules, companionOf, HomeOf, Shared, heldTypes.ContainsKey);
            var all = contracts.Values.SelectMany(c => c.Keys).ToHashSet();
            var changed = false;
            contractReferences.Clear();
            referencesOf.Clear();
            foreach (var (m, chosen) in contracts)
            {
                foreach (var type in chosen.Keys.Order().ToList())
                {
                    // An entry (a controller, an endpoint) is its module's face to the outside, never a contract: what names it is the
                    // inversion's (found on the steps' own tests, where nameof of a controller in shared code moved the whole vertical).
                    if (entryTops.Contains(type))
                    {
                        chosen.Remove(type);
                        continue;
                    }

                    var (why, pulled, references) = Closure(type);
                    if (why is null)
                    {
                        foreach (var p in pulled.Where(p => !chosen.ContainsKey(p)))
                        {
                            chosen[p] = $"its code is named by the contract {graph[type].Name}";
                        }

                        (contractReferences.TryGetValue(m, out var set) ? set : contractReferences[m] = new SortedSet<string>(StringComparer.Ordinal)).UnionWith(references);
                        referencesOf[type] = (m, references);
                        continue;
                    }

                    var reason = $"{graph[type].Name} ({chosen[type]}) cannot be a contract: {why}";
                    if (variant.Modules[m].Kind == "vertical" && (graph.Mains.ContainsKey(graph[type].Project) || MadeModule(graph[type].Project)))
                    {
                        // Nowhere to stay: it goes to the contracts as before, with what its public face names of the modules, and the
                        // decision is the person's.
                        forced.TryAdd(type, reason);
                        foreach (var f in Face(type).Where(f => !chosen.ContainsKey(f)))
                        {
                            chosen[f] = $"in the public face of {graph[type].Name}";
                        }

                        continue;
                    }

                    chosen.Remove(type);
                    changed |= Hold(m, type, reason);
                }
            }

            // A library the contracts reference that names them itself is a cycle: what led there cannot be a contract either.
            var namers = facts.Tops.Where(t => declarations.Named(graph[t].Project, graph[t].Name, registrations: false).Select(graph.Find).OfType<int>().Any(n => all.Contains(graph[n].Top)) && !all.Contains(t))
                .Select(t => variant.Of.TryGetValue(t, out var tm) && Shared(tm) && variant.Modules[tm].Kind != "host" ? LibraryProject(tm) : graph[t].Project).ToHashSet(StringComparer.Ordinal);
            foreach (var (type, (m, references)) in referencesOf.Where(r => r.Value.References.Overlaps(namers)).OrderBy(r => r.Key).ToList())
            {
                var reason = $"{graph[type].Name} cannot be a contract: its code names {string.Join(", ", references.Intersect(namers, StringComparer.Ordinal))}, which names the contracts — a cycle of references";
                if (variant.Modules[m].Kind != "vertical" || (!graph.Mains.ContainsKey(graph[type].Project) && !MadeModule(graph[type].Project)))
                {
                    changed |= Hold(m, type, reason);
                }
            }

            if (!changed)
            {
                return new ContractPlan(contracts, held, heldTypes, forced, contractReferences);
            }
        }

        // What cannot be a contract: a horizontal module's makes the module a library others reference (held), a vertical's stays where
        // it is. Whether that is new.
        bool Hold(int m, int type, string reason)
        {
            if (variant.Modules[m].Kind != "vertical")
            {
                var added = !held.ContainsKey(m);
                held.GetOrNew(m).Add(reason);
                return added;
            }

            return heldTypes.TryAdd(type, reason);
        }

        (string? Why, HashSet<int> Pulled, SortedSet<string> References) Closure(int type)
        {
            var pulled = new HashSet<int>();
            var references = new SortedSet<string>(StringComparer.Ordinal);
            var seen = new HashSet<int> { type };
            var queue = new Queue<int>([type]);
            while (queue.TryDequeue(out var t))
            {
                if (IsData(t))
                {
                    var what = facts.Entities.Contains(t) ? "an entity" : "an EF Core context";
                    return (t == type ? $"it is {what}: whose data it is, is a decision" : $"its code names {graph[t].Name}, {what}", pulled, references);
                }

                foreach (var u in declarations.Named(graph[t].Project, graph[t].Name).Select(graph.Find).OfType<int>().Select(n => graph[n].Top).Distinct().Order())
                {
                    if (!seen.Add(u) || graph[u].Project == contractsName)
                    {
                        continue;
                    }

                    if (heldTypes.ContainsKey(u))
                    {
                        return ($"its code names {graph[u].Name}, which stays in {graph[u].Project}", pulled, references);
                    }

                    if (variant.Of.TryGetValue(u, out var x))
                    {
                        if (variant.Modules[x].Kind == "host")
                        {
                            return ($"its code names {graph[u].Name}, which stays in the host", pulled, references);
                        }

                        if (Shared(x))
                        {
                            // A shared module's type: the contracts reference the library it is in once its step is done.
                            var at = LibraryProject(x);
                            if (graph.Mains.ContainsKey(at) || hosts.Contains(at, StringComparer.Ordinal))
                            {
                                return ($"its code names {graph[u].Name}, which stays in {at}", pulled, references);
                            }

                            references.Add(at);
                            continue;
                        }

                        if (entryTops.Contains(u))
                        {
                            return ($"its code names {graph[u].Name}, an entry of its module", pulled, references);
                        }

                        pulled.Add(u);
                        queue.Enqueue(u);
                        continue;
                    }

                    if (BaseLibrary(graph[u].Project))
                    {
                        references.Add(graph[u].Project);
                        continue;
                    }

                    return ($"its code names {graph[u].Name}, which stays in {graph[u].Project}", pulled, references);
                }
            }

            return (null, pulled, references);
        }

        // What a contract's public face names of the modules' types, as far as it goes: moved with it, or the contract does not compile.
        HashSet<int> Face(int type)
        {
            var face = new HashSet<int>();
            var queue = new Queue<int>([type]);
            while (queue.TryDequeue(out var t))
            {
                foreach (var f in declarations.Signature(graph[t].Project, graph[t].Name).Select(graph.Find).OfType<int>().Select(n => graph[n].Top))
                {
                    if (f != type && variant.Of.TryGetValue(f, out var x) && !Shared(x) && !entryTops.Contains(f) && !heldTypes.ContainsKey(f) && !IsData(f) && face.Add(f))
                    {
                        queue.Enqueue(f);
                    }
                }
            }

            return face;
        }
    }

    /// <summary>
    /// What travels with a module's types: code no entry reaches that names only them (<paramref name="companionOf"/>), and what only the
    /// code going there names, again and again; less what code that stays names. With the ids of all that goes.
    /// </summary>
    private static (List<Companion> Companions, HashSet<string> Going) Companions(List<Companion> unreached, Func<Companion, bool> elsewhere, Func<Companion, bool> companionOf, IEnumerable<string> moving,
        Dictionary<string, HashSet<string>> namedBy, Dictionary<string, HashSet<string>> namedByCode, Dictionary<string, HashSet<string>> namedByTests, Dictionary<string, string> projectOfId)
    {
        var companions = unreached.Where(u => elsewhere(u) && companionOf(u)).ToList();
        var going = moving.Concat(companions.Select(c => c.Id)).ToHashSet(StringComparer.Ordinal);
        for (var more = true; more;)
        {
            more = false;
            foreach (var u in unreached.Where(u => !going.Contains(u.Id) && elsewhere(u) && !namedByTests.Values.Any(t => t.Contains(u.Id))))
            {
                if (namedBy.TryGetValue(u.Id, out var by) && by.Count > 0 && by.All(going.Contains) && by.Any(b => projectOfId.GetValueOrDefault(b) == u.Project))
                {
                    companions.Add(u with { Kind = "dependency" });
                    going.Add(u.Id);
                    more = true;
                }
            }
        }

        // Code that stays and calls it keeps it where it is (found on MyWarehouse: Persistence.Startup, which stays in Infrastructure,
        // seeds the database through DbInitializer — CS0103 once it moved). A call that is a registration moves with it.
        for (var dropped = true; dropped;)
        {
            dropped = false;
            foreach (var c in companions.ToList())
            {
                if (namedByCode.TryGetValue(c.Id, out var by) && by.Any(b => b != c.Id && !going.Contains(b)))
                {
                    companions.Remove(c);
                    going.Remove(c.Id);
                    dropped = true;
                }
            }
        }

        return (companions, going);
    }

    /// <summary>
    /// nameof of a namespace in a host counts every assembly with a type under it as used: MOD0004 on each module (the analyzer's
    /// defect, runs/mod0004 of stage B; not fixed until its owner chooses how). The literal says the same and is no use of a module.
    /// </summary>
    private static void NamespaceNameofs(List<Step> steps, Dictionary<Step, (HashSet<int> Types, string? Home, string Project, bool MadeModule, int Moving)> placed, ConstructionFacts facts, List<string> hosts)
    {
        if (steps.FirstOrDefault(s => s.Kind == "module" && placed.TryGetValue(s, out var p) && p.MadeModule) is { } first)
        {
            var at = first.Edits.FindIndex(e => e.Do is "host-reference" or "activate");
            first.Edits.InsertRange(at < 0 ? first.Edits.Count : at, hosts.SelectMany(h => SourceScans.NamespaceNameofs(facts.Analysis, h)).Select(n => new StepEdit
            {
                Do = "nameof",
                Project = n.Project,
                File = n.File,
                Lines = [n.Line],
                Text = $"{n.Text} → \"{n.Value}\"",
                Rule = "MOD0004",
                Why = $"nameof of the namespace {n.Value} makes the compiler count every assembly with a type under it as used: each module would fail MOD0004 in {n.Project}; the string is the same value",
            }));
        }
    }

    /// <summary>
    /// Two files moved into one project from the same path in two (found on fitnet: ContractsModule.cs of Contracts.Api and of
    /// Contracts.Infrastructure): each under a folder named as the project it came from. Every other file keeps its path.
    /// </summary>
    private static void Clashes(List<Step> steps)
    {
        foreach (var step in steps)
        {
            var clashes = step.Edits.Where(e => e.Do == "move" && e.Type is null && e.File is not null).GroupBy(e => (e.To, e.File), x => x)
                .Where(g => g.Select(e => e.Project).Distinct(StringComparer.Ordinal).Count() > 1).SelectMany(g => g).ToHashSet();
            for (var i = 0; i < step.Edits.Count; i++)
            {
                if (clashes.Contains(step.Edits[i]) && step.Edits[i] is var e)
                {
                    step.Edits[i] = e with
                    {
                        Path = $"{e.Project}/{e.File}",
                        Text = $"{(e.Text is null ? "" : e.Text + "; ")}to {e.Project}/{e.File} in {e.To}: another file moves here from the same path",
                    };
                }
            }
        }
    }

    /// <summary>A project left with no code (found on fitnet: the five Contracts.* projects, still in the solution and referenced): the step that empties it says so.</summary>
    private static void EmptiedProjects(List<Step> steps, Dictionary<Step, (HashSet<int> Types, string? Home, string Project, bool MadeModule, int Moving)> placed, string? contractsProject,
        List<(string Project, string Name, string File, string Id)> topLevel, ConstructionFacts facts, List<string> hosts, string solution, string? solutionDirectory)
    {
        var graph = facts.Graph;
        var homes = placed.Values.Select(p => p.Project).Append(contractsProject ?? "").ToHashSet(StringComparer.Ordinal);
        var movedFiles = new HashSet<(string, string)>();
        var emptied = new HashSet<string>(StringComparer.Ordinal);
        var filesOf = topLevel.GroupBy(t => t.Project, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Select(t => t.File.Replace('\\', '/')).ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);
        foreach (var step in steps)
        {
            foreach (var e in step.Edits.Where(e => e.Do == "move" && e.Type is null && e.Project is not null && e.File is not null))
            {
                movedFiles.Add((e.Project!, e.File!.Replace('\\', '/')));
            }

            foreach (var (p, files) in filesOf.OrderBy(f => f.Key, StringComparer.Ordinal))
            {
                if (files.Count > 0 && files.All(f => movedFiles.Contains((p, f))) && !homes.Contains(p) && !graph.Mains.ContainsKey(p) && !hosts.Contains(p, StringComparer.Ordinal)
                    && graph.Projects.TryGetValue(p, out var node) && emptied.Add(p))
                {
                    var users = graph.Projects.Values.Where(x => x.References.Contains(p, StringComparer.Ordinal)).Select(x => x.Name)
                        .Concat(facts.Analysis.TestSources.Where(t => t.References.Contains(p, StringComparer.Ordinal)).Select(t => t.Name)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
                    step.Edits.Add(new StepEdit
                    {
                        Do = "empty-project",
                        Project = p,
                        Text = solution.EndsWith("proj", StringComparison.OrdinalIgnoreCase) ? null
                            : $"dotnet sln {solution} remove {(solutionDirectory is null ? node.Path : System.IO.Path.GetRelativePath(solutionDirectory, node.Path)).Replace('\\', '/')}",
                        Items = users.Count > 0 ? users : null,
                        Why = solution.EndsWith("proj", StringComparison.OrdinalIgnoreCase)
                            ? $"{p} has no code left: its <ProjectReference> in each project listed goes (no solution file: the input is the project {solution}) — or it stays, empty, which the build does not need"
                            : $"{p} has no code left: removed from the solution, with its <ProjectReference> in each project listed — or kept, empty, which the build does not need",
                    });
                }
            }
        }
    }

    /// <summary>
    /// The steps in an order each can be built in. The inversion before any step that moves a type of its pairs: shared code that still
    /// names a vertical's type does not compile once either is moved apart. A step that makes an existing project a module after the
    /// step that makes a module of each project that uses it: until then a plain library uses a module (MOD0005). Otherwise as found.
    /// </summary>
    private static List<Step> Ordered(List<Step> steps, Dictionary<Step, (HashSet<int> Types, string? Home, string Project, bool MadeModule, int Moving)> placed, List<(int From, int To)> pairs, CodeGraph graph, HashSet<string>? contractsAfter = null)
    {
        var before = steps.ToDictionary(s => s, _ => new HashSet<Step>());
        if (steps.FirstOrDefault(s => s.Kind == "contracts") is { } contractsStep && contractsAfter is not null)
        {
            before[contractsStep].UnionWith(placed.Where(p => p.Key.Kind == "library" && contractsAfter.Contains(p.Value.Project)).Select(p => p.Key));
        }

        var invert = steps.FirstOrDefault(s => s.Kind == "invert");
        var inverted = pairs.SelectMany(p => new[] { p.From, p.To }).ToHashSet();
        foreach (var (step, facts) in placed)
        {
            if (invert is not null && facts.Types.Overlaps(inverted))
            {
                before[step].Add(invert);
            }

            // An existing project is made a module once the other modules' types it holds have left it: until then the host and
            // those modules still name them, and MOD0001 makes them internal (found on MyWarehouse, where Infrastructure became a
            // module with the authentication types the Account step moves out later).
            if (facts.MadeModule && facts.Home is not null)
            {
                foreach (var other in placed.Where(o => o.Key != step && o.Value.Types.Any(t => graph[t].Project == facts.Home)).Select(o => o.Key))
                {
                    if (!before[other].Contains(step))
                    {
                        before[step].Add(other);
                    }
                }

                foreach (var (consumer, other) in placed.Where(o => o.Key != step && o.Value.MadeModule && o.Value.Home is not null
                    && graph.Projects.TryGetValue(o.Value.Home, out var p) && p.References.Contains(facts.Home, StringComparer.Ordinal)))
                {
                    if (!before[consumer].Contains(step))
                    {
                        before[step].Add(consumer);
                    }
                }
            }
        }

        // As found, each step preceded by what must come before it, placed there first: nothing moves ahead of a step it followed
        // unless that step waits for it. A cycle is broken where it is met.
        var order = new List<Step>();
        var done = new HashSet<Step>();
        var open = new HashSet<Step>();
        void Place(Step step)
        {
            if (done.Contains(step) || !open.Add(step))
            {
                return;
            }

            foreach (var first in steps.Where(before[step].Contains))
            {
                Place(first);
            }

            open.Remove(step);
            done.Add(step);
            order.Add(step);
        }

        steps.ForEach(Place);
        return order;
    }

    private static List<(int From, int To)> InvertPairs(ConstructionFacts facts, Variant variant)
    {
        bool Vertical(int top) => variant.Modules[variant.Of[top]].Kind == "vertical";
        return [.. facts.Pairs.Where(p => variant.Of.ContainsKey(p.From) && variant.Of.ContainsKey(p.To) && variant.Of[p.From] != variant.Of[p.To] && !Vertical(p.From) && Vertical(p.To))];
    }

    /// <summary>
    /// The FusionModules release the steps name: this tool's version; a preview build's, the release it follows — MinVer makes the
    /// build after v0.5.0 0.5.1-preview.0.N, and 0.5.1 does not exist yet. The executors of the steps had to guess one.
    /// </summary>
    internal static string PackageVersion(string toolVersion)
    {
        var match = System.Text.RegularExpressions.Regex.Match(toolVersion, @"^(?<major>\d+)\.(?<minor>\d+)\.(?<patch>\d+)-preview\.0\.\d+$", System.Text.RegularExpressions.RegexOptions.ExplicitCapture, TimeSpan.FromSeconds(1));
        return match.Success && int.Parse(match.Groups["patch"].Value, System.Globalization.CultureInfo.InvariantCulture) is var patch and > 0
            ? $"{match.Groups["major"].Value}.{match.Groups["minor"].Value}.{patch - 1}"
            : toolVersion;
    }

    private static StepEdit FusionModulesPackage(string project, bool central)
    {
        var version = PackageVersion(Program.Version);
        return new StepEdit
        {
            Do = "package",
            Project = project,
            Text = central ? "<PackageReference Include=\"FusionModules\" />" : $"<PackageReference Include=\"FusionModules\" Version=\"{version}\" />",
            Why = central
                ? $"central package management: <PackageVersion Include=\"FusionModules\" Version=\"{version}\" /> in Directory.Packages.props too (NU1010 without it); the version of this tool, or a later one"
                : "the version of this tool, or a later one",
        };
    }

    /// <summary>Whether the project references FusionModules: its package reference, or the assembly its compilation references.</summary>
    internal static bool ReferencesFusionModules(Analysis analysis, string project) =>
        analysis.Inventory.Projects.FirstOrDefault(p => p.Name == project)?.PackageReferences.Any(r => r.Id.Equals("FusionModules", StringComparison.OrdinalIgnoreCase)) == true
        || analysis.Sources.FirstOrDefault(s => s.Name == project)?.Compilation.ReferencedAssemblyNames.Any(a => a.Name == "FusionModules") == true;

    /// <summary>
    /// The name of a new project: the solution's convention (projects named without the prefix their assemblies take), and never
    /// the name or the assembly of a project there already — a library named after the project it leaves would be its twin.
    /// </summary>
    private static string NewProject(CodeGraph graph, AssemblyNaming naming, string proposed, bool isModule, HashSet<string> planned)
    {
        var name = naming.ProjectName(proposed);
        var taken = graph.Projects.Values.SelectMany(p => new[] { p.Name, p.AssemblyName }).ToHashSet(StringComparer.OrdinalIgnoreCase);
        name = taken.Contains(name) || taken.Contains(naming.For(name)) ? name + (isModule ? ".Module" : ".Shared") : name;
        var unique = name;
        for (var n = 2; planned.Contains(unique) || taken.Contains(unique); n++)
        {
            unique = $"{name}{n}";
        }

        planned.Add(unique);
        return unique;
    }

    /// <summary>
    /// The names the modules of a variant are proposed under, each once: a module's types' common namespace past the root, else its
    /// function's file; modules of one namespace each take their function's file after it (VSA's use cases of one namespace, eShop's
    /// Quickstart), then a number. A host keeps its name.
    /// </summary>
    /// <summary>The declared module most of a module's types are in (.fusionmodules/boundaries.json): the architect's name for it; null when none has more than half.</summary>
    internal static string? DeclaredName(ConstructionFacts facts, IReadOnlyCollection<int> types)
    {
        var declared = facts.Analysis.DeclaredOf;
        if (declared.Length == 0 || types.Count == 0 || facts.Analysis.Boundaries is not { } boundaries)
        {
            return null;
        }

        return types.Where(t => declared[t] >= 0).GroupBy(t => declared[t]).OrderByDescending(g => g.Count()).FirstOrDefault() is { } most && most.Count() * 2 > types.Count
            ? boundaries.Names[most.Key]
            : null;
    }

    /// <summary>The module of the solution's most of a vertical's types are in: it has a name; null when none has more than half.</summary>
    private static string? ComposedName(ConstructionFacts facts, ModuleComposition? composition, VariantModule module, IReadOnlyCollection<int> types) =>
        module.Kind == "vertical" && types.GroupBy(t => (composition ?? facts.Analysis.Composition)?.ModuleOf(facts.Graph[t].Project), StringComparer.Ordinal).Where(g => g.Key is not null).MaxBy(g => g.Count()) is { } most && most.Count() * 2 > types.Count
            ? most.Key
            : null;

    internal static Dictionary<int, string> ProposedNames(ConstructionFacts facts, Variant variant)
    {
        var typesOf = facts.Tops.Where(variant.Of.ContainsKey).GroupBy(t => variant.Of[t]).ToDictionary(g => g.Key, g => g.ToList());
        var names = Enumerable.Range(0, variant.Modules.Count).ToDictionary(m => m, m => variant.Modules[m].Kind == "host" ? variant.Modules[m].Name
            : DeclaredName(facts, typesOf.GetValueOrDefault(m) ?? []) ?? ComposedName(facts, variant.Composition, variant.Modules[m], typesOf.GetValueOrDefault(m) ?? []) ?? ProposedName(facts, typesOf.GetValueOrDefault(m) ?? [], variant.Modules[m]));
        foreach (var same in names.Where(n => variant.Modules[n.Key].Kind != "host").GroupBy(n => n.Value, StringComparer.Ordinal).Where(g => g.Count() > 1).ToList())
        {
            foreach (var (m, name) in same)
            {
                var key = KeyOf(variant.Modules[m]);
                names[m] = name.EndsWith("." + key, StringComparison.Ordinal) || name == key ? name : $"{name}.{key}";
            }
        }

        // Still the same: the project each comes from, where they come from different ones (eShop's Catalog.API/Extensions and
        // Identity.API/Extensions), before a number.
        foreach (var same in names.Where(n => variant.Modules[n.Key].Kind != "host").GroupBy(n => n.Value, StringComparer.Ordinal).Where(g => g.Count() > 1).ToList())
        {
            if (same.Select(n => ProjectOf(variant.Modules[n.Key])).Distinct(StringComparer.Ordinal).Count() == same.Count() && same.All(n => ProjectOf(variant.Modules[n.Key]).Length > 0))
            {
                foreach (var (m, name) in same)
                {
                    names[m] = $"{ProjectOf(variant.Modules[m])}.{name}";
                }
            }
        }

        // Then the folder each page is in: Pages/Admin/Lesson.cshtml.cs and Pages/Courses/Lesson.cshtml.cs.
        foreach (var same in names.Where(n => variant.Modules[n.Key].Kind != "host").GroupBy(n => n.Value, StringComparer.Ordinal).Where(g => g.Count() > 1).ToList())
        {
            if (same.All(n => n.Value == KeyOf(variant.Modules[n.Key]) && PageFolderOf(variant.Modules[n.Key]).Length > 0))
            {
                foreach (var (m, name) in same)
                {
                    names[m] = $"{PageFolderOf(variant.Modules[m])}.{name}";
                }
            }
        }

        foreach (var same in names.Where(n => variant.Modules[n.Key].Kind != "host").GroupBy(n => n.Value, StringComparer.Ordinal).Where(g => g.Count() > 1).ToList())
        {
            foreach (var ((m, name), k) in same.OrderBy(n => n.Key).Select((n, k) => (n, k)).Skip(1))
            {
                names[m] = $"{name}{k + 1}";
            }
        }

        return names;
    }

    /// <summary>The name a module is proposed under, alone: its types' common namespace past the root, else its function's file.</summary>
    private static string ProposedName(ConstructionFacts facts, List<int> types, VariantModule module)
    {
        var common = Namespaces.Common(types.Select(t => facts.Graph[t].Name));
        var root = facts.RootNamespace;
        // A framework's namespace, or one outside the root, names no module of the solution's (eShop declares extensions in
        // Microsoft.AspNetCore.Hosting): the file or the folder does.
        var framework = common is "Microsoft" or "System" || common.StartsWith("Microsoft.", StringComparison.Ordinal) || common.StartsWith("System.", StringComparison.Ordinal);
        var rest = framework || (root.Length > 0 && !common.StartsWith(root + ".", StringComparison.Ordinal)) ? ""
            : common.Length > root.Length ? common[(root.Length > 0 ? root.Length + 1 : 0)..] : "";
        // Without a root, the common namespace is a whole one already: the solution's name before it doubled it (eShop.eShop.Basket.API).
        return rest.Length == 0 ? KeyOf(module) : root.Length > 0 ? $"{root}.{rest}" : rest;
    }

    private const string PageFile = ".cshtml.cs";

    /// <summary>The folder of the page a module's function is, "Admin" of "App/Pages/Admin/Lesson.cshtml.cs (+2)"; empty for any other function, and for a page in Pages itself.</summary>
    private static string PageFolderOf(VariantModule module) =>
        module.Name.Split(' ')[0].Replace('\\', '/').Split('/') is { Length: > 2 } path && path[^1].EndsWith(PageFile, StringComparison.Ordinal) && path[^2] != "Pages" ? path[^2] : "";

    /// <summary>
    /// A module's function's file, without "Controller": "Orders/OrdersController.cs (+2)" is Orders. A Razor page's is the page's name,
    /// and an Index is its folder's: "Pages/Users/Index.cshtml.cs" is Users.
    /// </summary>
    private static string KeyOf(VariantModule module)
    {
        if (module.Name.Split(' ')[0] is var page && page.EndsWith(PageFile, StringComparison.Ordinal))
        {
            var name = page.Replace('\\', '/').Split('/')[^1][..^PageFile.Length];
            return name == "Index" && PageFolderOf(module) is { Length: > 0 } folder ? folder : name;
        }

        var key = module.Name.StartsWith('[') ? module.Name[(module.Name.IndexOf(']', StringComparison.Ordinal) + 1)..].Trim().Split(' ')[0] : module.Name.Split(' ')[0];
        // A folder's key is its last name: "EventBusRabbitMQ/", the project's own folder, is EventBusRabbitMQ.
        key = System.IO.Path.GetFileNameWithoutExtension(key.Replace('\\', '/').TrimEnd('/').Split('/')[^1]);
        return key.EndsWith("Controller", StringComparison.Ordinal) && key.Length > "Controller".Length ? key[..^"Controller".Length] : key;
    }

    /// <summary>The project a module's function is in, from its name ("Identity.API/Extensions (+1)"); empty when the name has no folder.</summary>
    private static string ProjectOf(VariantModule module)
    {
        var name = module.Name.StartsWith('[') ? module.Name[(module.Name.IndexOf(']', StringComparison.Ordinal) + 1)..].Trim() : module.Name;
        var path = name.Split(' ')[0].Replace('\\', '/');
        return path.Contains('/', StringComparison.Ordinal) ? path.Split('/')[0] : "";
    }

    private static string Slug(string name) => new([.. name.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-')]);

    /// <summary>
    /// The oldest framework among the projects the types come from: the module is referenced by the host and by them. A module
    /// references FusionModules, which targets net8.0 and later: never older than that.
    /// </summary>
    private static string Framework(ConstructionFacts facts, List<int> moving, bool isModule)
    {
        var frameworks = moving.Select(t => facts.Graph[t].Project).Distinct(StringComparer.Ordinal)
            .SelectMany(p => Frameworks(facts, p))
            .OrderBy(Version).ThenBy(f => f, StringComparer.Ordinal).ToList();
        return frameworks.Count == 0 ? isModule ? $"as the projects it comes from, {LeastFramework} at least" : "as the projects it comes from"
            : isModule && TooOld(frameworks[0]) ? LeastFramework : frameworks[0];
    }

    /// <summary>A framework's version, for ordering: net6.0 → 6.0; netstandard, netcoreapp and .NET Framework count as older than any net5+.</summary>
    /// <summary>The version of a net5.0-and-later moniker, by which the steps order frameworks; 0 for any other (netstandard, netcoreapp, net48), which comes first.</summary>
    private static double Version(string framework) =>
        framework.StartsWith("net", StringComparison.OrdinalIgnoreCase) && framework.Length > 3 && char.IsDigit(framework[3]) && framework.Contains('.', StringComparison.Ordinal)
            && double.TryParse(framework[3..].Split('-')[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var version) ? version : 0;

    /// <summary>Whether FusionModules cannot be referenced from a project of this framework.</summary>
    internal static bool TooOld(string framework) => !FusionModules.Tool.Frameworks.CanBeModule([framework]);

    /// <summary>
    /// The projects that will reference FusionModules — the hosts, and the projects that become modules — on a framework it does not
    /// target, then every project on an old framework that references one of them (NU1201: found on MyWarehouse, where Application,
    /// SampleData and Application.UnitTests reference Domain), each with the test projects that reference it: the first step moves them
    /// to net8.0. Found on MyWarehouse (net6.0), where the package restored without its library and ValidateModules did not exist.
    /// </summary>
    private static Step? Retarget(ConstructionFacts facts, VariantMeasures measures, List<int> modules, Func<int, bool> becomesModule, List<string> hosts, List<string> verify, bool central)
    {
        var projects = new SortedSet<string>(hosts, StringComparer.Ordinal);
        foreach (var m in modules.Where(becomesModule))
        {
            if (measures.Modules[m].Home is { } home)
            {
                projects.Add(home);
            }
        }

        bool Old(string project) => Frameworks(facts, project).Any(TooOld);
        var raised = new SortedSet<string>(projects.Where(Old), StringComparer.Ordinal);
        if (raised.Count == 0)
        {
            return null;
        }

        var sources = facts.Analysis.Sources.Select(s => (s.Name, References: facts.Graph.Projects.TryGetValue(s.Name, out var p) ? p.References : [])).ToList();
        var because = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var more = true; more;)
        {
            more = false;
            foreach (var (name, references) in sources.Where(s => !raised.Contains(s.Name) && Old(s.Name)))
            {
                if (references.FirstOrDefault(raised.Contains) is { } reference)
                {
                    raised.Add(name);
                    because[name] = reference;
                    more = true;
                }
            }
        }

        var tests = facts.Analysis.TestSources.Where(t => t.References.Any(raised.Contains)).ToList();
        var edits = raised.Select(p => new StepEdit
        {
            Do = "framework",
            Project = p,
            Text = $"TargetFramework {string.Join(";", Frameworks(facts, p))} → {LeastFramework}",
            Items = [.. tests.Where(t => t.References.Contains(p, StringComparer.Ordinal)).Select(t => t.Name).Order(StringComparer.Ordinal)],
            Why = because.TryGetValue(p, out var reference)
                ? $"it references {reference}, which moves to {LeastFramework} in this step: NU1201 otherwise; the test projects listed reference it and move with it"
                : $"FusionModules targets {LeastFramework} and later: on an older framework its package restores without its library and ValidateModules does not exist; the test projects listed reference it and move with it",
        }).ToList();

        // What builds on the newer framework and breaks at run time, the host now running on it (found on MyWarehouse in Docker: AutoMapper
        // 11 maps nothing on .NET 7 and later — "GenericArguments … MaxInteger … violates the constraint" — and 22 of its 35 integration
        // tests failed after this step; 12.0.1 fixed it).
        foreach (var project in facts.Analysis.Inventory.Projects.OrderBy(p => p.Name, StringComparer.Ordinal))
        {
            foreach (var package in project.PackageReferences.Where(r => r.Id is "AutoMapper" or "AutoMapper.Extensions.Microsoft.DependencyInjection")
                .Where(r => System.Version.TryParse((r.Resolved ?? r.Requested ?? "").Split('-')[0], out var version) && version < new System.Version(12, 0, 1)))
            {
                edits.Add(new StepEdit
                {
                    Do = "package",
                    Project = project.Name,
                    // Under central package management the version is the PackageVersion's (NU1008 for a Version on the reference).
                    Text = central ? $"<PackageVersion Include=\"{package.Id}\" Version=\"12.0.1\" /> in Directory.Packages.props" : $"<PackageReference Include=\"{package.Id}\" Version=\"12.0.1\" />",
                    Why = $"{package.Id} {package.Resolved ?? package.Requested} builds on {LeastFramework} and fails at run time on .NET 7 and later (GenericArguments … MaxInteger … violates the constraint): every mapping, and only the tests show it",
                });
            }
        }

        return new Step
        {
            Id = "framework",
            Kind = "framework",
            Title = $"{string.Join(", ", raised)} to {LeastFramework}, nothing moved",
            Why = "every project that will reference FusionModules must target a framework the package has, and so must every project that references one",
            Edits = edits,
            Unknown = ["the newer SDK's warnings the build did not have before are fixed in this step: a nullable warning by the annotation the code means (! where the value is known to be set, ? on a parameter the override may get null for), a package's own warning (NETSDK1206 of a runtime identifier it ships) by NoWarn in the project that has it"],
            Verify = new StepVerify { Commands = verify, MovedAfter = measures.Moved },
        };
    }

    /// <summary>
    /// Where the host's activation is set: its launch settings and each deployment the repository has (an Aspire AppHost, compose files,
    /// Dockerfiles); without launch settings, UseSetting in the program. One list, not a choice (the executors of the steps had to pick).
    /// </summary>
    private static List<string> Activations(ConstructionFacts facts, string host)
    {
        var places = new List<string>();
        var launch = facts.Analysis.Sources.FirstOrDefault(s => s.Name == host) is { } source && File.Exists(System.IO.Path.Combine(source.Directory, "Properties", "launchSettings.json"));
        places.Add(launch
            ? $"{host}/Properties/launchSettings.json: ASPNETCORE_HOSTINGSTARTUPASSEMBLIES in each profile's environmentVariables"
            : $"{host}'s program: builder.WebHost.UseSetting(WebHostDefaults.HostingStartupAssembliesKey, \"…\") before Build()");
        foreach (var apphost in facts.Analysis.Inventory.Projects.Where(p => p.PackageReferences.Any(r => r.Id.StartsWith("Aspire.Hosting.AppHost", StringComparison.OrdinalIgnoreCase))).Select(p => p.Name).Order(StringComparer.Ordinal))
        {
            places.Add($"{apphost}: .WithEnvironment(\"ASPNETCORE_HOSTINGSTARTUPASSEMBLIES\", \"…\") on {host}'s resource");
        }

        foreach (var file in Deployments(facts.Analysis.Inventory.Root))
        {
            places.Add($"{file}: ASPNETCORE_HOSTINGSTARTUPASSEMBLIES where it runs {host}");
        }

        return places;
    }

    /// <summary>The compose files and Dockerfiles under the repository's root, as paths from it, without bin, obj and dot folders.</summary>
    private static List<string> Deployments(string root)
    {
        var found = new List<string>();
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
        {
            return found;
        }

        void Walk(string directory, int depth)
        {
            foreach (var file in Directory.EnumerateFiles(directory))
            {
                var name = System.IO.Path.GetFileName(file);
                if (name.Equals("Dockerfile", StringComparison.OrdinalIgnoreCase)
                    || ((name.StartsWith("docker-compose", StringComparison.OrdinalIgnoreCase) || name.StartsWith("compose", StringComparison.OrdinalIgnoreCase))
                        && (name.EndsWith(".yml", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase))))
                {
                    found.Add(System.IO.Path.GetRelativePath(root, file).Replace('\\', '/'));
                }
            }

            if (depth < 5)
            {
                foreach (var sub in Directory.EnumerateDirectories(directory).Where(d => System.IO.Path.GetFileName(d) is var n && !n.StartsWith('.') && n is not ("bin" or "obj" or "node_modules")))
                {
                    Walk(sub, depth + 1);
                }
            }
        }

        Walk(root, 0);
        return [.. found.Order(StringComparer.Ordinal)];
    }

    /// <summary>The ImplicitUsings and Nullable the projects set in their own project files, the first found: a new project takes them too.</summary>
    private static List<string> Properties(ConstructionFacts facts, List<string> projects)
    {
        var found = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var project in projects)
        {
            if (!facts.Graph.Projects.TryGetValue(project, out var node) || !File.Exists(node.Path))
            {
                continue;
            }

            if (ProjectXml.Parse(File.ReadAllText(node.Path)) is { } document)
            {
                foreach (var property in ProjectXml.Properties(document, "ImplicitUsings").Concat(ProjectXml.Properties(document, "Nullable")).Where(property => property.Value.Trim().Length > 0))
                {
                    found.TryAdd(property.Name.LocalName, property.Value.Trim());
                }
            }
        }

        return [.. found.Select(f => $"{f.Key} {f.Value}")];
    }

    /// <summary>The edit that adds a project to the solution, with what to do where the SDK's command fails on a .slnx (SDK 11 did on fitnet).</summary>
    private static StepEdit AddToSolution(string name, string solution) => solution.EndsWith("proj", StringComparison.OrdinalIgnoreCase) ? new()
    {
        // The input is a project: there is no solution to add to (it read "dotnet sln Host.csproj add …").
        Do = "add-to-solution",
        Project = name,
        Why = $"no solution file: the input is the project {solution}, and the new project is built and read through the <ProjectReference> that reaches it from there",
    } : new()
    {
        Do = "add-to-solution",
        Project = name,
        Text = $"dotnet sln {solution} add --include-references false src/{name}/{name}.csproj",
        Why = "a project not in the solution is not built by its build, nor read by modularize; --include-references false, or the SDK (10 and later) adds the projects it references again and fails on a file name the solution folder has (MyWarehouse: \"already contains a project with file name\"), leaving the project out — an older SDK without the option: drop it"
            + (solution.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase) ? $"; where the command fails, add <Project Path=\"src/{name}/{name}.csproj\" /> to {solution} by hand" : ""),
    };

    /// <summary>
    /// The namespace of a module's class: its types' common namespace past the solution's root, else the root and the project's name —
    /// two modules' classes in one namespace (MyWarehouse.Module twice) are one name to a project that sees both, a test host.
    /// </summary>
    private static string ModuleNamespace(ConstructionFacts facts, List<int> types, string project, string root, HashSet<string> used)
    {
        var common = Namespaces.Common(types.Select(t => facts.Graph[t].Name));
        var space = common.Length > root.Length && !used.Contains(common) ? common
            : root.Length == 0 || project.StartsWith(root + ".", StringComparison.Ordinal) ? project
            : $"{root}.{project}";

        // A namespace named as a type of the solution hides it in every file under the root (CS0118, found on MyWarehouse: the
        // namespace MyWarehouse.Product and the entity Product): such a last part takes "Module".
        var simple = facts.Tops.Select(t => facts.Graph[t].Name).Select(n => n.Split('<')[0]).Select(n => n[(n.LastIndexOf('.') + 1)..]).ToHashSet(StringComparer.Ordinal);
        var last = space[(space.LastIndexOf('.') + 1)..];
        if (space != common && simple.Contains(last))
        {
            space += "Module";
        }

        // The fallback is a name too: never one another module's class has.
        var unique = space;
        for (var n = 2; used.Contains(unique); n++)
        {
            unique = $"{space}{n}";
        }

        used.Add(unique);
        return unique;
    }

    /// <summary>The scans a module's class makes, as a test host repeats them: typeof the module's class, qualified.</summary>
    private static IEnumerable<string> ScanCalls(ConstructionFacts facts, Declarations declarations, List<int> moving, List<Companion> companions, string space) =>
        Scans(facts, declarations, moving, companions, space).Where(e => !e.Why!.Contains(" is private to ", StringComparison.Ordinal)).Select(e => e.Text!.Replace("typeof(Module)", $"typeof({space}.Module)", StringComparison.Ordinal).Replace("<Module>", $"<{space}.Module>", StringComparison.Ordinal)).Distinct(StringComparer.Ordinal);

    /// <summary>
    /// The moves of types to where they go: a file whose types all go to one place moves whole, else each declaration by its lines; the
    /// other files of a partial type (a migration's Designer) go with it. A contract says so, public there.
    /// </summary>
    private static List<StepEdit> Moves(ConstructionFacts facts, Declarations declarations, HashSet<int> moveList, Func<int, string> target, Func<int, string?> contract)
    {
        var graph = facts.Graph;
        var edits = new List<StepEdit>();
        foreach (var file in moveList.GroupBy(t => (graph[t].Project, graph[t].File)).OrderBy(g => g.Key.Project, StringComparer.Ordinal).ThenBy(g => g.Key.File, StringComparer.Ordinal))
        {
            var all = facts.Tops.Where(t => graph[t].Project == file.Key.Project && graph[t].File == file.Key.File).Concat(file).Distinct().ToList();
            var whole = all.All(moveList.Contains) && all.Select(target).Distinct(StringComparer.Ordinal).Count() == 1
                && !declarations.HasOthers(file.Key.Project, file.Key.File, all.Select(t => graph[t].Name));
            foreach (var type in whole ? file.Take(1) : file.OrderBy(t => graph[t].Line))
            {
                var why = contract(type);
                edits.Add(new StepEdit
                {
                    Do = "move",
                    Project = file.Key.Project,
                    File = file.Key.File,
                    To = target(type),
                    Type = whole ? null : graph[type].Name,
                    Lines = whole ? null : declarations.Lines(graph[type]),
                    Why = whole ? $"the whole file: {string.Join(", ", file.Select(t => graph[t].Name).Order(StringComparer.Ordinal))}" : null,
                    Text = why is not null ? $"a contract, public there: {why}" : "keep its namespace: a host importing it is fine (MOD0004 counts real use only)",
                    Rule = why is not null ? "MOD0001" : null,
                });
            }
        }

        var listed = edits.Select(e => (e.Project, File: e.File?.Replace('\\', '/'))).ToHashSet();
        edits.AddRange(Partials(declarations, moveList.Order().Select(t => (graph[t].Project, graph[t].Name, target(t))), listed));
        return edits;
    }

    /// <summary>The other files of a partial type, each moved with it once: a migration's Designer file (found on fitnet).</summary>
    private static IEnumerable<StepEdit> Partials(Declarations declarations, IEnumerable<(string Project, string Name, string To)> types, HashSet<(string? Project, string? File)> listed)
    {
        foreach (var (project, name, to) in types)
        {
            foreach (var part in declarations.Files(project, name).Where(f => listed.Add((project, f))))
            {
                yield return new StepEdit { Do = "move", Project = project, File = part, To = to, Text = $"the rest of the partial {name}", Why = declarations.HasOthers(project, part, [name]) ? null : "the whole file" };
            }
        }
    }

    /// <summary>What a move leaves behind and the repository's analyzers may fail the build on.</summary>
    private const string NewerFramework = "the moved code compiles on the module's newer framework, whose annotations may give it nullable warnings it did not have: fixed in this step by the annotation the code means (! where the value is known to be set, ? where null may come)";

    private static string[] Frameworks(ConstructionFacts facts, string project) =>
        [.. facts.Analysis.Inventory.Projects.FirstOrDefault(p => p.Name == project)?.TargetFrameworks ?? []];

    private const string Leftovers = "what the moves leave unused — a using, a parameter, a method emptied to one statement or none, the GlobalUsings.cs of a project left without code: removed or simplified in this step where the build's analyzers fail on it";

    /// <summary>
    /// A registration call that moves into the module's class: where it goes, by what it is called on, and what it needs there — the
    /// pipeline calls of its method stay in the host's pipeline in its place; an extension on WebApplication takes the module's
    /// IApplicationBuilder; an argument internal to the host is given by its value (found on fitnet and MyWarehouse).
    /// </summary>
    private static StepEdit Registration(Declarations.RegistrationCall call, string project)
    {
        var where = call.Receiver switch
        {
            "configuration" => "ConfigureAppConfiguration — on its IConfigurationBuilder; a HostBuilderContext parameter of the method becomes the WebHostBuilderContext it is given (the same Configuration and HostingEnvironment)",
            "services" => "ConfigureServices — on builder.Services",
            "app" => "Configure — inside app.UseEndpoints for a Map…, before it for a Use… or another call on the app",
            _ when call.Method.StartsWith("Use", StringComparison.Ordinal) || call.Method.StartsWith("Map", StringComparison.Ordinal) => "Configure — inside app.UseEndpoints for a Map…, before it for a Use…",
            _ => "ConfigureServices — on the builder it was called on",
        };
        var notes = new List<string>();
        if (call.FirstType == "WebApplication")
        {
            notes.Add($"{call.Method} extends WebApplication: make it extend IApplicationBuilder, the type Module.Configure has, and call its Map… inside app.UseEndpoints(endpoints => …); "
                + "what it read of app.Configuration (a flag check does) it reads from app.ApplicationServices.GetRequiredService<IConfiguration>() — IApplicationBuilder has no Configuration (CS1061)");
        }
        else if (call.FirstType is "WebApplicationBuilder" or "HostApplicationBuilder")
        {
            notes.Add($"{call.Method} extends {call.FirstType}: make it extend IHostApplicationBuilder, the type Module.ConfigureServices has — its Services, Configuration and Environment are there (CS1929)");
        }
        else if (call.FirstType is "IHostBuilder" or "IWebHostBuilder")
        {
            notes.Add($"{call.Method} extends {call.FirstType}, which a module is not given: Module.ConfigureServices has an IHostApplicationBuilder — what it does in ConfigureServices((context, services) => …) it does on builder.Services, with builder.Configuration and builder.Environment for the context (CS1929)");
        }

        foreach (var argument in call.CallerArguments)
        {
            notes.Add(argument.Contains("(\"", StringComparison.Ordinal)
                ? $"{argument.Split(' ')[0]} is {call.Project}'s and internal: pass {argument[(argument.IndexOf('(', StringComparison.Ordinal) + 1)..^1]} instead"
                : $"{argument} is {call.Project}'s: in the module, builder.Configuration and builder.Environment (ConfigureServices), app.ApplicationServices (Configure)");
        }

        return new StepEdit
        {
            Do = "registration",
            Project = call.Project,
            File = call.File,
            Lines = [call.Line],
            To = project,
            Text = call.Call,
            Items = notes.Count > 0 ? notes : null,
            Why = call.Pipeline.Count > 0
                ? $"its method calls {string.Join(", ", call.Pipeline.Select(c => $"app.{c}()"))}: the host's pipeline, which a module's Configure runs after — those calls take its place here, in the same order; what else the method does goes into Module.{where}"
                : $"into Module.{where}, and deleted here: the module registers its own types",
        };
    }

    /// <summary>
    /// A moved extension method of a name a host calls, in a namespace the host imports, is a candidate of the call: the compiler
    /// counts the module as used and MOD0004 fails the host (tests/FusionModules.Analyzers.Tests/SharedNamespaceTests.cs). It moves
    /// to a namespace of the module's own.
    /// </summary>
    private static IEnumerable<StepEdit> SharedNamespaces(ConstructionFacts facts, Declarations declarations, List<int> moving, List<(string Host, (string Namespace, string Name) Call)> calls, string own)
    {
        foreach (var type in moving.Order())
        {
            var clashes = declarations.Extensions(facts.Graph[type]).Where(e => calls.Any(c => c.Call == e)).ToList();
            if (clashes.Count > 0)
            {
                var space = clashes[0].Namespace;
                var target = space == own ? own + ".Module" : own;
                yield return new StepEdit
                {
                    Do = "namespace",
                    Type = facts.Graph[type].Name,
                    Project = facts.Graph[type].Project,
                    File = facts.Graph[type].File,
                    To = target,
                    Items = [.. clashes.Select(c => $"{c.Name}: {string.Join(", ", calls.Where(x => x.Call == c).Select(x => x.Host).Distinct(StringComparer.Ordinal))} calls a {c.Name} with {c.Namespace} imported")],
                    Rule = "MOD0004",
                    Why = "an extension of a name the host calls, in a namespace it imports, is a candidate of the call: the compiler counts the module as used",
                };
            }
        }
    }

    private static IEnumerable<StepEdit> Packages(Declarations declarations, IEnumerable<(string Project, string Name)> moving, string project, Repository repository, bool web)
    {
        var byPackage = new SortedDictionary<string, (string? Version, SortedSet<string> Why)>(StringComparer.Ordinal);
        foreach (var (from, typeName) in moving)
        {
            foreach (var (package, version, why) in declarations.Packages(from, typeName, web))
            {
                if (!byPackage.TryGetValue(package, out var entry))
                {
                    byPackage[package] = entry = (version, new SortedSet<string>(StringComparer.Ordinal));
                }

                entry.Why.Add(why);
            }
        }

        foreach (var (package, (version, why)) in byPackage)
        {
            var reference = repository.Central ? $"<PackageReference Include=\"{package}\" />" : $"<PackageReference Include=\"{package}\" Version=\"{version ?? "…"}\" />";
            var where = !repository.Central ? null
                : repository.CentralVersions.TryGetValue(package, out var central) ? $"its PackageVersion {central} is in Directory.Packages.props"
                : $"no PackageVersion in Directory.Packages.props yet: add <PackageVersion Include=\"{package}\" Version=\"{version ?? "…"}\" /> (NU1010 without it)";
            yield return new StepEdit
            {
                Do = "package",
                Project = project,
                Text = reference,
                Why = $"{string.Join(", ", why.Take(3))}{(why.Count > 3 ? ", …" : "")}{(where is null ? "" : "; " + where)}",
            };
        }
    }

    /// <summary>
    /// A moving type whose base types or interfaces stay outside the module: they must be as visible as it is (CS0060). A type at home
    /// already is visible as it was (found on VSA, where a type that stays was asked, and on sample 03, the module class there already).
    /// </summary>
    private static IEnumerable<StepEdit> BaseVisibility(ConstructionFacts facts, Declarations declarations, List<int> moving, List<int> types, bool isModule)
    {
        if (!isModule)
        {
            yield break;
        }

        var inModule = types.ToHashSet();
        foreach (var type in moving.Order())
        {
            var bases = declarations.BaseTypes(facts.Graph[type]).Where(b => facts.Graph.Find(b) is { } node && !inModule.Contains(facts.Graph[node].Top)).Select(b => facts.Graph[facts.Graph.Find(b)!.Value].Name).ToList();
            if (bases.Count > 0)
            {
                yield return new StepEdit { Do = "visibility", Type = facts.Graph[type].Name, Items = bases, Why = "its base types or interfaces stay outside: as visible as it is (CS0060), or moved with it" };
            }
        }
    }

    /// <summary>
    /// For each module, the types something outside it names, with who: another module, the host, shared code, or code no entry reaches
    /// outside it. A registration call does not count: it moves into the module's class. Whether each may be a contract — what its code
    /// names — is the caller's to judge (Closure). Code no entry reaches in the module's home is the module's, and named outside it too.
    /// </summary>
    private static Dictionary<int, Dictionary<int, string>> Contracts(ConstructionFacts facts, Variant variant, Declarations declarations, List<Companion> unreached, Dictionary<int, List<int>> typesOf, List<int> modules, Func<Companion, int, bool> companionOf, Func<int, IReadOnlySet<string>> homeOf, Func<int, bool> shared, Func<int, bool> stays)
    {
        var graph = facts.Graph;
        var result = new Dictionary<int, Dictionary<int, string>>();
        foreach (var m in modules.Where(m => !shared(m)))
        {
            var home = homeOf(m);
            var own = (typesOf.GetValueOrDefault(m) ?? []).Where(t => !stays(t))
                .Concat(unreached.Where(u => home.Contains(u.Project)).Select(u => graph.Find(u.Id)).OfType<int>())
                .ToHashSet();
            var users = new SortedDictionary<int, SortedSet<string>>();
            void Use(int to, string by) => (users.TryGetValue(to, out var set) ? set : users[to] = new SortedSet<string>(StringComparer.Ordinal)).Add(by);

            foreach (var (project, name, _, id) in declarations.TopLevel().Where(d => !declarations.IsGeneratedInProgram(d.Project, d.Name) && !declarations.IsStatements(d.Project, d.Name)))
            {
                string by;
                if (graph.Find(id) is { } node && variant.Of.TryGetValue(graph[node].Top, out var other))
                {
                    if (other == m)
                    {
                        continue;
                    }

                    by = shared(other) && variant.Modules[other].Kind != "host" ? $"{variant.Modules[other].Name} (shared code)" : variant.Modules[other].Name;
                }
                else
                {
                    // Code no entry reaches in the module's own project, or that travels with it, is the module's.
                    var companion = unreached.FirstOrDefault(u => u.Project == project && u.Name == name);
                    if (companion is null || home.Contains(companion.Project) || companionOf(companion, m))
                    {
                        continue;
                    }

                    by = $"{name} (no entry reaches it)";
                }

                foreach (var to in declarations.Named(project, name, registrations: false).Select(graph.Find).OfType<int>().Select(n => graph[n].Top).Where(own.Contains))
                {
                    Use(to, by);
                }
            }

            foreach (var use in declarations.ProgramUses().Where(u => u.Registration is null && !home.Contains(u.Project)))
            {
                if (graph.Find(use.Target) is { } node && own.Contains(graph[node].Top))
                {
                    Use(graph[node].Top, $"the program of {use.Project}");
                }
            }

            if (users.Count > 0)
            {
                result[m] = users.ToDictionary(u => u.Key, u => $"named by {string.Join(", ", u.Value.Take(3))}{(u.Value.Count > 3 ? ", …" : "")}");
            }
        }

        return result;
    }

    private static readonly string[] ContractSuffixes = [".Contracts", ".ModuleContracts"];

    /// <summary>
    /// The contract library: a library of that name a run before made (the second run proposed another, found on MyWarehouse and fitnet),
    /// or the only contract library there is,
    /// else the solution's root namespace (or its name) and .Contracts, unless a project has it, then .ModuleContracts.
    /// </summary>
    internal static (string Name, bool Exists) ContractsProject(ConstructionFacts facts, AssemblyNaming naming)
    {
        var root = facts.RootNamespace;
        var names = ContractSuffixes.Select(suffix => naming.ProjectName((root.Length > 0 ? root : facts.Stem) + suffix)).ToList();
        foreach (var name in names)
        {
            if (facts.Graph.Projects.TryGetValue(name, out var made) && !made.IsModule && !facts.Graph.Mains.ContainsKey(name))
            {
                return (name, true);
            }
        }

        // The solution's own, by whatever name before the suffix: a solution named MySolution with a Shop.Contracts was given a second
        // library beside it, and the first one emptied (the first run of 0.21). Of several, which one is the author's to say.
        if (Measures.ContractLibraries(facts.Graph).ToList() is [var own])
        {
            return (own, true);
        }

        var taken = facts.Graph.Projects.Values.SelectMany(p => new[] { p.Name, p.AssemblyName }).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return (taken.Contains(names[0]) || taken.Contains(naming.For(names[0])) ? names[1] : names[0], false);
    }

    /// <summary>The step that creates the contract library before any module needs it, and references it from the code outside the modules that names it; null when a run before made it and nothing is left to do.</summary>
    private static Step? ContractsStep(ConstructionFacts facts, Dictionary<int, Dictionary<int, string>> contracts, string project, bool exists, string solution, List<string> hosts, List<string> outside, VariantMeasures measures, List<string> verify, List<string> properties, List<StepEdit> moves, List<StepEdit> extras)
    {
        var graph = facts.Graph;
        var all = contracts.Values.SelectMany(c => c.Keys).Where(t => graph[t].Project != project).ToHashSet();
        var framework = hosts.SelectMany(h => Frameworks(facts, h)).Where(f => !TooOld(f)).OrderBy(Version).ThenBy(f => f, StringComparer.Ordinal).FirstOrDefault() ?? LeastFramework;

        // A project that stays on an older framework and references the library: the library targets that one, which a module on a
        // newer framework references as well (found on MyWarehouse: Infrastructure, net6.0, and a net8.0 Contracts — NU1201).
        var older = outside.Where(o => !hosts.Contains(o, StringComparer.Ordinal))
            .SelectMany(o => Frameworks(facts, o))
            .Where(f => Version(f) > 0 && Version(f) < Version(framework)).OrderBy(Version).FirstOrDefault();
        if (older is not null)
        {
            framework = older;
        }

        if (exists && all.Count == 0 && outside.Count == 0)
        {
            return null;
        }

        return new Step
        {
            Id = "contracts",
            Kind = "contracts",
            Title = $"{project}: the contract library, {all.Count} type(s) moved in",
            Why = "a module's types are internal (MOD0001): what the host and other modules name of a module is in a library they all reference",
            Edits =
            [
                .. exists ? Array.Empty<StepEdit>() :
                [
                    new StepEdit { Do = "create-project", Project = project, Path = $"src/{project}/{project}.csproj", Text = $"<Project Sdk=\"Microsoft.NET.Sdk\">, TargetFramework {framework}{(properties.Count > 0 ? ", " + string.Join(", ", properties) : "")}", Why = "a library, not a module: its types stay public" },
                    AddToSolution(project, solution),
                ],
                .. outside.Select(p => new StepEdit { Do = "reference", Project = p, To = project, Why = "its code names a contract this step moves there" }),
                .. moves,
                .. extras,
            ],
            Verify = new StepVerify { Commands = verify, MovedAfter = measures.Moved },
            Decisions = ["contract-form: each contract moves whole; an interface the module implements, or a message it handles, can replace it later"],
        };
    }

    private static IEnumerable<StepEdit> Scans(ConstructionFacts facts, Declarations declarations, List<int> moving, List<Companion> companions, string project)
    {
        // A scan the moved code makes itself, of a type that moves with it, already scans the module's assembly: a second one registers each
        // handler twice (found on fitnet: MediationModule scans typeof(IContractsModule).Assembly, and ContractSignedEventHandler ran twice).
        var graph = facts.Graph;
        var here = moving.ToHashSet();
        var companionIds = companions.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        bool Here(int node) => here.Contains(graph[node].Top) || companionIds.Contains(graph[graph[node].Top].Id);
        var travelling = facts.Graph.Scans.Where(s => s.Owner is { } owner && Here(owner) && s.Marker is { } marker && Here(marker)).Select(s => s.Kind).ToHashSet(StringComparer.Ordinal);
        foreach (var scan in facts.Graph.Scans.Where(s => s.Project is not null && s.Kind != "unknown" && !travelling.Contains(s.Kind)))
        {
            var moved = moving.Where(t => facts.Graph[t].Project == scan.Project && declarations.Kinds(facts.Graph[t]).Contains(scan.Kind)).Select(t => facts.Graph[t].Name)
                .Concat(companions.Where(c => c.Project == scan.Project && (c.Kind == scan.Kind || c.Kind + "s" == scan.Kind || declarations.Kinds(c.Project, c.Name).Contains(scan.Kind))).Select(c => c.Name))
                .Distinct(StringComparer.Ordinal).ToList();
            if (moved.Count > 0)
            {
                yield return new StepEdit
                {
                    // Where the scan is (its file and line) and where its call goes, as a registration's edit says them.
                    Do = "scan",
                    Project = scan.Project,
                    To = project,
                    Text = ScanCall(scan),
                    File = scan.File,
                    Lines = [scan.Line],
                    Items = [.. moved.Order(StringComparer.Ordinal)],
                    Why = $"{scan.Project} registers its {scan.Kind} by scanning its own assembly: moved out, these are not registered, and the build stays green — "
                        + (scan.Kind == "validators" ? "includeInternalTypes: MOD0001 makes them internal; " : "")
                        + (scan.Private ? "" : $"add the call to Module.ConfigureServices on builder.Services (the one in {scan.Project} stays for what is left there)") + Reach(scan),
                };
            }
        }
    }

    /// <summary>
    /// The scan as the module's class makes it, valid C#: a ...Containing scan takes the module's class as its type argument, another the
    /// module's assembly; validators with includeInternalTypes, which MOD0001 makes them (the text was not C# before).
    /// </summary>
    private static string ScanCall(AssemblyScan scan)
    {
        var internals = scan.Kind == "validators" ? "includeInternalTypes: true" : "";
        return scan.Call.EndsWith("Containing", StringComparison.Ordinal)
            ? $"{scan.Call}<Module>({internals})"
            : $"{scan.Call}(typeof(Module).Assembly{(internals.Length > 0 ? ", " + internals : "")})";
    }

    /// <summary>What keeps a scan of the solution's own from working in a module: a private method, and GetExportedTypes, which sees no internal type.</summary>
    private static string Reach(AssemblyScan scan) =>
        (scan.Private ? $"{scan.Call} is private to {scan.Declarer}: the module cannot call it — make it reachable (a protected constructor of {scan.Declarer} that takes the assembly, and a type of the module's own deriving from it that passes typeof(Module).Assembly; the module's own registration then finds that type)" : "")
        + (scan.ExportedOnly ? $"; {scan.Call} reads GetExportedTypes(), which sees no internal type, and MOD0001 makes the module's types internal: GetTypes() instead — the build stays green, and only at run time are they missing" : "");

    /// <summary>A type no entry reaches: where it is, what it is, and the placed types it names.</summary>
    internal sealed record Companion(string Project, string Name, string File, string Kind, HashSet<int> Named, string Id);


    private static List<Companion> Unreached(ConstructionFacts facts, Declarations declarations)
    {
        var graph = facts.Graph;
        var placed = facts.Tops.ToHashSet();
        var list = new List<Companion>();
        foreach (var (project, name, file, id) in declarations.TopLevel())
        {
            if (graph.Find(id) is { } node && placed.Contains(graph[node].Top))
            {
                continue;
            }

            var named = declarations.Named(project, name).Select(graph.Find).OfType<int>().Select(n => graph[n].Top).Where(placed.Contains).ToHashSet();
            list.Add(new Companion(project, name, file, declarations.CompanionKind(project, name), named, id));
        }

        return list;
    }

    private static IEnumerable<string> UnknownScans(ConstructionFacts facts, List<int> moving)
    {
        var projects = moving.Select(t => facts.Graph[t].Project).ToHashSet(StringComparer.Ordinal);
        foreach (var scan in facts.Graph.Scans.Where(s => (s.Project is null || s.Kind == "unknown") && s.Owner is { } owner && projects.Contains(facts.Graph[owner].Project)))
        {
            yield return $"{scan.Call}({scan.Argument}) at {scan.File}:{scan.Line} scans an assembly the source does not name: compare's registrations show whether a moved type is still registered";
        }

        yield return "registrations by reflection or configuration: compare's registrations and endpoints before and after";
    }

    /// <summary>Simple names two of the solution's types share, each with the full names: a using of both namespaces is CS0104.</summary>
    private static Dictionary<string, List<string>> SimpleNames(ConstructionFacts facts) => facts.Tops.GroupBy(t => Simple(facts.Graph[t].Name), StringComparer.Ordinal)
        .Select(g => (g.Key, Names: g.Select(t => facts.Graph[t].Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList()))
        .Where(g => g.Names.Count > 1).ToDictionary(g => g.Key, g => g.Names, StringComparer.Ordinal);

    private static string Simple(string name)
    {
        var plain = name.Split('<')[0];
        return plain.LastIndexOf('.') is var dot and >= 0 ? plain[(dot + 1)..] : plain;
    }

    private static IEnumerable<StepEdit> Ambiguities(ConstructionFacts facts, Dictionary<string, List<string>> simple, List<int> moving, string project)
    {
        var clashes = moving.Select(t => Simple(facts.Graph[t].Name)).Distinct(StringComparer.Ordinal).Where(simple.ContainsKey).Order(StringComparer.Ordinal).ToList();
        if (clashes.Count > 0)
        {
            yield return new StepEdit { Do = "ambiguity", Project = project, Items = [.. clashes.Select(c => $"{c}: {string.Join(", ", simple[c])}")], Why = "one simple name in two namespaces: where both are imported it is CS0104 — qualify or alias" };
        }
    }

    /// <summary>The mocking libraries, whose proxies of an internal type need InternalsVisibleTo DynamicProxyGenAssembly2.</summary>
    private static readonly string[] Mocking = ["Moq", "NSubstitute", "FakeItEasy", "Castle.Core"];

    /// <summary>
    /// The test projects that name what lands in the project: a reference to it where they have none, and, for a module, InternalsVisibleTo
    /// for what MOD0001 makes internal — moved in or there already (found on MyWarehouse: WebApi.UnitTests constructs ListResponseModel).
    /// </summary>

    private static IEnumerable<StepEdit> Tests(ConstructionFacts facts, Dictionary<string, HashSet<string>> namedByTests, List<(string Project, string Name)> landing, Declarations declarations, HashSet<string> moving, string project, string? assembly)
    {
        var ids = landing.Select(l => (l.Name, Id: declarations.IdOf(l.Project, l.Name))).Where(l => l.Id is not null).ToList();
        foreach (var test in facts.Analysis.TestSources)
        {
            var named = namedByTests.GetValueOrDefault(test.Name) ?? new HashSet<string>(StringComparer.Ordinal);
            var uses = ids.Where(l => named.Contains(l.Id!)).ToList();
            var needsReference = uses.Any(l => moving.Contains(l.Id!)) && !test.References.Contains(project, StringComparer.Ordinal);
            if (uses.Count == 0 || (assembly is null && !needsReference))
            {
                continue;
            }

            var parts = new List<string>();
            if (needsReference)
            {
                parts.Add($"<ProjectReference> to {project}");
            }

            if (assembly is not null)
            {
                parts.Add($"<InternalsVisibleTo Include=\"{test.AssemblyName}\" /> in {project}'s project file");

                // A mocking library proxies an interface from an assembly of its own: an internal one it sees only by that name (found on
                // MyWarehouse: Moq could not mock Account's IUserService, and six tests failed).
                var packages = facts.Analysis.Inventory?.Projects.FirstOrDefault(p => p.Name == test.Name)?.PackageReferences.Select(r => r.Id) ?? [];
                if (packages.Any(id => Mocking.Contains(id, StringComparer.OrdinalIgnoreCase)))
                {
                    parts.Add($"<InternalsVisibleTo Include=\"DynamicProxyGenAssembly2\" /> too: it mocks the module's internal interfaces");
                }
            }

            yield return new StepEdit
            {
                Do = "tests",
                Project = test.Name,
                To = project,
                Items = [.. uses.Select(l => l.Name).Order(StringComparer.Ordinal)],
                Text = string.Join(", and ", parts),
                Why = "the tests name these types: CS0246 without the reference, CS0122 once MOD0001 makes them internal",
            };
        }
    }

    /// <summary>The dependencies of shared code on verticals that neither the contracts nor the shared code's own project take: an interface each.</summary>
    private static Step Invert(ConstructionFacts facts, List<(int From, int To)> pairs, List<string> verify, Func<int, string> destination)
    {
        var graph = facts.Graph;
        return new Step
        {
            Id = "invert",
            Kind = "invert",
            Title = $"{pairs.Count} dependenc(ies) of shared code on verticals, to turn around",
            Why = "shared code that names a vertical's type puts that vertical in everything that uses it",
            Edits =
            [
                .. pairs.OrderBy(p => p.From).ThenBy(p => p.To).Select(p => new StepEdit
                {
                    Do = "invert",
                    Project = graph[p.From].Project,
                    Type = graph[p.From].Name,
                    To = graph[p.To].Name,
                    Text = $"an interface in {graph[p.From].Project}, in the file of {graph[p.From].Name}, with what it uses of {graph[p.To].Name}; {graph[p.To].Name} implements it, {graph[p.From].Name} names only the interface, and the implementation is registered where {graph[p.To].Name} is"
                        + (destination(p.From) != graph[p.From].Project ? $" — the file moves to {destination(p.From)} in its step, the interface with it, and the vertical's module references {destination(p.From)}" : ""),
                    Why = $"{graph[p.To].Name} cannot be a contract, nor stay in {graph[p.From].Project}",
                }),
            ],
            Verify = new StepVerify { Commands = verify, MovedAfter = 0 },
        };
    }
}

/// <summary>How the solution names assemblies: a prefix or suffix of the project's name, set once in Directory.Build.props.</summary>
internal sealed class AssemblyNaming(string prefix, string suffix, bool inProjectFiles = false)
{
    public static AssemblyNaming Of(Analysis analysis)
    {
        var forms = analysis.Sources.Where(s => s.AssemblyName != s.Name && s.AssemblyName.Contains(s.Name, StringComparison.Ordinal))
            .Select(s => (Prefix: s.AssemblyName[..s.AssemblyName.IndexOf(s.Name, StringComparison.Ordinal)], Suffix: s.AssemblyName[(s.AssemblyName.IndexOf(s.Name, StringComparison.Ordinal) + s.Name.Length)..]))
            .ToList();
        // Where the name is set: in each project file (MyWarehouse), or once in Directory.Build.props.
        var inFiles = analysis.Sources.Any(s => s.AssemblyName != s.Name && System.IO.File.Exists(s.Path)
            && System.IO.File.ReadAllText(s.Path).Contains("<AssemblyName>", StringComparison.Ordinal));
        return forms.Count > 0 && forms.Count * 2 >= analysis.Sources.Count && forms.Distinct().Count() == 1
            ? new AssemblyNaming(forms[0].Prefix, forms[0].Suffix, inFiles) : new AssemblyNaming("", "");
    }

    public string For(string project) => prefix + project + suffix;

    /// <summary>A proposed name as the solution names its projects: without the prefix and suffix its assemblies take.</summary>
    public string ProjectName(string proposed)
    {
        var name = prefix.Length > 0 && proposed.StartsWith(prefix, StringComparison.Ordinal) && proposed.Length > prefix.Length ? proposed[prefix.Length..] : proposed;
        return suffix.Length > 0 && name.EndsWith(suffix, StringComparison.Ordinal) && name.Length > suffix.Length ? name[..^suffix.Length] : name;
    }

    public string? Note(string project) => prefix.Length + suffix.Length == 0 ? null
        : inProjectFiles ? $"its assembly is {For(project)}, as each of the solution's projects sets it in its project file — activate that name"
        : $"its assembly will be {For(project)}: the solution's projects take a prefix or suffix from Directory.Build.props — activate that name";

    /// <summary>The property a new project sets for its assembly's name, where the solution's projects set it each in its file.</summary>
    public string? Property(string project) => inProjectFiles && prefix.Length + suffix.Length > 0 ? $"AssemblyName {For(project)}" : null;
}
