using System.IO.Pipes;
using System.Text.Json;
using FusionModules.Tool.Evaluator;

namespace FusionModules.Tool;

/// <summary>The files MSBuild reads as a run holds them: each path with its text, null for one deleted.</summary>
internal sealed class HeldProjects
{
    public static readonly HeldProjects None = new([]);

    public HeldProjects(IEnumerable<KeyValuePair<string, string?>> files)
    {
        Files = new Dictionary<string, string?>(files, StringComparer.OrdinalIgnoreCase);
        Text = string.Join('\n', Files.OrderBy(file => file.Key, StringComparer.OrdinalIgnoreCase).Select(file => $"{file.Key}\0{file.Value ?? "\0"}"));
    }

    public Dictionary<string, string?> Files { get; }

    /// <summary>All of them as one text: what was read with one is not what is read with another.</summary>
    public string Text { get; }

    public static bool Is(string path) => Path.GetExtension(path).ToUpperInvariant() is ".CSPROJ" or ".FSPROJ" or ".VBPROJ" or ".PROPS" or ".TARGETS" or ".PROJ";
}

/// <summary>
/// Projects as MSBuild evaluates them, the files a run holds in memory in place of the disk's: which references, packages and versions a build
/// has is MSBuild's answer, conditions, imports and patterns included. The answers come from one MSBuild of the solution's SDK, which stays for
/// the run (FusionModules.Tool.Evaluator) and reads the SDK's files once: a hundred projects in seconds, where `dotnet msbuild` for each took minutes.
/// </summary>
internal static class MsBuildProjects
{
    private static readonly AsyncLocal<(string? Configuration, string? Folder)> Run = new();

    /// <summary>The configuration this run's flow builds; null for each project's default.</summary>
    private static string? Configuration => Run.Value.Configuration;

    /// <summary>
    /// What this run's flow builds: the configuration, and the solution's folder, whose global.json chooses the SDK as it does for a build of the
    /// solution. One further down, a library's of its own (food-delivery's src/BuildingBlocks, with an SDK that is not here), a build does not read.
    /// </summary>
    public static void For(string? configuration, string folder) => Run.Value = (configuration, Path.GetFullPath(folder));

    /// <summary>The folder a project's build is started in: the solution's, or the project's own where no run said which. Its global.json chooses the SDK, and its files are the ones a response file names.</summary>
    public static string BuildFolder(string project) => Run.Value.Folder ?? Path.GetDirectoryName(Path.GetFullPath(project))!;

    /// <summary>What is read of every project: what the steps decide by.</summary>
    private static readonly string[] Always = ["TargetFramework", "TargetFrameworks", "OutputType", "UsingMicrosoftNETSdkWeb", "UsingMicrosoftNETSdkWorker", "AssemblyName", "RequiresAspNetWebAssets", "ManagePackageVersionsCentrally", "DirectoryPackagesPropsPath"];

    private sealed record Key(string Project, string Folder, string? Configuration, bool Every, string Properties);

    /// <param name="Held">What the run held of MSBuild's files at the time, as text.</param>
    /// <param name="Files">The project and what it imports, as they were on the disk.</param>
    /// <param name="Looked">What MSBuild looked for, and whether it was there: what is in it no evaluation read, and a restore writes its own again.</param>
    /// <param name="Listed">The folders the pattern of an import was looked for in, and what was in each, by name.</param>
    /// <param name="Made">How many of MSBuild's files the tool had made or deleted on the disk by then.</param>
    private sealed record Kept(Evaluated Project, string Held, List<(string File, FileStamp Stamp)> Files, List<(string File, bool There)> Looked, List<(string Folder, string Names)> Listed, long Made);

    private static long made;

