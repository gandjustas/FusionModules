using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using YamlDotNet.RepresentationModel;

namespace FusionModules.Tool;

/// <summary>Part of <see cref="Compatibility"/>: routes.</summary>
internal static partial class Compatibility
{
    /// <summary>
    /// A route several modules serve with handlers of their own: one host routes a path and method to
    /// one endpoint, and a request matching two fails ("The request matched multiple endpoints"). The
    /// same handler everywhere — a shared library's health check or document — is the host's to map
    /// once, no card. Convert has no edit for the others: a marker at each module's handler.
    /// </summary>
    private static IEnumerable<Card> Routes(InventoryDocument before, List<HostInfo> modules, ISolutionView view, SourceFiles files)
    {
        var names = modules.Select(module => module.Service).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var collision in before.Collisions.Routes.Where(collision => !collision.SharedHandler))
        {
            var sites = collision.Sites.Where(site => names.Contains(site.Service)).ToList();
            var services = sites.Select(site => site.Service).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (services.Count < 2 || sites.Select(site => $"{site.Assembly}|{site.Handler}").Distinct(StringComparer.Ordinal).Count() < 2)
            {
                continue;
            }

            var places = new List<CardPlace>();
            var described = new List<string>();
            foreach (var site in sites)
            {
                var handled = HandlerPlace(view, site, files);
                if ((handled ?? ModuleClass(view, site.Service)) is { } place &&
                    !places.Any(known => known.File == place.File && known.Line == place.Line))
                {
                    places.Add(place);
                }

                // The service's own lambda is named as such: its compiled name is the program's before
                // convert and the module's after, and the marker reads the same on every run.
                var ownLambda = handled is null && site.Handler?.Contains(">b__", StringComparison.Ordinal) == true;
                described.Add($"{site.Service}: {string.Join(",", site.Methods ?? ["*"])} {(ownLambda ? "a lambda of its own" : site.Handler)}");
            }

            yield return new Card
            {
                Kind = "route-collision",
                Key = $"route-collision|{collision.Route}",
                BeforeJoin = true,
                OwnersEdit = true,
                Title = $"The route {collision.Route} is served by {string.Join(", ", services)}, and one host routes it to one endpoint",
                Why = string.Join("; ", described) +
                      ". In one host a request that matches more than one fails: \"The request matched multiple endpoints\".",
                Choice = "Give each module's endpoint a path of its own (a prefix: MapGroup, [Route], an area or a path base), or keep one module's and delete the others'.",
                Services = [with(global::System.StringComparer.Ordinal), .. services],
                Places = places,
            };
        }
    }

    /// <summary>
    /// The line that declares a route's handler: a controller's action ("Type.Method"), in the
    /// service's own code, else in the solution's; or the method of a shared library that maps it as a
    /// lambda ("Type.&lt;Method&gt;b__1"). Null for the service's own lambda: its module class.
    /// </summary>
    private static CardPlace? HandlerPlace(ISolutionView view, RouteSite site, SourceFiles files)
    {
        if (site.Handler is not { } handler)
        {
            return null;
        }

        var lambda = LambdaHandler.Match(handler);
        var full = lambda.Success ? lambda.Groups[1].Value : handler.Split('.') is { Length: >= 2 } parts ? string.Join('.', parts[..^1]) : "";
        var method = lambda.Success ? lambda.Groups[2].Value : handler.Split('.')[^1];
        var type = full.Split('.')[^1];
        if (type.Length == 0 || method.Length == 0)
        {
            return null;
        }

        // The type in its namespace: every module has a class Module, in a namespace of its own.
        var ns = full.Contains('.', StringComparison.Ordinal) ? full[..full.LastIndexOf('.')] : null;
        var inNamespace = ns is null ? null : new Regex($@"\bnamespace\s+{Regex.Escape(ns)}\s*[;{{]");

        var declaration = new Regex($@"\b(public|private|protected|internal|static)\b[^=;]*\b{Regex.Escape(method)}\s*(<[^()]*>)?\s*\(");
        var owner = new Regex($@"\b(class|record|struct)\s+{Regex.Escape(type)}\b");
        // A lambda of the service's own code is in its program or in its module as convert wrote it — the
        // module class stands for both, the same on every run; a shared library's, at the method.
        var candidates = lambda.Success ? files.Shared : files.Own(site.Service).Concat(files.All).Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var file in candidates)
        {
            var text = Files.ReadAllText(file);
            if (!owner.IsMatch(text) || inNamespace?.IsMatch(text) == false)
            {
                continue;
            }

            var lines = files.Lines(file);
            var at = Array.FindIndex(lines, line => declaration.IsMatch(line));
            if (at >= 0)
            {
                return Waiting(view, file, at, lines[at]);
            }
        }

        return null;
    }

    [GeneratedRegex(@"^(.+)\.<(\w+)>b__")]
    private static partial Regex LambdaHandler { get; }

    /// <summary>
    /// An endpoint name several modules give their endpoints: names are unique in one host, and
    /// generating a link by name throws. Where each module's own code names it — WithName(...),
    /// [HttpGet(Name = ...)] — by a literal, nameof or a constant, and links by it the same way
    /// (CreatedAtRoute, RedirectToRoute, Url.Link, GetPathByName...), each module's name becomes its
    /// own — '&lt;Project&gt;X', a literal in place of each of those arguments: convert's edit.
    /// Otherwise — a name whose value the syntax does not give, a link the edit cannot follow, shared
    /// code that names or links by it — a marker at each module's naming line.
    /// </summary>
    private static IEnumerable<Card> EndpointNames(InventoryDocument before, List<HostInfo> modules, ISolutionView view, SourceFiles files, ConfigReads reads)
    {
        var names = modules.Select(module => module.Service).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var collision in before.Collisions.EndpointNames)
        {
            var services = collision.Sites.Select(site => site.Service).Where(names.Contains).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (services.Count < 2)
            {
                continue;
            }

            bool Of(NameUse use) => string.Equals(use.Value, collision.Name, StringComparison.OrdinalIgnoreCase);
            var edits = new List<CardPlace>();
            var named = new List<CardPlace>();
            var renamed = new List<string>();
            var reasons = new List<string>();
            foreach (var service in services)
            {
                string? owner = null;
                var namesIt = false;
                foreach (var file in files.Own(service).Where(file => MayName(files, file)))
                {
                    var uses = EndpointNameUses(files, file, reads);
                    var lines = files.Lines(file);
                    foreach (var use in uses.Where(use => use.Value is null && !use.Naming))
                    {
                        reasons.Add($"{view.Relative(file)}:{use.Line + 1} links by a name the syntax does not give");
                    }

                    // Each line's uses of this name, its arguments replaced from the right.
                    foreach (var line in uses.Where(Of).GroupBy(use => use.Line))
                    {
                        if (line.Any(use => use.Column < 0))
                        {
                            reasons.Add($"{view.Relative(file)}:{line.Key + 1} gives the name across lines");
                            continue;
                        }

                        owner ??= NotAlphanumeric.Replace(ProjectName(view.OwnDirectories(service), file), "");
                        var text = lines[line.Key];
                        foreach (var use in line.OrderByDescending(use => use.Column))
                        {
                            text = text[..use.Column] + $"\"{owner}{use.Value}\"" + text[(use.Column + use.Length)..];
                        }

                        edits.Add(Place(view, file, line.Key, lines[line.Key], text));
                        if (line.Any(use => use.Naming))
                        {
                            namesIt = true;
                            named.Add(Waiting(view, file, line.Key, lines[line.Key]));
                        }
                    }
                }

                if (!namesIt)
                {
                    reasons.Add($"{service} names it by nothing of its own code the syntax gives (an expression, or shared code)");
                }
                else
                {
                    renamed.Add($"{service}: '{owner}{collision.Name}'");
                }
            }

            foreach (var file in files.Shared.Where(file => MayName(files, file)))
            {
                if (EndpointNameUses(files, file, reads).FirstOrDefault(Of) is { } use)
                {
                    reasons.Add($"shared code {(use.Naming ? "names" : "links by")} it: {view.Relative(file)}:{use.Line + 1}");
                }
            }

            var where = string.Join(", ", collision.Sites.Where(site => names.Contains(site.Service)).Select(site => $"{site.Service}: {site.Where}"));
            if (reasons.Count == 0)
            {
                yield return new Card
                {
                    Kind = "endpoint-name",
                    Key = $"endpoint-name|{collision.Name}",
                    BeforeJoin = true,
                    Title = $"The endpoint name '{collision.Name}' is given by {string.Join(", ", services)}, and names are unique in one host",
                    Why = $"{where}. In one host generating a link by the name throws: \"The following endpoints with a duplicate endpoint name were found\".",
                    Choice = $"Each module's name is its own, after its project — {string.Join(", ", renamed)} — where it names the endpoint and wherever its code links by it.",
                    Services = [with(global::System.StringComparer.Ordinal), .. services],
                    Places = edits,
                };
                continue;
            }

            yield return new Card
            {
                Kind = "endpoint-name",
                Key = $"endpoint-name|{collision.Name}",
                BeforeJoin = true,
                OwnersEdit = true,
                Title = $"The endpoint name '{collision.Name}' is given by {string.Join(", ", services)}, and names are unique in one host",
                Why = $"{where}. In one host generating a link by the name throws: \"The following endpoints with a duplicate endpoint name were found\". Convert does not rename it: {string.Join("; ", reasons)}.",
                Choice = "Give each module's endpoint a name of its own (its module's name before it, say), where it is named and wherever code links by it.",
                Services = [with(global::System.StringComparer.Ordinal), .. services],
                Places = named.Count > 0 ? named : [.. services.Select(service => ModuleClass(view, service)).OfType<CardPlace>()],
            };
        }
    }
}
