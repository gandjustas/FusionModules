using FusionModules.Analyzers.Tests.Fixtures;
using static FusionModules.Analyzers.Tests.Fixtures.FixtureSolution;

namespace FusionModules.Analyzers.Tests;

/// <summary>
/// MOD0015's rules of 0.5.0's stage 1 that no trial solution shows by itself: written small, as
/// the stage 0 list names them (<c>release-0.5.0-stage0\requirements.md</c>).
/// </summary>
public class ProgramConversionStage1Tests
{
    private static FixtureProject OtherProgram(params string[] references) => new("Other.API", true, references, ("Program.cs", """
        var builder = WebApplication.CreateBuilder(args);
        var app = builder.Build();
        app.Run();
        """));

    /// <summary>R1.13. A call that leaves its caller's name to the compiler would name the module's method: it stays.</summary>
    [Test]
    public async Task ACallTakingCallerInformation_Stays()
    {
        var after = await (await FixtureSolution.CreateAsync(
            OtherProgram(),
            new("Svc", true, [],
                ("Program.cs", """
                    using Svc;

                    var builder = WebApplication.CreateBuilder(args);
                    builder.Services.AddTraced<Thing>();
                    builder.Services.AddScoped<IThing, Thing>();
                    var app = builder.Build();
                    app.Run();
                    """),
                ("Types.cs", """
                    namespace Svc;

                    public interface IThing { }

                    public class Thing : IThing { }

                    public static class Registrations
                    {
                        public static IServiceCollection AddTraced<T>(this IServiceCollection services, [System.Runtime.CompilerServices.CallerMemberName] string caller = "") => services;
                    }
                    """)))).FixAsync("Svc");

        var program = Flat(await after.TextAsync("Svc", "Program.cs"));
        var module = Flat(await after.TextAsync("Svc", "Module.cs"));
        await Assert.That(module).Contains("AddScoped<IThing,Thing>()");
        await Assert.That(program).Contains("builder.Services.AddTraced<Thing>();");
        await Assert.That(module).DoesNotContain("AddTraced");
    }

    /// <summary>A connection string that a call which stays takes too is declared in both; what is no plain read of the configuration keeps its users in the program.</summary>
    [Test]
    [Arguments("var connectionString = builder.Configuration.GetConnectionString(\"Orders\");", true)]
    [Arguments("string connectionString = builder.Configuration[\"Orders\"] ?? throw new InvalidOperationException(\"none\");", true)]
    [Arguments("var connectionString = builder.Configuration.GetSection(\"Orders\")[\"Main\"]!;", true)]
    [Arguments("var connectionString = builder.Configuration.GetConnectionString(\"Orders\"); connectionString += \";x\";", false)]
    [Arguments("var connectionString = Secrets.Next(builder.Configuration);", false)]
    public async Task ALocalAStatementThatStaysUsesToo_IsDeclaredInBoth_WhereItOnlyReadsTheConfiguration(string declaration, bool moves)
    {
        var after = await (await FixtureSolution.CreateAsync(
            OtherProgram(),
            new("Svc", true, [],
                ("Program.cs", $$"""
                    using Svc;

                    var builder = WebApplication.CreateBuilder(args);
                    {{declaration}}
                    builder.Services.AddSingleton<IOrders>(_ => new Orders(connectionString));
                    builder.Services.AddScoped<Always>();
                    Console.WriteLine(connectionString);
                    var app = builder.Build();
                    app.Run();
                    """),
                ("Types.cs", """
                    namespace Svc;

                    public interface IOrders { }

                    public class Orders(string? connectionString) : IOrders { public string? ConnectionString => connectionString; }

                    public class Always { }

                    public static class Secrets { public static string Next(IConfiguration configuration) => Guid.NewGuid().ToString(); }
                    """)))).FixAsync("Svc");

        var program = Flat(await after.TextAsync("Svc", "Program.cs"));
        var module = Flat(await after.TextAsync("Svc", "Module.cs"));
        await Assert.That(module).Contains("AddScoped<Always>()");
        await Assert.That(program).Contains("connectionString=");
        await Assert.That(program).Contains("Console.WriteLine(connectionString);");
        await Assert.That(module.Contains("new Orders(connectionString)", StringComparison.Ordinal)).IsEqualTo(moves);
        await Assert.That(module.Contains("connectionString=builder.Configuration", StringComparison.Ordinal)).IsEqualTo(moves);
        await Assert.That(program.Contains("new Orders(connectionString)", StringComparison.Ordinal)).IsEqualTo(!moves);
    }

