using System.Text.RegularExpressions;

namespace FusionModules.Tool;

/// <summary>
/// Part of <see cref="Compatibility"/>: what a module's code finds in its own project's folder, which
/// one host does not give it — its content root. Its settings files are join's to take into the host.
/// </summary>
internal static partial class Compatibility
{
    /// <summary>
    /// A module's own code that finds files by its content root or web root: in one host that is the
    /// host's folder, not the module project's — its files are not there. A marker at each such line.
    /// </summary>
    private static IEnumerable<Card> ContentRoots(List<HostInfo> modules, ISolutionView view, SourceFiles files)
    {
        foreach (var module in modules)
        {
            var places = new List<CardPlace>();
            // The program's too: join moves its statements into the host's program or the module, where the content root is the
            // host's — eShop's Catalog pictures at Program.cs:20 were join's problem, after convert's round (0.12's trial). Not
            // the configuration's SetBasePath, which join takes as the host's configuration.
            foreach (var file in files.Own(module.Service))
            {
                var program = Path.GetFileName(file).Equals("Program.cs", StringComparison.OrdinalIgnoreCase);
                var lines = files.Lines(file);
                for (var i = 0; i < lines.Length; i++)
                {
                    if (!lines[i].TrimStart().StartsWith("//", StringComparison.Ordinal) && ContentRootUse.IsMatch(lines[i]) &&
                        !(program && lines[i].Contains("SetBasePath(", StringComparison.Ordinal)))
                    {
                        places.Add(Waiting(view, file, i, lines[i]));
                    }
                }
            }

            if (places.Count == 0)
            {
                continue;
            }

            // eShop (round 4, 3.1): typeof(Module) did not compile in eShop.Catalog.API.Infrastructure, the module
            // being Catalog.API.Module; and Setup/catalog.json was not copied to the output, said nowhere. With global::
            // (round 5, eShop D4): Catalog.API.Module in namespace eShop.Catalog.API.Infrastructure looks in eShop.Catalog first.
            var moduleClass = SourceTree.Files(view.OwnDirectories(module.Service).Take(1)).Select(Files.ReadAllText)
                .Where(text => ProcessFacts.ModuleClassLine(text) >= 0)
                .Select(text => Regex.Match(text, @"^\s*namespace\s+(?<name>[\w.]+)", RegexOptions.Multiline))
                .Where(space => space.Success).Select(space => $"global::{space.Groups["name"].Value}.Module").FirstOrDefault() ?? "Module";

            yield return new Card
            {
                Kind = "content-root",
                Key = $"content-root|{module.Service}",
                BeforeJoin = true,
                OwnersEdit = true,
                Title = $"{module.Service} finds files by its content root, and one host's content root is the host's folder",
                Why = $"In one host ContentRootPath and WebRootPath are the host project's: the files {module.Service} keeps in its own folder are not found there.",
                Choice = $"Find the module's files by its own assembly's folder (Path.GetDirectoryName(typeof({moduleClass}).Assembly.Location)), each file it reads copied to the output — <Content Update=\"<the file>\" CopyToOutputDirectory=\"PreserveNewest\" /> (or None Update) in its project file —, or as embedded resources; or copy them to the host. A parameter that read the content root and nothing else then (IWebHostEnvironment env of a primary constructor) goes too: unread, it is CS9113, an error under TreatWarningsAsErrors.",
                Services = [with(global::System.StringComparer.Ordinal), module.Service],
                Places = places,
            };
        }
    }

    /// <summary>
    /// The settings-key cards of one key in several settings files (appsettings.json and
    /// appsettings.Development.json, say) as one: one marker, every file's places in it.
    /// </summary>
    private static IEnumerable<Card> OneCardPerKey(IEnumerable<Card> cards)
    {
        // "settings-key|<file>|<key>": the key after the second bar.
        static string KeyOf(Card card) => card.Key.Split('|', 3) is { Length: 3 } parts ? parts[2] : card.Key;
        foreach (var group in cards.GroupBy(KeyOf, StringComparer.OrdinalIgnoreCase))
        {
            var all = group.ToList();
            if (all.Count == 1)
            {
                yield return all[0];
                continue;
            }

            var files = all.Select(card => card.Key.Split('|', 3)[1]).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var first = all[0];
            yield return new Card
            {
                Kind = first.Kind,
                Key = $"settings-key|{string.Join(",", files)}|{group.Key}",
                BeforeJoin = all.Any(card => card.BeforeJoin),
                StopsStart = all.Any(card => card.StopsStart),
                OwnersEdit = all.Any(card => card.OwnersEdit),
                Title = first.Title.Replace($"({files[0]})", $"({string.Join(", ", files)})", StringComparison.Ordinal),
                Why = string.Join(" ", all.Select(card => card.Why).Distinct(StringComparer.Ordinal)),
                Choice = string.Join(" ", all.Select(card => card.Choice).OfType<string>().Distinct(StringComparer.Ordinal)),
                Services = new HashSet<string>(all.SelectMany(card => card.Services), StringComparer.OrdinalIgnoreCase),
                Places = [.. all.SelectMany(card => card.Places).DistinctBy(place => (place.File, place.Line))],
            };
        }
    }

    [GeneratedRegex(@"\b(ContentRootPath|WebRootPath|ContentRootFileProvider|WebRootFileProvider)\b")]
    private static partial Regex ContentRootUse { get; }
}
