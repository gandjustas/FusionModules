using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace FusionModules.Tool;

/// <summary>A source file of a project, as the project shows it.</summary>
/// <param name="Display">Relative to the project's directory, with <c>/</c>; for a linked file, its link.</param>
/// <param name="Generated">Written by the build or a generator, with no file of an author behind it. It is code like the rest — in the graph, reached through, measured — but the report sets it apart from what was written by hand.</param>
/// <param name="Mapped">Not the file the compiler read: a Razor component's class is written by the generator and shown at the <c>.razor</c> file it comes from, so its lines are not the file's.</param>
internal sealed record SourceFile(string Display, bool Generated, bool Mapped = false);

/// <summary>One project's source as the compiler would see it.</summary>
internal sealed class SourceProject
{
    public required string Name { get; init; }

    public required string Path { get; init; }

    public required string Directory { get; init; }

    public required string AssemblyName { get; init; }

    /// <summary>The projects it references directly, by their paths.</summary>
    public IReadOnlyList<string> ReferencePaths { get; init; } = [];

    /// <summary>Its source, compiled. The assembly is <see cref="AssemblyName"/>, or <see cref="Name"/> where several projects' outputs have one name.</summary>
    public required CSharpCompilation Compilation { get; init; }

    public required Dictionary<SyntaxTree, SourceFile> Files { get; init; }

    /// <summary>What its assembly embeds, for a generator: made only where <c>SourceLoader</c> asked for it.</summary>
    public IReadOnlyList<ResourceDescription> Resources { get; init; } = [];

    /// <summary>The solution's projects it references directly, by name.</summary>
    public required List<string> References { get; init; }

    /// <summary>Those of <see cref="References"/> the compiler does not get: ReferenceOutputAssembly="false", an analyzer.</summary>
    public IReadOnlySet<string> BuildOnly { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>The source generators of the project that did not load, and why: the project is read without what they write.</summary>
    public List<(string Generator, string Why)> UnloadedGenerators { get; init; } = [];
}

/// <summary>
/// Reads projects into compilations without compiling them. MSBuild runs each project's Compile
/// target with the compiler switched off and hands back the command line it would have given csc
/// (<c>ProvideCommandLineArgs</c>, the way an IDE's design-time build asks); Roslyn's own parser
/// turns that into source files, references and options. A reference to another project of the set
/// becomes a reference to that project's compilation, so nothing has to have been built — only
/// restored, for the packages.
/// </summary>
internal static class SourceLoader
{
    private sealed record Arguments(ProjectInfo Project, List<string> Csc, Dictionary<string, string> Links, string? Error, string? Intermediate = null)
    {
        /// <summary>The classes the build makes of .resx files, in full: they are sources once its ResGen has run, which comes before Compile and not of it.</summary>
        public List<string> ResourceClasses { get; init; } = [];

        /// <summary>Whether anything is embedded: a generator reads its texts and templates so.</summary>
        public bool Embeds { get; init; }
    }

    /// <param name="emitGeneratorsInto">
    /// A source generator that is a project of the set and was never built is compiled from its source and written where
    /// the project that uses it looks for it — if that is under this directory (the work directory, never the solution's
    /// tree) — so that what it writes is part of what is read. Null: a generator that is not built is skipped.
    /// </param>
    public static async Task<(List<SourceProject> Projects, List<(string Path, string Message)> Errors)> LoadAsync(
        IReadOnlyList<ProjectInfo> projects, Workspace workspace, string? framework, Action<string> log, CancellationToken cancellationToken, string? emitGeneratorsInto = null, MsBuildAnswers? answers = null)
    {
        var errors = new List<(string Path, string Message)>();
        var read = await ArgumentsAsync(projects, workspace, framework, answers, cancellationToken);
        log($"  the compiler's arguments of {read.Length} project(s) read");
        using var gate = new SemaphoreSlim(Math.Clamp(Environment.ProcessorCount / 2, 2, 8));

        var byPath = read.ToDictionary(a => a.Project.FullPath, StringComparer.OrdinalIgnoreCase);
        var loaded = new Dictionary<string, SourceProject>(StringComparer.OrdinalIgnoreCase);
        var metadata = new ConcurrentDictionary<string, MetadataReference>(StringComparer.OrdinalIgnoreCase);
#pragma warning disable VSTHRD003 // The tasks awaited are started here, and there is no context to come back to: a project's work begins when that of those it names is done.
        var started = new List<(Arguments Arguments, Parsed Parsed, Task<(SourceProject Project, List<string> Errors)> Task)>();

        // Projects whose outputs are called the same (each service's Application.dll) are assemblies of their own names here: what is in them is told apart by the assembly.
        var parsedOf = read.Where(arguments => arguments.Error is null).ToDictionary(arguments => arguments.Project.FullPath, Parsed.Of, StringComparer.OrdinalIgnoreCase);
        var shared = parsedOf.Values.GroupBy(parsed => parsed.AssemblyName, StringComparer.OrdinalIgnoreCase).Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var project in InDependencyOrder(projects))
        {
            var arguments = byPath[project.FullPath];
            if (arguments.Error is not null)
            {
                errors.Add((project.FullPath, $"{project.Name}: {arguments.Error}"));
                continue;
            }

            // Each as soon as those it names are done: its project references, and the ones its compiler is given the output of.
            var parsed = parsedOf[project.FullPath];
            var needs = started.Where(s => parsed.Names.Contains(s.Parsed.AssemblyName) || project.ProjectReferencePaths.Contains(s.Arguments.Project.FullPath, StringComparer.OrdinalIgnoreCase))
                .Select(s => s.Task);
            started.Add((arguments, parsed, CompileAsync(arguments, parsed, Task.WhenAll(needs))));
        }