    /// <summary>A file was made or deleted on the disk: a project that did not import it may now, by its name or a pattern.</summary>
    public static void HasMade(string path)
    {
        if (HeldProjects.Is(path))
        {
            Interlocked.Increment(ref made);
        }
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Key, Kept> Known = [];

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Reader> Readers = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A project in the run's configuration, a build for each of its frameworks.</summary>
    public static Evaluated Read(string project) => Read([project])[0];

    /// <summary>One of the properties read of every project (<see cref="Always"/>), in the run's configuration; null for an empty one.</summary>
    public static string? PropertyOf(string project, string name) =>
        Read(project).Builds.Select(build => build.Properties.GetValueOrDefault(name)?.Trim()).FirstOrDefault(value => !string.IsNullOrEmpty(value));

    /// <summary>A project in every configuration it names, and for each of its frameworks.</summary>
    public static Evaluated ReadEvery(string project, params string[] properties) => Read([project], every: true, properties)[0];

    /// <summary>A project of the SDK's that has nothing of its own, as it would be in a folder: what the files above give one made there.</summary>
    public static Evaluated ReadNew(string directory) => Read([Path.Combine(Path.GetFullPath(directory), "made-to-read.csproj")], every: false, made: "<Project Sdk=\"Microsoft.NET.Sdk\" />")[0];

    /// <summary>Projects read together: at once, where one after another each would wait for the one before it.</summary>
    public static List<Evaluated> Read(IReadOnlyList<string> projects) => Read(projects, every: false);

    /// <summary>The same in every configuration: what a step asks of each project next is known then.</summary>
    public static void ReadEvery(IReadOnlyList<string> projects) => Read(projects, every: true);

    private static List<Evaluated> Read(IReadOnlyList<string> projects, bool every, string[]? properties = null, string? made = null)
    {
        var held = Files.Overlay?.MsBuilds() ?? HeldProjects.None;
        if (made is not null)
        {
            held = new HeldProjects(held.Files.Append(new(projects[0], made)));
        }

        var madeBefore = Interlocked.Read(ref MsBuildProjects.made);
        properties = [.. Always, .. properties ?? []];
        var paths = projects.Select(Path.GetFullPath).ToList();
        Key KeyOf(string path) => new(path.ToUpperInvariant(), BuildFolder(path), Configuration, every, string.Join(';', properties));
        var current = new Dictionary<string, Evaluated>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            if (Known.TryGetValue(KeyOf(path), out var kept) && IsCurrent(kept, held.Text, madeBefore))
            {
                current[path] = kept.Project;
            }
        }

        var missing = paths.Distinct(StringComparer.OrdinalIgnoreCase).Where(path => !current.ContainsKey(path)).ToList();
        foreach (var group in missing.GroupBy(FolderOf, StringComparer.OrdinalIgnoreCase))
        {
            var asked = group.ToList();
            var answer = Readers.GetOrAdd(group.Key, folder => new Reader(folder)).Ask(new Question
            {
                Held = held.Files,
                Projects = [.. asked.Select(path => new Asked { Project = path, Folder = BuildFolder(path), Configuration = Configuration, EveryConfiguration = every, Properties = [.. properties] })],
            });
            foreach (var (path, project) in asked.Zip(answer.Projects))
            {
                // Another run at the same project may keep its own answer meanwhile: this one's is returned.
                current[path] = project;
                if (project.Error is not null)
                {
                    // MSBuild names the file that imports a broken one, not always the one to mend: it is asked again.
                    Known.TryRemove(KeyOf(path), out _);
                    continue;
                }

                Known[KeyOf(path)] = new Kept(project, held.Text, [.. project.Imports.Append(path).Distinct(StringComparer.OrdinalIgnoreCase).Select(file => (file, FileStamp.Of(file)))],
                    [.. project.Looked.Select(file => (file, FileStamp.Of(file).Exists))], [.. project.Listed.Select(folder => (folder, NamesIn(folder)))], madeBefore);
            }
        }

        return paths.ConvertAll(path => current[path]);
    }

