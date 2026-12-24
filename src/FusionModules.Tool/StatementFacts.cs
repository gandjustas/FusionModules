using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using FusionModules.Analyzers;
using FusionModules.Tool.Probe;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.MSBuild;

namespace FusionModules.Tool;

/// <summary>
/// What each statement of a program adds to its host — registrations, hosted services, middleware,
/// endpoints — read from an instrumented build of the program: the same sources, compiled with a
/// call after every statement of its body that hands the probe its builder and application, and
/// probed beside the build it was made from. The probe's shares come back as indexes into its own
/// lists; they are taken over into the host's ordinary result by what each line says, and a line
/// the instrumented run has that the ordinary one does not — or the other way round — is a host
/// whose facts are not used.
/// </summary>
internal sealed class StatementFacts(Workspace workspace, InventoryOptions options) : IDisposable
{
    private static readonly string[] Carriers =
    [
        "Microsoft.Extensions.DependencyInjection.IServiceCollection",
        "Microsoft.Extensions.Hosting.IHostApplicationBuilder",
        "Microsoft.AspNetCore.Builder.WebApplicationBuilder",
        "Microsoft.AspNetCore.Builder.IApplicationBuilder",
        "Microsoft.AspNetCore.Routing.IEndpointRouteBuilder",
    ];

    private readonly SemaphoreSlim gate = new(1);
    private MSBuildWorkspace? msbuild;

    public void Dispose()
    {
        msbuild?.Dispose();
        gate.Dispose();
    }

