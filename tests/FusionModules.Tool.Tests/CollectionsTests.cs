namespace FusionModules.Tool.Tests;

/// <summary>The dictionary and sequence steps the tool shares.</summary>
public class CollectionsTests
{
    [Test]
    public async Task GetOrNew_GivesTheListOfAKey_AndAddsOneOnlyTheFirstTime()
    {
        var lists = new Dictionary<string, List<int>>(StringComparer.Ordinal);

        lists.GetOrNew("a").Add(1);
        lists.GetOrNew("b").Add(2);
        lists.GetOrNew("a").Add(3);

        await Assert.That(lists.Keys).IsEquivalentTo(["a", "b"]);
        await Assert.That(lists["a"].SequenceEqual([1, 3])).IsTrue();
        await Assert.That(lists["b"].SequenceEqual([2])).IsTrue();
    }

    [Test]
    public async Task AddTo_CountsPerKey_InTheTypeOfTheValues()
    {
        var weights = new Dictionary<(int, int), long>();
        var shares = new Dictionary<int, double>();

        weights.AddTo((1, 2), 3);
        weights.AddTo((1, 2), 4);
        weights.AddTo((2, 1), 1);
        shares.AddTo(0, 0.5);
        shares.AddTo(0, 0.25);

        await Assert.That(weights[(1, 2)]).IsEqualTo(7L);
        await Assert.That(weights[(2, 1)]).IsEqualTo(1L);
        await Assert.That(shares[0]).IsEqualTo(0.75);
    }

    [Test]
    public async Task ToPositions_NumbersTheItemsInTheirOrder_AndFilledFillsAnArray()
    {
        var positions = new[] { "x", "y", "z" }.ToPositions();

        await Assert.That(positions["x"]).IsEqualTo(0);
        await Assert.That(positions["z"]).IsEqualTo(2);
        await Assert.That(Collections.Filled(3, -1).SequenceEqual([-1, -1, -1])).IsTrue();
        await Assert.That(Collections.Filled(0, true)).IsEmpty();
    }
}
