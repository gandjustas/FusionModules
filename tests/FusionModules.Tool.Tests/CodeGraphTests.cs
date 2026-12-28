using FusionModules.Tool.Probe;

namespace FusionModules.Tool.Tests;

/// <summary>
/// What evaluate reads off the source and where the walk goes from the entries: the links a member
/// makes, the entries the source and an inventory name, and what a call to an interface reaches.
/// </summary>
public class CodeGraphTests
{
    [Test]
    public async Task AMappedLambda_IsAnEntryOfItsOwn_ApartFromTheMethodThatMapsIt()
    {
        var analysis = Code.Analyze(Shop.Projects());
        var graph = analysis.Graph;

        var handlers = graph.Nodes.Where(n => n.Kind == NodeKind.Handler).Select(n => n.Name).ToList();
        await Assert.That(handlers).IsEquivalentTo(
        [
            "Program.<Main>$ → MapGet /health",
            "Shop.Catalog.CatalogEndpoints.Map → MapGet /catalog/items",
            "Shop.Catalog.CatalogEndpoints.Map → MapGet /catalog/refreshed",
            "Shop.Orders.OrderEndpoints.Map → MapPost /orders",
            "Shop.Orders.OrderEndpoints.Map → MapGet /orders/{id}",
        ]);

        // The lambda reaches the service; Map, which only maps, is wiring and is not reached at all.
        await Assert.That(analysis.Reach.Reached[graph.Node("Shop.Catalog.CatalogService.List")]).IsTrue();
        await Assert.That(analysis.Reach.Reached[graph.Node("Shop.Catalog.CatalogEndpoints.Map")]).IsFalse();
        await Assert.That(analysis.Reach.Reached[graph.Node("Program.<Main>$")]).IsFalse();
    }

    [Test]
    public async Task AnMvcController_IsEntriesByItsActions_NotAFilter_WhileAFilterIsOne()
    {
        // MVC's Controller implements IActionFilter: eShop's Quickstart controllers were cross-cutting filters, and their view models
        // verticals with no entries.
        var analysis = Code.Analyze([Code.Program("App", [],
            ("Program.cs", "return;"),
            ("HomeController.cs", "namespace App; public class HomeController : Microsoft.AspNetCore.Mvc.Controller { public string Index() => \"i\"; }"),
            ("AuditFilter.cs", "namespace App; public class AuditFilter : Microsoft.AspNetCore.Mvc.Filters.IActionFilter { public void OnActionExecuting(object context) { } }"))]);
        var graph = analysis.Graph;

        await Assert.That(graph[graph.Node("App.HomeController")].Entry).IsNull();
        await Assert.That(graph[graph.Node("App.HomeController.Index")].Entry).IsNotNull();
        await Assert.That(graph[graph.Node("App.AuditFilter")].Entry).IsEqualTo("filter");
    }

    [Test]
    public async Task ARazorPage_IsAPage_NotAFilter_ByItsHandlers_OrByItselfWhereItHasNoneOfItsOwn()
    {
        // PageModel implements IPageFilter and IAsyncPageFilter: every page was a cross-cutting filter, and its code the host's.
        var analysis = Code.Analyze([Code.Program("App", [],
            ("Program.cs", "return;"),
            ("Pages/Login.cshtml.cs", "namespace App.Pages; public class LoginModel : Microsoft.AspNetCore.Mvc.RazorPages.PageModel { public void OnGet() { } public void OnPost() { } }"),
            ("Pages/ListPage.cs", "namespace App.Pages; public abstract class ListPage : Microsoft.AspNetCore.Mvc.RazorPages.PageModel { public string OnGet() => Title; protected abstract string Title { get; } }"),
            ("Pages/Orders.cshtml.cs", "namespace App.Pages; public class OrdersModel : ListPage { protected override string Title => \"o\"; }"),
            ("Pages/Privacy.cshtml.cs", "namespace App.Pages; public class PrivacyModel : Microsoft.AspNetCore.Mvc.RazorPages.PageModel { }"),
            ("PageTimer.cs", "namespace App; public class PageTimer : Microsoft.AspNetCore.Mvc.Filters.IPageFilter { public void OnPageHandlerExecuting(object context) { } }"))]);
        var graph = analysis.Graph;

        await Assert.That(analysis.Reach.Entries.Select(e => $"{graph[e].Entry} {graph[e].Name}")).IsEquivalentTo(
        [
            "page App.Pages.LoginModel.OnGet", "page App.Pages.LoginModel.OnPost", "page App.Pages.ListPage.OnGet",
            "page App.Pages.OrdersModel", "page App.Pages.PrivacyModel", "filter App.PageTimer",
        ]);
    }

