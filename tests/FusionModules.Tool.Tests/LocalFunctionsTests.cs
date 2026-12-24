using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace FusionModules.Tool.Tests;

/// <summary>A program of local functions, read by convert as the statements they hold (the trial of 0.19: eShopLite's services became empty modules).</summary>
public class LocalFunctionsTests
{
    private const string Stubs = """
        using System;
        using System.Threading.Tasks;
        class Services { public Services Add(string name, Action<Services>? more = null) => this; public IDisposable Scope() => null!; }
        class WebApplicationBuilder { public Services Services { get; } = new(); public string Environment { get; } = ""; public WebApplication Build() => new(); }
        class WebApplication { public static WebApplicationBuilder CreateBuilder(string[] args) => new(); public Services Services { get; } = new(); public void Map(string path, Action handler) { } public Task MigrateAsync(IDisposable scope) => Task.CompletedTask; public void Run() { } }
        class IServiceCollection { }
        """;

    private static async Task<(string Text, List<string> Functions)> UnfoldedAsync(string program)
    {
        using var workspace = new AdhocWorkspace();
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Where(path => Path.GetFileName(path) is "System.Runtime.dll" or "System.Private.CoreLib.dll")
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path));
        var project = workspace.AddProject(Microsoft.CodeAnalysis.ProjectInfo.Create(ProjectId.CreateNewId(), VersionStamp.Create(), "Shop", "Shop", LanguageNames.CSharp,
            compilationOptions: new CSharpCompilationOptions(OutputKind.ConsoleApplication), metadataReferences: references));
        var solution = project.AddDocument("Stubs.cs", Stubs).Project.AddDocument("Program.cs", "using System;\nusing System.Threading.Tasks;\n" + program.ReplaceLineEndings("\n")).Project.Solution;
        var (read, functions) = await LocalFunctions.UnfoldAsync(solution, CancellationToken.None);
        var document = read.Projects.Single().Documents.Single(item => item.Name == "Program.cs");
        var errors = (await document.GetSemanticModelAsync())!.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToList();
        await Assert.That(errors).IsEmpty();
        return ((await document.GetTextAsync()).ToString()["using System;\nusing System.Threading.Tasks;\n".Length..], functions.Values.SingleOrDefault() ?? []);
    }

    [Test]
    public async Task AFunctionCalledOnce_WithTheBuilderOrTheApplication_GoesInPlaceOfItsCall()
    {
        var (text, functions) = await UnfoldedAsync("""
            var builder = WebApplication.CreateBuilder(args);

            // Configure services
            ConfigureServices(builder);

            var app = builder.Build();
            await ConfigureAsync(app);
            app.Run();

            static void ConfigureServices(WebApplicationBuilder host)
            {
                // The database
                host.Services.Add("db", options =>
                {
                    options.Add(host.Environment);
                });

                host.Services.Add("clock");
            }

            static async Task ConfigureAsync(WebApplication app)
            {
                MapItems(app);

                // Create the database
                await InitializeAsync(app);
            }

            static void MapItems(WebApplication app)
            {
                app.Map("/items", () => { });
            }

            static async Task InitializeAsync(WebApplication app)
            {
                using var scope = app.Services.Scope();
                try
                {
                    await app.MigrateAsync(scope);
                }
                catch (Exception)
                {
                    throw;
                }
            }
            """);

        await Assert.That(functions).IsEquivalentTo(["ConfigureServices", "ConfigureAsync", "MapItems", "InitializeAsync"]);
        await Assert.That(text.TrimEnd()).IsEqualTo("""
            var builder = WebApplication.CreateBuilder(args);

            // Configure services
            // The database
            builder.Services.Add("db", options =>
            {
                options.Add(builder.Environment);
            });

            builder.Services.Add("clock");

            var app = builder.Build();
            app.Map("/items", () => { });

            // Create the database
            using (var scope = app.Services.Scope())
            {
                try
                {
                    await app.MigrateAsync(scope);
                }
                catch (Exception)
                {
                    throw;
                }
            }
            app.Run();
            """.ReplaceLineEndings("\n"));
    }

    [Test]
    [Arguments("called twice", "Add(builder); Add(builder);\nstatic void Add(WebApplicationBuilder b) { b.Services.Add(\"x\"); }")]
    [Arguments("returns before its end", "Add(builder);\nstatic void Add(WebApplicationBuilder b)\n{\n    if (b.Environment == \"\")\n    {\n        return;\n    }\n\n    b.Services.Add(\"x\");\n}")]
    [Arguments("a name the program has", "var name = \"a\";\nAdd(builder);\nbuilder.Services.Add(name);\nstatic void Add(WebApplicationBuilder b)\n{\n    var name = \"b\";\n    b.Services.Add(name);\n}")]
    [Arguments("a value computed at the call", "Add(builder, DateTime.Now.ToString());\nstatic void Add(WebApplicationBuilder b, string name)\n{\n    b.Services.Add(name);\n    b.Services.Add(name);\n}")]
    [Arguments("not given the builder", "Say(\"x\");\nstatic void Say(string text)\n{\n    text.ToString();\n}")]
    [Arguments("not awaited", "_ = Run(builder);\nstatic async Task Run(WebApplicationBuilder b)\n{\n    await Task.Yield();\n}")]
    [Arguments("a lambda has the argument's name", "Add(builder);\nstatic void Add(WebApplicationBuilder b)\n{\n    b.Services.Add(\"x\", builder => builder.Add(b.Environment));\n}")]
    public async Task AnyOther_StaysAsItIs(string why, string rest)
    {
        var program = "var builder = WebApplication.CreateBuilder(args);\n" + rest + "\n";

        var (text, functions) = await UnfoldedAsync(program);

        await Assert.That(functions).IsEmpty().Because(why);
        await Assert.That(text).IsEqualTo(program);
    }

    [Test]
    public async Task AStringOfSeveralLines_KeepsItsSpaces_AndOneLineOfABody_IsTaken()
    {
        var (text, functions) = await UnfoldedAsync("""
            var builder = WebApplication.CreateBuilder(args);
            Add(builder.Services);
            One(builder);

            static void Add(IServices services)
            {
                services.Add(@"first
                second");
            }

            static void One(WebApplicationBuilder builder) { builder.Services.Add("one"); }
            """.Replace("IServices ", "Services ", StringComparison.Ordinal));

        // Services is no type of the framework's: Add stays; One goes.
        await Assert.That(functions).IsEquivalentTo(["One"]);
        await Assert.That(text).Contains("Add(builder.Services);\nbuilder.Services.Add(\"one\");\n");

        var (kept, _) = await UnfoldedAsync("var builder = WebApplication.CreateBuilder(args);\nAdd(builder);\n\nstatic void Add(WebApplicationBuilder builder)\n{\n    builder.Services.Add(@\"first\n    second\");\n}\n");
        await Assert.That(kept).Contains("\nbuilder.Services.Add(@\"first\n    second\");\n");
    }
}
