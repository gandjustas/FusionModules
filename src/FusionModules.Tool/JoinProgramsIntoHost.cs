using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FusionModules.Tool;

/// <summary>
/// Part of <see cref="Joiner"/>: step 5 itself, each statement of the services' programs to its place — the host's program,
/// the service's module, or nowhere, where the host makes it already.
/// </summary>
internal sealed partial class Joiner
{
    /// <summary>The host's program as the step makes it: what it had, and what the services' programs brought so far.</summary>
    private sealed class HostMove
    {
        public required string HostProgram { get; init; }

        public required ProgramParts Host { get; init; }

        public required IReadOnlyList<(HostInfo Host, ProjectInfo Project)> Modules { get; init; }

        /// <summary>The solution's own extension methods.</summary>
        public required Dictionary<string, List<(string Receiver, int Parameters)>> Own { get; init; }

        public required List<StatementSyntax> HostStatements { get; init; }

        /// <summary>What the host's own code declares: not the modules' — the host references them under an alias, and names none of their types.</summary>
        public required List<string> HostOwnReach { get; init; }

        /// <summary>The same, without what it reaches by way of a module only: the migrations in the ordering's infrastructure (eShop) are not its code.</summary>
        public required List<string> HostWithoutModules { get; init; }

        /// <summary>What the host and all its modules reach.</summary>
        public required List<string> AllReach { get; init; }

        /// <summary>The statements the host has, each with the declarations it names.</summary>
        public required HashSet<string> Seen { get; init; }

        public required HashSet<string> Called { get; init; }

        /// <summary>
        /// What the host's blocks make already — <c>if (app.Environment.IsDevelopment()) { app.MapOpenApi(); }</c> —:
        /// a service's block of the same statements adds none of them twice (MultiShop's second MapOpenApi).
        /// </summary>
        public required HashSet<string> InBlocks { get; init; }

        public required HashSet<string> Locals { get; init; }

        /// <summary>The one Blazor app of the host, where a service brings it and the host has none: two are left to the owner.</summary>
        public required List<string> Blazor { get; init; }

        /// <summary>
        /// The host's locals by the name each program wrote, with the name each has in the host, its value and its place: a program's
        /// declaration of the same value — the same text, the same methods — is that local, not a renamed second (eShop's
        /// withApiVersioning in three programs).
        /// </summary>
        public Dictionary<string, List<(string Name, string Value, string Origin)>> DeclaredAs { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, (string Normalized, string Original, string Arguments, string Origin, string File, int Line, string Text)> OwnCalls { get; } = new(StringComparer.Ordinal);

        /// <summary>
        /// Each program's statements of a section in its order, the ones another program placed first among them: the
        /// host's sections keep every program's order.
        /// </summary>
        public List<(List<Moved> Section, string Service, List<Moved> Items)> Sequences { get; } = [];

        public Dictionary<string, Moved> Placed { get; } = new(StringComparer.Ordinal);

        public HashSet<string> FirstCalled { get; } = new(StringComparer.Ordinal);

        public List<Moved> Before { get; } = [];

        public List<Moved> Registrations { get; } = [];

        public List<Moved> Pipeline { get; } = [];

        public List<Moved> After { get; } = [];

        public List<string> Usings { get; } = [];

        public List<(string Service, string Name, List<string> Reach)> MovedOwn { get; } = [];

        /// <summary>
        /// What a service had between routing and authentication (eShop's UseIdentityServer): its module's ConfigureRouting,
        /// which the host's UseModuleRouting() calls while the module is in the process. In the host's program, a host
        /// started with other modules alone — join's own test fixtures — failed for want of its services.
        /// </summary>
        public List<(string Directory, string App, StatementSyntax Statement, Moved Moved, IReadOnlyList<UsingDirectiveSyntax> Usings, string Service)> RoutingIntoModule { get; } = [];

        /// <summary>False once a statement has a problem: the owner's to do before join is through.</summary>
        public bool Held { get; set; } = true;

        /// <summary>How many statements the services' programs brought so far.</summary>
        public int Count => Before.Count + Registrations.Count + Pipeline.Count + After.Count;
    }

    /// <summary>One service's program on its way into the host's.</summary>
    private sealed class ServiceMove
    {
        public required string Name { get; init; }

        public required ProjectInfo Project { get; init; }

        /// <summary>What each statement of its program added, as its probe saw; null where the inventory has none.</summary>
        public required ProgramFacts? Facts { get; init; }

        /// <summary>Its Program.cs.</summary>
        public required string File { get; init; }

        public required string Directory { get; init; }

        public required ProgramParts Parts { get; init; }

        /// <summary>The program's locals by the names they have in the host.</summary>
        public required Dictionary<string, string> Renames { get; init; }

        public required List<string> Reach { get; init; }

        public required HashSet<string> OwnNames { get; init; }

        /// <summary>Where the module's ConfigureServices is, and its Configure.</summary>
        public required string Registering { get; init; }

        public required string Configuring { get; init; }

        /// <summary>Which side of routing and authentication a statement of its pipeline stands on.</summary>
        public required Func<StatementSyntax, int> SideOf { get; init; }

        /// <summary>
        /// A program that routes itself and leaves authentication to WebApplication has it first, before UseRouting (arcade
        /// auth): what stood before its UseRouting saw the user, and before the host's UseModuleRouting() it does not.
        /// </summary>
        public required bool AuthenticatedFirst { get; init; }

        /// <summary>The host's count of statements before this program's.</summary>
        public required int HostHad { get; init; }

        /// <summary>What goes into its module's ConfigureServices.</summary>
        public List<(StatementSyntax Statement, Moved Moved)> IntoModule { get; } = [];

        /// <summary>Of <see cref="IntoModule"/>, the packages' clients only this service's code uses, each with the library.</summary>
        public Dictionary<Moved, string> Clients { get; } = [];
    }

