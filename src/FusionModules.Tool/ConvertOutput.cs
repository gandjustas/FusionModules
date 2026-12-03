using System.Text.Json;
using System.Text.RegularExpressions;
using FusionModules.Analyzers;
using FusionModules.CodeFixes;
using FusionModules.Tool.Probe;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.MSBuild;

namespace FusionModules.Tool;

/// <summary>Part of <see cref="Converter"/>: convert's output: the collisions with their places, the report written.</summary>
internal sealed partial class Converter
{
    /// <summary>
    /// The collisions the inventory found that convert does not resolve itself, each site with the
    /// statement that adds it: a registration or a named endpoint by the inventory's statements;
    /// a configuration key by its file; an authentication scheme by the program statement that
    /// configures authentication.
    /// </summary>
    internal static List<string> CollisionPlaces(InventoryDocument inventory, Func<string, int, string?>? keptPlace = null, Func<string, string, string?>? statementPlace = null)
    {
        var hosts = inventory.Hosts.ToDictionary(host => host.Service, StringComparer.OrdinalIgnoreCase);
        var lines = new List<string>();
        var collisions = inventory.Collisions;

        // By its place in the code as convert writes it, where it gives one; else as the inventory read it.
        string StatementOf(string service, Func<ProbeStatement, ProbeOutput, bool> adds)
        {
            if (hosts.GetValueOrDefault(service)?.Runtime is { Statements: { } statements } runtime &&
                statements.FirstOrDefault(statement => adds(statement, runtime)) is { } statement &&
                (statementPlace?.Invoke(service, statement.Id) ?? ProcessFacts.StatementPlace(statement.Id, inventory.Root)) is { } place)
            {
                return $"{service} ({place})";
            }

            return service;
        }

        // A program's registration is named by the statement that stays in the program as convert
        // writes it, where convert keeps one; else by the statement the inventory read.
        string? Kept(ServiceSite site, string serviceType) =>
            site.Module is null && keptPlace is not null && hosts.GetValueOrDefault(site.Service)?.Runtime?.Services is { } services
                ? Enumerable.Range(0, services.Count).Where(index => services[index].ServiceType == serviceType).Select(index => keptPlace(site.Service, index)).FirstOrDefault(place => place is not null)
                : null;

        foreach (var collision in collisions.Services)
        {
            var serviceType = collision.ServiceType.Split(" [")[0];
            lines.Add($"service {collision.ServiceType}{(collision.ByModules ? " (modules: fails startup in one host)" : " (programs: to reconcile — each program registers it, and one host runs one program)")}: " + string.Join(" | ", collision.Sites.Select(site =>
                $"{(Kept(site, serviceType) is { } place ? $"{site.Service} ({place})" : StatementOf(site.Service, (statement, runtime) => statement.Services?.Any(index => runtime.Services![index].ServiceType == serviceType) == true))}: {string.Join(", ", site.Implementations)}")));
        }

        foreach (var collision in collisions.EndpointNames)
        {
            lines.Add($"endpoint name {collision.Name}: " + string.Join(" | ", collision.Sites.Select(site =>
                $"{StatementOf(site.Service, (statement, runtime) => statement.Endpoints?.Any(index => runtime.Endpoints![index].Name == collision.Name) == true)}: {site.Where}")));
        }

        foreach (var collision in collisions.AuthenticationSchemes)
        {
            lines.Add($"authentication scheme {collision.Name}: " + string.Join(" | ", collision.Sites.Select(site =>
                $"{StatementOf(site.Service, (statement, _) => ProcessFacts.StatementText(statement.Id) is { } text && text.Contains("Authentication", StringComparison.Ordinal))}: {site.Where}")));
        }

        foreach (var collision in collisions.ConfigurationKeys)
        {
            lines.Add($"configuration key {collision.Key} ({collision.Source}): " + string.Join(" | ", collision.Values.Select(site =>
                $"{site.Service}{(hosts.GetValueOrDefault(site.Service)?.Project is { } project ? $" ({System.IO.Path.GetDirectoryName(project)?.Replace('\\', '/')}/{collision.Source})" : "")}: {site.Value ?? "(null)"}")));
        }

        foreach (var route in collisions.Routes.Where(route => !route.SharedHandler))
        {
            lines.Add($"route {route.Route}: " + string.Join(" | ", route.Sites.Select(site =>
                $"{StatementOf(site.Service, (statement, runtime) => statement.Endpoints?.Any(index => runtime.Endpoints![index].Route == site.Route) == true)}: {string.Join(",", site.Methods ?? ["*"])} {site.Handler}")));
        }

        return lines;
    }

