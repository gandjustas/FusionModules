using System.Text.Json;
using Microsoft.Build.Framework;

namespace FusionModules.Tool.Evaluator;

/// <summary>
/// The task that writes what a project says of itself, as `-getProperty` and `-getItem` would print it: a call for the items of each type, and
/// one for the properties, whose file is written last and says that the project answered.
/// </summary>
public sealed class WriteAnswer : ITask
{
    public IBuildEngine? BuildEngine { get; set; }

    public ITaskHost? HostObject { get; set; }

    [Required]
    public string File { get; set; } = "";

    /// <summary>The items, each written with what the project gave it and its full path.</summary>
    public ITaskItem[] Items { get; set; } = [];

    /// <summary>For the properties: each an item with its Value.</summary>
    public bool Properties { get; set; }

    public bool Execute()
    {
        using var stream = System.IO.File.Create(File);
        using var writer = new Utf8JsonWriter(stream);
        if (Properties)
        {
            writer.WriteStartObject();
            foreach (var item in Items)
            {
                writer.WriteString(item.ItemSpec, item.GetMetadata("Value"));
            }

            writer.WriteEndObject();
            return true;
        }

        writer.WriteStartArray();
        foreach (var item in Items)
        {
            writer.WriteStartObject();
            writer.WriteString("Identity", item.ItemSpec);
            writer.WriteString("FullPath", item.GetMetadata("FullPath"));
            foreach (System.Collections.DictionaryEntry metadata in item.CloneCustomMetadata())
            {
                writer.WriteString((string)metadata.Key, (string?)metadata.Value);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        return true;
    }
}
