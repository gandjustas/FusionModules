namespace FusionModules.Tool;

/// <summary>
/// The report as one HTML file: the page (Analysis/report.html, a resource of the tool) with the report's JSON inside it, and the views
/// drawn from that JSON in the browser. No server, no network, nothing loaded from anywhere: it opens from a zip, and no source leaves
/// the machine. The views read the same model as the Markdown and the JSON.
/// </summary>
internal static class HtmlReport
{
    private const string Placeholder = "/*REPORT*/null";

    private static readonly Lazy<string> Template = new(() =>
    {
        using var stream = typeof(HtmlReport).Assembly.GetManifestResourceStream("FusionModules.Tool.report.html")
            ?? throw new InvalidOperationException("The HTML report's page is not in the tool: report.html is an embedded resource.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });

    /// <param name="kind">evaluate | modularize: which views the page draws.</param>
    /// <param name="json">The report as the JSON report writes it.</param>
    public static string Of(string kind, string json)
    {
        // In a script element nothing may close it: "</" is written "<\/", which JSON reads the same.
        var data = json.Replace("</", "<\\/", StringComparison.Ordinal);
        return Template.Value
            .Replace("{{kind}}", kind, StringComparison.Ordinal)
            .Replace(Placeholder, data, StringComparison.Ordinal);
    }
}