        async Task<(SourceProject, List<string>)> CompileAsync(Arguments arguments, Parsed parsed, Task<(SourceProject Project, List<string> Errors)[]> needs)
        {
            var before = await needs;
            await gate.WaitAsync(cancellationToken);
            try
            {
                return await Task.Run(() =>
                {
                    var errorsOfProject = new List<string>();
                    return (Compile(arguments, parsed, before.ToDictionary(p => p.Project.Path, p => p.Project, StringComparer.OrdinalIgnoreCase), metadata, errorsOfProject, emitGeneratorsInto, shared.Contains(parsed.AssemblyName), cancellationToken), errorsOfProject);
                }, cancellationToken);
            }
            finally
            {
                gate.Release();
            }
        }

        foreach (var (project, errorsOfProject) in await Task.WhenAll(started.Select(s => s.Task)))
        {
            loaded[project.Path] = project;
            errors.AddRange(errorsOfProject.Select(message => (project.Path, message)));
            var generated = loaded[project.Path].Files.Count(f => f.Value.Generated);
            log($"  {project.Name}: {loaded[project.Path].Files.Count - generated} source file(s)" + (generated > 0 ? $", {generated} generated" : ""));
        }
#pragma warning restore VSTHRD003

        if (answers is { Taken: > 0 })
        {
            log($"  {answers.Taken} of {read.Length} project(s) as an earlier run read them: nothing MSBuild reads has changed (--no-cache asks it again)");
        }

        return ([.. loaded.Values], errors);
    }

    /// <summary>Referenced projects first; by path among those that do not depend on each other, so every run reads them in one order.</summary>
    internal static List<ProjectInfo> InDependencyOrder(IReadOnlyList<ProjectInfo> projects)
    {
        var byPath = projects.ToDictionary(p => p.FullPath, StringComparer.OrdinalIgnoreCase);
        var ordered = new List<ProjectInfo>();
        var state = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        void Visit(ProjectInfo project)
        {
            if (state.TryGetValue(project.FullPath, out _))
            {
                return; // Done, or on the path already: project references cannot form a cycle, and a broken file is not ours to fail on.
            }

            state[project.FullPath] = 1;
            foreach (var reference in project.ProjectReferencePaths.Order(StringComparer.OrdinalIgnoreCase))
            {
                if (byPath.TryGetValue(reference, out var referenced))
                {
                    Visit(referenced);
                }
            }

            ordered.Add(project);
        }

        foreach (var project in projects.OrderBy(p => p.FullPath, StringComparer.OrdinalIgnoreCase))
        {
            Visit(project);
        }

        return ordered;
    }