    /// <summary>
    /// What reads the configuration after the program adds a source to it stays; <c>builder.Host.UseSerilog(…)</c>, the first line of many
    /// programs, adds none: pitstop's contexts stayed in their programs for it.
    /// </summary>
    [Test]
    [Arguments("builder.Host.UseSerilog((context, logging) => { });", true)]
    [Arguments("builder.WebHost.ConfigureKestrel(options => { });", true)]
    [Arguments("builder.Host.ConfigureAppConfiguration(configuration => { });", false)]
    [Arguments("builder.Host.UseSerilog((context, logging) => { }).ConfigureAppConfiguration(configuration => { });", false)]
    [Arguments("builder.Host.UseSomethingElse();", false)]
    public async Task WhatReadsTheConfigurationAfterTheHostIsSetUp_Moves_UnlessThatMayAddASource(string setUp, bool moves)
    {
        var after = await (await FixtureSolution.CreateAsync(
            OtherProgram(),
            new("Svc", true, [],
                ("Program.cs", $$"""
                    using Svc;

                    var builder = WebApplication.CreateBuilder(args);
                    {{setUp}}
                    var connectionString = builder.Configuration.GetConnectionString("Orders");
                    builder.Services.AddSingleton<IOrders>(_ => new Orders(connectionString));
                    builder.Services.AddScoped<Always>();
                    var app = builder.Build();
                    app.Run();
                    """),
                ("Types.cs", """
                    namespace Svc;

                    public interface IOrders { }

                    public class Orders(string? connectionString) : IOrders { public string? ConnectionString => connectionString; }

                    public class Always { }

                    public static class HostExtensions
                    {
                        public static IHostBuilder UseSerilog(this IHostBuilder builder, Action<HostBuilderContext, object> configure) => builder;

                        public static IHostBuilder UseSomethingElse(this IHostBuilder builder) => builder;

                        public static IHostBuilder ConfigureAppConfiguration(this IHostBuilder builder, Action<object> configure) => builder;

                        public static Microsoft.AspNetCore.Hosting.IWebHostBuilder ConfigureKestrel(this Microsoft.AspNetCore.Hosting.IWebHostBuilder builder, Action<object> configure) => builder;
                    }
                    """)))).FixAsync("Svc");

        var module = Flat(await after.TextAsync("Svc", "Module.cs"));
        await Assert.That(module).Contains("AddScoped<Always>()");
        await Assert.That(module.Contains("AddSingleton<IOrders>(", StringComparison.Ordinal)).IsEqualTo(moves);
        await Assert.That(module.Contains("GetConnectionString(\"Orders\")", StringComparison.Ordinal)).IsEqualTo(moves);
    }

    /// <summary>R1.18. The project has a ModuleBase of its own in the module's namespace: the module names FusionModules' in full.</summary>
    [Test]
    public async Task AModuleBaseOfTheProjectsOwn_TheModuleNamesFusionModulesInFull()
    {
        var after = await (await FixtureSolution.CreateAsync(
            OtherProgram(),
            new("Svc", true, [],
                ("Program.cs", """
                    var builder = WebApplication.CreateBuilder(args);
                    builder.Services.AddScoped<Svc.IThing, Svc.Thing>();
                    var app = builder.Build();
                    app.Run();
                    """),
                ("Types.cs", """
                    namespace Svc;

                    public interface IThing { }

                    public class Thing : IThing { }

                    public abstract class ModuleBase { }
                    """)))).FixAsync("Svc");

        await Assert.That(Flat(await after.TextAsync("Svc", "Module.cs"))).Contains(":global::FusionModules.ModuleBase");
    }

