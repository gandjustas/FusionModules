using System.Text.Json.Nodes;

namespace FusionModules.Tool.Tests;

/// <summary>The modules' appsettings.json in the host's: what is written is what was compared, and the modules' order decides nothing.</summary>
public class SettingsMergeTests
{
    private static async Task<(bool Held, JsonNode? Host, JoinReport Report)> JoinAsync(string a, string b, bool backward = false, string? host = null, params (string Key, string Value)[] given)
    {
        using var fixture = new Fixture([("A/A.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"), ("A/appsettings.json", a), ("B/B.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"), ("B/appsettings.json", b), .. host is null ? Array.Empty<(string, string)>() : [("Host/appsettings.json", host)]]);
        var options = new JoinOptions();
        foreach (var (key, value) in given)
        {
            options.Settings[key] = value;
        }

        var (held, overlay, report) = JoinProgramsTests.Run(fixture, joiner => joiner.Settings(fixture["Host/Host.csproj"], backward ? [JoinProgramsTests.Module("B"), JoinProgramsTests.Module("A")] : [JoinProgramsTests.Module("A"), JoinProgramsTests.Module("B")]), options);
        return (held, await Task.FromResult(overlay.Text(fixture["Host/appsettings.json"]) is { } text ? JsonNode.Parse(text) : null), report);
    }

    [Test]
    [Arguments("{ \"Items\": [1] }", "{ \"Items\": [1, 2] }", "Items is a list of 1 here (A); a list of 2 in B/appsettings.json:1 (B)")]
    [Arguments("{ \"Items\": 1 }", "{ \"Items\": { \"Sub\": 2 } }", "Items is '1' here (A); a section in B/appsettings.json:1 (B)")]
    [Arguments("{ \"Items\": [1] }", "{ \"Items\": { \"Sub\": 2 } }", "Items is a list of 1 here (A); a section in B/appsettings.json:1 (B)")]
    [Arguments("{ \"Items\": null }", "{ \"Items\": { \"Sub\": 2 } }", "Items is null here (A); a section in B/appsettings.json:1 (B)")]
    [Arguments("{ \"Sinks\": [{ \"Name\": \"Console\" }] }", "{ \"Sinks\": [{ \"Name\": \"Console\", \"Args\": { \"theme\": \"x\" } }] }", "Sinks is a list of 1 here (A); a list of 1 with 0:Args:theme in B/appsettings.json:1 (B)")]
    [Arguments("{ \"Items\": [1, 2] }", "{ \"Items\": [1, 3] }", "Items:1 is '2' here (A); '3' in B/appsettings.json:1 (B)")]
    // The review of 0.26: a section of comments alone had no key, so the lists passed for alike — ArgumentOutOfRangeException, or an item lost.
    [Arguments("{ \"Items\": [1, { \"//note\": 1 }] }", "{ \"Items\": [1] }", "Items is a list of 2 here (A); a list of 1 in B/appsettings.json:1 (B)")]
    [Arguments("{ \"Items\": [{ \"//note\": 1 }] }", "{ \"Items\": [[1]] }", "Items is a list of 1 with 0 here (A); a list of 1 with 0:0 in B/appsettings.json:1 (B)")]
    [Arguments("{ \"Items\": [1, {}] }", "{ \"Items\": [1, 5] }", "Items:1 is a section here (A); '5' in B/appsettings.json:1 (B)")]
    [Arguments("{ \"Db:Name\": \"a\" }", "{ \"Db\": { \"name\": \"b\" } }", "Db:Name is 'a' here (A); 'b' in B/appsettings.json:1 (B)")]
    public async Task WhatOneFileCannotHoldOfBoth_IsAProblem_InEitherOrder(string a, string b, string message)
    {
        var (held, host, report) = await JoinAsync(a, b);
        await Assert.That(held).IsFalse();
        await Assert.That(host).IsNull();
        await Assert.That(report.Problems.Single().Message).StartsWith(message);

        var (backward, _, other) = await JoinAsync(a, b, backward: true);
        await Assert.That(backward).IsFalse();
        await Assert.That(other.Problems.Count).IsEqualTo(1);
    }

    [Test]
    public async Task WhatDoesNotDisagree_IsTheSameInEitherOrder()
    {
        const string A = "{ \"Items\": [1, { \"Name\": \"x\" }], \"Both\": { \"A\": 1 }, \"Db:Name\": \"shop\", \"Empty\": {} }";
        const string B = "{ \"both\": { \"B\": [true] }, \"items\": [1, { \"name\": \"x\" }], \"Db\": { \"Name\": \"shop\", \"Port\": 1 }, \"Empty\": { \"No\": null } }";
        var (held, host, report) = await JoinAsync(A, B);
        var (backward, other, _) = await JoinAsync(A, B, backward: true);

        await Assert.That(held && backward).IsTrue().Because(string.Join("\n", report.Problems.Select(problem => problem.OneLine)));
        await Assert.That(Keys(host!)).IsEquivalentTo(["both:a=1", "both:b:0=true", "db:name=shop", "db:port=1", "empty:no=", "items:0=1", "items:1:name=x"]);
        await Assert.That(Keys(other!)).IsEquivalentTo(Keys(host!));
    }

