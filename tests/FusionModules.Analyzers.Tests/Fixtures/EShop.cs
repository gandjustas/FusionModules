namespace FusionModules.Analyzers.Tests.Fixtures;

/// <summary>
/// eShop at <c>ab10e4c</c> (<c>D:\Projects\eShop</c>, the commit the manual migration
/// <c>18f3941..ddb75c6</c> starts from): the programs and the services' own extension methods
/// verbatim; the solution's shared projects with their real signatures and the parts of their
/// bodies a fixture needs; the services' other types as empty declarations. The same at
/// <c>669682e</c>, the base of the trial worktree: the one commit between them removes stored
/// card data and touches none of the files cut here.
/// </summary>
internal static class EShop
{
    /// <summary>The projects every service references, and another program referencing them all, so that they are shared.</summary>
    public static FixtureProject[] Shared =>
    [
        new("eShop.ServiceDefaults", false, [], ("Extensions.cs", """
            namespace eShop.ServiceDefaults;

            public static partial class Extensions
            {
                public static IHostApplicationBuilder AddServiceDefaults(this IHostApplicationBuilder builder)
                {
                    builder.AddBasicServiceDefaults();
                    builder.Services.AddHealthChecks();
                    return builder;
                }

                public static IHostApplicationBuilder AddBasicServiceDefaults(this IHostApplicationBuilder builder) => builder;

                public static WebApplication MapDefaultEndpoints(this WebApplication app)
                {
                    // eShop maps /health and /alive in Development only.
                    if (app.Environment.IsDevelopment())
                    {
                        app.MapGet("/health", () => "Healthy");
                    }

                    return app;
                }

                public static IApplicationBuilder UseDefaultOpenApi(this WebApplication app) => app;

                public static IHostApplicationBuilder AddDefaultOpenApi(this IHostApplicationBuilder builder, IApiVersioningBuilder? apiVersioning = default) => builder;
            }

            public static class AuthenticationExtensions
            {
                public static IServiceCollection AddDefaultAuthentication(this IHostApplicationBuilder builder)
                {
                    var services = builder.Services;
                    services.AddAuthentication("Bearer").AddJwtBearer(options => { });
                    return services;
                }
            }
            """)),
        new("EventBus", false, [], ("EventBus.cs", """
            namespace eShop.EventBus.Events
            {
                public record IntegrationEvent;
            }

            namespace eShop.EventBus.Abstractions
            {
                public interface IEventBusBuilder
                {
                    public IServiceCollection Services { get; }
                }

                public interface IIntegrationEventHandler<in TIntegrationEvent> where TIntegrationEvent : eShop.EventBus.Events.IntegrationEvent { }
            }

            namespace Microsoft.Extensions.DependencyInjection
            {
                using eShop.EventBus.Abstractions;
                using eShop.EventBus.Events;

                public static class EventBusBuilderExtensions
                {
                    public static IEventBusBuilder AddSubscription<T, TH>(this IEventBusBuilder eventBusBuilder)
                        where T : IntegrationEvent
                        where TH : class, IIntegrationEventHandler<T>
                    {
                        return eventBusBuilder;
                    }
                }
            }
            """)),
        new("EventBusRabbitMQ", false, ["EventBus"], ("RabbitMqDependencyInjectionExtensions.cs", """
            using eShop.EventBus.Abstractions;

            namespace Microsoft.Extensions.Hosting;

            public static class RabbitMqDependencyInjectionExtensions
            {
                public static IEventBusBuilder AddRabbitMqEventBus(this IHostApplicationBuilder builder, string connectionName)
                {
                    builder.Services.AddSingleton<IHostedService>(sp => new RabbitMQEventBus());
                    return new EventBusBuilder(builder.Services);
                }

                private sealed class EventBusBuilder(IServiceCollection services) : IEventBusBuilder
                {
                    public IServiceCollection Services => services;
                }
            }

            public sealed class RabbitMQEventBus : IHostedService { }
            """)),
        new("IntegrationEventLogEF", false, [], ("IntegrationEventLogService.cs", """
            namespace eShop.IntegrationEventLogEF.Services;

            public interface IIntegrationEventLogService { }

            public class IntegrationEventLogService<TContext> : IIntegrationEventLogService
                where TContext : Microsoft.EntityFrameworkCore.DbContext { }
            """)),
        new("Basket.API", true, ["eShop.ServiceDefaults", "EventBus", "EventBusRabbitMQ", "IntegrationEventLogEF"], ("Program.cs", """
            using eShop.ServiceDefaults;

            var builder = WebApplication.CreateBuilder(args);
            builder.AddBasicServiceDefaults();
            builder.AddRabbitMqEventBus("eventbus");
            var app = builder.Build();
            app.MapDefaultEndpoints();
            app.Run();
            """)),
    ];