    /// <summary>
    /// The services' programs into the host's, in the overlay; the services' Program.cs deleted, their
    /// types of their own kept in a file of the service. False, with the places, when a program is
    /// not one join reads, or two programs call one method of the solution's own with other arguments.
    /// </summary>
    internal bool Programs(string hostPath, IReadOnlyList<(HostInfo Host, ProjectInfo Project)> modules)
    {
        if (HostToMoveInto(hostPath, modules) is not { } move)
        {
            return false;
        }

        foreach (var (info, project) in modules)
        {
            if (ServiceToMove(move, info, project) is not { } service)
            {
                continue;
            }

            foreach (var (section, statements) in new[] { (move.Before, service.Parts.Before), (move.Registrations, service.Parts.Registrations), (move.Pipeline, service.Parts.Pipeline), (move.After, service.Parts.After) })
            {
                var sequence = new List<Moved>();
                move.Sequences.Add((section, service.Name, sequence));
                foreach (var statement in statements)
                {
                    MoveStatement(move, service, section, sequence, statement);
                }
            }

            LeaveProgram(move, service, IntoItsModule(move, service));
        }

        // With a statement's problem the host's program is written all the same, in memory, without it:
        // the copy is built and probed, so that what only the build and the start find comes in this run
        // too (progcoder, simple-store: verify's problems a run after the program's).
        foreach (var section in new[] { move.Before, move.Registrations, move.Pipeline, move.After })
        {
            KeepEachOrder(section, [.. move.Sequences.Where(item => ReferenceEquals(item.Section, section)).Select(item => (item.Service, item.Items))]);
        }

        Covered(move.Registrations, [.. move.HostStatements.Select(statement => statement.ToString())]);

        // And the solution's own methods each module's ConfigureServices calls already — moved there by hand, as a Do said:
        // run-aspnetcore's AddApiServices, its AddCarter() a second time in one host (16 join-endpoint markers at the
        // endpoints, none at the cause) and AddExceptionHandler twice, silent.
        // The modules joined now and before, each once.
        var joined = move.Modules.Concat(joining).DistinctBy(module => module.Project.Path, StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var (info, project) in joined)
        {
            var directory = Path.GetDirectoryName(Path.Combine(root, project.Path))!;
            var moduleReach = ProjectReferences.Reach(Path.Combine(root, project.Path));
            foreach (var calledName in OwnCallsInModule(directory, move.Own).Where(calledName => !move.MovedOwn.Any(item => item.Service == info.Service && item.Name == calledName)))
            {
                move.MovedOwn.Add((info.Service, calledName, moduleReach));
            }
        }

        RoutingIntoModules(move);
        Twice(move.MovedOwn, [.. move.HostStatements.Select(statement => statement.ToString()), .. move.Registrations.Select(moved => moved.Text)], move.HostProgram);
        ProcessWide(move.HostStatements, [.. move.Before, .. move.Registrations, .. move.Pipeline, .. move.After], move.Locals, move.HostProgram, move.Modules);
        TwiceInThePipeline(move.HostStatements, move.Pipeline, move.Registrations, move.HostProgram,
            [.. joined.SelectMany(module => ModuleConfigure(Path.GetDirectoryName(Path.Combine(root, module.Project.Path))!))]);
        LibraryTwice(joined);
        EntryAssembly(move.AllReach);
        OneOfAName(joined, hostPath);
        List<(string Text, string Origin)> registered = [.. move.Registrations.Select(item => (item.Text, item.Origin)), .. move.HostStatements.Select(statement => (statement.ToString(), move.HostProgram)), .. ModuleRegistrations(joined)];
        antiforgeryRegistered = registered.Concat(OwnBodies(registered, deep: true)).Any(item => AntiforgeryServices().IsMatch(item.Text));
        WriteHostProgram(move.HostProgram, move.Host, move.Before, move.Registrations, move.Pipeline, move.After, move.Usings);
        hostProgramWritten = true;
        DefaultSchemeMarkers(schemeTexts, [.. move.Before, .. move.Registrations, .. move.Pipeline, .. move.After], move.HostProgram, move.Modules);
        return move.Held;
    }