    /// <summary>Configuration reads every value as text: a number and the same text in quotes are one value, the first file's stays as it is written.</summary>
    [Test]
    [Arguments("1", "\"1\"")]
    [Arguments("true", "\"true\"")]
    public async Task AValueOfTwoJsonTypes_IsOneValue_TheFirstModulesStays(string one, string other)
    {
        var (held, host, _) = await JoinAsync($"{{ \"Item\": {one}, \"List\": [{one}] }}", $"{{ \"Item\": {other}, \"List\": [{other}] }}");
        var (backward, last, _) = await JoinAsync($"{{ \"Item\": {one}, \"List\": [{one}] }}", $"{{ \"Item\": {other}, \"List\": [{other}] }}", backward: true);

        await Assert.That(held && backward).IsTrue();
        await Assert.That(host!.ToJsonString()).IsEqualTo($"{{\"Item\":{one},\"List\":[{one}]}}");
        await Assert.That(last!.ToJsonString()).IsEqualTo($"{{\"Item\":{other},\"List\":[{other}]}}");
    }

    [Test]
    [Arguments("Items:0", "3", "[3,2]")]
    [Arguments("items:1", "7", "[1,7]")]
    [Arguments("Items:2", "9", "[1,2,\"9\"]")]
    [Arguments("Items", "[4, 5, 6]", "[4,5,6]")]
    public async Task ASettingGiven_IsThatItem_TheRestOfTheListStays(string key, string value, string items)
    {
        var (held, host, report) = await JoinAsync("{ \"Items\": [1, 2] }", "{ \"Other\": 1 }", given: (key, value));
        await Assert.That(held).IsTrue().Because(string.Join("\n", report.Problems.Select(problem => problem.OneLine)));
        await Assert.That(host!["Items"]!.ToJsonString()).IsEqualTo(items);

        var (_, own, _) = await JoinAsync("{ \"Other\": 1 }", "{ \"Other\": 1 }", host: "{ \"Items\": [1, 2] }", given: (key, value));
        await Assert.That(own!["Items"]!.ToJsonString()).IsEqualTo(items);
    }

    [Test]
    public async Task ASettingGivenForAListOrASectionTheyDisagreeOn_SettlesIt()
    {
        var (lists, list, _) = await JoinAsync("{ \"Items\": [1] }", "{ \"Items\": [1, 2] }", given: ("Items", "[1, 2]"));
        await Assert.That(lists).IsTrue();
        await Assert.That(list!["Items"]!.ToJsonString()).IsEqualTo("[1,2]");

        var (kinds, one, report) = await JoinAsync("{ \"Items\": 1 }", "{ \"Items\": { \"Sub\": 2 } }", given: ("Items", "5"));
        await Assert.That(kinds).IsTrue();
        await Assert.That(one!["Items"]!.ToJsonString()).IsEqualTo("5");
        await Assert.That(report.Notes).Contains(note => note.Contains("Items '5', given with --setting — A had '1', B had a section", StringComparison.Ordinal));
    }

    [Test]
    [Arguments("Items", "3", "Items is a list")]
    [Arguments("Items:5", "3", "Items is a list of 2")]
    [Arguments("Items:Name", "3", "Items is a list of 2")]
    [Arguments("Items:01", "3", "Items is a list of 2: 01 is neither an item of it nor the next, 2")]
    [Arguments("Title:Text", "3", "Title is a value")]
    public async Task ASettingThatWouldTakeTheRestAway_IsAnInputError(string key, string value, string why)
    {
        var error = await Assert.That(async () => _ = await JoinAsync("{ \"Items\": [1, 2], \"Title\": \"x\" }", "{}", given: (key, value))).Throws<InventoryInputException>();
        await Assert.That(error!.Message).Contains($"--setting {key}=").And.Contains(why);
    }

    private static List<string> Keys(JsonNode node, string prefix = "") => node switch
    {
        JsonObject obj => [.. obj.SelectMany(pair => pair.Value is null ? [$"{prefix}{pair.Key.ToLowerInvariant()}="] : Keys(pair.Value, $"{prefix}{pair.Key.ToLowerInvariant()}:"))],
        JsonArray array => [.. array.SelectMany((item, index) => Keys(item!, $"{prefix}{index}:"))],
        _ => [$"{prefix.TrimEnd(':')}={node}"],
    };
}
