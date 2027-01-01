using FusionModules.Tool.Modularize;
using static FusionModules.Tool.Tests.Code;

namespace FusionModules.Tool.Tests;

/// <summary>
/// The steps to a variant: what a plan in prose left out is a field a step
/// carries — the validation and the activation, the project in the solution, the declarations with their lines, the
/// scans, MVC, the tests, the namespace MOD0004 needs — and the steps come in an order in which what a module names exists.
/// </summary>
public class StepsTests
{
    private static (string File, string Source)[] Features(params (string File, string Source)[] more) =>
    [
        ("Program.cs", "using Microsoft.Extensions.DependencyInjection; return;"),
        ("Orders/OrdersController.cs", "namespace App.Orders; public class OrdersController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => new OrderService().Run(); }"),
        ("Orders/OrderService.cs", "namespace App.Orders; public class OrderService { public string Run() => App.Core.Clock.Now(); }"),
        ("Billing/BillingController.cs", "namespace App.Billing; public class BillingController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => new Invoices().Run(); }"),
        ("Billing/Invoices.cs", "namespace App.Billing; public class Invoices { public string Run() => App.Core.Clock.Now(); }"),
        ("Core/Clock.cs", "namespace App.Core; public static class Clock { public static string Now() => \"now\"; }"),
        .. more,
    ];

    /// <summary>The features with these files in place of theirs of the same name, and the new ones added.</summary>
    private static (string File, string Source)[] With(params (string File, string Source)[] files) =>
        [.. Features().Where(f => files.All(n => n.File != f.File)), .. files];

    private static (ConstructionFacts Facts, Variant Variant, VariantMeasures Measures, List<Step> Steps) StepsOf(params Project[] projects) =>
        StepsIn(new Repository(), projects);

    private static (ConstructionFacts Facts, Variant Variant, VariantMeasures Measures, List<Step> Steps) StepsIn(Repository repository, params Project[] projects)
    {
        var (facts, variant, measures, plan) = PlanOf(repository, projects);
        return (facts, variant, measures, plan.Steps);
    }

    private static (ConstructionFacts Facts, Variant Variant, VariantMeasures Measures, StepPlan Plan) PlanOf(Repository repository, params Project[] projects)
    {
        var facts = Construction.Facts(Analyze(projects), new ConstructionOptions());
        var variant = Construction.Merge(facts, "merge").First();
        var measures = Measures.Of(facts, variant);
        return (facts, variant, measures, Steps.Of(facts, variant, measures, PhaseOnes.Of(facts, host: null), repository));
    }

    [Test]
    public async Task WithoutModules_TheFirstStepIntroducesFusionModules_AndMovesNothing()
    {
        var (_, _, measures, steps) = StepsOf(Program("App", [], Features()));

        var introduce = steps[0];
        await Assert.That(introduce.Kind).IsEqualTo("introduce");
        await Assert.That(introduce.Edits.Select(e => $"{e.Do} {e.Project} {e.Rule}")).IsEquivalentTo(["package App ", "validate App MOD0012"]);
        // ValidateModules is an extension on the builder (README): the step must not send the reader to the app.
        await Assert.That(introduce.Edits.Single(e => e.Do == "validate").Text).StartsWith("builder.ValidateModules() on the host's builder, before Build()");
        await Assert.That(introduce.Verify.MovedAfter).IsEqualTo(measures.Moved);
    }

    [Test]
    public async Task AHostWithThePackageAndTheValidation_IsNotIntroducedAgain()
    {
        // A run after the first step: the host references FusionModules and calls ValidateModules.
        var host = Program("App", [], Features(("Program.cs", "using Microsoft.Extensions.DependencyInjection; object builder = new(); Hosting.ValidateModules(builder); static class Hosting { public static object ValidateModules(object b) => b; }"))[1..]) with { Packages = ["FusionModules/0.5.0"] };
        var (_, _, _, steps) = StepsOf(host);

        await Assert.That(steps.Any(s => s.Kind == "introduce")).IsFalse();

        // With the package only, the step asks for the validation alone.
        var packaged = Program("App", [], Features()) with { Packages = ["FusionModules/0.5.0"] };
        var introduce = StepsOf(packaged).Steps[0];
        await Assert.That(introduce.Edits.Select(e => e.Do)).IsEquivalentTo(["validate"]);
    }

    [Test]
    public async Task AHostOnAFrameworkFusionModulesDoesNotTarget_IsRetargetedFirst_AndANewModuleIsNet8()
    {
        // MyWarehouse: net6.0 everywhere; FusionModules 0.5.0 targets net8.0 and later.
        var host = Program("App", [], Features()) with { Frameworks = ["net6.0"] };
        var tests = Library("App.Tests", ["App"], ("AppTests.cs", "public class AppTests { public string Run() => new App.Orders.OrderService().Run(); }"));
        var (_, _, _, steps) = StepsOf(host, tests);

        await Assert.That(steps[0].Kind).IsEqualTo("framework");
        var edit = steps[0].Edits.Single();
        await Assert.That($"{edit.Do} {edit.Project} {edit.Text}").IsEqualTo("framework App TargetFramework net6.0 → net8.0");
        await Assert.That(edit.Items!).IsEquivalentTo(["App.Tests"]);
        await Assert.That(steps[1].Kind).IsEqualTo("introduce");
        var created = steps.SelectMany(s => s.Edits).Where(e => e.Do == "create-project" && e.Text!.Contains("Sdk.Web", StringComparison.Ordinal)).ToList();
        await Assert.That(created).IsNotEmpty();
        await Assert.That(created.All(e => e.Text!.Contains("TargetFramework net8.0", StringComparison.Ordinal))).IsTrue();
        // The moved code compiles on net8.0 now: its new nullable warnings are the step's to fix (MyWarehouse: UserService, CS8601).
        await Assert.That(steps.First(s => s.Kind == "module").Unknown.Any(u => u.StartsWith("the moved code compiles on the module's newer framework", StringComparison.Ordinal))).IsTrue();
        await Assert.That(steps.Select(s => s.Order)).IsEquivalentTo(Enumerable.Range(1, steps.Count), TUnit.Assertions.Enums.CollectionOrdering.Matching);

        // A project on the old framework that references a raised one moves too: NU1201 otherwise (MyWarehouse: Application,
        // SampleData and Application.UnitTests reference Domain).
        var admin = Library("App.Admin", ["App"], ("Admin.cs", "public class Admin { public string Run() => App.Core.Clock.Now(); }")) with { Frameworks = ["net6.0"] };
        var (_, _, _, closed) = StepsOf(host, admin);
        var follows = closed[0].Edits.Single(e => e.Project == "App.Admin");
        await Assert.That(follows.Why!).StartsWith("it references App, which moves to net8.0 in this step: NU1201 otherwise");

        // AutoMapper below 12.0.1 builds on net8.0 and maps nothing at run time (MyWarehouse in Docker: 22 of 35 integration tests).
        var (_, _, _, mapped) = StepsOf(host with { Packages = ["AutoMapper.Extensions.Microsoft.DependencyInjection/11.0.0"] });
        var raise = mapped[0].Edits.Single(e => e.Do == "package");
        await Assert.That($"{raise.Project} {raise.Text}").IsEqualTo("App <PackageReference Include=\"AutoMapper.Extensions.Microsoft.DependencyInjection\" Version=\"12.0.1\" />");

        // On net8.0 there is nothing to retarget.
        var (_, _, _, current) = StepsOf(Program("App", [], Features()) with { Frameworks = ["net8.0"] });
        await Assert.That(current.Any(s => s.Kind == "framework")).IsFalse();
    }

    [Test]
    public async Task ARepositoryRaisingEveryDiagnosticToError_KeepsTheInfoRulesSuggestions()
    {
        // fitnet chapter 2's .editorconfig: MOD0015 and MOD0016 became errors.
        var lines = Repository.RaisedLines("root = true\n[*.cs]\ndotnet_analyzer_diagnostic.severity = error\ndotnet_diagnostic.CA1000.severity = none\n").ToList();
        await Assert.That(lines).IsEquivalentTo(["dotnet_analyzer_diagnostic.severity = error"]);

        var (_, _, _, steps) = StepsIn(new Repository { RaisedToError = [".editorconfig: dotnet_analyzer_diagnostic.severity = error"] }, Program("App", [], Features()));
        var edit = steps[0].Edits.Single(e => e.Do == "severity");
        await Assert.That(edit.Path).IsEqualTo(".editorconfig");
        await Assert.That(edit.Items!).IsEquivalentTo(["dotnet_diagnostic.MOD0015.severity = suggestion", "dotnet_diagnostic.MOD0016.severity = suggestion"]);

        // Without it, no such edit.
        await Assert.That(StepsOf(Program("App", [], Features())).Steps[0].Edits.Any(e => e.Do == "severity")).IsFalse();
    }

    [Test]
    public async Task WhatNoEntryReachesAndNamesOnlyAModulesTypes_MovesWithIt()
    {
        // fitnet chapter 2 and MyWarehouse: validators found by a scan, registrations and migrations were left behind.
        var (_, _, _, steps) = StepsOf(Program("App", [], Features(
            ("Orders/OrderServiceValidator.cs", "namespace App.Orders; public class OrderServiceValidator : FluentValidation.AbstractValidator<OrderService> { }"),
            ("Orders/OrdersSetup.cs", "namespace App.Orders; public static class OrdersSetup { public static Microsoft.Extensions.DependencyInjection.IServiceCollection AddOrders(this Microsoft.Extensions.DependencyInjection.IServiceCollection s) => s; static OrderService Make() => new(); }"),
            ("Both.cs", "namespace App; public static class Both { static object Make() => new App.Orders.OrderService().Run() + new App.Billing.Invoices().Run(); }"))));

        var orders = steps.Single(s => s.Edits.Any(e => e.Do == "move" && e.File == "Orders/OrdersController.cs"));
        var moved = orders.Edits.Where(e => e.Do == "move").ToList();
        await Assert.That(moved.Single(e => e.File == "Orders/OrderServiceValidator.cs").Text!).StartsWith("validator: no entry reaches it");
        await Assert.That(moved.Single(e => e.File == "Orders/OrdersSetup.cs").Text!).StartsWith("registration: no entry reaches it");
        // A type that names two modules' types belongs to neither.
        await Assert.That(steps.SelectMany(s => s.Edits).Any(e => e.File == "Both.cs")).IsFalse();
    }