    /// <summary>The host's program as it is, to move into; null, with a problem, when it is not one join reads.</summary>
    private HostMove? HostToMoveInto(string hostPath, IReadOnlyList<(HostInfo Host, ProjectInfo Project)> modules)
    {
        var hostProgram = Path.Combine(Path.GetDirectoryName(hostPath)!, "Program.cs");
        if (!Files.Exists(hostProgram))
        {
            Problem("program", Relative(hostPath), "the host has no Program.cs beside its project: join moves the services' statements into the host's top-level program", "program", 1,
                doing: "Give the host a Program.cs of top-level statements; then run join again.");
            return null;
        }

        // A builder a method of the solution's makes (arcade's ArcadeHost.CreateBuilder): its body in place
        // of the call where that is mechanical, else a problem that says what to write.
        var hostText = OwnBuilderText(hostProgram, out var hostRefused);
        if (hostRefused)
        {
            return null;
        }

        var (host, hostLine, hostWhy) = ProgramParts.Parse(hostProgram, hostText);
        if (host is null)
        {
            Problem("program", Relative(hostProgram), hostWhy!.Value.Why, "program", hostLine, doing: hostWhy.Value.Do);
            return null;
        }

        var own = OwnExtensionMethods();
        var hostStatements = host.Root.Members.OfType<GlobalStatementSyntax>().Select(global => global.Statement).ToList();
        var hostReach = ProjectReferences.Reach(hostPath);

        var moduleDirectories = modules.Concat(joining).Select(module => Path.GetDirectoryName(Path.GetFullPath(Path.Combine(root, module.Project.Path)))!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var hostOwnReach = hostReach.Where(directory => !moduleDirectories.Contains(Path.GetFullPath(directory))).ToList();
        var move = new HostMove
        {
            HostProgram = hostProgram,
            Host = host,
            Modules = modules,
            Own = own,
            HostStatements = hostStatements,
            HostOwnReach = hostOwnReach,
            HostWithoutModules = ProjectReferences.Reach(hostPath, modules.Concat(joining).Select(module => Path.Combine(root, module.Project.Path))),
            AllReach = modules.Concat(joining).SelectMany(module => ProjectReferences.Reach(Path.Combine(root, module.Project.Path))).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            Seen = hostStatements.Select(statement => Normalize(statement.ToString()) + Identity(statement, hostReach)).ToHashSet(StringComparer.Ordinal),
            Called = hostStatements.Select(ProgramParts.Called).OfType<string>().ToHashSet(StringComparer.Ordinal),
            InBlocks = hostStatements.OfType<IfStatementSyntax>().Where(branch => branch.Else is null && branch.Statement is BlockSyntax)
                .SelectMany(branch => ((BlockSyntax)branch.Statement).Statements.Select(inner => $"{Normalize(branch.Condition.ToString())}\u0002{Normalize(inner.ToString())}"))
                .ToHashSet(StringComparer.Ordinal),
            Locals = Declared(hostStatements).ToHashSet(StringComparer.Ordinal),
            Blazor = hostStatements.Any(MapsBlazor) ? [] : modules.Select(module => Path.Combine(root, Path.GetDirectoryName(module.Project.Path) ?? "", "Program.cs"))
                .Where(file => Files.Exists(file) && CSharpSyntaxTree.ParseText(Files.ReadAllText(file)).GetRoot().DescendantNodes().OfType<ExpressionStatementSyntax>().Any(MapsBlazor)).ToList(),
        };
        foreach (var declaration in hostStatements.OfType<LocalDeclarationStatementSyntax>())
        {
            Declares(move, declaration, new Dictionary<string, string>(StringComparer.Ordinal), hostReach, $"{Relative(hostProgram)}:{declaration.Line().ToString(CultureInfo.InvariantCulture)}");
        }

        return move;
    }

    /// <summary>A local of a program, by the name it was written with.</summary>
    private void Declares(HostMove move, LocalDeclarationStatementSyntax declaration, IReadOnlyDictionary<string, string> renamed, IReadOnlyList<string> reached, string origin)
    {
        if (declaration.Declaration.Variables is [{ Initializer.Value: { } value } variable])
        {
            var name = variable.Identifier.ValueText;
            (move.DeclaredAs.TryGetValue(name, out var all) ? all : move.DeclaredAs[name] = []).Add((renamed.GetValueOrDefault(name) ?? name, Normalize(Renamed(value, renamed)) + Identity(declaration, reached), origin));
        }
    }

    /// <summary>A service's program, read and with its names in the host; null when it has none, or, with a problem, when it is not one join reads.</summary>
    private ServiceMove? ServiceToMove(HostMove move, HostInfo info, ProjectInfo project)
    {
        var program = Path.Combine(root, Path.GetDirectoryName(project.Path) ?? "", "Program.cs");
        if (!Files.Exists(program))
        {
            return null;
        }

        // app.UseRouting().UseStaticFiles(): one statement a call, so that what the host makes once drops that call, not the chain.
        var programText = ProgramParts.SplitPipelineChains(program, Unfolded(program, ProgramParts.SplitPipelineChains(program, OwnBuilderText(program, out var refused), ReturnsItsBuilder)), ReturnsItsBuilder);
        programTexts[Path.GetFullPath(program)] = programText;
        if (refused)
        {
            move.Held = false;
            return null;
        }

        var (parts, line, why) = ProgramParts.Parse(program, programText);
        if (parts is null)
        {
            Problem("program", Relative(program), why!.Value.Why, "program", line, doing: why.Value.Do);
            move.Held = false;
            return null;
        }

        // The builder and the application are the host's; a local a statement declares that the host
        // or a service before has too is the service's own name.
        var renames = new Dictionary<string, string>(StringComparer.Ordinal) { [parts.Builder] = move.Host.Builder, [parts.App] = move.Host.App };
        var suffix = Regex.Replace(info.Service, "[^A-Za-z0-9]", string.Empty);
        var reach = ProjectReferences.Reach(Path.Combine(root, project.Path));
        foreach (var local in Declared(parts.Kept).Where(move.Locals.Contains))
        {
            // One variable, declared with the same text the host's is, of the builder — one in the host, its registrations
            // idempotent (rule 11) —: the same value, one local. Not `new List<string>()`, which would be one object of two.
            if (parts.Kept.OfType<LocalDeclarationStatementSyntax>().FirstOrDefault(declaration => declaration.Declaration.Variables is [{ Initializer.Value: { } } only] && only.Identifier.ValueText == local) is { } same &&
                OfBuilder(same.Declaration.Variables[0].Initializer!.Value) == parts.Builder &&
                move.DeclaredAs.TryGetValue(local, out var all) &&
                all.FirstOrDefault(earlier => earlier.Value == Normalize(Renamed(same.Declaration.Variables[0].Initializer!.Value, renames)) + Identity(same, reach)) is { Name: not null } match)
            {
                report.Steps.Add($"{Relative(program)}:{same.Line().ToString(CultureInfo.InvariantCulture)}: '{local}' is declared as at {match.Origin}, the same value — one local in the host{(match.Name == local ? string.Empty : $", {match.Name}")}");
                if (match.Name != local)
                {
                    renames[local] = match.Name;
                }

                continue;
            }

            renames[local] = local + (suffix.Length > 0 ? char.ToUpperInvariant(suffix[0]) + suffix[1..] : "Module");
        }

        var directory = Path.GetDirectoryName(program)!;
        List<(string Text, string Origin)> serviceRegistrations = [.. parts.Registrations.Select(item => (item.ToString(), Relative(program))),
            .. ModuleRegistrations(directory).Statements.Select(item => (item.Text, Relative(program)))];
        var authenticates = serviceRegistrations.Concat(OwnBodies(serviceRegistrations, deep: true)).Any(item => AuthenticationServices().IsMatch(item.Text));
        var sideOf = Sides(parts.Pipeline, authenticates);

        // A program that routes itself and leaves authentication to WebApplication has it first, before UseRouting (arcade
        // auth): what stood before its UseRouting saw the user, and before the host's UseModuleRouting() it does not.
        var pipelineNames = parts.Pipeline.Select(ProgramParts.Called).ToList();
        if (parts.Pipeline.Any(statement => sideOf(statement) == 1 && ProgramParts.Stage(statement.ToString()) == 0 && ProgramParts.Middleware(statement.ToString())))
        {
            betweenAuthentication.UnionWith(pipelineNames.OfType<string>().Where(AuthenticationCalls.Contains));
        }

        return new ServiceMove
        {
            Name = info.Service,
            Project = project,
            Facts = Converter.Facts(info, new HashSet<string>(StringComparer.Ordinal)),
            File = program,
            Directory = directory,
            Parts = parts,
            Renames = renames,
            Reach = reach,
            OwnNames = OwnNames(directory),
            Registering = ModulePlace(directory, "ConfigureServices"),
            Configuring = ModulePlace(directory, "Configure"),
            SideOf = sideOf,
            AuthenticatedFirst = authenticates && pipelineNames.Contains("UseRouting") && !pipelineNames.Any(call => call is "UseAuthentication" or "UseAuthorization" or "UseModuleRouting"),
            HostHad = move.Count,
        };
    }

    /// <summary>One statement of a service's program to its place, in the order of the questions: what is it the host makes already, whose is it, may one host have it.</summary>
    private void MoveStatement(HostMove move, ServiceMove service, List<Moved> section, List<Moved> sequence, StatementSyntax original)
    {
        var statement = original;
        var origin = $"{Relative(service.File)}:{statement.Line().ToString(CultureInfo.InvariantCulture)}";

        var into = section == move.Pipeline ? service.Configuring : service.Registering;

        // A block — `if (app.Environment.IsDevelopment()) { … }` — loses what the host's pipeline makes once already.
        if (statement is IfStatementSyntax { Statement: BlockSyntax block, Else: null } branch)
        {
            if (OfTheBlock(move, service, branch, block) is not { } rest)
            {
                return;
            }

            statement = rest;
        }

        var name = ProgramParts.Called(statement);

        // A local that only names a member of the builder is that member, in a call of the solution's own method:
        // progcoder's Discount.Grpc `var cfg = builder.Configuration; … AddDistributedTracing(cfg)` against Catalog.Api's
        // AddDistributedTracing(builder.Configuration) was "called here with other arguments", four times.
        if (name is not null && Own(statement, service.Parts, move.Own, origin))
        {
            statement = WithBuilderMembers(statement, service.Parts);
        }

        var text = Renamed(statement, service.Renames);
        var normalized = Normalize(text);
        if (unfolded.Contains(origin))
        {
            text = Laid(text);
        }

        // One text is one statement only where its names are the same declarations: eShop's
        // MapRazorComponents<App>() of WebApp and of WebhookClient were two Apps, made one.
        var identity = Identity(statement, service.Reach);
        if (section == move.Registrations && AmbiguousInTheHost(move, service, statement, origin, into))
        {
            return;
        }

        // Middleware between routing and authentication, of the application and nothing else of the program's.
        if (section == move.Pipeline && service.SideOf(original) == 1 && ProgramParts.Stage(text) == 0 && ProgramParts.Middleware(text) &&
            !statement.DescendantTokens().Any(token => token.IsKind(SyntaxKind.IdentifierToken) && token.ValueText != service.Parts.App && Declared(service.Parts.Kept).Contains(token.ValueText, StringComparer.Ordinal)))
        {
            move.RoutingIntoModule.Add((service.Directory, service.Parts.App, statement, new Moved(text, origin, Normalize(text), ModulePlace(service.Directory, "ConfigureRouting")), service.Parts.Root.Usings, service.Name));
            return;
        }

        // The service's Blazor app, whose root component the host's program cannot name: a frontend made a module met
        // "'App' could not be found" and a Do that says this by hand (eShopLite).
        if (move.Blazor is [var only] && only == service.File && MapsBlazor(statement) && OwnComponent(statement, service.Directory) &&
            !statement.DescendantTokens().Any(token => token.IsKind(SyntaxKind.IdentifierToken) && token.ValueText != service.Parts.App && Declared(service.Parts.Kept).Contains(token.ValueText, StringComparer.Ordinal)))
        {
            var mapped = Renamed(statement, new Dictionary<string, string>(StringComparer.Ordinal) { [service.Parts.App] = "endpoints" }).Trim().TrimEnd(';');
            if (AddToModule(service.Directory, "app", [SyntaxFactory.ParseStatement($"app.UseEndpoints(endpoints => {mapped});")], service.Parts.Root.Usings, "Configure", "IApplicationBuilder", "app"))
            {
                report.Steps.Add($"{origin}: into {service.Configuring} — {service.Name}'s Blazor app, whose component the host does not see");
                return;
            }
        }

        if (!move.Seen.Add(normalized + identity))
        {
            if (move.Placed.TryGetValue(normalized + identity, out var earlier))
            {
                sequence.Add(earlier);
                if (section == move.Pipeline)
                {
                    OnItsSide(move, service, original, statement, name, origin, earlier);
                }
            }

            return;
        }

        if ((section != move.Registrations || !IntoModule(statement, service.Parts, service.OwnNames)) && NamesTheHosts(move, service, statement, name) ||
            name is not null && MadeOnceByTheHost(move, service, statement, name, origin) ||
            name is not null && CalledOtherwise(move, service, statement, name, origin, text, normalized) ||
            NotInOneHost(move, service, statement, original, origin) ||
            section == move.Registrations && (OfTheModule(move, service, statement, origin, into) || ClientOfTheModule(move, service, statement, name, origin, into)))
        {
            return;
        }

        if (statement is LocalDeclarationStatementSyntax declaration)
        {
            move.Locals.UnionWith(declaration.Declaration.Variables.Select(variable => service.Renames.GetValueOrDefault(variable.Identifier.ValueText) ?? variable.Identifier.ValueText));
            Declares(move, declaration, service.Renames, service.Reach, origin);
        }

        if (name is not null)
        {
            move.Called.Add(name);
        }

        if (section == move.Pipeline && move.Modules.Count > 1)
        {
            ForEveryModule(service, statement, name, origin);
        }

        var made = new Moved(text, origin, normalized, into);
        section.Add(made);
        if (section == move.Pipeline)
        {
            // What is no middleware — endpoints (simple-store), a log line (arcade) —: where it stood is all one. It
            // stays on its side, but never between routing and authentication, which would ask the host for the
            // three-part form.
            var middleware = ProgramParts.Middleware(text);
            pipelineSides[made] = service.SideOf(original) is var side && !middleware && side == 1 ? 2 : side;
            if (service.AuthenticatedFirst && middleware && pipelineSides[made] == 0 && ProgramParts.Stage(text) == 0)
            {
                report.Notes.Add(BeforeRoutingNote(origin, name, service.Name));
            }
        }

        move.Placed[normalized + identity] = made;
        sequence.Add(made);
    }

    /// <summary>A block — <c>if (app.Environment.IsDevelopment()) { … }</c> — without what the host's pipeline makes once already; null when nothing is left of it.</summary>
    private StatementSyntax? OfTheBlock(HostMove move, ServiceMove service, IfStatementSyntax branch, BlockSyntax block)
    {
        var kept = new List<StatementSyntax>();
        var condition = Normalize(Renamed(branch.Condition, service.Renames));
        foreach (var inner in block.Statements)
        {
            var innerName = ProgramParts.Called(inner);
            if (innerName is not null && (ProgramParts.ModuleRouting.Contains(innerName) || ProgramParts.OncePerPipeline.Contains(innerName)) && ProgramParts.Chained(inner))
            {
                Problem("program", Relative(service.File), $"{Shown(inner)} chains calls after {innerName}, which the host's pipeline makes once: dropping {innerName} would drop them too", "pipeline-chain", inner.Line(),
                    doing: $"Write each call of the chain at {Relative(service.File)}:{inner.Line().ToString(CultureInfo.InvariantCulture)} as a statement of its own on {service.Parts.App}; then run join again.");
                move.Held = false;
                continue;
            }

            if (innerName is not null && (ProgramParts.ModuleRouting.Contains(innerName) || (ProgramParts.OncePerPipeline.Contains(innerName) && !move.Called.Add(innerName))))
            {
                continue;
            }

            if (!move.InBlocks.Add($"{condition}\u0002{Normalize(Renamed(inner, service.Renames))}{Identity(inner, service.Reach)}"))
            {
                continue;
            }

            kept.Add(inner);
        }

        if (kept.Count == 0)
        {
            report.Steps.Add($"{Relative(service.File)}:{branch.Line().ToString(CultureInfo.InvariantCulture)}: the block makes only what the host's pipeline makes once already");
            return null;
        }

        return branch.WithStatement(block.WithStatements(SyntaxFactory.List(kept)));
    }

    /// <summary>
    /// A method of the solution's own that another module's code declares too — progcoder's
    /// AddApplicationServices of Basket.Application and of Catalog.Application —: in the host's
    /// program, which reaches every module, the call is ambiguous (CS0121 at verify, after "make
    /// the two statements one"). Each module calls its own, in its ConfigureServices.
    /// </summary>
    private bool AmbiguousInTheHost(HostMove move, ServiceMove service, StatementSyntax statement, string origin, string into)
    {
        if (Ambiguous(statement, service.Reach, move.AllReach, move.Own) is not { } ambiguous)
        {
            return false;
        }

        // A local of the program the module has not: the statement would not build there.
        statement = WithBuilderMembers(statement, service.Parts);
        var programLocals = Declared(service.Parts.Kept).ToHashSet(StringComparer.Ordinal);
        var usedLocals = statement.DescendantTokens().Where(token => token.IsKind(SyntaxKind.IdentifierToken) && programLocals.Contains(token.ValueText))
            .Select(token => $"'{token.ValueText}'").Distinct(StringComparer.Ordinal).ToList();
        if (usedLocals.Count > 0)
        {
            Problem("program", Relative(service.File), $"{ambiguous} is declared by more than one module's code, so the statement goes into {service.Name}'s module, where the call is its own — but it uses {string.Join(", ", usedLocals)}, a local of the program, which the module has not", "own-call", statement.Line(),
                doing: $"Make the statement at {origin} build in {service.Name}'s module without {string.Join(", ", usedLocals)}, a local of the program; then run join again.");
            move.Held = false;
            return true;
        }

        var text = Renamed(statement, service.Renames);
        report.Notes.Add($"{origin}: {ambiguous} is declared by more than one module's code — into {service.Name}'s module, where the call is its own");
        service.IntoModule.Add((statement, new Moved(text, origin, Normalize(text), into)));
        return true;
    }

    /// <summary>A statement of the pipeline another program placed already: one place in one host's pipeline, and which side of routing and authentication it is on is the owner's where two services differ.</summary>
    private void OnItsSide(HostMove move, ServiceMove service, StatementSyntax original, StatementSyntax statement, string? name, string origin, Moved earlier)
    {
        // arcade auth's UseTraceResponse, before its UseRouting, saw the user; admin's, placed first, did not
        // need to: the line is this program's.
        if (service.AuthenticatedFirst && pipelineSides.GetValueOrDefault(earlier) == 0 && service.SideOf(original) == 0 &&
            ProgramParts.Middleware(earlier.Text) && ProgramParts.Stage(earlier.Text) == 0)
        {
            report.Notes.Add(BeforeRoutingNote(origin, name, service.Name));
        }

        // arcade: one place in one host's pipeline — where two services had it on two sides of
        // routing and authentication, which one the host keeps is the owner's choice.
        if (ProgramParts.Stage(earlier.Text) == 0 && ProgramParts.Middleware(earlier.Text) && pipelineSides.TryGetValue(earlier, out var was) && service.SideOf(original) is var now && now != was)
        {
            // After routing in a program without authentication (progcoder's gRPC services): either side of
            // authentication is the same to it, and it takes the other program's.
            if (now == AfterRoutingOnly && was is 1 or 2)
            {
                return;
            }

            if (was == AfterRoutingOnly && now is 1 or 2)
            {
                pipelineSides[earlier] = now;
                return;
            }

            Problem("program", Relative(service.File),
                $"{name ?? "the block"} stands {SideName(now)} here and {SideName(was)} at {earlier.Origin}: one host's pipeline has one place for it",
                "pipeline-side", statement.Line(),
                doing: $"Make {name ?? "the block"} stand on one side of routing and authentication at {origin} and at {earlier.Origin}; then run join again.");
            move.Held = false;
        }
    }

    /// <summary>
    /// A name of the service's own that the host's code declares too: in the host's program it
    /// is the host's — eShop's WebhookClient app.MapRazorComponents&lt;App&gt;() mapped the store's App
    /// twice, its own not at all, and join said nothing.
    /// </summary>
    private bool NamesTheHosts(HostMove move, ServiceMove service, StatementSyntax statement, string? name)
    {
        var shadowed = statement.DescendantTokens().Where(token => token.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.IdentifierToken) && token.ValueText != "Program" && DeclaredIn(service.Directory).ContainsKey(token.ValueText))
            .Select(token => token.ValueText).Distinct(StringComparer.Ordinal)
            .Select(typeName => (Name: typeName, Host: move.HostOwnReach.Except(service.Reach, StringComparer.OrdinalIgnoreCase).SelectMany(directory => DeclaredIn(directory).GetValueOrDefault(typeName) ?? []).Distinct(StringComparer.OrdinalIgnoreCase).ToList()))
            .FirstOrDefault(item => item.Host.Count > 0);
        // A second Blazor Web App (eShop's WebhookClient beside WebApp): into Configure, its
        // MapRazorComponents<App> mapped a second /_blazor hub over the host's, and the next join made
        // seven join-endpoint markers no one could do. One host is one Blazor app.
        if (shadowed.Name is not null && name is "MapRazorComponents" or "MapBlazorHub")
        {
            Problem("program", Relative(service.File), $"{Shown(statement)} maps {service.Name}'s Blazor app ({shadowed.Name}), and the host maps its own ({string.Join(", ", shadowed.Host.Select(Relative))}): one host is one Blazor app — in Configure, the module's would map a second /_blazor hub and its pages over the host's", "program", statement.Line(),
                // eShop: "remove its FusionModules reference" alone did not build — convert had written
                // WebhookClient its Module.cs, moved its statements and renamed its schemes.
                doing: "Make the host map one Blazor app; then run join again.");
            move.Held = false;
            return true;
        }

        if (shadowed.Name is not null)
        {
            Problem("program", Relative(service.File), $"{Shown(statement)} names {shadowed.Name}, {service.Name}'s own; in the host's program {shadowed.Name} is the host's ({string.Join(", ", shadowed.Host.Select(Relative))}), so moved there the statement would be the host's {shadowed.Name}, not the module's", "program", statement.Line(),
                doing: $"Move the statement into {service.Name}'s module, its class Module: the host's program cannot name a module's type, not by its full name either; then run join again.");
            move.Held = false;
            return true;
        }

        return false;
    }

