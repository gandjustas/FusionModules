using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;

namespace FusionModules.Tool.Probe;

/// <summary>
/// What each statement of the program adds to the host, read from an instrumented build of it: the
/// tool puts a call after every statement of the program's body that hands this the program's
/// builder and application, by an AppDomain slot — the instrumented assembly references nothing of
/// the probe's. Between two marks, what the collection, the pipeline and the route builders gained
/// is the statement's.
/// </summary>
internal static class StatementMarks
{
    /// <summary>The slot the instrumented program reads its callback from.</summary>
    public const string Slot = "FusionModules.Mark";

    private static readonly object Gate = new();
    private static readonly List<Mark> Marks = [];
    private static readonly HashSet<ServiceDescriptor> Seen = new(ReferenceEqualityComparer.Instance);
    private static HashSet<ServiceDescriptor> current = new(ReferenceEqualityComparer.Instance);

    public static bool Enabled { get; private set; }

    public static void Install()
    {
        Enabled = true;
        AppDomain.CurrentDomain.SetData(Slot, new Action<string, object?[]>(OnMark));
    }

    /// <summary>One statement's share.</summary>
    internal sealed class Mark(string id)
    {
        public string Id { get; } = id;

        public List<ServiceDescriptor> Added { get; } = [];

        public int Removed { get; set; }

        public List<object> Middleware { get; } = [];

        public List<(object Source, int Entry, object? Handler, string? Pattern)> Routes { get; } = [];

        public List<object> Sources { get; } = [];
    }

    private static void OnMark(string id, object?[] objects)
    {
        lock (Gate)
        {
            var mark = new Mark(id);
            Marks.Add(mark);
            foreach (var value in objects)
            {
                if (value is null)
                {
                    continue;
                }

                try
                {
                    Read(value, mark);
                }
                catch
                {
                    // The application runs on whatever this could not read.
                }
            }
        }
    }

    private static void Read(object value, Mark mark)
    {
        var services = value as IServiceCollection ?? value.GetType().GetProperty("Services")?.GetValue(value) as IServiceCollection;
        if (services is not null && !services.IsReadOnly)
        {
            var now = new HashSet<ServiceDescriptor>(services, ReferenceEqualityComparer.Instance);
            foreach (var descriptor in services)
            {
                if (Seen.Add(descriptor))
                {
                    mark.Added.Add(descriptor);
                }
            }

            mark.Removed += current.Count(descriptor => !now.Contains(descriptor));
            current = now;
        }

        if (value.GetType().Assembly.GetName().Name?.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal) == true || value.GetType().GetInterface("Microsoft.AspNetCore.Builder.IApplicationBuilder") is not null)
        {
            ReadWeb(value, mark);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ReadWeb(object value, Mark mark) => WebMarks.Read(value, mark);

    /// <summary>
    /// The statements' shares as indexes into what the probe reported: called once the services,
    /// the pipeline and the endpoints are described.
    /// </summary>
    public static void Resolve(ProbeOutput result, IReadOnlyDictionary<ServiceDescriptor, int> services, IReadOnlyDictionary<ServiceDescriptor, int> hosted, IReadOnlyDictionary<ServiceDescriptor, string> framework)
    {
        if (!Enabled)
        {
            return;
        }

        List<Mark> marks;
        lock (Gate)
        {
            marks = [.. Marks];
        }

        var statements = new List<ProbeStatement>();
        foreach (var mark in marks)
        {
            var statement = new ProbeStatement { Id = mark.Id, Removed = mark.Removed > 0 ? mark.Removed : null };
            foreach (var descriptor in mark.Added)
            {
                if (services.TryGetValue(descriptor, out var index))
                {
                    (statement.Services ??= []).Add(index);
                    foreach (var assembly in Assemblies(descriptor))
                    {
                        statement.Application ??= new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                        statement.Application[assembly] = statement.Application.GetValueOrDefault(assembly) + 1;
                    }
                }
                else if (framework.TryGetValue(descriptor, out var assembly))
                {
                    statement.FrameworkServices ??= new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    statement.FrameworkServices[assembly] = statement.FrameworkServices.GetValueOrDefault(assembly) + 1;
                }

                if (hosted.TryGetValue(descriptor, out var hostedIndex))
                {
                    (statement.HostedServices ??= []).Add(hostedIndex);
                }
            }

            statements.Add(statement);
        }

        if (result.Pipeline is not null || result.Endpoints is not null)
        {
            ResolveWeb(marks, statements, result);
        }

        result.Statements = statements;
    }

    /// <summary>The application assemblies a registration names, each once.</summary>
    private static IEnumerable<string> Assemblies(ServiceDescriptor descriptor)
    {
        var found = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var application = ProbeError.ApplicationAssemblies;
        if (application is null)
        {
            return found;
        }

        void Add(Type? type)
        {
            if (type is null)
            {
                return;
            }

            if (type.Assembly.GetName().Name is { } name && application.Contains(name))
            {
                found.Add(name);
            }

            if (type.IsGenericType && !type.IsGenericTypeDefinition)
            {
                foreach (var argument in type.GetGenericArguments())
                {
                    Add(argument);
                }
            }
        }

        Add(descriptor.ServiceType);
        if (descriptor.IsKeyedService)
        {
            Add(descriptor.KeyedImplementationType);
            Add(descriptor.KeyedImplementationInstance?.GetType());
            Add(descriptor.KeyedImplementationFactory?.Method.DeclaringType);
        }
        else
        {
            Add(descriptor.ImplementationType);
            Add(descriptor.ImplementationInstance?.GetType());
            Add(descriptor.ImplementationFactory?.Method.DeclaringType);
        }

        return found;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ResolveWeb(List<Mark> marks, List<ProbeStatement> statements, ProbeOutput result) => WebMarks.Resolve(marks, statements, result);
}
