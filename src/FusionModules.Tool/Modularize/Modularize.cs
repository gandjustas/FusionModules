namespace FusionModules.Tool.Modularize;

/// <summary>One edit of a step: what to do, and where. Only the fields an edit needs are set.</summary>
internal sealed record StepEdit
{
    /// <summary>
    /// create-project | add-to-solution | empty-project | package | framework | module-class | move | stays | namespace | visibility |
    /// internal | internals | reference | registration | scan | flag | mvc | nameof | host-reference | activate | validate | test-host |
    /// tests | severity | global-usings | ambiguity | invert
    /// </summary>
    public required string Do { get; init; }

    public string? Path { get; init; }

    public string? Project { get; init; }

    public string? Type { get; init; }

    public string? File { get; init; }

    public int[]? Lines { get; init; }

    public string? To { get; init; }

    public string? Text { get; init; }

    public string? Rule { get; init; }

    public string? Why { get; init; }

    public List<string>? Items { get; init; }
}

/// <summary>What shows that a step is done: the commands, and what the next run of modularize should measure.</summary>
internal sealed class StepVerify
{
    public required List<string> Commands { get; init; }

    /// <summary>The types of the chosen variant still to move after this step, as the next run measures them.</summary>
    public required int MovedAfter { get; set; }

    /// <summary>Entries that must still be there: compare's endpoints before and after.</summary>
    public List<string> Entries { get; init; } = [];

    /// <summary>
    /// What the commands must show. Not -warnaserror: a solution's build has warnings of its own before any step (MyWarehouse:
    /// NuGet's audit), and a step answers for the ones it brings.
    /// </summary>
    public List<string> Expect { get; init; } =
    [
        "the build: no MOD diagnostic, and no warning the build before the step did not have",
        "compare: no endpoint and no registration lost — where the hosts can be probed",
        "the tests that passed before the step pass",
    ];
}

/// <summary>
/// The steps to a variant, the decisions they leave — a held module's with no step too — and the modules held as libraries,
/// by the variant's module index.
/// </summary>
internal sealed record StepPlan(List<Step> Steps, List<string> Decisions, IReadOnlySet<int> Held);

/// <summary>A step for a person or an agent (design.md section 7): one module, or one kind of work, at a time.</summary>
internal sealed class Step
{
    /// <summary>The step's place, counted from 1: set once the steps are in order.</summary>
    public int Order { get; set; }

    public required string Id { get; init; }

    /// <summary>framework | introduce | contracts | library | module | invert</summary>
    public required string Kind { get; init; }

    public required string Title { get; init; }

    public required string Why { get; init; }

    public List<StepEdit> Edits { get; init; } = [];

    /// <summary>What the source does not show and the checks must catch.</summary>
    public List<string> Unknown { get; init; } = [];

    public required StepVerify Verify { get; init; }

    public List<string> Decisions { get; init; } = [];
}
