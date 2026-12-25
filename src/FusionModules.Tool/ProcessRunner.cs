using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using FusionModules.Tool.Probe;

namespace FusionModules.Tool;

internal sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError, bool TimedOut, TimeSpan Elapsed)
{
    public bool Succeeded => ExitCode == 0 && !TimedOut;

    public string Output => StandardOutput + StandardError;
}

internal static partial class ProcessRunner
{
    /// <summary>
    /// What `dotnet run` / `dotnet test` put in the environment of the process they start, and what
    /// then sends a child `dotnet build` to the wrong MSBuild. Never passed on.
    /// </summary>
    private static readonly string[] Scrubbed =
    [
        "MSBuildExtensionsPath", "MSBuildSDKsPath", "MSBUILD_EXE_PATH", "MSBuildLoadMicrosoftTargetsReadOnly",
        "DOTNET_HOST_FACTORY_RESOLVER_DEFAULT_TIMEOUT_IN_SECONDS", "DOTNET_LAUNCH_PROFILE",
    ];

    /// <summary>The DOTNET_ variables an application process inherits: where the runtime is, and how it runs — never what the application is configured with.</summary>
    private static readonly string[] HostVariablePrefixes =
    [
        "DOTNET_ROOT", "DOTNET_HOST_PATH", "DOTNET_CLI_", "DOTNET_NOLOGO", "DOTNET_SKIP_FIRST_TIME_EXPERIENCE",
        "DOTNET_MULTILEVEL_LOOKUP", "DOTNET_ROLL_FORWARD", "DOTNET_GC",
    ];

    /// <summary>Cloud SDKs read their credentials from these; a probed host must not get the developer's.</summary>
    private static readonly string[] CredentialPrefixes = ["AZURE_", "AWS_", "GOOGLE_", "GCLOUD_"];

    /// <summary>How long the output may take to close once the process has exited.</summary>
    private static readonly TimeSpan DrainTimeout = TimeSpan.FromSeconds(5);

    /// <summary>The variables the tool's process started with: see <see cref="RunAsync"/>. Set once, in Main.</summary>
    internal static HashSet<string>? Inherited { get; set; }

    /// <summary>Whether this run started dotnet with anything but exec — a build, a restore, MSBuild — that may have started a compiler server.</summary>
    private static volatile bool dotnetRan;

    /// <summary>The pipe of this run's compiler server: no other run's, the user's or an IDE's.</summary>
    internal static readonly string CompilationId = $"fusion-modules-{Environment.ProcessId}-{Guid.NewGuid():N}";

    /// <summary>
    /// A build of the tool's own, in processes of its own: no MSBuild node or Razor server lives on
    /// after it, and none started earlier — by the user, by another run, with another environment —
    /// is used by it. A Razor server left over from another environment once built the inventory's
    /// Razor hosts with RZ1021, which read as a host that changed. Its C# compiles share a compiler
    /// server of this run's own — its own pipe, which no other build knows — that the tool shuts down
    /// as it exits (<see cref="ShutdownCompilerAsync"/>). Nobody else's process is stopped; the tool
    /// simply does not talk to them. As environment variables, which MSBuild reads as properties, so
    /// every build the tool starts gets them.
    /// </summary>
    internal static readonly IReadOnlyList<(string Name, string Value)> OwnBuild =
    [
        ("MSBUILDDISABLENODEREUSE", "1"),
        ("DOTNET_CLI_USE_MSBUILD_SERVER", "0"),
        ("UseSharedCompilation", "true"),
        ("SharedCompilationId", CompilationId),
        ("UseRazorBuildServer", "false"),
    ];

    /// <summary>
    /// This run's compiler server, if a build started it, told to shut down — by its pipe, which only
    /// this run's builds used: the SDK's VBCSCompiler with -shutdown.
    /// </summary>
    internal static async Task ShutdownCompilerAsync()
    {
        // No build of this run, no server of this run: topology, compare, markers and --help start none.
        if (!dotnetRan)
        {
            return;
        }

        try
        {
            var sdk = Microsoft.Build.Locator.MSBuildLocator.QueryVisualStudioInstances().FirstOrDefault()?.MSBuildPath;
            if (sdk is null || Path.Combine(sdk, "Roslyn", "bincore", "VBCSCompiler.dll") is not { } server || !File.Exists(server))
            {
                return;
            }

            await RunAsync("dotnet", ["exec", server, "-shutdown", $"-pipename:{CompilationId}"], Path.GetTempPath(), TimeSpan.FromMinutes(1));
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            // Shutting down is a courtesy: a server nobody talks to exits by itself once idle.
        }
    }

