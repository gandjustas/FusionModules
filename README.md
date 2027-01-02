# FusionModules

[![CI](https://github.com/gandjustas/FusionModules/actions/workflows/ci.yml/badge.svg?branch=master)](https://github.com/gandjustas/FusionModules/actions/workflows/ci.yml)
[![FusionModules on NuGet](https://img.shields.io/nuget/v/FusionModules?label=FusionModules)](https://www.nuget.org/packages/FusionModules)
[![FusionModules.Tool on NuGet](https://img.shields.io/nuget/v/FusionModules.Tool?label=FusionModules.Tool)](https://www.nuget.org/packages/FusionModules.Tool)

Understand the architecture of a .NET solution: find its dependency cycles, see where it could be
divided into modules, and stop new cycles in CI. Then, if you want one, write a modular ASP.NET Core
application, or put the services you have into one.

The analysis runs on your machine, on the source as it is: nothing in your application changes.

There are two parts, and either is useful without the other:

| I want to… | Use | Does my application need FusionModules? |
|---|---|---|
| understand a solution: cycles, needless references, what a change reaches | [`dotnet modules evaluate`](docs/evaluate.md) | no |
| find where it could be divided | [`dotnet modules modularize`](docs/modularize.md) | no |
| stop new cycles between folders or modules in pull requests | [`dotnet modules check`](docs/check.md) | no |
| write a modular application | [the package](#write-a-modular-application) | yes |
| know before a deployment which module it lacks | [`dotnet modules topology`](docs/topology.md) | yes |
| put several services into one application | [`convert` and `join`](#migrating-an-existing-system) | they add it |

> This README describes `master`. What is on nuget.org is described by the README of its
> package and by the [changelog](CHANGELOG.md); what `master` has and the last release does not is
> under its **Unreleased**.

## Look at your solution

With the .NET 10 SDK or later there is nothing to install:

```bash
dnx FusionModules.Tool evaluate MySolution.slnx --format html -o architecture.html
```

It reads the source: your applications are not built or started. The page is one file that loads
nothing, so it can be sent to a colleague. It opens with at most five findings and one first step; the
picture is its next tab, for
[eShopModules](https://github.com/gandjustas/eShopModules):

![The projects of eShopModules by layer, with an arrow for each dependency between them](docs/images/evaluate.png)

If the report was useful, install the tool and keep what it shows:

```bash
dotnet tool install --global FusionModules.Tool
dotnet modules baseline create MySolution.slnx
```

This records the solution as it is today, and [`check`](docs/check.md) in CI fails a pull request that adds
a cycle between modules. The cycles you already have do not fail it. In a solution without modules, add
`--level folders` to watch for cycles between the folders inside the projects; the command says so when that
is what your solution needs.

## Write a modular application

A module is an ordinary class library. It is activated by naming its assembly in
`HOSTINGSTARTUPASSEMBLIES`. One image, any deployment topology, chosen by an environment variable
rather than a rebuild. ASP.NET Core has had every mechanism for this for years; this package is
one base class over them, plus the analyzers that stop the architecture from leaking.

A host and one module, from an empty folder:

```bash
dotnet new web -n Shop.Host
dotnet new classlib -n Orders          # then delete Orders/Class1.cs
dotnet add Orders package FusionModules
dotnet add Shop.Host package FusionModules
dotnet add Shop.Host reference Orders
```

```csharp
// Orders/Module.cs — the whole module contract
using FusionModules;

[assembly: HostingStartup(typeof(Module))]

sealed class Module : ModuleBase
{
    protected override void ConfigureServices(IHostApplicationBuilder builder) =>
        builder.Services.AddSingleton<OrderList>();

    protected override void Configure(IApplicationBuilder app) =>
        app.UseEndpoints(endpoints => endpoints.MapGet("/orders", (OrderList orders) => orders.All));
}

sealed class OrderList
{
    public string[] All => ["Order 1", "Order 2"];
}
```

```csharp
// Shop.Host/Program.cs — it knows nothing about any module
// (ValidateModules is generated from its references and checks HOSTINGSTARTUPASSEMBLIES)
var builder = WebApplication.CreateBuilder(args).ValidateModules();
var app = builder.Build();
app.UseRouting();
app.MapGet("/", () => "shop");
app.Run();
```

```bash
HOSTINGSTARTUPASSEMBLIES=Orders dotnet run --project Shop.Host -- --urls http://localhost:5080
curl http://localhost:5080/orders      # ["Order 1","Order 2"]; without the variable, 404
```

In PowerShell, set it first: `$env:HOSTINGSTARTUPASSEMBLIES = "Orders"`. With more modules, one image
is several deployments:

```yaml
orders:    { environment: { HOSTINGSTARTUPASSEMBLIES: "Orders" } }
monolith:  { environment: { HOSTINGSTARTUPASSEMBLIES: "Orders;Catalog" } }
```

**You have services already?** [Migrating an existing system](#migrating-an-existing-system).

## Packages

`FusionModules` is the whole dependency. The analyzers come with it. `net8.0`, `net10.0` and `net11.0`, built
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

The `dotnet modules` tool takes a system of several services to one host with modules, a step at a
time. You can stop after any step, and the system still runs.

```
dotnet tool install --global FusionModules.Tool
```

| Step | Command | |
|---|---|---|
| 1. What do we have? | [`inventory`](docs/inventory.md) | Records what each service sets up; later compares before and after |
| 2. How does the code hang together? | [`evaluate`](docs/evaluate.md) (preview) | Finds cycles, needless references and the best place to start |
| 3. What modules could it have? | [`modularize`](docs/modularize.md) (preview) | Proposes ways to divide the code, with steps |
| 4. Make each service a module | [`convert`](docs/convert.md) | Moves its registrations and endpoints into `Module.cs` |
| 5. Put the modules into one host | [`join`](docs/join.md) (preview) | Makes the host, and checks it against the services |
| 6. Keep it from getting worse | [`check`](docs/check.md) | Fails a pull request that adds a cycle between modules, and shows new users of a module's libraries |

Steps 1, 2, 3 and 6 change nothing in your code. `convert` and `join` check the result before they
write it, and leave a `MODULE-JOIN` comment wherever a decision is yours.

They check that the host builds, starts and is set up as the services were. They do not check
sign-in, real data or messages: run your own tests, with `--verify-command` or by hand.

All pages: [docs/](docs/README.md).

### What it gave: eShop

Microsoft's [eShop](https://github.com/dotnet/eShop), nine processes with a message broker, moved to one
host with seven modules and one database:

| | Services | Modular monolith |
|---|---:|---:|
| .NET processes | 9 | 2 |
| Memory of the processes, idle | 1294 MB | 369 MB |
| Threads | 478 | 108 |
| Types in the code | 340 | 231 |

`convert` and `join` got it to two processes, with 190 lines changed by hand; sign-in was the hardest.
One database, contracts instead of the broker and simpler ordering code were written by hand after that.
So the smaller code is mostly a simpler application, not the package. Measured on one development machine,
debug builds.
[How it went](https://github.com/gandjustas/eShopModules/blob/tool-migration/docs/migration.md), the same
migration [by hand](https://github.com/gandjustas/eShopModules/tree/manual-migration), and
[what the tools said about both](docs/experiments/eshop.md).

### With an AI agent, or by hand

[`skill/`](skill) holds two skills for an AI agent. A short one answers questions about the architecture with
the commands above and changes nothing. The other does the migration: assess, host, modules,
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

In [Oh My Pi](https://github.com/can1357/oh-my-pi) the same with `omp plugin marketplace add` and `omp plugin install`. The marketplace
also lists Microsoft's plugins that a migration uses: the C# language server, ASP.NET Core, EF Core, tests, Microsoft Learn.

Any other agent, and the other ways in: [skill/README.md](skill/README.md#using-it).

It is also worth reading as prose if you are doing it by hand — particularly
[troubleshooting](skill/skills/fusion-modules-migration/references/troubleshooting.md), which lists the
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

## Upgrading

From 0.3 or earlier: [docs/upgrading.md](docs/upgrading.md). What changed since, by version: the
[changelog](CHANGELOG.md).

## Status

Before 1.0. Which parts are stable and which are a preview is in
[docs/compatibility.md](docs/compatibility.md#feature-maturity); what is left before 1.0 is in the
[roadmap](ROADMAP.md).

The public surface is three classes and ten members, locked by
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