    [Test]
    public async Task TheReportOfTheGeneratedValidateModules_IsNoEntryOfTheApplication()
    {
        var analysis = Code.Analyze([Code.Program("App", [],
            ("Program.cs", "return;"),
            ("FusionModules.KnownModules.g.cs", "namespace Microsoft.Extensions.Hosting; static class FusionModulesHostApplicationBuilderExtensions { sealed class NoModulesReport : IHostedService { public System.Threading.Tasks.Task StartAsync(System.Threading.CancellationToken token) => null; public System.Threading.Tasks.Task StopAsync(System.Threading.CancellationToken token) => null; } }"),
            ("Worker.cs", "namespace App; public class Worker : Microsoft.Extensions.Hosting.IHostedService { public System.Threading.Tasks.Task StartAsync(System.Threading.CancellationToken token) => null; public System.Threading.Tasks.Task StopAsync(System.Threading.CancellationToken token) => null; }"))]);

        await Assert.That(analysis.Reach.Entries.Where(entry => analysis.Graph[entry].Entry == "hosted").Select(entry => analysis.Graph[entry].Name)).IsEquivalentTo(["App.Worker.StartAsync"]);
    }

    [Test]
    public async Task TheSourceNamesItsEntries_AWorkerOnce_AnEventsHandler_AndNotTheCodeThatPublishes()
    {
        var analysis = Code.Analyze(Shop.Projects());
        var entries = analysis.Reach.Entries.Select(e => (analysis.Graph[e].Entry!, analysis.Graph[e].Name)).ToList();

        await Assert.That(entries).Contains(("hosted", "Shop.Billing.InvoiceReminder.ExecuteAsync"));
        await Assert.That(entries).Contains(("event", "Shop.Billing.OrderPlacedHandler.Handle"));
        // The worker is one entry, not its type and its method.
        await Assert.That(entries.Count(e => e.Item1 == "hosted")).IsEqualTo(1);

        // Publishing an event does not reach its handler: that is what lets two modules talk through it.
        var links = analysis.Reach.Links.Keys;
        var handler = analysis.Graph.Node("Shop.Billing.OrderPlacedHandler.Handle");
        await Assert.That(links.Any(l => l.To == handler)).IsFalse();
    }

    [Test]
    public async Task APrimaryConstructorsParameter_IsTheTypesState_SetByTheConstructorAndReadByTheMembers()
    {
        var graph = Code.Analyze(Shop.Projects()).Graph;

        var captured = graph.Node("Shop.Catalog.CatalogService.context");
        await Assert.That(graph[captured].Role).IsEqualTo(CohesionRole.State);
        await Assert.That(graph.Links.ContainsKey((graph.Node("Shop.Catalog.CatalogService.ctor"), captured))).IsTrue();
        await Assert.That(graph.Links.ContainsKey((graph.Node("Shop.Catalog.CatalogService.List"), captured))).IsTrue();
        await Assert.That(graph.Links.ContainsKey((graph.Node("Shop.Catalog.CatalogService.Refreshed"), captured))).IsFalse();
    }