    [Test]
    public async Task AConstantsHolderReadByTwoFeatures_IsShared()
    {
        // fitnet chapter 2: ApiPaths is read by the constants of the features' paths, which only the registrations read (MapGet's
        // argument): no walk reaches them, and ApiPaths moved with the one feature that read it in an endpoint's body.
        var (facts, variant, _, _) = StepsOf(Program("App", [], [
            ("Program.cs", "var app = Microsoft.AspNetCore.Builder.WebApplication.Create(); App.Orders.OrdersEndpoints.Map(app); App.Billing.BillingEndpoints.Map(app);"),
            ("Paths.cs", "namespace App; public static class Paths { public const string Root = \"/api\"; }"),
            ("Orders/OrdersPaths.cs", "namespace App.Orders; public static class OrdersPaths { public const string All = Paths.Root + \"/orders\"; }"),
            ("Orders/OrdersEndpoints.cs", "namespace App.Orders; public static class OrdersEndpoints { public static void Map(Microsoft.AspNetCore.Builder.WebApplication app) => Microsoft.AspNetCore.Builder.EndpointRouteBuilderExtensions.MapGet(app, OrdersPaths.All, () => new OrderService().Run() + Paths.Root); }"),
            ("Orders/OrderService.cs", "namespace App.Orders; public class OrderService { public string Run() => \"orders\"; }"),
            ("Billing/BillingPaths.cs", "namespace App.Billing; public static class BillingPaths { public const string All = Paths.Root + \"/billing\"; }"),
            ("Billing/BillingEndpoints.cs", "namespace App.Billing; public static class BillingEndpoints { public static void Map(Microsoft.AspNetCore.Builder.WebApplication app) => Microsoft.AspNetCore.Builder.EndpointRouteBuilderExtensions.MapGet(app, BillingPaths.All, () => new Invoices().Run()); }"),
            ("Billing/Invoices.cs", "namespace App.Billing; public class Invoices { public string Run() => \"billing\"; }"),
        ]));

        var paths = facts.Graph.Node("App.Paths");
        await Assert.That(facts.FunctionsOf[paths].Count).IsGreaterThan(1);
        await Assert.That(variant.Modules[variant.Of[paths]].Kind).IsNotEqualTo("vertical");
    }

    [Test]
    public async Task WhatAnotherModuleNames_GoesToTheContractLibrary_WithItsPublicFace_AndTheRestIsInternal()
    {
        // MyWarehouse and fitnet chapter 2: "→ contract" named no library, and MOD0001 found more public types than the steps listed.
        var (_, _, _, steps) = StepsOf(Program("App", [], With(
            ("Orders/OrderService.cs", "namespace App.Orders; public class OrderService { public string Run() => App.Core.Clock.Now() + Find().Id; public OrderDto Find() => new(); }"),
            ("Orders/OrderDto.cs", "namespace App.Orders; public class OrderDto { public int Id { get; set; } }"),
            // Billing names the orders' service in a declaration only: no walk of Billing reaches it, and it stays the orders'.
            ("Billing/Invoices.cs", "namespace App.Billing; public class Invoices { public App.Orders.OrderService? Source { get; set; } public string Run() => App.Core.Clock.Now(); }"))));

        var contracts = steps.Single(s => s.Kind == "contracts");
        var library = contracts.Edits.Single(e => e.Do == "create-project").Project!;
        await Assert.That(library).IsEqualTo("App.Contracts");
        // The contracts step moves them itself: a module step that moved them left the library empty until then.
        var moves = contracts.Edits.Where(e => e.Do == "move").ToList();
        await Assert.That(moves.Select(e => $"{e.File} {e.To}")).IsEquivalentTo(["Orders/OrderDto.cs App.Contracts", "Orders/OrderService.cs App.Contracts"]);
        await Assert.That(moves.Single(e => e.File == "Orders/OrderDto.cs").Text!).Contains("named by the contract App.Orders.OrderService");
        await Assert.That(steps.IndexOf(contracts)).IsLessThan(steps.FindIndex(s => s.Kind == "module"));

        var orders = steps.Single(s => s.Edits.Any(e => e.Do == "move" && e.File == "Orders/OrdersController.cs"));
        await Assert.That(orders.Edits.Any(e => e.File == "Orders/OrderService.cs")).IsFalse();
        // The contracts' code names the clock: the library it goes to comes first, and the contracts reference it.
        var core = steps.FindIndex(s => s.Kind == "library");
        await Assert.That(core).IsLessThan(steps.IndexOf(contracts));
        await Assert.That(contracts.Edits.Any(e => e.Do == "reference" && e.Project == library && e.To == "App.Core")).IsTrue();
        await Assert.That(orders.Edits.Single(e => e.Do == "internal").Items!).IsEquivalentTo(["App.Orders.OrdersController"]);
        var billing = steps.Single(s => s.Edits.Any(e => e.Do == "move" && e.File == "Billing/Invoices.cs"));
        await Assert.That(billing.Edits.Any(e => e.Do == "reference" && e.To == library)).IsTrue();
        await Assert.That(billing.Edits.Single(e => e.Do == "internal").Items!).IsEquivalentTo(["App.Billing.BillingController", "App.Billing.Invoices"]);
    }

    [Test]
    public async Task TheCallsThatRegisteredAModulesTypes_MoveIntoItsClass()
    {
        // fitnet chapter 2 (ModulesRegistry, AddDataAccess) and MyWarehouse (AddMyApplicationDependencies): the steps said only
        // "the registrations of its types", and what to do with the host's calls was guessed at every step.
        var (_, _, _, steps) = StepsOf(Program("App", [], [
            ("Program.cs", """
                var app = Microsoft.AspNetCore.Builder.WebApplication.Create();
                Microsoft.Extensions.DependencyInjection.IServiceCollection services = null!;
                App.Orders.OrdersSetup.AddOrders(services);
                App.Orders.OrdersSetup.AddOrdersSettings(null!);
                App.Orders.OrdersEndpoints.MapOrders(app);
                App.Orders.OrdersEndpoints.RegisterOrders(app);
                App.Billing.BillingEndpoints.MapBilling(app);
                _ = App.Orders.OrderService.Register("first");
                """),
            ("Config/IConfigurationBuilder.cs", "namespace Microsoft.Extensions.Configuration; public interface IConfigurationBuilder { }"),
            ("Orders/OrdersSetup.cs", "namespace App.Orders; public static class OrdersSetup { public static Microsoft.Extensions.DependencyInjection.IServiceCollection AddOrders(Microsoft.Extensions.DependencyInjection.IServiceCollection s) => s; public static Microsoft.Extensions.Configuration.IConfigurationBuilder AddOrdersSettings(this Microsoft.Extensions.Configuration.IConfigurationBuilder c) => c; static OrderService Make() => new(); }"),
            ("Orders/OrdersEndpoints.cs", "namespace App.Orders; public static class OrdersEndpoints { public static void RegisterOrders(Microsoft.AspNetCore.Builder.WebApplication app) { } public static void MapOrders(Microsoft.AspNetCore.Builder.WebApplication app) => Microsoft.AspNetCore.Builder.EndpointRouteBuilderExtensions.MapGet(app, \"/orders\", () => new OrderService().Run()); }"),
            ("Orders/OrderService.cs", "namespace App.Orders; public class OrderService { public string Run() => \"orders\"; public static OrderService Register(string name) => new(); }"),
            ("Billing/BillingEndpoints.cs", "namespace App.Billing; public static class BillingEndpoints { public static void MapBilling(Microsoft.AspNetCore.Builder.WebApplication app) => Microsoft.AspNetCore.Builder.EndpointRouteBuilderExtensions.MapGet(app, \"/billing\", () => new Invoices().Run()); }"),
            ("Billing/Invoices.cs", "namespace App.Billing; public class Invoices { public string Run() => \"billing\"; }"),
        ]));

        var orders = steps.Single(s => s.Edits.Any(e => e.Do == "move" && e.File == "Orders/OrdersSetup.cs"));
        var calls = orders.Edits.Where(e => e.Do == "registration").ToList();
        await Assert.That(calls.Select(c => $"{c.Project} {c.File}:{c.Lines![0]} {c.Text}")).IsEquivalentTo([
            "App Program.cs:3 App.Orders.OrdersSetup.AddOrders(services)",
            "App Program.cs:4 App.Orders.OrdersSetup.AddOrdersSettings(null!)",
            "App Program.cs:5 App.Orders.OrdersEndpoints.MapOrders(app)",
            "App Program.cs:6 App.Orders.OrdersEndpoints.RegisterOrders(app)",
        ]);
        await Assert.That(calls[0].Why!).StartsWith("into Module.ConfigureServices — on builder.Services");
        // A configuration source goes where the host's configuration is built: ConfigureAppConfiguration, not ConfigureServices.
        await Assert.That(calls[1].Why!).StartsWith("into Module.ConfigureAppConfiguration");
        await Assert.That(calls[2].Why!).StartsWith("into Module.Configure —");
        // Register… on the app is the pipeline's, and a factory named Register… is no registration (fitnet: app.RegisterPasses, Pass.Register).
        await Assert.That(calls[3].Why!).StartsWith("into Module.Configure —");
        await Assert.That(orders.Edits.Single(e => e.Do == "module-class").Text!).Contains("UseAuthentication and UseAuthorization stay in the host");
        // A registration call is not a use: the endpoints' class is no contract. What the program calls besides is one, or it becomes
        // internal with the host still calling it.
        await Assert.That(steps.Single(s => s.Kind == "contracts").Edits.Where(e => e.Do == "move").Select(e => e.File!)).IsEquivalentTo(["Orders/OrderService.cs"]);
    }

    [Test]
    public async Task TestHostsAreToldToNameTheModule_AndItsEnabledChecksStayInIt()
    {
        // MyWarehouse's TestHost calls Startup.ConfigureServices by hand, fitnet's factory names no hosting startup, and fitnet's
        // modules check Modules:X:Enabled: each step's executor guessed whether the tests would still see the module.
        var (_, _, _, steps) = StepsOf(
            Program("App", [], With(
                ("Startup.cs", "namespace App; public class Startup { public void ConfigureServices(object services) { } }"),
                ("Orders/OrderService.cs", "namespace App.Orders; public class OrderService { public string Run() => IsModuleEnabled(\"Orders\") ? App.Core.Clock.Now() : \"\"; static bool IsModuleEnabled(string module) => module.Length > 0; }"))),
            Library("App.Tests", ["App"],
                ("Factory.cs", "namespace Microsoft.AspNetCore.Mvc.Testing { public class WebApplicationFactory<T> where T : class { } }"),
                ("ApiFactory.cs", "namespace App.Tests; public class ApiFactory : Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<App.Startup> { }"),
                ("TestHost.cs", "namespace App.Tests; public static class TestHost { public static void Create() => new App.Startup().ConfigureServices(new object()); }")));

        var orders = steps.Single(s => s.Edits.Any(e => e.Do == "move" && e.File == "Orders/OrderService.cs"));
        var hosts = orders.Edits.Where(e => e.Do == "test-host").ToList();
        await Assert.That(hosts.Select(h => $"{h.Project} {h.File}:{h.Lines![0]} {h.Type}")).IsEquivalentTo(["App.Tests ApiFactory.cs:1 ApiFactory", "App.Tests TestHost.cs:1 Startup"]);
        // A factory of its own names the module by the setting; one call by hand repeats the calls the module now makes.
        await Assert.That(hosts[0].Text!).StartsWith("name App.Orders: builder.UseSetting(WebHostDefaults.HostingStartupAssembliesKey");
        await Assert.That(hosts[1].Text!).Contains("runs no hosting startup");
        await Assert.That(hosts[1].Text!).Contains("call the same here, right after it");
        await Assert.That(orders.Edits.Single(e => e.Do == "flag").Items!).IsEquivalentTo(["App.Orders.OrderService:1 IsModuleEnabled(\"Orders\")"]);
        // A library is not activated: its steps have no test host to change.
        await Assert.That(steps.Where(s => s.Kind == "library").SelectMany(s => s.Edits).Any(e => e.Do == "test-host")).IsFalse();
    }

