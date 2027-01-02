# `dotnet modules convert`: reference

> Every option, rule and limit, to look things up in. For what the command does and how to use it,
> read [convert](../convert.md).

Turns every service of a solution into a module of its own project, in one run, and says what is
left to do before the services can share one host — which [`dotnet modules join`](join.md) then
makes. Each service keeps running alone as it did:
its project stays an executable, its `Program.cs` keeps what belongs to the application, and
`Module.cs` gets what is the service's own ([MOD0015](../rules/MOD0015.md),
[MOD0016](../rules/MOD0016.md)).

```bash
dotnet modules convert path/to/Shop.slnx
echo $?   # 0, 1, 2 or 4
```

Nothing is written until the conversion is proved. If it cannot be proved, nothing is written at
all.

## What a run does

0. **Brings the FusionModules packages** to the tool's own version, wherever the solution keeps it:
   the project, `Directory.Packages.props`, a property. A property that something else reads too —
   another package, a condition, the solution's own version — stays, and the version is written at
   the reference itself. A newer one stays, and a line says to update the tool. When no project
   references `FusionModules`, each web service and worker for net8.0 or later gets the reference;
   when one does, the others are left out on purpose. If the package sources do not have the
   version, the run ends with exit 4. The files are put back when nothing is written.
   Where `.editorconfig` raises every analyzer diagnostic to an error, MOD0015 and MOD0016 are set to
   `suggestion` below that line: they are advice on what can move into a module.
1. **Builds the hosts in place**, with restore, as `dotnet build` would, into their own `bin/` and
   `obj/`. These are the services the deployment runs and the projects they reference. A service
   that does not build stops the run: exit 2.
2. **Takes the inventory** of every host ([inventory.md](inventory.md)), probes in parallel. A
   service that does not start under the probe stops the run: exit 2 — its conversion could not be
   proved. A project convert does not take (a framework before net8.0, no FusionModules reference)
   that does not start is a line, not a failure.
