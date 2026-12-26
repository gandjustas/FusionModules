namespace FusionModules.Tool;

// The output of `dotnet modules evaluate`. docs/reference/evaluate.md describes it; keep the two in step.

internal sealed class EvaluateDocument
{
    /// <summary>2: the summary, the shared types and the types of a thin reference. 1 is read too (an earlier evaluation for --compare).</summary>
    public int SchemaVersion { get; set; } = 2;

    /// <summary>evaluate: what tells this document from an inventory.</summary>
    public string Kind { get; set; } = "";

    public string Tool { get; set; } = "";

    public DateTimeOffset GeneratedAtUtc { get; set; }

    public string Root { get; set; } = "";

    public string Input { get; set; } = "";

    public StepInfo Step { get; set; } = new();

    /// <summary>What to read first: the size, the findings that matter most with their evidence, and the first step. Absent in a version 1 evaluation.</summary>
    public ReportSummary? Summary { get; set; }

    /// <summary>The solution's modules as the code draws them, what each needs of the others and who gives it; null with fewer than two.</summary>
    public ModulesReport? Modules { get; set; }

    /// <summary>What .fusionmodules/boundaries.json declares, measured; null without the file.</summary>
    public BoundariesReport? Boundaries { get; set; }

    public string Objective { get; set; } = "pareto";

    public EvaluateInventory Inventory { get; set; } = new();

    public EvaluateEntries Entries { get; set; } = new();

    public EvaluateTotals Totals { get; set; } = new();

    public List<LevelReport> Levels { get; set; } = [];

    public List<FrontReport> Front { get; set; } = [];

    public CutReport Cut { get; set; } = new();

    /// <summary>Types whose methods fall into several groups (LCOM4 above 1), the ones written by hand.</summary>
    public List<NodeReport> SplitTypes { get; set; } = [];

    /// <summary>How many generated types have several groups of methods too: not listed, they are not the author's to split. Absent when none.</summary>
    public int? SplitTypesGenerated { get; set; }

    public List<ProjectReport> Projects { get; set; } = [];

    /// <summary>Every node of the forest, parents before children.</summary>
    public List<NodeReport> Forest { get; set; } = [];

    /// <summary>Types no entry reaches: wiring and dead code. Listed, not measured. The generated ones are counted in <see cref="UnreachedGenerated"/>.</summary>
    public List<string> Unreached { get; set; } = [];

    /// <summary>The generated types no entry reaches, by project: counted, not listed. Absent when there are none.</summary>
    public SortedDictionary<string, int>? UnreachedGenerated { get; set; }

    public List<string> Notes { get; set; } = [];

    public EvaluateComparison? Comparison { get; set; }

    /// <summary>How far a change travels over the references between projects, and how near the tests are; absent in an evaluation taken before it was measured.</summary>
    public RadiusReport? Radius { get; set; }

    /// <summary>How much of each reference's dependency the dependent names; absent in an evaluation taken before it was measured.</summary>
    public UnderusedReport? Underused { get; set; }

    /// <summary>The radius of a change and the width of the contract over the modules of each level of the tree and of the cut; absent in an evaluation taken before it was measured.</summary>
    public ModuleMeasuresReport? LevelMeasures { get; set; }
}

internal sealed class StepInfo
{
    public string? Label { get; set; }

    public string? Commit { get; set; }
}

internal sealed class EvaluateInventory
{
    /// <summary>probe | file | none</summary>
    public string Source { get; set; } = "probe";

    public bool Partial { get; set; }

    public List<HostState> Hosts { get; set; } = [];

    /// <summary>Abstract calls resolved to what the container registers, and to every implementation for want of a registration.</summary>
    public int ResolvedByContainer { get; set; }

    public int ResolvedToAll { get; set; }
}

internal sealed class EvaluateEntries
{
    public SortedDictionary<string, int> ByKind { get; set; } = new(StringComparer.Ordinal);

    public List<EntryReport> List { get; set; } = [];

    /// <summary>Programs entered at Main.</summary>
    public List<string> Mains { get; set; } = [];

    /// <summary>The libraries read that nothing in the solution uses and that are not packable: a library is entered at its open members only when it is packable. Absent when there are none.</summary>
    public List<string>? NotPackable { get; set; }

