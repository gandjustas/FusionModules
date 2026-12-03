namespace FusionModules.Tool.Tests;

/// <summary>Settings reads made of constants: seen as reads of their key, and renamed for a module in their own form.</summary>
public class ConfigReadsTests
{
    private static ConfigReads Reads(params string[] sources)
    {
        var root = Directory.CreateTempSubdirectory("reads").FullName;
        var files = sources.Select((source, index) =>
        {
            var file = Path.Combine(root, $"F{index}.cs");
            File.WriteAllText(file, source);
            return file;
        }).ToList();
        var reads = ConfigReads.Of(files);
        Directory.Delete(root, recursive: true);
        return reads;
    }

    private const string Constants = """
        public sealed class ConnectionStringsCfg
        {
            public const string Section = "ConnectionStrings";
            public const string Database = "Database";
        }

        public static class PlatformServiceKeys
        {
            public const string COMMON_DB = "common";
        }
        """;

    [Test]
    public async Task AnInterpolatedKeyOfConstants_ReadsItsKey_AndIsRenamedBeforeItsLeaf()
    {
        // progcoder: every module reads its database so, in its own code.
        var reads = Reads(Constants);
        const string line = """var conn = cfg[$"{ConnectionStringsCfg.Section}:{ConnectionStringsCfg.Database}"];""";

        await Assert.That(reads.Resolve(line)).Contains("\"ConnectionStrings:Database\"");
        await Assert.That(reads.Rename(line, "ConnectionStrings:Database", "BasketApi"))
            .IsEqualTo("""var conn = cfg[$"{ConnectionStringsCfg.Section}:BasketApi{ConnectionStringsCfg.Database}"];""");
    }

    [Test]
    public async Task AConnectionNameConstant_ReadsItsConnectionString_AndIsRenamedWithTheOwnersPrefix()
    {
        // mgms: shared code reads ConnectionStrings:common through a constant.
        var reads = Reads(Constants);
        const string line = "var feed = configuration.GetConnectionString(PlatformServiceKeys.COMMON_DB);";

        await Assert.That(reads.Resolve(line)).Contains("GetConnectionString(\"common\")");
        await Assert.That(reads.Rename(line, "ConnectionStrings:common", "Auth"))
            .IsEqualTo("var feed = configuration.GetConnectionString(\"Auth\" + PlatformServiceKeys.COMMON_DB);");
    }

    [Test]
    public async Task AConstantMadeOfAnother_IsResolvedThroughIt()
    {
        // mgms: PlatformServiceKeys.COMMON_DB = CommonDbContext.ConnectionName = "common".
        var reads = Reads(
            "public static class PlatformServiceKeys { public const string COMMON_DB = minigmz.utils.CommonDbContext.ConnectionName; }",
            "public sealed class CommonDbContext { public const string ConnectionName = \"common\"; }");

        await Assert.That(reads.Resolve("configuration.GetConnectionString(PlatformServiceKeys.COMMON_DB)")).IsEqualTo("configuration.GetConnectionString(\"common\")");
    }

    [Test]
    public async Task Constants_AreReadAsTheCompilerReadsThem()
    {
        // A nested type's constant is its own type's; a verbatim string is a value; "class" in a
        // comment or a string is not a type; a constant of another type is not a string constant.
        var reads = Reads("""
            public static class Outer
            {
                // class Decoy, and "class Other" below, name no type.
                public const string Note = "class Other";

                public static class Keys
                {
                    public const string Db = @"orders";
                }

                public const string Section = "Orders";
                public const int Port = 5432;
            }
            """);

        await Assert.That(reads.Resolve("cfg.GetConnectionString(Keys.Db)")).IsEqualTo("cfg.GetConnectionString(\"orders\")");
        await Assert.That(reads.Resolve("cfg.GetSection(Outer.Section)")).IsEqualTo("cfg.GetSection(\"Orders\")");
        await Assert.That(reads.Resolve("cfg.GetSection(Outer.Keys)")).IsEqualTo("cfg.GetSection(Outer.Keys)");
    }

    [Test]
    public async Task ALiteralRead_IsRenamed_AndAnotherKeysReadIsNot()
    {
        var reads = Reads(Constants);

        await Assert.That(reads.Rename("""var c = builder.Configuration.GetConnectionString("Database");""", "ConnectionStrings:Database", "Order"))
            .IsEqualTo("""var c = builder.Configuration.GetConnectionString("OrderDatabase");""");
        await Assert.That(reads.Rename("""var c = cfg[$"{ConnectionStringsCfg.Section}:DbType"];""", "ConnectionStrings:Database", "Order")).IsNull();
    }
}
