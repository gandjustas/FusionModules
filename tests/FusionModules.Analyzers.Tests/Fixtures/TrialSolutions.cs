namespace FusionModules.Analyzers.Tests.Fixtures;

/// <summary>
/// The other trial solutions, each at the commit the trials started from: the programs and the
/// service's own extension methods verbatim (what is trimmed says so in place), the solution's
/// shared projects with their real signatures, the services' other types as empty declarations.
/// </summary>
internal static class TrialSolutions
{
    /// <summary>
    /// run-aspnetcore-microservices <c>e3549ab</c>, Ordering: a chain of three own methods over
    /// three projects of the service's, one of which mixes in the whole application's
    /// <c>AddFeatureManagement</c>; and the seeding before <c>Run()</c>.
    /// </summary>
    public static FixtureProject[] RunAspNetCoreOrdering =>
    [
        new("BuildingBlocks", false, [], ("BuildingBlocks.cs", """
            namespace BuildingBlocks.Behaviors
            {
                public class ValidationBehavior<TRequest, TResponse> { }
                public class LoggingBehavior<TRequest, TResponse> { }
            }

            namespace BuildingBlocks.Exceptions.Handler
            {
                public class CustomExceptionHandler { }
            }
            """)),
        new("BuildingBlocks.Messaging", false, [], ("MassTransit/Extentions.cs", """
            using System.Reflection;
            using MassTransit;

            namespace BuildingBlocks.Messaging.MassTransit;

            public static class Extentions
            {
                public static IServiceCollection AddMessageBroker
                    (this IServiceCollection services, IConfiguration configuration, Assembly? assembly = null)
                {
                    services.AddMassTransit(config =>
                    {
                        // Trimmed: the consumers of the assembly and RabbitMQ.
                    });

                    return services;
                }
            }
            """)),
        new("Basket.API", true, ["BuildingBlocks", "BuildingBlocks.Messaging"], ("Program.cs", """
            using BuildingBlocks.Messaging.MassTransit;

            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddMessageBroker(builder.Configuration);
            var app = builder.Build();
            app.Run();
            """)),
        new("Ordering.Application", false, ["BuildingBlocks", "BuildingBlocks.Messaging"],
            ("DependencyInjection.cs", """
                using BuildingBlocks.Behaviors;
                using BuildingBlocks.Messaging.MassTransit;
                using Microsoft.Extensions.Configuration;
                using Microsoft.Extensions.DependencyInjection;
                using Microsoft.FeatureManagement;
                using System.Reflection;

                namespace Ordering.Application;
                public static class DependencyInjection
                {
                    public static IServiceCollection AddApplicationServices
                        (this IServiceCollection services, IConfiguration configuration)
                    {
                        services.AddMediatR(config =>
                        {
                            config.RegisterServicesFromAssembly(Assembly.GetExecutingAssembly());
                            config.AddOpenBehavior(typeof(ValidationBehavior<,>));
                            config.AddOpenBehavior(typeof(LoggingBehavior<,>));
                        });

                        services.AddFeatureManagement();
                        services.AddMessageBroker(configuration, Assembly.GetExecutingAssembly());

                        return services;
                    }
                }
                """),
            ("Data/IApplicationDbContext.cs", """
                namespace Ordering.Application.Data;

                public interface IApplicationDbContext { }
                """)),
        new("Ordering.Infrastructure", false, ["Ordering.Application"],
            ("DependencyInjection.cs", """
                using Microsoft.EntityFrameworkCore.Diagnostics;
                using Microsoft.Extensions.Configuration;
                using Microsoft.Extensions.DependencyInjection;
                using Ordering.Application.Data;

                namespace Ordering.Infrastructure;
                public static class DependencyInjection
                {
                    public static IServiceCollection AddInfrastructureServices
                        (this IServiceCollection services, IConfiguration configuration)
                    {
                        var connectionString = configuration.GetConnectionString("Database");

                        // Add services to the container.
                        services.AddScoped<ISaveChangesInterceptor, AuditableEntityInterceptor>();
                        services.AddScoped<ISaveChangesInterceptor, DispatchDomainEventsInterceptor>();

                        services.AddDbContext<ApplicationDbContext>((sp, options) =>
                        {
                            options.AddInterceptors(sp.GetServices<ISaveChangesInterceptor>());
                            options.UseSqlServer(connectionString);
                        });

                        services.AddScoped<IApplicationDbContext, ApplicationDbContext>();

                        return services;
                    }
                }
                """),
            ("Data/Extensions/DatabaseExtentions.cs", """
                using Microsoft.AspNetCore.Builder;
                using Microsoft.Extensions.DependencyInjection;

                namespace Ordering.Infrastructure.Data.Extensions;
                public static class DatabaseExtentions
                {
                    public static async Task InitialiseDatabaseAsync(this WebApplication app)
                    {
                        using var scope = app.Services.CreateScope();

                        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

                        context.Database.MigrateAsync().GetAwaiter().GetResult();

                        await SeedAsync(context);
                    }

                    // Trimmed: the seeding of customers, products and orders.
                    private static Task SeedAsync(ApplicationDbContext context) => Task.CompletedTask;
                }
                """),
            ("Data/Types.cs", """
                using Microsoft.EntityFrameworkCore.Diagnostics;
                using Ordering.Application.Data;

                namespace Ordering.Infrastructure
                {
                    public class ApplicationDbContext : Microsoft.EntityFrameworkCore.DbContext, IApplicationDbContext { }
                    public class AuditableEntityInterceptor : ISaveChangesInterceptor { }
                    public class DispatchDomainEventsInterceptor : ISaveChangesInterceptor { }
                }
                """)),
        new("Ordering.API", true, ["BuildingBlocks", "Ordering.Application", "Ordering.Infrastructure"],
            ("Program.cs", """
                using Ordering.API;
                using Ordering.Application;
                using Ordering.Infrastructure;
                using Ordering.Infrastructure.Data.Extensions;

                var builder = WebApplication.CreateBuilder(args);

                // Add services to the container.
                builder.Services
                    .AddApplicationServices(builder.Configuration)
                    .AddInfrastructureServices(builder.Configuration)
                    .AddApiServices(builder.Configuration);

                var app = builder.Build();

                // Configure the HTTP request pipeline.
                app.UseApiServices();

                if (app.Environment.IsDevelopment())
                {
                    await app.InitialiseDatabaseAsync();
                }

                app.Run();
                """),
            ("DependencyInjection.cs", """
                using BuildingBlocks.Exceptions.Handler;
                using HealthChecks.UI.Client;
                using Microsoft.AspNetCore.Diagnostics.HealthChecks;
                using Microsoft.Extensions.Configuration;

                namespace Ordering.API;

                public static class DependencyInjection
                {
                    public static IServiceCollection AddApiServices(this IServiceCollection services, IConfiguration configuration)
                    {
                        services.AddCarter();

                        services.AddExceptionHandler<CustomExceptionHandler>();
                        services.AddHealthChecks()
                            .AddSqlServer(configuration.GetConnectionString("Database")!);

                        return services;
                    }

                    public static WebApplication UseApiServices(this WebApplication app)
                    {
                        app.MapCarter();

                        app.UseExceptionHandler(options => { });
                        app.UseHealthChecks("/health",
                            new HealthCheckOptions
                            {
                                ResponseWriter = UIResponseWriter.WriteHealthCheckUIResponse
                            });

                        return app;
                    }
                }
                """))
        {
            GlobalUsings = "global using Carter;",
        },
    ];

