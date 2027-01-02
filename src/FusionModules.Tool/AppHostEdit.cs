using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FusionModules.Tool;

/// <summary>
/// The AppHost runs the host, not the joined services: each service's resource goes, what it gave
/// its service — references, waits, environment — the host's resource gets, every use of the
/// service's resource is the host's, and the host's resource names the modules it runs in
/// ASPNETCORE_HOSTINGSTARTUPASSEMBLIES. The host's resource is made where the first service's was
/// when a use of a service's resource comes before the host's own declaration; its chain stays
/// where it was.
/// </summary>
internal static class AppHostEdit
{
    private static readonly HashSet<string> Carried = new(["WithReference", "WaitFor", "WaitForCompletion", "WithEnvironment"], StringComparer.Ordinal);

    /// <summary>A call of a resource that makes its endpoints or checks them: the host's resource keeps its own.</summary>
    private static readonly Regex HostsOwn = new("Endpoint|HealthCheck|Url|Replicas|Https", RegexOptions.CultureInvariant);

    /// <summary>The AppHost's declaration of a resource: AddProject&lt;Projects.X&gt;, or a call that names it ("basket-api", "../Basket.API").</summary>
    internal static Regex AppHostResource(string projectType, string service) =>
        new($@"AddProject<{Regex.Escape(projectType)}>|\bAdd\w*Project\w*(<[^>]*>)?\s*\(\s*""{Regex.Escape(service)}""", RegexOptions.IgnoreCase);

    /// <summary>A joined service's resource: its name and its project type.</summary>
    public sealed record Joined(string Service, string ProjectType);

