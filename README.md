# FusionModules

A modular monolith for ASP.NET Core — with no framework.

> This README describes `master`. What is on nuget.org is described by the README of its
> package and by the [changelog](CHANGELOG.md); what `master` has and the last release does not is
> under its **Unreleased**.

A module is an ordinary class library. It is activated by naming its assembly in
`HOSTINGSTARTUPASSEMBLIES`. One image, any deployment topology, chosen by an environment variable
rather than a rebuild. ASP.NET Core has had every mechanism for this for years; this package is
one base class over them, plus the analyzers that stop the architecture from leaking.

```csharp
// OrdersModule/Module.cs — the whole module contract
using FusionModules;

[assembly: HostingStartup(typeof(Module))]

class Module : ModuleBase
{
    protected override void ConfigureServices(IHostApplicationBuilder builder)
        => builder.Services.AddScoped<IOrderService, OrderService>();

    protected override void Configure(IApplicationBuilder app)
        => app.UseEndpoints(e => e.MapGroup("/orders").MapGet("/unpaid", (IOrderService s) => s.Unpaid()));
}
```

```csharp
// the host — note that it knows nothing about any module
// (ValidateModules is generated from its references and checks HOSTINGSTARTUPASSEMBLIES)
var builder = WebApplication.CreateBuilder(args).ValidateModules();
var app = builder.Build();
app.UseRouting();
app.Run();
```

```yaml
# same image, three services
orders:    { environment: { HOSTINGSTARTUPASSEMBLIES: "Orders.Entities;OrdersModule" } }
customers: { environment: { HOSTINGSTARTUPASSEMBLIES: "Customers.Entities;CustomersModule" } }
monolith:  { environment: { HOSTINGSTARTUPASSEMBLIES: "Orders.Entities;Customers.Entities;Monolith" } }
```

## Install

```
dotnet add package FusionModules
```

That is the whole dependency. The analyzers come with it. `net8.0`, `net10.0` and `net11.0`, built
with the .NET SDK 8.0.100 or later; what each package runs on is in
[docs/compatibility.md](docs/compatibility.md).

A host whose one EF Core context is composed from its modules' entity configurations can also take
`FusionModules.EntityFrameworkCore` — `UseModules` on the context's options,
`ApplyModuleConfigurations` in `OnModelCreating`, and one cached model per set of modules
([docs/ef-core.md](docs/ef-core.md)):

```
dotnet add package FusionModules.EntityFrameworkCore
```

A test project can take `FusionModules.Testing` — a `WebApplicationFactory` that starts the host
with the modules a test names, settings that keep a topology test off the database and away from
the modules' workers, and the route table with the module serving each route; for any test
framework ([docs/testing.md](docs/testing.md)):

```
dotnet add package FusionModules.Testing
```

## Why a package at all

Because the approach has sharp edges, and every one of them fails quietly:

- A module that forgets `[assembly: HostingStartup]` loads and does nothing. The application
  starts, the readiness probe passes, and the first sign is a 404. **MOD0003** makes it a build
  error.
- A typo in `HOSTINGSTARTUPASSEMBLIES` makes ASP.NET Core log a critical message and carry on
  starting. `builder.ValidateModules()`, generated from the host's references, fails startup
  instead — every name has to load, and every one of the host's modules has to have run.
- The Razor SDK wires a module's controllers into the host behind `HOSTINGSTARTUPASSEMBLIES`'
  back, so they appear in topologies that excluded the module. The MSBuild assets turn that off;
  **MOD0007** is the backstop.
- The host using one type from one module quietly puts that module in every deployment.
  **MOD0004** catches it while allowing the project reference the model needs.
- A `Hub<TClient>` whose client interface is internal — which is what every other rule here asks
  for — compiles, passes its tests and throws `TypeLoadException` the first time a client
  connects. **MOD0010** asks the question at build time.

