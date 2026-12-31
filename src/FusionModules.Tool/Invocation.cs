namespace FusionModules.Tool;

/// <summary>
/// How this run was started, so that a command the tool advises is one the reader can run: under dnx nothing is installed, and
/// `dotnet modules` is no command there.
/// </summary>
internal static class Invocation
{
    private const string Installed = "dotnet modules";

    private const string NotInstalled = "dnx FusionModules.Tool";

    /// <summary>What stands before the name of a command: <c>dotnet modules</c>, or <c>dnx FusionModules.Tool</c>.</summary>
    public static string Tool { get; } = Of(AppContext.BaseDirectory, Environment.CurrentDirectory);

    /// <summary>A command on a path, the path in quotes where it has a space.</summary>
    public static string Command(string name, string path) => $"{Tool} {name} {(path.Contains(' ', StringComparison.Ordinal) ? $"\"{path}\"" : path)}";

    /// <summary>
    /// An installed tool runs from a .store folder. One of a manifest and one of dnx both run from the package cache, and the
    /// manifest tells them apart: with it `dotnet modules` is taken.
    /// </summary>
    internal static string Of(string toolDirectory, string currentDirectory)
    {
        var folders = toolDirectory.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        var package = Array.FindIndex(folders, folder => folder.Equals("fusionmodules.tool", StringComparison.OrdinalIgnoreCase));
        return package >= 0 && folders.ElementAtOrDefault(package + 2) == "tools" && !folders.Contains(".store") && !InAManifest(currentDirectory)
            ? NotInstalled
            : Installed;
    }

    private static bool InAManifest(string directory)
    {
        for (var folder = new DirectoryInfo(directory); folder is not null; folder = folder.Parent)
        {
            foreach (var file in new[] { Path.Combine(folder.FullName, ".config", "dotnet-tools.json"), Path.Combine(folder.FullName, "dotnet-tools.json") })
            {
                try
                {
                    if (File.Exists(file) && File.ReadAllText(file).Contains("\"fusionmodules.tool\"", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // A manifest that cannot be read is none for dotnet either.
                }
            }
        }

        return false;
    }
}
