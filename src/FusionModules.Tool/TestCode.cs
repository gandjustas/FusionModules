using System.Text.RegularExpressions;

namespace FusionModules.Tool;

/// <summary>
/// The solution's test code, which no service runs: what is below a folder or a project named as tests' (tests, Shop.Tests,
/// OrderingTests, fair.Testing), or in a project marked IsTestProject or that references a test framework or Testcontainers.
/// </summary>
internal sealed partial class TestCode(string root)
{
    private readonly Dictionary<string, bool> directories = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether a file of the solution is test code.</summary>
    public bool Holds(string file)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(file, root))!;
        return directories.TryGetValue(directory, out var known) ? known : directories[directory] =
            Path.GetRelativePath(root, directory).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(IsName) ||
            (ProcessFacts.NearestProject(file, root) is { } project && IsProject(project));
    }

    /// <summary>Whether a project file is a test project's, by its name or its text.</summary>
    public static bool IsProject(string project) => IsName(Path.GetFileNameWithoutExtension(project)) || TestReference().IsMatch(Files.ReadAllText(project));

    /// <summary>Whether a folder or a project is named as tests': a word of the name, not its last letters (Contests).</summary>
    public static bool IsName(string name) => TestName().IsMatch(name);

    [GeneratedRegex(@"(?:^|[.\-_])(?i:Tests?|Testing|IntegrationTests?|UnitTests?|FunctionalTests?)$|(?<=[a-z0-9])Tests?$")]
    private static partial Regex TestName();

    /// <summary>
    /// Whether a project's name alone says it holds tests: Shop.Tests, OrderingTests, Shop.UnitTest. Narrower than <see cref="IsName"/>:
    /// Shop.Testing is a library of helpers, and SpeedTest may be the product.
    /// </summary>
    public static bool IsTestsProjectName(string name) => TestsProjectName().IsMatch(name);

    [GeneratedRegex(@"(?:^|[.\-_]|[a-z0-9])Tests$|[.\-_](?:Unit|Integration|Functional)?Test$")]
    private static partial Regex TestsProjectName();

    [GeneratedRegex(@"<IsTestProject>\s*true\s*</IsTestProject>|Include=[""'](?:Microsoft\.NET\.Test\.Sdk|xunit|NUnit|MSTest|TUnit|Testcontainers)\b|Sdk=[""']MSTest\.Sdk", RegexOptions.IgnoreCase)]
    private static partial Regex TestReference();
}