And one thing it makes possible rather than prevents: MVC requires a controller or a view component
to be public, which drags its constructor's services and its actions' models public with it, until
most of the module is. `AllowInternalControllers()` and `AllowInternalViewComponents()` lift that
requirement. Razor Pages never had it, and tag helpers cannot be relieved of it —
[MOD0001](docs/rules/MOD0001.md) says which is which and why.

## Rules

| | |
|---|---|
| [MOD0001](docs/rules/MOD0001.md) | A module must not expose public types |
| [MOD0002](docs/rules/MOD0002.md) | The type named by HostingStartup must be a module |
| [MOD0003](docs/rules/MOD0003.md) | A module must be named by an assembly-level HostingStartup attribute |
| [MOD0004](docs/rules/MOD0004.md) | The host must not use types from a module |
| [MOD0005](docs/rules/MOD0005.md) | A library that is not a module must not use types from a module |
| [MOD0006](docs/rules/MOD0006.md) | The host's builder does not load modules |
| [MOD0007](docs/rules/MOD0007.md) | The host must not declare an ApplicationPart for a module |
| [MOD0008](docs/rules/MOD0008.md) | A module must not replace the application pipeline |
| [MOD0009](docs/rules/MOD0009.md) | A module must not register itself as a startup filter |
| [MOD0010](docs/rules/MOD0010.md) | A hub's client interface must be reachable from SignalR's generated proxy |
| [MOD0011](docs/rules/MOD0011.md) | MVC never discovers the module's controllers or pages |
| [MOD0012](docs/rules/MOD0012.md) | The host does not validate its modules |
| [MOD0013](docs/rules/MOD0013.md) | The FusionModules package is not referenced |
| [MOD0014](docs/rules/MOD0014.md) | Two modules register one service with different implementations |
| [MOD0015](docs/rules/MOD0015.md) | This program's own registrations can move into a module |
| [MOD0016](docs/rules/MOD0016.md) | Entity configuration and DbSet properties can move out of the DbContext |
| [MOD0017](docs/rules/MOD0017.md) | Two modules map one table or one entity |

A host and a test project also get `KnownModules`, generated from their references: every module,
by name. It is what an `IDesignTimeDbContextFactory` needs — `dotnet ef` takes
the model from `HOSTINGSTARTUPASSEMBLIES` as it stood in your shell, so a factory names the modules
itself, and a list written by hand is a copy of the project file that nothing keeps honest.
With it comes `ValidateModules()`, an extension on the builder that checks `HOSTINGSTARTUPASSEMBLIES`
against that list at startup.

The package also sets a few MSBuild properties, each of them a fix for something that fails
quietly. What they do, what is generated and how to override either: [docs/msbuild.md](docs/msbuild.md).

## At startup

Some of what goes wrong in a merge only exists once a topology is running: which modules ended up
together, and what libraries registered on their behalf. So when the pipeline is built, the host
checks what its modules did:

- **Two modules registering one service with different implementations fail startup**, naming the
  service, both modules and both implementations: in one container the last registration wins, and
  a module is quietly given its neighbour's. Two modules that are alternatives — two transports, say —
  belong in different topologies, not in one. A contract several modules implement on purpose says so
  with an attribute named `MultipleImplementationsAttribute`; a library's type goes in
  `FusionModules:AllowedServiceCollisions`.
- **Two modules mapping one route** — which the first request would answer with a 500 — and **options
  several modules configure differently** are logged as warnings.
- One `Topology:` line in the log says what the replica loaded: its modules, the endpoints each
  serves and the host's own, and the hosted services that run.

What counts, the settings and the report's fields: [docs/runtime.md](docs/runtime.md).

## Samples

| | |
|---|---|
| [01 — Minimal API](samples/01-minimal-api) | The smallest thing that shows the idea |
| [02 — MVC and Razor Pages](samples/02-mvc-razor) | Views, areas, page models and per-module static assets |
| [03 — Modular data model](samples/03-modular-data) | One EF Core model composed from modules; three topologies from one image |
| [04 — SignalR](samples/04-signalr) | A hub with a typed client, and the one failure a build, a test suite and a route inventory can all miss |
| [05 — Startup work](samples/05-startup) | The lines a service ran between Build() and RunAsync(), once it is a module |
| [06 — Transports](samples/06-transports) | One edge with the network hop present and absent, and one suite proving both |

