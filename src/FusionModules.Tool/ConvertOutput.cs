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
        var solution = Collisions.SolutionAssemblies(inventory);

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
            // simple-store D7: MassTransit's IAgentRegistration, each program's — "to reconcile", though the
            // package registers its own in each module and the startup check lets it be (rule 11).
            // Not by the first word of the name alone: Pitstop.Infrastructure.Messaging is a package to the services, and Pitstop.VehicleManagementAPI is one of them.
            var packages = !collision.ByModules && collision.ServiceAssembly is { Length: > 0 } declaring && !solution.Contains(declaring) &&
                           collision.Sites.All(site => site.Implementations.All(implementation => ImplementationAssembly(implementation) is { } assembly && !solution.Contains(assembly) &&
                                                                                                   assembly.Split('.')[0] == declaring.Split('.')[0]));
            // As join says it (round 6, 3.2): convert's "to reconcile" for Carter.ICarterModule, join's "no collision".
            var why = !collision.ByModules && Joiner.OncePerHostTypes.TryGetValue(serviceType, out var registrar) && ProgramParts.OncePerHost.Contains(registrar)
                ? $" (programs: registered by {registrar}(), which join makes once in the host's program for every module — one sequence of every module's, no collision)"
                : collision.ByModules ? " (modules: fails startup in one host)"
                : packages ? $" (programs: the package's — {collision.ServiceAssembly!.Split('.')[0]} registers its own in each module of one host, and the startup check lets it be: rule 11, nothing to do)"
                : " (programs: to reconcile — each program registers it, and one host runs one program)";
            lines.Add($"service {collision.ServiceType}{why}: " + string.Join(" | ", collision.Sites.Select(site =>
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

    /// <summary>
    /// A path as the output shows it: from the current folder, as every other path of the output — the
    /// solution's was absolute in Opening, Converted and Not joined (run-aspnetcore 7, ms-sample 6, round 5,
    /// 3.3). A path outside the current folder stays as it is.
    /// </summary>
    internal static string FromHere(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return path ?? string.Empty;
        }

        var relative = Path.GetRelativePath(Environment.CurrentDirectory, Path.GetFullPath(path));
        return relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative) ? path : relative.Replace('\\', '/');
    }

    private static string Headline(ConvertReport report) => report.Failures.Count > 0
        ? $"Not converted: {FromHere(report.Solution)} (nothing written)."
        : Converter.NothingTaken(report)
        ? $"Nothing to convert in {FromHere(report.Solution)}: {(report.Services.Count == 1 ? "its one service cannot be a module" : $"none of its {report.Services.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)} services can be a module")} (nothing written)."
        : $"Converted {FromHere(report.Solution)}{(report.Written ? string.Empty : " (nothing written)")}.";

    /// <summary>What came of the run, what is left to the user, what was verified: what the console shows without --details.</summary>
    public static async Task WriteBriefAsync(ConvertReport report, TextWriter writer)
    {
        await writer.WriteLineAsync(Headline(report));
        var converted = report.Services.Where(service => service.Outcome == "converted").Select(service => service.Name).ToList();
        if (converted.Count > 0)
        {
            await writer.WriteLineAsync($"  {ReportText.Count(converted.Count, "module")}: {string.Join(", ", converted)}");
        }

        if (report.Changed.Count > 0)
        {
            await writer.WriteLineAsync($"  {ReportText.Count(report.Changed.Count, "file")} {(report.Written ? "written: git diff shows them" : "to write")}");
        }

        foreach (var service in report.Services.Where(service => service.Outcome != "converted"))
        {
            await writer.WriteLineAsync($"  {ReportText.Cut($"{service.Name}: {service.Outcome}{(service.Reason is null ? string.Empty : $" — {service.Reason}")}")}");
        }

        await ReportText.ListAsync(writer, "Not written, because:", report.Failures, whole: true);
        await ReportText.ListAsync(writer, "What the changed services compose otherwise:", report.Services.SelectMany(service => service.Differences.Select(difference => $"{service.Name}: {difference}")));
        await ReportText.ListAsync(writer, $"Left to you before join, {ReportText.Count(report.Markers.Count, "edit")}. A MODULE-JOIN comment at each place {(report.Written || report.Changed.Count == 0 ? "says" : "would say")} what to do: do it, delete the comment, run convert again.",
            report.Markers.Select(marker => marker.OneLine));
        await ReportText.ListAsync(writer, "dotnet build stops here, though all of it compiles. Fix each; a rule of your own analyzers can be turned off for the file in .editorconfig:", report.RuleErrors);
        await ReportText.ListAsync(writer, "convert settled for one host:", report.Settled);
        await ReportText.ListAsync(writer, "Will differ in one host:", report.Behaviour);
        await ReportText.ListAsync(writer, "Worth knowing:", report.Notes);
        if (report.Verification is { } verification)
        {
            await Verification.WriteBriefAsync(writer, verification);
        }

        await NextAsync(report, writer);
    }

    private static async Task NextAsync(ConvertReport report, TextWriter writer)
    {
        if (report.Written && report.Failures.Count == 0 && report.Markers.Count == 0 && report.RuleErrors.Count == 0 && report.Services.Count > 1)
        {
            await writer.WriteLineAsync($"Next: dotnet modules join {FromHere(report.Solution)} --host <new folder> composes the modules in one host, made there; dotnet modules baseline create {FromHere(report.Solution)} --level modules records what they use of each other, for dotnet modules check in CI");
        }
    }

    /// <summary>The report whole: every statement, every collision, each marker's text.</summary>
    public static async Task WriteAsync(ConvertReport report, TextWriter writer)
    {
        await writer.WriteLineAsync(Headline(report));
        foreach (var service in report.Services)
        {
            await writer.WriteLineAsync();
            await writer.WriteLineAsync($"{service.Name}: {service.Outcome}{(service.Reason is null ? string.Empty : $" — {service.Reason}")}; convert moved {service.Moved}{(service.StartupWork > 0 ? $"; startup work {service.StartupWork}" : string.Empty)}");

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
            foreach (var error in report.RuleErrors)
            {
                await writer.WriteLineAsync($"dotnet build stops at: {error}");
            }
        }

        if (report.Same is { } same)
        {
            await writer.WriteLineAsync(same ? "Every host composes what it did before, but for the startup work that moved." : "Some hosts compose something else: see 'differs'.");
        }

        if (report.Verification is { } verification)
        {
            await Verification.WriteAsync(writer, verification);
        }

        await NextAsync(report, writer);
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

    /// <summary>The assembly of a site's implementation, as <see cref="Names.Implementation"/> writes it: "Type (Assembly)", its values after.</summary>
    private static string? ImplementationAssembly(string implementation) =>
        ImplementationAssemblyPattern().Match(implementation) is { Success: true } match ? match.Groups["assembly"].Value : null;

    [GeneratedRegex(@"\((?<assembly>[^()\s]+)\)(\s*\[.*\])?$")]
    private static partial Regex ImplementationAssemblyPattern();
}
