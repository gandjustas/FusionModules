using System.Text.RegularExpressions;
using FusionModules.Tool.Probe;

namespace FusionModules.Tool;

/// <summary>
/// What hosts that were apart collide on once they compose one process, from what they actually
/// register and map rather than from a reading of the source. The inventory's <c>collisions</c> are
/// these over all its hosts; <c>dotnet modules topology</c> takes them over the hosts it names, which
/// is what that host would say before anyone builds it.
/// </summary>
internal static partial class Collisions
{
    internal const string FusionModulesAssembly = "FusionModules";

    public static CollisionsInfo Find(IReadOnlyList<HostInfo> hosts, IReadOnlySet<string>? solution = null, Func<ServiceCollision, bool>? written = null)
    {
        var info = FindAll([.. hosts.GroupBy(host => host.Project.Length == 0 ? host.Service : host.Project, StringComparer.OrdinalIgnoreCase).Select(group => OneOf(group, host => host.Service, group.First().Project))]);
        Split(info, solution, written);
        return info;
    }

    /// <summary>
    /// Of a project's several deployments, the one its module is named by: the project's own
    /// name, however it is spelled, or else the shortest — catalog-api, not replicated_catalog-api. The trial of 0.19: such a module collided with itself, in services, tables and routes.
    /// </summary>
    public static T OneOf<T>(IEnumerable<T> deployments, Func<T, string> name, string? project) =>
        deployments.OrderBy(item => project is null || ImageMapper.Normalize(name(item)) != ImageMapper.Normalize(Path.GetFileNameWithoutExtension(project))).ThenBy(item => name(item).Length).ThenBy(name, StringComparer.Ordinal).First();

    /// <summary>The solution's assemblies, by the inventory's projects: their assembly names and project names.</summary>
    public static HashSet<string> SolutionAssemblies(InventoryDocument inventory) =>
        inventory.Projects.SelectMany(project => new[] { project.AssemblyName, project.Name }).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The service collisions a package makes, out of the collisions and into PackageServices: only a
    /// registration the solution's code makes collides (rule 11), as the startup check and MOD0014 judge.
    /// Without the solution's assemblies known, every collision stays one. <paramref name="written"/> says
    /// whether a line of the solution's code registers the collision's service (the records the startup
    /// check reads, by the source here): such a registration is the solution's, a ready object
    /// (AddSingleton&lt;IMongoClient&gt;(new MongoClient(…))) too. Without it, a ready object counts, as before.
    /// </summary>
    public static void Split(CollisionsInfo info, IReadOnlySet<string>? solution, Func<ServiceCollision, bool>? written = null)
    {
        // A singleton with each owner's values is the solution's own method's only where its lambda or
        // type is the solution's: a package's, or without the solution known, is left alone, as the
        // startup check leaves it.
        info.Services = [.. info.Services.Where(collision => !collision.OwnValues || (solution is { Count: > 0 } &&
            collision.Sites.SelectMany(site => site.Implementations).All(implementation => ImplementationAssembly().Match(implementation) is { Success: true } match && solution.Contains(match.Groups["assembly"].Value))))];
        if (solution is null || solution.Count == 0)
        {
            return;
        }

        info.PackageServices = [.. info.Services.Where(collision => collision.ByModules && PackageMade(collision, solution) &&
                                                                    (written is null ? !collision.Instances : !written(collision)))];
        info.Services = [.. info.Services.Where(collision => !info.PackageServices.Contains(collision))];
    }

    /// <summary>
    /// Made by a package only: the service type and every implementation — a type, an instance's type,
    /// a factory's method — from assemblies that are not the solution's, by the assembly each names.
    /// A package's type with the solution's implementation or factory is the solution's registration;
    /// a ready object is the package's only where no line of the solution registers it (<see cref="Split"/>).
    /// </summary>
    internal static bool PackageMade(ServiceCollision collision, IReadOnlySet<string> solution)
    {
        var implementations = collision.Sites.SelectMany(site => site.Implementations).ToList();
        return collision.ServiceAssembly is { Length: > 0 } serviceAssembly && !solution.Contains(serviceAssembly) &&
               implementations.Count > 0 &&
               implementations.All(implementation => ImplementationAssembly().Match(implementation) is { Success: true } match && !solution.Contains(match.Groups["assembly"].Value));
    }

