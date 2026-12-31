using System.Text.Json;
using System.Text.Json.Nodes;
using FusionModules.Tool.Check;
using FusionModules.Tool.Probe;
using static FusionModules.Tool.Tests.Code;

namespace FusionModules.Tool.Tests;

/// <summary>The level 'modules' of baseline create and check: the solution's own modules, and the libraries that get another user.</summary>
public class ModulesCheckTests
{
    private static Snapshot Of(params Project[] projects) => Snapshot.Of(Analyze(projects), Snapshot.ModulesLevel, propagationCost: null);

    private static CheckReport Check(Snapshot before, Snapshot now) =>
        Checker.Compare(now, before.Baseline("test", commit: null, "none"), new CheckConfig(), "test", commit: null);

    [Test]
    public async Task TheLevel_HasTheModules_AndNoLinkToASharedLibrary()
    {
        var snapshot = Of(ModuleCompositionTests.Shop());

        await Assert.That(snapshot.Modules).IsEquivalentTo(["Catalog.Module", "Orders.Module"]);
        await Assert.That(snapshot.Links).IsEmpty();
        await Assert.That(snapshot.Libraries!.UsedBy["Common"]).IsEquivalentTo(["Catalog.Module", "Orders.Module"]);
        await Assert.That(snapshot.Libraries.UsedBy["Legacy"]).IsEquivalentTo(["Orders.Module"]);
    }

    [Test]
    public async Task TheDefaultLevel_IsModules_WhereThereAreTwo()
    {
        await Assert.That(Snapshot.DefaultLevel(Analyze(ModuleCompositionTests.Shop()))).IsEqualTo("modules");
        var plain = Analyze([Program("App", [], ("Program.cs", "return;"))]);
        await Assert.That(Snapshot.DefaultLevel(plain)).IsEqualTo("projects");
        await Assert.That(() => Snapshot.Of(plain, Snapshot.ModulesLevel, null)).Throws<CheckInputException>().WithMessageContaining("fewer than two", StringComparison.Ordinal);
    }

    [Test]
    public async Task AReferenceToAnothersLibrary_IsSaid_ThoughNothingUsesIt_AndFailsNothing()
    {
        var report = Check(Of(ModuleCompositionTests.Shop()), Of(ModuleCompositionTests.Shop("Orders.Infra")));

        await Assert.That(report.Passed).IsTrue();
        await Assert.That(report.Findings).IsEmpty();
        var change = report.Libraries!.Single();
        await Assert.That(change.Text).IsEqualTo("Orders.Infra: only Orders.Module used it, and Catalog.Module uses it now; Legacy comes with it. Only the reference is there: no code uses it.");
        await Assert.That(change.Uses).IsEmpty();
        await Assert.That(change.Was).IsEquivalentTo(["Orders.Module"]);

        using var writer = new StringWriter();
        CheckWriters.Markdown(writer, report);
        await Assert.That(writer.ToString()).Contains("### Libraries with another user").And.Contains(change.Text);
        var result = JsonNode.Parse(CheckWriters.Sarif(report))!["runs"]![0]!["results"]!.AsArray().Single()!;
        await Assert.That(((string?)result["ruleId"], (string?)result["level"])).IsEqualTo(("library-user", "note"));
    }

