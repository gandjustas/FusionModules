using System.Text.Json;

namespace FusionModules.Tool.Tests;

/// <summary>
/// Projects of one name in one solution: each service's Application and Domain, the assembly named the same too.
/// EventualShop has 78 projects; evaluate read 9 of them and said nothing, and modularize stopped on an error of its own.
/// </summary>
public class SharedNamesTests
{
    private static ProjectInfo Project(string path) => new() { Path = path, Name = Path.GetFileNameWithoutExtension(path) };

    [Test]
    public async Task ProjectsOfOneName_AreNamedWithTheDirectoriesThatTellThemApart_AndTheOthersAsTheyWere()
    {
        List<ProjectInfo> projects =
        [
            Project("src/Services/Account/Command/Domain/Domain.csproj"), Project("src/Services/Order/Command/Domain/Domain.csproj"),
            Project("src/Services/Order/Query/Domain/Domain.csproj"), Project("src/Web/Web.csproj"),
            Project("a/Api.csproj"), Project("b/Api.csproj"), Project("a.Api/a.Api.csproj"),
        ];

        var shared = Names.TellApart(projects);

        await Assert.That(string.Join(' ', shared)).IsEqualTo("Api Domain");
        await Assert.That(string.Join(' ', projects.Select(project => project.Name))).IsEqualTo("Account.Command.Domain Order.Command.Domain Order.Query.Domain Web a.Api b.Api a.Api");
    }

    [Test]
    public async Task TwoServicesOfProjectsWithTheSameNames_AreAllRead_EachWithItsOwnTypes()
    {
        static (string, string)[] Service(string name) =>
        [
            ($"src/{name}/Domain/Domain.csproj", Fixture.Project()),
            ($"src/{name}/Domain/Thing.cs", $"namespace Domain; public class Thing {{ public string Name => \"{name}\"; }}"),
            ($"src/{name}/Application/Application.csproj", Fixture.Project(body: "  <ItemGroup><ProjectReference Include=\"..\\Domain\\Domain.csproj\" /></ItemGroup>")),
            ($"src/{name}/Application/UseCase.cs", $"namespace Application; public class UseCase {{ public string Of{name}() => new Domain.Thing().Name; }}"),
            ($"src/{name}/{name}.Api/{name}.Api.csproj", Fixture.Project("Microsoft.NET.Sdk.Web", "  <ItemGroup><ProjectReference Include=\"..\\Application\\Application.csproj\" /></ItemGroup>")),
            ($"src/{name}/{name}.Api/Program.cs", $"var app = WebApplication.CreateBuilder(args).Build();\napp.MapGet(\"/\", () => new Application.UseCase().Of{name}());\napp.Run();"),
        ];

        using var fixture = new Fixture([.. Service("Orders"), .. Service("Stock"),
            ("Shop.slnx", $"<Solution>{string.Concat(new[] { "Orders", "Stock" }.SelectMany(name => new[] { "Domain", "Application", name + ".Api" }.Select(project => $"<Project Path=\"src/{name}/{project}/{project}.csproj\" />")))}</Solution>")]);

        var (exitCode, output, error) = await TestSupport.RunToolAsync(fixture.Root, "evaluate", "Shop.slnx", "--no-inventory", "-o", "report");
        await Assert.That(exitCode).IsEqualTo(0).Because(output + error);

        var report = await File.ReadAllTextAsync(fixture["report/evaluate.md"]);
        await Assert.That(output).Contains("6 projects, ");
        foreach (var project in new[] { "Orders.Application", "Orders.Domain", "Stock.Application", "Stock.Domain" })
        {
            await Assert.That(report).Contains($"| {project} |");
        }

        await Assert.That(report).Contains("2 names are of several projects each (Application, Domain)");
        // The service's own Domain, not the other's of the same assembly name.
        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(fixture["report/evaluate.json"]));
        await Assert.That(json.RootElement.ToString()).DoesNotContain("Orders.Application → Stock.Domain");

        (exitCode, output, error) = await TestSupport.RunToolAsync(fixture.Root, "modularize", "Shop.slnx", "--no-inventory");
        await Assert.That(exitCode).IsEqualTo(0).Because(output + error);
    }

    [Test]
    public async Task HostsOfOneName_AreServicesOfNamesOfTheirOwn()
    {
        using var fixture = new Fixture(
            ("src/Orders/Worker/Worker.csproj", Fixture.Project("Microsoft.NET.Sdk.Web")), ("src/Orders/Worker/Program.cs", "WebApplication.CreateBuilder(args).Build().Run();"),
            ("src/Stock/Worker/Worker.csproj", Fixture.Project("Microsoft.NET.Sdk.Web")), ("src/Stock/Worker/Program.cs", "WebApplication.CreateBuilder(args).Build().Run();"),
            ("Shop.slnx", "<Solution><Project Path=\"src/Orders/Worker/Worker.csproj\" /><Project Path=\"src/Stock/Worker/Worker.csproj\" /></Solution>"));

        var document = await new Inventory(new InventoryOptions { Path = fixture["Shop.slnx"], Static = true, Quiet = true }, _ => { }).RunAsync();

        await Assert.That(string.Join(' ', document.Hosts.Select(host => host.Service).Order(StringComparer.Ordinal))).IsEqualTo("Orders.Worker Stock.Worker");
    }
}