    private static async Task<Arguments[]> ArgumentsAsync(
        IReadOnlyList<ProjectInfo> projects, Workspace workspace, string? framework, MsBuildAnswers? answers, CancellationToken cancellationToken)
    {
        var questions = projects.Select(project => QuestionOf(project, workspace, framework)).ToList();
        var timeout = TimeSpan.FromMinutes(5);
        var results = answers is null
            ? await MsBuildQuestions.AskAsync(questions, workspace.Directory, timeout, cancellationToken)
            : await answers.AskAsync(questions, project => Restored(project, workspace), timeout, cancellationToken);
        var read = projects.Zip(results, Parse).ToArray();

        // Those few again, with their resources made. Not of every project: ResGen refuses .resx files that Compile never looks at.
        var generators = read.SelectMany(a => a.Csc).Where(argument => argument.StartsWith("/analyzer:", StringComparison.OrdinalIgnoreCase))
            .Select(argument => Path.GetFileNameWithoutExtension(argument.Trim('"'))).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var again = Enumerable.Range(0, read.Length).Where(i => (read[i].ResourceClasses.Count > 0 || (read[i].Embeds && generators.Contains(projects[i].AssemblyName ?? projects[i].Name))) && WritesInto(workspace.Directory, read[i])).ToList();
        if (again.Count > 0)
        {
            // Never kept: an answer kept does not say that a .resx has changed since.
            var made = await MsBuildQuestions.AskAsync([.. again.Select(i => questions[i] with { Target = "PrepareResourceNames;ResGen;Compile" })], workspace.Directory, timeout, cancellationToken);
            foreach (var (i, result) in again.Zip(made))
            {
                read[i] = Parse(projects[i], result) is { Error: null } arguments ? arguments : read[i];
            }
        }

        foreach (var arguments in read.Where(a => a.ResourceClasses.Count > 0))
        {
            // Where none are made here, those of a build before this one.
            var given = arguments.Csc.Where(a => a.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)).Select(a => Path.GetFullPath(a.Trim('"'), Path.GetDirectoryName(arguments.Project.FullPath)!)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            arguments.Csc.AddRange(arguments.ResourceClasses.Where(file => File.Exists(file) && !given.Contains(file)));
        }

        return read;
    }

    /// <summary>Whether all that making a project's resources writes goes under a directory: the work directory, never the solution's tree.</summary>
    private static bool WritesInto(string directory, Arguments arguments) =>
        arguments.Intermediate is { } intermediate && arguments.ResourceClasses.Append(intermediate).All(path => !ProcessFacts.IsOutside(Path.GetRelativePath(directory, path)));

    /// <summary>What the restore wrote for a project: its assets — every package's version — and the build files of the packages; in its obj, or in the work directory.</summary>
    private static IEnumerable<string> Restored(string project, Workspace workspace)
    {
        var name = Path.GetFileNameWithoutExtension(project);
        var artifacts = Path.Combine(workspace.Directory, Workspace.ArtifactsDirectory, "obj");
        return new[] { Path.Combine(Path.GetDirectoryName(project)!, "obj") }
            .Concat(Directory.Exists(artifacts) ? Directory.EnumerateDirectories(artifacts, name + "-*") : [])
            .Where(Directory.Exists)
            .SelectMany(folder => Directory.EnumerateFiles(folder, "*.nuget.g.*").Append(Path.Combine(folder, "project.assets.json")));
    }

    /// <summary>The question that has MSBuild give a project's compiler arguments without running the compiler.</summary>
    internal static ProjectQuestion QuestionOf(ProjectInfo project, Workspace workspace, string? framework) => new(
        project.FullPath,
        [
            .. workspace.GlobalProperties,
            // The compiler is asked for its command line and not run; referenced projects are not built.
            "SkipCompilerExecution=true", "ProvideCommandLineArgs=true", "BuildProjectReferences=false", "DesignTimeBuild=true",
            // One of CoreCompile's declared outputs, there for this: naming a file that does not exist
            // makes the target run though the project is built and up to date.
            @"NonExistentFile=__NonExistentSubDir__\__NonExistentFile__",
        ],
        project.FrameworkToAsk(framework), Target: "Compile", Properties: ["IntermediateOutputPath"], Items: ["CscCommandLineArgs", "Compile", "EmbeddedResource"]);

