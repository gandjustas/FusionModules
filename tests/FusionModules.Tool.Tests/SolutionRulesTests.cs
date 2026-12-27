using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace FusionModules.Tool.Tests;

/// <summary>What the solution's own analyzers say of convert's files: an error of theirs stops dotnet build, and the compiler does not know it.</summary>
public class SolutionRulesTests
{
    /// <summary>Says CA1812 of every class not named Used, as the SDK's analyzer says it of one that nothing creates.</summary>
#pragma warning disable RS1029, RS1036, RS1038, RS1041, RS2008 // a stand-in inside a test
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    private sealed class NeverInstantiated : DiagnosticAnalyzer
    {
        private static readonly DiagnosticDescriptor Rule = new("CA1812", "Avoid uninstantiated internal classes", "'{0}' is never instantiated", "Performance", DiagnosticSeverity.Warning, isEnabledByDefault: true);

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Rule];

        public override void Initialize(AnalysisContext context)
        {
            context.EnableConcurrentExecution();
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.RegisterSyntaxNodeAction(
                node =>
                {
                    var type = (ClassDeclarationSyntax)node.Node;
                    if (type.Identifier.Text != "Used")
                    {
                        node.ReportDiagnostic(Diagnostic.Create(Rule, type.Identifier.GetLocation(), type.Identifier.Text));
                    }
                },
                SyntaxKind.ClassDeclaration);
        }
    }
