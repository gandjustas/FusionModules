using FusionModules.Tool.Check;

namespace FusionModules.Tool.Tests;

/// <summary>.fusionmodules/boundaries.json: how a type finds its declared module, what the reader refuses, and what check makes of a separation.</summary>
public class BoundariesTests
{
    private static async Task<Boundaries> ReadAsync(string json)
    {
        var directory = Directory.CreateTempSubdirectory("fm-boundaries-").FullName;
        var file = Path.Combine(directory, "boundaries.json");
        await File.WriteAllTextAsync(file, json);
        return (await Boundaries.ReadAsync(file, directory))!;
    }

    private const string Shop = """
        {
          // comments and trailing commas, like check.json
          "modules": [
            { "name": "Ordering", "include": ["Ordering.*", "eShop.Ordering.*"] },
            { "name": "Catalog", "include": ["Catalog.API"] },
            { "name": "Everything", "include": ["*"] },
          ],
          "separate": [ { "between": ["Ordering", "Catalog"], "why": "events only" } ],
          "shared": ["eShop.ServiceDefaults", "EventBus*"],
        }
        """;

    [Test]
    [Arguments("eShop.Ordering.Api", "Ordering.API", 0)]
    [Arguments("Whatever", "Ordering.Domain", 0)]
    [Arguments("eShop.Catalog", "Catalog.API", 1)]
    [Arguments("eShop.Basket", "Basket.API", 2)]
    [Arguments("eShop.EventBus.Events", "EventBus", Boundaries.Shared)]
    [Arguments("eShop.Ordering.Api", "eShop.ServiceDefaults", Boundaries.Shared)]
    public async Task ATypeIsTheFirstDeclaredModuleItsNamespaceOrProjectMatches_SharedFirst(string @namespace, string project, int module)
    {
        var boundaries = await ReadAsync(Shop);
        await Assert.That(boundaries.ModuleOf(@namespace, project)).IsEqualTo(module);
    }

    [Test]
    public async Task ATypeNoDeclarationCovers_IsUndeclared()
    {
        var boundaries = await ReadAsync("""{ "modules": [ { "name": "A", "include": ["A.*"] } ] }""");
        await Assert.That(boundaries.ModuleOf("B.Things", "B")).IsEqualTo(Boundaries.Undeclared);
        await Assert.That(boundaries.ModuleOf("A.Things", "B")).IsEqualTo(0);
    }

    [Test]
    [Arguments("Ordering.Api.OrdersApi", "Ordering.Api")]
    [Arguments("Ordering.Api.Handler<Ordering.Api.Command>", "Ordering.Api")]
    [Arguments("Program", "")]
    public async Task TheNamespace_IsTheTopTypesNameUpToItsLastDot(string name, string expected) =>
        await Assert.That(Boundaries.NamespaceOf(name)).IsEqualTo(expected);

    [Test]
    [Arguments("Ordering.*", "Ordering.API", true)]
    [Arguments("Ordering.*", "Ordering", false)]
    [Arguments("Ordering*", "Ordering", true)]
    [Arguments("Catalog.AP?", "Catalog.API", true)]
    [Arguments("ordering.*", "Ordering.API", false)]
    public async Task AGlob_MatchesTheWholeName(string glob, string text, bool matches) =>
        await Assert.That(Boundaries.Matches(glob, text)).IsEqualTo(matches);

    [Test]
    [Arguments("""{ "modules": [ { "name": "A", "include": ["A*"] } ], "separate": [ { "between": ["A", "B"] } ] }""", "separate takes two different declared modules")]
    [Arguments("""{ "modules": [ { "name": "A", "include": ["A*"] } ], "separate": [ { "between": ["A", "A"] } ] }""", "separate takes two different declared modules")]
    [Arguments("""{ "modules": [ { "name": "A", "include": ["A*"] }, { "name": "A", "include": ["B*"] } ] }""", "declared twice")]
    [Arguments("""{ "modules": [ { "name": "A" } ] }""", "at least one include glob")]
    [Arguments("""{ "modules": [], "forbid": [] }""", "is not a boundaries file")]
    public async Task AFileThatSaysSomethingItCannotMean_IsRefused(string json, string says)
    {
        var refused = await Assert.ThrowsAsync<AnalysisException>(() => ReadAsync(json));
        await Assert.That(refused!.Message).Contains(says);
    }

    [Test]
    public async Task NoFileBesideTheInput_IsNoBoundaries_ButAMissingFileGivenIsAnError()
    {
        var directory = Directory.CreateTempSubdirectory("fm-boundaries-").FullName;
        await Assert.That(await Boundaries.ReadAsync(null, Path.Combine(directory, "App.slnx"))).IsNull();
        await Assert.ThrowsAsync<AnalysisException>(() => Boundaries.ReadAsync(Path.Combine(directory, "none.json"), directory));
    }

    [Test]
    public async Task ASeparation_IsAForbidRuleBothWays_AtTheDeclaredLevelOnly()
    {
        var boundaries = await ReadAsync(Shop);
        var declared = Checker.WithSeparations(new CheckConfig(), boundaries, "declared");
        await Assert.That(declared.Forbid.Select(f => $"{f.From}→{f.To}: {f.Why}")).IsEquivalentTo(["Ordering→Catalog: events only", "Catalog→Ordering: events only"]);
        await Assert.That(Checker.WithSeparations(new CheckConfig(), boundaries, "projects").Forbid).IsEmpty();
        await Assert.That(boundaries.Separated).IsEquivalentTo([(0, 1), (1, 0)]);
    }

    [Test]
    public async Task ACrossedSeparation_FailsTheCheckWhenNew()
    {
        var boundaries = await ReadAsync(Shop);
        var before = new Snapshot
        {
            Level = "declared",
            Modules = ["Catalog", "Everything", "Ordering"],
            Links = new() { [("Ordering", "Everything")] = 2 },
            Places = [],
            Measures = new CheckMeasures { Modules = 3, Dependencies = 1 },
        };
        var after = new Snapshot
        {
            Level = "declared",
            Modules = before.Modules,
            Links = new() { [("Ordering", "Everything")] = 2, [("Ordering", "Catalog")] = 1 },
            Places = [],
            Measures = new CheckMeasures { Modules = 3, Dependencies = 2 },
        };

        var report = Checker.Compare(after, before.Baseline("test", "abc1234", "none"), Checker.WithSeparations(new CheckConfig(), boundaries, "declared"), "test", null);
        await Assert.That(report.Passed).IsFalse();
        await Assert.That(report.Findings.Single(f => f.Rule == "forbidden").Text).Contains("events only");
    }
}