    private static Arguments Parse(ProjectInfo project, ProcessResult result)
    {
        if (!result.Succeeded || MsBuild.JsonOf(result.StandardOutput) is not { } json)
        {
            return new Arguments(project, [], new Dictionary<string, string>(StringComparer.Ordinal), $"its compiler arguments could not be read: {ReadFailure(result.Output)}");
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var items = document.RootElement.GetProperty("Items");
            var csc = items.TryGetProperty("CscCommandLineArgs", out var args)
                ? args.EnumerateArray().Select(a => a.GetProperty("Identity").GetString()!).ToList()
                : [];
            var links = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (items.TryGetProperty("Compile", out var compile))
            {
                foreach (var item in compile.EnumerateArray())
                {
                    if (item.TryGetProperty("Link", out var link) && link.GetString() is { Length: > 0 } shown &&
                        item.TryGetProperty("FullPath", out var full) && full.GetString() is { Length: > 0 } path)
                    {
                        links[System.IO.Path.GetFullPath(path)] = shown;
                    }
                }
            }

            // Where the build writes what it generates: in the project's tree, or — with the artifacts layout — in the work directory.
            var intermediate = document.RootElement.TryGetProperty("Properties", out var properties) && properties.TryGetProperty("IntermediateOutputPath", out var output) && output.GetString() is { Length: > 0 } directory
                ? System.IO.Path.GetFullPath(directory, System.IO.Path.GetDirectoryName(project.FullPath)!)
                : null;
            return csc.Count == 0
                ? new Arguments(project, [], new Dictionary<string, string>(StringComparer.Ordinal), "MSBuild gave no compiler arguments: is it a C# project, and restored?")
                : new Arguments(project, csc, links, null, intermediate)
                {
                    Embeds = items.TryGetProperty("EmbeddedResource", out var embedded) && embedded.GetArrayLength() > 0,
                    ResourceClasses = embedded.ValueKind != JsonValueKind.Array ? [] :
                        [.. embedded.EnumerateArray().Select(item => item.TryGetProperty("StronglyTypedFileName", out var file) ? file.GetString() : null)
                            .Where(file => file is not null && file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                            .Select(file => System.IO.Path.GetFullPath(file!, System.IO.Path.GetDirectoryName(project.FullPath)!)).Distinct(StringComparer.OrdinalIgnoreCase)],
                };
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return new Arguments(project, [], new Dictionary<string, string>(StringComparer.Ordinal), $"its compiler arguments could not be read: {exception.Message}");
        }
    }

    /// <summary>
    /// Why MSBuild gave no compiler arguments: its error lines, distinct and in ordinal order, the first three — and, where it
    /// reports none, the last lines of its output. MSBuild prints its errors and the JSON it was asked for as it goes, so the
    /// last lines of the output are not the same ones twice.
    /// </summary>
    internal static string ReadFailure(string output)
    {
        var errors = HostBuilder.FirstErrors(output);
        return errors.Count > 0 ? string.Join("\n", errors) : ProcessRunner.Tail(output, 6);
    }

    /// <summary>A project's compiler arguments as the compiler reads them, with the names of the assemblies it is given: its references and its analyzers.</summary>
    private sealed record Parsed(CSharpCommandLineArguments Csc, string AssemblyName, HashSet<string> Names)
    {
        public static Parsed Of(Arguments arguments)
        {
            var project = arguments.Project;
            var csc = CSharpCommandLineParser.Default.Parse(arguments.Csc, Path.GetDirectoryName(project.FullPath)!, sdkDirectory: null);
            return new Parsed(csc, csc.CompilationName ?? project.AssemblyName ?? project.Name,
                csc.MetadataReferences.Select(r => r.Reference).Concat(csc.AnalyzerReferences.Select(r => r.FilePath))
                    .Select(path => Path.GetFileNameWithoutExtension(path)).ToHashSet(StringComparer.OrdinalIgnoreCase));
        }
    }

    /// <summary>The paths of the projects a project references, itself and through those already read.</summary>
    private static HashSet<string> Reached(ProjectInfo project, Dictionary<string, SourceProject> loaded)
    {
        var reached = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var next = new Queue<string>(project.ProjectReferencePaths);
        while (next.TryDequeue(out var path))
        {
            if (reached.Add(path) && loaded.TryGetValue(path, out var referenced))
            {
                foreach (var further in referenced.ReferencePaths)
                {
                    next.Enqueue(further);
                }
            }
        }

        return reached;
    }

    private static SourceProject Compile(
        Arguments arguments, Parsed command, Dictionary<string, SourceProject> loaded, ConcurrentDictionary<string, MetadataReference> metadata, List<string> errors, string? emitGeneratorsInto, bool sharesName, CancellationToken cancellationToken)
    {
        var project = arguments.Project;
        var unloaded = new List<(string Generator, string Why)>();
        var directory = Path.GetDirectoryName(project.FullPath)!;
        var parsed = command.Csc;
        var reached = Reached(project, loaded);
        // Of several with one assembly name, the one the project references, itself or through others.
        var byAssembly = loaded.Values.GroupBy(p => p.AssemblyName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.FirstOrDefault(p => reached.Contains(p.Path)) ?? g.First(), StringComparer.OrdinalIgnoreCase);

        var files = new Dictionary<SyntaxTree, SourceFile>();
        foreach (var source in parsed.SourceFiles)
        {
            // As MSBuild names it in full: the compiler is given ..\Shared\X.cs as written.
            var path = Path.GetFullPath(source.Path);
            if (!File.Exists(path))
            {
                continue;
            }

            using var stream = File.OpenRead(path);
            var tree = CSharpSyntaxTree.ParseText(SourceText.From(stream), parsed.ParseOptions, path, cancellationToken);
            files[tree] = Describe(path, directory, arguments.Links, arguments.Intermediate, tree, cancellationToken);
        }

        var references = new List<MetadataReference>();
        var projectReferences = new List<string>();
        var compiled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var reference in parsed.MetadataReferences)
        {
            var path = reference.Reference;
            // A project of the set, whatever its output is called and whether it exists: its compilation.
            if (byAssembly.TryGetValue(Path.GetFileNameWithoutExtension(path), out var referenced) && !string.Equals(referenced.Path, project.FullPath, StringComparison.OrdinalIgnoreCase))
            {
                references.Add(referenced.Compilation.ToMetadataReference(reference.Properties.Aliases, reference.Properties.EmbedInteropTypes));
                compiled.Add(referenced.Path);
                continue;
            }

            if (File.Exists(path))
            {
                references.Add(reference.Properties.Aliases.IsDefaultOrEmpty
                    ? metadata.GetOrAdd(path, static p => MetadataReference.CreateFromFile(p))
                    : MetadataReference.CreateFromFile(path, reference.Properties));
            }
        }

        var buildOnly = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in project.ProjectReferencePaths)
        {
            if (loaded.TryGetValue(path, out var referenced))
            {
                projectReferences.Add(referenced.Name);
                if (!compiled.Contains(referenced.Path))
                {
                    buildOnly.Add(referenced.Name);
                }
            }
        }