    /// <summary>What the host's pipeline has once: routing, authentication, the module's routing.</summary>
    private bool MadeOnceByTheHost(HostMove move, ServiceMove service, StatementSyntax statement, string name, string origin)
    {
        // A call the host makes once, with calls chained after it that are not middleware of the application's — they
        // would go with it, and join cannot tell what they return: the owner splits the chain.
        if ((ProgramParts.ModuleRouting.Contains(name) || ProgramParts.OncePerPipeline.Contains(name)) && ProgramParts.Chained(statement))
        {
            Problem("program", Relative(service.File), $"{Shown(statement)} chains calls after {name}, which the host's pipeline makes once: dropping {name} would drop them too", "pipeline-chain", statement.Line(),
                doing: $"Write each call of the chain at {origin} as a statement of its own on {service.Parts.App}; then run join again.");
            move.Held = false;
            return true;
        }

        // The host routes the modules once: its own UseModuleRouting(), or the one join adds.
        if (ProgramParts.ModuleRouting.Contains(name))
        {
            report.Steps.Add($"{origin}: {name} — the host's UseModuleRouting() makes it");
            return true;
        }

        if (ProgramParts.OncePerPipeline.Contains(name) && !move.Called.Add(name))
        {
            report.Steps.Add($"{origin}: {name} — once per pipeline, the host's already");
            return true;
        }

        return false;
    }