    /// <summary>
    /// Runs a process to its end or its timeout, whichever comes first, killing its tree on timeout.
    /// <paramref name="application"/> marks a process that runs the application's own code (the
    /// probe, the AppHost's manifest publisher): it does not inherit the shell's application
    /// configuration (<see cref="IsApplicationSetting"/>), only what <paramref name="environment"/> gives it.
    /// </summary>
    public static async Task<ProcessResult> RunAsync(
        string fileName,
        IEnumerable<string> arguments,
        string workingDirectory,
        TimeSpan timeout,
        IReadOnlyDictionary<string, string>? environment = null,
        bool application = false,
        CancellationToken cancellationToken = default)
    {
        if (fileName == "dotnet" && arguments.FirstOrDefault() != "exec")
        {
            dotnetRan = true;
        }

        var start = new ProcessStartInfo(fileName)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        foreach (var name in Scrubbed)
        {
            start.Environment.Remove(name);
        }

        // What the tool's own process acquired after it started — MSBuildLocator's and the
        // workspace's variables — is not a child's: a dotnet format started with them loads the
        // project otherwise, and fixes nothing.
        if (Inherited is { } inherited)
        {
            foreach (var name in start.Environment.Keys.Where(name => !inherited.Contains(name)).ToList())
            {
                start.Environment.Remove(name);
            }
        }

        if (application)
        {
            foreach (var name in start.Environment.Keys.Where(IsApplicationSetting).ToList())
            {
                start.Environment.Remove(name);
            }
        }

        // English diagnostics, so that what the tool reports and matches on reads the same everywhere;
        // no first-run banner or workload update notice in an output that is parsed as JSON.
        start.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en";
        start.Environment["DOTNET_NOLOGO"] = "1";
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        start.Environment["DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE"] = "1";
        foreach (var (name, value) in OwnBuild)
        {
            start.Environment[name] = value;
        }

        if (environment is not null)
        {
            foreach (var (name, value) in environment)
            {
                start.Environment[name] = value;
            }
        }

        var stopwatch = Stopwatch.StartNew();
        using var process = new Process { StartInfo = start, EnableRaisingEvents = true };
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        var stdoutClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stderrClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        process.OutputDataReceived += (_, e) => Append(stdout, stdoutClosed, e.Data);
        process.ErrorDataReceived += (_, e) => Append(stderr, stderrClosed, e.Data);
        process.Exited += (_, _) => exited.TrySetResult();

        process.Start();
        process.StandardInput.Close();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        // The Exited event, not WaitForExitAsync: that also waits for the output to close, which a
        // grandchild holding it open (SpaProxy's npm) delays past the process's own end.
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(timeout);
        var timedOut = false;
        try
        {
            await exited.Task.WaitAsync(timeoutSource.Token);
        }
        catch (OperationCanceledException)
        {
            timedOut = true;
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // Exited in the meantime.
            }

            await Task.WhenAny(exited.Task, Task.Delay(TimeSpan.FromSeconds(10), CancellationToken.None));

            // Stopped by the user, not by its timeout: a process cut off is no answer to go on with.
            cancellationToken.ThrowIfCancellationRequested();
        }

        // What arrived by the time the output closes, or a few seconds after the process ended.
        await Task.WhenAny(Task.WhenAll(stdoutClosed.Task, stderrClosed.Task), Task.Delay(DrainTimeout, CancellationToken.None));
        string output, error;
        lock (stdout)
        {
            output = stdout.ToString();
        }

        lock (stderr)
        {
            error = stderr.ToString();
        }

