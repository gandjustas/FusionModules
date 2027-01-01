using System.Text.Json;
using FusionModules.Tool.Probe;

namespace FusionModules.Tool;

/// <summary>
/// Where a report goes: one format into a file, several into a directory (-o); a format asked for and no -o, all of it to standard output;
/// neither, into the solution's .fusionmodules/reports, and what to read first to the console — evaluate printed 90,000 characters on
/// eShop, and a local model read them all for the five lines at their top.
/// </summary>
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

    /// <summary>The report written; false when all of it went to standard output, and nothing is left to say there.</summary>
    /// <param name="folder">Where the reports go when neither a format nor -o says; null, or one that cannot be written, and Markdown goes to standard output.</param>
    public static async Task<bool> WriteAsync<T>(IReadOnlyList<string> formats, string? output, string name, T document, Action<TextWriter> markdown, Action<string> log, string? folder = null, TextWriter? console = null)
    {
        Check(formats, output);
        if (output is null && formats.Count == 0 && folder is not null)
        {
            try
            {
                ReportText.MakeFolder(folder);
                return await WriteAsync(formats, folder, name, document, markdown, log, console: console);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // A solution that cannot be written: the report is all there is.
            }
        }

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
            await (console ?? Console.Out).WriteAsync(Text(wanted[0]));
            return false;
        }

        if (isFile && wanted.Count == 1)
        {
            if (Path.GetDirectoryName(Path.GetFullPath(output)) is { } parent)
            {
                Directory.CreateDirectory(parent);
            }

            await File.WriteAllTextAsync(output, Text(wanted[0]));
            log($"Wrote {output}.");
            return true;
        }

        Directory.CreateDirectory(output);
        foreach (var format in wanted)
        {
            var path = Path.Combine(output, $"{name}.{format}");
            await File.WriteAllTextAsync(path, Text(format));
            log($"Wrote {path}.");
        }

        return true;
    }
}