    /// <summary>Where the entries come from, for each kind that does not come from a host: absent when every entry is one the inventory or the framework's own conventions give.</summary>
    public List<string>? Sources { get; set; }

    /// <summary>With <see cref="Sources"/>: the entries of each project.</summary>
    public SortedDictionary<string, int>? ByProject { get; set; }

    /// <summary>Inventory entries the source has no node for: the framework's own, mostly.</summary>
    public List<string> Unmatched { get; set; } = [];
}

internal sealed class EntryReport
{
    public string Kind { get; set; } = "";

    public string Name { get; set; } = "";

    public string Project { get; set; } = "";

    public string? File { get; set; }

    public int Line { get; set; }
}

internal sealed class EvaluateTotals
{
    public int Projects { get; set; }

    public int Types { get; set; }

    public int Members { get; set; }

    public long Links { get; set; }

    /// <summary>
    /// The share of pairs of types in which the first depends on the second, directly or through others
    /// (each type on itself too); absent when no type is reached, or in an evaluation taken before it was measured.
    /// </summary>
    public double? PropagationCost { get; set; }

    /// <summary>The types it is taken over: those the entries reach.</summary>
    public int? PropagationTypes { get; set; }
}

internal sealed class LevelReport
{
    public string Level { get; set; } = "";

    public CutProfile Profile { get; set; } = new();

    /// <summary>When the modules of the level use each other in a cycle: links to take out to leave none.</summary>
    public CycleBreakReport? CycleLinks { get; set; }

    /// <summary>The projects level only: every dependency between two projects, with its links — the graph and the matrix of the HTML report.</summary>
    public List<DependencyReport>? Dependencies { get; set; }
}

internal sealed class FrontReport
{
    public int Modules { get; set; }

    public double Coupling { get; set; }

    public double CohesiveLinks { get; set; }

    public bool Knee { get; set; }
}

internal sealed class CutReport
{
    public CutProfile Profile { get; set; } = new();

    public List<NodeReport> Modules { get; set; } = [];

    public List<DependencyReport> Dependencies { get; set; } = [];

    /// <summary>Mermaid: an arrow for each direction two modules use each other in, labelled with the links.</summary>
    public string Diagram { get; set; } = "";

    /// <summary>Nodes never cut apart: their parts use each other in a cycle.</summary>
    public List<KeptWhole> KeptWhole { get; set; } = [];

    /// <summary>The ten entries that run through the most modules of the cut; absent when nothing is entered.</summary>
    public List<EntryFootprintRow>? LargestFootprints { get; set; }

    /// <summary>When the modules of the cut use each other in a cycle: links to take out to leave none.</summary>
    public CycleBreakReport? CycleLinks { get; set; }
}

internal sealed class DependencyReport
{
    public string From { get; set; } = "";

    public string To { get; set; } = "";

    public long Links { get; set; }

    /// <summary>The links the other way.</summary>
    public long Back { get; set; }
}

internal sealed class KeptWhole
{
    public string Node { get; set; } = "";

    public List<string> Cycle { get; set; } = [];

    /// <summary>Links among the parts in the cycle whose removal leaves them without one: a set found greedily, not the lightest there is.</summary>
    public CycleBreakReport? CycleLinks { get; set; }
}

/// <summary>Links that hold a cycle.</summary>
internal sealed class CycleBreakReport
{
    /// <summary>Heaviest first.</summary>
    public List<CycleLinkReport> Links { get; set; } = [];

    /// <summary>What the set weighs.</summary>
    public long Weight { get; set; }

    /// <summary>What all the links weigh that run between the parts of one cycle, both ways.</summary>
    public long Between { get; set; }
}

internal sealed class CycleLinkReport
{
    public string From { get; set; } = "";

    public string To { get; set; } = "";

    public long Weight { get; set; }

    /// <summary>File and line of the heaviest places that make it, up to ten.</summary>
    public List<string>? Places { get; set; }
}

internal sealed class ProjectReport
{
    public string Name { get; set; } = "";

    /// <summary>A FusionModules module: its assembly names a module class with [assembly: HostingStartup].</summary>
    public bool Module { get; set; }

    public List<string> References { get; set; } = [];

    /// <summary>Null when no entry reaches anything in it.</summary>
    public NodeReport? Node { get; set; }
}

