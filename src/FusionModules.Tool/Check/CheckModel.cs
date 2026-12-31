namespace FusionModules.Tool.Check;

/// <summary>
/// .fusionmodules/check.json: what <c>check</c> calls a regression. Every part is optional; with none, a new cycle is the
/// one rule — the one nobody argues about.
/// </summary>
internal sealed class CheckConfig
{
    /// <summary>The schema, for an editor: schemas/check-config.schema.json.</summary>
    [System.Text.Json.Serialization.JsonPropertyName("$schema")]
    public string? Schema { get; set; }

    /// <summary>
    /// modules | projects | folders | declared | a level's name as evaluate writes it ("folders, depth 2"): what the rules are over.
    /// Without it baseline create takes modules where the solution has two or more (projects with a ModuleBase), and projects otherwise.
    /// </summary>
    public string? Level { get; set; }

    /// <summary>Dependencies no module may add: from and to are globs over the level's names (* any run of characters, ? one).</summary>
    public List<ForbiddenDependency> Forbid { get; set; } = [];

    /// <summary>Off unless set: limits on the level's measures, absolute or against the baseline.</summary>
    public CheckThresholds? Thresholds { get; set; }
}

internal sealed class ForbiddenDependency
{
    public string From { get; set; } = "";

    public string To { get; set; } = "";

    /// <summary>Why: said with each finding, so the reader of a pull request knows the rule's reason.</summary>
    public string? Why { get; set; }
}

internal sealed class CheckThresholds
{
    /// <summary>The share of the links that cross modules.</summary>
    public Limit? Coupling { get; set; }

    /// <summary>The share of the links inside modules: a floor, so Min and MaxDecrease.</summary>
    public Limit? CohesiveLinks { get; set; }

    /// <summary>The share of the pairs of types one reaches from the other.</summary>
    public Limit? PropagationCost { get; set; }
}

internal sealed class Limit
{
    public double? Max { get; set; }

    public double? Min { get; set; }

    /// <summary>The most the measure may rise above the baseline's.</summary>
    public double? MaxIncrease { get; set; }

    /// <summary>The most the measure may fall below the baseline's.</summary>
    public double? MaxDecrease { get; set; }
}

/// <summary>
/// .fusionmodules/baseline.json: the dependencies of the level's modules as <c>baseline create</c> found them, and its
/// measures. Nothing in it changes from one run to the next on the same code, so it is committed and reviewed.
/// </summary>
internal sealed class BaselineDocument
{
    public string Kind { get; set; } = "baseline";

    /// <summary>1. A field is added within a version; one removed or renamed takes the next.</summary>
    public int SchemaVersion { get; set; } = 1;

    public string Tool { get; set; } = "";

    /// <summary>The commit it was made at, with -dirty for changes not committed.</summary>
    public string? Commit { get; set; }

    public string Level { get; set; } = "projects";

    /// <summary>probe | file | none: how the walk resolved abstract calls. check refuses a run that resolves them otherwise.</summary>
    public string Inventory { get; set; } = "none";

    public List<string> Modules { get; set; } = [];

    /// <summary>At the level modules: who uses each library, so that one more user shows. Absent at any other.</summary>
    public List<BaselineLibrary>? Libraries { get; set; }

    public List<BaselineDependency> Dependencies { get; set; } = [];

    /// <summary>The modules that use each other in a cycle, each set sorted, the sets by their first name.</summary>
    public List<List<string>> Cycles { get; set; } = [];

    public CheckMeasures Measures { get; set; } = new();
}

internal sealed class BaselineLibrary
{
    public string Name { get; set; } = "";

    /// <summary>The modules and hosts that reference it, themselves or through a library of theirs.</summary>
    public List<string> UsedBy { get; set; } = [];
}

internal sealed class BaselineDependency
{
    public string From { get; set; } = "";

    public string To { get; set; } = "";

    /// <summary>How many links make it: for the deltas; whether it exists is what the rules read.</summary>
    public long Links { get; set; }
}

internal sealed class CheckMeasures
{
    public int Modules { get; set; }

