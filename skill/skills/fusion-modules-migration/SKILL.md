---
name: fusion-modules-migration
description: >-
  Change a .NET solution into a modular monolith with FusionModules, or build one: turn services into
  modules (`dotnet modules convert`), put them into one host (`join`), resolve MODULE-JOIN comments, explain
  and fix a MOD0001–MOD0017 diagnostic, split a monolith step by step, replace HttpClient, gRPC or RabbitMQ
  between the user's own services with in-process calls, bring per-service DbContexts and EF Core migrations
  into one database, choose the deployment topology by an environment variable. Use when the user wants the
  code changed this way, or mentions ModuleBase, IHostingStartup, HOSTINGSTARTUPASSEMBLIES or KnownModules.
  Only to look at the architecture, use fusion-modules.
---

# Modular monoliths on ASP.NET Core

A module is an ordinary class library carrying `[assembly: HostingStartup(typeof(Module))]`. It is
activated by naming its assembly in `HOSTINGSTARTUPASSEMBLIES`. One image serves every deployment
topology, and which modules are live is a deployment decision rather than a build decision.

The host has no compile-time knowledge of any module. That is the property everything else rests
on, and the thing to protect when in doubt.

**Read [How it works](references/concepts.md) before changing any code.** The mechanism is small
but not obvious, and most mistakes here fail silently rather than loudly.

## Which direction

**Monolith → modules.** The existing `Program.cs` is not touched. Add the package, make sure
`UseRouting()` is there, then move one `app.MapX` block and its registrations into a module at a
time. The application works after every step. This is the low-risk direction and the one to
prefer when both are on the table. Where the boundaries are is measured, not guessed:
[Boundaries](references/boundaries.md) — `dotnet modules evaluate` before, and again after every
step; `dotnet modules modularize` proposes the modules and the steps to them
(`/fusion-modules:modularize`).

**Microservices → modules.** Start a new empty host rather than promoting one of the services:
it inherits no references, so MOD0004 is green from the first build. Then convert services
lowest-fan-in first. Each service becomes a module inside its own project before it joins anything:
MOD0015's fix writes the `Module.cs`, and the service keeps running alone
([Modules](references/modules.md)). MOD0016's does the same for a `DbContext`
([Data](references/data.md)).

The order that has held up on real solutions, each step leaving everything green:

1. `dotnet modules inventory` before any edit, and its facts frozen into tests.
2. MOD0015 on every service, each still an executable with its own `Program.cs` —
   `dotnet modules convert` does it for all of them and proves it; its `MODULE-JOIN` markers, until
   it exits 0, are the edits join needs first ([Modules](references/modules.md)). Then
   `dotnet modules join --host <project>` (preview) puts them in one host and
   proves it; each problem it prints is a place and one instruction, each `MODULE-JOIN(join-…)`
   marker the same: do it, build, run join again until 0, then check its known limits
   ([Modules](references/modules.md)). When the host is to be a project that exists, the website
   usually, leave `convert` out: it makes the website a module, and a module cannot be the host.
   `join` at once converts the other services itself.
3. `dotnet modules topology` on that inventory: what one host would fail on is the work list.
4. The services into the host, **still calling each other over the network** — point each
   client's address at the host itself. Removing a hop and moving a service in one step leaves two
   suspects for every failure.
5. Projects become libraries; MOD0001 and its neighbours arrive now, all at once.
6. In-process contracts in place of the loopback calls, one edge at a time.
7. `compare --merged`: every difference explained, no endpoint lost.

Move the service that owns authentication first. Nearly every runtime failure of a merge comes
with it — default schemes, cookies, issuer addresses — and they are cheaper to meet while it is the
only thing that moved.

**New system.** Start from [samples/01-minimal-api](https://github.com/gandjustas/FusionModules/tree/HEAD/samples/01-minimal-api)
and skip the assessment.

## Commands

`dotnet modules <command>`; without an installation, `dnx --yes FusionModules.Tool <command>` (.NET 10 SDK or later).

| | |
|---|---|
| `convert <sln>` | Every service a module in its own project, still running alone; not before a join into the website |
| `join <sln> --host <project>` | The services in one host, a new folder or a project that exists; converts those that are not modules yet |
| `markers <sln>` | The MODULE-JOIN comments left to do |
| `evaluate`, `modularize`, `check`, `inventory`, `topology` | Measure before and after a step |

convert and join end with an exit code: 0, done; 1, written, and comments in the code say what to do; 2, nothing written.
They take minutes on a large solution, so give them a timeout of ten. The console has what to act on, the whole report is
in `.fusionmodules/reports/` beside the solution: search it, do not read it whole.

## Phases

Work through these in order. Each has a gate that must pass before the next begins.

| | | |
|---|---|---|
| 0 | [Assess](references/assess.md) | Read-only. Produces `fusion-modules-assessment.md` and a list of decisions only a human can make. |
| 1 | [Host](references/host.md) | A host that serves nothing. Gate: it runs and 404s. |
| 2 | [Modules](references/modules.md) | One service or feature at a time. Gate: route inventory unchanged, per module. |
| 3 | [Data](references/data.md) | Entities into the modules that own them; one model composed at startup. **Never runs destructive database commands.** |
| 4 | [Transports](references/transport.md) | Contracts out, in-process implementations in, remote ones kept only where they earn it. |
| 5 | [Deployment](references/deployment.md) | One image, topologies as environment variables. |
| 6 | [Verify](references/verify.md) | Run after *every* phase, not at the end. |

State lives in `fusion-modules-migration.md` at the repository root: the phase, the decisions taken and
their reasons, and the status of each service. Write to it as you go, so a resumed session does
not re-ask questions the user has already answered.

## Rules of engagement

**Ask before deciding what only the user can decide.** Module boundaries and module names become
`HOSTINGSTARTUPASSEMBLIES` values, which are a deployment contract and effectively permanent. So
are the answers about which transports to keep and how to consolidate databases. Put the
questions in one numbered batch at the end of Phase 0, record the answers, and do not re-derive
them later.

**Escalate blockers, do not work around them.** See [Assess](references/assess.md) for the list.
A service that exists *because* it is isolated — for compliance, for a different scaling profile,
for a different release cadence — does not become a module because merging is technically
possible.

**Never collapse asynchronous messaging silently.** Turning a durable publish into a method call
changes at-least-once into at-most-once and removes retry, dead-lettering, backpressure and
failure isolation. Every messaging edge gets an explicit decision from the user with the
semantics delta written down. See [Transports](references/transport.md).

**Never run a destructive database command.** Write the SQL and the plan; the user runs them.
`dotnet ef database update`, `psql`, and anything touching a database that is not a disposable
local container are out of scope for this skill.

**Green tests are not a started application.** Start the host for real after each phase and read its log for `fail:`
and `crit:`: a background service that lost its database, or a consumer nobody calls, fails there and in no test.

**Preserve the route inventory — and do not stop at it.** It is the strongest available signal
that a mechanical migration is correct, and it is blind to everything resolved by reflection,
negotiated on the wire, or built after the container is. Capture it before touching anything, and
treat booting every topology with one real request per module as its peer rather than its
follow-up. See [Verification](references/verify.md).

## When something fails quietly

Nearly every failure mode of this approach is silent: the application starts, the probe passes,
and an endpoint is simply missing. See [Troubleshooting](references/troubleshooting.md), which
lists them by symptom along with what each MOD diagnostic means.
