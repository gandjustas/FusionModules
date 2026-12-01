#:package Microsoft.Build.Locator
#:package Microsoft.CodeAnalysis.Workspaces.MSBuild
#:package Microsoft.CodeAnalysis.CSharp.Workspaces
#:property TreatWarningsAsErrors=false
#:property PublishAot=false
// MOD0015's time, two builds of the analyzer against each other, on one solution's programs.
//
//   dotnet run eng/performance/Mod0015.cs -c Release -- <solution> <analyzers dir A> <analyzers dir B> [runs]
//
// Each directory holds a FusionModules.Analyzers.dll — a release's and a branch's, say — loaded in
// a load context of its own. The solution is opened once with MSBuild (restore it first); every
// program that references FusionModules is analyzed by ProgramConversionAnalyzer alone, A and B
// in turn, each time on a fresh copy of the compilation, so that neither inherits the other's
// bound trees. The time is the analyzer's own execution time as Roslyn measures it — finer than
// the 1 ms of the compiler's -p:ReportAnalyzer report, which eng/performance/mod0015.sh reads.
using System.Runtime.Loader;
using Microsoft.Build.Locator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.MSBuild;

if (args.Length < 3)
{
    Console.Error.WriteLine("Usage: dotnet run eng/performance/Mod0015.cs -c Release -- <solution> <analyzers dir A> <analyzers dir B> [runs]");
    return 1;
}

MSBuildLocator.RegisterDefaults();
return await Bench.RunAsync(args[0], args[1], args[2], args.Length > 3 ? int.Parse(args[3]) : 10);

internal static class Bench
{
    public static async Task<int> RunAsync(string path, string a, string b, int runs)
    {
        using var workspace = MSBuildWorkspace.Create();
        var solution = await workspace.OpenSolutionAsync(path);
        var programs = new List<(string Name, Compilation Compilation, AnalyzerOptions Options)>();
        foreach (var project in solution.Projects)
        {
            if (project.CompilationOptions?.OutputKind is OutputKind.ConsoleApplication or OutputKind.WindowsApplication &&
                await project.GetCompilationAsync() is { } compilation &&
                compilation.GetTypeByMetadataName("FusionModules.ModuleBase") is not null)
            {
                programs.Add((project.Name, compilation, project.AnalyzerOptions));
            }
        }

        Console.WriteLine($"{programs.Count} programs reference FusionModules");
        var analyzers = new[] { ("A", Load(a)), ("B", Load(b)) };
        var totals = analyzers.ToDictionary(pair => pair.Item1, _ => new List<double>());
        var perProgram = analyzers.ToDictionary(pair => pair.Item1, _ => programs.ToDictionary(program => program.Name, _ => new List<double>()));
        var reported = analyzers.ToDictionary(pair => pair.Item1, _ => 0);

        // One untimed round each: the analyzers' JIT and the workspace's first binding.
        for (var run = 0; run <= runs; run++)
        {
            foreach (var (label, analyzer) in run % 2 == 0 ? analyzers : analyzers.Reverse())
            {
                var total = 0.0;
                var diagnostics = 0;
                foreach (var (name, compilation, options) in programs)
                {
                    var withAnalyzers = compilation.Clone().WithAnalyzers(
                        [analyzer],
                        new CompilationWithAnalyzersOptions(options, onAnalyzerException: null, concurrentAnalysis: false, logAnalyzerExecutionTime: true));
                    diagnostics += (await withAnalyzers.GetAnalyzerDiagnosticsAsync()).Count(diagnostic => diagnostic.Id == "MOD0015");
                    var milliseconds = (await withAnalyzers.GetAnalyzerTelemetryInfoAsync(analyzer, CancellationToken.None)).ExecutionTime.TotalMilliseconds;
                    total += milliseconds;
                    if (run > 0)
                    {
                        perProgram[label][name].Add(milliseconds);
                    }
                }

                if (run > 0)
                {
                    totals[label].Add(total);
                }

                reported[label] = diagnostics;
            }
        }

        foreach (var (label, _) in analyzers)
        {
            var sorted = totals[label].Order().ToList();
            Console.WriteLine($"{label}: median {Median(sorted):F2} ms, min {sorted[0]:F2}, max {sorted[^1]:F2} over {runs} runs; MOD0015 reported {reported[label]} times");
        }

        Console.WriteLine("per program, median ms (A / B):");
        foreach (var (name, _, _) in programs.OrderByDescending(program => Median(perProgram["A"][program.Name].Order().ToList())))
        {
            Console.WriteLine($"  {Median(perProgram["A"][name].Order().ToList()),8:F2} / {Median(perProgram["B"][name].Order().ToList()),8:F2}  {name}");
        }

        return 0;
    }

    private static double Median(List<double> sorted) =>
        sorted.Count == 0 ? 0 : sorted.Count % 2 == 1 ? sorted[sorted.Count / 2] : (sorted[sorted.Count / 2 - 1] + sorted[sorted.Count / 2]) / 2;

    /// <summary>ProgramConversionAnalyzer from a directory, in a load context of its own: two builds of one assembly side by side.</summary>
    private static DiagnosticAnalyzer Load(string directory)
    {
        var context = new AssemblyLoadContext(directory, isCollectible: false);
        var assembly = context.LoadFromAssemblyPath(Path.GetFullPath(Path.Combine(directory, "FusionModules.Analyzers.dll")));
        var type = assembly.GetType("FusionModules.Analyzers.ProgramConversionAnalyzer", throwOnError: true)!;
        return (DiagnosticAnalyzer)Activator.CreateInstance(type, nonPublic: true)!;
    }
}
