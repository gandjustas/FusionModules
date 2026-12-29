namespace FusionModules.Tool.Evaluator;

// What the tool and its task in MSBuild say to each other, a line of JSON each. Compiled into both.

/// <summary>Projects to evaluate, with the MSBuild files of the solution that are not on the disk as the tool has them.</summary>
internal sealed class Question
{
    /// <summary>Each file the tool holds changed: its full path and text; null for one it deletes.</summary>
    public Dictionary<string, string?> Held { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public List<Asked> Projects { get; set; } = [];
}

internal sealed class Asked
{
    /// <summary>The project's full path.</summary>
    public string Project { get; set; } = "";

    /// <summary>The folder its build is started in.</summary>
    public string Folder { get; set; } = "";

    /// <summary>The configuration of the build; null for the project's own default.</summary>
    public string? Configuration { get; set; }

    /// <summary>Every configuration the project names, not the one alone.</summary>
    public bool EveryConfiguration { get; set; }

    /// <summary>The properties to give the values of.</summary>
    public List<string> Properties { get; set; } = [];
}

internal sealed class Answer
{
    public List<Evaluated> Projects { get; set; } = [];
}

/// <summary>A project as MSBuild evaluates it: a build for each target framework, in one configuration or in each.</summary>
internal sealed class Evaluated
{
    /// <summary>Why MSBuild cannot evaluate it; there are no builds then.</summary>
    public string? Error { get; set; }

    public List<EvaluatedBuild> Builds { get; set; } = [];

    /// <summary>The files it imports, full paths, but for the SDK's own, and the response files that give it properties.</summary>
    public List<string> Imports { get; set; } = [];

    /// <summary>The files and folders its evaluation looked for, there or not, full paths, but for the SDK's own: an import that is not there, a condition's Exists.</summary>
    public List<string> Looked { get; set; } = [];

    /// <summary>The folders the pattern of an import (parts/*.props) was looked for in, but for the SDK's own.</summary>
    public List<string> Listed { get; set; } = [];
}

/// <summary>A file on the disk as it was at a time: another one is a file changed, made or deleted since. A folder is there or not.</summary>
internal readonly record struct FileStamp(bool Exists, DateTime Written, long Length)
{
    public static FileStamp Of(string path)
    {
        var file = new FileInfo(path);
        return file.Exists ? new(true, file.LastWriteTimeUtc, file.Length) : (int)file.Attributes != -1 ? new(true, default, -1) : default;
    }
}

internal sealed class EvaluatedBuild
{
    public string Configuration { get; set; } = "";

    /// <summary>The target framework, of a project that has several.</summary>
    public string? Framework { get; set; }

    public Dictionary<string, string> Properties { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The references, packages and central versions, in MSBuild's order.</summary>
    public List<EvaluatedItem> Items { get; set; } = [];
}

internal sealed class EvaluatedItem
{
    public string Type { get; set; } = "";

    public string Include { get; set; } = "";

    /// <summary>The Include it comes from, as the file has it: a pattern, or several names.</summary>
    public string Written { get; set; } = "";

    /// <summary>The Version as the file has it: a property may give it; null where the item has none of its own.</summary>
    public string? WrittenVersion { get; set; }

    /// <summary>The full path of a project referenced.</summary>
    public string? Path { get; set; }

    /// <summary>The file the item is written in.</summary>
    public string File { get; set; } = "";

    /// <summary>A build has it. False for an item whose condition does not hold.</summary>
    public bool Active { get; set; }

    /// <summary>
    /// Nothing outside the project's files decides on it: no condition reads a property that the environment or the command line may set, but
    /// for the configuration and the framework, whose builds are here each.
    /// </summary>
    public bool Settled { get; set; }

    /// <summary>Version, VersionOverride and Aliases, those it has.</summary>
    public Dictionary<string, string> Metadata { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}
