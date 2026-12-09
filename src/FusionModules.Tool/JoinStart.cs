using System.Globalization;
using System.Text.RegularExpressions;
using FusionModules.Tool.Probe;

namespace FusionModules.Tool;

/// <summary>
/// Part of <see cref="Joiner"/>: a host that does not start, or a build error without a place, named at
/// the place of its cause — the registrations that collide, the line that adds a missing file, the
/// first frame of the solution's own code — each with one instruction.
/// </summary>
internal sealed partial class Joiner
{
    /// <summary>Every module joined in this run, before and now: where causes are looked for.</summary>
    private IReadOnlyList<(HostInfo Host, ProjectInfo Project)> joining = [];

    /// <summary>The modules of this run, for a test that calls one step.</summary>
    internal IReadOnlyList<(HostInfo Host, ProjectInfo Project)> Joining
    {
        get => joining;
        set => joining = value;
    }

    private List<string> ModuleDirectories(string? text = null) =>
        [.. joining.Where(module => text is null || Regex.IsMatch(text, $@"(?<![\w.]){Regex.Escape(module.Project.AssemblyName ?? module.Project.Name)}(?![\w.])"))
            .Select(module => Path.GetDirectoryName(Path.Combine(root, module.Project.Path))!)];

    /// <summary>Why the host did not start, at the places of its cause; false when nothing was placed.</summary>
    internal void StartProblems(ProbeError error, string copy, string hostPath)
    {
        var message = error.Message.Replace(copy, root, StringComparison.OrdinalIgnoreCase);
        var detail = (error.Detail ?? string.Empty).Replace(copy, root, StringComparison.OrdinalIgnoreCase);
        var first = message.Split('\n')[0].Trim();

        // FusionModules' startup check: two modules register one service otherwise — both registrations.
        if (message.Contains("register the same service", StringComparison.Ordinal))
        {
            var placed = false;
            foreach (var (type, registrations) in CollisionsOf(message))
            {
                foreach (var registration in registrations)
                {
                    // One method of the solution's, called by each module with its own values (mgms'
                    // AddFairRounds(game)): at the module's call and at the line that registers it.
                    if (OwnValues().Match(registration) is { Success: true } own)
                    {
                        placed |= OwnValuesProblems(type, registration, own, hostPath);
                        continue;
                    }

                    // The line that registers it, not any that names the type (mgms' `registered here` on a
                    // parameter); none in the module's code — a package's method makes it, a ready object in
                    // each module (MassTransit's outbox and agent registrations under AddEntityFrameworkOutbox).
                    // A shared library's line is the solution's code too: there, it can be keyed.
                    var written = RegistrationPlace(ShortType(type), ModuleDirectories(registration)) ?? RegistrationPlace(ShortType(type), [root]);
                    var place = written ?? ModuleClassPlace(ModuleDirectories(registration));
                    if (place is null)
                    {
                        continue;
                    }

                    placed = true;
                    if (written is null)
                    {
                        Problem("start", place.File, $"the host does not start: {type} is registered by a package's method this module calls ({registration.Trim()}), a ready object in each module — no line of the solution registers it —, and by another module otherwise; one host resolves only the last registration", "service-collision", place.Line,
                            doing: $"Make {type} listed under {AllowedCollisionsKey} in {AllowedCollisionsFile(hostPath, type)}; then run join again.");
                        continue;
                    }

                    Problem("start", place.File, $"the host does not start: {type} is registered here ({registration.Trim()}) and by another module otherwise; one host resolves only the last registration", "service-collision", place.Line,
                        doing: $"Make each module resolve its own {ShortType(type)} in the host; then run join again.");
                }
            }

            if (placed)
            {
                return;
            }
        }

        // A file the configuration adds that the host's folder has not: the line that adds it.
        if (MissingFile().Match(message) is { Success: true } missing)
        {
            var name = Path.GetFileName(missing.Groups["file"].Value);
            if (Find(name, [.. ModuleDirectories(), Path.GetDirectoryName(hostPath)!]) is { } adds)
            {
                Problem("start", adds.File, $"the host does not start: {first}", "missing-file", adds.Line,
                    doing: $"Make {name} found from the host's folder ({Relative(Path.GetDirectoryName(hostPath)!)}); then run join again.");
                return;
            }
        }

        // "… may only be called once per container" (MassTransit's AddMassTransit, a bus one process has
        // one of): the solution's method that calls it is called by more than one module — each call.
        if (first.Contains("once per container", StringComparison.OrdinalIgnoreCase) || first.Contains("only be called once", StringComparison.OrdinalIgnoreCase))
        {
            var method = Frame().Matches(detail + "\n" + message).Select(frame => EnclosingMethod(frame.Groups["path"].Value.Trim(), int.Parse(frame.Groups["line"].Value, CultureInfo.InvariantCulture)))
                .FirstOrDefault(name => name is not null);
            var calls = method is null ? [] : Calls(method, [root]);
            if (calls.Count > 1)
            {
                var doing = $"Make {method} called once in the process, for every module's consumers; then run join again.";
                foreach (var call in calls.Select(OnDisk).Distinct())
                {
                    Problem("start", call.File, $"the host does not start: {first} — {method} is called here and {(calls.Count - 1).ToString(CultureInfo.InvariantCulture)} more time(s) in one process", "once-per-process", call.Line, doing: doing);
                }

                return;
            }
        }

        // Two modules register one authentication scheme (eShop's WebApp and WebhookClient, "Scheme already
        // exists: Cookies", round 4, 1.7): every registration of it, not the blank line before app.Run().
        if (Regex.Match(first, @"Scheme already exists: (?<scheme>\S+)") is { Success: true } scheme && SchemePlaces(scheme.Groups["scheme"].Value.TrimEnd('.')) is { Count: > 1 } schemes)
        {
            var name = scheme.Groups["scheme"].Value.TrimEnd('.');
            foreach (var place in schemes)
            {
                var others = string.Join(", ", schemes.Where(other => other != place).Select(other => $"{other.File}:{other.Line.ToString(CultureInfo.InvariantCulture)}"));
                Problem("start", place.File, $"the host does not start: {first} — the scheme {name} is registered here and at {others}: one host has one scheme of a name, and each module registers its own", "auth-scheme", place.Line,
                    doing: $"Give each module's scheme {name} a name of its own, here and wherever the module names it; then run join again.");
            }

            return;
        }

        // Two gRPC clients of one type name (AddGrpcClient<T> names its client by T's name, without the namespace):
        // every unnamed AddGrpcClient of a name more than one line registers, at once — progcoder's start named the
        // first of ten, in five libraries (round 5, 2.4).
        if (GrpcClientName().Match(first) is { Success: true })
        {
            var groups = UnnamedGrpcClients().Where(group => group.Value.Count > 1).ToList();
            foreach (var (name, places) in groups)
            {
                foreach (var place in places)
                {
                    var others = string.Join(", ", places.Where(other => other != place).Select(other => $"{other.File}:{other.Line.ToString(CultureInfo.InvariantCulture)}"));
                    // The exception names the first name only: at another name's lines it is that name's, said so (progcoder 7,
                    // round 6, 2.7: the Discount clients' lines quoted 'CatalogGrpcClient').
                    var thrown = GrpcClientName().Match(first).Value.EndsWith($"'{name}'", StringComparison.Ordinal)
                        ? first
                        : $"the gRPC client factory already has a registered client with the name '{name}' (the start threw at the first such name; this one is the same)";
                    Problem("start", place.File, $"the host does not start: {thrown} — AddGrpcClient names its client by the type's name, '{name}', here and at {others}: one host has one client of a name", "grpc-client-name", place.Line,
                        doing: "Give each of these clients a name of its own, here and where the code asks the factory for it; then run join again.");
                }
            }

            if (groups.Count > 0)
            {
                return;
            }
        }

        // The first frame of the solution's own code: the module that threw.
        foreach (Match frame in Frame().Matches(detail + "\n" + message))
        {
            var file = frame.Groups["path"].Value.Trim();
            if (SourceCopy.Relative(root, file) is { } relative && !string.Equals(Path.GetFullPath(file), Path.Combine(Path.GetDirectoryName(hostPath)!, "Program.cs"), StringComparison.OrdinalIgnoreCase))
            {
                Problem("start", relative.Replace('\\', '/'), $"the host does not start: {first}", "start", int.Parse(frame.Groups["line"].Value, CultureInfo.InvariantCulture),
                    doing: "Make this line work in the joined host; then run join again.");
                return;
            }
        }

        // A lambda of the host's program — "<<Main>$>b__4" — that join moved from a service's program: that statement's line
        // (ms-sample 4, round 6, 3.4: the problem stood at UseModuleRouting of a host file the tree has not, the AddPolicy
        // at OrderService/Program.cs:37).
        if (MovedLambda(detail + "\n" + message, copy, hostPath) is { } moved)
        {
            var colon = moved.LastIndexOf(':');
            Problem("start", moved[..colon], $"the host does not start: {first} — in a lambda of this statement, which join moved into the host's program{(error.Hint is { } said ? $" ({said})" : string.Empty)}", "start", int.Parse(moved[(colon + 1)..], CultureInfo.InvariantCulture),
                doing: "Make this statement work in the joined host; then run join again.");
            return;
        }

        // Nothing of the solution's own in the trace: the host's program, where it builds the application.
        var program = HostProgramPlace(hostPath);
        Problem("start", program.File, $"the host does not start: {first}{(error.Hint is { } hint ? $" ({hint})" : string.Empty)}", "start", program.Line,
            doing: $"Make the joined host start (join's copy of it: {Path.Combine(copy, Path.GetRelativePath(root, hostPath)).Replace('\\', '/')}); then run join again.");
    }

