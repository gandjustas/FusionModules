using Microsoft.CodeAnalysis;
using Microsoft.VisualStudio.Threading;

namespace FusionModules.Analyzers.Tests.Fixtures;

/// <summary>
/// Stand-ins for the packages the trial solutions call in the code the fixtures cut from them:
/// their public shape only, in their own namespaces, compiled once into one assembly beside
/// <see cref="AnalyzerTest.Framework"/>. A package's body is never in view of the conversion, so
/// none is written; the solutions' own projects are given as source by each fixture.
/// </summary>
internal static class PackageStubs
{
    /// <summary>The stubs as one compiled assembly.</summary>
    public static readonly AsyncLazy<MetadataReference> Reference = new(joinableTaskFactory: null, valueFactory: async () =>
        AnalyzerTest.Compile("Packages", [Source], [.. await AnalyzerTest.BaseReferences.GetValueAsync(), await AnalyzerTest.Framework.GetValueAsync()]));

    /// <summary>
    /// The namespaces the Web SDK imports implicitly, as a project's generated global usings: the
    /// programs the fixtures cut rely on them.
    /// </summary>
    public const string ImplicitUsings = """
        global using global::System;
        global using global::System.Collections.Generic;
        global using global::System.IO;
        global using global::System.Linq;
        global using global::System.Threading;
        global using global::System.Threading.Tasks;
        global using global::Microsoft.AspNetCore.Builder;
        global using global::Microsoft.AspNetCore.Hosting;
        global using global::Microsoft.AspNetCore.Http;
        global using global::Microsoft.AspNetCore.Routing;
        global using global::Microsoft.Extensions.Configuration;
        global using global::Microsoft.Extensions.DependencyInjection;
        global using global::Microsoft.Extensions.Hosting;
        global using global::Microsoft.Extensions.Logging;
        """;

