using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FusionModules.Tool.Tests;

/// <summary>
/// `dotnet modules convert` without --keep-contexts as a user runs it, over two services that each own an EF Core
/// context: MOD0016 takes each context apart — the configuration of each entity a class of its own, each DbSet an
/// extension member of DbContext —, with the whole solution in view, and the model the host composes does not change.
/// The tool runs as its own process, the contexts are SQLite's: no database is started.
/// </summary>
[NotInParallel("end-to-end")]
public class ConvertContextsEndToEndTests
{
    private static readonly string Checkout = Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(Fixture.RepositoryRoot).ToLowerInvariant())))[..8].ToLowerInvariant();

    [Test]
    public async Task Convert_WithoutKeepContexts_TakesEachContextApart_TheModelTheHostComposesIsTheSame_ARerunChangesNothing()
    {
        using var fixture = TwoServicesWithContexts(partTheFixLeaves: false);
        var work = Path.Combine(Path.GetTempPath(), "fusion-modules-tool-tests", $"work-convert-contexts-{Checkout}");
        var before = fixture["before.json"];
        var after = fixture["after.json"];

        var inventoryBefore = await RunToolAsync(fixture.Root, "inventory", "Fx.slnx", "--no-docker", "-q", "--work-dir", work, "-o", before);
        await Assert.That(inventoryBefore.ExitCode).IsEqualTo(0).Because(inventoryBefore.Error);

        var (exitCode, output, error) = await RunToolAsync(fixture.Root, "convert", "Fx.slnx", "--no-docker", "-q", "--work-dir", work);

        await Assert.That(exitCode).IsEqualTo(0).Because(output.Length > 0 ? output : error);
        foreach (var service in new[] { "Alpha", "Beta" })
        {
            await Assert.That(output).Contains($"MOD0016 {service}: '{service}Context': the configuration of 2 entity type(s) can move into IEntityTypeConfiguration<T> classes and 2 DbSet propert(ies) can become extension members of DbContext");
            await Assert.That(output).Contains($"MOD0016 edited {service}/{service}Context.cs").And.Contains($"MOD0016 edited {service}/{service}ContextExtensions.cs");

            var context = await File.ReadAllTextAsync(fixture[$"{service}/{service}Context.cs"]);
            await Assert.That(context).DoesNotContain("modelBuilder.Entity<").And.DoesNotContain("DbSet<");
            await Assert.That(context).Contains("ApplyConfiguration(new ");
            await Assert.That(await File.ReadAllTextAsync(fixture[$"{service}/{service}ContextExtensions.cs"])).Contains("extension(DbContext context)");
        }

        await Assert.That(File.Exists(fixture["Alpha/ItemConfiguration.cs"])).IsTrue();
        await Assert.That(File.Exists(fixture["Alpha/TagConfiguration.cs"])).IsTrue();
        await Assert.That(File.Exists(fixture["Beta/OrderConfiguration.cs"])).IsTrue();
        await Assert.That(File.Exists(fixture["Beta/CustomerConfiguration.cs"])).IsTrue();

        // The solution builds, the hosts start, and the models are what they were: every entity, line by line. The table of a
        // DbSet named for it (Items) is written into the class, where the property no longer says it.
        var inventoryAfter = await RunToolAsync(fixture.Root, "inventory", "Fx.slnx", "--no-docker", "-q", "--work-dir", work, "-o", after);
        await Assert.That(inventoryAfter.ExitCode).IsEqualTo(0).Because(inventoryAfter.Error);
        await Assert.That(await ModelsAsync(before)).IsEquivalentTo(await ModelsAsync(after));
        await Assert.That((await ModelsAsync(after)).Count).IsEqualTo(2);
        await Assert.That(await StatusesAsync(after)).IsEquivalentTo(["started", "started"]);
        await Assert.That(await File.ReadAllTextAsync(fixture["Alpha/ItemConfiguration.cs"])).Contains("ToTable(\"Items\")");

        // Run again: what is taken apart is not found again.
        var written = Tree(fixture.Root);
        var again = await RunToolAsync(fixture.Root, "convert", "Fx.slnx", "--no-docker", "-q", "--work-dir", work);
        await Assert.That(again.ExitCode).IsEqualTo(0).Because(again.Output.Length > 0 ? again.Output : again.Error);
        await Assert.That(again.Output).DoesNotContain("MOD0016 edited");
        await Assert.That(Tree(fixture.Root)).IsEquivalentTo(written);
    }

    [Test]
    public async Task Convert_DryRun_WithoutKeepContexts_SaysWhatItWouldTakeApart_WritesNothing()
    {
        using var fixture = TwoServicesWithContexts(partTheFixLeaves: false);
        var work = Path.Combine(Path.GetTempPath(), "fusion-modules-tool-tests", $"work-convert-contexts-dry-{Checkout}");
        var tree = Tree(fixture.Root);

        var (exitCode, output, error) = await RunToolAsync(fixture.Root, "convert", "Fx.slnx", "--dry-run", "--no-docker", "-q", "--work-dir", work);

        await Assert.That(exitCode).IsEqualTo(0).Because(output.Length > 0 ? output : error);
        await Assert.That(output).Contains("MOD0016 edited Alpha/ItemConfiguration.cs").And.Contains("(nothing written)");
        await Assert.That(Tree(fixture.Root)).IsEquivalentTo(tree);
    }

    [Test]
    public async Task Convert_WithoutKeepContexts_APartTheFixLeaves_StaysInTheContext_WithItsReason_TheRestMoves()
    {
        // The configuration of Item reads the context's field (_tenantId): it cannot become a class of its own, and the
        // DbSet of an entity configured so stays a property. Tag has nothing of the kind.
        using var fixture = TwoServicesWithContexts(partTheFixLeaves: true);
        var work = Path.Combine(Path.GetTempPath(), "fusion-modules-tool-tests", $"work-convert-contexts-part-{Checkout}");

        var (exitCode, output, error) = await RunToolAsync(fixture.Root, "convert", "Fx.slnx", "--no-docker", "-q", "--work-dir", work);

        await Assert.That(exitCode).IsEqualTo(0).Because(output.Length > 0 ? output : error);
        await Assert.That(output).Contains("MOD0016 Alpha: 'AlphaContext': the configuration of 1 entity type(s) can move into IEntityTypeConfiguration<T> classes and 1 DbSet propert(ies) can become extension members of DbContext; left in place: Item uses the context's '_tenantId', property Items has configuration that stays in OnModelCreating and no class");
        await Assert.That(output).Contains("Every host composes what it did before");

        var context = await File.ReadAllTextAsync(fixture["Alpha/AlphaContext.cs"]);
        await Assert.That(context).Contains("modelBuilder.Entity<Item>(").And.Contains("HasQueryFilter(x => x.TenantId == _tenantId)").And.Contains("DbSet<Item> Items");
        await Assert.That(context).DoesNotContain("modelBuilder.Entity<Tag>(").And.DoesNotContain("DbSet<Tag>").And.Contains("ApplyConfiguration(new TagConfiguration())");
        await Assert.That(File.Exists(fixture["Alpha/TagConfiguration.cs"])).IsTrue();
        await Assert.That(File.Exists(fixture["Alpha/ItemConfiguration.cs"])).IsFalse();
    }

    [Test]
    public async Task Convert_WithoutKeepContexts_AContextInALibraryAServiceReferences_IsTakenApart_OneNoServiceReferences_IsSaid()
    {
        using var fixture = TwoServicesWithContexts(partTheFixLeaves: false, inLibraries: true);
        var work = Path.Combine(Path.GetTempPath(), "fusion-modules-tool-tests", $"work-convert-contexts-lib-{Checkout}");
        var before = fixture["before.json"];
        var after = fixture["after.json"];
        var orphan = await File.ReadAllTextAsync(fixture["Orphan.Data/OrphanContext.cs"]);
        var legacy = await File.ReadAllTextAsync(fixture["Legacy/LegacyContext.cs"]);

        var inventoryBefore = await RunToolAsync(fixture.Root, "inventory", "Fx.slnx", "--no-docker", "-q", "--work-dir", work, "-o", before);
        await Assert.That(inventoryBefore.ExitCode).IsEqualTo(0).Because(inventoryBefore.Error);

        var (exitCode, output, error) = await RunToolAsync(fixture.Root, "convert", "Fx.slnx", "--no-docker", "-q", "--work-dir", work);

        await Assert.That(exitCode).IsEqualTo(0).Because(output.Length > 0 ? output : error);
        foreach (var service in new[] { "Alpha", "Beta" })
        {
            await Assert.That(output).Contains($"MOD0016 {service}.Data: '{service}Context': the configuration of 2 entity type(s) can move");
            var context = await File.ReadAllTextAsync(fixture[$"{service}.Data/{service}Context.cs"]);
            await Assert.That(context).DoesNotContain("modelBuilder.Entity<").And.DoesNotContain("DbSet<").And.Contains("ApplyConfiguration(new ");
            await Assert.That(File.Exists(fixture[$"{service}.Data/{service}ContextExtensions.cs"])).IsTrue();
        }

        // The library no service references, and the service convert did not take, are not its to take apart: said, not edited.
        await Assert.That(output).Contains("note: MOD0016 left Orphan.Data as it is: 'OrphanContext'").And.Contains("Orphan.Data is neither a service convert took nor a library of one: no service convert took references it");
        await Assert.That(await File.ReadAllTextAsync(fixture["Orphan.Data/OrphanContext.cs"])).IsEqualTo(orphan);
        await Assert.That(output).Contains("note: MOD0016 left Legacy as it is: 'LegacyContext'").And.Contains("Legacy is a service convert did not take (the project does not reference FusionModules)");
        await Assert.That(await File.ReadAllTextAsync(fixture["Legacy/LegacyContext.cs"])).IsEqualTo(legacy);

        var inventoryAfter = await RunToolAsync(fixture.Root, "inventory", "Fx.slnx", "--no-docker", "-q", "--work-dir", work, "-o", after);
        await Assert.That(inventoryAfter.ExitCode).IsEqualTo(0).Because(inventoryAfter.Error);
        await Assert.That(await ModelsAsync(before)).IsEquivalentTo(await ModelsAsync(after));
        await Assert.That((await ModelsAsync(after)).Count).IsEqualTo(3);
    }

    /// <summary>
    /// Alpha and Beta, each a web program with a SQLite context of its own: two entities, the configuration of each in
    /// OnModelCreating, a DbSet each, a consumer that reads them, and a migration; FusionModules as the built assembly.
    /// With <paramref name="partTheFixLeaves"/> the first entity's configuration reads a field of the context. With
    /// <paramref name="inLibraries"/> each context, its entities and its migration are in a library of its own, which the
    /// service references and which does not reference FusionModules, and the solution has one more such library
    /// (Orphan.Data) that no service references.
    /// </summary>
    private static Fixture TwoServicesWithContexts(bool partTheFixLeaves, bool inLibraries = false)
    {
        var files = new List<(string, string)>
        {
            ("Fx.slnx", inLibraries
                ? Fixture.Solution("Alpha.Data/Alpha.Data.csproj", "Beta.Data/Beta.Data.csproj", "Orphan.Data/Orphan.Data.csproj", "Alpha/Alpha.csproj", "Beta/Beta.csproj", "Legacy/Legacy.csproj")
                : Fixture.Solution("Alpha/Alpha.csproj", "Beta/Beta.csproj")),
        };
        var services = new[]
        {
            (Name: "Alpha", First: "Item", FirstProperty: "Name", Second: "Tag", SecondProperty: "Label", FirstSet: "Items", SecondSet: "Tags", Route: "items"),
            (Name: "Beta", First: "Order", FirstProperty: "Number", Second: "Customer", SecondProperty: "Email", FirstSet: "Orders", SecondSet: "Customers", Route: "orders"),
        };
        foreach (var (name, first, firstProperty, second, secondProperty, firstSet, secondSet, route) in services)
        {
            var field = partTheFixLeaves ? "    private readonly string _tenantId = \"t1\";\n\n" : "";
            var filter = partTheFixLeaves ? "            e.HasQueryFilter(x => x.TenantId == _tenantId);\n" : "";
            // Where the context's files are: the service's project, or a library of its own.
            var data = inLibraries ? $"{name}.Data" : name;
            files.Add(($"{name}/{name}.csproj", Fixture.Executable(body: inLibraries
                ? $$"""
                  <ItemGroup>
                    <ProjectReference Include="../{{data}}/{{data}}.csproj" />
                    <Reference Include="FusionModules" HintPath="../lib/FusionModules.dll" />
                  </ItemGroup>
                """
                : """
                  <ItemGroup>
                    <PackageReference Include="Microsoft.EntityFrameworkCore.Sqlite" Version="10.0.14" />
                    <Reference Include="FusionModules" HintPath="../lib/FusionModules.dll" />
                  </ItemGroup>
                """)));
            if (inLibraries)
            {
                files.Add(($"{data}/{data}.csproj", Fixture.Project(body: """
                      <ItemGroup>
                        <PackageReference Include="Microsoft.EntityFrameworkCore.Sqlite" Version="10.0.14" />
                      </ItemGroup>
                    """)));
            }

            files.Add(($"{data}/{first}.cs", $$"""
                namespace {{name}};

                public class {{first}}
                {
                    public int Id { get; set; }
                    public string {{firstProperty}} { get; set; } = "";
                    public decimal Price { get; set; }
                    public string? TenantId { get; set; }
                }

                public class {{second}}
                {
                    public int Id { get; set; }
                    public string {{secondProperty}} { get; set; } = "";
                }

                """));
            files.Add(($"{data}/{name}Context.cs", "using Microsoft.EntityFrameworkCore;\n\n" + $$"""
                namespace {{name}};

                public class {{name}}Context : DbContext
                {
                """ + "\n" + field + $$"""
                    public {{name}}Context(DbContextOptions<{{name}}Context> options) : base(options)
                    {
                    }

                    public DbSet<{{first}}> {{firstSet}} { get; set; } = null!;

                    public DbSet<{{second}}> {{secondSet}} { get; set; } = null!;

                    protected override void OnModelCreating(ModelBuilder modelBuilder)
                    {
                        base.OnModelCreating(modelBuilder);

                        modelBuilder.Entity<{{first}}>(e =>
                        {
                            e.HasKey(x => x.Id);
                            e.Property(x => x.{{firstProperty}}).HasMaxLength(50);
                """ + "\n" + filter + $$"""
                        });

                        modelBuilder.Entity<{{second}}>().ToTable("{{secondSet.ToLowerInvariant()}}").HasKey(x => x.Id);
                    }
                }

                """));
            files.Add(($"{data}/Migrations/Init.cs", $$"""
                using Microsoft.EntityFrameworkCore.Infrastructure;
                using Microsoft.EntityFrameworkCore.Migrations;

                namespace {{name}}.Migrations;

                [DbContext(typeof({{name}}Context))]
                [Migration("20240101000000_Init")]
                public class Init : Migration
                {
                    protected override void Up(MigrationBuilder migrationBuilder)
                    {
                        migrationBuilder.CreateTable(
                            name: "{{secondSet.ToLowerInvariant()}}",
                            columns: table => new
                            {
                                Id = table.Column<int>(nullable: false),
                                {{secondProperty}} = table.Column<string>(nullable: false),
                            },
                            constraints: table => table.PrimaryKey("PK_{{secondSet.ToLowerInvariant()}}", x => x.Id));
                    }

                    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable(name: "{{secondSet.ToLowerInvariant()}}");
                }

                """));
            files.Add(($"{name}/Program.cs", $$"""
                using {{name}};
                using Microsoft.EntityFrameworkCore;

                var builder = WebApplication.CreateBuilder(args);
                builder.Services.AddDbContext<{{name}}Context>(o => o.UseSqlite("Data Source={{name.ToLowerInvariant()}}.db"));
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

        if (inLibraries)
        {
            files.Add(("Orphan.Data/Orphan.Data.csproj", Fixture.Project(body: """
                  <ItemGroup>
                    <PackageReference Include="Microsoft.EntityFrameworkCore.Sqlite" Version="10.0.14" />
                  </ItemGroup>
                """)));
            files.Add(("Orphan.Data/OrphanContext.cs", """
                using Microsoft.EntityFrameworkCore;

                namespace Orphan;

                public class Thing
                {
                    public int Id { get; set; }
                }

                public class OrphanContext(DbContextOptions<OrphanContext> options) : DbContext(options)
                {
                    public DbSet<Thing> Things { get; set; } = null!;

                    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<Thing>().HasKey(x => x.Id);
                }

                """));

            // A service convert does not take (no FusionModules reference), its context in its own project.
            files.Add(("Legacy/Legacy.csproj", Fixture.Executable(body: """
                  <ItemGroup>
                    <PackageReference Include="Microsoft.EntityFrameworkCore.Sqlite" Version="10.0.14" />
                  </ItemGroup>
                """)));
            files.Add(("Legacy/LegacyContext.cs", """
                using Microsoft.EntityFrameworkCore;

                namespace Legacy;

                public class Note
                {
                    public int Id { get; set; }
                }

                public class LegacyContext(DbContextOptions<LegacyContext> options) : DbContext(options)
                {
                    public DbSet<Note> Notes { get; set; } = null!;

                    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.Entity<Note>().HasKey(x => x.Id);
                }

                """));
            files.Add(("Legacy/Program.cs", """
                using Legacy;
                using Microsoft.EntityFrameworkCore;

                var builder = WebApplication.CreateBuilder(args);
                builder.Services.AddDbContext<LegacyContext>(o => o.UseSqlite("Data Source=legacy.db"));
                var app = builder.Build();
                app.MapGet("/notes", (LegacyContext db) => db.Notes.Count());
                app.Run();

                """));
        }

        var fixture = new Fixture([.. files]);
        Directory.CreateDirectory(fixture["lib"]);
        File.Copy(FusionModulesAssembly(), fixture["lib/FusionModules.dll"]);
        return fixture;
    }

    /// <summary>The library as this build of the repository made it, in the tests' own configuration.</summary>
    private static string FusionModulesAssembly()
    {
        var configuration = Path.GetFileName(Path.GetDirectoryName(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)))!;
        var path = Path.Combine(Fixture.RepositoryRoot, "src", "FusionModules", "bin", configuration, "net10.0", "FusionModules.dll");
        return File.Exists(path) ? path : throw new FileNotFoundException("Build src/FusionModules first: the fixture references its assembly.", path);
    }

    /// <summary>Each host's DbContext models of an inventory, as the entities' lines read: one text a context.</summary>
    private static async Task<List<string>> ModelsAsync(string inventory)
    {
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(inventory));
        return [.. document.RootElement.GetProperty("hosts").EnumerateArray()
            .SelectMany(host => host.GetProperty("runtime").TryGetProperty("dbContexts", out var contexts) ? contexts.EnumerateArray() : [])
            .Select(context => context.GetProperty("type").GetString() + "\n" + context.GetProperty("model").GetRawText())
            .Order(StringComparer.Ordinal)];
    }

    private static async Task<List<string>> StatusesAsync(string inventory)
    {
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(inventory));
        return [.. document.RootElement.GetProperty("hosts").EnumerateArray().Select(host => host.GetProperty("runtime").GetProperty("status").GetString()!)];
    }

    /// <summary>Every file of the solution but what a build makes and the inventories' own, with its hash.</summary>
    private static List<string> Tree(string root) =>
    [
        .. Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(root, file).Replace('\\', '/'))
            .Where(file => !file.Contains("/bin/", StringComparison.Ordinal) && !file.Contains("/obj/", StringComparison.Ordinal) && file is not ("before.json" or "after.json"))
            .Order(StringComparer.Ordinal)
            .Select(file => file + " " + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(root, file))))),
    ];

    private static async Task<(int ExitCode, string Output, string Error)> RunToolAsync(string directory, params string[] arguments)
    {
        var start = new ProcessStartInfo("dotnet") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "dotnet-modules.dll"));
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(15));
        await process.WaitForExitAsync(timeout.Token);
        return (process.ExitCode, await output, await error);
    }
}
