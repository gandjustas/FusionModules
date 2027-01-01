using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using FusionModules.Tool.Probe;

namespace FusionModules.Tool;

internal sealed class InventoryOptions
{
    public string Path { get; set; } = ".";

    public string? Output { get; set; }

    /// <summary>--format json: the whole document to standard output.</summary>
    public bool Json { get; set; }

    /// <summary>No restore, no build, no probe: project evaluation and deployment files only.</summary>
    public bool Static { get; set; }

    public TimeSpan ProbeTimeout { get; set; } = TimeSpan.FromSeconds(60);

    public string Configuration { get; set; } = "Debug";

    public string? Framework { get; set; }

    public string? WorkDirectory { get; set; }

    public string? EnvironmentName { get; set; }

    public string? LaunchProfile { get; set; }

    public List<string> ComposeFiles { get; set; } = [];

    public bool UseDockerCli { get; set; } = true;

    public bool AllServices { get; set; }

    public Dictionary<string, string> Environment { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>--env host:NAME=VALUE: for the host of that service, project or assembly name only.</summary>
    public List<(string Scope, string Name, string Value)> ScopedEnvironment { get; set; } = [];

    public int Parallelism { get; set; } = Math.Clamp(System.Environment.ProcessorCount / 2, 1, 4);

    public bool Quiet { get; set; }

    /// <summary>--compare: an inventory taken before, to compare this one with.</summary>
    public string? Compare { get; set; }

    /// <summary>
    /// --statements: probe each host a second time, an instrumented build of its program, for what
    /// each statement adds — registrations, hosted services, middleware, endpoints.
    /// </summary>
    public bool Statements { get; set; }

    /// <summary>
    /// With <see cref="Statements"/>, only the hosts that can be modules are probed a second time:
    /// a project targeting net8.0 or later, as FusionModules needs. convert takes no other, and the
    /// instrumented build and probe of a net6.0 service is time it never uses.
    /// </summary>
    public bool StatementsForModulesOnly { get; set; }

    /// <summary>Every host probed anew: no probe taken from the cache of the work directory.</summary>
    public bool NoCache { get; set; }

    /// <summary>The command only reads the solution — evaluate, modularize, baseline, check —: what MSBuild answered a run before is taken where nothing it reads changed.</summary>
    public bool OnlyRead { get; set; }

    /// <summary>
    /// The inventory taken before a step that changes C# sources only — convert's — in the same work
    /// directory: its evaluation and restore, and its deployment, are taken over where the files they
    /// read are as they were (their fingerprints the same), instead of being made again.
    /// </summary>
    public InventoryDocument? Earlier { get; set; }

    /// <summary>
    /// Where each host is probed, given by convert for the inventory after: a host it compiled in its
    /// own process, put together in a folder of the run's; null for a host nothing of which changed,
    /// whose probe <see cref="Earlier"/> has. With it, nothing is built: convert's hosts are compiled
    /// already, the others are as they were.
    /// </summary>
    public Func<HostInfo, ProjectInfo, CancellationToken, Task<ProbeTarget?>>? Targets { get; set; }

    /// <summary>
    /// The projects, by full path, the caller has just built as they are now, with this inventory's own properties — join, before
    /// convert and in the copy: they are not built again, nor is the solution restored where every other project was before.
    /// </summary>
    public Func<string, bool>? Built { get; set; }

    /// <summary>With <see cref="Built"/>: what was not built has no part in what is asked — the copy join compares the host in.</summary>
    public bool OnlyTheBuilt { get; set; }

    /// <summary>
    /// Of a project the deployment runs more than once — a replica under another name, a second resource — one host: a project
    /// is one module, whatever runs it. convert's and join's; an inventory of its own lists each.
    /// </summary>
    public bool OneHostPerProject { get; set; }

    /// <summary>The solution loaded, or to load, for the whole run the inventory is a part of: convert's.</summary>
    public LoadedSolution? Loaded { get; set; }
}

/// <summary>An assembly to probe in place of a host's build output, and the folder it reads its settings from when not the project's.</summary>
internal sealed record ProbeTarget(string Assembly, string? ContentRoot);

/// <summary><c>dotnet modules compare</c>: two inventories, or with --merged, one host against the services it took in.</summary>
internal sealed record CompareOptions(string Before, string After, string? Host, List<string> Services);

/// <summary><c>dotnet modules topology</c>: the hosts of one inventory as one host.</summary>
internal sealed record TopologyOptions(string Inventory, List<string> Hosts, bool Pairs, string? Output = null)
{
    /// <summary>--modules: the set asked about, empty for a report of each module; null for a preview of the hosts.</summary>
    public List<string>? Modules { get; init; }

