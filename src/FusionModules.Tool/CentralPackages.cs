namespace FusionModules.Tool;

/// <summary>
/// Central package management as MSBuild finds it for a folder: the nearest Directory.Packages.props at or above it, which manages the
/// versions when ManagePackageVersionsCentrally is true there in a Directory.Build.props on the way, or in the project itself. One reader for modularize, its
/// phase 1 and join: modularize looked only at the solution's folder and took any Directory.Packages.props for management on.
/// </summary>
internal sealed record CentralPackages
{
    /// <summary>The Directory.Packages.props that governs the folder, or null.</summary>
    public string? File { get; init; }

    /// <summary>Whether it manages the versions: then a PackageReference has no Version (NU1008), and needs a PackageVersion (NU1010).</summary>
    public bool On { get; init; }

    /// <summary>Its PackageVersion items: id → version.</summary>
    public Dictionary<string, string> Versions { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// What governs <paramref name="directory"/>: the first Directory.Packages.props up from it, no further than <paramref name="root"/>
    /// when one is given (join keeps to its copy of the sources), else up to the file system's root, as MSBuild looks.
    /// </summary>
    public static CentralPackages For(string directory, string? root = null) => For(directory, root, flagged: false);

    /// <summary>What governs a project that exists: its own ManagePackageVersionsCentrally counts too (pitstop has it in every project, and none above).</summary>
    public static CentralPackages ForProject(string project) =>
        For(Path.GetDirectoryName(Path.GetFullPath(project))!, root: null, flagged: Manages(ProjectXml.Parse(Files.ReadAllText(project))));

    private static CentralPackages For(string directory, string? root, bool flagged)
    {
        for (var current = Path.GetFullPath(directory); current is not null; current = Path.GetDirectoryName(current))
        {
            if (root is not null && ProcessFacts.IsOutside(Path.GetRelativePath(root, current)))
            {
                break;
            }

            var build = Path.Combine(current, "Directory.Build.props");
            flagged |= !flagged && Files.Exists(build) && Manages(ProjectXml.Parse(Files.ReadAllText(build)));
            var props = Path.Combine(current, "Directory.Packages.props");
            if (!Files.Exists(props))
            {
                continue;
            }

            var document = ProjectXml.Parse(Files.ReadAllText(props));
            var versions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in document is null ? [] : ProjectXml.Items(document, "PackageVersion"))
            {
                if (ProjectXml.Metadata(item, "Version").Select(ProjectXml.ValueOf).FirstOrDefault(version => version.Length > 0) is { } version)
                {
                    foreach (var id in ProjectXml.Names(item, "Include"))
                    {
                        versions.TryAdd(id, version);
                    }
                }
            }

            return new CentralPackages { File = props, On = flagged || Manages(document), Versions = versions };
        }

        return new CentralPackages();
    }

    private static bool Manages(System.Xml.Linq.XDocument? document) => document is not null && ProjectXml.IsTrue(document, "ManagePackageVersionsCentrally");
}