    /// <summary>run-aspnetcore-microservices <c>e3549ab</c>, Discount.Grpc: the migration an <c>IApplicationBuilder</c> extension runs before <c>Run()</c>.</summary>
    public static FixtureProject[] RunAspNetCoreDiscount =>
    [
        new("Discount.Grpc", true, [],
            ("Program.cs", """
                using Discount.Grpc.Data;
                using Discount.Grpc.Services;
                using Microsoft.EntityFrameworkCore;

                var builder = WebApplication.CreateBuilder(args);

                // Add services to the container.
                builder.Services.AddGrpc();
                builder.Services.AddDbContext<DiscountContext>(opts =>
                        opts.UseSqlite(builder.Configuration.GetConnectionString("Database")));

                var app = builder.Build();

                // Configure the HTTP request pipeline.
                app.UseMigration();
                app.MapGrpcService<DiscountService>();
                app.MapGet("/", () => "Communication with gRPC endpoints must be made through a gRPC client. To learn how to create a client, visit: https://go.microsoft.com/fwlink/?linkid=2086909");

                app.Run();
                """),
            ("Data/Extentions.cs", """
                using Microsoft.EntityFrameworkCore;

                namespace Discount.Grpc.Data;

                public static class Extentions
                {
                    public static IApplicationBuilder UseMigration(this IApplicationBuilder app)
                    {
                        using var scope = app.ApplicationServices.CreateScope();
                        using var dbContext = scope.ServiceProvider.GetRequiredService<DiscountContext>();
                        dbContext.Database.MigrateAsync();

                        return app;
                    }
                }
                """),
            ("Types.cs", """
                namespace Discount.Grpc.Data
                {
                    public class DiscountContext : Microsoft.EntityFrameworkCore.DbContext { }
                }

                namespace Discount.Grpc.Services
                {
                    public class DiscountService { }
                }
                """)),
    ];

