using System.Text.RegularExpressions;
using System.Globalization;
using FusionModules.Tool.Probe;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FusionModules.Tool;

/// <content>
/// The collisions the services' programs make once their statements are their modules': found at the
/// program step, from what each program registered, not at the host's start a round later.
/// </content>
internal sealed partial class Joiner
{
    /// <summary>
    /// What two modules would register otherwise once join moves the services' programs: convert
    /// counts what a program keeps as the program's (progcoder's AddInfrastructureServices in each
    /// Program.cs — ISaveChangesInterceptor, IMongoClient), and the startup check would stop the joined
    /// host on it. A problem at each service's line that registers it, as the startup check judges:
    /// rule 11 (a package's own registrations), the services' AllowedServiceCollisions. False when
    /// there is any.
    /// </summary>
    internal bool ProgramCollisions(IReadOnlyList<(HostInfo Host, ProjectInfo Project)> movers, InventoryDocument after, string hostPath)
    {
        var probed = movers.Where(mover => mover.Host.Runtime?.Services is not null).ToList();

        // One the probe did not read is not checked, said: run-aspnetcore's basket.api came into the
        // collisions only on the run it first started, a new problem after four runs (D4).
        foreach (var (service, _) in movers.Except(probed))
        {
            report.Notes.Add($"{service.Service}: not probed after convert ({service.Runtime?.Status ?? "no probe"}) — what its program registers is not checked against the other modules' registrations: a collision of it shows on the run it starts");
        }

        if (probed.Count < 2)
        {
            return true;
        }

        var solution = Collisions.SolutionAssemblies(after);
        var written = Converter.WrittenBySolution(root);
        var now = Collisions.Find([.. probed.Select(mover => AsJoined(mover.Host, programs: false))], solution, written).Services
            .Where(collision => collision.ByModules).Select(collision => collision.ServiceType).ToHashSet(StringComparer.Ordinal);
        var allowed = Converter.AllowedCollisions([.. probed.Select(mover => mover.Host)]);
        var held = true;
        foreach (var collision in Collisions.Find([.. probed.Select(mover => AsJoined(mover.Host, programs: true))], solution, written).Services
                     .Where(collision => collision.ByModules && !now.Contains(collision.ServiceType)))
        {
            var type = collision.ServiceType.Split(" [")[0];
            if (allowed.Contains(type) || allowed.Contains(type.Split('.')[^1]))
            {
                continue;
            }

            // What a method join makes once in the host's program registers for every module there, a sequence:
            // AddCarter()'s ICarterModule and IValidator were problems asking for AllowedServiceCollisions, and the
            // host had one AddCarter() (run-aspnetcore 6, progcoder 8; round 5, 2.8).
            if (OncePerHostTypes.TryGetValue(type, out var registrar) && ProgramParts.OncePerHost.Contains(registrar))
            {
                report.Steps.Add($"{type}: registered by {registrar}(), which join makes once in the host's program for every module — one sequence of every module's, no collision");
                continue;
            }

            // One place for several services — a library each of them calls — is one problem, not one for each.
            var places = new List<(string Service, List<string> Implementations, CardPlace Place, string Do)>();
            foreach (var site in collision.Sites)
            {
                if (probed.FirstOrDefault(mover => mover.Host.Service == site.Service) is not { Project: { } project })
                {
                    continue;
                }

                // run-aspnetcore D8, progcoder 9: ICarterModule is registered by AddCarter(), IValidator by
                // AddValidatorsFromAssembly — no line names the type, and the problem stood at Program.cs(1,1).
                var reach = ProjectReferences.Reach(Path.Combine(root, project.Path));
                var place = RegistrationPlace(ShortType(type), reach) ??
                            RegisteringCallOf(ShortType(type), reach) ??
                            new CardPlace { File = Relative(Path.Combine(root, Path.GetDirectoryName(project.Path) ?? "", "Program.cs")), Line = 1 };
                // progcoder 9 (round 7, 1.7): Discount.Infrastructure, called by discount-api and discount-grpc, was told to key
                // it "by the module" — the library's code does not know which module it serves; round 6 said "by the library".
                var library = Cards.SharedLibrary(site, collision.Sites);
                // arcade (round 7, 1.6): "a statement of its program that goes into its module" — it went into the host's program.
                places.Add((site.Service, site.Implementations, place,
                    library is not null
                        ? $"Make {library}'s code resolve its own {ShortType(type)} in the host, for {string.Join(" and ", collision.Sites.Where(other => Cards.SharedLibrary(other, collision.Sites) == library).Select(other => other.Service))}; then run join again."
                        : $"Make each module resolve its own {ShortType(type)} in the host; then run join again."));
                held = false;
            }

            static string Each(IEnumerable<(string Service, List<string> Implementations)> services) =>
                string.Join("; ", services.Select(service => $"{service.Service}: {string.Join(", ", service.Implementations)}"));
            foreach (var group in places.GroupBy(item => (item.Place.File, item.Place.Line, item.Do)))
            {
                var here = group.Select(item => (item.Service, item.Implementations)).ToList();
                var others = collision.Sites.Where(other => here.TrueForAll(item => item.Service != other.Service)).Select(other => (other.Service, other.Implementations)).ToList();
                var what = here.Count == 1
                    ? $"for {here[0].Service} ({string.Join(", ", here[0].Implementations)}) by what its program calls — join puts the program's statements into the host's program and its module —"
                    : $"for {here.Count.ToString(CultureInfo.InvariantCulture)} services, for each its own, by what their programs call — join puts a program's statements into the host's program and its module — ({Each(here)})";
                Problem("program", group.Key.File,
                    $"{type} is registered here {what}{(others.Count > 0 ? $", and otherwise by {Each(others)}" : string.Empty)}; in one host the last registration wins for every module, and FusionModules' startup check stops the host",
                    "service-collision", group.Key.Line, doing: group.Key.Do);
            }
        }

        return held;
    }