    /// <summary>
    /// <c>src/Shared/MigrateDbContextExtensions.cs</c>, which each service with a database compiles
    /// as its own (a linked file): the registrations, verbatim; the migration itself, trimmed.
    /// </summary>
    public const string MigrateDbContextExtensions = """
        namespace Microsoft.AspNetCore.Hosting;

        internal static class MigrateDbContextExtensions
        {
            private static readonly string ActivitySourceName = "DbMigrations";

            public static IServiceCollection AddMigration<TContext>(this IServiceCollection services)
                where TContext : DbContext
                => services.AddMigration<TContext>((_, _) => Task.CompletedTask);

            public static IServiceCollection AddMigration<TContext>(this IServiceCollection services, Func<TContext, IServiceProvider, Task> seeder)
                where TContext : DbContext
            {
                // Enable migration tracing
                services.AddOpenTelemetry().WithTracing(tracing => tracing.AddSource(ActivitySourceName));

                return services.AddHostedService(sp => new MigrationHostedService<TContext>(sp, seeder));
            }

            public static IServiceCollection AddMigration<TContext, TDbSeeder>(this IServiceCollection services)
                where TContext : DbContext
                where TDbSeeder : class, IDbSeeder<TContext>
            {
                services.AddScoped<IDbSeeder<TContext>, TDbSeeder>();
                return services.AddMigration<TContext>((context, sp) => sp.GetRequiredService<IDbSeeder<TContext>>().SeedAsync(context));
            }

            // Trimmed: MigrateDbContextAsync and the body of the hosted service.
            private class MigrationHostedService<TContext>(IServiceProvider serviceProvider, Func<TContext, IServiceProvider, Task> seeder)
                : BackgroundService where TContext : DbContext
            {
            }
        }

        public interface IDbSeeder<in TContext> where TContext : DbContext
        {
            Task SeedAsync(TContext context);
        }
        """;

    private const string SharedUsings = """
        global using Microsoft.EntityFrameworkCore;
        global using eShop.EventBus.Abstractions;
        global using eShop.EventBus.Events;
        global using eShop.IntegrationEventLogEF.Services;
        global using eShop.ServiceDefaults;
        """;

