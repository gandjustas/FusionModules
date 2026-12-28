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

    /// <summary>The files read with a text that is not the disk's: the text, and what it was read into, referenced here, or MSBuild may drop one and read the disk again.</summary>
    private readonly Dictionary<string, (string Text, ProjectRootElement Root)> held = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Those of them that are no project, and why. MSBuild has an empty one in its place: it would read the disk's.</summary>
    private readonly Dictionary<string, string> broken = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The solution's files read from the disk, as they were then: a restore writes its own again.</summary>
    private readonly ConcurrentDictionary<string, FileStamp> read = new(StringComparer.OrdinalIgnoreCase);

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
        foreach (var path in held.Keys.Where(path => now.GetValueOrDefault(path) is null).Concat(read.Where(file => !now.ContainsKey(file.Key) && FileStamp.Of(file.Key) != file.Value).Select(file => file.Key)).ToList())
        {
            Forget(path);
        }

        foreach (var (path, text) in now)
        {
            if (text is null || (held.TryGetValue(path, out var had) && had.Text == text))
            {
                continue;
            }

            broken.Remove(path);
            try
            {
                Hold(path, text);
            }
            catch (Exception exception) when (exception is InvalidProjectFileException or XmlException)
            {
                // What it was before is not what it is.
                Hold(path, "<Project />");
                held[path] = (text, held[path].Root);
                broken[path] = $"{path}: {exception.Message}";
            }
        }
    }

    private void Hold(string path, string text)
    {
        using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore });
        var root = held.TryGetValue(path, out var had) ? had.Root : ProjectRootElement.TryOpen(path, collection);
        if (root is null)
        {
            root = ProjectRootElement.Create(reader, collection);
            root.FullPath = path;
        }
        else
        {
            root.ReloadFrom(reader, throwIfUnsavedChanges: false);
        }

        held[path] = (text, root);
    }

    /// <summary>Out of MSBuild's own cache too: the disk's file, if there is one, is read when a project next needs it.</summary>
    private void Forget(string path)
    {
        held.Remove(path);
        broken.Remove(path);
        read.TryRemove(path, out _);
        if (ProjectRootElement.TryOpen(path, collection) is { } root)
        {
            collection.TryUnloadProject(root);
        }
    }

    private Evaluated Evaluate(Asked asked, Dictionary<string, string?> now, EvaluationContext context)
    {
        var result = new Evaluated();
        var imports = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var missing = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (now.TryGetValue(asked.Project, out var text) ? text is null : !File.Exists(asked.Project))
            {
                throw new FileNotFoundException("There is no such project.", asked.Project);
            }

            List<string> others = [];
            var first = Open(asked, asked.Configuration, null, context, imports);
            try
            {
                var configuration = asked.Configuration ?? first.GetPropertyValue("Configuration");
                AddBuilds(first, configuration);
                if (asked.EveryConfiguration)
                {
                    others.AddRange(Each(first.GetPropertyValue("Configurations")).Distinct(StringComparer.OrdinalIgnoreCase).Where(name => !name.Equals(configuration, StringComparison.OrdinalIgnoreCase)));
                }
            }
            finally
            {
                collection.UnloadProject(first);
            }

            foreach (var configuration in others)
            {
                var other = Open(asked, configuration, null, context, imports);
                try
                {
                    AddBuilds(other, configuration);
                }
                finally
                {
                    collection.UnloadProject(other);
                }
            }
        }
        catch (Exception exception)
        {
            // Whatever it is, it is this project's: the others are answered, and MSBuild goes on.
            result.Error = exception is InvalidProjectFileException or FileNotFoundException or InvalidDataException ? exception.Message : exception.ToString();
            result.Builds.Clear();

            // A file that is no project is among no one's imports: named here, it is read again once it changed.
            if (exception is InvalidProjectFileException { ProjectFile.Length: > 0 } invalid)
            {
                imports.Add(Path.GetFullPath(invalid.ProjectFile));
            }
        }

        foreach (var file in imports.Append(asked.Project).Where(file => !now.ContainsKey(file)))
        {
            read.TryAdd(file, FileStamp.Of(file));
        }

        result.Imports = [.. imports];
        result.Missing = [.. missing];
        return result;

        // A configuration has its own frameworks: a build for each, or the one.
        void AddBuilds(Project outer, string configuration)
        {
            missing.UnionWith(MissingImports(outer));
            var frameworks = outer.GetPropertyValue("TargetFramework").Length > 0 ? [] : Each(outer.GetPropertyValue("TargetFrameworks"));
            if (frameworks.Length == 0)
            {
                result.Builds.Add(Built(outer, configuration, null, asked, imports));
            }

            foreach (var framework in frameworks)
            {
                var inner = Open(asked, configuration, framework, context, imports);
                try
                {
                    result.Builds.Add(Built(inner, configuration, framework, asked, imports));
                }
                finally
                {
                    collection.UnloadProject(inner);
                }
            }
        }
    }

    /// <summary>What the solution's files would import and is not there, <c>Exists('LocalOverrides.props')</c> or not: another program may make it.</summary>
    private static IEnumerable<string> MissingImports(Project project)
    {
        foreach (var root in project.Imports.Select(import => import.ImportedProject).Where(root => root.FullPath.Length > 0 && !root.FullPath.StartsWith(Sdks, StringComparison.OrdinalIgnoreCase)).Append(project.Xml).Distinct())
        {
            foreach (var import in root.Imports.Where(import => import.Sdk.Length == 0))
            {
                string name;
                try
                {
                    name = project.ExpandString(import.Project.Replace("$(MSBuildThisFileDirectory)", root.DirectoryPath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
                }
                catch (InvalidProjectFileException)
                {
                    // Of an import whose condition does not hold, nobody asked before.
                    continue;
                }

                foreach (var file in Each(name).Where(file => file.IndexOfAny(['*', '?']) < 0).Select(file => Path.GetFullPath(file.Replace('\\', Path.DirectorySeparatorChar), root.DirectoryPath)))
                {
                    if (!file.StartsWith(Sdks, StringComparison.OrdinalIgnoreCase) && !File.Exists(file))
                    {
                        yield return file;
                    }
                }
            }
        }
    }

    private Project Open(Asked asked, string? configuration, string? framework, EvaluationContext context, SortedSet<string> imports)
    {
        var path = asked.Project;
        var responses = new List<string>();
        Dictionary<string, string> properties;
        try
        {
            properties = ResponseFile.Properties(path, asked.Folder, responses);
        }
        finally
        {
            imports.UnionWith(responses);
        }

        if (!string.IsNullOrEmpty(configuration))
        {
            properties["Configuration"] = configuration;
        }

        if (framework is not null)
        {
            properties["TargetFramework"] = framework;
        }

        if (broken.TryGetValue(path, out var why))
        {
            throw new InvalidDataException(why);
        }

        var project = Project.FromFile(path, new Microsoft.Build.Definition.ProjectOptions
        {
            ProjectCollection = collection,
            EvaluationContext = context,
            GlobalProperties = properties,
            // An SDK that is not here, a package's props that no restore has written yet: what the project itself says stands, by its conditions. A file that is there and no project is an error, as it is of a build.
            LoadSettings = ProjectLoadSettings.IgnoreMissingImports,
        });
        if (broken.Count > 0 && project.Imports.Select(import => import.ImportedProject.FullPath).FirstOrDefault(broken.ContainsKey) is { } import)
        {
            collection.UnloadProject(project);
            imports.Add(import);
            throw new InvalidDataException(broken[import]);
        }

        return project;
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
