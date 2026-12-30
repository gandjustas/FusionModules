using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace FusionModules;

/// <summary>
/// Notices two modules registering the same service with different implementations.
/// </summary>
/// <remarks>
/// <para>
/// Before the merge, each service had a container of its own, and an interface could mean one thing
/// in each. After the merge there is one container. For a service resolved as a single instance,
/// the last registration wins without anyone being told, so one module quietly gets the other
/// module's implementation. In eShop this was <c>IIntegrationEventLogService</c>: the Catalog and
/// Ordering outboxes each registered their own, and whichever module loaded first wrote its events
/// through the other's DbContext. The symptom was a "transaction is not associated with the current
/// connection" error a long way from the cause.
/// </para>
/// <para>
/// <c>TryAdd</c> does not fix it. It turns "last wins" into "first wins", and one module still gets
/// the wrong implementation. When the two modules are alternatives — two transports, of which each
/// deployment picks one — what fixes it is the module list: no topology should load both. Otherwise
/// it is a keyed registration, or a service type that belongs to each module. When the type really is consumed as <c>IEnumerable&lt;T&gt;</c>, the overlap is
/// intended, and the contract says so itself: an attribute named <c>MultipleImplementationsAttribute</c>
/// on the type, declared wherever the contract is (see <see cref="IsMarkedMultiple"/>). The allow-list
/// in configuration is for types the application does not own.
/// </para>
/// <para>
/// This is checked at runtime because the registrations that collide are often made inside library
/// extension methods, which no analyzer sees, and because only the running host knows which
/// modules a topology puts together.
/// </para>
/// </remarks>
internal static class ServiceCollisions
{
    /// <summary>
    /// Fails startup on a collision.
    /// </summary>
    /// <remarks>
    /// There is no switch to make it a warning. Every collision a host has to live with has a name,
    /// and naming it in <see cref="TopologyConventions.AllowedServiceCollisionsKey"/> answers for that
    /// type and no other; a switch would answer for every type, including the ones a later change
    /// would add.
    /// </remarks>
    /// <returns>
    /// The service types several modules register with different implementations on purpose —
    /// marked on the contract or allowed in configuration — for the startup report.
    /// </returns>
    public static IReadOnlyList<string> Check(IReadOnlyList<ModuleRegistration> added, IReadOnlySet<string> allowed, IConfiguration configuration, IReadOnlySet<string>? solution = null, IReadOnlySet<string>? recorded = null)
    {
        var (collisions, shared) = Find(added, allowed, solution, recorded);

        return collisions.Count == 0
            ? shared
            : throw new InvalidOperationException(Describe(collisions, TypeNames.ReadList(configuration, TopologyConventions.AlternativeServicesKey)));
    }