    [Test]
    public async Task ACallToAnInterface_GoesToEveryImplementation_UntilAnInventorySaysWhatTheContainerRegisters()
    {
        Code.Project[] projects =
        [
            Code.Program("App", [],
                ("Program.cs", """
                    using Microsoft.AspNetCore.Builder;

                    var app = WebApplication.Create();
                    app.MapGet("/now", (App.IClock clock) => clock.Now());
                    app.Run();
                    """),
                ("Clocks.cs", """
                    namespace App;

                    public interface IClock { string Now(); }

                    public class SystemClock : IClock { public string Now() => DateTime.UtcNow.ToString(); }

                    public class FrozenClock : IClock { public string Now() => "then"; }
                    """)),
        ];

        var without = Code.Analyze(projects);
        await Assert.That(without.Reach.Reached[without.Graph.Node("App.SystemClock.Now")]).IsTrue();
        await Assert.That(without.Reach.Reached[without.Graph.Node("App.FrozenClock.Now")]).IsTrue();
        await Assert.That((without.Reach.ResolvedByContainer, without.Reach.ResolvedToAll)).IsEqualTo((0, 1));

        var runtime = new ProbeOutput
        {
            Status = "started",
            Services = [new ProbeService { ServiceType = "App.IClock", Implementation = "type", ImplementationType = "App.SystemClock", Lifetime = "Singleton" }],
            Endpoints = [new ProbeEndpoint { Route = "/now", Kind = "minimal", Handler = "Program.<<Main>$>b__0_0" }],
        };
        var with = Code.Analyze(projects, "pareto", ("App", runtime));
        await Assert.That(with.Reach.Reached[with.Graph.Node("App.SystemClock.Now")]).IsTrue();
        await Assert.That(with.Reach.Reached[with.Graph.Node("App.FrozenClock.Now")]).IsFalse();
        await Assert.That((with.Reach.ResolvedByContainer, with.Reach.ResolvedToAll)).IsEqualTo((1, 0));
        await Assert.That(with.Hosts.Single().State).IsEqualTo("complete");

        // The implementation depends on its contract: that is the way the link is counted.
        await Assert.That(with.Reach.Links.ContainsKey((with.Graph.Node("App.SystemClock.Now"), with.Graph.Node("App.IClock.Now")))).IsTrue();
    }

    [Test]
    public async Task AnInventorysEntries_AreMarkedOnTheirNodes_AndWhatTheSourceDoesNotHaveIsListed()
    {
        Code.Project[] projects =
        [
            Code.Program("App", [],
                ("Program.cs", """
                    Microsoft.AspNetCore.Builder.WebApplication.Create().Run();
                    """),
                ("Things.cs", """
                    using Microsoft.AspNetCore.Mvc;

                    namespace App;

                    public class Legacy
                    {
                        public string Report() => "report";

                        public string Other() => "other";
                    }

                    public class Sweeper
                    {
                        public void Sweep() { }
                    }
                    """)),
        ];
        var runtime = new ProbeOutput
        {
            Status = "started",
            Services = [],
            // A handler the source would not have taken for one, a hosted service by its type, and the framework's own.
            Endpoints =
            [
                new ProbeEndpoint { Route = "/report", Kind = "other", Handler = "App.Legacy.Report" },
                new ProbeEndpoint { Route = "/health", Kind = "other", Handler = "Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckMiddleware.InvokeAsync" },
                new ProbeEndpoint { Kind = "static-assets" },
            ],
            HostedServices = [new ProbeHostedService { Type = "App.Sweeper", Application = true }, new ProbeHostedService { Type = "Microsoft.Extensions.Hosting.Internal.Host", Application = false }],
        };

        var analysis = Code.Analyze(projects, "pareto", ("App", runtime));

        await Assert.That(analysis.Graph[analysis.Graph.Node("App.Legacy.Report")].Entry).IsEqualTo("endpoint");
        await Assert.That(analysis.Graph[analysis.Graph.Node("App.Legacy.Other")].Entry).IsNull();
        await Assert.That(analysis.Graph[analysis.Graph.Node("App.Sweeper")].Entry).IsEqualTo("hosted");
        await Assert.That(analysis.Unmatched).IsEquivalentTo(["endpoint Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckMiddleware.InvokeAsync"]);
    }