    [Test]
    public async Task TheInversionComesBeforeTheStepsThatMoveItsTypes()
    {
        // MyWarehouse: the invert step came last, after the steps that had already split the shared code from the vertical it named.
        var (_, _, _, steps) = StepsOf(Program("App", [], With(
            ("Core/Clock.cs", "namespace App.Core; public static class Clock { public static string Now() => nameof(App.Orders.OrdersController); }"))));

        var invert = steps.FindIndex(s => s.Kind == "invert");
        await Assert.That(invert).IsGreaterThanOrEqualTo(0);
        var edit = steps[invert].Edits.Single();
        await Assert.That($"{edit.Project} {edit.Type} → {edit.To}").IsEqualTo("App App.Core.Clock → App.Orders.OrdersController");
        // The clock leaves App for a library of its own: the interface goes with it, and the step says where (kind 8).
        await Assert.That(edit.Text!).Contains("the file moves to App.Core in its step, the interface with it");
        await Assert.That(invert).IsLessThan(steps.FindIndex(s => s.Kind == "library"));
        // Nothing else moves: the library still comes before every module that uses it.
        await Assert.That(steps.FindIndex(s => s.Kind == "library")).IsLessThan(steps.FindIndex(s => s.Kind == "module"));
        await Assert.That(invert).IsLessThan(steps.FindIndex(s => s.Edits.Any(e => e.File == "Orders/OrdersController.cs")));
        await Assert.That(steps.Select(s => s.Order)).IsEquivalentTo(Enumerable.Range(1, steps.Count));
        await Assert.That(steps.Last(s => s.Kind is "module" or "library").Verify.MovedAfter).IsEqualTo(0);
    }

    [Test]
    public async Task AnExistingProjectAnotherUses_IsMadeAModuleAfterTheOther()
    {
        // fitnet chapter 2: the project a consumer used became a module first, and the consumer, still a plain library, hit MOD0005.
        var controller = "public class {0}Controller : Microsoft.AspNetCore.Mvc.ControllerBase {{ public string Get() => new {0}Service().Run(); }}";
        var (_, _, _, steps) = StepsOf(
            Library("Orders", [],
                ("OrdersController.cs", "namespace Orders; " + string.Format(System.Globalization.CultureInfo.InvariantCulture, controller, "Orders")),
                ("OrdersService.cs", "namespace Orders; public class OrdersService { public string Run() => new OrderBook().Count() + new OrderLines().Count(); }"),
                ("OrderBook.cs", "namespace Orders; public class OrderBook { public string Count() => \"1\"; }"),
                ("OrderLines.cs", "namespace Orders; public class OrderLines { public string Count() => \"2\"; }"),
                ("OrderId.cs", "namespace Orders; public record OrderId(int Value);")),
            Library("Billing", ["Orders"],
                ("BillingController.cs", "namespace Billing; " + string.Format(System.Globalization.CultureInfo.InvariantCulture, controller, "Billing")),
                ("BillingService.cs", "namespace Billing; public class BillingService { public global::Orders.OrderId? For { get; set; } public string Run() => \"billing\"; }")),
            Program("App", ["Orders", "Billing"], ("Program.cs", "return;")));

        var orders = steps.FindIndex(s => s.Kind == "module" && s.Title.Contains(": Orders,", StringComparison.Ordinal));
        var billing = steps.FindIndex(s => s.Kind == "module" && s.Title.Contains(": Billing,", StringComparison.Ordinal));
        await Assert.That(orders).IsGreaterThanOrEqualTo(0);
        await Assert.That(billing).IsGreaterThanOrEqualTo(0);
        await Assert.That(billing).IsLessThan(orders);
    }

    [Test]
    public async Task UnreachedCodeNamingSharedCodeToo_TravelsWithTheVertical_AndCodeInAModulesProjectIsNoUserOfIt()
    {
        // MyWarehouse: the validators name the domain's invariants as well as their command, and each command went to the contract
        // library; Infrastructure's own Startup, which no entry reaches, sent Infrastructure's repositories there too.
        var (_, _, _, steps) = StepsOf(Program("App", [], With(
            ("Orders/OrderServiceValidator.cs", "namespace App.Orders; public class OrderServiceValidator { public string Check(OrderService s) => App.Core.Clock.Now(); }"))));
        var orders = steps.Single(s => s.Edits.Any(e => e.Do == "move" && e.File == "Orders/OrderService.cs"));
        await Assert.That(orders.Edits.Single(e => e.File == "Orders/OrderServiceValidator.cs").To).IsEqualTo(orders.Edits.Single(e => e.File == "Orders/OrderService.cs").To);
        await Assert.That(steps.Any(s => s.Kind == "contracts")).IsFalse();

        var (_, _, _, existing) = StepsOf(
            Library("Billing", [],
                ("BillingController.cs", "namespace Billing; public class BillingController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => new BillingService().Run(); }"),
                ("BillingService.cs", "namespace Billing; public class BillingService { public string Run() => \"billing\"; }")),
            Library("Orders", ["Billing"],
                ("OrdersController.cs", "namespace Orders; public class OrdersController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => new OrdersService().Run(); }"),
                ("OrdersService.cs", "namespace Orders; public class OrdersService { public string Run() => \"orders\"; }"),
                ("OrdersStartup.cs", "namespace Orders; public static class OrdersStartup { public static object[] Parts() => [typeof(OrdersService), typeof(global::Billing.BillingService)]; }")),
            Program("App", ["Orders", "Billing"], ("Program.cs", "return;")));
        var moves = existing.Single(s => s.Kind == "contracts").Edits.Where(e => e.Do == "move").Select(e => e.File!).ToList();
        await Assert.That(moves).IsEquivalentTo(["BillingService.cs"]);
    }

    [Test]
    public async Task OnlyTheTestProjectsThatNameAMovedType_AreToldToReferenceIt()
    {
        // fitnet chapter 2: nine test projects were told to reference the contracts module, because they referenced the assembly a
        // moved type came from; one of them names it.
        var (_, _, _, steps) = StepsOf(
            Program("App", [], Features()),
            Library("Orders.Tests", ["App"], ("OrderServiceTests.cs", "namespace Orders.Tests; public class OrderServiceTests { public string Run() => new App.Orders.OrderService().Run(); }")),
            Library("Clock.Tests", ["App"], ("ClockTests.cs", "namespace Clock.Tests; public class ClockTests { public string Run() => App.Core.Clock.Now(); }")));

        var orders = steps.Single(s => s.Edits.Any(e => e.Do == "move" && e.File == "Orders/OrderService.cs"));
        var tests = orders.Edits.Where(e => e.Do == "tests").ToList();
        await Assert.That(tests.Select(t => t.Project!)).IsEquivalentTo(["Orders.Tests"]);
        await Assert.That(tests[0].Items!).IsEquivalentTo(["App.Orders.OrderService"]);
        // MOD0001 makes them internal: the test project sees them by InternalsVisibleTo.
        await Assert.That(tests[0].Text!).Contains("<InternalsVisibleTo Include=\"Orders.Tests\" />");
    }

    [Test]
    [Arguments("0.5.1-preview.0.68", "0.5.0")]
    [Arguments("0.6.0", "0.6.0")]
    [Arguments("0.6.0-rc.1", "0.6.0-rc.1")]
    [Arguments("0.6.0-preview.0.3", "0.6.0-preview.0.3")]
    public async Task ThePackageIsTheToolsRelease(string tool, string package)
    {
        // Both executors had to pick a FusionModules version: the step named none.
        await Assert.That(Steps.PackageVersion(tool)).IsEqualTo(package);
    }

    [Test]
    public async Task LibrariesComeFirst_AndTheLastStepLeavesNothingToMove()
    {
        var (_, _, measures, steps) = StepsOf(Program("App", [], Features()));

        var kinds = steps.Skip(1).Select(s => s.Kind).ToList();
        await Assert.That(kinds.IndexOf("module")).IsGreaterThan(kinds.LastIndexOf("library"));
        await Assert.That(steps.Last(s => s.Kind is "module" or "library").Verify.MovedAfter).IsEqualTo(0);
        await Assert.That(measures.Moved).IsGreaterThan(0);
    }

    [Test]
    public async Task ANewModule_IsAProjectInTheSolution_ReferencedActivatedAndWithItsControllersFound()
    {
        var (_, _, _, steps) = StepsOf(Program("App", [], Features()));

        var module = steps.First(s => s.Kind == "module" && s.Edits.Any(e => e.Do == "create-project"));
        var project = module.Edits.Single(e => e.Do == "create-project").Project!;
        await Assert.That(module.Edits.Select(e => e.Do)).Contains("add-to-solution");
        await Assert.That(module.Edits.Single(e => e.Do == "add-to-solution").Text).IsEqualTo($"dotnet sln Code.slnx add --include-references false src/{project}/{project}.csproj");
        // One way, and the hand edit of the .slnx where the command fails (kind 10).
        await Assert.That(module.Edits.Single(e => e.Do == "add-to-solution").Why!).Contains($"add <Project Path=\"src/{project}/{project}.csproj\" />");
        await Assert.That(module.Edits.Single(e => e.Do == "module-class").Text).Contains("app.UseEndpoints");
        var reference = module.Edits.Single(e => e.Do == "host-reference");
        await Assert.That($"{reference.Project} {reference.To} {reference.Rule}").IsEqualTo($"App {project} MOD0004");
        await Assert.That(module.Edits.Single(e => e.Do == "activate").Text).IsEqualTo(project);
        await Assert.That(module.Edits.Single(e => e.Do == "mvc").Text).Contains("AllowInternalControllers()");
        // AllowInternalControllers is FusionModules' extension: the Module's file imports it (CS1061 on MyWarehouse).
        await Assert.That(module.Edits.Single(e => e.Do == "mvc").Text).Contains("using FusionModules;");
        // A project not restored has no packages to read: the step says so rather than list none.
        await Assert.That(module.Unknown).Contains("the packages: App is not restored (no obj/project.assets.json), so the packages its moved code needs are not listed — restore the solution and run modularize again");
        // The entries that must still answer after the step: compare's endpoints.
        await Assert.That(module.Verify.Entries).IsNotEmpty();
    }

    [Test]
    public async Task AFileWithOneTypeMovesWhole_AndAFileWithOthersMovesByDeclarationLines()
    {
        var (_, _, _, steps) = StepsOf(Program("App", [], Features(
            ("Orders/OrdersController.cs", "namespace App.Orders; public class OrdersController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => new OrderService().Run() + new OrderNumber().Next(); }"),
            ("Orders/Shared.cs", """
                namespace App.Orders;
                public class OrderNumber { public string Next() => App.Core.Clock.Now(); }

                public class StaysBehind { }
                """)).Skip(1).Where((f, i) => f.File != "Orders/OrdersController.cs" || f.Source.Contains("OrderNumber", StringComparison.Ordinal)).Prepend(("Program.cs", "return;")).ToArray()));

        var moves = steps.SelectMany(s => s.Edits).Where(e => e.Do == "move").ToList();
        await Assert.That(moves.Any(e => e.File == "Orders/OrderService.cs" && e.Type is null && e.Lines is null)).IsTrue();
        // StaysBehind is reached by no entry: OrderNumber moves alone, by its lines, and the file stays.
        var split = moves.Where(e => e.File == "Orders/Shared.cs").ToList();
        await Assert.That(split.Count).IsEqualTo(1);
        await Assert.That(split[0].Type).IsEqualTo("App.Orders.OrderNumber");
        await Assert.That(split[0].Lines!).IsEquivalentTo([2, 2]);
    }

