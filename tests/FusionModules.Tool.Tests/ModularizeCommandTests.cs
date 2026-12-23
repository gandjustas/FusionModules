using System.Diagnostics;
using FusionModules.Tool.Modularize;

namespace FusionModules.Tool.Tests;

/// <summary><c>dotnet modules modularize</c>: its options, its exit codes, and its report over real projects.</summary>
[ParallelLimiter<EndToEndLimit>]
public class ModularizeCommandTests
{
    [Test]
    public async Task WithoutOptions_TheDefaultsAreTheDesigns()
    {
        var options = CommandLine.Modularized().Of(["Shop.slnx"]);

        await Assert.That((options.Host, options.Variants, options.Variant, options.NoHistory)).IsEqualTo(((string?)null, 6, (string?)null, false));
        await Assert.That(options.Construction).IsEqualTo(new ConstructionOptions());
        await Assert.That(options.Analysis.Inventory.Path).IsEqualTo("Shop.slnx");
        await Assert.That(options.Analysis.IncludeTests).IsFalse();
    }

    [Test]
    public async Task ItsOwnOptions_AndEvaluatesInput_AreTaken()
    {
        var options = CommandLine.Modularized().Of(["Shop.slnx", "--host", "Shop.Host", "--variants", "3", "--ceiling", "40", "--floor", "2",
            "--group-by", "folder", "--variant", "merge-2", "--no-history", "--label", "step 1", "--no-inventory", "-o", "out", "--format", "json"]);

        await Assert.That((options.Host, options.Variants, options.Variant, options.NoHistory)).IsEqualTo(("Shop.Host", 3, "merge-2", true));
        await Assert.That(options.Construction).IsEqualTo(new ConstructionOptions { Ceiling = 40, Floor = 2, GroupBy = "folder" });
        await Assert.That((options.Analysis.NoInventory, options.Analysis.Output, options.Analysis.Label)).IsEqualTo((true, "out", "step 1"));
        await Assert.That(options.Analysis.Formats).IsEquivalentTo(["json"]);
        await Assert.That(CommandLine.Modularized().Of(["--ceiling", "0.3"]).Construction).IsEqualTo(new ConstructionOptions { CeilingShare = 0.3 });
        await Assert.That(CommandLine.Modularized().Of(["--ceiling", "30%"]).Construction).IsEqualTo(new ConstructionOptions { CeilingShare = 0.3 });
    }

    [Test]
    public async Task TheRunThatVerifiesAStep_MakesTheSameVariants()
    {
        // VSA --ceiling 30 --variant merge-0: the verify command dropped --ceiling, and its merge-0 was another variant.
        await Assert.That(CommandLine.Modularized().Of(["Shop.slnx", "--host", "Shop Host", "--ceiling", "30", "--floor", "2", "--group-by", "folder", "--no-inventory", "--variants", "2"]).Rerun())
            .IsEqualTo(" --host \"Shop Host\" --ceiling 30 --floor 2 --group-by folder --no-inventory");
        await Assert.That(CommandLine.Modularized().Of(["Shop.slnx", "--ceiling", "0.3", "--inventory", "before.json"]).Rerun()).IsEqualTo(" --ceiling 0.3 --inventory after.json");
        await Assert.That(CommandLine.Modularized().Of(["Shop.slnx"]).Rerun()).IsEqualTo("");
    }

    [Test]
    [Arguments("--variants 0")]
    [Arguments("--floor x")]
    [Arguments("--ceiling 1.5")]
    [Arguments("--group-by project")]
    [Arguments("--objective mq")]
    [Arguments("--include-tests")]
    [Arguments("--compare evaluate.json")]
    [Arguments("--host")]
    public async Task WhatItDoesNotTake_IsAUsageError(string args) =>
        await Assert.That(() => CommandLine.Modularized().Of(args.Split(' '))).Throws<Program.UsageException>();

    [Test]
    public async Task AWrongOption_IsExitCode4_AndNothingIsWritten()
    {
        var (exitCode, output, error) = await RunAsync("modularize", ".", "--group-by", "project");

        await Assert.That(exitCode).IsEqualTo(4);
        await Assert.That(output).IsEmpty();
        await Assert.That(error).Contains("--group-by expects file or folder, not 'project'.");
    }