    [Test]
    [Arguments("Program.<<Main>$>b__0_1", "Program", "lambda in Main")]
    [Arguments("Shop.Catalog.CatalogApi.<Map>b__0_0", "Shop.Catalog.CatalogApi", "lambda in Map")]
    [Arguments("Shop.Catalog.CatalogApi.GetItemById", "Shop.Catalog.CatalogApi", "GetItemById")]
    [Arguments("Shop.Hubs.ChatHub", "Shop.Hubs", "ChatHub")]
    public async Task AHandlersName_IsItsTypeAndItsMethod_OrTheMethodItsLambdaIsWrittenIn(string handler, string type, string method)
    {
        await Assert.That(RuntimeFacts.SplitHandler(handler)).IsEqualTo((type, method));
    }

    [Test]
    public async Task AProgramWithoutAHost_IsEnteredAtMain_AndAHostThatRunsIsNot()
    {
        Code.Project[] projects =
        [
            Code.Program("Seeder", [],
                ("Program.cs", """
                    Seeder.Seed.Run();
                    """),
                ("Seed.cs", """
                    namespace Seeder;

                    public static class Seed { public static void Run() { } }
                    """)),
            Code.Program("Web", [],
                ("Program.cs", """
                    using Microsoft.AspNetCore.Builder;

                    var app = WebApplication.Create();
                    app.MapGet("/", () => Web.Home.Page());
                    Web.Wiring.Add();
                    app.Run();
                    """),
                ("Home.cs", """
                    namespace Web;

                    public static class Home { public static string Page() => "home"; }

                    public static class Wiring { public static void Add() { } }
                    """)),
        ];

        var analysis = Code.Analyze(projects, "pareto",
            ("Seeder", new ProbeOutput { Status = "skipped" }),
            ("Web", new ProbeOutput { Status = "started", Services = [], Endpoints = [new ProbeEndpoint { Route = "/", Kind = "minimal", Handler = "Program.<<Main>$>b__0_0", Assembly = "Web" }] }));

        await Assert.That(analysis.Hosts.Select(h => (h.Service, h.State))).IsEquivalentTo([("Seeder", "program"), ("Web", "complete")]);
        await Assert.That(analysis.Mains.Select(m => analysis.Graph[m].Project)).IsEquivalentTo(["Seeder"]);
        await Assert.That(analysis.Reach.Reached[analysis.Graph.Node("Seeder.Seed.Run")]).IsTrue();
        await Assert.That(analysis.Reach.Reached[analysis.Graph.Node("Web.Home.Page")]).IsTrue();
        // The host's Main is wiring: what only it calls is not reached.
        await Assert.That(analysis.Reach.Reached[analysis.Graph.Node("Web.Wiring.Add")]).IsFalse();
    }

    [Test]
    public async Task TwoProgramsTopLevelStatements_AreTwoNodes_ASymbolsIdHasItsAssembly()
    {
        Code.Project[] projects =
        [
            Code.Program("One", [], ("Program.cs", "System.Console.WriteLine(1);")),
            Code.Program("Two", [], ("Program.cs", "System.Console.WriteLine(2);")),
        ];

        var graph = Code.Analyze(projects).Graph;

        await Assert.That(graph.Nodes.Count(n => n.Name == "Program")).IsEqualTo(2);
        await Assert.That(graph.Mains.Keys).IsEquivalentTo(["One", "Two"]);
    }