    /// <summary>
    /// Ordering.API with its Infrastructure project. <c>b0c6dad</c> kept the call of
    /// <c>AddApplicationServices</c> in the module and wrote <c>builder.AddDefaultAuthentication()</c>
    /// into Program.cs, out of the method.
    /// </summary>
    public static FixtureProject[] Ordering =>
    [
        .. Shared,
        new("Ordering.Infrastructure", false, [], ("Types.cs", """
            namespace eShop.Ordering.Infrastructure
            {
                public class OrderingContext : Microsoft.EntityFrameworkCore.DbContext { }

                public interface IBuyerRepository { }

                public interface IOrderRepository { }
            }

            namespace eShop.Ordering.Infrastructure.Repositories
            {
                public class BuyerRepository : eShop.Ordering.Infrastructure.IBuyerRepository { }

                public class OrderRepository : eShop.Ordering.Infrastructure.IOrderRepository { }
            }

            namespace eShop.Ordering.Infrastructure.Idempotency
            {
                public interface IRequestManager { }

                public class RequestManager : IRequestManager { }
            }
            """)),
        new("Ordering.API", true, ["eShop.ServiceDefaults", "EventBus", "EventBusRabbitMQ", "IntegrationEventLogEF", "Ordering.Infrastructure"],
            ("Program.cs", """
                var builder = WebApplication.CreateBuilder(args);

                builder.AddServiceDefaults();
                builder.AddApplicationServices();
                builder.Services.AddProblemDetails();

                var withApiVersioning = builder.Services.AddApiVersioning(options =>
                {
                    // Include "api-supported-versions" and "api-deprecated-versions" headers in all responses
                    options.ReportApiVersions = true;
                });

                builder.AddDefaultOpenApi(withApiVersioning);

                var app = builder.Build();

                app.MapDefaultEndpoints();

                var orders = app.NewVersionedApi("Orders");

                orders.MapOrdersApiV1()
                      .RequireAuthorization();

                app.UseDefaultOpenApi();
                app.Run();
                """),
            ("Extensions/Extensions.cs", """
                using FluentValidation;

                internal static class Extensions
                {
                    public static void AddApplicationServices(this IHostApplicationBuilder builder)
                    {
                        var services = builder.Services;

                        // Add the authentication services to DI
                        builder.AddDefaultAuthentication();

                        // Pooling is disabled because of the following error:
                        // Unhandled exception. System.InvalidOperationException:
                        // The DbContext of type 'OrderingContext' cannot be pooled because it does not have a public constructor accepting a single parameter of type DbContextOptions or has more than one constructor.
                        services.AddDbContext<OrderingContext>(options =>
                        {
                            options.UseNpgsql(builder.Configuration.GetConnectionString("orderingdb"), npgsqlOptions => npgsqlOptions.EnableRetryOnFailure());
                        });
                        // Retries are configured above instead of by Aspire because Aspire.Npgsql.EntityFrameworkCore.PostgreSQL 13.x
                        // references NpgsqlExecutionStrategy, which was removed in Npgsql.EntityFrameworkCore.PostgreSQL 11.
                        builder.EnrichNpgsqlDbContext<OrderingContext>(settings => settings.DisableRetry = true);

                        services.AddMigration<OrderingContext, OrderingContextSeed>();

                        // Add the integration services that consume the DbContext
                        services.AddTransient<IIntegrationEventLogService, IntegrationEventLogService<OrderingContext>>();

                        services.AddTransient<IOrderingIntegrationEventService, OrderingIntegrationEventService>();

                        builder.AddRabbitMqEventBus("eventbus")
                               .AddEventBusSubscriptions();

                        services.AddHttpContextAccessor();
                        services.AddTransient<IIdentityService, IdentityService>();

                        // Configure mediatR
                        services.AddMediatR(cfg =>
                        {
                            cfg.RegisterServicesFromAssemblyContaining(typeof(Program));

                            cfg.AddOpenBehavior(typeof(LoggingBehavior<,>));
                            cfg.AddOpenBehavior(typeof(ValidatorBehavior<,>));
                            cfg.AddOpenBehavior(typeof(TransactionBehavior<,>));
                        });

                        // Register the command validators for the validator behavior (validators based on FluentValidation library)
                        services.AddValidatorsFromAssemblyContaining<CancelOrderCommandValidator>();

                        services.AddScoped<IOrderQueries, OrderQueries>();
                        services.AddScoped<IBuyerRepository, BuyerRepository>();
                        services.AddScoped<IOrderRepository, OrderRepository>();
                        services.AddScoped<IRequestManager, RequestManager>();
                    }

                    private static void AddEventBusSubscriptions(this IEventBusBuilder eventBus)
                    {
                        eventBus.AddSubscription<GracePeriodConfirmedIntegrationEvent, GracePeriodConfirmedIntegrationEventHandler>();
                        eventBus.AddSubscription<OrderStockConfirmedIntegrationEvent, OrderStockConfirmedIntegrationEventHandler>();
                        eventBus.AddSubscription<OrderStockRejectedIntegrationEvent, OrderStockRejectedIntegrationEventHandler>();
                        eventBus.AddSubscription<OrderPaymentFailedIntegrationEvent, OrderPaymentFailedIntegrationEventHandler>();
                        eventBus.AddSubscription<OrderPaymentSucceededIntegrationEvent, OrderPaymentSucceededIntegrationEventHandler>();
                    }
                }
                """),
            ("Shared/MigrateDbContextExtensions.cs", MigrateDbContextExtensions),
            ("Apis/OrdersApi.cs", """
                public static class OrdersApi
                {
                    public static RouteGroupBuilder MapOrdersApiV1(this IEndpointRouteBuilder app)
                    {
                        var api = app.MapGroup("api/orders");
                        api.MapGet("{orderId:int}", (int orderId) => orderId);
                        return api;
                    }
                }
                """),
            ("Application/Types.cs", """
                namespace eShop.Ordering.API.Application;

                public class OrderingContextSeed : IDbSeeder<OrderingContext>
                {
                    public Task SeedAsync(OrderingContext context) => Task.CompletedTask;
                }

                public interface IOrderingIntegrationEventService { }
                public class OrderingIntegrationEventService : IOrderingIntegrationEventService { }
                public interface IIdentityService { }
                public class IdentityService : IIdentityService { }
                public class LoggingBehavior<TRequest, TResponse> { }
                public class ValidatorBehavior<TRequest, TResponse> { }
                public class TransactionBehavior<TRequest, TResponse> { }
                public class CancelOrderCommandValidator { }
                public interface IOrderQueries { }
                public class OrderQueries : IOrderQueries { }

                public record GracePeriodConfirmedIntegrationEvent : IntegrationEvent;
                public class GracePeriodConfirmedIntegrationEventHandler : IIntegrationEventHandler<GracePeriodConfirmedIntegrationEvent> { }
                public record OrderStockConfirmedIntegrationEvent : IntegrationEvent;
                public class OrderStockConfirmedIntegrationEventHandler : IIntegrationEventHandler<OrderStockConfirmedIntegrationEvent> { }
                public record OrderStockRejectedIntegrationEvent : IntegrationEvent;
                public class OrderStockRejectedIntegrationEventHandler : IIntegrationEventHandler<OrderStockRejectedIntegrationEvent> { }
                public record OrderPaymentFailedIntegrationEvent : IntegrationEvent;
                public class OrderPaymentFailedIntegrationEventHandler : IIntegrationEventHandler<OrderPaymentFailedIntegrationEvent> { }
                public record OrderPaymentSucceededIntegrationEvent : IntegrationEvent;
                public class OrderPaymentSucceededIntegrationEventHandler : IIntegrationEventHandler<OrderPaymentSucceededIntegrationEvent> { }
                """))
        {
            GlobalUsings = SharedUsings + """

                global using eShop.Ordering.API.Application;
                global using eShop.Ordering.Infrastructure;
                global using eShop.Ordering.Infrastructure.Idempotency;
                global using eShop.Ordering.Infrastructure.Repositories;
                """,
        },
    ];