        var assemblyName = command.AssemblyName;
        var compilation = CSharpCompilation.Create(sharesName ? project.Name : assemblyName, files.Keys, references, parsed.CompilationOptions);
        try
        {
            if (emitGeneratorsInto is not null)
            {
                Generators.EmitMissing(parsed, byAssembly, emitGeneratorsInto, project.Name, errors, cancellationToken);
            }

            compilation = Generators.Run(compilation, parsed, unloaded, cancellationToken);
            foreach (var tree in compilation.SyntaxTrees.Where(t => !files.ContainsKey(t)))
            {
                // Not a file on disk: shown under obj/generated/<generator's assembly>/<generator>/<hint name>, the shape of what EmitCompilerGeneratedFiles writes.
                files[tree] = new SourceFile(GeneratedPlace("obj/generated/" + tree.FilePath.Replace('\\', '/').TrimStart('/')), Generated: true);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // What a generator would have declared is unknown to the analysis; the rest is read.
            errors.Add($"{project.Name}: its source generators did not run ({exception.GetType().Name}: {exception.Message.Split('\n')[0]}); it is read without what they generate");
        }

        PlaceComponents(files, directory, cancellationToken);

        return new SourceProject
        {
            Name = project.Name,
            Path = project.FullPath,
            Directory = directory,
            AssemblyName = assemblyName,
            ReferencePaths = project.ProjectReferencePaths,
            Resources = parsed.ManifestResources,
            Compilation = compilation,
            Files = files,
            References = [.. projectReferences.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
            BuildOnly = buildOnly,
            UnloadedGenerators = unloaded,
        };
    }

    /// <summary>
    /// A file's place in its project: its path under the project's directory, or — for a file compiled
    /// from elsewhere (<c>Compile Include="..\Shared\X.cs" Link="Shared\X.cs"</c>) — where the
    /// project shows it; never a path that climbs out with <c>..</c>.
    /// </summary>
    internal static SourceFile Describe(string path, string directory, IReadOnlyDictionary<string, string> links, string? intermediate, SyntaxTree tree, CancellationToken cancellationToken)
    {
        // What the build writes is <project>/obj/<file> wherever its directory is, so that the same project is the same in both of the tool's modes.
        if (intermediate is not null && System.IO.Path.GetRelativePath(intermediate, path).Replace('\\', '/') is var inside && !ProcessFacts.IsOutside(inside))
        {
            return new SourceFile(GeneratedPlace("obj/" + inside), true);
        }

        var relative = System.IO.Path.GetRelativePath(directory, path).Replace('\\', '/');
        var outside = ProcessFacts.IsOutside(relative);
        var generated = IsGenerated(path, tree, cancellationToken);
        if (!outside)
        {
            return new SourceFile(relative, generated);
        }

        var shown = links.TryGetValue(path, out var link) ? link.Replace('\\', '/') : System.IO.Path.GetFileName(path);
        return new SourceFile(shown, generated);
    }

    /// <summary>
    /// Where what a generator wrote is shown: <c>obj/generated/&lt;assembly&gt;/&lt;generator&gt;/&lt;hint name&gt;</c> is the shape of what the compiler writes with
    /// <c>EmitCompilerGeneratedFiles</c>, and a hint name may have folders of its own (a Razor page's path), so a generator's output would be
    /// a forest of folders deeper than the project's own. It is one file name here, <c>obj/generated/&lt;the rest, with dots&gt;</c>.
    /// </summary>
    internal static string GeneratedPlace(string display)
    {
        const string prefix = "obj/generated/";
        return display.StartsWith(prefix, StringComparison.Ordinal) ? prefix + display[prefix.Length..].Replace('/', '.') : display;
    }

    /// <summary>
    /// The files of a Razor component or view the generator wrote — <c>X_razor.g.cs</c> and its declaration <c>X_razor.decl.g.cs</c> — shown at the
    /// <c>.razor</c> or <c>.cshtml</c> file in the project they come from, which is what the author wrote and the generator says it read:
    /// the <c>#pragma checksum "&lt;file&gt;"</c> it puts first in the file. The declaration has none, and goes with the file of the same hint name.
    /// A file the pragma names outside the project (the views of a package) has no author's file here and stays generated.
    /// </summary>
    internal static void PlaceComponents(Dictionary<SyntaxTree, SourceFile> files, string directory, CancellationToken cancellationToken)
    {
        var origins = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (tree, file) in files)
        {
            if (file.Generated && AuthoredFile(tree, directory, cancellationToken) is { } authored)
            {
                origins[WithoutDeclaration(tree.FilePath)] = authored;
            }
        }

        if (origins.Count == 0)
        {
            return;
        }

        foreach (var (tree, file) in files.ToList())
        {
            if (file.Generated && origins.TryGetValue(WithoutDeclaration(tree.FilePath), out var authored))
            {
                files[tree] = new SourceFile(authored, Generated: false, Mapped: true);
            }
        }
    }