    /// <summary>
    /// Two calls of one method of the solution's own, with other arguments: which one the
    /// host makes is the owner's choice. A package's method is idempotent (rule 11): both go.
    /// </summary>
    private bool CalledOtherwise(HostMove move, ServiceMove service, StatementSyntax statement, string name, string origin, string text, string normalized)
    {
        if (!Own(statement, service.Parts, move.Own, origin))
        {
            return false;
        }

        // progcoder's AddApplicationServices of Basket.Application and of Catalog.Application:
        // one name, two methods — each program's own call, not one method called otherwise.
        var method = $"{name}{Identity(name, service.Reach)}";
        var originalText = Normalize(statement.ToString());

        // The call's own arguments, not the statement's: progcoder's workers called AddApplicationServices
        // with the same, each chaining its own calls after it — "other arguments" was not so.
        var arguments = SyntaxFactory.ParseStatement(text).DescendantNodes().OfType<InvocationExpressionSyntax>()
            .FirstOrDefault(call => call.Expression is MemberAccessExpressionSyntax access && access.Name.Identifier.ValueText == name) is { } ownCall
            ? Normalize(ownCall.ArgumentList.ToString())
            : normalized;
        if (move.OwnCalls.TryGetValue(method, out var first) && first.Normalized != normalized)
        {
            // eShop's AddDefaultOpenApi(withApiVersioning): one text, but a local each program declares its own.
            var sameText = first.Original == originalText;
            var chained = !sameText && first.Arguments == arguments;
            var localNames = string.Join(", ", service.Renames.Keys.Where(local => local != service.Parts.Builder && local != service.Parts.App && statement.DescendantTokens().Any(token => token.ValueText == local)).Select(local => $"'{local}'"));
            string Differs(string at) => sameText
                ? $"with the same text as at {at}, but {localNames} is a local each program declares itself, not one value"
                : chained
                    ? $"with the same arguments as at {at}, but other calls chained to it"
                    : $"with other arguments than at {at}{ArgumentsDiffer(name, statement.ToString(), origin, first.Text, first.Origin)}";
            var once = sameText ? LocalsDo(name, service.Renames.Keys.Where(local => local != service.Parts.Builder && local != service.Parts.App && statement.DescendantTokens().Any(token => token.ValueText == local)).ToList(), Relative(service.File), first.File)
                : $"Make {name} called once in the host, with what every module needs of it; then run join again.";
            // The first call once, however many differ from it (arcade: admin/Program.cs(17,1) 15 times, 84 lines for 7 methods).
            if (move.FirstCalled.Add(method))
            {
                Problem("program", first.File, $"{name} is called here {Differs(origin)}: one host calls the solution's own method once{InBuilder(first.File, first.Line, name)}", "own-call", first.Line, doing: once);
            }

            Problem("program", Relative(service.File), $"{name} is called here {Differs(first.Origin)}: one host calls the solution's own method once{InBuilder(Relative(service.File), statement.Line(), name)}", "own-call", statement.Line(), doing: once);
            move.Held = false;
            return true;
        }

        move.OwnCalls.TryAdd(method, (normalized, originalText, arguments, origin, Relative(service.File), statement.Line(), statement.ToString()));
        return false;
    }