    /// <summary>What a folder has, as one text; nothing for one that is not there or may not be read. MSBuild asks for all of it, whatever the pattern.</summary>
    private static string NamesIn(string folder)
    {
        try
        {
            return string.Join('\n', Directory.EnumerateFileSystemEntries(folder).Order(StringComparer.Ordinal));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    private static bool IsCurrent(Kept kept, string held, long made) => kept.Held == held && kept.Made == made &&
        kept.Files.TrueForAll(file => FileStamp.Of(file.File) == file.Stamp) && kept.Looked.TrueForAll(file => FileStamp.Of(file.File).Exists == file.There) &&
        kept.Listed.TrueForAll(folder => NamesIn(folder.Folder) == folder.Names);

    /// <summary>The folder whose global.json chooses the SDK; the tool's own where none does. Not the solution's: a process holds its folder open.</summary>
    private static string FolderOf(string project)
    {
        for (var folder = BuildFolder(project); folder is not null; folder = Path.GetDirectoryName(folder))
        {
            if (File.Exists(Path.Combine(folder, "global.json")))
            {
                return folder;
            }
        }

        return AppContext.BaseDirectory;
    }

    /// <summary>One MSBuild that answers, started with the first question and ended with the tool, whose pipe closes.</summary>
    private sealed class Reader(string folder) : IDisposable
    {
        private static readonly TimeSpan Limit = TimeSpan.FromMinutes(10);

        private readonly Lock gate = new();

        private NamedPipeServerStream? pipe;

        private CancellationTokenSource? stop;

        private StreamReader? answers;

        private StreamWriter? questions;

        /// <summary>What the process printed, once it ended.</summary>
        private volatile string? ended;

        private readonly ManualResetEventSlim over = new();

        public Answer Ask(Question question)
        {
            lock (gate)
            {
                try
                {
                    return AskOnce(question);
                }
                catch (Exception exception) when (exception is IOException or ObjectDisposedException)
                {
                    // It ended: another once, for a process the system killed.
                    Dispose();
                    try
                    {
                        return AskOnce(question);
                    }
                    catch (Exception again) when (again is IOException or ObjectDisposedException)
                    {
                        over.Wait(TimeSpan.FromSeconds(10));
                        throw new InventoryInputException($"MSBuild ended before it evaluated the projects: {ended ?? again.Message}");
                    }
                }
            }
        }

        private Answer AskOnce(Question question)
        {
            if (answers is null)
            {
                Start();
            }

            // Past the limit the process is killed, and the pipe ends.
            using var late = new Timer(_ => stop?.Cancel(), null, Limit, Timeout.InfiniteTimeSpan);
            questions!.WriteLine(JsonSerializer.Serialize(question));
            return JsonSerializer.Deserialize<Answer>(answers!.ReadLine() ?? throw new IOException("MSBuild ended before it answered."))!;
        }

        private void Start()
        {
            // Short: elsewhere than on Windows it is a socket's path below the temporary folder, and macOS allows 104 characters.
            var name = $"fm-{Guid.NewGuid():N}"[..19];
            var server = pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            stop = new CancellationTokenSource();
            ended = null;
            over.Reset();
            _ = RunAsync(server, name, stop.Token);
            try
            {
                server.WaitForConnection();
            }
            catch (Exception exception) when (exception is IOException or ObjectDisposedException or OperationCanceledException or System.Net.Sockets.SocketException)
            {
                // Elsewhere than on Windows the pipe is a socket, and one closed while it waits says so by its own exception.
                Dispose();
                throw new InventoryInputException($"MSBuild did not start to evaluate the projects: {ended ?? exception.Message}");
            }

            answers = new StreamReader(server);
            questions = new StreamWriter(server) { AutoFlush = true };
        }

        private async Task RunAsync(NamedPipeServerStream server, string name, CancellationToken cancellationToken)
        {
            try
            {
                var project = Path.Combine(AppContext.BaseDirectory, "evaluation", "read.proj");
                var result = await ProcessRunner.RunAsync("dotnet", ["msbuild", project, "-nologo", "-v:q", "-noAutoResponse", "-nodeReuse:false", $"-p:Pipe={name}"], folder, TimeSpan.FromDays(1), new Dictionary<string, string>(StringComparer.Ordinal) { ["MSBUILDLOGIMPORTS"] = "1" }, cancellationToken: cancellationToken);
                ended = ProcessRunner.Tail(result.Output, 6);
            }
            catch (Exception exception) when (exception is OperationCanceledException or System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                ended = exception.Message;
            }

            over.Set();

            // What waits for it waits no more.
            await server.DisposeAsync();
        }

        public void Dispose()
        {
            stop?.Cancel();
            stop?.Dispose();
            stop = null;
            pipe?.Dispose();
            pipe = null;
            answers = null;
            questions = null;
        }
    }
}