    /// <summary>
    /// R1.08. Every program builds its WebApplication through the solution's factory, and no code
    /// of theirs names WebApplication: the projects they share are shared all the same, and what
    /// they register stays in the program.
    /// </summary>
    [Test]
    public async Task ProgramsBuiltByTheSolutionsFactory_ShareWhatTheyReference()
    {
        const string factoryProgram = """
            using Shared.Hosting;

            var builder = SharedHost.CreateBuilder(args);
            builder.Services.AddShared();
            var app = builder.Build();
            app.Run();
            """;
        var after = await (await FixtureSolution.CreateAsync(
            new("Shared", false, [], ("SharedHost.cs", """
                namespace Shared.Hosting;

                public sealed class SharedThing { }

                public static class SharedHost
                {
                    public static Microsoft.AspNetCore.Builder.WebApplicationBuilder CreateBuilder(string[] args) => Microsoft.AspNetCore.Builder.WebApplication.CreateBuilder(args);

                    public static IServiceCollection AddShared(this IServiceCollection services) => services.AddSingleton<SharedThing>();
                }
                """)),
            new("Other.API", true, ["Shared"], ("Program.cs", factoryProgram)),
            new("Svc", true, ["Shared"],
                ("Program.cs", """
                    using Shared.Hosting;
                    using Svc;

                    var builder = SharedHost.CreateBuilder(args);
                    builder.Services.AddShared();
                    builder.Services.AddScoped<IThing, Thing>();
                    var app = builder.Build();
                    app.Run();
                    """),
                ("Types.cs", """
                    namespace Svc;

                    public interface IThing { }

                    public class Thing : IThing { }
                    """)))).FixAsync("Svc");

        await Assert.That(Flat(await after.TextAsync("Svc", "Module.cs"))).Contains("AddScoped<IThing,Thing>()");
        await Assert.That(Flat(await after.TextAsync("Svc", "Program.cs"))).Contains("builder.Services.AddShared();");
    }

    /// <summary>
    /// R1.04, R1.17. progcoder's Catalog.Grpc: the method gives the program calls of namespaces
    /// the program imports already, and uses for its own middleware: the usings stay.
    /// </summary>
    [Test]
    public async Task WhatAMethodGivesBack_KeepsTheProgramsUsings()
    {
        var shared = TrialSolutions.ProgcoderCommunication.Where(project => project.Name is "BuildingBlocks" or "EventSourcing.MassTransit" or "Basket.Api").ToArray();
        var after = await (await FixtureSolution.CreateAsync(
        [
            .. shared,
            new("Catalog.Grpc", true, ["BuildingBlocks"],
                ("Program.cs", """
                    #region using

                    using BuildingBlocks.DistributedTracing;
                    using BuildingBlocks.Logging;
                    using Catalog.Grpc;

                    #endregion

                    var builder = WebApplication.CreateBuilder(args);

                    // Add services to the container.
                    builder.Services
                        .AddGrpcServices(builder.Configuration);

                    var app = builder.Build();

                    app.UseSerilogReqLogging();
                    app.UsePrometheusEndpoint();

                    app.MapGet("/", () => "Catalog gRPC is running...");

                    app.Run();
                    """),
                ("DependencyInjection.cs", """
                    #region using

                    using BuildingBlocks.DistributedTracing;
                    using BuildingBlocks.Logging;

                    #endregion

                    namespace Catalog.Grpc;

                    public static class DependencyInjection
                    {
                        public static IServiceCollection AddGrpcServices(
                           this IServiceCollection services,
                           IConfiguration cfg)
                        {
                            services.AddDistributedTracing(cfg);
                            services.AddSerilogLogging(cfg);
                            services.AddSingleton<ApiKeyValidationInterceptor>();

                            return services;
                        }
                    }

                    public sealed class ApiKeyValidationInterceptor { }
                    """)),
        ])).FixAsync("Catalog.Grpc");

        var program = Flat(await after.TextAsync("Catalog.Grpc", "Program.cs"));
        await Assert.That(program).Contains("using BuildingBlocks.Logging;");
        await Assert.That(program).Contains("builder.Services.AddSerilogLogging(builder.Configuration);");
        await Assert.That(Flat(await after.TextAsync("Catalog.Grpc", "Module.cs"))).Contains("AddGrpcServices(builder.Configuration)");
    }