/// <summary>A node of the forest with its measures.</summary>
internal sealed class NodeReport
{
    public string Path { get; set; } = "";

    /// <summary>project | folder | file | type</summary>
    public string Kind { get; set; } = "";

    public string Name { get; set; } = "";

    public int Depth { get; set; }

    public int Types { get; set; }

    public long Internal { get; set; }

    public long LinksIn { get; set; }

    public long LinksOut { get; set; }

    /// <summary>Of the links out, the weight of those that go to an interface, an abstract class or a member of one.</summary>
    public long LinksOutAbstract { get; set; }

    /// <summary>Their share of the links out; absent when none leave.</summary>
    public double? AbstractOut { get; set; }

    /// <summary>The share of its links that cross its edge.</summary>
    public double Coupling { get; set; }

    public int Ca { get; set; }

    public int Ce { get; set; }

    public double Instability { get; set; }

    public double Abstractness { get; set; }

    public double Distance { get; set; }

    public int Methods { get; set; }

    public int VisibleMethods { get; set; }

    public int Lcom4 { get; set; }

    public double? Tcc { get; set; }

    public double? Lcc { get; set; }

    public List<string>? Absorbed { get; set; }
}

/// <summary>What changed since an earlier evaluation of the same solution.</summary>
internal sealed class EvaluateComparison
{
    public StepInfo Before { get; set; } = new();

    public StepInfo After { get; set; } = new();

    public bool BeforePartial { get; set; }

    public CutProfile ProjectsBefore { get; set; } = new();

    public CutProfile ProjectsAfter { get; set; } = new();

    public CutProfile CutBefore { get; set; } = new();

    public CutProfile CutAfter { get; set; } = new();

    public SortedDictionary<string, int> EntriesBefore { get; set; } = new(StringComparer.Ordinal);

    public SortedDictionary<string, int> EntriesAfter { get; set; } = new(StringComparer.Ordinal);

    public EvaluateTotals TotalsBefore { get; set; } = new();

    public EvaluateTotals TotalsAfter { get; set; } = new();

    /// <summary>The radius of a change, before and after; absent when either evaluation was taken before it was measured.</summary>
    public RadiusTotals? RadiusBefore { get; set; }

    public RadiusTotals? RadiusAfter { get; set; }

    /// <summary>The use of the references, before and after; absent when either evaluation was taken before it was measured.</summary>
    public UsageTotals? UsageBefore { get; set; }

    public UsageTotals? UsageAfter { get; set; }

    /// <summary>The radius and the contract of the cut's modules, before and after; absent when either evaluation was taken before they were measured.</summary>
    public ModuleLevelReport? CutMeasuresBefore { get; set; }

    public ModuleLevelReport? CutMeasuresAfter { get; set; }

    public List<string> ProjectsAdded { get; set; } = [];

    public List<string> ProjectsRemoved { get; set; } = [];

    public List<string> ModulesAdded { get; set; } = [];

    public List<string> ModulesRemoved { get; set; } = [];

    /// <summary>Nodes kept whole for a cycle, now and not before; and before and not now.</summary>
    public List<string> CyclesAdded { get; set; } = [];

    public List<string> CyclesRemoved { get; set; } = [];
}

// ---- The radius of a change, and the use of each project reference ----

/// <summary>How far a change to a project travels over the references between projects, and how near the tests are.</summary>
internal sealed class RadiusReport
{
    public RadiusTotals Totals { get; set; } = new();

    /// <summary>The projects with code, the widest radius first.</summary>
    public List<ProjectRadius> Projects { get; set; } = [];

    /// <summary>
    /// What the reading of the test projects left unsaid: a test project that could not be read. Said here, once, and not again
    /// under the measures of the levels, which read the same test projects.
    /// </summary>
    public List<string>? Notes { get; set; }
}

internal sealed class RadiusTotals
{
    /// <summary>The projects with code, tests apart: what the means are over.</summary>
    public int Projects { get; set; }

    /// <summary>The ProjectReferences among them.</summary>
    public int References { get; set; }

    /// <summary>The longest chain of references, in references.</summary>
    public int Depth { get; set; }

    /// <summary>The mean over the projects of the projects that depend on one, directly or through others: what a change to one project rebuilds, the project itself not counted.</summary>
    public double MeanRadius { get; set; }

