using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using FusionModules.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace FusionModules.Tool;

/// <summary>
/// The solution's own analyzers over what convert wrote: a rule raised to an error, by .editorconfig or TreatWarningsAsErrors, stops
/// <c>dotnet build</c>, and the compiler alone does not know it. fullstackhero's starter kit was "converted, builds", and its build
/// stopped at CA1812 in the new Module.cs (0.24's check).
/// </summary>
internal static class SolutionRules
{
    /// <summary>The errors of the analyzers that the project has now and had not before, in ordinal order.</summary>
    public static async Task<List<Diagnostic>> BrokenAsync(Compilation after, Project project, Func<Task<Compilation?>> before, CancellationToken cancellationToken)
    {
        var analyzers = project.AnalyzerReferences.SelectMany(reference => Load(reference)).Where(analyzer => MayStop(analyzer, after, project.AnalyzerOptions)).ToImmutableArray();
        if (analyzers.Length == 0)
        {
            return [];
        }

        // The package's own: the project may have had no reference to it until now.
        analyzers = analyzers.Add(new ModuleTypesSuppressor());
        var now = await ErrorsAsync(after, analyzers, project.AnalyzerOptions, cancellationToken);
        if (now.Count == 0)
        {
            return [];
        }

        // An error this process alone sees was there before too: the project built.
        var had = new HashSet<string>(StringComparer.Ordinal);
        if (await before() is { } was)
        {
            had.UnionWith((await ErrorsAsync(was, analyzers, project.AnalyzerOptions, cancellationToken)).Select(ProjectEmitter.Key));
        }

        return [.. now.Where(error => !had.Contains(ProjectEmitter.Key(error))).DistinctBy(ProjectEmitter.Key, StringComparer.Ordinal).OrderBy(ProjectEmitter.Key, StringComparer.Ordinal)];
    }

