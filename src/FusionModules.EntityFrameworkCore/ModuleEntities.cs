using System.Reflection;
using Microsoft.EntityFrameworkCore;

namespace FusionModules.EntityFrameworkCore;

/// <summary>
/// What each module a model is composed from configures.
/// </summary>
internal static class ModuleEntities
{
    /// <summary>
    /// A loaded module: its name, the entities it configures, and whether EF Core has anything to look at in it — a
    /// configuration it cannot create is not in the model, and EF Core says so itself.
    /// </summary>
    internal sealed record Module(string Name, IReadOnlyCollection<Type> Entities, bool HasConfigurations);

    /// <summary>A module of the model as reflection sees it.</summary>
    public static Module Of(Assembly assembly)
    {
        var configurations = LoadableTypes(assembly).Where(type => type is { IsAbstract: false, IsGenericTypeDefinition: false } && Configured(type).Any()).ToList();
        return new(
            assembly.GetName().Name ?? string.Empty,
            [.. configurations.Where(type => type.GetConstructor(Constructors, Type.EmptyTypes) is not null).SelectMany(Configured).Distinct()],
            configurations.Count > 0);
    }

    /// <summary>
    /// A type as a reader writes it: <c>IdentityRoleClaim&lt;String&gt;</c> rather than reflection's
    /// <c>IdentityRoleClaim`1</c>.
    /// </summary>
    public static string Readable(Type type)
    {
        if (!type.IsGenericType)
        {
            return type.Name;
        }

        var tick = type.Name.IndexOf('`', StringComparison.Ordinal);
        var name = tick < 0 ? type.Name : type.Name[..tick];
        return name + "<" + string.Join(", ", type.GetGenericArguments().Select(Readable)) + ">";
    }

    /// <summary>
    /// The parameterless constructors EF Core's ApplyConfigurationsFromAssembly calls: a public one, and since EF Core 9 any.
    /// By the version that runs, not the one this package was built with: a net8.0 host may have EF Core 9.
    /// </summary>
    private static readonly BindingFlags Constructors = BindingFlags.Instance | BindingFlags.Public |
        (typeof(ModelBuilder).Assembly.GetName().Version?.Major >= 9 ? BindingFlags.NonPublic : BindingFlags.Default);

    /// <summary>The entities a class is an <see cref="IEntityTypeConfiguration{TEntity}"/> of.</summary>
    private static IEnumerable<Type> Configured(Type type) =>
        type.GetInterfaces()
            .Where(@interface => @interface.IsGenericType && @interface.GetGenericTypeDefinition() == typeof(IEntityTypeConfiguration<>))
            .Select(@interface => @interface.GetGenericArguments()[0]);

    /// <summary>
    /// The assembly's types, or those of them that load: a module with an optional dependency that is
    /// not deployed still has its configurations, and EF Core applies them the same way.
    /// </summary>
    private static IEnumerable<Type> LoadableTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException e)
        {
            return e.Types.OfType<Type>();
        }
    }
}