    /// <summary>The mean radius over the other projects; absent for one project.</summary>
    public double? MeanRadiusShare { get; set; }

    public int LargestRadius { get; set; }

    public string? LargestRadiusProject { get; set; }

    /// <summary>Over every pair of a project and a project that depends on it: the shortest chain of references between them, in references.</summary>
    public double? MedianDistance { get; set; }

    public int LargestDistance { get; set; }

    /// <summary>Test projects read, which the means leave out.</summary>
    public int TestProjects { get; set; }

    /// <summary>Projects that no test project reaches.</summary>
    public int WithoutTests { get; set; }

    /// <summary>Of the projects a test project reaches: the median of the distance to the nearest one.</summary>
    public double? MedianNearestTest { get; set; }
}

internal sealed class ProjectRadius
{
    public string Project { get; set; } = "";

    /// <summary>The projects that depend on it, by the shortest distance: the first number at distance 1, the second at 2, and so on.</summary>
    public List<int> Dependents { get; set; } = [];

    public int DependentsTotal { get; set; }

    /// <summary>The distance of the farthest one.</summary>
    public int Farthest { get; set; }

    /// <summary>The test projects that reach it, by the shortest distance.</summary>
    public List<int> Tests { get; set; } = [];

    public int TestsTotal { get; set; }

    /// <summary>The distance of the nearest test project; absent when none reaches it.</summary>
    public int? NearestTest { get; set; }
}

/// <summary>For each reference between two projects, how much of the dependency the dependent names; for each project, how much of what it shows nobody names.</summary>
internal sealed class UnderusedReport
{
    public UsageTotals Totals { get; set; } = new();

    /// <summary>Every reference, the least used first.</summary>
    public List<ReferenceUse> References { get; set; } = [];

    /// <summary>Projects that show types, the most that no other project names first.</summary>
    public List<TypeExposure> Exposure { get; set; } = [];

    /// <summary>The types the most other projects name, ten at most, three projects or more each: the solution's de facto contracts.</summary>
    public List<SharedType> Shared { get; set; } = [];
}

internal sealed class SharedType
{
    public string Type { get; set; } = "";

    public string Project { get; set; } = "";

    /// <summary>The file it is declared in, relative to its project.</summary>
    public string File { get; set; } = "";

    /// <summary>The other projects that name it.</summary>
    public List<string> NamedBy { get; set; } = [];

    /// <summary>A static class: wiring the others call (extension methods), not a type they exchange.</summary>
    public bool Static { get; set; }
}

internal sealed class UsageTotals
{
    /// <summary>--underused-below: a reference is thin when the share of the types it can see that the dependent names is under this.</summary>
    public double Threshold { get; set; }

    public int References { get; set; }

    /// <summary>The median share, over the references that are not by design and whose dependency shows a type.</summary>
    public double? MedianShare { get; set; }

    /// <summary>References under the threshold, those that name nothing among them.</summary>
    public int Below { get; set; }

    /// <summary>References whose dependent names no type of the dependency and needs it for nothing else.</summary>
    public int Unused { get; set; }

    /// <summary>References that name no type of the dependency and are there to bring in a project the dependent names through it.</summary>
    public int TransitiveOnly { get; set; }

    /// <summary>A program's reference to a module it composes: it never names the module's types, and the reference copies the assembly.</summary>
    public int ByDesign { get; set; }

    /// <summary>Those that put a project beside a program which finds it at run time, and name no type of it.</summary>
    public int Loaded { get; set; }

    /// <summary>References to a project that shows no type: no share.</summary>
    public int NoVisibleTypes { get; set; }
}

internal sealed class ReferenceUse
{
    public string From { get; set; } = "";

    public string To { get; set; } = "";

    /// <summary>Types of the dependency the dependent names.</summary>
    public int Used { get; set; }

    /// <summary>Types of the dependency it can see: public, internal when the dependency lets it see them, and any it names.</summary>
    public int Visible { get; set; }

    /// <summary>Used over visible; absent when none is visible.</summary>
    public double? Share { get; set; }

    public bool InternalsVisible { get; set; }

