using FusionModules.Tool.Modularize;
using FusionModules.Tool.Probe;
using static FusionModules.Tool.Tests.Code;

namespace FusionModules.Tool.Tests;

/// <summary>Phase 1 (design.md section 2): the kind of a solution, the checks of the modules it has, and the way to one host.</summary>
public class PhaseOneTests
{
    private static Project Service(string name) => Program(name, [], ("Program.cs", "return;"),
        ($"{name}Controller.cs", $"public class {name}Controller : Microsoft.AspNetCore.Mvc.ControllerBase {{ public string Get() => \"{name}\"; }}"));

    private static Project Catalog() => Library("Catalog", [], ("Module.cs", """
        [assembly: Microsoft.AspNetCore.Hosting.HostingStartup(typeof(Catalog.Module))]
        namespace Catalog;
        public class Module : FusionModules.ModuleBase { }
        public class CatalogController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => "catalog"; }
        """));

    private static Project Web(bool validates) => Program("Web", ["Catalog"], ("Program.cs", validates
        ? "new object().ValidateModules(); static class Validation { public static void ValidateModules(this object app) { } }"
        : "return;"));

    private static PhaseOne PhaseOf(Project[] projects, string? host = null, params (string Host, ProbeOutput Runtime)[] runtimes) =>
        PhaseOnes.Of(Construction.Facts(Analyze(projects, runtimes: runtimes), new ConstructionOptions()), host);

    [Test]
    public async Task OneProgramWithoutModules_HasNothingToJoin_AndPhaseTwoIntroducesThem()
    {
        var phase = PhaseOf([Service("App")]);

        await Assert.That(phase.Kind).IsEqualTo("one-host-without-modules");
        await Assert.That(phase.Needed).IsFalse();
        await Assert.That(phase.Notes.Single()).Contains("introduces FusionModules");
    }

