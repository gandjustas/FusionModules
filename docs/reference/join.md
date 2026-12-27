# `dotnet modules join`: reference

> Every option, rule and limit, to look things up in. For what the command does and how to use it,
> read [join](../join.md).

`join` puts the services of a solution into one host, each as a module. It starts from what
[`convert`](convert.md) makes: every service a module of its own project.

> **Preview.** join has brought open solutions to exit 0 after the edits its problems and markers
> asked for, and gives the same result run after run. What exit 0 does not promise is listed in
> [Known limits](#known-limits); read it before you trust a joined host.

The contract:
1. **Nothing half-written.** Either everything is proved and written, or nothing is — convert's
   result, held in memory with join's, neither. After exit 2, `git status` is as before the run.
2. **Exit 0 is a proof:** the joined solution builds, its host starts under the probe, and what
   it composes — registrations, hosted services, endpoints, DbContexts, authentication schemes —
   is what the services composed after convert — but for the differences you
   [decided](#decisions), which the report lists every time.
3. **Every problem and every marker has a place and a fact:** a file, a line, what is so there,
   and one sentence of what to do ("Do", "Make …"). join writes no fix it has not proved; the
   edit is yours.

```
dotnet modules join [solution] --host <project> [--verify-command <cmd>] [--setting <key>=<value>]... [--accept [<kind>] [--subject <glob>] --why <text>] [--keep-contexts] [--dry-run] [--details] [--report <file>] [inventory options]
```

| Option | |
|---|---|
| `--host <project>` | The host: a project file, or a directory to make one in — relative to the current directory, as every path of the command line. A host that is not there is made: a web project of the modules' highest framework, its program, and its launch profile. It is added to the solution, and of a solution filter (`.slnf`) to both. |
| `--keep-contexts` | Each module keeps its own `DbContext`: convert does not take them apart (no MOD0016) and join does not merge them. Without it, convert takes them apart and join merges the contexts of one database it can prove are one ([DbContexts](#dbcontexts)). |
| `--dry-run` | Everything but the writing; the same output and exit code, on a solution that is not converted yet too: convert's result is held in memory with join's. |
| `--details` | The whole report in the console: every file and every step. Without it, the console gets what is left to you, what to know and what was verified; the whole is in `join-report.txt` in the tool's work folder, whose path is the last line. |
| `--report <file>` | The report as JSON: modules, files changed and deleted, markers, problems, differences, `steps` (what join did), `notes` (what to know), the verification, convert's report, `phases` (where the time went). |
| `--verify-command <cmd>` | Your command (`dotnet test …`), run in a copy with join's result before it is written; not exit 0, nothing is written. See [What was verified](#what-was-verified). |
| `--setting <key>=<value>` | Repeatable. The one value of a key in one process: the host's settings get it, in each file of the name where a module or the host had the key (or `appsettings.json`, where none had it), and the modules' values of it are no conflict. `Identity__Url` is `Identity:Url`; a key the settings hold as `true`, `false` or a number stays one. `Items:0` is an item of a list, the others stay; a list or a section is given whole as JSON, `--setting 'Items=[1,2]'`. See [What join does](#what-join-does), step 4. |
| `--accept [join-<kind>]` | On a solution joined before: what join marks — of this kind, or all of it — is so on purpose. It goes into `.fusionmodules/join-decisions.json` instead of the code. See [Decisions](#decisions). |
| `--subject <glob>` | With `--accept`: only the markers about what matches, as the report names it (`--subject "*IBasketService*"`; `*` any run of characters, `?` one, whatever the case). |
| `--why <text>` | With `--accept`, required: the reason, kept with each decision. |

The other options are the inventory's (`--no-docker`, `--work-dir`, `--timeout`, `--env`, …): join
takes its inventories itself.

## Exit codes

| Code | Meaning | Written |
|---|---|---|
| 0 | Joined. The host builds, starts, and composes what its modules' services composed after convert, but for what is [decided](#decisions). | Everything |
| 1 | Joined and written, with MODULE-JOIN markers. Either the host composes something otherwise (join's markers, kinds `join-…`), or convert left markers (then join did nothing; convert's report is printed). | Everything (with convert's markers: convert's result only) |
| 2 | Nothing written. `--verify-command` failed; the solution does not build; convert did not convert; a key has two values; a program cannot move; the joined solution does not build; the host does not start. | Nothing: convert's result is held in memory with join's and written only with it; `git status` is as before the run. The report says how many files of convert's were not written: the next run converts again |
| 4 | The command line or its input is wrong. | Nothing |

Codes 3 (an error of the tool's own) and 130 (Ctrl+C) are [every command's](../compatibility.md#exit-codes); nothing is written with either.

The files are written at the end, all or none. When one cannot be written, or was changed while join
worked, those written already are put back, and the problem `write/write` names the file.

## What was verified

The report ends with what the run checked and what it did not, every time, and the guarantee it
gives — in the console, in two lines there and whole with `--details`, and as `verification` in the
`--report` JSON:

```
What was verified:
  ✓ builds
  ✓ host starts
  ✓ endpoints
  ✓ DI registrations
  ✓ middleware order
  ✓ hosted services
  ✓ health checks
  ✓ authentication schemes
  ✓ DbContexts
  ✓ publishing
  ✓ your command: dotnet test tests/Functional: exit 0
  ? middleware behaviour — not verified: the order is compared, not what each middleware does with a request
  ? authentication behaviour — not verified: the schemes are compared, not which user a request is
  ? data and migrations — not verified: no database is opened: data is not moved, migrations are not run
  ? message brokers — not verified: no message is sent or received
  ? configuration per environment — not verified: the host is probed in one environment, with its settings as they are
  ? deployment files — not verified: compose, Dockerfiles, Kubernetes manifests and gateways are named, not run
Structural verification passed; your command passed.
```

✓ verified, ≠ differs (join: marked in the code, exit 1), ≈ differs as [decided](#decisions), ✗ failed, · not reached (an earlier
check failed), ? not verified by any run. The guarantee (`guarantee` in the JSON) is `structural`
(built, started, composes the same), `structural-with-differences` (join: but for what the markers
name, exit 1, or for what is decided) or `none`.

**`--verify-command <cmd>`** runs your own command — the functional tests, a smoke script — in a
copy of the solution with the result, before anything is written: `cmd /c` on Windows, `/bin/sh -c`
elsewhere, from the solution's directory, for at most 60 minutes. Not exit 0, nothing is written
(exit 2), and its last lines are in the report. The copy has the sources without `bin`, `obj` and
`.git`: the command builds what it runs.

**The copy** is of the solution's folder. Where the solution is below its repository's root
(`src/Shop.slnx`), it stands as deep in the copy, and the folders above it give their own files
(`Directory.Build.props`, `Directory.Packages.props`, `nuget.config`, `global.json`, a key file — each
up to 1 MB) and what their `.props` and `.targets` import by a path they spell out. Sources and
projects elsewhere in the repository are not in the copy.

```
dotnet modules join MySolution.slnx --host src/Host --verify-command "dotnet test tests/Functional"
```

## DbContexts

Without `--keep-contexts`, convert takes each service's `DbContext` apart first (MOD0016: the
configuration of each entity a class of its own, each `DbSet` an extension member of `DbContext`),
and join then looks at the contexts of the services it takes. The contexts of **one database** — one
provider, and one server, port and database name in the connection string the probe saw, or one
SQLite file by its full path (a relative path is each service's own file) — become **one context of
the host**, the form of [samples/03-modular-data](../../samples/03-modular-data/): the host's
`ApplicationDbContext` composes its model from the modules it names, and `DbContext` resolves to it.

A context is merged only when join can prove it is one. It must be:
- a class deriving from `DbContext` itself, with a constructor that passes its options on and an
  `OnModelCreating` that holds only what MOD0016 leaves (`ApplyConfiguration(…)`) — no member of its
  own: no override of `SaveChanges`, no interface, no constructor with services, no `OnConfiguring`,
  no `DbSet` MOD0016 left in place;
- registered once, in its module, as `builder.Services.AddDbContext<X>(options => …)`: scoped, not
  pooled, no `MigrationsAssembly` or history table set apart, the options one expression that uses
  nothing of the module's code (`builder.Configuration…` may be used) — and the same options in every
  context of the group;
- named only where join can retype it to `DbContext` (a constructor or method parameter, a field, a
  property, a local, `GetRequiredService<X>()`) and in its own migrations;
- declared in the module's own project — a context in a library the module references (an
  `Infrastructure` project) stays, though convert takes it apart — and that project references the
  provider's package itself, with its model read by the probe, and with no table or entity type that
  another context of the group maps too.

One group is merged: of the groups, the largest first, and by its database's name when they are as
large, the first whose contexts can be merged; the host has one `DbContext`, so the other groups stay,
and none is merged when a module join takes registers `DbContext` itself. A context alone on its database stays, and a
context whose database the connection string does not say stays. Every context that stays has a line
— `<service>'s <Context> stays as it is — a context of its service, as with --keep-contexts: <why>` —
naming the member and its file, or the other fact. Nothing is merged with a loss of behaviour that
join does not say.

What join writes for the group:
- `<host>/ApplicationDbContext.cs` (another name if the solution has that one): the context, with
  `ApplyModuleConfigurations(this)`; and in the host's program, before `builder.Build()`,
  `AddDbContext<ApplicationDbContext>(options => <the group's options>.UseModules("A", "B"))` — the
  assemblies of the modules of the group only — and `AddTransient<DbContext>(…)`. The host's project
  references the provider's package and `FusionModules.EntityFrameworkCore`, as the modules reference
  FusionModules (a package, a project or an assembly beside it; where it cannot, nothing is merged);
- in the modules: the `AddDbContext<X>` statement is deleted, `X` becomes `DbContext` where it is a
  type of a consumer, and the class `X` is deleted when nothing but it names it. A class whose
  migrations name it stays, and a line says so.

**Migrations.** join makes none and moves none. The host's context has no migrations, and a line
says which contexts had how many, where; what to do — add a baseline migration to the host's
context from a design-time factory that calls `UseModules` for the same modules, and mark it
applied in each existing database's `__EFMigrationsHistory` instead of running it
([data.md](../../skill/skills/fusion-modules/references/data.md), scenario C). Where a module calls
`Migrate` on a merged context, a line names the call: over the host's context it applies nothing
until the baseline is there. join does not write the design-time factory: it needs the
`Microsoft.EntityFrameworkCore.Design` package, which is the owner's to add.

**The proof** is the one of every join: the copy builds, the host starts, and the host's context has
the entity types of the contexts it stands for — each model line by line, the union of theirs. That
the services' registrations of `X` and `DbContextOptions<X>` are gone, and the host's own are there,
is declared by join as its edit, and the baseline (`modules-before-join.json`) is written with it,
so a later run compares with the same. A model that differs, or any other difference, is a marker or
a problem as for any join; nothing is written until it holds.

## What join does

1. **Builds what it joins, in place:** the services (the projects that reference FusionModules),
   the host, every project that references them (tests, an AppHost), and what those reference.
   - Any other project is not built, and a line says so: `<project>: not built — it references none
     of the services, and join does not touch it` (a MAUI client, say).
   - A project that references the services and does not build as it is (a test of an old
     framework, an AppHost of the deprecated Aspire workload) is left as it is — not built, not
     edited —, and a line says so with its first error. What references it is left with it, a
     line each.
   - A service or the host that does not build is a problem at its place; exit 2. So is a
     project a service or the host references (a shared library): the services build it, so it
     cannot be left out. An error in a file outside the solution (an SDK's targets) or in none
     (`CSC`) is placed at its project.
   - join builds again only after leaving one more project out, so it builds at most as many
     times as the solution has projects. A project it left out that fails again (something
     references it by what join does not read, such as a `Directory.Build.props`) is the problem
     `build/built-again` at that project; reaching the bound is `build/build-limit` at the
     solution, naming what still fails. Exit 2 either way.
2. **Runs convert, in its own process,** with the host left out of the services. If convert
   exits other than 0, its report is printed and its exit code is join's. Code 0: convert
   has written its result, or had nothing to write.
3. **Joins the host.** It is made, or the given one is used. A directory that holds only the host's
   settings written ahead of it (`appsettings*.json`, `Properties/launchSettings.json`) is one to
   make it in, and they are its. A given host that is not in the solution is added to it, with a line. It references each module with the
   alias `modules` (the host names none of their types; one referenced on a condition gets a second reference without it, by the same names). Its launch profile names them in
   `ASPNETCORE_HOSTINGSTARTUPASSEMBLIES`.
4. **Configuration keys.** The leaves of each service's `appsettings*.json` are compared with the
   host's file of the same name and with each other, and so are the launch profiles' variables.
   - One key with two values is one problem, at its first place, naming every place and its value,
     and the values to choose from; exit 2. Its Do goes by the lines of the solution's code that read
     the key (by its name or its section's, constants resolved; tests' code aside): read by a
     module's own code, each module reads the value it needs at those reads; read by libraries of
     some modules each, each library reads its modules' value where it reads it; read only by code
     the modules share, or only its section is, one value — that code reads one in a process,
     whichever module runs it; read by no line, both: each module reads its own where its code
     reads it, or, where a package reads it, one value. One value is given on the command line,
     `--setting <key>=<value>`, not edited at each place.
   - A list is compared whole: two of different lengths, or whose items have different keys, are one
     problem at the list. So is a key that is a value in one place and a section or a
     list in another. `--setting` settles both, with the value as JSON.
   - A module's `Kestrel` section is not taken — endpoints and protocols are the host's —, and a
     line says so (a gRPC service's `Http2` would make the host HTTP/2 only).
   - A module that served gRPC without TLS (`Protocols: Http2`) while the host has no endpoint with
     `Http2` (or an https one with `Http1AndHttp2`): its gRPC would not be reachable in the host.
     - A host join makes gets the endpoints from join: `Kestrel:Endpoints` in its `appsettings.json`,
       `http` at its launch profile's address and an `Http2` endpoint, `grpc` (`grpc-<service>` for
       several), for each gRPC module at the http address of that module's own launch profile — a
       client that reached the service there reaches the host. A line names them and the clients'
       addresses in the settings.
     - A given host is a problem at the `Protocols` line, naming the clients' addresses; its Do is
       the endpoint to add to the host's `appsettings.json`.
     - A given host whose launch profile has an https address serves HTTP/2 there, by TLS: the
       modules' gRPC is reachable at it. A client that calls a gRPC module by `http://<service>` —
       in the settings or in the code (`AddGrpcClient`, `GrpcChannel`) — is a problem at its line:
       call it by https. With none, a line.
     - Where an Aspire AppHost runs the host: Aspire makes an endpoint of the host's resource of each
       `Kestrel:Endpoints` entry in its `appsettings.json` — `http` for a scheme's only entry, the
       entry's name where two are http —, with transport `http2` where the entry's `Protocols` is
       `Http2`, and gives it its port by `Kestrel__Endpoints__<name>__Url`. So the `grpc` entry is the
       host resource's second endpoint, and join's edit of the AppHost points the gRPC module's
       `services__<service>__http__0` at it (`GetEndpoint("grpc")`, or the owner's entry's name), the
       others at `http`. This is by Aspire's source (`ProjectResourceBuilderExtensions`); join does not
       run the AppHost.
   - The service types a package registers in each module (convert's lines "rule 11":
     MassTransit's agents, outbox and inbox registrations) are not collisions: the host's startup
     check leaves them alone. Only a host built without FusionModules' build targets, whose check
     counts every registration, gets them under `FusionModules:AllowedServiceCollisions`.
   - A different `Logging:*` value is a line of the output: the host's level applies.
   - Otherwise the keys go into the host's file of the same name, and the variables into its
     launch profile. Nothing is renamed, and no value is chosen by a majority.
5. **Programs.** What convert left in each service's `Program.cs` goes into the host's program:
   - a program whose builder a method of the solution's makes (`var builder = MinigmzHost.CreateBuilder(args);`)
     has that method's body in place of the call, on the call's line, its parameters the call's
     arguments or their defaults, its usings added: the console encoding, the configuration sources,
     `UseDefaultServiceProvider` and the service defaults it set come along. A method that is not one
     straight block ending in `return builder;` is a problem at the call, whose Do lists its statements
     to write in the host's program;
   - a service's own method that is given the application itself, `UseApiServices(this
     WebApplication app)` or one of a `WebApplicationBuilder`, compiles neither in the host, which
     names none of a module's code, nor in a module's methods. Its statements take the place of the
     call, and each then goes where it belongs; the method is removed when nothing else calls it. It
     stays as it is when its statements would mean something else in the program: a `using var`, a
     `return` before the end, a name the program has too, a private member of its class, a parameter
     given another value. Then the build's error says what to write;
   - two modules' `AddMarten` calls with options of their own are a problem at each call: one
     process has one `IDocumentStore`, and every module would get the last call's store. Its Do: a
     store of each module's own (`AddMartenStore<I<Module>Store>`), or one `AddMarten` in the host with
     every module's options. Other packages with one store a process are not checked by a general
     rule: a package is added to this check one at a time, once a finding on a real solution shows
     its modules sharing one store;
   - what a program registers that, once its statements are its module's, two modules register
     (progcoder's `AddInfrastructureServices` in each `Program.cs`: an `ISaveChangesInterceptor` of
     each) is a problem of this step at the line that registers it, reported in the same run as the
     configuration keys' problems, unless the services' `FusionModules:AllowedServiceCollisions` lists it;
   - registrations before `Build()`, the pipeline before `app.UseModuleRouting()`, what follows
     `Run` after it;
   - the pipeline in the order one process needs: exception handling, HSTS and forwarded headers
     first; then the services' middleware on the side of routing and authentication it stood on in
     its program — what stood before `UseRouting`/`UseAuthentication` before `UseModuleRouting()`,
     what stood after them (middleware that reads the user or the chosen endpoint, `Map…`) after it;
     a service that calls neither has its middleware after them, where `WebApplication` puts them;
     then `UseEndpoints`; last what ends the pipeline (Ocelot, a SPA, a terminal `Run`);
   - what one service alone put between `UseRouting` and `UseAuthentication` (such as
     `UseIdentityServer`) goes into its module's `ConfigureRouting`, which the host's
     `UseModuleRouting()` calls between them while the module is in the process — a host started
     with other modules does not run it, nor need its services. Where the service has no module
     class to write it in, or the middleware uses a local of its program, it goes to the host as below;
   - what several services put between `UseRouting` and `UseAuthentication` (progcoder's
     `UseSerilogReqLogging`, `UseHealthChecks`) stays between them, once: the host writes
     `UseModuleRouting(authentication: false, authorization: false, antiforgery: false)`, that
     middleware, then the `UseAuthentication()`, `UseAuthorization()` and `UseAntiforgery()` those
     services called — antiforgery never before authentication. It takes the place of the
     `UseModuleRouting()` of a host join made; a host's own `UseModuleRouting()` stays, and what
     stood between is a line;
   - one middleware that services put on different sides of routing and authentication is a
     problem at both places: one host's pipeline has one place for it. Exception handling, HSTS
     and forwarded headers have no side — they go first; nor has what adds no middleware —
     endpoints (`MapDefaultEndpoints`, `MapOpenApi`, `MapCarter`; not `Map` and `MapWhen`, which
     branch the pipeline), a log line —: it stays where it stood, and what stood between routing
     and authentication goes after them. A program that registers no authentication and calls no
     `UseAuthentication` (progcoder's gRPC services, with or without their own `UseModuleRouting()`)
     has its middleware after routing only: either side of authentication is the same to it, and it takes the side another program
     gave the same middleware;
   - a registration that names the service's own code — its extension method, its types — goes
     into its module's `ConfigureServices(IHostApplicationBuilder)` (made where the module has
     none), and a line says so; one that uses a local of the program goes to the host, and a
     build error there says to move it;
   - `MapRazorComponents<App>()`, with what is chained to it, goes into its module's `Configure` where
     it is the only Blazor app of the join and `App` is a component of the service's own: the host's
     program cannot name it. A host that maps a Blazor app of its own keeps that one, and the
     service's is a problem: one host is one Blazor app;
   - the host's `Run`/`RunAsync` stays as it is;
   - each statement once:
     - what is the same in text goes once;
     - what the host's `UseModuleRouting()` does goes (`UseRouting`, `UseAuthentication`,
       `UseAuthorization`, `UseAntiforgery`);
     - what a pipeline makes once (Swagger, OpenAPI, HSTS …) goes once, also out of a
       `Development` block;
     - middleware that the host's program and a module's `Configure` (or two modules'
       `Configure`) both add is a line, "runs twice in the host — …: keep one"; join does not take
       either out. Not a line: what is many by design — `Map…`, `MapWhen`, `UseWhen`,
       `UseMiddleware`, a module's own `UseEndpoints` —, also when a method's body adds it, and
       middleware under a condition the call turns off (one operand of `&&` too);
   - **a package's extension method is idempotent:** two `AddCarter()` are one, two different
     `AddMassTransit(…)` both move, and neither is a conflict;
   - the solution's own method called twice with other arguments is a problem at both places
     (with the same text but a local each program declares its own way, it says so);
   - an `AuthorizeFilter` added to MVC's options is a problem at its line: in one host it applies
     to every module's controllers;
   - a statement that finds files by the content root is a problem at its line: in one host the
     content root is the host's folder;
   - a local the host has too takes the service's name as a suffix (`configurationBasket`);
   - only the usings the moved statements need are added;
   - the service's `Program.cs` is deleted; types it declared stay in the service, in
     `ProgramTypes.cs`;
   - the host gets `ValidateModules()` (where FusionModules' analyzers reach it) and
     `UseModuleRouting()`;
   - a statement appended to a module's `ConfigureServices` that would change the module's default
     authentication scheme (it would follow what came after it in its program) is the problem
     `module-order` at both places; exit 2;
   - a module whose default authentication scheme was not the host's gets the marker
     `join-default-scheme`: the host's scheme and its place, the service's, and the module's
     places that name no scheme — endpoints, code that reads the request's user or a token of the
     default scheme. "Make … authenticate with <the service's scheme>". It names the places join
     reads; see [Known limits](#known-limits) for those it does not.
6. **Libraries.** Each service whose program moved becomes a library:
   - `OutputType` goes;
   - `Sdk.Web` becomes `Microsoft.NET.Sdk`, or `Sdk.Razor` with views, pages, components or a
     `wwwroot`, with ASP.NET Core and the Web SDK's usings;
   - `AssemblyName` is stated;
   - its build no longer generates an OpenAPI document;
   - a Worker SDK project becomes `Microsoft.NET.Sdk`, with the Worker SDK's usings;
   - a host without a component of its own gets `RequiresAspNetWebAssets` where a module has `.razor`
     files: without it the SDK gives the host no `_framework/blazor.web.js`, and pages are shown but
     answer no click. The modules' pages link the host's bundle of component styles
     (`Host.styles.css`) in place of the service's;
   - its `wwwroot` is served where it was: its own `StaticWebAssetBasePath` stays; else at the root,
     unless the host or a module serves a file of that name there, then under the service's path.

   Then what a library needs that no rule reports:
   - `InternalsVisibleTo` for its tests, and for their mocks;
   - `Protobuf Access="Internal"`;
   - FluentValidation told to scan internal validators;
   - what reflection finds among public types stays public — Carter modules, MassTransit
     consumers and state machines, MultiBus interfaces, view components, Marten documents, types
     tests show — with
     what those show in their public members, listed in the module's `.editorconfig` with each
     reason.

   Then FusionModules' own fixes (MOD0001, 0002, 0003, 0006, 0009, 0010, 0011, 0012) run over
   the result until none applies; MOD0011's once a module, not once a controller.
7. **Around it.**
   - **Tests.** `WebApplicationFactory<Program>` becomes `ModularWebApplicationFactory<host::Program>`
     with the module's name. The test project references the host and FusionModules.Testing (its
     `PackageVersion` beside FusionModules' under central package management). The fixture gives
     the host what the AppHost gives the host's resource by `WithEnvironment` — the host's own code
     reads it, and the test starts the host now: a string as it is, an endpoint as
     `http://localhost`; a parameter or a secret has no value a test knows, and is a line.
   - **AppHost.** The services' resources become one resource of the host, with what they had. The
     host's resource is named as Aspire takes it (`SimpleStore.Host` → `simplestore-host`).
   - **Not joined.** A service that references FusionModules and has no module — convert makes an
     empty one for a program with nothing to move, so this is one convert did not take (a framework
     before net8.0) — is not joined: a marker `join-not-joined` at its program, which says what to
     write: a `Module.cs` with `[assembly: HostingStartup(typeof(<namespace>.Module))]`, an empty
     `Module : ModuleBase` and its usings — convert moves the rest. To keep a service out of join,
     take its FusionModules reference out.
   - **Not deployed.** A service with a module and a FusionModules reference that the AppHost or
     the compose files do not run is the problem `deployment/not-deployed` at its program: join
     takes the services the deployment runs, and this one is neither joined nor left out on
     purpose.
   - **Addresses in the host.** A module may still ask for another at the address it had as a service. In
     a host join makes, `http://localhost:<port>` of a joined service's launch profile, in the
     settings the host got, becomes the host's launch address. Where the solution calls
     `AddServiceDiscovery` and its code or settings ask for a joined service by name
     (`https+http://catalog-api`), the host's `appsettings.Development.json` gets
     `services:<name>:http` with that address, in a host that was there too. Aspire's own variables
     come before these. An address of the host's own settings that join leaves is under "Before
     the first run" at the top of the output.
   - **Only named.** Compose services, Dockerfiles, Kubernetes manifests, and gateways' and
     settings' addresses that point at a joined service — by its name, its project, or the ports of
     its launch profiles (`localhost:7070`, `"Port": 7070`) — are lines of the output:
     `file:line — points at <service>, which is a module of <host> now`. join does not edit them.
     C# outside the modules' own code (a frontend's `https://localhost:7070/api/…`, a
     `MapForwarder` to `https+http://catalog-api`) gets one line per file, at its first address,
     with how many more the file has. Commented-out lines and a module's own Dockerfile are not
     named.
8. **Proof.** A copy of the solution with all of the above is built, its host is probed, and what
   the host composes is compared with what the services composed after convert.
   - **Does not build:** the errors at their places. A statement moved from a program that the
     host cannot compile says to move it into the module's `ConfigureServices` or `Configure`, at
     that method's line.
   - **Does not start:** the problem is at the place of the cause:
     - each module's registration, when FusionModules refuses two of one service;
     - the line that adds a configuration file the host's folder lacks;
     - each call of the solution's method that makes what one process allows once (a message
       bus);
     - the first frame of the solution's code.
   - **Composes otherwise:** a MODULE-JOIN marker at the cause (exit 1). Not a difference, each a
     line: the controllers MOD0011's fix registers as services; a context both compose whose
     options only differ (the environment the service was probed in); an endpoint authenticated by
     the service's default scheme before and by the module's own scheme by name after.

   A module whose service did not start under the probe after convert is not compared: a marker
   `join-not-compared` at its module class (exit 1).

   A place is a place in the user's tree: a line of the host's program that a statement moved to
   is the service's line it came from; a line of a file join rewrote, its line on disk.
9. **Writes** everything, once, at the end: only for exits 0 and 1. Any exception is exit 2, with
   nothing written. A file it writes that git ignores is a line with the rule that ignores it
   (`git add -f` it: the host's launch profile is the file that names its modules).

## Problems

Each problem is one line: what, where, why, and one thing to do.

```
Services/Ordering/Ordering.API/Program.cs(8,1): join verify: … (moved from Services/Ordering/Ordering.API/Program.cs:8: the host does not compile it — it names the module's own code, which the host does not see) Do: Move the statement at Services/Ordering/Ordering.API/Program.cs:8 into Module.ConfigureServices in Services/Ordering/Ordering.API/Module.cs:12, …; then run join again.
Alpha/appsettings.json(3,1): join settings: Site:Title is 'Alpha' here (Alpha); 'Beta' in Beta/appsettings.json:2 (Beta). One process has one value of a key Do: Make each module read the value of Site:Title it needs where its code reads it, or, where a package reads it — one value in one process —, write one value at each place named here: no line of the solution's code names Site:Title or a section above it; then run join again.
```

The stages are `build`, `convert`, `program`, `settings`, `tests`, `apphost`, `deployment`,
`fix`, `verify`, `start`, `input`, and `internal` (an exception of join's own). The JSON report
has the same fields: `stage`, `file`, `line`, `column`, `code`, `message`, `do`. The codes:

| Stage | Codes |
|---|---|
| `build` | the compiler's or MSBuild's (`CS0246`, `AV0015`, …) at their places; `build` at a project; `built-again`, a project join left out that failed again; `build-limit`, at the solution, when it built as many times as the solution has projects |
| `convert` | `convert` (convert's exit code is join's; its report is printed) |
| `program` | `program` (a statement or a program join cannot move: a builder method that is not one straight block, a `Main`, a local the moved statement needs, …); `own-call`; `pipeline-side`; `pipeline-chain` (a call the host makes once — `UseRouting`, `UseSwagger` — with calls chained after it that are not `Use…` on the application; a chain of `Use…` calls only is split, one statement a call, and under an `if` or an `else` without braces into a block, so every call stays under its condition; a `Use…` of the solution's own whose declaration returns something other than its receiver or an application builder keeps its chain whole); `module-order`; `global-filter` (an `AuthorizeFilter` in MVC's options); `content-root`; `package-store` (two modules' `AddMarten`); `service-collision` (what two modules' programs register) |
| `settings` | `key-conflict`; `grpc-endpoint`; `grpc-client` |
| `tests` | `test-fixture` |
| `apphost` | `apphost` (a resource join cannot rewrite: a helper of the AppHost's own, …) |
| `deployment` | `not-deployed` |
| `fix` | `restore` (the joined solution does not restore) |
| `verify` | the compiler's, at the moved statement's line in its program; `host` |
| `start` | `start` (the first frame of the solution's code); `service-collision`; `once-per-process`; `auth-scheme`; `missing-file`; `grpc-client-name`; `no-modules` |
| `input` | `input`; `not-built` (the host or a service's project that a build of the solution in its configuration leaves out) |
| `internal` | `exception`: run again with `--report`; if it repeats, it is a defect of FusionModules |

The paths join and convert print — problems, lines, the markers they list, `dotnet modules
markers` — are from the current folder, as the paths of the command line; the example above ran
from the solution's folder. In the JSON report and in the marker comments they stay as they are:
from the solution's folder, and from the repository's root.

Problems of `program` and `settings` stop the join, but not before the copy is built and probed:
the host's program is made without the statements they hold back, and what only the build and the
start find — `verify`, `start` — comes in the same run. Nothing is compared then, and nothing is
written. A problem of another stage (`input`, a host program join cannot read) stops it at once.

## Markers

join writes MODULE-JOIN comments of its own kinds:
- what the host composes otherwise than the services did, one kind per part of the comparison:
  `join-endpoint`, `join-registration`, `join-framework-registrations`, `join-hosted-service`,
  `join-health-check`, `join-authentication-scheme`, `join-dbcontext`, `join-error`,
  `join-status`, `join-environment`, `join-model`, and `join-difference` for the rest;
- `join-static-file` — files a service served by `MapStaticAssets` and the host does not: a page
  that links one is shown without its styles or scripts;
- `join-dbcontext` also stands where a module opens the host's database: the host's settings have a
  connection string its service never had, and one process has one value of a key. Give the module a
  key of its own, or take the host's out. The key may be another service's, which join wrote into the
  settings of the host it made: the marker names that service. Any other setting of the host's a
  module reads that way is a note;
- `join-default-scheme` — the module's endpoints and code that name no scheme authenticate with
  the host's default scheme (step 5). Where the host's default is a policy scheme of its own code
  whose selector names the module's scheme (a literal or a scheme constant, in the
  `AddPolicyScheme` call or in a method of the host's it calls), which requests get it is the
  owner's decision: a line, no marker;
- `join-consumer-endpoint` — two modules' MassTransit consumers of one class name, which on one
  bus are one receive endpoint;
- `join-name-registry` — two modules' types of one name, given to a generic method of the
  solution's own that keys a registry by `typeof(T).Name` (an event bus's `AddSubscription<T, THandler>`): one
  process holds one type of a name, and what the other modules registered for theirs is never
  called;
- `join-twice` — a call the host's program makes too, in a method join moved into a module. A read
  of a value (`GetConnectionString`, `IsDevelopment`) registers nothing and is no marker;
- `join-exception-handler` — an `IExceptionHandler` that returns true for every exception, beside
  another answer: `UseExceptionHandler("/Error")`, or a handler registered after it. One process
  asks its handlers first, so another module's failing page would show this handler's answer. It
  goes once the handler returns false for requests that are not its modules';
- `join-entry-assembly` — `Assembly.GetEntryAssembly()` in code a module reaches: in one host it is
  the host's assembly, and a type or a resource of the module's is not found in it. One compared
  with a name (`GetEntryAssembly()?.GetName().Name == "GetDocument.Insider"`) asks which process
  runs, and is no marker;
- `join-not-joined` — a service with no module (step 7);
- `join-not-compared` — a module whose service did not start under the probe after convert.

They are in the same form convert's are:
- the problem, and why it happens in one host;
- one instruction;
- the place;
- `Then delete this comment.`

The place is the line of the module's code that names what differs: a route, a type, a name. A
difference without such a line stands at the host's line that maps it (`MapControllers`,
`MapStaticAssets`), at the module's class, or at the host's program.
A call that is once per host — Carter's `AddCarter()`, which registers every module's endpoints —
in a method join moved into a module, while the host's program calls it too, is taken out of the
method, in a line: a second one would map each endpoint twice. Another call the host's program
makes too is a `join-twice` marker at its line; an endpoint the host composes a second time
because of it is no marker of its own: that marker says it, with the count.
`dotnet modules markers` lists convert's and join's together.

Each command takes out and writes its own markers only. convert leaves join's alone, and join
leaves convert's alone.

## Running it again

The state is read from the code, with nothing in a temporary folder.
- The modules joined before are the projects the host references that are libraries with a
  module and no program.
- **The comparison baseline is a file of the solution:** `<host>/Properties/modules-before-join.json`.
  It is the services' inventory after convert, with secrets masked as the inventory masks them.
  join writes it when it joins modules and reads it on later runs. **Commit it with the host.**
- A run on a joined solution takes join's markers out (in memory), checks again, and writes them
  anew: the same exit code, and "(nothing written)". A marker whose cause is fixed goes.

## Decisions

A marker whose reason stays comes back on every run, deleted or not. Where what it names is so on
purpose — a module's contract registered in the host, a client taken out for a call in process —
say so once:

```
dotnet modules join MySolution.slnx --host src/Host
# read the markers; do the ones that are to be done
dotnet modules join MySolution.slnx --host src/Host --accept join-registration --why "in-process calls"
```

`--accept` writes the markers it would have written — all of them, those of a kind, or those about what
`--subject` matches — into `.fusionmodules/join-decisions.json` beside the solution, and says which it
took. **Commit it**: it is the list of what the
host does otherwise than the services did, and why, and it is reviewed like code.

```jsonc
{
  "$schema": "https://raw.githubusercontent.com/gandjustas/FusionModules/master/schemas/join-decisions.schema.json",
  "decisions": [
    {
      "kind": "join-registration",
      "subject": "+ registration Singleton Contracts.IBasketService -> Basket.LocalBasketService (Basket)",
      "title": "The joined host composes registration …, which no service composed after convert",
      "why": "in-process calls"
    },
    {
      "kind": "join-name-registry",
      "subject": "OrderPaidEvent",
      "why": "the registry keeps every type of a name",
      "code": [ "EventBus/Extensions.cs: o.EventTypes[typeof(T).Name] = types = [];" ]
    }
  ]
}
```

- **What is decided** is no marker and no exit code 1. The report lists it under "Decided" with its
  why, and the verification says ≈, not ✓: the guarantee is `structural-with-differences`. A marker
  no comparison shows — one the source alone shows, a service left out of the host — leaves the
  guarantee as it is, and the verdict names it.
- **A decision holds for what it was made about.** For a difference that is the whole `subject`:
  another type, lifetime or route is another difference, and has its marker. For any other marker
  it is the lines in `code` — where it stood, and for a registry the line that keys it. A line of
  them changed, or one more, and the marker is back, with a note. Moving a line does not matter.
- **A decision no longer found** is a note: take it out.
- `--accept` decides nothing on a run that joins services: no one has read those markers yet. Nor
  does it ever take a problem (exit 2), or `join-not-compared`, `join-error` and `join-status`,
  which say that join could not check something.
- The file can be written by hand; comments are read, but `--accept` writes the file anew without
  them. A key it does not know, a null, a decision without a why or one made twice is an error (exit 4).

## Known limits

What join does not do, and what exit 0 does not prove. Each of these was met on a real solution.

**Authentication**
- **Exit 0 does not promise the same authentication where the host's default scheme is not a
  module's.** `join-default-scheme` names the places join reads: endpoints, and code that reads
  the request's user or a token of the default scheme. It does not name every place that reads the
  user: Blazor's authentication state (`AddCascadingAuthenticationState`,
  `ServerAuthenticationStateProvider`), `<AuthorizeView>`, `HttpContext.User` in the host's own
  code and its pages. Those get the host's default scheme's user, with no line: a page that
  names no scheme may start to read another cookie. Check them yourself.
- **A literal "Do" of `join-default-scheme` in code another application calls too** (a shared
  `HttpClient` extension) changes that application as well; give the scheme as a parameter there.
- **A host's own middleware that relied on `WebApplication`'s implicit routing** — a host with a
  program of its own, made before join — can stand before `UseModuleRouting()` after the join, so
  before routing and authentication, where it stood after them. There is no line for it (met
  with `UseStaticFiles`, `UseAntiforgery`). Likewise a service's middleware that has no side by
  join's rule (`UseStatusCodePages`) can change sides without a `pipeline-side` problem.
- **Two `UseAntiforgery()` in a host with its own call:** the host's own, before routing, where it
  checks nothing, and join's, after authentication. join does not touch the host's own call.
- **The three-part form takes only the authentication the services called.** A module that relied
  on authentication `WebApplication` adds by itself gets it only through those calls (for example
  `UseIdentityServer()`, which calls `UseAuthentication()` itself).
- **A host with its own `UseModuleRouting()`:** what stood between routing and authentication in
  a service goes after its call, so after authentication — a line; join does not rewrite the
  owner's host.

**Edits that are yours**
- **The "Do" of moving a `UseMiddleware<T>` into `Module.Configure`** does not say that a module's
  `Configure` runs after the host's authentication: middleware that stood before it in its service
  (simple-store's `RedisExceptionMiddleware`) runs after it there, and the next run is exit 0. For
  middleware that sets `HttpContext.User` or answers before authentication, behaviour changes.
- Moving `var …` locals and `UseMiddleware<T>` into a module, the `using`s a moved statement
  needs there, and its place inside `Configure` (a line or a marker names the file and the method,
  not the line) are done by hand. A fully specified fix — an `AuthorizeFilter` whose scheme
  convert renamed — too.
- **`Kestrel:Endpoints` of a host that is there already** are not written, though join knows the
  addresses: only a host join makes gets them.
- **An AppHost's health checks** of the module resources it took out (`WithHttpHealthCheck`) are
  not given to the host's resource. The AppHost edit is proved by tests and a build; no AppHost
  was run under Aspire.
- **Duplicates in the host's program are not taken out:** each is a line "runs twice … keep one",
  and the code does not depend on them. `join-twice` markers are not taken out either: the same
  text does not make a call idempotent.

**What is named, not edited**
- Compose files, Dockerfiles, Kubernetes manifests, gateways' and services' addresses: lines
  "points at …", not edits. Environment variables of compose or Kubernetes that a renamed key
  leaves dead are not named.

**What is not done**
- Contexts: only the form [DbContexts](#dbcontexts) describes is merged. A context with an
  `OnConfiguring`, an interface (`IUnitOfWork`), a constructor with services, an overridden
  `SaveChanges`, `IdentityDbContext` as its base, a MassTransit outbox bound to it, Aspire's
  `AddNpgsqlDbContext<X>("name")`, `AddDbContextPool`, or options that read a service provider
  stays as it is, with a line. Contexts of different databases are not merged; neither is a second
  group, because the host has one `DbContext`. Data and migrations are not moved, and the host's
  context has no migrations until you add the baseline. On the six real solutions of the 0.6 round
  nothing was merged: the services of each reached a database of its own (or, as in
  progcoder, a context class two projects share a name with).
- Programs of top-level statements only. A `Main` is a problem at its line.
  A worker's `Host.CreateApplicationBuilder(args)` is read as `WebApplication.CreateBuilder(args)`;
  with settings of its own it is a problem.
- A key's "shared code" is judged by where the file is: join does not tell a read of the key from
  a read of a section above it, and does not see code that runs once a process. A shared method
  that reads a key by a name the module passes is not seen.
- The expression of a local in a "Do" is cut at 180 characters; a local declared inside a block is
  not read, and the Do says "with what every module needs of it".
- A project referenced through `Directory.Build.props` is not seen when join decides what to
  build: it is `build/built-again`.
- Package stores one a process are checked for Marten only (`AddMarten`); others are added one at
  a time, on a finding.

**Places and runs**
- Problems come in portions: a build error of a module hides the host program's; `verify` comes
  one run after an `input` problem; collisions convert only sees once registrations are in
  `Module.cs` come with its second run. After exit 1 or 2, run again until exit 0.
- Places may be off: `(1,1)` for a collision from a program; a marker's title and its "At" line
  differ after markers are inserted above it; places in files the same run deleted.
- A host is compared with the services that started under the probe after convert. While one is
  not compared, only what the host lacks counts, and its marker stays.
- "The solution's own method" is decided from the solution's sources: a method of that name
  declared there, with a receiver and arguments the call fits. Where the text does not show which
  it is, it is taken for the solution's, and a line says so.
- A run on a joined solution also builds and probes the joined host as a service (convert inside
  join): the comparison is the same, the run is longer than it needs to be.

**What it was tried on**
- Seven open solutions, by building them, probing their hosts' start, and their unit tests. No
  joined host was run against real databases or message brokers, and no functional test that
  needs containers was run.
