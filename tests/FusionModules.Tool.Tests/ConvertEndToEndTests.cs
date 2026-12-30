using System.Text.Json;
using static FusionModules.Tool.Tests.TestSupport;

namespace FusionModules.Tool.Tests;

/// <summary>
/// `dotnet modules convert --verify` as a user runs it, over a solution of two services that collide:
/// the files it writes, its markers, its exit code, its output and its report. The tool runs as its
/// own process — MSBuild's locator, the probe and the builds as they are outside the tests.
/// </summary>
[Category("contexts")]
[ParallelLimiter<EndToEndLimit>]
public class ConvertEndToEndTests
{
    /// <summary>
    /// Alpha and Beta, each a web program, each registering its own Shared.IGreeter (by a factory),
    /// its own Shared.IClock (a plain AddSingleton&lt;IClock, AlphaClock&gt;(), taken by an endpoint), its
    /// own set of Shared.IStep (two each, read as a sequence), its own cookie scheme under the one name "Cookies", and its own value of ConnectionStrings:Db.
    /// Each also calls Shared's AddHandlers(), which registers the calling assembly's IHandler types as
    /// Carter's AddCarter() does: a call of code both programs share, which stays in the program.
    /// FusionModules is referenced as the built assembly: no project of the repository is built by the
    /// fixture's builds.
    /// </summary>
    private static Fixture TwoServices()
    {
        var files = new List<(string, string)>
        {
            ("Fx.slnx", Fixture.Solution("Shared/Shared.csproj", "Alpha/Alpha.csproj", "Beta/Beta.csproj")),
            ("Shared/Shared.csproj", Fixture.Project(body: """
                  <ItemGroup>
                    <FrameworkReference Include="Microsoft.AspNetCore.App" />
                  </ItemGroup>
                """)),
            ("Shared/IGreeter.cs", "namespace Shared;\n\npublic interface IGreeter\n{\n    string Greet();\n}\n"),
            ("Shared/IClock.cs", "namespace Shared;\n\npublic interface IClock\n{\n    string Now();\n}\n"),
            ("Shared/IStep.cs", "namespace Shared;\n\npublic interface IStep\n{\n    string Name { get; }\n}\n"),
            ("Shared/Handlers.cs", """
                using System.Reflection;
                using System.Runtime.CompilerServices;
                using Microsoft.Extensions.DependencyInjection;

                namespace Shared;

                public interface IHandler
                {
                    string Name { get; }
                }

                public static class HandlerRegistration
                {
                    /// <summary>Every IHandler of the calling assembly: what it registers is the caller's, by no name of it.</summary>
                    [MethodImpl(MethodImplOptions.NoInlining)]
                    public static IServiceCollection AddHandlers(this IServiceCollection services)
                    {
                        foreach (var type in Assembly.GetCallingAssembly().GetTypes().Where(type => type is { IsClass: true, IsAbstract: false } && typeof(IHandler).IsAssignableFrom(type)))
                        {
                            services.AddSingleton(typeof(IHandler), type);
                        }

                        return services;
                    }
                }

                """),
        };
        foreach (var service in new[] { "Alpha", "Beta" })
        {
            var lower = service.ToLowerInvariant();
            files.Add(($"{service}/{service}.csproj", Fixture.Executable(body: """
                  <ItemGroup>
                    <ProjectReference Include="../Shared/Shared.csproj" />
                    <Reference Include="FusionModules" HintPath="../lib/FusionModules.dll" />
                  </ItemGroup>
                """)));
            files.Add(($"{service}/Program.cs", $$"""
                using Shared;

                var builder = WebApplication.CreateBuilder(args);
                builder.Services.AddSingleton<IGreeter>(_ => new {{service}}Greeter());
                builder.Services.AddSingleton<IClock, {{service}}Clock>();
                builder.Services.AddSingleton<IStep, {{service}}StepOne>();
                builder.Services.AddSingleton<IStep, {{service}}StepTwo>();
                builder.Services.AddHandlers();
                builder.Services.AddAuthentication().AddCookie(options => options.LoginPath = "/{{lower}}/login");
                var app = builder.Build();
                app.MapGet("/{{lower}}", (IGreeter greeter) => greeter.Greet());
                app.MapGet("/{{lower}}/time", (IClock clock) => clock.Now());
                app.Run();

                """));
            files.Add(($"{service}/{service}Greeter.cs", $$"""
                using Shared;

                internal sealed class {{service}}Greeter : IGreeter
                {
                    public string Greet() => "{{lower}}";
                }

                """));
            files.Add(($"{service}/{service}Clock.cs", $$"""
                using Shared;

                internal sealed class {{service}}Clock : IClock
                {
                    public string Now() => "{{lower}} 12:00";
                }

                """));
            files.Add(($"{service}/{service}Steps.cs", $$"""
                using Shared;

                internal sealed class {{service}}StepOne : IStep
                {
                    public string Name => "{{lower}} one";
                }

                internal sealed class {{service}}StepTwo : IStep
                {
                    public string Name => "{{lower}} two";
                }

                internal sealed class {{service}}Handler : IHandler
                {
                    public string Name => "{{lower}}";
                }

                """));
            files.Add(($"{service}/appsettings.json", $$"""{ "ConnectionStrings": { "Db": "Data Source={{lower}}.db" } }"""));
        }

        var fixture = new Fixture([.. files]);
        return fixture.WithLibraries();
    }