    private const string Source = """
        namespace Microsoft.Extensions.DependencyInjection
        {
            public interface IServiceScope : System.IDisposable
            {
                System.IServiceProvider ServiceProvider { get; }
            }

            public static class ServiceCollectionServiceExtensions
            {
                public static IServiceCollection AddScoped<TService, TImplementation>(this IServiceCollection services) where TImplementation : TService => services;
                public static IServiceCollection AddScoped<TService>(this IServiceCollection services, System.Func<System.IServiceProvider, TService> factory) => services;
                public static IServiceCollection AddTransient<TService, TImplementation>(this IServiceCollection services) where TImplementation : TService => services;
                public static IServiceCollection AddTransient<TService>(this IServiceCollection services, System.Func<System.IServiceProvider, TService> factory) => services;
                public static IServiceCollection AddSingleton<TService>(this IServiceCollection services, System.Func<System.IServiceProvider, TService> factory) => services;
                public static IServiceCollection AddKeyedSingleton<TService>(this IServiceCollection services, object serviceKey, System.Func<System.IServiceProvider, object, TService> factory) => services;
                public static IServiceCollection AddHostedService<THostedService>(this IServiceCollection services, System.Func<System.IServiceProvider, THostedService> factory)
                    where THostedService : class, Microsoft.Extensions.Hosting.IHostedService => services;
            }

            public static class ServiceProviderServiceExtensions
            {
                public static T GetRequiredService<T>(this System.IServiceProvider provider) => default;
                public static T GetService<T>(this System.IServiceProvider provider) => default;
                public static System.Collections.Generic.IEnumerable<T> GetServices<T>(this System.IServiceProvider provider) => null;
                public static IServiceScope CreateScope(this System.IServiceProvider provider) => null;
            }

            public static class HttpServiceCollectionExtensions
            {
                public static IServiceCollection AddHttpContextAccessor(this IServiceCollection services) => services;
                public static IServiceCollection AddProblemDetails(this IServiceCollection services) => services;
                public static IServiceCollection AddExceptionHandler<THandler>(this IServiceCollection services) where THandler : class => services;
            }

            public interface IHealthChecksBuilder
            {
                IServiceCollection Services { get; }
            }

            public static class HealthCheckServiceCollectionExtensions
            {
                public static IHealthChecksBuilder AddHealthChecks(this IServiceCollection services) => null;
                public static IHealthChecksBuilder AddSqlServer(this IHealthChecksBuilder builder, string connectionString) => builder;
                public static IHealthChecksBuilder AddNpgSql(this IHealthChecksBuilder builder, string connectionString) => builder;
            }

            public static class OptionsServiceCollectionExtensions
            {
                public static Microsoft.Extensions.Options.OptionsBuilder<TOptions> AddOptions<TOptions>(this IServiceCollection services) where TOptions : class => null;
                public static IServiceCollection Configure<TOptions>(this IServiceCollection services, Microsoft.Extensions.Configuration.IConfiguration config) where TOptions : class => services;
            }

            public static class OptionsBuilderConfigurationExtensions
            {
                public static Microsoft.Extensions.Options.OptionsBuilder<TOptions> BindConfiguration<TOptions>(this Microsoft.Extensions.Options.OptionsBuilder<TOptions> builder, string configSectionPath) where TOptions : class => builder;
            }

            public sealed class MediatRServiceConfiguration
            {
                public MediatRServiceConfiguration RegisterServicesFromAssemblyContaining(System.Type type) => this;
                public MediatRServiceConfiguration RegisterServicesFromAssembly(System.Reflection.Assembly assembly) => this;
                public MediatRServiceConfiguration AddOpenBehavior(System.Type openBehaviorType) => this;
            }

            public static class MediatRServiceCollectionExtensions
            {
                public static IServiceCollection AddMediatR(this IServiceCollection services, System.Action<MediatRServiceConfiguration> configuration) => services;
            }

            public interface IApiVersioningBuilder
            {
                IServiceCollection Services { get; }
            }

            public static class ApiVersioningServiceCollectionExtensions
            {
                public static IApiVersioningBuilder AddApiVersioning(this IServiceCollection services, System.Action<Asp.Versioning.ApiVersioningOptions> setupAction) => null;
            }

            public interface IGrpcServerBuilder
            {
                IServiceCollection Services { get; }
            }

            public static class GrpcServicesExtensions
            {
                public static IGrpcServerBuilder AddGrpc(this IServiceCollection services) => null;
            }

            public static class EntityFrameworkServiceCollectionExtensions
            {
                public static IServiceCollection AddDbContext<TContext>(this IServiceCollection services, System.Action<Microsoft.EntityFrameworkCore.DbContextOptionsBuilder> optionsAction = null)
                    where TContext : Microsoft.EntityFrameworkCore.DbContext => services;
                public static IServiceCollection AddDbContext<TContext>(this IServiceCollection services, System.Action<System.IServiceProvider, Microsoft.EntityFrameworkCore.DbContextOptionsBuilder> optionsAction)
                    where TContext : Microsoft.EntityFrameworkCore.DbContext => services;
            }

            public sealed class IdentityServerOptions
            {
                public AuthenticationOptionsStub Authentication { get; } = new AuthenticationOptionsStub();
                public EventsOptionsStub Events { get; } = new EventsOptionsStub();
                public KeyManagementOptionsStub KeyManagement { get; } = new KeyManagementOptionsStub();

                public sealed class AuthenticationOptionsStub
                {
                    public System.TimeSpan CookieLifetime { get; set; }
                }

                public sealed class EventsOptionsStub
                {
                    public bool RaiseErrorEvents { get; set; }
                    public bool RaiseInformationEvents { get; set; }
                    public bool RaiseFailureEvents { get; set; }
                    public bool RaiseSuccessEvents { get; set; }
                }

                public sealed class KeyManagementOptionsStub
                {
                    public bool Enabled { get; set; }
                }
            }

            public interface IIdentityServerBuilder
            {
                IServiceCollection Services { get; }
            }

            public static class IdentityServerServiceCollectionExtensions
            {
                public static IIdentityServerBuilder AddIdentityServer(this IServiceCollection services, System.Action<IdentityServerOptions> setupAction) => null;
                public static IIdentityServerBuilder AddInMemoryIdentityResources(this IIdentityServerBuilder builder, System.Collections.Generic.IEnumerable<object> resources) => builder;
                public static IIdentityServerBuilder AddInMemoryApiScopes(this IIdentityServerBuilder builder, System.Collections.Generic.IEnumerable<object> scopes) => builder;
                public static IIdentityServerBuilder AddInMemoryApiResources(this IIdentityServerBuilder builder, System.Collections.Generic.IEnumerable<object> resources) => builder;
                public static IIdentityServerBuilder AddInMemoryClients(this IIdentityServerBuilder builder, System.Collections.Generic.IEnumerable<object> clients) => builder;
                public static IIdentityServerBuilder AddDeveloperSigningCredential(this IIdentityServerBuilder builder) => builder;
                public static IIdentityServerBuilder AddAspNetIdentity<TUser>(this IIdentityServerBuilder builder) where TUser : class => builder;
            }

            public static class IdentityServiceCollectionExtensions
            {
                public static Microsoft.AspNetCore.Identity.IdentityBuilder AddIdentity<TUser, TRole>(this IServiceCollection services) where TUser : class where TRole : class => null;
            }

            public static class IdentityEntityFrameworkBuilderExtensions
            {
                public static Microsoft.AspNetCore.Identity.IdentityBuilder AddEntityFrameworkStores<TContext>(this Microsoft.AspNetCore.Identity.IdentityBuilder builder) where TContext : Microsoft.EntityFrameworkCore.DbContext => builder;
            }

            public sealed class AuthenticationBuilder
            {
                public IServiceCollection Services => null;
            }

            public static class AuthenticationServiceCollectionExtensions
            {
                public static AuthenticationBuilder AddAuthentication(this IServiceCollection services, string defaultScheme) => null;
                public static AuthenticationBuilder AddJwtBearer(this AuthenticationBuilder builder, System.Action<Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerOptions> configureOptions) => builder;
                public static IServiceCollection AddAuthorization(this IServiceCollection services, System.Action<Microsoft.AspNetCore.Authorization.AuthorizationOptions> configure) => services;
                public static IServiceCollection AddOpenApi(this IServiceCollection services, string documentName) => services;
            }
        }

        namespace Microsoft.Extensions.DependencyInjection
        {
            public static class OpenTelemetryServicesExtensions
            {
                public static OpenTelemetry.OpenTelemetryBuilder AddOpenTelemetry(this IServiceCollection services) => null;
            }

            public static class SignalRDependencyInjectionExtensions
            {
                public static IServiceCollection AddSignalR(this IServiceCollection services) => services;
            }
        }

        namespace OpenTelemetry
        {
            public sealed class OpenTelemetryBuilder
            {
                public OpenTelemetryBuilder WithTracing(System.Action<OpenTelemetry.Trace.TracerProviderBuilder> configure) => this;
            }
        }

        namespace OpenTelemetry.Trace
        {
            public sealed class TracerProviderBuilder
            {
                public TracerProviderBuilder AddSource(params string[] names) => this;
            }
        }

        namespace Microsoft.Extensions.Options
        {
            public sealed class OptionsBuilder<TOptions> where TOptions : class { }
        }

        namespace Microsoft.Extensions.Configuration
        {
            public static class ConfigurationExtensions
            {
                public static string GetConnectionString(this IConfiguration configuration, string name) => null;
            }
        }

        namespace Microsoft.Extensions.Hosting
        {
            public static class HostEnvironmentEnvExtensions
            {
                public static bool IsDevelopment(this IHostEnvironment hostEnvironment) => true;
                public static bool IsEnvironment(this IHostEnvironment hostEnvironment, string environmentName) => false;
            }

            public abstract class BackgroundService : IHostedService { }

            public sealed class NpgsqlEntityFrameworkCorePostgreSQLSettings
            {
                public bool DisableRetry { get; set; }
                public int? CommandTimeout { get; set; }
            }

            public static class AspireEFPostgreSqlExtensions
            {
                public static void AddNpgsqlDbContext<TContext>(this IHostApplicationBuilder builder, string connectionName,
                    System.Action<NpgsqlEntityFrameworkCorePostgreSQLSettings> configureSettings = null,
                    System.Action<Microsoft.EntityFrameworkCore.DbContextOptionsBuilder> configureDbContextOptions = null)
                    where TContext : Microsoft.EntityFrameworkCore.DbContext { }

                public static void EnrichNpgsqlDbContext<TContext>(this IHostApplicationBuilder builder, System.Action<NpgsqlEntityFrameworkCorePostgreSQLSettings> configureSettings = null)
                    where TContext : Microsoft.EntityFrameworkCore.DbContext { }
            }

            public sealed class AIClientBuilder
            {
                public AIClientBuilder AddEmbeddingGenerator() => this;
            }

            public static class AIHostingExtensions
            {
                public static AIClientBuilder AddOllamaApiClient(this IHostApplicationBuilder builder, string connectionName) => null;
                public static AIClientBuilder AddOpenAIClientFromConfiguration(this IHostApplicationBuilder builder, string connectionName) => null;
            }
        }

        namespace Microsoft.Extensions.Logging
        {
            public static class LoggerExtensions
            {
                public static void LogInformation(this ILogger logger, string message, params object[] args) { }
            }
        }

        namespace Microsoft.Extensions.FileProviders
        {
            public interface IFileProvider { }

            public sealed class PhysicalFileProvider : IFileProvider
            {
                public PhysicalFileProvider(string root) { }
            }
        }

        namespace Microsoft.EntityFrameworkCore
        {
            public sealed class DatabaseFacade
            {
                public System.Threading.Tasks.Task MigrateAsync() => System.Threading.Tasks.Task.CompletedTask;
                public void Migrate() { }
            }

            public abstract class DbContext : System.IDisposable
            {
                public DatabaseFacade Database => null;
                public System.Threading.Tasks.Task<int> SaveChangesAsync() => System.Threading.Tasks.Task.FromResult(0);
                public void Dispose() { }
            }

            public sealed class NpgsqlDbContextOptionsBuilder
            {
                public NpgsqlDbContextOptionsBuilder EnableRetryOnFailure() => this;
                public NpgsqlDbContextOptionsBuilder EnableRetryOnFailure(int maxRetryCount, System.TimeSpan maxRetryDelay, System.Collections.Generic.ICollection<string> errorCodesToAdd) => this;
                public NpgsqlDbContextOptionsBuilder UseVector() => this;
            }

            public sealed class DbContextOptionsBuilder
            {
                public DbContextOptionsBuilder UseNpgsql(string connectionString, System.Action<NpgsqlDbContextOptionsBuilder> npgsqlOptionsAction = null) => this;
                public DbContextOptionsBuilder UseNpgsql(System.Action<NpgsqlDbContextOptionsBuilder> npgsqlOptionsAction) => this;
                public DbContextOptionsBuilder UseSqlServer(string connectionString) => this;
                public DbContextOptionsBuilder UseSqlite(string connectionString) => this;
                public DbContextOptionsBuilder AddInterceptors(System.Collections.Generic.IEnumerable<Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor> interceptors) => this;
            }
        }

        namespace Microsoft.EntityFrameworkCore.Diagnostics
        {
            public interface IInterceptor { }

            public interface ISaveChangesInterceptor : IInterceptor { }
        }

        namespace Microsoft.FeatureManagement
        {
            public interface IFeatureManagementBuilder { }

            public static class ServiceCollectionExtensions
            {
                public static IFeatureManagementBuilder AddFeatureManagement(this Microsoft.Extensions.DependencyInjection.IServiceCollection services) => null;
            }
        }

        namespace FluentValidation
        {
            public static class ServiceCollectionExtensions
            {
                public static Microsoft.Extensions.DependencyInjection.IServiceCollection AddValidatorsFromAssemblyContaining<T>(this Microsoft.Extensions.DependencyInjection.IServiceCollection services) => services;
                public static Microsoft.Extensions.DependencyInjection.IServiceCollection AddValidatorsFromAssembly(this Microsoft.Extensions.DependencyInjection.IServiceCollection services, System.Reflection.Assembly assembly) => services;
            }
        }

        namespace Carter
        {
            public static class CarterExtensions
            {
                public static Microsoft.Extensions.DependencyInjection.IServiceCollection AddCarter(this Microsoft.Extensions.DependencyInjection.IServiceCollection services) => services;
                public static void MapCarter(this Microsoft.AspNetCore.Routing.IEndpointRouteBuilder app) { }
            }
        }

        namespace MassTransit
        {
            public interface IBusRegistrationConfigurator
            {
                void AddConsumer<T>() where T : class;
            }

            public static class DependencyInjectionRegistrationExtensions
            {
                public static Microsoft.Extensions.DependencyInjection.IServiceCollection AddMassTransit(this Microsoft.Extensions.DependencyInjection.IServiceCollection services, System.Action<IBusRegistrationConfigurator> configure) => services;
            }
        }

        namespace Asp.Versioning
        {
            public sealed class ApiVersioningOptions
            {
                public bool ReportApiVersions { get; set; }
            }
        }

        namespace Duende.IdentityServer.Services
        {
            public interface IProfileService { }
        }

        namespace Microsoft.AspNetCore.Identity
        {
            public sealed class IdentityBuilder
            {
                public IdentityBuilder AddDefaultTokenProviders() => this;
            }

            public class IdentityUser { }

            public class IdentityRole { }
        }

        namespace Microsoft.AspNetCore.Authentication.JwtBearer
        {
            public static class JwtBearerDefaults
            {
                public const string AuthenticationScheme = "Bearer";
            }

            public sealed class JwtBearerOptions
            {
                public bool MapInboundClaims { get; set; }
                public string Authority { get; set; }
                public string Audience { get; set; }
                public bool RequireHttpsMetadata { get; set; }
                public Microsoft.IdentityModel.Tokens.TokenValidationParameters TokenValidationParameters { get; set; }
            }
        }

        namespace Microsoft.IdentityModel.Tokens
        {
            public sealed class TokenValidationParameters
            {
                public bool ValidateIssuer { get; set; }
                public bool ValidateAudience { get; set; }
                public string ValidIssuer { get; set; }
                public string ValidAudience { get; set; }
            }
        }

        namespace Microsoft.AspNetCore.Authorization
        {
            public sealed class AuthorizationPolicyBuilder
            {
                public AuthorizationPolicyBuilder RequireAuthenticatedUser() => this;
                public AuthorizationPolicyBuilder RequireRole(params string[] roles) => this;
                public AuthorizationPolicyBuilder RequireClaim(string claimType, params string[] allowedValues) => this;
                public AuthorizationPolicy Build() => null;
            }

            public sealed class AuthorizationOptions
            {
                public void AddPolicy(string name, System.Action<AuthorizationPolicyBuilder> configurePolicy) { }
            }
        }

        namespace Microsoft.AspNetCore.Http
        {
            public enum SameSiteMode { Unspecified = -1, None, Lax, Strict }
        }

        namespace Microsoft.AspNetCore.Diagnostics.HealthChecks
        {
            public sealed class HealthCheckOptions
            {
                public System.Func<object, object, System.Threading.Tasks.Task> ResponseWriter { get; set; }
            }
        }

        namespace HealthChecks.UI.Client
        {
            public static class UIResponseWriter
            {
                public static System.Threading.Tasks.Task WriteHealthCheckUIResponse(object context, object report) => System.Threading.Tasks.Task.CompletedTask;
            }
        }

        namespace Microsoft.AspNetCore.Builder
        {
            public interface IEndpointConventionBuilder { }

            public sealed class RouteHandlerBuilder : IEndpointConventionBuilder { }

            public sealed class RouteGroupBuilder : Microsoft.AspNetCore.Routing.IEndpointRouteBuilder, IEndpointConventionBuilder { }

            public sealed class GrpcServiceEndpointConventionBuilder : IEndpointConventionBuilder { }

            public sealed class HubEndpointConventionBuilder : IEndpointConventionBuilder { }

            public interface IVersionedEndpointRouteBuilder : Microsoft.AspNetCore.Routing.IEndpointRouteBuilder { }

            public sealed class CookiePolicyOptions
            {
                public Microsoft.AspNetCore.Http.SameSiteMode MinimumSameSitePolicy { get; set; }
            }

            public sealed class ExceptionHandlerOptions { }

            public static class EndpointRouteBuilderExtensions
            {
                public static RouteHandlerBuilder MapGet(this Microsoft.AspNetCore.Routing.IEndpointRouteBuilder endpoints, string pattern, System.Delegate handler) => null;
                public static RouteGroupBuilder MapGroup(this Microsoft.AspNetCore.Routing.IEndpointRouteBuilder endpoints, string prefix) => null;
                public static GrpcServiceEndpointConventionBuilder MapGrpcService<TService>(this Microsoft.AspNetCore.Routing.IEndpointRouteBuilder builder) where TService : class => null;
                public static HubEndpointConventionBuilder MapHub<THub>(this Microsoft.AspNetCore.Routing.IEndpointRouteBuilder endpoints, string pattern) where THub : Microsoft.AspNetCore.SignalR.Hub => null;
                public static void MapDefaultControllerRoute(this Microsoft.AspNetCore.Routing.IEndpointRouteBuilder endpoints) { }
                public static IEndpointConventionBuilder MapOpenApi(this Microsoft.AspNetCore.Routing.IEndpointRouteBuilder endpoints) => null;
                public static IVersionedEndpointRouteBuilder NewVersionedApi(this Microsoft.AspNetCore.Routing.IEndpointRouteBuilder endpoints, string name) => null;
                public static TBuilder RequireAuthorization<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder => builder;
            }

            public static class ApplicationBuilderExtensions
            {
                public static IApplicationBuilder UseEndpoints(this IApplicationBuilder app, System.Action<Microsoft.AspNetCore.Routing.IEndpointRouteBuilder> configure) => app;
                public static IApplicationBuilder UseRouting(this IApplicationBuilder app) => app;
                public static IApplicationBuilder UseAuthentication(this IApplicationBuilder app) => app;
                public static IApplicationBuilder UseAuthorization(this IApplicationBuilder app) => app;
                public static IApplicationBuilder UseStaticFiles(this IApplicationBuilder app) => app;
                public static IApplicationBuilder UseStatusCodePages(this IApplicationBuilder app) => app;
                public static IApplicationBuilder UseCookiePolicy(this IApplicationBuilder app, CookiePolicyOptions options) => app;
                public static IApplicationBuilder UseIdentityServer(this IApplicationBuilder app) => app;
                public static IApplicationBuilder UseExceptionHandler(this IApplicationBuilder app, System.Action<ExceptionHandlerOptions> configure) => app;
                public static IApplicationBuilder UseHealthChecks(this IApplicationBuilder app, string path, Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions options) => app;
                public static IApplicationBuilder UseHttpsRedirection(this IApplicationBuilder app) => app;
                public static IApplicationBuilder UseDeveloperExceptionPage(this IApplicationBuilder app) => app;
                public static IApplicationBuilder UseSwagger(this IApplicationBuilder app) => app;
                public static IApplicationBuilder UseSwaggerUI(this IApplicationBuilder app, System.Action<Swashbuckle.AspNetCore.SwaggerUI.SwaggerUIOptions> setupAction) => app;
                public static void MapControllers(this Microsoft.AspNetCore.Routing.IEndpointRouteBuilder endpoints) { }
            }
        }

        // MultiShop and .NET-Microservices-Sample.
        namespace Microsoft.Extensions.DependencyInjection
        {
            public enum ServiceLifetime { Singleton, Scoped, Transient }

            public static class MoreServiceCollectionExtensions
            {
                public static IServiceCollection AddScoped(this IServiceCollection services, System.Type serviceType, System.Type implementationType) => services;
                public static IServiceCollection AddScoped<TService>(this IServiceCollection services) where TService : class => services;
                public static IServiceCollection AddDbContext<TContext>(this IServiceCollection services, System.Action<Microsoft.EntityFrameworkCore.DbContextOptionsBuilder> optionsAction, ServiceLifetime contextLifetime)
                    where TContext : Microsoft.EntityFrameworkCore.DbContext => services;
                public static AuthenticationBuilder AddAuthentication(this IServiceCollection services) => null;
                public static AuthenticationBuilder AddJwtBearer(this AuthenticationBuilder builder, string authenticationScheme, System.Action<Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerOptions> configureOptions) => builder;
                public static IServiceCollection AddOpenApi(this IServiceCollection services) => services;
                public static IMvcBuilder AddControllers(this IServiceCollection services, System.Action<Microsoft.AspNetCore.Mvc.MvcOptions> configure) => null;
                public static IServiceCollection AddAutoMapper(this IServiceCollection services, params System.Reflection.Assembly[] assemblies) => services;
                public static IServiceCollection AddAutoMapper(this IServiceCollection services, params System.Type[] profileAssemblyMarkerTypes) => services;
                public static IServiceCollection AddSwaggerGen(this IServiceCollection services, System.Action<Swashbuckle.AspNetCore.SwaggerGen.SwaggerGenOptions> setupAction) => services;
                public static IServiceCollection AddOutputCache(this IServiceCollection services) => services;
                public static IServiceCollection AddStackExchangeRedisCache(this IServiceCollection services, System.Action<Microsoft.Extensions.Caching.StackExchangeRedis.RedisCacheOptions> setupAction) => services;
            }
        }

        namespace Microsoft.Extensions.Configuration
        {
            public static class ConfigurationSectionExtensions
            {
                public static IConfiguration GetSection(this IConfiguration configuration, string key) => configuration;
            }
        }

        namespace Microsoft.Extensions.Options
        {
            public interface IOptions<out TOptions> where TOptions : class
            {
                TOptions Value { get; }
            }
        }

        namespace Microsoft.Extensions.Hosting
        {
            public static class HostEnvironmentProductionExtensions
            {
                public static bool IsProduction(this IHostEnvironment hostEnvironment) => false;
            }
        }

        namespace Microsoft.Extensions.Caching.StackExchangeRedis
        {
            public sealed class RedisCacheOptions
            {
                public string Configuration { get; set; }
            }
        }

        namespace Microsoft.AspNetCore.Authorization
        {
            public sealed class AuthorizationPolicy { }
        }

        namespace Microsoft.AspNetCore.Mvc
        {
            public sealed class MvcOptions
            {
                public System.Collections.Generic.IList<object> Filters { get; } = new System.Collections.Generic.List<object>();
            }
        }

        namespace Microsoft.AspNetCore.Mvc.Authorization
        {
            public sealed class AuthorizeFilter
            {
                public AuthorizeFilter(Microsoft.AspNetCore.Authorization.AuthorizationPolicy policy) { }
            }
        }

        namespace System.IdentityModel.Tokens.Jwt
        {
            public sealed class JwtSecurityTokenHandler
            {
                public static System.Collections.Generic.IDictionary<string, string> DefaultInboundClaimTypeMap { get; } = new System.Collections.Generic.Dictionary<string, string>();
            }
        }

        namespace Microsoft.OpenApi.Models
        {
            public sealed class OpenApiInfo
            {
                public string Title { get; set; }
                public string Version { get; set; }
            }
        }

        namespace Swashbuckle.AspNetCore.SwaggerGen
        {
            public sealed class SwaggerGenOptions
            {
                public void SwaggerDoc(string name, Microsoft.OpenApi.Models.OpenApiInfo info) { }
            }
        }

        namespace Swashbuckle.AspNetCore.SwaggerUI
        {
            public sealed class SwaggerUIOptions
            {
                public void SwaggerEndpoint(string url, string name) { }
            }
        }

        namespace Scalar.AspNetCore
        {
            public static class ScalarEndpointRouteBuilderExtensions
            {
                public static Microsoft.AspNetCore.Builder.IEndpointConventionBuilder MapScalarApiReference(this Microsoft.AspNetCore.Routing.IEndpointRouteBuilder endpoints) => null;
            }
        }

        namespace RestSharp
        {
            public sealed class RestClient
            {
                public RestClient(string baseUrl) { }
            }
        }
        """;
}