    /// <summary>What means the whole process where the service meant itself: a filter of every controller, the content root.</summary>
    private bool NotInOneHost(HostMove move, ServiceMove service, StatementSyntax statement, StatementSyntax original, string origin)
    {
        // A filter every controller of the process takes: in one host, every module's (MultiShop's Basket).
        if (GlobalAuthorizeFilter().IsMatch(statement.ToString()))
        {
            Problem("program", Relative(service.File), "an AuthorizeFilter in MVC's options applies to every controller of the process: in one host to every module's controllers, not this service's only", "global-filter", statement.Line(),
                doing: AuthorizeFilterDo(service.File, original));
            move.Held = false;
            return true;
        }

        // The content root is the host's folder in one host: what the service found by its own (eShop's Catalog pictures) is not there.
        if (ContentRoot().IsMatch(statement.ToString()) && !statement.ToString().Contains("SetBasePath(", StringComparison.Ordinal))
        {
            Problem("program", Relative(service.File), "the statement finds files by the content root, which is the host's folder in one host, not this service's", "content-root", statement.Line(),
                doing: $"Make the statement at {origin} find the service's files from its module's own assembly folder; then run join again.");
            move.Held = false;
            return true;
        }

        return false;
    }

    /// <summary>The service's own code named: the module's, not the host's (convert's "stays … join moves it").</summary>
    private bool OfTheModule(HostMove move, ServiceMove service, StatementSyntax written, string origin, string into)
    {
        var statement = WithBuilderMembers(written, service.Parts);
        if (!IntoModule(statement, service.Parts, service.OwnNames))
        {
            return false;
        }

        if (AddsSource(statement, service.Parts.Builder) is { } source)
        {
            Problem("program", Relative(service.File), $"{source}, {service.Name}'s own, adds to the configuration, and a module's builder takes no source: the host's configuration is built by then", "configuration-source", statement.Line(),
                doing: $"Call {source} in {service.Name}'s module, in ConfigureAppConfiguration(WebHostBuilderContext context, IConfigurationBuilder configuration), on that configuration — {source} takes an IConfigurationBuilder then —, and take the statement at {origin} out of the program; then run join again.");
            move.Held = false;
            return true;
        }

        var text = Renamed(statement, service.Renames);
        service.IntoModule.Add((statement, new Moved(text, origin, Normalize(text), into)));
        return true;
    }