    /// <summary>The method a factory is written in: <c>Fair.FairSeedProtection.&lt;AddFairSeedProtection&gt;b__0_0</c> is AddFairSeedProtection.</summary>
    private static string Written(string factory)
    {
        var method = factory.Contains(".<", StringComparison.Ordinal) ? factory[(factory.IndexOf(".<", StringComparison.Ordinal) + 1)..] : factory[(factory.LastIndexOf('.') + 1)..];
        return method.StartsWith('<') && method.IndexOf('>', StringComparison.Ordinal) is > 1 and var end ? method[1..end] : method;
    }

    [GeneratedRegex(@"\((?<assembly>[\w.]+)\)(\s*\[[^\]]*\])?\s*$", RegexOptions.ExplicitCapture)]
    private static partial Regex ImplementationAssembly();

    private static CollisionsInfo FindAll(IReadOnlyList<HostInfo> hosts) => new()
    {
        Services = Services(hosts),
        Routes = Routes(hosts),
        EndpointNames = EndpointNames(hosts),
        TypeNames = TypeNames(hosts),
        ConfigurationKeys = ConfigurationKeys(hosts),
        DbContexts = DbContexts(hosts),
        HealthChecks = Named(hosts.SelectMany(host => (host.Runtime?.HealthChecks ?? []).Distinct(StringComparer.Ordinal).Select(name => (name, host.Service, "health check"))), StringComparer.OrdinalIgnoreCase),
        AuthenticationSchemes = Named(hosts.SelectMany(host => (host.Runtime?.AuthenticationSchemes ?? []).Distinct(StringComparer.Ordinal)
            .Select(scheme => (scheme.Split(" (")[0], host.Service, scheme))), StringComparer.Ordinal),
    };

    /// <summary>
    /// The startup check's rule over the inventory: a service type that two owners register with
    /// different sets of implementations — the same implementation twice is redundant, not wrong.
    /// Implementations are told apart with their assemblies, as the check tells types apart.
    /// </summary>
    /// <remarks>
    /// The check is on what modules register, each module an owner, in one host or in two. What a
    /// program registers, the composed host registers once, from one program: two programs that
    /// disagree are a reconciliation, listed apart. A host with no module yet counts as its own future
    /// module. The framework's services, consumed as sequences, and those shared by design are left out.
    /// </remarks>
    private static List<ServiceCollision> Services(IReadOnlyList<HostInfo> hosts) => Services(hosts, null);