    [Test]
    public async Task AValidatorScanOfTheSourceProject_IsAScanEditOfTheModule()
    {
        var (_, _, _, steps) = StepsOf(Program("App", [], Features(
            ("Program.cs", "using Microsoft.Extensions.DependencyInjection; IServiceCollection services = null!; services.AddValidatorsFromAssemblyContaining<App.Orders.OrderValidator>();"),
            ("Orders/OrderValidator.cs", "namespace App.Orders; public class OrderValidator : FluentValidation.AbstractValidator<OrderService> { }"),
            // A validator only the scan finds is reached by no entry: here the service names it, so it travels with its function.
            ("Orders/OrderService.cs", "namespace App.Orders; public class OrderService { public string Run() => App.Core.Clock.Now() + nameof(OrderValidator); }"))[1..].Where(f => f.File != "Orders/OrderService.cs" || f.Source.Contains("OrderValidator", StringComparison.Ordinal)).ToArray()));

        var scans = steps.SelectMany(s => s.Edits).Where(e => e.Do == "scan").ToList();
        await Assert.That(scans.Count).IsEqualTo(1);
        // The call as it compiles: a ...Containing scan takes the module's class as its type argument, not an assembly.
        await Assert.That(scans[0].Text).IsEqualTo("AddValidatorsFromAssemblyContaining<Module>(includeInternalTypes: true)");
        await Assert.That(scans[0].Why!).Contains("includeInternalTypes: MOD0001 makes them internal");
        await Assert.That(scans[0].Items!).Contains("App.Orders.OrderValidator");
    }

    [Test]
    public async Task AModuleExtensionOfANameTheHostCalls_InANamespaceItImports_MovesToTheModulesNamespace()
    {
        // Defect 5: the extension method would be a candidate of the host's call, and MOD0004 would fail the host.
        var (_, _, _, steps) = StepsOf(Program("App", [], Features(
            ("Program.cs", "using Microsoft.Extensions.DependencyInjection; IServiceCollection services = null!; services.AddFeature(); namespace Microsoft.Extensions.DependencyInjection { public static class HostSetup { public static IServiceCollection AddFeature(this IServiceCollection s) => s; } }"),
            ("Orders/OrdersSetup.cs", "namespace Microsoft.Extensions.DependencyInjection; public static class OrdersSetup { public static IServiceCollection AddFeature(this IServiceCollection s, int orders) => s; }"),
            // The orders' service names its setup, so the setup goes with the orders.
            ("Orders/OrderService.cs", "namespace App.Orders; public class OrderService { public string Run() => App.Core.Clock.Now() + nameof(Microsoft.Extensions.DependencyInjection.OrdersSetup); }"))[1..].Where(f => f.File != "Orders/OrderService.cs" || f.Source.Contains("OrdersSetup", StringComparison.Ordinal)).ToArray()));

        var edit = steps.SelectMany(s => s.Edits).Single(e => e.Do == "namespace");
        await Assert.That(edit.Type).IsEqualTo("Microsoft.Extensions.DependencyInjection.OrdersSetup");
        await Assert.That(edit.Rule).IsEqualTo("MOD0004");
        await Assert.That(edit.Items!.Single()).StartsWith("AddFeature: App calls");
    }

    /// <summary>A host with the orders' and billing's controllers, referencing the libraries named, and these files besides.</summary>
    private static Project Shop(string[] references, params (string File, string Source)[] files) => Program("App", references,
        [("Program.cs", "return;"),
         ("Orders/OrdersController.cs", "namespace App.Orders; public class OrdersController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => new OrderService().Run(); }"),
         ("Billing/BillingController.cs", "namespace App.Billing; public class BillingController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => new Invoices().Run(); }"),
         .. files]);

    [Test]
    public async Task EntitiesAndContextsAreNoContracts_TheirLibraryStaysOneUntilTheDecision()
    {
        // MyWarehouse: ApplicationDbContext and the entities went to the contract library, which then named the application's services
        // and the infrastructure's converters — a cycle of references. Whose data it is, is the person's decision. The library stays
        // where it is: a step that moved nothing into it and edited nothing was no step (MyWarehouse had two), its decision stays.
        var (_, variant, _, plan) = PlanOf(new Repository(),
            Library("Data", [], ("Shop.cs", "namespace Data; public class Order { public int Id { get; set; } } public class ShopContext : Microsoft.EntityFrameworkCore.DbContext { public Microsoft.EntityFrameworkCore.DbSet<Order> Orders => Set<Order>(); }")),
            Shop(["Data"],
                ("Orders/OrderService.cs", "namespace App.Orders; public class OrderService { public string Run() => new Data.ShopContext().Orders.ToList().Count.ToString(); }"),
                ("Billing/Invoices.cs", "namespace App.Billing; public class Invoices { public string Run() => new Data.ShopContext().Orders.Find(1)?.Id.ToString() ?? \"\"; }")));

        var steps = plan.Steps;
        await Assert.That(steps.Any(s => s.Kind == "contracts")).IsFalse();
        await Assert.That(steps.SelectMany(s => s.Edits).Any(e => e.Project == "Data" && e.Do == "move")).IsFalse();
        await Assert.That(steps.Any(s => s.Title.StartsWith("[h] Data", StringComparison.Ordinal) || s.Title.Contains(": Data,", StringComparison.Ordinal))).IsFalse();
        await Assert.That(plan.Held.Select(m => variant.Modules[m].Name)).IsEquivalentTo(["[h] Data"]);
        await Assert.That(plan.Decisions.Any(d => d.StartsWith("hold-[h] Data: Data.ShopContext", StringComparison.Ordinal) && d.Contains("an EF Core context", StringComparison.Ordinal))).IsTrue();
        await Assert.That(steps.Where(s => s.Kind == "module").All(s => s.Edits.Any(e => e.Do == "reference" && e.To == "Data"))).IsTrue();
        await Assert.That(steps.Select(s => s.Order)).IsEquivalentTo(Enumerable.Range(1, steps.Count));
    }