    /// <summary>One web service, its registration and its endpoint: nothing collides, nothing is left to do before join.</summary>
    private static Fixture OneService(string program)
    {
        var fixture = new Fixture(
            ("Fx.slnx", Fixture.Solution("Alpha/Alpha.csproj")),
            ("Alpha/Alpha.csproj", Fixture.Executable(body: """
                  <ItemGroup>
                    <Reference Include="FusionModules" HintPath="../lib/FusionModules.dll" />
                  </ItemGroup>
                """)),
            ("Alpha/Program.cs", program),
            ("Alpha/Clock.cs", "internal interface IClock\n{\n    string Now();\n}\n\ninternal sealed class Clock : IClock\n{\n    public string Now() => \"12:00\";\n}\n"));
        return fixture.WithLibraries();
    }

    private const string OneProgram = """
        var builder = WebApplication.CreateBuilder(args);
        builder.Services.AddSingleton<IClock, Clock>();
        var app = builder.Build();
        app.MapGet("/time", (IClock clock) => clock.Now());
        app.Run();

        """;

    /// <summary>
    /// Alpha and Beta, each calling Shared's AddSharedCookies() — the scheme "Cookies" registered by
    /// code both share — each with its own Site:Title, which Shared reads, and each mapping "/" with a
    /// handler of its own: what convert has no edit for, and is to settle before join.
    /// </summary>
    private static Fixture TwoServicesSharingCode()
    {
        var files = new List<(string, string)>
        {
            ("Fx.slnx", Fixture.Solution("Shared/Shared.csproj", "Alpha/Alpha.csproj", "Beta/Beta.csproj")),
            ("Shared/Shared.csproj", Fixture.Project(body: """
                  <ItemGroup>
                    <FrameworkReference Include="Microsoft.AspNetCore.App" />
                  </ItemGroup>
                """)),
            ("Shared/SharedSetup.cs", """
                using Microsoft.Extensions.Configuration;
                using Microsoft.Extensions.DependencyInjection;

                namespace Shared;

                public static class SharedSetup
                {
                    public static IServiceCollection AddSharedCookies(this IServiceCollection services)
                    {
                        services.AddAuthentication().AddCookie();
                        return services;
                    }

                    public static string Title(this IConfiguration configuration) => configuration["Site:Title"] ?? "";
                }

                """),
        };
        foreach (var service in new[] { "Alpha", "Beta" })
        {
            files.Add(($"{service}/{service}.csproj", Fixture.Executable(body: """
                  <ItemGroup>
                    <ProjectReference Include="../Shared/Shared.csproj" />
                    <Reference Include="FusionModules" HintPath="../lib/FusionModules.dll" />
                  </ItemGroup>
                """)));
            files.Add(($"{service}/Program.cs", $$"""
                using Shared;

                var builder = WebApplication.CreateBuilder(args);
                builder.Services.AddSharedCookies();
                var app = builder.Build();
                app.MapGet("/", (IConfiguration configuration) => "{{service}}: " + configuration.Title());
                app.Run();

                """));
            files.Add(($"{service}/appsettings.json", $$"""{ "Site": { "Title": "{{service}} shop" } }"""));
        }

        var fixture = new Fixture([.. files]);
        return fixture.WithLibraries();
    }

    [Test]
    public async Task Convert_ASchemeSharedCodeRegistersAlike_IsALine_ARouteBothServe_AMarker_And1()
    {
        using var fixture = TwoServicesSharingCode();
        var workDirectory = WorkDirectory("convert-shared");

        var (exitCode, output, error) = await RunToolAsync(fixture.Root, "convert", "Fx.slnx", "--details", "--keep-contexts", "--no-docker", "-q", "--work-dir", workDirectory);

        await Assert.That(output).Contains("Before join,").Because(output.Length > 0 ? output : error[..Math.Min(error.Length, 3000)]);
        await Assert.That(exitCode).IsEqualTo(1);

        // The scheme, registered by shared code each program calls alike: join calls it once in the
        // host — a line, no marker (progcoder, arcade). The setting, join's: a line, no marker.
        var shared = await File.ReadAllTextAsync(fixture["Shared/SharedSetup.cs"]);
        await Assert.That(output).Contains("auth-scheme: The authentication scheme 'Cookies' is registered by shared code that Alpha, Beta each call from their program alike");
        await Assert.That(output).Contains("differs in one host settings-key: 'Site:Title' (appsettings.json)");
        await Assert.That(shared).DoesNotContain("MODULE-JOIN(auth-scheme)").And.DoesNotContain("MODULE-JOIN(settings-key)");

        // The route: one comment, at the first module's class, naming the other's place too.
        await Assert.That(output).Contains("route-collision — The route / is served by Alpha, Beta");
        var alpha = await File.ReadAllTextAsync(fixture["Alpha/Module.cs"]);
        await Assert.That(alpha).Contains("MODULE-JOIN(route-collision)").And.Contains("At Beta/Module.cs:");
        await Assert.That(await File.ReadAllTextAsync(fixture["Beta/Module.cs"])).DoesNotContain("MODULE-JOIN(route-collision)");
    }

