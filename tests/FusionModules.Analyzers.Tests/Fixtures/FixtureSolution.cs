using System.Collections.Immutable;
using System.Text.RegularExpressions;
using FusionModules.CodeFixes;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace FusionModules.Analyzers.Tests.Fixtures;

/// <summary>A project of a fixture's solution: its files, by path, and the projects it references.</summary>
internal sealed class FixtureProject(string name, bool isProgram, string[] references, params (string Path, string Text)[] files)
{
    public string Name { get; } = name;

    public bool IsProgram { get; } = isProgram;

    public string[] References { get; } = references;

    public (string Path, string Text)[] Files { get; } = files;

    /// <summary>Global usings of the project's own, beside the Web SDK's implicit ones.</summary>
    public string GlobalUsings { get; init; } = string.Empty;
}

/// <summary>
/// A trial solution cut down to the projects a fixture needs, in an <see cref="AdhocWorkspace"/>,
/// and MOD0015's fix run on one program the way <c>dotnet format</c> runs it: the analyzer's
/// diagnostic, then the code action the provider registers for it.
/// </summary>
internal sealed class FixtureSolution
{
    private FixtureSolution(Solution solution) => Solution = solution;

    public Solution Solution { get; }

    public static async Task<FixtureSolution> CreateAsync(params FixtureProject[] projects)
    {
        var references = new List<MetadataReference>(await AnalyzerTest.BaseReferences.GetValueAsync())
        {
            await AnalyzerTest.Framework.GetValueAsync(),
            await PackageStubs.Reference.GetValueAsync(),
        };

        var solution = new AdhocWorkspace().CurrentSolution;
        var ids = projects.ToDictionary(project => project.Name, project => ProjectId.CreateNewId(project.Name), StringComparer.Ordinal);
        foreach (var project in projects)
        {
            var id = ids[project.Name];
            solution = solution.AddProject(ProjectInfo.Create(
                id,
                VersionStamp.Default,
                project.Name,
                project.Name,
                LanguageNames.CSharp,
                filePath: $"/{project.Name}/{project.Name}.csproj",
                compilationOptions: new CSharpCompilationOptions(
                    project.IsProgram ? OutputKind.ConsoleApplication : OutputKind.DynamicallyLinkedLibrary,
                    nullableContextOptions: NullableContextOptions.Enable),
                parseOptions: new CSharpParseOptions(LanguageVersion.Preview),
                metadataReferences: references));

            foreach (var (path, text) in project.Files.Append(("obj/GlobalUsings.g.cs", PackageStubs.ImplicitUsings + "\n" + project.GlobalUsings)))
            {
                var folders = path.Split('/')[..^1];
                solution = solution.AddDocument(DocumentInfo.Create(
                    DocumentId.CreateNewId(id),
                    Path.GetFileName(path),
                    folders,
                    loader: TextLoader.From(TextAndVersion.Create(SourceText.From(text), VersionStamp.Default)),
                    filePath: $"/{project.Name}/{path}"));
            }
        }

        foreach (var project in projects)
        {
            foreach (var reference in project.References)
            {
                solution = solution.AddProjectReference(ids[project.Name], new ProjectReference(ids[reference]));
            }
        }

        var fixture = new FixtureSolution(solution);
        var errors = await fixture.ErrorsAsync();
        if (errors.Count > 0)
        {
            throw new InvalidOperationException("The fixture does not compile before the fix:\n" + string.Join("\n", errors));
        }

        return fixture;
    }

    /// <summary>The compiler's errors in every project of the solution.</summary>
    public async Task<List<string>> ErrorsAsync() => await ErrorsAsync(Solution);

    private static async Task<List<string>> ErrorsAsync(Solution solution)
    {
        var errors = new List<string>();
        foreach (var project in solution.Projects)
        {
            var compilation = await project.GetCompilationAsync();
            errors.AddRange(compilation!.GetDiagnostics()
                .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
                .Select(diagnostic => $"{project.Name}: {diagnostic}"));
        }

        return errors;
    }