    /// <summary>
    /// R1.02, R1.04 (stage 2's probe of eShop's WebhookClient): what stays in a split method still
    /// registers someone else's contract, and a registration before the call stays in the program;
    /// the call stays whole, and the method is not touched.
    /// </summary>
    [Test]
    public async Task ASplitMethodKeepingSomeoneElsesContract_StaysAfterWhatStaysBeforeIt()
    {
        var after = await (await FixtureSolution.CreateAsync(
            OtherProgram(),
            new("Svc", true, [],
                ("Program.cs", """
                    using Svc;

                    var builder = WebApplication.CreateBuilder(args);
                    builder.Services.AddControllers();
                    builder.AddApplicationServices();
                    builder.Services.AddScoped<Svc.IThing, Svc.Thing>();
                    var app = builder.Build();
                    app.Run();
                    """),
                ("Extensions.cs", """
                    using Duende.IdentityServer.Services;

                    namespace Svc;

                    public interface IThing { }

                    public class Thing : IThing { }

                    public class ProfileService : IProfileService { }

                    internal static class Extensions
                    {
                        public static void AddApplicationServices(this IHostApplicationBuilder builder)
                        {
                            builder.Services.AddAuthentication("Bearer");
                            builder.Services.AddTransient<IProfileService, ProfileService>();
                        }
                    }
                    """)))).FixAsync("Svc");

        await Assert.That(Flat(await after.TextAsync("Svc", "Program.cs"))).Contains("builder.AddApplicationServices();");
        await Assert.That(Flat(await after.TextAsync("Svc", "Extensions.cs"))).Contains("builder.Services.AddAuthentication(\"Bearer\");");
        await Assert.That(Flat(await after.TextAsync("Svc", "Module.cs"))).Contains("AddScoped<Svc.IThing,Svc.Thing>()");
    }

    /// <summary>
    /// R1.04 (stage 2's convert of eShop's WebhookClient): an own method calls another own method
    /// that is the whole application's — the authentication. That call leaves for the program like
    /// any other: calling an own method is not naming the service's code.
    /// </summary>
    [Test]
    public async Task AnOwnMethodThatIsTheWholeApplications_LeavesTheMethodThatCallsIt()
    {
        var after = await (await FixtureSolution.CreateAsync(
            OtherProgram(),
            new("Svc", true, [],
                ("Program.cs", """
                    using Svc;

                    var builder = WebApplication.CreateBuilder(args);
                    builder.Services.AddControllers();
                    builder.AddApplicationServices();
                    var app = builder.Build();
                    app.Run();
                    """),
                ("Extensions.cs", """
                    namespace Svc;

                    public interface IThing { }

                    public class Thing : IThing { }

                    internal static class Extensions
                    {
                        public static void AddApplicationServices(this IHostApplicationBuilder builder)
                        {
                            builder.AddAuthenticationServices();
                            builder.Services.AddScoped<IThing, Thing>();
                        }

                        public static void AddAuthenticationServices(this IHostApplicationBuilder builder)
                        {
                            builder.Services.AddAuthentication("Bearer");
                        }
                    }
                    """)))).FixAsync("Svc");

        var program = Flat(await after.TextAsync("Svc", "Program.cs"));
        await Assert.That(program).Contains("builder.AddAuthenticationServices();");
        await Assert.That(Flat(await after.TextAsync("Svc", "Module.cs"))).Contains("builder.AddApplicationServices();");
        await Assert.That(Flat(await after.TextAsync("Svc", "Extensions.cs"))).DoesNotContain("builder.AddAuthenticationServices();builder.Services");
    }

