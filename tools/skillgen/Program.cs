// Builds the skill's portable shapes from the one authored copy.
//
//   skill/skills/fusion-modules
//                        the authored form. Already a Claude Code plugin skill and an Agent Skills
//                        directory, so nothing here copies it
//   skill/dist/SKILL.md  one portable file, references inlined, for tools that take a single
//                        markdown instruction file
//   skill/dist/fusion-modules-rules.md
//                        the routing layer alone, for an always-on rules file
//
// Run from the repository root:  dotnet run --project tools/skillgen
// CI runs it and fails if the working tree changed, so the outputs cannot drift from the source.

using System.Text;
using System.Text.RegularExpressions;
using Skillgen;

var root = FindRepositoryRoot(AppContext.BaseDirectory);
var source = Path.Combine(root, "skill", "skills", "fusion-modules");
var dist = Path.Combine(root, "skill", "dist");

if (!Directory.Exists(source))
{
    await Console.Error.WriteLineAsync($"No skill source at {source}");
    return 1;
}

var (frontMatter, body) = ReadSkill();
var references = ReadReferences();

BuildPortable();
BuildRules();

Console.WriteLine($"skill/dist rebuilt from skill/skills/fusion-modules");
return 0;

void BuildPortable()
{

    var output = new StringBuilder();
    output.AppendLine(frontMatter.TrimEnd());
    output.AppendLine();
    output.AppendLine(Linkify(body, references).TrimEnd());

    foreach (var reference in references)
    {
        output.AppendLine();
        output.AppendLine("---");
        output.AppendLine();
        output.AppendLine(Linkify(Demote(reference.Content), references).TrimEnd());
    }

    Write(Path.Combine(dist, "SKILL.md"), output.ToString());
}

// The routing layer on its own: the phases, the rules of engagement, and no detail. Sized for a
// Cursor rule or a copilot-instructions file, where everything is always in context and length is
// the whole cost.
void BuildRules()
{

    // Nothing to link to in a single always-on file. The link text stays — it is already the
    // section's short name — and only a bare path, which would read as a dead link, is replaced.
    var text = Regex.Replace(body, @"\[([^\]]+)\]\(references/[^)]+\)", "$1");
    foreach (var reference in references)
    {
        text = text.Replace($"references/{reference.FileName}", $"the “{reference.Title}” section", StringComparison.Ordinal);
    }

    var note =
        "<!-- Generated from skill/skills/fusion-modules/SKILL.md. The routing layer only; the " +
        "phases it names are detailed in the full skill at https://github.com/gandjustas/FusionModules/blob/HEAD/skill/dist/SKILL.md -->";

    Write(Path.Combine(dist, "fusion-modules-rules.md"), $"{note}\n\n{text.Trim()}\n");
}

(string FrontMatter, string Body) ReadSkill()
{
    var text = File.ReadAllText(Path.Combine(source, "SKILL.md")).ReplaceLineEndings("\n");
    var match = Regex.Match(text, @"\A---\r?\n.*?\r?\n---\r?\n", RegexOptions.Singleline);

    return match.Success
        ? (match.Value.TrimEnd('\n'), text[match.Length..].TrimStart('\n'))
        : (string.Empty, text);
}

List<Reference> ReadReferences()
{
    var directory = Path.Combine(source, "references");
    if (!Directory.Exists(directory))
    {
        return [];
    }

    return [.. Directory.EnumerateFiles(directory, "*.md")
        .OrderBy(Path.GetFileName, StringComparer.Ordinal)
        .Select(file =>
        {
            var content = File.ReadAllText(file).ReplaceLineEndings("\n");
            var title = Regex.Match(content, @"^#\s+(?<title>.+)$", RegexOptions.Multiline | RegexOptions.ExplicitCapture).Groups["title"].Value.Trim();

            return new Reference(Path.GetFileName(file), title, Slug(title), content);
        })];
}

// references/data.md -> #phase-3-data, so cross-references survive being flattened into one file.
static string Linkify(string text, List<Reference> references)
{
    foreach (var reference in references)
    {
        // A link whose text is the path reads as a broken link once the path is gone, so it
        // takes the reference's own title instead.
        text = Regex.Replace(
            text,
            $@"\[references/{Regex.Escape(reference.FileName)}\]\(references/{Regex.Escape(reference.FileName)}\)",
            $"[{reference.Title}](#{reference.Anchor})");

        text = text.Replace($"](references/{reference.FileName})", $"](#{reference.Anchor})", StringComparison.Ordinal);

        // The same link seen from inside references/, where a sibling is named on its own. Missed
        // for as long as this has existed, because a bare name is a valid link in the source tree
        // and only stops resolving once the files are flattened into one.
        text = text.Replace($"]({reference.FileName})", $"](#{reference.Anchor})", StringComparison.Ordinal);
    }

    return text;
}

// Every heading down one level, so each reference's H1 sits under the skill's H1 rather than
// competing with it.
static string Demote(string text) =>
    Regex.Replace(text, @"^(?<hashes>#{1,5})\s", "#${hashes} ", RegexOptions.Multiline | RegexOptions.ExplicitCapture);

// As GitHub makes a heading's anchor: a dash between two spaces leaves both, "Phase 3 — data" is phase-3--data.
static string Slug(string title) =>
    Regex.Replace(title.ToLowerInvariant(), @"[^\w\s-]", "").Replace(' ', '-');

static void Write(string path, string content)
{
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);

    // Normalised line endings, so the freshness check in CI is not a line-ending argument.
    File.WriteAllText(path, content.ReplaceLineEndings("\n"), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
}

static string FindRepositoryRoot(string start)
{
    for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
    {
        if (File.Exists(Path.Combine(directory.FullName, "FusionModules.slnx")))
        {
            return directory.FullName;
        }
    }

    throw new InvalidOperationException($"No repository root above '{start}'.");
}

namespace Skillgen
{
    internal sealed record Reference(string FileName, string Title, string Anchor, string Content);
}