## Migrating an existing system

Start with what is there. `dotnet modules inventory` reads a solution's Aspire AppHost or
docker-compose files — or, without either, its executable projects — and writes one JSON file:
the services, the projects behind them and their references, and each service's registrations,
hosted services, DbContexts and endpoints, captured the way `dotnet ef` captures a host, without
starting it. See [docs/inventory.md](docs/inventory.md).

```
dotnet tool install --global FusionModules.Tool
dotnet modules inventory MySolution.slnx -o fusion-modules-inventory.json
```

Then turn each service's `Program.cs` into a module in the same project: MOD0015 moves the
service's own registrations and endpoints into `Module.cs` and leaves the host's in place, and
the service runs as before ([MOD0015](docs/rules/MOD0015.md)). `dotnet modules convert` does that
for every service at once, proves it in memory before writing anything, and marks with a
`MODULE-JOIN` comment each edit to make before the services share a host; its exit code says
which of those it is ([docs/convert.md](docs/convert.md)). `dotnet modules inventory -o
after.json --compare fusion-modules-inventory.json` checks that each step changed nothing a host
composes, and `dotnet modules topology fusion-modules-inventory.json <services…>` tells what one
host composing those services would fail on, and what to do about each, before it exists.

### `dotnet modules evaluate` (preview)

