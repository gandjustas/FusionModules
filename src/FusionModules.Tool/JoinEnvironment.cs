using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FusionModules.Tool;

/// <summary>
/// Part of <see cref="Joiner"/>: step 7, what the solution needs to build and run once its services are
/// modules of one host — its tests start the host with their module, its AppHost runs the host —; and
/// what it only names: compose, Dockerfiles, Kubernetes, gateways' addresses that point at a service
/// that is a module now. Those are lines of the output, not edits, and do not change the exit code.
/// </summary>
internal sealed partial class Joiner
{
    /// <summary>The solution's tests and AppHost made the host's; false, with the places, where a test's fixture is the owner's edit.</summary>
    internal bool Surroundings(string hostPath, IReadOnlyList<(HostInfo Host, ProjectInfo Project)> modules, InventoryDocument after)
    {
        var held = Tests(hostPath, modules, after);
        held &= AppHost(hostPath, modules, after);
        ModulesAtTheHost(hostPath, modules);
        PointsAtServices(hostPath, modules);
        return held;
    }

    /// <summary>
    /// A test project of a module's: WebApplicationFactory&lt;Program&gt; → ModularWebApplicationFactory&lt;host::Program&gt;
    /// with the module's name, the host referenced under the alias "host", and FusionModules.Testing as
    /// the solution references FusionModules.
    /// </summary>
    private bool Tests(string hostPath, IReadOnlyList<(HostInfo Host, ProjectInfo Project)> modules, InventoryDocument after)
    {
        var held = true;
        var hostName = Path.GetFileNameWithoutExtension(hostPath);
        List<(string Key, string Value)>? settings = null;
        foreach (var test in after.Projects.Where(project => project.IsTestProject && !Unbuilt(project.Path)))
        {
            var testPath = Path.GetFullPath(Path.Combine(root, test.Path));
            var testDirectory = Path.GetDirectoryName(testPath)!;
            // The inventory names a project's references from the solution's folder; a project file, from its own.
            var referenced = modules.Where(module => test.ProjectReferences.Concat(test.TransitiveProjectReferences).Any(reference =>
                string.Equals(Path.GetFullPath(Path.Combine(root, reference)), Path.GetFullPath(Path.Combine(root, module.Project.Path)), StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Path.GetFullPath(Path.Combine(testDirectory, reference)), Path.GetFullPath(Path.Combine(root, module.Project.Path)), StringComparison.OrdinalIgnoreCase))).ToList();
            if (referenced.Count == 0)
            {
                continue;
            }

            var files = SourceTree.Files(testDirectory, "*.cs").ToList();
            var hasFixture = files.Any(file => TestFixtureEdit.Find(CSharpSyntaxTree.ParseText(Files.ReadAllText(file)).GetRoot()).Fixtures.Count > 0);
            var assemblies = string.Join("\", \"", referenced.Select(module => module.Project.AssemblyName ?? module.Project.Name));
            var changed = false;
            foreach (var file in files)
            {
                var text = Files.ReadAllText(file);
                // The host's own code reads what its deployment gives it — eShop's WebApp, IdentityUrl and CallBackUrl from
                // the AppHost —, and the module's tests start the host now: 51 of 51 functional tests failed for want of them
                // (the redo, 0.12).
                settings ??= HostSettings(hostName, after);
                var edit = TestFixtureEdit.Edit(text, assemblies, hostName, settings, hasFixture);
                if (edit.Refused is { } why)
                {
                    var line = Array.FindIndex(Files.ReadAllLines(file), candidate => candidate.Contains("WebApplicationFactory<Program>", StringComparison.Ordinal)) + 1;
                    Problem("tests", Relative(file), $"the tests start a service that is a module of {hostName} now: {why}", "test-fixture", line,
                        // eShopOnWeb: "make the tests start the host" was no advice, the host is not there until join writes it.
                        doing: hasFixture
                            ? $"Give this class a constructor that passes its base nothing: join makes the class start {hostName} with the module; then run join again."
                            : $"Add a class of the tests' own, public class {referenced[0].Project.Name.Split('.')[^1]}Factory : WebApplicationFactory<Program>;, and use it here in place of WebApplicationFactory<Program>: join makes the class start {hostName} with the module; then run join again.");
                    held = false;
                }
                else if (edit.Text is { } edited && edited != text)
                {
                    Files.Write(file, edited);
                    changed = true;
                }
            }

            if (!changed)
            {
                continue;
            }

            var project = ProjectFile.Load(testPath);
            project.AddItem("ProjectReference", Path.GetRelativePath(testDirectory, hostPath).Replace('\\', '/'), ("Aliases", TestFixtureEdit.Alias));
            TestingReference(project, testDirectory, modules);
            project.Save();
            report.Steps.Add($"{Relative(testPath)}: its tests start {hostName} with {assemblies.Replace("\"", string.Empty, StringComparison.Ordinal)} (ModularWebApplicationFactory<host::Program>)");
        }

