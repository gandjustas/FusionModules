using System.Xml.Linq;
using FusionModules.Tool.Evaluator;

namespace FusionModules.Tool;

/// <summary>
/// Central package management as MSBuild evaluates it for a project: whether it is on, wherever that is set, the Directory.Packages.props, and
/// the versions of it and of what it imports. One reader for modularize, its phase 1 and join.
/// </summary>
internal sealed record CentralPackages
{
    /// <summary>The Directory.Packages.props that governs the folder, or null.</summary>
    public string? File { get; init; }

    /// <summary>Whether it manages the versions: then a PackageReference has no Version (NU1008), and needs a PackageVersion (NU1010).</summary>
    public bool On { get; init; }

    /// <summary>The PackageVersion items: id → version, of the build's first, then of those on a condition that does not hold.</summary>
    public Dictionary<string, string> Versions { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The same as the files have them, a property not replaced: a version written beside one follows it.</summary>
    public Dictionary<string, string> WrittenVersions { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// What governs a project made in <paramref name="directory"/>. With a <paramref name="root"/>, a Directory.Packages.props above it is
    /// none: join keeps to its copy of the sources.
    /// </summary>
    public static CentralPackages For(string directory, string? root = null) =>
        Of(MsBuildProjects.ReadNew(directory)) is var packages && root is not null && packages.File is { } file && ProcessFacts.IsOutside(Path.GetRelativePath(root, file)) ? new CentralPackages() : packages;

    /// <summary>What governs a project that exists: its own ManagePackageVersionsCentrally counts too (pitstop has it in every project, and none above).</summary>
    public static CentralPackages ForProject(string project) => Of(MsBuildProjects.Read(project));

    /// <summary>
    /// A project's PackageReference as a project in another folder has it: with its version where no central one governs that folder, without it
    /// where one does. food-delivery's modules are under src's Directory.Packages.props and the host beside src is not (NU1015).
    /// </summary>
    public static XElement Move(XElement package, string project, string directory, string root)
    {
        var copy = ProjectFile.InNamespace(package, XNamespace.None);
        var id = (string?)package.Attribute("Include") ?? "";
        var there = For(directory, root);
        if (there.On && there.Versions.ContainsKey(id))
        {
            copy.Attribute("Version")?.Remove();
            copy.Elements("Version").Remove();
        }
        else if (!there.On && copy.Attribute("Version") is null && copy.Element("Version") is null)
        {
            var version = VersionOf(project, id);
            copy.Attribute("VersionOverride")?.Remove();
            copy.Elements("VersionOverride").Remove();
            if (version is not null)
            {
                copy.SetAttributeValue("Version", version);
            }
        }

        return copy;
    }

    /// <summary>The version a project asks of a package: its override, its own, or the central one.</summary>
    public static string? VersionOf(string project, string id)
    {
        var item = MsBuildProjects.Read(project).Builds.SelectMany(build => build.Items).FirstOrDefault(item => item.Active && item.Type == "PackageReference" && item.Include.Equals(id, StringComparison.OrdinalIgnoreCase));
        return item?.Metadata.GetValueOrDefault("VersionOverride") ?? item?.Metadata.GetValueOrDefault("Version") ?? ForProject(project).Versions.GetValueOrDefault(id);
    }

    private static CentralPackages Of(Evaluated project)
    {
        if (project.Builds.FirstOrDefault() is not { } build || build.Properties.GetValueOrDefault("DirectoryPackagesPropsPath") is not { Length: > 0 } props || !Files.Exists(props))
        {
            return new CentralPackages();
        }

        var versions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var written = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in project.Builds.SelectMany(each => each.Items).Where(item => item.Type == "PackageVersion").OrderBy(item => item.Active ? 0 : 1))
        {
            if (item.Metadata.GetValueOrDefault("Version") is { } version && versions.TryAdd(item.Include, version))
            {
                written[item.Include] = item.WrittenVersion ?? version;
            }
        }

        return new CentralPackages
        {
            File = Path.GetFullPath(props),
            On = string.Equals(build.Properties.GetValueOrDefault("ManagePackageVersionsCentrally")?.Trim(), "true", StringComparison.OrdinalIgnoreCase),
            Versions = versions,
            WrittenVersions = written,
        };
    }
}
