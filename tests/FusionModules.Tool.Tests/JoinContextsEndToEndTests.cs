using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using static FusionModules.Tool.Tests.TestSupport;

namespace FusionModules.Tool.Tests;

/// <summary>
/// `dotnet modules join` without --keep-contexts as a user runs it: the services' EF Core contexts of one database become
/// one context of the host, the ones that cannot be proved to be one stay as they are with a line that says why, and the
/// model the host composes is the union of the models the services had. The tool runs as its own process; the contexts are
/// SQLite's, one file they all reach by its full path: no database is started.
/// </summary>
[Category("contexts")]
[ParallelLimiter<EndToEndLimit>]
public class JoinContextsEndToEndTests
{
    private static readonly string Checkout = Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(Fixture.RepositoryRoot).ToLowerInvariant())))[..8].ToLowerInvariant();

    [Test]
    public async Task Join_WithoutKeepContexts_MergesTheContextsOfOneDatabase_TheRestStay_TheHostsModelIsTheirUnion_ARerunChangesNothing()
    {
        using var fixture = ThreeServices();
        var work = WorkDirectory("join-contexts");
        await GitAsync(fixture.Root, "init", "-q");
        await CommitAsync(fixture.Root, "the services");
        var before = fixture["before.json"];
        var after = fixture["after.json"];

        var inventoryBefore = await RunToolAsync(fixture.Root, "inventory", "Fx.slnx", "--no-docker", "-q", "--work-dir", work, "-o", before);
        await Assert.That(inventoryBefore.ExitCode).IsEqualTo(0).Because(inventoryBefore.Error);
        var converted = await RunToolAsync(fixture.Root, "convert", "Fx.slnx", "--no-docker", "-q", "--work-dir", work);
        await Assert.That(converted.ExitCode).IsEqualTo(0).Because(converted.Output + converted.Error);
        await CommitAsync(fixture.Root, "converted");

        var (exitCode, output, error) = await RunToolAsync(fixture.Root, "join", "Fx.slnx", "--host", "Host", "--no-docker", "-q", "--work-dir", work);

        await Assert.That(exitCode).IsEqualTo(0).Because(output + error[..Math.Min(error.Length, 3000)]);

        // One context of the host for Alpha's and Beta's, registered with the modules that had them.
        await Assert.That(output).Contains("Host/ApplicationDbContext.cs: one context of the host for Alpha's AlphaContext, Beta's BetaContext");
        var host = await File.ReadAllTextAsync(fixture["Host/Program.cs"]);
        await Assert.That(host).Contains("AddDbContext<ApplicationDbContext>(").And.Contains(".UseModules(\"Alpha\", \"Beta\")").And.Contains("AddTransient<DbContext>(sp => sp.GetRequiredService<ApplicationDbContext>())");
        await Assert.That(await File.ReadAllTextAsync(fixture["Host/ApplicationDbContext.cs"])).Contains("ApplyModuleConfigurations(this)");
        await Assert.That(await File.ReadAllTextAsync(fixture["Host/Host.csproj"])).Contains("FusionModules.EntityFrameworkCore").And.Contains("Microsoft.EntityFrameworkCore.Sqlite");

        // The modules: their registration gone, their consumers asking for DbContext, Beta's class gone, Alpha's kept for its migration.
        await Assert.That(await File.ReadAllTextAsync(fixture["Alpha/Module.cs"])).DoesNotContain("AddDbContext<AlphaContext>");
        await Assert.That(await File.ReadAllTextAsync(fixture["Alpha/AlphaReader.cs"])).Contains("DbContext db").And.DoesNotContain("AlphaContext db");
        await Assert.That(File.Exists(fixture["Beta/BetaContext.cs"])).IsFalse();
        await Assert.That(File.Exists(fixture["Alpha/AlphaContext.cs"])).IsTrue();
        await Assert.That(output).Contains("Alpha/AlphaContext.cs: AlphaContext stays").And.Contains("migrations: AlphaContext has 1 file(s) in Alpha/Migrations");

        // Gamma shares the database and has a member of its own: it stays, and the line names the member and the file.
        await Assert.That(output).Contains("Gamma's GammaContext stays as it is").And.Contains("SaveChanges() (Gamma/GammaContext.cs:");
        await Assert.That(await File.ReadAllTextAsync(fixture["Gamma/Module.cs"])).Contains("AddDbContext<GammaContext>");

        // The host starts with the union of the two models, and Gamma's own context beside it.
        var inventoryAfter = await RunToolAsync(fixture.Root, "inventory", "Fx.slnx", "--no-docker", "-q", "--work-dir", work, "-o", after);
        await Assert.That(inventoryAfter.ExitCode).IsEqualTo(0).Because(inventoryAfter.Error);
        var models = await ModelsAsync(after);
        await Assert.That(models.Keys.Order(StringComparer.Ordinal)).IsEquivalentTo(["Gamma.GammaContext", "Host.ApplicationDbContext"]);
        await Assert.That(models["Host.ApplicationDbContext"]).Contains("Alpha.Item").And.Contains("Alpha.Tag").And.Contains("Beta.Order").And.Contains("Beta.Customer").And.DoesNotContain("Gamma.Thing");
        await CommitAsync(fixture.Root, "joined");

        // Again: nothing is merged again, and nothing is written.
        var again = await RunToolAsync(fixture.Root, "join", "Fx.slnx", "--host", "Host", "--no-docker", "-q", "--work-dir", work);
        await Assert.That(again.ExitCode).IsEqualTo(0).Because(again.Output + again.Error[..Math.Min(again.Error.Length, 3000)]);
        await Assert.That(await GitAsync(fixture.Root, "status", "--porcelain")).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task Join_WithKeepContexts_LeavesEveryContextWithItsModule()
    {
        using var fixture = ThreeServices();
        var work = WorkDirectory("join-contexts-keep");

        var (exitCode, output, error) = await RunToolAsync(fixture.Root, "join", "Fx.slnx", "--host", "Host", "--keep-contexts", "--no-docker", "-q", "--work-dir", work);

        await Assert.That(exitCode).IsEqualTo(0).Because(output + error[..Math.Min(error.Length, 3000)]);
        await Assert.That(File.Exists(fixture["Host/ApplicationDbContext.cs"])).IsFalse();
        await Assert.That(output).DoesNotContain("ApplicationDbContext");
        foreach (var service in new[] { "Alpha", "Beta", "Gamma" })
        {
            await Assert.That(await File.ReadAllTextAsync(fixture[$"{service}/Module.cs"])).Contains($"AddDbContext<{service}Context>");
            await Assert.That(File.Exists(fixture[$"{service}/{service}Context.cs"])).IsTrue();
        }
    }

    [Test]
    public async Task Join_DryRun_WithoutKeepContexts_OnAConvertedSolution_WritesNothing()
    {
        using var fixture = ThreeServices();
        var work = WorkDirectory("join-contexts-dry");
        var converted = await RunToolAsync(fixture.Root, "convert", "Fx.slnx", "--no-docker", "-q", "--work-dir", work);
        await Assert.That(converted.ExitCode).IsEqualTo(0).Because(converted.Output + converted.Error);
        var tree = Tree(fixture.Root);

        var (exitCode, output, error) = await RunToolAsync(fixture.Root, "join", "Fx.slnx", "--host", "Host", "--dry-run", "--no-docker", "-q", "--work-dir", work);

        await Assert.That(exitCode).IsEqualTo(0).Because(output + error[..Math.Min(error.Length, 3000)]);
        await Assert.That(output).Contains("Host/ApplicationDbContext.cs: one context of the host for Alpha's AlphaContext, Beta's BetaContext").And.Contains("(nothing written)");
        await Assert.That(Tree(fixture.Root)).IsEquivalentTo(tree);
    }

    [Test]
    public async Task Join_WithoutKeepContexts_AModuleOutsideTheGroupRegisteringDbContext_LeavesTheGroup_WithALineNamingIt()
    {
        using var fixture = ThreeServices(delta: true);
        var work = WorkDirectory("join-contexts-delta");
        var converted = await RunToolAsync(fixture.Root, "convert", "Fx.slnx", "--no-docker", "-q", "--work-dir", work);
        await Assert.That(converted.ExitCode).IsEqualTo(0).Because(converted.Output + converted.Error);

        var (exitCode, output, error) = await RunToolAsync(fixture.Root, "join", "Fx.slnx", "--host", "Host", "--no-docker", "-q", "--work-dir", work);

        // The host would have two DbContext registrations: the group stays, and the line says whose the other is.
        await Assert.That(exitCode).IsEqualTo(0).Because(output + error[..Math.Min(error.Length, 3000)]);
        await Assert.That(output).Contains("Alpha's AlphaContext stays as it is").And.Contains("Delta registers DbContext itself: the host's context would be a second one");
        await Assert.That(File.Exists(fixture["Host/ApplicationDbContext.cs"])).IsFalse();
        await Assert.That(await File.ReadAllTextAsync(fixture["Alpha/Module.cs"])).Contains("AddDbContext<AlphaContext>");
    }

    /// <summary>
    /// Alpha, Beta and Gamma, each a web program with a SQLite context of its own over one file they reach by its full path:
    /// two entities, their configuration in OnModelCreating, two DbSets, a consumer, FusionModules as the built assembly.
    /// Alpha has a migration, Gamma's context overrides SaveChanges. With <paramref name="delta"/>, a fourth service of
    /// another database that registers DbContext itself.
    /// </summary>
    [Test]
    public async Task Join_WithAVerifyCommand_WritesNothingWhenItFails_AndSaysWhatWasVerified()
    {
        using var fixture = ThreeServices();
        var work = WorkDirectory("join-verify");
        await GitAsync(fixture.Root, "init", "-q");
        await CommitAsync(fixture.Root, "the services");
        var converted = await RunToolAsync(fixture.Root, "convert", "Fx.slnx", "--no-docker", "-q", "--work-dir", work);
        await Assert.That(converted.ExitCode).IsEqualTo(0).Because(converted.Output + converted.Error);
        await Assert.That(converted.Output).Contains("What was verified:").And.Contains("✓ builds").And.Contains("? data and migrations — not verified");
        await CommitAsync(fixture.Root, "converted");

        // A command that fails: join's result is not written, and the report says why.
        var failing = await RunToolAsync(fixture.Root, "join", "Fx.slnx", "--host", "Host", "--no-docker", "-q", "--work-dir", work, "--verify-command", "exit 3");

        await Assert.That(failing.ExitCode).IsEqualTo(2).Because(failing.Output + failing.Error);
        await Assert.That(failing.Output).Contains("your command failed (exit 3): exit 3").And.Contains("✗ your command: exit 3: exit 3").And.Contains("✓ endpoints");
        await Assert.That(await GitAsync(fixture.Root, "status", "--porcelain")).IsEmpty();

        // One that passes, and that sees the host join made: it ran in a copy with the result. Then written.
        var command = OperatingSystem.IsWindows() ? @"if exist Host\Program.cs (exit 0) else (exit 5)" : "test -f Host/Program.cs";
        var passing = await RunToolAsync(fixture.Root, "join", "Fx.slnx", "--host", "Host", "--no-docker", "-q", "--work-dir", work, "--verify-command", command, "--report", fixture["join.json"]);

        await Assert.That(passing.ExitCode).IsEqualTo(0).Because(passing.Output + passing.Error);
        await Assert.That(passing.Output).Contains("Structural verification passed; your command passed.");
        await Assert.That(File.Exists(fixture["Host/Program.cs"])).IsTrue();
        using var report = JsonDocument.Parse(await File.ReadAllTextAsync(fixture["join.json"]));
        var verification = report.RootElement.GetProperty("verification");
        await Assert.That(verification.GetProperty("guarantee").GetString()).IsEqualTo("structural");
        await Assert.That(verification.GetProperty("command").GetProperty("exitCode").GetInt32()).IsEqualTo(0);
    }

    private static Fixture ThreeServices(bool delta = false)
    {
        var shared = Path.Combine(Path.GetTempPath(), "fusion-modules-tool-tests", $"shared-{Guid.NewGuid():N}.db").Replace('\\', '/');
        var other = Path.Combine(Path.GetTempPath(), "fusion-modules-tool-tests", $"other-{Guid.NewGuid():N}.db").Replace('\\', '/');
        var files = new List<(string, string)>
        {
            ("Fx.slnx", delta
                ? Fixture.Solution("Alpha/Alpha.csproj", "Beta/Beta.csproj", "Gamma/Gamma.csproj", "Delta/Delta.csproj")
                : Fixture.Solution("Alpha/Alpha.csproj", "Beta/Beta.csproj", "Gamma/Gamma.csproj")),
            (".gitignore", "bin/\nobj/\n"),
        };
        var services = new List<(string Name, string First, string Second, string FirstSet, string SecondSet, string Route, bool Own, bool Migration)>
        {
            (Name: "Alpha", First: "Item", Second: "Tag", FirstSet: "Items", SecondSet: "Tags", Route: "items", Own: false, Migration: true),
            (Name: "Beta", First: "Order", Second: "Customer", FirstSet: "Orders", SecondSet: "Customers", Route: "orders", Own: false, Migration: false),
            (Name: "Gamma", First: "Thing", Second: "Part", FirstSet: "Things", SecondSet: "Parts", Route: "things", Own: true, Migration: false),
        };
        if (delta)
        {
            services.Add((Name: "Delta", First: "Gadget", Second: "Bolt", FirstSet: "Gadgets", SecondSet: "Bolts", Route: "gadgets", Own: false, Migration: false));
        }

        foreach (var (name, first, second, firstSet, secondSet, route, own, migration) in services)
        {
            // Delta: a database of its own, and DbContext registered by the service itself.
            var database = name == "Delta" ? other : shared;
            var registersDbContext = name == "Delta" ? $"\nbuilder.Services.AddScoped<DbContext>(sp => sp.GetRequiredService<{name}Context>());" : string.Empty;
            files.Add(($"{name}/{name}.csproj", Fixture.Executable(body: """
                  <ItemGroup>
                    <PackageReference Include="Microsoft.EntityFrameworkCore.Sqlite" Version="10.0.14" />
                    <Reference Include="FusionModules" HintPath="../lib/FusionModules.dll" />
                  </ItemGroup>
                """)));
            files.Add(($"{name}/Entities.cs", $$"""
                namespace {{name}};

                public class {{first}}
                {
                    public int Id { get; set; }
                    public string Name { get; set; } = "";
                    public {{first}}Kind Kind { get; set; }
                }

                // Public with its entity: an entity MOD0001 leaves public (its configuration is a class of this assembly) shows it.
                public enum {{first}}Kind
                {
                    Basic,
                    Special,
                }

                public class {{second}}
                {
                    public int Id { get; set; }
                    public string Label { get; set; } = "";
                }

                """));
            var saveChanges = own
                ? "\n    public override int SaveChanges() => base.SaveChanges();\n"
                : string.Empty;
            files.Add(($"{name}/{name}Context.cs", $$"""
                using Microsoft.EntityFrameworkCore;

                namespace {{name}};

                public class {{name}}Context : DbContext
                {
                    public {{name}}Context(DbContextOptions<{{name}}Context> options) : base(options)
                    {
                    }

                    public DbSet<{{first}}> {{firstSet}} { get; set; } = null!;

                    public DbSet<{{second}}> {{secondSet}} { get; set; } = null!;
                {{saveChanges}}
                    protected override void OnModelCreating(ModelBuilder modelBuilder)
                    {
                        base.OnModelCreating(modelBuilder);

                        modelBuilder.Entity<{{first}}>(e =>
                        {
                            e.HasKey(x => x.Id);
                            e.Property(x => x.Name).HasMaxLength(50);
                        });

                        modelBuilder.Entity<{{second}}>().ToTable("{{secondSet.ToLowerInvariant()}}").HasKey(x => x.Id);
                    }
                }

                """));
            if (migration)
            {
                files.Add(($"{name}/Migrations/Init.cs", $$"""
                    using Microsoft.EntityFrameworkCore.Infrastructure;
                    using Microsoft.EntityFrameworkCore.Migrations;

                    namespace {{name}}.Migrations;

                    [DbContext(typeof({{name}}Context))]
                    [Migration("20240101000000_Init")]
                    public class Init : Migration
                    {
                        protected override void Up(MigrationBuilder migrationBuilder)
                        {
                        }

                        protected override void Down(MigrationBuilder migrationBuilder)
                        {
                        }
                    }

                    """));
            }

            files.Add(($"{name}/Program.cs", $$"""
                using {{name}};
                using Microsoft.EntityFrameworkCore;

                var builder = WebApplication.CreateBuilder(args);
                builder.Services.AddDbContext<{{name}}Context>(o => o.UseSqlite("Data Source={{database}}"));{{registersDbContext}}
                builder.Services.AddScoped<{{name}}Reader>();
                var app = builder.Build();
                app.MapGet("/{{route}}", ({{name}}Reader reader) => reader.Count());
                app.Run();

                """));
            files.Add(($"{name}/{name}Reader.cs", $$"""
                using {{name}};

                internal sealed class {{name}}Reader({{name}}Context db)
                {
                    public int Count() => db.{{firstSet}}.Count() + db.{{secondSet}}.Count();
                }

                """));
        }

        var fixture = new Fixture([.. files]);
        Directory.CreateDirectory(fixture["lib"]);
        File.Copy(LibraryAssembly("FusionModules"), fixture["lib/FusionModules.dll"]);
        File.Copy(LibraryAssembly("FusionModules.EntityFrameworkCore"), fixture["lib/FusionModules.EntityFrameworkCore.dll"]);
        return fixture;
    }

    /// <summary>A library of the repository as this build made it, in the tests' own configuration.</summary>
    private static string LibraryAssembly(string name)
    {
        var configuration = Path.GetFileName(Path.GetDirectoryName(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)))!;
        var path = Path.Combine(Fixture.RepositoryRoot, "src", name, "bin", configuration, "net10.0", $"{name}.dll");
        return File.Exists(path) ? path : throw new FileNotFoundException($"Build src/{name} first: the fixture references its assembly.", path);
    }

    /// <summary>Each context of the hosts of an inventory with the names of the entity types its model has.</summary>
    private static async Task<Dictionary<string, List<string>>> ModelsAsync(string inventory)
    {
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(inventory));
        return document.RootElement.GetProperty("hosts").EnumerateArray()
            .SelectMany(host => host.GetProperty("runtime").TryGetProperty("dbContexts", out var contexts) ? contexts.EnumerateArray() : [])
            .ToDictionary(context => context.GetProperty("type").GetString()!,
                context => context.GetProperty("model").GetProperty("entities").EnumerateArray().Select(entity => entity.GetProperty("name").GetString()!).ToList(),
                StringComparer.Ordinal);
    }

    private static List<string> Tree(string root) =>
    [
        .. Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(root, file).Replace('\\', '/'))
            .Where(file => !file.Contains("/bin/", StringComparison.Ordinal) && !file.Contains("/obj/", StringComparison.Ordinal) && !file.StartsWith(".git/", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .Select(file => file + " " + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(root, file))))),
    ];

}