    [Test]
    public async Task ATypeWhoseContractWouldCloseACycle_StaysInItsLibrary()
    {
        // MyWarehouse: InsufficientStockException names Domain, which names it; in the contracts it made Contracts ↔ Domain.
        var (_, _, _, steps) = StepsOf(
            Library("Domain", [],
                ("Stock.cs", "namespace Domain; public class Stock { public int Count { get; set; } public StockException? Last { get; set; } }"),
                ("StockException.cs", "namespace Domain; public class StockException : System.Exception { public Stock? Of { get; set; } }")),
            Shop(["Domain"],
                ("Orders/OrderService.cs", "namespace App.Orders; public class OrderService { public string Run() { var s = new Domain.Stock(); if (s.Count < 0) throw new Domain.StockException(); return s.Count.ToString(); } }"),
                ("Billing/Invoices.cs", "namespace App.Billing; public class Invoices { public Domain.StockException? Failed { get; set; } public string Run() => new Domain.Stock().Count.ToString(); }")));

        await Assert.That(steps.Any(s => s.Kind == "contracts")).IsFalse();
        var stays = steps.SelectMany(s => s.Edits).Single(e => e.Do == "stays");
        await Assert.That($"{stays.Type} {stays.Project}").IsEqualTo("Domain.StockException Domain");
        await Assert.That(stays.Why!).Contains("a cycle of references");
        await Assert.That(steps.SelectMany(s => s.Decisions).Any(d => d.StartsWith("stays-Domain.StockException", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    [Arguments("App.Contracts")]
    // The solution's own, named otherwise than a run would: MySolution.Contracts was made beside Shop.Contracts.
    [Arguments("Shared.Contracts")]
    public async Task AContractLibraryThatIsThere_IsUsed_NotMadeAgainNorAModule(string library)
    {
        // fitnet chapter 2 and MyWarehouse, run again after the contracts step: a second Contracts project was proposed.
        var (_, _, _, steps) = StepsOf(
            Library(library, [], ("Marker.cs", $"namespace {library}; public interface IMarker {{ }}")),
            Shop([library],
                ("Orders/OrderService.cs", "namespace App.Orders; public class OrderService { public string Run() => \"o\"; }"),
                ("Billing/Invoices.cs", "namespace App.Billing; public class Invoices { public App.Orders.OrderService? Source { get; set; } public string Run() => \"b\"; }")));

        var contracts = steps.Single(s => s.Kind == "contracts");
        await Assert.That(contracts.Edits.Any(e => e.Do is "create-project" or "add-to-solution")).IsFalse();
        await Assert.That(contracts.Edits.Single(e => e.Do == "move").To).IsEqualTo(library);
        await Assert.That(steps.SelectMany(s => s.Edits).Any(e => e.Do == "module-class" && e.Project == library)).IsFalse();
    }

    [Test]
    public async Task AMovedCallIsWrittenForTheModulesApi()
    {
        // MyWarehouse and fitnet chapter 2: a method that calls UseAuthentication, a method on WebApplication, an argument internal to
        // the host, a module flag checked by the caller, a migration's Designer, and nameof of the root namespace — each was guessed.
        var (_, _, _, steps) = StepsOf(Program("App", [],
            ("Program.cs", """
                var app = Microsoft.AspNetCore.Builder.WebApplication.Create();
                App.Orders.OrdersSetup.UseOrders(app);
                App.Orders.OrdersEndpoints.MapOrders(app, App.Modules.Orders);
                _ = nameof(App);
                """),
            ("Auth.cs", "public static class Auth { public static void UseAuthentication(object app) { } }"),
            ("Modules.cs", "namespace App; internal static class Modules { public const string Orders = \"Orders\"; }"),
            ("Orders/OrdersSetup.cs", "namespace App.Orders; public static class OrdersSetup { public static void UseOrders(Microsoft.AspNetCore.Builder.WebApplication app) { Auth.UseAuthentication(app); _ = new OrderService(); _ = new OrderLog(); } }"),
            ("Orders/OrdersEndpoints.cs", "namespace App.Orders; public static class OrdersEndpoints { public static void MapOrders(Microsoft.AspNetCore.Builder.WebApplication app, string module) { if (IsModuleEnabled(module)) Microsoft.AspNetCore.Builder.EndpointRouteBuilderExtensions.MapGet(app, \"/orders\", () => new OrderService().Run()); } static bool IsModuleEnabled(string m) => m.Length > 0; }"),
            ("Orders/OrderService.cs", "namespace App.Orders; public class OrderService { public string Run() => \"orders\"; }"),
            ("Orders/Migration.cs", "namespace App.Orders; public partial class Migration { public string Up() => new OrderService().Run(); }"),
            ("Orders/Migration.Designer.cs", "namespace App.Orders; public partial class Migration { public string Target() => \"t\"; }"),
            ("obj/generated/Json.Migration.g.cs", "namespace App.Orders; public partial class Migration { public string Json() => Generated.Utilities.Text; }"),
            ("obj/generated/Json.Utilities.g.cs", "namespace App.Generated; public static class Utilities { public const string Text = \"{}\"; }"),
            ("obj/generated/PublicTopLevelProgram.g.cs", "public partial class Program;"),
            ("Orders/OrderLog.cs", "namespace App.Orders; public class OrderLog { public string Of() => typeof(Program).Name; }"),
            ("Billing/BillingController.cs", "namespace App.Billing; public class BillingController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => new Invoices().Run(); }"),
            ("Billing/Invoices.cs", "namespace App.Billing; public class Invoices { public string Run() => \"billing\"; }")));

        var orders = steps.Single(s => s.Edits.Any(e => e.Do == "move" && e.File == "Orders/OrdersEndpoints.cs"));
        var calls = orders.Edits.Where(e => e.Do == "registration").ToList();
        var use = calls.Single(c => c.Text!.StartsWith("App.Orders.OrdersSetup.UseOrders", StringComparison.Ordinal));
        await Assert.That(use.Why!).StartsWith("its method calls app.UseAuthentication(): the host's pipeline");
        await Assert.That(use.Items![0]).StartsWith("UseOrders extends WebApplication: make it extend IApplicationBuilder, the type Module.Configure has, and call its Map… inside app.UseEndpoints(endpoints => …)");
        // fitnet: the flag check read app.Configuration, which IApplicationBuilder has not.
        await Assert.That(use.Items![0]).Contains("app.ApplicationServices.GetRequiredService<IConfiguration>()");
        var map = calls.Single(c => c.Text!.StartsWith("App.Orders.OrdersEndpoints.MapOrders", StringComparison.Ordinal));
        await Assert.That(string.Join(" ", map.Items!)).Contains("App.Modules.Orders is App's and internal: pass \"Orders\"");
        await Assert.That(orders.Edits.Single(e => e.Do == "flag").Items!).IsEquivalentTo(["App.Orders.OrdersEndpoints:1 IsModuleEnabled(module)"]);
        await Assert.That(orders.Edits.Single(e => e.File == "Orders/Migration.Designer.cs").Text).IsEqualTo("the rest of the partial App.Orders.Migration");

        // eShop: what the JSON and the regular expressions' generators wrote was to be moved too, and with it the host's Program.cs.
        await Assert.That(steps.SelectMany(s => s.Edits).Where(e => e.Do == "move" && (e.File!.Contains("obj/", StringComparison.Ordinal) || e.File == "Program.cs"))).IsEmpty();
        var first = steps.First(s => s.Kind == "module");
        var nameOf = first.Edits.Single(e => e.Do == "nameof");
        await Assert.That($"{nameOf.Project} {nameOf.File} {nameOf.Text} {nameOf.Rule}").IsEqualTo("App Program.cs nameof(App) → \"App\" MOD0004");
    }

    [Test]
    public async Task WhatTheMovedCodeNamesInAnotherProject_IsReferencedThere_NotCarriedAlong()
    {
        // MyWarehouse: the sample data its tests use went into Account with the seeding that named it.
        var (_, _, _, steps) = StepsOf(
            Library("Lib", [],
                ("Helper.cs", "namespace Lib; public class OrdersHelper { public string Help() => \"h\"; }"),
                ("Seed.cs", "namespace Lib; public class Seed { public string Run() => \"s\"; }")),
            Shop(["Lib"],
                ("Orders/OrderService.cs", "namespace App.Orders; public class OrderService { public string Run() => \"o\"; }"),
                ("Orders/OrdersStartup.cs", "namespace App.Orders; public static class OrdersStartup { public static string Wire() => new OrderService().Run() + new Lib.OrdersHelper().Help() + new Lib.Seed().Run(); }"),
                ("Billing/Invoices.cs", "namespace App.Billing; public class Invoices { public string Run() => \"b\"; }")),
            Library("App.Tests", ["App", "Lib"], ("T.cs", "public class T { public string Run() => new Lib.Seed().Run(); }")));

        await Assert.That(steps.SelectMany(s => s.Edits).Any(e => e.Do == "move" && e.Project == "Lib")).IsFalse();
        var orders = steps.Single(s => s.Edits.Any(e => e.Do == "move" && e.File == "Orders/OrdersStartup.cs"));
        await Assert.That(orders.Edits.Any(e => e.Do == "reference" && e.To == "Lib")).IsTrue();
    }

    [Test]
    public async Task TwoModulesOfOneNamespace_GetModuleClassesOfTheirOwn()
    {
        // MyWarehouse: every type is under MyWarehouse; MyWarehouse.Module in each module was one name to the test host that saw both.
        var (_, _, _, steps) = StepsOf(Program("App", [],
            ("Program.cs", "return;"),
            ("Orders/OrdersController.cs", "namespace App; public class OrdersController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => new OrderService().Run(); }"),
            ("Orders/OrderService.cs", "namespace App; public class OrderService { public string Run() => \"o\"; }"),
            ("Billing/BillingController.cs", "namespace App; public class BillingController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => new Invoices().Run(); }"),
            ("Billing/Invoices.cs", "namespace App; public class Invoices { public string Run() => \"b\"; }")));

        var classes = steps.SelectMany(s => s.Edits).Where(e => e.Do == "module-class").Select(e => e.Text![..e.Text!.IndexOf(")]", StringComparison.Ordinal)]).ToList();
        await Assert.That(classes).IsEquivalentTo([
            "[assembly: Microsoft.AspNetCore.Hosting.HostingStartup(typeof(App.Billing.Module)",
            "[assembly: Microsoft.AspNetCore.Hosting.HostingStartup(typeof(App.Orders.Module)"]);
    }

    [Test]
    public async Task AModuleNamespaceNamedAsATypeOfTheSolution_TakesModule()
    {
        // MyWarehouse: the namespace MyWarehouse.Product hid the entity Product in every file under MyWarehouse (CS0118).
        var (_, _, _, steps) = StepsOf(Program("App", [],
            ("Program.cs", "return;"),
            ("Orders/OrdersController.cs", "namespace App; public class OrdersController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => new OrderService().Run(); }"),
            ("Orders/OrderService.cs", "namespace App; public class OrderService { public string Run() => nameof(Orders); }"),
            ("Orders/Orders.cs", "namespace App; public class Orders { }"),
            ("Billing/BillingController.cs", "namespace App; public class BillingController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => new Invoices().Run(); }"),
            ("Billing/Invoices.cs", "namespace App; public class Invoices { public string Run() => \"b\"; }")));

        var classes = steps.SelectMany(s => s.Edits).Where(e => e.Do == "module-class").Select(e => e.Text!).ToList();
        await Assert.That(classes.Any(c => c.Contains("typeof(App.OrdersModule.Module)", StringComparison.Ordinal))).IsTrue();
        await Assert.That(classes.Any(c => c.Contains("typeof(App.Billing.Module)", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task WhatTheMovedCodeNamesThatIsInternalToALibrary_TheLibraryLetsTheModuleSee()
    {
        // MyWarehouse: the registrations moved into Product name Infrastructure's internal repositories (CS0122).
        var (_, _, _, steps) = StepsOf(
            Library("Lib", [], ("Repo.cs", "[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"App\")] namespace Lib; internal class Repo { public string Get() => \"r\"; }")),
            Shop(["Lib"],
                ("Orders/OrderService.cs", "namespace App.Orders; public class OrderService { public string Run() => new Lib.Repo().Get(); }"),
                ("Billing/Invoices.cs", "namespace App.Billing; public class Invoices { public string Run() => new Lib.Repo().Get(); }")));

        // Both modules name the shared repository: each step lets its own assembly see it.
        var edits = steps.SelectMany(s => s.Edits).Where(e => e.Do == "internals").ToList();
        await Assert.That(edits.Count).IsEqualTo(2);
        await Assert.That(edits.All(e => e.Project == "Lib" && e.Items!.SequenceEqual(["Lib.Repo"], StringComparer.Ordinal))).IsTrue();
        await Assert.That(edits.All(e => e.Text!.StartsWith("<InternalsVisibleTo Include=", StringComparison.Ordinal) && e.Text.EndsWith("in Lib's project file", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task CodeNoEntryReachesThatStayingCodeCalls_StaysToo()
    {
        // MyWarehouse: DbInitializer went to Account, and Persistence.Startup, which stays, called it (CS0103).
        var (_, _, _, steps) = StepsOf(Shop([],
            ("Orders/OrderService.cs", "namespace App.Orders; public class OrderService { public string Run() => \"o\"; }"),
            ("Orders/OrdersSeed.cs", "namespace App.Orders; public static class OrdersSeed { public static string Seed() => new OrderService().Run(); }"),
            ("Startup.cs", "namespace App; public static class Startup { public static string Configure() => App.Orders.OrdersSeed.Seed(); }"),
            ("Billing/Invoices.cs", "namespace App.Billing; public class Invoices { public string Run() => \"b\"; }")));

        await Assert.That(steps.SelectMany(s => s.Edits).Any(e => e.File == "Orders/OrdersSeed.cs")).IsFalse();
    }

    [Test]
    public async Task ATestProjectThatMocks_SeesTheModuleByTheProxysAssembly_AndTheContractsFollowAnOlderReferrer()
    {
        // MyWarehouse: Moq could not mock Account's internal IUserService (six tests failed); and a net8.0 Contracts was referenced by
        // Infrastructure on net6.0 (NU1201).
        // Infra stays on net6.0; its shared store names the user, which only the orders reach: the user is a contract (MyWarehouse's ApplicationUser).
        var infra = Library("Infra", [],
            ("User.cs", "namespace Infra; public class User { public string Name { get; set; } = \"u\"; }"),
            ("Store.cs", "namespace Infra; public class Store { public User? Last { get; set; } public string Get() => \"s\"; }")) with { Frameworks = ["net6.0"] };
        var host = Shop(["Infra"],
            ("Orders/OrderService.cs", "namespace App.Orders; public class OrderService { public string Run() => new Infra.Store().Get() + new Infra.User().Name; }"),
            ("Billing/Invoices.cs", "namespace App.Billing; public class Invoices { public string Run() => new Infra.Store().Get(); }")) with { Frameworks = ["net8.0"] };
        var tests = Library("Orders.Tests", ["App"], ("T.cs", "public class T { public string Run() => new App.Orders.OrderService().Run(); }")) with { Packages = ["Moq/4.18.0"] };
        var (_, _, _, steps) = StepsOf(infra, host, tests);

        var test = steps.SelectMany(s => s.Edits).Single(e => e.Do == "tests");
        await Assert.That(test.Text!).Contains("<InternalsVisibleTo Include=\"DynamicProxyGenAssembly2\" />");
        var created = steps.Single(s => s.Kind == "contracts").Edits.Single(e => e.Do == "create-project");
        await Assert.That(created.Text!).Contains("TargetFramework net6.0");
    }

    private const string DI = "using Microsoft.Extensions.DependencyInjection; ";
    private static readonly (string, string) OrdersEntry = ("Orders/OrdersController.cs", "namespace App.Orders; public class OrdersController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => new OrderService().Run(); }");
    private static readonly (string, string) BillingEntry = ("Billing/BillingController.cs", "namespace App.Billing; public class BillingController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => new Invoices().Run(); }");
    private static readonly (string, string) InvoicesFile = ("Billing/Invoices.cs", "namespace App.Billing; public class Invoices { public string Run() => \"b\"; }");

    [Test]
    public async Task AScanTheModuleCannotCall_OrThatSeesNoInternalType_SaysHowToReachIt()
    {
        // MyWarehouse: ApplyMappingsFromAssembly is private to MappingProfile and reads GetExportedTypes — a module's internal DTOs
        // would be mapped by nothing, and only at run time.
        var (_, _, _, steps) = StepsOf(
            Library("Lib", [],
                ("IMapFrom.cs", "namespace Lib; public interface IMapFrom<T> { }"),
                ("MappingProfile.cs", "namespace Lib; public class MappingProfile { public MappingProfile() { ApplyMappingsFromAssembly(typeof(MappingProfile).Assembly); } private void ApplyMappingsFromAssembly(System.Reflection.Assembly a) { _ = a.GetExportedTypes(); } }"),
                ("Orders/OrderDto.cs", "namespace Lib.Orders; public class OrderDto : IMapFrom<string> { public string Id { get; set; } = \"\"; }")),
            Program("App", ["Lib"], ("Program.cs", "return;"), OrdersEntry, BillingEntry, InvoicesFile,
                ("Orders/OrderService.cs", "namespace App.Orders; public class OrderService { public string Run() => new Lib.Orders.OrderDto().Id; }")));

        var scan = steps.SelectMany(s => s.Edits).Single(e => e.Do == "scan");
        await Assert.That(scan.Items!).IsEquivalentTo(["Lib.Orders.OrderDto"]);
        await Assert.That(scan.Why!).Contains("ApplyMappingsFromAssembly is private to MappingProfile: the module cannot call it");
        await Assert.That(scan.Why!).Contains("reads GetExportedTypes(), which sees no internal type");
        await Assert.That(scan.Why!).DoesNotContain("add the call to Module.ConfigureServices");
    }

    [Test]
    public async Task AFlagUpTheCallsThatReachAMovedCall_GuardsItInTheModule()
    {
        // fitnet: AddDatabase moved from Offers' DataAccessModule; AddOffers, two calls up, checks Modules:Offers:Enabled.
        var (_, _, _, steps) = StepsOf(
            Library("Data", [],
                ("DatabaseModule.cs", DI + "namespace Data; public static class DatabaseModule { public static IServiceCollection AddDatabase(this IServiceCollection s) { _ = typeof(OrdersDb); return s; } }"),
                ("OrdersDb.cs", "namespace Data; public class OrdersDb { public string Q() => \"q\"; }"),
                ("DataAccessModule.cs", DI + "namespace Data; public static class DataAccessModule { public static IServiceCollection AddDataAccess(this IServiceCollection s) => s.AddDatabase(); }")),
            Program("App", ["Data"], ("Program.cs", DI + "IServiceCollection services = null!; App.OrdersSetup.AddOrders(services, \"Orders\");"), OrdersEntry, BillingEntry, InvoicesFile,
                ("OrdersSetup.cs", DI + "namespace App; public static class OrdersSetup { public static IServiceCollection AddOrders(IServiceCollection s, string m) { if (!IsModuleEnabled(m)) return s; return Data.DataAccessModule.AddDataAccess(s); } static bool IsModuleEnabled(string m) => m.Length > 0; }"),
                ("Orders/OrderService.cs", "namespace App.Orders; public class OrderService { public string Run() => new Data.OrdersDb().Q(); }")));

        var orders = steps.Single(s => s.Edits.Any(e => e.Do == "registration" && e.Text == "s.AddDatabase()"));
        await Assert.That(orders.Edits.Single(e => e.Do == "flag").Items!).IsEquivalentTo(["App.OrdersSetup:1 IsModuleEnabled(m) — guarded s.AddDatabase()"]);
        // The step deletes a call and moves code: what that leaves unused is its to clean.
        await Assert.That(orders.Unknown.Any(u => u.StartsWith("what the moves leave unused", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task ARegistrationThatOtherModulesNeedToo_MovesWithADecision()
    {
        // MyWarehouse: ApplicationDependencies.Startup registers every repository and went to Product; Partner and Transaction then
        // work only beside it. The person decides; the plan says so.
        var (_, _, _, steps) = StepsOf(
            Library("Infra", [],
                ("Repos.cs", "namespace Infra; public interface IOrderRepo { string Get(); } public interface IInvoiceRepo { string Get(); } public class OrderRepo : IOrderRepo { public string Get() => \"o\"; } public class InvoiceRepo : IInvoiceRepo { public string Get() => \"i\"; }"),
                ("Startup.cs", DI + "namespace Infra; public static class Startup { public static IServiceCollection AddRepos(this IServiceCollection s) { Reg<IOrderRepo, OrderRepo>(s); Reg<IInvoiceRepo, InvoiceRepo>(s); return s; } static void Reg<TS, TI>(IServiceCollection s) { } }")),
            Program("App", ["Infra"], ("Program.cs", DI + "IServiceCollection services = null!; Infra.Startup.AddRepos(services);"), OrdersEntry, BillingEntry,
                ("Orders/OrderService.cs", "namespace App.Orders; public class OrderService { public Infra.IOrderRepo? R { get; set; } public Infra.IInvoiceRepo? I { get; set; } public string Run() => R!.Get() + I!.Get(); }"),
                ("Billing/Invoices.cs", "namespace App.Billing; public class Invoices { public Infra.IInvoiceRepo? I { get; set; } public string Run() => I!.Get(); }")));

        var orders = steps.Single(s => s.Edits.Any(e => e.Do == "move" && e.File == "Startup.cs"));
        var decision = orders.Decisions.Single(d => d.StartsWith("registrations-Infra.Startup:", StringComparison.Ordinal));
        await Assert.That(decision).Contains("App.Billing use too");
        await Assert.That(decision).Contains("keep it in Infra for the host to register, or split it, one part per module");
    }

    [Test]
    public async Task FilesOfOnePathFromTwoProjects_EachUnderItsProject_AndAProjectLeftEmptyIsSaid()
    {
        // fitnet: ContractsModule.cs of Contracts.Api and of Contracts.Infrastructure went to one module; the five Contracts.* projects
        // were left empty in the solution.
        var (_, _, _, steps) = StepsOf(
            Library("LibA", [], ("Setup.cs", "namespace LibA; public class SetupA { public string A() => \"a\"; }")),
            Library("LibB", [], ("Setup.cs", "namespace LibB; public class SetupB { public string B() => \"b\"; }")),
            Program("App", ["LibA", "LibB"], ("Program.cs", "return;"), OrdersEntry, BillingEntry, InvoicesFile,
                ("Orders/OrderService.cs", "namespace App.Orders; public class OrderService { public string Run() => new LibA.SetupA().A() + new LibB.SetupB().B(); }")));

        var edits = steps.SelectMany(s => s.Edits).ToList();
        var moves = edits.Where(e => e.Do == "move" && e.File == "Setup.cs").ToList();
        await Assert.That(moves.Select(e => e.Path!)).IsEquivalentTo(["LibA/Setup.cs", "LibB/Setup.cs"]);
        await Assert.That(moves.All(e => e.Text!.EndsWith("another file moves here from the same path", StringComparison.Ordinal))).IsTrue();
        await Assert.That(edits.Where(e => e.Do == "move" && e.File == "Orders/OrderService.cs").All(e => e.Path is null)).IsTrue();
        var empty = edits.Where(e => e.Do == "empty-project").ToList();
        await Assert.That(empty.Select(e => e.Project!)).IsEquivalentTo(["LibA", "LibB"]);
        await Assert.That(empty.All(e => e.Text!.StartsWith("dotnet sln Code.slnx remove ", StringComparison.Ordinal) && e.Items!.SequenceEqual(["App"], StringComparer.Ordinal))).IsTrue();
    }

    [Test]
    public async Task CodeNoEntryReachesInAPlainLibrary_NamingTwoModules_ReachesThemByContracts()
    {
        // Such code stays where it is; what it names of each module is a contract, and its project references them.
        var (_, _, _, steps) = StepsOf(
            Program("App", [], ("Program.cs", "return;"), OrdersEntry, BillingEntry, InvoicesFile,
                ("Orders/OrderService.cs", "namespace App.Orders; public class OrderService { public string Run() => \"o\"; }")),
            Library("Reports", ["App"], ("Report.cs", "namespace Reports; public class Report { public string Run() => new App.Orders.OrderService().Run() + new App.Billing.Invoices().Run(); }")));

        var contracts = steps.Single(s => s.Kind == "contracts");
        await Assert.That(contracts.Edits.Where(e => e.Do == "move").Select(e => e.File!)).IsEquivalentTo(["Billing/Invoices.cs", "Orders/OrderService.cs"]);
        await Assert.That(contracts.Edits.Any(e => e.Do == "reference" && e.Project == "Reports" && e.To == contracts.Edits.Single(c => c.Do == "create-project").Project)).IsTrue();
        await Assert.That(steps.SelectMany(s => s.Edits).Any(e => e.File == "Report.cs")).IsFalse();
    }

    [Test]
    public async Task AScanTheMovedCodeMakesOfAMovingType_IsNotMadeAgain()
    {
        // fitnet: MediationModule moved into the module scans typeof(IContractsModule).Assembly, now the module's; the
        // scan edit added AddMediator(typeof(Module).Assembly) too, and each handler was registered twice.
        var (_, _, _, steps) = StepsOf(Program("App", [],
            ("Program.cs", DI + "IServiceCollection services = null!; App.Setup.AddApp(services); App.Orders.Mediation.AddMediation(services);"), OrdersEntry, BillingEntry, InvoicesFile,
            ("Setup.cs", DI + "namespace App; public static class Setup { public static IServiceCollection AddApp(this IServiceCollection s) => s.AddMediatR(c => c.RegisterServicesFromAssembly(typeof(Setup).Assembly)); }"),
            ("Orders/IOrdersModule.cs", "namespace App.Orders; public interface IOrdersModule { }"),
            ("Orders/Mediation.cs", DI + "namespace App.Orders; public static class Mediation { public static IServiceCollection AddMediation(this IServiceCollection s) { var assembly = typeof(IOrdersModule).Assembly; return s.AddMediatR(c => c.RegisterServicesFromAssembly(assembly)); } }"),
            ("Orders/OrderPlacedHandler.cs", "namespace App.Orders; public class OrderPlacedHandler : MediatR.IRequestHandler<OrderPlaced, string> { public Task<string> Handle(OrderPlaced n, CancellationToken t) => Task.FromResult(\"p\"); } public class OrderPlaced { }"),
            ("Orders/OrderService.cs", "namespace App.Orders; public class OrderService { public string Run() => typeof(IOrdersModule).Name + new OrderPlacedHandler() + new OrderPlaced(); }")));

        var orders = steps.Single(s => s.Edits.Any(e => e.Do == "move" && e.File == "Orders/Mediation.cs"));
        await Assert.That(orders.Edits.Any(e => e.Do == "scan" && e.Text!.StartsWith("RegisterServicesFromAssembly", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task TheSameInputGivesTheSameSteps()
    {
        var a = StepsOf(Program("App", [], Features())).Steps;
        var b = StepsOf(Program("App", [], Features())).Steps;

        await Assert.That(System.Text.Json.JsonSerializer.Serialize(a)).IsEqualTo(System.Text.Json.JsonSerializer.Serialize(b));
    }

    [Test]
    public async Task TwoVerticalsOfOneNamespace_HaveTwoNames_TwoProjects_AndTwoModuleClasses()
    {
        // VSA (--ceiling 30 --variant merge-0): the use cases of VerticalSliceArchitecture.Application.Scheduling are verticals of one
        // namespace, and four steps created Application.Scheduling.
        var (facts, variant, _, steps) = StepsOf(Program("App", [], Features(
            ("Scheduling/BookController.cs", "namespace App.Scheduling; public class BookController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => new BookService().Run(); }"),
            ("Scheduling/BookService.cs", "namespace App.Scheduling; public class BookService { public string Run() => \"b\"; }"),
            ("Scheduling/CancelController.cs", "namespace App.Scheduling; public class CancelController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => new CancelService().Run(); }"),
            ("Scheduling/CancelService.cs", "namespace App.Scheduling; public class CancelService { public string Run() => \"c\"; }"))));

        var created = steps.SelectMany(s => s.Edits).Where(e => e.Do == "create-project").Select(e => e.Project!).ToList();
        await Assert.That(created.Distinct(StringComparer.Ordinal).Count()).IsEqualTo(created.Count);
        await Assert.That(created).Contains("App.Scheduling.Book");
        await Assert.That(created).Contains("App.Scheduling.Cancel");
        await Assert.That(steps.Select(s => s.Id).Distinct(StringComparer.Ordinal).Count()).IsEqualTo(steps.Count);
        var classes = steps.SelectMany(s => s.Edits).Where(e => e.Do == "module-class").Select(e => e.Text!.Split("typeof(")[1].Split(')')[0]).ToList();
        await Assert.That(classes.Distinct(StringComparer.Ordinal).Count()).IsEqualTo(classes.Count);
        var names = Steps.ProposedNames(facts, variant).Values.ToList();
        await Assert.That(names.Distinct(StringComparer.Ordinal).Count()).IsEqualTo(names.Count);
    }

    [Test]
    public async Task AModuleOfARazorPage_IsNamedAfterThePage_NotItsFile_AndByItsFolderWhereTwoAreAlike()
    {
        // The file's name without .cs was the module's: Lesson.cshtml, and Lesson.cshtml2 for the other folder's.
        static (string, string) Page(string folder, string name, string service) => ($"Pages/{folder}/{name}.cshtml.cs",
            $"namespace App.Pages.{folder}; public class {name}Model : Microsoft.AspNetCore.Mvc.RazorPages.PageModel {{ public string OnGet() => new App.{service}.{service}Service().Run(); }}");
        static (string, string) Service(string name) => ($"{name}/{name}Service.cs", $"namespace App.{name}; public class {name}Service {{ public string Run() => App.Core.Clock.Now(); }}");
        var (facts, variant, _, steps) = StepsOf(Program("App", [],
            ("Program.cs", "return;"),
            Page("Admin", "Lesson", "Editing"), Service("Editing"),
            Page("Courses", "Lesson", "Learning"), Service("Learning"),
            Page("Users", "Index", "Accounts"), Service("Accounts"),
            Page("Audit", "Journal", "Auditing"), Service("Auditing"),
            ("Core/Clock.cs", "namespace App.Core; public static class Clock { public static string Now() => \"now\"; }")));

        var names = Enumerable.Range(0, variant.Modules.Count).Where(m => variant.Modules[m].Kind == "vertical").Select(m => Steps.ProposedNames(facts, variant)[m]);
        await Assert.That(names).IsEquivalentTo(["Admin.Lesson", "Courses.Lesson", "Users", "Journal"]);
        await Assert.That(steps.SelectMany(s => s.Edits).Where(e => e.Do == "create-project").Select(e => e.Project!).Any(p => p.Contains("cshtml", StringComparison.Ordinal))).IsFalse();
    }

    /// <summary>A name was taken up to its first space: Order, Edit, and My for every page of a project "My App".</summary>
    [Test]
    public async Task APageAFolderAndAProject_WithSpacesInTheirNames_NameTheirModules()
    {
        static (string, string) Page(string path, string type, string service) => ($"Pages/{path}.cshtml.cs",
            $"namespace App.Pages.{type}s; public class {type} : Microsoft.AspNetCore.Mvc.RazorPages.PageModel {{ public string OnGet() => new App.{service}.{service}Service().Run(); }}");
        static (string, string) Service(string name) => ($"{name}/{name}Service.cs", $"namespace App.{name}; public class {name}Service {{ public string Run() => App.Core.Clock.Now(); }}");
        var (facts, variant, _, _) = StepsOf(Program("My App", [],
            ("Program.cs", "return;"),
            Page("Order History/Index", "HistoryModel", "Past"), Service("Past"),
            Page("Admin/Edit Order", "EditModel", "Editing"), Service("Editing"),
            Page("price-list/Index", "PricesModel", "Pricing"), Service("Pricing"),
            Page("Users/Index", "UsersModel", "Accounts"), Service("Accounts"),
            ("Core/Clock.cs", "namespace App.Core; public static class Clock { public static string Now() => \"now\"; }")));

        var names = Enumerable.Range(0, variant.Modules.Count).Where(m => variant.Modules[m].Kind == "vertical").Select(m => Steps.ProposedNames(facts, variant)[m]);
        await Assert.That(names).IsEquivalentTo(["OrderHistory", "EditOrder", "PriceList", "Users"]);
    }

    [Test]
    public async Task WithoutARootNamespace_AModuleIsNamedAfterItsOwn_NotTheSolutionTwice()
    {
        // eShop: no namespace all its projects share, and the solution's name went before a namespace that had it: eShop.eShop.Basket.API.
        var (_, _, _, steps) = StepsOf(Program("App", [],
            ("Program.cs", "return;"),
            ("Orders/OrdersController.cs", "namespace Code.Orders; public class OrdersController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => new OrderService().Run(); }"),
            ("Orders/OrderService.cs", "namespace Code.Orders; public class OrderService { public string Run() => Shared.Clock.Now(); }"),
            ("Billing/BillingController.cs", "namespace Other.Billing; public class BillingController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => new Invoices().Run(); }"),
            ("Billing/Invoices.cs", "namespace Other.Billing; public class Invoices { public string Run() => Shared.Clock.Now(); }"),
            ("Core/Clock.cs", "namespace Shared; public static class Clock { public static string Now() => \"now\"; }")));

        var created = steps.SelectMany(s => s.Edits).Where(e => e.Do == "create-project").Select(e => e.Project!).ToList();
        await Assert.That(created).Contains("Code.Orders");
        await Assert.That(created).Contains("Other.Billing");
    }

    [Test]
    public async Task TheContractLibrary_TargetsTheHostsOldestFramework_ByVersion()
    {
        // "net10.0" sorts before "net8.0" as text: the library went to net10.0, which a net8.0 project cannot reference.
        var infra = Library("Infra", [],
            ("User.cs", "namespace Infra; public class User { public string Name { get; set; } = \"u\"; }"),
            ("Store.cs", "namespace Infra; public class Store { public User? Last { get; set; } public string Get() => \"s\"; }"));
        var host = Shop(["Infra"],
            ("Orders/OrderService.cs", "namespace App.Orders; public class OrderService { public string Run() => new Infra.Store().Get() + new Infra.User().Name; }"),
            ("Billing/Invoices.cs", "namespace App.Billing; public class Invoices { public string Run() => new Infra.Store().Get(); }")) with { Frameworks = ["net10.0", "net8.0"] };
        var (_, _, _, steps) = StepsOf(infra, host);

        var created = steps.Single(s => s.Kind == "contracts").Edits.Single(e => e.Do == "create-project");
        await Assert.That(created.Text!).Contains("TargetFramework net8.0");
    }

    [Test]
    public async Task TheVisibilityOfBaseTypes_IsAskedOfTheTypesThatMove_NotOfThoseAtHome()
    {
        // VSA merge-0: visibility of AppointmentCompletedEvent, which stays; sample 03: of BillingModule.Module, which is already there.
        var shared = Library("Shared", [], ("ServiceBase.cs", "namespace Shared; public abstract class ServiceBase { public string Now() => \"now\"; }"));
        var orders = Library("OrdersLib", ["Shared"],
            ("OrderService.cs", "namespace OrdersLib; public class OrderService : Shared.ServiceBase { public string Run() => new OrderRepo().Get() + Now(); }"),
            ("OrderRepo.cs", "namespace OrdersLib; public class OrderRepo { public string Get() => \"r\"; }"));
        var host = Program("App", ["OrdersLib", "Shared"],
            ("Program.cs", "return;"),
            ("Orders/OrdersController.cs", "namespace App.Orders; public class OrdersController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => new OrdersLib.OrderService().Run(); }"),
            BillingEntry,
            ("Billing/Invoices.cs", "namespace App.Billing; public class Invoices : Shared.ServiceBase { public string Run() => Now(); }"));
        var (_, _, _, steps) = StepsOf(shared, orders, host);

        var visibility = steps.SelectMany(s => s.Edits).Where(e => e.Do == "visibility").Select(e => e.Type).ToList();
        await Assert.That(visibility).DoesNotContain("OrdersLib.OrderService");
        await Assert.That(visibility).Contains("App.Billing.Invoices");
    }

    [Test]
    public async Task ALoggersIsEnabled_IsNoModuleFlag()
    {
        var (_, _, _, steps) = StepsOf(Program("App", [], With(
            ("Orders/OrderService.cs", "namespace App.Orders; public class OrderService { public Microsoft.Extensions.Logging.ILogger? Log { get; set; } public string Run() => Log!.IsEnabled(Microsoft.Extensions.Logging.LogLevel.Debug) ? \"d\" : App.Core.Clock.Now(); }"))));

        await Assert.That(steps.SelectMany(s => s.Edits).Any(e => e.Do == "flag")).IsFalse();
    }

    [Test]
    public async Task AHandlerAndAValidatorNestedInAUseCase_AreScannedForInTheModule()
    {
        // VSA: public static class BookAppointment { internal sealed class Handler : IRequestHandler<…>; internal sealed class Validator : AbstractValidator<…> }
        // got no scan edit: only the outer type's own interfaces were read.
        var (_, _, _, steps) = StepsOf(Program("App", [], With(
            ("Program.cs", DI + "IServiceCollection services = null!; services.AddValidatorsFromAssemblyContaining<App.Billing.Invoices>();"),
            ("Orders/OrdersController.cs", "namespace App.Orders; public class OrdersController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => PlaceOrder.Run(); }"),
            ("Orders/OrderService.cs", "namespace App.Orders; public static class PlaceOrder { public sealed class Command { } internal sealed class Validator : FluentValidation.AbstractValidator<Command> { } public static string Run() => App.Core.Clock.Now() + nameof(Validator); }"))));

        var scan = steps.SelectMany(s => s.Edits).Single(e => e.Do == "scan");
        await Assert.That(scan.Items!).IsEquivalentTo(["App.Orders.PlaceOrder"]);
    }

    [Test]
    public async Task AHostOfOnlyAProgramFile_HasItsRegistrationsMoved()
    {
        // A host whose only file is a Program.cs of top-level statements declares no type, and its registration calls were never read.
        var shop = Library("Shop", [],
            ("Orders/OrdersController.cs", "namespace Shop.Orders; public class OrdersController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => new OrderService().Run(); }"),
            ("Orders/OrderService.cs", "namespace Shop.Orders; public class OrderService { public string Run() => \"o\"; }"),
            ("Orders/OrdersSetup.cs", DI + "namespace Shop.Orders; public static class OrdersSetup { public static IServiceCollection AddOrders(this IServiceCollection s) { _ = typeof(OrderService); return s; } }"),
            ("Billing/BillingController.cs", "namespace Shop.Billing; public class BillingController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => new Invoices().Run(); }"),
            ("Billing/Invoices.cs", "namespace Shop.Billing; public class Invoices { public string Run() => \"b\"; }"));
        var host = Program("App", ["Shop"], ("Program.cs", DI + "using Shop.Orders; IServiceCollection services = null!; services.AddOrders();"));
        var (_, _, _, steps) = StepsOf(shop, host);

        var registration = steps.SelectMany(s => s.Edits).Where(e => e.Do == "registration").ToList();
        await Assert.That(registration.Any(e => e.Project == "App" && e.File == "Program.cs" && e.Text == "services.AddOrders()")).IsTrue();
    }

    [Test]
    public async Task ARegistrationOnTheApplicationsBuilder_SaysWhatTheModuleHasInstead()
    {
        // Module.ConfigureServices has an IHostApplicationBuilder: a call extending WebApplicationBuilder was sent there with no word.
        var (_, _, _, steps) = StepsOf(Program("App", [], With(
            ("Program.cs", "var builder = new Microsoft.AspNetCore.Builder.WebApplicationBuilder(); App.Orders.OrdersSetup.AddOrders(builder);"),
            ("Orders/OrdersSetup.cs", "namespace App.Orders; public static class OrdersSetup { public static void AddOrders(this Microsoft.AspNetCore.Builder.WebApplicationBuilder builder) { _ = new OrderService(); } }"))));

        var registration = steps.SelectMany(s => s.Edits).Single(e => e.Do == "registration" && e.Text!.Contains("AddOrders", StringComparison.Ordinal));
        await Assert.That(registration.Items![0]).StartsWith("AddOrders extends WebApplicationBuilder: make it extend IHostApplicationBuilder");
    }

    /// <summary>Whatever ended in Builder was the application's: a call on a tag's moved into ConfigureServices; and whatever had Configuration in its name was the application's own. The solution's own builder is by its services.</summary>
    [Test]
    [Arguments("Microsoft.AspNetCore.Mvc.Rendering.TagBuilder", false)]
    [Arguments("Microsoft.AspNetCore.Http.Extensions.QueryBuilder", false)]
    [Arguments("App.Core.PlainBuilder", false)]
    [Arguments("App.Core.PartsBuilder", true)]
    [Arguments("Microsoft.Extensions.DependencyInjection.IMvcBuilder", true)]
    [Arguments("Microsoft.Extensions.Configuration.IConfigurationBuilder", true)]
    [Arguments("Serilog.LoggerConfiguration", false)]
    [Arguments("App.Core.PaymentConfiguration", false)]
    public async Task ACallOnABuilder_IsARegistration_WhereItIsTheApplications(string builder, bool registers)
    {
        var (_, _, _, steps) = StepsOf(Program("App", [], With(
            ("Program.cs", $"{builder} builder = null!; App.Orders.OrdersSetup.AddOrders(builder);"),
            ("Core/Configurations.cs", "namespace Serilog { public class LoggerConfiguration { } } namespace Microsoft.Extensions.Configuration { public interface IConfigurationBuilder { } }"),
            ("Core/PartsBuilder.cs", "namespace App.Core; public class PlainBuilder { } public class PaymentConfiguration { } public class PartsBuilder { public Microsoft.Extensions.DependencyInjection.IServiceCollection Services { get; } = null!; }"),
            ("Orders/OrdersSetup.cs", $"namespace App.Orders; public static class OrdersSetup {{ public static void AddOrders(this {builder} builder) {{ _ = new OrderService(); }} }}"))));

        await Assert.That(steps.SelectMany(s => s.Edits).Any(e => e.Do == "registration" && e.Text!.Contains("AddOrders", StringComparison.Ordinal))).IsEqualTo(registers);
    }

    [Test]
    public async Task AProjectGivenAsTheInput_HasNoSolutionToAddTo()
    {
        // The input was a .csproj and the steps said "dotnet sln Host.csproj add …".
        var analysis = Analyze([Program("App", [], Features())]);
        analysis.Inventory.Input!.Path = "App/App.csproj";
        analysis.Inventory.Input.Kind = "project";
        var facts = Construction.Facts(analysis, new ConstructionOptions());
        var variant = Construction.Merge(facts, "merge").First();
        var measures = Measures.Of(facts, variant);
        var steps = Steps.Of(facts, variant, measures, PhaseOnes.Of(facts, host: null), new Repository()).Steps;

        var added = steps.SelectMany(s => s.Edits).Where(e => e.Do == "add-to-solution").ToList();
        await Assert.That(added.Count).IsGreaterThan(0);
        await Assert.That(added.All(e => e.Text is null && e.Why!.StartsWith("no solution file: the input is the project App.csproj", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task AnEntityConfigurationATestCalls_IsNoTestHost()
    {
        // Any Configure of the solution's a test called was a "startup" test host: an IEntityTypeConfiguration's too.
        var (_, _, _, steps) = StepsOf(
            Program("App", [], With(
                ("Orders/OrderService.cs", "namespace App.Orders; public class Order { } public class OrderConfiguration : Microsoft.EntityFrameworkCore.IEntityTypeConfiguration<Order> { public void Configure(Microsoft.EntityFrameworkCore.EntityTypeBuilder<Order> builder) { } } public class OrderService { public string Run() => App.Core.Clock.Now() + new OrderConfiguration(); }"))),
            Library("App.Tests", ["App"],
                ("T.cs", "namespace App.Tests; public static class T { public static void Run() => new App.Orders.OrderConfiguration().Configure(new Microsoft.EntityFrameworkCore.EntityTypeBuilder<App.Orders.Order>()); }")));

        await Assert.That(steps.SelectMany(s => s.Edits).Any(e => e.Do == "test-host")).IsFalse();
    }

    [Test]
    public async Task TheHostsCodeInALibrary_IsNotLeftToMove_AndTheLastStepLeavesNothing()
    {
        // fitnet chapter 2: three types of "[host] Fitnet" in Fitnet.Common.Api were left to move after the last step, which no step moves.
        var common = Library("Common", [], ("AuditFilter.cs", "namespace Common; public class AuditFilter : Microsoft.AspNetCore.Mvc.Filters.IActionFilter { public void OnActionExecuting(object context) { _ = new AuditLog(); } } public class AuditLog { }"));
        var (facts, variant, _, steps) = StepsOf(common, Program("App", ["Common"], Features(
            ("Web/TimingFilter.cs", "namespace App.Web; public class TimingFilter : Microsoft.AspNetCore.Mvc.Filters.IActionFilter { public void OnActionExecuting(object context) { _ = new Timer(); _ = new Stopwatch(); } } public class Timer { } public class Stopwatch { }"))));

        await Assert.That(variant.Modules[variant.Of[facts.Graph.Node("Common.AuditLog")]].Kind).IsEqualTo("host");
        var last = steps.Last(s => s.Kind is "module" or "library" or "invert" or "contracts");
        await Assert.That(last.Verify.MovedAfter).IsEqualTo(0);
    }

    [Test]
    public async Task AFileOfAMovingTypeAndACompanion_MovesOnce_Whole()
    {
        // sample 03 step 2: Orders.Entities/Order.cs moved by the lines of its type and whole, for the companion beside it.
        var (_, _, _, steps) = StepsOf(Program("App", [], With(
            ("Orders/OrderService.cs", "namespace App.Orders; public class OrderService { public string Run() => App.Core.Clock.Now(); } public class OrderValidator : FluentValidation.AbstractValidator<OrderService> { }"))));

        var moves = steps.SelectMany(s => s.Edits).Where(e => e.Do == "move" && e.File == "Orders/OrderService.cs").ToList();
        await Assert.That(moves.Count).IsEqualTo(1);
        await Assert.That(moves[0].Type).IsNull();
        await Assert.That(moves[0].Why!).Contains("App.Orders.OrderService");
    }

    [Test]
    public async Task CodeNoEntryReachesThatNamesTheEntriesOfTwoModules_IsADecisionOfEach()
    {
        // VSA: SchedulingEndpoints, which only maps, names BookAppointment.Endpoint and the other use cases' endpoints; no step moved
        // it or said anything, and Application did not compile after the steps.
        var (_, _, _, steps) = StepsOf(Program("App", [], Features(
            ("Routes.cs", "namespace App; public static class Routes { public static System.Type[] All() => [typeof(App.Orders.OrdersController), typeof(App.Billing.BillingController)]; }"))));

        var orders = steps.Single(s => s.Edits.Any(e => e.Do == "move" && e.File == "Orders/OrdersController.cs"));
        await Assert.That(orders.Decisions.Any(d => d.StartsWith("entry-App.Routes: no entry reaches it, and it names App.Orders.OrdersController", StringComparison.Ordinal))).IsTrue();
        await Assert.That(steps.SelectMany(s => s.Edits).Any(e => e.File == "Routes.cs")).IsFalse();
    }

    [Test]
    public async Task TheEditsSayWhereTheirFilesAre_AndItemsHaveOneSemicolon()
    {
        // The module class went to "{project}/Module.cs" while its project was made in src/{project}/; a scan's file and line were the
        // scanning project's under the module's name; global usings read "global using X;;" in the Markdown.
        var (_, _, _, steps) = StepsOf(Program("App", [], With(
            ("Usings.cs", "global using System.Text;"),
            ("Program.cs", "using Microsoft.Extensions.DependencyInjection; IServiceCollection services = null!; services.AddValidatorsFromAssemblyContaining<App.Billing.Invoices>();"),
            ("Orders/OrderValidator.cs", "namespace App.Orders; public class OrderValidator : FluentValidation.AbstractValidator<OrderService> { }"))));

        var edits = steps.SelectMany(s => s.Edits).ToList();
        var created = edits.Where(e => e.Do == "create-project").Select(e => e.Project!).ToHashSet(StringComparer.Ordinal);
        await Assert.That(edits.Where(e => e.Do == "module-class" && created.Contains(e.Project!)).All(e => e.Path == $"src/{e.Project}/Module.cs")).IsTrue();
        var scan = edits.Single(e => e.Do == "scan");
        await Assert.That((scan.Project, scan.File, scan.To)).IsEqualTo(("App", "Program.cs", "App.Orders"));
        await Assert.That(edits.Where(e => e.Do == "global-usings").SelectMany(e => e.Items!).All(i => !i.EndsWith(';'))).IsTrue();
    }
}
