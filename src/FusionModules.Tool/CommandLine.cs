using System.CommandLine;
using System.CommandLine.Help;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;
using System.Globalization;

namespace FusionModules.Tool;

/// <summary>A command of the tool: its help past the options, and what it says of a command line it does not take.</summary>
internal abstract class ToolCommand(string name, string description) : Command(name, description)
{
    /// <summary>What <c>--help</c> says after the options: what the command does and its exit codes.</summary>
    public string Details { get; init; } = "";

    /// <summary>The options <c>--help</c> lists apart, after the command's own: each section by its title.</summary>
    public List<(string Title, Option[] Options)> Sections { get; } = [];

    /// <summary>The options of another command this one refuses, each with the reason.</summary>
    public Func<string, string?> Refuses { get; init; } = _ => null;

    /// <summary>What is wrong with a command line, or null.</summary>
    public string? Wrong(ParseResult result)
    {
        // An option it does not know is, to the parser, one more value of an argument, or of an option that takes several.
        var values = result.CommandResult.Children
            .Where(child => child is ArgumentResult or OptionResult { Option.AllowMultipleArgumentsPerToken: true })
            .SelectMany(child => child.Tokens).Select(token => token.Value);
        if (result.UnmatchedTokens.Concat(values).FirstOrDefault(token => token.StartsWith('-')) is { } unknown)
        {
            return Refuses(unknown) ?? $"{Name} does not take {unknown}.";
        }

        return result.Errors.Count > 0 ? result.Errors[0].Message : null;
    }
}

/// <summary>A command and what its arguments are read into.</summary>
internal sealed class Command<T>(string name, string description) : ToolCommand(name, description)
{
    public Func<ParseResult, T> Read { get; set; } = null!;

    /// <summary>The arguments after the command's name, read; what is wrong with them is a <see cref="Program.UsageException"/>.</summary>
    public T Of(string[] args) => Of(Parse(args, CommandLine.Configuration));

    public T Of(ParseResult result) => Wrong(result) is { } wrong ? throw new Program.UsageException(wrong) : Read(result);
}

/// <summary>The commands of <c>dotnet modules</c>, their options and what each is read into.</summary>
internal static class CommandLine
{
    /// <summary>A token is itself: no @file, no -abc for -a -b -c.</summary>
    internal static readonly ParserConfiguration Configuration = new() { EnablePosixBundling = false, ResponseFileTokenReplacer = null };

    private const string PathHelp = "A solution (.sln, .slnx, .slnf), a project (.csproj), or a directory holding exactly one of either — or, holding neither, exactly one solution in the directories below it (three levels). Default: the current directory.";

    public static Command<InventoryOptions> Inventory()
    {
        var path = PathArgument();
        var output = Text("--output", "Write the JSON here. Default: .fusionmodules/reports/inventory.json, which git ignores, and what it holds in short to the console.", "file", "-o");
        var formats = Formats("json: all of it to standard output.", "json");
        var isStatic = Flag("--static", "Evaluate projects and read deployment files only: no restore, no build, no probe.");
        var statements = Flag("--statements", "Probe each host a second time, an instrumented build of its program, for what each statement of Program.cs (or Startup) adds.");
        var compare = Text("--compare", "Compare with an inventory taken before, as `compare` does, and exit with 2 when they differ.", "file");
        var shared = new InventoryArguments();
        return shared.AddTo(new Command<InventoryOptions>("inventory", "What a solution deploys and what each host composes, as JSON.")
        {
            Details = """
                Builds the solution and starts each host with a probe inside, up to its first request: the code before Run() runs.
                --static reads the projects only.

                Exit code 0 the document is written, with the hosts that did not start in its errors; 2 with --compare,
                the two differ; 4 the command line or its input is wrong. See docs/inventory.md.
                """,
        }.With(path).With(formats).With(output, isStatic, statements, compare).Reads(result =>
        {
            var options = shared.Read(result, path);
            options.Output = result.GetValue(output);
            options.Json = result.GetValue(formats) is { Length: > 0 };
            options.Static = result.GetValue(isStatic);
            options.Statements = result.GetValue(statements);
            options.Compare = result.GetValue(compare);
            return options;
        }));
    }

    public static Command<CompareOptions> Compare()
    {
        var before = new Argument<string>("before.json") { Description = "The inventory taken before." };
        var after = new Argument<string>("after.json") { Description = "The inventory taken after." };
        var merged = new Option<string[]>("--merged")
        {
            Description = "Compare the host of the second inventory with the services of the first that it took in.",
            HelpName = "host> <service>...",
            AllowMultipleArgumentsPerToken = true,
            Arity = ArgumentArity.OneOrMore,
        };
        merged.Validators.Add(result =>
        {
            if (result.Tokens.Count < 2)
            {
                result.AddError("--merged takes a host and the services it took in.");
            }
        });
        return new Command<CompareOptions>("compare", "Whether a step changed what a host composes: two inventories, host by host.")
        {
            Details = """
                Compares each host's endpoints, registrations, hosted services, DbContexts with their models, and errors.
                Exit code 0 the same, 2 different; 4 the command line or an inventory is wrong.
                """,
        }.With(before, after).With(merged).Reads(result =>
            result.GetValue(merged) is { Length: > 0 } names
                ? new CompareOptions(result.GetValue(before)!, result.GetValue(after)!, names[0], [.. names[1..]])
                : new CompareOptions(result.GetValue(before)!, result.GetValue(after)!, null, []));
    }