    private static string WithoutDeclaration(string path) =>
        path.Replace('\\', '/').Replace(".decl.g.cs", ".g.cs", StringComparison.OrdinalIgnoreCase);

    /// <summary>The <c>.razor</c> or <c>.cshtml</c> file in the project's directory that the generator's pragma names, relative to it, with <c>/</c>.</summary>
    internal static string? AuthoredFile(SyntaxTree tree, string directory, CancellationToken cancellationToken)
    {
        const string pragma = "#pragma checksum \"";
        var lines = tree.GetText(cancellationToken).Lines;
        for (var i = 0; i < Math.Min(lines.Count, 3); i++)
        {
            var line = lines[i].ToString().TrimStart('\uFEFF');
            if (!line.StartsWith(pragma, StringComparison.Ordinal))
            {
                continue;
            }

            var end = line.IndexOf('"', pragma.Length);
            if (end < 0 || !(line[pragma.Length..end] is var named) || !(named.EndsWith(".razor", StringComparison.OrdinalIgnoreCase) || named.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }

            var relative = System.IO.Path.GetRelativePath(directory, named).Replace('\\', '/');
            return ProcessFacts.IsOutside(relative) ? null : relative;
        }

        return null;
    }

    internal static bool IsGenerated(string path, SyntaxTree tree, CancellationToken cancellationToken)
    {
        var file = System.IO.Path.GetFileName(path);
        if (file.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".g.i.cs", StringComparison.OrdinalIgnoreCase) ||
            file.EndsWith(".designer.cs", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".generated.cs", StringComparison.OrdinalIgnoreCase) ||
            file.Equals("AssemblyInfo.cs", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".AssemblyAttributes.cs", StringComparison.OrdinalIgnoreCase) ||
            file.EndsWith(".AssemblyInfo.cs", StringComparison.OrdinalIgnoreCase) ||
            path.Replace('\\', '/').Contains("/obj/", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return tree.GetRoot(cancellationToken).GetLeadingTrivia().ToString().Contains("<auto-generated", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// Runs a project's source generators, as the compiler would have: what they declare — a Razor
/// component's class, FusionModules' <c>ValidateModules</c>, a logger's methods — is code the
/// project's own source calls, and without it those calls resolve to nothing. A generator that is
/// not built yet (a project of the solution, when nothing was built) or does not load is skipped.
/// </summary>
internal static class Generators
{
    private static readonly Loader AssemblyLoader = new();
    private static readonly Lock Emitting = new();

    /// <summary>What the analyzers and generators of a project read of its .editorconfig files.</summary>
    private static AnalyzerConfigOptionsProvider OptionsOf(CSharpCommandLineArguments arguments)
    {
        var configs = arguments.AnalyzerConfigPaths.Where(File.Exists).Select(path => AnalyzerConfig.Parse(File.ReadAllText(path), path)).ToList();
        return new ConfigOptions(AnalyzerConfigSet.Create(configs));
    }

    /// <summary>
    /// The generators a project names that are projects of the set and were not built: compiled from the source that was read
    /// (what the design-time read of their arguments gave) and written to the path the project names, when that path is under
    /// <paramref name="directory"/>. Nothing is built, so nothing goes into the solution's tree.
    /// </summary>
    public static void EmitMissing(
        CSharpCommandLineArguments arguments, IReadOnlyDictionary<string, SourceProject> byAssembly, string directory, string user, List<string> errors, CancellationToken cancellationToken)
    {
        // Two projects that use one generator are read at once: the second finds it written.
        lock (Emitting)
        {
            EmitMissingAlone(arguments, byAssembly, directory, user, errors, cancellationToken);
        }
    }

    private static void EmitMissingAlone(
        CSharpCommandLineArguments arguments, IReadOnlyDictionary<string, SourceProject> byAssembly, string directory, string user, List<string> errors, CancellationToken cancellationToken)
    {
        var root = System.IO.Path.GetFullPath(directory).TrimEnd('\\', '/') + System.IO.Path.DirectorySeparatorChar;
        foreach (var reference in arguments.AnalyzerReferences)
        {
            var path = System.IO.Path.GetFullPath(reference.FilePath);
            // Under the work directory nothing is built, so what is there is what an earlier run wrote of an older source; elsewhere it is not ours to write.
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase) ||
                !byAssembly.TryGetValue(System.IO.Path.GetFileNameWithoutExtension(path), out var generator) ||
                Emitted.TryGetValue(path, out var done) && ReferenceEquals(done, generator.Compilation))
            {
                continue;
            }

            using var stream = new MemoryStream();
            var result = generator.Compilation.Emit(stream, manifestResources: generator.Resources, cancellationToken: cancellationToken);
            if (!result.Success)
            {
                // The first in ordinal order: the compiler reports the bodies of a project's methods as its threads finish them, and the same failure must say the same thing twice.
                var first = result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.ToString()).Order(StringComparer.Ordinal).FirstOrDefault() ?? "no diagnostic";
                errors.Add($"{user}: its source generator {generator.Name} does not compile, and what it writes is not read ({first.Split('\n')[0]})");
                continue;
            }

            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, stream.ToArray());
            Emitted[path] = generator.Compilation;
            AssemblyLoader.Forget(path);
        }
    }

    /// <summary>Generators this process wrote, by path, and the compilation each was written from.</summary>
    private static readonly ConcurrentDictionary<string, Compilation> Emitted = new(StringComparer.OrdinalIgnoreCase);

    public static CSharpCompilation Run(CSharpCompilation compilation, CSharpCommandLineArguments arguments, List<(string Generator, string Why)> unloaded, CancellationToken cancellationToken)
    {
        var generators = new List<ISourceGenerator>();
        foreach (var path in arguments.AnalyzerReferences.Select(r => r.FilePath).Where(File.Exists))
        {
            // Instances of this project's own, as the compiler has them: another project's run at the same time.
            var (_, found, failure) = StatementFacts.LoadGenerators([new AnalyzerFileReference(path, AssemblyLoader)])[0];
            generators.AddRange(found);
            if (failure is not null)
            {
                // Built for a newer compiler than the tool's (Razor's, of a newer SDK) or a file that is no assembly: what it writes is unknown to the analysis.
                unloaded.Add((System.IO.Path.GetFileName(path), failure));
            }
        }

        if (generators.Count == 0)
        {
            return compilation;
        }

        var driver = CSharpGeneratorDriver.Create(
            generators,
            arguments.AdditionalFiles.Where(f => File.Exists(f.Path)).Select(f => (AdditionalText)new FileText(f.Path)),
            arguments.ParseOptions,
            OptionsOf(arguments));
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out _, cancellationToken);
        return (CSharpCompilation)updated;
    }