    /// <summary>
    /// Catalog.API. <c>b0c6dad</c> kept the call of <c>AddApplicationServices</c> in the module
    /// whole; its early return for the build-time OpenAPI document and the AI clients' if/else
    /// are what a split has to keep meaning the same.
    /// </summary>
    public static FixtureProject[] Catalog =>
    [
        .. Shared,
        new("Catalog.API", true, ["eShop.ServiceDefaults", "EventBus", "EventBusRabbitMQ", "IntegrationEventLogEF"],
            ("Program.cs", """
                using Microsoft.Extensions.FileProviders;

                var builder = WebApplication.CreateBuilder(args);

                builder.AddServiceDefaults();
                builder.AddApplicationServices();
                builder.Services.AddKeyedSingleton<IFileProvider>("pics", (services, _) =>
                    new PhysicalFileProvider(Path.Combine(
                        services.GetRequiredService<IWebHostEnvironment>().ContentRootPath, "Pics")));
                builder.Services.AddProblemDetails();

                var withApiVersioning = builder.Services.AddApiVersioning(options =>
                {
                    // Include "api-supported-versions" and "api-deprecated-versions" headers in all responses
                    options.ReportApiVersions = true;
                });

                builder.AddDefaultOpenApi(withApiVersioning);

                var app = builder.Build();

                app.MapDefaultEndpoints();

                app.UseStatusCodePages();

                app.MapCatalogApi();

                app.UseDefaultOpenApi();
                app.Run();
                """),
            ("Extensions/Extensions.cs", """
                using eShop.Catalog.API.Services;

                public static class Extensions
                {
                    public static void AddApplicationServices(this IHostApplicationBuilder builder)
                    {
                        // Avoid loading full database config and migrations if startup
                        // is being invoked from build-time OpenAPI generation
                        if (builder.Environment.IsBuild())
                        {
                            builder.Services.AddDbContext<CatalogContext>();
                            return;
                        }

                        builder.AddNpgsqlDbContext<CatalogContext>("catalogdb", configureDbContextOptions: dbContextOptionsBuilder =>
                        {
                            dbContextOptionsBuilder.UseNpgsql(builder =>
                            {
                                builder.UseVector();
                            });
                        });

                        // REVIEW: This is done for development ease but shouldn't be here in production
                        builder.Services.AddMigration<CatalogContext, CatalogContextSeed>();

                        // Add the integration services that consume the DbContext
                        builder.Services.AddTransient<IIntegrationEventLogService, IntegrationEventLogService<CatalogContext>>();

                        builder.Services.AddTransient<ICatalogIntegrationEventService, CatalogIntegrationEventService>();

                        builder.AddRabbitMqEventBus("eventbus")
                               .AddSubscription<OrderStatusChangedToAwaitingValidationIntegrationEvent, OrderStatusChangedToAwaitingValidationIntegrationEventHandler>()
                               .AddSubscription<OrderStatusChangedToPaidIntegrationEvent, OrderStatusChangedToPaidIntegrationEventHandler>();

                        builder.Services.AddOptions<CatalogOptions>()
                            .BindConfiguration(nameof(CatalogOptions));

                        if (builder.Configuration["OllamaEnabled"] is string ollamaEnabled && bool.Parse(ollamaEnabled))
                        {
                            builder.AddOllamaApiClient("embedding")
                                .AddEmbeddingGenerator();
                        }
                        else if (!string.IsNullOrWhiteSpace(builder.Configuration.GetConnectionString("textEmbeddingModel")))
                        {
                            builder.AddOpenAIClientFromConfiguration("textEmbeddingModel")
                                .AddEmbeddingGenerator();
                        }

                        builder.Services.AddScoped<ICatalogAI, CatalogAI>();
                    }
                }
                """),
            ("Extensions/HostEnvironmentExtensions.cs", """
                using System.Reflection;

                namespace Microsoft.Extensions.Hosting;

                internal static class HostEnvironmentExtensions
                {
                    public static bool IsBuild(this IHostEnvironment hostEnvironment)
                    {
                        // Check if the environment is "Build" or the entry assembly is "GetDocument.Insider"
                        // to account for scenarios where app is launching via OpenAPI build-time generation
                        // via the GetDocument.Insider tool.
                        return hostEnvironment.IsEnvironment("Build") || Assembly.GetEntryAssembly()?.GetName().Name == "GetDocument.Insider";
                    }
                }
                """),
            ("Shared/MigrateDbContextExtensions.cs", MigrateDbContextExtensions),
            ("Apis/CatalogApi.cs", """
                namespace eShop.Catalog.API;

                public static class CatalogApi
                {
                    public static IEndpointRouteBuilder MapCatalogApi(this IEndpointRouteBuilder app)
                    {
                        app.MapGet("/api/catalog/items", () => "items");
                        return app;
                    }
                }
                """),
            ("Types.cs", """
                namespace eShop.Catalog.API
                {
                    public class CatalogContext : DbContext { }
                    public class CatalogContextSeed : IDbSeeder<CatalogContext>
                    {
                        public Task SeedAsync(CatalogContext context) => Task.CompletedTask;
                    }

                    public interface ICatalogIntegrationEventService { }
                    public class CatalogIntegrationEventService : ICatalogIntegrationEventService { }
                    public class CatalogOptions { }

                    public record OrderStatusChangedToAwaitingValidationIntegrationEvent : IntegrationEvent;
                    public class OrderStatusChangedToAwaitingValidationIntegrationEventHandler : IIntegrationEventHandler<OrderStatusChangedToAwaitingValidationIntegrationEvent> { }
                    public record OrderStatusChangedToPaidIntegrationEvent : IntegrationEvent;
                    public class OrderStatusChangedToPaidIntegrationEventHandler : IIntegrationEventHandler<OrderStatusChangedToPaidIntegrationEvent> { }
                }

                namespace eShop.Catalog.API.Services
                {
                    public interface ICatalogAI { }
                    public class CatalogAI : ICatalogAI { }
                }
                """))
        {
            GlobalUsings = SharedUsings + """

                global using eShop.Catalog.API;
                """,
        },
    ];

