namespace FusionModules.Tool.Modularize;

internal static partial class Steps
{
    /// <summary>What every step reads the same, and the steps in the order they are made.</summary>
    private sealed class Planner
    {
        private readonly PhaseOne phase;
        private readonly List<int> modules;
        private readonly string contractsName;
        private readonly bool contractsExist;
        private readonly Dictionary<int, SortedSet<string>> contractReferences;

        /// <summary>
        /// The projects the steps create, each once: two modules proposed under names one project would take are two projects (found on
        /// VSA, where four steps created Application.Scheduling, and on eShop, where two created eShop.eShop.WebhookClient).
        /// </summary>
        private readonly HashSet<string> planned;
        private readonly Dictionary<int, string> newProjects = [];
        private readonly Dictionary<Step, (HashSet<int> Types, string? Home, string Project, bool MadeModule, int Moving)> placed = [];
        private readonly HashSet<Step> heldSteps = [];
        private List<Step> steps = [];

        public Planner(ConstructionFacts facts, Variant variant, VariantMeasures measures, PhaseOne phase, Repository repository, string rerun)
        {
            (Facts, Variant, Measures, Repository) = (facts, variant, measures, repository);
            this.phase = phase;
            Graph = Facts.Graph;
            Declarations = Declarations.Of(Facts.Analysis);
            Solution = Facts.Analysis.Inventory.Input?.Path is { Length: > 0 } input ? System.IO.Path.GetFileName(input) : "<solution>";
            SolutionDirectory = Facts.Analysis.Inventory.Input?.Path is { Length: > 0 } inputPath ? System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(inputPath)) : null;
            Naming = AssemblyNaming.Of(Facts.Analysis);
            Verify = Verifications.Select(v => v.Replace("<solution>", Solution, StringComparison.Ordinal).Replace("<id>", Variant.Id, StringComparison.Ordinal).Replace("<options>", rerun, StringComparison.Ordinal)).ToList();
            Hosts = phase.Programs.Except(phase.Apart, StringComparer.Ordinal).ToList();
            Central = Repository.Central;

            modules = Enumerable.Range(0, Variant.Modules.Count).Where(m => Variant.Modules[m].Kind != "host")
                .OrderBy(m => Array.IndexOf(KindOrder, Variant.Modules[m].Kind)).ThenByDescending(m => Measures.Modules[m].Types).ThenBy(m => m).ToList();

            // A program's statements stay the program's, also where code names their class (ILogger<Program>) and a vertical has it.
            TypesOf = Facts.Tops.Where(t => Variant.Of.ContainsKey(t) && !Declarations.IsStatements(Graph[t].Project, Graph[t].Name)).GroupBy(t => Variant.Of[t]).ToDictionary(g => g.Key, g => g.ToList());
            Unreached = Unreached(Facts, Declarations);
            Registrations = Declarations.RegistrationCalls();
            TestHosts = SourceScans.TestHosts(Facts.Analysis);
            TopLevel = Declarations.TopLevel().ToList();
            RootSpace = Facts.RootNamespace;
            Names = ProposedNames(Facts, Variant);
            ProjectOfId = TopLevel.GroupBy(t => t.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Project, StringComparer.Ordinal);
            foreach (var (p, n, _, id) in TopLevel)
            {
                foreach (var x in Declarations.Named(p, n))
                {
                    NamedBy.GetOrNew(x).Add(id);
                }

                foreach (var x in Declarations.Named(p, n, registrations: false))
                {
                    NamedByCode.GetOrNew(x).Add(id);
                }
            }

            NamedByTests = SourceScans.NamedByTests(Facts.Analysis);