    /// <summary>
    /// A program with nothing of its own to move (MultiShop's D1, progcoder's 14): a module all the
    /// same — a new Module.cs, its hosting startup, the usings and an empty class; none where the
    /// project has a module class already.
    /// </summary>
    [Test]
    public async Task EmptyModule_IsAModuleClassWithItsHostingStartup_NoneWhereOneIs()
    {
        var solution = await FixtureSolution.CreateAsync(
            OtherProgram(),
            new("Svc", true, [],
                ("Program.cs", "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.Run();\n")));
        var project = solution.Solution.Projects.Single(candidate => candidate.Name == "Svc");

        var made = await FusionModules.CodeFixes.ProgramToModule.EmptyModuleAsync(project, CancellationToken.None);

        var module = made.GetProject(project.Id)!.Documents.Single(document => document.Name == "Module.cs");
        var text = (await module.GetTextAsync()).ToString();
        await Assert.That(Flat(text)).IsEqualTo(Flat("using FusionModules;\n\n[assembly: HostingStartup(typeof(Svc.Module))]\n\nnamespace Svc;\n\ninternal sealed class Module : ModuleBase\n{\n}\n"));
        await Assert.That(text).Contains("internal sealed class Module : ModuleBase\n{\n}\n");
        var diagnostics = (await made.GetProject(project.Id)!.GetCompilationAsync())!.GetDiagnostics().Where(diagnostic => diagnostic.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error && diagnostic.Location.SourceTree?.FilePath.EndsWith("Module.cs", StringComparison.Ordinal) == true).ToList();
        await Assert.That(diagnostics).IsEmpty();

        var again = await FusionModules.CodeFixes.ProgramToModule.EmptyModuleAsync(made.GetProject(project.Id)!, CancellationToken.None);
        await Assert.That(again).IsSameReferenceAs(made);
    }

    /// <summary>
    /// Decision 14, the fix's existing-module path: a project with a module of its own gets the
    /// program's startup work added to it — the class nested, its registration in the override.
    /// </summary>
    [Test]
    public async Task StartupWork_IsAddedToAModuleThatExists()
    {
        var solution = await FixtureSolution.CreateAsync(
            OtherProgram(),
            new("Svc", true, [],
                ("Program.cs", """
                    using Svc;

                    var builder = WebApplication.CreateBuilder(args);
                    builder.Services.AddScoped<IThing, Thing>();
                    var app = builder.Build();
                    await Seeder.SeedAsync(app);
                    app.Run();
                    """),
                ("Types.cs", """
                    namespace Svc;

                    public interface IThing { }

                    public class Thing : IThing { }

                    public static class Seeder
                    {
                        public static Task SeedAsync(IHost app, CancellationToken cancellationToken = default) => Task.CompletedTask;
                    }
                    """),
                ("OrdersModule.cs", """
                    using FusionModules;

                    [assembly: HostingStartup(typeof(Svc.OrdersModule))]

                    namespace Svc;

                    internal sealed class OrdersModule : ModuleBase
                    {
                        protected override void ConfigureServices(IHostApplicationBuilder builder)
                        {
                        }
                    }
                    """)));

        // The analyzer does not report a project that has a module already; the refactoring
        // converts it, through the same conversion.
        var document = solution.Solution.Projects.Single(project => project.Name == "Svc").Documents.Single(document => document.Name == "Program.cs");
        var converted = await FusionModules.CodeFixes.ProgramToModule.ConvertAsync(document, CancellationToken.None);
        var module = Flat((await converted.GetDocument(converted.Projects.Single(project => project.Name == "Svc").Documents.Single(d => d.Name == "OrdersModule.cs").Id)!.GetTextAsync()).ToString());
        var program = Flat((await converted.GetDocument(document.Id)!.GetTextAsync()).ToString());

        await Assert.That(module).Contains("AddHostedService<StartupWork>()");
        await Assert.That(module).Contains("private sealed class StartupWork:IHostedLifecycleService");
        await Assert.That(module).Contains("await Seeder.SeedAsync(app,cancellationToken:cancellationToken);");
        await Assert.That(program).DoesNotContain("SeedAsync");
    }

