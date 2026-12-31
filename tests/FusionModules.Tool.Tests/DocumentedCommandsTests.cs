using System.Text.RegularExpressions;

namespace FusionModules.Tool.Tests;

/// <summary>
/// Every `dotnet modules …` in the documentation is one the tool takes: the command exists, and its help names each
/// option. A renamed option otherwise stays in some README for releases, and answers a reader "Unknown option".
/// </summary>
public partial class DocumentedCommandsTests
{
    // What describes other versions than this one: history, and plans.
    private static readonly string[] NotThisVersion = ["CHANGELOG.md", "ROADMAP.md", "docs/upgrading.md", "docs/experiments/"];

    [Test]
    public async Task EveryCommandInTheDocumentation_IsTaken_WithItsOptions()
    {
        var root = Fixture.RepositoryRoot;
        var files = new[] { "README.md" }.Select(file => Path.Combine(root, file))
            .Concat(new[] { "docs", "skill", "samples", "src" }.Select(folder => Path.Combine(root, folder)).Where(Directory.Exists).SelectMany(folder => Directory.EnumerateFiles(folder, "*.md", SearchOption.AllDirectories)))
            .Select(file => (Path: file, Name: Path.GetRelativePath(root, file).Replace('\\', '/')))
            .Where(file => !NotThisVersion.Any(name => file.Name.StartsWith(name, StringComparison.Ordinal)) && !file.Name.Contains("/bin/", StringComparison.Ordinal) && !file.Name.Contains("/obj/", StringComparison.Ordinal));

        var help = new Dictionary<string, string?>(StringComparer.Ordinal);
        var wrong = new List<string>();
        var count = 0;
        foreach (var (path, name) in files)
        {
            // A command of several lines is one: bash's and PowerShell's continuations.
            var text = Continuation().Replace(await File.ReadAllTextAsync(path), " ");
            foreach (Match match in Command().Matches(text))
            {
                var command = match.Groups["command"].Value;
                count++;
                if (!help.TryGetValue(command, out var known))
                {
                    var (exitCode, output, _) = await TestSupport.RunToolAsync(Path.GetTempPath(), [.. command.Split(' '), "--help"]);
                    help[command] = known = exitCode == 0 ? output : null;
                }

                if (known is null)
                {
                    wrong.Add($"{name}: no command '{command}'");
                    continue;
                }

                // Quoted text is a value: --verify-command "dotnet test --project …" has options of its own.
                wrong.AddRange(Option().Matches(Quoted().Replace(match.Groups["rest"].Value, "\"\"")).Select(option => option.Value)
                    .Where(option => !Regex.IsMatch(known, $@"(?<![\w-]){Regex.Escape(option)}(?![\w-])"))
                    .Select(option => $"{name}: {command} has no {option}"));
            }
        }

        await Assert.That(string.Join("\n", wrong.Distinct(StringComparer.Ordinal))).IsEmpty();
        await Assert.That(count).IsGreaterThan(50);
    }

    /// <summary>The versions a reader copies into CI are the last release's: they named 0.17 until 0.29 was out.</summary>
    [Test]
    public async Task TheVersionsInTheCIExamples_AreTheLastReleases()
    {
        var root = Fixture.RepositoryRoot;
        var released = ReleaseHeading().Match(await File.ReadAllTextAsync(Path.Combine(root, "CHANGELOG.md"))).Groups["version"].Value;
        var check = await File.ReadAllTextAsync(Path.Combine(root, "docs", "check.md"));
        var named = CIVersion().Matches(check).Select(match => match.Groups["version"].Value).ToList();

        await Assert.That(released).IsNotEmpty();
        await Assert.That(named.Count).IsEqualTo(3);
        await Assert.That(named.Distinct(StringComparer.Ordinal)).IsEquivalentTo([released]);
    }

    [GeneratedRegex(@"^## (?<version>[0-9]+\.[0-9]+\.[0-9]+\S*) ", RegexOptions.Multiline)]
    private static partial Regex ReleaseHeading();

    [GeneratedRegex(@"(?:actions/check@v|tool-version: |FusionModules\.Tool --version )(?<version>[0-9]+\.[0-9]+\.[0-9]+[-0-9A-Za-z.]*)")]
    private static partial Regex CIVersion();

    [GeneratedRegex(@"[ \t]*[\\`]\r?\n[ \t]*")]
    private static partial Regex Continuation();

    [GeneratedRegex(@"(?:dotnet[ -]modules|dnx FusionModules\.Tool) (?<command>baseline create|[a-z][a-z-]*)\b(?<rest>[^\r\n`#|&]*)")]
    private static partial Regex Command();

    [GeneratedRegex("\"[^\"\\r\\n]*\"|'[^'\\r\\n]*'")]
    private static partial Regex Quoted();

    [GeneratedRegex(@"(?<![\w-])--[a-z][a-z-]*")]
    private static partial Regex Option();
}
