using System.Security;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using FusionModules.Tool.Evaluator;

namespace FusionModules.Tool;

/// <summary>What MSBuild is asked of a project: properties and items, after a target or as it is evaluated.</summary>
/// <param name="Global">The global properties, each <c>Name=Value</c>.</param>
/// <param name="Framework">The target framework to ask it for; null for the project's own.</param>
internal sealed record ProjectQuestion(
    string Project, IReadOnlyList<string> Global, string? Framework, string? Target, IReadOnlyList<string> Properties, IReadOnlyList<string> Items)
{
    /// <summary>The question as a command line of its own.</summary>
    public IReadOnlyList<string> Arguments =>
    [
        "msbuild", Project, "-nologo",
        .. Target is null ? (string[])[] : [$"-t:{Target}"],
        .. Global.Select(p => $"-p:{p}"),
        .. Framework is null ? (string[])[] : [$"-p:TargetFramework={Framework}"],
        .. Properties.Select(p => $"-getProperty:{p}"),
        .. Items.Select(i => $"-getItem:{i}"),
    ];
}

/// <summary>
/// One MSBuild for all the projects of a solution. A `dotnet msbuild` for each evaluates again every project it references: OrchardCore's 236
/// took twelve minutes so, and half a minute together. A project that gave no answer is asked by itself: what stops it is said as it was, and
/// it does not stop the others.
/// </summary>
internal static class MsBuildQuestions
{
    private const string AnswerTarget = "FusionModulesAnswer";

    /// <summary>The evaluator's task.</summary>
    private const string WriteAnswer = "WriteAnswer";

    /// <summary>The answers in the order of the questions, which ask the same of projects that are each named once.</summary>
    /// <param name="directory">Where the tool keeps what is its own.</param>
    public static async Task<IReadOnlyList<ProcessResult>> AskAsync(IReadOnlyList<ProjectQuestion> questions, string directory, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var answers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // The nearest global.json chooses the SDK, as it does for a project built by itself.
        foreach (var group in questions.GroupBy(question => SdkFolder(question.Project), StringComparer.OrdinalIgnoreCase).Where(group => group.Count() > 1))
        {
            var folder = Path.Combine(directory, "questions-" + Guid.NewGuid().ToString("N")[..12]);
            Directory.CreateDirectory(folder);
            try
            {
                await TogetherAsync([.. group], folder, group.Key, answers, cancellationToken);
            }
            finally
            {
                try
                {
                    Directory.Delete(folder, recursive: true);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // A node of MSBuild still ends.
                }
            }
        }

        using var gate = new SemaphoreSlim(Nodes);
        return await Task.WhenAll(questions.Select(async question =>
        {
            if (answers.TryGetValue(question.Project, out var answer))
            {
                return new ProcessResult(0, answer, string.Empty, TimedOut: false, TimeSpan.Zero);
            }

            await gate.WaitAsync(cancellationToken);
            try
            {
                return await MsBuild.RunAsync(question.Arguments, Path.GetDirectoryName(question.Project)!, timeout, cancellationToken);
            }
            finally
            {
                gate.Release();
            }
        }));
    }

    private static int Nodes => Math.Clamp(Environment.ProcessorCount / 2, 2, 8);

    private static string SdkFolder(string project)
    {
        for (var folder = Path.GetDirectoryName(project); folder is not null; folder = Path.GetDirectoryName(folder))
        {
            if (File.Exists(Path.Combine(folder, "global.json")))
            {
                return folder;
            }
        }

        return Path.GetPathRoot(project)!;
    }