A system that is to be split is measured first, and the boundaries are drawn from the measures
rather than guessed. `evaluate` walks the calls from where the application is entered and says how
coupled and how cohesive the code is by project, folder, file and type, and which cut of that tree
keeps the most links inside its modules. It works on any kind of solution: a web or worker host is
entered at what it maps and starts; a console program and a client application (WPF, Windows
Forms, MAUI, Blazor WebAssembly) at their `Main`, and a client at the handlers of its events too;
Azure Functions at their `[Function]` methods; and a solution of libraries at the open members of
the libraries nothing else in it references. The inventory is taken first and decides where an
interface call goes; `--no-inventory` reads the source alone, and a host that cannot be probed
(.NET Framework, an old `netcoreapp`) is read that way and said to be. Where the entries come from
is in the report's Entries section. After a step, `--compare` against the step before says what it
changed. `evaluate` only reads: it changes no file of the solution. (`evaluate` measures the
structure of the code; [`topology`](docs/inventory.md#previewing-a-topology) checks whether hosts
can merge.)

```
dotnet modules evaluate MySolution.slnx -o fusion-modules/steps/00-main --label main
dotnet modules evaluate MySolution.slnx -o fusion-modules/steps/01-orders --label orders --compare fusion-modules/steps/00-main
```

- **0** — the report is written (a project that could not be read, in another language than C#,
  or not probed because of its platform is a line in its notes).
- **4** — nothing written: a wrong command line, an inventory that is not complete, or no project
  that could be read (a solution of tests only: `--include-tests`).

These are previews. The numbers are the numbers for the inventory they were taken with, and what
they do not promise is in the Known limits of [docs/evaluate.md](docs/evaluate.md#known-limits);
read them before you move code.

### `dotnet modules modularize` (preview)

Since 0.8.0.

`evaluate` says how the code is laid out; `modularize` says what modules it could have and how to
get there. It builds them from the features the entries serve — a type one feature reaches is that
feature's, a type several reach is shared — and shows a front of variants, from the code as it is
to small modules, on five axes (types to move, contract work, the share of types in verticals,
modules per entry, modules in cycles), with git's history for reference. Phase 1 is the way to one
host (`convert`, then `join`, with what `topology` predicts they will find); phase 2 is the steps
to the variant you choose, one module at a time, each with what to check after it. It writes
nothing into the solution ([docs/modularize.md](docs/modularize.md)).

```
dotnet modules modularize MySolution.slnx -o fusion-modules/plan
dotnet modules modularize MySolution.slnx -o fusion-modules/plan --variant merge-3
```

- **0** — the report is written, "nothing to propose" and "the hosts will not merge" included.
- **4** — nothing written: a wrong command line, or the input `evaluate` would refuse.

### `dotnet modules check` (preview)

Once the boundaries are drawn, `check` keeps them. `baseline create` writes the dependencies between
the modules of a level (projects by default) to `.fusionmodules/baseline.json`, to commit; `check`
compares the code with it on every pull request and fails on a dependency that makes or grows a
cycle, on a new dependency `.fusionmodules/check.json` forbids, and on a threshold it sets. It lists
every dependency added with the file and line that make it, and writes Markdown for the pull
request, JSON and SARIF. A [GitHub Action](.github/actions/check/action.yml) runs it, annotates the
lines and comments on the pull request; Azure DevOps YAML is in [docs/check.md](docs/check.md).

Where the architect has decided the boundaries, `.fusionmodules/boundaries.json` writes them down:
modules by namespace or project, pairs that must not use each other, what anyone may use. `check`
keeps them at the level `declared`, `evaluate` reports what crosses them, and `modularize` does not
merge across them ([docs/boundaries.md](docs/boundaries.md)).

```
dotnet modules baseline create MySolution.slnx --no-inventory
dotnet modules check MySolution.slnx --no-inventory -o fusion-modules/check
```

- **0** — passed. **1** — failed: a finding of severity error. **4** — nothing compared: a wrong
  command line, configuration or baseline.

### `dotnet modules join` (preview)

Once convert exits 0, `join` puts the converted services into one host, each as a module: it makes
the host (or takes the one you name), moves what the services' programs did into its program and
the modules, takes their settings into its `appsettings*.json`, turns the services into
libraries, and updates their tests and the AppHost. Then it proves the result in a copy — the
solution builds, the host starts, and it composes what the services composed after convert —
and only then writes it, all at once.

```
dotnet modules join MySolution.slnx --host src/MySolution.Host --verify-command "dotnet test tests/Functional"
```

The report ends with what was verified (✓) and what was not (?): build, start, endpoints, DI
registrations, middleware order, hosted services, health checks, authentication schemes and
DbContexts are compared; middleware behaviour, authentication behaviour, data, brokers and
deployment files are not. `--verify-command` runs your tests on the result before it is written
([docs/join.md](docs/join.md#what-was-verified)).

- **0** — joined; the host builds, starts and composes what its modules' services did.
- **1** — joined and written, with `MODULE-JOIN(join-…)` markers where the host composes something
  otherwise; or convert left markers and join did nothing. Do what each says, run join again.
- **2** — nothing written, convert's result neither (your command failed too): each problem is a line with its file, line,
  fact and one `Do:`. Do it, run join again.
- **4** — the command line is wrong.

Without `--keep-contexts`, convert takes the services' `DbContext`s apart and join merges those of
one database it can prove are one into one context of the host (a line for each that stays, and
why); `--keep-contexts` leaves every context with its module. Migrations are not made or moved: the
report says what to add ([docs/join.md](docs/join.md#dbcontexts)).

join is a preview. Exit 0 is a proof of what it compares, not of everything: a host whose default
authentication scheme differs from a module's, compose and Kubernetes files, real databases and
brokers are outside it. Read [docs/join.md](docs/join.md), and its
[Known limits](docs/join.md#known-limits) before trusting a joined host.

[`skill/`](skill) holds instructions for an AI agent doing the migration: assess, host, modules,
data, transports, deployment, and a verification loop that runs after every phase rather than at
the end. The same files are a Claude Code plugin and an [Agent Skills](https://agentskills.io)
directory that Codex, OpenCode, Copilot, Cursor, Gemini CLI and ZCode load as they are; a
flattened [`SKILL.md`](skill/dist/SKILL.md) and a short always-on rules file cover everything
else.

In Claude Code:

```
/plugin marketplace add gandjustas/FusionModules
/plugin install fusion-modules@fusion-modules
```

Any other agent, and the other ways in: [skill/README.md](skill/README.md#using-it).

It is also worth reading as prose if you are doing it by hand — particularly
[troubleshooting](skill/skills/fusion-modules/references/troubleshooting.md), which lists the
failure modes of this approach by symptom, because every one of them is silent.

## What is deliberately not here

Project templates and a messaging abstraction. Each of them would be a handful of lines wrapped in
something you have to depend on, version and learn — and the claim this project is making is that
the approach does not need a framework. They live in the samples as code to copy, with the
reasoning next to them.

EF Core was on this list. It came off because the hand-written version — a fingerprint of the
modules on the context, a model cache key factory that includes it, the same again in the design-time
factory — was copied into every application with a shared context, and the cache key fails silently
when it is missed. `FusionModules.EntityFrameworkCore` is that code, in a package of its own so
that `FusionModules` does not depend on EF Core: [the data model recipe](samples/03-modular-data#the-recipe).

A testing package was on this list too. The factory began as ten lines and a setting; then every
test project grew the same additions — connection strings that parse and are never opened, the
modules' workers taken out while the one service that builds the pipeline stays, a route inventory
that spells attribute routes and minimal APIs alike — and copies drift: the skill's own template for
them did not compile. `FusionModules.Testing` is those, with no test framework in it:
[the testing recipe](docs/testing.md).

Modules also load by name at runtime, so `PublishTrimmed` and `PublishAot` are off the table for
the host. That is the cost of the approach and it is worth knowing before you adopt it.

## Upgrading from 0.3

- MOD0001 reports a public `PageModel` in a module, as it does a controller: a public one takes the
  services it is built with and the models it binds public with it. Razor Pages finds an internal
  one as it is. `dotnet format analyzers --diagnostics MOD0001` makes them internal and leaves their
  constructors and handler methods public, as they have to stay.
- MOD0001 reports a public SignalR hub the same way, and the same command makes it internal. The
  client interface of a `Hub<TClient>` stays exempt and public: SignalR's generated proxy needs it
  ([MOD0010](docs/rules/MOD0010.md)).

## Upgrading from 0.1

0.2 numbers the rules by severity — errors first, then warnings — and that moves most of them.
**Every `#pragma warning disable`, `<NoWarn>` and `.editorconfig` severity that names a rule has to
be renumbered**, or it silently applies to a different rule:

| 0.1 | 0.2 | Rule |
|---|---|---|
| MOD0001 | MOD0001 | A module must not expose public types — controllers included now |
| MOD0002 | MOD0002 | The type named by HostingStartup must be a module — now with a code fix |
| MOD0005 | MOD0003 | A module must be named by an assembly-level HostingStartup attribute |
| MOD0003 | MOD0004 | The host must not use types from a module |
| — | MOD0005 | A library that is not a module must not use types from a module |
| — | MOD0006 | The host's builder does not load modules (`CreateSlimBuilder`, `CreateEmptyBuilder`) |
| MOD0004 | MOD0007 | The host must not declare an ApplicationPart for a module |
| MOD0006 | MOD0008 | A module must not replace the application pipeline |
| MOD0007 | MOD0009 | A module must not register itself as a startup filter — was "Redundant IStartupFilter registration"; now an error, only for the module itself, with a code fix |
| MOD0009 | MOD0010 | A hub's client interface must be reachable from SignalR's generated proxy |
| — | MOD0011 | MVC never discovers the module's controllers or pages — with a code fix |
| — | MOD0012 | The host does not validate its modules |
| MOD0020 | MOD0013 | The FusionModules package is not referenced |
| MOD0008 | — | A hosted service in a module: removed. Delete its suppressions — under 0.2, MOD0008 is an error |

Besides the numbers:

- A module overrides `ConfigureServices(IHostApplicationBuilder)`. The
  `ConfigureServices(WebHostBuilderContext, IServiceCollection)` overload still runs, after it, but is
  obsolete; the code fix for CS0672 moves its body across.
- A module's controllers are internal, like the rest of it: MOD0001 reports a public one and its
  fix makes it internal, and MOD0011 reports a module that then never calls
  `AllowInternalControllers()` — its fix writes the call.
- `GetLoadedModules` returns the host's own assembly first, as before, then each module after the
  modules it references, and by name otherwise, whatever order `HOSTINGSTARTUPASSEMBLIES` lists them
  in; a composing module no longer has to be listed last.
- The host checks `HOSTINGSTARTUPASSEMBLIES` itself: call the generated `builder.ValidateModules()`
  where the builder is created. MOD0012 says where it is missing, and its code fix adds it.

## Status

Early development, pre-1.0. The public surface is three classes and ten members, locked by
`PublicAPI.Shipped.txt` so that adding to it is a reviewable change. `FusionModules.EntityFrameworkCore`
adds three static classes and six extension methods, and `FusionModules.Testing` a factory, a
record and three extension methods, each locked the same way and released with `FusionModules` at
the same version. So is `FusionModules.Tool`, the `dotnet modules` command, which has no public API
to lock.

On [nuget.org](https://www.nuget.org/packages/FusionModules). Pushing a `v*` tag makes
`release.yml` build, test, pack, consume the package from a scratch project outside the repository,
attach it to the GitHub release and push it to nuget.org with
[Trusted Publishing](https://learn.microsoft.com/en-us/nuget/nuget-org/trusted-publishing): the job
exchanges a GitHub OIDC token for an API key that lives an hour, so there is no `NUGET_API_KEY`
secret here to leak, rotate or hand to a fork. The rules and the public API of each release are
recorded in `AnalyzerReleases.Shipped.md` and `PublicAPI.Shipped.txt`.

To try a change before it is released, install from a local feed:

```bash
dotnet pack src/FusionModules/FusionModules.csproj -c Release -o local-feed
dotnet pack src/FusionModules.EntityFrameworkCore/FusionModules.EntityFrameworkCore.csproj -c Release -o local-feed
dotnet pack src/FusionModules.Testing/FusionModules.Testing.csproj -c Release -o local-feed
dotnet pack src/FusionModules.Tool/FusionModules.Tool.csproj -c Release -o local-feed
```

## Building this repository

```bash
dotnet build FusionModules.slnx -c Release -warnaserror && dotnet test --solution FusionModules.slnx -c Release --no-build
```

The samples are a second solution — `samples/Samples.slnx` — built and tested the same way.

One script is worth knowing about. In-repo builds prove nothing about packaging: analyzers and
MSBuild assets are wired up by project reference there, and the `analyzers/dotnet/cs` and
`buildTransitive` layout is only exercised once the package is restored. When that layout is wrong
the build stays green and the rules simply never run, so there is a job that packs the package and
consumes it from a scratch project outside the repository:

```bash
bash eng/pack-validate.sh
```

It needs a POSIX shell — git-bash on Windows, where it is also exercised in CI.

What the analyzers and generators add to a build, and what `GetLoadedModules` and `UseModules`
cost a request, is measured by the scripts in `eng/performance`; how to run and read them, and the
latest numbers: [docs/performance.md](docs/performance.md).

[`gandjustas/dotnext-2026`](https://github.com/gandjustas/dotnext-2026) does exactly that on its
`fusionmodules` branch, which is where this package gets used by something it did not grow up
inside.

## Origin

Extracted from the DotNext talk *Modularity without Microservices*
([sources](https://github.com/gandjustas/dotnext-2026)).

## License

[MIT](LICENSE). Contributing: [CONTRIBUTING.md](CONTRIBUTING.md); security: [SECURITY.md](SECURITY.md).
