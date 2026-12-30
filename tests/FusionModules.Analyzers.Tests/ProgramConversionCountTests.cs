using FusionModules.Analyzers.Tests.Fixtures;
using FusionModules.CodeFixes;
using Microsoft.CodeAnalysis;

namespace FusionModules.Analyzers.Tests;

/// <summary>
/// The price of the analyzer's speed, pinned: MOD0015's message counts what the analyzer reads cheaply —
/// a mixed method splits by whose code its statements register, without the fix's check that what
/// leaves can be written in the program; startup work only when nothing else moves — and the fix,
/// with the solution in view, moves what it finds. Per fixture: the count the diagnostic says and
/// the count the fix moves.
/// </summary>
public class ProgramConversionCountTests
{
    private static readonly Dictionary<string, (FixtureProject[] Projects, string Program)> Solutions = new(StringComparer.Ordinal)
    {
        ["eShop Ordering"] = (EShop.Ordering, "Ordering.API"),
        ["eShop Catalog"] = (EShop.Catalog, "Catalog.API"),
        ["eShop PaymentProcessor"] = (EShop.PaymentProcessor, "PaymentProcessor"),
        ["eShop Identity"] = (EShop.Identity, "Identity.API"),
        ["run-aspnetcore Ordering"] = (TrialSolutions.RunAspNetCoreOrdering, "Ordering.API"),
        ["run-aspnetcore Discount"] = (TrialSolutions.RunAspNetCoreDiscount, "Discount.Grpc"),
        ["simple-store Catalog"] = (TrialSolutions.SimpleStoreCatalog, "SimpleStore.Catalog.API"),
        ["arcade dice"] = (TrialSolutions.ArcadeDice, "arcade-game-dice"),
        ["progcoder Communication"] = (TrialSolutions.ProgcoderCommunication, "Communication.Api"),
        ["MultiShop Catalog"] = (MultiShopAndMsSample.MultiShopCatalog, "MultiShop.Catalog"),
        ["MultiShop Basket"] = (MultiShopAndMsSample.MultiShopBasket, "MultiShop.Basket"),
        ["MultiShop Order"] = (MultiShopAndMsSample.MultiShopOrder, "MultiShop.Order.WebApi"),
        ["ms-sample Basket"] = (MultiShopAndMsSample.MsSampleBasket, "BasketService"),
        ["ms-sample Order"] = (MultiShopAndMsSample.MsSampleOrder, "OrderService"),
    };

    /// <summary>
    /// Each fixture's MOD0015 count, what MOD0015's own fix moves — its registrations and mappings,
    /// the count's own rule, then its startup work — and what dotnet modules convert moves.
    /// </summary>
    public static IEnumerable<Func<(string Fixture, int Reported, int Fixed, int Startup, int Convert)>> Fixtures()
    {
        yield return () => ("eShop Ordering", 2, 2, 0, 3);
        yield return () => ("eShop Catalog", 1, 1, 0, 2);
        yield return () => ("eShop PaymentProcessor", 1, 1, 0, 2);
        yield return () => ("eShop Identity", 3, 3, 0, 4);
        yield return () => ("run-aspnetcore Ordering", 0, 0, 0, 3);
        yield return () => ("run-aspnetcore Discount", 3, 3, 1, 4);
        yield return () => ("simple-store Catalog", 3, 3, 1, 4);
        yield return () => ("arcade dice", 0, 0, 0, 4);
        yield return () => ("progcoder Communication", 1, 1, 0, 3);
        yield return () => ("MultiShop Catalog", 14, 14, 0, 14);
        yield return () => ("MultiShop Basket", 4, 4, 0, 4);
        yield return () => ("MultiShop Order", 13, 13, 0, 13);
        yield return () => ("ms-sample Basket", 9, 9, 0, 9);
        yield return () => ("ms-sample Order", 10, 10, 0, 10);
    }

    /// <summary>
    /// MOD0015 says what its fix moves: the count is the fix's registrations and mappings — one
    /// rule, the project alone in view. Startup work is not counted (it decides only whether the
    /// diagnostic is reported when nothing else moves). convert, with the solution in view, may
    /// move more or less; that is pinned, not compared.
    /// </summary>
    [Test]
    [MethodDataSource(nameof(Fixtures))]
    public async Task TheDiagnosticsCount_IsWhatItsFixMoves_AndConvertIsPinned((string Fixture, int Reported, int Fixed, int Startup, int Convert) fixture)
    {
        var (projects, program) = Solutions[fixture.Fixture];
        var solution = await FixtureSolution.CreateAsync(projects);
        var document = solution.Solution.Projects.Single(project => project.Name == program).Documents.Single(document => document.Name == "Program.cs");
        var reported = (await solution.Mod0015Async(program)).Sum(diagnostic => int.Parse(System.Text.RegularExpressions.Regex.Match(diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture), @"\d+").Value, System.Globalization.CultureInfo.InvariantCulture));
        var fixedPlan = await ProgramToModule.PlanAsync(document, CancellationToken.None);
        ProgramToModule.SolutionWide.Value = true;
        ConversionPlan? convertPlan;
        try
        {
            convertPlan = await ProgramToModule.PlanAsync(document, CancellationToken.None);
        }
        finally
        {
            ProgramToModule.SolutionWide.Value = false;
        }

        var fixedCount = fixedPlan is null ? 0 : fixedPlan.Count - fixedPlan.StartupWork.Count;
        var startup = fixedPlan?.StartupWork.Count ?? 0;
        if (fixedCount > 0)
        {
            await Assert.That(reported).IsEqualTo(fixedCount);
        }

        await Assert.That($"{fixture.Fixture}: reported {reported}, fix {fixedCount} + startup {startup}, convert {convertPlan?.Count ?? 0}")
            .IsEqualTo($"{fixture.Fixture}: reported {fixture.Reported}, fix {fixture.Fixed} + startup {fixture.Startup}, convert {fixture.Convert}");
    }
}