    [Test]
    public async Task AMediatorsRequest_ReachesItsHandler()
    {
        Code.Project[] projects =
        [
            Code.Program("App", [],
                ("Program.cs", """
                    using Microsoft.AspNetCore.Builder;

                    var app = WebApplication.Create();
                    app.MapGet("/price", () => new App.GetPrice(1));
                    app.Run();
                    """),
                ("Prices.cs", """
                    using MediatR;

                    namespace App;

                    public record GetPrice(int Id);

                    public class GetPriceHandler : IRequestHandler<GetPrice, decimal>
                    {
                        public Task<decimal> Handle(GetPrice request, CancellationToken cancellationToken) => Task.FromResult(Lookup(request.Id));

                        private static decimal Lookup(int id) => id;
                    }
                    """)),
        ];

        var analysis = Code.Analyze(projects);

        await Assert.That(analysis.Reach.Reached[analysis.Graph.Node("App.GetPriceHandler.Lookup")]).IsTrue();
    }

    [Test]
    public async Task AHostThatDidNotStart_StopsTheAnalysis_UnlessAPartialInventoryIsAllowed()
    {
        var projects = Shop.Projects();
        var failed = Code.Inventory(projects, ("Shop", new ProbeOutput { Status = "failed", Errors = [new ProbeError { Stage = "build", Message = "No connection string." }] }));
        var built = Code.Inventory(projects, ("Shop", new ProbeOutput { Status = "built", Services = [], Errors = [new ProbeError { Stage = "startup", Message = "No database." }] }));

        await Assert.That(Analyzer.HostStates(failed, new EvaluateOptions()).Single().State).IsEqualTo("incomplete");
        await Assert.That(Analyzer.HostStates(failed, new EvaluateOptions()).Single().Why).IsEqualTo("failed — build: No connection string.");
        // The registrations were captured when the host was built: usable, and said to be partial.
        await Assert.That(Analyzer.HostStates(built, new EvaluateOptions()).Single().State).IsEqualTo("partial");
        await Assert.That(Analyzer.HostStates(Code.Inventory(projects), new EvaluateOptions { NoInventory = true }).Single().State).IsEqualTo("static");
    }

    [Test]
    public async Task AHostIsMatchedToItsProject_WhateverTheCaseOfItsPath_AsTheOtherPathsOfTheInventoryAre()
    {
        var projects = Shop.Projects();
        var built = Code.Inventory(projects, ("Shop", new ProbeOutput { Status = "built", Services = [] }));
        // A console program that built its host and returned is entered at Main; its project is found by the host's path, as written in the file.
        built.Projects.Single(p => p.Name == "Shop").Kind = "console";
        built.Hosts.Single().Project = built.Hosts.Single().Project.ToUpperInvariant();

        await Assert.That(Analyzer.HostStates(built, new EvaluateOptions()).Single().State).IsEqualTo("program");
    }

    [Test]
    public async Task AMetadataName_IsTheNamespaceAndTheNameOfTheType_ComparedWhole()
    {
        var compilation = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create(
            "Names",
            [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText("""
                namespace A.B { public class C { public class Inner { } } public class D<T> { } }
                namespace B { public class C { } }
                public class Global { }
                """)]);

        Microsoft.CodeAnalysis.INamedTypeSymbol Type(string name) => compilation.GetTypeByMetadataName(name)!;

        await Assert.That(CodeFacts.HasMetadataName(Type("A.B.C"), "A.B.C")).IsTrue();
        await Assert.That(CodeFacts.HasMetadataName(Type("A.B.C"), "B.C")).IsFalse();
        await Assert.That(CodeFacts.HasMetadataName(Type("A.B.C"), "A.B.CC")).IsFalse();
        await Assert.That(CodeFacts.HasMetadataName(Type("A.B.C"), "XA.B.C")).IsFalse();
        await Assert.That(CodeFacts.HasMetadataName(Type("B.C"), "B.C")).IsTrue();
        await Assert.That(CodeFacts.HasMetadataName(Type("B.C"), "A.B.C")).IsFalse();
        await Assert.That(CodeFacts.HasMetadataName(Type("A.B.D`1"), "A.B.D`1")).IsTrue();
        await Assert.That(CodeFacts.HasMetadataName(Type("A.B.D`1"), "A.B.D")).IsFalse();
        await Assert.That(CodeFacts.HasMetadataName(Type("Global"), "Global")).IsTrue();
        await Assert.That(CodeFacts.HasMetadataName(Type("Global"), ".Global")).IsFalse();
        await Assert.That(CodeFacts.HasMetadataName(Type("Global"), "A.Global")).IsFalse();
        // A nested type is named by its container's namespace and its own name.
        await Assert.That(CodeFacts.HasMetadataName(Type("A.B.C+Inner"), "A.B.Inner")).IsTrue();
    }