    [Test]
    public async Task OverRealProjects_TheReportIsWritten_AndTwoRunsAreTheSame()
    {
        using var fixture = new Fixture(
            ("Shop.slnx", Fixture.Solution("Web/Web.csproj")),
            ("Web/Web.csproj", Fixture.Executable()),
            ("Web/Program.cs", """
                var builder = WebApplication.CreateBuilder(args);
                var app = builder.Build();
                Web.Orders.OrdersEndpoints.Map(app);
                Web.Billing.BillingEndpoints.Map(app);
                app.Run();
                """),
            ("Web/Orders/OrdersEndpoints.cs", "namespace Web.Orders; public static class OrdersEndpoints { public static void Map(WebApplication app) => app.MapGet(\"/orders\", () => new OrderService().List()); }"),
            ("Web/Billing/BillingEndpoints.cs", "namespace Web.Billing; public static class BillingEndpoints { public static void Map(WebApplication app) => app.MapGet(\"/billing\", () => new Invoices().List()); }"),
            ("Web/Orders/OrderService.cs", "namespace Web.Orders; public class OrderService { public string List() => new OrderBook().Name + Web.Core.Clock.Now(); }"),
            ("Web/Orders/OrderBook.cs", "namespace Web.Orders; public class OrderBook { public string Name => \"orders\"; }"),
            ("Web/Billing/Invoices.cs", "namespace Web.Billing; public class Invoices { public string List() => new Ledger().Name + Web.Core.Clock.Now(); }"),
            ("Web/Billing/Ledger.cs", "namespace Web.Billing; public class Ledger { public string Name => \"ledger\"; }"),
            ("Web/Core/Clock.cs", "namespace Web.Core; public static class Clock { public static string Now() => \"now\"; }"));

        async Task<(string Md, string Json)> RunOnceAsync(string name)
        {
            var output = fixture[name];
            var options = CommandLine.Modularized().Of([fixture["Shop.slnx"], "--no-inventory", "-q", "--work-dir", fixture["work"], "--no-history", "-o", output]);
            var analysis = await Analyzer.RunAsync(options.Analysis, _ => { }, _ => { });
            var document = await Modularizer.RunAsync(analysis, options, _ => { }, CancellationToken.None);
            await Reports.WriteAsync(options.Analysis.Formats, options.Analysis.Output, Modularizer.FileName, document, writer => ModularizeWriter.Write(writer, document), _ => { });
            return (await File.ReadAllTextAsync(Path.Combine(output, "modularize.md")), await File.ReadAllTextAsync(Path.Combine(output, "modularize.json")));
        }

        var first = await RunOnceAsync("a");
        var second = await RunOnceAsync("b");

        await Assert.That(second).IsEqualTo(first);
        using var json = System.Text.Json.JsonDocument.Parse(first.Json);
        await Assert.That(json.RootElement.GetProperty("kind").GetString()).IsEqualTo("modularize");
        await Assert.That(json.RootElement.GetProperty("schemaVersion").GetInt32()).IsEqualTo(2);
        await Assert.That(json.RootElement.GetProperty("phase1").GetProperty("kind").GetString()).IsEqualTo("one-host-without-modules");
        await Assert.That(first.Md).Contains("## Phase 2: the variants");
        await Assert.That(first.Md).Contains("| now-projects");
        await Assert.That(first.Md).Contains("### 1. FusionModules in Web: the package and the validation, nothing moved");
        // Each feature is a module of its own project; the clock both use is a library.
        await Assert.That(first.Md).Contains("### 3. Web.Billing: a new project, 3 type(s) moved in, made a module");
        await Assert.That(first.Md).Contains("### 4. Web.Orders: a new project, 3 type(s) moved in, made a module");
        await Assert.That(first.Md).Contains("### 2. Web.Core: a new project, 1 type(s) moved in\n");
        // The run that verifies a step is this run again.
        await Assert.That(System.Text.RegularExpressions.Regex.IsMatch(first.Md, @"dotnet modules modularize Shop\.slnx --variant \S+ --no-inventory", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(1))).IsTrue();

        // The edits, not the titles only (review D): what each step does, where, and what is left to move after it.
        string? Of(System.Text.Json.JsonElement e, string name) => e.TryGetProperty(name, out var value) ? value.ToString() : null;
        var steps = json.RootElement.GetProperty("steps").EnumerateArray().ToDictionary(s => s.GetProperty("id").GetString()!, s => s, StringComparer.Ordinal);
        List<string> Edits(string id) => [.. steps[id].GetProperty("edits").EnumerateArray().Select(e => string.Join(" ", new[] { Of(e, "do"), Of(e, "project"), Of(e, "file"), Of(e, "path"), Of(e, "to") }.OfType<string>()))];
        await Assert.That(steps.Keys).IsEquivalentTo(["introduce", "library-web-core", "module-web-billing", "module-web-orders"]);
        await Assert.That(Edits("introduce")).IsEquivalentTo(["package Web", "validate Web"]);
        await Assert.That(Edits("library-web-core")).IsEquivalentTo(["create-project Web.Core src/Web.Core/Web.Core.csproj", "add-to-solution Web.Core", "move Web Core/Clock.cs Web.Core"]);
        await Assert.That(Edits("module-web-billing")).IsEquivalentTo([
            "create-project Web.Billing src/Web.Billing/Web.Billing.csproj", "add-to-solution Web.Billing", "package Web.Billing", "module-class Web.Billing src/Web.Billing/Module.cs",
            "host-reference Web Web.Billing", "activate Web",
            "move Web Billing/BillingEndpoints.cs Web.Billing", "move Web Billing/Invoices.cs Web.Billing", "move Web Billing/Ledger.cs Web.Billing",
            "registration Web Program.cs Web.Billing", "internal Web.Billing"]);
        var billingInternal = steps["module-web-billing"].GetProperty("edits").EnumerateArray().Single(e => Of(e, "do") == "internal");
        await Assert.That(billingInternal.GetProperty("items").EnumerateArray().Select(i => i.GetString()!)).IsEquivalentTo(["Web.Billing.BillingEndpoints", "Web.Billing.Invoices", "Web.Billing.Ledger"]);
        await Assert.That(steps.Values.Select(s => s.GetProperty("verify").GetProperty("movedAfter").GetInt32())).IsEquivalentTo([7, 6, 3, 0]);
    }

    /// <summary>The tool as the tests were built with it, in a directory with nothing in it to read.</summary>
    private static async Task<(int ExitCode, string Output, string Error)> RunAsync(params string[] arguments)
    {
        var start = new ProcessStartInfo("dotnet") { WorkingDirectory = Path.GetTempPath(), RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = System.Text.Encoding.UTF8, StandardErrorEncoding = System.Text.Encoding.UTF8, UseShellExecute = false };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "dotnet-modules.dll"));
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, await output, await error);
    }
}