    /// <summary>PaymentProcessor: <c>b0c6dad</c> moved the bus with its subscription into the module by hand.</summary>
    public static FixtureProject[] PaymentProcessor =>
    [
        .. Shared,
        new("PaymentProcessor", true, ["eShop.ServiceDefaults", "EventBus", "EventBusRabbitMQ", "IntegrationEventLogEF"],
            ("Program.cs", """
                var builder = WebApplication.CreateBuilder(args);

                builder.AddServiceDefaults();

                builder.AddRabbitMqEventBus("EventBus")
                    .AddSubscription<OrderStatusChangedToStockConfirmedIntegrationEvent, OrderStatusChangedToStockConfirmedIntegrationEventHandler>();

                builder.Services.AddOptions<PaymentOptions>()
                    .BindConfiguration(nameof(PaymentOptions));

                var app = builder.Build();

                app.MapDefaultEndpoints();

                await app.RunAsync();
                """),
            ("Types.cs", """
                namespace eShop.PaymentProcessor;

                public class PaymentOptions { }
                public record OrderStatusChangedToStockConfirmedIntegrationEvent : IntegrationEvent;
                public class OrderStatusChangedToStockConfirmedIntegrationEventHandler : IIntegrationEventHandler<OrderStatusChangedToStockConfirmedIntegrationEvent> { }
                """))
        {
            GlobalUsings = SharedUsings + """

                global using eShop.PaymentProcessor;
                """,
        },
    ];