    /// <summary>The types a once-per-host method of a package registers for every module it finds: by the method.</summary>
    internal static readonly Dictionary<string, string> OncePerHostTypes = new(StringComparer.Ordinal)
    {
        ["Carter.ICarterModule"] = "AddCarter",
        ["Carter.IResponseNegotiator"] = "AddCarter",
        ["FluentValidation.IValidator"] = "AddCarter",
    };

    /// <summary>
    /// Packages whose one store a process has, configured by each call: Marten's IDocumentStore
    /// (AddMarten). The startup check calls it the package's — Marten's factory —, yet in one host the
    /// modules share the last call's store, its schema and its database: run-aspnetcore's Basket got
    /// Catalog's store, POST /basket 500 (Р2). Narrow on purpose, and decided so: no general rule (a
    /// package's method that registers a singleton, called by several modules with other arguments —
    /// most such calls are idempotent and harmless). A package joins this table, one at a time, once a
    /// finding on a real solution shows its modules sharing one store; its row says what to do instead.
    /// </summary>
    internal static readonly (string Service, string Method, string Do)[] OneStore =
    [
        ("Marten.IDocumentStore", "AddMarten",
            "Make each module keep its documents in a store of its own; then run join again."),
    ];

    /// <summary>
    /// Marten's separate store for this call, said with what the call has — run-aspnetcore 1 (round 6, 2.6): the Do named
    /// no InitializeWith for InitializeMartenWith&lt;T&gt;, gave UseLightweightSessions() to AddMartenStore that has none, named
    /// none of the IDocumentSession takers, and not where a store still in the program goes.
    /// </summary>
    private static string MartenDo(string service, List<string> sessions, List<(string Type, string Place)>? seeds) =>
        $"Make {service}'s module keep its documents in a store of its own{(sessions.Count > 0 ? $", taken where its sessions are taken ({string.Join(", ", sessions)})" : string.Empty)}{(seeds is { Count: > 0 } ? $", and seeded where it seeds Marten's default store ({string.Join(", ", seeds.Select(seed => seed.Place))})" : string.Empty)}; then run join again.";

