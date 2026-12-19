using System.Text.Json;
using FusionModules.Tool.Probe;

namespace FusionModules.Tool;

/// <summary>Where a report goes: Markdown to standard output by default; one format into a file; several into a directory.</summary>
internal static class Reports
{
    /// <summary>What the options of a report ask for that cannot be done, said before the analysis and not after it.</summary>
    public static void Check(IReadOnlyList<string> formats, string? output)
    {
        var distinct = formats.Distinct(StringComparer.Ordinal).ToList();
        if (output is null && distinct.Count > 1)
        {
            throw new Program.UsageException("Several formats need a directory to go to: -o <directory>.");
        }

        var extension = output is null ? "" : Path.GetExtension(output).TrimStart('.').ToLowerInvariant();
        if (extension is "md" or "json" or "html" && distinct.Count == 1 && distinct[0] != extension)
        {
            throw new Program.UsageException($"-o {output} is a {extension} file and --format {distinct[0]} asks for another: name a directory, or take --format away.");
        }
    }

    public static async Task WriteAsync<T>(IReadOnlyList<string> formats, string? output, string name, T document, Action<TextWriter> markdown, Action<string> log)
    {
        Check(formats, output);
        var extension = output is null ? "" : Path.GetExtension(output).TrimStart('.').ToLowerInvariant();
        var isFile = extension is "md" or "json" or "html";
        List<string> wanted = formats.Count > 0 ? [.. formats.Distinct(StringComparer.Ordinal)] : output is null ? ["md"] : isFile ? [extension] : ["md", "json"];

        string Text(string format)
        {
            if (format == "json")
            {
                return JsonSerializer.Serialize(document, JsonFormat.Options) + "\n";
            }

            if (format == "html")
            {
                return HtmlReport.Of(name, JsonSerializer.Serialize(document, JsonFormat.Options));
            }

            using var writer = new StringWriter { NewLine = "\n" };
            markdown(writer);
            return writer.ToString();
        }

        if (output is null)
        {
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
