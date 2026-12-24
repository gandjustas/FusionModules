using System.Text;
using System.Text.RegularExpressions;

namespace FusionModules.Tool;

/// <summary>
/// The paths of what a command prints, from the current folder, as the paths of its command line
/// (round 4, 3.5: run-aspnetcore's join problems were from the solution's folder, src/, its markers
/// from the repository's root — neither opened from where the command ran). The texts keep their
/// paths as they make them — from the solution's folder, a marker's from the repository's root —
/// and the printing turns each into one from the current folder: a path that is a file there, or one
/// with a folder, which join and convert make from the solution's (a new host's files).
/// </summary>
internal static partial class ShownPaths
{
    public static string Line(string text, string root, string current)
    {
        if (text.Length == 0 || root.Length == 0)
        {
            return text;
        }

        var solution = Path.GetFullPath(root);
        var repository = Markers.Base(solution);
        var folder = ProcessFacts.Relative(repository, solution);
        return PathToken().Replace(text, match =>
        {
            var token = match.Value;
            string? full = null;
            foreach (var from in new[] { solution, repository })
            {
                var candidate = Path.GetFullPath(Path.Combine(from, token));
                if (File.Exists(candidate))
                {
                    full = candidate;
                    break;
                }
            }

            // Not there (yet): a path with a folder is the solution's, as join and convert make theirs; a
            // bare name — "the host's appsettings.json" — is a name, not a path. A marker's is from the repository's root,
            // and starts with the solution's own folder: convert's new src/…/Module.cs was printed src/src/…
            if (full is null && token.Contains('/', StringComparison.Ordinal))
            {
                var fromRepository = folder is not ("" or ".") && token.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase) &&
                                     !Directory.Exists(Path.Combine(solution, folder));
                full = Path.GetFullPath(Path.Combine(fromRepository ? repository : solution, token));
            }

            return full is null ? token : Path.GetRelativePath(current, full).Replace('\\', '/');
        });
    }

    /// <summary>A relative path of a file of the kinds the commands name: not a part of a longer path, a URL or an absolute path.</summary>
    [GeneratedRegex(@"(?<![\w./\\:\-])(?:\.{1,2}/)*(?:[\w.\-]+/)*(?:[\w\-][\w.\-]*\.(?:cs|csproj|fsproj|vbproj|props|targets|json|slnx|sln|ya?ml|razor|cshtml|proto|xml|config|http|sql|env)|\.editorconfig)(?![\w\-/])")]
    private static partial Regex PathToken();

    /// <summary>A writer that prints each line so, over another: what convert, join and markers print.</summary>
    public sealed class Writer(TextWriter inner, string root) : TextWriter
    {
        private readonly string current = Environment.CurrentDirectory;

        public override Encoding Encoding => inner.Encoding;

        public override void Write(char value) => inner.Write(value);

        public override void Write(string? value) => inner.Write(value is null ? null : Line(value, root, current));

        public override void WriteLine(string? value) => inner.WriteLine(value is null ? null : Line(value, root, current));

        public override void WriteLine() => inner.WriteLine();

        public override Task WriteAsync(string? value) => inner.WriteAsync(value is null ? null : Line(value, root, current));

        public override Task WriteLineAsync(string? value) => inner.WriteLineAsync(value is null ? null : Line(value, root, current));

        public override Task WriteLineAsync() => inner.WriteLineAsync();

        public override void Flush() => inner.Flush();

        public override Task FlushAsync() => inner.FlushAsync();
    }
}