    /// <summary>Of 41 open solutions, those on these frameworks read as nearly empty without an inventory: ardalis' template had 12 types of 71 reached.</summary>
    [Test]
    public async Task TheHandlersOfFastEndpoints_Quartz_CapAndWolverine_AreEntries()
    {
        var analysis = Code.Of(("App.cs", """
            namespace FastEndpoints { public abstract class BaseEndpoint { } public abstract class Endpoint<T> : BaseEndpoint { public virtual void Configure() { } public virtual Task HandleAsync(T request) => Task.CompletedTask; public virtual Task ExecuteAsync(T request) => Task.CompletedTask; } }
            namespace Quartz { public interface IJob { Task Execute(object context); } }
            namespace DotNetCore.CAP { public sealed class CapSubscribeAttribute(string name) : Attribute { public string Name => name; } }
            namespace Wolverine.Http { public abstract class WolverineHttpMethodAttribute : Attribute; public sealed class WolverineGetAttribute(string route) : WolverineHttpMethodAttribute { public string Route => route; } }
            namespace App
            {
                public class Get : FastEndpoints.Endpoint<int> { public override void Configure() { } public override Task HandleAsync(int request) => Task.CompletedTask; public Task Other() => Task.CompletedTask; }
                public class Nightly : Quartz.IJob { public Task Execute(object context) => Task.CompletedTask; }
                public class Subscriber { [DotNetCore.CAP.CapSubscribe("paid")] public void On(string id) { } }
                public static class Orders { [Wolverine.Http.WolverineGet("/orders")] public static string List() => ""; }
                public class PlainHandler { public void Handle(string message) { } }
            }
            """));

        var entries = analysis.Graph.Nodes.Where(node => node.Entry is not null && node.Name.StartsWith("App.", StringComparison.Ordinal)).Select(node => $"{node.Entry} {node.Name}").Order(StringComparer.Ordinal);

        // PlainHandler is Wolverine's only where Wolverine is referenced.
        await Assert.That(string.Join('\n', entries)).IsEqualTo("endpoint App.Get.HandleAsync\nendpoint App.Orders.List\nevent App.Subscriber.On\nhosted App.Nightly.Execute");
    }

    [Test]
    public async Task WhereNoEntryReachesMostOfTheCode_ThatIsTheFirstThingSaid()
    {
        // With the Program of the top-level statements, which no entry leads to either.
        var unseen = string.Concat(Enumerable.Range(0, 25).Select(i => $"public class Rule{i} {{ public int Value => {i}; }}\n"));
        var document = Code.Evaluation([Code.Program("App", [], ("Program.cs", "return;"), ("App.cs", $"namespace App;\npublic class Home : Microsoft.AspNetCore.Mvc.ControllerBase {{ public string Index() => \"\"; }}\n{unseen}"))]);
        document.Inventory.Source = "none";

        var summary = EvaluateSummary.Of(document);

        await Assert.That(summary.Findings[0].Kind).IsEqualTo("entries-unknown");
        await Assert.That(summary.Findings[0].Text).StartsWith("26 types of 27 are reached by no entry the source shows");
        await Assert.That(summary.FirstStep!.Command!).DoesNotContain("--no-inventory");
    }
}