    private static FixtureProject[] StartupWorkSolution(string program) =>
    [
        new("Shared", false, [], ("Seeding.cs", """
            namespace Shared.Seeding;

            public static class SharedSeeding
            {
                public static Task SharedSeedAsync(this WebApplication app) => Task.CompletedTask;
            }
            """)),
        OtherProgram("Shared"),
        new("Svc", true, ["Shared"],
            ("Program.cs", program),
            ("Data.cs", """
                namespace Svc;

                public interface IThing { }

                public class Thing : IThing { }

                public static class Migrations
                {
                    public static IApplicationBuilder UseMigration(this IApplicationBuilder app)
                    {
                        using var scope = app.ApplicationServices.CreateScope();
                        return app;
                    }
                }

                public static class Seeder
                {
                    public static Task SeedAsync(IHost app, CancellationToken cancellationToken = default) => Task.CompletedTask;
                }
                """)),
    ];

    /// <summary>
    /// R1.10, decision 14. The startup work moves whole, in the program's order, into a hosted
    /// service registered first in the module; a call that takes a token it is not given is given
    /// the start's; an own IApplicationBuilder extension that only wants the services takes an IHost.
    /// </summary>
    [Test]
    public async Task StartupWork_MovesWholeInOrder_RegisteredFirst()
    {
        var after = await (await FixtureSolution.CreateAsync(StartupWorkSolution("""
            using Svc;

            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddScoped<IThing, Thing>();
            var app = builder.Build();
            app.UseMigration();
            await Seeder.SeedAsync(app);
            app.Run();
            """))).FixAsync("Svc");

        var program = Flat(await after.TextAsync("Svc", "Program.cs"));
        var module = Flat(await after.TextAsync("Svc", "Module.cs"));
        var data = Flat(await after.TextAsync("Svc", "Data.cs"));

        await Assert.That(program).DoesNotContain("UseMigration");
        await Assert.That(program).DoesNotContain("SeedAsync");
        var registered = module.IndexOf("AddHostedService<StartupWork>()", StringComparison.Ordinal);
        await Assert.That(registered).IsGreaterThan(-1);
        await Assert.That(registered).IsLessThan(module.IndexOf("AddScoped<IThing,Thing>()", StringComparison.Ordinal));
        var migration = module.IndexOf("app.UseMigration();", StringComparison.Ordinal);
        await Assert.That(migration).IsGreaterThan(-1);
        await Assert.That(module.IndexOf("await Seeder.SeedAsync(app,cancellationToken:cancellationToken);", StringComparison.Ordinal)).IsGreaterThan(migration);
        await Assert.That(data).Contains("public static IHost UseMigration(this IHost app)");
        await Assert.That(data).Contains("app.Services.CreateScope()");
    }

    /// <summary>
    /// R1.10, decision 3. Shared code awaited with the application is startup work this program
    /// cannot edit: none of the startup work moves, so that its order stays whole.
    /// </summary>
    [Test]
    public async Task StartupWork_WithSharedCodeThatCannotMove_StaysWhole()
    {
        var after = await (await FixtureSolution.CreateAsync(StartupWorkSolution("""
            using Shared.Seeding;
            using Svc;

            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddScoped<IThing, Thing>();
            var app = builder.Build();
            app.UseMigration();
            await app.SharedSeedAsync();
            app.Run();
            """))).FixAsync("Svc");

        var program = Flat(await after.TextAsync("Svc", "Program.cs"));
        var module = Flat(await after.TextAsync("Svc", "Module.cs"));

        await Assert.That(module).Contains("AddScoped<IThing,Thing>()");
        await Assert.That(module).DoesNotContain("StartupWork");
        await Assert.That(program).Contains("app.UseMigration();await app.SharedSeedAsync();");
    }
}
