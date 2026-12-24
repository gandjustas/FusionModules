using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FusionModules.Tool;

/// <summary>
/// Part of <see cref="Joiner"/>: step 5, what convert left in the services' programs into the host's —
/// registrations before its Build(), the pipeline before its Run, what follows Run after it — each
/// once; then the services' programs gone. What cannot move is a problem at its place.
/// </summary>
internal sealed partial class Joiner
{
    /// <summary>The usings join added to the host's program: the fix loop takes out those the program does not use.</summary>
    private readonly HashSet<string> addedUsings = new(StringComparer.Ordinal);

    /// <summary>The lines of the host's program that came from a service's, with where from: a build error there says so.</summary>
    private readonly SortedDictionary<int, (string Origin, string Into)> hostOrigins = [];

    /// <summary>The host's program's lines from a service's, with where from and where a build error's Do sends them.</summary>
    internal IReadOnlyDictionary<int, (string Origin, string Into)> HostOrigins => hostOrigins;

    /// <summary>One statement to move: its text as the host writes it, where it came from, and its section.</summary>
    private sealed record Moved(string Text, string Origin, string Normalized, string Into = "");

    /// <summary>
    /// A program's text as join reads it: a builder a method of the solution's makes, with that
    /// method's body in place of the call where that is mechanical (<see cref="OwnBuilder"/>), a note;
    /// a problem at the call where it is not, <paramref name="refused"/> set.
    /// </summary>
    private string OwnBuilderText(string program, out bool refused)
    {
        var inlined = OwnBuilder.Inline(Files.ReadAllText(program), () => SourceTree.Files(root, "*.cs"));
        refused = inlined.Refused is not null;
        if (inlined.Refused is { } why)
        {
            Problem("program", Relative(program), why.Why, "program", inlined.Line, doing: why.Do);
        }
        else if (inlined.Note is { } note)
        {
            Report.Notes.Add($"{Relative(program)}: {note}");
        }

        return inlined.Text;
    }

    /// <summary>
    /// The services' programs into the host's, in the overlay; the services' Program.cs deleted, their
    /// types of their own kept in a file of the service. False, with the places, when a program is
    /// not one join reads, or two programs call one method of the solution's own with other arguments.
    /// </summary>
    internal bool Programs(string hostPath, IReadOnlyList<(HostInfo Host, ProjectInfo Project)> modules)
    {
        var hostProgram = Path.Combine(Path.GetDirectoryName(hostPath)!, "Program.cs");
        if (!Files.Exists(hostProgram))
        {
            Problem("program", Relative(hostPath), "the host has no Program.cs beside its project: join moves the services' statements into the host's top-level program", "program", 1,
                doing: "Give the host a Program.cs of top-level statements; then run join again.");
            return false;
        }

        // A builder a method of the solution's makes (mgms' MinigmzHost.CreateBuilder): its body in place
        // of the call where that is mechanical, else a problem that says what to write.
        var hostText = OwnBuilderText(hostProgram, out var hostRefused);
        if (hostRefused)
        {
            return false;
        }

        var (host, hostLine, hostWhy) = ProgramParts.Parse(hostProgram, hostText);
        if (host is null)
        {
            Problem("program", Relative(hostProgram), hostWhy!.Value.Why, "program", hostLine, doing: hostWhy.Value.Do);
            return false;
        }

        var own = OwnExtensionMethods();
        var bodies = OwnMethodCalls();
        var hostStatements = host.Root.Members.OfType<GlobalStatementSyntax>().Select(global => global.Statement).ToList();
        var hostReach = Reach(hostPath);

        // What the host's own code declares: not the modules' — the host references them under an alias, and names none of their types.
        var moduleDirectories = modules.Concat(joining).Select(module => Path.GetDirectoryName(Path.GetFullPath(Path.Combine(root, module.Project.Path)))!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var hostOwnReach = hostReach.Where(directory => !moduleDirectories.Contains(Path.GetFullPath(directory))).ToList();
        var seen = hostStatements.Select(statement => Normalize(statement.ToString()) + Identity(statement, hostReach)).ToHashSet(StringComparer.Ordinal);
        var called = hostStatements.Select(ProgramParts.Called).OfType<string>().ToHashSet(StringComparer.Ordinal);

        // What the host's blocks make already — `if (app.Environment.IsDevelopment()) { app.MapOpenApi(); }` —:
        // a service's block of the same statements adds none of them twice (MultiShop's second MapOpenApi).
        var inBlocks = hostStatements.OfType<IfStatementSyntax>().Where(branch => branch.Else is null && branch.Statement is BlockSyntax)
            .SelectMany(branch => ((BlockSyntax)branch.Statement).Statements.Select(inner => $"{Normalize(branch.Condition.ToString())}\u0002{Normalize(inner.ToString())}"))
            .ToHashSet(StringComparer.Ordinal);
        var locals = Declared(hostStatements).ToHashSet(StringComparer.Ordinal);

        // The host's locals by the name each program wrote, with the name each has in the host, its value and its place: a program's
        // declaration of the same value — the same text, the same methods — is that local, not a renamed second (eShop's
        // withApiVersioning in three programs; 0.12's trial).
        var declaredAs = new Dictionary<string, List<(string Name, string Value, string Origin)>>(StringComparer.Ordinal);
        void Declares(LocalDeclarationStatementSyntax declaration, IReadOnlyDictionary<string, string> renamed, IReadOnlyList<string> reached, string origin)
        {
            if (declaration.Declaration.Variables is [{ Initializer.Value: { } value } variable])
            {
                var name = variable.Identifier.ValueText;
                (declaredAs.TryGetValue(name, out var all) ? all : declaredAs[name] = []).Add((renamed.GetValueOrDefault(name) ?? name, Normalize(Renamed(value, renamed)) + Identity(declaration, reached), origin));
            }
        }

        foreach (var declaration in hostStatements.OfType<LocalDeclarationStatementSyntax>())
        {
            Declares(declaration, new Dictionary<string, string>(StringComparer.Ordinal), hostReach, $"{Relative(hostProgram)}:{ProgramParts.Line(declaration).ToString(CultureInfo.InvariantCulture)}");
        }
        var ownCalls = new Dictionary<string, (string Normalized, string Original, string Arguments, string Origin, string File, int Line, string Text)>(StringComparer.Ordinal);

        // Each program's statements of a section in its order, the ones another program placed first among them: the
        // host's sections keep every program's order (round 5, question 5).
        var placed = new Dictionary<string, Moved>(StringComparer.Ordinal);
        var sequences = new List<(List<Moved> Section, string Service, List<Moved> Items)>();
        var firstCalled = new HashSet<string>(StringComparer.Ordinal);
        var before = new List<Moved>();
        var registrations = new List<Moved>();
        var pipeline = new List<Moved>();
        var after = new List<Moved>();
        var usings = new List<string>();
        var movedOwn = new List<(string Service, string Name, List<string> Reach)>();
        var allReach = modules.Concat(joining).SelectMany(module => Reach(Path.Combine(root, module.Project.Path))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var held = true;

        // What a service had between routing and authentication (eShop's UseIdentityServer): its module's ConfigureRouting,
        // which the host's UseModuleRouting() calls while the module is in the process. In the host's program, a host
        // started with other modules alone — join's own test fixtures — failed for want of its services (0.12).
        var routingIntoModule = new List<(string Directory, string App, StatementSyntax Statement, Moved Moved, IReadOnlyList<UsingDirectiveSyntax> Usings, string Service)>();
        foreach (var (service, project) in modules)
        {
            var program = Path.Combine(root, Path.GetDirectoryName(project.Path) ?? "", "Program.cs");
            if (!Files.Exists(program))
            {
                continue;
            }

            // app.UseRouting().UseStaticFiles(): one statement a call, so that what the host makes once drops that call, not the chain.
            var programText = ProgramParts.SplitPipelineChains(program, Unfolded(program, ProgramParts.SplitPipelineChains(program, OwnBuilderText(program, out var refused), ReturnsItsBuilder)), ReturnsItsBuilder);
            programTexts[Path.GetFullPath(program)] = programText;
            if (refused)
            {
                held = false;
                continue;
            }

            var (parts, line, why) = ProgramParts.Parse(program, programText);
            if (parts is null)
            {
                Problem("program", Relative(program), why!.Value.Why, "program", line, doing: why.Value.Do);
                held = false;
                continue;
            }

            // The builder and the application are the host's; a local a statement declares that the host
            // or a service before has too is the service's own name.
            var renames = new Dictionary<string, string>(StringComparer.Ordinal) { [parts.Builder] = host.Builder, [parts.App] = host.App };
            var suffix = Regex.Replace(service.Service, "[^A-Za-z0-9]", string.Empty);
            var reach = Reach(Path.Combine(root, project.Path));
            foreach (var local in Declared(parts.Kept).Where(locals.Contains))
            {
                // One variable, declared with the same text the host's is, of the builder — one in the host, its registrations
                // idempotent (rule 11) —: the same value, one local. Not `new List<string>()`, which would be one object of two.
                if (parts.Kept.OfType<LocalDeclarationStatementSyntax>().FirstOrDefault(declaration => declaration.Declaration.Variables is [{ Initializer.Value: { } } only] && only.Identifier.ValueText == local) is { } same &&
                    OfBuilder(same.Declaration.Variables[0].Initializer!.Value) == parts.Builder &&
                    declaredAs.TryGetValue(local, out var all) &&
                    all.FirstOrDefault(earlier => earlier.Value == Normalize(Renamed(same.Declaration.Variables[0].Initializer!.Value, renames)) + Identity(same, reach)) is { Name: not null } match)
                {
                    report.Notes.Add($"{Relative(program)}:{ProgramParts.Line(same).ToString(CultureInfo.InvariantCulture)}: '{local}' is declared as at {match.Origin}, the same value — one local in the host{(match.Name == local ? string.Empty : $", {match.Name}")}");
                    if (match.Name != local)
                    {
                        renames[local] = match.Name;
                    }

                    continue;
                }

                renames[local] = local + (suffix.Length > 0 ? char.ToUpperInvariant(suffix[0]) + suffix[1..] : "Module");
            }

            var hostHad = before.Count + registrations.Count + pipeline.Count + after.Count;
            var registering = ModulePlace(Path.GetDirectoryName(program)!, "ConfigureServices");
            var ownNames = OwnNames(Path.GetDirectoryName(program)!);
            var intoModule = new List<(StatementSyntax Statement, Moved Moved)>();
            var configuring = ModulePlace(Path.GetDirectoryName(program)!, "Configure");
            List<(string Text, string Origin)> serviceRegistrations = [.. parts.Registrations.Select(item => (item.ToString(), Relative(program))),
                .. ModuleRegistrations(Path.GetDirectoryName(program)!).Statements.Select(item => (item.Text, Relative(program)))];
            var authenticates = serviceRegistrations.Concat(OwnBodies(serviceRegistrations, deep: true)).Any(item => AuthenticationServices().IsMatch(item.Text));
            var sideOf = Sides(parts.Pipeline, authenticates);

            // A program that routes itself and leaves authentication to WebApplication has it first, before UseRouting (mgms
            // auth): what stood before its UseRouting saw the user, and before the host's UseModuleRouting() it does not.
            var pipelineNames = parts.Pipeline.Select(ProgramParts.Called).ToList();
            if (parts.Pipeline.Any(statement => sideOf(statement) == 1 && ProgramParts.Stage(statement.ToString()) == 0 && ProgramParts.Middleware(statement.ToString())))
            {
                betweenAuthentication.UnionWith(pipelineNames.OfType<string>().Where(AuthenticationCalls.Contains));
            }

            var authenticatedFirst = authenticates && pipelineNames.Contains("UseRouting") && !pipelineNames.Any(called => called is "UseAuthentication" or "UseAuthorization" or "UseModuleRouting");
            foreach (var (section, statements) in new[] { (before, parts.Before), (registrations, parts.Registrations), (pipeline, parts.Pipeline), (after, parts.After) })
            {
                var sequence = new List<Moved>();
                sequences.Add((section, service.Service, sequence));
                foreach (var original in statements)
                {
                    var statement = original;
                    var origin = $"{Relative(program)}:{ProgramParts.Line(statement).ToString(CultureInfo.InvariantCulture)}";

                    var into = section == pipeline ? configuring : registering;

                    // A block — `if (app.Environment.IsDevelopment()) { … }` — loses what the host's pipeline makes once already.
                    if (statement is IfStatementSyntax { Statement: BlockSyntax block, Else: null } branch)
                    {
                        var kept = new List<StatementSyntax>();
                        var condition = Normalize(Renamed(branch.Condition, renames));
                        foreach (var inner in block.Statements)
                        {
                            var innerName = ProgramParts.Called(inner);
                            if (innerName is not null && (ProgramParts.ModuleRouting.Contains(innerName) || ProgramParts.OncePerPipeline.Contains(innerName)) && ProgramParts.Chained(inner))
                            {
                                Problem("program", Relative(program), $"{Normalize(inner.ToString())} chains calls after {innerName}, which the host's pipeline makes once: dropping {innerName} would drop them too", "pipeline-chain", ProgramParts.Line(inner),
                                    doing: $"Write each call of the chain at {Relative(program)}:{ProgramParts.Line(inner).ToString(CultureInfo.InvariantCulture)} as a statement of its own on {parts.App}; then run join again.");
                                held = false;
                                continue;
                            }

                            if (innerName is not null && (ProgramParts.ModuleRouting.Contains(innerName) || (ProgramParts.OncePerPipeline.Contains(innerName) && !called.Add(innerName))))
                            {
                                continue;
                            }

                            if (!inBlocks.Add($"{condition}\u0002{Normalize(Renamed(inner, renames))}{Identity(inner, reach)}"))
                            {
                                continue;
                            }

                            kept.Add(inner);
                        }

                        if (kept.Count == 0)
                        {
                            report.Notes.Add($"{origin}: the block makes only what the host's pipeline makes once already");
                            continue;
                        }

                        statement = branch.WithStatement(block.WithStatements(SyntaxFactory.List(kept)));
                    }

                    var name = ProgramParts.Called(statement);

                    // A local that only names a member of the builder is that member, in a call of the solution's own method:
                    // progcoder's Discount.Grpc `var cfg = builder.Configuration; … AddDistributedTracing(cfg)` against Catalog.Api's
                    // AddDistributedTracing(builder.Configuration) was "called here with other arguments", four times (round 6, 2.2).
                    if (name is not null && Own(statement, parts, own, origin))
                    {
                        statement = WithBuilderMembers(statement, parts);
                    }

                    var text = Renamed(statement, renames);
                    var normalized = Normalize(text);
                    if (unfolded.Contains(origin))
                    {
                        text = Laid(text);
                    }

                    // One text is one statement only where its names are the same declarations: eShop's
                    // MapRazorComponents<App>() of WebApp and of WebhookClient were two Apps, made one.
                    var identity = Identity(statement, reach);

                    // A method of the solution's own that another module's code declares too — progcoder's
                    // AddApplicationServices of Basket.Application and of Catalog.Application —: in the host's
                    // program, which reaches every module, the call is ambiguous (CS0121 at verify, after "make
                    // the two statements one"). Each module calls its own, in its ConfigureServices (round 4, 2.4).
                    if (section == registrations && Ambiguous(statement, reach, allReach, own) is { } ambiguous)
                    {
                        // A local of the program the module has not: the statement would not build there (round 5, 1.5).
                        statement = WithBuilderMembers(statement, parts);
                        var programLocals = Declared(parts.Kept).ToHashSet(StringComparer.Ordinal);
                        var usedLocals = statement.DescendantTokens().Where(token => token.IsKind(SyntaxKind.IdentifierToken) && programLocals.Contains(token.ValueText))
                            .Select(token => $"'{token.ValueText}'").Distinct(StringComparer.Ordinal).ToList();
                        if (usedLocals.Count > 0)
                        {
                            Problem("program", Relative(program), $"{ambiguous} is declared by more than one module's code, so the statement goes into {service.Service}'s module, where the call is its own — but it uses {string.Join(", ", usedLocals)}, a local of the program, which the module has not", "own-call", ProgramParts.Line(statement),
                                doing: $"Make the statement at {origin} build in {service.Service}'s module without {string.Join(", ", usedLocals)}, a local of the program; then run join again.");
                            held = false;
                            continue;
                        }

                        text = Renamed(statement, renames);
                        normalized = Normalize(text);
                        report.Notes.Add($"{origin}: {ambiguous} is declared by more than one module's code — into {service.Service}'s module, where the call is its own");
                        intoModule.Add((statement, new Moved(text, origin, normalized, into)));
                        continue;
                    }

                    // Middleware between routing and authentication, of the application and nothing else of the program's.
                    if (section == pipeline && sideOf(original) == 1 && ProgramParts.Stage(text) == 0 && ProgramParts.Middleware(text) &&
                        !statement.DescendantTokens().Any(token => token.IsKind(SyntaxKind.IdentifierToken) && token.ValueText != parts.App && Declared(parts.Kept).Contains(token.ValueText, StringComparer.Ordinal)))
                    {
                        routingIntoModule.Add((Path.GetDirectoryName(program)!, parts.App, statement, new Moved(text, origin, Normalize(text), ModulePlace(Path.GetDirectoryName(program)!, "ConfigureRouting")), parts.Root.Usings, service.Service));
                        continue;
                    }

                    if (!seen.Add(normalized + identity))
                    {
                        if (placed.TryGetValue(normalized + identity, out var earlier))
                        {
                            sequence.Add(earlier);

                            // mgms auth's UseTraceResponse, before its UseRouting, saw the user; admin's, placed first, did not
                            // need to: the line is this program's.
                            if (section == pipeline && authenticatedFirst && pipelineSides.GetValueOrDefault(earlier) == 0 && sideOf(original) == 0 &&
                                ProgramParts.Middleware(earlier.Text) && ProgramParts.Stage(earlier.Text) == 0)
                            {
                                report.Notes.Add(BeforeRoutingNote(origin, name, service.Service));
                            }

                            // mgms Д6 (c9): one place in one host's pipeline — where two services had it on two sides of
                            // routing and authentication, which one the host keeps is the owner's choice.
                            if (section == pipeline && ProgramParts.Stage(earlier.Text) == 0 && ProgramParts.Middleware(earlier.Text) && pipelineSides.TryGetValue(earlier, out var was) && sideOf(original) is var now && now != was)
                            {
                                // After routing in a program without authentication (progcoder's gRPC services): either side of
                                // authentication is the same to it, and it takes the other program's.
                                if (now == AfterRoutingOnly && was is 1 or 2)
                                {
                                    continue;
                                }

                                if (was == AfterRoutingOnly && now is 1 or 2)
                                {
                                    pipelineSides[earlier] = now;
                                    continue;
                                }

                                Problem("program", Relative(program),
                                    $"{name ?? "the block"} stands {SideName(now)} here and {SideName(was)} at {earlier.Origin}: one host's pipeline has one place for it",
                                    "pipeline-side", ProgramParts.Line(statement),
                                    doing: $"Make {name ?? "the block"} stand on one side of routing and authentication at {origin} and at {earlier.Origin}; then run join again.");
                                held = false;
                            }
                        }

                        continue;
                    }

                    // A name of the service's own that the host's code declares too: in the host's program it
                    // is the host's — eShop's WebhookClient app.MapRazorComponents<App>() mapped the store's App
                    // twice, its own not at all, and join said nothing (round 4, 1.7).
                    if (section != registrations || !IntoModule(statement, parts, ownNames))
                    {
                        var shadowed = statement.DescendantTokens().Where(token => token.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.IdentifierToken) && token.ValueText != "Program" && DeclaredIn(Path.GetDirectoryName(program)!).ContainsKey(token.ValueText))
                            .Select(token => token.ValueText).Distinct(StringComparer.Ordinal)
                            .Select(typeName => (Name: typeName, Host: hostOwnReach.Except(reach, StringComparer.OrdinalIgnoreCase).SelectMany(directory => DeclaredIn(directory).GetValueOrDefault(typeName) ?? []).Distinct(StringComparer.OrdinalIgnoreCase).ToList()))
                            .FirstOrDefault(item => item.Host.Count > 0);
                        // A second Blazor Web App (eShop's WebhookClient beside WebApp): into Configure, its
                        // MapRazorComponents<App> mapped a second /_blazor hub over the host's, and the next join made
                        // seven join-endpoint markers no one could do (round 5, 2.2). One host is one Blazor app.
                        if (shadowed.Name is not null && name is "MapRazorComponents" or "MapBlazorHub")
                        {
                            Problem("program", Relative(program), $"{Normalize(statement.ToString())} maps {service.Service}'s Blazor app ({shadowed.Name}), and the host maps its own ({string.Join(", ", shadowed.Host.Select(Relative))}): one host is one Blazor app — in Configure, the module's would map a second /_blazor hub and its pages over the host's", "program", ProgramParts.Line(statement),
                                // eShop D3 (round 6, 1.6): "remove its FusionModules reference" alone did not build — convert had written
                                // WebhookClient its Module.cs, moved its statements and renamed its schemes.
                                doing: "Make the host map one Blazor app; then run join again.");
                            held = false;
                            continue;
                        }

                        if (shadowed.Name is not null)
                        {
                            Problem("program", Relative(program), $"{Normalize(statement.ToString())} names {shadowed.Name}, {service.Service}'s own; in the host's program {shadowed.Name} is the host's ({string.Join(", ", shadowed.Host.Select(Relative))}), so moved there the statement would be the host's {shadowed.Name}, not the module's", "program", ProgramParts.Line(statement),
                                doing: $"Make the statement name {service.Service}'s {shadowed.Name}, not the host's; then run join again.");
                            held = false;
                            continue;
                        }
                    }

                    // A call the host makes once, with calls chained after it that are not middleware of the application's — they
                    // would go with it, and join cannot tell what they return: the owner splits the chain.
                    if (name is not null && (ProgramParts.ModuleRouting.Contains(name) || ProgramParts.OncePerPipeline.Contains(name)) && ProgramParts.Chained(statement))
                    {
                        Problem("program", Relative(program), $"{Normalize(statement.ToString())} chains calls after {name}, which the host's pipeline makes once: dropping {name} would drop them too", "pipeline-chain", ProgramParts.Line(statement),
                            doing: $"Write each call of the chain at {origin} as a statement of its own on {parts.App}; then run join again.");
                        held = false;
                        continue;
                    }

                    // The host routes the modules once: its own UseModuleRouting(), or the one join adds.
                    if (name is not null && ProgramParts.ModuleRouting.Contains(name))
                    {
                        report.Notes.Add($"{origin}: {name} — the host's UseModuleRouting() makes it");
                        continue;
                    }

                    if (name is not null && ProgramParts.OncePerPipeline.Contains(name) && !called.Add(name))
                    {
                        report.Notes.Add($"{origin}: {name} — once per pipeline, the host's already");
                        continue;
                    }

                    // Two calls of one method of the solution's own, with other arguments: which one the
                    // host makes is the owner's choice. A package's method is idempotent (rule 11): both go.
                    if (name is not null && Own(statement, parts, own, origin))
                    {
                        // progcoder's AddApplicationServices of Basket.Application and of Catalog.Application:
                        // one name, two methods — each program's own call, not one method called otherwise.
                        var method = $"{name}{Identity(name, reach)}";
                        var originalText = Normalize(statement.ToString());

                        // The call's own arguments, not the statement's: progcoder's workers called AddApplicationServices
                        // with the same, each chaining its own calls after it — "other arguments" was not so (6).
                        var arguments = SyntaxFactory.ParseStatement(text).DescendantNodes().OfType<InvocationExpressionSyntax>()
                            .FirstOrDefault(call => call.Expression is MemberAccessExpressionSyntax access && access.Name.Identifier.ValueText == name) is { } ownCall
                            ? Normalize(ownCall.ArgumentList.ToString())
                            : normalized;
                        if (ownCalls.TryGetValue(method, out var first) && first.Normalized != normalized)
                        {
                            // eShop's AddDefaultOpenApi(withApiVersioning): one text, but a local each program declares its own.
                            var sameText = first.Original == originalText;
                            var chained = !sameText && first.Arguments == arguments;
                            var localNames = string.Join(", ", renames.Keys.Where(local => local != parts.Builder && local != parts.App && statement.DescendantTokens().Any(token => token.ValueText == local)).Select(local => $"'{local}'"));
                            string Differs(string at) => sameText
                                ? $"with the same text as at {at}, but {localNames} is a local each program declares itself, not one value"
                                : chained
                                    ? $"with the same arguments as at {at}, but other calls chained to it"
                                    : $"with other arguments than at {at}{ArgumentsDiffer(name, statement.ToString(), origin, first.Text, first.Origin)}";
                            var once = sameText ? LocalsDo(name, renames.Keys.Where(local => local != parts.Builder && local != parts.App && statement.DescendantTokens().Any(token => token.ValueText == local)).ToList(), Relative(program), first.File)
                                : $"Make {name} called once in the host, with what every module needs of it; then run join again.";
                            // The first call once, however many differ from it (mgms: admin/Program.cs(17,1) 15 times, 84 lines for 7 methods).
                            if (firstCalled.Add(method))
                            {
                                Problem("program", first.File, $"{name} is called here {Differs(origin)}: one host calls the solution's own method once{InBuilder(first.File, first.Line, name)}", "own-call", first.Line, doing: once);
                            }

                            Problem("program", Relative(program), $"{name} is called here {Differs(first.Origin)}: one host calls the solution's own method once{InBuilder(Relative(program), ProgramParts.Line(statement), name)}", "own-call", ProgramParts.Line(statement), doing: once);
                            held = false;
                            continue;
                        }

                        ownCalls.TryAdd(method, (normalized, originalText, arguments, origin, Relative(program), ProgramParts.Line(statement), statement.ToString()));
                    }

                    // A filter every controller of the process takes: in one host, every module's (MultiShop's Basket).
                    if (GlobalAuthorizeFilter().IsMatch(statement.ToString()))
                    {
                        Problem("program", Relative(program), "an AuthorizeFilter in MVC's options applies to every controller of the process: in one host to every module's controllers, not this service's only", "global-filter", ProgramParts.Line(statement),
                            doing: AuthorizeFilterDo(program, original));
                        held = false;
                        continue;
                    }

                    // The content root is the host's folder in one host: what the service found by its own (eShop's Catalog pictures) is not there.
                    if (ContentRoot().IsMatch(statement.ToString()) && !statement.ToString().Contains("SetBasePath(", StringComparison.Ordinal))
                    {
                        Problem("program", Relative(program), "the statement finds files by the content root, which is the host's folder in one host, not this service's", "content-root", ProgramParts.Line(statement),
                            doing: $"Make the statement at {origin} find the service's files from its module's own assembly folder; then run join again.");
                        held = false;
                        continue;
                    }

                    // The service's own code named: the module's, not the host's (convert's "stays … join moves it").
                    if (section == registrations && IntoModule(WithBuilderMembers(statement, parts), parts, ownNames))
                    {
                        statement = WithBuilderMembers(statement, parts);
                        text = Renamed(statement, renames);
                        intoModule.Add((statement, new Moved(text, origin, Normalize(text), into)));
                        continue;
                    }

                    if (statement is LocalDeclarationStatementSyntax declaration)
                    {
                        locals.UnionWith(declaration.Declaration.Variables.Select(variable => renames.GetValueOrDefault(variable.Identifier.ValueText) ?? variable.Identifier.ValueText));
                        Declares(declaration, renames, reach, origin);
                    }

                    if (name is not null)
                    {
                        called.Add(name);
                    }

                    // run-aspnetcore D12: Shopping.Web's UseExceptionHandler("/Error") and UseHsts, in the host's
                    // pipeline, answered the APIs' errors with /Error too — not a line said so.
                    // MultiShop 1 (round 7, 3.5): Basket's `if (IsDevelopment()) { app.MapOpenApi(); app.MapScalarApiReference(); }`
                    // was "the host's pipeline now — every module's requests go through it": a block that only maps endpoints
                    // runs no module's requests; its endpoints are the host's.
                    if (section == pipeline && modules.Count > 1 && statement is IfStatementSyntax && OnlyMaps(statement, parts.App) is { Count: > 0 } maps)
                    {
                        report.Notes.Add($"{origin}: its block maps {string.Join(", ", maps)} — endpoints, which the host maps now, once for every module; no module's requests go through it");
                    }
                    else if (section == pipeline && modules.Count > 1 && (statement is IfStatementSyntax || name?.StartsWith("Use", StringComparison.Ordinal) == true))
                    {
                        report.Notes.Add($"{origin}: {(name is null ? "its block" : name)} is the host's pipeline now — every module's requests go through it, not {service.Service}'s only");
                    }

                    var made = new Moved(text, origin, normalized, into);
                    section.Add(made);
                    if (section == pipeline)
                    {
                        // What is no middleware — endpoints (simple-store), a log line (mgms) —: where it stood is all one. It
                        // stays on its side, but never between routing and authentication, which would ask the host for the
                        // three-part form (c9 fixes).
                        var middleware = ProgramParts.Middleware(text);
                        pipelineSides[made] = sideOf(original) is var side && !middleware && side == 1 ? 2 : side;
                        if (authenticatedFirst && middleware && pipelineSides[made] == 0 && ProgramParts.Stage(text) == 0)
                        {
                            report.Notes.Add(BeforeRoutingNote(origin, name, service.Service));
                        }
                    }
                    placed[normalized + identity] = made;
                    sequence.Add(made);
                }
            }

            var intoModuleWritten = 0;
            if (intoModule.Count > 0)
            {
                // simple-store D1 (c9): a statement moved into ConfigureServices by hand — `var jwt` and AddAuthentication
                // with Bearer defaults, as verify's Do said — and AddIdentity, from earlier in the program, written after
                // it: Identity.Application the default, exit 0. Where the moved statement stood in the program join does
                // not know; where the order decides the default scheme, it says so with both places.
                if (ModuleRegistrations(Path.GetDirectoryName(program)!) is { Statements.Count: > 0 } there)
                {
                    var present = there.Statements.Select(item => (item.Text, Origin: $"{Relative(there.File)}:{item.Line.ToString(CultureInfo.InvariantCulture)}")).ToList();
                    var moving = intoModule.Select(item => (item.Moved.Text, item.Moved.Origin)).ToList();
                    var behind = EffectiveScheme([.. present, .. moving]);
                    var aheadOf = EffectiveScheme([.. moving, .. present]);
                    if (behind.Scheme != aheadOf.Scheme && moving.Any(item => item.Origin == behind.Origin) && present.Any(item => item.Origin == aheadOf.Origin))
                    {
                        Problem("program", Relative(program),
                            $"join writes the statement at {behind.Origin} into {registering} at its end, after {aheadOf.Origin}: the module's default scheme becomes {behind.Raw}; ahead of it, it would be {aheadOf.Raw} — join does not know where {aheadOf.Origin} stood in the service's program",
                            "module-order", int.Parse(behind.Origin![(behind.Origin!.LastIndexOf(':') + 1)..], CultureInfo.InvariantCulture),
                            doing: $"Put the statement at {behind.Origin} into {registering} where the program's order puts it relative to {aheadOf.Origin}, out of the service's program; then run join again.");
                        held = false;
                    }
                }

                if (AddToModule(Path.GetDirectoryName(program)!, parts.Builder, [.. intoModule.Select(item => item.Statement)], parts.Root.Usings))
                {
                    report.Notes.Add($"{string.Join(", ", intoModule.Select(item => item.Moved.Origin))}: into {registering} — the service's own code, which the host does not see");
                    intoModuleWritten = intoModule.Count;
                    intoModuleMoves.AddRange(intoModule.Select(item => (item.Moved.Origin, registering)));
                    // Each method of the solution's the statement calls, not its first: progcoder's
                    // builder.Services.AddApplicationServices().AddInfrastructureServices(cfg).AddApiServices(cfg)
                    // was AddApplicationServices only — AddApiServices' AddCarter() and AddSwaggerServices, the host's
                    // too, went unseen in 7 modules: 69 join-endpoint markers, SwaggerDoc("v1") eight times (round 5, 1.3, 1.4).
                    movedOwn.AddRange(intoModule.SelectMany(item => item.Statement.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>())
                        .Select(call => call.Expression is MemberAccessExpressionSyntax access ? access.Name.Identifier.ValueText : null)
                        .OfType<string>().Where(own.ContainsKey).Distinct(StringComparer.Ordinal).Select(called => (service.Service, called, reach)));
                }
                else
                {
                    registrations.AddRange(intoModule.Select(item => item.Moved));
                }
            }

            usings.AddRange(parts.Root.Usings.Select(directive => directive.ToString().Trim()));

            // And what the service's code imports for every file — <Using> items, `global using` — which
            // its program relied on without saying; the fix loop takes out what the host does not use.
            usings.AddRange(GlobalUsings(Path.Combine(root, project.Path)));
            if (parts.Types.Count > 0)
            {
                // The types the program declared are the service's own: they stay in its assembly, in a file of their own.
                var typesFile = Path.Combine(Path.GetDirectoryName(program)!, "ProgramTypes.cs");
                var text = new StringBuilder();
                foreach (var directive in parts.Root.Usings)
                {
                    text.Append(directive.ToFullString().TrimStart('\r', '\n'));
                }

                text.Append('\n');
                foreach (var type in parts.Types)
                {
                    text.Append(type.ToFullString().Trim()).Append("\n\n");
                }

                Files.Write(typesFile, text.ToString().TrimEnd() + "\n");
                report.Notes.Add($"{Relative(program)}: its types kept in {Relative(typesFile)}");
            }

            Files.Overlay!.Delete(program);
            // Its own count: "N statement(s) in the host so far" was read as this program's.
            var moved = before.Count + registrations.Count + pipeline.Count + after.Count - hostHad;
            report.Notes.Add($"{Relative(program)}: {moved.ToString(CultureInfo.InvariantCulture)} of its statement(s) into the host's program{(intoModuleWritten > 0 ? $", {intoModuleWritten.ToString(CultureInfo.InvariantCulture)} into its module" : string.Empty)}; the rest the host makes already or convert moved; the program deleted");
        }

        // With a statement's problem the host's program is written all the same, in memory, without it:
        // the copy is built and probed, so that what only the build and the start find comes in this run
        // too (progcoder 16–19, simple-store 4: verify's problems a run after the program's; round 4, 3.3).
        foreach (var section in new[] { before, registrations, pipeline, after })
        {
            KeepEachOrder(section, [.. sequences.Where(item => ReferenceEquals(item.Section, section)).Select(item => (item.Service, item.Items))]);
        }

        Covered(registrations, [.. hostStatements.Select(statement => statement.ToString())]);

        // And the solution's own methods each module's ConfigureServices calls already — moved there by hand, as a Do said:
        // run-aspnetcore's AddApiServices, its AddCarter() a second time in one host (16 join-endpoint markers at the
        // endpoints, none at the cause) and AddExceptionHandler twice, silent (round 7, 1.2).
        // The modules joined now and before, each once.
        var joined = modules.Concat(joining).DistinctBy(module => module.Project.Path, StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var (service, project) in joined)
        {
            var directory = Path.GetDirectoryName(Path.Combine(root, project.Path))!;
            var moduleReach = Reach(Path.Combine(root, project.Path));
            foreach (var calledName in OwnCallsInModule(directory, own).Where(calledName => !movedOwn.Any(item => item.Service == service.Service && item.Name == calledName)))
            {
                movedOwn.Add((service.Service, calledName, moduleReach));
            }
        }

        // Into each module, what was its service's alone; what several services had stays in the host's pipeline, once,
        // between routing and authentication, as before — in a module each, it would run once a module.
        var shared = routingIntoModule.GroupBy(item => item.Moved.Normalized, StringComparer.Ordinal).Where(group => group.Select(item => item.Service).Distinct(StringComparer.Ordinal).Count() > 1)
            .Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
        var intoHost = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in routingIntoModule.GroupBy(item => item.Directory, StringComparer.OrdinalIgnoreCase))
        {
            var alone = group.Where(item => !shared.Contains(item.Moved.Normalized)).ToList();
            if (alone.Count > 0 && AddToModule(group.Key, alone[0].App, [.. alone.Select(item => item.Statement)], alone[0].Usings, "ConfigureRouting", "IApplicationBuilder", "app"))
            {
                report.Notes.Add($"{string.Join(", ", alone.Select(item => item.Moved.Origin))}: into {alone[0].Moved.Into} — between routing and authentication, in the host's UseModuleRouting(), while the module is in the process");
            }
            else
            {
                alone.Clear();
            }

            foreach (var item in group.Where(item => !alone.Contains(item) && intoHost.Add(item.Moved.Normalized)))
            {
                pipeline.Add(item.Moved);
                pipelineSides[item.Moved] = 1;
            }
        }

        Twice(movedOwn,[.. hostStatements.Select(statement => statement.ToString()), .. registrations.Select(moved => moved.Text)], hostProgram);
        ProcessWide(hostStatements, [.. before, .. registrations, .. pipeline, .. after], locals, hostProgram, modules);
        TwiceInThePipeline(hostStatements, pipeline, registrations, hostProgram,
            [.. joined.SelectMany(module => ModuleConfigure(Path.GetDirectoryName(Path.Combine(root, module.Project.Path))!))]);
        LibraryTwice(joined);
        EntryAssembly(allReach);
        OneOfAName(joined, hostPath);
        List<(string Text, string Origin)> registered = [.. registrations.Select(item => (item.Text, item.Origin)), .. hostStatements.Select(statement => (statement.ToString(), hostProgram)), .. ModuleRegistrations(joined)];
        antiforgeryRegistered = registered.Concat(OwnBodies(registered, deep: true)).Any(item => AntiforgeryServices().IsMatch(item.Text));
        WriteHostProgram(hostProgram, host, before, registrations, pipeline, after, usings);
        hostProgramWritten = true;
        DefaultSchemeMarkers(schemeTexts, [.. before, .. registrations, .. pipeline, .. after], hostProgram, modules);
        return held;
    }