    /// <summary>
    /// The solution's assemblies as the host's build listed them (<see cref="TopologyConventions.SolutionAssembliesKey"/>
    /// on the application's assembly), with the modules' own; null where the build listed none — a
    /// host built without FusionModules' targets — and then every registration counts.
    /// </summary>
    internal static IReadOnlySet<string>? SolutionAssemblies(string? application, IReadOnlyList<ModuleRegistration> added)
    {
        if (string.IsNullOrEmpty(application))
        {
            return null;
        }

        System.Reflection.Assembly host;
        try
        {
            host = System.Reflection.Assembly.Load(new System.Reflection.AssemblyName(application));
        }
        catch (Exception exception) when (exception is IOException or BadImageFormatException or ArgumentException)
        {
            return null;
        }

        var listed = host.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), inherit: false)
            .OfType<System.Reflection.AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == TopologyConventions.SolutionAssembliesKey)?.Value;
        if (listed is null)
        {
            return null;
        }

        var solution = new HashSet<string>(listed.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), StringComparer.OrdinalIgnoreCase) { application };
        solution.UnionWith(added.Select(entry => entry.Assembly.GetName().Name).OfType<string>());
        return solution;
    }

    /// <summary>
    /// A registration only a package made: the service type and every implementation — a type, a ready
    /// object's type or a factory's method — from assemblies not the solution's (rule 11); a ready object only
    /// where no record of the solution's code registers its service. Each module
    /// calls the package, and the package registers its own: not the solution's code, not a collision.
    /// A package's type with the solution's implementation or factory is the solution's registration.
    /// </summary>
    private static bool PackageMade(Type serviceType, IEnumerable<Registered> implementations, IReadOnlySet<string> solution)
    {
        static string? AssemblyOf(object key) => key switch
        {
            Type type => type.Assembly.GetName().Name,
            System.Reflection.MethodInfo method => method.DeclaringType?.Assembly.GetName().Name,
            _ => null,
        };

        return AssemblyOf(serviceType) is { } service && !solution.Contains(service) &&
               implementations.All(implementation => AssemblyOf(implementation.Key) is { } assembly && !solution.Contains(assembly));
    }

    /// <summary>
    /// The service types the solution's code registers, by identity (<see cref="Identity"/>), as the
    /// modules' records have them (MOD0014's: <c>ModuleRegistrationAttribute</c>, which the package's
    /// generator writes into each module): a module's own, and what a library's method it calls
    /// registers, followed call by call (<c>ModuleCallAttribute</c>) through the libraries' records. A
    /// library built without FusionModules records nothing, and what its methods register is not here.
    /// </summary>
    internal static HashSet<string> Recorded(IReadOnlyList<ModuleRegistration> added)
    {
        var recorded = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Queue<(string From, string To, string ToAssembly)>();
        foreach (var assembly in added.Select(entry => entry.Assembly).Distinct())
        {
            foreach (var (service, _) in Records(assembly, RegistrationAttribute))
            {
                recorded.Add(service);
            }

            foreach (var call in Calls(assembly))
            {
                pending.Enqueue(call);
            }
        }

        var visited = new HashSet<(string, string)>();
        while (pending.Count > 0)
        {
            var call = pending.Dequeue();
            if (!visited.Add((call.ToAssembly, call.To)) || Load(call.ToAssembly) is not { } callee)
            {
                continue;
            }

            foreach (var (service, via) in Records(callee, RegistrationAttribute))
            {
                if (via == call.To)
                {
                    recorded.Add(service);
                }
            }

            foreach (var next in Calls(callee).Where(next => next.From == call.To))
            {
                pending.Enqueue(next);
            }
        }

        return recorded;
    }

    private const string RegistrationAttribute = "ModuleRegistrationAttribute";

    private const string GeneratedNamespace = "FusionModules.Generated.";

    /// <summary>A registration record's service identity and the method it is written in (empty in a 0.4 record).</summary>
    private static IEnumerable<(string Service, string Via)> Records(System.Reflection.Assembly assembly, string name) =>
        Attributes(assembly, name)
            .Where(arguments => arguments.Count is 5 or 6)
            .Select(arguments => (arguments[1], arguments.Count > 5 ? arguments[5] : ""));

    private static IEnumerable<(string From, string To, string ToAssembly)> Calls(System.Reflection.Assembly assembly) =>
        Attributes(assembly, "ModuleCallAttribute")
            .Where(arguments => arguments.Count == 3)
            .Select(arguments => (arguments[0], arguments[1], arguments[2]));

    /// <summary>The string arguments of an assembly's generated attributes of a name, matched by name and namespace: each module declares its own.</summary>
    private static IEnumerable<IReadOnlyList<string>> Attributes(System.Reflection.Assembly assembly, string name)
    {
        IList<System.Reflection.CustomAttributeData> attributes;
        try
        {
            attributes = assembly.GetCustomAttributesData();
        }
        catch (Exception exception) when (exception is IOException or TypeLoadException or BadImageFormatException)
        {
            yield break;
        }

        foreach (var attribute in attributes)
        {
            if (attribute.AttributeType.Name == name &&
                attribute.AttributeType.Namespace?.StartsWith(GeneratedNamespace, StringComparison.Ordinal) == true &&
                attribute.ConstructorArguments.All(argument => argument.Value is string))
            {
                yield return [.. attribute.ConstructorArguments.Select(argument => (string)argument.Value!)];
            }
        }
    }

    private static System.Reflection.Assembly? Load(string name)
    {
        try
        {
            return System.Reflection.Assembly.Load(new System.Reflection.AssemblyName(name));
        }
        catch (Exception exception) when (exception is IOException or BadImageFormatException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// A type's identity as the module's records write it: its full name and its assembly's, and so
    /// for each generic argument — <c>Shop.IRepository`1[[Shop.Order, Shop]], Shop</c>.
    /// </summary>
    internal static string Identity(Type type) => type switch
    {
        { IsArray: true } => Identity(type.GetElementType()!) + "[]",
        { IsGenericType: true, IsGenericTypeDefinition: false } =>
            $"{type.GetGenericTypeDefinition().FullName}[{string.Join(",", type.GetGenericArguments().Select(argument => "[" + Identity(argument) + "]"))}], {type.Assembly.GetName().Name}",
        _ => $"{type.FullName}, {type.Assembly.GetName().Name}",
    };

    private static (List<Collision> Collisions, List<string> Shared) Find(IReadOnlyList<ModuleRegistration> added, IReadOnlySet<string> allowed, IReadOnlySet<string>? solution = null, IReadOnlySet<string>? recorded = null)
    {
        var collisions = new List<Collision>();
        var shared = new List<string>();

        var candidates = added
            .Where(entry => !IsFrameworkContract(entry.Descriptor.ServiceType) || !IsSequenceByDesign(entry.Descriptor.ServiceType))
            .GroupBy(entry => (entry.Descriptor.ServiceType, Key: GetKey(entry.Descriptor)));
        foreach (var group in candidates)
        {
            var serviceType = group.Key.ServiceType;

            // A framework contract counts only where the solution's own method makes each module's
            // singleton with other values (arcade's IDataProtector, CreateProtector(Purpose(game))).
            if (IsFrameworkContract(serviceType))
            {
                if (solution is not null && group.Select(entry => entry.Module).Distinct(StringComparer.Ordinal).Skip(1).Any() &&
                    !TypeNames.Matches(serviceType, allowed) && OtherArguments(group, solution) is { } framework)
                {
                    collisions.Add(new Collision(serviceType, group.Key.Key, framework, Arguments: true));
                }

                continue;
            }

            // The same implementation registered by two modules is redundant rather than wrong:
            // whichever wins, every module gets what it asked for. "The same" is the same type, not
            // the same name: two modules' own Calculator classes are two implementations, and
            // comparing names let dotnext-2026's Local and RemoteGrpc transports start together.
            var byModule = group
                .GroupBy(entry => entry.Module, StringComparer.Ordinal)
                .Select(perModule => (Module: perModule.Key, Implementations: perModule.Select(e => Implementation(e.Descriptor)).ToList()))
                .ToList();

            var first = byModule[0].Implementations.Select(i => i.Key).ToHashSet();
            if (byModule.Count < 2 || byModule.All(m => first.SetEquals(m.Implementations.Select(i => i.Key))))
            {
                // One method of the solution's, called by each module with other arguments: the same
                // lambda or the same type, but each module's singleton holds its own values, and the
                // container keeps the last (arcade's AddFairRounds(game): IDataProtector, FairGame,
                // IGameHealthChecker). Equal values are a repeat, not a collision (AddServiceDefaults).
                if (byModule.Count > 1 && solution is not null && !IsMarkedMultiple(serviceType) && !TypeNames.Matches(serviceType, allowed) &&
                    OtherArguments(group, solution) is { } arguments)
                {
                    collisions.Add(new Collision(serviceType, group.Key.Key, arguments, Arguments: true));
                }

                continue;
            }

            // A package's own registrations, which each module's call of it made: listed, not a collision.
            // A ready object counts where a line of the solution's code registers its service — the
            // modules' records say so (new MongoClient(...) under AddSingleton<IMongoClient>): which
            // object is the solution's choice. One a package's method makes in each module is the
            // package's: MassTransit's agent and outbox registrations, which it reads as lists. Without
            // records to go by (null), every ready object counts, as before.
            var instances = group.Any(entry => (entry.Descriptor.IsKeyedService ? entry.Descriptor.KeyedImplementationInstance : entry.Descriptor.ImplementationInstance) is not null);
            var solutionsObject = instances && (recorded is null || recorded.Contains(Identity(serviceType)));
            if (solution is not null && !solutionsObject && PackageMade(serviceType, byModule.SelectMany(module => module.Implementations), solution))
            {
                shared.Add($"{TypeNames.Readable(serviceType, full: false)} (a package's, in each module)");
                continue;
            }

            // Judged only once there is an overlap, so that the report names the contracts that
            // are actually shared rather than every type the allow-list happens to mention.
            if (IsMarkedMultiple(serviceType) || TypeNames.Matches(serviceType, allowed))
            {
                shared.Add(TypeNames.Readable(serviceType, full: false));
                continue;
            }

            // Names for the message: short, unless two different implementations would read the same.
            var all = byModule.SelectMany(m => m.Implementations).DistinctBy(i => i.Key).ToList();
            var ambiguous = all.GroupBy(i => i.Name, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
            collisions.Add(new Collision(serviceType, group.Key.Key, byModule
                .Select(m => (m.Module, string.Join(", ", m.Implementations.DistinctBy(i => i.Key).Select(i => ambiguous.Contains(i.Name) ? i.FullName : i.Name))))
                .ToList()));
        }

        return (collisions, shared.Distinct(StringComparer.Ordinal).ToList());
    }

    /// <summary>
    /// Each module's singleton of one service, made by one method of the solution's with values of
    /// each module's — a factory lambda of the solution's code whose captured values differ, or ready
    /// objects of the solution's type that differ — with those values; null when they are the same,
    /// when a module's is not such a singleton, or when nothing tells them apart.
    /// </summary>
    private static List<(string Module, string Implementations)>? OtherArguments(IEnumerable<ModuleRegistration> group, IReadOnlySet<string> solution)
    {
        var made = new List<(string Module, object? Values, string Name, System.Reflection.MethodInfo? Reader)>();
        foreach (var perModule in group.GroupBy(entry => entry.Module, StringComparer.Ordinal))
        {
            var descriptor = perModule.Last().Descriptor;
            if (descriptor.Lifetime != ServiceLifetime.Singleton)
            {
                return null;
            }

            var instance = descriptor.IsKeyedService ? descriptor.KeyedImplementationInstance : descriptor.ImplementationInstance;
            Delegate? factory = descriptor.IsKeyedService ? descriptor.KeyedImplementationFactory : descriptor.ImplementationFactory;
            if (instance is not null && solution.Contains(instance.GetType().Assembly.GetName().Name ?? ""))
            {
                made.Add((perModule.Key, instance, TypeNames.Readable(instance.GetType(), full: false), null));
            }
            else if (factory is { Target: { } target } && factory.Method.DeclaringType?.Assembly.GetName().Name is { } assembly && solution.Contains(assembly))
            {
                made.Add((perModule.Key, target, "factory in " + HeldValues.MethodOf(factory.Method), factory.Method));
            }
            else
            {
                return null;
            }
        }

        var values = made.Select(item => HeldValues.Of(item.Values, item.Reader)).ToList();
        if (values.All(value => value.Count == 0) || values.Skip(1).All(value => value.SequenceEqual(values[0])) ||
            made.Skip(1).All(item => Equals(item.Values, made[0].Values)))
        {
            return null;
        }

        return [.. made.Select((item, index) => (item.Module, $"{item.Name} ({HeldValues.Describe(values[index])})"))];
    }

    /// <summary>
    /// The framework's contracts it consumes as a sequence itself — options' configuration and
    /// validation, hosted services, startup filters, health checks — and those shared by design: never
    /// one module's singleton, whatever values each registration holds.
    /// </summary>
    private static bool IsSequenceByDesign(Type serviceType) =>
        (serviceType.FullName is { } name && TopologyConventions.SharedByDesign.Contains(name)) ||
        serviceType.Namespace is "Microsoft.Extensions.Options" or "Microsoft.Extensions.Hosting" or "Microsoft.AspNetCore.Hosting" or "Microsoft.Extensions.Diagnostics.HealthChecks" ||
        serviceType.IsGenericType;

    private static object? GetKey(ServiceDescriptor descriptor) =>
        descriptor.IsKeyedService ? descriptor.ServiceKey : null;

    /// <summary>
    /// What a descriptor resolves to: a type (its own, or its instance's) or a factory method. The key
    /// is compared — the type or the method itself — and the names are for the message.
    /// </summary>
    private static Registered Implementation(ServiceDescriptor descriptor)
    {
        var type = descriptor.IsKeyedService
            ? descriptor.KeyedImplementationType ?? descriptor.KeyedImplementationInstance?.GetType()
            : descriptor.ImplementationType ?? descriptor.ImplementationInstance?.GetType();
        if (type is not null)
        {
            return new(type, TypeNames.Readable(type, full: false), TypeNames.Readable(type, full: true));
        }

        Delegate? factory = descriptor.IsKeyedService ? descriptor.KeyedImplementationFactory : descriptor.ImplementationFactory;
        return new((object?)factory?.Method ?? "?", FactoryName(factory, full: false), FactoryName(factory, full: true));
    }

    private static string FactoryName(Delegate? factory, bool full) =>
        "factory " + (factory is null ? "?" : $"{TypeNames.Readable(factory.Method.DeclaringType, full)}.{factory.Method.Name}");

    /// <summary>
    /// The framework's own contracts, and the library ones several registrations share by design
    /// (<see cref="TopologyConventions.SharedByDesign"/>): EF Core documents its non-generic
    /// <c>DbContextOptions</c> as ambiguous with two contexts in one container — found migrating
    /// eShop, whose Catalog and Webhooks modules each keep a context.
    /// </summary>
    private static bool IsFrameworkContract(Type serviceType) =>
        IsFrameworkType(serviceType) || (serviceType.FullName is { } name && TopologyConventions.SharedByDesign.Contains(name));

    /// <summary>
    /// Whether the type comes from the framework's own assemblies, whose contracts are registered to
    /// be shared (<see cref="TopologyConventions.IsFrameworkAssembly"/>).
    /// </summary>
    internal static bool IsFrameworkType(Type type) => TopologyConventions.IsFrameworkAssembly(type.Assembly.GetName().Name);

    /// <summary>
    /// Whether the contract declares that several modules implement it, by carrying an attribute
    /// named <c>MultipleImplementationsAttribute</c>, in any namespace.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Matched by name, the way the compiler recognises its own attributes, so that a contracts
    /// library declares a two-line internal attribute instead of referencing this package. A
    /// contracts library is referenced by every module and by the host, and should not drag a
    /// modularity package along with it.
    /// </para>
    /// <para>
    /// It belongs on the contract because that is where the knowledge is. The allow-list in
    /// configuration had to be repeated in every host, test hosts included, and a host that forgot
    /// it refused to start for a reason nobody looking at the contract could see. Found in the
    /// in-process events sample, whose listener contract is implemented by two modules.
    /// </para>
    /// </remarks>
    private static bool IsMarkedMultiple(Type serviceType)
    {
        var declared = serviceType.IsGenericType ? serviceType.GetGenericTypeDefinition() : serviceType;
        return declared.GetCustomAttributesData().Any(attribute => attribute.AttributeType.Name == TopologyConventions.MultipleImplementationsAttributeName);
    }

    private static string Describe(List<Collision> collisions, IReadOnlySet<string> alternatives)
    {
        var text = new StringBuilder();
        text.Append(collisions.Count == 1 ? "Two modules register the same service" : $"Modules register the same services ({collisions.Count})")
            .AppendLine(" with different implementations. Only the last registration is resolved, so a module may be given another module's implementation:");

        foreach (var collision in collisions)
        {
            text.Append("  ").Append(TypeNames.Readable(collision.ServiceType, full: true));
            if (collision.Key is not null)
            {
                text.Append(" [key: ").Append(collision.Key).Append(']');
            }

            text.AppendLine();
            foreach (var (module, implementations) in collision.Registrations)
            {
                text.Append("    ").Append(module).Append(": ").AppendLine(implementations);
            }
        }

        // A contract the host's build lists as implemented by alternatives is known to be one: the
        // build said so, and the message need not ask. Listing it there is not an allowance here —
        // two alternatives loaded together still hand one module the other's implementation. The
        // modules are named by name, not in the order they registered: the lines above show which
        // registered last, and this sentence should read the same whatever HOSTINGSTARTUPASSEMBLIES'
        // order.
        var listed = collisions.Where(collision => TypeNames.Matches(collision.ServiceType, alternatives)).ToList();
        foreach (var collision in listed)
        {
            text.Append(TypeNames.Readable(collision.ServiceType, full: true))
                .Append(" is listed in the host's build as implemented by alternative modules (fusion_modules_allowed_service_collisions): load only one of ")
                .Append(string.Join(", ", collision.Registrations.Select(registration => registration.Module).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)))
                .AppendLine(" in a topology — remove the others from HOSTINGSTARTUPASSEMBLIES.");
        }

        if (listed.Count == collisions.Count)
        {
            return text.ToString().TrimEnd();
        }

        // One method of the solution's, called by each module with its own values: the lines above name
        // the method and the values. Keying, a type of each module's own, or one module's call — not the
        // module list, they are not alternatives.
        if (collisions.Any(collision => collision.Arguments))
        {
            text.AppendLine("Where one method of the solution's registers it in each module with other values (\"factory in M (…)\", or a ready object with its values), each module's call makes its own singleton and the last one wins: register it keyed by the module in M and resolve it so in the module's code, or give each module a type of its own, or call M in one module only.");
        }

        // Alternatives first: two transports, two implementations of one capability, of which a
        // deployment picks one. dotnext-2026's Local and RemoteGrpc transports are such a pair, and
        // the advice that came first — key the registration — was the wrong fix for them.
        text.AppendLine("If these modules are alternatives that no topology should load together, remove one of them from HOSTINGSTARTUPASSEMBLIES.")
            .AppendLine("Otherwise register a keyed service, or a service type of each module's own. TryAdd does not help: first-wins hands a module the wrong implementation just as last-wins does.")
            .Append("If the type is meant to be consumed as IEnumerable<T>, put an attribute named ").Append(TopologyConventions.MultipleImplementationsAttributeName)
            .Append(" on it (declared anywhere; matched by name), or list it under ").Append(TopologyConventions.AllowedServiceCollisionsKey)
            .Append(" when the type is not yours and your own code registers it (a package's own registrations, made in each module, are not counted where the host's build lists the solution's assemblies).");

        return text.ToString();
    }

    private sealed record Collision(Type ServiceType, object? Key, List<(string Module, string Implementations)> Registrations, bool Arguments = false);

    private readonly record struct Registered(object Key, string Name, string FullName);
}