    /// <summary>
    /// Alpha and Beta, each naming its item endpoint "GetItem" by a literal and linking to it by
    /// CreatedAtRoute, its list endpoint "ListItems" by a constant of its own, and its search
    /// endpoint "FindItem" by an expression no syntax gives the value of.
    /// </summary>
    private static Fixture TwoServicesNamingEndpoints()
    {
        var files = new List<(string, string)>
        {
            ("Fx.slnx", Fixture.Solution("Alpha/Alpha.csproj", "Beta/Beta.csproj")),
        };
        foreach (var service in new[] { "Alpha", "Beta" })
        {
            var lower = service.ToLowerInvariant();
            files.Add(($"{service}/{service}.csproj", Fixture.Executable(body: """
                  <ItemGroup>
                    <Reference Include="FusionModules" HintPath="../lib/FusionModules.dll" />
                  </ItemGroup>
                """)));
            files.Add(($"{service}/Program.cs", $$"""
                var builder = WebApplication.CreateBuilder(args);
                var app = builder.Build();
                app.MapGet("/{{lower}}/items/{id}", (int id) => id).WithName("GetItem");
                app.MapPost("/{{lower}}/items", () => Results.CreatedAtRoute("GetItem", new { id = 1 }));
                app.MapGet("/{{lower}}/items", () => new[] { 1 }).WithName({{service}}Names.List);
                app.MapGet("/{{lower}}/find", () => 1).WithName("Find" + "Item");
                app.Run();

                """));
            files.Add(($"{service}/{service}Names.cs", $$"""
                internal static class {{service}}Names
                {
                    public const string List = "ListItems";
                }

                """));
        }

        var fixture = new Fixture([.. files]);
        return fixture.WithLibraries();
    }

    [Test]
    public async Task Convert_AnEndpointNameTwoModulesGive_IsRenamedWhereTheSyntaxGivesIt_ElseAMarker()
    {
        using var fixture = TwoServicesNamingEndpoints();
        var workDirectory = WorkDirectory("convert-names");

        var (exitCode, output, error) = await RunToolAsync(fixture.Root, "convert", "Fx.slnx", "--details", "--keep-contexts", "--no-docker", "-q", "--work-dir", workDirectory);

        await Assert.That(output).Contains("collides endpoint name GetItem").Because(output.Length > 0 ? output : error[..Math.Min(error.Length, 3000)]);

        // GetItem: named and linked to by literals of each module's own code — convert's edit, compiled and probed.
        await Assert.That(output).Contains("made endpoint-name: The endpoint name 'GetItem' is given by Alpha, Beta");
        foreach (var service in new[] { "Alpha", "Beta" })
        {
            var module = await File.ReadAllTextAsync(fixture[$"{service}/Module.cs"]);
            await Assert.That(module).Contains($".WithName(\"{service}GetItem\")").And.Contains($"Results.CreatedAtRoute(\"{service}GetItem\", new {{ id = 1 }})");
        }

        // ListItems: named by a constant — its value known, the argument becomes the module's literal.
        await Assert.That(output).Contains("made endpoint-name: The endpoint name 'ListItems' is given by Alpha, Beta");
        foreach (var service in new[] { "Alpha", "Beta" })
        {
            await Assert.That(await File.ReadAllTextAsync(fixture[$"{service}/Module.cs"])).Contains($".WithName(\"{service}ListItems\")");
        }

        // FindItem: named by an expression — no edit of convert's, a marker; converted, edits to make: 1.
        await Assert.That(output).Contains("endpoint-name — The endpoint name 'FindItem' is given by Alpha, Beta");
        await Assert.That(exitCode).IsEqualTo(1);
        await Assert.That(output).Contains("Every host composes what it did before");
    }