            // The contract library: the one a run before made, or a new one.
            (contractsName, contractsExist) = ContractsProject(Facts, Naming);
            planned = new HashSet<string>([contractsName], StringComparer.OrdinalIgnoreCase);
            (Contracts, Held, HeldTypes, Forced, contractReferences) = PlanContracts(Facts, Variant, Measures, Declarations, Unreached, TypesOf, modules, Hosts, contractsName, NewProjectOf, CompanionOf);
            EntryTops = Facts.Entries.Select(e => e.Top).ToHashSet();
            UnreachedById = Unreached.GroupBy(u => u.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            AllContracts = Contracts.Values.SelectMany(c => c.Keys).ToHashSet();
            ContractsProject = AllContracts.Count == 0 && !contractsExist ? null : contractsName;
            // Every project whose code names a contract references the library in the step that moves them there.
            ContractIds = AllContracts.Select(t => Graph[t].Id).ToHashSet(StringComparer.Ordinal);
            ContractNamers = ContractIds.SelectMany(id => NamedBy.GetValueOrDefault(id)?.AsEnumerable() ?? []).Where(id => !ContractIds.Contains(id)).Select(id => ProjectOfId.GetValueOrDefault(id)).OfType<string>()
                .Where(p => p != ContractsProject && Graph.Projects.ContainsKey(p) && !(Graph.Projects[p].References.Contains(ContractsProject!, StringComparer.Ordinal)))
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

            foreach (var (from, to) in Graph.Links.Keys)
            {
                var (fromTop, toTop) = (Graph[from].Top, Graph[to].Top);
                if (fromTop != toTop && Variant.Of.TryGetValue(fromTop, out var user))
                {
                    UsersOf.GetOrNew(toTop).Add(user);
                }
            }

            ImportedCalls = Hosts.SelectMany(h => SourceScans.ImportedCalls(Facts.Analysis, h).Select(c => (Host: h, Call: c))).ToList();
            SimpleNames = SimpleNames(Facts);
            OwnModules = Declarations.OwnModules();
            Markers = Declarations.Markers();
            ProgramUses = Declarations.ProgramUses();
        }

        public ConstructionFacts Facts { get; }

        public Variant Variant { get; }

        public VariantMeasures Measures { get; }

        public Repository Repository { get; }

        public CodeGraph Graph { get; }

        public Declarations Declarations { get; }

        /// <summary>The solution's file name, as the commands say it.</summary>
        public string Solution { get; }

        public string? SolutionDirectory { get; }

        public AssemblyNaming Naming { get; }

        /// <summary>The commands each step is checked with.</summary>
        public List<string> Verify { get; }

        public List<string> Hosts { get; }

        public bool Central { get; }

        /// <summary>The types of each module.</summary>
        public Dictionary<int, List<int>> TypesOf { get; }

        /// <summary>The code no entry reaches.</summary>
        public List<Companion> Unreached { get; }

        /// <summary>The registration calls of the solution.</summary>
        public List<Declarations.RegistrationCall> Registrations { get; }

        /// <summary>The hosts the tests start.</summary>
        public List<SourceScans.TestHost> TestHosts { get; }

        public string RootSpace { get; }

        /// <summary>The name proposed for each module.</summary>
        public Dictionary<int, string> Names { get; }

        /// <summary>The namespaces the modules took so far, each once.</summary>
        public HashSet<string> UsedSpaces { get; } = new(StringComparer.Ordinal);

        /// <summary>The project of each declaration.</summary>
        public Dictionary<string, string> ProjectOfId { get; }

        public List<(string Project, string Name, string File, string Id)> TopLevel { get; }

        /// <summary>Who names each declaration, the registration calls among them.</summary>
        public Dictionary<string, HashSet<string>> NamedBy { get; } = new(StringComparer.Ordinal);