    /// <summary>used | transitive | loaded | unused | module. Loaded: no type is named, and the reference alone puts the project beside a program that finds it at run time — by its controllers, or by going through its assemblies.</summary>
    public string Status { get; set; } = "used";

    /// <summary>The pattern in the project's file that brings the reference, when no line names it: <c>..\BuildingBlocks\**\*.csproj</c>. Absent otherwise.</summary>
    public string? Pattern { get; set; }

    /// <summary>The types named, when there are three or fewer: what a thin reference is there for. Absent otherwise.</summary>
    public List<string>? UsedTypes { get; set; }

    /// <summary>Every type named is a static class — extension methods that wire the dependency in (AddServiceDefaults): the reference is the wiring, not a contract. Absent when not.</summary>
    public bool? Wiring { get; set; }
}

internal sealed class TypeExposure
{
    public string Project { get; set; } = "";

    /// <summary>Public types, and internal ones a dependent can see.</summary>
    public int Visible { get; set; }

    /// <summary>Of them, those no other project names.</summary>
    public int Unnamed { get; set; }

    public double Share { get; set; }
}

/// <summary>One level of the tree, or the cut: the radius of a change and the width of the contract, over its modules.</summary>
internal sealed class ModuleLevelReport
{
    /// <summary>The level as <c>levels</c> names it (projects, folders at a depth, files, types), or <c>cut</c>.</summary>
    public string Level { get; set; } = "";

    public int Modules { get; set; }

    /// <summary>Pairs of modules in which the first names a type of the second.</summary>
    public int Dependencies { get; set; }

    /// <summary>The average number of modules a change to a module reaches, the others that depend on it directly or through others.</summary>
    public double MeanRadius { get; set; }

    public int LargestRadius { get; set; }

    public string? LargestRadiusModule { get; set; }

    /// <summary>Over every pair of a module and a module that depends on it.</summary>
    public double? MedianDistance { get; set; }

    public int LargestDistance { get; set; }

    public int TestProjects { get; set; }

    /// <summary>Modules no test reaches.</summary>
    public int WithoutTests { get; set; }

    /// <summary>Over the modules a test reaches, the distance to the nearest: 0 is a test that names a type of the module itself.</summary>
    public double? MedianNearestTest { get; set; }

    /// <summary>Modules that another module names a type of.</summary>
    public int WithOutsideUsers { get; set; }

    /// <summary>Of a module's types, the share that a type of another module names: the median over all the modules.</summary>
    public double? MedianNamedShare { get; set; }

    /// <summary>The same over the modules that another module uses.</summary>
    public double? MedianNamedShareUsed { get; set; }

    /// <summary>Modules whose types are all named from outside.</summary>
    public int AllNamed { get; set; }

    /// <summary>Modules none of whose types another module names.</summary>
    public int NoneNamed { get; set; }
}

/// <summary>A module of the cut: how far a change to it goes, how near a test is, how much of it the others name.</summary>
internal sealed class ModuleRow
{
    public string Module { get; set; } = "";

    public int Types { get; set; }

    /// <summary>The modules that depend on it at distance 1, 2, 3, ….</summary>
    public List<int> Dependents { get; set; } = [];

    public int DependentsTotal { get; set; }

    public int Farthest { get; set; }

    /// <summary>The distance to the nearest test; null where no test reaches the module.</summary>
    public int? NearestTest { get; set; }

    /// <summary>Of its types, how many a type of another module names.</summary>
    public int Named { get; set; }

    public double? NamedShare { get; set; }
}

/// <summary>For a dependency of the cut A → B: how many of B's types A names.</summary>
internal sealed class ContractEdge
{
    public string From { get; set; } = "";

    public string To { get; set; } = "";

    public int Named { get; set; }

    /// <summary>The types B has.</summary>
    public int Types { get; set; }

    public double? Share { get; set; }
}

/// <summary>What <c>evaluate</c> says of the levels of the tree and the cut besides the projects' own radius and use of references.</summary>
internal sealed class ModuleMeasuresReport
{
    public List<ModuleLevelReport> Levels { get; set; } = [];

    /// <summary>The modules of the cut, those a change reaches most first.</summary>
    public List<ModuleRow> Modules { get; set; } = [];

    /// <summary>The dependencies of the cut, the widest first.</summary>
    public List<ContractEdge> Edges { get; set; } = [];
}