    [Test]
    public async Task Convert_ThatFailsInTheMiddle_Is2_SaysWhy_AndWritesItsReport()
    {
        // run-aspnetcore and ms-sample: a run ended -1 with one line of output and no --report.
        using var fixture = OneService("var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.Run();\n");
        var workDirectory = WorkDirectory("convert-fault");
        var report = Path.Combine(fixture.Root, "convert.json");

        var (exitCode, output, error) = await RunToolAsync(fixture.Root, (Joiner.FaultVariable, "convert"), "convert", "Fx.slnx", "--details", "--no-docker", "-q", "--work-dir", workDirectory, "--report", report);

        await Assert.That(exitCode).IsEqualTo(2).Because(output + error[..Math.Min(error.Length, 3000)]);
        await Assert.That(output).Contains("Not converted").And.Contains("internal: InvalidOperationException: a fault at 'convert'");
        await Assert.That(File.Exists(report)).IsTrue();
        await Assert.That(File.Exists(fixture["Alpha/Module.cs"])).IsFalse().Because("nothing written");
    }

    [Test]
    public async Task Convert_AServiceWithNothingToMove_Is0_AndWritesAnEmptyModuleWithItsHostingStartup_ThenNothing()
    {
        // MultiShop's D1, progcoder's 14: a program with nothing of its own to move — convert made no
        // module, join did not take the service, and the class written by hand lacked HostingStartup.
        // Wolverine copies every startup filter under a key, the module's own with them: one more registration of the framework's was
        // "composes something else" and nothing was written (booking-modular-monolith, 0.24's check).
        using var fixture = OneService("""
            var builder = WebApplication.CreateBuilder(args);
            foreach (var filter in builder.Services.Where(service => service.ServiceType == typeof(Microsoft.AspNetCore.Hosting.IStartupFilter) && !service.IsKeyedService).ToList())
            {
                builder.Services.AddKeyedSingleton<Microsoft.AspNetCore.Hosting.IStartupFilter>("copy", (_, _) => (Microsoft.AspNetCore.Hosting.IStartupFilter)filter.ImplementationInstance!);
            }

            var app = builder.Build();
            app.Run();

            """);
        var workDirectory = WorkDirectory("convert-empty");

        var (exitCode, output, error) = await RunToolAsync(fixture.Root, "convert", "Fx.slnx", "--details", "--keep-contexts", "--no-docker", "-q", "--work-dir", workDirectory);

        await Assert.That(output).Contains("Alpha: converted — nothing of the program's is the service's own to move, with the solution in view: an empty module made, for join to take").Because(output.Length > 0 ? "" : error[..Math.Min(error.Length, 3000)]);
        await Assert.That(exitCode).IsEqualTo(0);
        var module = await File.ReadAllTextAsync(fixture["Alpha/Module.cs"]);
        await Assert.That(module).Contains("[assembly: HostingStartup(typeof(Alpha.Module))]").And.Contains("internal sealed class Module : ModuleBase");
        await Assert.That(output).Contains("Every host composes what it did before");

        // Again: a module now, nothing to make.
        var again = await RunToolAsync(fixture.Root, "convert", "Fx.slnx", "--details", "--keep-contexts", "--no-docker", "-q", "--work-dir", workDirectory);
        await Assert.That(again.ExitCode).IsEqualTo(0).Because(again.Output);
        await Assert.That(again.Output).Contains("(nothing written)");
        await Assert.That(await File.ReadAllTextAsync(fixture["Alpha/Module.cs"])).IsEqualTo(module);
    }