    /// <summary>
    /// run-aspnetcore: Shopping.Web's UseExceptionHandler("/Error") and UseHsts, in the host's
    /// pipeline, answered the APIs' errors with /Error too — not a line said so.
    /// MultiShop: Basket's <c>if (IsDevelopment()) { app.MapOpenApi(); app.MapScalarApiReference(); }</c>
    /// was "the host's pipeline now — every module's requests go through it": a block that only maps endpoints
    /// runs no module's requests; its endpoints are the host's.
    /// </summary>
    private void ForEveryModule(ServiceMove service, StatementSyntax statement, string? name, string origin)
    {
        if (statement is IfStatementSyntax && OnlyMaps(statement, service.Parts.App) is { Count: > 0 } maps)
        {
            report.Steps.Add($"{origin}: its block maps {string.Join(", ", maps)} — endpoints, which the host maps now, once for every module; no module's requests go through it");
        }
        else if (statement is IfStatementSyntax || name?.StartsWith("Use", StringComparison.Ordinal) == true)
        {
            report.Notes.Add($"{origin}: {(name is null ? "its block" : name)} is the host's pipeline now — every module's requests go through it, not {service.Name}'s only");
        }
    }

    /// <summary>The service's own statements into its module's ConfigureServices: how many were written there.</summary>
    private int IntoItsModule(HostMove move, ServiceMove service)
    {
        if (service.IntoModule.Count == 0)
        {
            return 0;
        }

        // simple-store: a statement moved into ConfigureServices by hand — `var jwt` and AddAuthentication
        // with Bearer defaults, as verify's Do said — and AddIdentity, from earlier in the program, written after
        // it: Identity.Application the default, exit 0. Where the moved statement stood in the program join does
        // not know; where the order decides the default scheme, it says so with both places.
        if (ModuleRegistrations(service.Directory) is { Statements.Count: > 0 } there)
        {
            var present = there.Statements.Select(item => (item.Text, Origin: $"{Relative(there.File)}:{item.Line.ToString(CultureInfo.InvariantCulture)}")).ToList();
            var moving = service.IntoModule.Select(item => (item.Moved.Text, item.Moved.Origin)).ToList();
            var behind = EffectiveScheme([.. present, .. moving]);
            var aheadOf = EffectiveScheme([.. moving, .. present]);
            if (behind.Scheme != aheadOf.Scheme && moving.Any(item => item.Origin == behind.Origin) && present.Any(item => item.Origin == aheadOf.Origin))
            {
                Problem("program", Relative(service.File),
                    $"join writes the statement at {behind.Origin} into {service.Registering} at its end, after {aheadOf.Origin}: the module's default scheme becomes {behind.Raw}; ahead of it, it would be {aheadOf.Raw} — join does not know where {aheadOf.Origin} stood in the service's program",
                    "module-order", int.Parse(behind.Origin![(behind.Origin!.LastIndexOf(':') + 1)..], CultureInfo.InvariantCulture),
                    doing: $"Put the statement at {behind.Origin} into {service.Registering} where the program's order puts it relative to {aheadOf.Origin}, out of the service's program; then run join again.");
                move.Held = false;
            }
        }

        if (AddToModule(service.Directory, service.Parts.Builder, [.. service.IntoModule.Select(item => AsTheModuleHasIt(item.Statement, service.Parts.Builder, service.Reach))], service.Parts.Root.Usings))
        {
            if (service.IntoModule.Where(item => !service.Clients.ContainsKey(item.Moved)).Select(item => item.Moved.Origin).ToList() is { Count: > 0 } ownCode)
            {
                report.Steps.Add($"{string.Join(", ", ownCode)}: into {service.Registering} — the service's own code, which the host does not see");
            }

            foreach (var (client, library) in service.Clients)
            {
                report.Steps.Add($"{client.Origin}: into {service.Registering} — only {service.Name}'s code uses {library}, so its module connects to it, not the host");
            }

            intoModuleMoves.AddRange(service.IntoModule.Select(item => (item.Moved.Origin, service.Registering)));
            // Each method of the solution's the statement calls, not its first: progcoder's
            // builder.Services.AddApplicationServices().AddInfrastructureServices(cfg).AddApiServices(cfg)
            // was AddApplicationServices only — AddApiServices' AddCarter() and AddSwaggerServices, the host's
            // too, went unseen in 7 modules: 69 join-endpoint markers, SwaggerDoc("v1") eight times.
            move.MovedOwn.AddRange(service.IntoModule.SelectMany(item => item.Statement.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>())
                .Select(call => call.Expression is MemberAccessExpressionSyntax access ? access.Name.Identifier.ValueText : null)
                .OfType<string>().Where(move.Own.ContainsKey).Distinct(StringComparer.Ordinal).Select(method => (service.Name, method, service.Reach)));
            return service.IntoModule.Count;
        }

        move.Registrations.AddRange(service.IntoModule.Select(item => item.Moved));
        return 0;
    }

