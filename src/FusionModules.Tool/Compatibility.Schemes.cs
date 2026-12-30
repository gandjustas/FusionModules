using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FusionModules.Tool;

/// <summary>Part of <see cref="Compatibility"/>: schemes.</summary>
internal static partial class Compatibility
{
    /// <summary>
    /// An authentication scheme several modules register: one process has one scheme of a name, and
    /// the second registration fails the start ("Scheme already exists"). Where each module registers
    /// it in its own code, otherwise than the others, each module's scheme gets the module's name, in
    /// its registration and wherever its code authorizes: each module authenticates as it did, the
    /// others' schemes beside its own. Where every module registers it alike, or shared code each
    /// calls registers it, convert has no edit: a marker — one registration for the process, or a
    /// name per module that the shared code takes.
    /// </summary>
    private static IEnumerable<Card> Schemes(InventoryDocument before, List<HostInfo> modules, ISolutionView view, SourceFiles files, ConfigReads reads)
    {
        var registration = PackageRules.SchemeRegistration;
        var names = modules.Select(module => module.Service).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // The inventory's collisions: a scheme name several of these modules register, with each one's handler.
        foreach (var collision in before.Collisions.AuthenticationSchemes)
        {
            var name = collision.Name;
            var sites = collision.Sites.Where(site => names.Contains(site.Service))
                .Select(site => (site.Service, Handler: Parenthesized.Match(site.Where).Groups[1].Value)).ToList();
            if (sites.Count < 2)
            {
                continue;
            }

            // Each module's own registration of the scheme: file, line, the whole statement.
            var found = new List<(string Service, string File, int Line, string Statement)>();
            foreach (var (service, _) in sites)
            {
                foreach (var file in files.Own(service).Where(file => MayRegister(files, file)))
                {
                    foreach (var i in SchemeRegistrations(files, file, name, reads))
                    {
                        found.Add((service, file, i, Statement(files.Tree(file), i)));
                    }
                }
            }

            var registering = found.Select(item => item.Service).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (registering.Count < 2)
            {
                // Registered by shared code each module calls (eShop.ServiceDefaults' AddDefaultAuthentication):
                // the place is that code's, and the modules' own registrations beside it.
                var common = new List<CardPlace>();
                foreach (var file in files.Shared.Where(file => MayRegister(files, file)))
                {
                    foreach (var i in SchemeRegistrations(files, file, name, reads))
                    {
                        common.Add(Waiting(view, file, i, files.Lines(file)[i]));
                    }
                }

                if (common.Count > 0)
                {
                    var services = sites.Select(site => site.Service).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

                    // Called from each service's program alone, in one text: what join puts in the host's
                    // program once — the scheme registered once for the process. A line, not a marker
                    // (progcoder's AddAuthenticationAndAuthorization, arcade's AddArcadeJwtBearer).
                    var calls = ProgramCalls(view, files, common, services);
                    if (calls is { } once)
                    {
                        yield return new Card
                        {
                            Kind = "auth-scheme",
                            Key = $"auth-scheme|{name}",
                            Title = $"The authentication scheme '{name}' is registered by shared code that {string.Join(", ", services)} each call from their program alike: {once}",
                            Why = "One host's program makes that call once: join puts the programs' one statement in it once, and the scheme is registered once for every module.",
                            Choice = "Nothing before join; keep the call in each service's program, the same in each.",
                            Services = [with(global::System.StringComparer.Ordinal), .. services],
                            Places = [.. common],
                        };
                        continue;
                    }

                    yield return new Card
                    {
                        Kind = "auth-scheme",
                        Key = $"auth-scheme|{name}",
                        StopsStart = true,
                        OwnersEdit = true,
                        Title = $"The authentication scheme '{name}' is registered by shared code that {string.Join(", ", services)} each call, and one process has one scheme of a name",
                        Why = $"{string.Join(", ", sites.Select(site => $"{site.Service}: {site.Handler}"))}. In one host the second module's call stops the start: \"Scheme already exists: {name}\". " +
                              "The shared code is every module's, so convert gives it no module's name.",
                        Choice = $"Either call the shared code that registers '{name}' from each service's Program.cs, and from nowhere in the module's code, with the same text in every program (options every module can take: an audience each module checks in its own policy, say) — join puts that one statement in the host's program once; or let the shared code take a scheme name from its caller, and have each module pass its own and authorize by it ([Authorize(AuthenticationSchemes = ...)], RequireAuthorization). A guard that registers it once at run time is not seen: until join, each service runs alone." +
                                 (ModuleCalls(view, files, common, services) is { Count: > 0 } called ? $" The services call it at {string.Join(", ", called)}." : string.Empty),
                        Services = [with(global::System.StringComparer.Ordinal), .. services],
                        Places = [.. common, .. found.Select(item => Waiting(view, item.File, item.Line, files.Lines(item.File)[item.Line]))],
                    };
                }

                continue;
            }

            // Alike: one handler, one statement once lambda names are set aside, and the settings it
            // reads valued alike in every module's settings.
            var handlers = sites.Where(site => registering.Contains(site.Service, StringComparer.OrdinalIgnoreCase)).Select(site => site.Handler).Distinct(StringComparer.Ordinal).ToList();
            var signatures = registering.Select(service =>
            {
                var module = modules.First(candidate => string.Equals(candidate.Service, service, StringComparison.OrdinalIgnoreCase));
                var statement = string.Join("\n", found.Where(item => item.Service == service).Select(item => Normalized(item.Statement)));
                return statement + "|" + SettingsRead(statement, module);
            }).Distinct(StringComparer.Ordinal).ToList();
            if (handlers.Count == 1 && signatures.Count == 1)
            {
                // Alike: one registration does for every module, but each module makes its own.
                yield return new Card
                {
                    Kind = "auth-scheme",
                    Key = $"auth-scheme|{name}",
                    StopsStart = true,
                    OwnersEdit = true,
                    Title = $"The authentication scheme '{name}' is registered alike by {string.Join(", ", registering)}, and one process has one scheme of a name",
                    Why = $"{string.Join(", ", sites.Select(site => $"{site.Service}: {site.Handler}"))}; one statement, the same settings behind it. In one host the second registration stops the start: \"Scheme already exists: {name}\".",
                    Choice = $"One registration for the process: keep it in one module or move it to the host, and delete it from the others — each module authenticates by it as before.",
                    Services = [with(global::System.StringComparer.Ordinal), .. registering],
                    Places = [.. found.Select(item => Waiting(view, item.File, item.Line, files.Lines(item.File)[item.Line]))],
                };
                continue;
            }

            var places = new List<CardPlace>();
            var renamed = new List<string>();

            // The modules that read the user by one scheme and send to sign in by another, and where they name neither.
            var divided = new List<string>();
            var unnamed = new List<string>();
            foreach (var service in registering)
            {
                var project = found.First(item => item.Service == service).File;
                var owner = NotAlphanumeric.Replace(ProjectName(view.OwnDirectories(service), project), "");
                var own = owner + name;
                renamed.Add($"{service}: '{own}'");
                var two = modules.First(module => string.Equals(module.Service, service, StringComparison.OrdinalIgnoreCase)).Runtime
                    is { DefaultAuthenticateScheme: { } user, DefaultChallengeScheme: { } signIn } && user != signIn ? $"{service}: {user}, then {signIn}" : null;
                if (two is not null)
                {
                    divided.Add(two);
                }

                foreach (var (_, file, line, _) in found.Where(item => item.Service == service))
                {
                    var text = files.Lines(file)[line];
                    var named = NameRegistration(text, registration, name, own);
                    places.Add(Place(view, file, line, text, Authorizing(named, name, own) ?? named));
                }

                foreach (var file in files.Own(service))
                {
                    var lines = files.Lines(file);
                    for (var i = 0; i < lines.Length; i++)
                    {
                        if (lines[i].TrimStart().StartsWith("//", StringComparison.Ordinal) || found.Any(item => item.File == file && item.Line == i))
                        {
                            continue;
                        }

                        if (Authorizing(lines[i], name, own) is { } became && became != lines[i])
                        {
                            places.Add(Place(view, file, i, lines[i], became));
                            Unnamed(file, i, lines[i]);
                        }
                    }
                }

                // Razor components and pages authorize by their @attribute [Authorize(...)] (simple-store's
                // Admin pages): without the module's scheme they take the process's default — another module's.
                foreach (var file in SourceTree.Files(view.OwnDirectories(service), "*.razor").Concat(SourceTree.Files(view.OwnDirectories(service), "*.cshtml")))
                {
                    var lines = files.Lines(file);
                    for (var i = 0; i < lines.Length; i++)
                    {
                        if (AuthorizeDirective.IsMatch(lines[i]) && Authorizing(lines[i], name, own) is { } became && became != lines[i])
                        {
                            places.Add(Place(view, file, i, lines[i], became));
                            Unnamed(file, i, lines[i]);
                        }
                    }
                }

                void Unnamed(string file, int line, string text)
                {
                    if (two is not null && OnDefaults(text, own) != text)
                    {
                        unnamed.Add($"{view.Shown(file)}:{(line + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)}");
                    }
                }
            }

            // A scheme named at an endpoint reads the user and answers who has none. Where the module's defaults are two
            // schemes, naming either loses the other: eShop's cart sent to the cookie's /Account/Login, not to Identity.
            if (unnamed.Count > 0)
            {
                yield return new Card
                {
                    Kind = "auth-scheme",
                    Key = $"auth-scheme|{name}",
                    StopsStart = true,
                    OwnersEdit = true,
                    Title = $"The authentication scheme '{name}' is registered by {string.Join(", ", registering)}, and one process has one scheme of a name",
                    Why = $"In one host the second registration stops the start: \"Scheme already exists: {name}\". convert does not name each module's own here: the user is read by one scheme and sent to sign in by another " +
                          $"({string.Join("; ", divided)}), " +
                          $"and a scheme named at {string.Join(", ", unnamed)} would do both.",
                    Choice = "If one of these services is to be the host, or stays a process of its own, it is no module: undo this run, reference FusionModules in the services that become modules and in no other, and run convert again. " +
                             $"Else give each module's scheme a name of its own ({string.Join(", ", renamed)}) in its registration, its defaults and its SignInScheme; set ForwardChallenge on the one that reads the user to the module's scheme that signs in; and name the first where the module authorizes.",
                    Services = [with(global::System.StringComparer.Ordinal), .. registering],
                    Places = [.. found.Select(item => Waiting(view, item.File, item.Line, files.Lines(item.File)[item.Line]))],
                };
                continue;
            }

            var fallback = registering.SelectMany(service => files.Own(service))
                .Where(file => Files.ReadAllText(file).Contains("FallbackPolicy", StringComparison.Ordinal)).Select(view.Shown).ToList();
            yield return new Card
            {
                Kind = "auth-scheme",
                Key = $"auth-scheme|{name}",
                StopsStart = true,
                Title = $"The authentication scheme '{name}' is registered by {string.Join(", ", registering)}, and one process has one scheme of a name",
                Why = $"{string.Join(", ", sites.Select(site => $"{site.Service}: {site.Handler}"))}; " +
                      (handlers.Count > 1 ? "different handlers under one name" : "the registrations differ in their options or in the settings they read") +
                      $". In one host the second registration stops the start: \"Scheme already exists: {name}\", and one registration would authenticate every module with one module's options." +
                      (fallback.Count > 0 ? $" A FallbackPolicy ({string.Join(", ", fallback)}) applies to every module's endpoints in one host: it is said here, not changed." : ""),
                Choice = $"Each module's scheme is its own, named after its project — {string.Join(", ", renamed)} — in its registration, in its default scheme, and wherever its code authorizes ([Authorize], RequireAuthorization, a policy builder): each module authenticates with its own options, as it did. Where code names the scheme otherwise (a challenge, SignInAsync), it names the module's.",
                Services = [with(global::System.StringComparer.Ordinal), .. registering],
                Places = places,
            };
        }
    }