    /// <summary>
    /// booking-modular-monolith: UseFlights maps and seeds, UseIdentity adds middleware and seeds, by one method of the building blocks. The first
    /// run took the mapping, the second moved the seeding, wrote the shared method for an IHost, and failed: Identity, unchanged, called what was.
    /// The one program of the solution: its libraries are its own (VerticalSliceArchitecture's stayed "shared with another program").
    /// The seeding fails, as theirs without a database: the program maps after convert what it did not reach before, and that is no difference.
    /// </summary>
    [Test]
    public async Task Convert_MovesInOneRun_WhatAMappingTakenOutMadeStartupWork_AndTheOtherCallersOfItsMethodStillFindIt()
    {
        static string Library(params string[] references) => Fixture.Project(body: $"""
              <ItemGroup>
                <FrameworkReference Include="Microsoft.AspNetCore.App" />
                {string.Concat(references.Select(reference => $"<ProjectReference Include=\"../{reference}/{reference}.csproj\" />"))}
              </ItemGroup>
            """);
        const string Usings = "using Microsoft.AspNetCore.Builder;\nusing Microsoft.Extensions.DependencyInjection;\n";
        using var fixture = new Fixture(
            ("Fx.slnx", Fixture.Solution("Alpha/Alpha.csproj", "Flights/Flights.csproj", "Identity/Identity.csproj", "Blocks/Blocks.csproj")),
            ("Alpha/Alpha.csproj", Fixture.Executable(body: """
                  <ItemGroup>
                    <Reference Include="FusionModules" HintPath="../lib/FusionModules.dll" />
                    <ProjectReference Include="../Flights/Flights.csproj" />
                    <ProjectReference Include="../Identity/Identity.csproj" />
                  </ItemGroup>
                """)),
            ("Alpha/Program.cs", "using Flights;\nusing Identity;\n\nvar builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddSignalR();\nvar app = builder.Build();\napp.UseFlights();\napp.UseIdentity();\napp.Run();\n"),
            ("Blocks/Blocks.csproj", Library()),
            ("Blocks/Seeding.cs", Usings + "namespace Blocks;\n\npublic static class Seeding\n{\n    public static IApplicationBuilder UseSeeding<T>(this IApplicationBuilder app)\n    {\n        using var scope = app.ApplicationServices.CreateScope();\n        scope.ServiceProvider.GetRequiredService<System.Version>();\n        return app;\n    }\n}\n"),
            ("Flights/Flights.csproj", Library("Blocks")),
            ("Flights/Use.cs", Usings + "using Blocks;\n\nnamespace Flights;\n\npublic static class Use\n{\n    public static WebApplication UseFlights(this WebApplication app)\n    {\n        app.UseSeeding<string>();\n        app.MapHub<Board>(\"/flights\");\n\n        return app;\n    }\n}\n\npublic class Board : Microsoft.AspNetCore.SignalR.Hub;\n"),
            ("Identity/Identity.csproj", Library("Blocks")),
            ("Identity/Use.cs", Usings + "using Blocks;\n\nnamespace Identity;\n\npublic static class Use\n{\n    public static WebApplication UseIdentity(this WebApplication app)\n    {\n        app.UseForwardedHeaders();\n        app.UseSeeding<int>();\n\n        return app;\n    }\n}\n")).WithLibraries();

        var (exitCode, output, error) = await RunToolAsync(fixture.Root, "convert", "Fx.slnx", "--details", "--keep-contexts", "--no-docker", "-q", "--work-dir", WorkDirectory("convert-one-run"));

        await Assert.That(exitCode).IsEqualTo(0).Because(output + error[..Math.Min(error.Length, 3000)]);
        await Assert.That(await File.ReadAllTextAsync(fixture["Blocks/Seeding.cs"])).Contains("UseSeeding<T>(this IHost app)").Because(output);
        await Assert.That(await File.ReadAllTextAsync(fixture["Alpha/Program.cs"])).DoesNotContain("UseFlights").And.Contains("app.UseIdentity();");
        await Assert.That(await File.ReadAllTextAsync(fixture["Alpha/Module.cs"])).Contains("app.UseFlights();").And.Contains("MapHub<Board>(\"/flights\")");
    }

    /// <summary>
    /// CleanAspire and dev-store: a service's own method registers what a framework's call before it registers with TryAdd, in a way the source
    /// does not show. Moved before that call, it changed what the service composes, and nothing of the solution was converted.
    /// </summary>
    [Test]
    public async Task Convert_AMethodThatComesBeforeWhatItFollowed_StaysInItsProgram_AndTheRestMoves()
    {
        using var fixture = OneService("""
            using Microsoft.AspNetCore.Mvc.DataAnnotations;

            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddControllersWithViews();
            builder.Services.AddWords();
            builder.Services.AddSingleton<IClock, Clock>();
            var app = builder.Build();
            app.MapGet("/time", (IClock clock) => clock.Now());
            app.Run();

            internal static class Words
            {
                public static void AddWords(this IServiceCollection services)
                {
                    var descriptor = new ServiceDescriptor(typeof(IValidationAttributeAdapterProvider), typeof(OwnWords), ServiceLifetime.Singleton);
                    services.Add(descriptor);
                }
            }

            internal sealed class OwnWords : ValidationAttributeAdapterProvider, IValidationAttributeAdapterProvider;

            """);

        var (exitCode, output, error) = await RunToolAsync(fixture.Root, "convert", "Fx.slnx", "--details", "--keep-contexts", "--no-docker", "-q", "--work-dir", WorkDirectory("convert-kept-back"));

        await Assert.That(exitCode).IsEqualTo(0).Because(output + error[..Math.Min(error.Length, 3000)]);
        await Assert.That(output).Contains("Alpha: what registers Microsoft.AspNetCore.Mvc.DataAnnotations.IValidationAttributeAdapterProvider stays in its program");
        await Assert.That(await File.ReadAllTextAsync(fixture["Alpha/Program.cs"])).Contains("builder.Services.AddWords();").And.DoesNotContain("AddSingleton<IClock, Clock>");
        await Assert.That(await File.ReadAllTextAsync(fixture["Alpha/Module.cs"])).Contains("AddSingleton<IClock, Clock>").And.Contains("/time");
    }