    public static async Task WriteAsync(ConvertReport report, TextWriter writer, string? json)
    {
        await writer.WriteLineAsync(report.Failures.Count > 0
            ? $"Not converted: {report.Solution} (nothing written)."
            : $"Converted {report.Solution}{(report.Written ? string.Empty : " (nothing written)")}.");
        foreach (var service in report.Services)
        {
            await writer.WriteLineAsync();
            await writer.WriteLineAsync($"{service.Service ?? service.Project}: {service.Outcome}{(service.Reason is null ? string.Empty : $" — {service.Reason}")}; convert moved {service.Moved}{(service.StartupWork > 0 ? $"; startup work {service.StartupWork}" : string.Empty)}");

            // Each of the service's lists under its own prefix, in this order.
            (string Prefix, IEnumerable<string> Lines)[] lists =
            [
                ("  edited ", service.EditedFiles),
                ("  no statement facts: ", service.FactsNote is { } note ? [note] : []),
                ("  by the inventory: ", service.DecidedByFacts),
                ("  divided ", service.Divided),
                ("  assembly identity ", service.AssemblyIdentity),
                ("  health check ", service.HealthCheckNames),
                ("  stays ", service.Remaining.Select(remaining => $"{remaining.Place}: {Shorten(remaining.Statement)} — {remaining.Reason}{(remaining.Added is null ? "" : $" [added: {remaining.Added}]")}")),
                ("  differs ", service.Differences),
            ];
            Write(writer, lists);
        }

        Write(writer,
        [
            ("MOD0016 ", report.EntityConfigurations),
            ("MOD0016 edited ", report.EntityConfigurationFiles),
            ("collides ", report.Collisions),
            ("made ", report.Settled),
            ("differs in one host ", report.Behaviour),
        ]);

        // Before join: each edit the markers ask for, in full, with every place it is to be made at.
        if (report.Markers.Count > 0)
        {
            await writer.WriteLineAsync();
            await writer.WriteLineAsync($"Before join, {report.Markers.Count} edit(s), each a MODULE-JOIN comment in the code: make it, delete the comment, run convert again.");
            foreach (var marker in report.Markers)
            {
                await writer.WriteLineAsync($"- {marker.OneLine}");
                foreach (var line in marker.Text.Split('\n').Skip(1))
                {
                    await writer.WriteLineAsync($"    {line}");
                }
            }
        }

        Write(writer, [("note: ", report.Notes)]);
        if (report.Failures.Count > 0)
        {
            await writer.WriteLineAsync("Not written, because:");
            foreach (var failure in report.Failures)
            {
                await writer.WriteLineAsync($"- {failure}");
            }
        }

        if (report.Built is true)
        {
            await writer.WriteLineAsync("The changed projects compile.");
        }

        if (report.Same is { } same)
        {
            await writer.WriteLineAsync(same ? "Every host composes what it did before, but for the startup work that moved." : "Some hosts compose something else: see 'differs'.");
        }

        if (json is not null)
        {
            await File.WriteAllTextAsync(json, JsonSerializer.Serialize(report, JsonFormat.Options));
        }
    }

    private static void Write(TextWriter writer, IEnumerable<(string Prefix, IEnumerable<string> Lines)> lists)
    {
        foreach (var (prefix, lines) in lists)
        {
            foreach (var line in lines)
            {
                writer.WriteLine(prefix + line);
            }
        }
    }

    private static string Shorten(string statement) => statement.Length <= 110 ? statement : statement[..107] + "...";
}