        return new ProcessResult(timedOut || !process.HasExited ? -1 : process.ExitCode, output, error, timedOut, stopwatch.Elapsed);
    }

    private static void Append(StringBuilder buffer, TaskCompletionSource closed, string? line)
    {
        if (line is null)
        {
            closed.TrySetResult();
            return;
        }

        lock (buffer)
        {
            buffer.AppendLine(line);
        }
    }

    /// <summary>
    /// Whether an inherited environment variable configures the application rather than the
    /// runtime, so that a process running the application's code must not inherit it from the shell
    /// the tool runs in: a configuration key (any name with <c>__</c> or <c>:</c> —
    /// <c>ConnectionStrings__db</c>, a real connection string that would beat the fake one), every
    /// <c>ASPNETCORE_*</c> (<c>ASPNETCORE_URLS</c>, hosting startup assemblies), <c>DOTNET_*</c> but
    /// the runtime's own (<see cref="HostVariablePrefixes"/>; <c>DOTNET_STARTUP_HOOKS</c> loads code),
    /// <c>HOSTINGSTARTUPASSEMBLIES</c>, cloud SDK credentials (<c>AZURE_*</c>, <c>AWS_*</c>,
    /// <c>GOOGLE_*</c>) and anything named like a secret (<c>GITHUB_TOKEN</c>).
    /// </summary>
    internal static bool IsApplicationSetting(string name)
    {
        if (name.Contains("__", StringComparison.Ordinal) || name.Contains(':'))
        {
            return true;
        }

        if (name.StartsWith("DOTNET_", StringComparison.OrdinalIgnoreCase))
        {
            return !HostVariablePrefixes.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase));
        }

        return name.StartsWith("ASPNETCORE_", StringComparison.OrdinalIgnoreCase)
               || name.Equals("HOSTINGSTARTUPASSEMBLIES", StringComparison.OrdinalIgnoreCase)
               || name.Equals("HOSTINGSTARTUPEXCLUDEASSEMBLIES", StringComparison.OrdinalIgnoreCase)
               || CredentialPrefixes.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase))
               || Secrets.IsSecretName(name);
    }

    /// <summary>The last lines of a process's output, for an error message; of dotnet's refusal for want of an SDK, what it is about.</summary>
    public static string Tail(string text, int lines = 15)
    {
        if (MissingSdk(text) is { } missing)
        {
            return missing;
        }

        var all = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return string.Join("\n", all.Skip(Math.Max(0, all.Length - lines)));
    }

    /// <summary>
    /// Says once, and first, that the solution's global.json asks for an SDK this machine has not: every dotnet call in its directory
    /// fails for that reason, one for each project, and what is left of the solution then reads as something else ("the projects are all tests").
    /// </summary>
    public static async Task RequireSdkAsync(string input, CancellationToken cancellationToken)
    {
        var directory = Directory.Exists(input) ? input : Path.GetDirectoryName(Path.GetFullPath(input))!;
        if (!Directory.Exists(directory))
        {
            return;
        }

        var version = await RunAsync("dotnet", ["--version"], directory, TimeSpan.FromMinutes(1), cancellationToken: cancellationToken);
        if (!version.Succeeded && MissingSdk(version.Output) is { } missing)
        {
            // No build of this run, and MSBuildLocator would print dotnet's refusal once more.
            dotnetRan = false;
            throw new InventoryInputException(missing);
        }
    }

    /// <summary>The SDK a global.json asks for and this machine has not, and those it has: dotnet says it in a dozen lines, in the user's language. Null for any other output.</summary>
    internal static string? MissingSdk(string text)
    {
        if (!text.Contains("aka.ms/dotnet/sdk-not-found", StringComparison.Ordinal) || AskedSdk.Match(text) is not { Success: true } asked)
        {
            return null;
        }

        var installed = InstalledSdk.Matches(text).Select(match => match.Groups["version"].Value).Distinct(StringComparer.Ordinal).ToList();
        return $"{asked.Groups["file"].Value} asks for the .NET SDK {asked.Groups["version"].Value}, which is not installed here " +
            $"({(installed.Count == 0 ? "no SDK is" : "installed: " + string.Join(", ", installed))}). Install it, or let that file take another: its version, or its rollForward.";
    }

    [GeneratedRegex(@"\[(?<version>\d+\.\d+\.\d+[^\]\s]*)\][^\[]*\[(?<file>[^\]]*global\.json)\]")]
    private static partial Regex AskedSdk { get; }

    [GeneratedRegex(@"^\s*(?<version>\d+\.\d+\.\d+\S*) \[[^\]]+\]\s*$", RegexOptions.Multiline)]
    private static partial Regex InstalledSdk { get; }
}