    [Test]
    public async Task Convert_AServiceTheToolsCompilationCannotCompile_ButItsBuildCan_IsProvedByTheBuild_Not2()
    {
        // eShop's WebApp (round 4, 1.4): its pages, generated by the build, name the components of a Razor
        // class library the tool compiles without Razor's generator — "does not compile once converted",
        // exit 2, with no Do, for an empty module; the real build passes. Here a file only the real build
        // compiles (a target outside design-time builds) stands for what only the build generates.
        using var fixture = OneService("var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\napp.MapGet(\"/\", () => Hidden.Value);\napp.Run();\n");
        await File.WriteAllTextAsync(fixture["Alpha/Hidden.cs"], "internal static class Hidden\n{\n    public const string Value = \"hidden\";\n}\n");
        var project = await File.ReadAllTextAsync(fixture["Alpha/Alpha.csproj"]);
        await File.WriteAllTextAsync(fixture["Alpha/Alpha.csproj"], project.Replace("</Project>", """
              <ItemGroup>
                <Compile Remove="Hidden.cs" />
              </ItemGroup>
              <Target Name="AddHidden" BeforeTargets="CoreCompile" Condition="'$(DesignTimeBuild)' != 'true'">
                <ItemGroup>
                  <Compile Include="Hidden.cs" />
                </ItemGroup>
              </Target>
            </Project>
            """, StringComparison.Ordinal));
        var workDirectory = WorkDirectory("convert-hidden");

        var (exitCode, output, error) = await RunToolAsync(fixture.Root, "convert", "Fx.slnx", "--details", "--keep-contexts", "--no-docker", "-q", "--work-dir", workDirectory);

        await Assert.That(output).DoesNotContain("does not compile once converted").Because(output.Length > 0 ? output : error[..Math.Min(error.Length, 3000)]);
        await Assert.That(exitCode).IsEqualTo(0).Because(output);
        await Assert.That(File.Exists(fixture["Alpha/Module.cs"])).IsTrue();
    }

    [Test]
    public async Task Convert_AProjectItDoesNotTake_ThatDoesNotStart_IsALine_NotAFailure()
    {
        // ms-sample (round 4, 1.5): a net6.0 gateway without FusionModules, "not taken", did not start under
        // the probe — and stopped convert with exit 2, asking for a fix in a project join never touches.
        using var fixture = OneService(OneProgram);
        Directory.CreateDirectory(fixture["Gate"]);
        await File.WriteAllTextAsync(fixture["Gate/Gate.csproj"], Fixture.Executable());
        await File.WriteAllTextAsync(fixture["Gate/Program.cs"], "var builder = WebApplication.CreateBuilder(args);\nbuilder.Configuration.AddJsonFile(\"gateway/ocelot.json\", optional: false);\nvar app = builder.Build();\napp.Run();\n");
        await File.WriteAllTextAsync(fixture["Fx.slnx"], Fixture.Solution("Alpha/Alpha.csproj", "Gate/Gate.csproj"));
        var workDirectory = WorkDirectory("convert-gate");

        var (exitCode, output, error) = await RunToolAsync(fixture.Root, "convert", "Fx.slnx", "--details", "--keep-contexts", "--no-docker", "-q", "--work-dir", workDirectory);

        await Assert.That(exitCode).IsEqualTo(0).Because(output.Length > 0 ? output : error[..Math.Min(error.Length, 3000)]);
        await Assert.That(output).Contains("Alpha: converted").And.Contains("Every host composes what it did before").And.DoesNotContain("Before join");
        await Assert.That(output).Contains("Gate does not start under the probe").And.Contains("not taken by convert (it does not reference FusionModules), so not a failure");
        await Assert.That(File.Exists(fixture["Alpha/Module.cs"])).IsTrue();
    }

    [Test]
    public async Task Convert_AServiceThatDoesNotBuild_Is2_AndWritesNothing()
    {
        // The program does not compile as it is: no conversion of it is proved, so none is written.
        using var fixture = OneService(OneProgram.Replace("clock.Now()", "clock.Later()", StringComparison.Ordinal));
        var workDirectory = WorkDirectory("convert-broken");
        var files = Sources(fixture.Root);

        var (exitCode, output, error) = await RunToolAsync(fixture.Root, "convert", "Fx.slnx", "--details", "--keep-contexts", "--no-docker", "-q", "--work-dir", workDirectory);

        await Assert.That(output).Contains("Not converted").Because(output.Length > 0 ? "" : error[..Math.Min(error.Length, 3000)]);
        await Assert.That(exitCode).IsEqualTo(2);
        await Assert.That(output).Contains("Alpha does not build as the tree is now — before this run of convert");
        await Assert.That(Sources(fixture.Root)).IsEqualTo(files);
        await Assert.That(File.Exists(fixture["Alpha/Module.cs"])).IsFalse();
    }