3. **Converts in memory**, on the solution held open in Roslyn for the whole run:
   - a program's local functions given the builder or the application and called once
     (`ConfigureServices(builder);`) are put in place of their calls first, and a note names them:
     what they hold is the program's, and is converted as the rest of it;
   - MOD0015 on each program; a service whose program has nothing of its own to move, and no
     module class, gets an empty one — a new `Module.cs` with
     `[assembly: HostingStartup(typeof(<namespace>.Module))]`, its usings and
     `internal sealed class Module : ModuleBase { }` — so that join takes it as a module
     (`<service>: converted — … an empty module made, for join to take`). To keep a service out of
     join, take its FusionModules reference out;
   - MOD0016 on each project that has a context to take apart (`--keep-contexts` skips it, and with it join's merge of contexts): the
     projects of the services it took, and the libraries of the solution they reference, by project
     references, however far — a context is often kept in a library of its own
     (`Ordering.Infrastructure`), which needs no FusionModules reference for it. A project that is
     neither, with a context MOD0016 would take apart, is left as it is, and a note says so
     (`MOD0016 left <project> as it is: … — <project> is a service convert did not take (<why>)`,
     or `… — <project> is neither a service convert took nor a library of one`): a service convert
     did not take (a program for .NET before 8) reaches no library, nor does a library no service
     references; add the reference or run
     `dotnet format analyzers --diagnostics MOD0016` on it;
   - convert's own edits for what the services collide on, where an edit can settle it.
4. **Compiles the changed projects in its own process.** Generators it cannot load, such as Razor
   from a newer SDK, are taken as the build ran them. Where a changed file is one only such a
   generator reads (a `.razor` page), the projects are built from a copy of the sources, outside
   the solution.
5. **Probes each changed host** from a temporary folder: its build output with the changed
   assemblies in place.
6. **Compares the two inventories,** up to the module. Order counts only where it matters: the
   middleware pipeline, and registrations of one type where the last one wins. Two kinds of
   difference are allowed:
   - those convert's own edits declare: a key, a renamed scheme or health check, startup work
     moved into the module;
   - a host that now starts because its startup work moved.

   A host that stopped early — its program opens a database after `Build()` — is compared as far as it
   was read: the endpoints it did not reach before are named in a note, and the verdict names the checks
   "compared in part".
   A service that composes something else is converted again with less moved, and compared again. First
   the statements that register what differs stay in its `Program.cs`; if that is not enough, all of them
   do. A note names the service and the difference. The other services are converted as they were.
7. **Writes,** only when all of the above held: the converted code, convert's own edits, and the
   MODULE-JOIN markers. All the files or none: when one cannot be written, or was changed while
   convert worked, those written already are put back, the file is named, and the exit code is 2.

## Exit codes

| Code | Meaning | Written |
|---|---|---|
| 0 | Converted. Nothing is left to do before [join](join.md). | Everything |
| 1 | Converted, with MODULE-JOIN markers: the edits [join](join.md) needs first. A rerun is 1 again until they are made. Or `dotnet build` stops at what an analyzer says of the result: see [Limits](#limits). | Everything |
| 2 | Not converted: none of the services can be a module, a host did not build before, the conversion does not compile, a host composes something else after it whatever stays in its program, or `--verify-command` failed. | Nothing |
| 4 | Input error: no solution, a wrong argument, `--before` older than the sources. | Nothing |

Codes 3 (an error of the tool's own) and 130 (Ctrl+C) are [every command's](../compatibility.md#exit-codes); nothing is written with either.

The console gets a short report: every marker with its place, `file:line`, under **Left to you before
join**, what will differ in one host, what to know. With code 2 it says why instead: the build or
compile errors by file, or each host's differences. The whole report — per service, what moved, what
was edited, every statement the program keeps and why; each marker's text — is in
`.fusionmodules/reports/convert-report.txt` beside the solution, which git ignores and the last line names, or in
the console with `--details`. Either ends with what was verified (✓) and what was not (?), and the guarantee given, as join's does:
[What was verified](join.md#what-was-verified). A difference is ✗ here — convert writes nothing then
— where join marks it.

## Options

| Option | |
|---|---|
| `--dry-run` | Everything but the writing. The exit code is the one a real run would give. |
| `--keep-contexts` | No MOD0016: the `DbContext`s stay as they are. |
| `--details` | The whole report in the console, and no file of it. |
| `--report <file>` | The report as JSON: services, edits, markers, failures, phases. |
| `--before <inventory.json>` | An inventory taken before, used instead of a new one when no C# source changed since. |
| `--verify-command <cmd>` | Your command (`dotnet test …`), run in a copy with convert's result before it is written; not exit 0, nothing is written (exit 2). |
| `--verify` | Accepted, changes nothing: convert always compiles, probes and compares. |
| inventory's options | `--no-docker`, `--work-dir`, `--parallel`, `--configuration` and the others ([inventory.md](inventory.md#usage)). `--timeout 240` where a service needs longer than a minute to start. |

## A solution filter, a project deployed twice

- With a `.slnf`, only its projects are edited and compiled. Notes name the services left outside, and
  the projects outside that reference what convert changed: build the whole solution afterwards.
- A project the deployment runs twice, as replicas or under two names, is one module. Take the second
  deployment out yourself after join.

## MODULE-JOIN markers

A marker is a comment above the line to change. It says:

- what collides, and why one host fails on it or behaves otherwise;
- what to do;
- each other place, `At file:line, now: <the line as it is>`.

Make the edit, delete the comment, and run convert again. It takes out every marker, and writes
again the ones whose reason is still there. `dotnet modules markers` lists the markers on disk.

| Marker | When | What to do |
|---|---|---|
| `service-collision` | Modules register one contract with implementations of their own, and convert cannot key them: a factory, or a set read as a sequence. | Key each module's registration and its consumers, or let the host have one. |
| `auth-scheme` | One scheme name registered by every module alike, or by shared code each module calls. A second registration stops one host's start. Also a scheme that would be renamed (below), in a module that reads the user by one scheme and sends to sign in by another, such as cookies and OpenID Connect. | Register it once, in the host; or let the shared code take a scheme name from each module. For the two schemes: if one of the services is to be the host, reference `FusionModules` in the others only; or name both and set `ForwardChallenge`. |
| `content-root` | A module finds files by `ContentRootPath` or `WebRootPath`, its program's statements included (join moves them into the host or the module); not the program's `SetBasePath`. In one host that is the host's folder. | Find them by the module assembly's folder, or ship them with the host. |
| `route-collision` | Two modules serve one route and method with handlers of their own. | A path of each module's own (a prefix), or keep one. |
| `endpoint-name` | Two modules name endpoints alike, and convert cannot rename it: the name is an expression it cannot evaluate, or shared code names or links by it. Link generation throws in one host. | A name of each module's own, wherever code links by it. |
| `one-per-process` | Several services each start a MassTransit bus (`AddMassTransit`, or the solution's method that calls it, such as `AddMessageBroker`). A second `AddMassTransit` stops one host's start. The places are that method's calls, its declaration and, for a bus per module, the code that publishes. | Where a service binds its bus to a `DbContext` of its own (an EF outbox) or a saga: a bus per module, MassTransit's MultiBus (`AddMassTransit<I<Module>Bus>`, `AddEntityFrameworkOutbox<I<Module>Bus, TDb>`, publishing through `Bind<I<Module>Bus, IPublishEndpoint>`). Otherwise one bus: the same statement in each service's `Program.cs`, adding every module's consumers the process has, which join makes once in the host. No service loses its bus: each still starts alone. The same statement in each program already is no marker. |
| `one-per-process` (Marten) | Several services each configure Marten's one `IDocumentStore` (`AddMarten`) otherwise. In one host the last one is every module's, its database too. | `AddMarten` in one module, a store of its own in each other: `AddMartenStore<I<Module>Store>`. join stops while they stand. |
| `shared-table` | Two modules' `DbContext`s map one table. | Decide which module owns it ([data](../../skill/skills/fusion-modules-migration/references/data.md)). |

## What convert edits itself

Each edit is listed in the report under **convert settled for one host**, and proved by the compilation and the
comparison like the rest:

| Edit | What |
|---|---|
| `service-collision` | A contract each module registers plainly: keyed by the service's name, and its own consumers take it with `[FromKeyedServices]`. |
| `auth-scheme` | A scheme each module registers otherwise in its own code: renamed after the module's project, in the registration and wherever the module authorizes. Not where the module signs in by another scheme than it reads the user by: that is a marker. |
| `settings-key` | A key each module's own code reads by name: a key per module, in the reads and in the settings. A connection string most modules share: their value, set for the others. |
| `endpoint-name` | An endpoint name each module gives and links by in its own code (a literal, `nameof` or a string constant): each of those arguments becomes the name after the module's project. |
| `user-secrets` | One store for the modules' user secrets. |
| `one-per-process` | Shared code that starts a hosted service for each caller (a message bus): it returns at its start when the service is registered already, so one process gets one. |

What neither stops one host's start nor needs code changed before join is a line of the report
under **Will differ in one host**, and nothing in the code. Examples: a program that keeps a registration of
its own, or a scheme renamed only where code names it.

**Configuration is [join's](join.md).** A key the modules value otherwise, and a module's own
`appsettings*.json` that one host does not read, are not markers. Taking the modules' settings
into the host is join's work, and a conflict there is join's error. convert reports a key the
modules value otherwise as one such line, one per key with every settings file in
it. Its own edits of keys and secrets, in the table above, stay: they change code that reads a key,
not the values.

## Running it again

The loop is: convert, make a marker's edit, delete its comment, convert again. A run takes the
probes the run before kept ([the work directory](inventory.md#the-work-directory)):
- the inventory after of a run that wrote keeps its probes of what it wrote;
- the next run probes again only the hosts whose projects, or the projects they reference,
  changed since;
- the build in place runs every time, and builds only what changed.

`--no-cache` probes everything.

## Limits

- **Compiled in memory.** The tool's Roslyn compiles the changed projects. A changed `.razor` page
  is checked by building a copy of the sources outside the solution: the solution's folder, and from
  the folders between it and the repository's root (the nearest `.git`) their own files, with what
  their `.props` and `.targets` import. So is a project the tool's Roslyn
  cannot compile as it is, with the same errors before conversion (pages of a host that name a
  Razor class library's components, which only the build generates): its errors are not
  convert's, the build from the copy proves it, and its own build output is what is probed.
- **Your own analyzers.** Those of the changed projects that raise a rule to an error run over the result. Their errors
  do not stop convert: they are listed under **dotnet build stops here**, with exit code 1. So is a program that uses the
  types of a project that is a module now ([MOD0004](../rules/MOD0004.md)). An analyzer built for a newer compiler than the
  tool's is not run.
- **Programs not run are not built.** A program the deployment does not run is held to the
  compile errors it had before conversion.
- **What it cannot see** it does not mark: a value that only a library or the environment reads,
  or a route mapped by a component that the probe never builds.
- **New files** get a byte order mark where the `Program.cs` beside them has one.