    /// <summary>
    /// Identity.API: its own <c>IProfileService</c> after Duende's <c>AddAspNetIdentity</c>, which
    /// registers one too. The 0.4.0 fix moved it ahead, and the winner changed (<c>b0c6dad</c>).
    /// </summary>
    public static FixtureProject[] Identity =>
    [
        .. Shared,
        new("Identity.API", true, ["eShop.ServiceDefaults"],
            ("Program.cs", """
                var builder = WebApplication.CreateBuilder(args);

                builder.AddServiceDefaults();

                builder.Services.AddControllersWithViews();

                builder.AddNpgsqlDbContext<ApplicationDbContext>("identitydb");

                // Apply database migration automatically. Note that this approach is not
                // recommended for production scenarios. Consider generating SQL scripts from
                // migrations instead.
                builder.Services.AddMigration<ApplicationDbContext, UsersSeed>();

                builder.Services.AddIdentity<ApplicationUser, IdentityRole>()
                        .AddEntityFrameworkStores<ApplicationDbContext>()
                        .AddDefaultTokenProviders();

                builder.Services.AddIdentityServer(options =>
                {
                    //options.IssuerUri = "null";
                    options.Authentication.CookieLifetime = TimeSpan.FromHours(2);

                    options.Events.RaiseErrorEvents = true;
                    options.Events.RaiseInformationEvents = true;
                    options.Events.RaiseFailureEvents = true;
                    options.Events.RaiseSuccessEvents = true;

                    // TODO: Remove this line in production.
                    options.KeyManagement.Enabled = false;
                })
                .AddInMemoryIdentityResources(Config.GetResources())
                .AddInMemoryApiScopes(Config.GetApiScopes())
                .AddInMemoryApiResources(Config.GetApis())
                .AddInMemoryClients(Config.GetClients(builder.Configuration))
                .AddAspNetIdentity<ApplicationUser>()
                // TODO: Not recommended for production - you need to store your key material somewhere secure
                .AddDeveloperSigningCredential();

                builder.Services.AddTransient<IProfileService, ProfileService>();
                builder.Services.AddTransient<ILoginService<ApplicationUser>, EFLoginService>();
                builder.Services.AddTransient<IRedirectService, RedirectService>();

                var app = builder.Build();

                app.MapDefaultEndpoints();

                app.UseStaticFiles();

                // This cookie policy fixes login issues with Chrome 80+ using HTTP
                app.UseCookiePolicy(new CookiePolicyOptions { MinimumSameSitePolicy = SameSiteMode.Lax });
                app.UseRouting();
                app.UseIdentityServer();
                app.UseAuthorization();

                app.MapDefaultControllerRoute();

                app.Run();
                """),
            ("Shared/MigrateDbContextExtensions.cs", MigrateDbContextExtensions),
            ("Types.cs", """
                namespace eShop.Identity.API;

                public class ApplicationUser : IdentityUser { }
                public class ApplicationDbContext : DbContext { }
                public class UsersSeed : IDbSeeder<ApplicationDbContext>
                {
                    public Task SeedAsync(ApplicationDbContext context) => Task.CompletedTask;
                }

                public static class Config
                {
                    public static IEnumerable<object> GetResources() => [];
                    public static IEnumerable<object> GetApiScopes() => [];
                    public static IEnumerable<object> GetApis() => [];
                    public static IEnumerable<object> GetClients(IConfiguration configuration) => [];
                }

                public class ProfileService : IProfileService { }
                public interface ILoginService<T> { }
                public class EFLoginService : ILoginService<ApplicationUser> { }
                public interface IRedirectService { }
                public class RedirectService : IRedirectService { }
                """))
        {
            GlobalUsings = """
                global using Microsoft.EntityFrameworkCore;
                global using Microsoft.AspNetCore.Identity;
                global using Duende.IdentityServer.Services;
                global using eShop.ServiceDefaults;
                global using eShop.Identity.API;
                """,
        },
    ];
}
