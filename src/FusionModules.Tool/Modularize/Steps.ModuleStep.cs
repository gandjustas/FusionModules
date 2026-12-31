namespace FusionModules.Tool.Modularize;

internal static partial class Steps
{
    /// <summary>The step of one module or library: the project, what moves there, what it needs, who is told.</summary>
    private sealed class ModuleStep
    {
        private readonly Planner plan;
        private readonly int m;
        private readonly VariantModule module;
        private readonly bool isHeld;
        private readonly string? home;
        private readonly IReadOnlySet<string> homes;
        private readonly List<int> types;
        private readonly HashSet<int> ownTypes;
        private readonly List<int> moving;
        private readonly HashSet<int> moveList;
        private readonly bool isModule;
        private readonly bool homeIsModule;
        private readonly List<StepEdit> edits = [];
        private string name = "";
        private string project = "";
        private string moduleSpace = "";
        private string assembly = "";

        /// <summary>What no entry reaches and travels with the module, and all the declarations that go.</summary>
        private List<Companion> companions = [];
        private HashSet<string> going = new(StringComparer.Ordinal);

        /// <summary>The registration calls that move into the module's class.</summary>
        private List<Declarations.RegistrationCall> moved = [];

        public ModuleStep(Planner plan, int m)
        {
            (this.plan, this.m) = (plan, m);
            module = plan.Variant.Modules[m];
            isHeld = plan.Held.ContainsKey(m);
            home = plan.Measures.Modules[m].Home;
            homes = plan.Measures.Modules[m].Projects;
            types = plan.TypesOf.GetValueOrDefault(m) ?? [];
            moving = types.Where(t => !homes.Contains(plan.Graph[t].Project) && plan.Graph[t].Project != plan.ContractsProject && !plan.HeldTypes.ContainsKey(t) && !plan.AllContracts.Contains(t)).ToList();
            isModule = module.Kind != "library" && !isHeld;
            homeIsModule = home is not null && plan.Graph.Projects.TryGetValue(home, out var homeProject) && homeProject.IsModule;
            ownTypes = types.ToHashSet();
            moveList = moving.ToHashSet();
        }

        /// <summary>What the step places, for the order of the steps.</summary>
        public (HashSet<int> Types, string? Home, string Project, bool MadeModule, int Moving) Placed =>
            (moveList.Concat(companions.Select(c => plan.Graph.Find(c.Id)).OfType<int>()).ToHashSet(), home is not null && plan.Graph.Projects.ContainsKey(home) ? home : null, project, isModule && !homeIsModule, moving.Count);

        /// <summary>The step; null when nothing is to be done.</summary>
        public Step? Make()
        {
            // A new project with nothing to move — all the vertical's types went to the contracts or stay — is no module (found on eShop,
            // where IdentityServer's view models, named by its controllers in the host, left two empty modules).
            if (moving.Count == 0 && (!isModule || homeIsModule || home is null) && !isHeld)
            {
                return null;
            }

            name = home is null ? plan.NewProjectOf(m, isModule) : plan.Names[m];
            project = home ?? name;
            moduleSpace = ModuleNamespace(plan.Facts, types, name, plan.RootSpace, plan.UsedSpaces);
            assembly = home is not null && plan.Graph.Projects.TryGetValue(home, out var existing) ? existing.AssemblyName : plan.Naming.For(name);
            if (home is null)
            {
                CreateProject();
            }

            if (isModule && !homeIsModule)
            {
                MakeModule();
            }

            MoveTypes();
            var entryNamers = EntryNamers();
            OneMoveAFile();
            MoveRegistrations();
            if (isModule)
            {
                TellTestHosts();
                KeepFlags();
            }

            var references = Reference();
            Visibility(references);
            Settle();
            return Made(entryNamers);
        }

        /// <summary>The new project, and the solution that names it.</summary>
        private void CreateProject()
        {
            var properties = Properties(plan.Facts, moving.Select(t => plan.Graph[t].Project).Distinct(StringComparer.Ordinal).ToList());
            if (plan.Naming.Property(name) is { } assemblyName)
            {
                properties.Insert(0, assemblyName);
            }

            edits.Add(new StepEdit
            {
                Do = "create-project",
                Project = name,
                Path = $"src/{name}/{name}.csproj",
                Text = $"<Project Sdk=\"{(isModule ? "Microsoft.NET.Sdk.Web" : "Microsoft.NET.Sdk")}\">, TargetFramework {Framework(plan.Facts, moving, isModule)}{(isModule ? ", OutputType Library" : "")}{(properties.Count > 0 ? ", " + string.Join(", ", properties) : "")}",
                Why = plan.Naming.Note(name),
            });
            edits.Add(AddToSolution(name, plan.Solution));
        }

