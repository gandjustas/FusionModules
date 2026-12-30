using FusionModules.Analyzers.Tests.Fixtures;
using FusionModules.CodeFixes;
using static FusionModules.Analyzers.Tests.Fixtures.FixtureSolution;

namespace FusionModules.Analyzers.Tests;

/// <summary>
/// What dotnet modules convert does beyond the IDE's fix, in 0.5.0's stage 2b: it decides the
/// application-wide lists by the inventory's facts, and it edits a method of a shared project when
/// every caller in the solution can take the edit. Both are set around one service by convert.
/// </summary>
public class ProgramConversionStage2bTests
{
    private static FixtureProject Program(string name, string program, params string[] references) => new(name, true, references, ("Program.cs", program));

    private static FixtureProject[] SharedStartupSolution() =>
    [
        new("Shared", false, [], ("SchemaGate.cs", """
            namespace Shared.Hosting;

            public static class SchemaGate
            {
                public static Task EnsureSchemaAsync(this WebApplication app)
                {
                    using var scope = app.Services.CreateScope();
                    app.Logger.LogInformation("schema up to date");
                    return Task.CompletedTask;
                }
            }
            """)),
        Program("Other.API", """
            using Shared.Hosting;

            var builder = WebApplication.CreateBuilder(args);
            var app = builder.Build();
            await app.EnsureSchemaAsync();
            app.Run();
            """, "Shared"),
        new("Svc", true, ["Shared"],
            ("Program.cs", """
                using Shared.Hosting;
                using Svc;

                var builder = WebApplication.CreateBuilder(args);
                builder.Services.AddScoped<IThing, Thing>();
                var app = builder.Build();
                await app.EnsureSchemaAsync();
                app.Run();
                """),
            ("Types.cs", """
                namespace Svc;

                public interface IThing { }

                public class Thing : IThing { }
                """)),
    ];

    /// <summary>
    /// <c>using (var scope = app.Services.CreateScope()) { … }</c>, the way a program creates its database: startup work as a call is.
    /// It stayed in the program, and join then moved it into a host that names none of the module's types (the trial of 0.19).
    /// </summary>
    [Test]
    [Arguments("using (var scope = app.Services.CreateScope())\n{\n    var thing = scope.ServiceProvider.GetRequiredService<IThing>();\n    try\n    {\n        await thing.CreateAsync();\n    }\n    catch (Exception)\n    {\n        throw;\n    }\n}", true)]
    [Arguments("try\n{\n    await app.Services.GetRequiredService<IThing>().CreateAsync();\n}\ncatch (InvalidOperationException) { }", true)]
    [Arguments("using (var scope = app.Services.CreateScope())\n{\n    if (scope.ServiceProvider.GetService<IThing>() is null)\n    {\n        return;\n    }\n}", false)]
    public async Task AScopeOfTheApplicationsServices_IsStartupWork_UnlessItEndsTheProgram(string statement, bool moves)
    {
        FixtureProject[] projects =
        [
            new("Svc", true, [],
                ("Program.cs", "using Svc;\n\nvar builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddScoped<IThing, Thing>();\nvar app = builder.Build();\n" + statement + "\napp.Run();\n"),
                ("Types.cs", "namespace Svc;\n\npublic interface IThing { Task CreateAsync(); }\n\npublic class Thing : IThing { public Task CreateAsync() => Task.CompletedTask; }\n")),
        ];

        var after = await (await FixtureSolution.CreateAsync(projects)).FixAsync("Svc");
        var program = Flat(await after.TextAsync("Svc", "Program.cs"));
        var module = Flat(await after.TextAsync("Svc", "Module.cs"));

        await Assert.That(program.Contains("app.Services", StringComparison.Ordinal)).IsEqualTo(!moves).Because(program);
        await Assert.That(module.Contains("StartingAsync(CancellationToken cancellationToken){" + Flat(statement)[..12], StringComparison.Ordinal)).IsEqualTo(moves).Because(module);
    }