    /// <summary>The calls of a package's method in a source: the line of each, and its text on one line.</summary>
    internal static IEnumerable<(int Line, string Text)> StoreCalls(string text, string method) =>
        CSharpSyntaxTree.ParseText(text).GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Where(call => call.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: var name } && name == method)
            .Select(call => (call.Line(), string.Join(" ", call.ToString().Split((char[])['\r', '\n', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries))));

    /// <summary>Whether a line declares what takes a session of Marten's default store.</summary>
    internal static bool TakesASession(string line) =>
        Regex.IsMatch(line, @"\b(IDocumentSession|IQuerySession)\s+\w+\s*[,)=;]") && !line.TrimStart().StartsWith("//", StringComparison.Ordinal);

    /// <summary>
    /// Two modules' calls of a package's method that registers the one store a process has, each with
    /// its own options: a problem at each call, false when there is any.
    /// </summary>
    internal bool PackageStores(IReadOnlyList<(HostInfo Host, ProjectInfo Project)> movers)
    {
        var held = true;
        foreach (var (service, method, doing) in OneStore)
        {
            var calls = new List<(string Service, string File, int Line, string Text)>();
            var sessions = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var initializers = new Dictionary<string, List<(string Type, string Place)>>(StringComparer.Ordinal);
            foreach (var (host, project) in movers)
            {
                // The probe lists the solution's registrations; a package's own — Marten's IDocumentStore,
                // made by its factory — are a count by assembly (run-aspnetcore, round 4: a filter on the
                // list skipped every service, and two stores came to exit 0). One the probe read with
                // nothing of the package's assembly does not register it.
                var assembly = service[..service.IndexOf('.', StringComparison.Ordinal)];
                if (host.Runtime is { Services: { } registered } runtime &&
                    !registered.Any(item => item.ServiceType == service || string.Equals(item.ServiceAssembly, assembly, StringComparison.OrdinalIgnoreCase)) &&
                    !(runtime.FrameworkServices?.ContainsKey(assembly) ?? false))
                {
                    continue;
                }

                // The program as it was, too: join deleted it in memory once its statements moved, and Catalog's
                // AddMarten, bound for the host's program, was no call of any service's — one store left, silent
                // (run-aspnetcore, round 5, 1.1; the test of round 4 called this before the programs moved).
                var reach = ProjectReferences.Reach(Path.Combine(root, project.Path));
                var programs = programTexts.Where(program => !Files.Exists(program.Key) &&
                                                             reach.Any(directory => string.Equals(Path.GetDirectoryName(program.Key), Path.GetFullPath(directory), StringComparison.OrdinalIgnoreCase)))
                    .ToDictionary(program => program.Key, program => program.Value, StringComparer.OrdinalIgnoreCase);
                foreach (var file in SourceTree.Files(reach).Concat(programs.Keys))
                {
                    var text = programs.TryGetValue(file, out var program) ? program : Files.ReadAllText(file);
                    if (method == "AddMarten" && text.Contains("InitializeMartenWith", StringComparison.Ordinal))
                    {
                        foreach (var initialize in CSharpSyntaxTree.ParseText(text).GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>())
                        {
                            if (initialize.Expression is not MemberAccessExpressionSyntax { Name: GenericNameSyntax { Identifier.ValueText: "InitializeMartenWith", TypeArgumentList.Arguments: [var argument] } })
                            {
                                continue;
                            }

                            var type = argument.ToString();
                            (initializers.TryGetValue(host.Service, out var found) ? found : initializers[host.Service] = []).Add((type, $"{Relative(file)}:{initialize.Line().ToString(CultureInfo.InvariantCulture)}"));
                        }
                    }

                    if (!text.Contains(method, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    calls.AddRange(StoreCalls(text, method).Select(call => (host.Service, file, call.Line, call.Text)));
                }

                // What takes the store's sessions: each a place, the store's interface its type now (run-aspnetcore 1, round 6, 2.6:
                // six of Catalog's handlers and BasketRepository were found by hand).
                sessions[host.Service] = [.. SourceTree.Files(reach).Where(Files.Exists)
                    .SelectMany(file => Files.ReadAllLines(file).Select((line, index) => (File: file, Line: index + 1, Text: line)))
                    .Where(place => TakesASession(place.Text))
                    .Select(place => $"{Relative(place.File)}:{place.Line.ToString(CultureInfo.InvariantCulture)}")];
            }

            calls = [.. calls.DistinctBy(call => (call.Service, call.File, call.Line))];
            if (calls.Select(call => call.Service).Distinct(StringComparer.Ordinal).Count() < 2 || calls.Select(call => call.Text).Distinct(StringComparer.Ordinal).Count() < 2)
            {
                continue;
            }

            foreach (var call in calls.DistinctBy(call => (call.File, call.Line)))
            {
                var others = string.Join("; ", calls.Where(other => other.Service != call.Service).Select(other => $"{other.Service} at {Relative(other.File)}:{other.Line.ToString(CultureInfo.InvariantCulture)}").Distinct(StringComparer.Ordinal));
                Problem("program", Relative(call.File), $"{method} registers {service} here for {call.Service}, with its own options, and otherwise for {others}: one process has one {ShortType(service)}, so in one host every module gets the last call's store — its schema, its documents' identities and its database", "package-store", call.Line,
                    doing: method == "AddMarten" ? MartenDo(call.Service, sessions.GetValueOrDefault(call.Service) ?? [], initializers.GetValueOrDefault(call.Service)) : doing);
                held = false;
            }
        }

        return held;
    }

    /// <summary>
    /// A service as the joined host has it: what its program registers, its module's — the statements
    /// go into its module, or into the host's program once, the same in each — when <paramref name="programs"/>;
    /// its module's registrations only otherwise.
    /// </summary>
    private static HostInfo AsJoined(HostInfo host, bool programs) => new()
    {
        Service = host.Service,
        Project = host.Project,
        Runtime = new ProbeOutput
        {
            Modules = [new ProbeModule()],
            Services = [.. host.Runtime!.Services!
                .Where(service => programs || service.Module is not null)
                .Select(service => new ProbeService
                {
                    ServiceType = service.ServiceType,
                    ServiceAssembly = service.ServiceAssembly,
                    Lifetime = service.Lifetime,
                    Key = service.Key,
                    Implementation = service.Implementation,
                    ImplementationType = service.ImplementationType,
                    Factory = service.Factory,
                    Assembly = service.Assembly,
                    Values = service.Values,
                    Module = service.Module ?? host.Service,
                })],
        },
    };
}
