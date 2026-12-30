using System.Collections;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FusionModules.Tool;

/// <summary>
/// What MSBuild answered about a project — its evaluation, its compiler's arguments —, kept in the work directory between
/// the commands that only read a solution: evaluate, then modularize, baseline create, check.
/// </summary>
/// <remarks>
/// The key has all that an answer can depend on, or more: the tool, the SDK, the command line, the environment variables the
/// build reads, the repository's list of files (an item's glob), the content of the build's own files up to the disk's root,
/// the size and time of every other file but the C# and Razor sources, whose text MSBuild does not read, and what the restore
/// generated for the project. An answer that names a file which is gone — obj cleaned —, or one the build generated and another
/// build has written since, is asked again.
/// </remarks>
internal sealed partial class MsBuildAnswers
{
    /// <param name="Answer">MSBuild's JSON.</param>
    /// <param name="Files">The files it names, each with the hash of its content where the build generated it, or empty: the file has to be there.</param>
    private sealed record Kept(string Answer, Dictionary<string, string> Files);

    private readonly string directory;

    private readonly string work;

    private readonly string top;

    /// <summary>What every answer depends on, hashed.</summary>
    private string inputs = "";

    private int taken;

    private MsBuildAnswers(string directory, string root)
    {
        work = directory;
        this.directory = Path.Combine(directory, "msbuild-cache");
        top = Path.GetFullPath(Markers.Base(root));
    }

    /// <summary>How many questions this run did not ask MSBuild.</summary>
    public int Taken => taken;

    /// <summary>What MSBuild and NuGet look for in the folders above a project.</summary>
    private static readonly string[] AboveTheRepository =
        ["Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props", "Directory.Build.rsp", "global.json", "nuget.config", "NuGet.Config", ".editorconfig"];

    /// <summary>The answers kept in a work directory for a solution as it is now; null with --no-cache.</summary>
    public static async Task<MsBuildAnswers?> ForAsync(string workDirectory, string root, bool noCache, CancellationToken cancellationToken)
    {
        if (noCache)
        {
            return null;
        }

        var answers = new MsBuildAnswers(workDirectory, root);
        answers.Prune();
        answers.inputs = await answers.InputsAsync(root, cancellationToken);
        return answers;
    }

    /// <summary>
    /// MSBuild's answers to one question about each of some projects, kept or asked now. <paramref name="restored"/>: the files the
    /// restore wrote for a project, which its answer depends on besides the sources'.
    /// </summary>
    public async Task<IReadOnlyList<ProcessResult>> AskAsync(
        IReadOnlyList<ProjectQuestion> questions, Func<string, IEnumerable<string>> restored, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var answers = new ProcessResult?[questions.Count];
        var paths = new string?[questions.Count];
        await Parallel.ForAsync(0, questions.Count, cancellationToken, async (i, token) =>
        {
            // Of a project elsewhere its own files are not among those the key has.
            if (Path.GetFullPath(questions[i].Project).StartsWith(top + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                paths[i] = await PathOfAsync(questions[i].Arguments, restored(questions[i].Project), token);
                answers[i] = Take(paths[i]!);
            }
        });

        var left = Enumerable.Range(0, questions.Count).Where(i => answers[i] is null).ToList();
        foreach (var (i, result) in left.Zip(await MsBuildQuestions.AskAsync([.. left.Select(i => questions[i])], work, timeout, cancellationToken)))
        {
            answers[i] = result;
            if (paths[i] is { } path && result.Succeeded && MsBuild.JsonOf(result.StandardOutput) is { } json)
            {
                Write(path, new Kept(json, FilesOf(json, Path.GetDirectoryName(questions[i].Project)!)));
            }
        }

        return answers!;
    }

    /// <summary>Where the answer to these arguments is kept.</summary>
    private async Task<string> PathOfAsync(IReadOnlyList<string> arguments, IEnumerable<string> restored, CancellationToken cancellationToken)
    {
        var text = new StringBuilder(inputs).Append('\n').AppendJoin('\n', arguments).Append('\n');
        foreach (var file in restored.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
        {
            text.Append(file).Append('=').Append(Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(file, cancellationToken)))).Append('\n');
        }

        return Path.Combine(directory, Hash(text.ToString())[..32].ToLowerInvariant() + ".json");
    }

    private ProcessResult? Take(string path)
    {
        if (Read(path) is not { } kept || !kept.Files.All(file => StateOf(file.Key) == file.Value))
        {
            return null;
        }

        Interlocked.Increment(ref taken);
        return new ProcessResult(0, kept.Answer, string.Empty, TimedOut: false, TimeSpan.Zero);
    }

    private static Kept? Read(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            var kept = JsonSerializer.Deserialize<Kept>(File.ReadAllText(path));
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
            return kept;
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void Write(string path, Kept kept)
    {
        try
        {
            Directory.CreateDirectory(directory);
            var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(kept));
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Not kept: asked again the next time.
        }
    }