    /// <summary>
    /// A service's call that a method of the solution's, called by the host's program, makes itself:
    /// eShop's AddServiceDefaults calls AddBasicServiceDefaults first, which basket-api's and
    /// order-processor's programs called — in one host twice, a second health check "self", and join's
    /// own false join-health-check (Д1). It goes, a note says why.
    /// </summary>
    private void Covered(List<Moved> registrations, IReadOnlyList<string> hostTexts)
    {
        var bodies = OwnMethodCalls();
        if (bodies.Count == 0)
        {
            return;
        }

        var covering = new Dictionary<string, string>(StringComparer.Ordinal);
        void Cover(string by, string method, HashSet<string> visited)
        {
            if (!visited.Add(method) || !bodies.TryGetValue(method, out var calls))
            {
                return;
            }

            foreach (var (callee, arguments) in calls)
            {
                covering.TryAdd(callee + arguments, by);
                Cover(by, callee, visited);
            }
        }

        foreach (var text in hostTexts.Concat(registrations.Select(moved => moved.Text)))
        {
            if (Invoked(text) is { } call)
            {
                Cover(call.Name, call.Name, new HashSet<string>(StringComparer.Ordinal));
            }
        }

        registrations.RemoveAll(moved =>
        {
            if (Invoked(moved.Text) is not { } call || !covering.TryGetValue(call.Name + call.Arguments, out var by) || by == call.Name)
            {
                return false;
            }

            report.Notes.Add($"{moved.Origin}: {call.Name} — the host's {by} calls it already");
            return true;
        });
    }

    /// <summary>What a method of the solution's calls on its receiver, itself or through another of the solution's.</summary>
    private static HashSet<string> CallsOf(Dictionary<string, List<(string Name, string Arguments)>> bodies, string method, HashSet<string> visited)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        if (!visited.Add(method) || !bodies.TryGetValue(method, out var calls))
        {
            return names;
        }

        foreach (var (name, _) in calls)
        {
            names.Add(name);
            names.UnionWith(CallsOf(bodies, name, visited));
        }