    /// <summary>
    /// simple-store <c>1b1ef8c</c>, Catalog.API: locals the authentication reads, MassTransit, and
    /// the migration a shared runner does before <c>Run()</c>, given the application as an <c>IHost</c>.
    /// </summary>
    public static FixtureProject[] SimpleStoreCatalog =>
    [
        new("SimpleStore.ServiceDefaults", false, [],
            ("Extensions.cs", """
                namespace SimpleStore.ServiceDefaults;

                public static class Extensions
                {
                    public static TBuilder AddServiceDefaults<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder => builder;

                    public static TBuilder AddSimpleStoreApiVersioning<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder => builder;

                    public static WebApplication MapDefaultEndpoints(this WebApplication app) => app;
                }
                """),
            ("StartupMigrationRunner.cs", """
                namespace SimpleStore.ServiceDefaults;

                public static class StartupMigrationRunner
                {
                    private const int DefaultMaxAttempts = 5;

                    // Trimmed: the retries with backoff and their logging.
                    public static async Task RunAsync(
                        IHost app,
                        Func<IServiceProvider, CancellationToken, Task> migrate,
                        int maxAttempts = DefaultMaxAttempts,
                        CancellationToken cancellationToken = default)
                    {
                        using var scope = app.Services.CreateScope();
                        await migrate(scope.ServiceProvider, cancellationToken);
                    }
                }
                """)),
        new("SimpleStore.Order.API", true, ["SimpleStore.ServiceDefaults"], ("Program.cs", """
            using SimpleStore.ServiceDefaults;

            var builder = WebApplication.CreateBuilder(args);
            builder.AddServiceDefaults();
            var app = builder.Build();
            app.MapDefaultEndpoints();
            app.Run();
            """)),
        new("SimpleStore.Catalog.API", true, ["SimpleStore.ServiceDefaults"],
            ("Program.cs", """
                using MassTransit;
                using Microsoft.AspNetCore.Authentication.JwtBearer;
                using Microsoft.EntityFrameworkCore;
                using Microsoft.IdentityModel.Tokens;
                using SimpleStore.Catalog.API;
                using SimpleStore.Catalog.API.Consumers;
                using SimpleStore.Catalog.API.Data;
                using SimpleStore.Catalog.API.Endpoints;
                using SimpleStore.Catalog.API.Services;
                using SimpleStore.ServiceDefaults;

                // Internal API on the Aspire network. Reads are anonymous (storefront browsing);
                // writes require JWT-bearer auth with the "Admin" role — tokens are issued by SimpleStore.Identity.API.

                var builder = WebApplication.CreateBuilder(args);

                builder.AddServiceDefaults();

                // v11: URL-segment API versioning. See Identity.API/Program.cs for rationale.
                builder.AddSimpleStoreApiVersioning();

                // v9: EF Core retry-on-failure for transient Postgres errors. See Identity.API/Program.cs for rationale.
                builder.AddNpgsqlDbContext<CatalogDbContext>("catalogdb",
                    configureSettings: settings =>
                    {
                        settings.DisableRetry = true;
                        settings.CommandTimeout = 30;
                    },
                    configureDbContextOptions: opt =>
                        opt.UseNpgsql(npgsql =>
                            npgsql.EnableRetryOnFailure(
                                maxRetryCount: 5,
                                maxRetryDelay: TimeSpan.FromSeconds(10),
                                errorCodesToAdd: null)));

                builder.Services.AddScoped<ICatalogService, CatalogService>();

                // MassTransit + RabbitMQ. Catalog.API publishes ProductUpdatedEventV1 and, in v8, consumes
                // StockLevelChangedEventV1 from Inventory.API to refresh the denormalized Product.Stock cache.
                builder.Services.AddMassTransit(x =>
                {
                    // Trimmed: the EF outbox, retries and the circuit breaker on RabbitMQ.
                    x.AddConsumer<StockLevelChangedConsumer>();
                });

                // JWT bearer — same Jwt:Issuer/Audience/Key as Identity.API (propagated by AppHost via env).
                var jwtIssuer = builder.Configuration["Jwt:Issuer"] ?? string.Empty;
                var jwtAudience = builder.Configuration["Jwt:Audience"] ?? string.Empty;

                builder.Services
                    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
                    .AddJwtBearer(options =>
                    {
                        options.MapInboundClaims = false;
                        options.TokenValidationParameters = new TokenValidationParameters
                        {
                            // Trimmed: lifetime, signing key, clock skew and claim types.
                            ValidateIssuer = true,
                            ValidateAudience = true,
                            ValidIssuer = jwtIssuer,
                            ValidAudience = jwtAudience,
                        };
                    });

                builder.Services.AddAuthorization(options =>
                {
                    options.AddPolicy("Admin", p => p.RequireAuthenticatedUser().RequireRole("Admin"));
                });

                // v11: explicit "v1" document name. See Identity.API/Program.cs.
                builder.Services.AddOpenApi("v1");

                var app = builder.Build();

                app.MapDefaultEndpoints();

                if (app.Environment.IsDevelopment())
                {
                    app.MapOpenApi();
                }

                app.UseAuthentication();
                app.UseAuthorization();

                app.MapCatalogEndpoints();

                // Migrate and seed on startup. The Catalog service owns catalogdb's schema.
                // v9: wrapped in StartupMigrationRunner — see Identity.API/Program.cs.
                await StartupMigrationRunner.RunAsync(app, async (sp, _) =>
                {
                    var context = sp.GetRequiredService<CatalogDbContext>();
                    await CatalogSeeder.SeedAsync(context);
                });

                app.Run();
                """),
            ("Types.cs", """
                namespace SimpleStore.Catalog.API { }

                namespace SimpleStore.Catalog.API.Consumers
                {
                    public class StockLevelChangedConsumer { }
                }

                namespace SimpleStore.Catalog.API.Data
                {
                    public class CatalogDbContext : Microsoft.EntityFrameworkCore.DbContext { }

                    public static class CatalogSeeder
                    {
                        public static Task SeedAsync(CatalogDbContext context) => Task.CompletedTask;
                    }
                }

                namespace SimpleStore.Catalog.API.Endpoints
                {
                    public static class CatalogEndpoints
                    {
                        public static IEndpointRouteBuilder MapCatalogEndpoints(this IEndpointRouteBuilder app)
                        {
                            app.MapGet("/api/v1/catalog/products", () => "products");
                            return app;
                        }
                    }
                }

                namespace SimpleStore.Catalog.API.Services
                {
                    public interface ICatalogService { }
                    public class CatalogService : ICatalogService { }
                }
                """)),
    ];