    private static async Task TogetherAsync(IReadOnlyList<ProjectQuestion> questions, string folder, string start, Dictionary<string, string> answers, CancellationToken cancellationToken)
    {
        var first = questions[0];
        var targets = Path.Combine(folder, "answer.targets");
        await File.WriteAllTextAsync(targets, Targets(first, folder).ToString(), cancellationToken);
        var project = Path.Combine(folder, "questions.proj");
        await File.WriteAllTextAsync(project, new XElement("Project",
            new XElement("ItemGroup", questions.Select(question => (question.Project, Own: OwnProperties(question))).Where(asked => asked.Own is not null)
                .Select(asked => new XElement("Asked", new XAttribute("Include", Escaped(asked.Project)), new XAttribute("AdditionalProperties", asked.Own!)))),
            new XElement("Target", new XAttribute("Name", "Ask"),
                new XElement("MSBuild", new XAttribute("Projects", "@(Asked)"), new XAttribute("Targets", AnswerTarget),
                    new XAttribute("BuildInParallel", "true"), new XAttribute("ContinueOnError", "true")))).ToString(), cancellationToken);

        List<string> arguments =
        [
            "msbuild", project, "-nologo", "-v:q", "-t:Ask", "-noAutoResponse", "-nodeReuse:false", $"-m:{Math.Min(Nodes, questions.Count)}",
            .. first.Global.Select(p => $"-p:{p}"),
            // The imports that no SDK and hardly a repository uses; the second is for a project of several frameworks, asked for none of them.
            $"-p:CustomAfterDirectoryBuildTargets={targets}", $"-p:CustomAfterMicrosoftCommonCrossTargetingTargets={targets}",
        ];
        await ProcessRunner.RunAsync("dotnet", arguments, start, TimeSpan.FromMinutes(5 + questions.Count / 10), cancellationToken: cancellationToken);

        foreach (var properties in Directory.EnumerateFiles(folder, "*.properties.json"))
        {
            try
            {
                using var document = JsonDocument.Parse(await File.ReadAllBytesAsync(properties, cancellationToken));
                var values = document.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString() ?? "", StringComparer.Ordinal);
                var stem = properties[..^"properties.json".Length];
                var text = new StringBuilder("{\"Properties\":").Append(JsonSerializer.Serialize(first.Properties.ToDictionary(name => name, name => values[name], StringComparer.Ordinal))).Append(",\"Items\":{");
                foreach (var (type, index) in first.Items.Select((type, index) => (type, index)))
                {
                    text.Append(index > 0 ? "," : "").Append('"').Append(type).Append("\":").Append(await File.ReadAllTextAsync($"{stem}{type}.json", cancellationToken));
                }

                answers[Path.GetFullPath(values["MSBuildProjectFullPath"])] = text.Append("}}").ToString();
            }
            catch (Exception exception) when (exception is JsonException or IOException or KeyNotFoundException)
            {
                // Not a whole answer: the project is asked by itself.
            }
        }
    }

    /// <summary>
    /// The target each project answers with. The file is named by the project, not given as a property: a property would go on to the projects it
    /// references, and each would be evaluated again for every project that does.
    /// </summary>
    private static XElement Targets(ProjectQuestion question, string folder)
    {
        var file = Escaped(folder + Path.DirectorySeparatorChar) + ("$(MSBuildProjectName)-$([MSBuild]::StableStringHash('$(MSBuildProjectFullPath)'))");
        XElement Write(string name, params object[] more) =>
            new(WriteAnswer, new XAttribute("File", $"{file}.{name}.json"), more);
        return new XElement("Project",
            new XElement("UsingTask", new XAttribute("TaskName", "FusionModules.Tool.Evaluator." + WriteAnswer),
                new XAttribute("AssemblyFile", Path.Combine(AppContext.BaseDirectory, "evaluation", "FusionModules.Tool.Evaluator.dll"))),
            new XElement("Target", new XAttribute("Name", AnswerTarget), question.Target is null ? null : new XAttribute("DependsOnTargets", question.Target),
                new XElement("ItemGroup", question.Properties.Append("MSBuildProjectFullPath").Select(name =>
                    new XElement("_FusionModulesProperty", new XAttribute("Include", name), new XElement("Value", $"$({name})")))),
                question.Items.Select(type => Write(type, new XAttribute("Items", $"@({type})"))),
                Write("properties", new XAttribute("Items", "@(_FusionModulesProperty)"), new XAttribute("Properties", "true"))));
    }

    /// <summary>The global properties of one project: its framework, and those of the Directory.Build.rsp above it. Null when that cannot be read: MSBuild says so of the project by itself.</summary>
    private static string? OwnProperties(ProjectQuestion question)
    {
        try
        {
            var given = question.Global.Select(p => p.Split('=', 2)[0]).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var own = ResponseFile.Properties(question.Project, Path.GetDirectoryName(question.Project)!, [], File.Exists);
            if (question.Framework is not null)
            {
                own["TargetFramework"] = question.Framework;
            }

            return string.Join(';', own.Where(p => !given.Contains(p.Key)).Select(p => $"{p.Key}={Escaped(p.Value)}"));
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>A text MSBuild reads as it is: what has a meaning in a list or an expression, by its number.</summary>
    private static string Escaped(string text) =>
        string.Concat(text.Select(c => "%$@();'?*".Contains(c, StringComparison.Ordinal) ? $"%{(int)c:X2}" : c.ToString()));
}