    /// <summary>MOD0015 as the analyzer reports it in a project.</summary>
    public async Task<ImmutableArray<Diagnostic>> Mod0015Async(string projectName)
    {
        var project = Solution.Projects.Single(project => project.Name == projectName);
        var compilation = await project.GetCompilationAsync();
        var diagnostics = await compilation!
            .WithAnalyzers([new ProgramConversionAnalyzer()], project.AnalyzerOptions)
            .GetAnalyzerDiagnosticsAsync();
        return [.. diagnostics.Where(diagnostic => diagnostic.Id == "MOD0015")];
    }

    /// <summary>
    /// The conversion of the project's program: the solution after it, which must still compile.
    /// By default dotnet modules convert's, which sees the whole solution — splits methods, reads
    /// other projects, retypes shared ones; with <paramref name="solutionWide"/> false, MOD0015's
    /// own fix as the IDE and dotnet format apply it, which needs the diagnostic.
    /// </summary>
    public async Task<FixtureSolution> FixAsync(string projectName, bool solutionWide = true)
    {
        Solution fixedSolution;
        if (solutionWide)
        {
            var program = Solution.Projects.Single(project => project.Name == projectName).Documents.Single(document => document.Name == "Program.cs");
            var wide = FusionModules.CodeFixes.ProgramToModule.SolutionWide.Value;
            FusionModules.CodeFixes.ProgramToModule.SolutionWide.Value = true;
            try
            {
                fixedSolution = await FusionModules.CodeFixes.ProgramToModule.ConvertAsync(program, CancellationToken.None);
            }
            finally
            {
                FusionModules.CodeFixes.ProgramToModule.SolutionWide.Value = wide;
            }
        }
        else
        {
            var diagnostic = (await Mod0015Async(projectName)).FirstOrDefault()
                ?? throw new InvalidOperationException($"MOD0015 is not reported in {projectName}.");
            var document = Solution.GetDocument(diagnostic.Location.SourceTree)!;

            var actions = new List<CodeAction>();
            var context = new CodeFixContext(document, diagnostic, (action, _) => actions.Add(action), CancellationToken.None);
            await new ProgramToModuleCodeFixProvider().RegisterCodeFixesAsync(context);
            var operations = await actions.Single().GetOperationsAsync(CancellationToken.None);
            fixedSolution = operations.OfType<ApplyChangesOperation>().Single().ChangedSolution;
        }

        var errors = await ErrorsAsync(fixedSolution);
        if (errors.Count > 0)
        {
            throw new InvalidOperationException("The fix leaves errors:\n" + string.Join("\n", errors));
        }

        return new FixtureSolution(fixedSolution);
    }

    /// <summary>
    /// A document's text by its path in its project, or null when there is none. <c>Module.cs</c>
    /// is the module the fix wrote, whatever it named the file.
    /// </summary>
    public async Task<string?> TextAsync(string projectName, string path)
    {
        foreach (var document in Solution.Projects.Single(project => project.Name == projectName).Documents)
        {
            var text = (await document.GetTextAsync()).ToString();
            if (document.FilePath == $"/{projectName}/{path}" ||
                (path == "Module.cs" && document.Name.EndsWith("Module.cs", StringComparison.Ordinal) && Regex.IsMatch(text, @":\s*(global::FusionModules\.)?ModuleBase\b")))
            {
                return text;
            }
        }

        if (path == "Module.cs")
        {
            // A fix that wrote no module: say what it did write, which is what a failing fixture needs.
            var changed = new List<string>();
            foreach (var document in Solution.Projects.SelectMany(project => project.Documents).Where(document => document.Project.Name == projectName))
            {
                changed.Add($"{document.FilePath}:\n{await document.GetTextAsync()}");
            }

            throw new InvalidOperationException($"The fix wrote no module in {projectName}. Its documents:\n" + string.Join("\n", changed));
        }

        return null;
    }

    /// <summary>
    /// Text without its whole-line comments, every run of whitespace one space, and none around
    /// punctuation: what assertions compare, so that they hold whatever the layout.
    /// </summary>
    public static string Flat(string? text) =>
        Regex.Replace(
            Regex.Replace(Regex.Replace(text ?? string.Empty, @"(?m)^\s*//.*$", string.Empty), @"\s+", " "),
            @" ?([(){}\[\];,.<>=!?:]) ?",
            "$1");
}