    /// <summary>
    /// Loads a generator's assembly from its bytes, not from its file: a generator the solution
    /// builds itself would otherwise stay locked for as long as the tool runs, and the next build
    /// of it — the inventory's, in this very run — could not write it. What a generator depends on
    /// comes from beside it, the same way; Roslyn and the framework are the tool's own.
    /// </summary>
    private sealed class Loader : IAnalyzerAssemblyLoader
    {
        private readonly ConcurrentDictionary<string, Beside> contexts = new(StringComparer.OrdinalIgnoreCase);

        public void AddDependencyLocation(string fullPath)
        {
        }

        /// <summary>
        /// What was loaded from the file and from beside it is dropped, so that the next load reads the file again: an assembly of
        /// the same name cannot be loaded twice into one context, and the next one is made new.
        /// </summary>
        public void Forget(string fullPath)
        {
            contexts.TryRemove(System.IO.Path.GetDirectoryName(fullPath)!, out _);
        }

        public Assembly LoadFromPath(string fullPath) =>
            contexts.GetOrAdd(System.IO.Path.GetDirectoryName(fullPath)!, static directory => new Beside(directory)).LoadBytes(fullPath);

        private sealed class Beside(string directory) : System.Runtime.Loader.AssemblyLoadContext($"generators in {directory}")
        {
            private readonly Dictionary<string, Assembly> assemblies = new(StringComparer.OrdinalIgnoreCase);

