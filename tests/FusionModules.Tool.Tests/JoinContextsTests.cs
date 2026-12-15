using FusionModules.Tool.Probe;

namespace FusionModules.Tool.Tests;

/// <summary>
/// The database join groups the services' contexts by, nothing built: one server, port and database name, or one SQLite
/// file by its full path — the way the compatibility report tells databases apart; anything else is no database join can tell.
/// And what join decides of a module's files by their paths alone: a migration, the provider's reference for the host.
/// </summary>
public class JoinContextsTests
{
    private static ProbeDbContext Context(string? connection, string provider = "Npgsql.EntityFrameworkCore.PostgreSQL") =>
        new() { Type = "Shop.ShopContext", Provider = provider, ConnectionString = connection };

    [Test]
    public async Task AServerPortAndDatabase_AreTheDatabase_WhateverTheKeysCaseAndTheOtherKeys()
    {
        await Assert.That(Joiner.DatabaseKey(Context("Host=db;Port=5432;Database=Shop;Username=u;Password=***")))
            .IsEqualTo("db|5432|shop");
        await Assert.That(Joiner.DatabaseKey(Context("host=DB; port=5432 ;DATABASE=shop;Timeout=2")))
            .IsEqualTo("db|5432|shop");
        await Assert.That(Joiner.DatabaseKey(Context("Server=sql,1433;Initial Catalog=Orders;TrustServerCertificate=true", "Microsoft.EntityFrameworkCore.SqlServer")))
            .IsEqualTo("sql,1433||orders");
    }

    [Test]
    public async Task ASqliteFile_IsTheDatabase_OnlyByItsFullPath()
    {
        var file = Path.Combine(Path.GetTempPath(), "shop.db");

        await Assert.That(Joiner.DatabaseKey(Context($"Data Source={file}", "Microsoft.EntityFrameworkCore.Sqlite")))
            .IsEqualTo($"file|{(OperatingSystem.IsLinux() ? Path.GetFullPath(file) : Path.GetFullPath(file).ToLowerInvariant())}");
        await Assert.That(Joiner.DatabaseKey(Context("Data Source=shop.db", "Microsoft.EntityFrameworkCore.Sqlite"))).IsNull();
    }

    [Test]
    public async Task ASqliteFile_OnLinux_KeepsTheCaseOfItsPath_TwoFilesThatDifferByIt_AreTwoDatabases()
    {
        var upper = Joiner.DatabaseKey(Context($"Data Source={Path.Combine(Path.GetTempPath(), "Shop.db")}", "Microsoft.EntityFrameworkCore.Sqlite"));
        var lower = Joiner.DatabaseKey(Context($"Data Source={Path.Combine(Path.GetTempPath(), "shop.db")}", "Microsoft.EntityFrameworkCore.Sqlite"));

        await Assert.That(upper == lower).IsEqualTo(!OperatingSystem.IsLinux());
    }

    [Test]
    public async Task AMigrationFile_IsOneInAMigrationsFolderOfTheSolution_NotUnderAFolderAboveIt()
    {
        await Assert.That(Joiner.IsMigrationFile("Alpha/Migrations/Init.cs")).IsTrue();
        await Assert.That(Joiner.IsMigrationFile("Migrations/Init.cs")).IsTrue();
        await Assert.That(Joiner.IsMigrationFile(@"Alpha\migrations\Init.cs")).IsTrue();
        await Assert.That(Joiner.IsMigrationFile("Alpha/AlphaReader.cs")).IsFalse();
        await Assert.That(Joiner.IsMigrationFile("Alpha/MigrationsRunner.cs")).IsFalse();
    }

    [Test]
    public async Task TheProvidersReference_UnderCentralPackageManagement_HasNoVersion_OtherwiseTheModulesVersion()
    {
        var root = Path.Combine(Path.GetTempPath(), "fusion-modules-tool-tests", $"provider-{Guid.NewGuid():N}");
        var host = Path.Combine(root, "src", "Host");
        Directory.CreateDirectory(host);
        try
        {
            const string Provider = "Microsoft.EntityFrameworkCore.Sqlite";
            await Assert.That(Joiner.ProviderReference(Provider, "10.0.14", host, root))
                .IsEqualTo("""<PackageReference Include="Microsoft.EntityFrameworkCore.Sqlite" Version="10.0.14" />""");

            await File.WriteAllTextAsync(Path.Combine(root, "Directory.Packages.props"), """
                <Project>
                  <PropertyGroup>
                    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageVersion Include="Microsoft.EntityFrameworkCore.Sqlite" Version="10.0.14" />
                  </ItemGroup>
                </Project>
                """);
            await Assert.That(Joiner.ProviderReference(Provider, "10.0.14", host, root))
                .IsEqualTo("""<PackageReference Include="Microsoft.EntityFrameworkCore.Sqlite" />""");

            // No version of the provider in it: the reference keeps one, and NU1008 says so as before.
            await Assert.That(Joiner.ProviderReference("Npgsql.EntityFrameworkCore.PostgreSQL", "10.0.0", host, root))
                .IsEqualTo("""<PackageReference Include="Npgsql.EntityFrameworkCore.PostgreSQL" Version="10.0.0" />""");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task NoConnectionString_OrOneWithoutADatabase_IsNoDatabase()
    {
        await Assert.That(Joiner.DatabaseKey(Context(null))).IsNull();
        await Assert.That(Joiner.DatabaseKey(Context(""))).IsNull();
        await Assert.That(Joiner.DatabaseKey(Context("Host=db;Port=5432"))).IsNull();
    }
}