    /// <summary>
    /// 2b, item 3: arcade's SchemaGate. A method of a project every service shares, awaited with the
    /// application, is retyped to IHost when convert sees that each caller passes a host — its
    /// logger read as WebApplication's is, by the application's name — and the startup work moves.
    /// </summary>
    [Test]
    public async Task ASharedStartupMethod_IsRetyped_WhenEveryCallerCanTakeIt()
    {
        ProgramToModule.SolutionWide.Value = true;
        try
        {
            var after = await (await FixtureSolution.CreateAsync(SharedStartupSolution())).FixAsync("Svc");
            var gate = Flat(await after.TextAsync("Shared", "SchemaGate.cs"));
            var program = Flat(await after.TextAsync("Svc", "Program.cs"));
            var module = Flat(await after.TextAsync("Svc", "Module.cs"));

            await Assert.That(gate).Contains("public static Task EnsureSchemaAsync(this IHost app)");
            await Assert.That(gate).Contains("app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(app.Services.GetRequiredService<IHostEnvironment>().ApplicationName??\"WebApplication\").LogInformation(");
            await Assert.That(program).DoesNotContain("EnsureSchemaAsync");
            await Assert.That(module).Contains("await app.EnsureSchemaAsync();");
            await Assert.That(Flat(await after.TextAsync("Other.API", "Program.cs"))).Contains("await app.EnsureSchemaAsync();");
        }
        finally
        {
            ProgramToModule.SolutionWide.Value = false;
        }
    }

    /// <summary>
    /// EcommerceDDD: a method that takes the builder's configuration as the class it is, and an async one that returns the application it was
    /// given. The module's configuration is an IConfigurationManager, and its application an IHost: eight modules did not compile.
    /// </summary>
    [Test]
    [Arguments("configuration.GetConnectionString(\"Shop\")", true)]
    [Arguments("((IConfigurationRoot)configuration).ToString()", false)]
    public async Task AMethodThatTakesAConfigurationManager_TakesItsInterface_WhereThatIsEnough(string read, bool moves)
    {
        ProgramToModule.SolutionWide.Value = true;
        try
        {
            var after = await (await FixtureSolution.CreateAsync(
                new("Shared", false, [], ("Store.cs", $$"""
                    namespace Shared.Hosting;

                    public static class Store
                    {
                        public static void AddStore<T>(this IServiceCollection services, ConfigurationManager configuration) where T : class
                        {
                            if (configuration == null) { throw new ArgumentNullException(nameof(configuration)); }
                            var text = {{read}} + configuration["Shop:Name"];
                            services.AddSingleton<T>();
                        }
                    }
                    """)),
                Program("Other.API", "using Shared.Hosting;\n\nvar builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddStore<Version>(builder.Configuration);\nvar app = builder.Build();\napp.Run();\n", "Shared"),
                new("Svc", true, ["Shared"],
                    ("Program.cs", """
                        using Shared.Hosting;
                        using Svc;

                        var builder = WebApplication.CreateBuilder(args);
                        builder.Services.AddScoped<IThing, Thing>();
                        builder.Services.AddStore<Thing>(builder.Configuration);
                        var app = builder.Build();
                        await app.SeedAsync();
                        app.Run();
                        """),
                    ("Types.cs", """
                        namespace Svc;

                        public interface IThing { }

                        public class Thing : IThing { }

                        public static class Seeding
                        {
                            public static async Task<IApplicationBuilder> SeedAsync(this IApplicationBuilder app)
                            {
                                using var scope = app.ApplicationServices.CreateScope();
                                await Task.Yield();
                                return app;
                            }
                        }
                        """)))).FixAsync("Svc");
            var program = Flat(await after.TextAsync("Svc", "Program.cs"));

            await Assert.That(Flat(await after.TextAsync("Svc", "Types.cs"))).Contains("async Task<IHost>SeedAsync(this IHost app)");
            await Assert.That(program).DoesNotContain("SeedAsync");
            await Assert.That(Flat(await after.TextAsync("Shared", "Store.cs"))).Contains(moves ? "IConfigurationManager configuration" : ",ConfigurationManager configuration");
            await Assert.That(program.Contains("AddStore", StringComparison.Ordinal)).IsEqualTo(!moves).Because(program);
        }
        finally
        {
            ProgramToModule.SolutionWide.Value = false;
        }
    }

    /// <summary>Decision 3 for the IDE: without convert's view of the solution, the shared method is not the fix's to edit.</summary>
    [Test]
    public async Task ASharedStartupMethod_StaysForTheIde()
    {
        var after = await (await FixtureSolution.CreateAsync(SharedStartupSolution())).FixAsync("Svc", solutionWide: false);

        await Assert.That(Flat(await after.TextAsync("Shared", "SchemaGate.cs"))).Contains("this WebApplication app");
        await Assert.That(Flat(await after.TextAsync("Svc", "Program.cs"))).Contains("await app.EnsureSchemaAsync();");
    }

