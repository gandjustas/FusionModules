using System.Text.Json;
using FusionModules.Tool.Probe;

namespace FusionModules.Tool;

/// <summary>Where a report goes: Markdown to standard output by default; one format into a file; several into a directory.</summary>
internal static class Reports
{
    public static async Task WriteAsync<T>(IReadOnlyList<string> formats, string? output, string name, T document, Action<TextWriter> markdown, Action<string> log)
    {
        var extension = output is null ? "" : Path.GetExtension(output).TrimStart('.').ToLowerInvariant();
        var isFile = extension is "md" or "json";
        List<string> wanted = formats.Count > 0 ? [.. formats.Distinct(StringComparer.Ordinal)] : output is null ? ["md"] : isFile ? [extension] : ["md", "json"];

        string Text(string format)
        {
            if (format == "json")
            {
                return JsonSerializer.Serialize(document, JsonFormat.Options) + "\n";
            }

            using var writer = new StringWriter { NewLine = "\n" };
            markdown(writer);
            return writer.ToString();
        }

        if (output is null)
        {
            if (wanted.Count > 1)
            {
                throw new InventoryInputException("Several formats need a directory to go to: -o <directory>.");
            }

            Console.Out.Write(Text(wanted[0]));
            return;
        }

        if (isFile && wanted.Count == 1)
        {
            if (Path.GetDirectoryName(Path.GetFullPath(output)) is { } parent)
            {
                Directory.CreateDirectory(parent);
            }

            await File.WriteAllTextAsync(output, Text(wanted[0]));
            log($"Wrote {output}.");
            return;
        }

        Directory.CreateDirectory(output);
        foreach (var format in wanted)
        {
            var path = Path.Combine(output, $"{name}.{format}");
            await File.WriteAllTextAsync(path, Text(format));
            log($"Wrote {path}.");
        }
    }
}