            /// <summary>Once: an assembly of one name cannot be loaded twice into a context, and projects read at once ask for the same one.</summary>
            public Assembly LoadBytes(string path)
            {
                lock (assemblies)
                {
                    if (!assemblies.TryGetValue(path, out var assembly))
                    {
                        using var stream = new MemoryStream(File.ReadAllBytes(path));
                        assemblies[path] = assembly = LoadFromStream(stream);
                    }

                    return assembly;
                }
            }

            protected override Assembly? Load(AssemblyName assemblyName)
            {
                // The compiler's own assemblies must be the ones the tool runs on: a generator handed
                // another copy of Roslyn would not be a generator to this one.
                if (assemblyName.Name is null || assemblyName.Name.StartsWith("Microsoft.CodeAnalysis", StringComparison.Ordinal) || assemblyName.Name.StartsWith("System.", StringComparison.Ordinal))
                {
                    return null;
                }

                var path = System.IO.Path.Combine(directory, assemblyName.Name + ".dll");
                return File.Exists(path) ? LoadBytes(path) : null;
            }
        }
    }

    private sealed class FileText(string path) : AdditionalText
    {
        public override string Path => path;

        public override SourceText? GetText(CancellationToken cancellationToken = default)
        {
            using var stream = File.OpenRead(path);
            return SourceText.From(stream);
        }
    }

    /// <summary>The build's properties and items as generators read them: the project's generated .editorconfig, and the user's.</summary>
    private sealed class ConfigOptions(AnalyzerConfigSet set) : AnalyzerConfigOptionsProvider
    {
        public override AnalyzerConfigOptions GlobalOptions { get; } = new Options(set.GlobalConfigOptions.AnalyzerOptions);

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => new Options(set.GetOptionsForSourcePath(tree.FilePath).AnalyzerOptions);

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => new Options(set.GetOptionsForSourcePath(textFile.Path).AnalyzerOptions);

        private sealed class Options(ImmutableDictionary<string, string> values) : AnalyzerConfigOptions
        {
            public override bool TryGetValue(string key, [NotNullWhen(true)] out string? value) => values.TryGetValue(key, out value);

            public override IEnumerable<string> Keys => values.Keys;
        }
    }
}
