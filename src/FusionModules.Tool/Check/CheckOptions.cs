namespace FusionModules.Tool.Check;

/// <summary>baseline create's and check's options; the input and the inventory are evaluate's.</summary>
internal sealed class CheckOptions
{
    public EvaluateOptions Analysis { get; set; } = new();

    /// <summary>baseline create only: the level; null takes the configuration's.</summary>
    public string? Level { get; set; }

    public string? Config { get; set; }

    /// <summary>check only.</summary>
    public string? Baseline { get; set; }

    /// <summary>check only: md, json, sarif.</summary>
    public List<string> Formats { get; } = [];

    public string? Output { get; set; }
}