    [Test]
    public async Task Convert_TwoServicesThatCollide_WritesModulesMarkersAndAReport()
    {
        using var fixture = TwoServices();
        var workDirectory = WorkDirectory("convert");
        var reportPath = fixture["report.json"];

        var (exitCode, output, error) = await RunToolAsync(fixture.Root, "convert", "Fx.slnx", "--details", "--verify", "--keep-contexts", "--no-docker", "-q", "--work-dir", workDirectory, "--report", reportPath);

        // Each program a module of its own project; the registration and the mapping moved.
        await Assert.That(output).Contains("Alpha: converted").And.Contains("Beta: converted").Because(output.Length > 0 ? "" : error[..Math.Min(error.Length, 3000)]);
        foreach (var service in new[] { "Alpha", "Beta" })
        {
            await Assert.That(File.Exists(fixture[$"{service}/Module.cs"])).IsTrue();
            await Assert.That(await File.ReadAllTextAsync(fixture[$"{service}/Module.cs"])).Contains("ModuleBase").And.Contains("AddSingleton<IGreeter>");
            await Assert.That(await File.ReadAllTextAsync(fixture[$"{service}/Program.cs"])).DoesNotContain("AddSingleton<IGreeter>");
        }

        // What the inventory says collides, each with its places.
        await Assert.That(output).Contains("collides service Shared.IGreeter");
        await Assert.That(output).Contains("collides service Shared.IClock");
        await Assert.That(output).Contains("collides authentication scheme Cookies");
        await Assert.That(output).Contains("collides configuration key ConnectionStrings:Db (appsettings.json)");

        // The key two modules value otherwise: join's to take into the host — a line of the report, no marker.
        await Assert.That(output).Contains("differs in one host settings-key: 'ConnectionStrings:Db' (appsettings.json)")
            .And.DoesNotContain("MODULE-JOIN(settings-key)");

        // The scheme two modules register under one name is convert's to rename, built and kept.
        await Assert.That(output).Contains("made auth-scheme: The authentication scheme 'Cookies' is registered by Alpha, Beta");
        await Assert.That(await File.ReadAllTextAsync(fixture["Alpha/Program.cs"])).Contains("AddCookie(\"AlphaCookies\", options =>").And.DoesNotContain("MODULE-JOIN");
        await Assert.That(await File.ReadAllTextAsync(fixture["Beta/Program.cs"])).Contains("AddCookie(\"BetaCookies\", options =>");

        // IClock, registered plainly and taken by an endpoint of the module's own: keyed by convert,
        // built, and the same to --verify but for the key.
        await Assert.That(output).Contains("made service-collision: Shared.IClock");
        var alpha = await File.ReadAllTextAsync(fixture["Alpha/Module.cs"]);
        await Assert.That(alpha).Contains("AddKeyedSingleton<IClock, AlphaClock>(\"Alpha\");");
        await Assert.That(alpha).Contains("([Microsoft.Extensions.DependencyInjection.FromKeyedServices(\"Alpha\")] IClock clock) => clock.Now()");
        await Assert.That(await File.ReadAllTextAsync(fixture["Beta/Module.cs"])).Contains("AddKeyedSingleton<IClock, BetaClock>(\"Beta\");");

        // IGreeter, registered by a factory: no edit convert can make of the registration — a marker
        // that names it without one, and gives the consumers' edit.
        using var report = JsonDocument.Parse(await File.ReadAllTextAsync(reportPath));
        var markers = report.RootElement.GetProperty("markers").EnumerateArray().Select(marker => $"{marker.GetProperty("file").GetString()} {marker.GetProperty("kind").GetString()}").ToList();
        await Assert.That(markers).IsEquivalentTo(["Alpha/Module.cs service-collision", "Alpha/Module.cs service-collision"]);
        await Assert.That(alpha).Contains("now: builder.Services.AddSingleton<IGreeter>(_ => new AlphaGreeter());").And.DoesNotContain("AddKeyedSingleton<IGreeter>");
        await Assert.That(alpha).Contains("Make it: endpoints.MapGet(\"/alpha\", ([Microsoft.Extensions.DependencyInjection.FromKeyedServices(\"Alpha\")] IGreeter greeter) => greeter.Greet());");

        // IStep, a set each module registers two of: FusionModules' check stops the start on it, and
        // whether the host reads one sequence or each module its own is the owner's — a marker in
        // the module classes, in words, with no edit.
        await Assert.That(output).Contains("collides service Shared.IStep");
        await Assert.That(alpha).Contains("MODULE-JOIN(service-collision): Shared.IStep: each module registers its own, and one host resolves one.")
            .And.Contains("FusionModules:AllowedServiceCollisions").And.DoesNotContain("AddKeyedSingleton<IStep");
        // Markers left: converted, and edits to make before join — 1.
        await Assert.That(exitCode).IsEqualTo(1);
        await Assert.That(output).Contains("Before join, 2 edit(s)").And.Contains("- Alpha/Module.cs:");

        // IHandler, registered by AddHandlers(), which stays in each program: the programs' — no
        // marker, no recipe; a line that names the statement where convert left it.
        foreach (var service in new[] { "Alpha", "Beta" })
        {
            await Assert.That(await File.ReadAllTextAsync(fixture[$"{service}/Program.cs"])).Contains("builder.Services.AddHandlers();");
            await Assert.That(await File.ReadAllTextAsync(fixture[$"{service}/Module.cs"])).DoesNotContain("AddHandlers").And.DoesNotContain("Shared.IHandler");
        }

        var handlerLine = Line(output, "collides service Shared.IHandler ");
        var alphaHandlers = Array.FindIndex(await File.ReadAllLinesAsync(fixture["Alpha/Program.cs"]), line => line.Contains("AddHandlers()", StringComparison.Ordinal)) + 1;
        await Assert.That(handlerLine).Contains("(programs: to reconcile").And.Contains($"Alpha (Alpha/Program.cs:{alphaHandlers})").And.DoesNotContain("AllowedServiceCollisions");
        await Assert.That(Line(output, "collides service Shared.IStep ")).Contains("(modules: fails startup in one host)");

        // Proved before written: compiled in the tool's process, and every host composes what it did.
        await Assert.That(output).Contains("The changed projects compile.");
        await Assert.That(output).Contains("Every host composes what it did before");
        await Assert.That(report.RootElement.GetProperty("built").GetBoolean()).IsTrue();
        await Assert.That(report.RootElement.GetProperty("same").GetBoolean()).IsTrue();

        // Where the time went: in the report, and on standard error.
        var phases = report.RootElement.GetProperty("phases").EnumerateArray().Select(phase => phase.GetProperty("name").GetString()!).ToList();
        await Assert.That(phases).Contains("inventory before").And.Contains("load the solution").And.Contains("services").And.Contains("write")
            .And.Contains("compile").And.Contains("markers").And.Contains("inventory after").And.Contains("compare").And.Contains("inventory before: build");
        await Assert.That(error).Contains("convert phases: inventory before ");

        // Run again over its own result: nothing to write, the same exit code, the same markers, the
        // same lines — what the first run said of modules and programs is what the code it wrote says.
        var files = Sources(fixture.Root);
        var (againCode, againOutput, _) = await RunToolAsync(fixture.Root, "convert", "Fx.slnx", "--details", "--verify", "--keep-contexts", "--no-docker", "-q", "--work-dir", workDirectory, "--report", fixture["report-again.json"]);
        await Assert.That(againOutput).Contains("(nothing written)");
        await Assert.That(againCode).IsEqualTo(exitCode);
        await Assert.That(Sources(fixture.Root)).IsEqualTo(files);
        using var again = JsonDocument.Parse(await File.ReadAllTextAsync(fixture["report-again.json"]));
        await Assert.That(again.RootElement.GetProperty("markers").ToString()).IsEqualTo(report.RootElement.GetProperty("markers").ToString());
        await Assert.That(again.RootElement.GetProperty("behaviour").ToString()).IsEqualTo(report.RootElement.GetProperty("behaviour").ToString());
        await Assert.That(Line(againOutput, "collides service Shared.IHandler ")).IsEqualTo(handlerLine);
        await Assert.That(Line(againOutput, "collides service Shared.IStep ")).Contains("(modules: fails startup in one host)");
        await Assert.That(againOutput).Contains("Every host composes what it did before");

        // The host whose code only its markers changed — the run before probed it as it wrote it —
        // taken from the cache, not probed again; the other, unchanged, as the inventory before saw it.
        var againPhases = again.RootElement.GetProperty("phases").EnumerateArray().Select(phase => phase.GetProperty("name").GetString()).ToList();
        await Assert.That(againPhases.Any(name => name!.StartsWith("inventory after: probes from the cache: ", StringComparison.Ordinal))).IsTrue().Because(string.Join(", ", againPhases));

        // A marker whose reason is gone, taken out: that run wrote something, and says so.
        var beta = fixture["Beta/Program.cs"];
        await File.WriteAllTextAsync(beta, "// MODULE-JOIN(service-collision): Shared.IGone: a reason that is gone.\n// Then delete this comment.\n" + await File.ReadAllTextAsync(beta));
        var (_, staleOutput, _) = await RunToolAsync(fixture.Root, "convert", "Fx.slnx", "--details", "--keep-contexts", "--no-docker", "-q", "--work-dir", workDirectory);
        await Assert.That(staleOutput).DoesNotContain("(nothing written)");
        await Assert.That(Sources(fixture.Root)).IsEqualTo(files);
    }

    /// <summary>The line of the output that starts so.</summary>
    private static string Line(string output, string start) =>
        output.Split('\n').Select(line => line.TrimEnd('\r')).FirstOrDefault(line => line.StartsWith(start, StringComparison.Ordinal)) ?? $"(no line starting \"{start}\")";

    /// <summary>The solution's sources and settings as they are on disk: path and text.</summary>
    private static string Sources(string root) => string.Concat(
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(file => Path.GetExtension(file) is ".cs" or ".csproj" or ".slnx" or ".json" && !Path.GetFileName(file).StartsWith("report", StringComparison.Ordinal))
            .Where(file => !Path.GetRelativePath(root, file).Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]).Any(part => part is "bin" or "obj"))
            .Order(StringComparer.Ordinal)
            .Select(file => $"--- {Path.GetRelativePath(root, file)}\n{File.ReadAllText(file)}\n"));
}