    /// <summary>
    /// The one statement every service's program calls the registering shared code by — the method
    /// around a registration, or a shared method that calls it, transitively — when each service calls
    /// it only so: top-level statements of its Program.cs, the same text in each. Null otherwise: a
    /// call from the service's other code (its module's, once converted), or programs that differ.
    /// </summary>
    private static string? ProgramCalls(ISolutionView view, SourceFiles files, List<CardPlace> registrations, List<string> services)
    {
        if (SharedMethods(view, files, registrations) is not { } methods)
        {
            return null;
        }

        string? text = null;
        foreach (var service in services)
        {
            var calls = files.Own(service)
                .SelectMany(file => files.Tree(file).GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>()
                    .Where(call => methods.Contains(CalledName(call))).Select(call => (File: file, Call: call)))
                .ToList();
            if (calls.Count == 0 || calls.Any(item => !string.Equals(Path.GetFileName(item.File), "Program.cs", StringComparison.OrdinalIgnoreCase) ||
                                                      item.Call.FirstAncestorOrSelf<GlobalStatementSyntax>() is null))
            {
                return null;
            }

            var statements = string.Join("\n", calls.Select(item => Whitespace.Replace(item.Call.FirstAncestorOrSelf<StatementSyntax>()!.ToString(), "")).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
            if (text is not null && text != statements)
            {
                return null;
            }

            text = statements;
        }

        return text is null ? null : files.Own(services[0]).SelectMany(file => files.Tree(file).GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>())
            .First(call => methods.Contains(CalledName(call))).FirstAncestorOrSelf<StatementSyntax>()!.ToString().Trim();
    }

    /// <summary>
    /// The shared methods that register a scheme: around each registration, then their shared callers, transitively; null
    /// where a registration is in no shared method.
    /// </summary>
    private static HashSet<string>? SharedMethods(ISolutionView view, SourceFiles files, List<CardPlace> registrations)
    {
        // The shared methods that register it: around each registration, then their shared callers.
        var methods = new HashSet<string>(StringComparer.Ordinal);
        foreach (var place in registrations)
        {
            var file = files.Shared.FirstOrDefault(candidate => string.Equals(view.Relative(candidate), place.File, StringComparison.OrdinalIgnoreCase));
            if (file is null)
            {
                return null;
            }

            var tree = files.Tree(file);
            var position = tree.GetText().Lines[place.Line - 1].Start;
            if (tree.GetRoot().FindToken(position).Parent?.FirstAncestorOrSelf<MethodDeclarationSyntax>() is not { } method)
            {
                return null;
            }

            methods.Add(method.Identifier.ValueText);
        }

        for (var grew = true; grew;)
        {
            grew = false;
            foreach (var method in files.Shared.SelectMany(file => files.Tree(file).GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>()))
            {
                if (!methods.Contains(method.Identifier.ValueText) && method.DescendantNodes().OfType<InvocationExpressionSyntax>().Any(call => methods.Contains(CalledName(call))))
                {
                    grew |= methods.Add(method.Identifier.ValueText);
                }
            }
        }

        return methods;
    }

    /// <summary>
    /// Where each module calls the shared code that registers a scheme — progcoder's seven calls of
    /// AddAuthenticationAndAuthorization, unnamed by the marker (round 6, 2.9).
    /// </summary>
    private static List<string> ModuleCalls(ISolutionView view, SourceFiles files, List<CardPlace> registrations, List<string> services) =>
        SharedMethods(view, files, registrations) is not { } methods ? []
            : [.. services.SelectMany(service => files.Own(service)
                .SelectMany(file => files.Tree(file).GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>()
                    .Where(call => methods.Contains(CalledName(call)))
                    .Select(call => $"{view.Relative(file)}:{call.Line().ToString(System.Globalization.CultureInfo.InvariantCulture)}")))
                .Distinct(StringComparer.OrdinalIgnoreCase)];

    private static string CalledName(InvocationExpressionSyntax call) => call.Expression switch
    {
        MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
        SimpleNameSyntax simple => simple.Identifier.ValueText,
        _ => string.Empty,
    };

    /// <summary>The registration line with the module's own scheme name: given in place of the shared one, or first.</summary>
    private static string NameRegistration(string line, Regex registration, string name, string own)
    {
        var call = registration.Match(line);
        var after = line[(call.Index + call.Length)..];
        var named = Regex.Match(after, $@"^\s*(""{Regex.Escape(name)}""|\w+Defaults\.AuthenticationScheme)");
        return named.Success
            ? line[..(call.Index + call.Length)] + after[..named.Index] + after[named.Index..(named.Index + named.Length)].Replace(named.Groups[1].Value, $"\"{own}\"", StringComparison.Ordinal) + after[(named.Index + named.Length)..]
            : line[..(call.Index + call.Length)] + $"\"{own}\"" + (ClosingParenthesis.IsMatch(after) ? "" : ", ") + after.TrimStart();
    }

    /// <summary>
    /// A line of the module's that authorizes or names the scheme, with the module's own name: the
    /// default scheme, [Authorize], RequireAuthorization, a policy builder. Null where it does none.
    /// </summary>
    private static string? Authorizing(string line, string name, string own)
    {
        var result = line;

        // The scheme by name or by its Defaults constant, as a default or in a challenge.
        if (SchemeUse.IsMatch(result))
        {
            result = Regex.Replace(result, $@"""{Regex.Escape(name)}""|\b\w+Defaults\.AuthenticationScheme\b(?=.*)", match =>
                match.Value.StartsWith('"') || PackageRules.SchemeConstant(match.Value, name) ? $"\"{own}\"" : match.Value);
        }

        result = OnDefaults(result, own);
        return result == line ? null : result;
    }

    /// <summary>A line that authorizes by the default schemes, with the module's named; the line itself where it does not.</summary>
    private static string OnDefaults(string line, string own)
    {
        // [Authorize] and [Authorize(...)] without schemes of their own.
        var result = BareAuthorize.Replace(line, $"[Authorize(AuthenticationSchemes = \"{own}\")]");
        result = AuthorizeWithoutSchemes.Replace(result, match =>
            $"[Authorize({match.Groups[1].Value}{(match.Groups[1].Value.Trim().Length > 0 ? ", " : "")}AuthenticationSchemes = \"{own}\")]");

        // RequireAuthorization() and RequireAuthorization("Policy").
        result = BareRequireAuthorization.Replace(result, $".RequireAuthorization(new Microsoft.AspNetCore.Authorization.AuthorizeAttribute {{ AuthenticationSchemes = \"{own}\" }})");
        result = RequireAuthorizationPolicy.Replace(result, match =>
            match.Groups[1].Value.StartsWith("new ", StringComparison.Ordinal) ? match.Value
                : $".RequireAuthorization(new Microsoft.AspNetCore.Authorization.AuthorizeAttribute({match.Groups[1].Value}) {{ AuthenticationSchemes = \"{own}\" }})");

        // A policy built for a filter or a default: with the module's scheme.
        return BarePolicyBuilder.Replace(result, $"new AuthorizationPolicyBuilder(\"{own}\")");
    }

    /// <summary>The settings a statement reads — keys and sections named in it — as the module values them.</summary>
    private static string SettingsRead(string statement, HostInfo module)
    {
        var keys = ConfigurationKeyLiteral.Matches(statement).Select(match => match.Groups[1].Value).Distinct(StringComparer.Ordinal).ToList();
        var values = (module.Configuration ?? [with(global::System.StringComparer.Ordinal)]).Where(file => file.Key.Equals("appsettings.json", StringComparison.OrdinalIgnoreCase))
            .SelectMany(file => file.Value)
            .Where(entry => keys.Any(key => entry.Key.Equals(key, StringComparison.OrdinalIgnoreCase) || entry.Key.StartsWith(key + ":", StringComparison.OrdinalIgnoreCase)))
            .Select(entry => $"{entry.Key}={entry.Value}").Order(StringComparer.Ordinal);
        return string.Join(";", values);
    }
}
