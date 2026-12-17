namespace FusionModules.Tool.Tests;

/// <summary>The patterns of <c>--include</c> and <c>--exclude</c>: <c>*</c> for any run of characters, <c>?</c> for one, the whole name or path, whatever the case.</summary>
public class GlobTests
{
    [Test]
    [Arguments("App.*", "App.Core", true)]
    [Arguments("App.*", "app.core", true)]
    [Arguments("App.*", "Other.App.Core", false)]
    [Arguments("*.Tests", "Shop.Tests", true)]
    [Arguments("*.Tests", "Shop.Tests.Extra", false)]
    [Arguments("a?c", "abc", true)]
    [Arguments("a?c", "ac", false)]
    [Arguments("a?c", "abbc", false)]
    [Arguments("a.b", "aXb", false)]
    [Arguments("[x](y)+", "[x](y)+", true)]
    [Arguments("src\\Web\\*", "src/Web/Web.csproj", true)]
    [Arguments("src/Web/*", "SRC/web/Web.csproj", true)]
    [Arguments("Web", "Web.Api", false)]
    public async Task APattern_MatchesTheWholeName(string glob, string name, bool matches) =>
        await Assert.That(Analyzer.GlobMatches(glob, name)).IsEqualTo(matches);
}