    /// <summary>What is left of a service's program: its usings, the types it declared, and the file gone.</summary>
    private void LeaveProgram(HostMove move, ServiceMove service, int intoModuleWritten)
    {
        move.Usings.AddRange(service.Parts.Root.Usings.Select(directive => directive.ToString().Trim()));

        // And what the service's code imports for every file — <Using> items, `global using` — which
        // its program relied on without saying; the fix loop takes out what the host does not use.
        move.Usings.AddRange(GlobalUsings(Path.Combine(root, service.Project.Path)));
        if (service.Parts.Types.Count > 0)
        {
            // The types the program declared are the service's own: they stay in its assembly, in a file of their own.
            var typesFile = Path.Combine(service.Directory, "ProgramTypes.cs");
            var text = new StringBuilder();
            foreach (var directive in service.Parts.Root.Usings)
            {
                text.Append(directive.ToFullString().TrimStart('\r', '\n'));
            }

            text.Append('\n');
            foreach (var type in service.Parts.Types)
            {
                text.Append(type.ToFullString().Trim()).Append("\n\n");
            }

            Files.Write(typesFile, text.ToString().TrimEnd() + "\n");
            report.Steps.Add($"{Relative(service.File)}: its types kept in {Relative(typesFile)}");
        }

        Files.Overlay!.Delete(service.File);
        // Its own count: "N statement(s) in the host so far" was read as this program's.
        var moved = move.Count - service.HostHad;
        report.Steps.Add($"{Relative(service.File)}: {moved.ToString(CultureInfo.InvariantCulture)} of its statement(s) into the host's program{(intoModuleWritten > 0 ? $", {intoModuleWritten.ToString(CultureInfo.InvariantCulture)} into its module" : string.Empty)}; the rest the host makes already or convert moved; the program deleted");
    }

    /// <summary>
    /// Into each module, what was its service's alone; what several services had stays in the host's pipeline, once,
    /// between routing and authentication, as before — in a module each, it would run once a module.
    /// </summary>
    private void RoutingIntoModules(HostMove move)
    {
        var shared = move.RoutingIntoModule.GroupBy(item => item.Moved.Normalized, StringComparer.Ordinal).Where(group => group.Select(item => item.Service).Distinct(StringComparer.Ordinal).Count() > 1)
            .Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
        var intoHost = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in move.RoutingIntoModule.GroupBy(item => item.Directory, StringComparer.OrdinalIgnoreCase))
        {
            var alone = group.Where(item => !shared.Contains(item.Moved.Normalized)).ToList();
            if (alone.Count > 0 && AddToModule(group.Key, alone[0].App, [.. alone.Select(item => item.Statement)], alone[0].Usings, "ConfigureRouting", "IApplicationBuilder", "app"))
            {
                report.Steps.Add($"{string.Join(", ", alone.Select(item => item.Moved.Origin))}: into {alone[0].Moved.Into} — between routing and authentication, in the host's UseModuleRouting(), while the module is in the process");
            }
            else
            {
                alone.Clear();
            }

            foreach (var item in group.Where(item => !alone.Contains(item) && intoHost.Add(item.Moved.Normalized)))
            {
                move.Pipeline.Add(item.Moved);
                pipelineSides[item.Moved] = 1;
            }
        }
    }
}