        /// <summary>What makes the project a module: the package, the class, the hosts' references and activation.</summary>
        private void MakeModule()
        {
            edits.Add(FusionModulesPackage(project, plan.Central));
            edits.Add(new StepEdit
            {
                Do = "module-class",
                Project = project,
                // Beside the project file: create-project's src/{name}/ for a new one, the project's own folder for one there already.
                Path = home is not null && plan.SolutionDirectory is not null && plan.Graph.Projects.GetValueOrDefault(home) is { } homeCsproj
                    ? $"{System.IO.Path.GetRelativePath(plan.SolutionDirectory, System.IO.Path.GetDirectoryName(homeCsproj.Path) ?? plan.SolutionDirectory).Replace('\\', '/')}/Module.cs"
                    : $"src/{name}/Module.cs",
                Text = $"[assembly: Microsoft.AspNetCore.Hosting.HostingStartup(typeof({moduleSpace}.Module))] before the namespace, fully qualified; internal sealed class Module : FusionModules.ModuleBase — ConfigureServices(IHostApplicationBuilder builder): the registration calls this step moves here (Add…, Register…, Configure…) and its scans; Configure(IApplicationBuilder app): the mapping calls it moves here (Map…, Use…) inside app.UseEndpoints(…); ConfigureAppConfiguration(WebHostBuilderContext context, IConfigurationBuilder configuration): the configuration sources it moves here. A module's Configure runs after the host's pipeline: UseRouting, UseAuthentication and UseAuthorization stay in the host",
                Rule = "MOD0015",
            });
            foreach (var host in plan.Hosts.Where(h => plan.Variant.Id != Construction.ProjectModules || PhaseOnes.Reached(plan.Graph, h).Contains(project)))
            {
                // A host that puts the solution's projects together references them already.
                if (!plan.Graph.Projects[host].References.Contains(project, StringComparer.Ordinal))
                {
                    edits.Add(new StepEdit { Do = "host-reference", Project = host, To = project, Rule = "MOD0004", Why = "the reference copies the module next to the host; the host names none of its types" });
                }

                edits.Add(new StepEdit { Do = "activate", Project = host, Text = assembly, Items = Activations(plan.Facts, host), Rule = "MOD0012", Why = "a module not in HOSTINGSTARTUPASSEMBLIES is not loaded: the build is green and its endpoints are gone — add the name, ';'-separated, in each place listed" });
            }
        }

