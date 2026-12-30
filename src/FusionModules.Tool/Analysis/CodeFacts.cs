using FusionModules.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FusionModules.Tool;

/// <summary>What a type is to an application that is put together.</summary>
internal enum HostingRole
{
    /// <summary>The service collection.</summary>
    Services,

    /// <summary>The configuration, or its builder.</summary>
    Configuration,

    /// <summary>The application or its endpoints.</summary>
    App,

    /// <summary>The host's builder, or one that adds to its services.</summary>
    Builder,
}

/// <summary>
/// What the source says about a symbol, by the framework's own names: where requests, messages and
/// timers come in, and what a generator or dotnet ef wrote.
/// </summary>
internal static class CodeFacts
{
    private static readonly HashSet<string> FilterInterfaces = new(StringComparer.Ordinal)
    {
        "IActionFilter", "IAsyncActionFilter", "IResultFilter", "IAsyncResultFilter", "IAlwaysRunResultFilter", "IAsyncAlwaysRunResultFilter",
        "IExceptionFilter", "IAsyncExceptionFilter", "IAuthorizationFilter", "IAsyncAuthorizationFilter", "IResourceFilter", "IAsyncResourceFilter",
        "IPageFilter", "IAsyncPageFilter", "IEndpointFilter",
    };

    /// <summary>The same for the symbol in source and the one another compilation sees: the assembly, because two programs' top-level <c>Program</c> would otherwise be one.</summary>
    public static string Id(ISymbol symbol) =>
        $"{symbol.ContainingAssembly?.Name}|{symbol.GetDocumentationCommentId() ?? $"{symbol.Kind}:{symbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)}"}";

    /// <summary>Whether the type's namespace and metadata name are <paramref name="metadataName"/>, compared from the end, so that no name is built for each type asked.</summary>
    public static bool HasMetadataName(ITypeSymbol type, string metadataName)
    {
        var name = type.MetadataName;
        if (!metadataName.EndsWith(name, StringComparison.Ordinal))
        {
            return false;
        }

        var end = metadataName.Length - name.Length;
        for (var ns = type.ContainingNamespace; ns is { IsGlobalNamespace: false }; ns = ns.ContainingNamespace)
        {
            // A dot, and then the namespace's own name.
            if (end == 0 || metadataName[end - 1] != '.' || end - 1 < ns.Name.Length || !metadataName.AsSpan(end - 1 - ns.Name.Length, ns.Name.Length).SequenceEqual(ns.Name))
            {
                return false;
            }

            end -= 1 + ns.Name.Length;
        }

        return end == 0;
    }

    public static bool DerivesFrom(INamedTypeSymbol type, string metadataName)
    {
        for (var current = type.BaseType; current is not null; current = current.BaseType)
        {
            if (HasMetadataName(current.OriginalDefinition, metadataName))
            {
                return true;
            }
        }

        return false;
    }

    public static bool Implements(INamedTypeSymbol type, string metadataName) =>
        type.AllInterfaces.Any(i => HasMetadataName(i.OriginalDefinition, metadataName));

    /// <summary>What kind of entry a declared method is, if any.</summary>
    public static string? EntryOf(IMethodSymbol method)
    {
        var type = method.ContainingType;
        if (method.MethodKind != MethodKind.Ordinary || type is null)
        {
            return null;
        }

        // An Azure Function is called by the Functions host, from its trigger: the in-process model's methods are static as often as not.
        if (IsFunction(method))
        {
            return "function";
        }

        if (ByWolverine(method) is { } wolverine)
        {
            return wolverine;
        }

        if (method.IsStatic)
        {
            return null;
        }

        var isPublic = method.DeclaredAccessibility == Accessibility.Public;
        if (isPublic && IsController(type) && !method.GetAttributes().Any(a => a.AttributeClass?.Name == "NonActionAttribute"))
        {
            return "endpoint";
        }

        // FastEndpoints calls the handler of the endpoint's class; what it maps is in Configure, not in a Map call.
        if (method.IsOverride && method.Name is "HandleAsync" or "ExecuteAsync" && DerivesFrom(type, "FastEndpoints.BaseEndpoint"))
        {
            return "endpoint";
        }

        if (isPublic && (DerivesFrom(type, "Microsoft.AspNetCore.SignalR.Hub") || DerivesFrom(type, "Microsoft.AspNetCore.SignalR.Hub`1")))
        {
            return "hub";
        }

        if (IsPage(type) && method.Name.StartsWith("On", StringComparison.Ordinal))
        {
            return "page";
        }

        // A gRPC service overrides the methods of the base the proto compiler generated.
        if (method.IsOverride && type.BaseType?.GetAttributes().Any(a => a.AttributeClass?.Name == "BindServiceMethodAttribute") == true)
        {
            return "grpc";
        }

        if (method.Name is "ExecuteAsync" or "StartAsync" && IsHosted(type))
        {
            return "hosted";
        }

        // Quartz calls a job by its schedule.
        if (method.Name == "Execute" && Implements(type, "Quartz.IJob"))
        {
            return "hosted";
        }

        if (method.Name is "Handle" or "HandleAsync" or "Consume" or "ConsumeAsync" && type.AllInterfaces.Any(IsEventHandler))
        {
            return "event";
        }

        // CAP finds a subscriber by its attribute.
        if (method.GetAttributes().Any(a => a.AttributeClass?.Name == "CapSubscribeAttribute"))
        {
            return "event";
        }

        return null;
    }

    /// <summary>
    /// What Wolverine finds with no interface: a method with its [WolverineGet] and the like, and a public Handle or Consume,
    /// static or not, of a public class named …Handler or …Consumer in an assembly that references it.
    /// </summary>
    private static string? ByWolverine(IMethodSymbol method)
    {
        if (method.GetAttributes().Any(a => a.AttributeClass is { } attribute && attribute.Name.StartsWith("Wolverine", StringComparison.Ordinal) && DerivesFrom(attribute, "Wolverine.Http.WolverineHttpMethodAttribute")))
        {
            return "endpoint";
        }

        return method is { DeclaredAccessibility: Accessibility.Public, Parameters.Length: > 0, Name: "Handle" or "HandleAsync" or "Handles" or "HandlesAsync" or "Consume" or "ConsumeAsync" or "Consumes" or "ConsumesAsync" }
            && (method.ContainingType.Name.EndsWith("Handler", StringComparison.Ordinal) || method.ContainingType.Name.EndsWith("Consumer", StringComparison.Ordinal))
            && method.ContainingType is { DeclaredAccessibility: Accessibility.Public, IsAbstract: false } or { DeclaredAccessibility: Accessibility.Public, IsStatic: true }
            && method.ContainingModule.ReferencedAssemblies.Any(a => a.Name == "Wolverine")
            ? "event"
            : null;
    }

    /// <summary>A method of the Functions SDKs' <c>[Function]</c> (isolated worker) or <c>[FunctionName]</c> (in-process).</summary>
    public static bool IsFunction(IMethodSymbol method) =>
        method.GetAttributes().Any(a => a.AttributeClass is { Name: "FunctionAttribute" or "FunctionNameAttribute" } attribute
            && attribute.ContainingNamespace?.ToDisplayString() is "Microsoft.Azure.Functions.Worker" or "Microsoft.Azure.WebJobs");

    /// <summary>
    /// A method the event of a control calls: <c>(object sender, SomeEventArgs e)</c>, instance, with nothing to return. Of a client
    /// application's types only: elsewhere a method of this shape is a method like any other.
    /// </summary>
    public static string? UiHandlerOf(IMethodSymbol method) =>
        method is { MethodKind: MethodKind.Ordinary, IsStatic: false, IsAbstract: false, Parameters: [{ Type.SpecialType: SpecialType.System_Object }, { Type: INamedTypeSymbol arguments }] }
            && (method.ReturnsVoid || method.ReturnType.Name == "Task")
            && (HasMetadataName(arguments, "System.EventArgs") || DerivesFrom(arguments, "System.EventArgs"))
            ? "ui-handler"
            : null;

    /// <summary>
    /// A method given the framework's service collection, application or a builder of them: a Startup's, an Add… or a Map… of the
    /// solution's. A configuration alone is read by any code.
    /// </summary>
    public static bool PutsTogether(IMethodSymbol method) => method.MethodKind == MethodKind.Ordinary &&
        (method.Parameters.Any(p => Composes(p.Type)) || (method.ContainingType?.ExtensionParameter is { } receiver && Composes(receiver.Type)));

    private static bool Composes(ITypeSymbol type) => HostingRoleOf(type) is not (null or HostingRole.Configuration);

    /// <summary>
    /// What a type is to an application that is put together, or null: a TagBuilder, a QueryBuilder or EF Core's ModelBuilder builds
    /// something else, and Serilog's LoggerConfiguration or an entity's is none of the application's.
    /// </summary>
    public static HostingRole? HostingRoleOf(ITypeSymbol? type) => type switch
    {
        ITypeParameterSymbol parameter => parameter.ConstraintTypes.Select(HostingRoleOf).FirstOrDefault(role => role is not null),
        INamedTypeSymbol named => Composing.FirstOrDefault(known => IsKnown(named, known.Type)).Role ?? (HoldsServices(named) ? HostingRole.Builder : null),
        _ => null,
    };

    /// <summary>The type, one that derives from it or implements it, or, of a package that is not restored, its name.</summary>
    private static bool IsKnown(INamedTypeSymbol type, string known) =>
        HasMetadataName(type, known) || DerivesFrom(type, known) || Implements(type, known) ||
        (type.TypeKind == TypeKind.Error && known.EndsWith("." + type.Name, StringComparison.Ordinal));

    /// <summary>The builder of a part of the application adds to its services: IMvcBuilder, AuthenticationBuilder, IHealthChecksBuilder, one of the solution's own.</summary>
    private static bool HoldsServices(INamedTypeSymbol type)
    {
        if (!type.Name.EndsWith("Builder", StringComparison.Ordinal))
        {
            return false;
        }

        for (var next = type; next is not null; next = next.BaseType)
        {
            if (Has(next))
            {
                return true;
            }
        }

        return type.AllInterfaces.Any(Has);

        static bool Has(INamedTypeSymbol type) => type.GetMembers("Services").OfType<IPropertySymbol>().Any(property => HasMetadataName(property.Type, ServiceCollection));
    }

    private const string ServiceCollection = "Microsoft.Extensions.DependencyInjection.IServiceCollection";

    /// <summary>What an application is put together with: the application before its builders, for WebApplication is a host too.</summary>
    private static readonly (string Type, HostingRole? Role)[] Composing =
    [
        (ServiceCollection, HostingRole.Services),
        ("Microsoft.Extensions.Configuration.IConfiguration", HostingRole.Configuration),
        ("Microsoft.Extensions.Configuration.IConfigurationBuilder", HostingRole.Configuration),
        ("Microsoft.Extensions.Configuration.IConfigurationRoot", HostingRole.Configuration),
        ("Microsoft.Extensions.Configuration.IConfigurationSection", HostingRole.Configuration),
        ("Microsoft.Extensions.Configuration.ConfigurationManager", HostingRole.Configuration),
        ("Microsoft.AspNetCore.Builder.IApplicationBuilder", HostingRole.App),
        ("Microsoft.AspNetCore.Routing.IEndpointRouteBuilder", HostingRole.App),
        ("Microsoft.AspNetCore.Builder.IEndpointConventionBuilder", HostingRole.App),
        ("Microsoft.AspNetCore.Builder.WebApplication", HostingRole.App),
        ("Microsoft.Extensions.Hosting.IHost", HostingRole.App),
        ("Microsoft.AspNetCore.Builder.WebApplicationBuilder", HostingRole.Builder),
        ("Microsoft.AspNetCore.Hosting.IWebHostBuilder", HostingRole.Builder),
        ("Microsoft.Extensions.Hosting.IHostApplicationBuilder", HostingRole.Builder),
        ("Microsoft.Extensions.Hosting.IHostBuilder", HostingRole.Builder),
        ("OpenTelemetry.Trace.TracerProviderBuilder", HostingRole.Builder),
        ("OpenTelemetry.Metrics.MeterProviderBuilder", HostingRole.Builder),
    ];

    public static bool IsController(INamedTypeSymbol type) =>
        DerivesFrom(type, "Microsoft.AspNetCore.Mvc.ControllerBase") ||
        type.GetAttributes().Any(a => a.AttributeClass?.Name is "ApiControllerAttribute" or "ControllerAttribute");

    private static bool IsPage(INamedTypeSymbol type) => DerivesFrom(type, "Microsoft.AspNetCore.Mvc.RazorPages.PageModel");

    /// <summary>
    /// A message handler's interface: MediatR's notifications, MassTransit's consumers, NServiceBus,
    /// and the usual hand-written <c>I…EventHandler&lt;T&gt;</c>. An event is an entry of its own:
    /// the code that publishes it does not reach its handlers, which is what lets two modules talk
    /// through it.
    /// </summary>
    public static bool IsEventHandler(INamedTypeSymbol @interface) =>
        @interface.IsGenericType && (@interface.Name is "INotificationHandler" or "IConsumer" or "IHandleMessages" ||
                                     @interface.Name.EndsWith("EventHandler", StringComparison.Ordinal));

    /// <summary>The request a mediator's handler serves: a request belongs to the use case that sends it.</summary>
    public static ITypeSymbol? RequestOf(IMethodSymbol method)
    {
        if (method.Name is not ("Handle" or "HandleAsync" or "Execute" or "ExecuteAsync") || method.ContainingType is null)
        {
            return null;
        }

        return method.ContainingType.AllInterfaces
            .FirstOrDefault(i => i.IsGenericType && !IsEventHandler(i) && i.Name is "IRequestHandler" or "ICommandHandler" or "IQueryHandler")
            ?.TypeArguments[0];
    }

    /// <summary>A type the pipeline constructs and calls: its construction is the entry.</summary>
    public static string? TypeEntry(INamedTypeSymbol type)
    {
        if (type.IsAbstract || type.TypeKind != TypeKind.Class)
        {
            return null;
        }

        if (DerivesFrom(type, "Microsoft.AspNetCore.Authentication.AuthenticationHandler`1"))
        {
            return "authentication";
        }

        if (Implements(type, "Microsoft.AspNetCore.Diagnostics.IExceptionHandler"))
        {
            return "exception-handler";
        }

        if (Implements(type, "Microsoft.AspNetCore.Http.IMiddleware") || IsConventionalMiddleware(type))
        {
            return "middleware";
        }

        // A Razor page's model is a page filter of its own page, not one of every page. Its handlers are its entries; a page that has none
        // of its own (its base's, or none at all) is one itself.
        if (IsPage(type))
        {
            return "page";
        }

        // MVC's Controller is an action filter of its own actions: its entries are its actions, not a filter (eShop's Quickstart).
        if (!IsController(type) && type.AllInterfaces.Any(i => FilterInterfaces.Contains(i.Name) && i.ContainingNamespace?.ToDisplayString() is "Microsoft.AspNetCore.Mvc.Filters" or "Microsoft.AspNetCore.Http"))
        {
            return "filter";
        }

        if (DerivesFrom(type, "System.Net.Http.DelegatingHandler"))
        {
            return "http-handler";
        }

        if (DerivesFrom(type, "Microsoft.AspNetCore.Components.ComponentBase") && type.GetAttributes().Any(a => a.AttributeClass?.Name == "RouteAttribute"))
        {
            return "component";
        }

        return IsHosted(type) ? "hosted" : null;
    }

    /// <summary>A hosted service, and not the one the generated ValidateModules has to say that no module is loaded: that is no work of the application's.</summary>
    private static bool IsHosted(INamedTypeSymbol type) =>
        Implements(type, "Microsoft.Extensions.Hosting.IHostedService") && type.ContainingType?.Name != ModuleFacts.ValidateModulesClassName;

    /// <summary>A middleware by convention: a constructor taking the next RequestDelegate, and Invoke(HttpContext).</summary>
    public static bool IsConventionalMiddleware(INamedTypeSymbol type) =>
        type.InstanceConstructors.Any(c => c.Parameters.Any(p => p.Type.Name == "RequestDelegate")) &&
        type.GetMembers().OfType<IMethodSymbol>().Any(IsMiddlewareInvoke);

    public static bool IsMiddlewareInvoke(IMethodSymbol method) =>
        method is { Name: "Invoke" or "InvokeAsync", IsStatic: false } && method.Parameters.FirstOrDefault()?.Type.Name == "HttpContext";

    /// <summary>
    /// Types that are not the application's code: what dotnet ef wrote (a migration is a history, not behaviour), and what
    /// stands in for the framework — the compiler's embedded attributes, a polyfill of a type the target lacks
    /// (<c>System.Runtime.CompilerServices.IsExternalInit</c>), the regex generator's helpers. What a generator writes
    /// for the project's own types is code like any other and is not excluded.
    /// </summary>
    public static bool IsExcluded(INamedTypeSymbol type) =>
        IsFrameworkStandIn(type) ||
        DerivesFrom(type, "Microsoft.EntityFrameworkCore.Migrations.Migration") ||
        DerivesFrom(type, "Microsoft.EntityFrameworkCore.Infrastructure.ModelSnapshot");

    /// <summary>
    /// Whether a node is to be read for what it names: all but the model a migration or the snapshot of a context carries (BuildTargetModel,
    /// BuildModel). It is the whole model each time, in calls of EF alone with the entities in strings: of one solution's 249 MB of source
    /// it was 197, and binding it most of an hour. For DescendantNodes, as what to go into; what types it names is <see cref="TypesOfModel"/>.
    /// </summary>
    public static bool IsRead(SyntaxNode node) => node is not MethodDeclarationSyntax
    {
        Identifier.ValueText: "BuildTargetModel" or "BuildModel",
        ParameterList.Parameters: [{ Type: { } type }],
    } method || !method.Modifiers.Any(SyntaxKind.OverrideKeyword) || type is not (SimpleNameSyntax { Identifier.ValueText: "ModelBuilder" } or QualifiedNameSyntax { Right.Identifier.ValueText: "ModelBuilder" });

    /// <summary>
    /// The types such a model names, in order: a property's own type, b.Property&lt;Address&gt;("Address") of a value kept as JSON. Each is looked
    /// up as a type alone, at the method's declaration: asked where it stands, the compiler binds the whole call around it.
    /// </summary>
    public static IEnumerable<INamedTypeSymbol> TypesOfModel(MethodDeclarationSyntax method, SemanticModel model)
    {
        static IEnumerable<INamedTypeSymbol> In(ITypeSymbol? type) => type switch
        {
            IArrayTypeSymbol array => In(array.ElementType),
            INamedTypeSymbol named => [named.OriginalDefinition, .. named.TypeArguments.SelectMany(In)],
            _ => [],
        };

        return method.DescendantNodes()
            .SelectMany(n => n switch { TypeArgumentListSyntax list => (IEnumerable<TypeSyntax>)list.Arguments, TypeOfExpressionSyntax of => [of.Type], _ => [] })
            .Where(t => t is not PredefinedTypeSyntax)
            .DistinctBy(t => t.ToString(), StringComparer.Ordinal)
            .SelectMany(t => In(model.GetSpeculativeTypeInfo(method.ReturnType.SpanStart, t, SpeculativeBindingOption.BindAsTypeOrNamespace).Type));
    }

    private static bool IsFrameworkStandIn(INamedTypeSymbol type)
    {
        var top = type;
        while (top.ContainingType is { } outer)
        {
            top = outer;
        }

        if (top.GetAttributes().Any(a => a.AttributeClass is { Name: "EmbeddedAttribute", ContainingNamespace.Name: "CodeAnalysis" }))
        {
            return true;
        }

        // Not public: a public type of System.* is somebody's extension of the framework, which is code.
        var ns = top.ContainingNamespace.ToDisplayString();
        return top.DeclaredAccessibility != Accessibility.Public &&
               (ns == "System" || ns.StartsWith("System.", StringComparison.Ordinal) || ns == "Microsoft.CodeAnalysis" || ns.StartsWith("Microsoft.CodeAnalysis.", StringComparison.Ordinal));
    }
}