    /// <summary>
    /// The same rule, with what a host with no module yet keeps in its program told apart:
    /// <paramref name="inProgram"/> says, by a registration's index in the host's <c>Services</c>,
    /// that a statement which stays in the program made it — the program's, not the future
    /// module's. convert counts so: what it leaves in Program.cs stays the program's.
    /// </summary>
    public static List<ServiceCollision> Services(IReadOnlyList<HostInfo> hosts, Func<HostInfo, int, bool>? inProgram)
    {
        var registrations = hosts
            .SelectMany(host => (host.Runtime?.Services ?? []).Select((service, index) => (Service: service, Index: index)).Where(entry => Counts(entry.Service)).Select(entry => (
                Host: host.Service,
                Module: entry.Service.Module ?? (host.Runtime!.Modules is { Count: > 0 } || inProgram?.Invoke(host, entry.Index) == true ? null : host.Service),
                Service: entry.Service)))
            .GroupBy(entry => Names.Service(entry.Service), StringComparer.Ordinal);

        var collisions = new List<ServiceCollision>();
        foreach (var group in registrations)
        {
            foreach (var byModules in new[] { true, false })
            {
                var owners = group
                    .Where(entry => entry.Module is not null == byModules)
                    .GroupBy(entry => (entry.Host, entry.Module))
                    .Select(owner => new ServiceSite
                    {
                        Service = owner.Key.Host,
                        Module = owner.Key.Module,
                        Implementations = [.. owner.Select(entry => Names.Implementation(entry.Service)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
                    })
                    .ToList();
                // The same lambda or type in each, a singleton holding each owner's own values: one host keeps the last.
                var held = group.Where(entry => entry.Module is not null == byModules).GroupBy(entry => (entry.Host, entry.Module))
                    .Select(owner => owner.Last().Service).ToList();
                if (byModules && owners.Count > 1 && held.All(service => service.Lifetime == "Singleton" && service.Values is not null) &&
                    held.Select(service => service.Values).Distinct(StringComparer.Ordinal).Skip(1).Any() &&
                    owners.All(owner => owner.Implementations.SequenceEqual(owners[0].Implementations, StringComparer.Ordinal)))
                {
                    for (var index = 0; index < owners.Count; index++)
                    {
                        owners[index].Implementations = [.. owners[index].Implementations.Select(implementation => $"{implementation} [{held[index].Values}]")];
                    }

                    collisions.Add(new ServiceCollision
                    {
                        ServiceType = group.Key,
                        ServiceAssembly = group.First().Service.ServiceAssembly,
                        Instances = held.Any(service => service.Implementation == "instance"),
                        OwnValues = true,
                        Method = held[0].Factory is { } factory ? Written(factory) : null,
                        ByModules = byModules,
                        Sites = owners,
                    });
                    continue;
                }

                if (owners.Count > 1 && owners.Any(owner => !owner.Implementations.SequenceEqual(owners[0].Implementations, StringComparer.Ordinal)))
                {
                    collisions.Add(new ServiceCollision
                    {
                        ServiceType = group.Key,
                        ServiceAssembly = group.First().Service.ServiceAssembly,
                        Instances = group.Any(entry => entry.Module is not null == byModules && entry.Service.Implementation == "instance"),
                        ByModules = byModules,
                        Sites = owners,
                    });
                }
            }
        }

        return [.. collisions.OrderBy(collision => !collision.ByModules).ThenBy(collision => collision.ServiceType, StringComparer.Ordinal)];
    }

    private static bool Counts(ProbeService service) =>
        !TopologyConventions.IsFrameworkAssembly(service.ServiceAssembly) &&
        !TopologyConventions.SharedByDesign.Contains(service.ServiceType) &&
        service.Assembly != FusionModulesAssembly &&
        service.ServiceAssembly != FusionModulesAssembly;

    /// <summary>
    /// One route in two services with overlapping methods: the startup check logs it, and a request it matches gets a 500.
    /// An endpoint without methods overlaps every method here: the matcher prefers the one that names them, so in one host
    /// the first service's request gets the second one's answer — no error, and not what it got before.
    /// </summary>
    private static List<RouteCollision> Routes(IReadOnlyList<HostInfo> hosts)
    {
        var collisions = new List<RouteCollision>();
        var sites = hosts
            .SelectMany(host => (host.Runtime?.Endpoints ?? []).Where(endpoint => endpoint.Route is not null)
                .SelectMany(endpoint => Matched(endpoint.Route!, endpoint.Handler, endpoint.Template).Select(route => (Host: host, Endpoint: endpoint, Route: route))))
            .GroupBy(site => site.Route, StringComparer.Ordinal);
        foreach (var group in sites)
        {
            var entries = group.ToList();
            var overlapping = entries
                .Where(a => entries.Any(b => b.Host.Service != a.Host.Service && Overlap(a.Endpoint.Methods, b.Endpoint.Methods)))
                .ToList();
            if (overlapping.Count == 0)
            {
                continue;
            }

            collisions.Add(new RouteCollision
            {
                Route = group.Key,
                // One handler: one method of one assembly — the same lambda name in two programs is two handlers.
                SharedHandler = overlapping.Select(site => (site.Endpoint.Assembly, site.Endpoint.Handler)).Distinct().Count() == 1,
                Sites = [.. overlapping.Select(site => new RouteSite
                {
                    Service = site.Host.Service,
                    Route = site.Endpoint.Route,
                    Template = site.Endpoint.Template,
                    Methods = site.Endpoint.Methods,
                    Handler = site.Endpoint.Handler,
                    Assembly = site.Endpoint.Assembly,
                    Authorization = site.Endpoint.Authorization,
                })],
            });
        }

        return [.. collisions.OrderBy(collision => collision.Route, StringComparer.Ordinal)];
    }

    /// <summary>
    /// The paths an endpoint answers, normalized: its route, and for a conventional MVC route
    /// ({controller=Catalog}/{action=Index}/{id?}) the paths of its action — the controller and the
    /// action in place, and shorter where what is left out defaults to them: CatalogController.Index
    /// answers /catalog/index/{?}, /catalog/index, /catalog and /. (simple-store: Web's / and /orders
    /// against Admin's @page "/" and "/orders" — one host matched them as one.)
    /// </summary>
    internal static IEnumerable<string> Matched(string route, string? handler, string? template = null)
    {
        // The probe writes a conventional route per action (/Orders/Index/{id?}) and keeps the
        // template it came from ({controller=Catalog}/{action=Index}/{id?}): the template says
        // which segments default away.
        var routes = new List<string> { Names.Route(route) };
        var segments = (template ?? route).Trim().Trim('/').Split('/');
        var parts = handler?.Split('.') ?? [];
        if (parts.Length < 2 || !parts[^2].EndsWith("Controller", StringComparison.Ordinal) ||
            !segments.Any(segment => segment.StartsWith("{controller", StringComparison.OrdinalIgnoreCase)) || !segments.Any(segment => segment.StartsWith("{action", StringComparison.OrdinalIgnoreCase)))
        {
            return routes;
        }

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["controller"] = parts[^2][..^"Controller".Length], ["action"] = parts[^1] };
        var written = segments.Select(segment => RouteParameter.Match(segment) is { Success: true } parameter
            ? (Text: values.TryGetValue(parameter.Groups[1].Value, out var value) ? value : segment,
               Droppable: parameter.Groups[4].Success || (parameter.Groups[3].Success && (!values.TryGetValue(parameter.Groups[1].Value, out var given) || string.Equals(given, parameter.Groups[3].Value, StringComparison.OrdinalIgnoreCase))))
            : (Text: segment, Droppable: false)).ToList();
        for (var count = written.Count; count >= 0; count--)
        {
            routes.Add(Names.Route(string.Join('/', written.Take(count).Select(item => item.Text))));
            if (count > 0 && !written[count - 1].Droppable)
            {
                break;
            }
        }

        return routes.Distinct(StringComparer.Ordinal);
    }

    private static bool Overlap(List<string>? a, List<string>? b) =>
        a is null || b is null || a.Intersect(b, StringComparer.OrdinalIgnoreCase).Any();

    /// <summary>
    /// One endpoint name on two endpoints: names are unique in a host, and generating a link by name
    /// throws on the first request that resolves them — every request, with MVC.
    /// </summary>
    private static List<NameCollision> EndpointNames(IReadOnlyList<HostInfo> hosts) =>
        Named(hosts.SelectMany(host => (host.Runtime?.Endpoints ?? [])
            .Where(endpoint => endpoint.Name is not null)
            .Select(endpoint => (endpoint.Name!, host.Service, $"{string.Join(",", endpoint.Methods ?? ["*"])} {endpoint.Route}"))),
            StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// One full type name from two assemblies — a generated client compiled into each service, say:
    /// two types to the container, one name to whatever keys by name, named HTTP and gRPC clients and
    /// options among them.
    /// </summary>
    private static List<NameCollision> TypeNames(IReadOnlyList<HostInfo> hosts) =>
        Named(hosts.SelectMany(host => (host.Runtime?.Services ?? [])
            .Where(service => service.ServiceAssembly is not null && !TopologyConventions.IsFrameworkAssembly(service.ServiceAssembly))
            .Select(service => (service.ServiceType, host.Service, service.ServiceAssembly!))
            .Distinct()),
            StringComparer.Ordinal,
            twoPlaces: sites => sites.Select(site => site.Where).Distinct(StringComparer.Ordinal).Count() > 1);

    private static List<NameCollision> Named(IEnumerable<(string Name, string Service, string Where)> entries, StringComparer comparer, Func<List<NameSite>, bool>? twoPlaces = null) =>
        [.. entries
            .GroupBy(entry => entry.Name, comparer)
            .Select(group => new NameCollision { Name = group.Key, Sites = [.. group.Select(entry => new NameSite { Service = entry.Service, Where = entry.Where })] })
            .Where(collision => collision.Sites.Count > 1 &&
                                (twoPlaces is null || (twoPlaces(collision.Sites) && collision.Sites.Select(site => site.Service).Distinct(StringComparer.Ordinal).Count() > 1)))
            .OrderBy(collision => collision.Name, StringComparer.Ordinal)];

    /// <summary>
    /// One configuration key with two values, per layer: each appsettings file, and what the
    /// deployment sets — minus what the tool made up and the runtime's own switches. The host has one
    /// configuration, and one of the services reads the other's value.
    /// </summary>
    private static List<ConfigurationCollision> ConfigurationKeys(IReadOnlyList<HostInfo> hosts)
    {
        var entries = new List<(string Source, string Key, string Service, string? Value)>();
        foreach (var host in hosts)
        {
            foreach (var (file, keys) in host.Configuration ?? [with(global::System.StringComparer.Ordinal)])
            {
                entries.AddRange(keys.Select(key => (file.ToLowerInvariant(), key.Key, host.Service, key.Value)));
            }

            var faked = host.FakedEnvironment?.ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [with(global::System.StringComparer.Ordinal)];
            foreach (var (name, value) in host.Environment ?? [with(global::System.StringComparer.Ordinal)])
            {
                if (!faked.Contains(name) && !RuntimeSwitch(name))
                {
                    entries.Add(("environment", AppSettingsReader.KeyOf(name), host.Service, value));
                }
            }
        }

        return [.. entries
            .GroupBy(entry => (entry.Source, Key: entry.Key.ToLowerInvariant()))
            .Where(group => group.Select(entry => entry.Service).Distinct(StringComparer.Ordinal).Count() > 1 && group.Select(entry => entry.Value).Distinct(StringComparer.Ordinal).Count() > 1)
            .Select(group => new ConfigurationCollision
            {
                Key = group.First().Key,
                Source = group.Key.Source,
                Values = [.. group.Select(entry => new ConfigurationSite { Service = entry.Service, Value = entry.Value })],
            })
            .OrderBy(collision => collision.Source, StringComparer.Ordinal)
            .ThenBy(collision => collision.Key, StringComparer.OrdinalIgnoreCase)];
    }

    private static bool RuntimeSwitch(string name) =>
        name.StartsWith("ASPNETCORE_", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("DOTNET_", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("OTEL_", StringComparison.OrdinalIgnoreCase);

    /// <summary>One context type that two services point at different databases or providers: in one host, one of them writes to the other's.</summary>
    private static List<DbContextCollision> DbContexts(IReadOnlyList<HostInfo> hosts) =>
        [.. hosts
            .SelectMany(host => (host.Runtime?.DbContexts ?? []).Select(context => (host.Service, Context: context)))
            .GroupBy(entry => entry.Context.Type, StringComparer.Ordinal)
            .Where(group => group.Select(entry => entry.Service).Distinct(StringComparer.Ordinal).Count() > 1 &&
                            group.Select(entry => (entry.Context.Provider, entry.Context.ConnectionString)).Distinct().Count() > 1)
            .Select(group => new DbContextCollision
            {
                Type = group.Key,
                Sites = [.. group.Select(entry => new DbContextSite { Service = entry.Service, Provider = entry.Context.Provider, ConnectionString = entry.Context.ConnectionString })],
            })
            .OrderBy(collision => collision.Type, StringComparer.Ordinal)];

    [GeneratedRegex(@"^\{(\w+)(=(\w+))?(\?)?\}$")]
    private static partial Regex RouteParameter { get; }
}