        return names;
    }

    /// <summary>A statement that is one call on a name — `builder.AddBasicServiceDefaults();` —: its method and its arguments, whitespace out.</summary>
    private static (string Name, string Arguments)? Invoked(string text) =>
        SyntaxFactory.ParseStatement(text) is ExpressionStatementSyntax { Expression: InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax, Name: var name } } call }
            ? (name.Identifier.ValueText, Normalize(call.ArgumentList.ToString()))
            : null;

    /// <summary>
    /// The solution's extension methods, by name, each with the calls its body makes on its receiver —
    /// statements of their own, not under a condition —: what a call of it makes too.
    /// </summary>
    private Dictionary<string, List<(string Name, string Arguments)>> OwnMethodCalls()
    {
        var calls = new Dictionary<string, List<(string Name, string Arguments)>>(StringComparer.Ordinal);
        foreach (var file in SourceTree.Files(root))
        {
            var text = Files.ReadAllText(file);
            if (!OwnExtension().IsMatch(text))
            {
                continue;
            }

            foreach (var method in CSharpSyntaxTree.ParseText(text).GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>())
            {
                if (method.ParameterList.Parameters.FirstOrDefault() is not { } receiver || !receiver.Modifiers.Any(SyntaxKind.ThisKeyword) || method.Body is null)
                {
                    continue;
                }

                var list = calls.TryGetValue(method.Identifier.ValueText, out var known) ? known : calls[method.Identifier.ValueText] = [];
                foreach (var statement in method.Body.Statements.OfType<ExpressionStatementSyntax>())
                {
                    if (statement.Expression is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax target, Name: var name } } call &&
                        target.Identifier.ValueText == receiver.Identifier.ValueText)
                    {
                        list.Add((name.Identifier.ValueText, Normalize(call.ArgumentList.ToString())));
                    }
                }
            }
        }

        return calls;
    }

    /// <summary>
    /// What one process has once, said where a service's statement in the host's program sets it: a
    /// type's static state — MultiShop's JwtSecurityTokenHandler.DefaultInboundClaimTypeMap.Remove("sub")
    /// of Basket's, every module's JWTs' now —, and the default authentication scheme, the last
    /// AddAuthentication(scheme)'s of several.
    /// </summary>
    private void ProcessWide(List<StatementSyntax> host, List<Moved> moved, HashSet<string> locals, string hostProgram, IReadOnlyList<(HostInfo Host, ProjectInfo Project)> modules)
    {
        foreach (var statement in moved.Where(statement => !statement.Origin.StartsWith("join:", StringComparison.Ordinal)))
        {
            if (SyntaxFactory.ParseStatement(statement.Text) is ExpressionStatementSyntax { Expression: var expression } &&
                StaticState(expression, locals) is { } state)
            {
                report.Notes.Add($"{statement.Origin}: {state} is the process's — in the host, for every module's code, not its service's only ({statement.Text.Trim()})");
            }
        }

        // A rerun's schemes are the host's own statements: each at its line, not "at the host's program"
        // five times (ms-sample D9, MultiShop D3). And what the modules register themselves — the statements
        // join put into a module, a module's ConfigureServices — and the bodies of the solution's methods
        // these call: eShop's AddDefaultAuthentication (Bearer), WebApp's AddApplicationServices (cookies,
        // OIDC) and Identity's AddIdentity were three defaults in one host, and not a line (round 5, 1.9).
        // In the order they run (round 6, 1.5): the modules' registrations by their HostingStartup, when the builder is
        // made — before every statement of the host's program —, then the program's; a method's body where it is called.
        // eShop's line had Identity's AddIdentity after WebApp's AddApplicationServices, "challenged with
        // IdentityConstants.ApplicationScheme", where WebApp's DefaultChallengeScheme came last. And the modules a run
        // before joined register theirs too: simple-store's rerun lost Identity's AddIdentity and named Payment's Bearer.
        var texts = ModuleRegistrations([.. modules.Concat(joining).DistinctBy(module => module.Project.Path, StringComparer.OrdinalIgnoreCase)])
            .Concat(host.Select(statement => (Text: statement.ToString(), Origin: $"{Relative(hostProgram)}:{ProgramParts.Line(statement).ToString(CultureInfo.InvariantCulture)}")))
            .Concat(moved.Select(statement => (statement.Text, statement.Origin))).ToList();
        texts = [.. texts.SelectMany(item => (IEnumerable<(string Text, string Origin)>)[item, .. OwnBodies([item], deep: true)]).DistinctBy(PlaceOf, StringComparer.Ordinal)];
        var schemes = texts.Select(item => (item.Origin, Scheme: DefaultScheme().Match(item.Text)))
            .Where(item => item.Scheme.Success).ToList();

        // Two branches of one if/else are one call — one of them runs (mgms' StartupExtension.cs:82 and :146, "the last
        // of 2 AddAuthentication calls", round 6, 1.5): the later stands for both, and the line names the other.
        var branches = new List<string>();
        for (var i = schemes.Count - 2; i >= 0; i--)
        {
            if (schemes.Skip(i + 1).Any(later => Alternatives(schemes[i].Origin, later.Origin)))
            {
                branches.Add($"{schemes[i].Scheme.Groups["scheme"].Value.Trim()} at {schemes[i].Origin}");
                schemes.RemoveAt(i);
            }
        }

        var branchesSaid = branches.Count > 0 ? $" — with {string.Join(", ", branches)}, the other branch of one if/else" : string.Empty;
        var identities = texts.Where(item => IdentityDefaults().IsMatch(item.Text)).ToList();
        var bare = texts.Where(item => BareAuthentication().IsMatch(item.Text)).ToList();
        if (schemes.Count + identities.Count + bare.Count > 1)
        {
            // DefaultAuthenticateScheme and DefaultChallengeScheme come before DefaultScheme, the last set of
            // each (simple-store D2, round 4: Identity's set both — the line named Payment's DefaultScheme).
            // AddIdentity<,> sets both to Identity.Application.
            var withOptions = texts.Select(item => IdentityDefaults().IsMatch(item.Text)
                ? (Text: "DefaultAuthenticateScheme = IdentityConstants.ApplicationScheme; DefaultChallengeScheme = IdentityConstants.ApplicationScheme;", item.Origin)
                : item).ToList();
            string? Last(string option) => withOptions.Select(item => Regex.Matches(item.Text, $@"\b{option}\s*=\s*(?<scheme>[^;,}}\r\n]+)").LastOrDefault() is { } match ? $"{match.Groups["scheme"].Value.Trim()} ({option} at {item.Origin})" : null)
                .LastOrDefault(found => found is not null);
            var authenticate = Last("DefaultAuthenticateScheme");
            var challenge = Last("DefaultChallengeScheme");
            if (identities.Count == 0 && bare.Count == 0)
            {
                var last = schemes[^1].Scheme.Groups["scheme"].Value.Trim();
                report.Notes.Add($"the default authentication scheme is {last}, the last of {schemes.Count.ToString(CultureInfo.InvariantCulture)} AddAuthentication calls ({string.Join(", ", schemes.Select(item => $"{item.Scheme.Groups["scheme"].Value.Trim()} at {item.Origin}"))}{branchesSaid}): an endpoint that names no scheme " +
                                 (authenticate is null && challenge is null
                                     ? "authenticates with it"
                                     : $"authenticates with {authenticate ?? last} and is challenged with {challenge ?? last} — those options come before the default scheme"));
            }
            else
            {
                var defaultScheme = schemes.Count > 0 ? schemes[^1].Scheme.Groups["scheme"].Value.Trim() : null;
                var owners = schemes.Select(item => (item.Origin, Said: $"{item.Scheme.Groups["scheme"].Value.Trim()} at {item.Origin}"))
                    .Concat(identities.Select(item => (item.Origin, Said: $"Identity.Application by AddIdentity at {item.Origin}")))
                    .Concat(bare.Select(item => (item.Origin, Said: $"its service's one scheme by AddAuthentication() at {item.Origin}")))
                    .OrderBy(item => texts.FindIndex(text => text.Origin == item.Origin)).Select(item => item.Said);
                report.Notes.Add($"{(schemes.Count + identities.Count + bare.Count).ToString(CultureInfo.InvariantCulture)} registrations make a default authentication scheme, each its service's ({string.Join("; ", owners)}): one host has one default for every module — an endpoint that names no scheme (RequireAuthorization(), [Authorize]) " +
                                 (authenticate is null && challenge is null && defaultScheme is null
                                     ? "has none: with more than one scheme in the process, AddAuthentication() makes none the default"
                                     : $"authenticates with {authenticate ?? defaultScheme ?? "none"} and is challenged with {challenge ?? defaultScheme ?? "none"}") +
                                 ", not with its service's: where a module's endpoints need their own, they name it (AuthenticationSchemes)");
            }
        }

        schemeTexts = texts;
    }

    /// <summary>The registrations ProcessWide read, in their order: the default scheme's markers, once the host's program is written.</summary>
    private List<(string Text, string Origin)> schemeTexts = [];

    /// <summary>
    /// The host's default scheme against each module's service's: where they differ, the module's endpoints that name no
    /// scheme ([Authorize], RequireAuthorization()) authenticate in the host with another — eShop's Basket gRPC,
    /// Ordering.API/Module.cs:21 under WebApp's cookies (round 6, 1.5, question 2 (b)). A marker at the host's registration
    /// that decides it, naming those endpoints; a policy scheme of the host's own code forwards per request and is the
    /// host's decision — a line, no marker.
    /// </summary>
    private void DefaultSchemeMarkers(List<(string Text, string Origin)> texts, List<Moved> moved, string hostProgram, IReadOnlyList<(HostInfo Host, ProjectInfo Project)> modules)
    {
        var host = EffectiveScheme(texts);
        if (host.Scheme is null)
        {
            return;
        }

        // Where the host makes it, as its text says: a statement of a program join deletes is the line it wrote in the host's
        // — a later run reads it there ("BetaCookies (Beta/Program.cs:4)" was "(Host/Program.cs:8)" a run after).
        // Its line there as written, not as now: the fix loop takes out the usings join added and the host does not use, and the
        // markers go in above — simple-store D3 (c9): every place 24 lines down, the line of the next service's statement.
        // A place of the host's own program is one too: on a rerun, the marker above it moves it down.
        string InHost(string origin) => moved.Any(item => item.Origin == origin) && hostOrigins.Any(item => item.Value.Origin == origin)
            ? HostPlaceToken(origin)
            : origin.StartsWith(Relative(hostProgram) + ":", StringComparison.OrdinalIgnoreCase) && int.TryParse(origin[(origin.LastIndexOf(':') + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var line)
                ? Markers.LineToken(Relative(hostProgram), line)
                : origin;

        // A policy scheme of the host's own code chooses each request's scheme: which one a module's requests get, join
        // does not read. It is compared as any other default (eShop: under the host's policy, Identity.API's [Authorize]
        // and its user were the storefront's cookies' — exit 0, silent).
        var hostDirectory = Path.GetDirectoryName(hostProgram)!;
        var policy = Regex.IsMatch(string.Concat(SourceTree.Files(hostDirectory, "*.cs").Select(Files.ReadAllText)), $@"\.AddPolicyScheme\(\s*{Regex.Escape(host.Raw!)}\s*,");

        // The schemes the policy forwards to, as its code names them — its selector, and the host's methods the selector calls.
        // A module's own among them is the owner's decision for that module's requests: eShop's redo forwarded a bearer token,
        // /api and gRPC to Bearer, Identity's pages to Identity.Application, the rest to the storefront's cookie — and join wrote
        // its four markers again on the next run (0.12).
        var forwards = policy ? PolicyForwards(hostDirectory, host.Raw!) : new HashSet<string>(StringComparer.Ordinal);

        // The host's own code, where it registered a default of its own (eShop's WebApp: WebAppCookies, its pages' [Authorize]
        // and the storefront's GetTokenAsync("access_token") of the default scheme — under AddIdentity's Identity.Application in
        // one host, silent; round 7, 1.3): compared as a module's service is.
        var hostOwn = new List<(string Text, string Origin)>();
        if (Files.Exists(hostProgram))
        {
            var hostTree = CSharpSyntaxTree.ParseText(Files.ReadAllText(hostProgram)).GetCompilationUnitRoot();
            hostOwn = [.. hostTree.Members.OfType<GlobalStatementSyntax>().Where(global => !moved.Any(item => item.Text.Trim() == global.Statement.ToString().Trim()))
                .Select(global => (Text: global.Statement.ToString(), Origin: $"{Relative(hostProgram)}:{ProgramParts.Line(global.Statement).ToString(CultureInfo.InvariantCulture)}"))];
            hostOwn = [.. hostOwn.SelectMany(item => (IEnumerable<(string Text, string Origin)>)[item, .. OwnBodies([item], deep: true)]).DistinctBy(PlaceOf, StringComparer.Ordinal)];
        }

        var hostDirectoryPrefix = Relative(hostDirectory).TrimEnd('/') + "/";
        // Every module the host has, those a run before joined too: eShop's rerun compared the host's own code only — after
        // "DefaultAuthenticateScheme = WebAppCookies" in the host, Identity.API's [Authorize] under the storefront's cookies, exit 0.
        var compared = modules.Concat(joining).DistinctBy(module => module.Project.Path, StringComparer.OrdinalIgnoreCase)
            .Select(module => (Service: module.Host.Service, Directory: Path.GetDirectoryName(Path.Combine(root, module.Project.Path))!, Own: (List<(string Text, string Origin)>?)null, Files: (IEnumerable<string>)[], Host: (HostInfo?)module.Host))
            .Append((Service: Path.GetFileName(hostDirectory) + " (the host's own code)", Directory: hostDirectory, Own: hostOwn,
                     Files: hostOwn.Where(item => !item.Origin.StartsWith(hostDirectoryPrefix, StringComparison.OrdinalIgnoreCase)).Select(item => Path.Combine(root, item.Origin[..item.Origin.LastIndexOf(':')])).Distinct(StringComparer.OrdinalIgnoreCase), Host: (HostInfo?)null))
            .ToList();
        foreach (var (serviceName, directory, given, beyond, serviceHost) in compared)
        {
            var runtime = serviceHost?.Runtime;
            var prefix = Relative(directory).TrimEnd('/') + "/";
            // The service's program as join read it, each statement: one that another program had too is one statement of the
            // host's, at the other's origin — eShop's Basket and Webhooks AddDefaultAuthentication, Ordering's (round 7, 1.3).
            var program = Path.GetFullPath(Path.Combine(directory, "Program.cs"));
            var programOwn = programTexts.TryGetValue(program, out var programText)
                ? CSharpSyntaxTree.ParseText(programText).GetCompilationUnitRoot().Members.OfType<GlobalStatementSyntax>()
                    .Select(global => (Text: global.Statement.ToString(), Origin: $"{Relative(program)}:{ProgramParts.Line(global.Statement).ToString(CultureInfo.InvariantCulture)}")).ToList()
                : [.. moved.Where(item => item.Origin.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).Select(item => (item.Text, item.Origin))];
            var own = given ?? [.. ModuleRegistrations([.. modules.Concat(joining).Where(module => Path.GetDirectoryName(Path.Combine(root, module.Project.Path)) == directory).DistinctBy(module => module.Project.Path, StringComparer.OrdinalIgnoreCase)]).Concat(programOwn)];
            if (given is null)
            {
                own = [.. own.SelectMany(item => (IEnumerable<(string Text, string Origin)>)[item, .. OwnBodies([item], deep: true)]).DistinctBy(PlaceOf, StringComparer.Ordinal)];
            }

            var service = EffectiveScheme(own);

            // Its place as the host has it: a statement of the program join deletes is the line it wrote in the host's; kept
            // in the baseline for a later run, which reads the service's program no more (eShop's rerun, round 8: "its service
            // as convert's inventory read it" for AuthenticationExtensions.cs:33, each marker's text rewritten).
            if (service.Origin is { } origin)
            {
                service = (service.Scheme, service.Raw, InHost(origin));
            }

            // Never a place in a program join deletes (eShop's identity-api: AddIdentity at its Program.cs:7, which convert had
            // moved into its module already): a later run would name a file that is not there.
            if (serviceHost is not null && service is { Scheme: not null, Origin: { } kept } &&
                !programTexts.ContainsKey(Path.GetFullPath(Path.Combine(root, kept.LastIndexOf(':') is var colon and > 0 ? kept[..colon] : kept))))
            {
                serviceHost.DefaultSchemeOrigin = service.Origin;
            }

            // A module a run before joined: its program is gone, and what made its default with it (eShop's Basket,
            // AddDefaultAuthentication in its program, now the host's). Its service's default as the probe read it, at the
            // place the run that joined it found it.
            if (service.Scheme is null && runtime is not null &&
                (runtime.DefaultAuthenticateScheme ?? (runtime.AuthenticationSchemes is [var only] ? only[..only.LastIndexOf(" (", StringComparison.Ordinal)] : null)) is { Length: > 0 } recorded)
            {
                service = (recorded, $"\"{recorded}\"", serviceHost?.DefaultSchemeOrigin ?? "its service as convert's inventory read it");
            }

            if (service.Scheme is null || service.Scheme == host.Scheme)
            {
                continue;
            }

            // What names no scheme: [Authorize], RequireAuthorization(), the code that reads the request's user — eShop's
            // Basket gRPC, without [Authorize], read HttpContext.User — and a token of the default scheme (GetTokenAsync("access_token")).
            var lines = SourceTree.Files(directory, "*.cs").Concat(SourceTree.Files(directory, "*.razor")).Concat(beyond)
                .Where(file => !Relative(file).Split('/').Any(part => part.EndsWith("Tests", StringComparison.OrdinalIgnoreCase)) && Files.Exists(file))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .SelectMany(file => Files.ReadAllLines(file).Select((line, index) => (File: file, Line: index + 1, Text: line.Trim())))
                .Where(place => !place.Text.StartsWith("//", StringComparison.Ordinal)).ToList();

            // The user read where no endpoint names a scheme: by the default's — where they name theirs, the user is theirs (MultiShop, ms-sample).
            var namesSchemes = lines.Any(place => place.Text.Contains("AuthenticationSchemes", StringComparison.Ordinal));
            var relying = lines
                .Where(place => !place.Text.Contains("AuthenticationSchemes", StringComparison.Ordinal) &&
                                (Regex.IsMatch(place.Text, @"\[Authorize(?:\(|\])") || place.Text.Contains(".RequireAuthorization(", StringComparison.Ordinal) ||
                                 (!namesSchemes && Regex.IsMatch(place.Text, @"HttpContext(?:\(\))?\??\.User\b")) || Regex.IsMatch(place.Text, @"\.GetTokenAsync\(\s*""[^""]*""\s*\)")))
                .Select(place => new CardPlace { File = Relative(place.File), Line = place.Line, Quote = place.Text }).ToList();
            if (relying.Count == 0)
            {
                continue;
            }

            if (forwards.Contains(service.Scheme))
            {
                report.Notes.Add($"{serviceName}'s default scheme was {service.Scheme} ({service.Origin}); the host's is the policy scheme {host.Scheme} ({InHost(host.Origin!)}), which forwards to {service.Scheme} — which of {serviceName}'s requests get it is the policy's, the owner's decision");
                continue;
            }

            var module = (Host: new HostInfo { Service = serviceName }, Project: (ProjectInfo?)null);

            var (file, line) = host.Origin!.LastIndexOf(':') is var at and > 0 && int.TryParse(host.Origin[(at + 1)..], CultureInfo.InvariantCulture, out var number) ? (host.Origin[..at], number) : (host.Origin, 0);
            // A statement join moves into the host's program stands there — the service's program is not where the host
            // gets it; a method's body or the host's own code stands where it is.
            var hostLines = Files.Exists(hostProgram) ? Files.ReadAllLines(hostProgram) : [];
            var movedHere = moved.Any(item => item.Origin == host.Origin) ? Array.FindIndex(hostLines, candidate => candidate.Contains("AddAuthentication", StringComparison.Ordinal) && candidate.Contains(host.Raw!, StringComparison.Ordinal)) : -1;
            var at0 = movedHere >= 0
                ? new CardPlace { File = Relative(hostProgram), Line = movedHere + 1, Quote = hostLines[movedHere].Trim() }
                : Files.Exists(Path.Combine(root, file)) && line > 0
                ? new CardPlace { File = file, Line = line, Quote = Files.ReadAllLines(Path.Combine(root, file)).ElementAtOrDefault(line - 1)?.Trim() ?? string.Empty }
                : HostProgramPlace(hostProgram);
            LeftOut.Add(new Card
            {
                Kind = Markers.JoinKind + "default-scheme",
                Key = $"{Markers.JoinKind}default-scheme|{module.Host.Service}",
                Title = $"The host's default authentication scheme is {host.Scheme} ({InHost(host.Origin!)}){(policy ? ", a policy scheme that chooses each request's" : string.Empty)}, {module.Host.Service}'s was {service.Scheme} ({service.Origin}): its endpoints that name no scheme authenticate with {(policy ? $"the scheme {host.Scheme} chooses" : host.Scheme)} in the host",
                Why = $"One host has one default scheme for every module; {relying.Count.ToString(CultureInfo.InvariantCulture)} of {module.Host.Service}'s places name none — endpoints, code that reads the request's user or a token of the default scheme — ({string.Join("; ", relying.Take(3).Select(place => $"{place.File}:{place.Line.ToString(CultureInfo.InvariantCulture)}"))}{(relying.Count > 3 ? "; …" : string.Empty)}), and a request its service accepted with {service.Scheme} the host challenges, its user and its tokens {host.Scheme}'s.",
                // The redo (0.12): the eShop owner named Bearer on each API's endpoints, as this choice alone said, and an endpoint
                // that names a scheme authenticates again — the functional tests' test user was replaced, 13 tests got 401. The
                // host's policy schemes did it, and join reads them as forwarding.
                Choice = $"Make {module.Host.Service}'s places listed below authenticate with {service.Scheme}, as in its service; then run join again. " +
                         $"Where several modules' requests need several schemes, rather make the host's DefaultAuthenticateScheme and DefaultChallengeScheme policy schemes (AddPolicyScheme with a ForwardDefaultSelector) that forward {module.Host.Service}'s requests to {service.Scheme}: join reads them as forwarding. " +
                         $"An endpoint that names {service.Scheme} authenticates the request again with it, and the user something else set on the request (a test host's authentication handler) is replaced.",
                OwnersEdit = true,
                Services = [with(global::System.StringComparer.Ordinal), module.Host.Service],
                Places = [at0, .. relying],
            });
        }
    }

    /// <summary>
    /// The schemes a policy scheme of the host's code forwards to, by name: the string literals and the scheme constants
    /// (CookieAuthenticationDefaults.AuthenticationScheme is Cookies) of its AddPolicyScheme call, and of the bodies of the
    /// host's own methods it calls, two levels down (eShop's ForwardDefaultSelector = context => SchemeOf(context, …)).
    /// </summary>
    private static HashSet<string> PolicyForwards(string hostDirectory, string raw)
    {
        var forwards = new HashSet<string>(StringComparer.Ordinal);
        var roots = SourceTree.Files(hostDirectory, "*.cs").Where(Files.Exists).Select(file => CSharpSyntaxTree.ParseText(Files.ReadAllText(file)).GetRoot()).ToList();
        var methods = roots.SelectMany(root => root.DescendantNodes().OfType<MethodDeclarationSyntax>()).ToLookup(method => method.Identifier.ValueText, StringComparer.Ordinal);
        var read = new List<SyntaxNode>(roots.SelectMany(root => root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            .Where(call => call.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "AddPolicyScheme" } &&
                           call.ArgumentList.Arguments.FirstOrDefault()?.ToString().Trim() == raw.Trim()));
        for (var level = 0; level < 3 && read.Count > 0; level++)
        {
            var next = new List<SyntaxNode>();
            foreach (var node in read)
            {
                foreach (var literal in node.DescendantNodes().OfType<LiteralExpressionSyntax>().Where(literal => literal.IsKind(SyntaxKind.StringLiteralExpression)))
                {
                    forwards.Add(literal.Token.ValueText);
                }

                foreach (var constant in node.DescendantNodes().OfType<MemberAccessExpressionSyntax>())
                {
                    forwards.Add(SchemeName(constant.ToString()));
                }

                next.AddRange(node.DescendantNodes().OfType<InvocationExpressionSyntax>()
                    .Select(call => call.Expression switch { IdentifierNameSyntax name => name.Identifier.ValueText, MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText, _ => null })
                    .OfType<string>().SelectMany(name => methods[name]).Where(method => !read.Contains(method)));
            }

            read = next;
        }

        forwards.Remove(SchemeName(raw));
        return forwards;
    }

    /// <summary>
    /// The scheme an endpoint that names none authenticates with, of these registrations in their order: the last
    /// DefaultAuthenticateScheme, else the last default (AddAuthentication(scheme), DefaultScheme, AddIdentity's
    /// Identity.Application); by its name, constants as the handlers' (JwtBearerDefaults… is Bearer).
    /// </summary>
    private static (string? Scheme, string? Raw, string? Origin) EffectiveScheme(List<(string Text, string Origin)> texts)
    {
        (string? Raw, string? Origin) authenticate = default, scheme = default, one = default;
        var handlers = 0;
        foreach (var (text, origin) in texts)
        {
            // AddAuthentication() and one handler: the service's one scheme is its default — eShop's AddDefaultAuthentication,
            // AddAuthentication().AddJwtBearer(…), was no scheme at all, and its modules were never compared (round 7, 1.3).
            foreach (Match handler in OneHandler().Matches(text))
            {
                handlers++;
                one = (handler.Groups["name"].Success ? handler.Groups["name"].Value : handler.Groups["kind"].Value switch
                {
                    "JwtBearer" => "JwtBearerDefaults.AuthenticationScheme",
                    "Cookie" => "CookieAuthenticationDefaults.AuthenticationScheme",
                    _ => "OpenIdConnectDefaults.AuthenticationScheme",
                }, origin);
            }

            if (IdentityDefaults().IsMatch(text))
            {
                authenticate = ("IdentityConstants.ApplicationScheme", origin);
            }

            if (DefaultScheme().Match(text) is { Success: true } match)
            {
                scheme = (match.Groups["scheme"].Value.Trim(), origin);
            }

            if (Regex.Matches(text, @"\bDefaultAuthenticateScheme\s*=\s*(?<scheme>[^;,}()\r\n]+(?:\([^()]*\))?)").LastOrDefault() is { } explicitly)
            {
                authenticate = (explicitly.Groups["scheme"].Value.Trim(), origin);
            }
        }

        var (raw, from) = authenticate.Raw is not null ? authenticate : scheme.Raw is not null ? scheme : handlers == 1 ? one : default;
        return raw is null ? (null, null, null) : (SchemeName(raw), raw, from);
    }

    /// <summary>A handler of AddAuthentication(): AddJwtBearer, AddCookie, AddOpenIdConnect, with its scheme's name where it gives one.</summary>
    [GeneratedRegex(@"\.Add(?<kind>JwtBearer|Cookie|OpenIdConnect)\(\s*(?:""(?<name>[^""]+)"")?")]
    private static partial Regex OneHandler();

    private static string SchemeName(string raw) => raw.Trim() switch
    {
        "JwtBearerDefaults.AuthenticationScheme" => "Bearer",
        "CookieAuthenticationDefaults.AuthenticationScheme" => "Cookies",
        "OpenIdConnectDefaults.AuthenticationScheme" => "OpenIdConnect",
        "IdentityConstants.ApplicationScheme" => "Identity.Application",
        var other => other.Trim('"'),
    };

    /// <summary>
    /// A middleware or a mapping the host's program makes twice — once in a method of the solution's that one program's
    /// statement calls, once as another program's own statement —: mgms' UseMinigmzGameDefaults runs UseCors, UseSwagger,
    /// MapControllerRoute("default"), and admin's and veg's programs ran the same beside it; and two ConfigureResource of
    /// AddOpenTelemetry, each its service's name. In the host each runs twice, and join said nothing (round 6, 1.8). A line each.
    /// </summary>
    private void TwiceInThePipeline(List<StatementSyntax> host, List<Moved> pipeline, List<Moved> registrations, string hostProgram, List<(string Text, string Origin)> configures)
    {
        static IEnumerable<string> Names(string text, Func<string, bool> take) =>
            SyntaxFactory.ParseStatement(text).DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>()
                .Where(call => !call.Ancestors().Any(node => node is ArgumentSyntax or LambdaExpressionSyntax))
                .Select(call => call.Expression is MemberAccessExpressionSyntax access ? access.Name.Identifier.ValueText : null)
                .OfType<string>().Where(take);

        var hostTexts = host.Select(statement => (Text: statement.ToString(), Origin: $"{Relative(hostProgram)}:{ProgramParts.Line(statement).ToString(CultureInfo.InvariantCulture)}")).ToList();
        // A module's Configure runs in the host's pipeline too, at UseModuleRouting(): run-aspnetcore's UseApiServices, moved there by
        // hand, ran UseHealthChecks("/health") beside the host program's — a line on the run before the move, none after (narrow pass, 1.4).
        var inModules = configures.Select(item => item.Origin).ToHashSet(StringComparer.Ordinal);
        foreach (var (items, take, needsBody) in new (List<(string Text, string Origin)> Items, Func<string, bool> Take, bool NeedsBody)[]
                 {
                     ([.. hostTexts, .. pipeline.Select(item => (item.Text, item.Origin)), .. configures], name => Regex.IsMatch(name, "^(Use|Map)[A-Z]") && name != "UseModuleRouting", true),
                     ([.. hostTexts, .. registrations.Select(item => (item.Text, item.Origin))], name => name == "ConfigureResource", false),
                 })
        {
            var direct = items.SelectMany(item => Names(item.Text, take).Select(name => (Name: name, item.Origin, Via: (string?)null, item.Text))).ToList();
            var viaBodies = items.SelectMany(item => OwnBodies([item]).Where(body => !OffForTheCall(body.Origin, item.Text))
                .SelectMany(body => Names(body.Text, take).Select(name => (Name: name, Origin: item.Origin, Via: (string?)body.Origin, body.Text)))).ToList();
            foreach (var group in direct.Concat(viaBodies).GroupBy(found => found.Name, StringComparer.Ordinal))
            {
                // Two programs' own UseCors are one statement of the host's already; a body's beside a statement is what is unseen.
                // So are two different statements of a middleware in the host's program: on a later run, what the first saw
                // through a body is the host's own — run-aspnetcore's two UseExceptionHandler, a line on 03 and none on 04–06
                // (round 7, 2.2). A mapping or a branch (MapGet, UseWhen) is many by design.
                var places = group.DistinctBy(found => found.Origin, StringComparer.Ordinal).ToList();
                var manyByDesign = group.Key.StartsWith("Map", StringComparison.Ordinal) || group.Key is "UseWhen" or "UseMiddleware" or "UseEndpoints";
                var twoOwn = group.Key.StartsWith("Use", StringComparison.Ordinal) && !manyByDesign &&
                             places.Select(found => Normalize(found.Text)).Distinct(StringComparer.Ordinal).Count() > 1;
                // simple-store D2 (c9): each module's own app.UseEndpoints(e => e.Map<X>Endpoints()), which convert writes in its
                // Configure, was "UseEndpoints runs twice … keep one" — six modules' endpoints, not one thing twice.
                // eShop (c10): MapGet, MapPut, MapPost, MapDelete of Catalog's, Ordering's and Webhooks' own Map…Api methods, called in
                // their modules' Configure (read since c9), "runs twice … keep one" — the modules' APIs, not one thing twice. By design
                // many, through a method's body too.
                if (places.Count < 2 || manyByDesign || (needsBody && places.All(found => found.Via is null) && !twoOwn && !places.Any(found => inModules.Contains(found.Origin))))
                {
                    continue;
                }

                string Where(string origin) => inModules.Contains(origin) ? $"{origin}, in the module's Configure" : origin;
                report.Notes.Add($"{group.Key} runs twice in the host — {string.Join(", ", places.Select(found => found.Via is null ? $"at {Where(found.Origin)}" : $"in the method at {found.Via}, called at {Where(found.Origin)}"))}: {(group.Key == "UseExceptionHandler"
                    ? "the last of them in the pipeline gets an exception first, and what it answers the others never see; keep the ones that answer for requests of their own"
                    : "once in one process, as each service ran it once; keep one")}");
            }
        }

        // mgms 10 (round 7, 3.5): UseMinigmzGameDefaults runs UseRouting, UseAuthentication, UseAuthorization, and stood before the
        // host's app.UseModuleRouting(), which makes them — a program's own UseRouting is a line ("the host's UseModuleRouting()
        // makes it"), the same calls in a method of the solution's were none.
        foreach (var item in hostTexts.Concat(pipeline.Select(item => (item.Text, item.Origin))).DistinctBy(PlaceOf, StringComparer.Ordinal))
        {
            var made = OwnBodies([item], deep: true).Where(body => !OffForTheCall(body.Origin, item.Text))
                .SelectMany(body => Names(body.Text, name => ProgramParts.ModuleRouting.Contains(name) && name != "UseModuleRouting").Select(name => (Name: name, Via: body.Origin)))
                .ToList();
            if (made.Count == 0 || Names(item.Text, _ => true).FirstOrDefault() is not { } called)
            {
                continue;
            }

            report.Notes.Add($"{item.Origin}: {called} runs {string.Join(", ", made.Select(found => found.Name).Distinct(StringComparer.Ordinal))} (in the method at {string.Join(", ", made.Select(found => found.Via).Distinct(StringComparer.Ordinal))}), " +
                             "which the host's UseModuleRouting() makes: in one host they run twice, the method's first where its call stands before it. Leave them out of the method where the host calls it — by a parameter of the method's, say — and keep them where each service runs alone");
        }
    }

    /// <summary>
    /// How two calls of the solution's own method differ: each parameter whose value is not the same, with each call's
    /// value and place — mgms Д2 (c9): "ConfigureMinigmzServices is called here with other arguments than at
    /// game-dice/Program.cs:10" named neither serviceName nor its values, and the session compared the calls by hand.
    /// </summary>
    private string ArgumentsDiffer(string name, string here, string hereOrigin, string there, string thereOrigin)
    {
        static InvocationExpressionSyntax? Call(string text, string name) => SyntaxFactory.ParseStatement(text).DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>()
            .FirstOrDefault(call => call.Expression is MemberAccessExpressionSyntax access && access.Name.Identifier.ValueText == name);
        if (Call(here, name) is not { } hereCall || Call(there, name) is not { } thereCall)
        {
            return string.Empty;
        }

        // The method's parameters after its receiver, where the solution declares one method of the name with as many.
        var count = Math.Max(hereCall.ArgumentList.Arguments.Count, thereCall.ArgumentList.Arguments.Count);
        var declared = (DeclaredIn(root).GetValueOrDefault(name) ?? []).Distinct(StringComparer.OrdinalIgnoreCase).Where(Files.Exists)
            .SelectMany(file => CSharpSyntaxTree.ParseText(Files.ReadAllText(file)).GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>())
            .Where(method => method.Identifier.ValueText == name && method.ParameterList.Parameters.FirstOrDefault()?.Modifiers.Any(SyntaxKind.ThisKeyword) == true &&
                             method.ParameterList.Parameters.Count - 1 >= count)
            .Select(method => method.ParameterList.Parameters.Skip(1).ToList()).ToList();
        var parameters = declared.Count == 1 ? declared[0] : null;

        // The value, and how it is shown: a default is the same value as the same text given.
        (string Raw, string Shown) Value(InvocationExpressionSyntax call, int index, string? parameter, ExpressionSyntax? fallback)
        {
            var arguments = call.ArgumentList.Arguments;
            var named = parameter is null ? null : arguments.FirstOrDefault(argument => argument.NameColon?.Name.Identifier.ValueText == parameter);
            var positional = named ?? (index < arguments.Count && arguments[index].NameColon is null ? arguments[index] : null);
            var raw = Regex.Replace((positional?.Expression ?? fallback)?.ToString().Trim() ?? "none", @"\s+", " ");
            return (raw, positional is null && fallback is not null ? $"its default {raw}" : raw);
        }

        var differences = new List<string>();
        for (var index = 0; index < (parameters?.Count ?? count); index++)
        {
            var parameter = parameters?[index];
            var label = parameter?.Identifier.ValueText ?? $"argument {(index + 1).ToString(CultureInfo.InvariantCulture)}";
            var (a, b) = (Value(hereCall, index, parameter?.Identifier.ValueText, parameter?.Default?.Value), Value(thereCall, index, parameter?.Identifier.ValueText, parameter?.Default?.Value));
            if (a.Raw != b.Raw)
            {
                differences.Add($"{label}: {a.Shown} at {hereOrigin}, {b.Shown} at {thereOrigin}");
            }
        }

        return differences.Count == 0 ? string.Empty : $" ({string.Join("; ", differences)})";
    }

    /// <summary>
    /// Whether a method body's statement at an origin ("file:line") is under an `if` of one of the method's bool parameters
    /// that the call in a caller's text turns off — a literal false (true for `!parameter`), or the parameter's default so:
    /// mgms' UseMinigmzGameDefaults runs `if (rateLimiting) app.UseRPS();`, dice passes rateLimiting: false, and the line
    /// said UseRPS runs twice (round 7, 2.1).
    /// </summary>
    private bool OffForTheCall(string origin, string caller)
    {
        var colon = origin.LastIndexOf(':');
        if (colon < 1 || !int.TryParse(origin[(colon + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var line))
        {
            return false;
        }

        var file = Path.Combine(root, origin[..colon]);
        if (!Files.Exists(file))
        {
            return false;
        }

        var statement = CSharpSyntaxTree.ParseText(Files.ReadAllText(file)).GetRoot().DescendantNodes().OfType<StatementSyntax>()
            .FirstOrDefault(node => node is ExpressionStatementSyntax or ReturnStatementSyntax && ProgramParts.Line(node) == line);
        if (statement?.FirstAncestorOrSelf<MethodDeclarationSyntax>() is not { } method)
        {
            return false;
        }

        var parameters = method.ParameterList.Parameters;
        var calls = SyntaxFactory.ParseStatement(caller).DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>()
            .Where(call => call.Expression is MemberAccessExpressionSyntax access && access.Name.Identifier.ValueText == method.Identifier.ValueText).ToList();
        // mgms Д3 (c9): `if (!inModuleHost && app.Environment.IsDevelopment())` with inModuleHost: true — a condition of `&&`
        // is off where one of its operands is: each operand read as an `if` of its own.
        static IEnumerable<ExpressionSyntax> Operands(ExpressionSyntax condition) => condition switch
        {
            ParenthesizedExpressionSyntax parenthesized => Operands(parenthesized.Expression),
            BinaryExpressionSyntax binary when binary.IsKind(SyntaxKind.LogicalAndExpression) => Operands(binary.Left).Concat(Operands(binary.Right)),
            _ => [condition],
        };

        foreach (var condition in statement.Ancestors().TakeWhile(node => node != method).OfType<IfStatementSyntax>()
                     .Where(test => test.Statement.Span.Contains(statement.Span)).SelectMany(test => Operands(test.Condition)))
        {
            var (name, on) = condition switch
            {
                IdentifierNameSyntax identifier => (identifier.Identifier.ValueText, "true"),
                PrefixUnaryExpressionSyntax { OperatorToken.ValueText: "!", Operand: IdentifierNameSyntax identifier } => (identifier.Identifier.ValueText, "false"),
                _ => (null, null),
            };
            var index = name is null ? -1 : parameters.IndexOf(parameter => parameter.Identifier.ValueText == name);
            if (index < 0 || calls.Count == 0)
            {
                continue;
            }

            // The call's argument for it: by name, else by position (an extension's receiver is not an argument).
            var position = parameters[0].Modifiers.Any(SyntaxKind.ThisKeyword) ? index - 1 : index;
            if (calls.All(call =>
                    (call.ArgumentList.Arguments.FirstOrDefault(argument => argument.NameColon?.Name.Identifier.ValueText == name) ??
                     (position >= 0 && position < call.ArgumentList.Arguments.Count && call.ArgumentList.Arguments[position].NameColon is null ? call.ArgumentList.Arguments[position] : null)) is { } given
                        ? given.Expression is LiteralExpressionSyntax literal && literal.Token.ValueText != on && literal.Token.ValueText is "true" or "false"
                        : parameters[index].Default?.Value is LiteralExpressionSyntax fallback && fallback.Token.ValueText != on && fallback.Token.ValueText is "true" or "false"))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// A method of the solution's that two modules call in their ConfigureServices runs twice in one host: what it adds
    /// that is not idempotent — progcoder's Basket.Infrastructure AddInfrastructure, of basket-api's and
    /// basket-worker-outbox's, decorated the repository's cache with the cache again, and gave one gRPC client its
    /// interceptor twice; the comparison put a marker at a consumer, without the cause (round 6, 1.9). A line at each.
    /// </summary>
    private void LibraryTwice(IReadOnlyList<(HostInfo Host, ProjectInfo Project)> modules)
    {
        var own = OwnExtensionMethods();
        // By the declaration each module's project reaches, not by the name: progcoder's AddInfrastructureServices is a method of
        // each module's own library, and the line about Basket.Infrastructure's listed 23 modules for two (round 7, 2.1).
        var callers = new Dictionary<string, (string Name, string File, List<string> Services)>(StringComparer.OrdinalIgnoreCase);
        foreach (var module in modules)
        {
            var reach = Reach(Path.Combine(root, module.Project.Path));
            foreach (var name in ModuleRegistrations([module])
                         .SelectMany(item => SyntaxFactory.ParseStatement(item.Text).DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>())
                         .Select(call => call.Expression is MemberAccessExpressionSyntax access ? access.Name.Identifier.ValueText : null)
                         .OfType<string>().Where(own.ContainsKey).Distinct(StringComparer.Ordinal))
            {
                var declared = (DeclaredIn(root).GetValueOrDefault(name) ?? []).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).Where(Files.Exists).ToList();
                var reached = declared.Where(file => reach.Any(directory => file.StartsWith(Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))).ToList();
                foreach (var file in reached.Count > 0 ? reached : declared)
                {
                    var key = name + "|" + file;
                    (callers.TryGetValue(key, out var known) ? known : callers[key] = (name, file, [])).Services.Add(module.Host.Service);
                }
            }
        }

        foreach (var (name, file, services) in callers.Values.Where(item => item.Services.Distinct(StringComparer.Ordinal).Count() > 1))
        {
            foreach (var method in CSharpSyntaxTree.ParseText(Files.ReadAllText(file)).GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>()
                         .Where(method => method.Identifier.ValueText == name && method.ParameterList.Parameters.FirstOrDefault()?.Modifiers.Any(SyntaxKind.ThisKeyword) == true))
            {
                var again = method.DescendantNodes().OfType<InvocationExpressionSyntax>()
                    .Where(call => call.Expression is MemberAccessExpressionSyntax access && NotIdempotent().IsMatch(access.Name.Identifier.ValueText))
                    .Select(call => $"{((MemberAccessExpressionSyntax)call.Expression).Name}{Regex.Replace(call.ArgumentList.ToString(), @"\s+", " ")} at {Relative(file)}:{(call.GetLocation().GetLineSpan().StartLinePosition.Line + 1).ToString(CultureInfo.InvariantCulture)}")
                    .ToList();
                if (again.Count > 0)
                {
                    report.Notes.Add($"{Relative(file)}:{(method.GetLocation().GetLineSpan().StartLinePosition.Line + 1).ToString(CultureInfo.InvariantCulture)}: {name} is called by {string.Join(" and ", services.Distinct(StringComparer.Ordinal))} — in one host twice, and what it adds runs twice: {string.Join("; ", again)} — each a second time over the first's; call it once in the host (one module, or the host's program), or make those calls once");
                }
            }
        }
    }

    /// <summary>
    /// Assembly.GetEntryAssembly() in the modules' code or the code they reach is the host's assembly in one host, not the
    /// service's: mgms' MinigmzDataSource read its CA bundle from it — embedded in auth's assembly, not in the host's —, and
    /// neither tool said so (round 6, 2.12). A line at each, for a run that stops on a problem; the end of one that does not
    /// puts a join-entry-assembly marker in its place (<see cref="EntryAssemblyUses"/>).
    /// </summary>
    private void EntryAssembly(IReadOnlyList<string> reach)
    {
        foreach (var file in reach.SelectMany(directory => SourceTree.Files(directory, "*.cs")).Distinct(StringComparer.OrdinalIgnoreCase).Where(file => Files.Exists(file) && !Path.GetFileName(file).Equals("Program.cs", StringComparison.OrdinalIgnoreCase)))
        {
            var lines = Files.ReadAllLines(file);
            for (var index = 0; index < lines.Length; index++)
            {
                if (lines[index].Contains("GetEntryAssembly()", StringComparison.Ordinal) && !lines[index].TrimStart().StartsWith("//", StringComparison.Ordinal))
                {
                    report.Notes.Add($"{Relative(file)}:{(index + 1).ToString(CultureInfo.InvariantCulture)}: Assembly.GetEntryAssembly() is the host's assembly in one host, not a service's — what it reads there (an embedded resource, a name, a version) is the host's now; a module's own is typeof(<a type of the module>).Assembly");
                }
            }
        }
    }

    /// <summary>
    /// What one container or one bus has once by a name, two modules' classes of one name or one type give twice — found by
    /// reading progcoder's code, silent in join (round 6, 2.12): MassTransit's ConfigureEndpoints names a consumer's queue by
    /// its class name, so two modules' OrderCreatedConsumer are one receive endpoint; AddGrpcClient&lt;T&gt; adds the typed
    /// client T with TryAddTransient, so a second module's T is the first's client — its name, its address. A line each.
    /// </summary>
    private void OneOfAName(IReadOnlyList<(HostInfo Host, ProjectInfo Project)> modules, string? hostPath = null)
    {
        var consumers = new List<(string Name, string Place, string Module)>();
        var clients = new List<(string Name, string Place, string Module)>();
        var texts = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var registries = new Dictionary<string, (int Index, string Place)>(StringComparer.Ordinal);
        var generic = new List<(string Module, string File, string Text)>();
        var declared = new Dictionary<(string Module, string Name), HashSet<string>>(EqualityComparer<(string Module, string Name)>.Default);
        foreach (var (service, project) in modules)
        {
            foreach (var file in Reach(Path.Combine(root, project.Path)).SelectMany(directory => SourceTree.Files(directory, "*.cs")).Distinct(StringComparer.OrdinalIgnoreCase).Where(Files.Exists))
            {
                var lines = Files.ReadAllLines(file);
                var whole = string.Join('\n', lines);
                (texts.TryGetValue(service.Service, out var known) ? known : texts[service.Service] = []).Add(whole);

                NameKeyedScan(service.Service, file, whole);

                // A class's declaration by its syntax, not a line: progcoder's consumers have their primary constructor's
                // parameters on lines of their own, ": IConsumer<…>" on the next — two pairs of one name, silent (round 7, 1.4).
                if (whole.Contains("IConsumer<", StringComparison.Ordinal))
                {
                    foreach (var type in CSharpSyntaxTree.ParseText(whole).GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>()
                                 .Where(type => type.BaseList?.Types.Any(baseType => baseType.Type is GenericNameSyntax { Identifier.ValueText: "IConsumer" } or QualifiedNameSyntax { Right: GenericNameSyntax { Identifier.ValueText: "IConsumer" } }) == true))
                    {
                        consumers.Add((type.Identifier.ValueText, $"{Relative(file)}:{(type.Identifier.GetLocation().GetLineSpan().StartLinePosition.Line + 1).ToString(CultureInfo.InvariantCulture)}", service.Service));
                    }
                }

                for (var index = 0; index < lines.Length; index++)
                {
                    if (lines[index].TrimStart().StartsWith("//", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    var place = $"{Relative(file)}:{(index + 1).ToString(CultureInfo.InvariantCulture)}";

                    foreach (Match client in Regex.Matches(lines[index], @"\.AddGrpcClient<(?<name>[\w.]+)>\s*\("))
                    {
                        // A client its own project generates from a .proto (<Protobuf Include=…>) is that assembly's type: progcoder's
                        // five CatalogGrpcClient are five types, TryAddTransient keeps each, and the line was false (round 7, 2.1).
                        var name = client.Groups["name"].Value.Split('.')[^1];
                        clients.Add((GeneratedBy(file) is { } generator ? $"{name}|{generator}" : name, place, service.Service));
                    }
                }
            }
        }

        void NameKeyedScan(string owner, string file, string whole)
        {
            // A registry the solution's own code keys by a type's name — eShop's AddSubscription<T, TH>,
            // EventTypes[typeof(T).Name] = typeof(T) —, the types of that name each module declares, and the calls.
            if (NameKeyed().IsMatch(whole))
            {
                foreach (var method in CSharpSyntaxTree.ParseText(whole).GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>().Where(method => method.TypeParameterList is not null))
                {
                    var parameters = method.TypeParameterList!.Parameters.Select(parameter => parameter.Identifier.ValueText).ToList();
                    foreach (var access in method.DescendantNodes().OfType<ElementAccessExpressionSyntax>())
                    {
                        if (access.ArgumentList.Arguments is [{ Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Name", Expression: TypeOfExpressionSyntax { Type: IdentifierNameSyntax keyed } } }] &&
                            parameters.IndexOf(keyed.Identifier.ValueText) is >= 0 and var index)
                        {
                            registries.TryAdd(method.Identifier.ValueText, (index, $"{Relative(file)}:{(access.GetLocation().GetLineSpan().StartLinePosition.Line + 1).ToString(CultureInfo.InvariantCulture)}"));
                        }
                    }
                }
            }

            if (whole.Contains('<', StringComparison.Ordinal))
            {
                generic.Add((owner, file, whole));
            }

            foreach (Match declaration in TypeDeclarationName().Matches(whole))
            {
                var key = (owner, declaration.Groups["name"].Value);
                (declared.TryGetValue(key, out var places) ? places : declared[key] = new HashSet<string>(StringComparer.OrdinalIgnoreCase)).Add(file);
            }
        }

        // And the host's own code, not its modules': eShop's WebApp subscribes to four of the events, each its own type, and
        // the redo's second pass saw one marker where there were four (0.12).
        if (hostPath is not null)
        {
            var moduleDirectories = modules.Select(module => Path.GetDirectoryName(Path.GetFullPath(Path.Combine(root, module.Project.Path)))!).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var hostName = $"{Path.GetFileNameWithoutExtension(hostPath)} (the host)";
            foreach (var file in Reach(Path.GetFullPath(hostPath)).Where(directory => !moduleDirectories.Contains(directory))
                         .SelectMany(directory => SourceTree.Files(directory, "*.cs")).Distinct(StringComparer.OrdinalIgnoreCase).Where(Files.Exists))
            {
                NameKeyedScan(hostName, file, Files.ReadAllText(file).ReplaceLineEndings("\n"));
            }
        }

        static IEnumerable<IGrouping<string, (string Name, string Place, string Module)>> Twice(List<(string Name, string Place, string Module)> found) =>
            found.DistinctBy(item => (item.Name, item.Place)).GroupBy(item => item.Name, StringComparer.Ordinal)
                .Where(group => group.Select(item => item.Place).Distinct(StringComparer.Ordinal).Count() > 1 && group.Select(item => item.Module).Distinct(StringComparer.Ordinal).Count() > 1);

        // Round 6, question 6 (b): a marker at both classes, exit 1 — the endpoint's messages are shared between them as
        // between competing consumers, each module gets some of its own. A consumer whose module names its endpoint —
        // AddConsumer<T>(…).Endpoint(e => e.Name = …), a ConsumerDefinition<T>, ConfigureConsumer<T> on a ReceiveEndpoint
        // of its own — is no longer one of them.
        bool Named(string module, string name) => texts.GetValueOrDefault(module, []).Any(text =>
            Regex.IsMatch(text, $@"AddConsumer<\s*([\w]+\.)*{Regex.Escape(name)}\s*(,[^>]*)?>\s*\([^;]*?\)\s*\.\s*Endpoint\s*\(") ||
            Regex.IsMatch(text, $@"ConsumerDefinition<\s*([\w]+\.)*{Regex.Escape(name)}\s*>") ||
            Regex.IsMatch(text, $@"ConfigureConsumer<\s*([\w]+\.)*{Regex.Escape(name)}\s*>"));
        foreach (var group in Twice([.. consumers.Where(item => !Named(item.Module, item.Name))]))
        {
            var places = group.DistinctBy(item => item.Place, StringComparer.Ordinal).Select(item =>
            {
                var colon = item.Place.LastIndexOf(':');
                var line = int.Parse(item.Place[(colon + 1)..], CultureInfo.InvariantCulture);
                return new CardPlace { File = item.Place[..colon], Line = line, Quote = Files.ReadAllLines(Path.Combine(root, item.Place[..colon])).ElementAtOrDefault(line - 1)?.Trim() ?? string.Empty };
            }).ToList();
            var owners = group.Select(item => item.Module).Distinct(StringComparer.Ordinal).ToList();
            LeftOut.Add(new Card
            {
                Kind = Markers.JoinKind + "consumer-endpoint",
                Key = $"{Markers.JoinKind}consumer-endpoint|{group.Key}",
                Title = $"The consumer {group.Key} is a class of {string.Join(" and ", owners)}: on one bus MassTransit's ConfigureEndpoints names its receive endpoint by the class name, and both are one endpoint",
                Why = $"{string.Join("; ", group.Select(item => $"{item.Module}'s at {item.Place}").Distinct(StringComparer.Ordinal))}. One endpoint, one queue: its messages go to the two classes as to competing consumers, so each module gets only some of its own, and the other's code handles the rest.",
                Choice = $"Give each module's {group.Key} an endpoint name of its own; then run join again.",
                OwnersEdit = true,
                Services = [with(global::System.StringComparer.Ordinal), .. owners],
                Places = places,
            });
        }

        // eShop's redo (0.12): 13 integration events declared in two to four modules each, four subscribed in several. In one
        // process the registry holds one type of a name, the last added; the bus resolves the name to it, and the handlers the
        // other modules registered for their own type of that name are never called — no error, no line. join said
        // "structural verification passed", and its settings step asked for one EventBus:SubscriptionClientName.
        var registered = new List<(string Name, string Place, string Module, string Method)>();
        foreach (var (module, file, text) in generic)
        {
            foreach (Match call in GenericCall().Matches(text))
            {
                if (registries.TryGetValue(call.Groups["method"].Value, out var registry) &&
                    call.Groups["arguments"].Value.Split(',') is var arguments && arguments.Length > registry.Index)
                {
                    var line = text.AsSpan(0, call.Index).Count('\n') + 1;
                    registered.Add((arguments[registry.Index].Trim().Split('.')[^1], $"{Relative(file)}:{line.ToString(CultureInfo.InvariantCulture)}", module, call.Groups["method"].Value));
                }
            }
        }

        foreach (var group in registered.DistinctBy(item => (item.Name, item.Place, item.Module)).GroupBy(item => (item.Name, item.Method)))
        {
            var owners = group.Select(item => item.Module).Distinct(StringComparer.Ordinal).ToList();
            var types = owners.SelectMany(owner => declared.TryGetValue((owner, group.Key.Name), out var found) ? found : Enumerable.Empty<string>()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (owners.Count < 2 || types.Count < 2 || group.Select(item => item.Place).Distinct(StringComparer.Ordinal).Count() < 2)
            {
                continue;
            }

            var registry = registries[group.Key.Method];
            LeftOut.Add(new Card
            {
                Kind = Markers.JoinKind + "name-registry",
                Key = $"{Markers.JoinKind}name-registry|{group.Key.Name}",
                Title = $"{group.Key.Name} is a type of {string.Join(" and ", owners)}: {group.Key.Method} keys its registry by typeof(T).Name ({registry.Place}), and one process holds one type of a name",
                Why = $"{string.Join("; ", group.Select(item => $"{item.Module} at {item.Place}").Distinct(StringComparer.Ordinal))}; the types: {string.Join(", ", types.Select(Relative))}. The last {group.Key.Method} of the name wins: the name resolves to that module's type, and what the other modules registered for their own {group.Key.Name} is never called — silently.",
                Choice = $"Make the modules use one {group.Key.Name} (a project of contracts they share), or key the registry at {registry.Place} by what two types do not share (typeof(T).FullName); then run join again.",
                OwnersEdit = true,
                Services = [with(global::System.StringComparer.Ordinal), .. owners],
                Places = [.. group.DistinctBy(item => item.Place, StringComparer.Ordinal).Select(item =>
                {
                    var colon = item.Place.LastIndexOf(':');
                    var line = int.Parse(item.Place[(colon + 1)..], CultureInfo.InvariantCulture);
                    return new CardPlace { File = item.Place[..colon], Line = line, Quote = Files.ReadAllLines(Path.Combine(root, item.Place[..colon])).ElementAtOrDefault(line - 1)?.Trim() ?? string.Empty };
                })],
                Evidence = [LineAt(registry.Place)],
            });
        }

        foreach (var group in Twice(clients))
        {
            report.Notes.Add($"the typed gRPC client {group.Key.Split('|')[0]} is added by {string.Join(" and ", group.Select(item => $"{item.Module} at {item.Place}").Distinct(StringComparer.Ordinal))} — AddGrpcClient<T> adds T with TryAddTransient: in one container the first one's client (its name, its address) is every module's {group.Key.Split('|')[0]}; give the others a client type of their own, or resolve it by its name (GrpcClientFactory.CreateClient<T>(name))");
        }
    }

    /// <summary>A place (file:line) as "file: its line".</summary>
    private string LineAt(string place)
    {
        var colon = place.LastIndexOf(':');
        var line = int.Parse(place[(colon + 1)..], CultureInfo.InvariantCulture);
        return $"{place[..colon]}: {Files.ReadAllLines(Path.Combine(root, place[..colon])).ElementAtOrDefault(line - 1)?.Trim()}";
    }

    [GeneratedRegex(@"\[\s*typeof\s*\(\s*\w+\s*\)\s*\.\s*Name\s*\]")]
    private static partial Regex NameKeyed();

    [GeneratedRegex(@"\.\s*(?<method>\w+)\s*<(?<arguments>[\w.,\s]+)>\s*\(", RegexOptions.ExplicitCapture)]
    private static partial Regex GenericCall();

    [GeneratedRegex(@"\b(class|record|struct)\s+(?<name>\w+)", RegexOptions.ExplicitCapture)]
    private static partial Regex TypeDeclarationName();

    /// <summary>The project file nearest a source file, where it generates gRPC code from a .proto of its own (a Protobuf item); else null.</summary>
    private string? GeneratedBy(string file)
    {
        var top = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar).Length;
        for (var directory = Path.GetDirectoryName(Path.GetFullPath(file)); directory is not null && directory.Length >= top; directory = Path.GetDirectoryName(directory))
        {
            if (Directory.Exists(directory) && Directory.EnumerateFiles(directory, "*.csproj").FirstOrDefault() is { } project)
            {
                return Files.ReadAllText(project).Contains("<Protobuf ", StringComparison.Ordinal) ? project : null;
            }
        }

        return null;
    }

    /// <summary>
    /// UseHttpsRedirection in the host's program while the host serves no https address — MultiShop, three rounds: "Failed
    /// to determine the https port for redirect" in the log, and the request is not redirected (round 6, 2.12). A line.
    /// </summary>
    internal void HttpsRedirection(string hostProgram)
    {
        var lines = Files.Exists(hostProgram) ? Files.ReadAllLines(hostProgram) : [];
        var index = Array.FindIndex(lines, line => line.Contains("UseHttpsRedirection(", StringComparison.Ordinal) && !line.TrimStart().StartsWith("//", StringComparison.Ordinal));
        if (index < 0)
        {
            return;
        }

        // An address the host serves — a launch profile's applicationUrl, Kestrel's, Urls, an https port —, not any https:// of its
        // settings: the modules' settings moved in on a later run (an authority, a client's address), and the line was gone (round 7, 2.2).
        var directory = Path.GetDirectoryName(hostProgram)!;
        var https = new[] { Path.Combine(directory, "Properties", "launchSettings.json") }.Concat(SettingsFiles(directory))
            .Any(file => Files.Exists(file) && ServedHttps().IsMatch(Files.ReadAllText(file)));
        if (!https)
        {
            report.Notes.Add($"{Relative(hostProgram)}:{(index + 1).ToString(CultureInfo.InvariantCulture)}: UseHttpsRedirection, and the host serves no https address (its launch profiles, its settings) — it does not redirect, and logs \"Failed to determine the https port for redirect\": give the host an https address, or leave the call out");
        }
    }

    /// <summary>An https address a host serves: applicationUrl, Url or Urls with https://, or an https port.</summary>
    [GeneratedRegex(@"""(?:applicationUrl|Url|Urls|ASPNETCORE_URLS)""\s*:\s*""[^""]*https://|""(?:https_port|HTTPS_PORTS|ASPNETCORE_HTTPS_PORT|ASPNETCORE_HTTPS_PORTS)""\s*:", RegexOptions.IgnoreCase)]
    private static partial Regex ServedHttps();

    /// <summary>What adds again each time it runs: a decorator over the last registration, a client's handler or interceptor.</summary>
    [GeneratedRegex(@"^(Decorate|AddInterceptor|AddHttpMessageHandler|AddPolicyHandler|AddResilienceHandler|AddStandardResilienceHandler|AddTransientHttpErrorPolicy)$")]
    private static partial Regex NotIdempotent();

    /// <summary>The statements of each module's ConfigureServices, in the overlay — what join put there and what the module had: (text, file:line).</summary>
    private List<(string Text, string Origin)> ModuleRegistrations(IReadOnlyList<(HostInfo Host, ProjectInfo Project)> modules)
    {
        var found = new List<(string Text, string Origin)>();
        foreach (var (_, project) in modules)
        {
            foreach (var (file, text) in SourceTree.Files(Path.GetDirectoryName(Path.Combine(root, project.Path))!, "*.cs").Where(Files.Exists)
                         .Select(file => (File: file, Text: Files.ReadAllText(file))).Where(source => ModuleDeclaration().IsMatch(source.Text)))
            {
                foreach (var method in CSharpSyntaxTree.ParseText(text).GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>().Where(method => method.Identifier.ValueText == "ConfigureServices"))
                {
                    found.AddRange(Statements(method).Select(statement => (statement.ToString(), $"{Relative(file)}:{ProgramParts.Line(statement).ToString(CultureInfo.InvariantCulture)}")));
                }
            }
        }

        return found;
    }

    /// <summary>Whether two places (file:line) are in the two branches of one if/else: one of them runs.</summary>
    private bool Alternatives(string first, string second)
    {
        static (string File, int Line)? Split(string origin) =>
            origin.LastIndexOf(':') is var at and > 0 && int.TryParse(origin[(at + 1)..], CultureInfo.InvariantCulture, out var line) ? (origin[..at], line) : null;

        if (Split(first) is not { } a || Split(second) is not { } b || !a.File.Equals(b.File, StringComparison.OrdinalIgnoreCase) || a.Line == b.Line ||
            Path.Combine(root, a.File) is var path && !Files.Exists(path))
        {
            return false;
        }

        var tree = CSharpSyntaxTree.ParseText(Files.ReadAllText(path));
        var lines = tree.GetText().Lines;
        if (a.Line > lines.Count || b.Line > lines.Count)
        {
            return false;
        }

        var nodeA = tree.GetRoot().FindToken(lines[a.Line - 1].Start + (lines[a.Line - 1].ToString().Length - lines[a.Line - 1].ToString().TrimStart().Length)).Parent;
        var nodeB = tree.GetRoot().FindToken(lines[b.Line - 1].Start + (lines[b.Line - 1].ToString().Length - lines[b.Line - 1].ToString().TrimStart().Length)).Parent;
        return nodeA is not null && nodeB is not null && nodeA.Ancestors().OfType<IfStatementSyntax>().Any(branch => branch.Else is { } other &&
            ((branch.Statement.Span.Contains(nodeA.Span) && other.Span.Contains(nodeB.Span)) || (other.Span.Contains(nodeA.Span) && branch.Statement.Span.Contains(nodeB.Span))));
    }

    /// <summary>The statements of the solution's own extension methods these texts call, one level: (text, file:line).</summary>
    private List<(string Text, string Origin)> OwnBodies(IEnumerable<(string Text, string Origin)> texts, bool deep = false)
    {
        var own = OwnExtensionMethods();
        var found = new List<(string Text, string Origin)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var current = texts.ToList();

        // Deep: the bodies of the methods those bodies call, in turn — eShop's WebApp program calls AddApplicationServices,
        // which calls AddAuthenticationServices, where the host's AddAuthentication is: one level did not see it (round 7, 1.3).
        for (var level = 0; level < (deep ? 6 : 1) && current.Count > 0; level++)
        {
            var next = new List<(string Text, string Origin)>();
            foreach (var item in current)
            {
                var names = SyntaxFactory.ParseStatement(item.Text).DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>()
                    .Select(call => call.Expression is MemberAccessExpressionSyntax access ? access.Name.Identifier.ValueText : null)
                    .OfType<string>().Where(own.ContainsKey).ToHashSet(StringComparer.Ordinal);

                // The method its own project reaches, not every one of the name: progcoder's modules each have a UseApi of their
                // own, and Basket's statement was bound to Search's, "runs twice … in the method at Search.Api/…" (round 7, 2.1).
                var reach = ReachOf(item.Origin);
                foreach (var name in names)
                {
                    var declared = (DeclaredIn(root).GetValueOrDefault(name) ?? []).Distinct(StringComparer.OrdinalIgnoreCase).Where(Files.Exists).ToList();
                    var reached = declared.Where(file => reach.Any(directory => Path.GetFullPath(file).StartsWith(Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))).ToList();
                    foreach (var file in (reached.Count > 0 ? reached : declared).Where(file => seen.Add(name + "|" + file)))
                    {
                        foreach (var method in CSharpSyntaxTree.ParseText(Files.ReadAllText(file)).GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>()
                                     .Where(method => method.Identifier.ValueText == name && method.ParameterList.Parameters.FirstOrDefault()?.Modifiers.Any(SyntaxKind.ThisKeyword) == true))
                        {
                            next.AddRange(Statements(method).Select(statement => (statement.ToString(), $"{Relative(file)}:{ProgramParts.Line(statement).ToString(CultureInfo.InvariantCulture)}")));
                        }
                    }
                }
            }

            found.AddRange(next);
            current = next;
        }

        return found;
    }

    private readonly Dictionary<string, List<string>> reachOf = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The directories the project of an origin ("file:line", the root's) reaches; empty where no project file is above it.</summary>
    private List<string> ReachOf(string origin)
    {
        var colon = origin.LastIndexOf(':');
        var file = Path.GetFullPath(Path.Combine(root, colon > 1 ? origin[..colon] : origin));
        var top = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar).Length;
        for (var directory = Path.GetDirectoryName(file); directory is not null && directory.Length >= top; directory = Path.GetDirectoryName(directory))
        {
            if (reachOf.TryGetValue(directory, out var known))
            {
                return known;
            }

            if (Directory.Exists(directory) && Directory.EnumerateFiles(directory, "*.csproj").FirstOrDefault() is { } project)
            {
                return reachOf[directory] = Reach(project);
            }
        }

        return [];
    }

    /// <summary>A method's statements, nested blocks' too; an expression body as one.</summary>
    private static IEnumerable<SyntaxNode> Statements(MethodDeclarationSyntax method) =>
        method.Body is { } body
            ? body.DescendantNodes().Where(node => node is ExpressionStatementSyntax or ReturnStatementSyntax)
            : method.ExpressionBody is { } arrow ? [arrow.Expression] : [];

    /// <summary>AddIdentity&lt;TUser, TRole&gt;: Identity.Application its DefaultAuthenticateScheme and DefaultChallengeScheme.</summary>
    [GeneratedRegex(@"\.AddIdentity<")]
    private static partial Regex IdentityDefaults();

    /// <summary>AddAuthentication() with no scheme: its service's one scheme the default, where it had one.</summary>
    [GeneratedRegex(@"\.AddAuthentication\(\s*\)")]
    private static partial Regex BareAuthentication();

    /// <summary>`Type.Member = …` or `Type.Member.Method(…)`, a type by its name (not a local): the member's name; `AppContext.SetSwitch(…)` too.</summary>
    private static string? StaticState(ExpressionSyntax expression, HashSet<string> locals)
    {
        static string? TypeMember(ExpressionSyntax target, HashSet<string> locals) =>
            target is MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax or MemberAccessExpressionSyntax } access &&
            Leftmost(access) is { } type && char.IsUpper(type[0]) && !locals.Contains(type)
                ? access.ToString()
                : null;

        static string? Leftmost(ExpressionSyntax expression) => expression switch
        {
            IdentifierNameSyntax name => name.Identifier.ValueText,
            MemberAccessExpressionSyntax access => Leftmost(access.Expression),
            _ => null,
        };

        return expression switch
        {
            AssignmentExpressionSyntax { Left: MemberAccessExpressionSyntax left } => TypeMember(left, locals),
            InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Expression: MemberAccessExpressionSyntax member, Name.Identifier.ValueText: var method } }
                when method is "Remove" or "Clear" or "Add" or "TryAdd" or "Set" or "Insert" => TypeMember(member, locals),
            InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "AppContext" }, Name.Identifier.ValueText: "SetSwitch" } } => "AppContext's switch",
            _ => null,
        };
    }

    /// <summary>AddAuthentication with a scheme: a string, a constant, an options lambda's DefaultScheme.</summary>
    [GeneratedRegex(@"\.AddAuthentication\(\s*(?:(?<scheme>(?![^()]*=>)[^()\s,][^(),]*?)\s*\)|[^)]*?DefaultScheme\s*=\s*(?<scheme>[^;,}()\r\n]+(?:\([^()]*\))?))")]
    private static partial Regex DefaultScheme();

    /// <summary>A call that reads a value and registers nothing, by its name: GetConnectionString, GetSection, Get&lt;T&gt;, IsDevelopment.</summary>
    [GeneratedRegex("^(Get|Is)(?![a-z])")]
    private static partial Regex Reads();

    /// <summary>
    /// A package's call in a service's own method that join moved into its module, which the host's
    /// program makes too: two programs' one call join made one, this one it cannot take out of the
    /// method — run-aspnetcore's AddApiServices with AddCarter() mapped each Carter endpoint twice.
    /// A marker at the call's line.
    /// </summary>
    private void Twice(List<(string Service, string Name, List<string> Reach)> moved, List<string> host, string hostProgram)
    {
        var made = new Dictionary<string, string>(StringComparer.Ordinal);
        var madeByName = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var text in host)
        {
            foreach (var call in SyntaxFactory.ParseStatement(text).DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>())
            {
                if (call.Expression is MemberAccessExpressionSyntax access)
                {
                    var line = string.Join(" ", text.Split((char[])['\r', '\n', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries));
                    made.TryAdd(access.Name.ToString() + Normalize(call.ArgumentList.ToString()), line);
                    madeByName.TryAdd(access.Name.ToString(), line);
                }
            }
        }

        var own = OwnExtensionMethods();
        var marked = new HashSet<string>(StringComparer.Ordinal);
        var takenOut = new Dictionary<string, List<InvocationExpressionSyntax>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (service, name, reach) in moved)
        {
            foreach (var file in reach.SelectMany(directory => DeclaredIn(directory).GetValueOrDefault(name) ?? []).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var unit = CSharpSyntaxTree.ParseText(Files.ReadAllText(file)).GetCompilationUnitRoot();
                foreach (var method in unit.DescendantNodes().OfType<MethodDeclarationSyntax>().Where(method =>
                             method.Identifier.ValueText == name && method.ParameterList.Parameters.FirstOrDefault()?.Modifiers.Any(SyntaxKind.ThisKeyword) == true))
                {
                    // A local of the method is a value of the module's own: progcoder's AddSqlServer(connectionString: conn!),
                    // each module's conn its own database, was "called here and in the host's program" 21 times, as
                    // catalog-api's block with a conn of its own was in the host's program (round 4, 2.2).
                    var methodLocals = method.DescendantNodes().OfType<VariableDeclaratorSyntax>().Select(variable => variable.Identifier.ValueText)
                        .Concat(method.DescendantNodes().OfType<SingleVariableDesignationSyntax>().Select(variable => variable.Identifier.ValueText))
                        .ToHashSet(StringComparer.Ordinal);
                    foreach (var call in ((SyntaxNode?)method.Body ?? method.ExpressionBody)?.DescendantNodes().OfType<InvocationExpressionSyntax>() ?? [])
                    {
                        if (call.Expression is MemberAccessExpressionSyntax calledAccess && !own.ContainsKey(calledAccess.Name.Identifier.ValueText) &&
                            call.ArgumentList.DescendantNodes().OfType<IdentifierNameSyntax>().Any(identifier => methodLocals.Contains(identifier.Identifier.ValueText) &&
                                !(identifier.Parent is MemberAccessExpressionSyntax member && member.Name == identifier)))
                        {
                            continue;
                        }

                        // The head of a chain — AddHealthChecks() of AddHealthChecks().AddSqlServer(…) — is the
                        // builder the chain adds to: taken out, the chain's own goes too (run-aspnetcore D9); a call in
                        // an argument — GetConnectionString("Database") — is a value, not a registration.
                        // A method of the solution's own the host's program calls too: by its name, its arguments each
                        // program's spelling of the same configuration (progcoder 20–21: AddSwaggerServices in eight
                        // modules' AddApiServices and in the host's program, SwaggerDoc("v1") nine times, silent).
                        // So is a read anywhere — var connection = configuration.GetConnectionString("Database"), IsDevelopment() —:
                        // it registers nothing, and made twice it is no different (run-aspnetcore's Ordering, the second case).
                        if (call.Expression is not MemberAccessExpressionSyntax access || access.Name.Identifier.ValueText == name || Reads().IsMatch(access.Name.Identifier.ValueText) ||
                            call.Parent is MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax } || call.Ancestors().Any(node => node is ArgumentSyntax) ||
                            !(own.ContainsKey(access.Name.Identifier.ValueText)
                                ? madeByName.TryGetValue(access.Name.ToString(), out var hostCall)
                                : made.TryGetValue(access.Name.ToString() + Normalize(call.ArgumentList.ToString()), out hostCall)))
                        {
                            continue;
                        }

                        var line = call.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                        var called = $"{access.Name}{call.ArgumentList}";
                        if (!marked.Add($"{file}:{line.ToString(CultureInfo.InvariantCulture)}"))
                        {
                            continue;
                        }

                        // A call that is once per host (round 4, 2.1: Carter's AddCarter() scans every assembly — a
                        // second maps each endpoint twice): taken out of the method, said in a line; its program, which
                        // called the method, is deleted — the host's program makes the call for every module.
                        if (!own.ContainsKey(access.Name.Identifier.ValueText) && ProgramParts.OncePerHost.Contains(access.Name.Identifier.ValueText))
                        {
                            (takenOut.TryGetValue(file, out var spans) ? spans : takenOut[file] = []).Add(call);
                            report.Notes.Add($"{Relative(file)}:{line.ToString(CultureInfo.InvariantCulture)}: {called} taken out of {name}, which {service}'s module calls — the host's program calls it once for every module ({hostCall}), and a second {access.Name}() makes what it registers twice");
                            continue;
                        }

                        LeftOut.Add(new Card
                        {
                            Kind = Markers.JoinKind + "twice",
                            Key = $"{Markers.JoinKind}twice|{Relative(file)}: {called} in {name}",
                            Title = $"{called} is called here and in the host's program ({hostCall}): one host makes it twice",
                            Why = $"join moved the call of {name} into {service}'s module; the host's program calls {called} for every module already, and in one container what it registers is registered twice{(access.Name.Identifier.ValueText == "AddCarter" ? " — Carter's AddCarter maps each endpoint twice" : string.Empty)}.",
                            Choice = $"Make {called} made once in the host — by the host's program, not by {name}; then run join again.",
                            OwnersEdit = true,
                            Services = [with(global::System.StringComparer.Ordinal), service],
                            Places = [new CardPlace { File = Relative(file), Line = line, Quote = Files.ReadAllLines(file).ElementAtOrDefault(line - 1)?.Trim() ?? string.Empty }],
                        });
                        // With what to do: on a run that stops on a problem the marker is not written, and run-aspnetcore's
                        // AddExceptionHandler was a line without a Do, a marker one run later (round 6, 2.5).
                        report.Notes.Add($"{Relative(file)}:{line.ToString(CultureInfo.InvariantCulture)}: {called} in {name}, which {service}'s module calls — the host's program calls it too: take {called} out of {name} (a join-twice marker says so where join writes)");
                    }
                }
            }
        }

        foreach (var (file, calls) in takenOut)
        {
            var text = Files.ReadAllText(file);
            var edits = new List<(int Start, int Length, string Text)>();
            foreach (var call in calls.DistinctBy(call => call.SpanStart))
            {
                var receiver = ((MemberAccessExpressionSyntax)call.Expression).Expression;

                // services.AddCarter(); — the statement goes; return services.AddCarter(); or
                // services.AddX().AddCarter(); — the receiver stays, what it returns the same collection.
                if (call.Parent is ExpressionStatementSyntax statement && receiver is IdentifierNameSyntax or MemberAccessExpressionSyntax)
                {
                    var (start, length) = SpanEdits.Lines(text, statement.Span);
                    edits.Add((start, length, string.Empty));
                }
                else
                {
                    edits.Add((receiver.Span.End, call.Span.End - receiver.Span.End, string.Empty));
                }
            }

            Files.Write(file, SpanEdits.Apply(text, edits));
        }
    }

    /// <summary>
    /// Where a call is not on its line as the file is — it is in the body of the program's own builder method, which
    /// join writes in place of the call there —, what says so: mgms' "AddMinigmzServiceDefaults is called here" stood on
    /// `var builder = MinigmzHost.CreateBuilder(args, DbTlsMode.VerifyServerCertificate);` (mgms 11, round 5).
    /// </summary>
    private string InBuilder(string file, int line, string name)
    {
        var full = Path.Combine(root, file);
        if (!File.Exists(full) || File.ReadAllLines(full) is not { } lines || line < 1 || line > lines.Length || lines[line - 1].Contains(name, StringComparison.Ordinal))
        {
            return string.Empty;
        }

        return $" — not in this line's text: in the body of the builder method it calls ({lines[line - 1].Trim()}), which join writes in place of the call, its arguments that body's parameters";
    }

    /// <summary>
    /// A section of the host's program in an order every program's keeps: a statement after all that came before it in any
    /// program — mgms' dice called AddGameHealthChecker("dice") before ConfigureMinigmzServices, which admin's program had
    /// placed first, and the shared method, which reads the collection, took the host for no game (round 5, question 5).
    /// Programs that agree give the order they gave before; where two put statements in opposite orders, the first
    /// program's stands and a line names them.
    /// </summary>
    private void KeepEachOrder(List<Moved> section, List<(string Service, List<Moved> Items)> sequences)
    {
        var index = new Dictionary<Moved, int>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < section.Count; i++)
        {
            index[section[i]] = i;
        }

        var next = section.ToDictionary<Moved, Moved, List<(Moved To, string Service)>>(item => item, _ => [], ReferenceEqualityComparer.Instance);
        var incoming = section.ToDictionary<Moved, Moved, int>(item => item, _ => 0, ReferenceEqualityComparer.Instance);
        foreach (var (service, items) in sequences)
        {
            var known = items.Where(index.ContainsKey).ToList();
            for (var i = 1; i < known.Count; i++)
            {
                if (!ReferenceEquals(known[i - 1], known[i]) && !next[known[i - 1]].Any(edge => ReferenceEquals(edge.To, known[i])))
                {
                    next[known[i - 1]].Add((known[i], service));
                    incoming[known[i]]++;
                }
            }
        }

        var ordered = new List<Moved>();
        var left = new SortedSet<int>(Enumerable.Range(0, section.Count));
        while (left.Count > 0)
        {
            var free = left.Where(i => incoming[section[i]] == 0).Cast<int?>().FirstOrDefault();
            if (free is null)
            {
                // Opposite orders: the earlier of the order before stands, said with the two statements and whose programs
                // put them how — MultiShop's line named two places of one program and not the other; run-aspnetcore's said
                // "keeps the first program's" of an order that was not (round 6, 2.3, 2.4).
                var stuck = left.Select(i => section[i]).ToList();
                free = left.Min;
                var first = section[free.Value];
                var pair = stuck.Where(other => !ReferenceEquals(other, first))
                    .Select(other => (Other: other,
                        Ahead: sequences.FirstOrDefault(sequence => Before(sequence.Items, first, other)).Service,
                        Behind: sequences.FirstOrDefault(sequence => Before(sequence.Items, other, first)).Service))
                    .FirstOrDefault(candidate => candidate.Ahead is not null && candidate.Behind is not null);
                // The one the host's program has first as written: what handles every module's errors goes to the front of the
                // pipeline after this — run-aspnetcore's line said MapCarter() first, and UseExceptionHandler stood ahead (round 7, 2.3).
                var hostFirst = pair.Other is not null && ProgramParts.Stage(pair.Other.Text) < ProgramParts.Stage(first.Text) ? pair.Other : first;
                report.Notes.Add(pair.Other is not null
                    ? $"{Short(first)} and {Short(pair.Other)}: {pair.Ahead}'s program has the first ahead, {pair.Behind}'s the second — opposite orders; the host's program has {Short(hostFirst)} first; see that it is the order the shared code needs"
                    : $"{string.Join(", ", stuck.Take(6).Select(Short))}: the services' programs have these statements in opposite orders — the host's program has them in this order; see that it is the order the shared code needs");
            }

            var item = section[free.Value];
            left.Remove(free.Value);
            ordered.Add(item);
            foreach (var (to, _) in next[item])
            {
                incoming[to]--;
            }
        }

        // One line a section, each statement that moved ahead with what it passed (mgms: 14 such lines were noise).
        var moved = new List<string>();
        for (var i = 0; i < ordered.Count; i++)
        {
            var overtaken = ordered.Skip(i + 1).Where(other => index[other] < index[ordered[i]]).Select(Short).ToList();
            if (overtaken.Count > 0)
            {
                moved.Add($"{Short(ordered[i])} before {overtaken[0]}{(overtaken.Count > 1 ? $" and {(overtaken.Count - 1).ToString(CultureInfo.InvariantCulture)} more" : string.Empty)}");
            }
        }

        if (moved.Count > 0)
        {
            report.Notes.Add($"the host's program keeps each service's order — a statement after all that came before it in any program, so these come earlier than in the first program: {string.Join("; ", moved)}");
        }

        section.Clear();
        section.AddRange(ordered);

        static bool Before(List<Moved> items, Moved one, Moved other) =>
            items.FindIndex(item => ReferenceEquals(item, one)) is var at and >= 0 && items.FindIndex(item => ReferenceEquals(item, other)) is var then and >= 0 && at < then;

        // A statement by its text, short, and its place: ms-sample read "ahead of where … and 4 more" without the statements.
        static string Short(Moved item) =>
            $"{(Regex.Replace(item.Text.Trim(), @"\s+", " ") is var text && text.Length > 80 ? text[..80] + "…" : text)} ({item.Origin})";
    }

    /// <summary>Each pipeline statement's side of routing and authentication in its program, by the host's statement.</summary>
    private readonly Dictionary<Moved, int> pipelineSides = [];

    /// <summary>Whether the joined code registers antiforgery: the host's UseAntiforgery() goes after its authentication.</summary>
    private bool antiforgeryRegistered;

    /// <summary>UseAuthentication, UseAuthorization, UseAntiforgery that the services with middleware between routing and them called.</summary>
    private readonly HashSet<string> betweenAuthentication = new(StringComparer.Ordinal);

    /// <summary>What registers antiforgery's services: AddAntiforgery, MVC with views, Razor Pages, Razor components.</summary>
    [GeneratedRegex(@"\.Add(?:Antiforgery|ControllersWithViews|RazorPages|RazorComponents|Mvc)\b")]
    private static partial Regex AntiforgeryServices();

    /// <summary>What registers authentication: AddAuthentication, ASP.NET Core Identity.</summary>
    [GeneratedRegex(@"\.Add(?:Authentication|Identity|DefaultIdentity)\b|\.AddIdentity<")]
    private static partial Regex AuthenticationServices();

    /// <summary>What a service with middleware between routing and authentication calls after it, in WebApplication's order.</summary>
    private static readonly string[] AuthenticationCalls = ["UseAuthentication", "UseAuthorization", "UseAntiforgery"];

    private static string BeforeRoutingNote(string origin, string? name, string service) =>
        $"{origin}: {name ?? "its block"} stood before UseRouting in {service}'s program, after the authentication WebApplication adds first there; in the host it runs before UseModuleRouting()'s authentication, without the user";

    /// <summary>The side after routing of a program that registers no authentication and calls no UseAuthentication: after routing only.</summary>
    private const int AfterRoutingOnly = 3;

    private static string SideName(int side) => side switch
    {
        0 => "before routing and authentication",
        1 => "between routing and authentication",
        AfterRoutingOnly => "after routing, in a program without authentication,",
        _ => "after routing and authentication",
    };

    /// <summary>
    /// The side of routing and authentication each pipeline statement of a program stands on: 0 before UseRouting (or before
    /// UseAuthentication, routing left to WebApplication), 1 between an explicit UseRouting and UseAuthentication/UseAuthorization,
    /// 2 after them — and every statement of a program that calls none of them, as WebApplication adds them first.
    /// </summary>
    private static Func<StatementSyntax, int> Sides(List<StatementSyntax> statements, bool authenticates)
    {
        static bool AuthenticatesToo(StatementSyntax statement) => !Regex.IsMatch(statement.ToString(), @"\bauthentication\s*:\s*false\b");
        var names = statements.Select(ProgramParts.Called).ToList();

        // Without authentication services and an explicit UseAuthentication, what stands after routing is after routing only:
        // UseModuleRouting() and WebApplication add authentication where it is registered (progcoder's gRPC services).
        var after = authenticates || names.Any(name => name is "UseAuthentication" or "UseAuthorization") ? 2 : AfterRoutingOnly;
        var routing = names.FindIndex(name => name is "UseRouting" or "UseModuleRouting");
        var authentication = names.FindIndex(name => name is "UseAuthentication" or "UseAuthorization");
        if (routing >= 0 && names[routing] == "UseModuleRouting" && AuthenticatesToo(statements[routing]))
        {
            authentication = authentication < 0 ? routing : Math.Min(authentication, routing);
        }

        return statement =>
        {
            var index = statements.IndexOf(statement);
            if (index < 0 || (routing < 0 && authentication < 0))
            {
                return index < 0 ? 0 : after;
            }

            var first = routing < 0 ? authentication : authentication < 0 ? routing : Math.Min(routing, authentication);
            return index < first ? 0
                : routing >= 0 && authentication > routing && index > routing && index < authentication ? 1
                : after;
        };
    }

    /// <summary>The host's program with the statements in: each section at its place, the usings the services' had and the host has not, ValidateModules and UseModuleRouting.</summary>
    private void WriteHostProgram(string file, ProgramParts host, List<Moved> before, List<Moved> registrations, List<Moved> pipeline, List<Moved> after, List<string> usings)
    {
        var text = Files.ReadAllText(file);
        var newLine = Markers.NewLineOf(text);
        var hostStatements = host.Root.Members.OfType<GlobalStatementSyntax>().Select(global => global.Statement).ToList();
        var routing = hostStatements.FirstOrDefault(statement => ProgramParts.Called(statement) == "UseModuleRouting");

        // The pipeline in the order one process needs: what handles every module's errors first, then
        // the services' middleware as they had it, the modules' routing, and last what ends the
        // pipeline or needs routing before it (Ocelot, UseEndpoints, a SPA) — MultiShop's gateway
        // answered every request before the modules' endpoints.
        // mgms Д6 (c9): UseModuleRouting() — routing, authentication, authorization — was written after every service's
        // middleware, and veg's UseRPS, after UseAuthentication in its program, limited by IP, not by the player. Each
        // statement goes on the side of them it stood on in its program.
        var front = pipeline.Where(statement => ProgramParts.Stage(statement.Text) < 0).ToList();
        var tail = pipeline.Where(statement => ProgramParts.Stage(statement.Text) > 0).OrderBy(statement => ProgramParts.Stage(statement.Text)).ToList();
        var middle = pipeline.Where(statement => ProgramParts.Stage(statement.Text) == 0).ToList();
        var ahead = middle.Where(statement => pipelineSides.GetValueOrDefault(statement) == 0).ToList();
        var between = middle.Where(statement => pipelineSides.GetValueOrDefault(statement) == 1).ToList();
        var behind = middle.Where(statement => pipelineSides.GetValueOrDefault(statement) >= 2).ToList();
        pipeline.Clear();
        pipeline.AddRange(front.Concat(ahead));

        // The UseModuleRouting() of a host join made in this run is join's own: where services had middleware between routing
        // and authentication, the three-part form takes its place (progcoder's Monolith, c9 fixes). A host's own is the owner's.
        var replaced = routing is not null && report.HostCreated && between.Count > 0 &&
                       routing.ToString().Trim() == $"{host.App}.UseModuleRouting();" ? routing : null;

        // The host's own UseAntiforgery(), in a program that leaves routing to WebApplication: before the UseModuleRouting()
        // join writes, it sees no endpoint and checks nothing, and UseModuleRouting() — or the three-part form's — adds
        // antiforgery after authentication. eShop's WebApp (0.12's trial): two UseAntiforgery() in the joined pipeline.
        var ownAntiforgery = routing is null && !hostStatements.Any(statement => ProgramParts.Called(statement) == "UseRouting")
            ? hostStatements.Where(statement => statement.ToString().Trim() == $"{host.App}.UseAntiforgery();").ToList()
            : [];
        foreach (var statement in ownAntiforgery)
        {
            report.Notes.Add($"{Relative(file)}:{ProgramParts.Line(statement).ToString(CultureInfo.InvariantCulture)}: {host.App}.UseAntiforgery() taken out — before UseModuleRouting() it sees no endpoint; UseModuleRouting() adds antiforgery after authentication");
        }
        if (routing is null || replaced is not null)
        {
            // FusionModules' extension: a host of its own may not import it (ms-sample's ModulesHost).
            if (!host.Root.Usings.Any(directive => directive.Name?.ToString() == "FusionModules"))
            {
                usings.Add("using FusionModules;");
            }

            if (between.Count == 0)
            {
                pipeline.Add(new Moved($"{host.App}.UseModuleRouting();", "join: the modules' endpoints routed by FusionModules", "routing"));
            }
            else
            {
                // What stood between routing and authentication stays there (progcoder's UseSerilogReqLogging, eShop's
                // UseIdentityServer): routing alone, that middleware, then what those services called — antiforgery last,
                // never before authentication.
                pipeline.Add(new Moved($"{host.App}.UseModuleRouting(authentication: false, authorization: false, antiforgery: false);", "join: the modules' endpoints routed by FusionModules", "routing"));
                pipeline.AddRange(between);
                // Antiforgery after authentication, as WebApplication puts it: where a service called it, or where the joined
                // code registers it (MVC with views, Razor Pages, Razor components) — UseModuleRouting's own would stand
                // before authentication here, its tokens checked without the user. A module without it is not affected:
                // the middleware checks only endpoints that ask for it.
                if (antiforgeryRegistered || ownAntiforgery.Count > 0)
                {
                    betweenAuthentication.Add("UseAntiforgery");
                }

                foreach (var call in AuthenticationCalls.Where(betweenAuthentication.Contains))
                {
                    pipeline.Add(new Moved($"{host.App}.{call}();", "join: what the services called after their middleware between routing and it", "routing"));
                }
            }

            pipeline.AddRange(behind);
            pipeline.AddRange(tail);
            tail.Clear();
        }
        else
        {
            // The host's own UseModuleRouting(): what stood after routing goes after it, with what needs routing.
            foreach (var statement in between)
            {
                report.Notes.Add($"{statement.Origin}: stood between routing and authentication in its program; the host's own UseModuleRouting() authenticates before it");
            }

            tail.InsertRange(0, between.Concat(behind));
        }

        string Block(IReadOnlyList<Moved> statements) => string.Concat(statements.Select(statement => statement.Text.ReplaceLineEndings(newLine) + newLine));
        var edits = new List<(int Position, string Text)>();
        if (before.Count > 0)
        {
            edits.Add((host.Create.SpanStart, Block(before)));
        }

        // ValidateModules on the builder, where FusionModules' generator writes it for the host.
        if (generator && !host.Create.ToString().Contains("ValidateModules", StringComparison.Ordinal) &&
            host.Create is LocalDeclarationStatementSyntax { Declaration.Variables: [{ Initializer.Value: { } created }] })
        {
            edits.Add((created.Span.End, ".ValidateModules()"));
        }

        if (registrations.Count > 0)
        {
            edits.Add((host.Build.SpanStart, Block(registrations)));
        }

        if (pipeline.Count > 0)
        {
            edits.Add(((routing ?? host.Run).SpanStart, Block(pipeline)));
        }

        // The host's UseModuleRouting() the three-part form replaces: its line goes, after the pipeline inserted before it.
        if (replaced is not null)
        {
            edits.Add((replaced.FullSpan.End, string.Empty));
        }

        if (tail.Count > 0)
        {
            edits.Add((routing!.FullSpan.End, (text[..routing.FullSpan.End].EndsWith('\n') ? string.Empty : newLine) + Block(tail)));
        }

        if (after.Count > 0)
        {
            edits.Add((host.Run.FullSpan.End, (text[..host.Run.FullSpan.End].EndsWith('\n') ? string.Empty : newLine) + Block(after)));
        }

        foreach (var statement in ownAntiforgery)
        {
            edits.Add((statement.FullSpan.End, string.Empty));
        }

        // From the end, so that the earlier positions stand.
        foreach (var (position, inserted) in edits.OrderByDescending(edit => edit.Position))
        {
            text = text.Insert(position, inserted);
            if (replaced is not null && position == replaced.FullSpan.End && inserted.Length == 0)
            {
                text = text.Remove(replaced.SpanStart, replaced.FullSpan.End - replaced.SpanStart);
            }

            if (inserted.Length == 0 && ownAntiforgery.FirstOrDefault(statement => statement.FullSpan.End == position) is { } own)
            {
                text = text.Remove(own.FullSpan.Start, own.FullSpan.Length);
            }
        }

        var present = host.Root.Usings.Select(directive => directive.ToString().Trim()).ToHashSet(StringComparer.Ordinal);
        var missing = usings.Distinct(StringComparer.Ordinal).Where(directive => !present.Contains(directive) && !directive.StartsWith("global ", StringComparison.Ordinal)).ToList();
        if (missing.Count > 0)
        {
            var insertAt = host.Root.Usings.Count > 0 ? host.Root.Usings.Last().FullSpan.End : 0;
            text = text.Insert(insertAt, string.Concat(missing.Select(directive => directive + newLine)));
            addedUsings.UnionWith(missing);
        }

        Files.Write(file, text);

        // Where each moved statement stands now: a build error at one of its lines names where it came from.
        // In the order they were inserted, which is the program's: a first line many statements share
        // (builder.Services) is found after the statement before it.
        var lines = text.Split('\n').Select(line => line.TrimEnd('\r')).ToArray();
        var from = 0;
        foreach (var statement in before.Concat(registrations).Concat(pipeline).Concat(tail).Concat(after))
        {
            var own = statement.Text.ReplaceLineEndings("\n").Split('\n');
            var index = Enumerable.Range(from, Math.Max(0, lines.Length - from - own.Length + 1))
                .FirstOrDefault(start => own.Select((line, offset) => lines[start + offset] == line).All(same => same), -1);
            if (index < 0)
            {
                continue;
            }

            for (var line = 0; line < own.Length; line++)
            {
                hostOrigins[index + 1 + line] = (statement.Origin, statement.Into);
            }

            from = index + own.Length;
        }
    }

    /// <summary>The statements of a module's Configure, each with its origin: what the host's pipeline runs of the module's.</summary>
    private List<(string Text, string Origin)> ModuleConfigure(string directory)
    {
        foreach (var file in SourceTree.Files(directory, "*.cs"))
        {
            var text = Files.ReadAllText(file);
            if (!ModuleDeclaration().IsMatch(text))
            {
                continue;
            }

            return [.. CSharpSyntaxTree.ParseText(text).GetCompilationUnitRoot().DescendantNodes().OfType<MethodDeclarationSyntax>()
                .Where(method => method.Identifier.ValueText == "Configure" && method.Modifiers.Any(SyntaxKind.OverrideKeyword))
                .SelectMany(method => method.Body?.Statements.Select(statement => (SyntaxNode)statement) ?? (method.ExpressionBody is { } arrow ? [arrow.Expression] : []))
                .Select(node => (Text: node is StatementSyntax ? node.ToString() : node + ";", Origin: $"{Relative(file)}:{(node.GetLocation().GetLineSpan().StartLinePosition.Line + 1).ToString(CultureInfo.InvariantCulture)}"))];
        }

        return [];
    }

    /// <summary>The solution's own extension methods a module's ConfigureServices calls, by name.</summary>
    private static List<string> OwnCallsInModule(string directory, Dictionary<string, List<(string Receiver, int Parameters)>> own)
    {
        foreach (var file in SourceTree.Files(directory, "*.cs"))
        {
            var text = Files.ReadAllText(file);
            if (!ModuleDeclaration().IsMatch(text))
            {
                continue;
            }

            return [.. CSharpSyntaxTree.ParseText(text).GetCompilationUnitRoot().DescendantNodes().OfType<MethodDeclarationSyntax>()
                .Where(method => method.Identifier.ValueText == "ConfigureServices")
                .SelectMany(method => ((SyntaxNode?)method.Body ?? method.ExpressionBody)?.DescendantNodes().OfType<InvocationExpressionSyntax>() ?? [])
                .Select(call => call.Expression is MemberAccessExpressionSyntax access ? access.Name.Identifier.ValueText : null)
                .OfType<string>().Where(own.ContainsKey).Distinct(StringComparer.Ordinal)];
        }

        return [];
    }

    /// <summary>The app's calls of a block when each maps endpoints (Map…) and none adds middleware: their names; else none.</summary>
    private static List<string> OnlyMaps(StatementSyntax block, string app)
    {
        var calls = block.DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Select(call => call.Expression is MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax receiver, Name: var called } && receiver.Identifier.ValueText == app ? called.Identifier.ValueText : null)
            .OfType<string>().ToList();
        return calls.Count > 0 && calls.All(called => called.StartsWith("Map", StringComparison.Ordinal))
            ? [.. calls.Distinct(StringComparer.Ordinal).Select(called => called + "()")]
            : [];
    }

    /// <summary>
    /// Where in a service's module a statement of its program goes when the host cannot compile it:
    /// the module's method (ConfigureServices or Configure) at its line, or its class where it has none.
    /// </summary>
    private string ModulePlace(string directory, string method)
    {
        foreach (var file in SourceTree.Files(directory, "*.cs"))
        {
            var text = Files.ReadAllText(file);
            if (ModuleDeclaration().Match(text) is not { Success: true } module)
            {
                continue;
            }

            var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
            var at = Array.FindIndex(lines, line => line.Contains($" {method}(", StringComparison.Ordinal) && line.Contains("override", StringComparison.Ordinal));
            var classLine = text[..module.Index].Count(c => c == '\n') + 1;
            return at >= 0
                ? $"{module.Groups["name"].Value}.{method} in {Relative(file)}:{(at + 1).ToString(CultureInfo.InvariantCulture)}"
                : $"a new override of {method} in {module.Groups["name"].Value}, {Relative(file)}:{classLine.ToString(CultureInfo.InvariantCulture)}";
        }

        return $"the module's {method}";
    }

    [GeneratedRegex(@"Filters\s*\.\s*Add\s*(<\s*AuthorizeFilter\s*>|\(\s*new\s+(Microsoft\.AspNetCore\.Mvc\.Authorization\.)?AuthorizeFilter\b)")]
    private static partial Regex GlobalAuthorizeFilter();

    /// <summary>
    /// What to write in place of a global AuthorizeFilter, by its places (MultiShop D2, round 4, 3.2):
    /// the attribute with the policy's schemes — known from the policy's builder, not "..." —, the
    /// service's controllers that lack one, the line of the filter, and the policy's local that only
    /// the filter read, which would go into the host's program dead.
    /// </summary>
    private string AuthorizeFilterDo(string program, StatementSyntax statement)
    {
        string At(SyntaxNode node) => $"{Relative(program)}:{(node.GetLocation().GetLineSpan().StartLinePosition.Line + 1).ToString(CultureInfo.InvariantCulture)}";
        var filter = statement.DescendantNodes().OfType<InvocationExpressionSyntax>().FirstOrDefault(call => GlobalAuthorizeFilter().IsMatch(call.ToString()) && call.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Add" });

        // The service's controllers that say nothing of authorization themselves.
        var controllers = new List<string>();
        foreach (var file in SourceTree.Files(Path.GetDirectoryName(program)!, "*.cs"))
        {
            var lines = Files.ReadAllLines(file);
            for (var index = 0; index < lines.Length; index++)
            {
                if (ControllerClass().IsMatch(lines[index]) &&
                    !lines.Skip(Math.Max(0, index - 4)).Take(Math.Min(index, 4)).Any(line => line.Contains("[Authorize", StringComparison.Ordinal) || line.Contains("[AllowAnonymous", StringComparison.Ordinal)))
                {
                    controllers.Add($"{Relative(file)}:{(index + 1).ToString(CultureInfo.InvariantCulture)}");
                }
            }
        }

        var on = controllers.Count == 0 ? string.Empty : $" ({string.Join(", ", controllers.Take(8))}{(controllers.Count > 8 ? $" and {(controllers.Count - 8).ToString(CultureInfo.InvariantCulture)} more" : string.Empty)})";
        return $"Make this service's controllers{on} authorize as the filter did, and take the filter out of the statement at {(filter is null ? At(statement) : At(filter))}; then run join again.";
    }

    [GeneratedRegex(@"\bclass\s+\w+\s*(?:<[^>]*>)?\s*:\s*(?:[\w.]+\.)?(?:ControllerBase|Controller)\b")]
    private static partial Regex ControllerClass();

    [GeneratedRegex(@"\b(ContentRootPath|ContentRootFileProvider|WebRootPath|WebRootFileProvider)\b")]
    private static partial Regex ContentRoot();

    [GeneratedRegex(@"class\s+(?<name>\w+)\s*:\s*(global::)?(FusionModules\.)?ModuleBase\b")]
    private static partial Regex ModuleDeclaration();

    /// <summary>The namespaces a project imports for every file: its &lt;Using&gt; items and its sources' <c>global using</c> directives, as plain usings.</summary>
    private static IEnumerable<string> GlobalUsings(string projectPath)
    {
        var fromProject = (Files.Exists(projectPath) ? ProjectFile.Load(projectPath).Items("Using") : []).Where(name => name.Length > 0).Select(name => $"using {name};");
        var fromSources = SourceTree.Files(Path.GetDirectoryName(projectPath)!, "*.cs")
            .SelectMany(file => GlobalUsing().Matches(Files.ReadAllText(file)).Select(match => $"using {match.Groups["rest"].Value.Trim()};"));
        return fromProject.Concat(fromSources).Distinct(StringComparer.Ordinal).ToList();
    }

    [GeneratedRegex(@"^\s*global\s+using\s+(?<rest>[^;]+);", RegexOptions.Multiline)]
    private static partial Regex GlobalUsing();

    /// <summary>A statement's text with the locals renamed: identifiers only, never a member's name.</summary>
    private static string Renamed(SyntaxNode statement, IReadOnlyDictionary<string, string> renames)
    {
        var tokens = statement.DescendantTokens()
            .Where(token => token.IsKind(SyntaxKind.IdentifierToken) && renames.ContainsKey(token.ValueText) &&
                            !(token.Parent is IdentifierNameSyntax name && name.Parent is MemberAccessExpressionSyntax access && access.Name == name))
            .ToList();
        return statement.ReplaceTokens(tokens, (token, _) => SyntaxFactory.Identifier(token.LeadingTrivia, renames[token.ValueText], token.TrailingTrivia)).ToString();
    }

    /// <summary>The leftmost name of a chain of calls and members: builder of builder.Services.AddApiVersioning(…).</summary>
    private static string? OfBuilder(ExpressionSyntax? expression) => expression switch
    {
        IdentifierNameSyntax name => name.Identifier.ValueText,
        MemberAccessExpressionSyntax access => OfBuilder(access.Expression),
        InvocationExpressionSyntax call => OfBuilder(call.Expression),
        ElementAccessExpressionSyntax element => OfBuilder(element.Expression),
        _ => null,
    };

    /// <summary>The locals statements declare at their top level.</summary>
    private static IEnumerable<string> Declared(IEnumerable<StatementSyntax> statements) =>
        statements.OfType<LocalDeclarationStatementSyntax>().SelectMany(declaration => declaration.Declaration.Variables).Select(variable => variable.Identifier.ValueText);

    /// <summary>
    /// The first method of the solution's own the statement calls that the service's code reaches in some
    /// files and the other modules' code declares in others: one name, two methods, ambiguous where every
    /// module is in reach. Null when there is none.
    /// </summary>
    private string? Ambiguous(StatementSyntax statement, IReadOnlyList<string> reach, IReadOnlyList<string> allReach, Dictionary<string, List<(string Receiver, int Parameters)>> own)
    {
        foreach (var name in statement.DescendantNodes().OfType<InvocationExpressionSyntax>()
                     .Select(call => call.Expression is MemberAccessExpressionSyntax access ? access.Name.Identifier.ValueText : null)
                     .OfType<string>().Where(own.ContainsKey).Distinct(StringComparer.Ordinal))
        {
            var mine = reach.SelectMany(directory => DeclaredIn(directory).GetValueOrDefault(name) ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (mine.Count > 0 && allReach.SelectMany(directory => DeclaredIn(directory).GetValueOrDefault(name) ?? []).Any(file => !mine.Contains(file)))
            {
                return name;
            }
        }

        return null;
    }

    /// <summary>A statement's text without its whitespace: two programs' one call, however laid out, are one.</summary>
    private static string Normalize(string text) => Regex.Replace(text, @"\s+", string.Empty);

    /// <summary>
    /// The Do of one call text with a local each program declares: eShop's AddDefaultOpenApi(withApiVersioning) in three programs,
    /// each 'withApiVersioning' the same AddApiVersioning(…) — c8 said "in place of 'withApiVersioning', the expression it holds",
    /// c10 said only "with what every module needs of it", and the session wrote a method of its own for it (c10, eShop 8).
    /// The same expression in each program: that it is, and the expression; other ones: each value and its place.
    /// </summary>
    private string LocalsDo(string name, List<string> locals, string program, string firstProgram)
    {
        var values = locals.Select(local => (Local: local, Here: LocalValue(program, local), There: LocalValue(firstProgram, local))).ToList();
        if (values.Count > 0 && values.All(value => value.Here is not null && value.There is not null && Normalize(value.Here.Value.Value) == Normalize(value.There.Value.Value)))
        {
            return $"Make {name} called once in the host, with {string.Join(", ", values.Select(value => $"'{value.Local}'"))} written as the expression {(values.Count == 1 ? "it holds" : "each holds")}, the same in each program: " +
                   $"{string.Join("; ", values.Select(value => (values.Count == 1 ? string.Empty : $"'{value.Local}' ") + value.Here!.Value.Value))}; then run join again.";
        }

        var known = values.Where(value => value.Here is not null || value.There is not null)
            .Select(value => $"'{value.Local}' is {string.Join(", ", new[] { value.There, value.Here }.OfType<(string Value, string Place)>().Select(item => $"{item.Value} at {item.Place}"))}").ToList();
        return $"Make {name} called once in the host, with what every module needs of it{(known.Count > 0 ? $" — {string.Join("; ", known)}" : string.Empty)}; then run join again.";
    }

    /// <summary>A local of a program's top-level statements: its initializer, comments out, on one line, and the declaration's place; null where none.</summary>
    private (string Value, string Place)? LocalValue(string program, string local)
    {
        var full = Path.GetFullPath(Path.Combine(root, program));
        if ((programTexts.TryGetValue(full, out var read) ? read : Files.Exists(full) ? Files.ReadAllText(full) : null) is not { } text)
        {
            return null;
        }

        var variable = CSharpSyntaxTree.ParseText(text).GetCompilationUnitRoot().Members.OfType<GlobalStatementSyntax>()
            .Select(global => global.Statement).OfType<LocalDeclarationStatementSyntax>()
            .SelectMany(declaration => declaration.Declaration.Variables).FirstOrDefault(candidate => candidate.Identifier.ValueText == local);
        if (variable?.Initializer?.Value is not { } value)
        {
            return null;
        }

        var bare = value.ReplaceTrivia(value.DescendantTrivia().Where(trivia => trivia.IsKind(SyntaxKind.SingleLineCommentTrivia) || trivia.IsKind(SyntaxKind.MultiLineCommentTrivia)), (_, _) => default);
        var shown = Regex.Replace(bare.ToString(), @"\s+", " ").Trim();
        return (shown.Length > 200 ? shown[..180] + "…" : shown, $"{program}:{ProgramParts.Line(variable).ToString(CultureInfo.InvariantCulture)}");
    }

    /// <summary>
    /// The extension methods the solution's own code declares: a call of one of them is the solution's,
    /// a call of any other a package's (rule 11). By the declaration's name, as the solution writes it.
    /// </summary>
    private Dictionary<string, List<(string Receiver, int Parameters)>> OwnExtensionMethods()
    {
        var own = new Dictionary<string, List<(string Receiver, int Parameters)>>(StringComparer.Ordinal);
        foreach (Match match in SourceTree.Files(root).SelectMany(file => OwnExtension().Matches(Files.ReadAllText(file))))
        {
            var receiver = match.Groups["receiver"].Value.Split('.')[^1].Split('<')[0].TrimEnd('?');
            // A params array takes any number of arguments: progcoder's AddMessageBroker(cfg, params string[] …)
            // called with six names was "a package's (rule 11: idempotent)" — its second AddMassTransit stops the start (2.3).
            var parameters = Regex.IsMatch(match.Groups["rest"].Value, @"\bparams\b")
                ? int.MaxValue
                : match.Groups["rest"].Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Length;
            (own.TryGetValue(match.Groups["name"].Value, out var list) ? list : own[match.Groups["name"].Value] = []).Add((receiver, parameters));
        }

        return own;
    }

    /// <summary>
    /// Whether a call of this name returns the builder it is called on, so that a call chained after it is on the
    /// application too. A package's middleware method does by convention (UseStaticFiles, UseSwaggerUI); the solution's
    /// own does only when each extension method of that name it declares returns its receiver's type or an
    /// application builder — a UseX that returns another builder ends the chain on the application.
    /// </summary>
    private bool ReturnsItsBuilder(string name)
    {
        if (!DeclaredIn(root).TryGetValue(name, out var files))
        {
            return true;
        }

        static string Bare(TypeSyntax type) => type.ToString().Split('.')[^1].Split('<')[0].TrimEnd('?').Trim();
        foreach (var file in files.Distinct(StringComparer.OrdinalIgnoreCase).Where(Files.Exists))
        {
            foreach (var method in CSharpSyntaxTree.ParseText(Files.ReadAllText(file)).GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>()
                         .Where(method => method.Identifier.ValueText == name && method.ParameterList.Parameters.FirstOrDefault() is { } first && first.Modifiers.Any(SyntaxKind.ThisKeyword)))
            {
                var returned = Bare(method.ReturnType);
                if (returned != Bare(method.ParameterList.Parameters[0].Type!) && returned is not ("IApplicationBuilder" or "WebApplication"))
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>The directories a project's code reaches: its own and its project references', transitively.</summary>
    private static List<string> Reach(string projectFile)
    {
        var reached = new List<string>();
        var queue = new Queue<string>([Path.GetFullPath(projectFile)]);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (queue.Count > 0)
        {
            var next = queue.Dequeue();
            if (!visited.Add(next) || !Files.Exists(next))
            {
                continue;
            }

            reached.Add(Path.GetDirectoryName(next)!);
            try
            {
                var project = System.Xml.Linq.XDocument.Parse(Files.ReadAllText(next));
                foreach (var reference in project.Descendants().Where(element => element.Name.LocalName == "ProjectReference"))
                {
                    queue.Enqueue(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(next)!, ((string?)reference.Attribute("Include") ?? "").Replace('\\', '/'))));
                }

                // The references the nearest Directory.Build.props and .targets give it: mgms' services reach shared/utils
                // by `<ProjectReference Include="$(MSBuildThisFileDirectory)shared\utils\…" />` under
                // `Condition="'$(MinigmzService)' == 'true'"` — admin's statements, unseen there, were not dice's, and the
                // builder's body stood twice in the host's program (round 5, 1.7).
                foreach (var reference in ImplicitReferences(next, project))
                {
                    queue.Enqueue(reference);
                }
            }
            catch (System.Xml.XmlException)
            {
                // A project file join cannot read: what it reaches is not known; its own directory stands.
            }
        }

        return reached;
    }

    /// <summary>
    /// The project references the nearest Directory.Build.props and Directory.Build.targets above a project add to it:
    /// those whose condition — `'$(Name)' == 'value'`, by the project's property, or the props' — holds, or which join
    /// cannot evaluate.
    /// </summary>
    private static IEnumerable<string> ImplicitReferences(string projectFile, System.Xml.Linq.XDocument project)
    {
        var imports = BuildImports
            .Select(name => Nearest(Path.GetDirectoryName(projectFile)!, name)).OfType<string>().ToList();
        var documents = new List<(string File, System.Xml.Linq.XDocument Document)>();
        foreach (var file in imports)
        {
            try
            {
                documents.Add((file, System.Xml.Linq.XDocument.Parse(Files.ReadAllText(file))));
            }
            catch (System.Xml.XmlException)
            {
                // An import join cannot read adds nothing it knows.
            }
        }

        string? Property(string name) =>
            new[] { project }.Concat(documents.Select(document => document.Document))
                .SelectMany(document => document.Descendants().Where(element => element.Name.LocalName == name && element.Parent?.Name.LocalName == "PropertyGroup"))
                .Select(element => element.Value.Trim()).FirstOrDefault();

        bool Holds(System.Xml.Linq.XElement element) =>
            element.AncestorsAndSelf().Select(item => (string?)item.Attribute("Condition")).OfType<string>().All(condition =>
                PropertyCondition().Match(condition) is not { Success: true } match ||
                string.Equals(Property(match.Groups["name"].Value) ?? string.Empty, match.Groups["value"].Value, StringComparison.OrdinalIgnoreCase) == (match.Groups["op"].Value == "=="));

        foreach (var (file, document) in documents)
        {
            var directory = Path.GetDirectoryName(file)! + Path.DirectorySeparatorChar;
            foreach (var reference in document.Descendants().Where(element => element.Name.LocalName == "ProjectReference" && Holds(element)))
            {
                var include = ((string?)reference.Attribute("Include") ?? string.Empty)
                    .Replace("$(MSBuildThisFileDirectory)", directory, StringComparison.OrdinalIgnoreCase).Replace('\\', '/');
                if (include.Length > 0 && !include.Contains("$(", StringComparison.Ordinal))
                {
                    yield return Path.GetFullPath(Path.Combine(directory, include));
                }
            }
        }
    }

    private static readonly string[] BuildImports = ["Directory.Build.props", "Directory.Build.targets"];

    /// <summary>The nearest file of a name in a directory or above it, as MSBuild imports Directory.Build.props.</summary>
    private static string? Nearest(string directory, string name)
    {
        for (var current = directory; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
        {
            var file = Path.Combine(current, name);
            if (Files.Exists(file))
            {
                return file;
            }
        }

        return null;
    }

    [GeneratedRegex(@"^\s*'\$\((?<name>\w+)\)'\s*(?<op>==|!=)\s*'(?<value>[^']*)'\s*$", RegexOptions.ExplicitCapture)]
    private static partial Regex PropertyCondition();

    /// <summary>Per directory, the solution's declarations in it — types and extension methods — by name, each with its files.</summary>
    private readonly Dictionary<string, Dictionary<string, List<string>>> declarations = new(StringComparer.OrdinalIgnoreCase);

    private Dictionary<string, List<string>> DeclaredIn(string directory)
    {
        if (declarations.TryGetValue(directory, out var known))
        {
            return known;
        }

        var found = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        // A component's file declares its class by its name (App.razor's App).
        foreach (var file in SourceTree.Files(directory, "*.razor"))
        {
            var component = Path.GetFileNameWithoutExtension(file);
            (found.TryGetValue(component, out var files) ? files : found[component] = []).Add(file);
        }

        foreach (var file in SourceTree.Files(directory, "*.cs"))
        {
            var text = Files.ReadAllText(file);
            foreach (var name in TypeDeclaration().Matches(text).Select(match => match.Groups["name"].Value)
                         .Concat(OwnExtension().Matches(text).Select(match => match.Groups["name"].Value)).Distinct(StringComparer.Ordinal))
            {
                (found.TryGetValue(name, out var files) ? files : found[name] = []).Add(file);
            }
        }

        return declarations[directory] = found;
    }

    /// <summary>
    /// Where the names a statement uses are declared, as its project reaches them: "" when it names
    /// none of the solution's, else each name with its files — two texts alike, two such sets unlike,
    /// are two statements.
    /// </summary>
    private string Identity(StatementSyntax statement, IReadOnlyList<string> reach) =>
        string.Concat(statement.DescendantTokens().Where(token => token.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.IdentifierToken)).Select(token => token.ValueText)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(name => Identity(name, reach)));

    private string Identity(string name, IReadOnlyList<string> reach)
    {
        var files = reach.SelectMany(directory => DeclaredIn(directory).GetValueOrDefault(name) ?? []).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        return files.Count == 0 ? string.Empty : $"\u0001{name}@{string.Join(",", files)}";
    }

    /// <summary>
    /// Whether a statement calls the solution's own method rather than a package's of the same name:
    /// by the name, then — where the text shows them — by the receiver (builder.Services, the builder,
    /// the application) and the number of arguments. Where the text does not show which, it is the
    /// solution's, and a line of the output says so.
    /// </summary>
    private bool Own(StatementSyntax statement, ProgramParts parts, Dictionary<string, List<(string Receiver, int Parameters)>> own, string origin)
    {
        if (ProgramParts.FirstCall(statement) is not { Expression: MemberAccessExpressionSyntax access } call ||
            !own.TryGetValue(access.Name.Identifier.ValueText, out var declared))
        {
            return false;
        }

        var name = access.Name.Identifier.ValueText;
        var receiver = access.Expression.ToString();
        // The application's Services are its provider, the builder's a collection: progcoder's
        // `await host.Services.RegisterJobsAsync()` (this IServiceProvider) was "a package's", went into
        // the host's program and failed its build a run later (round 5, 1.6).
        string[]? receivers = receiver == $"{parts.App}.Services" ? ["IServiceProvider"]
            : receiver.EndsWith(".Services", StringComparison.Ordinal) ? ["IServiceCollection"]
            : receiver == parts.Builder ? ["WebApplicationBuilder", "IHostApplicationBuilder"]
            : receiver == parts.App ? ["WebApplication", "IApplicationBuilder", "IEndpointRouteBuilder", "IHost"]
            : null;
        if (receivers is null)
        {
            report.Notes.Add($"{origin}: {name} is taken for the solution's own (its declaration and a package's would both fit what the text shows)");
            return true;
        }

        var arguments = call.ArgumentList.Arguments.Count;
        // simple-store D8: AddServiceDefaults<TBuilder>(this TBuilder builder) is the solution's — its receiver a type parameter.
        if (declared.Any(method => (receivers.Contains(method.Receiver, StringComparer.Ordinal) || TypeParameter().IsMatch(method.Receiver)) && arguments <= method.Parameters))
        {
            return true;
        }

        report.Notes.Add($"{origin}: {name} is a package's — the solution's {name} takes {string.Join(" or ", declared.Select(method => method.Receiver).Distinct(StringComparer.Ordinal))} and other arguments (rule 11: idempotent)");
        return false;
    }

    [GeneratedRegex(@"\bstatic\s+[\w<>\[\]?,.\s]+?\s+(?<name>\w+)\s*(<[^>()]*>)?\s*\(\s*this\s+(?<receiver>[\w.<>?]+)\s+\w+(?<rest>[^)]*)\)")]
    private static partial Regex OwnExtension();

    /// <summary>A receiver that is a type parameter by its name: T, TBuilder.</summary>
    [GeneratedRegex(@"^T([A-Z]\w*)?$")]
    private static partial Regex TypeParameter();
}