    /// <summary>A caller that uses what the method returns keeps it as it is: the method stays shared and unedited.</summary>
    [Test]
    public async Task ASharedMethodWhoseResultACallerUses_IsNotRetyped()
    {
        ProgramToModule.SolutionWide.Value = true;
        try
        {
            var after = await (await FixtureSolution.CreateAsync(
                new("Shared", false, [], ("Infrastructure.cs", """
                    namespace Shared.Hosting;

                    public static class Infrastructure
                    {
                        public static WebApplication UseInfrastructure(this WebApplication app)
                        {
                            using var scope = app.Services.CreateScope();
                            return app;
                        }
                    }
                    """)),
                Program("Other.API", """
                    using Shared.Hosting;

                    var builder = WebApplication.CreateBuilder(args);
                    var app = builder.Build();
                    app.UseInfrastructure().UseRouting();
                    app.Run();
                    """, "Shared"),
                new("Svc", true, ["Shared"],
                    ("Program.cs", """
                        using Shared.Hosting;
                        using Svc;

                        var builder = WebApplication.CreateBuilder(args);
                        builder.Services.AddScoped<IThing, Thing>();
                        var app = builder.Build();
                        app.UseInfrastructure();
                        app.Run();
                        """),
                    ("Types.cs", """
                        namespace Svc;

                        public interface IThing { }

                        public class Thing : IThing { }
                        """)))).FixAsync("Svc");

            await Assert.That(Flat(await after.TextAsync("Shared", "Infrastructure.cs"))).Contains("this WebApplication app");
            await Assert.That(Flat(await after.TextAsync("Svc", "Program.cs"))).Contains("app.UseInfrastructure();");
        }
        finally
        {
            ProgramToModule.SolutionWide.Value = false;
        }
    }

    private static FixtureProject[] ListedNameSolution(string registration) =>
    [
        Program("Other.API", """
            var builder = WebApplication.CreateBuilder(args);
            var app = builder.Build();
            app.Run();
            """),
        new("Svc", true, [],
            ("Program.cs", $$"""
                using Svc;

                var builder = WebApplication.CreateBuilder(args);
                builder.Services.AddScoped<IThing, Thing>();
                {{registration}}
                var app = builder.Build();
                app.Run();
                """),
            ("Types.cs", """
                namespace Svc;

                public interface IThing { }

                public class Thing : IThing { }

                public class OwnHandler { }
                """)),
    ];

    /// <summary>
    /// 2b, item 1: where the inventory says the statement added the service's own, a name of the
    /// application-wide list is read as any call; where it says it added nothing of the service's,
    /// or does not know, the statement stays.
    /// </summary>
    [Test]
    [Arguments(true, true)]
    [Arguments(false, false)]
    [Arguments(null, false)]
    public async Task TheInventorysFact_DecidesAListedName(bool? own, bool moves)
    {
        ProgramToModule.Facts.Value = node => node.ToString().Contains("AddExceptionHandler", StringComparison.Ordinal) ? own : null;
        try
        {
            var after = await (await FixtureSolution.CreateAsync(ListedNameSolution("""builder.Services.AddExceptionHandler<OwnHandler>();"""))).FixAsync("Svc");

            await Assert.That(Flat(await after.TextAsync("Svc", "Module.cs")).Contains("AddExceptionHandler<OwnHandler>", StringComparison.Ordinal)).IsEqualTo(moves);
            await Assert.That(Flat(await after.TextAsync("Svc", "Program.cs")).Contains("AddExceptionHandler<OwnHandler>", StringComparison.Ordinal)).IsEqualTo(!moves);
        }
        finally
        {
            ProgramToModule.Facts.Value = null;
        }
    }

    /// <summary>A name the facts do not decide stays whatever they say: MVC is one per application.</summary>
    [Test]
    public async Task ANameTheFactsDoNotDecide_Stays()
    {
        ProgramToModule.Facts.Value = node => node.ToString().Contains("AddControllers", StringComparison.Ordinal) ? true : null;
        try
        {
            var after = await (await FixtureSolution.CreateAsync(ListedNameSolution("""builder.Services.AddControllers().AddApplicationPart(typeof(Thing).Assembly);"""))).FixAsync("Svc");

            await Assert.That(Flat(await after.TextAsync("Svc", "Program.cs"))).Contains("AddControllers()");
            await Assert.That(ProgramConversion.NotDecidedByFacts.ContainsKey("AddControllers")).IsTrue();
        }
        finally
        {
            ProgramToModule.Facts.Value = null;
        }
    }
}