    [Test]
    public async Task AWebAppAndItsMigrator_AreOneApplication_NotServices()
    {
        // The review's mig fixture: Web and a console Migrator over one Core were "services", against the kind's own definition.
        var core = Library("Core", [], ("Orders.cs", "namespace Core; public class Orders { public string All() => \"o\"; }"));
        var web = Program("Web", ["Core"], ("Program.cs", "return;"),
            ("OrdersController.cs", "public class OrdersController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => new Core.Orders().All(); }"));
        // A console program: its Main is its entry (the real run read "Migrator/Program.cs" as a function).
        var migrator = Program("Migrator", ["Core"], ("Program.cs", "System.Console.WriteLine(new Core.Orders().All());")) with { Console = true };
        var phase = PhaseOf([core, web, migrator]);

        await Assert.That(phase.Kind).IsEqualTo("one-host-without-modules");
        await Assert.That(phase.Notes.Any(n => n.StartsWith("Migrator: a program whose only entry is its Main, and that reaches only what Web reaches", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task AWebProgramThatReachesNoOtherProject_IsAServiceOfItsOwn_NotAnothersMigrator()
    {
        // The second case (0.15): run-aspnetcore's YARP gateway, all its routes in its settings, was "a migrator, a seeder" of Basket's.
        var gateway = Program("Gateway", [], ("Program.cs", "return;"));
        var phase = PhaseOf([Service("Basket"), gateway]);

        await Assert.That(phase.Notes).DoesNotContain(n => n.StartsWith("Gateway: a program whose only entry is its Main", StringComparison.Ordinal));
        await Assert.That(phase.Kind).IsEqualTo("services");
    }

    [Test]
    public async Task AProgramWithoutModules_BesideTheHost_DoesNotMakeTheSolutionServices()
    {
        // The joined eShop: the host with its modules and WebhookClient, a sample receiver — "2 services, none a module yet".
        var phase = PhaseOf([Catalog(), Web(validates: true), Service("Receiver")]);

        await Assert.That(phase.Kind).IsEqualTo("one-host-with-modules");
        await Assert.That(phase.Path).IsEmpty();
        await Assert.That(phase.Apart).IsEquivalentTo(["Receiver"]);
        await Assert.That(phase.Notes.Any(n => n.StartsWith("Receiver: a program that loads no module, beside Web", StringComparison.Ordinal))).IsTrue();
        await Assert.That(phase.Checks).IsEmpty();
    }

    [Test]
    public async Task TwoHostsWithDifferentModules_AreServicesStill()
    {
        var orders = ModuleCompositionTests.Module("Orders", []);
        var phase = PhaseOf([Catalog(), orders, Web(validates: true), Program("Back", ["Orders"], ("Program.cs", "return;"), ("BackController.cs", "public class BackController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => \"b\"; }"))]);

        await Assert.That(phase.Kind).IsEqualTo("services");
        await Assert.That(phase.Apart).IsEmpty();
    }

    [Test]
    public async Task TwoServices_AreConvertThenJoin_WithAProposedHost()
    {
        var phase = PhaseOf([Service("Basket"), Service("Ordering")]);

        await Assert.That(phase.Kind).IsEqualTo("services");
        await Assert.That(phase.Needed).IsTrue();
        await Assert.That(phase.Path.Select(step => step.Command)).IsEquivalentTo(
            ["add <PackageReference Include=\"FusionModules\" /> to Basket, Ordering", "dotnet modules convert Code.slnx --dry-run", "dotnet modules convert Code.slnx", "dotnet modules join Code.slnx --host Code.Host", "dotnet modules modularize Code.slnx"],
            TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(phase.Path[3].Expect).Contains("Code.Host is a proposed name: the choice of the host is yours (--host)");
        // Without probed hosts there is nothing to predict, and it says so.
        await Assert.That(phase.Topology).IsNull();
        await Assert.That(phase.Path[1].Expect.Single()).Contains("none is predicted");
    }

    [Test]
    public async Task ProbedServices_GetTopologysPrediction()
    {
        var runtime = (string module) => new ProbeOutput
        {
            Status = "started",
            Modules = [new ProbeModule { Type = module + ".Module", Assembly = module }],
            Services = [new ProbeService { ServiceType = "Shared.IClock", ServiceAssembly = "Shared", Implementation = "type", ImplementationType = module + ".Clock", Assembly = module, Lifetime = "Singleton", Module = module }],
        };

        var phase = PhaseOf([Service("Basket"), Service("Ordering")], "Shop.Host", ("Basket", runtime("Basket")), ("Ordering", runtime("Ordering")));

        await Assert.That(phase.Topology!.FailsStartup).IsTrue();
        await Assert.That(phase.Path[1].Expect.Single()).StartsWith("1 × service-collision");
        await Assert.That(phase.Path[3].Command).IsEqualTo("dotnet modules join Code.slnx --host Shop.Host");
        await Assert.That(phase.Path[3].Expect.Any(e => e.Contains("proposed name", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task AModuleTheHostDoesNotLoad_OrValidate_IsACheck()
    {
        var phase = PhaseOf([Catalog(), Web(validates: false)], runtimes: ("Web", new ProbeOutput { Status = "started", Modules = [] }));

        await Assert.That(phase.Kind).IsEqualTo("one-host-with-modules");
        await Assert.That(phase.Checks.Select(c => c.Kind)).IsEquivalentTo(["module-not-activated", "validate-modules-missing"]);
        await Assert.That(phase.Checks[0].What).Contains("HOSTINGSTARTUPASSEMBLIES");
        await Assert.That(phase.Needed).IsTrue();
    }

    [Test]
    public async Task AHostThatLoadsAndValidatesItsModules_HasNoCheck()
    {
        var phase = PhaseOf([Catalog(), Web(validates: true)], runtimes: ("Web", new ProbeOutput { Status = "started", Modules = [new ProbeModule { Type = "Catalog.Module", Assembly = "Catalog" }] }));

        await Assert.That(phase.Checks).IsEmpty();
        await Assert.That(phase.Needed).IsFalse();
        await Assert.That(phase.Modules).IsEquivalentTo(["Catalog"]);
    }
}