    /// <summary>
    /// mgms-mono <c>d2e9fa18b</c>, game-dice: a builder from the solution's own factory, and
    /// generic methods of shared projects given the game's own types. The same at <c>ae4e87f2e</c>,
    /// the base of the trial worktree: what changed since is inside the bodies trimmed here.
    /// </summary>
    public static FixtureProject[] MgmsDice =>
    [
        new("minigmz.utils", false, [],
            ("Platform/Hosting.cs", """
                using Microsoft.EntityFrameworkCore;

                namespace minigmz.utils.Platform.Hosting
                {
                    public enum DbTlsMode { FromConnectionString, Permissive, VerifyServerCertificate }

                    public static class MinigmzHost
                    {
                        // Trimmed: the clients of Redis and the shared databases, the TLS of their connections.
                        public static WebApplicationBuilder CreateBuilder(
                            string[] args, DbTlsMode sharedDbTls = DbTlsMode.Permissive)
                        {
                            var builder = WebApplication.CreateBuilder(args);
                            return builder;
                        }
                    }

                    public static class MinigmzDataSource
                    {
                        // Trimmed: the keyed data source and the factory of contexts.
                        public static void AddMinigmzDbContext<TContext>(
                            this IHostApplicationBuilder builder,
                            string connectionName,
                            DbTlsMode tls = DbTlsMode.FromConnectionString,
                            string? migrationsAssembly = null,
                            Action<DbContextOptionsBuilder>? configureContext = null)
                            where TContext : DbContext
                        {
                            builder.Services.AddDbContext<TContext>();
                        }
                    }

                    public static class GamePipeline
                    {
                        // Trimmed: forwarded headers, trace response, rate limiting, Swagger, /health, /metrics.
                        public static WebApplication UseMinigmzGameDefaults(
                            this WebApplication app, string swaggerTitle, bool rateLimiting = true) => app;
                    }

                    public static class SchemaGate
                    {
                        public static async Task EnsureSchemaUpToDateAsync<TContext>(this WebApplication app)
                            where TContext : DbContext
                        {
                            using var scope = app.Services.CreateScope();
                            await scope.ServiceProvider.GetRequiredService<TContext>().Database.MigrateAsync();
                        }
                    }

                    public interface IGameSettingsDefinition { }

                    public static class DatabaseStartup
                    {
                        public static Task SeedGameAsync(this WebApplication app, IGameSettingsDefinition definition) => Task.CompletedTask;
                    }
                }

                namespace minigmz.utils.Platform.Extensions
                {
                    public static class StartupExtension
                    {
                        // Trimmed: telemetry, the shared databases' contexts, Redis, time.
                        public static IServiceCollection ConfigureMinigmzServices(this IServiceCollection services,
                            IConfiguration configuration,
                            IHostEnvironment environment,
                            string serviceName) => services;
                    }
                }

                namespace minigmz.utils.Platform.Services
                {
                    public static class GameHealthCheckerExtensions
                    {
                        public static IServiceCollection AddGameHealthChecker(this IServiceCollection services, string game, bool checksReskins = false) => services;
                    }
                }
                """)),
        new("minigmz.fair", false, ["minigmz.utils"],
            ("FairServiceCollectionExtensions.cs", """
                using Microsoft.EntityFrameworkCore;

                namespace minigmz.fair;

                public enum FairCommitHash { HexText }

                public abstract class FairRoundLog { }

                public interface IFairRoundDecision<TLog> where TLog : FairRoundLog { }

                public static class FairServiceCollectionExtensions
                {
                    // Trimmed: the round services, the commit store, the recovery of rounds.
                    public static IServiceCollection AddFairRounds<TContext, TLog>(this IServiceCollection services, IConfiguration configuration, string game,
                        string? legacyClaimPrefix = null, FairCommitHash commitHash = FairCommitHash.HexText)
                        where TContext : DbContext
                        where TLog : FairRoundLog => services;

                    public static IServiceCollection AddFairRoundState<TState>(this IServiceCollection services) => services;
                }
                """)),
        new("minigmz.settings", false, ["minigmz.utils"],
            ("Dice.cs", """
                namespace Minigmz.Settings.Dice;

                public sealed class DiceSettingsDefinition : minigmz.utils.Platform.Hosting.IGameSettingsDefinition { }
                """)),
        new("minigmz-game-coinflip", true, ["minigmz.utils", "minigmz.fair", "minigmz.settings"], ("Program.cs", """
            using minigmz.utils.Platform.Hosting;

            var builder = MinigmzHost.CreateBuilder(args);
            var app = builder.Build();
            await app.RunAsync();
            """)),
        // The solution's one program whose own code names WebApplication: auth's seeding of the
        // development accounts. In the real solution it is what makes minigmz.utils shared for
        // 0.4.1's fix, which looks for that name; every program builds through MinigmzHost.
        new("minigmz-auth", true, ["minigmz.utils"],
            ("Program.cs", """
                using minigmz.utils.Platform.Hosting;

                var builder = MinigmzHost.CreateBuilder(args);
                var app = builder.Build();
                await app.SeedDevAccountsAsync();
                await app.RunAsync();
                """),
            ("DevSeed.cs", """
                // Trimmed: the accounts and their hashes.
                public static class DevSeed
                {
                    public static Task SeedDevAccountsAsync(this WebApplication app) => Task.CompletedTask;
                }
                """)),
        new("minigmz-game-dice", true, ["minigmz.utils", "minigmz.fair", "minigmz.settings"],
            ("Program.cs", """
                using game.dice.Core.Models;
                using game.dice.Core.Services;
                using game.dice.Repositories;
                using game.dice.Repositories.Models;
                using minigmz.fair;
                using minigmz.game.dice;
                using minigmz.utils.Platform.Extensions;
                using minigmz.utils.Platform.Hosting;
                using minigmz.utils.Platform.Services;

                var builder = MinigmzHost.CreateBuilder(args);

                builder.AddMinigmzDbContext<DiceDbContext>("dice");

                // docs/provably-fair.md. Метки dice-cashout- раундов, оборвавшихся на коде до модуля, фон доводит как свои.
                builder.Services.AddFairRounds<DiceDbContext, DiceRoundLog>(builder.Configuration, DiceProvablyFair.Game,
                    legacyClaimPrefix: "dice-cashout-");

                // Снимок закрытого раунда (экрану после рефреша) — стор состояния модуля на long-living Redis.
                builder.Services.AddFairRoundState<DiceGameState>();

                // Исход мгновенного раунда — функция строки и сида: оборвавшийся после ставки раунд фон рассчитывает по нему, а не возвращает ставку.
                builder.Services.AddScoped<IFairRoundDecision<DiceRoundLog>, DiceRoundDecision>();

                builder.Services.AddGameHealthChecker("dice");

                builder.Services.ConfigureMinigmzServices(
                    builder.Configuration,
                    builder.Environment,
                    "minigmz.game.dice");

                var app = builder.Build();

                app.Logger.LogInformation("Application started");

                // rateLimiting: ограничителя RPS у dice нет, включение изменило бы поведение под трафиком.
                app.UseMinigmzGameDefaults("Minigmz Dice API v1", rateLimiting: false);

                // Не вышло применить миграции (например, нет прав на DDL) — процесс падает до открытия портов.
                await app.EnsureSchemaUpToDateAsync<DiceDbContext>();

                await app.SeedGameAsync(new Minigmz.Settings.Dice.DiceSettingsDefinition());

                await app.RunAsync();
                """),
            ("Types.cs", """
                namespace game.dice.Core.Models
                {
                    public class DiceGameState { }
                }

                namespace game.dice.Core.Services
                {
                    public class DiceRoundDecision : minigmz.fair.IFairRoundDecision<game.dice.Repositories.Models.DiceRoundLog> { }
                }

                namespace game.dice.Repositories
                {
                    public class DiceDbContext : Microsoft.EntityFrameworkCore.DbContext { }
                }

                namespace game.dice.Repositories.Models
                {
                    public class DiceRoundLog : minigmz.fair.FairRoundLog { }
                }

                namespace minigmz.game.dice
                {
                    public static class DiceProvablyFair
                    {
                        public const string Game = "dice";
                    }
                }
                """)),
    ];

