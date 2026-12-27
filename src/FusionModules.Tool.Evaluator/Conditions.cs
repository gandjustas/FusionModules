using System.Text.RegularExpressions;
using Microsoft.Build.Construction;
using Microsoft.Build.Evaluation;
using Microsoft.Build.Globbing;

namespace FusionModules.Tool.Evaluator;

/// <summary>
/// Whether what MSBuild made of a project here it makes of it everywhere: whether a condition holds is MSBuild's own answer, and this
/// says only what the answer rests on. A property nothing sets, or the environment does, another machine or command line may set.
/// </summary>
internal sealed partial class Conditions(Project project)
{
    private readonly Dictionary<string, bool> settled = new(StringComparer.OrdinalIgnoreCase);

    private readonly Lazy<List<ProjectElement>> elements = new(() => [.. project.GetLogicalProject()]);

    private readonly Lazy<Dictionary<ProjectRootElement, ProjectImportElement>> importedBy = new(() =>
        project.Imports.Where(import => import.ImportingElement is not null).DistinctBy(import => import.ImportedProject).ToDictionary(import => import.ImportedProject, import => import.ImportingElement));

    private Dictionary<ProjectElement, int>? positions;

    /// <summary>The names whose settings are being looked at: one that rests on itself is settled by the others.</summary>
    private readonly HashSet<string> asked = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether an item that is not in the build is out of it for a condition, and not for an Exclude or a Remove.</summary>
    public bool IsFalse(ProjectItemElement item) => ConditionsOf(item).Any();

    /// <summary>Whether an item is in every build where it is in this one: neither its conditions nor a Remove after it rest on what may differ.</summary>
    public bool IsSettled(ProjectItem item, string? path) =>
        AreSettled(ConditionsOf(item.Xml)) && AreSettled([item.Xml.Include, item.Xml.Exclude]) && !Removes(item.ItemType).Any(remove => IsAfter(remove, item.Xml) && MayRemove(remove, item, path));

    private readonly Dictionary<string, List<ProjectItemElement>> removes = new(StringComparer.OrdinalIgnoreCase);

    private List<ProjectItemElement> Removes(string type) =>
        removes.TryGetValue(type, out var known) ? known : removes[type] = [.. elements.Value.OfType<ProjectItemElement>()
            .Where(element => element.Remove.Length > 0 && element.ItemType.Equals(type, StringComparison.OrdinalIgnoreCase) && !element.AllParents.Any(parent => parent is ProjectTargetElement))
            .Where(element => !AreSettled(ConditionsOf(element).Append(element.Remove)))];

    private bool IsAfter(ProjectElement element, ProjectElement other)
    {
        if (positions is null)
        {
            positions = [];
            foreach (var each in elements.Value)
            {
                positions.TryAdd(each, positions.Count);
            }
        }

        return positions.GetValueOrDefault(element) > positions.GetValueOrDefault(other);
    }

    /// <summary>Whether a Remove whose condition or names may differ names the item: what cannot be told, may.</summary>
    private bool MayRemove(ProjectItemElement remove, ProjectItem item, string? path) =>
        !AreSettled([remove.Remove]) || project.ExpandString(remove.Remove).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(name => name.Contains("@(", StringComparison.Ordinal) || (path is null ? name.Equals(item.EvaluatedInclude, StringComparison.OrdinalIgnoreCase) : MSBuildGlob.Parse(project.DirectoryPath, name).IsMatch(path)));

    /// <summary>The conditions on an element, on what holds it, and on the imports that brought its file.</summary>
    private IEnumerable<string> ConditionsOf(ProjectElement element)
    {
        for (var next = element; next is not null; next = importedBy.Value.GetValueOrDefault(next.ContainingProject))
        {
            foreach (var each in next.AllParents.Prepend(next))
            {
                // A project itself has none.
                if (each.Condition is { Length: > 0 } condition)
                {
                    yield return condition;
                }

                // Of a Choose, a branch is taken where those before it are not.
                if (each is ProjectOtherwiseElement or ProjectWhenElement)
                {
                    foreach (var before in each.Parent.Children.TakeWhile(child => child != each).OfType<ProjectWhenElement>())
                    {
                        yield return before.Condition;
                    }
                }
            }
        }
    }

    private bool AreSettled(IEnumerable<string> expressions) => expressions.SelectMany(expression => Reads().Matches(expression).Select(read => read.Groups["name"].Value)).Distinct(StringComparer.OrdinalIgnoreCase).ToList().TrueForAll(IsSettled);

    private bool IsSettled(string name)
    {
        // The builds are read in each configuration and for each framework.
        if (settled.TryGetValue(name, out var known))
        {
            return known;
        }

        if (!asked.Add(name))
        {
            return true;
        }

        try
        {
            return settled[name] = project.GetProperty(name) is { } property &&
                (property.IsGlobalProperty || property.IsReservedProperty || (!property.IsEnvironmentProperty &&
                    elements.Value.OfType<ProjectPropertyElement>().Where(element => element.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && !element.AllParents.Any(parent => parent is ProjectTargetElement))
                        .All(element => AreSettled(ConditionsOf(element).Append(element.Value)))));
        }
        finally
        {
            asked.Remove(name);
        }
    }

    [GeneratedRegex(@"\$\(\s*(?<name>[A-Za-z_][\w-]*)")]
    private static partial Regex Reads();
}