        /// <summary>Who names each declaration, the code alone.</summary>
        public Dictionary<string, HashSet<string>> NamedByCode { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, HashSet<string>> NamedByTests { get; }

        /// <summary>The contract library: what other modules, the host or code no entry reaches name of a module's types, with what their public face names, moves there whole and stays public; the rest of a module is internal (MOD0001). The types of each module, and why.</summary>
        public Dictionary<int, Dictionary<int, string>> Contracts { get; }

        /// <summary>The modules that stay libraries, and why.</summary>
        public Dictionary<int, List<string>> Held { get; }

        /// <summary>The types that stay where they are, and why.</summary>
        public Dictionary<int, string> HeldTypes { get; }

        /// <summary>The contracts that are one because nothing else can be, and why.</summary>
        public Dictionary<int, string> Forced { get; }

        public HashSet<int> EntryTops { get; }

        public Dictionary<string, Companion> UnreachedById { get; }

        public HashSet<int> AllContracts { get; }

        /// <summary>The contract library; null when there are no contracts.</summary>
        public string? ContractsProject { get; }

        public HashSet<string> ContractIds { get; }

        /// <summary>The projects that reference the contract library in the step that makes it.</summary>
        public List<string> ContractNamers { get; }

        /// <summary>Who uses each placed type: the modules whose types link to it.</summary>
        public Dictionary<int, HashSet<int>> UsersOf { get; } = [];

        /// <summary>The calls the hosts make with what they import.</summary>
        public List<(string Host, (string Namespace, string Name) Call)> ImportedCalls { get; }

        /// <summary>The simple names of two namespaces.</summary>
        public Dictionary<string, List<string>> SimpleNames { get; }

        public List<Declarations.OwnModule> OwnModules { get; }

        public List<Declarations.Marker> Markers { get; }

        public List<Declarations.ProgramUse> ProgramUses { get; }

        public StepPlan Plan()
        {
            Introduce();
            if (Retarget(Facts, Measures, modules, m => !Shared(m), Hosts, Verify, Central) is { } framework)
            {
                steps.Insert(0, framework);
            }

            ContractsFirst();

            // The dependencies of shared code on verticals that the contracts do not take: a type the shared code's project holds already stays
            // there (the vertical's step leaves it), another is the inversion's.
            var pairs = InvertPairs(Facts, Variant).Where(p => !AllContracts.Contains(p.To)).ToList();
            foreach (var (from, to) in pairs.Where(p => !EntryTops.Contains(p.To) && (Destination(p.From) == Graph[p.To].Project || HeldTypes.ContainsKey(p.To))))
            {
                HeldTypes.TryAdd(to, $"{Graph[from].Name}, shared code in {Graph[from].Project}, names it");
            }

            pairs = [.. pairs.Where(p => !HeldTypes.ContainsKey(p.To))];

            foreach (var m in modules)
            {
                var module = new ModuleStep(this, m);
                if (module.Make() is not { } step)
                {
                    continue;
                }

                steps.Add(step);
                if (Held.ContainsKey(m))
                {
                    heldSteps.Add(step);
                }

                placed[step] = module.Placed;
            }

            if (pairs.Count > 0)
            {
                steps.Add(Invert(Facts, pairs, Verify, Destination));
            }

            // The contracts follow the library steps whose projects their code names.
            var contractsAfter = contractReferences.Values.SelectMany(r => r).ToHashSet(StringComparer.Ordinal);
            steps = Ordered(steps, placed, pairs, Graph, contractsAfter);

            NamespaceNameofs(steps, placed, Facts, Hosts);
            Clashes(steps);
            EmptiedProjects(steps, placed, ContractsProject, TopLevel, Facts, Hosts, Solution, SolutionDirectory);
            // A held module whose step moves nothing and edits nothing is no step (MyWarehouse's two, fitnet's, sample03's):
            // the module stays as it is, and its decisions are the person's all the same.
            var decisions = steps.SelectMany(step => step.Decisions).Distinct(StringComparer.Ordinal).ToList();
            steps.RemoveAll(step => heldSteps.Contains(step) && placed[step].Moving == 0 && step.Edits.Count == 0);
            var left = Measures.Moved;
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

            return new StepPlan(steps, decisions, Held.Keys.ToHashSet());
        }

        /// <summary>FusionModules in the hosts that have none, before anything moves.</summary>
        private void Introduce()
        {
            // What a host already has is not asked again: a run after the first step finds the package and the call (found executing
            // the steps on MyWarehouse, where the second run proposed the introduction once more).
            var withoutPackage = Hosts.Where(h => !ReferencesFusionModules(Facts.Analysis, h)).ToList();
            var withoutValidation = Hosts.Where(h => Facts.Analysis.Sources.FirstOrDefault(s => s.Name == h) is not { } source || !PhaseOnes.Calls(source, "ValidateModules")).ToList();
            bool NoWebHost(string host) => Facts.Analysis.Inventory.Projects.FirstOrDefault(p => p.Name == host) is { } program && Analyzer.KindOf(Facts.Analysis.Inventory, program) != "web";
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
                        .. withoutPackage.Select(h => FusionModulesPackage(h, Central)),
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
                        .. Repository.RaisedToError.Count > 0
                            ? [new StepEdit
                            {
                                Do = "severity",
                                Path = Repository.RaisedToError[0].Split(':')[0],
                                Items = [.. InfoRules.Select(rule => $"dotnet_diagnostic.{rule}.severity = suggestion")],
                                Why = $"{string.Join("; ", Repository.RaisedToError)} raises every analyzer diagnostic to error: {string.Join(" and ", InfoRules)} are suggestions the steps act on one module at a time, not failures — the lines go right after that one, in its section",
                            }]
                            : Array.Empty<StepEdit>(),
                    ],
                    Verify = new StepVerify { Commands = Verify, MovedAfter = Measures.Moved },
                });
            }
        }

        /// <summary>The contract library's step, before the modules that reference it.</summary>
        private void ContractsFirst()
        {
            // What the contracts step moves that the variant counts as moving: a vertical's type away from the project its module lands in.
            var contractsMoved = AllContracts.Where(t => Graph[t].Project != ContractsProject).Count(t => Variant.Of.TryGetValue(t, out var cm) && !Measures.Modules[cm].Projects.Contains(Graph[t].Project));
            var contractMoves = ContractsProject is null ? [] : Moves(Facts, Declarations, AllContracts.Where(t => Graph[t].Project != ContractsProject).ToHashSet(), _ => ContractsProject, t => Contracts.Values.First(c => c.ContainsKey(t))[t]);
            var contractExtras = ContractsProject is null ? [] : Packages(Declarations, AllContracts.Where(t => Graph[t].Project != ContractsProject).Select(t => (Graph[t].Project, Graph[t].Name)), ContractsProject, Repository, web: false)
                .Concat(contractReferences.Values.SelectMany(r => r).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
                    .Where(l => !(Graph.Projects.TryGetValue(ContractsProject, out var cp) && cp.References.Contains(l, StringComparer.Ordinal)))
                    .Select(l => new StepEdit { Do = "reference", Project = ContractsProject, To = l, Why = "the contracts' code names it; it names no contract" }))
                .ToList();
            if (ContractsProject is not null && ContractsStep(Facts, Contracts, ContractsProject, contractsExist, Solution, Hosts, ContractNamers, Measures, Verify, [.. Naming.Property(ContractsProject) is { } contractsAssembly ? [contractsAssembly] : Array.Empty<string>(), .. Properties(Facts, Hosts)], contractMoves, contractExtras) is { } contractsStep)
            {
                steps.Add(contractsStep);
                placed[contractsStep] = ([.. AllContracts], null, ContractsProject, false, contractsMoved);
            }
        }

        /// <summary>
        /// Code no entry reaches travels with a module when what it names of the verticals is that module's, and it names at least one
        /// type the module moves; a horizontal module's, when all it names is the module's. What it names of shared code or of a
        /// horizontal module is a library's or a contract then (found on MyWarehouse: the validators name the domain's invariants).
        /// </summary>
        public bool CompanionOf(Companion u, int m)
        {
            var own = TypesOf.GetValueOrDefault(m) ?? [];
            var home = Measures.Modules[m].Projects;
            return u.Named.Count > 0 && u.Named.Any(t => own.Contains(t) && !home.Contains(Graph[t].Project))
                && (Variant.Modules[m].Kind == "vertical"
                    ? u.Named.All(t => own.Contains(t) || !(Variant.Of.TryGetValue(t, out var x) && Variant.Modules[x].Kind == "vertical"))
                    : u.Named.All(own.Contains));
        }

        public string NewProjectOf(int m, bool isModule) => newProjects.TryGetValue(m, out var made) ? made : newProjects[m] = NewProject(Graph, Naming, Names[m], isModule, planned);

        /// <summary>A module that stays a library, or is one.</summary>
        private bool Shared(int m) => Variant.Modules[m].Kind is "library" or "host" || Held.ContainsKey(m);

        public bool MadeModule(string project) => modules.Any(m => !Shared(m) && Measures.Modules[m].Home == project);

        /// <summary>A library of a module of the solution's: its types stay public there, and no other module or contract references it.</summary>
        public bool ModulesLibrary(string project) => !MadeModule(project) && modules.Any(m => !Shared(m) && Measures.Modules[m].Projects.Contains(project));

        /// <summary>Where a shared module's types are once its step is done: a held module's where they are, a library's in its project.</summary>
        private string LibraryProject(int m) => Measures.Modules[m].Home ?? NewProjectOf(m, false);

        public bool NamesContract(int type) => Declarations.Named(Graph[type].Project, Graph[type].Name, registrations: false).Select(Graph.Find).OfType<int>().Any(n => AllContracts.Contains(Graph[n].Top));

        /// <summary>Where the shared code is once its step is done: a library's in the library's project.</summary>
        private string Destination(int t) => Variant.Of.TryGetValue(t, out var tm) && Shared(tm) && Variant.Modules[tm].Kind != "host" ? LibraryProject(tm) : Graph[t].Project;

        /// <summary>
        /// The checks that guard a moved call: in the type it is made in, and up the registration calls that reach that type (found on
        /// fitnet: AddDatabase in Offers' DataAccessModule, reached from AddOffers, which checks Modules:Offers:Enabled).
        /// </summary>
        public IEnumerable<string> CallerFlags(Declarations.RegistrationCall call)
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

                foreach (var flag in Declarations.FlagChecks(p, t))
                {
                    yield return $"{flag} — guarded {call.Call}";
                }

                if (TopLevel.FirstOrDefault(x => x.Project == p && x.Name == t).Id is { } id)
                {
                    foreach (var up in Registrations.Where(r => r.Target == id))
                    {
                        queue.Enqueue((up.Project, up.Caller));
                    }
                }
            }
        }
    }
}