    /// <summary>
    /// A resource name Aspire takes for a project's name: ASCII letters, digits and single hyphens,
    /// a letter first (ASPIRE006 refused simple-store's "simplestore.host").
    /// </summary>
    public static string ResourceName(string project)
    {
        var name = Regex.Replace(project.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        return name.Length > 0 && char.IsAsciiLetter(name[0]) ? name : "host-" + name;
    }

    /// <summary>
    /// The AppHost with a resource for the host, made as the joined services' are — the same builder,
    /// AddProject of the host's project type, under the host's name — just before the first of theirs.
    /// Null where no joined service's resource is there to stand before, or no builder is seen.
    /// </summary>
    public static (string Text, string Variable)? AddHost(string text, IReadOnlyList<Joined> joined, string hostType, string hostService)
    {
        var root = CSharpSyntaxTree.ParseText(text).GetCompilationUnitRoot();
        var first = Statements(root).FirstOrDefault(statement => joined.Any(service => AppHostResource(service.ProjectType, service.Service).IsMatch(statement.ToString())));
        if (first is null || Regex.Match(first.ToString(), @"\b(\w+)\s*\.\s*Add\w*Project\s*<") is not { Success: true } builder)
        {
            return null;
        }

        var variable = VariableFor(text, hostService);
        var start = first.SpanStart;
        var lineStart = text.LastIndexOf('\n', Math.Max(0, start - 1)) + 1;
        var indent = text[lineStart..start];
        var newLine = Markers.NewLineOf(text);
        var line = $"var {variable} = {builder.Groups[1].Value}.AddProject<{hostType}>(\"{hostService}\");{newLine}{newLine}{indent}";
        return (text[..start] + line + text[start..], variable);
    }

    /// <summary>A variable for the host's resource, by its name; one the AppHost does not have.</summary>
    private static string VariableFor(string text, string resource)
    {
        var variable = Regex.Replace(resource, @"[^A-Za-z0-9]+(\w)", match => match.Groups[1].Value.ToUpperInvariant());
        variable = char.ToLowerInvariant(variable[0]) + variable[1..];
        var names = CSharpSyntaxTree.ParseText(text).GetRoot().DescendantTokens().Where(token => token.IsKind(SyntaxKind.IdentifierToken)).Select(token => token.ValueText).ToHashSet(StringComparer.Ordinal);
        while (names.Contains(variable) || SyntaxFacts.GetKeywordKind(variable) != SyntaxKind.None)
        {
            variable += "Host";
        }

        return variable;
    }

    /// <param name="endpoints">The host's endpoint each joined service's name answers at where it is not "http": a gRPC module's Http2 one.</param>
    public static TextEdit Edit(string text, IReadOnlyList<Joined> joined, string hostType, string hostService, IReadOnlyList<string> modules, IReadOnlyDictionary<string, string>? endpoints = null, IReadOnlySet<string>? declaredEndpoints = null)
    {
        var steps = new List<string>();
        var root = CSharpSyntaxTree.ParseText(text).GetCompilationUnitRoot();
        var statements = Statements(root);
        var hostDeclaration = AppHostResource(hostType, hostService);
        var found = joined.Select(service => (Service: service, Statement: statements.FirstOrDefault(statement => AppHostResource(service.ProjectType, service.Service).IsMatch(statement.ToString()))))
            .Where(pair => pair.Statement is not null).Select(pair => (pair.Service, Statement: pair.Statement!)).ToList();
        var hostStatement = statements.FirstOrDefault(statement => statement is LocalDeclarationStatementSyntax && hostDeclaration.IsMatch(statement.ToString())) as LocalDeclarationStatementSyntax;
        if (found.Count == 0 && hostStatement is null)
        {
            return new TextEdit(text, null, steps);
        }

        // builder.AddProject<Projects.Store>("store")…; — nothing named it so far, and the modules' references do now.
        if (hostStatement is null && statements.OfType<ExpressionStatementSyntax>().FirstOrDefault(statement => hostDeclaration.IsMatch(statement.ToString()) && Chain(statement.Expression).Creation is not null) is { } unnamed)
        {
            var name = VariableFor(text, hostService);
            var named = Edit(text.Insert(unnamed.SpanStart, $"var {name} = "), joined, hostType, hostService, modules, endpoints, declaredEndpoints);
            named.Steps.Insert(0, $"the host's resource has a variable now, {name}");
            return named;
        }

        if (hostStatement is null)
        {
            return TextEdit.Refuse($"the AppHost has no resource for the host ({hostService}) to run the modules: adding one — its project, its endpoints, what it references — is the owner's");
        }

        var host = hostStatement;
        var hostVariable = host.Declaration.Variables[0].Identifier.ValueText;
        var initializer = host.Declaration.Variables[0].Initializer!.Value;
        var (hostCreation, hostCalls) = Chain(initializer);
        if (hostCreation is null)
        {
            return TextEdit.Refuse($"the host's resource ({hostVariable}) is not made by one Add…Project call with a chain on it: where the modules' references go is the owner's");
        }

        var variables = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (_, statement) in found)
        {
            if (statement is LocalDeclarationStatementSyntax local)
            {
                variables.Add(local.Declaration.Variables[0].Identifier.ValueText);
            }
        }

        // A joined service that waited for another: one process now, and the wait goes. The pilot on eShop: order-processor
        // waited for ordering-api, whose start runs the migrations, and asked the database before them.
        var resources = found.Where(pair => pair.Statement is LocalDeclarationStatementSyntax)
            .ToDictionary(pair => ((LocalDeclarationStatementSyntax)pair.Statement).Declaration.Variables[0].Identifier.ValueText, pair => pair.Service.Service, StringComparer.Ordinal);
        resources[hostVariable] = hostService;
        var waits = new List<string>();
        foreach (var call in root.DescendantNodes().OfType<InvocationExpressionSyntax>().Where(call => CallName(call) is "WaitFor" or "WaitForCompletion"))
        {
            var waiter = found.FirstOrDefault(pair => pair.Statement.Span.Contains(call.Span)).Service?.Service ?? (WaiterOf(call) is { } variable ? resources.GetValueOrDefault(variable) : null);
            if (waiter is not null && call.ArgumentList.Arguments is [{ Expression: IdentifierNameSyntax on }, ..] && resources.TryGetValue(on.Identifier.ValueText, out var awaited) && awaited != waiter)
            {
                waits.Add($"{waiter} waited for {awaited} ({CallText(call)}), and nothing waits now: they are one process — where {awaited}'s start does what {waiter} needs (its migrations), {waiter}'s hosted services may run before it: make them wait for it in the code");
            }
        }

        // Where the host's chain stands — its own statement, even when its declaration moves up to
        // where the first service's resource was.
        var standsAt = statements.IndexOf(host);

        // A resource declared after that place cannot be named there (CS0841), and one that waits for
        // or references a joined service — the host now — would make the host wait for it and it for
        // the host (simple-store's gateway): the host's resource does not get those.
        var later = statements.Skip(standsAt + 1).OfType<LocalDeclarationStatementSyntax>()
            .ToDictionary(local => local.Declaration.Variables[0].Identifier.ValueText, local => local, StringComparer.Ordinal);
        var circular = later.Where(pair => pair.Value.DescendantNodes().OfType<IdentifierNameSyntax>().Any(identifier => variables.Contains(identifier.Identifier.ValueText) || identifier.Identifier.ValueText == hostVariable))
            .Select(pair => pair.Key).ToHashSet(StringComparer.Ordinal);

        // What each service's resource was given, the host's resource is given: once, and not
        // itself or another joined service — they are one process now.
        var have = hostCalls.Select(call => Normal(CallText(call))).ToHashSet(StringComparer.Ordinal);
        var environmentKeys = hostCalls.Where(call => CallName(call) == "WithEnvironment").ToDictionary(call => call.ArgumentList.Arguments.FirstOrDefault()?.ToString() ?? "", call => Normal(CallText(call)), StringComparer.Ordinal);
        var carried = new List<string>();
        var deferred = new List<(string Variable, string Call)>();
        var selfNamed = new HashSet<string>(StringComparer.Ordinal);
        var ownCalls = hostCalls.Where(call => !Carried.Contains(CallName(call) ?? "") && !HostsOwn.IsMatch(CallName(call) ?? ""))
            .GroupBy(call => CallName(call)!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => (Owner: "the host", Text: Normal(CallText(group.First())), Shown: Regex.Replace(CallText(group.First()), @"\s+", " ")), StringComparer.Ordinal);
        var newLine = Markers.NewLineOf(text);
        foreach (var (service, statement) in found)
        {
            var expression = statement is LocalDeclarationStatementSyntax local ? local.Declaration.Variables[0].Initializer?.Value : (statement as ExpressionStatementSyntax)?.Expression;
            var (creation, calls) = expression is null ? (null, []) : Chain(expression);
            if (creation is null)
            {
                return TextEdit.Refuse($"{service.Service}'s resource is not made by one Add…Project call with a chain on it: what it gave the service is the owner's to move");
            }

            var left = new List<string>();
            foreach (var call in calls)
            {
                var name = CallName(call)!;
                var shown = Regex.Replace(CallText(call), @"\s+", " ");
                var names = call.ArgumentList.DescendantNodes().OfType<IdentifierNameSyntax>().Select(identifier => identifier.Identifier.ValueText).ToHashSet(StringComparer.Ordinal);

                // An endpoint or a health check is the host's own: its process serves at its endpoints.
                if (HostsOwn.IsMatch(name))
                {
                    left.Add($"{shown} (endpoints and health checks are the host's own)");
                    continue;
                }

                // A reference to another module — the host itself now — is a call in one process; what called it by
                // name calls the host (its variables of that name below).
                if (name != "WithEnvironment" && (names.Overlaps(variables) || names.Contains(hostVariable)))
                {
                    if (name == "WithReference" && call.ArgumentList.Arguments is [{ Expression: IdentifierNameSyntax { Identifier.ValueText: var target } }] && variables.Contains(target))
                    {
                        selfNamed.Add(target);
                    }

                    left.Add($"{shown} (a module's of the host now: one process)");
                    continue;
                }

                // A call of the resource's own (arcade's WithRelaxedLimits(), WithFastTimeouts() — environment by an
                // extension of the AppHost's) is the host's once; another module's of the same name and other
                // arguments is one process with two values — the owner's.
                if (!Carried.Contains(name))
                {
                    if (ownCalls.TryGetValue(name, out var before) && before.Text != Normal(CallText(call)))
                    {
                        return TextEdit.Refuse($"{service.Service}'s resource is given {shown}, and {before.Owner}'s resource {before.Shown}: one process gets one — which, or both on the host's resource, is the owner's");
                    }

                    ownCalls.TryAdd(name, (service.Service, Normal(CallText(call)), shown));
                }

                if (names.FirstOrDefault(later.ContainsKey) is { } declaredLater)
                {
                    // A reference — the service's calls to it by name — goes after its declaration, as a
                    // statement of its own (simple-store: web's and admin's API clients call
                    // https+http://gateway, and the host had no reference to it). A WaitFor stays out:
                    // the gateway waits for the host already, and each would wait for the other.
                    if (name == "WithReference" && !deferred.Any(item => item.Variable == declaredLater && Normal(item.Call) == Normal(CallText(call))))
                    {
                        deferred.Add((declaredLater, CallText(call).Trim()));
                        steps.Add($"the host's resource is given {service.Service}'s {Regex.Replace(CallText(call), @"\s+", " ")} after {declaredLater} is declared, a statement of its own, without WaitFor: {declaredLater} is declared after the host's resource{(circular.Contains(declaredLater) ? $" and references it — waiting, each would wait for the other" : "")}");
                    }
                    else if (name != "WithReference")
                    {
                        steps.Add($"the host's resource is not given {service.Service}'s {Regex.Replace(CallText(call), @"\s+", " ")}: {declaredLater} is declared after it{(circular.Contains(declaredLater) ? $", and {declaredLater} references the joined services — the host now: each would wait for the other" : "")}");
                    }

                    continue;
                }

                var written = CallText(call);
                if (name == "WithEnvironment")
                {
                    var key = call.ArgumentList.Arguments.FirstOrDefault()?.ToString() ?? "";

                    // The modules' list is the host's, written once below — never a service's carried.
                    if (key == "\"ASPNETCORE_HOSTINGSTARTUPASSEMBLIES\"")
                    {
                        continue;
                    }

                    if (environmentKeys.TryGetValue(key, out var other) && other != Normal(written))
                    {
                        return TextEdit.Refuse($"{service.Service}'s resource sets {key} to another value than the host's ({Regex.Replace(written, @"\s+", " ")}): one process has one value — which is the owner's");
                    }

                    environmentKeys[key] = Normal(written);
                }

                if (have.Add(Normal(written)))
                {
                    carried.Add(written.Trim());
                }
            }

            // Each call left, by its text: nothing goes unsaid.
            steps.Add($"{service.Service}'s resource removed{(left.Count > 0 ? $"; not given the host's resource: {string.Join("; ", left)}" : "")}");
        }

        // The host's resource made where the first service's was, when that is before its own.
        var index = statements.IndexOf(host);
        var first = found.Select(pair => statements.IndexOf(pair.Statement)).Where(position => position < index).DefaultIfEmpty(-1).Min();
        if (first >= 0)
        {
            var declaredBetween = statements.Skip(first).Take(index - first).OfType<LocalDeclarationStatementSyntax>()
                .SelectMany(local => local.Declaration.Variables.Select(variable => variable.Identifier.ValueText)).ToHashSet(StringComparer.Ordinal);
            if (hostCreation.DescendantNodes().OfType<IdentifierNameSyntax>().FirstOrDefault(identifier => declaredBetween.Contains(identifier.Identifier.ValueText)) is { } late)
            {
                return TextEdit.Refuse($"a service's resource is used before the host's is declared, and the host's is made with {late.Identifier.ValueText}, declared between them: the order of the AppHost's declarations is the owner's");
            }
        }

        var suffix = text[hostCreation.Span.End..initializer.Span.End];
        var chainIndent = Regex.Match(suffix, @"\n([ \t]+)\.") is { Success: true } indented ? indented.Groups[1].Value : SpanEdits.IndentAt(text, host.SpanStart) + "    ";
        var list = string.Join(";", modules);
        var environment = $".WithEnvironment(\"ASPNETCORE_HOSTINGSTARTUPASSEMBLIES\", \"{list}\")";
        var existing = Regex.Match(suffix, @"\.WithEnvironment\(\s*""ASPNETCORE_HOSTINGSTARTUPASSEMBLIES""\s*,\s*""[^""]*""\s*\)");

        // Or in another statement of the host's resource (eShop's `webApp.WithExternalHttpEndpoints()…`
        // chain): there, in place — a run again wrote a second one in the declaration's chain.
        var elsewhere = existing.Success
            ? null
            : Regex.Matches(text, @"\.WithEnvironment\(\s*""ASPNETCORE_HOSTINGSTARTUPASSEMBLIES""\s*,\s*""[^""]*""\s*\)").FirstOrDefault(match =>
                (match.Index < host.Span.Start || match.Index >= host.Span.End) &&
                found.All(pair => match.Index < pair.Statement.Span.Start || match.Index >= pair.Statement.Span.End));
        suffix = existing.Success ? suffix.Remove(existing.Index, existing.Length).Insert(existing.Index, environment) : elsewhere is not null ? suffix : suffix + $"{newLine}{chainIndent}{environment}";
        suffix += string.Concat(carried.Select(call => $"{newLine}{chainIndent}{call}"));
        steps.Add($"the host's resource {hostVariable}: ASPNETCORE_HOSTINGSTARTUPASSEMBLIES {list}{(carried.Count > 0 ? $"; given {string.Join(", ", carried.Select(call => Regex.Replace(call, @"\s+", " ")))}" : "")}");

        var edits = new List<(int, int, string)>();
        if (elsewhere is not null)
        {
            edits.Add((elsewhere.Index, elsewhere.Length, environment));
        }

        foreach (var (_, statement) in found)
        {
            var position = statements.IndexOf(statement);
            var (start, length) = SpanEdits.Lines(text, statement.Span);
            edits.Add((start, length, position == first ? $"{SpanEdits.IndentAt(text, statement.SpanStart)}var {hostVariable} = {hostCreation};{newLine}" : ""));
        }

        edits.Add(first >= 0
            ? (host.Span.Start, host.Span.Length, $"{hostVariable}{suffix};")
            : (hostCreation.Span.End, initializer.Span.End - hostCreation.Span.End, suffix));
        if (first >= 0)
        {
            steps.Add($"the host's resource {hostVariable} made where {found.OrderBy(pair => statements.IndexOf(pair.Statement)).First().Service.Service}'s was, its chain where it was: a use of a service's resource — the host's now — comes before it");
        }

        var edited = SpanEdits.Apply(text, edits);

        // A resource that referenced a joined service calls it by that service's name
        // (https+http://identity, a gateway's clusters): the reference becomes the host's, and the
        // name answers at the host — service discovery's variable for it, the host's endpoint.
        var serviceNames = found.Where(pair => pair.Statement is LocalDeclarationStatementSyntax)
            .ToDictionary(pair => ((LocalDeclarationStatementSyntax)pair.Statement).Declaration.Variables[0].Identifier.ValueText, pair => pair.Service.Service, StringComparer.Ordinal);
        var referenced = CSharpSyntaxTree.ParseText(edited).GetCompilationUnitRoot().DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Where(call => CallName(call) == "WithReference" && call.ArgumentList.Arguments is [{ Expression: IdentifierNameSyntax argument }] && serviceNames.ContainsKey(argument.Identifier.ValueText) &&
                Receiver(((MemberAccessExpressionSyntax)call.Expression).Expression) is { } receiver && !variables.Contains(receiver))
            .OrderByDescending(call => call.Span.End).ToList();
        foreach (var call in referenced)
        {
            var variable = ((IdentifierNameSyntax)call.ArgumentList.Arguments[0].Expression).Identifier.ValueText;
            var service = serviceNames[variable];
            var endpoint = endpoints?.GetValueOrDefault(service) ?? "http";
            var line = $"{newLine}{ChainIndent(edited, call)}";
            edited = edited.Insert(call.Span.End, string.Concat(ServiceVariables(service, variable, endpoint, declaredEndpoints).Select(added => line + added)));
            steps.Add($"{Receiver(((MemberAccessExpressionSyntax)call.Expression).Expression)} calls {service} by its name: services__{service}__http__0 is the host's endpoint" +
                      (endpoint == "http" ? string.Empty
                          : declaredEndpoints?.Contains(endpoint) == true ? $" \"http\", services__{service}__{endpoint}__0 its \"{endpoint}\" — HTTP/2 for {service}'s gRPC, made by Aspire of the host's Kestrel:Endpoints, as the AppHost gave {service} an endpoint \"{endpoint}\" of its own"
                          : $" \"{endpoint}\" — HTTP/2 for {service}'s gRPC, made by Aspire of the host's Kestrel:Endpoints") +
                      $"; services__{service}__https__0 its \"https\", where the host has one (the https launch profile) — https://{service} and https+http://{service} take it");
        }

        // Every use of a service's resource is the host's.
        var tree = CSharpSyntaxTree.ParseText(edited).GetCompilationUnitRoot();
        var renamed = tree.DescendantNodes().OfType<IdentifierNameSyntax>().Where(identifier => variables.Contains(identifier.Identifier.ValueText)).ToList();
        foreach (var use in renamed.Where(use => use.Parent is ArgumentSyntax).Select(use => use.Ancestors().OfType<InvocationExpressionSyntax>().First()).Distinct())
        {
            if (!Carried.Contains(CallName(use) ?? ""))
            {
                steps.Add($"{Regex.Replace(use.ToString(), @"\s+", " ")}: {string.Join(", ", use.ArgumentList.Arguments.Select(argument => argument.ToString()).Where(variables.Contains).Distinct(StringComparer.Ordinal))} is the host's {hostVariable} now");
            }
        }

        edited = tree.ReplaceTokens(renamed.Select(use => use.Identifier), (old, _) => SyntaxFactory.Identifier(old.LeadingTrivia, hostVariable, old.TrailingTrivia)).ToFullString();

        // The host's resource referencing or waiting for itself, a call given twice in a chain, a statement twice: gone.
        for (var round = 0; round < 200; round++)
        {
            tree = CSharpSyntaxTree.ParseText(edited).GetCompilationUnitRoot();
            var redundant = tree.DescendantNodes().OfType<InvocationExpressionSyntax>().FirstOrDefault(call =>
                CallName(call) is "WithReference" or "WaitFor" or "WaitForCompletion" && call.Expression is MemberAccessExpressionSyntax access &&
                ((call.ArgumentList.Arguments is [{ Expression: IdentifierNameSyntax argument }] && argument.Identifier.ValueText == hostVariable && Receiver(access.Expression) == hostVariable) ||
                 Chain(access.Expression).Calls.Any(earlier => Normal(CallText(earlier)) == Normal(CallText(call)))));
            if (redundant is not null)
            {
                // A reference of the host's resource to itself, said: arcade's dice.WithReference(dice) — services__arcade-game-dice__…,
                // dice's own address — went without a line.
                if (redundant.ArgumentList.Arguments is [{ Expression: IdentifierNameSyntax self }] && self.Identifier.ValueText == hostVariable &&
                    Receiver(((MemberAccessExpressionSyntax)redundant.Expression).Expression) == hostVariable)
                {
                    steps.Add($"{CallName(redundant)}({hostVariable}) on the host's resource taken out: a reference or wait of its own — a module that called itself by its name (its services__<name>__… variables) is the host, and gets them only where a line here says the host's resource calls it by name");
                }

                edited = WithoutCall(edited, redundant);
                continue;
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            var twice = Statements(tree).FirstOrDefault(statement => statement is ExpressionStatementSyntax && !seen.Add(Normal(statement.ToString())));
            if (twice is null)
            {
                break;
            }

            var (start, length) = SpanEdits.Lines(edited, twice.Span);
            edited = edited.Remove(start, length);
        }

        // The references to what is declared after the host's resource: after that declaration.
        foreach (var group in deferred.GroupBy(item => item.Variable, StringComparer.Ordinal))
        {
            tree = CSharpSyntaxTree.ParseText(edited).GetCompilationUnitRoot();
            if (Statements(tree).OfType<LocalDeclarationStatementSyntax>().FirstOrDefault(local => local.Declaration.Variables.Any(variable => variable.Identifier.ValueText == group.Key)) is { } declaration)
            {
                var indent = SpanEdits.IndentAt(edited, declaration.SpanStart);
                var end = edited.IndexOf('\n', declaration.Span.End) is var at and >= 0 ? at + 1 : edited.Length;
                edited = edited.Insert(end, string.Concat(group.Select(item => $"{indent}{hostVariable}{Regex.Replace(item.Call, @"\s+", " ")};{newLine}")));
            }
        }

        // A module that called another by its name (arcade's games call https+http://arcade-auth, and auth is a module of
        // the host now): the host calls itself there — the name's variables at the host's own endpoints, a statement
        // after the host's resource is made.
        var selfServices = found.Where(pair => pair.Statement is LocalDeclarationStatementSyntax local && selfNamed.Contains(local.Declaration.Variables[0].Identifier.ValueText))
            .Select(pair => pair.Service.Service).Distinct(StringComparer.Ordinal).ToList();
        if (selfServices.Count > 0)
        {
            tree = CSharpSyntaxTree.ParseText(edited).GetCompilationUnitRoot();
            var chain = Statements(tree).LastOrDefault(statement =>
                (statement is LocalDeclarationStatementSyntax local && local.Declaration.Variables.Any(variable => variable.Identifier.ValueText == hostVariable)) ||
                (statement is ExpressionStatementSyntax { Expression: InvocationExpressionSyntax invocation } && Receiver(invocation) == hostVariable && statement.ToString().Contains("ASPNETCORE_HOSTINGSTARTUPASSEMBLIES", StringComparison.Ordinal)));
            if (chain is not null)
            {
                var indent = SpanEdits.IndentAt(edited, chain.SpanStart);
                var end = edited.IndexOf('\n', chain.Span.End) is var at and >= 0 ? at + 1 : edited.Length;
                var calls = string.Concat(selfServices.SelectMany(service => ServiceVariables(service, hostVariable, endpoints?.GetValueOrDefault(service) ?? "http", declaredEndpoints))
                    .Select(added => $"{newLine}{indent}    {added}"));
                edited = edited.Insert(end, $"{indent}{hostVariable}{calls};{newLine}");
                steps.Add($"the host's resource {hostVariable} calls {string.Join(", ", selfServices)} by name — a module's that called another: {string.Join("; ", selfServices.Select(service => $"services__{service}__… at its own endpoint{(endpoints?.GetValueOrDefault(service) is { } named && named != "http" ? $" \"{named}\"" : string.Empty)}"))}");
            }
        }

        edited = WithoutWaitCycles(edited, hostVariable, steps);
        return new TextEdit(edited, null, steps) { Waits = waits };
    }

    /// <summary>The endpoint names an AppHost's code gives its resources itself: WithHttpEndpoint(name: "grpc"), WithEndpoint("grpc", …).</summary>
    internal static HashSet<string> DeclaredEndpoints(string code) =>
        Regex.Matches(code, @"\.With(?:Http|Https)?Endpoint\((?:[^()]|\([^()]*\))*?\bname\s*:\s*""(?<name>[^""]+)""|\.WithEndpoint\(\s*""(?<name>[^""]+)""")
            .Select(match => match.Groups["name"].Value).ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// What a service's name answers at on the host: services__&lt;service&gt;__http__0 at the endpoint, and for a gRPC
    /// module also services__&lt;service&gt;__&lt;endpoint&gt;__0 — what Aspire's reference to it had given, its gRPC clients
    /// reading the named one (arcade's services:arcade-auth:grpc).
    /// </summary>
    private static List<string> ServiceVariables(string service, string variable, string endpoint, IReadOnlySet<string>? declaredEndpoints = null) =>
    [
        // Where the AppHost made the gRPC endpoint a named one of its own (arcade's WithHttpEndpoint(name: "grpc")), its http was
        // another, HTTP/1.1 — services__arcade-auth__http__0, JWT's authority, went to the Http2 endpoint.
        $".WithEnvironment(\"services__{service}__http__0\", {variable}.GetEndpoint(\"{(declaredEndpoints?.Contains(endpoint) == true ? "http" : endpoint)}\"))",
        .. endpoint == "http" ? (string[])[] : [$".WithEnvironment(\"services__{service}__{endpoint}__0\", {variable}.GetEndpoint(\"{endpoint}\"))"],
        // And its https, where the host has one: eShop's storefront called https://basket-api, which with an http entry alone
        // fell back to DNS (basket-api:443 not found), and https+http://ordering-api took the http entry, which the host
        // redirected to https, dropping the Bearer token (the redo, 0.12). A callback, as the endpoint exists only under the
        // https launch profile.
        $".WithEnvironment(context => {{ if ({variable}.GetEndpoint(\"https\") is {{ Exists: true }} https) context.EnvironmentVariables[\"services__{service}__https__0\"] = https; }})",
    ];

    /// <summary>Where a call added to a chain goes on a line of its own: under the chain's other calls, or one step in from its statement.</summary>
    private static string ChainIndent(string text, InvocationExpressionSyntax call)
    {
        var statement = call.Ancestors().OfType<StatementSyntax>().First();
        return Regex.Match(statement.ToString(), @"\n([ \t]+)\.") is { Success: true } indented ? indented.Groups[1].Value : SpanEdits.IndentAt(text, statement.SpanStart) + "    ";
    }

    /// <summary>
    /// The host's resource waiting for a resource that waits for it — arcade's admin and promo waited for the seed's completion,
    /// and the seed for every game, dice the host now, in a foreach over the games' dictionary —: Aspire starts neither.
    /// The host's wait goes, and a line says so; the other's stays, as a resource declared after the host's
    /// does not get the host's waits either.
    /// </summary>
    private static string WithoutWaitCycles(string text, string hostVariable, List<string> steps)
    {
        for (var round = 0; round < 50; round++)
        {
            var tree = CSharpSyntaxTree.ParseText(text).GetCompilationUnitRoot();
            var waits = tree.DescendantNodes().OfType<InvocationExpressionSyntax>()
                .Where(call => CallName(call) is "WaitFor" or "WaitForCompletion" && call.ArgumentList.Arguments.Count > 0 && call.Expression is MemberAccessExpressionSyntax)
                .Select(call => (Call: call, Waiter: WaiterOf(call), On: call.ArgumentList.Arguments[0].Expression))
                .Where(wait => wait.Waiter is not null).ToList();

            // What stands for the host in a wait: its variable, or a foreach's variable over a collection made with it.
            bool IsHost(ExpressionSyntax on, SyntaxNode at)
            {
                if (on is IdentifierNameSyntax { Identifier.ValueText: var name })
                {
                    if (name == hostVariable)
                    {
                        return true;
                    }

                    foreach (var loop in at.Ancestors().OfType<ForEachVariableStatementSyntax>().Where(loop => loop.Variable.DescendantNodes().OfType<SingleVariableDesignationSyntax>().Any(designation => designation.Identifier.ValueText == name)))
                    {
                        if (MadeWithHost(loop.Expression))
                        {
                            return true;
                        }
                    }

                    foreach (var loop in at.Ancestors().OfType<ForEachStatementSyntax>().Where(loop => loop.Identifier.ValueText == name))
                    {
                        if (MadeWithHost(loop.Expression))
                        {
                            return true;
                        }
                    }
                }

                return false;
            }

            bool MadeWithHost(ExpressionSyntax collection)
            {
                var names = collection.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>().Select(identifier => identifier.Identifier.ValueText).ToHashSet(StringComparer.Ordinal);
                return names.Contains(hostVariable) || tree.DescendantNodes().OfType<VariableDeclaratorSyntax>()
                    .Any(declarator => names.Contains(declarator.Identifier.ValueText) && declarator.Initializer?.Value.DescendantNodes().OfType<IdentifierNameSyntax>().Any(identifier => identifier.Identifier.ValueText == hostVariable) == true);
            }

            var waitingForHost = waits.Where(wait => wait.Waiter != hostVariable && IsHost(wait.On, wait.Call)).Select(wait => wait.Waiter!).ToHashSet(StringComparer.Ordinal);
            var cycle = waits.FirstOrDefault(wait => wait.Waiter == hostVariable && wait.On is IdentifierNameSyntax { Identifier.ValueText: var other } && waitingForHost.Contains(other));
            if (cycle.Call is null)
            {
                return text;
            }

            steps.Add($"the host's resource does not {CallName(cycle.Call)}({cycle.On}): {cycle.On} waits for the host's resource — a module's now — and each would wait for the other; {cycle.On}'s wait stays");
            text = WithoutCall(text, cycle.Call);
        }

        return text;
    }

    /// <summary>
    /// A call taken out of its chain. When it was the statement's only call, nothing but a name would be left —
    /// arcade's promo.WaitForCompletion(seed) became "monolith;", which does not build (CS0201): the statement goes.
    /// </summary>
    private static string WithoutCall(string text, InvocationExpressionSyntax call)
    {
        var receiver = ((MemberAccessExpressionSyntax)call.Expression).Expression;
        if (call.Parent is ExpressionStatementSyntax statement && receiver is IdentifierNameSyntax or MemberAccessExpressionSyntax)
        {
            var (start, length) = SpanEdits.Lines(text, statement.Span);
            return text.Remove(start, length);
        }

        return text.Remove(receiver.Span.End, call.Span.End - receiver.Span.End);
    }

    /// <summary>
    /// The variable whose resource waits: the chain's receiver, the resource a local function is given and returns
    /// (arcade's WithLevelGenerator(admin, waitFor: false).WaitForCompletion(seed)), or the declared variable a chain initializes.
    /// </summary>
    private static string? WaiterOf(InvocationExpressionSyntax call)
    {
        var target = ((MemberAccessExpressionSyntax)call.Expression).Expression;
        while (target is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax inner })
        {
            target = inner.Expression;
        }

        if (target is InvocationExpressionSyntax { Expression: IdentifierNameSyntax function, ArgumentList.Arguments: [{ Expression: IdentifierNameSyntax given }, ..] } &&
            ReturnsItsFirstParameter(call.SyntaxTree.GetRoot(), function.Identifier.ValueText))
        {
            return given.Identifier.ValueText;
        }

        return Receiver(((MemberAccessExpressionSyntax)call.Expression).Expression) is { } receiver && receiver != "builder"
            ? receiver
            : call.Ancestors().OfType<VariableDeclaratorSyntax>().FirstOrDefault()?.Identifier.ValueText;
    }

    /// <summary>A local function of the file whose every return is its first parameter, or a chain of calls on it.</summary>
    private static bool ReturnsItsFirstParameter(SyntaxNode root, string name)
    {
        if (root.DescendantNodes().OfType<LocalFunctionStatementSyntax>().FirstOrDefault(function => function.Identifier.ValueText == name) is not { ParameterList.Parameters: [var first, ..] } local)
        {
            return false;
        }

        var parameter = first.Identifier.ValueText;
        bool Is(ExpressionSyntax? expression) => expression switch
        {
            ConditionalExpressionSyntax conditional => Is(conditional.WhenTrue) && Is(conditional.WhenFalse),
            ParenthesizedExpressionSyntax parenthesized => Is(parenthesized.Expression),
            null => false,
            _ => Receiver(expression) == parameter,
        };

        List<ExpressionSyntax?> returned = local.ExpressionBody is { } body
            ? [body.Expression]
            : local.Body is null ? [] : [.. local.Body.DescendantNodes(node => node is not LocalFunctionStatementSyntax and not AnonymousFunctionExpressionSyntax).OfType<ReturnStatementSyntax>().Select(statement => statement.Expression)];
        return returned.Count > 0 && returned.All(Is);
    }

    private static string Normal(string text) => Regex.Replace(text, @"\s+", "");

    private static List<StatementSyntax> Statements(CompilationUnitSyntax root)
    {
        var global = root.Members.OfType<GlobalStatementSyntax>().Select(statement => statement.Statement).ToList();
        if (global.Count > 0)
        {
            return global;
        }

        return root.DescendantNodes().OfType<MethodDeclarationSyntax>().FirstOrDefault(method => method.Identifier.ValueText == "Main")?.Body?.Statements.ToList() ?? [];
    }

    private static string? CallName(InvocationExpressionSyntax call) => (call.Expression as MemberAccessExpressionSyntax)?.Name.Identifier.ValueText;

    private static string CallText(InvocationExpressionSyntax call) => "." + ((MemberAccessExpressionSyntax)call.Expression).Name + call.ArgumentList;

    /// <summary>The identifier a chain starts from: webApp in webApp.WithX().WithY().</summary>
    private static string? Receiver(ExpressionSyntax expression)
    {
        while (true)
        {
            switch (expression)
            {
                case IdentifierNameSyntax identifier:
                    return identifier.Identifier.ValueText;
                case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access }:
                    expression = access.Expression;
                    break;
                case MemberAccessExpressionSyntax access:
                    expression = access.Expression;
                    break;
                default:
                    return null;
            }
        }
    }

    /// <summary>An Add…Project call and the calls chained on it, in order; for a chain on a variable, its calls and no creation.</summary>
    private static (InvocationExpressionSyntax? Creation, List<InvocationExpressionSyntax> Calls) Chain(ExpressionSyntax expression)
    {
        var calls = new List<InvocationExpressionSyntax>();
        while (expression is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access } invocation)
        {
            if (Regex.IsMatch(access.Name.Identifier.ValueText, @"^Add\w*Project"))
            {
                return (invocation, calls);
            }

            calls.Insert(0, invocation);
            expression = access.Expression;
        }

        return (null, calls);
    }
}