        return held;
    }

    /// <summary>
    /// What the AppHost gives the host's resource by WithEnvironment, as settings for a test that starts the host: a
    /// string as it is, an endpoint as http://localhost (a test has no other address); a key of anything else is a line.
    /// The host's resource is the one its project or its name makes; its chain's calls and the calls on its variable.
    /// </summary>
    private List<(string Key, string Value)> HostSettings(string hostName, InventoryDocument after)
    {
        var settings = new List<(string Key, string Value)>();
        var resource = AppHostEdit.ResourceName(hostName);
        var hostType = $"Projects.{ProjectType(hostName)}";
        foreach (var appHost in after.Projects.Where(project => project.Kind == "aspire-host" && !Unbuilt(project.Path)))
        {
            foreach (var file in SourceTree.Files(Path.GetDirectoryName(Path.GetFullPath(Path.Combine(root, appHost.Path)))!, "*.cs"))
            {
                var text = Files.ReadAllText(file);
                if (!text.Contains("DistributedApplication.CreateBuilder", StringComparison.Ordinal))
                {
                    continue;
                }

                var unit = CSharpSyntaxTree.ParseText(text).GetCompilationUnitRoot();
                var locals = unit.DescendantNodes().OfType<VariableDeclaratorSyntax>().Where(variable => variable.Initializer is not null)
                    .GroupBy(variable => variable.Identifier.ValueText, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First().Initializer!.Value, StringComparer.Ordinal);
                bool Creates(InvocationExpressionSyntax call) => call.Expression is MemberAccessExpressionSyntax { Name: var name } && name.Identifier.ValueText.StartsWith("Add", StringComparison.Ordinal) &&
                    ((name is GenericNameSyntax { TypeArgumentList.Arguments: [var type] } && type.ToString() == hostType) ||
                     (call.ArgumentList.Arguments.FirstOrDefault()?.Expression is LiteralExpressionSyntax literal && string.Equals(literal.Token.ValueText, resource, StringComparison.OrdinalIgnoreCase)));
                var hostVariable = locals.FirstOrDefault(pair => pair.Value.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>().Any(Creates)).Key;
                static string? RootOf(ExpressionSyntax expression) => expression switch
                {
                    IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
                    MemberAccessExpressionSyntax access => RootOf(access.Expression),
                    InvocationExpressionSyntax invocation => RootOf(invocation.Expression),
                    _ => null,
                };

                bool Endpoint(ExpressionSyntax value) => value.ToString().Contains("GetEndpoint", StringComparison.Ordinal) ||
                    (value is IdentifierNameSyntax named && locals.TryGetValue(named.Identifier.ValueText, out var initial) && initial.ToString().Contains("GetEndpoint", StringComparison.Ordinal));

                // In the order they stand: a chain's last call is its outermost node.
                foreach (var call in unit.DescendantNodes().OfType<InvocationExpressionSyntax>().OrderBy(call => call.ArgumentList.SpanStart))
                {
                    if (call.Expression is not MemberAccessExpressionSyntax { Name.Identifier.ValueText: "WithEnvironment", Expression: var receiver } ||
                        call.ArgumentList.Arguments is not [{ Expression: LiteralExpressionSyntax { Token.ValueText: var variable } }, { Expression: var value }] ||
                        !(receiver.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>().Any(Creates) || (hostVariable is not null && RootOf(receiver) == hostVariable)) ||
                        variable.StartsWith("ASPNETCORE_", StringComparison.Ordinal) || variable.StartsWith("DOTNET_", StringComparison.Ordinal) || variable.StartsWith("services__", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    var key = variable.Replace("__", ":", StringComparison.Ordinal);
                    if (settings.Any(setting => string.Equals(setting.Key, key, StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }

                    if (value is LiteralExpressionSyntax { Token.Value: string given })
                    {
                        settings.Add((key, given));
                    }
                    else if (Endpoint(value))
                    {
                        settings.Add((key, "http://localhost"));
                    }
                    else
                    {
                        report.Notes.Add($"{Relative(file)}:{call.Line().ToString(CultureInfo.InvariantCulture)}: the AppHost gives {hostName} {key} as {value}, which a test that starts {hostName} has no value of; its fixtures do not set it");
                    }
                }
            }
        }

        return settings;
    }

    /// <summary>FusionModules.Testing as the modules reference FusionModules: the package at its version, the project beside it, the assembly beside it.</summary>
    private void TestingReference(ProjectFile project, string testDirectory, IReadOnlyList<(HostInfo Host, ProjectInfo Project)> modules)
    {
        // The library's, first of what the modules reference: its analyzers' may be beside it.
        var element = FusionModulesReference(testDirectory, [.. modules]).References.Find(IsLibrary)!;
        switch (element.Name.LocalName)
        {
            case "PackageReference":
                project.AddItem("PackageReference", "FusionModules.Testing", [.. element.Attributes().Where(attribute => attribute.Name.LocalName == "Version").Select(attribute => ("Version", attribute.Value))]);
                if (element.Attribute("Version") is null)
                {
                    CentralTestingVersion(testDirectory, modules);
                }

                break;
            case "ProjectReference":
                var library = (string)element.Attribute("Include")!;
                var testing = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(library)!)!, "FusionModules.Testing", "FusionModules.Testing.csproj").Replace('\\', '/');
                project.AddItem("ProjectReference", testing);
                break;
            case "Reference":
                var hint = (string?)element.Attribute("HintPath") ?? element.Elements().FirstOrDefault(child => child.Name.LocalName == "HintPath")?.Value;
                if (hint is not null)
                {
                    project.AddItem("Reference", "FusionModules.Testing", ("HintPath", Path.Combine(Path.GetDirectoryName(hint)!, "FusionModules.Testing.dll").Replace('\\', '/')));
                }

                break;
        }
    }

    /// <summary>
    /// Under central package management, FusionModules.Testing's version beside FusionModules' in the
    /// Directory.Packages.props that governs the tests (eShop: NU1010 without it); the modules' version, where the tests have central versions of their own.
    /// </summary>
    private void CentralTestingVersion(string testDirectory, IReadOnlyList<(HostInfo Host, ProjectInfo Project)> modules)
    {
        var central = CentralPackages.For(testDirectory, root);
        if (central.File is not { } props || central.Versions.ContainsKey("FusionModules.Testing") ||
            (central.WrittenVersions.GetValueOrDefault("FusionModules") ?? modules.Select(module => CentralPackages.VersionOf(Path.Combine(root, module.Project.Path), "FusionModules")).FirstOrDefault(asked => asked is not null)) is not { } version)
        {
            return;
        }

        var file = ProjectFile.Load(props);
        file.AddItem("PackageVersion", "FusionModules.Testing", ("Version", version));
        file.Save();
        report.Steps.Add($"{Relative(props)}: FusionModules.Testing {version}, as FusionModules, for the tests");
    }

    /// <summary>The AppHost runs the host: the joined services' resources one resource of the host's, with what they had.</summary>
    private bool AppHost(string hostPath, IReadOnlyList<(HostInfo Host, ProjectInfo Project)> modules, InventoryDocument after)
    {
        var held = true;
        var hostName = Path.GetFileNameWithoutExtension(hostPath);
        foreach (var appHost in after.Projects.Where(project => project.Kind == "aspire-host" && !Unbuilt(project.Path)))
        {
            var appHostPath = Path.GetFullPath(Path.Combine(root, appHost.Path));
            var directory = Path.GetDirectoryName(appHostPath)!;
            // The AppHost's sources as they are before join edits them: read once.
            var sources = SourceTree.Files(directory, "*.cs").Select(candidate => (File: candidate, Text: Files.ReadAllText(candidate))).ToList();
            if (sources.FirstOrDefault(source => source.Text.Contains("DistributedApplication.CreateBuilder", StringComparison.Ordinal)) is not { File: { } file, Text: var text })
            {
                continue;
            }

            var joined = modules.Select(module => new AppHostEdit.Joined(module.Host.Service, ProjectType(module.Project.Name))).ToList();
            var hostType = ProjectType(hostName);
            var resource = AppHostEdit.ResourceName(hostName);

            // The host's resource made where the first service's is, when the AppHost has none yet.
            var withHost = AppHostEdit.AppHostResource(hostType, resource).IsMatch(text) ? text : AppHostEdit.AddHost(text, joined, hostType, resource)?.Text ?? text;
            // The endpoints the AppHost's code names itself — arcade's WithHttpEndpoint(name: "grpc") beside the http one (round 7, 1.5).
            var declaredEndpoints = AppHostEdit.DeclaredEndpoints(string.Concat(sources.Select(source => source.Text)));
            var edit = AppHostEdit.Edit(withHost, joined, hostType, resource, [.. modules.Select(module => module.Project.AssemblyName ?? module.Project.Name)], GrpcEndpointOf, declaredEndpoints);
            if (edit.Refused is { } why)
            {
                // At the resource the refusal names — arcade's "arcade-level-generator-mock's resource …" stood at line 72,
                // auth's resource; the mock's was at 110 (round 6, 1.2) —, else at the first joined resource.
                // Two modules' resources given one call of other arguments: a problem at each (round 6, question 1).
                var lines = Files.ReadAllLines(file);
                var places = Regex.Matches(why, @"(?<service>[^\s']+)'s resource").Select(named => Array.FindIndex(lines, candidate => candidate.Contains($"\"{named.Groups["service"].Value}\"", StringComparison.Ordinal)))
                    .Where(at => at >= 0).Select(at => at + 1).Distinct().ToList();
                if (places.Count == 0)
                {
                    places.Add(Array.FindIndex(lines, candidate => joined.Any(service => AppHostEdit.AppHostResource(service.ProjectType, service.Service).IsMatch(candidate))) + 1);
                }

                foreach (var line in places)
                {
                    Problem("apphost", Relative(file), $"the AppHost runs services that are modules of {hostName} now: {why}", "apphost", line,
                        doing: $"Make the AppHost run {hostName} once, with the modules, in place of the services' resources; then run join again.");
                }
                held = false;
                continue;
            }

            // A module's resource the edit did not make the host's — arcade's admin, promo, l18n and dice, each a
            // Service<TProject>/Game<TProject> of the AppHost's own helpers —: a resource of a library now, its
            // references, endpoints and databases the host's resource has not. A problem at each, at its line as the
            // file is — nothing is written (round 5, 1.8).
            var afterEdit = edit.Text ?? withHost;
            var left = modules.Select(module => (module, Type: ProjectType(module.Project.Name)))
                .Select(item => (item.module, item.Type, Places: sources
                    .Select(source => (source.File, Lines: source.Text.Split('\n')))
                    .SelectMany(source => source.Lines.Select((candidate, index) => (source.File, Line: index + 1, Text: candidate)))
                    .Where(place => Regex.IsMatch(place.Text, $@"\b{Regex.Escape(item.Type)}\b") && !place.Text.TrimStart().StartsWith("//", StringComparison.Ordinal)).ToList()))
                .Where(item => item.Places.Count > 0 && Regex.IsMatch(afterEdit, $@"\b{Regex.Escape(item.Type)}\b")).ToList();
            foreach (var (module, type, places) in left)
            {
                var place = places[0];
                Problem("apphost", Relative(place.File), $"the AppHost runs {type} still — {module.Project.Name} is a library of {hostName} now, its module runs in the host: the resource runs a library, and what it had (references, endpoints, health checks, environment) the host's resource ({resource}) has not", "apphost", place.Line,
                    // Not "give the host's resource what it had": the host's resource is not there before join writes, and arcade's
                    // moved waits made a cycle; what worked was the helper written out as one AddProject chain (round 6, 1.2).
                    doing: $"Make the resource of {type} one chain on the AppHost's builder{(places.Count > 1 ? $" (also at {string.Join(", ", places.Skip(1).Select(other => $"{Relative(other.File)}:{other.Line.ToString(System.Globalization.CultureInfo.InvariantCulture)}"))})" : string.Empty)}, so that join gives what it had to {resource}; then run join again.");
                held = false;
            }

            if (left.Count > 0)
            {
                continue;
            }

            EndpointNames(file, afterEdit, hostType, hostPath);

            if (edit.Text is { } edited && edited != text)
            {
                Files.Write(file, edited);
                var project = ProjectFile.Load(appHostPath);
                var code = string.Concat(SourceTree.Files(directory, "*.cs").Select(Files.ReadAllText));

                // The host's project referenced where the AppHost names its type (AddProject<Projects.Host>):
                // eShop's names its projects by path (AddDotnetProject("webapp", "../WebApp")), and a
                // reference brought WebApp's Extensions into the AppHost's compilation — CS0117.
                if (Regex.IsMatch(code, $@"\b{Regex.Escape(hostType)}\b"))
                {
                    project.AddItem("ProjectReference", Path.GetRelativePath(directory, hostPath).Replace('\\', '/'));
                }

                // A module's project the AppHost no longer runs is a library now: its reference goes
                // (simple-store's seven ASPIRE004 warnings).
                var dropped = modules.Where(module => !Regex.IsMatch(code, $@"\b{Regex.Escape(ProjectType(module.Project.Name))}\b") &&
                                                      project.RemoveProjectReference(Path.Combine(root, module.Project.Path)))
                    .Select(module => module.Project.Name).ToList();
                project.Save();
                (edit.Steps.Any(step => step.StartsWith("not ", StringComparison.Ordinal)) ? report.Notes : report.Steps).Add($"{Relative(file)}: the AppHost runs {hostName} with the modules; {string.Join("; ", edit.Steps)}" +
                    (dropped.Count > 0 ? $"; its references to {string.Join(", ", dropped)} removed — libraries now, which it no longer runs" : string.Empty));
            }
        }

        return held;
    }

    /// <summary>The type Aspire generates for a project in the AppHost: <c>Projects.</c> and its name, made an identifier.</summary>
    private static string ProjectType(string projectName) => $"Projects.{Regex.Replace(projectName, "[^A-Za-z0-9_]", "_")}";

    /// <summary>
    /// The AppHost asks the host's resource for an endpoint by a name its Kestrel:Endpoints has none of — eShop's
    /// GetEndpoint("http")/GetEndpoint(launchProfileName), the host's entries Http and Grpc: with Kestrel:Endpoints Aspire
    /// makes the resource's endpoints of those entries, by their names, and the launch profile's no longer apply (round 6,
    /// 2.12). A line at each call.
    /// </summary>
    private void EndpointNames(string appHostFile, string text, string hostType, string hostPath)
    {
        var settings = Path.Combine(Path.GetDirectoryName(hostPath)!, "appsettings.json");
        if (!Files.Exists(settings) || Read(settings) is not { } json ||
            json.FirstOrDefault(pair => pair.Key.Equals("Kestrel", StringComparison.OrdinalIgnoreCase)).Value is not System.Text.Json.Nodes.JsonObject kestrel ||
            kestrel.FirstOrDefault(pair => pair.Key.Equals("Endpoints", StringComparison.OrdinalIgnoreCase)).Value is not System.Text.Json.Nodes.JsonObject endpoints || endpoints.Count == 0)
        {
            return;
        }

        var names = endpoints.Select(pair => pair.Key).ToList();
        var variables = Regex.Matches(text, $@"\bvar\s+(?<variable>\w+)\s*=\s*\w+\s*\.\s*AddProject<{Regex.Escape(hostType)}>").Select(match => match.Groups["variable"].Value).ToHashSet(StringComparer.Ordinal);
        var lines = text.Split('\n');
        for (var index = 0; index < lines.Length; index++)
        {
            foreach (Match call in Regex.Matches(lines[index], @"\b(?<variable>\w+)\.GetEndpoint\(\s*(?<name>[^)]+?)\s*\)"))
            {
                if (!variables.Contains(call.Groups["variable"].Value))
                {
                    continue;
                }

                // An endpoint read only where it exists — join's own services__<name>__https__0, under the https launch
                // profile — is no wrong name.
                if (Regex.IsMatch(lines[index][(call.Index + call.Length)..], @"^\s*is\s*\{\s*Exists\s*:\s*true\s*\}"))
                {
                    continue;
                }

                var name = call.Groups["name"].Value;

                // A constant's value, where the AppHost's code declares it: arcade's ArcadeResourceExtensions.RestEndpoint is "http",
                // an entry of the host's, and the line said "a name of a variable may be none of them" (round 7, 2.1).
                var literal = name.StartsWith('"') ? name.Trim('"') : ConstantValue(appHostFile, name.Split('.')[^1]);
                if (literal is not null && names.Contains(literal, StringComparer.OrdinalIgnoreCase))
                {
                    continue;
                }

                report.Notes.Add($"{Relative(appHostFile)}:{(index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)}: GetEndpoint({name}) of the host's resource — with Kestrel:Endpoints in {Relative(settings)} its endpoints are those entries, {string.Join(", ", names)}, the launch profile's no longer apply: {(literal is null ? "a name of a variable may be none of them" : $"it has no \"{literal}\"")}; name one of them");
            }
        }
    }

    /// <summary>The value of a string constant of that name the code a file's project reaches declares, where one value is declared; else null.</summary>
    private string? ConstantValue(string file, string name)
    {
        var values = ReachOf(Relative(file) + ":1").SelectMany(directory => SourceTree.Files(directory, "*.cs")).Distinct(StringComparer.OrdinalIgnoreCase).Where(Files.Exists)
            .SelectMany(source => Regex.Matches(Files.ReadAllText(source), $@"\bconst\s+string\s+{Regex.Escape(name)}\s*=\s*""(?<value>[^""]*)""").Select(match => match.Groups["value"].Value))
            .Distinct(StringComparer.Ordinal).ToList();
        return values.Count == 1 ? values[0] : null;
    }

    /// <summary>The ports a project's launch profiles listen on: their applicationUrl's.</summary>
    private static List<string> LaunchPorts(string file)
    {
        if (!Files.Exists(file))
        {
            return [];
        }

        return [.. Regex.Matches(Files.ReadAllText(file), @"""applicationUrl""\s*:\s*""([^""]*)""").SelectMany(match => match.Groups[1].Value.Split(';'))
            .Select(url => Regex.Match(url, @":(\d{2,5})\b/?$")).Where(port => port.Success).Select(port => port.Groups[1].Value).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>
    /// What names a service that is a module now: its name (compose, Kubernetes), its project, and the
    /// ports of its launch profiles — MultiShop's ocelot.json and WebUI's settings name the services by
    /// localhost:7070, "Port": 7070.
    /// </summary>
    private List<(string Service, Regex Pattern)> AddressPatterns(IReadOnlyList<(HostInfo Host, ProjectInfo Project)> modules) =>
    [
        .. modules.Select(module =>
        {
            var ports = LaunchPorts(Path.Combine(root, Path.GetDirectoryName(module.Project.Path) ?? "", "Properties", "launchSettings.json"));
            var byPort = ports.Count == 0 ? string.Empty : $@"|\b(localhost|127\.0\.0\.1|\[::1\]):({string.Join("|", ports)})\b|""Port""\s*:\s*({string.Join("|", ports)})\b";
            return (module.Host.Service, Pattern: new Regex(
                $@"(?i)((https?|https\+http|http\+https)://{Regex.Escape(module.Host.Service)}\b|^\s{{2}}{Regex.Escape(module.Host.Service)}:\s*$|\b{Regex.Escape(module.Project.Name)}\.(csproj|dll)\b{byPort})"));
        }),
    ];

    /// <summary>
    /// Compose files, Dockerfiles, Kubernetes manifests, gateways' and settings' addresses that point at
    /// a service that is a module now: lines of the output. join does not edit them.
    /// </summary>
    /// <summary>
    /// Notes at a line of the host's program, by what follows their place, with the line they quote: written before the fix loop
    /// takes out the usings the host does not use — eShop's forwarder was "Program.cs:143" of a program of 51 lines —, placed once
    /// it is written. Not by their index: a note taken out in between moved it, and the place stayed as it was.
    /// </summary>
    private readonly List<(string Tail, string Quote)> hostProgramNotes = [];

    /// <summary>
    /// The notes at a line of the host's program, at the line their quote is on in it as it is read now: join's result, or,
    /// where nothing is written, the program on the disk.
    /// </summary>
    internal void PlaceHostProgramNotes(string hostProgramPath)
    {
        if (hostProgramNotes.Count == 0 || !Files.Exists(hostProgramPath))
        {
            return;
        }

        var lines = Files.ReadAllLines(hostProgramPath);
        var prefix = Relative(hostProgramPath) + ":";
        foreach (var (tail, quote) in hostProgramNotes)
        {
            var index = report.Notes.FindIndex(note => note.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && note.EndsWith(tail, StringComparison.Ordinal));
            var line = Array.FindIndex(lines, candidate => candidate.Trim() == quote) + 1;
            if (index >= 0 && line > 0)
            {
                report.Notes[index] = prefix + line.ToString(System.Globalization.CultureInfo.InvariantCulture) + tail;
            }
        }
    }

    /// <summary>
    /// The host's own address where its settings and its modules' code ask for a service that is a module now: nothing
    /// answers at the old one, and the first page of the first run failed on it (eShopLite in a container, 0.23: the products'
    /// page). In the settings of a host join makes, http(s)://localhost:&lt;the service's port&gt; becomes the host's. A name
    /// that service discovery resolves — https+http://products — gets an address in the host's appsettings.Development.json,
    /// services:&lt;service&gt;:http; under an Aspire AppHost its environment variables are read before it.
    /// </summary>
    private void ModulesAtTheHost(string hostPath, IReadOnlyList<(HostInfo Host, ProjectInfo Project)> modules)
    {
        var hostDirectory = Path.GetDirectoryName(hostPath)!;
        if (HttpUrls(Path.Combine(hostDirectory, "Properties", "launchSettings.json")).FirstOrDefault()?.TrimEnd('/') is not { } hostUrl)
        {
            return;
        }

        if (hostMade)
        {
            foreach (var file in SettingsFiles(hostDirectory).ToList())
            {
                if (Read(file) is not { } json)
                {
                    continue;
                }

                foreach (var leaf in Leaves(json).ToList())
                {
                    if (leaf.Value is not { } was || leaf.Key.StartsWith("Kestrel:", StringComparison.OrdinalIgnoreCase) || leaf.Key.Contains("grpc", StringComparison.OrdinalIgnoreCase) ||
                        LocalAddress().Match(was) is not { Success: true } local ||
                        modules.FirstOrDefault(module => LaunchPorts(Path.Combine(root, Path.GetDirectoryName(module.Project.Path) ?? "", "Properties", "launchSettings.json")).Contains(local.Groups["port"].Value)).Host is not { } service)
                    {
                        continue;
                    }

                    var line = SettingsPlace(file, leaf.Key);
                    var url = hostUrl + was[(local.Groups["port"].Index + local.Groups["port"].Length)..];
                    if (PointAt(file, line, was, url))
                    {
                        report.Steps.Add($"{Relative(file)}:{line.ToString(System.Globalization.CultureInfo.InvariantCulture)}: {leaf.Key} is {url}, the host's own address — it was {was}, {service.Service}'s, which is a module of the host now");
                    }
                }
            }
        }

        var code = SourceTree.Files(root, "*.cs").Select(file => (File: Path.GetFullPath(file), Text: Files.ReadAllText(file))).ToList();
        if (!code.Any(file => file.Text.Contains("AddServiceDiscovery", StringComparison.Ordinal)))
        {
            return;
        }

        var folders = modules.Select(module => Path.GetDirectoryName(Path.Combine(root, module.Project.Path))!).Append(hostDirectory)
            .Select(folder => Path.GetFullPath(folder) + Path.DirectorySeparatorChar).ToList();
        var asking = code.Where(file => folders.Any(folder => file.File.StartsWith(folder, StringComparison.OrdinalIgnoreCase))).Select(file => file.Text)
            .Concat(SettingsFiles(hostDirectory).Select(Files.ReadAllText)).ToList();
        var asked = modules.Select(module => module.Host.Service).Distinct(StringComparer.Ordinal)
            .Where(service => asking.Any(text => Regex.IsMatch(text, $@"(?i)""(http|https\+http|http\+https)://{Regex.Escape(service)}(?=[""/])"))).ToList();
        var settings = Path.Combine(hostDirectory, "appsettings.Development.json");
        var development = Files.Exists(settings) ? Read(settings) : [];
        var known = SettingsFiles(hostDirectory).Select(Read).OfType<System.Text.Json.Nodes.JsonObject>().SelectMany(Leaves).Select(leaf => leaf.Key).ToList();
        asked.RemoveAll(service => known.Any(key => key.StartsWith($"services:{service}:", StringComparison.OrdinalIgnoreCase)));
        if (development is null || asked.Count == 0)
        {
            return;
        }

        var section = development.FirstOrDefault(pair => pair.Key.Equals("services", StringComparison.OrdinalIgnoreCase)).Value as System.Text.Json.Nodes.JsonObject;
        if (section is null)
        {
            development["services"] = section = [];
        }

        foreach (var service in asked)
        {
            section[service] = new System.Text.Json.Nodes.JsonObject { ["http"] = new System.Text.Json.Nodes.JsonArray(AddressOf(service, hostDirectory) ?? hostUrl) };
        }

        Json.Write(settings, development);
        report.Steps.Add($"{Relative(settings)}: services: {string.Join(", ", asked)} at {hostUrl}, the host's own address — the modules' code asks service discovery for them by name, and they answer in the host now; an AppHost's own addresses come before it");
    }

    /// <summary>The address of the endpoint a gRPC module has of its own in the host's settings, or null.</summary>
    private string? AddressOf(string service, string hostDirectory) =>
        GrpcEndpointOf.TryGetValue(service, out var endpoint) && Path.Combine(hostDirectory, "appsettings.json") is var file && Files.Exists(file)
            ? Read(file)?["Kestrel"]?["Endpoints"]?[endpoint]?["Url"]?.ToString()
            : null;

    /// <summary>The host's folder and its modules', relative, each with its slash: an address in them is one the host itself asks.</summary>
    private void InTheHost(string hostPath, IReadOnlyList<(HostInfo Host, ProjectInfo Project)> modules) =>
        report.HostFolders = [.. modules.Select(module => Path.Combine(root, module.Project.Path)).Append(hostPath).Select(project => Relative(Path.GetDirectoryName(project)!) + "/").Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>MapForwarder(pattern, address, path): the pattern the host forwards, and the path it forwards to.</summary>
    [GeneratedRegex(@"\.MapForwarder\(\s*""(?<from>[^""]+)""\s*,\s*""[^""]+""\s*,\s*""(?<to>[^""]+)""")]
    private static partial System.Text.RegularExpressions.Regex Forwarder();

    private void PointsAtServices(string hostPath, IReadOnlyList<(HostInfo Host, ProjectInfo Project)> modules)
    {
        InTheHost(hostPath, modules);
        var hostName = Path.GetFileNameWithoutExtension(hostPath);
        var patterns = AddressPatterns(modules);
        var own = modules.Select(module => Path.GetFullPath(Path.Combine(root, Path.GetDirectoryName(module.Project.Path) ?? "", "Properties", "launchSettings.json")))
            .Append(Path.Combine(Path.GetDirectoryName(hostPath)!, "Properties", "launchSettings.json")).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var files = SourceTree.Files(root, "*").Where(file =>
        {
            var name = Path.GetFileName(file);
            return name.StartsWith("Dockerfile", StringComparison.OrdinalIgnoreCase) || name.Contains("compose", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".yml", StringComparison.OrdinalIgnoreCase) ||
                   name.Contains("compose", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) ||
                   (name.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".yml", StringComparison.OrdinalIgnoreCase)) && file.Contains("k8s", StringComparison.OrdinalIgnoreCase) ||
                   name.StartsWith("ocelot", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ||
                   name.StartsWith("appsettings", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
        });
        // ms-sample D6 (round 4, 3.4): commented-out addresses are not lines that point; a module's own
        // Dockerfile builds the service that is not run now, said by the not-built lines, not here.
        var moduleDirectories = modules.Select(module => Path.GetFullPath(Path.Combine(root, Path.GetDirectoryName(module.Project.Path) ?? "")) + Path.DirectorySeparatorChar).ToList();
        bool InModule(string file) => moduleDirectories.Any(directory => Path.GetFullPath(file).StartsWith(directory, StringComparison.OrdinalIgnoreCase));
        var hostDirectory = Path.GetFullPath(Path.GetDirectoryName(hostPath)!) + Path.DirectorySeparatorChar;

        // The addresses the host serves at — its Kestrel endpoints, at the modules' old ports —: a key of the host's files at
        // one points at the host, which serves the module there (progcoder 6, round 6, 2.11: GrpcClients:*:Url = localhost:600x).
        var served = files.Where(file => Path.GetFullPath(file).StartsWith(hostDirectory, StringComparison.OrdinalIgnoreCase) && file.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            .Select(Read).OfType<System.Text.Json.Nodes.JsonObject>()
            .SelectMany(json => Leaves(json).Where(leaf => leaf.Key.StartsWith("Kestrel:", StringComparison.OrdinalIgnoreCase) && leaf.Key.EndsWith(":Url", StringComparison.OrdinalIgnoreCase)))
            .Select(leaf => Uri.TryCreate(leaf.Value?.Replace("*", "localhost", StringComparison.Ordinal).Replace("+", "localhost", StringComparison.Ordinal), UriKind.Absolute, out var uri) ? $"{uri.Host}:{uri.Port.ToString(System.Globalization.CultureInfo.InvariantCulture)}" : null)
            .OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        // A module's own appsettings are read by nothing now: what the host has of them is in its own files.
        foreach (var file in files.Where(file => !own.Contains(file) && !((Path.GetFileName(file).StartsWith("Dockerfile", StringComparison.OrdinalIgnoreCase) || Path.GetFileName(file).StartsWith("appsettings", StringComparison.OrdinalIgnoreCase)) && InModule(file))))
        {
            var lines = Files.ReadAllLines(file);

            // The host's own Kestrel endpoints — join wrote them, or its Do did — serve the modules: they point at
            // no other service (progcoder 12, round 5, 3.4).
            var hostsEndpoints = Path.GetFullPath(file).StartsWith(hostDirectory, StringComparison.OrdinalIgnoreCase) && file.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && Read(file) is { } json
                ? Leaves(json).Where(leaf => leaf.Key.StartsWith("Kestrel:", StringComparison.OrdinalIgnoreCase)).Select(leaf => SettingsPlace(file, leaf.Key) - 1).ToHashSet()
                : [];
            for (var index = 0; index < lines.Length; index++)
            {
                if (Commented(lines[index]) || hostsEndpoints.Contains(index) ||
                    (Path.GetFullPath(file).StartsWith(hostDirectory, StringComparison.OrdinalIgnoreCase) && served.Any(address => lines[index].Contains(address, StringComparison.OrdinalIgnoreCase))))
                {
                    continue;
                }

                foreach (var (service, pattern) in patterns.Where(item => item.Pattern.IsMatch(lines[index])))
                {
                    report.Notes.Add($"{Relative(file)}:{(index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)} — points at {service}, which is a module of {hostName} now (not edited: {lines[index].Trim()})");
                }
            }
        }

        // What join has given the host's address of: nothing is left to say.
        var given = SettingsFiles(hostDirectory).Select(Read).OfType<System.Text.Json.Nodes.JsonObject>().SelectMany(Leaves).Select(leaf => leaf.Key).ToList();
        bool Resolved(string service, string line) => given.Any(key => key.StartsWith($"services:{service}:", StringComparison.OrdinalIgnoreCase)) && Regex.IsMatch(line, $@"(?i)""(http|https\+http|http\+https)://{Regex.Escape(service)}(?=[""/])");

        // C#'s addresses — MultiShop's WebUI calls https://localhost:7070/api/… in
        // 25 files (D8), eShop's host MapForwarder("/product-images/{id}", "https+http://catalog-api", …): one
        // line per file and service, at its first line, with how many more. In a module's code, the other services'.
        foreach (var file in SourceTree.Files(root, "*.cs"))
        {
            var lines = Files.ReadAllLines(file);
            var inside = moduleDirectories.FindIndex(directory => Path.GetFullPath(file).StartsWith(directory, StringComparison.OrdinalIgnoreCase));
            foreach (var (service, pattern) in patterns.Where((_, index) => index != inside))
            {
                var at = Enumerable.Range(0, lines.Length).Where(index => !Commented(lines[index]) && lines[index].Contains('"', StringComparison.Ordinal) && pattern.IsMatch(lines[index]) &&
                                                                          (Forwarder().IsMatch(lines[index]) || !Resolved(service, lines[index]))).ToList();
                if (at.Count > 0)
                {
                    var more = at.Count > 1 ? $"; {(at.Count - 1).ToString(System.Globalization.CultureInfo.InvariantCulture)} more line(s) of the file too" : string.Empty;
                    // A forwarder to a module is the host forwarding to itself: out of the process and back in, by the module's
                    // name, which is the host's endpoint now. The module's own path answers in the process (eShop's manual
                    // migration pointed the storefront's image links at /api/catalog/items/{id}/pic; 0.12's trial).
                    var forwarder = Forwarder().Match(lines[at[0]]);
                    var said = forwarder.Success
                        ? $"MapForwarder to {service}, which is a module of {hostName} now: {forwarder.Groups["from"].Value} leaves the process and comes back in to {forwarder.Groups["to"].Value}, which the module answers in the process; where the links point at {forwarder.Groups["to"].Value}, the forwarder goes"
                        : $"points at {service}, which is a module of {hostName} now";
                    var tail = $" — {said} (not edited: {lines[at[0]].Trim()}{more})";
                    report.Notes.Add($"{Relative(file)}:{(at[0] + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)}{tail}");
                    if (string.Equals(Path.GetFullPath(file), Path.GetFullPath(Path.Combine(hostDirectory, "Program.cs")), StringComparison.OrdinalIgnoreCase))
                    {
                        hostProgramNotes.Add((tail, lines[at[0]].Trim()));
                    }
                }
            }
        }

        static bool Commented(string line) => line.TrimStart() is var trimmed && (trimmed.StartsWith("//", StringComparison.Ordinal) || trimmed.StartsWith('#'));
    }
}