    /// <summary>
    /// The service's statement whose lambda threw in the host's program: the compiler numbers a method's lambdas in the
    /// order they stand, so "&lt;&lt;Main&gt;$&gt;b__N" is the N-th lambda of the top-level statements in the copy's program,
    /// and its line is one join moved from a service's program — its origin. Null where any step is unknown.
    /// </summary>
    private string? MovedLambda(string trace, string copy, string hostPath)
    {
        if (Regex.Match(trace, @"<<Main>\$>b__(?<ordinal>\d+)") is not { Success: true } match)
        {
            return null;
        }

        var program = Path.Combine(copy, Path.GetRelativePath(root, Path.GetDirectoryName(hostPath)!), "Program.cs");
        if (!Files.Exists(program))
        {
            return null;
        }

        var unit = Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(Files.ReadAllText(program)).GetRoot() as Microsoft.CodeAnalysis.CSharp.Syntax.CompilationUnitSyntax;
        if (unit is null)
        {
            return null;
        }

        var lambdas = unit.Members.OfType<Microsoft.CodeAnalysis.CSharp.Syntax.GlobalStatementSyntax>()
            .SelectMany(statement => statement.DescendantNodes(node => node is not Microsoft.CodeAnalysis.CSharp.Syntax.LocalFunctionStatementSyntax).OfType<Microsoft.CodeAnalysis.CSharp.Syntax.AnonymousFunctionExpressionSyntax>())
            .ToList();
        var ordinal = int.Parse(match.Groups["ordinal"].Value, CultureInfo.InvariantCulture);
        if (ordinal >= lambdas.Count)
        {
            return null;
        }

        var line = lambdas[ordinal].GetLocation().GetLineSpan().StartLinePosition.Line + 1;
        return hostOrigins.TryGetValue(line, out var origin) && !origin.Origin.StartsWith("join:", StringComparison.Ordinal) ? origin.Origin : null;
    }