        /// <summary>The types, and what travels with them.</summary>
        private void MoveTypes()
        {
            edits.AddRange(Moves(plan.Facts, plan.Declarations, moveList, _ => project, _ => null));

            if (isModule)
            {
                edits.AddRange(SharedNamespaces(plan.Facts, plan.Declarations, moving, plan.ImportedCalls, moduleSpace));
            }

            // What no entry reaches and names only this module's types travels with them: the validators a scan finds, the migrations
            // of a context, the registrations of its types (found on fitnet chapter 2 and MyWarehouse, where each was left behind). So does
            // what only the moving code names: the options of a moved module, an entity's configuration, a class of paths (found on fitnet).
            (companions, going) = Companions(plan.Unreached, u => u.Project != project && !homes.Contains(u.Project) && u.Project != plan.ContractsProject, u => plan.CompanionOf(u, m), moveList.Select(t => plan.Graph[t].Id), plan.NamedBy, plan.NamedByCode, plan.NamedByTests, plan.ProjectOfId);

            foreach (var file in companions.GroupBy(c => (c.Project, c.File)).OrderBy(g => g.Key.Project, StringComparer.Ordinal).ThenBy(g => g.Key.File, StringComparer.Ordinal))
            {
                var leaving = file.Select(c => c.Name).Concat(moving.Where(t => plan.Graph[t].Project == file.Key.Project && plan.Graph[t].File.Replace('\\', '/') == file.Key.File).Select(t => plan.Graph[t].Name)).ToList();
                var whole = !plan.Declarations.HasOthers(file.Key.Project, file.Key.File, leaving);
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
                        Lines = whole ? null : plan.Declarations.Lines(companion.Project, companion.Name),
                        Text = dependency
                            ? "no entry reaches it, and only the code moving here names it"
                            : $"{string.Join(", ", file.Select(c => c.Kind).Distinct(StringComparer.Ordinal))}: no entry reaches it; it names only this module's types ({string.Join(", ", file.SelectMany(c => c.Named).Distinct().Order().Take(3).Select(t => plan.Graph[t].Name))})",
                        Why = whole ? $"the whole file: {string.Join(", ", file.Select(c => c.Name).Order(StringComparer.Ordinal))}" : null,
                    });
                }
            }
        }

        /// <summary>
        /// Code no entry reaches that names an entry this step moves, and does not travel with it: it does not compile where it stays
        /// once the entry moves (VSA: SchedulingEndpoints, which only maps, names BookAppointment.Endpoint and its siblings' endpoints).
        /// </summary>
        private List<IGrouping<string, (int Entry, Companion By)>> EntryNamers() =>
                moving.Where(plan.EntryTops.Contains)
                    .SelectMany(t => (plan.NamedByCode.GetValueOrDefault(plan.Graph[t].Id) ?? new HashSet<string>(StringComparer.Ordinal)).Where(b => !going.Contains(b) && plan.UnreachedById.ContainsKey(b)).Select(b => (Entry: t, By: plan.UnreachedById[b])))
                    .GroupBy(x => x.By.Id, StringComparer.Ordinal).OrderBy(g => g.First().By.Name, StringComparer.Ordinal).ToList();

        /// <summary>
        /// One file moves once: whole, when its moving types and its companions are all it holds — it moved by the lines of its type
        /// and whole for the companion beside it (sample 03: Orders.Entities/Order.cs).
        /// </summary>
        private void OneMoveAFile()
        {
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
            edits.AddRange(Partials(plan.Declarations, companions.Select(c => (c.Project, c.Name, project)), listed));
        }

        /// <summary>
        /// The calls that registered or mapped these types where they were: each moves into the module's class and is deleted where
        /// it is (found on fitnet chapter 2 — ModulesRegistry, AddDataAccess, UseDataAccess — and MyWarehouse, where the steps said
        /// only "the registrations of its types").
        /// </summary>
        private void MoveRegistrations()
        {
            var arriving = moveList.Select(t => plan.Graph[t].Id).Concat(companions.Select(c => c.Id))
                .Concat(types.Where(t => homes.Contains(plan.Graph[t].Project)).Select(t => plan.Graph[t].Id)).Concat(plan.Unreached.Where(u => homes.Contains(u.Project)).Select(c => c.Id))
                .ToHashSet(StringComparer.Ordinal);
            var arrivingFiles = moveList.Select(t => (plan.Graph[t].Project, File: plan.Graph[t].File.Replace('\\', '/'))).Concat(companions.Select(c => (c.Project, c.File))).ToHashSet();
            moved = plan.Registrations.Where(c => isModule && arriving.Contains(c.Target) && c.Project != project && !homes.Contains(c.Project) && !arrivingFiles.Contains((c.Project, c.File))).ToList();
            edits.AddRange(moved.Select(call => Registration(call, project)));
            // The host's own registrations of what the module holds: services.AddScoped<IStock, Stock>().
            var byHost = plan.ProgramUses.Where(u => isModule && u.Registration is not null && arriving.Contains(u.Target) && u.Project != project && !homes.Contains(u.Project)
                && !arrivingFiles.Contains((u.Project, u.Registration.File)) && !moved.Any(c => c.File == u.Registration.File && c.Line == u.Registration.Line)).Select(u => u.Registration!);
            edits.AddRange(byHost.DistinctBy(c => (c.Project, c.File, c.Line)).Select(call => Registration(call, project)));
            if (isModule && !homeIsModule)
            {
                edits.AddRange(plan.OwnModules.Where(o => homes.Contains(o.Project)).Select(own => new StepEdit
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
                edits.AddRange(plan.Markers.Where(k => plan.ProjectOfId.TryGetValue(k.Target, out var of) && homes.Contains(of) && k.Project != project).GroupBy(k => (k.Project, k.File)).Select(places => new StepEdit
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
        }

        /// <summary>
        /// A module is loaded only where HOSTINGSTARTUPASSEMBLIES names it, tests included (found on MyWarehouse, whose TestHost
        /// calls Startup.ConfigureServices by hand, and fitnet, whose factory has no hosting startups).
        /// </summary>
        private void TellTestHosts()
        {
            foreach (var testHost in plan.TestHosts)
            {
                edits.Add(new StepEdit
                {
                    Do = "test-host",
                    Project = testHost.Project,
                    File = testHost.File,
                    Lines = [testHost.Line],
                    Type = testHost.Name,
                    Text = testHost.Kind == "startup"
                        ? $"{testHost.Name}.ConfigureServices called by hand runs no hosting startup: what moves into {assembly}'s Module.ConfigureServices is gone here — call the same here, right after it, on the same services and configuration (the calls listed), with the usings they need — the test project may have no implicit usings; the test project needs a <ProjectReference> to {project} and <InternalsVisibleTo Include=\"{plan.Facts.Analysis.TestSources.FirstOrDefault(t => t.Name == testHost.Project)?.AssemblyName ?? testHost.Project}\" /> in {project}'s project file"
                        : $"name {assembly}: builder.UseSetting(WebHostDefaults.HostingStartupAssembliesKey, \"{assembly};…\") in its ConfigureWebHost, the modules ';'-separated",
                    Items = testHost.Kind == "startup" ? [.. moved.Where(c => c.Receiver != HostingRole.App && !c.Method.StartsWith("Use", StringComparison.Ordinal) && !c.Method.StartsWith("Map", StringComparison.Ordinal)).Select(c => c.Call), .. ScanCalls(plan.Facts, plan.Declarations, moving, companions, moduleSpace)] : null,
                    Rule = "MOD0012",
                    Why = "a test host loads the modules it names and no other: the build is green and the module's endpoints and services are gone from the tests",
                });
            }
        }

        /// <summary>
        /// A check that a module is enabled (Modules:X:Enabled) moves with the calls into the Module and keeps working there:
        /// activation decides whether the module is loaded, the flag still whether it registers anything. So does the check of the
        /// method a moved call was made in (found on fitnet, where AddDataAccess left AddPasses and its check).
        /// </summary>
        private void KeepFlags()
        {
            var flags = moveList.SelectMany(t => plan.Declarations.FlagChecks(plan.Graph[t].Project, plan.Graph[t].Name)).Concat(companions.SelectMany(c => plan.Declarations.FlagChecks(c.Project, c.Name)))
                .Concat(home is null ? [] : types.Where(t => plan.Graph[t].Project == home).SelectMany(t => plan.Declarations.FlagChecks(home, plan.Graph[t].Name)))
                .Concat(moved.SelectMany(plan.CallerFlags))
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

        /// <summary>The packages and projects the moved code names; the references the project had.</summary>
        private HashSet<string> Reference()
        {
            edits.AddRange(Packages(plan.Declarations, moving.Select(t => (plan.Graph[t].Project, plan.Graph[t].Name)).Concat(companions.Select(c => (c.Project, c.Name))), project, plan.Repository, web: isModule));
            // The projects the moved code names that the project does not reference yet (found on fitnet: Common.Api, Common.Infrastructure).
            var references = home is not null && plan.Graph.Projects.TryGetValue(home, out var homeNode) ? homeNode.References.ToHashSet(StringComparer.Ordinal) : new HashSet<string>(StringComparer.Ordinal);
            var landing = moveList.Select(t => (plan.Graph[t].Project, plan.Graph[t].Name)).Concat(companions.Select(c => (c.Project, c.Name))).ToList();
            var needed = landing.SelectMany(l => plan.Declarations.Named(l.Project, l.Name)).Where(id => !going.Contains(id) && plan.ProjectOfId.ContainsKey(id) && !(plan.ContractIds.Contains(id) && plan.ModulesLibrary(plan.ProjectOfId[id]))).Select(id => plan.ProjectOfId[id])
                .Where(p => p != project && !homes.Contains(p) && p != plan.ContractsProject && plan.Graph.Projects.ContainsKey(p) && !plan.Graph.Mains.ContainsKey(p) && !plan.Hosts.Contains(p, StringComparer.Ordinal) && !plan.MadeModule(p) && !references.Contains(p))
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            edits.AddRange(needed.Select(p => new StepEdit { Do = "reference", Project = project, To = p, Why = "the moved code names its types" }));

            // What the moved code names of a project that stays and is internal there: that project lets the new assembly see it (found on
            // MyWarehouse: the registrations moved into Product name Infrastructure's internal repositories — CS0122).
            var hidden = landing.SelectMany(l => plan.Declarations.Named(l.Project, l.Name)).Where(id => !going.Contains(id) && plan.ProjectOfId.ContainsKey(id))
                .Select(id => (Project: plan.ProjectOfId[id], Name: plan.TopLevel.First(t => t.Id == id).Name))
                .Where(x => x.Project != project && plan.Graph.Projects.ContainsKey(x.Project) && !plan.Graph.Mains.ContainsKey(x.Project) && !plan.MadeModule(x.Project) && !plan.Declarations.IsPublic(x.Project, x.Name))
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

            return references;
        }

        /// <summary>What is public and may not be, or is internal and may not be; the tests that see it.</summary>
        private void Visibility(HashSet<string> references)
        {
            if (isModule)
            {
                if (plan.ContractsProject is not null && ((plan.Contracts.GetValueOrDefault(m)?.Count ?? 0) > 0 || types.Any(t => plan.NamesContract(t))) && !references.Contains(plan.ContractsProject) && !(home is not null && plan.ContractNamers.Contains(home)))
                {
                    edits.Add(new StepEdit { Do = "reference", Project = project, To = plan.ContractsProject, Why = "its contracts are there, or it names another module's" });
                }

                // Everything left in the module's assembly that is public: what moved in, what was there, what travels with it. Its libraries' types are public: it uses them.
                var inAssembly = types.Where(t => (plan.Graph[t].Project == home || !homes.Contains(plan.Graph[t].Project)) && !plan.AllContracts.Contains(t) && !plan.HeldTypes.ContainsKey(t)).Select(t => plan.Graph[t].Name)
                    .Concat(companions.Select(c => c.Name))
                    .Concat(home is null ? [] : plan.Unreached.Where(u => u.Project == home && !(u.Named.Count > 0 && u.Named.Any(n => !ownTypes.Contains(n)) && u.Named.All(plan.AllContracts.Contains))
                        && !plan.AllContracts.Any(c => plan.Graph[c].Id == u.Id)).Select(u => u.Name))
                    .Distinct(StringComparer.Ordinal).ToList();
                string ProjectOf(string typeName) => types.Where(t => plan.Graph[t].Name == typeName).Select(t => plan.Graph[t].Project).FirstOrDefault()
                    ?? companions.Concat(plan.Unreached).First(c => c.Name == typeName).Project;
                var open = inAssembly.Where(n => plan.Declarations.IsPublic(ProjectOf(n), n)).Order(StringComparer.Ordinal).ToList();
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

                edits.AddRange(Tests(plan.Facts, plan.NamedByTests, inAssembly.Select(n => (ProjectOf(n), n)).ToList(), plan.Declarations, moving.Select(t => plan.Graph[t].Id).Concat(companions.Select(c => c.Id)).ToHashSet(StringComparer.Ordinal), project, assembly));
            }
            else
            {
                edits.AddRange(Tests(plan.Facts, plan.NamedByTests, [.. moving.Select(t => (plan.Graph[t].Project, plan.Graph[t].Name))], plan.Declarations, moving.Select(t => plan.Graph[t].Id).ToHashSet(StringComparer.Ordinal), project, null));
            }
        }

        /// <summary>What stays, and what the moved code needs around it: scans, MVC, names of two namespaces, global usings.</summary>
        private void Settle()
        {
            foreach (var type in types.Where(plan.HeldTypes.ContainsKey).Order())
            {
                edits.Add(new StepEdit { Do = "stays", Project = plan.Graph[type].Project, Type = plan.Graph[type].Name, Why = $"{plan.HeldTypes[type]}: it stays in {plan.Graph[type].Project}, which the module references, and is not moved" });
            }

            edits.AddRange(BaseVisibility(plan.Facts, plan.Declarations, moving, types, isModule));
            edits.AddRange(Scans(plan.Facts, plan.Declarations, moving, companions, project));
            // The controllers that were in the project before it became a module are internal with it, and are found no better.
            if (isModule && moving.Concat(homeIsModule ? [] : types.Where(t => plan.Graph[t].Project == home)).Any(t => plan.Declarations.Kinds(plan.Graph[t]).Contains("controllers")))
            {
                edits.Add(new StepEdit { Do = "mvc", Project = project, Text = "builder.Services.AddControllers().AddApplicationPart(typeof(Module).Assembly).AllowInternalControllers() in Module.ConfigureServices, with using FusionModules; — AllowInternalControllers is FusionModules' extension (CS1061 without it)", Rule = "MOD0011", Why = "MVC finds controllers in the application's assemblies only, and public ones only" });
            }

            edits.AddRange(Ambiguities(plan.Facts, plan.SimpleNames, moving, project));
            var globals = moving.Select(t => plan.Graph[t].Project).Distinct(StringComparer.Ordinal).Where(p => plan.Declarations.GlobalUsings(p).Count > 0).ToList();
            if (globals.Count > 0)
            {
                edits.Add(new StepEdit { Do = "global-usings", Project = project, Items = [.. globals.SelectMany(plan.Declarations.GlobalUsings).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)], Why = $"what {string.Join(", ", globals)} imports for every file, the moved files need too" });
            }
        }

        private Step Made(List<IGrouping<string, (int Entry, Companion By)>> entryNamers)
        {
            var shared = plan.Measures.SharedEntities.Where(e => plan.Variant.Of.TryGetValue(e, out var x) && x == m).Select(e => plan.Graph[e].Name).ToList();
            return new Step
            {
                Id = $"{(isModule ? "module" : "library")}-{Slug(name)}",
                Kind = isModule ? "module" : "library",
                Title = isHeld
                    ? $"{name}: {(home is null ? "a new project" : home)}, {moving.Count} type(s) moved in, stays a library — not made a module until the decision below"
                    : plan.Variant.Id == Construction.ProjectModules && moving.Count == 0 ? $"{name}: the project as it is, made a module"
                    : $"{name}: {(home is null ? "a new project" : home)}, {moving.Count} type(s) moved in{(isModule && !homeIsModule ? ", made a module" : "")}",
                Why = isHeld
                    ? $"{module.Kind} {module.Name} of variant {plan.Variant.Id}: others name what cannot be a contract, so it stays a library they reference"
                    : $"{module.Kind} {module.Name} of variant {plan.Variant.Id}",
                Edits = edits,
                Unknown = [.. UnknownScans(plan.Facts, moving), .. moving.Count + companions.Count + moved.Count > 0 ? [Leftovers] : Array.Empty<string>(),
                    .. isModule && moving.Any(t => Frameworks(plan.Facts, plan.Graph[t].Project).Any(TooOld)) ? [NewerFramework] : Array.Empty<string>(),
                    .. moving.Select(t => plan.Graph[t].Project).Concat(companions.Select(c => c.Project)).Distinct(StringComparer.Ordinal).Where(plan.Declarations.Unrestored.Contains).Order(StringComparer.Ordinal).Select(p =>
                        $"the packages: {p} is not restored (no obj/project.assets.json), so the packages its moved code needs are not listed — restore the solution and run modularize again")],
                Verify = new StepVerify
                {
                    Commands = plan.Verify,
                    // What is left after the step is counted once the steps are in their order, below.
                    MovedAfter = plan.Measures.Moved,
                    Entries = [.. plan.Facts.Entries.Where(e => types.Contains(e.Top)).Select(e => plan.Graph[e.Node].Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
                },
                Decisions =
                [
                    .. (plan.Held.GetValueOrDefault(m) ?? []).Select(r => $"hold-{module.Name}: {r} — one owner and a contract, merge the modules that name it, or a module of shared data; until then {project} stays a library"),
                    .. types.Where(plan.HeldTypes.ContainsKey).Order().Select(t => $"stays-{plan.Graph[t].Name}: {plan.HeldTypes[t]} — it stays in {plan.Graph[t].Project}; one owner and a contract, or a module of shared data"),
                    .. types.Where(plan.Forced.ContainsKey).Order().Select(t => $"contract-{plan.Graph[t].Name}: {plan.Forced[t]}; it goes to the contract library whole — an interface or a message instead is the person's choice"),
                    .. shared.Select(e => $"data-{e}: {e} is reached by two verticals — one owner and a contract, merge them, or a module of shared data"),
                    .. entryNamers.Select(g => $"entry-{g.First().By.Name}: no entry reaches it, and it names {string.Join(", ", g.Select(x => plan.Graph[x.Entry].Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))}, which this step moves — "
                        + $"it stays in {g.First().By.Project} and does not compile there once they move: what maps or registers them goes into each module's class, the rest is split one part per module, or deleted"),
                    .. companions.Where(c => c.Kind == "registration").Select(c => (c, Others: c.Named.SelectMany(n => plan.UsersOf.GetValueOrDefault(n) ?? []).Where(x => x != m && plan.Variant.Modules[x].Kind == "vertical").Distinct().Order().ToList()))
                        .Where(x => x.Others.Count > 0).Select(x =>
                            $"registrations-{x.c.Name}: it registers what {string.Join(", ", x.Others.Select(o => plan.Names[o]))} use too; moved with {name}, they work only where {name} is loaded — "
                            + $"the plan moves it (it names no other module's own types); keep it in {x.c.Project} for the host to register, or split it, one part per module, instead"),
                ],
            };
        }
    }
}
