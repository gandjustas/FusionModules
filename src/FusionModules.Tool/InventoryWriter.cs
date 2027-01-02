using System.Globalization;

namespace FusionModules.Tool;

/// <summary>An inventory in short, for the console: what is deployed, what starts, what went wrong. The document is JSON, in a file.</summary>
internal static class InventoryWriter
{
    /// <summary>The longest list: a solution of a hundred programs is read in the file.</summary>
    private const int Lines = 40;

    public static void Console(TextWriter writer, InventoryDocument document)
    {
        var tests = document.Projects.Count(project => project.IsTestProject);
        writer.WriteLine();
        writer.WriteLine($"{ReportText.Count(document.Projects.Count, "project")}, {ReportText.Count(tests, "test project")} among them; deployed by {(document.Deployment.Kind == "none" ? "nothing that was found" : document.Deployment.Kind)}{(document.Deployment.Sources.Count > 0 ? $" ({string.Join(", ", document.Deployment.Sources)})" : string.Empty)}.");
        List(writer, "Deployed", document.Deployment.Services.Select(service =>
            $"{service.Name}: {service.Project ?? service.Image ?? service.Type ?? service.Kind}{(service.Replicas is > 1 and var replicas ? $", {replicas.ToString(CultureInfo.InvariantCulture)} replicas" : string.Empty)}"));
        List(writer, "Programs", document.Projects.Where(project => !project.IsTestProject && (project.OutputType is "Exe" or "WinExe")).Select(project => $"{project.Name}: {project.Path}{(project.Sdk is { } sdk ? $" ({sdk})" : string.Empty)}"));
        List(writer, "Hosts the probe read", document.Hosts.Select(host => host.Runtime is { } runtime
            ? $"{host.Service}: {ReportText.Count(runtime.Endpoints?.Count ?? 0, "endpoint")}, {ReportText.Count(runtime.Services?.Count ?? 0, "service")}"
            : $"{host.Service}: did not start"));
        List(writer, "Errors", document.Errors.Select(error => ReportText.Cut($"{error.Stage}{(error.Subject is { } subject ? $" {subject}" : string.Empty)}: {error.Message}")));
    }

    private static void List(TextWriter writer, string title, IEnumerable<string> lines)
    {
        var all = lines.ToList();
        if (all.Count == 0)
        {
            return;
        }

        writer.WriteLine($"{title} ({all.Count.ToString(CultureInfo.InvariantCulture)}):");
        foreach (var line in all.Take(Lines))
        {
            writer.WriteLine($"  {line}");
        }

        if (all.Count > Lines)
        {
            writer.WriteLine($"  and {(all.Count - Lines).ToString(CultureInfo.InvariantCulture)} more");
        }
    }
}