    /// <summary>
    /// Probes an instrumented build of the host's program and puts what each statement added into
    /// <paramref name="host"/>'s result. Returns why it did not, when it did not.
    /// </summary>
    public async Task<string?> AttachAsync(ProjectInfo project, HostInfo host, CancellationToken cancellationToken)
    {
        if (host.Runtime is not { Status: "started" or "built" } ordinary || project.TargetPath is not { } targetPath || !File.Exists(targetPath))
        {
            return "the host was not probed far enough";
        }

        Compilation? compilation;
        List<ISourceGenerator> generators;
        List<string> generated;
        CSharpParseOptions parseOptions;
        List<AdditionalText> additionalTexts;
        Microsoft.CodeAnalysis.Diagnostics.AnalyzerConfigOptionsProvider optionsProvider;
        await gate.WaitAsync(cancellationToken);
        try
        {
            // convert's own load of the solution where the inventory is convert's, else the host's project alone.
            var solution = options.Loaded is { } loaded ? await loaded.OpenAsync(cancellationToken) : (msbuild ??= LoadedSolution.Create(workspace)).CurrentSolution;
            var opened = solution.Projects.FirstOrDefault(candidate => string.Equals(candidate.FilePath, project.FullPath, StringComparison.OrdinalIgnoreCase))
                         ?? await (msbuild ??= LoadedSolution.Create(workspace)).OpenProjectAsync(project.FullPath, cancellationToken: cancellationToken);
            if (options.Loaded is null)
            {
                opened = await LocalFunctions.UnfoldAsync(opened, cancellationToken);
            }

            // The program's own sources, the generators set aside — they run on the instrumented
            // sources below — and the projects it references as they were built: a Razor class
            // library's components exist only in its build.
            var withoutGenerators = opened.WithAnalyzerReferences([]);
            var output = Path.GetDirectoryName(targetPath)!;
            foreach (var reference in opened.ProjectReferences)
            {
                if (opened.Solution.GetProject(reference.ProjectId) is { AssemblyName: var name } &&
                    Path.Combine(output, name + ".dll") is var built && File.Exists(built))
                {
                    withoutGenerators = withoutGenerators.RemoveProjectReference(reference).AddMetadataReference(MetadataReference.CreateFromFile(built));
                }
            }

            compilation = await withoutGenerators.GetCompilationAsync(cancellationToken);
            generators = Generators(opened, project, out generated);
            parseOptions = (CSharpParseOptions)opened.ParseOptions!;
            additionalTexts = [];
            foreach (var document in opened.AdditionalDocuments)
            {
                additionalTexts.Add(new AdditionalDocumentText(document.FilePath ?? document.Name, await document.GetTextAsync(cancellationToken)));
            }
            optionsProvider = opened.AnalyzerOptions.AnalyzerConfigOptionsProvider;
        }
        finally
        {
            gate.Release();
        }

        if (compilation is null)
        {
            return "MSBuild did not load the project";
        }

        var (instrumented, marks) = Instrument(compilation, cancellationToken);
        if (marks == 0)
        {
            return "no program body to instrument";
        }

        // The generators that load run on the instrumented sources — an interceptor names the
        // program as it is now; what the others made comes from the build, as it was made there.
        CSharpGeneratorDriver.Create(generators, additionalTexts, parseOptions, optionsProvider)
            .RunGeneratorsAndUpdateCompilation(instrumented, out instrumented, out _, cancellationToken);
        instrumented = instrumented.AddSyntaxTrees(generated.Select(file =>
            CSharpSyntaxTree.ParseText(Microsoft.CodeAnalysis.Text.SourceText.From(File.ReadAllText(file), System.Text.Encoding.UTF8), parseOptions, file, cancellationToken)));

        var directory = Path.Combine(workspace.Directory, "marks", $"{project.Name}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var name = Path.GetFileName(targetPath);
            var output = Path.Combine(directory, name);
            if (Emit(instrumented, targetPath, output, cancellationToken) is { } failure)
            {
                return failure;
            }

            // The host resolves the application's own assemblies beside its deps file: the whole build
            // output, linked rather than copied, but for the program itself and its symbols.
            Link(Path.GetDirectoryName(targetPath)!, directory, [name, Path.ChangeExtension(name, ".pdb")]);

            var marked = await HostProber.ProbeAsync(project, host.Service, "service", host.Environment ?? new SortedDictionary<string, string>(StringComparer.Ordinal), workspace, options, cancellationToken, instrumented: output);
            // The instrumented run was cut off: neither probe of this host is a finding to keep.
            if (marked.Interrupted)
            {
                ordinary.Interrupted = true;
            }

            if (marked.StatementsNote is { } note)
            {
                return note;
            }

            if (marked.Statements is not { Count: > 0 })
            {
                return $"the instrumented build was probed {marked.Status}, and no mark was reached" +
                       (marked.Status == "started" ? "" : $": {Inventory.Reason(marked).Split('\n')[0]}");
            }

            return TakeOver(marked, ordinary);
        }
        finally
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
                // The probe's process may hold it a moment longer; the workspace is temporary.
            }
            catch (UnauthorizedAccessException)
            {
                // As above: a file the probe still holds; the workspace is temporary.
            }
        }
    }

    /// <summary>
    /// The project's source generators that load in the tool's Roslyn, and, for each that does not —
    /// built for a newer SDK's, as Razor's is — the files it wrote in the build.
    /// </summary>
    internal static List<ISourceGenerator> Generators(Microsoft.CodeAnalysis.Project opened, ProjectInfo project, out List<string> generated) =>
        Generators(opened, project, out generated, out _);

    /// <inheritdoc cref="Generators(Microsoft.CodeAnalysis.Project, ProjectInfo, out List{string})"/>
    /// <param name="notLoaded">The references whose generators did not load: what the build ran in their stead.</param>
    internal static List<ISourceGenerator> Generators(Microsoft.CodeAnalysis.Project opened, ProjectInfo project, out List<string> generated, out List<string> notLoaded)
    {
        var loaded = new List<ISourceGenerator>();
        var failed = new List<string>();
        foreach (var (reference, found, failure) in LoadGenerators(opened.AnalyzerReferences))
        {
            // No generator found counts as not loaded too: a reference whose load failed earlier in the
            // workspace (the failure is reported once) yields none, and an analyzer-only one wrote nothing
            // in the build to take.
            if (failure is not null || found.IsEmpty)
            {
                failed.Add(Path.GetFileNameWithoutExtension(reference.FullPath ?? reference.Display ?? ""));
            }
            else
            {
                loaded.AddRange(found);
            }
        }

        generated = [];
        notLoaded = [];
        if (project.GeneratedFilesPath is { } path &&
            Path.GetFullPath(Path.Combine(Path.GetDirectoryName(project.FullPath)!, path)) is var directory && Directory.Exists(directory))
        {
            foreach (var assembly in failed.Where(name => name.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var written = Path.Combine(directory, assembly);
                if (Directory.Exists(written))
                {
                    notLoaded.Add(assembly);
                    generated.AddRange(Directory.EnumerateFiles(written, "*.cs", SearchOption.AllDirectories).Order(StringComparer.Ordinal));
                }
            }
        }

        return loaded;
    }

    /// <summary>
    /// The generators of each reference, and what loading it said when it failed. Roslyn does not throw for a generator built for a newer
    /// compiler than the tool's: it raises <c>AnalyzerLoadFailed</c> on the reference and finds none.
    /// </summary>
    internal static List<(Microsoft.CodeAnalysis.Diagnostics.AnalyzerReference Reference, ImmutableArray<ISourceGenerator> Found, string? Failure)> LoadGenerators(
        IEnumerable<Microsoft.CodeAnalysis.Diagnostics.AnalyzerReference> references)
    {
        var result = new List<(Microsoft.CodeAnalysis.Diagnostics.AnalyzerReference, ImmutableArray<ISourceGenerator>, string?)>();
        foreach (var reference in references)
        {
            var failures = new List<string>();
            void OnFailed(object? sender, Microsoft.CodeAnalysis.Diagnostics.AnalyzerLoadFailureEventArgs args) =>
                failures.Add(Why(args, (sender as Microsoft.CodeAnalysis.Diagnostics.AnalyzerFileReference)?.FullPath));
            if (reference is Microsoft.CodeAnalysis.Diagnostics.AnalyzerFileReference file)
            {
                file.AnalyzerLoadFailed += OnFailed;
            }

            ImmutableArray<ISourceGenerator> found;
            try
            {
                found = reference.GetGenerators(LanguageNames.CSharp);
            }
            catch (Exception exception)
            {
                found = [];
                failures.Add(exception.Message);
            }
            finally
            {
                if (reference is Microsoft.CodeAnalysis.Diagnostics.AnalyzerFileReference subscribed)
                {
                    subscribed.AnalyzerLoadFailed -= OnFailed;
                }
            }

            result.Add((reference, found, failures.Count == 0 ? null : string.Join(" ", failures)));
        }

        return result;
    }

    /// <summary>What Roslyn said of a generator it did not load, in words: for one built for a newer compiler, which one against which.</summary>
    internal static string Why(Microsoft.CodeAnalysis.Diagnostics.AnalyzerLoadFailureEventArgs args, string? path)
    {
        if (args.ErrorCode == Microsoft.CodeAnalysis.Diagnostics.AnalyzerLoadFailureEventArgs.FailureErrorCode.ReferencesNewerCompiler)
        {
            var tool = typeof(Microsoft.CodeAnalysis.Compilation).Assembly.GetName().Version;
            var built = path is null ? null : CompilerVersionOf(path);
            return $"it is built for Microsoft.CodeAnalysis {built?.ToString(3) ?? "newer than the tool's"}, and the tool reads with {tool?.ToString(3)}";
        }

        var detail = args.Exception is null ? "" : $": {args.Exception.Message.Split('\n')[0]}";
        return $"{args.ErrorCode}{(args.Message.Length > 0 ? " " + args.Message : "")}{detail}";
    }

    /// <summary>The version of Microsoft.CodeAnalysis an assembly was built against; null when it cannot be read.</summary>
    private static Version? CompilerVersionOf(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var pe = new System.Reflection.PortableExecutable.PEReader(stream);
            var reader = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(pe);
            return reader.AssemblyReferences
                .Select(handle => reader.GetAssemblyReference(handle))
                .Where(reference => reader.GetString(reference.Name) == "Microsoft.CodeAnalysis")
                .Select(reference => reference.Version)
                .FirstOrDefault();
        }
        catch (Exception exception) when (exception is IOException or BadImageFormatException or InvalidOperationException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>An additional file of the project, as a generator reads it.</summary>
    private sealed class AdditionalDocumentText(string path, Microsoft.CodeAnalysis.Text.SourceText text) : AdditionalText
    {
        public override string Path { get; } = path;

        public override Microsoft.CodeAnalysis.Text.SourceText GetText(CancellationToken cancellationToken = default) => text;
    }

    /// <summary>Every file of a directory, hard-linked into another — copied where a link cannot be made.</summary>
    internal static void Link(string from, string to, string[] except)
    {
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(from, file);
            if (except.Contains(relative, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            var target = Path.Combine(to, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (!(OperatingSystem.IsWindows() && CreateHardLink(target, file, IntPtr.Zero)))
            {
                File.Copy(file, target);
            }
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string fileName, string existingFileName, IntPtr securityAttributes);

    /// <summary>The id a mark carries: where the statement is, as the analyzer will see it.</summary>
    public static string Id(SyntaxNode statement) => $"{statement.SyntaxTree.FilePath}|{statement.SpanStart}";

    /// <summary>
    /// The program's bodies with a mark after each statement, and one before the first: top-level
    /// statements, a static <c>Main</c>, a Startup's <c>ConfigureServices</c> and <c>Configure</c> —
    /// the statements MOD0015 reads. A mark hands over the locals and parameters declared so far
    /// that carry a service collection, a pipeline or a route builder.
    /// </summary>
    internal static (Compilation Compilation, int Marks) Instrument(Compilation compilation, CancellationToken cancellationToken)
    {
        var marks = 0;
        foreach (var tree in compilation.SyntaxTrees.ToList())
        {
            if (tree.GetRoot(cancellationToken) is not CompilationUnitSyntax root || !ProgramConversion.MightApply(root))
            {
                continue;
            }

            var model = compilation.GetSemanticModel(tree);
            SyntaxNode rewritten;
            var globals = root.Members.OfType<GlobalStatementSyntax>().ToList();
            var replacements = new Dictionary<SyntaxNode, SyntaxNode>();
            if (globals.Count > 0)
            {
                var members = new List<MemberDeclarationSyntax>();
                var carriers = new List<string>();
                var first = true;
                foreach (var member in root.Members)
                {
                    if (member is GlobalStatementSyntax global)
                    {
                        if (first)
                        {
                            members.Add(SyntaxFactory.GlobalStatement(Mark($"{tree.FilePath}|begin", carriers)));
                            first = false;
                        }

                        members.Add(global);
                        carriers.AddRange(Declared(global.Statement, model, cancellationToken));
                        if (global.Statement is not LocalFunctionStatementSyntax)
                        {
                            members.Add(SyntaxFactory.GlobalStatement(Mark(Id(global.Statement), carriers)));
                            marks++;
                        }
                    }
                    else
                    {
                        members.Add(member);
                    }
                }

                rewritten = root.WithMembers(SyntaxFactory.List(members));
            }
            else
            {
                foreach (var method in root.DescendantNodes().OfType<MethodDeclarationSyntax>())
                {
                    if (method.Body is not { } body || model.GetDeclaredSymbol(method, cancellationToken) is not { } symbol ||
                        !(method.Identifier.Text == "Main" && symbol.IsStatic ||
                          method.Identifier.Text is "ConfigureServices" or "Configure" && !symbol.IsStatic && symbol.Parameters.Length > 0))
                    {
                        continue;
                    }

                    var carriers = symbol.Parameters.Where(parameter => IsCarrier(parameter.Type)).Select(parameter => parameter.Name).ToList();
                    var statements = new List<StatementSyntax> { Mark($"{tree.FilePath}|begin|{method.SpanStart}", carriers) };
                    foreach (var statement in body.Statements)
                    {
                        statements.Add(statement);
                        carriers.AddRange(Declared(statement, model, cancellationToken));
                        if (statement is not LocalFunctionStatementSyntax)
                        {
                            statements.Add(Mark(Id(statement), carriers));
                            marks++;
                        }
                    }

                    replacements[body] = body.WithStatements(SyntaxFactory.List(statements));
                }

                if (replacements.Count == 0)
                {
                    continue;
                }

                rewritten = root.ReplaceNodes(replacements.Keys, (original, _) => replacements[original]);
            }

            compilation = compilation.ReplaceSyntaxTree(tree, tree.WithRootAndOptions(rewritten, tree.Options));
        }

        return (compilation, marks);
    }

    private static IEnumerable<string> Declared(StatementSyntax statement, SemanticModel model, CancellationToken cancellationToken) =>
        statement is LocalDeclarationStatementSyntax declaration
            ? declaration.Declaration.Variables
                .Where(variable => variable.Initializer is not null &&
                                   model.GetDeclaredSymbol(variable, cancellationToken) is ILocalSymbol local &&
                                   IsCarrier(local.Type))
                .Select(variable => variable.Identifier.ValueText)
            : [];

    private static bool IsCarrier(ITypeSymbol type) =>
        Carriers.Contains(Name(type)) || type.AllInterfaces.Any(@interface => Carriers.Contains(Name(@interface)));

    private static string Name(ITypeSymbol type) => type.ContainingNamespace is null ? type.Name : $"{type.ContainingNamespace.ToDisplayString()}.{type.MetadataName}";

    private static StatementSyntax Mark(string id, IEnumerable<string> carriers)
    {
        var values = string.Join(", ", carriers.Select(carrier => $"(object){carrier}"));
        return SyntaxFactory.ParseStatement(
            $"((global::System.Action<string, object[]>)global::System.AppDomain.CurrentDomain.GetData(\"FusionModules.Mark\"))?.Invoke({SyntaxFactory.Literal(id).ToFullString()}, new object[] {{ {values} }});");
    }

    /// <summary>The instrumented assembly, with the original's embedded resources; null when it compiled, else why not.</summary>
    private static string? Emit(Compilation compilation, string original, string output, CancellationToken cancellationToken)
    {
        var result = EmitAssembly(compilation, original, output, cancellationToken);
        if (result.Success)
        {
            return null;
        }

        var errors = result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Take(3).Select(diagnostic => diagnostic.ToString());
        return $"the instrumented build does not compile: {string.Join("; ", errors)}";
    }

    /// <summary>
    /// A compilation written as an assembly, with the embedded resources of the assembly its project's
    /// build made (<paramref name="original"/>): what the build put in it from .resx and the like,
    /// which a compilation alone does not have. Warnings stay warnings, whatever the project says.
    /// </summary>
    internal static EmitResult EmitAssembly(Compilation compilation, string original, string output, CancellationToken cancellationToken)
    {
        // Warnings stay warnings: the marks make code after a return unreachable.
        compilation = compilation.WithOptions(compilation.Options
            .WithGeneralDiagnosticOption(ReportDiagnostic.Default)
            .WithSpecificDiagnosticOptions(ImmutableDictionary<string, ReportDiagnostic>.Empty));
        var resources = new List<ResourceDescription>();
        using (var reader = new PEReader(File.OpenRead(original)))
        {
            var metadata = reader.GetMetadataReader();
            foreach (var handle in metadata.ManifestResources)
            {
                var resource = metadata.GetManifestResource(handle);
                if (!resource.Implementation.IsNil)
                {
                    continue;
                }

                var content = reader.GetSectionData(reader.PEHeaders.CorHeader!.ResourcesDirectory.RelativeVirtualAddress).GetContent();
                var start = (int)resource.Offset;
                var bytes = content.AsSpan(start + 4, BitConverter.ToInt32(content.AsSpan(start, 4))).ToArray();
                var name = metadata.GetString(resource.Name);
                resources.Add(new ResourceDescription(name, () => new MemoryStream(bytes), (resource.Attributes & System.Reflection.ManifestResourceAttributes.VisibilityMask) == System.Reflection.ManifestResourceAttributes.Public));
            }
        }

        using var stream = File.Create(output);
        return compilation.Emit(stream, manifestResources: resources, cancellationToken: cancellationToken);
    }

    /// <summary>
    /// The instrumented run's shares, as indexes into the ordinary run's lists: each line of the one
    /// matched to an unused line of the other that says the same. Null when every line matched.
    /// </summary>
    private static string? TakeOver(ProbeOutput marked, ProbeOutput ordinary)
    {
        // A Startup's pipeline is read only through the marks: the instrumented run's is the host's.
        ordinary.Pipeline ??= marked.Pipeline;
        var services = Matcher(marked.Services, ordinary.Services, service => $"{service.Lifetime} {Names.Service(service)} -> {Names.Implementation(service)}");
        var hosted = Matcher(marked.HostedServices, ordinary.HostedServices, service => service.Type ?? Names.Method(service.Factory ?? "?"));
        var endpoints = Matcher(marked.Endpoints, ordinary.Endpoints, endpoint => $"{string.Join(",", endpoint.Methods ?? [])} {endpoint.Route ?? endpoint.DisplayName} {endpoint.Kind}");
        var pipeline = Matcher(marked.Pipeline, ordinary.Pipeline, step => step);
        var unmatched = new List<string>();

        // The same host, or the marks describe another: as many of each thing, either way.
        foreach (var (what, was, now) in new[]
                 {
                     ("registrations", ordinary.Services?.Count, marked.Services?.Count),
                     ("hosted services", ordinary.HostedServices?.Count, marked.HostedServices?.Count),
                     ("endpoints", ordinary.Endpoints?.Count, marked.Endpoints?.Count),
                     ("middleware", ordinary.Pipeline?.Count, marked.Pipeline?.Count),
                 })
        {
            if (was != now)
            {
                unmatched.Add($"{now?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "no"} {what} instead of {was?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none"}");
            }
        }

        var statements = new List<ProbeStatement>();
        foreach (var statement in marked.Statements!)
        {
            statements.Add(new ProbeStatement
            {
                Id = statement.Id,
                Services = Map(statement.Services, services, "registration", unmatched),
                FrameworkServices = statement.FrameworkServices,
                Application = statement.Application,
                HostedServices = Map(statement.HostedServices, hosted, "hosted service", unmatched),
                Removed = statement.Removed,
                Middleware = Map(statement.Middleware, pipeline, "middleware", unmatched),
                Endpoints = Map(statement.Endpoints, endpoints, "endpoint", unmatched),
                Sources = statement.Sources,
            });
        }

        ordinary.Statements = statements;
        if (unmatched.Count > 0)
        {
            ordinary.StatementsNote = $"the instrumented run composed what the ordinary one did not: {string.Join("; ", unmatched.Distinct(StringComparer.Ordinal).Take(5))}";
            return ordinary.StatementsNote;
        }

        return null;
    }

    private static Func<int, int?> Matcher<T>(List<T>? from, List<T>? to, Func<T, string> line)
    {
        var free = new Dictionary<string, Queue<int>>(StringComparer.Ordinal);
        for (var i = 0; i < (to?.Count ?? 0); i++)
        {
            var key = line(to![i]);
            if (!free.TryGetValue(key, out var queue))
            {
                free[key] = queue = new Queue<int>();
            }

            queue.Enqueue(i);
        }

        var mapped = new Dictionary<int, int?>();
        for (var i = 0; i < (from?.Count ?? 0); i++)
        {
            mapped[i] = free.TryGetValue(line(from![i]), out var queue) && queue.Count > 0 ? queue.Dequeue() : null;
        }

        return index => mapped.GetValueOrDefault(index);
    }

    private static List<int>? Map(List<int>? indexes, Func<int, int?> matcher, string what, List<string> unmatched)
    {
        if (indexes is null)
        {
            return null;
        }

        var result = new List<int>();
        foreach (var index in indexes)
        {
            if (matcher(index) is { } mapped)
            {
                result.Add(mapped);
            }
            else
            {
                unmatched.Add($"a {what}");
            }
        }

        return result;
    }
}