    public static Command<TopologyOptions> Topology()
    {
        var names = new Argument<string[]>("inventory.json | path")
        {
            Description = "An inventory, then the services to compose (default: all). With --modules: a solution, or an inventory of it.",
            Arity = ArgumentArity.ZeroOrMore,
        };
        var pairs = Flag("--pairs", "One line per pair of hosts instead: which ones merge cleanly.");
        var modules = new Option<string[]>("--modules")
        {
            Description = "For a solution whose modules are there already: what this set of them lacks — a module whose types one uses, a service, an entity that only a module left out gives — " +
                          "and the smallest set that lacks nothing, as HOSTINGSTARTUPASSEMBLIES takes it. No name: the smallest set of each module.",
            HelpName = "module",
            AllowMultipleArgumentsPerToken = true,
            Arity = ArgumentArity.ZeroOrMore,
        };
        var output = Text("--output", "Also write the same as JSON to this file; what is printed and the exit code stay as they are.", "file", "-o");
        var analysis = new AnalysisArguments();
        return analysis.AddTo(new Command<TopologyOptions>("topology", "What one host of these services would fail on, or what a set of modules lacks.")
        {
            Refuses = option => option is "--objective" or "--detail" or "--label" or "--compare" or "--boundaries" or "--underused-below" or "--format" or "--include-tests"
                ? $"{option} is evaluate's: topology does not take it."
                : null,
            Details = """
                Without --modules: what one host composing these hosts' services would report — what fails startup, what
                fails requests, what to reconcile — before anyone builds it. Exit code 2 when it would fail startup, 4 when the command line or the solution is wrong.
                With --modules: reads the source as evaluate does; the options of the inventory and the analysis are for
                it. Exit code 2 when the set lacks something.
                """,
        }.With(names).With(modules, pairs, output)).Reads(result =>
        {
            var given = result.GetValue(names) ?? [];
            if (result.GetResult(modules) is null)
            {
                return given.Length == 0 || analysis.IsGiven(result)
                    ? throw new Program.UsageException("topology takes an inventory and the services to compose, or a solution with --modules: the options of the analysis are for --modules.")
                    : new TopologyOptions(given[0], [.. given[1..]], result.GetValue(pairs), result.GetValue(output));
            }

            if (result.GetValue(pairs))
            {
                throw new Program.UsageException("--pairs compares hosts, and --modules chooses modules: topology takes one of them.");
            }

            if (given.Length > 1)
            {
                throw new Program.UsageException($"topology --modules takes one path, not {string.Join(' ', given)}: name the modules after --modules.");
            }

            var options = analysis.Read(result, given.FirstOrDefault());
            if (options.Inventory.Path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                // The inventory by its place, as topology takes it without --modules.
                if (options.InventoryFile is not null || result.Tokens.Any(token => token.Value is "--no-inventory" or "--probe"))
                {
                    throw new Program.UsageException("topology --modules takes one inventory: the file given, or the one --probe takes.");
                }

                options.NoInventory = false;
                options.InventoryFile = options.Inventory.Path;
                options.Inventory.Path = new InventoryOptions().Path;
            }

            // Names separated by spaces, commas or, as in HOSTINGSTARTUPASSEMBLIES, semicolons.
            var chosen = (result.GetValue(modules) ?? []).SelectMany(name => name.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            return new TopologyOptions(options.InventoryFile ?? "", [], Pairs: false, result.GetValue(output)) { Modules = [.. chosen], Analysis = options };
        });
    }

    public static Command<ConvertOptions> Convert()
    {
        var path = PathArgument();
        var before = Text("--before", "The inventory of the solution as it is, taken earlier; else taken now.", "file");
        var verify = Flag("--verify", "Accepted: convert always compiles, probes and compares.");
        var (dryRun, keepContexts, report, details, verifyCommand) = Writing("Leave the services' DbContexts as they are (no MOD0016).");
        var shared = new InventoryArguments();
        return shared.AddTo(new Command<ConvertOptions>("convert", "Makes every service of the solution a module of its own project.")
        {
            Refuses = OwnInventory("convert"),
            Details = """
                MOD0015's fix on each program and MOD0016's on each project, with the whole solution in view, and convert's
                own edits, held in memory: the hosts built in place and probed, the changed projects compiled in this
                process, each changed host probed again and compared with what it composed before. The files are written
                only when every step held. Prints what is left to do, what was verified (✓) and what was not (?); with --details,
                per service, also what moved, what was edited, and every statement the program keeps with the reason.

                A collision of the services that stops one host's start, and that convert cannot settle itself, is a
                MODULE-JOIN comment above the statement it concerns. What would behave otherwise without stopping the start
                is a line "differs in one host". Run again, convert takes out the markers whose reason is gone.

                Exit code 0 converted, ready to join; 1 converted, markers left: what join needs first, each at its place;
                2 not converted, nothing written: a service did not build, the conversion does not compile, or a host
                composes something else; 4 the command line or its input is wrong. See docs/convert.md.
                """,
        }.With(path).With(before, verify, dryRun, keepContexts, report, details, verifyCommand).Reads(result => new ConvertOptions
        {
            Inventory = shared.Read(result, path),
            Before = result.GetValue(before),
            Verify = result.GetValue(verify),
            DryRun = result.GetValue(dryRun),
            KeepContexts = result.GetValue(keepContexts),
            Report = result.GetValue(report),
            Details = result.GetValue(details),
            VerifyCommand = result.GetValue(verifyCommand),
        }));
    }

    public static Command<JoinOptions> Join()
    {
        var path = PathArgument();
        var host = Text("--host", "The host: a project file, or a directory to make one in; relative to the current directory, as every path of the command line.", "project");
        host.Required = true;
        var settings = new Option<string[]>("--setting")
        {
            Description = "The one value of a key in one process, repeatable: the host's settings get it, and the modules' values of it are no conflict (EventBus:SubscriptionClientName=eShop).",
            HelpName = "key>=<value",
        };
        settings.Validators.Add(result => Pairs(result, "--setting takes key=value"));
        var accept = new Option<string?>("--accept")
        {
            Description = "On a solution joined before: what join marks (of this kind) is so on purpose. It goes into .fusionmodules/join-decisions.json, not into the code; commit it. The marker is back when what it is about changes.",
            HelpName = "join-kind",
            Arity = ArgumentArity.ZeroOrOne,
        };
        var subject = Text("--subject", "With --accept: only the markers about what matches, as the report names it: --subject \"*IBasketService*\".", "glob");
        var why = Text("--why", "With --accept, required: why, kept with each decision.", "text");
        var (dryRun, keepContexts, report, details, verifyCommand) = Writing(
            "Leave the services' DbContexts as they are, each with its module (no MOD0016, no merge). Without it, convert takes them apart and join merges those of one database it can prove are one.");
        var shared = new InventoryArguments();
        return shared.AddTo(new Command<JoinOptions>("join", "Joins the services of a solution, each a module, in one host.")
        {
            Refuses = OwnInventory("join"),
            Details = """
                convert runs first, in this process; then the host is made (or given) and references each module, and the
                result is built and its host probed in a copy of the sources, and compared with what the services composed
                after convert. The files are written only when that held, all at once. Each problem is a line
                "file(line,column): join <stage>: message".

                What the host composes otherwise is a MODULE-JOIN(join-…) comment at its cause; compose files, Dockerfiles
                and gateways' addresses that point at a joined service are lines, not edits. The services' inventory after
                convert is kept in <host>/Properties/modules-before-join.json: commit it with the host; a later run compares
                with it. The report ends with what was verified (✓), what was not (?), and the guarantee given.

                Exit code 0 joined, the host composes what its modules did, but for what is decided; 1 joined and written
                with join's markers, or convert left markers and join did nothing (do what each says, run join again);
                2 nothing written, convert's result neither: the solution does not build, convert did not convert, a key has
                two values, a program cannot move, the joined solution does not build or its host does not start; 4 the
                command line or its input is wrong. See docs/join.md.
                """,
        }.With(path).With(host, settings, accept, subject, why, dryRun, keepContexts, report, details, verifyCommand).Reads(result =>
        {
            // --accept's kind is optional: what follows it and is no kind of join's is the path.
            var kind = result.GetValue(accept);
            var solution = result.GetValue(path);
            if (kind is not null && !Markers.IsJoins(kind))
            {
                solution = solution is null ? kind : throw new Program.UsageException($"--accept takes a kind of join's markers (join-registration), not '{kind}'.");
                kind = null;
            }

            var options = new JoinOptions
            {
                Inventory = shared.Read(result, solution),
                Host = result.GetValue(host)!,
                DryRun = result.GetValue(dryRun),
                KeepContexts = result.GetValue(keepContexts),
                Report = result.GetValue(report),
                Details = result.GetValue(details),
                VerifyCommand = result.GetValue(verifyCommand),
                Accept = result.GetResult(accept) is not null,
                AcceptKind = kind,
                AcceptSubject = NotBlank(result.GetValue(subject), "--subject"),
                Why = NotBlank(result.GetValue(why), "--why"),
            };
            foreach (var setting in result.GetValue(settings) ?? [])
            {
                // A key as configuration reads it: Identity__Url, as an environment variable writes it, is Identity:Url.
                var equals = setting.IndexOf('=', StringComparison.Ordinal);
                options.Settings[setting[..equals].Trim().Replace("__", ":", StringComparison.Ordinal)] = setting[(equals + 1)..];
            }

            return options switch
            {
                { Accept: false, Why: not null } => throw new Program.UsageException("--why goes with --accept: it is the reason of what --accept decides."),
                { Accept: false, AcceptSubject: not null } => throw new Program.UsageException("--subject goes with --accept: it says which markers --accept decides."),
                { Accept: true, Why: null } => throw new Program.UsageException("--accept needs --why <text>: the reason is what the next reader of the decision has."),
                _ => options,
            };
        }));
    }

    public static Command<(string? Path, bool Json)> MarkersOf()
    {
        var path = PathArgument();
        var json = Flag("--json", "Each in full: file, lines, kind, text.");
        return new Command<(string?, bool)>("markers", "The MODULE-JOIN markers of a solution as they are on disk, one a line; nothing built.")
            .With(path).With(json).Reads(result => (result.GetValue(path), result.GetValue(json)));
    }

    public static Command<EvaluateOptions> Evaluate()
    {
        var path = PathArgument();
        var objective = OneOf(Text("--objective", "pareto (default): the cut with the most cohesive links; modularity or mq: the best acyclic cut by that measure."), "pareto", "modularity", "mq");
        var detail = OneOf(Text("--detail", "How far down the Markdown shows the forest: folders by default."), "folders", "files", "types");
        var compare = Text("--compare", "An earlier evaluate.json, or its directory: what changed since.", "file|dir");
        var tests = Flag("--include-tests", "Read the test projects too.");
        var underused = new Option<double?>("--underused-below")
        {
            Description = "A reference is thin when the dependent names less than this share of the types of the dependency it can see: 0.1 (default) or 10%.",
            HelpName = "share",
            CustomParser = result => Share(result),
        };
        var formats = Formats("What to write, repeatable; without -o, all of it to standard output. Default: md and json into .fusionmodules/reports, which git ignores, and a summary to the console. html: one page, offline, the report inside.", "md", "json", "html");
        var output = Text("--output", "A file for one format, or a directory for evaluate.md, evaluate.json (and evaluate.html).", "file|dir", "-o");
        var analysis = new AnalysisArguments();
        return analysis.AddTo(new Command<EvaluateOptions>("evaluate", "How coupled and how cohesive the code is as it is laid out now.")
        {
            Details = """
                By project, folder, file and type, along the calls that run from where requests, messages and timers come
                in; and the cut of that tree with the most cohesive links. Reads the source; nothing is built or started.
                evaluate measures the structure of the code; topology checks whether hosts can merge.

                Exit code 0 the report is written, with the projects it could not read in its notes; 4 the command line or
                its input is wrong, an inventory is not complete, or no project could be read. See docs/evaluate.md.
                """,
        }.With(path).With(formats, output).With(objective, detail).With(compare).With(tests).With(underused).With(analysis.Label, analysis.Boundaries)).Reads(result =>
        {
            var options = analysis.Read(result, result.GetValue(path));
            options.Objective = result.GetValue(objective) ?? options.Objective;
            options.Detail = result.GetValue(detail) ?? options.Detail;
            options.Compare = result.GetValue(compare);
            options.IncludeTests = result.GetValue(tests);
            options.UnderusedBelow = result.GetValue(underused) ?? options.UnderusedBelow;
            return Written(options, result, formats, output);
        });
    }

    public static Command<Modularize.ModularizeOptions> Modularized()
    {
        var path = PathArgument();
        var host = Text("--host", "The host phase 1 proposes join into (default: a proposed name).", "project");
        var variants = Count("--variants", "How many points of the front the Markdown shows (default 6; the JSON has every variant).");
        var ceiling = new Option<(int? Types, double Share)?>("--ceiling")
        {
            Description = "The most types a module may hold: a number, or a share of the types (default 0.5: half).",
            HelpName = "n|share",
            CustomParser = result => result.Tokens[0].Value is var value && (value.Contains('.', StringComparison.Ordinal) || value.EndsWith('%'))
                ? (null, Share(result) ?? 0)
                : (Whole(result), 0),
        };
        var floor = Count("--floor", "A vertical under this many types is under the floor (default 3).");
        var groupBy = OneOf(Text("--group-by", "How entries make features before merging (default file)."), "file", "folder");
        var variant = Text("--variant", "The variant to give the steps for (default: the first point of the front past the code as it is).", "id");
        var noHistory = Flag("--no-history", "Do not read git's history (default: read, for reference).");
        var formats = Formats("What to write, repeatable; without -o, all of it to standard output. Default: md and json into .fusionmodules/reports, which git ignores, and a summary to the console.", "md", "json", "html");
        var output = Text("--output", "A file for one format, or a directory for modularize.md and modularize.json.", "file|dir", "-o");
        var analysis = new AnalysisArguments();
        return analysis.AddTo(new Command<Modularize.ModularizeOptions>("modularize", "The modules the code could have, and the steps to them.")
        {
            Refuses = option => option is "--objective" or "--detail" or "--compare" or "--include-tests" or "--underused-below" ? $"{option} is evaluate's: modularize does not take it." : null,
            Details = """
                Built from the features its entries serve, on a front of variants from the code as it is to small modules;
                the way to one host first, then the steps to the variant chosen, each with what to check after it. Writes
                nothing into the solution. The tests are always read.

                Exit code 0 the report is written — "nothing to propose" and "the hosts will not merge" are lines of it;
                4 the command line or its input is wrong. See docs/modularize.md.
                """,
        }.With(path).With(formats, output, variant, variants, host, ceiling, floor, groupBy, noHistory).With(analysis.Label, analysis.Boundaries)).Reads(result =>
        {
            var options = new Modularize.ModularizeOptions
            {
                Analysis = Written(analysis.Read(result, result.GetValue(path)), result, formats, output),
                Host = result.GetValue(host),
                Variant = result.GetValue(variant),
                NoHistory = result.GetValue(noHistory),
            };
            options.Variants = result.GetValue(variants) ?? options.Variants;
            var construction = options.Construction;
            options.Construction = (result.GetValue(ceiling) switch
            {
                { Types: { } types } => construction with { Ceiling = types },
                { Share: var share } => construction with { Ceiling = null, CeilingShare = share },
                null => construction,
            }) with
            {
                Floor = result.GetValue(floor) ?? construction.Floor,
                GroupBy = result.GetValue(groupBy) ?? construction.GroupBy,
            };
            return options;
        });
    }

    public static Command<Check.CheckOptions> BaselineCreate()
    {
        var path = PathArgument();
        var level = Text("--level", "modules: each project with a ModuleBase and the libraries only it uses; projects; folders; declared (boundaries.json's modules); or a level's name as evaluate writes it. " +
                                    "Default: the configuration's; without one, modules where there are two or more, else projects.");
        var config = Text("--config", "The configuration (default .fusionmodules/check.json, if there is one).", "file");
        var output = Text("--output", "Where to write the baseline (default .fusionmodules/baseline.json).", "file", "-o");
        var analysis = new AnalysisArguments();
        return analysis.AddTo(new Command<Check.CheckOptions>("create", "Writes the dependencies between the solution's modules as they are, for check to compare with.")
        {
            Refuses = NotOf("baseline create"),
            Details = """
                Written to .fusionmodules/baseline.json beside the solution, to commit. Exit code 0 written; 4 the input is
                wrong.
                """,
        }.With(path).With(level, config, output).With(analysis.Boundaries)).Reads(result => new Check.CheckOptions
        {
            Analysis = analysis.Read(result, result.GetValue(path)),
            Level = result.GetValue(level),
            Config = result.GetValue(config),
            Output = result.GetValue(output),
        });
    }

    public static Command<Check.CheckOptions> Checked()
    {
        var path = PathArgument();
        var baseline = Text("--baseline", "The baseline (default .fusionmodules/baseline.json).", "file");
        var config = Text("--config", "The configuration (default .fusionmodules/check.json, if there is one).", "file");
        var formats = Formats("What to write. Repeatable. Default: md to standard output; all three into a directory (check.md, check.json, check.sarif).", "md", "json", "sarif");
        var output = Text("--output", "A file for one format, or a directory.", "file|dir", "-o");
        var analysis = new AnalysisArguments();
        return analysis.AddTo(new Command<Check.CheckOptions>("check", "The code against the baseline: what got worse.")
        {
            Refuses = NotOf("check"),
            Details = """
                Fails on a dependency that makes or grows a cycle, on a new dependency the configuration forbids, and on a
                measure past a threshold the configuration sets; lists every dependency added, where the code makes it, every
                library another module uses now (at the level modules; no failure), and the measures' deltas. Takes the input
                and inventory options the baseline was made with.

                Exit code 0 passed; 1 failed; 4 the command line, the configuration or the baseline is wrong. See
                docs/check.md.
                """,
        }.With(path).With(baseline, config, formats, output).With(analysis.Boundaries)).Reads(result =>
        {
            var options = new Check.CheckOptions
            {
                Analysis = analysis.Read(result, result.GetValue(path)),
                Baseline = result.GetValue(baseline),
                Config = result.GetValue(config),
                Output = result.GetValue(output),
            };
            options.Formats.AddRange(result.GetValue(formats) ?? []);
            return options.Output is { } file && Path.GetExtension(file) is ".md" or ".json" or ".sarif" && options.Formats.Count > 1
                ? throw new Program.UsageException($"{options.Output} is one file: give one --format, or a directory.")
                : options;
        });
    }

    /// <summary>The root: every command, bound to what runs it, and a help that ends with each command's details.</summary>
    public static RootCommand Root(params Command[] commands)
    {
        var root = new RootCommand("The code of a .NET solution as modules: see how it hangs together, keep it so in CI, and move a set of services into one application.");
        foreach (var command in commands)
        {
            root.Subcommands.Add(command);
        }

        var help = root.Options.OfType<HelpOption>().Single();
        help.Action = new HelpWithDetails((SynchronousCommandLineAction)help.Action!);
        root.Options.OfType<VersionOption>().Single().Action = new ToolVersion();
        return root;
    }

    /// <summary>Runs the command the arguments name; what is wrong with them is a <see cref="Program.UsageException"/>.</summary>
    public static async Task<int> RunAsync(RootCommand root, string[] args)
    {
        var result = root.Parse(args, Configuration);
        if (result.Action is ParseErrorAction or null)
        {
            throw new Program.UsageException((result.CommandResult.Command as ToolCommand)?.Wrong(result) ??
                (result.UnmatchedTokens.Count > 0 ? $"Unknown command '{result.UnmatchedTokens[0]}'." : result.Errors[0].Message));
        }

        // Ctrl+C: the default two seconds, but for the commands that change the solution, which first put back what they changed on the disk.
        var configuration = new InvocationConfiguration { EnableDefaultExceptionHandler = false };
        if (result.CommandResult.Command.Name is "convert" or "join")
        {
            configuration.ProcessTerminationTimeout = TimeSpan.FromSeconds(30);
        }

        return await result.InvokeAsync(configuration);
    }

    /// <summary>Binds a command to what runs it.</summary>
    public static Command Runs<T>(this Command<T> command, Func<T, CancellationToken, Task<int>> run)
    {
        command.SetAction((result, cancellationToken) => run(command.Of(result), cancellationToken));
        return command;
    }

    /// <summary>The version without the commit after its +.</summary>
    private sealed class ToolVersion : SynchronousCommandLineAction
    {
        public override bool ClearsParseErrors => true;

        public override int Invoke(ParseResult parseResult)
        {
            parseResult.InvocationConfiguration.Output.WriteLine(Program.Version);
            return 0;
        }
    }

    private sealed class HelpWithDetails(SynchronousCommandLineAction help) : SynchronousCommandLineAction
    {
        public override bool ClearsParseErrors => true;

        public override int Invoke(ParseResult parseResult)
        {
            var output = parseResult.InvocationConfiguration.Output;
            var command = parseResult.CommandResult.Command as ToolCommand;
            var apart = command?.Sections.SelectMany(section => section.Options).ToHashSet() ?? [];
            // As it is typed: the file is dotnet-modules, the command is not.
            output.WriteLine(Text(option => !apart.Contains(option)).Replace("dotnet-modules", Invocation.Tool, StringComparison.Ordinal).TrimEnd());
            foreach (var (title, options) in command?.Sections ?? [])
            {
                var text = Text(options.Contains);
                output.WriteLine();
                output.WriteLine($"{title}:");
                output.WriteLine(text[(text.IndexOf('\n', text.IndexOf("Options:", StringComparison.Ordinal)) + 1)..].TrimEnd());
            }

            output.WriteLine();
            output.WriteLine(command is { Details.Length: > 0 } ? command.Details : $"Run '{Invocation.Tool} <command> --help' for a command's options and exit codes.");
            return 0;

            // The help of the command with these of its options.
            string Text(Func<Option, bool> shown)
            {
                var hidden = parseResult.CommandResult.Command.Options.Concat(parseResult.RootCommandResult.Command.Options).Distinct()
                    .Where(option => !option.Hidden && !shown(option)).ToList();
                hidden.ForEach(option => option.Hidden = true);
                using var text = new StringWriter { NewLine = output.NewLine };
                parseResult.InvocationConfiguration.Output = text;
                try
                {
                    help.Invoke(parseResult);
                }
                finally
                {
                    parseResult.InvocationConfiguration.Output = output;
                    hidden.ForEach(option => option.Hidden = false);
                }

                return text.ToString();
            }
        }
    }

    /// <summary>How an inventory is taken: what every command that takes one passes on.</summary>
    private sealed class InventoryArguments
    {
        private readonly Option<TimeSpan?> timeout = new("--timeout")
        {
            Description = "How long one host may take to start under the probe (default 60).",
            HelpName = "seconds",
            CustomParser = result =>
            {
                if (double.TryParse(result.Tokens[0].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) && seconds > 0 && seconds <= int.MaxValue / 1000)
                {
                    return TimeSpan.FromSeconds(seconds);
                }

                result.AddError($"--timeout expects a positive number of seconds, not '{result.Tokens[0].Value}'.");
                return null;
            },
        };

        private readonly Option<string?> configuration = Text("--configuration", "Build configuration (default Debug).", "configuration", "-c");
        private readonly Option<string?> framework = Text("--framework", "Target framework to build and probe multi-targeted hosts with (default: the highest).", "tfm", "-f");
        private readonly Option<string?> environment = Text("--environment", "ASPNETCORE_ENVIRONMENT / DOTNET_ENVIRONMENT for every probed host (default: the deployment's own, else Development).", "name");

        private readonly Option<string[]> variables = new("--env")
        {
            Description = "An extra environment variable for every probed host, NAME=VALUE; or for one, host:NAME=VALUE, named by its service, project or assembly name. Repeatable.",
            HelpName = "[host:]NAME=VALUE",
        };

        private readonly Option<string?> launchProfile = Text("--launch-profile", "The launchSettings.json profile whose environment a host without orchestration is probed with (default: the first \"Project\" profile).", "name");
        private readonly Option<string[]> composeFiles = Texts("--compose-file", "Use these compose files rather than discovering them, even beside an Aspire AppHost. Repeatable.", "file");
        private readonly Option<bool> noDocker = Flag("--no-docker", "Parse compose files directly, without `docker compose config`.");
        private readonly Option<bool> allServices = Flag("--all-services", "List every DI registration, not only those touching the solution's own assemblies.");
        private readonly Option<string?> workDirectory = Text("--work-dir", "Where the tool keeps what is its own: probe results, the probed hosts' working directories (default: a directory under the system temp directory). The solution builds in place, in its own bin and obj.", "dir");
        private readonly Option<int?> parallel = Count("--parallel", "Probes to run at once (default: half the processors, at most 4).");
        private readonly Option<bool> quiet = Flag("--quiet", "No progress on standard error.", "-q");
        private readonly Option<bool> noCache = Flag("--no-cache", "Probe every host anew. Otherwise a host whose files, environment and options are as a run before probed them is taken from that probe. For evaluate, modularize, baseline and check also: read every project anew; otherwise one is as an earlier run read it, where nothing MSBuild reads has changed.");

        public InventoryArguments() => variables.Validators.Add(result => Pairs(result, "--env expects NAME=VALUE"));

        /// <summary>For the hosts that are built and started.</summary>
        public Option[] OfHosts => [environment, variables, launchProfile, timeout, parallel];

        private Option[] Rare => [configuration, framework, composeFiles, noDocker, allServices, workDirectory, noCache];

        /// <summary>Adds them to a command, those it seldom needs in sections of its help. <paramref name="ofHosts"/>: the title of the hosts', and what else is there.</summary>
        public Command<T> AddTo<T>(Command<T> command, string ofHosts = "How the hosts are started", params Option[] more)
        {
            command.Sections.Add((ofHosts, [.. more, .. OfHosts]));
            command.Sections.Add(("Seldom needed", Rare));
            return command.With([.. more, .. OfHosts, .. Rare]).With(quiet);
        }

        public InventoryOptions Read(ParseResult result, Argument<string?> path) => Read(result, result.GetValue(path));

        public InventoryOptions Read(ParseResult result, string? path)
        {
            var options = new InventoryOptions
            {
                Framework = result.GetValue(framework),
                EnvironmentName = result.GetValue(environment),
                LaunchProfile = result.GetValue(launchProfile),
                ComposeFiles = [.. result.GetValue(composeFiles) ?? []],
                UseDockerCli = !result.GetValue(noDocker),
                AllServices = result.GetValue(allServices),
                WorkDirectory = result.GetValue(workDirectory),
                Quiet = result.GetValue(quiet),
                NoCache = result.GetValue(noCache),
            };
            options.Path = path ?? options.Path;
            options.ProbeTimeout = result.GetValue(timeout) ?? options.ProbeTimeout;
            options.Configuration = result.GetValue(configuration) ?? options.Configuration;
            options.Parallelism = result.GetValue(parallel) ?? options.Parallelism;
            foreach (var pair in result.GetValue(variables) ?? [])
            {
                var equals = pair.IndexOf('=', StringComparison.Ordinal);
                var (key, value) = (pair[..equals], pair[(equals + 1)..]);
                var colon = key.IndexOf(':', StringComparison.Ordinal);
                if (colon > 0 && colon < key.Length - 1)
                {
                    // For one host; decided against the hosts once they are known.
                    options.ScopedEnvironment.Add((key[..colon], key[(colon + 1)..], value));
                }
                else
                {
                    options.Environment[key] = value;
                }
            }

            return options;
        }
    }

    /// <summary>What the analysis reads: of evaluate, modularize, check, and topology --modules.</summary>
    private sealed class AnalysisArguments
    {
        private readonly InventoryArguments shared = new();
        private readonly Option<string?> inventory = Text("--inventory", "Use an inventory taken before instead of taking one.", "file");
        private readonly Option<bool> probe = Flag("--probe", "Build the solution and start each host with a probe inside, for the entries and services it composes. Without it the source alone is read: nothing is built or started.");
        private readonly Option<bool> noInventory = Flag("--no-inventory", "Accepted: the source alone is what is read without --probe.");
        private readonly Option<bool> allowPartial = Flag("--allow-partial-inventory", "Measure though a host did not build or start.");
        private readonly Option<bool> noRestore = Flag("--no-restore", "Do not restore before reading the source.");
        private readonly Option<string[]> include = Texts("--include", "Read only the projects whose name or path matches. Repeatable.", "glob");
        private readonly Option<string[]> exclude = Texts("--exclude", "Leave these projects out. Repeatable.", "glob");
        private readonly Option<bool> verbose = Flag("--verbose", "What the analysis does as it does it, on standard error.", "-v");

        public Option<string?> Label { get; } = Text("--label", "Name this evaluation: a step of a migration.", "text");

        public Option<string?> Boundaries { get; } = Text("--boundaries",
            "The declared boundaries (default .fusionmodules/boundaries.json, if there is one): what crosses a separation. modularize does not merge across them; check's level 'declared' keeps them.", "file");

        public AnalysisArguments() => noInventory.Hidden = true;

        /// <summary>Whether the command line has one of them.</summary>
        public bool IsGiven(ParseResult result) => result.CommandResult.Command.Options.Except([Label, Boundaries]).Any(option => added.Contains(option) && result.GetResult(option) is { Implicit: false });

        private HashSet<Option> added = [];

        public Command<T> AddTo<T>(Command<T> command)
        {
            var own = command.Options.ToHashSet();
            shared.AddTo(command.With(probe, inventory, include, exclude, noRestore, noInventory, verbose), "With --probe, how the hosts are started", allowPartial);
            added = [.. command.Options.Where(option => !own.Contains(option))];
            return command;
        }

        public EvaluateOptions Read(ParseResult result, string? path)
        {
            var probed = result.GetValue(probe);
            if (probed && result.GetValue(noInventory))
            {
                throw new Program.UsageException("--probe and --no-inventory exclude each other.");
            }

            if (!probed && shared.OfHosts.FirstOrDefault(option => result.GetResult(option) is { Implicit: false }) is { } ofHosts)
            {
                throw new Program.UsageException($"{ofHosts.Name} is for hosts that are started: give --probe with it. Without --probe the source alone is read.");
            }

            var options = new EvaluateOptions
            {
                Inventory = shared.Read(result, path),
                InventoryFile = result.GetValue(inventory),
                NoInventory = !probed && result.GetValue(inventory) is null,
                AllowPartialInventory = result.GetValue(allowPartial),
                NoRestore = result.GetValue(noRestore),
                Include = [.. result.GetValue(include) ?? []],
                Exclude = [.. result.GetValue(exclude) ?? []],
                Verbose = result.GetValue(verbose),
                Label = result.CommandResult.Command.Options.Contains(Label) ? result.GetValue(Label) : null,
                Boundaries = result.CommandResult.Command.Options.Contains(Boundaries) ? result.GetValue(Boundaries) : null,
            };
            return options.InventoryFile is null ? options
                : probed || result.GetValue(noInventory) ? throw new Program.UsageException($"--inventory and {(probed ? "--probe" : "--no-inventory")} exclude each other.")
                : options;
        }
    }

    private static EvaluateOptions Written(EvaluateOptions options, ParseResult result, Option<string[]> formats, Option<string?> output)
    {
        options.Formats = [.. result.GetValue(formats) ?? []];
        options.Output = result.GetValue(output);
        Reports.Check(options.Formats, options.Output);
        return options;
    }

    /// <summary>What convert and join have alike: whether and how they write.</summary>
    private static (Option<bool> DryRun, Option<bool> KeepContexts, Option<string?> Report, Option<bool> Details, Option<string?> VerifyCommand) Writing(string keepContexts) =>
        (Flag("--dry-run", "Everything but the writing."),
         Flag("--keep-contexts", keepContexts),
         Text("--report", "The report as JSON too.", "file"),
         Flag("--details", "Print the whole report: every file, every statement and why it stays. Without it, that goes to a file the report names."),
         Text("--verify-command", "Run this command (dotnet test …) in a copy of the solution with the result, before writing it; not exit 0, nothing is written (exit 2).", "cmd"));

    /// <summary>The inventory's options convert and join would only ignore: their inventory is their own.</summary>
    private static Func<string, string?> OwnInventory(string command) => option => option is "-o" or "--output" or "--compare" or "--statements" or "--static" or "--before" or "--verify"
        ? $"{command} does not take {option}: it takes its inventories itself, with every statement's facts, and writes its report with --report."
        : null;

    private static Func<string, string?> NotOf(string command) => option => option is "--objective" or "--detail" or "--compare" or "--label" or "--underused-below" or "--format" or "--level" or "--baseline"
        ? $"{option} is not {command}'s."
        : null;

    private static Command<T> With<T>(this Command<T> command, params Argument[] arguments)
    {
        foreach (var argument in arguments)
        {
            command.Arguments.Add(argument);
        }

        return command;
    }

    private static Command<T> With<T>(this Command<T> command, params Option[] options)
    {
        foreach (var option in options)
        {
            command.Options.Add(option);
        }

        return command;
    }

    private static Command<T> Reads<T>(this Command<T> command, Func<ParseResult, T> read)
    {
        command.Read = read;
        return command;
    }

    private static Argument<string?> PathArgument() => new("path") { Description = PathHelp, Arity = ArgumentArity.ZeroOrOne };

    private static Option<bool> Flag(string name, string description, params string[] aliases) => new(name, aliases) { Description = description, Arity = ArgumentArity.Zero };

    private static Option<string?> Text(string name, string description, string? value = null, params string[] aliases) => new(name, aliases) { Description = description, HelpName = value };

    private static Option<string[]> Texts(string name, string description, string value) => new(name) { Description = description, HelpName = value };

    private static TOption OneOf<TOption>(TOption option, params string[] allowed) where TOption : Option
    {
        option.HelpName = string.Join('|', allowed);
        option.CompletionSources.Add(allowed);
        option.Validators.Add(result =>
        {
            if (result.Tokens.FirstOrDefault(token => !allowed.Contains(token.Value, StringComparer.Ordinal)) is { } wrong)
            {
                result.AddError($"{option.Name} expects {string.Join(", ", allowed[..^1])} or {allowed[^1]}, not '{wrong.Value}'.");
            }
        });
        return option;
    }

    private static Option<string[]> Formats(string description, params string[] allowed) => OneOf(new Option<string[]>("--format") { Description = description }, allowed);

    /// <summary>A whole number of at least one.</summary>
    private static Option<int?> Count(string name, string description) => new(name) { Description = description, HelpName = "n", CustomParser = Whole };

    private static int? Whole(ArgumentResult result)
    {
        if (int.TryParse(result.Tokens[0].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number >= 1)
        {
            return number;
        }

        result.AddError($"{Of(result)} expects a whole number of at least 1, not '{result.Tokens[0].Value}'.");
        return null;
    }

    /// <summary>A share, as a fraction (0.1) or in percent (10%): above 0 and at most 1.</summary>
    private static double? Share(ArgumentResult result)
    {
        var value = result.Tokens[0].Value;
        var percent = value.EndsWith('%');
        if (double.TryParse(percent ? value[..^1] : value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && (percent ? number / 100 : number) is > 0 and <= 1 and var share)
        {
            return share;
        }

        result.AddError($"{Of(result)} expects a share above 0 and at most 1 (0.1, or 10%), not '{value}'.");
        return null;
    }

    private static void Pairs(OptionResult result, string expects)
    {
        if (result.Tokens.FirstOrDefault(token => token.Value.IndexOf('=', StringComparison.Ordinal) <= 0) is { } wrong)
        {
            result.AddError($"{expects}, not '{wrong.Value}'.");
        }
    }

    private static string? NotBlank(string? value, string option) => value is null || value.Trim().Length > 0 ? value?.Trim() : throw new Program.UsageException($"{option} needs a value.");

    private static string Of(ArgumentResult result) => (result.Parent as OptionResult)?.Option.Name ?? result.Argument.Name;
}
