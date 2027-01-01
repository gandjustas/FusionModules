using System.Xml.Linq;

namespace FusionModules.Tool.Tests;

/// <summary>
/// join's step 3 over files, in an overlay, nothing built: a service's project made a library, and the
/// wave a library needs that no rule reports. Cases from the seven solutions:
/// ms-sample's FluentValidation, run-aspnetcore's protobuf and Carter, eShop's tests with
/// their mocks, MultiShop's wwwroot.
/// </summary>
public class JoinLibraryTests
{
    /// <summary>
    /// The analyzers report a round's diagnostics as their threads finish, another order each run; the fixes are applied, and the note
    /// of them lists them, in the order of file and place — whatever order they came in.
    /// </summary>
    [Test]
    public async Task TheDiagnosticsOfARound_AreFixedInTheOrderOfFileAndPlace_WhateverOrderTheyComeIn()
    {
        var descriptor = new Microsoft.CodeAnalysis.DiagnosticDescriptor("MOD0001", "t", "Type '{0}' is public", "c", Microsoft.CodeAnalysis.DiagnosticSeverity.Warning, true);
        var b = Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText("class B1 { } class B2 { }", path: "/p/B.cs");
        var a = Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText("class A1 { } class A2 { }", path: "/p/A.cs");
        Microsoft.CodeAnalysis.Diagnostic At(Microsoft.CodeAnalysis.SyntaxTree tree, int start, string name) =>
            Microsoft.CodeAnalysis.Diagnostic.Create(descriptor, Microsoft.CodeAnalysis.Location.Create(tree, new Microsoft.CodeAnalysis.Text.TextSpan(start, 2)), name);
        var expected = new[] { At(a, 0, "A1"), At(a, 12, "A2"), At(b, 0, "B1"), At(b, 12, "B2") };

        foreach (var permutation in Permutations(expected))
        {
            var ordered = Joiner.InFixOrder(permutation);
            await Assert.That(ordered.Select(d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)))
                .IsEquivalentTo(expected.Select(d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)), TUnit.Assertions.Enums.CollectionOrdering.Matching);
        }
    }

    private static IEnumerable<T[]> Permutations<T>(T[] items)
    {
        if (items.Length <= 1)
        {
            yield return items;
            yield break;
        }

        for (var i = 0; i < items.Length; i++)
        {
            foreach (var rest in Permutations([.. items.Where((_, index) => index != i)]))
            {
                yield return [items[i], .. rest];
            }
        }
    }

    private static ProjectInfo Service(string name) => new() { Path = $"{name}/{name}.csproj", Name = name, AssemblyName = name, OutputType = "Exe" };

    [Test]
    public async Task AWebService_IsALibrary_ItsSdkTheRazorOne_WithItsWwwrootServedAtTheRoot_NoOpenApiBuild()
    {
        using var fixture = new Fixture(
            ("Catalog/Catalog.csproj", """
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                    <OpenApiGenerateDocuments>true</OpenApiGenerateDocuments>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="Microsoft.Extensions.ApiDescription.Server" Version="10.0.0" />
                  </ItemGroup>
                </Project>
                """),
            ("Catalog/wwwroot/css/site.css", "body {}"));
        var joiner = Joiner.Over(fixture.Root);
        var overlay = new Overlay();
        Files.Overlay = overlay;
        try
        {
            joiner.MakeLibrary(fixture["Catalog/Catalog.csproj"], Service("Catalog"));
        }
        finally
        {
            Files.Overlay = null;
        }

        var project = overlay.Text(fixture["Catalog/Catalog.csproj"])!;
        await Assert.That(project).Contains("Sdk=\"Microsoft.NET.Sdk.Razor\"");
        await Assert.That(project).Contains("<FrameworkReference Include=\"Microsoft.AspNetCore.App\" />");
        await Assert.That(project).Contains("<Using Include=\"Microsoft.AspNetCore.Builder\" />");
        await Assert.That(project).DoesNotContain("OutputType").And.DoesNotContain("OpenApi").And.DoesNotContain("ApiDescription");
        await Assert.That(project).Contains("<AssemblyName>Catalog</AssemblyName>");
        await Assert.That(project).Contains("<StaticWebAssetBasePath>/</StaticWebAssetBasePath>");
        await Assert.That(await File.ReadAllTextAsync(fixture["Catalog/Catalog.csproj"])).Contains("Microsoft.NET.Sdk.Web").Because("nothing is on disk before the end");
    }

    [Test]
    [Arguments("Shop/wwwroot/site.css", "Shop/appsettings.json", true)]
    [Arguments("Shop/Orders.cs", "Shop/appsettings.json", false)]
    [Arguments("Shop/wwwroot/site.css", "Shop/data.json", false)]
    public async Task ASettingsFileOfAModuleWithAWebRoot_IsNotPublishedBesideTheHosts(string file, string settings, bool kept)
    {
        // The second case: the Razor SDK publishes every .json, so the joined host's `dotnet publish` was NETSDK1152 —
        // Shopping.Web's appsettings.json and the host's at one path —, and nothing had said so: join does not publish.
        using var fixture = new Fixture(("Shop/Shop.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n</Project>\n"), (file, "\n"), (settings, "{}\n"));
        var joiner = Joiner.Over(fixture.Root);
        var overlay = new Overlay();
        Files.Overlay = overlay;
        try
        {
            joiner.MakeLibrary(fixture["Shop/Shop.csproj"], Service("Shop"));
        }
        finally
        {
            Files.Overlay = null;
        }

        var project = overlay.Text(fixture["Shop/Shop.csproj"])!;
        await Assert.That(project.Contains("<Content Update=\"appsettings*.json\" CopyToPublishDirectory=\"Never\" />", StringComparison.Ordinal)).IsEqualTo(kept).Because(project);
    }

    [Test]
    [Arguments("Shop/wwwroot/site.css", "Content")]
    [Arguments("Shop/Orders.cs", "None")]
    public async Task AFileTheProjectCopies_KeepsItsCopy_UnderTheSdkTheLibraryGets(string file, string type)
    {
        // Every .json is Content of the Razor SDK and a None item of Microsoft.NET.Sdk: an update of the other type updates nothing.
        using var fixture = new Fixture(
            ("Shop/Shop.csproj", """
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <ItemGroup>
                    <Content Update="appsettings.json" CopyToOutputDirectory="Always" />
                    <Content Update="Setup\seed.json" CopyToOutputDirectory="PreserveNewest" />
                  </ItemGroup>
                </Project>
                """),
            (file, "\n"), ("Shop/appsettings.json", "{}\n"), ("Shop/Setup/seed.json", "{}\n"));
        var joiner = Joiner.Over(fixture.Root);
        var overlay = new Overlay();
        Files.Overlay = overlay;
        try
        {
            joiner.MakeLibrary(fixture["Shop/Shop.csproj"], Service("Shop"));
        }
        finally
        {
            Files.Overlay = null;
        }

        var project = overlay.Text(fixture["Shop/Shop.csproj"])!;
        await Assert.That(project).Contains($"<{type} Update=\"Setup\\seed.json\" CopyToOutputDirectory=\"PreserveNewest\" />");
        await Assert.That(project).Contains($"<{type} Update=\"appsettings*.json\" CopyToPublishDirectory=\"Never\" />");
    }

    [Test]
    public async Task AContentUpdateOfTheWebSdk_IsANoneUpdate_InTheLibrary()
    {
        // eShop: convert's content-root edit copied Setup\catalog.json by <Content Update>; join made
        // Catalog.API a Microsoft.NET.Sdk library, where the file is a None item — the update updated nothing, and the
        // host's output had no Setup/catalog.json.
        using var fixture = new Fixture(
            ("Catalog/Catalog.csproj", """
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <ItemGroup>
                    <Content Update="Setup\catalog.json" CopyToOutputDirectory="PreserveNewest" />
                  </ItemGroup>
                </Project>
                """));
        var joiner = Joiner.Over(fixture.Root);
        var overlay = new Overlay();
        Files.Overlay = overlay;
        try
        {
            joiner.MakeLibrary(fixture["Catalog/Catalog.csproj"], Service("Catalog"));
        }
        finally
        {
            Files.Overlay = null;
        }

        var project = overlay.Text(fixture["Catalog/Catalog.csproj"])!;
        await Assert.That(project).Contains("Sdk=\"Microsoft.NET.Sdk\"");
        await Assert.That(project).Contains("<None Update=\"Setup\\catalog.json\" CopyToOutputDirectory=\"PreserveNewest\" />").And.DoesNotContain("<Content");
    }

    [Test]
    [Arguments("Microsoft.NET.Sdk.Web")]
    [Arguments("Microsoft.NET.Sdk.Worker")]
    public async Task TheFilesTheServicesSdkCopiedToItsOutput_AreCopiedByTheLibraryToo(string sdk)
    {
        // eShop's Setup\catalog.json, which no line of its project names: Sdk.Web copies every .json and .config to the output,
        // Microsoft.NET.Sdk none. join said nothing, and the joined host started with an empty catalog.
        using var fixture = new Fixture(
            ("Catalog/Catalog.csproj", $"""
                <Project Sdk="{sdk}">
                  <ItemGroup>
                    <Content Update="Setup\own.json" CopyToOutputDirectory="Always" />
                    <Content Update="Setup\never.json"><CopyToOutputDirectory>Never</CopyToOutputDirectory></Content>
                    <Content Remove="Gone\**" />
                  </ItemGroup>
                </Project>
                """),
            ("Catalog/Setup/catalog.json", "[]"), ("Catalog/Setup/own.json", "[]"), ("Catalog/Setup/never.json", "[]"), ("Catalog/Setup/readme.txt", "-"),
            ("Catalog/Gone/old.json", "[]"), ("Catalog/nlog.config", "<nlog />"), ("Catalog/rules.json", "[]"),
            ("Catalog/Texts/de.json", "{}"), ("Catalog/Texts/en.json", "{}"),
            ("Catalog/appsettings.json", "{}"), ("Catalog/appsettings.Development.json", "{}"), ("Catalog/Properties/launchSettings.json", "{}"),
            ("Catalog/package.json", "{}"), ("Catalog/tsconfig.json", "{}"), ("Catalog/web.config", "<configuration />"), ("Catalog/bin/Debug/x.json", "{}"));

        var (project, report) = Library(fixture, "Catalog");

        await Assert.That(Copied(project)).IsEquivalentTo(["Setup\\own.json", "Setup\\catalog.json", "nlog.config", "rules.json", "Texts\\de.json", "Texts\\en.json"]).Because(project);
        await Assert.That(report.Steps).Contains(step => step.Contains("copied to the output as the", StringComparison.Ordinal) && step.Contains("Setup\\catalog.json", StringComparison.Ordinal)).Because(string.Join("\n", report.Steps));
    }

    [Test]
    public async Task AFileOfTwoServicesAtOnePathOfTheOutput_IsTheFirstOnes_AndALineSaysSo()
    {
        // Each service had an output of its own; one host has one, and a publish of two files at one path is NETSDK1152.
        using var fixture = new Fixture(
            ("Catalog/Catalog.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n</Project>\n"), ("Catalog/Setup/seed.json", "[1]"),
            ("Orders/Orders.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n</Project>\n"), ("Orders/Setup/seed.json", "[2]"), ("Orders/Setup/orders.json", "[3]"));
        var joiner = Joiner.Over(fixture.Root);
        var overlay = new Overlay();
        Files.Overlay = overlay;
        try
        {
            joiner.MakeLibrary(fixture["Catalog/Catalog.csproj"], Service("Catalog"));
            joiner.MakeLibrary(fixture["Orders/Orders.csproj"], Service("Orders"));
        }
        finally
        {
            Files.Overlay = null;
        }

        await Assert.That(Copied(overlay.Text(fixture["Catalog/Catalog.csproj"])!)).IsEquivalentTo(["Setup\\seed.json"]);
        await Assert.That(Copied(overlay.Text(fixture["Orders/Orders.csproj"])!)).IsEquivalentTo(["Setup\\orders.json"]);
        await Assert.That(joiner.Report.Said()).Contains(note => note.Contains("Orders/Setup/seed.json", StringComparison.Ordinal) && note.Contains("Catalog/Setup/seed.json", StringComparison.Ordinal))
            .Because(string.Join("\n", joiner.Report.Said()));
    }

    /// <summary>A service's project made a library, as join would write it, and what the report says.</summary>
    private static (string Project, JoinReport Report) Library(Fixture fixture, string name)
    {
        var joiner = Joiner.Over(fixture.Root);
        var overlay = new Overlay();
        Files.Overlay = overlay;
        try
        {
            joiner.MakeLibrary(fixture[$"{name}/{name}.csproj"], Service(name));
        }
        finally
        {
            Files.Overlay = null;
        }

        return (overlay.Text(fixture[$"{name}/{name}.csproj"])!, joiner.Report);
    }

    /// <summary>The files a project's items copy to the output.</summary>
    private static List<string> Copied(string project) =>
        [.. XDocument.Parse(project).Descendants().Where(item => (string?)item.Attribute("CopyToOutputDirectory") is "PreserveNewest" or "Always" && item.Name.LocalName == "None").SelectMany(item => ((string)item.Attribute("Update")!).Split(';'))];

    [Test]
    public async Task TwoServicesWithOneFileInWwwroot_TheSecondIsServedUnderItsOwnPath_ItsViewsNameItThere()
    {
        // eShop's Identity under /identity.api: its views' ~/css/site.css, ~/lib/… gave a sign-in page without styles.
        using var fixture = new Fixture(
            ("Web/Web.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n</Project>\n"),
            ("Web/wwwroot/css/site.css", "a {}"),
            ("Admin/Admin.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n</Project>\n"),
            ("Admin/wwwroot/css/site.css", "b {}"),
            ("Admin/wwwroot/lib/bootstrap/dist/css/bootstrap.min.css", "c {}"),
            ("Admin/Views/Shared/_Layout.cshtml", "<link rel=\"stylesheet\" href=\"~/lib/bootstrap/dist/css/bootstrap.min.css\" />\n<link rel=\"stylesheet\" href=\"~/css/site.css\" asp-append-version=\"true\" />\n<a href=\"~/grants\">Grants</a>\n<img src='~/favicon.png' />\n"));
        var joiner = Joiner.Over(fixture.Root);
        var overlay = new Overlay();
        Files.Overlay = overlay;
        try
        {
            joiner.MakeLibrary(fixture["Web/Web.csproj"], Service("Web"));
            joiner.MakeLibrary(fixture["Admin/Admin.csproj"], Service("Admin"));
        }
        finally
        {
            Files.Overlay = null;
        }

        await Assert.That(overlay.Text(fixture["Web/Web.csproj"])!).Contains("<StaticWebAssetBasePath>/</StaticWebAssetBasePath>");
        await Assert.That(overlay.Text(fixture["Admin/Admin.csproj"])!).Contains("<StaticWebAssetBasePath>/admin</StaticWebAssetBasePath>");
        await Assert.That(overlay.Text(fixture["Admin/Views/Shared/_Layout.cshtml"])).IsEqualTo(
            "<link rel=\"stylesheet\" href=\"~/admin/lib/bootstrap/dist/css/bootstrap.min.css\" />\n<link rel=\"stylesheet\" href=\"~/admin/css/site.css\" asp-append-version=\"true\" />\n<a href=\"~/grants\">Grants</a>\n<img src='~/favicon.png' />\n");
    }

    [Test]
    public async Task AHostWithoutComponents_IsGivenBlazorsScripts_AndThePagesLinkItsStyles()
    {
        // eShopLite's frontend, a module: _framework/blazor.web.js was 404 in the host, and Store.styles.css is the host's by its name.
        using var fixture = new Fixture(
            ("Host/Host.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <PropertyGroup>\n    <TargetFramework>net10.0</TargetFramework>\n  </PropertyGroup>\n</Project>\n"),
            ("Shop/Shop.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <PropertyGroup>\n    <AssemblyName>My.Shop</AssemblyName>\n  </PropertyGroup>\n</Project>\n"),
            ("Shop/Shop.razor", "<p>Shop</p>\n"),
            ("Web/Web.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n</Project>\n"),
            ("Web/App.razor", "<link rel=\"stylesheet\" href=\"@Assets[\"Web.styles.css\"]\" />\n<link rel=\"stylesheet\" href=\"Other.Web.styles.css\" />\n"),
            ("Api/Api.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n</Project>\n"));
        var joiner = Joiner.Over(fixture.Root);
        var overlay = new Overlay();
        Files.Overlay = overlay;
        try
        {
            joiner.HostServesBlazor(fixture["Host/Host.csproj"], [Service("Api")]);
            await Assert.That(overlay.Text(fixture["Host/Host.csproj"])).IsNull();

            joiner.HostServesBlazor(fixture["Host/Host.csproj"], [Service("Api"), Service("Web")]);

            // A host with components of its own has them already.
            joiner.HostServesBlazor(fixture["Shop/Shop.csproj"], [Service("Web")]);
        }
        finally
        {
            Files.Overlay = null;
        }

        await Assert.That(overlay.Text(fixture["Host/Host.csproj"])!).Contains("<RequiresAspNetWebAssets>true</RequiresAspNetWebAssets>");
        await Assert.That(overlay.Text(fixture["Web/App.razor"])).IsEqualTo(
            "<link rel=\"stylesheet\" href=\"@Assets[\"Host.styles.css\"]\" />\n<link rel=\"stylesheet\" href=\"Other.Web.styles.css\" />\n");
        await Assert.That(overlay.Text(fixture["Shop/Shop.csproj"])).IsNull();
    }

    [Test]
    public async Task AMartenStoreInterface_StaysPublic_MartenGeneratesItsStore()
    {
        // run-aspnetcore: MOD0001's fix made IBasketStore (AddMartenStore<IBasketStore>) internal —
        // "CS0122: IBasketStore is inaccessible" in Marten's code generation at run time; join exit 0.
        using var fixture = new Fixture(
            ("Basket/Basket.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <ItemGroup>\n    <PackageReference Include=\"Marten\" />\n  </ItemGroup>\n</Project>\n"),
            ("Basket/IBasketStore.cs", "using Marten;\n\npublic interface IBasketStore : IDocumentStore\n{\n}\n"),
            ("Basket/Module.cs", "internal sealed class Module : ModuleBase\n{\n    protected override void ConfigureServices(IHostApplicationBuilder builder) =>\n        builder.Services.AddMartenStore<IBasketStore>(options => options.Connection(\"\"));\n}\n"));
        var joiner = Joiner.Over(fixture.Root);
        var overlay = new Overlay();
        Files.Overlay = overlay;
        HashSet<string> kept;
        try
        {
            kept = joiner.Wave(Path.Combine(fixture.Root, "Basket/Basket.csproj"), new InventoryDocument { Projects = [Service("Basket")] });
        }
        finally
        {
            Files.Overlay = null;
        }

        await Assert.That(kept).Contains("IBasketStore");
        await Assert.That(overlay.Text(fixture["Basket/.editorconfig"])!).Contains("Marten generates the store of AddMartenStore<T> at run time");
    }

    /// <summary>Aspire's shop: AddToCart.razor has a parameter of CatalogItem, MOD0001's fix made that internal, and the host's build stopped at CS0053.</summary>
    [Test]
    public async Task WhatAComponentShows_StaysPublic_AndItsCodeBehindToo()
    {
        using var fixture = new Fixture(
            ("Web/Web.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n"),
            ("Web/Models.cs", "public record CatalogItem(int Id);\npublic record Price(decimal Value);\npublic class CatalogClient { }\npublic record Line(int Id);\npublic interface IBadge { }\npublic class ShopComponent<T> { }\npublic record Kind(int Id);\npublic record Hidden(int Id);\n"),
            ("Web/AddToCart.razor", """
                @inherits ShopComponent<Kind>
                @implements IBadge
                @inject CatalogClient Client

                <button>@Item.Id</button>

                @code {
                    [Parameter, EditorRequired]
                    public required CatalogItem Item { get; set; }

                    [Parameter]
                    public EventCallback<List<Line>> Changed { get; set; }

                    private RenderFragment Row(Hidden hidden) => @<b>@hidden.Id }</b>;

                    [CascadingParameter]
                    public Price? Price { get; set; }

                    private Hidden? hidden;
                }
                """),
            ("Web/Counter.razor", "<p>@Count</p>\n"),
            ("Web/Counter.razor.cs", "public partial class Counter\n{\n    public int Count { get; set; }\n}\n"));
        var joiner = Joiner.Over(fixture.Root);
        var overlay = new Overlay();
        Files.Overlay = overlay;
        HashSet<string> kept;
        try
        {
            kept = joiner.Wave(Path.Combine(fixture.Root, "Web/Web.csproj"), new InventoryDocument { Projects = [Service("Web")] });
        }
        finally
        {
            Files.Overlay = null;
        }

        await Assert.That(kept).IsEquivalentTo(["CatalogItem", "Counter", "IBadge", "Kind", "Line", "Price", "ShopComponent"]);
        await Assert.That(overlay.Text(fixture["Web/.editorconfig"])!).Contains("# shown by the component AddToCart, which is public: CatalogItem, IBadge, Kind, Line, Price, ShopComponent");
    }

    [Test]
    public async Task TheWave_LetsTestsAndTheirMocksIn_MakesProtobufInternal_ScansInternalValidators_AndKeepsWhatReflectionFindsPublic()
    {
        using var fixture = new Fixture(
            ("Basket/Basket.csproj", """
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <ItemGroup>
                    <Protobuf Include="Protos/discount.proto" GrpcServices="Client" />
                  </ItemGroup>
                </Project>
                """),
            ("Basket/Validation.cs", "public static class Validation\n{\n    public static void Add(IServiceCollection services) => services.AddValidatorsFromAssembly(typeof(Validation).Assembly);\n}\n"),
            ("Basket/BasketModule.cs", "public sealed class BasketEndpoints : ICarterModule\n{\n    public void AddRoutes(IEndpointRouteBuilder app) { }\n}\n"),
            ("Basket/Consumer.cs", "public sealed class CheckoutConsumer : IConsumer<Checkout>\n{\n}\n\npublic sealed record Checkout(string Id);\n"),
            ("Basket/Messaging/IBasketBus.cs", "using MassTransit;\n\npublic interface IBasketBus : IBus\n{\n}\n"),
            ("Basket.Tests/Basket.Tests.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />\n"),
            ("Basket.Tests/Fixture.cs", "public sealed class BasketFixture\n{\n    public Checkout Last { get; set; } = new(\"\");\n}\n"));
        var after = new InventoryDocument
        {
            Projects =
            [
                Service("Basket"),
                new ProjectInfo
                {
                    Path = "Basket.Tests/Basket.Tests.csproj",
                    Name = "Basket.Tests",
                    AssemblyName = "Basket.Tests",
                    IsTestProject = true,
                    ProjectReferences = ["Basket/Basket.csproj"],
                    PackageReferences = [new PackageInfo { Id = "Moq" }],
                },
            ],
        };
        var joiner = Joiner.Over(fixture.Root);
        var overlay = new Overlay();
        Files.Overlay = overlay;
        HashSet<string> kept;
        try
        {
            // As join has it: the solution's root and the inventory's path (eShop's tests/Ordering.UnitTests got none).
            kept = joiner.Wave(Path.Combine(fixture.Root, "Basket/Basket.csproj"), after);
        }
        finally
        {
            Files.Overlay = null;
        }

        var project = overlay.Text(fixture["Basket/Basket.csproj"])!;
        await Assert.That(project).Contains("<InternalsVisibleTo Include=\"Basket.Tests\" />").And.Contains("<InternalsVisibleTo Include=\"DynamicProxyGenAssembly2\" />");
        await Assert.That(project).Contains("Access=\"Internal\"");
        await Assert.That(overlay.Text(fixture["Basket/Validation.cs"])!).Contains("AddValidatorsFromAssembly(typeof(Validation).Assembly, includeInternalTypes: true)");
        await Assert.That(kept).IsEquivalentTo(["BasketEndpoints", "CheckoutConsumer", "IBasketBus", "Checkout"]);
        var editorconfig = overlay.Text(fixture["Basket/.editorconfig"])!;
        await Assert.That(editorconfig).Contains("# Carter finds its modules among public types: BasketEndpoints");
        await Assert.That(editorconfig).Contains("# a test project shows it in a public signature (Basket.Tests): Checkout");
        await Assert.That(editorconfig).Contains("fusion_modules_allowed_public_types = ");
    }

    [Test]
    public async Task EShopsServices_AWorkerIsALibrary_AnOwnAssetPathStays_AHostsAssetIsTheHosts()
    {
        // eShop: OrderProcessor on the Worker SDK (CS5001 once its program went); Identity.API's own
        // StaticWebAssetBasePath "identity" rewritten to "/"; WebApp, the host, with logo-footer.svg too.
        using var fixture = new Fixture(
            ("OrderProcessor/OrderProcessor.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Worker\">\n  <PropertyGroup>\n    <TargetFramework>net10.0</TargetFramework>\n  </PropertyGroup>\n</Project>\n"),
            ("Identity.API/Identity.API.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <PropertyGroup>\n    <StaticWebAssetBasePath>identity</StaticWebAssetBasePath>\n  </PropertyGroup>\n</Project>\n"),
            ("Identity.API/wwwroot/images/logo-footer.svg", "<svg/>"),
            ("WebhookClient/WebhookClient.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n</Project>\n"),
            ("WebhookClient/wwwroot/images/logo-footer.svg", "<svg/>"),
            ("WebApp/WebApp.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n</Project>\n"),
            ("WebApp/wwwroot/images/logo-footer.svg", "<svg/>"));
        var joiner = Joiner.Over(fixture.Root);
        var overlay = new Overlay();
        Files.Overlay = overlay;
        try
        {
            joiner.HostAtRoot(fixture["WebApp/WebApp.csproj"]);
            joiner.MakeLibrary(fixture["OrderProcessor/OrderProcessor.csproj"], Service("OrderProcessor"));
            joiner.MakeLibrary(fixture["Identity.API/Identity.API.csproj"], Service("Identity.API"));
            joiner.MakeLibrary(fixture["WebhookClient/WebhookClient.csproj"], Service("WebhookClient"));
        }
        finally
        {
            Files.Overlay = null;
        }

        var worker = overlay.Text(fixture["OrderProcessor/OrderProcessor.csproj"])!;
        await Assert.That(worker).Contains("Sdk=\"Microsoft.NET.Sdk\"").And.Contains("<Using Include=\"Microsoft.Extensions.Hosting\" />");
        await Assert.That(joiner.Report.Said()).Contains(note => note.StartsWith("OrderProcessor/OrderProcessor.csproj: Sdk Microsoft.NET.Sdk, with the Worker SDK's usings", StringComparison.Ordinal));
        await Assert.That(overlay.Text(fixture["Identity.API/Identity.API.csproj"])!).Contains("<StaticWebAssetBasePath>identity</StaticWebAssetBasePath>").And.DoesNotContain("<StaticWebAssetBasePath>/</StaticWebAssetBasePath>");
        await Assert.That(overlay.Text(fixture["WebhookClient/WebhookClient.csproj"])!).Contains("<StaticWebAssetBasePath>/webhookclient</StaticWebAssetBasePath>");
    }
}