    public int Dependencies { get; set; }

    public int Cycles { get; set; }

    public double Coupling { get; set; }

    public double CohesiveLinks { get; set; }

    public double? PropagationCost { get; set; }
}

/// <summary>What <c>check</c> found: the findings that fail it, those that only inform, and the deltas.</summary>
internal sealed class CheckReport
{
    public string Kind { get; set; } = "check";

    public int SchemaVersion { get; set; } = 1;

    public string Tool { get; set; } = "";

    public string? Commit { get; set; }

    public string? BaselineCommit { get; set; }

    public string Level { get; set; } = "projects";

    /// <summary>No finding of severity error.</summary>
    public bool Passed { get; set; }

    public List<CheckFinding> Findings { get; set; } = [];

    /// <summary>Every dependency the baseline does not have, with where the code makes it.</summary>
    public List<DependencyChange> Added { get; set; } = [];

    /// <summary>Every dependency of the baseline the code no longer has.</summary>
    public List<DependencyChange> Removed { get; set; } = [];

    /// <summary>At the level modules: the libraries that got another user. Said, not judged: a shared library is no fault. Absent when there are none.</summary>
    public List<LibraryChange>? Libraries { get; set; }

    public List<MeasureDelta> Measures { get; set; } = [];

    public List<string> Notes { get; set; } = [];
}

internal sealed class CheckFinding
{
    /// <summary>new-cycle | forbidden | threshold</summary>
    public string Rule { get; set; } = "";

    /// <summary>error (fails the check) | warning</summary>
    public string Severity { get; set; } = "error";

    public string Text { get; set; } = "";

    /// <summary>The dependencies the finding is about, each with its places: what a reviewer opens.</summary>
    public List<DependencyChange> Dependencies { get; set; } = [];
}

/// <summary>A library a module or a host uses now and did not in the baseline: the reference that did it, whether or not any code uses it yet.</summary>
internal sealed class LibraryChange
{
    public string Library { get; set; } = "";

    /// <summary>The module or host that uses it now.</summary>
    public string User { get; set; } = "";

    /// <summary>Who used it in the baseline: one module, and it was part of that module.</summary>
    public List<string> Was { get; set; } = [];

    /// <summary>The libraries that came with it: behind it in the references.</summary>
    public List<string> With { get; set; } = [];

    /// <summary>The project files with the reference, relative to the repository's root.</summary>
    public List<CodePlace> Places { get; set; } = [];

    /// <summary>The types of the library, and of those that came with it, that the user's own code names, the most used first. Empty when there is only the reference.</summary>
    public List<LibraryTypeUse> Uses { get; set; } = [];

    /// <summary>Where the code does, for a reader: one place of each of the first types.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IEnumerable<CodePlace> UsedAt => Uses.SelectMany(u => u.Places.Take(1)).DistinctBy(p => (p.File, p.Line)).Take(3);

    public string Text { get; set; } = "";
}

/// <summary>A type of a library as its new user's code uses it.</summary>
internal sealed class LibraryTypeUse
{
    public string Type { get; set; } = "";

    /// <summary>What of it is called, read or written, at most five; none where only the type is named.</summary>
    public List<string> Members { get; set; } = [];

    public long Links { get; set; }

    /// <summary>At most five.</summary>
    public List<CodePlace> Places { get; set; } = [];
}

internal sealed class DependencyChange
{
    public string From { get; set; } = "";

    public string To { get; set; } = "";

    public long Links { get; set; }

    /// <summary>Where the code makes it, the heaviest first, at most five: paths relative to the repository's root.</summary>
    public List<CodePlace> Places { get; set; } = [];

    /// <summary>How many places there are in all.</summary>
    public int PlacesTotal { get; set; }
}

internal sealed class CodePlace
{
    /// <summary>Relative to the repository's root, with forward slashes: what SARIF and a pull request's annotations take.</summary>
    public string File { get; set; } = "";

    public int Line { get; set; }
}

internal sealed class MeasureDelta
{
    public string Name { get; set; } = "";

    public double? Before { get; set; }

    public double? After { get; set; }
}
