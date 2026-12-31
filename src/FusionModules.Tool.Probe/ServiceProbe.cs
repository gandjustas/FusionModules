using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace FusionModules.Tool.Probe;

/// <summary>
/// Runs an application's entry point far enough to see what it composes, the way GetDocument.Insider
/// does for build-time OpenAPI: the services are read when the host is being built, then IServer is
/// swapped for one that listens on nothing and every hosted service but the web host's own is
/// removed, and the entry point is let run until the server "starts" — at which point the pipeline
/// is built and EndpointDataSource is complete.
/// </summary>
internal static class ServiceProbe
{
    private const string GenericWebHostService = "Microsoft.AspNetCore.Hosting.GenericWebHostService";
    private const string ServerInterface = "Microsoft.AspNetCore.Hosting.Server.IServer";

    /// <summary>How HostFactoryResolver begins what it says of a program that returned, and threw nothing, with no host built.</summary>
    private const string ExitedWithNoHost = "The entry point exited";

    public static void Run(Assembly target, string[] args, TimeSpan timeout, HashSet<string> application, bool allServices, ProbeOutput result)
    {
        var stopwatch = Stopwatch.StartNew();
        application.Add(target.GetName().Name!);
        ProbeError.ApplicationAssemblies = application;

        List<ServiceDescriptor>? snapshot = null;
        Dictionary<ServiceDescriptor, string>? byModule = null;
        IConfiguration? configuration = null;
        string? environmentName = null;
        var isWeb = false;
        var buildingThread = -1;
        var buildStarted = false;
        var entryPointCompleted = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);

        // HostBuilt, seen on the entry point's own thread before Build() returns — before the
        // application runs a line past it — so that what the endpoints need later is in hand even if
        // the application then disposes its container.
        using var hostBuilt = HostBuiltHook.Subscribe(host =>
        {
            if (Environment.CurrentManagedThreadId == buildingThread && isWeb)
            {
                Attach(host);
            }
        });

        var factory = HostFactoryResolver.ResolveHostFactory(
            target,
            waitTimeout: timeout,
            stopApplication: false,
            configureHostBuilder: builder =>
            {
                // HostBuilding: Build() has been called and began.
                buildStarted = true;
                if (builder is not IHostBuilder hostBuilder)
                {
                    result.Errors.Add(ProbeError.Of("build", $"HostBuilding passed a {builder.GetType().FullName}, not an IHostBuilder."));
                    return;
                }

                // Registered last, so it runs after every ConfigureServices the application made,
                // including those WebApplicationBuilder.Host collected.
                hostBuilder.ConfigureServices((context, services) =>
                {
                    snapshot = [.. services.Where(descriptor => !IsNoModulesReport(descriptor))];
                    byModule = RegisteredByModules(services);
                    configuration = context.Configuration;
                    environmentName = context.HostingEnvironment.EnvironmentName;
                    isWeb = services.Any(d => d.ServiceType.FullName == ServerInterface);
                    buildingThread = Environment.CurrentManagedThreadId;
                    Neutralize(services, isWeb);
                    if (isWeb)
                    {
                        HostDisposal.Hook(context.HostingEnvironment, OnHostDisposing);
                    }
                });
            },
            entrypointCompleted: exception => entryPointCompleted.TrySetResult(exception));

        if (factory is null)
        {
            result.Errors.Add(ProbeError.Of("resolve", "The assembly has no entry point, or does not use Microsoft.Extensions.Hosting 6.0 or later."));
            return;
        }

        object? host = null;
        var caught = new CaughtByProgram();
        try
        {
            host = factory(args);
        }
        catch (InvalidOperationException exception) when (!buildStarted && exception.Message.StartsWith(ExitedWithNoHost, StringComparison.Ordinal) && caught.Last is { } own)
        {
            // try { … } catch (Exception e) { Log.Fatal(e); return 1; } around the whole program, ABP's template: "exited without ever
            // building an IHost" said nothing of what stopped it. Known by the resolver's message and not by entryPointCompleted: the
            // resolver throws first and completes that after, so it was now and then not complete here, and the cause was lost.
            result.Errors.Add(ProbeError.From("program", own));
        }
        catch (Exception exception)
        {
            // An exception out of the entry point before Build() was called is the program's own code failing — the
            // host was never built, so it did not fail to build; one after HostBuilding is the build's.
            result.Errors.Add(ProbeError.From(buildStarted ? "build" : "program", exception));
        }

        caught.Dispose();
        result.EnvironmentName = environmentName;
        result.HostingStartupAssemblies = SplitList(configuration?["hostingStartupAssemblies"]);

