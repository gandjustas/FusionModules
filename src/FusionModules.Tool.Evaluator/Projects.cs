using System.Collections.Concurrent;
using System.Xml;
using Microsoft.Build.Construction;
using Microsoft.Build.Evaluation;
using Microsoft.Build.Evaluation.Context;
using Microsoft.Build.Exceptions;

namespace FusionModules.Tool.Evaluator;

/// <summary>Evaluates projects, the files the tool holds in place of the disk's. What was read stays read: an SDK's files are parsed once.</summary>
internal sealed class Projects : IDisposable
{
    private static readonly string[] ItemTypes = ["ProjectReference", "PackageReference", "GlobalPackageReference", "Reference", "PackageVersion"];

    private static readonly string[] Metadata = ["Version", "VersionOverride", "Aliases"];

    private readonly ProjectCollection collection = new();

    /// <summary>The files read with a text that is not the disk's; referenced here, or MSBuild may drop one and read the disk again.</summary>
    private readonly Dictionary<string, ProjectRootElement> held = new(StringComparer.OrdinalIgnoreCase);

    private readonly Dictionary<string, string> texts = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The solution's files read from the disk, as they were then: a restore writes its own again.</summary>
    private readonly ConcurrentDictionary<string, (DateTime Written, long Length)> read = new(StringComparer.OrdinalIgnoreCase);