#pragma warning restore RS1029, RS1036, RS1038, RS1041, RS2008

    private static readonly string Root = Path.Combine(Path.GetTempPath(), "rules") + Path.DirectorySeparatorChar;

    private static async Task<List<string>> BrokenAsync(ReportDiagnostic warnings, string before, string after, string? editorconfig = null)
    {
        using var workspace = new AdhocWorkspace();
        var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, generalDiagnosticOption: warnings);
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Select(path => MetadataReference.CreateFromFile(path));
        var project = workspace.AddProject(Microsoft.CodeAnalysis.ProjectInfo.Create(
            ProjectId.CreateNewId(), VersionStamp.Create(), "Svc", "Svc", LanguageNames.CSharp, compilationOptions: options, metadataReferences: references,
            analyzerReferences: [new AnalyzerImageReference([new NeverInstantiated()])]));
        if (editorconfig is not null)
        {
            project = project.AddAnalyzerConfigDocument(".editorconfig", Microsoft.CodeAnalysis.Text.SourceText.From($"root = true\n[*.cs]\n{editorconfig}\n"), filePath: Root + ".editorconfig").Project;
        }

        var was = project.AddDocument("Program.cs", before, filePath: Root + "Program.cs").Project;
        var now = was.AddDocument("Module.cs", after, filePath: Root + "Module.cs").Project;
        var broken = await SolutionRules.BrokenAsync((await now.GetCompilationAsync())!, now, () => was.GetCompilationAsync(), CancellationToken.None);
        return [.. broken.Select(error => error.GetMessage(System.Globalization.CultureInfo.InvariantCulture))];
    }

    [Test]
    public async Task ARuleRaisedToAnError_IsSaidOfWhatConvertWrote_AndNotOfWhatWasThere()
    {
        await Assert.That(await BrokenAsync(ReportDiagnostic.Error, "class Old { }", "class New { } class Used { }")).IsEquivalentTo(["'New' is never instantiated"]);
        await Assert.That(await BrokenAsync(ReportDiagnostic.Default, "class Old { }", "class New { }")).IsEmpty();
    }

    /// <summary>evolutionary-architecture: .editorconfig raises all rules at once, IDE0065 is hidden by default, and convert did not run it.</summary>
    [Test]
    [Arguments("dotnet_analyzer_diagnostic.severity = error", ReportDiagnostic.Default, true)]
    [Arguments("dotnet_analyzer_diagnostic.category-Performance.severity = error", ReportDiagnostic.Default, true)]
    [Arguments("dotnet_analyzer_diagnostic.severity = warning", ReportDiagnostic.Error, true)]
    [Arguments("dotnet_analyzer_diagnostic.severity = warning", ReportDiagnostic.Default, false)]
    [Arguments("dotnet_analyzer_diagnostic.category-Design.severity = error", ReportDiagnostic.Default, false)]
    public async Task RulesRaisedAllTogether_AreRun(string editorconfig, ReportDiagnostic warnings, bool said) =>
        await Assert.That(await BrokenAsync(warnings, "class Used { }", "class New { }", editorconfig)).IsEquivalentTo(said ? ["'New' is never instantiated"] : Array.Empty<string>());

    /// <summary>An SDK newer than the tool: its analyzers cannot be loaded, and "builds" would be said of a build they stop.</summary>
    [Test]
    public async Task AnAnalyzerOfANewerCompiler_IsNamed_WhereWarningsAreErrors()
    {
        var analyzers = typeof(FusionModules.Analyzers.HostAnalyzer).Assembly.Location;
        await Assert.That(SolutionRules.NeedsNewer(analyzers, new Version(1, 0))).IsTrue();
        await Assert.That(SolutionRules.NeedsNewer(analyzers, typeof(Compilation).Assembly.GetName().Version!)).IsFalse();
        await Assert.That(SolutionRules.NeedsNewer(Path.Combine(AppContext.BaseDirectory, "none.dll"), new Version(1, 0))).IsFalse();
    }

    /// <summary>DrawTogether: a migration service takes the DbContext of the web project beside it, which convert makes a module — MOD0004, seen only by the next build.</summary>
    [Test]
    public async Task AProgramThatUsesAModulesTypes_IsNamed_WithTheTypes()
    {
        var platform = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Select(path => (MetadataReference)MetadataReference.CreateFromFile(path)).ToList();
        CSharpCompilation Compile(string name, OutputKind kind, string source, params CSharpCompilation[] references) =>
            CSharpCompilation.Create(name, [CSharpSyntaxTree.ParseText(source, path: name + ".cs")], [.. platform, .. references.Select(reference => reference.ToMetadataReference())], new CSharpCompilationOptions(kind));
        var framework = Compile("FusionModules", OutputKind.DynamicallyLinkedLibrary, "namespace FusionModules { public abstract class ModuleBase { } }");
        var web = Compile("Draw", OutputKind.DynamicallyLinkedLibrary, """
            [assembly: Microsoft.AspNetCore.Hosting.HostingStartup(typeof(Draw.Module))]
            namespace Draw { public class DrawContext { } public class Module : FusionModules.ModuleBase, Microsoft.AspNetCore.Hosting.IHostingStartup { public void Configure(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder) { } } }
            """, framework);
        var migrations = Compile("Draw.Migrations", OutputKind.ConsoleApplication, "System.Console.WriteLine(new Draw.DrawContext());", web, framework);

        var used = await SolutionRules.UsedModulesAsync(migrations, new AnalyzerOptions([]), CancellationToken.None);

        await Assert.That(used.Select(module => module.What)).IsEquivalentTo(["DrawContext of Draw"]);
        await Assert.That(used.Single().At!.SourceTree!.FilePath).IsEqualTo("Draw.Migrations.cs");
        await Assert.That(await SolutionRules.UsedModulesAsync(Compile("Host", OutputKind.ConsoleApplication, "return;", web, framework), new AnalyzerOptions([]), CancellationToken.None)).IsEmpty();
    }

    /// <summary>The starter kit's build stopped at its module. The module and the types a framework creates are not "never instantiated".</summary>
    [Test]
    public async Task TheModule_AndItsEntityConfigurations_AreNotNeverInstantiated()
    {
        const string Module = """
            namespace FusionModules { abstract class ModuleBase { } }
            namespace Microsoft.EntityFrameworkCore { interface IEntityTypeConfiguration<T> { } }
            namespace Shop
            {
                sealed class Module : FusionModules.ModuleBase { }
                sealed class OrderConfiguration : Microsoft.EntityFrameworkCore.IEntityTypeConfiguration<string> { }
                sealed class Forgotten { }
            }
            """;

        await Assert.That(await BrokenAsync(ReportDiagnostic.Error, "class Used { }", Module)).IsEquivalentTo(["'Forgotten' is never instantiated", "'ModuleBase' is never instantiated"]);
    }
}