    /// <summary>What no run took for a week goes.</summary>
    private void Prune()
    {
        try
        {
            foreach (var file in Directory.Exists(directory) ? Directory.EnumerateFiles(directory).Where(file => File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddDays(-7)).ToList() : [])
            {
                File.Delete(file);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Another run has it open.
        }
    }

    /// <summary>Null for a file that is not there; its content's hash for a text of the build's own, in obj; empty for the rest.</summary>
    private static string? StateOf(string file) =>
        !File.Exists(file) ? null
        : Generated().IsMatch(file) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)))
        : "";

    /// <summary>The files an answer names that are there: sources the build generated, references, analyzers. Without them the answer is none.</summary>
    private static Dictionary<string, string> FilesOf(string json, string folder)
    {
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("Items", out var items) || !items.TryGetProperty("CscCommandLineArgs", out var arguments))
        {
            return new(StringComparer.Ordinal);
        }

        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var argument in arguments.EnumerateArray().Select(item => item.GetProperty("Identity").GetString()).OfType<string>())
        {
            // "/reference:<path>", "/analyzer:<path>"; a source is the path alone — on Unix it begins with a slash as a switch does.
            var value = Switch().Match(argument) is { Success: true } named ? named.Groups["value"].Value : argument;
            var path = Path.GetFullPath(value.Trim('"'), folder);
            if (StateOf(path) is { } state)
            {
                files[path] = state;
            }
        }

        return files;
    }

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private async Task<string> InputsAsync(string root, CancellationToken cancellationToken)
    {
        var text = new StringBuilder(typeof(MsBuildAnswers).Assembly.ManifestModule.ModuleVersionId.ToString()).Append('\n');
        text.Append((await ProcessRunner.RunAsync("dotnet", ["--version"], root, TimeSpan.FromMinutes(1), cancellationToken: cancellationToken)).StandardOutput.Trim()).Append('\n');
        var read = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Content(string file)
        {
            var content = File.ReadAllText(file);
            read.UnionWith(Property().Matches(content).Select(match => match.Groups["name"].Value));
            text.Append(file).Append('=').Append(Hash(content)).Append('\n');
        }

        foreach (var file in SourceTree.Files(top, "*"))
        {
            if (IsBuild(file))
            {
                Content(file);
            }
            else if (Path.GetExtension(file).ToLowerInvariant() is ".cs" or ".razor" or ".cshtml")
            {
                text.Append(file).Append('\n');
            }
            else if (!IsReport(file))
            {
                var info = new FileInfo(file);
                text.Append(System.Globalization.CultureInfo.InvariantCulture, $"{file}|{info.Length}|{info.LastWriteTimeUtc.Ticks}\n");
            }
        }

        // MSBuild looks for these up to the disk's root, past the repository's.
        for (var above = Path.GetDirectoryName(top); above is not null; above = Path.GetDirectoryName(above))
        {
            foreach (var file in AboveTheRepository.Select(name => Path.Combine(above, name)).Where(File.Exists))
            {
                Content(file);
            }
        }

        foreach (var (name, value) in Environment.GetEnvironmentVariables().Cast<DictionaryEntry>().Select(entry => (Name: (string)entry.Key, Value: (string?)entry.Value))
                     .Where(variable => read.Contains(variable.Name) || BuildVariable().IsMatch(variable.Name)).OrderBy(variable => variable.Name, StringComparer.OrdinalIgnoreCase))
        {
            text.Append(name).Append('=').Append(value).Append('\n');
        }

        return Hash(text.ToString());
    }

    /// <summary>A file MSBuild or NuGet reads the text of.</summary>
    private static bool IsBuild(string file) =>
        Path.GetExtension(file).ToLowerInvariant() is ".csproj" or ".fsproj" or ".vbproj" or ".proj" or ".shproj" or ".projitems" or ".props" or ".targets" or ".tasks" or ".rsp" or ".sln" or ".slnx" or ".slnf" or ".config" ||
        Path.GetFileName(file).Equals("global.json", StringComparison.OrdinalIgnoreCase);

    /// <summary>What these commands write themselves, and texts for people: evaluate's own report in the repository is no change of it.</summary>
    private static bool IsReport(string file) =>
        Path.GetExtension(file).ToLowerInvariant() is ".md" or ".html" or ".sarif" or ".log" ||
        Path.GetFileName(Path.GetDirectoryName(file)) is ".fusionmodules" ||
        Path.GetFileName(file) is Evaluate.FileName + ".json" or Modularize.Modularizer.FileName + ".json" or "check.json" or "inventory.json";

    [GeneratedRegex(@"^[/-](?<name>[A-Za-z]+)(?<sign>[+-])?:(?<value>.+)$", RegexOptions.ExplicitCapture)]
    private static partial Regex Switch();

    [GeneratedRegex(@"[\\/]obj[\\/].*\.(cs|editorconfig|globalconfig|json|cache)$", RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture)]
    private static partial Regex Generated();

    [GeneratedRegex(@"\$\(\s*(?<name>[A-Za-z_][\w.-]*)", RegexOptions.ExplicitCapture)]
    private static partial Regex Property();

    [GeneratedRegex(@"^(NUGET|DOTNET|MSBUILD|CI$|TF_BUILD$|GITHUB_ACTIONS$|GITLAB_CI$|Configuration$|Platform$|TargetFramework|Version$|Artifacts)", RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture)]
    private static partial Regex BuildVariable();
}