    /// <summary>
    /// The project's analyzers that need a newer compiler than this process has, where a warning is an error: their rules are not run
    /// here, and dotnet build runs them. An SDK newer than the tool brings its style rules (EnforceCodeStyleInBuild) for its own compiler.
    /// </summary>
    public static List<string> NotRun(Compilation compilation, Project project) =>
        compilation.Options.GeneralDiagnosticOption != ReportDiagnostic.Error
            ? []
            : [.. project.AnalyzerReferences.OfType<AnalyzerFileReference>().Select(reference => reference.FullPath)
                .Where(path => NeedsNewer(path, typeof(Compilation).Assembly.GetName().Version!)).Select(path => Path.GetFileNameWithoutExtension(path))
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    /// <summary>Whether an assembly references a compiler newer than the version.</summary>
    internal static bool NeedsNewer(string path, Version compiler)
    {
        try
        {
            using var file = new PEReader(File.OpenRead(path));
            var reader = file.GetMetadataReader();
            return reader.AssemblyReferences.Select(reader.GetAssemblyReference)
                .Any(reference => reader.GetString(reference.Name) == "Microsoft.CodeAnalysis" && reference.Version > compiler);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>Where a program uses the types of a module it references: the module, the first types and the first place.</summary>
    public static async Task<List<(string What, Location? At)>> UsedModulesAsync(Compilation program, AnalyzerOptions options, CancellationToken cancellationToken)
    {
        var used = new List<(string, Location?)>();
        foreach (var module in (await ErrorsAsync(program, [new HostAnalyzer()], options, cancellationToken))
                     .Where(error => error.Id == Diagnostics.HostMustNotUseModuleTypesId)
                     .Select(error => program.References.Select(reference => program.GetAssemblyOrModuleSymbol(reference)).OfType<IAssemblySymbol>()
                         .FirstOrDefault(assembly => error.GetMessage(System.Globalization.CultureInfo.InvariantCulture).Contains($"'{assembly.Name}'", StringComparison.Ordinal)))
                     .OfType<IAssemblySymbol>())
        {
            var names = program.SyntaxTrees.SelectMany(tree =>
            {
                var model = program.GetSemanticModel(tree);
                return tree.GetRoot(cancellationToken).DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.SimpleNameSyntax>()
                    .Select(name => (Type: model.GetSymbolInfo(name, cancellationToken).Symbol as INamedTypeSymbol, Name: name))
                    .Where(use => SymbolEqualityComparer.Default.Equals(use.Type?.ContainingAssembly, module));
            }).ToList();
            var types = names.Select(use => use.Type!.Name).Distinct(StringComparer.Ordinal).ToList();
            used.Add((
                types.Count == 0 ? $"types of {module.Name}" : $"{string.Join(", ", types.Take(3))}{(types.Count > 3 ? $" and {types.Count - 3} more" : "")} of {module.Name}",
                names.Count == 0 ? null : names[0].Name.GetLocation()));
        }

        return used;
    }

    private static async Task<List<Diagnostic>> ErrorsAsync(Compilation compilation, ImmutableArray<DiagnosticAnalyzer> analyzers, AnalyzerOptions options, CancellationToken cancellationToken) =>
        [.. (await compilation.WithAnalyzers(analyzers, new CompilationWithAnalyzersOptions(options, onAnalyzerException: null, concurrentAnalysis: true, logAnalyzerExecutionTime: false, reportSuppressedDiagnostics: false))
                .GetAnalyzerDiagnosticsAsync(cancellationToken))
            // AD0001: the analyzer itself failed, in this process.
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error && !diagnostic.IsSuppressed && diagnostic.Id != "AD0001")];

    /// <summary>Whether a rule of the analyzer's may be an error here: most solutions raise none, and nothing is run for them.</summary>
    private static bool MayStop(DiagnosticAnalyzer analyzer, Compilation compilation, AnalyzerOptions options)
    {
        try
        {
            // The package's own advice and errors: convert's to keep, and checked as it converts.
            return analyzer is not DiagnosticSuppressor && analyzer.SupportedDiagnostics.Any(rule => !rule.Id.StartsWith("MOD0", StringComparison.Ordinal) && (IsError(rule, compilation) || IsErrorInBulk(rule, compilation, options)));
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool IsError(DiagnosticDescriptor rule, Compilation compilation)
    {
        var all = compilation.Options.GeneralDiagnosticOption;
        if (rule.GetEffectiveSeverity(compilation.Options) == ReportDiagnostic.Error)
        {
            return true;
        }

        return compilation.Options.SyntaxTreeOptionsProvider is { } provider &&
               ((provider.TryGetGlobalDiagnosticValue(rule.Id, CancellationToken.None, out var global) && Stops(global, all)) ||
                compilation.SyntaxTrees.Any(tree => provider.TryGetDiagnosticValue(tree, rule.Id, CancellationToken.None, out var severity) && Stops(severity, all)));
    }

    /// <summary>
    /// Whether .editorconfig raises all rules, or the rule's category, to an error, which no rule's own severity shows; and a style rule
    /// (IDE…), whose severity can stand in its option too: those are here only where the build enforces them (EnforceCodeStyleInBuild).
    /// evolutionary-architecture's build stopped at IDE0065, and convert had listed the errors without it.
    /// </summary>
    private static bool IsErrorInBulk(DiagnosticDescriptor rule, Compilation compilation, AnalyzerOptions options)
    {
        if (rule.Id.StartsWith("IDE", StringComparison.Ordinal))
        {
            return true;
        }

        var category = $"dotnet_analyzer_diagnostic.category-{rule.Category}.severity";
        return compilation.SyntaxTrees.Select(options.AnalyzerConfigOptionsProvider.GetOptions)
            .Any(tree => (tree.TryGetValue(category, out var severity) || tree.TryGetValue("dotnet_analyzer_diagnostic.severity", out severity)) &&
                         severity.Trim().ToLowerInvariant() is var level && (level == "error" || (level == "warning" && compilation.Options.GeneralDiagnosticOption == ReportDiagnostic.Error)));
    }

    private static bool Stops(ReportDiagnostic severity, ReportDiagnostic all) =>
        severity == ReportDiagnostic.Error || (severity == ReportDiagnostic.Warn && all == ReportDiagnostic.Error);

    private static ImmutableArray<DiagnosticAnalyzer> Load(AnalyzerReference reference)
    {
        try
        {
            return reference.GetAnalyzers(LanguageNames.CSharp);
        }
        catch (Exception)
        {
            // Built for a newer compiler, or no assembly at all: what it says only the build shows.
            return [];
        }
    }
}
