using System.Collections;
using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Routing;

namespace FusionModules.Tool.Probe;

/// <summary>
/// The pipeline and the endpoints, for <see cref="StatementMarks"/> and for the pipeline's order:
/// read by reflection on ASP.NET Core's own fields — the application builder's middleware list, a
/// route source's entries — none of which is public, all of which only grow.
/// </summary>
internal static class WebMarks
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private static readonly Dictionary<IList, int> Components = new(ReferenceEqualityComparer.Instance);
    private static readonly Dictionary<object, int> Entries = new(ReferenceEqualityComparer.Instance);
    private static readonly HashSet<object> Sources = new(ReferenceEqualityComparer.Instance);

    /// <summary>The middleware list a mark saw last: a Startup's, whose application builder nothing else leads to.</summary>
    private static IList? lastComponents;

    public static void Read(object value, StatementMarks.Mark mark)
    {
        if (ComponentsOf(value) is { } components)
        {
            lastComponents = components;
            var from = Components.GetValueOrDefault(components);
            for (var i = from; i < components.Count; i++)
            {
                if (components[i] is { } component)
                {
                    mark.Middleware.Add(component);
                }
            }

            Components[components] = components.Count;
        }

        var routes = value as IEndpointRouteBuilder
                     ?? ((value as IApplicationBuilder)?.Properties.TryGetValue("__EndpointRouteBuilder", out var inner) == true ? inner as IEndpointRouteBuilder : null);
        if (routes is not null)
        {
            foreach (var source in Leaves(routes.DataSources, 0))
            {
                Read(source, mark);
            }
        }
    }

    private static void Read(EndpointDataSource source, StatementMarks.Mark mark)
    {
        if (source.GetType().GetField("_routeEntries", Instance)?.GetValue(source) is IList entries)
        {
            var from = Entries.GetValueOrDefault(source);
            for (var i = from; i < entries.Count; i++)
            {
                var entry = entries[i]!;
                var type = entry.GetType();
                var handler = (type.GetProperty("RouteHandler", Instance)?.GetValue(entry) ?? type.GetField("RouteHandler", Instance)?.GetValue(entry)) as Delegate;
                var pattern = (type.GetProperty("RoutePattern", Instance)?.GetValue(entry) ?? type.GetField("RoutePattern", Instance)?.GetValue(entry)) as Microsoft.AspNetCore.Routing.Patterns.RoutePattern;
                mark.Routes.Add((source, i, handler?.Method, pattern?.RawText));
            }

            Entries[source] = entries.Count;
        }
        else if (Sources.Add(source))
        {
            mark.Sources.Add(source);
        }
    }

    /// <summary>
    /// A route group's source holds the group's builder, whose sources hold the entries; a
    /// decorator — Asp.Versioning's — holds the source it decorates.
    /// </summary>
    private static IEnumerable<EndpointDataSource> Leaves(IEnumerable<EndpointDataSource> sources, int depth)
    {
        foreach (var source in sources.ToList())
        {
            var values = depth < 8 ? source.GetType().GetFields(Instance).Select(field => field.GetValue(source)).ToList() : [];
            if (values.OfType<IEndpointRouteBuilder>().FirstOrDefault() is { } group)
            {
                foreach (var leaf in Leaves(group.DataSources, depth + 1))
                {
                    yield return leaf;
                }
            }
            else if (values.OfType<EndpointDataSource>().Where(inner => !ReferenceEquals(inner, source)).ToList() is { Count: > 0 } decorated)
            {
                foreach (var leaf in Leaves(decorated, depth + 1))
                {
                    yield return leaf;
                }
            }
            else
            {
                yield return source;
            }
        }
    }

    /// <summary>The middleware list of a WebApplication or an application builder.</summary>
    private static IList? ComponentsOf(object? value)
    {
        if (value?.GetType().FullName == "Microsoft.AspNetCore.Builder.WebApplication")
        {
            value = value.GetType().GetProperty("ApplicationBuilder", Instance)?.GetValue(value);
        }

        return value is IApplicationBuilder ? value.GetType().GetField("_components", Instance)?.GetValue(value) as IList : null;
    }

    /// <summary>The application's pipeline in order, described; null when no application builder was seen.</summary>
    public static (List<string> Names, IList Components)? Pipeline(object? application)
    {
        var components = ComponentsOf(application) ?? lastComponents;
        if (components is null)
        {
            return null;
        }

        var names = new List<string>();
        foreach (var component in components)
        {
            names.Add(Describe(component, 0) ?? "?");
        }

        return (names, components);
    }

    /// <summary>
    /// A middleware by its type, when the delegate closes over it — UseMiddleware does — else by
    /// the method it runs, or the delegate it wraps; a lambda by the type it is written in, without
    /// the compiler's numbering, which moves whenever a statement before it does.
    /// </summary>
    private static string? Describe(object? component, int depth)
    {
        if (component is not Delegate @delegate || depth > 3)
        {
            return null;
        }

        if (@delegate.Target is { } target && !(target is Delegate))
        {
            foreach (var field in target.GetType().GetFields(Instance))
            {
                if (field.FieldType == typeof(Type) && field.GetValue(target) is Type type)
                {
                    return TypeNames.Of(type);
                }
            }

            foreach (var field in target.GetType().GetFields(Instance))
            {
                if (field.GetValue(target) is Delegate inner && Describe(inner, depth + 1) is { } described)
                {
                    return described;
                }
            }

            var text = target.ToString();
            if (!string.IsNullOrEmpty(text) && text != target.GetType().ToString() && !target.GetType().Name.Contains('<'))
            {
                return text;
            }
        }

        var method = @delegate.Method;
        var owner = TypeNames.Outermost(method.DeclaringType);
        return method.Name.Contains('<') || owner != method.DeclaringType
            ? $"{TypeNames.Of(owner)} (lambda)"
            : $"{TypeNames.Of(owner)}.{method.Name}";
    }

    public static void Resolve(List<StatementMarks.Mark> marks, List<ProbeStatement> statements, ProbeOutput result)
    {
        if (result.Pipeline is not null && PipelineComponents is { } components)
        {
            var index = new Dictionary<object, int>(ReferenceEqualityComparer.Instance);
            for (var i = 0; i < components.Count; i++)
            {
                index.TryAdd(components[i]!, i);
            }

            for (var m = 0; m < marks.Count; m++)
            {
                foreach (var component in marks[m].Middleware)
                {
                    if (index.TryGetValue(component, out var i) && i < result.Pipeline.Count)
                    {
                        (statements[m].Middleware ??= []).Add(i);
                    }
                }
            }
        }

        if (result.Endpoints is null)
        {
            return;
        }

        for (var m = 0; m < marks.Count; m++)
        {
            foreach (var source in marks[m].Sources)
            {
                (statements[m].Sources ??= []).Add(TypeNames.Of(source.GetType()));
            }
        }

        // A source that is not a list of route entries — MVC's, pages', components', static
        // assets' — builds its endpoints once: the pipeline's are the same objects.
        var bySource = new Dictionary<Endpoint, int>(ReferenceEqualityComparer.Instance);
        for (var m = 0; m < marks.Count; m++)
        {
            foreach (var source in marks[m].Sources.OfType<EndpointDataSource>())
            {
                try
                {
                    foreach (var endpoint in source.Endpoints)
                    {
                        bySource.TryAdd(endpoint, m);
                    }
                }
                catch
                {
                    // A source that cannot list them now is matched by kind below.
                }
            }
        }

        for (var i = 0; i < result.Endpoints.Count; i++)
        {
            if (result.Endpoints[i].Origin is Endpoint endpoint &&
                (Statement(endpoint, marks) ?? (bySource.TryGetValue(endpoint, out var found) ? found : ByKind(endpoint, marks))) is { } m)
            {
                (statements[m].Endpoints ??= []).Add(i);
            }
        }

        // A source attributed endpoint by endpoint is not one left over.
        foreach (var statement in statements.Where(statement => statement.Sources is not null && statement.Endpoints is not null))
        {
            statement.Sources = null;
        }
    }

    /// <summary>The components the pipeline was read from, kept for <see cref="Resolve"/>.</summary>
    public static IList? PipelineComponents { get; set; }

    /// <summary>
    /// Which mark added the endpoint: the route entry whose handler it runs, else whose pattern its
    /// route ends with — a group adds its prefix — else the source MVC, pages or components map from.
    /// </summary>
    private static int? Statement(Endpoint endpoint, List<StatementMarks.Mark> marks)
    {
        var route = (endpoint as RouteEndpoint)?.RoutePattern.RawText?.Trim('/') ?? "";
        var method = endpoint.Metadata.GetMetadata<MethodInfo>();
        int? byPattern = null;
        var patterns = 0;
        for (var m = 0; m < marks.Count; m++)
        {
            foreach (var entry in marks[m].Routes)
            {
                var matches = entry.Pattern is { } pattern && route.EndsWith(pattern.Trim('/'), StringComparison.OrdinalIgnoreCase);
                if (method is not null && Equals(entry.Handler, method) && (matches || entry.Pattern is null))
                {
                    return m;
                }

                if (matches && entry.Pattern!.Trim('/').Length > 0)
                {
                    byPattern ??= m;
                    patterns++;
                }
            }
        }

        return patterns > 0 ? byPattern : null;
    }

    /// <summary>The last resort: the one source MVC's controllers or pages come from, or the only source there is.</summary>
    private static int? ByKind(Endpoint endpoint, List<StatementMarks.Mark> marks)
    {
        var kind = endpoint.Metadata.GetMetadata<ControllerActionDescriptor>() is not null ? "Controller"
            : endpoint.Metadata.GetMetadata<PageActionDescriptor>() is not null ? "Page"
            : null;
        for (var m = 0; m < marks.Count; m++)
        {
            if (marks[m].Sources.Any(source => kind is null
                    ? marks[m].Sources.Count == 1 && marks.Sum(mark => mark.Sources.Count) == 1
                    : source.GetType().Name.Contains(kind, StringComparison.Ordinal)))
            {
                return m;
            }
        }

        return null;
    }
}