    [Test]
    public async Task WhatTheNewUsersCodeUses_IsSaid_OnTheConsoleToo()
    {
        var after = ModuleCompositionTests.Shop("Orders.Infra");
        var app = Array.FindIndex(after, p => p.Name == "Catalog.App");
        after[app] = after[app] with { Files = [("Items.cs", "public class Items {\n public int All() => new Clock().Now() + new OrderStore().All(); }")] };

        var report = Check(Of(ModuleCompositionTests.Shop()), Of(after));

        var change = report.Libraries!.Single();
        await Assert.That(change.Text).EndsWith("Legacy comes with it. Its code uses OrderStore.All.");
        await Assert.That(change.Uses.Select(u => $"{u.Type}: {string.Join(", ", u.Members)}")).IsEquivalentTo(["OrderStore: All"]);
        await Assert.That(change.Uses.Single().Places).HasSingleItem();

        using var writer = new StringWriter { NewLine = "\n" };
        CheckWriters.Summary(writer, report);
        await Assert.That(writer.ToString()).StartsWith("Architecture check passed: 0 error(s), 0 warning(s), 0 dependencies added, 1 library with another user.\n  note: Orders.Infra: only Orders.Module used it")
            .And.Contains("Catalog.App/Items.cs:2");

        using var quiet = new StringWriter { NewLine = "\n" };
        CheckWriters.Summary(quiet, Check(Of(after), Of(after)));
        await Assert.That(quiet.ToString()).IsEqualTo("Architecture check passed: 0 error(s), 0 warning(s), 0 dependencies added.\n");
    }

    [Test]
    public async Task ASharedLibraryWithOneMoreUser_IsSaid_ForAModuleOfTheBaseline_NotForANewOne()
    {
        Project[] Solution(bool more, bool fresh) =>
        [
            Library("Common", [], ("Clock.cs", "public class Clock { }")),
            ModuleCompositionTests.Module("A", ["Common"]),
            ModuleCompositionTests.Module("B", ["Common"]),
            ModuleCompositionTests.Module("C", more ? ["Common"] : []),
            .. fresh ? new[] { ModuleCompositionTests.Module("D", ["Common"]) } : [],
        ];

        var grown = Check(Of(Solution(more: false, fresh: false)), Of(Solution(more: true, fresh: false)));
        await Assert.That(grown.Libraries!.Single().Text).IsEqualTo("Common, shared by A, B, has another user: C. Only the reference is there: no code uses it.");

        var added = Check(Of(Solution(more: true, fresh: false)), Of(Solution(more: true, fresh: true)));
        await Assert.That(added.Libraries).IsNull();
    }

    [Test]
    public async Task ARenamedModule_IsNoOneElseUsingItsLibraries()
    {
        static Project[] Solution(string name) =>
        [
            Library("Orders.Infra", [], ("Store.cs", "public class Store { }")),
            ModuleCompositionTests.Module(name, ["Orders.Infra"]),
            ModuleCompositionTests.Module("Catalog", []),
        ];

        var report = Check(Of(Solution("Orders")), Of(Solution("Ordering")));

        await Assert.That(report.Libraries).IsNull();
        await Assert.That(report.Notes).IsNotEmpty();
    }