    /// <summary>
    /// The lines of the modules' and the host's code that register an authentication scheme of this
    /// name: by its literal, its handler's default constant, or the handler's method without a name
    /// (AddCookie() is "Cookies"). Tests' code aside.
    /// </summary>
    private List<CardPlace> SchemePlaces(string scheme)
    {
        var (method, constant) = scheme switch
        {
            "Cookies" => ("AddCookie", "CookieAuthenticationDefaults.AuthenticationScheme"),
            "Bearer" => ("AddJwtBearer", "JwtBearerDefaults.AuthenticationScheme"),
            "OpenIdConnect" => ("AddOpenIdConnect", "OpenIdConnectDefaults.AuthenticationScheme"),
            _ => ((string?)null, (string?)null),
        };
        var places = new List<CardPlace>();
        foreach (var file in SourceTree.Files([root]))
        {
            if (InTests(file))
            {
                continue;
            }

            var lines = Files.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                if (line.TrimStart().StartsWith("//", StringComparison.Ordinal) || !Regex.IsMatch(line, @"\.Add\w*\s*(<[^>]*>)?\s*\("))
                {
                    continue;
                }

                if (Regex.IsMatch(line, @"\.Add\w*\s*(<[^>]*>)?\s*\(\s*""" + Regex.Escape(scheme) + @"""") ||
                    (constant is not null && Regex.IsMatch(line, @"\.Add\w*\s*(<[^>]*>)?\s*\(\s*" + Regex.Escape(constant))) ||
                    (method is not null && Regex.IsMatch(line, $@"\.{method}\s*\(\s*(\)|\w+\s*=>|\(\s*\w*\s*\)\s*=>|$)")))
                {
                    places.Add(new CardPlace { File = Relative(file), Line = i + 1, Quote = line.Trim() });
                }
            }
        }

        return places;
    }

    /// <summary>The method of the solution's own code a line is in: its name; null outside the solution or a method.</summary>
    private string? EnclosingMethod(string file, int line)
    {
        if (SourceCopy.Relative(root, file) is null || !Files.Exists(file))
        {
            return null;
        }

        var tree = Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(Files.ReadAllText(file));
        var lines = tree.GetText().Lines;
        if (line < 1 || line > lines.Count)
        {
            return null;
        }

        return tree.GetRoot().FindToken(lines[line - 1].Start).Parent?.AncestorsAndSelf()
            .OfType<Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax>().FirstOrDefault()?.Identifier.ValueText;
    }

    /// <summary>
    /// A place in the user's tree: a line of the host's program that join moved there is the service's
    /// line it came from — the host's program is not on disk before join writes (run-aspnetcore's
    /// "src/ModulesHost/Program.cs(19,1)" at code 2).
    /// </summary>
    private (string File, int Line) OnDisk(CardPlace place)
    {
        var hostProgram = Relative(Path.Combine(Path.GetDirectoryName(Path.Combine(root, report.Host))!, "Program.cs"));
        if (string.Equals(place.File, hostProgram, StringComparison.OrdinalIgnoreCase) && hostOrigins.TryGetValue(place.Line, out var origin) &&
            origin.Origin.LastIndexOf(':') is var colon and > 0 && int.TryParse(origin.Origin[(colon + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var line))
        {
            return (origin.Origin[..colon], line);
        }

        return (place.File, place.Line);
    }

    /// <summary>The solution's AddGrpcClient&lt;T&gt; calls without a name of their own, by the name each gives its client: T's, without the namespace. Tests aside.</summary>
    private SortedDictionary<string, List<CardPlace>> UnnamedGrpcClients()
    {
        var clients = new SortedDictionary<string, List<CardPlace>>(StringComparer.Ordinal);
        foreach (var file in SourceTree.Files([root]))
        {
            if (InTests(file))
            {
                continue;
            }

            var lines = Files.ReadAllLines(file);
            for (var index = 0; index < lines.Length; index++)
            {
                if (lines[index].TrimStart().StartsWith("//", StringComparison.Ordinal) || UnnamedGrpcClient().Match(lines[index]) is not { Success: true } call)
                {
                    continue;
                }

                var name = call.Groups["type"].Value.Split('.', '+')[^1];
                (clients.TryGetValue(name, out var places) ? places : clients[name] = []).Add(new CardPlace { File = Relative(file), Line = index + 1, Quote = lines[index].Trim() });
            }
        }

        return clients;
    }

    [GeneratedRegex(@"already has a registered client with the name '[^']+'")]
    private static partial Regex GrpcClientName();

    [GeneratedRegex(@"\.AddGrpcClient\s*<\s*(?<type>[\w.+]+)\s*>\s*\(\s*(?!"")", RegexOptions.ExplicitCapture)]
    private static partial Regex UnnamedGrpcClient();

    /// <summary>Whether a file of the solution is under a folder of tests: one whose name ends in "Tests".</summary>
    private bool InTests(string file) =>
        Path.GetRelativePath(root, file).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(part => part.EndsWith("Tests", StringComparison.OrdinalIgnoreCase));

    /// <summary>The lines of these directories' C# that call a method by name.</summary>
    private List<CardPlace> Calls(string method, IReadOnlyList<string> directories)
    {
        var pattern = new Regex($@"\.\s*{Regex.Escape(method)}\s*\(");
        var calls = new List<CardPlace>();
        foreach (var file in directories.SelectMany(directory => SourceTree.Files(directory, "*.cs")).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var lines = Files.ReadAllLines(file);
            for (var index = 0; index < lines.Length; index++)
            {
                if (pattern.IsMatch(lines[index]) && !lines[index].TrimStart().StartsWith("//", StringComparison.Ordinal))
                {
                    calls.Add(new CardPlace { File = Relative(file), Line = index + 1, Quote = lines[index].Trim() });
                }
            }
        }

        return calls;
    }

    /// <summary>The service types and the modules' registrations of FusionModules' collision message.</summary>
    private static List<(string Type, List<string> Registrations)> CollisionsOf(string message)
    {
        var collisions = new List<(string, List<string>)>();
        foreach (var line in message.Split('\n').Select(line => line.TrimEnd('\r')))
        {
            if (line.StartsWith("    ", StringComparison.Ordinal) && collisions.Count > 0)
            {
                collisions[^1].Item2.Add(line.Trim());
            }
            else if (line.StartsWith("  ", StringComparison.Ordinal) && line.Trim().Length > 0)
            {
                collisions.Add((line.Trim().Split(' ')[0], []));
            }
        }

        return collisions;
    }

    /// <summary>
    /// A build error without a place — MOD0014 and MOD0017 are reported for the whole build — at the
    /// places of what it names: each module's registration of the service, each module's mapping of the
    /// table. Empty when none is found.
    /// </summary>
    private List<Problem> Placed(string stage, string code, string message)
    {
        var named = Quoted().Match(message) is { Success: true } quote ? quote.Groups["name"].Value : null;
        if (named is null || code is not ("MOD0014" or "MOD0017"))
        {
            return [];
        }

        var needle = code == "MOD0014" ? ShortType(named) : named;
        var problems = new List<Problem>();
        foreach (var directory in ModuleDirectories())
        {
            if (((code == "MOD0014" ? RegistrationPlace(needle, [directory]) : null) ?? Find(needle, [directory])) is { } place)
            {
                problems.Add(new Problem(stage, place.File, place.Line, null, code, message,
                    code == "MOD0014"
                        ? $"Register {needle} keyed by the module (AddKeyed…) and resolve it so in the module's own code, or let one module own it; then run join again."
                        : $"Let one module map {needle} — the one that names the table — and the others reach its data through that module; then run join again."));
            }
        }

        return problems;
    }

    private const string AllowedCollisionsKey = "FusionModules:AllowedServiceCollisions";

    /// <summary>
    /// Where the allowance goes, and as what: the host's appsettings.json, or — while join makes the
    /// host — the appsettings.json of each module (run-aspnetcore D5: the first module's file was
    /// Basket's, which was no party to ICarterModule, and the check read the parties'), join taking the
    /// key into the host's; a list of type names.
    /// </summary>
    private string AllowedCollisionsFile(string hostPath, string type)
    {
        var host = Path.Combine(Path.GetDirectoryName(hostPath)!, "appsettings.json");
        var shape = $" as a list of type names — \"FusionModules\": {{ \"AllowedServiceCollisions\": [ \"{type}\" ] }}";
        var parties = joining.ToList();
        return File.Exists(host) || parties.Count == 0
            ? Relative(host) + shape
            : $"{Relative(host)} (made by join: put it now in {string.Join(" and ", parties.Select(module => Relative(Path.Combine(Path.GetDirectoryName(Path.Combine(root, module.Project.Path))!, "appsettings.json"))))}, and join takes it into the host's){shape}";
    }

    /// <summary>The first line of these directories that registers the type: it and a call that adds or registers, not any line that names it.</summary>
    private CardPlace? RegistrationPlace(string type, IReadOnlyList<string> directories)
    {
        var pattern = new Regex($@"(?<![\w.]){Regex.Escape(type)}(?!\w)");
        foreach (var file in ReadSources(directories))
        {
            var lines = ReadLines(file);
            for (var index = 0; index < lines.Length; index++)
            {
                if (pattern.IsMatch(lines[index]) && !lines[index].TrimStart().StartsWith("//", StringComparison.Ordinal) && RegisteringCall().IsMatch(lines[index]))
                {
                    return new CardPlace { File = Relative(file), Line = index + 1, Quote = lines[index].Trim() };
                }
            }
        }

        return null;
    }

    /// <summary>
    /// The C# files of these directories, the programs join has taken out in memory with them: the
    /// collisions are found after the programs step, and AddCarter() in a program stood at (1,1)
    /// (run-aspnetcore D8, progcoder 13; round 4, 3.1).
    /// </summary>
    private IEnumerable<string> ReadSources(IReadOnlyList<string> directories) =>
        directories.SelectMany(directory => SourceTree.Files(directory, "*.cs")
                .Concat(programTexts.Keys.Where(file => string.Equals(Path.GetDirectoryName(file), Path.GetFullPath(directory), StringComparison.OrdinalIgnoreCase))))
            .Distinct(StringComparer.OrdinalIgnoreCase);

    /// <summary>A file's lines: a program join took out as join read it, else as the run holds it.</summary>
    private string[] ReadLines(string file) =>
        programTexts.TryGetValue(Path.GetFullPath(file), out var read) && !Files.Exists(file) ? read.Split('\n').Select(line => line.TrimEnd('\r')).ToArray() : Files.ReadAllLines(file);

    /// <summary>The first line of these directories that calls an Add… method named by the type's first word: ICarterModule's AddCarter().</summary>
    private CardPlace? RegisteringCallOf(string type, IReadOnlyList<string> directories)
    {
        var word = Regex.Match(type.Split('<')[0], "^I?(?<word>[A-Z][a-z0-9]+)") is { Success: true } first ? first.Groups["word"].Value : null;
        if (word is null)
        {
            return null;
        }

        var pattern = new Regex($@"\.Add\w*{Regex.Escape(word)}\w*\s*[<(]");
        foreach (var file in ReadSources(directories))
        {
            var lines = ReadLines(file);
            for (var index = 0; index < lines.Length; index++)
            {
                if (pattern.IsMatch(lines[index]) && !lines[index].TrimStart().StartsWith("//", StringComparison.Ordinal))
                {
                    return new CardPlace { File = Relative(file), Line = index + 1, Quote = lines[index].Trim() };
                }
            }
        }

        return null;
    }

    [GeneratedRegex(@"\b(?:Try)?Add\w*\s*[<(]|\bRegister\w*\s*[<(]|\bReplace\w*\s*[<(]|\bServiceDescriptor\.")]
    private static partial Regex RegisteringCall();

    /// <summary>
    /// A singleton each module's call of one method of the solution's makes with its own values: a
    /// problem at the module's call — the method, or a method of the solution's that leads there — and
    /// one at the line that registers it. False when neither is found.
    /// </summary>
    private bool OwnValuesProblems(string type, string registration, Match own, string hostPath)
    {
        var sources = SourceTree.Files(root, "*.cs").ToList();
        var method = own.Groups["method"].Success ? own.Groups["method"].Value : null;
        var registered = method is not null ? CallSites.Declaration(sources, method, Relative) : RegistrationPlace(own.Groups["type"].Value, [root]);
        var names = new HashSet<string>(StringComparer.Ordinal);
        if (method is not null)
        {
            names.Add(method);
        }
        else if (registered is not null && CallSites.Enclosing(Path.Combine(root, registered.File), registered.Line) is { } enclosing)
        {
            names.Add(enclosing);
        }

        var call = CallSites.CallerIn(ModuleDirectories(registration), sources, names, Relative, out _);
        var values = own.Groups["values"].Value;
        var doing = $"Make each module resolve its own {ShortType(type)}, with its own values, in the host; then run join again.";
        foreach (var place in new[] { call, registered }.OfType<CardPlace>().DistinctBy(place => $"{place.File}:{place.Line}", StringComparer.Ordinal))
        {
            Problem("start", place.File,
                $"the host does not start: {type} is each module's singleton, made by {(method is not null ? method : "the solution's code")} with the module's own values ({own.Groups["module"].Value}: {values}) and by another module with others; one host keeps the last one",
                "service-collision", place.Line, doing: doing);
        }

        return call is not null || registered is not null;
    }

    [GeneratedRegex(@"^(?<module>[^:]+): (?:factory in (?<method>\w+)|(?<type>[\w.]+)) \((?<values>[^()]*=[^()]*)\)$")]
    private static partial Regex OwnValues();

    [GeneratedRegex(@"configuration file '(?<file>[^']+)' was not found")]
    private static partial Regex MissingFile();

    [GeneratedRegex(@" in (?<path>(?:[A-Za-z]:\\|/)[^:\r\n]+?):line (?<line>\d+)")]
    private static partial Regex Frame();

    [GeneratedRegex(@"'(?<name>[^']+)'")]
    private static partial Regex Quoted();
}
