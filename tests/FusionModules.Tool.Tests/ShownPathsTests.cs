using Meziantou.Framework;

namespace FusionModules.Tool.Tests;

/// <summary>
/// What the commands print names files from the current folder (round 4, 3.5): run-aspnetcore's join
/// problems were from src/, the solution's folder, its markers from the repository's root.
/// </summary>
public class ShownPathsTests
{
    [Test]
    public async Task AProblem_IsOneLine_WhateverCodeItQuotes() =>
        await Assert.That(new Problem("program", "Worker/Program.cs", 27, 1, "builder", "made by Host.CreateDefaultBuilder(args)\r\n    .UseLogger()\n    .ConfigureServices(…)", "Make it\nWebApplication's.").OneLine)
            .IsEqualTo("Worker/Program.cs(27,1): join program: made by Host.CreateDefaultBuilder(args) .UseLogger() .ConfigureServices(…) Do: Make it WebApplication's.");

    [Test]
    public async Task APrintedPath_IsFromTheCurrentFolder_WhetherTheSolutionsOrTheRepositorys()
    {
        using var temporary = TemporaryDirectory.Create();
        var repository = temporary.FullPath.Value;
        Directory.CreateDirectory(Path.Combine(repository, ".git"));
        var solution = Path.Combine(repository, "src");
        Directory.CreateDirectory(Path.Combine(solution, "Services", "Basket"));
        await File.WriteAllTextAsync(Path.Combine(solution, "Shop.slnx"), "<Solution />\n");
        await File.WriteAllTextAsync(Path.Combine(solution, "Services", "Basket", "Program.cs"), "\n");

        const string Problem = "Services/Basket/Program.cs(3,1): join program: … Do: see Shop.slnx:4; ModulesHost/Program.cs, the host's appsettings.json, https://localhost:7070/api/x.json, D:/elsewhere/A.cs";
        const string Marker = "src/Services/Basket/Program.cs:3 join-twice — AddCarter()";

        // From the repository's root, where run-aspnetcore's session stood.
        await Assert.That(ShownPaths.Line(Problem, solution, repository)).IsEqualTo(
            "src/Services/Basket/Program.cs(3,1): join program: … Do: see src/Shop.slnx:4; src/ModulesHost/Program.cs, the host's appsettings.json, https://localhost:7070/api/x.json, D:/elsewhere/A.cs");
        await Assert.That(ShownPaths.Line(Marker, solution, repository)).IsEqualTo(Marker);

        // From the solution's folder: its paths as they are, the repository's from there.
        await Assert.That(ShownPaths.Line(Problem, solution, solution)).IsEqualTo(Problem);
        await Assert.That(ShownPaths.Line(Marker, solution, solution)).IsEqualTo("Services/Basket/Program.cs:3 join-twice — AddCarter()");

        // The second case (0.15): a marker in a file convert only makes, not on disk yet, was src/src/Services/Basket/Module.cs.
        await Assert.That(ShownPaths.Line("src/Services/Basket/Module.cs:9 route-collision", solution, repository)).IsEqualTo("src/Services/Basket/Module.cs:9 route-collision");
        await Assert.That(ShownPaths.Line("Services/Basket/Module.cs:9", solution, repository)).IsEqualTo("src/Services/Basket/Module.cs:9");
        await Assert.That(ShownPaths.Line("wrote Services/Basket/.editorconfig", solution, repository)).IsEqualTo("wrote src/Services/Basket/.editorconfig");

        // From a folder of the solution's.
        await Assert.That(ShownPaths.Line("Services/Basket/Program.cs(3,1)", solution, Path.Combine(solution, "Services"))).IsEqualTo("Basket/Program.cs(3,1)");
    }
}