        if (snapshot is not null)
        {
            DescribeServices(snapshot, byModule ?? [], application, allServices, result);
        }

        try
        {
            RunToStart(host, stopwatch, timeout, entryPointCompleted, snapshot, isWeb, result);
        }
        finally
        {
            StatementMarks.Resolve(result, serviceIndex, hostedIndex, frameworkIndex);
        }
    }

    /// <summary>The last exception thrown while the program ran to its host: what it caught itself, where it then ended with no host.</summary>
    private sealed class CaughtByProgram : IDisposable
    {
        public CaughtByProgram() => AppDomain.CurrentDomain.FirstChanceException += OnThrown;

        public Exception? Last { get; private set; }

        public void Dispose() => AppDomain.CurrentDomain.FirstChanceException -= OnThrown;

        // The resolver's own, thrown to say that there is no host, is not the program's.
        private void OnThrown(object? sender, System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs args)
        {
            if (args.Exception is not (OperationCanceledException or System.Reflection.TargetInvocationException or AggregateException) &&
                !args.Exception.Message.StartsWith(ExitedWithNoHost, StringComparison.Ordinal))
            {
                Last = args.Exception;
            }
        }
    }

    // Each registration by where the probe reported it, for the statements' shares.
    private static readonly Dictionary<ServiceDescriptor, int> serviceIndex = new(ReferenceEqualityComparer.Instance);
    private static readonly Dictionary<ServiceDescriptor, int> hostedIndex = new(ReferenceEqualityComparer.Instance);
    private static readonly Dictionary<ServiceDescriptor, string> frameworkIndex = new(ReferenceEqualityComparer.Instance);

    private static void RunToStart(
        object? host, Stopwatch stopwatch, TimeSpan timeout,
        TaskCompletionSource<Exception?> entryPointCompleted, List<ServiceDescriptor>? snapshot, bool isWeb, ProbeOutput result)
    {
        if (host is null)
        {
            result.Status = "failed";
            return;
        }

        result.Status = "built";
        var services = HostServices.Of(host)!;

        // The entry point runs on beside the probe: one that fails and disposes its container (`await using`) can do so before
        // this line — ubuntu, net11.0, now and then: the exception left the probe, and the endpoints kept at the disposal were
        // never read. A disposed container has no lifetime to wait on; the entry point's end is what the probe waits for then.
        IHostApplicationLifetime? lifetime;
        try
        {
            lifetime = services.GetService<IHostApplicationLifetime>();
        }
        catch (ObjectDisposedException)
        {
            lifetime = null;
        }
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lifetime?.ApplicationStarted.Register(() => started.TrySetResult());

        var remaining = timeout - stopwatch.Elapsed;
        if (remaining < TimeSpan.FromSeconds(1))
        {
            remaining = TimeSpan.FromSeconds(1);
        }

        var winner = Task.WaitAny([started.Task, entryPointCompleted.Task], remaining);
        if (winner == 0)
        {
            result.Status = "started";
        }
        else if (winner == 1)
        {
            result.Errors.Add(entryPointCompleted.Task.Result is { } exception
                ? ProbeError.From("startup", exception)
                : ProbeError.Of("startup", "The entry point returned before the host started."));
        }
        else
        {
            result.Status = "timeout";
            result.Errors.Add(ProbeError.Of("startup",
                $"The host did not start within {timeout.TotalSeconds:0}s of the probe starting. Code between Build() and Run() is probably waiting for infrastructure that is not running (a database migration, a broker connection)."));
        }

        if (snapshot is not null)
        {
            try
            {
                DbContexts.Describe(snapshot, services, result);
            }
            catch (ObjectDisposedException)
            {
                // The container went with the entry point: what its registrations say stands.
            }

            if (snapshot.Any(descriptor => descriptor.ServiceType.FullName == HealthCheckService))
            {
                try
                {
                    result.HealthChecks = HealthCheckNames(services);
                }
                catch (Exception exception)
                {
                    result.Errors.Add(ProbeError.From("health checks", exception));
                }
            }
        }

        if (isWeb)
        {
            try
            {
                ReadEndpoints(services, result.Status == "started", result);
                if (result.Status == "started" && SendRequests)
                {
                    Request(services, result);
                }
            }
            catch (Exception exception)
            {
                result.Endpoints = null;
                result.Errors.Add(ProbeError.From("endpoints", exception));
            }
        }

        try
        {
            // Everything is read by now, and the probe exits right after: a host whose hosted
            // services do not stop at once (progcoder's) is not waited on for long.
            lifetime?.StopApplication();
            entryPointCompleted.Task.Wait(TimeSpan.FromSeconds(1));
        }
        catch
        {
            // Stopping is a courtesy; the process exits either way.
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ReadEndpoints(IServiceProvider services, bool started, ProbeOutput result) => WebProbe.ReadEndpoints(services, started, result);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Request(IServiceProvider services, ProbeOutput result) => WebProbe.Request(services, result);

    /// <summary>Whether a started web host is asked its endpoints' GETs: not where nobody reads the answers (--no-requests).</summary>
    public static bool SendRequests { get; set; } = true;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Attach(object host) => WebProbe.Attach(host);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void OnHostDisposing() => WebProbe.Snapshot("the host being disposed");

    /// <summary>
    /// --run-startup-work: a module's StartupWork stays on the host and runs when it starts, as it
    /// would in production — against whatever the configuration points at. For showing that it does.
    /// </summary>
    public static bool RunStartupWork { get; set; }

    private const string HealthCheckService = "Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckService";

    /// <summary>
    /// Makes the host harmless, after its registrations were copied: nothing in what is reported
    /// changes. Hosted services go — they would connect, poll, consume. HealthCheckService becomes
    /// a no-op, because resolving the real one builds every health check's dependencies:
    /// MapHealthChecks resolves it while the application maps its endpoints, and MassTransit, for
    /// one, creates its bus (and checks its license) right there.
    /// </summary>
    private static void Neutralize(IServiceCollection services, bool isWeb)
    {
        var healthChecks = false;
        for (var i = services.Count - 1; i >= 0; i--)
        {
            var descriptor = services[i];
            if (descriptor.ServiceType == typeof(IHostedService)
                && !(descriptor is { IsKeyedService: false, ImplementationType.FullName: GenericWebHostService })
                && !(RunStartupWork && descriptor.ImplementationType?.Name == "StartupWork" && descriptor.ImplementationType.DeclaringType is not null))
            {
                services.RemoveAt(i);
            }
            else if (descriptor is { IsKeyedService: false, ServiceType.FullName: HealthCheckService })
            {
                services.RemoveAt(i);
                healthChecks = true;
            }
        }

        if (healthChecks)
        {
            try
            {
                AddNoopHealthCheckService(services);
            }
#pragma warning disable RCS1075 // Whatever the application's own health checks assembly throws here, the probe goes on.
            catch (Exception)
            {
                // A health checks assembly older than the probe's: the application's own service stays out,
                // and MapHealthChecks says so if it is called.
            }
#pragma warning restore RCS1075
        }

        services.AddSingleton<IHostLifetime, NoopHostLifetime>();
        if (isWeb)
        {
            ReplaceServer(services);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static List<string>? HealthCheckNames(IServiceProvider services) => HealthChecksProbe.Names(services);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void AddNoopHealthCheckService(IServiceCollection services) => HealthChecksProbe.AddNoop(services);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ReplaceServer(IServiceCollection services) => WebProbe.ReplaceServer(services);

    private static void DescribeServices(List<ServiceDescriptor> snapshot, Dictionary<ServiceDescriptor, string> byModule, HashSet<string> application, bool allServices, ProbeOutput result)
    {
        result.TotalServices = snapshot.Count;
        result.Services = [];
        result.FrameworkServices = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        result.HostedServices = [];
        var modules = new List<ProbeModule>();

        var described = new List<(ServiceDescriptor Descriptor, ProbeService Service, bool Application)>();
        foreach (var descriptor in snapshot)
        {
            try
            {
                var service = Describe(descriptor);
                service.Module = byModule.GetValueOrDefault(descriptor);
                described.Add((descriptor, service, Touches(descriptor, application)));
            }
            catch (Exception exception)
            {
                result.Errors.Add(ProbeError.From("services", exception));
            }
        }

        // Over every registration, framework ones included: an application registration overridden
        // by a framework one is still overridden.
        Overrides.Mark([.. described.Select(d => d.Service)]);
        var contested = described
            .Where(d => d.Service.Wins is not null && d.Application)
            .Select(d => (d.Service.ServiceType, d.Service.Key))
            .ToHashSet();

        foreach (var (descriptor, service, touchesApplication) in described)
        {
            // FusionModules' own wiring: a module registers itself as an IStartupFilter.
            if (ModuleType(descriptor) is { } module)
            {
                if (!modules.Any(m => m.Type == TypeNames.Of(module)))
                {
                    modules.Add(new ProbeModule { Type = TypeNames.Of(module), Assembly = module.Assembly.GetName().Name });
                }

                continue;
            }

            // A copy of a startup filter under a key, the module's own included: Wolverine makes one of each, and no host reads them.
            if (descriptor.IsKeyedService && descriptor.ServiceType.FullName == "Microsoft.AspNetCore.Hosting.IStartupFilter")
            {
                continue;
            }

            if (descriptor.ServiceType == typeof(IHostedService))
            {
                hostedIndex[descriptor] = result.HostedServices.Count;
                result.HostedServices.Add(new ProbeHostedService
                {
                    Type = service.ImplementationType,
                    Factory = service.Factory,
                    Assembly = service.Assembly,
                    Application = touchesApplication,
                });
            }

            if (allServices || touchesApplication || contested.Contains((service.ServiceType, service.Key)))
            {
                serviceIndex[descriptor] = result.Services.Count;
                result.Services.Add(service);
            }
            else
            {
                var key = descriptor.ServiceType.Assembly.GetName().Name ?? "?";
                frameworkIndex[descriptor] = key;
                result.FrameworkServices[key] = result.FrameworkServices.TryGetValue(key, out var count) ? count + 1 : 1;
            }
        }

        result.Modules = modules.Count > 0 ? modules : null;
    }

    /// <summary>
    /// Which module made each registration, from the record FusionModules keeps for its startup
    /// checks: the ledger the first module registers as an instance, whose list holds what each
    /// module's <c>ConfigureServices</c> added, by descriptor. Read while the host is being built, in
    /// the probe's own <c>ConfigureServices</c> — every module's has run, and the startup check that
    /// empties the list has not. Read by name: a FusionModules without the ledger, or a host without
    /// modules, leaves every registration unattributed.
    /// </summary>
    private static Dictionary<ServiceDescriptor, string> RegisteredByModules(IServiceCollection services)
    {
        var byModule = new Dictionary<ServiceDescriptor, string>(ReferenceEqualityComparer.Instance);
        var ledger = services.FirstOrDefault(descriptor => !descriptor.IsKeyedService && descriptor.ServiceType.FullName == "FusionModules.ModuleLedger")?.ImplementationInstance;
        if (ledger?.GetType().GetField("_added", BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(ledger) is not System.Collections.IEnumerable added)
        {
            return byModule;
        }

        foreach (var entry in added)
        {
            var type = entry.GetType();
            if (type.GetProperty("Module")?.GetValue(entry) is string module &&
                type.GetProperty("Descriptor")?.GetValue(entry) is ServiceDescriptor descriptor)
            {
                byModule[descriptor] = module;
            }
        }

        return byModule;
    }

    private const string ModuleBase = "FusionModules.ModuleBase";

    /// <summary>The module class, when the registration is a FusionModules module registering itself.</summary>
    private static Type? ModuleType(ServiceDescriptor descriptor)
    {
        var (type, instance, _) = TypeNames.Implementation(descriptor);
        var implementation = type ?? instance?.GetType();
        return TypeNames.Bases(implementation?.BaseType).Any(current => current.FullName == ModuleBase) ? implementation : null;
    }

    /// <summary>FusionModules' own assemblies: what they register is wiring, not the application.</summary>
    internal static bool IsFusionModules(string assembly) =>
        assembly.Equals("FusionModules", StringComparison.OrdinalIgnoreCase) || assembly.StartsWith("FusionModules.", StringComparison.OrdinalIgnoreCase);

    /// <summary>What the generated ValidateModules adds to a host without modules, to say so in the log: in the host's assembly, and not the application's either.</summary>
    private static bool IsNoModulesReport(ServiceDescriptor descriptor) =>
        !descriptor.IsKeyedService && descriptor.ImplementationType?.FullName == "Microsoft.Extensions.Hosting.FusionModulesHostApplicationBuilderExtensions+NoModulesReport";

    private static ProbeService Describe(ServiceDescriptor descriptor)
    {
        var service = new ProbeService
        {
            ServiceType = TypeNames.Of(descriptor.ServiceType),
            ServiceAssembly = descriptor.ServiceType.Assembly.GetName().Name,
            Lifetime = descriptor.Lifetime.ToString(),
        };

        var (implementationType, instance, factory) = TypeNames.Implementation(descriptor);
        service.Key = descriptor.IsKeyedService ? descriptor.ServiceKey?.ToString() : null;

        if (implementationType is not null)
        {
            service.Implementation = "type";
        }
        else if (instance is not null)
        {
            service.Implementation = "instance";
            implementationType = instance.GetType();
        }
        else if (factory is not null)
        {
            service.Implementation = "factory";
            var method = factory.Method;
            service.Factory = $"{TypeNames.Of(TypeNames.Outermost(method.DeclaringType))}.{method.Name}";
            if (method.ReturnType != typeof(object) && method.ReturnType != descriptor.ServiceType)
            {
                implementationType = method.ReturnType;
            }

            service.Assembly = method.DeclaringType?.Assembly.GetName().Name;
        }

        if (implementationType is not null)
        {
            service.ImplementationType = TypeNames.Of(implementationType);
            service.Assembly ??= implementationType.Assembly.GetName().Name;
        }

        if (descriptor.Lifetime == ServiceLifetime.Singleton && (instance ?? factory?.Target) is { } holder &&
            service.Assembly is { } made && !made.StartsWith("System", StringComparison.Ordinal) && !made.StartsWith("Microsoft.", StringComparison.Ordinal) &&
            HeldValues.Of(holder, instance is null ? factory?.Method : null) is { Count: > 0 } values)
        {
            service.Values = HeldValues.Describe(values.Select(value => (value.Name, Cut(Secrets.Mask(value.Name, value.Value) ?? ""))));
        }

        return service;
    }

    /// <summary>A held value as the inventory writes it: one line, at most 60 characters.</summary>
    private static string Cut(string value)
    {
        value = value.ReplaceLineEndings(" ");
        return value.Length > 60 ? value[..57] + "..." : value;
    }

    private static bool Touches(ServiceDescriptor descriptor, HashSet<string> application) =>
        TypeNames.Named(descriptor).Any(type => TypeNames.Mentions(type, application));

    internal static List<string>? SplitList(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? null
            : [.. value.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    private sealed class NoopHostLifetime : IHostLifetime
    {
        public Task WaitForStartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}

internal static class TypeNames
{
    /// <summary>A readable name: generic arguments spelled out, no assembly-qualified noise.</summary>
    public static string Of(Type? type)
    {
        if (type is null)
        {
            return "?";
        }

        if (type.IsGenericParameter)
        {
            return type.Name;
        }

        var name = type.FullName ?? $"{type.Namespace}.{type.Name}";
        if (!type.IsGenericType)
        {
            return name.Replace('+', '.');
        }

        var tick = name.IndexOf('`');
        var bare = (tick < 0 ? name : name[..tick]).Replace('+', '.');
        var arguments = type.GetGenericArguments();
        return type.IsGenericTypeDefinition
            ? $"{bare}<{new string(',', arguments.Length - 1)}>"
            : $"{bare}<{string.Join(", ", arguments.Select(Of))}>";
    }

    /// <summary>The type a closure or a local function's display class is nested in.</summary>
    public static Type? Outermost(Type? type)
    {
        while (type?.DeclaringType is not null && type.Name.Contains('<'))
        {
            type = type.DeclaringType;
        }

        return type;
    }

    public static bool Mentions(Type? type, HashSet<string> assemblies) => AssembliesOf(type).Any(assemblies.Contains);

    /// <summary>A type and its base types, the type first; none for null.</summary>
    public static IEnumerable<Type> Bases(Type? type)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            yield return current;
        }
    }

    /// <summary>The assembly of a type and those of its generic arguments, by name.</summary>
    public static IEnumerable<string> AssembliesOf(Type? type)
    {
        if (type is null)
        {
            yield break;
        }

        yield return type.Assembly.GetName().Name ?? "";
        if (type.IsGenericType && !type.IsGenericTypeDefinition)
        {
            foreach (var name in type.GetGenericArguments().SelectMany(AssembliesOf))
            {
                yield return name;
            }
        }
    }

    /// <summary>What a registration is implemented by — a type, an instance or a factory — keyed or not.</summary>
    public static (Type? Type, object? Instance, Delegate? Factory) Implementation(ServiceDescriptor descriptor) => descriptor.IsKeyedService
        ? (descriptor.KeyedImplementationType, descriptor.KeyedImplementationInstance, descriptor.KeyedImplementationFactory)
        : (descriptor.ImplementationType, descriptor.ImplementationInstance, descriptor.ImplementationFactory);

    /// <summary>The types a registration names: its service type, and its implementation's type, its instance's or its factory's declaring type.</summary>
    public static IEnumerable<Type?> Named(ServiceDescriptor descriptor)
    {
        var (type, instance, factory) = Implementation(descriptor);
        return [descriptor.ServiceType, type, instance?.GetType(), factory?.Method.DeclaringType];
    }
}

internal static class HostServices
{
    /// <summary>
    /// The container of a host HostFactoryResolver captured, by its Services property — the lookup
    /// HostFactoryResolver.GetServiceProvider makes, private in a file kept as copied. By reflection,
    /// because the host's IHost may be another version of the interface than the probe's.
    /// </summary>
    public static IServiceProvider? Of(object? host) => host?.GetType().GetProperty("Services")?.GetValue(host) as IServiceProvider;
}