    private static readonly string Sdks = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(typeof(ProjectCollection).Assembly.Location)))! + Path.DirectorySeparatorChar;

    public Answer Read(Question question)
    {
        Take(question.Held);
        var context = EvaluationContext.Create(EvaluationContext.SharingPolicy.Shared, new HeldFiles(question.Held));
        var answers = new Evaluated[question.Projects.Count];
        Parallel.For(0, answers.Length, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 8) }, index => answers[index] = Evaluate(question.Projects[index], question.Held, context));
        return new Answer { Projects = [.. answers] };
    }

    public void Dispose() => collection.Dispose();

    /// <summary>The files as the question has them, and the disk's that changed since they were read.</summary>
    private void Take(Dictionary<string, string?> now)
    {
        foreach (var (path, root) in held.ToList())
        {
            if (!now.TryGetValue(path, out var text) || text is null)
            {
                // Out of MSBuild's own cache too: the disk's file is read when a project next imports it.
                held.Remove(path);
                texts.Remove(path);
                read.TryRemove(path, out _);
                collection.TryUnloadProject(root);
            }
        }

        foreach (var (path, was) in read)
        {
            if (!now.ContainsKey(path) && Stamp(path) is { } stamp && stamp != was)
            {
                read[path] = stamp;
                if (ProjectRootElement.TryOpen(path, collection) is { } root)
                {
                    Reload(root, path);
                }
            }
        }

        foreach (var (path, text) in now)
        {
            if (text is null || (texts.TryGetValue(path, out var had) && had == text))
            {
                continue;
            }

            try
            {
                using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore });
                if ((held.TryGetValue(path, out var root) ? root : ProjectRootElement.TryOpen(path, collection)) is { } known)
                {
                    known.ReloadFrom(reader, throwIfUnsavedChanges: false);
                    held[path] = known;
                }
                else
                {
                    var made = ProjectRootElement.Create(reader, collection);
                    made.FullPath = path;
                    held[path] = made;
                }

                texts[path] = text;
            }
            catch (Exception exception) when (exception is InvalidProjectFileException or XmlException)
            {
                // No project: what imports it says so.
                texts.Remove(path);
            }
        }
    }

    private static void Reload(ProjectRootElement root, string path)
    {
        try
        {
            root.ReloadFrom(path, throwIfUnsavedChanges: false);
        }
        catch (Exception exception) when (exception is InvalidProjectFileException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // As it was: the build says what is wrong with it.
        }
    }

    private static (DateTime, long)? Stamp(string path) => new FileInfo(path) is { Exists: true } file ? (file.LastWriteTimeUtc, file.Length) : null;

    private Evaluated Evaluate(Asked asked, Dictionary<string, string?> now, EvaluationContext context)
    {
        var result = new Evaluated();
        var imports = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (now.TryGetValue(asked.Project, out var text) ? text is null : !File.Exists(asked.Project))
            {
                throw new FileNotFoundException("There is no such project.", asked.Project);
            }

            var builds = new List<(string? Configuration, string? Framework)>();
            var outer = Open(asked.Project, asked.Configuration, null, context);
            try
            {
                var configuration = asked.Configuration ?? outer.GetPropertyValue("Configuration");
                List<string> configurations = asked.EveryConfiguration
                    ? [.. Each(outer.GetPropertyValue("Configurations")).Prepend(configuration).Distinct(StringComparer.OrdinalIgnoreCase)]
                    : [configuration];
                var frameworks = outer.GetPropertyValue("TargetFramework").Length > 0 ? [] : Each(outer.GetPropertyValue("TargetFrameworks"));
                if (frameworks.Length == 0)
                {
                    result.Builds.Add(Built(outer, configuration, null, asked, imports));
                    configurations.RemoveAt(0);
                    frameworks = [""];
                }

                builds.AddRange(configurations.SelectMany(name => frameworks.Select(framework => ((string?)name, framework.Length == 0 ? null : framework))));
            }
            finally
            {
                collection.UnloadProject(outer);
            }

            foreach (var (configuration, framework) in builds)
            {
                var inner = Open(asked.Project, configuration, framework, context);
                try
                {
                    result.Builds.Add(Built(inner, configuration!, framework, asked, imports));
                }
                finally
                {
                    collection.UnloadProject(inner);
                }
            }
        }
        catch (Exception exception)
        {
            // Whatever it is, it is this project's: the others are answered, and MSBuild goes on.
            result.Error = exception is InvalidProjectFileException or FileNotFoundException ? exception.Message : exception.ToString();
            result.Builds.Clear();
        }

        foreach (var file in imports.Append(asked.Project).Where(file => !now.ContainsKey(file)))
        {
            if (Stamp(file) is { } stamp)
            {
                read.TryAdd(file, stamp);
            }
        }

        result.Imports = [.. imports];
        return result;
    }

    private Project Open(string path, string? configuration, string? framework, EvaluationContext context)
    {
        var properties = FromResponseFile(path);
        if (!string.IsNullOrEmpty(configuration))
        {
            properties["Configuration"] = configuration;
        }

        if (framework is not null)
        {
            properties["TargetFramework"] = framework;
        }

        return Project.FromFile(path, new Microsoft.Build.Definition.ProjectOptions
        {
            ProjectCollection = collection,
            EvaluationContext = context,
            GlobalProperties = properties,
            // An SDK that is not here, a package's props that no restore has written yet: what the project itself says stands, by its conditions.
            LoadSettings = ProjectLoadSettings.IgnoreMissingImports | ProjectLoadSettings.IgnoreEmptyImports | ProjectLoadSettings.IgnoreInvalidImports,
        });
    }

    /// <summary>The properties the nearest Directory.Build.rsp gives every `dotnet build` below it.</summary>
    private static Dictionary<string, string> FromResponseFile(string project)
    {
        var properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var folder = Path.GetDirectoryName(project); folder is not null; folder = Path.GetDirectoryName(folder))
        {
            var file = Path.Combine(folder, "Directory.Build.rsp");
            if (!File.Exists(file))
            {
                continue;
            }

            foreach (var word in File.ReadLines(file).Select(line => line.Trim()).Where(line => !line.StartsWith('#')).SelectMany(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries)))
            {
                var name = word.TrimStart('-', '/');
                var colon = name.IndexOf(':', StringComparison.Ordinal);
                if (name.Length < word.Length && colon > 0 && name[..colon].ToUpperInvariant() is "P" or "PROPERTY")
                {
                    foreach (var pair in name[(colon + 1)..].Trim('"').Split(';').Select(pair => pair.Split('=', 2)).Where(pair => pair.Length == 2))
                    {
                        properties[pair[0]] = pair[1];
                    }
                }
            }

            break;
        }

        return properties;
    }

    private static string[] Each(string list) => list.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static EvaluatedBuild Built(Project project, string configuration, string? framework, Asked asked, SortedSet<string> imports)
    {
        foreach (var file in project.Imports.Select(import => import.ImportedProject.FullPath).Where(file => file.Length > 0 && !file.StartsWith(Sdks, StringComparison.OrdinalIgnoreCase)))
        {
            imports.Add(file);
        }

        var conditions = new Conditions(project);
        var build = new EvaluatedBuild
        {
            Configuration = configuration,
            Framework = framework,
            Properties = asked.Properties.Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(name => name, project.GetPropertyValue, StringComparer.OrdinalIgnoreCase),
        };
        foreach (var type in ItemTypes)
        {
            var active = project.GetItems(type);
            build.Items.AddRange(active.Select(item => Item(item, active: true, conditions)));
            var there = active.Select(item => (item.Xml, item.EvaluatedInclude)).ToHashSet();
            build.Items.AddRange(project.GetItemsIgnoringCondition(type).Where(item => conditions.IsFalse(item.Xml) && !there.Contains((item.Xml, item.EvaluatedInclude))).Select(item => Item(item, active: false, conditions)));
        }

        return build;
    }

    private static EvaluatedItem Item(ProjectItem item, bool active, Conditions conditions)
    {
        var path = item.ItemType == "ProjectReference" ? Path.GetFullPath(item.EvaluatedInclude.Replace('\\', Path.DirectorySeparatorChar), item.Project.DirectoryPath) : null;
        return new EvaluatedItem
        {
            Type = item.ItemType,
            Include = item.EvaluatedInclude,
            Written = item.Xml.Include,
            WrittenVersion = item.Xml.Metadata.FirstOrDefault(metadata => metadata.Name.Equals("Version", StringComparison.OrdinalIgnoreCase))?.Value.Trim(),
            Path = path,
            File = item.Xml.ContainingProject.FullPath,
            Active = active,
            Settled = conditions.IsSettled(item, path),
            Metadata = Metadata.Select(name => (Name: name, Value: item.GetMetadataValue(name))).Where(pair => pair.Value.Length > 0).ToDictionary(pair => pair.Name, pair => pair.Value, StringComparer.OrdinalIgnoreCase),
        };
    }
}