    /// <summary>On a real solution: no settings file, and the place is the line of the project file.</summary>
    [Test]
    [ParallelLimiter<EndToEndLimit>]
    public async Task OnASolution_BaselineTakesTheModules_AndCheckNamesTheReferencesLine()
    {
        const string Module = """
            [assembly: Microsoft.AspNetCore.Hosting.HostingStartup(typeof(Module))]
            internal sealed class Module : FusionModules.ModuleBase { }
            namespace FusionModules { internal abstract class ModuleBase : Microsoft.AspNetCore.Hosting.IHostingStartup { public void Configure(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder) { } } }
            """;
        const string Web = """<ItemGroup><FrameworkReference Include="Microsoft.AspNetCore.App" /></ItemGroup>""";
        static string References(params string[] projects) =>
            "  <ItemGroup>\n" + string.Concat(projects.Select(p => $"    <ProjectReference Include=\"../{p}/{p}.csproj\" />\n")) + "  </ItemGroup>";

        using var fixture = new Fixture(
            ("Shop.slnx", Fixture.Solution("Host/Host.csproj", "Orders.Module/Orders.Module.csproj", "Orders.App/Orders.App.csproj", "Orders.Infra/Orders.Infra.csproj", "Legacy/Legacy.csproj", "Catalog.Module/Catalog.Module.csproj", "Catalog.App/Catalog.App.csproj", "Common/Common.csproj")),
            ("Common/Common.csproj", Fixture.Project()),
            ("Common/Clock.cs", "public class Clock { public int Now() => 1; }"),
            ("Legacy/Legacy.csproj", Fixture.Project()),
            ("Legacy/Old.cs", "public class Old { public int Price() => 1; }"),
            ("Orders.Infra/Orders.Infra.csproj", Fixture.Project(body: References("Common", "Legacy"))),
            ("Orders.Infra/Store.cs", "public class OrderStore { public int All() => new Clock().Now() + new Old().Price(); }"),
            ("Orders.App/Orders.App.csproj", Fixture.Project(body: References("Orders.Infra"))),
            ("Orders.App/PlaceOrder.cs", "public class PlaceOrder { public int Run() => new OrderStore().All(); }"),
            ("Orders.Module/Orders.Module.csproj", Fixture.Project(body: Web + References("Orders.App"))),
            ("Orders.Module/Module.cs", Module),
            ("Orders.Module/OrdersController.cs", "public class OrdersController : Microsoft.AspNetCore.Mvc.ControllerBase { [Microsoft.AspNetCore.Mvc.HttpGet(\"/orders\")] public int Get() => new PlaceOrder().Run(); }"),
            ("Catalog.App/Catalog.App.csproj", Fixture.Project(body: References("Common"))),
            ("Catalog.App/Items.cs", "public class Items { public int All() => new Clock().Now(); }"),
            ("Catalog.Module/Catalog.Module.csproj", Fixture.Project(body: Web + References("Catalog.App"))),
            ("Catalog.Module/Module.cs", Module),
            ("Catalog.Module/ItemsController.cs", "public class ItemsController : Microsoft.AspNetCore.Mvc.ControllerBase { [Microsoft.AspNetCore.Mvc.HttpGet(\"/items\")] public int Get() => new Items().All(); }"),
            ("Host/Host.csproj", Fixture.Executable(body: References("Orders.Module", "Catalog.Module"))),
            ("Host/Program.cs", "var app = WebApplication.CreateBuilder(args).Build(); app.MapControllers(); app.MapGet(\"/\", () => new Home().Text()); app.Run();"),
            ("Host/Home.cs", "public class Home { public string Text() => \"shop\"; }"));
        string[] input = [fixture["Shop.slnx"], "--no-inventory", "-q", "--work-dir", fixture["work"]];

        var made = await TestSupport.RunToolAsync(fixture.Root, ["baseline", "create", .. input]);
        await Assert.That(made.ExitCode).IsEqualTo(0).Because(made.Error);
        await Assert.That(made.Output).Contains("modules, 2 modules, 0 dependencies").And.Contains("In no module, and not compared: Host.");
        var baseline = JsonSerializer.Deserialize<BaselineDocument>(await File.ReadAllTextAsync(fixture[".fusionmodules/baseline.json"]), JsonFormat.Options)!;
        await Assert.That(baseline.Libraries!.Select(l => $"{l.Name}: {string.Join(", ", l.UsedBy)}")).IsEquivalentTo(
        [
            "Catalog.App: Catalog.Module", "Common: Catalog.Module, Orders.Module", "Legacy: Orders.Module", "Orders.App: Orders.Module", "Orders.Infra: Orders.Module",
        ]);

        fixture.Write("Catalog.App/Catalog.App.csproj", Fixture.Project(body: References("Common", "Orders.Infra")));
        var changed = await TestSupport.RunToolAsync(fixture.Root, ["check", .. input]);

        await Assert.That(changed.ExitCode).IsEqualTo(0).Because(changed.Output + changed.Error);
        await Assert.That(changed.Output).Contains("Orders.Infra: only Orders.Module used it, and Catalog.Module uses it now; Legacy comes with it.").And.Contains("  - `Catalog.App/Catalog.App.csproj:8`");
    }
}