    /// <summary>
    /// progcoder-shop-microservices <c>ec2480a</c>, Communication.Api: an own
    /// method that mixes the service's registrations with the whole application's, and a pipeline
    /// method that maps the service's hub among the host's middleware.
    /// </summary>
    public static FixtureProject[] ProgcoderCommunication =>
    [
        new("BuildingBlocks", false, [], ("Extensions.cs", """
            namespace BuildingBlocks.DistributedTracing
            {
                public static class DistributedTracingExtensions
                {
                    public static IServiceCollection AddDistributedTracing(this IServiceCollection services, IConfiguration cfg) => services;
                }
            }

            namespace BuildingBlocks.Logging
            {
                public static class LoggingExtensions
                {
                    public static IServiceCollection AddSerilogLogging(this IServiceCollection services, IConfiguration cfg) => services;
                    public static WebApplication UseSerilogReqLogging(this WebApplication app) => app;
                    public static WebApplication UsePrometheusEndpoint(this WebApplication app) => app;
                }
            }

            namespace BuildingBlocks.Authentication.Extensions
            {
                public static class AuthenticationExtensions
                {
                    public static IServiceCollection AddAuthenticationAndAuthorization(this IServiceCollection services, IConfiguration cfg) => services;
                }
            }
            """)),
        new("EventSourcing.MassTransit", false, [], ("Extensions.cs", """
            using System.Reflection;

            namespace EventSourcing.MassTransit;

            public static class Extentions
            {
                public static IServiceCollection AddMessageBroker(this IServiceCollection services, IConfiguration cfg, Assembly? assembly = null) => services;
            }
            """)),
        new("Basket.Api", true, ["BuildingBlocks", "EventSourcing.MassTransit"], ("Program.cs", """
            using EventSourcing.MassTransit;

            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddMessageBroker(builder.Configuration);
            var app = builder.Build();
            app.Run();
            """)),
        new("Communication.Api", true, ["BuildingBlocks", "EventSourcing.MassTransit"],
            ("Program.cs", """
                #region using

                using Communication.Api;

                #endregion

                var builder = WebApplication.CreateBuilder(args);

                // Add services to the container.
                builder.Services
                    .AddApiServices(builder.Configuration);

                var app = builder.Build();

                // Configure the HTTP request pipeline.
                app.UseApi();

                app.MapGet("/", (IWebHostEnvironment env) => new ApiDefaultPathResponse
                {
                    Service = "Communication.Api",
                    Status = "Running",
                    Timestamp = DateTimeOffset.UtcNow,
                    Environment = env.EnvironmentName,
                    Endpoints = new Dictionary<string, string>
                    {
                        { "health", "/health" }
                    },
                    Message = "API is running..."
                });

                app.Run();
                """),
            ("DependencyInjection.cs", """
                #region using

                using BuildingBlocks.Authentication.Extensions;
                using BuildingBlocks.DistributedTracing;
                using BuildingBlocks.Logging;
                using Communication.Api.Constants;
                using Communication.Api.Hubs;
                using Communication.Api.Services;
                using EventSourcing.MassTransit;
                using HealthChecks.UI.Client;
                using Microsoft.AspNetCore.Diagnostics.HealthChecks;
                using System.Reflection;

                #endregion

                namespace Communication.Api;

                public static class DependencyInjection
                {
                    #region Methods

                    public static IServiceCollection AddApiServices(
                        this IServiceCollection services,
                        IConfiguration cfg)
                    {
                        services.AddMessageBroker(cfg, Assembly.GetExecutingAssembly());
                        services.AddDistributedTracing(cfg);
                        services.AddSerilogLogging(cfg);
                        services.AddHttpContextAccessor();
                        services.AddAuthenticationAndAuthorization(cfg);
                        services.AddSignalR();
                        services.AddScoped<INotificationHubService, NotificationHubService>();

                        return services;
                    }

                    public static WebApplication UseApi(this WebApplication app)
                    {
                        app.UseSerilogReqLogging();
                        app.UsePrometheusEndpoint();
                        app.UseExceptionHandler(options => { });
                        app.UseHealthChecks("/health",
                            new HealthCheckOptions
                            {
                                ResponseWriter = UIResponseWriter.WriteHealthCheckUIResponse
                            });

                        app.UseAuthentication();
                        app.UseAuthorization();
                        app.MapHub<NotificationHub>(ApiRoutes.Hub.NotificationHub);

                        return app;
                    }

                    #endregion

                }
                """),
            ("Types.cs", """
                namespace Communication.Api
                {
                    public sealed class ApiDefaultPathResponse
                    {
                        public string? Service { get; set; }
                        public string? Status { get; set; }
                        public DateTimeOffset Timestamp { get; set; }
                        public string? Environment { get; set; }
                        public Dictionary<string, string>? Endpoints { get; set; }
                        public string? Message { get; set; }
                    }
                }

                namespace Communication.Api.Constants
                {
                    public static class ApiRoutes
                    {
                        public static class Hub
                        {
                            public const string NotificationHub = "/hubs/notifications";
                        }
                    }
                }

                namespace Communication.Api.Hubs
                {
                    public class NotificationHub : Microsoft.AspNetCore.SignalR.Hub { }
                }

                namespace Communication.Api.Services
                {
                    public interface INotificationHubService { }
                    public class NotificationHubService : INotificationHubService { }
                }
                """)),
    ];
}
