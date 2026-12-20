using System.Text.Json;
using System.Text.RegularExpressions;
using FusionModules.Tool.Probe;
using static FusionModules.Tool.Tests.Code;

namespace FusionModules.Tool.Tests;

/// <summary>The HTML report is one file that loads nothing, and the report inside it reads back as the JSON report.</summary>
public class HtmlReportTests
{
    [Test]
    public async Task TheReport_IsInThePage_AndNothingIsLoaded()
    {
        var document = Evaluation([Program("App", [], ("Program.cs", "return;"), ("OrdersController.cs", "namespace App; public class OrdersController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => \"</script><b>\"; }"))], label: "</script>");
        var json = JsonSerializer.Serialize(document, JsonFormat.Options);

        var page = HtmlReport.Of("evaluate", json);

        var data = Regex.Match(page, "<script id=\"report\" type=\"application/json\">(?<data>.*?)</script>", RegexOptions.Singleline | RegexOptions.ExplicitCapture, TimeSpan.FromSeconds(5)).Groups["data"].Value;
        await Assert.That(JsonSerializer.Serialize(JsonSerializer.Deserialize<JsonElement>(data))).IsEqualTo(JsonSerializer.Serialize(JsonSerializer.Deserialize<JsonElement>(json)));
        await Assert.That(page).DoesNotContain("{{kind}}");
        await Assert.That(Regex.IsMatch(page, "(src|href)=\"(https?:)?//", RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture, TimeSpan.FromSeconds(5))).IsFalse();
        await Assert.That(page).Contains("default-src 'none'");
    }
}