    /// <summary>For --modules: the code and the inventory it is read from, as evaluate takes them.</summary>
    public EvaluateOptions Analysis { get; init; } = new();
}

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        // A crash past every catch — a thread of a library's — says so in a line, not only by its exit code
        // (run-aspnetcore's and ms-sample's runs ended -1 with one line of output and no report).
        AppDomain.CurrentDomain.UnhandledException += (_, unhandled) =>
            Console.Error.WriteLine($"dotnet-modules: the process stops on an exception nothing caught: {unhandled.ExceptionObject}");

        // The terminal's window closed while convert or join works: a few seconds to put the packages' versions back.
        using var closed = PosixSignalRegistration.Create(PosixSignal.SIGHUP, _ => FusionPackages.UndoPending());
        try
        {
            return await RunAsync(args);
        }
        finally
        {
            // Stopped, and the run did not end in the time it had for it.
            FusionPackages.UndoPending();
            await ProcessRunner.ShutdownCompilerAsync();
        }
    }

    private static async Task<int> RunAsync(string[] args)
    {
        ProcessRunner.Inherited = new HashSet<string>(System.Environment.GetEnvironmentVariables().Keys.Cast<string>(), StringComparer.OrdinalIgnoreCase);

        // MSBuildWorkspace's build host inherits these too: see ProcessRunner.OwnBuild.
        foreach (var (name, value) in ProcessRunner.OwnBuild)
        {
            System.Environment.SetEnvironmentVariable(name, value);
        }

        Console.OutputEncoding = System.Text.Encoding.UTF8;
        var baseline = new System.CommandLine.Command("baseline", "The dependencies between the solution's modules, saved for check to compare with.")
        {
            CommandLine.BaselineCreate().Runs(BaselineAsync),
        };
        var root = CommandLine.Root(
            CommandLine.Evaluate().Runs(EvaluateAsync),
            baseline,
            CommandLine.Checked().Runs(CheckAsync),
            CommandLine.Modularized().Runs(ModularizeAsync),
            CommandLine.Topology().Runs(TopologyAsync),
            CommandLine.Inventory().Runs(InventoryAsync),
            CommandLine.Compare().Runs(CompareAsync),
            CommandLine.Convert().Runs(ConvertAsync),
            CommandLine.Join().Runs(JoinAsync),
            CommandLine.MarkersOf().Runs((options, _) => Task.FromResult(MarkersCommand(options.Path, options.Json))));
        if (args.Length == 0)
        {
            await root.Parse(["--help"], CommandLine.Configuration).InvokeAsync();
            return InputError;
        }

        try
        {
            return await CommandLine.RunAsync(root, args);
        }
        catch (UsageException exception)
        {
            await Console.Error.WriteLineAsync(exception.Message);
            await Console.Error.WriteLineAsync($"Run '{Invocation.Tool} {(root.Subcommands.Any(command => command.Name == args[0]) ? args[0] + " " : "")}--help' for {(root.Subcommands.Any(command => command.Name == args[0]) ? "its options" : "the commands")}.");
            return InputError;
        }
        catch (Exception exception) when (exception is InventoryInputException or AnalysisException or Check.CheckInputException)
        {
            await Console.Error.WriteLineAsync(exception.Message);
            return InputError;
        }
        catch (OperationCanceledException)
        {
            await Console.Error.WriteLineAsync(args[0] is "convert" or "join" ? "Stopped: nothing was written." : "Stopped.");
            return Stopped;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            // A file held by another program, a folder that cannot be written, no `dotnet` on the path: the message names it.
            await Console.Error.WriteLineAsync($"{args[0]} stopped: {exception.Message}");
            return InputError;
        }
        catch (Exception exception)
        {
            await Console.Error.WriteLineAsync(Unexpected(args, exception));
            return OwnError;
        }
    }

    /// <summary>An error of the tool's own: a line of what it was, and a file with the rest, to report.</summary>
    internal static string Unexpected(string[] args, Exception exception)
    {
        var what = $"{args[0]} stopped on an error of its own: {exception.GetType().Name}: {exception.Message}";
        try
        {
            var file = Path.Combine(Path.GetTempPath(), "fusion-modules", $"error-{DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, $"{Invocation.Tool} {string.Join(' ', args)}\nFusionModules.Tool {Version}, {RuntimeInformation.FrameworkDescription}, {RuntimeInformation.OSDescription}\n\n{exception}\n");
            return $"{what}\nPlease report it, with {file}: https://github.com/gandjustas/FusionModules/issues";
        }
        catch (Exception unwritten) when (unwritten is IOException or UnauthorizedAccessException)
        {
            return $"{what}\n{exception}\nPlease report it: https://github.com/gandjustas/FusionModules/issues";
        }
    }

    /// <summary>A wrong command line or input, of every command: 1 and 2 are answers (markers left, a check failed, a difference), this is none.</summary>
    private const int InputError = 4;

    /// <summary>The tool failed on an error of its own: no answer either.</summary>
    private const int OwnError = 3;

    /// <summary>Ctrl+C, as a shell says it: 128 and SIGINT's number.</summary>
    private const int Stopped = 130;

    internal static string Version =>
        typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0] ?? "0.0.0";

    /// <summary>The whole report's file, said on the console where no option named it: -q or not, it is the one way to the rest.</summary>
    private static void SayWhere(EvaluateOptions options, string? folder, string name)
    {
        if (options.Output is null && folder is not null)
        {
            Console.WriteLine($"The whole report: {Path.Combine(folder, name)}.md, and .json; --format md prints it.");
        }
    }

    private static async Task<int> InventoryAsync(InventoryOptions options, CancellationToken cancellationToken)
    {
        // Read first: a wrong path should not cost a build of the solution.
        var baseline = options.Compare is null ? null : await ReadAsync(options.Compare);

        if (options.Statements && !Microsoft.Build.Locator.MSBuildLocator.IsRegistered)
        {
            Microsoft.Build.Locator.MSBuildLocator.RegisterDefaults();
        }

        Action<string> log = options.Quiet ? _ => { } : message => Console.Error.WriteLine(message);
        var document = await new Inventory(options, log).RunAsync(cancellationToken);
        var json = JsonSerializer.Serialize(document, JsonFormat.Options);
        var toOutput = options.Output is null;
        if (toOutput && !options.Json && ReportText.FolderOf(options, options.Path) is { } folder)
        {
            try
            {
                ReportText.MakeFolder(folder);
                var file = Path.Combine(folder, "inventory.json");
                await File.WriteAllTextAsync(file, json, cancellationToken);
                InventoryWriter.Console(Console.Out, document);
                Console.WriteLine($"The whole inventory: {file}; --format json prints it.");
                toOutput = false;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // A solution that cannot be written: the document is all there is.
            }
        }

        if (toOutput)
        {
            await Console.Out.WriteLineAsync(json);
        }
        else if (options.Output is not null)
        {
            await File.WriteAllTextAsync(options.Output, json, cancellationToken);
            log($"Wrote {options.Output}: {document.Deployment.Services.Count} deployment services, {document.Projects.Count} projects, {document.Hosts.Count} hosts, {document.Errors.Count} errors.");
        }

        if (baseline is null)
        {
            return 0;
        }

        // Beside the JSON, not into it, when the JSON goes to standard output.
        var comparison = Comparison.Compare(baseline, document);
        comparison.Write(toOutput ? Console.Error : Console.Out, options.Compare!, options.Output ?? "this inventory");
        return comparison.Same ? 0 : 2;
    }

    private static async Task<int> ConvertAsync(ConvertOptions options, CancellationToken cancellationToken)
    {
        await ProcessRunner.RequireSdkAsync(options.Inventory.Path, cancellationToken);
        if (!Microsoft.Build.Locator.MSBuildLocator.IsRegistered)
        {
            Microsoft.Build.Locator.MSBuildLocator.RegisterDefaults();
        }

        Action<string> log = options.Inventory.Quiet ? _ => { } : message => Console.Error.WriteLine(message);
        ConvertReport report;
        int exitCode;
        try
        {
            (report, exitCode) = await new Converter(options, log).RunAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is not (OperationCanceledException or InventoryInputException))
        {
            // Whatever it was, nothing of convert's is on disk: the overlay is written last. Said, and the report written.
            report = new ConvertReport { Solution = options.Inventory.Path };
            report.Failures.Add($"internal: {exception.GetType().Name}: {exception.Message} — nothing written. Run convert again with --report <file>; if it fails the same way, report the exception with that file to FusionModules.");
            report.Notes.Add(exception.ToString());
            exitCode = 2;
        }

        await ReportText.PrintAsync(Console.Out, report.Root, ReportText.FileOf("convert", options.Inventory, report.Solution), options.Details,
            writer => Converter.WriteAsync(report, writer), writer => Converter.WriteBriefAsync(report, writer));
        await WriteJsonAsync(options.Report, report);

        // Where the time went, -q or not: on standard error, beside the report's own copy — after the report, not in it
        // (run-aspnetcore, arcade: "convert phases" between two services' sections).
        await Console.Out.FlushAsync(CancellationToken.None);
        await Console.Error.WriteLineAsync(PhasesLine("convert", report.Phases));
        return exitCode;
    }

    private static async Task WriteJsonAsync<T>(string? file, T report)
    {
        if (file is not null)
        {
            await File.WriteAllTextAsync(file, System.Text.Json.JsonSerializer.Serialize(report, JsonFormat.Options));
        }
    }

    private static string PhasesLine(string command, IEnumerable<ConvertPhase> phases) =>
        $"{command} phases: " + string.Join("; ", phases.Select(phase => $"{phase.Name} {phase.Seconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)}s"));

    private static async Task<int> JoinAsync(JoinOptions options, CancellationToken cancellationToken)
    {
        await ProcessRunner.RequireSdkAsync(options.Inventory.Path, cancellationToken);
        if (!Microsoft.Build.Locator.MSBuildLocator.IsRegistered)
        {
            Microsoft.Build.Locator.MSBuildLocator.RegisterDefaults();
        }

        Action<string> log = options.Inventory.Quiet ? _ => { } : message => Console.Error.WriteLine(message);
        var report = await new Joiner(options, log).RunAsync(cancellationToken);
        var root = report.Solution.Length > 0 && File.Exists(report.Solution) ? Path.GetDirectoryName(Path.GetFullPath(report.Solution))! : report.Convert?.Root ?? string.Empty;
        await ReportText.PrintAsync(Console.Out, root, ReportText.FileOf("join", options.Inventory, report.Solution), options.Details,
            writer => Joiner.WriteAsync(report, writer), writer => Joiner.WriteBriefAsync(report, writer));
        await WriteJsonAsync(options.Report, report);
        await Console.Out.FlushAsync(CancellationToken.None);
        if (report.Phases.Count > 0)
        {
            await Console.Error.WriteLineAsync(PhasesLine("join", report.Phases));
        }

        return report.ExitCode;
    }

    /// <summary><c>dotnet modules markers</c>: read from disk, nothing built.</summary>
    private static int MarkersCommand(string? path, bool json)
    {
        var input = InputResolver.Resolve(path ?? Directory.GetCurrentDirectory());
        var markers = Markers.Read(input.Root);
        if (json)
        {
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(markers, JsonFormat.Options));
        }
        else
        {
            foreach (var marker in markers)
            {
                Console.WriteLine(ShownPaths.Line(marker.OneLine, input.Root, Environment.CurrentDirectory));
            }

            Console.WriteLine(markers.Count == 0
                ? "No MODULE-JOIN marker. That the comments are gone does not say the host starts: run convert or join, whichever left them, again with its options; it is done at exit code 0."
                : $"{markers.Count} MODULE-JOIN marker(s): in each file, at each line, a comment says what to do; do it, and delete the comment. Then run convert or join, whichever left them, again: it is done at exit code 0.");
        }

        return 0;
    }

    private static async Task<int> CompareAsync(CompareOptions options, CancellationToken cancellationToken)
    {
        var before = await ReadAsync(options.Before);
        var after = await ReadAsync(options.After);
        var comparison = options.Host is null
            ? Comparison.Compare(before, after)
            : Comparison.CompareMerged(before, options.Services, after, options.Host);
        comparison.Write(Console.Out, options.Before, options.After);
        return comparison.Same ? 0 : 2;
    }

    private static async Task<int> EvaluateAsync(EvaluateOptions options, CancellationToken cancellationToken)
    {
        // Read first: a wrong path should not cost the analysis.
        var earlier = options.Compare is null ? null : await Evaluate.ReadAsync(options.Compare);
        var (log, verbose) = Logs(options);
        var analysis = await Analyzer.RunAsync(options, log, verbose, cancellationToken);
        var document = Evaluate.Report(analysis, options);
        document.Comparison = earlier is null ? null : Evaluate.Compare(earlier, document);
        var folder = ReportText.FolderOf(options.Inventory, options.Inventory.Path);
        if (await Reports.WriteAsync(options.Formats, options.Output, Evaluate.FileName, document, writer => EvaluateWriter.Write(writer, document, options.Detail), log, folder) && document.Summary is { } summary)
        {
            // The report went to files: its summary on the console, what to read first without opening them.
            SummaryWriter.Console(Console.Out, summary);
            SayWhere(options, folder, Evaluate.FileName);
        }

        return 0;
    }

    private static async Task<int> ModularizeAsync(Modularize.ModularizeOptions options, CancellationToken cancellationToken)
    {
        var (log, verbose) = Logs(options.Analysis);
        var analysis = await Analyzer.RunAsync(options.Analysis, log, verbose, cancellationToken);
        var document = await Modularize.Modularizer.RunAsync(analysis, options, log, cancellationToken);
        var folder = ReportText.FolderOf(options.Analysis.Inventory, options.Analysis.Inventory.Path);
        if (await Reports.WriteAsync(options.Analysis.Formats, options.Analysis.Output, Modularize.Modularizer.FileName, document, writer => Modularize.ModularizeWriter.Write(writer, document), log, folder) && document.Summary is { } summary)
        {
            SummaryWriter.Console(Console.Out, summary);
            SayWhere(options.Analysis, folder, Modularize.Modularizer.FileName);
        }

        return 0;
    }

    private static async Task<int> BaselineAsync(Check.CheckOptions options, CancellationToken cancellationToken)
    {
        var input = options.Analysis.Inventory.Path;
        var config = await Check.Checker.ReadConfigAsync(options.Config, input);
        var (log, verbose) = Logs(options.Analysis);
        var analysis = await Analyzer.RunAsync(options.Analysis, log, verbose, cancellationToken);
        var snapshot = Check.Snapshot.Of(analysis, options.Level ?? config.Level ?? Check.Snapshot.DefaultLevel(analysis), Propagation.Of(analysis.Graph, analysis.Reach)?.Cost);
        var baseline = snapshot.Baseline(Version, analysis.Commit, InventoryMode(options.Analysis));
        var file = options.Output ?? Path.Combine(Check.Checker.Folder(input), Check.Checker.BaselineFile);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        await File.WriteAllTextAsync(file, JsonSerializer.Serialize(baseline, JsonFormat.Options).Replace("\r\n", "\n", StringComparison.Ordinal) + "\n", cancellationToken);
        Console.WriteLine($"Baseline written to {file}: {baseline.Level}, {ReportText.Count(baseline.Modules.Count, "module")}, {ReportText.Count(baseline.Dependencies.Count, "dependency", "dependencies")}, {ReportText.Count(baseline.Cycles.Count, "cycle")}.");
        if (baseline.Level == Check.Snapshot.ModulesLevel && NotCompared(analysis) is { Count: > 0 } rest)
        {
            Console.WriteLine($"In no module, and not compared: {string.Join(", ", rest)}. --level projects compares every project.");
        }

        if (Check.Checker.LittleToFail(baseline, config, Check.Snapshot.FoldersOf(analysis) is not null) is { } hint)
        {
            Console.WriteLine(hint);
        }

        return 0;
    }

    /// <summary>The projects with code that are part of no module and shared by none: hosts, services with no module yet, clients.</summary>
    private static List<string> NotCompared(Analysis analysis)
    {
        var withCode = analysis.Forest.LeafOf.Keys.Select(node => analysis.Graph[node].Project).ToHashSet(StringComparer.Ordinal);
        return [.. analysis.Composition!.Projects.Values.Where(p => p.Role is ProjectRole.Host or ProjectRole.Outside && withCode.Contains(p.Name)).Select(p => p.Name)];
    }

    private static async Task<int> CheckAsync(Check.CheckOptions options, CancellationToken cancellationToken)
    {
        // Read first: a wrong configuration or a missing baseline should not cost the analysis.
        var input = options.Analysis.Inventory.Path;
        var config = await Check.Checker.ReadConfigAsync(options.Config, input);
        var baseline = await Check.Checker.ReadBaselineAsync(options.Baseline, input);
        var mode = InventoryMode(options.Analysis);
        if (baseline.Inventory != mode)
        {
            throw new Check.CheckInputException($"The baseline was made with the inventory '{baseline.Inventory}' and this run's is '{mode}': abstract calls resolve otherwise, and the dependencies would differ for it. Run check as the baseline was made ({(baseline.Inventory == "none" ? "without --probe and --inventory" : baseline.Inventory == "file" ? "--inventory <file>" : "--probe")}), or make the baseline again.");
        }

        var (log, verbose) = Logs(options.Analysis);
        var analysis = await Analyzer.RunAsync(options.Analysis, log, verbose, cancellationToken);
        var snapshot = Check.Snapshot.Of(analysis, baseline.Level, Propagation.Of(analysis.Graph, analysis.Reach)?.Cost);
        var report = Check.Checker.Compare(snapshot, baseline, Check.Checker.WithSeparations(config, analysis.Boundaries, snapshot.Level), Version, analysis.Commit);
        report.Notes.AddRange(analysis.Notes.Where(n => n.StartsWith(ReportSummary.StaleInventory, StringComparison.Ordinal)));
        await WriteCheckAsync(options, report);
        return report.Passed ? 0 : 1;
    }

    private static string InventoryMode(EvaluateOptions options) => options.NoInventory ? "none" : options.InventoryFile is not null ? "file" : "probe";

    private static async Task WriteCheckAsync(Check.CheckOptions options, Check.CheckReport report)
    {
        string Text(string format)
        {
            if (format == "json")
            {
                return JsonSerializer.Serialize(report, JsonFormat.Options) + "\n";
            }

            if (format == "sarif")
            {
                return Check.CheckWriters.Sarif(report);
            }

            using var writer = new StringWriter();
            Check.CheckWriters.Markdown(writer, report);
            return writer.ToString();
        }

        if (options.Output is null)
        {
            Console.Write(Text(options.Formats.FirstOrDefault() ?? "md"));
            return;
        }

        var extension = Path.GetExtension(options.Output).TrimStart('.');
        if (extension is "md" or "json" or "sarif")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(options.Output))!);
            await File.WriteAllTextAsync(options.Output, Text(options.Formats.FirstOrDefault() ?? extension));
        }
        else
        {
            Directory.CreateDirectory(options.Output);
            foreach (var format in options.Formats.Count > 0 ? options.Formats.Distinct(StringComparer.Ordinal) : ["md", "json", "sarif"])
            {
                await File.WriteAllTextAsync(Path.Combine(options.Output, $"check.{format}"), Text(format));
            }
        }

        // The report went to files: the verdict and the findings on the console.
        Check.CheckWriters.Summary(Console.Out, report);
    }

    private static (Action<string> Log, Action<string> Verbose) Logs(EvaluateOptions options) =>
        (options.Inventory.Quiet ? _ => { } : message => Console.Error.WriteLine(message),
         options.Verbose ? message => Console.Error.WriteLine(message) : _ => { });

    private static async Task<int> TopologyAsync(TopologyOptions options, CancellationToken cancellationToken)
    {
        if (options.Modules is { } modules)
        {
            var (log, verbose) = Logs(options.Analysis);
            var sets = ModuleSets.Of(await Analyzer.RunAsync(options.Analysis, log, verbose, cancellationToken), modules);
            ModuleSets.Write(Console.Out, sets);
            if (options.Output is not null)
            {
                sets.Inventory = options.Analysis.InventoryFile is { } file ? Path.GetFullPath(file) : null;
                var output = Path.GetFullPath(options.Output);
                Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                await File.WriteAllTextAsync(output, sets.Serialize(), cancellationToken);
            }

            return sets.Lacks ? 2 : 0;
        }

        var inventory = await ReadAsync(options.Inventory);
        if (options.Pairs)
        {
            var pairs = Topology.Pairs(inventory, options.Hosts).ToList();
            foreach (var pair in pairs)
            {
                Console.WriteLine(pair.Line);
            }

            if (options.Output is not null)
            {
                await TopologyDocument.WriteAsync(options.Output, TopologyDocument.OfPairs(options.Inventory, pairs));
            }

            return 0;
        }

        var report = Topology.Preview(inventory, options.Hosts);
        report.Write(Console.Out);
        if (options.Output is not null)
        {
            await TopologyDocument.WriteAsync(options.Output, TopologyDocument.Of(options.Inventory, report));
        }

        return report.FailsStartup ? 2 : 0;
    }

    /// <summary>An inventory document, or an input error that says what is wrong with the file.</summary>
    internal static async Task<InventoryDocument> ReadAsync(string path)
    {
        if (!File.Exists(path))
        {
            throw new InventoryInputException($"No inventory at {path}.");
        }

        try
        {
            await using var stream = File.OpenRead(path);
            return await JsonSerializer.DeserializeAsync<InventoryDocument>(stream, JsonFormat.Options) is { Tool.Length: > 0 } document
                ? document
                : throw new InventoryInputException($"{path} is not an inventory: take one with `{Invocation.Tool} inventory -o {System.IO.Path.GetFileName(path)}`.");
        }
        catch (JsonException exception)
        {
            throw new InventoryInputException($"{path} is not an inventory: {exception.Message}");
        }
    }

    /// <summary>A command line the tool does not take: its message, and where the usage is. Never an error of the run itself.</summary>
    internal sealed class UsageException(string message) : Exception(message);
}
