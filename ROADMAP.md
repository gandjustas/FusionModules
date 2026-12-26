# Road to 1.0

Where FusionModules goes between the last release (0.7.0) and 1.0, and what "1.0" has to mean.
The features are mostly here already; what is missing is the first fifteen minutes, a way in for
a system that will not adopt the runtime today, and a reason to keep running the tool after the
first report. Each release below is shippable on its own, and each ends with something a user can
see.

The strongest argument for adopting FusionModules already exists and is almost invisible from this
repository: [eShopModules](https://github.com/gandjustas/eShopModules), Microsoft's eShop migrated
to one host commit by commit, every commit building and passing its tests including the Playwright
journeys. That migration was done by hand with FusionModules 0.4.0. The plan is to **improve
FusionModules first and then do the migration again with its own tools**: the manual one is kept
on the branch `manual-migration` (tag `manual-migration-v1`), which the two published articles link
to, and `main` of eShopModules becomes the tool-made migration. The eShop case runs through every
release below as [the eShop track](#the-eshop-track): the bench the tools are measured against
while they are improved, then the redo, then the case README leads with.

Priorities, in order:

1. Fix what stops the first run (0.8).
2. Improve the tools the redo needs, each checked against eShop as it lands (0.8–0.11).
3. Redo the eShop migration with them, commit by commit, beside the manual one.
4. Make the redone case the central one, honestly qualified, with its interactive report.

## What 1.0 promises

1.0 is a compatibility promise, not a feature count. It ships when all of these hold:

- **Every supported SDK builds a consumer.** The packages build, generate `ValidateModules()` and
  report at least one MOD diagnostic under every SDK in the compatibility matrix, not only for
  every target framework — checked in CI with that SDK pinned.
- **Every command in the documentation runs.** README and sample commands are executed in CI;
  zero manual fixes to get a quickstart running.
- **The documentation matches what is installed.** Released and upcoming features are told apart,
  and each NuGet package carries a README of its own about its own version.
- **Automatic migration never silently changes behavior.** `join` and `convert` either preserve the
  meaning of what they move or refuse with a problem that says where and why.
- **What is stable is stated.** A feature maturity table marks each command and package stable or
  preview; stable ones follow SemVer, including the JSON report formats and the CLI's exit codes.
- **A first result in under five minutes** — a running modular app, or an architecture report on
  an existing solution, without changing its source.
- **The tools are measured against a real migration.** Every release runs `convert`, `join`,
  `evaluate` and `modularize` on eShop and publishes how far they get without a human.

## The eShop track

What the manual migration already has: the [numbers](https://github.com/gandjustas/eShopModules#numbers)
(medians of three runs of `scripts/measure-resources.ps1` over the Playwright journeys, one machine),
a history where each step builds and passes, the limits in
[What is not done](https://github.com/gandjustas/eShopModules#what-is-not-done), two articles
(habr 1109596 and 1111730), and — unpublished, in the checkout's ignored `artifacts/` — resource
medians for **every one of its 34 commits** with the gate script that built, tested and ran e2e on
each. Those per-commit numbers already answer the intermediate-stages question: one process
(`046e046`) takes idle working set 1315 → 380 MB and threads 489 → 127 by itself; in-process calls
and one DbContext add little; dropping RabbitMQ takes container memory 210 → 84 MB. What it does not
have: a run of the current tools, and a place on this repository's front page.

The order:

1. **Keep the manual migration** on `manual-migration` and point the two articles' repository links
   at it (their commit links all stay reachable from that branch).
2. **Improve the tools** (0.8–0.11 below). From 0.8 on, every tool change is checked against eShop
   at `ab10e4c`, the original, through the bench — not after the redo.
3. **Redo the migration** on a branch from `ab10e4c`, with the stages of the manual one so the two
   compare row by row; each step a tool commit, then a `manual:` commit for what the tool did not
   do. Application simplifications that are not FusionModules' job (Ordering's MediatR,
   repositories) stay manual and are labelled so. Experiments A, B and C come out of it.
4. **Swap `main`** of eShopModules to the redo once it passes the gate and the maintainer approves;
   the case study (`docs/migration.md` in eShopModules) puts both migrations side by side.

| | dotnet/eShop | eShopModules | change |
|---|---:|---:|---:|
| Working set of all processes, idle | 1296 MB | 362 MB | −72 % |
| Memory of the containers | 311 MB | 85 MB | −73 % |
| Threads | 482 | 127 | −74 % |
| Types in `src` | 361 | 237 | −34 % |
| Lines of hand-written code | 10 255 | 7 655 | −25 % |
| Lines of tests | 2 323 | 3 168 | +36 % |

The end state includes simplifications of the application itself — one database, no broker, no
event log — so the whole difference is not the library's. Saying so next to the numbers is a
condition of using them.

**The stages of the manual migration**, the checkpoints the redo follows and is compared with:

| Stage | Commit | What a team has if it stops here |
|---|---|---|
| Baseline and the measurement script | [f38f8c24](https://github.com/gandjustas/eShopModules/commit/f38f8c24) | — |
| Registrations moved into modules | [b0c6dad2](https://github.com/gandjustas/eShopModules/commit/b0c6dad2) | Same topology, modules declared |
| Topology tests | [6d4ea9bf](https://github.com/gandjustas/eShopModules/commit/6d4ea9bf) | Every deployment shape tested |
| Six services hosted in WebApp | [64cae208](https://github.com/gandjustas/eShopModules/commit/64cae208) | One process, network calls kept |
| Identity in the same host | [046e046b](https://github.com/gandjustas/eShopModules/commit/046e046b) | One process for everything |
| Services turned into libraries | [d54050c6](https://github.com/gandjustas/eShopModules/commit/d54050c6) | — |
| In-process calls instead of HTTP/gRPC | [76a86a8e](https://github.com/gandjustas/eShopModules/commit/76a86a8e) | No network between modules |
| MOD0016 fixes on the DbContexts | [56134ed0](https://github.com/gandjustas/eShopModules/commit/56134ed0) | — |
| One composed DbContext | [8d3596a2](https://github.com/gandjustas/eShopModules/commit/8d3596a2) | One database |
| RabbitMQ, event bus and event log removed | [d38fde79](https://github.com/gandjustas/eShopModules/commit/d38fde79) | No broker |
| Final (authorization, simplifications) | `manual-migration-v1` | — |

**Three experiments**, each becoming a recurring job:

- **A — Recovering the boundaries.** `modularize` on the original eShop, compared with the modules
  a person chose: does it find Catalog, Ordering, Basket, Identity; what does it call shared; how
  close are its contracts to the six interfaces of `eShop.Contracts`; where does it disagree, and
  who is right. The original projects already hint at the answer, so a second run has the source
  merged into one project, which needs `modularize` to read a solution with its project boundaries
  hidden — a mode of its own.
- **B — Metrics along the history.** `evaluate --label --compare` at each stage above: coupling,
  cohesion, propagation cost, change radius, contract width, cycles, shared share, types and lines.
  A step the people involved consider an improvement that a metric calls worse is a finding about
  the metric, recorded as such.
- **C — Automatic against manual.** The redo itself, measured against the manual migration: changes made by the tool, manual fixes left, runs needed, time taken,
  functional and Playwright tests passing unchanged, semantic changes the verification missed.
  [eng/join-regress.sh](eng/join-regress.sh) already joins eShop at `b2c034f` and records the manual
  fixes; it runs only on one machine against local clones, and this makes it a job anyone can run.

## 0.8 — fix what stops the first run

The `modularize` command is merged but unreleased; 0.8 ships it together with the fixes below.
Nothing here is new functionality: each item is a reported, reproduced failure.

| Item | Where | Done when |
|---|---|---|
| Analyzers and generators load in SDK 8. They are compiled against Roslyn 5.3.0; SDK 8.0.4xx carries 4.11, so a consumer gets CS9057 and no `ValidateModules()`. Build `FusionModules.Analyzers` and `FusionModules.CodeFixes` against the oldest Roslyn the API use allows (4.8, SDK 8.0.100's), with a version property of their own so the Tool keeps 5.x; if some rule needs newer APIs, ship `analyzers/dotnet/roslyn4.8/` and `roslyn5.x/` variants. | [Directory.Packages.props](Directory.Packages.props) `Microsoft.CodeAnalysis.*`, the two analyzer csprojs | A consumer built **by SDK 8.0.1xx and 8.0.4xx** gets `ValidateModules()` and a MOD0001 |
| CI builds a consumer with each SDK pinned, not only each target framework. A `consumer-sdk` job: matrix of SDK 8.0.1xx, 8.0.latest, 10.0.latest, 11.0.latest; a `global.json` per cell; runs the consumer part of `pack-validate.sh` against the packed packages. | [eng/pack-validate.sh](eng/pack-validate.sh) "net8.0 consumers", [ci.yml](.github/workflows/ci.yml), [release.yml](.github/workflows/release.yml) | A release cannot be tagged green while any cell fails |
| `join` keeps a chain inside an `if` conditional. `if (dev) app.UseRouting().UseStaticFiles();` without braces becomes two statements of which the second is unconditional, because `SplitPipelineChains` replaces the expression's text in an embedded-statement position. Rewrite it on the syntax tree: wrap an embedded statement in a `BlockSyntax` before splitting it, and the same for `else`, nested `if`, `else if`, `while`/`foreach` bodies and a `switch` section. | [JoinPrograms.cs](src/FusionModules.Tool/JoinPrograms.cs) `SplitPipelineChains` | Tests for each of those shapes; `join-regress.sh` unchanged |
| `join` stops assuming every `Use*` returns its receiver. Split a chain only when the semantic model says each call returns the type of its receiver (`IApplicationBuilder`/`WebApplication`); a user-defined `UseX` that returns something else, or a call the model cannot bind, leaves the chain whole and reports `pipeline-chain`. | same | A test with a custom `UseX` returning a different builder |
| The first sample's commands run. The host multi-targets, so `dotnet run --launch-profile …` fails; write `-f net10.0`, and give each profile its expected responses (`/weather` → 404 / 200). | [samples/01-minimal-api/README.md](samples/01-minimal-api/README.md), the other samples' READMEs | Next item checks them |
| Sample README commands are executed in CI. A small script extracts the fenced `dotnet run` commands from each sample README, runs them, and requests the URLs the README lists with the status it says. | new `eng/sample-readmes.sh`, `ci.yml` | A broken command fails the build |
| Released vs. upcoming in the docs. README shows what the latest release does; a section or badge marks what is on `master` only (`modularize` today). Links in packed READMEs point at the release's tag, not `master`. | [README.md](README.md), the link check in [eng/check-links.ps1](eng/check-links.ps1) | Nobody can copy a command from README that `0.8.0` answers with "Unknown command" |
| A README per package. Each of FusionModules, .EntityFrameworkCore, .Testing and .Tool packs its own short README (what it is, install, one example, link to the tagged docs) instead of the repository's. | [src/Directory.Build.props](src/Directory.Build.props) `<None Include="../README.md">` | nuget.org shows four different pages |
| Compatibility matrix: SDKs, target frameworks, EF Core versions, IDEs, and which runtime the Tool needs (it targets net10.0 with `RollForward=Major`, so an SDK-8-only machine cannot run it — say so, or multi-target it). | new `docs/compatibility.md`, linked from README Install | — |
| Package validation baseline raised to the last release (0.7.0, then 0.8.0 after tagging) as the comment beside it asks. | [src/Directory.Build.props](src/Directory.Build.props) `PackageValidationBaselineVersion` | — |
| **The eShop bench, first version.** eShop's line of `eng/join-regress.sh` as a job that clones eShop at `ab10e4c` (and `manual-migration` for comparison) instead of a local path, and runs `join` and `evaluate` on it. Every later tool change is checked here. | [eng/join-regress.sh](eng/join-regress.sh), a new workflow | Runs on any machine; its manual-fix count is the starting number of experiment C |
| Open-source basics: `LICENSE` (MIT, as the package metadata already says), `CHANGELOG.md` from 0.1 onward, `SECURITY.md`, `CONTRIBUTING.md` (how to build, the `NUGET_PACKAGES` and local-feed caveats), issue templates (bug with repro, rule false positive, migration report). | repository root, `.github/` | — |

## 0.8.x — a way in for each kind of user

The README is 400 lines and starts from the runtime. Most first visitors come with one of three
questions, and only one of them is about the runtime.

| Item | Done when |
|---|---|
| **README rewritten around three entry points.** Short pitch ("understand, modularize and deploy your .NET applications"), then a table: *understand an existing solution* → `evaluate`; *build a modular ASP.NET Core app* → quickstart; *consolidate microservices* → assessment with `inventory`/`topology`/`join --dry-run`. Everything else moves into `docs/` unchanged in substance: rules, startup, upgrading, origin, "deliberately not here". | README under ~150 lines; no content lost |
| **A "what runs your code" table** in README: which commands execute the host's startup code (`inventory`, `convert --dry-run`, `join`), which only read it (`inventory --static`, `evaluate --no-inventory`), which write files, and that MSBuild evaluation and restore have effects of their own. | Taken from [docs/inventory.md](docs/inventory.md)'s probe section |
| **`docs/adoption.md`: incremental adoption.** Seven stages, each with what changes in production code, how to tell it worked and what you keep if you stop there: evaluate → inventory/topology → baseline in CI → one feature as a module → topology tests → `join` on a branch → pilot deployment. Each stage points at the eShop commit that did it. | Each stage links the command, the recipe and the eShop commit |
| **Measurement scripts tracked in eShopModules.** The per-commit gate and medians (`run-restack.ps1`, now in the ignored `artifacts/`) and the code counter become `scripts/measure-history.ps1` and `scripts/measure-code.ps1`; the counter's rules are fixed by reproducing README's Numbers first. The same scripts later measure the redo. | Both scripts reproduce the manual migration's published numbers |
| **The upgrade path, on the manual migration.** `manual-migration` upgraded from 0.4.0 to 0.8 on a branch of its own, following the upgrade notes literally, recording what they missed. Not on `main`, which the redo replaces. | Issues found filed here and fixed before the redo |
| **Analyzer profiles for existing code.** `Audit` (all rules as warnings, nothing breaks the build), `Incremental` (new violations are errors, existing ones listed in a baseline), `Strict` (today's defaults, still the default for new projects). Shipped as `.globalconfig` files in the package, selected by one MSBuild property (`FusionModulesAnalysisMode`). | MOD0001 on a legacy project with hundreds of public types does not block the first build under `Audit` |
| **Quickstart in five minutes.** Decision needed — see [Open decisions](#open-decisions): either `dotnet new` templates (`fusion` solution: Host, two modules, tests, launch profiles; `fusion-module`), or a single copyable sample with a one-command clone script. Whichever it is, it produces plain projects with no extra runtime dependency, and CI instantiates and tests it. | Time from nothing to a running two-module app under five minutes, measured on a clean machine |
| **Focused recipes**: MediatR, a shared database split per module, independent `DbContext`s, existing MassTransit, authentication, the same tests against two topologies, one image in several Kubernetes Deployments, and **leaving FusionModules** while keeping the module structure. | Each recipe a page under `docs/recipes/`, each with code that builds in CI |

## 0.9 — architecture analysis as a product of its own

`evaluate` and `modularize` already compute reachability from entry points, real DI registrations,
feature boundaries, change radius, Git history and before/after comparisons. 0.9 makes the result
something an architect reads and shows to colleagues.

| Item | Done when |
|---|---|
| **A summary first.** The console and the top of the Markdown report open with the solution's size, the three to five most important findings in plain words (cycles, widely shared types, references used for one type) and one suggested first step, before any metric. Propagation cost and the cohesion measures move below. | A first-time user can say what to change without reading the metrics section |
| **Every recommendation explains itself.** For each proposed module: types used only by its entry points, types shared and with whom, dependencies that need a contract, cycles it would introduce, the evidence (files and lines) and the uncertainty (calls that could not be resolved). Lives in the report model, so Markdown, JSON and HTML show the same. | No recommendation without evidence in the JSON |
| **A self-contained HTML report** (`--format html`): one file, no server, no network, no source leaves the machine. Views: overview, dependency graph with cycles, dependency structure matrix, feature map, change impact for a type, proposed modules with their reasons, migration steps, before/after. Generated from the same model as Markdown and JSON. | Opens offline from a zip; tested on the regression solutions |
| **Versioned JSON report format** with a schema in the repository and a `schemaVersion` field; documented as stable or preview in the maturity table. | Schema checked in CI against the reports the tests produce |
| **Experiment A** (recovering the boundaries), including the hidden-boundaries mode for `modularize`: `modularize` at `ab10e4c` against the manual migration's modules. Disagreements become issues against `modularize` or documented limits — before the redo uses its proposal. | What matched, what did not, why |
| **Experiment B** (metrics along the history): `evaluate` at each stage of the manual migration, charts per metric. A metric that moves the wrong way on a step everyone agrees improved things is a finding to fix or document before the metric is called stable. | The metrics' docs say what B showed |

## 0.10 — architecture checks in every pull request

After the first report the tool has to earn a second run. The base is there — `evaluate --compare`.

| Item | Done when |
|---|---|
| `dotnet modules baseline create` writes `.fusionmodules/baseline.json`; `dotnet modules check` compares against it and fails on what the configuration says is a regression. | Exit codes documented and part of the stability promise |
| Start with rules nobody argues about: **no new dependency cycle**, **no new dependency that the configuration forbids**. Thresholds on coupling and cohesion exist but are off unless configured. | — |
| Outputs: SARIF (annotations on the lines that added the dependency), a Markdown summary for a PR comment (metric deltas, each new edge with its file and line). | — |
| Integrations: a GitHub Action and an Azure DevOps task (or documented YAML for both) that run `check` and post the summary. | Used on this repository's own CI |

## 0.11 — the owner's knowledge, and migrations you can verify

| Item | Done when |
|---|---|
| **Declared boundaries** in `.fusionmodules/` (beside 0.10's `check.json`): modules by namespace pattern, pairs to keep separate, shared projects. `modularize` treats them as constraints, `check` as rules, `evaluate` reports violations of them. | A second analysis respects what the architect already decided |
| **`join` and `convert` report what they verified and what they did not**: builds, host starts, endpoints preserved, DI registrations and DbContexts compared — ✓; middleware behavior, authentication, migrations, message brokers, functional tests — ? — ending with the kind of guarantee given ("structural verification passed"). The list in [docs/join.md](docs/join.md)'s limits becomes output, not only documentation. | — |
| **`--verify-command`** on `join` and `convert`: a user's command (`dotnet test …`) run on the result, its exit code part of the verdict. | — |
| OpenAPI comparison before and after a `join` (later, if it proves cheap: replaying recorded HTTP contracts). | — |
| **eShop as a scheduled bench.** The 0.8 job grown to the full set, weekly and before each tag: `join` and `convert` with eShop's functional and Playwright tests as the `--verify-command` (C), `evaluate` along the history (B), `modularize` against the manual modules (A), and `measure-resources.ps1` on a fixed runner; compared with the last release. | A regression in any of them fails the release |

## 0.12 — what the first pass of the redo found

The first pass with 0.11 (eShop `ab10e4c` to one WebApp host, branch `tool-migration`): 10 commits,
about 1 370 lines by the tools and 185 by hand, every unit and functional test green — after three
rounds of fixes the report did not ask for. In the order they cost the user:

| Item | Done when |
|---|---|
| **Event subscriptions in one process.** eShop's bus keys event types by name (`EventTypes[typeof(T).Name]`); four events are subscribed by several modules, each with its own type of that name, and in one process the last registration wins — the other modules' handlers stop receiving, silently. join said "structural verification passed", and told the user to write one value of `EventBus:SubscriptionClientName`, which is the trap. | join finds a registry the modules' shared code keys by a type's name, and the same key from several modules, and stops with a problem that names them |
| **A module's middleware before the endpoints.** `ModuleBase.Configure` runs after the host's pipeline; what must stand between routing and authentication (`UseIdentityServer`) went into the host's program, unconditionally — and the host started with one module, as join's own test fixtures start it, failed. | `ModuleBase.ConfigureRouting`, called by `UseModuleRouting` between routing and authentication; join writes such middleware there, in its module |
| **The test fixtures join moves to the host get the host's settings.** The host's own code read `IdentityUrl` and `CallBackUrl`, which the AppHost gave it; the fixtures did not, and 51 of 51 functional tests failed. | join writes the host's AppHost-given settings into each fixture it moves |
| **One value for a key, once.** 7 keys, 23 places by hand, some of them inert (`Identity:Audience` with `ValidateAudience = false`, OpenAPI titles). | `join --setting key=value` (repeatable): the host's value, the modules' copies of the key removed (done) |
| `AddDefaultOpenApi(withApiVersioning)` — the same text and the same local in three programs: join inlines it instead of asking. | A local of the builder's of the same value is one local in the host (done) |
| convert flags every read of the content root a service keeps (Catalog's `Program.cs:20` was found by join only). | Its program's reads are in the marker (done) |
| gRPC: a module's `Kestrel` section is the host's in one host; the host's https endpoint serves HTTP/2 whatever the module's settings said. | Under an https host, only the clients that call by http are a problem (done) |
| `join-default-scheme`: a forwarding policy scheme the user wrote is a decision, not a marker written again; join proposes one where the modules' defaults differ. | A policy scheme of the host's that forwards to the module's scheme ends its marker, with a line (done). join proposing one: not yet |
| `modules-before-join.json` (12 097 lines) out of the host's project: under `obj/`. | Kept as it is: a later run compares with it, and `obj/` is not committed — the baseline would be lost with a clean checkout |
| Smaller: a pre-release tool in a repository with `packageSourceMapping` (docs); referencing FusionModules in the services (convert, phase 1 step 1); "functional behaviour ✓" only for what says so, else "your command passed"; the joined pipeline's second `UseAntiforgery`, and a forwarder to a module of the host itself. | All but referencing FusionModules in the services: `--prerelease` in the install docs; "your command"; the host's own `UseAntiforgery()` taken out; the forwarder named as the host's to itself |

The third pass (0.10.1-preview.0.12, eShop from `58bff9c`, local branch `tool-migration-3`): convert's
two markers, Catalog's pictures by its content root in `Program.cs` among them; join with seven
`--setting` options stopped once, at WebApp's `http://basket-api` gRPC client, and joined the next run
with the 8 markers of the owner's decisions (4 `join-name-registry`, 4 `join-default-scheme`). Catalog
38/38, Ordering 11/11, Webhooks 2/2, Basket 2/2 functional tests, with no edit after join. What it
found is fixed: a marker inside a multi-line statement; a host-program note's line counted before the
unused usings were taken out.

## 0.14 — the modules as the code has them

A review of 0.13 showed that a solution with finished modules had to be described to the tools again,
in `boundaries.json`, or was measured project by project.

| Item | Done when |
|---|---|
| **A module is a project with a `ModuleBase` and the libraries only it uses**, read from the project references by `evaluate`, `baseline`, `check` and `modularize`. | A solution of modules with libraries needs no settings file (done) |
| **What a module needs of another**: services and entities, with the place and who gives them. | In `evaluate` (done) |
| **A library with another user** is seen in the pull request that adds the reference. | In `check`, not a failure (done) |
| **A README for each package that is enough by itself.** | Its code compiles and runs in `eng/pack-validate.sh` (done) |

No strict mode and no list of allowed dependencies: a rule is worth having where something breaks
without it, and a new dependency through a contract breaks nothing; it is visible in the pull request.

Open, to be decided by what the redo and users show: C# attributes or a fluent API for boundaries;
accepting a finding in the code; decisions tied to Roslyn symbols instead of report lines; the same
findings in the IDE; writes to another module's data and shared static state, which need rules with few
false alarms.

## 0.15 — which modules a deployment needs

| Item | Done when |
|---|---|
| **What a list of modules lacks**, with the place in the code and the list that lacks nothing. | `topology --modules A B`, exit code 2 when it lacks something (done) |
| **The smallest list each module works in.** | `topology --modules` (done) |

## 0.16, 0.17 — what a second application found

| Item | Done when |
|---|---|
| **The faults of [the second application](docs/experiments/run-aspnetcore-microservices.md)** fixed. | 0.16 (done) |
| **Less by hand**: the package reference and its version, a published host, methods that take the `WebApplication`. | 0.17 (done): 40 lines by hand of 99 |

## 0.18 — simpler before 1.0

| Item | Done when |
|---|---|
| **One place for each decision**: what a test project, a module class, a solution's own method is. | No command decides it anew (done) |
| **Libraries for what was written by hand**: the command line, NuGet versions. | `System.CommandLine`, `NuGet.Versioning` (done) |
| **Faster `convert` and `join`.** | Nothing is built, restored or loaded twice in one run (done) |
| **Faster CI.** | The tests run in parts; a release does not repeat them (done) |

## 0.19 — said once, said clearly

| Item | Done when |
|---|---|
| **A report one reads.** `convert` and `join` print what is left to the user; the rest is in a file. | The report on eShop fits two screens |
| **The contracts of 1.0** named: which commands are stable, what of them is kept, one meaning for each exit code. | [The table](docs/compatibility.md#feature-maturity) |

## Later

| Item | Done when |
|---|---|
| **Calls inside the process.** After join the services still call each other over HTTP, through the gateway, in one process. The tool shows each such call with the contract that would replace it; which are replaced is the owner's choice. | The second application has no HTTP call to itself |

## The redo — eShop migrated again with the tools

Starts when 0.11's tools pass the bench; it needs no new FusionModules release of its own, but what
it finds goes into 0.11.x fixes before 1.0.

| Item | Done when |
|---|---|
| **The redo** on a branch from `ab10e4c`, stage by stage like the manual migration: a tool commit naming its command, then a `manual:` commit for what was left. | Every commit builds, passes the tests and the Playwright journeys |
| **Experiment C** from it: changes made by the tools, manual fixes, re-runs, time, tests passing unchanged, semantic changes the verification missed — per stage, against the manual migration. | Published in the case study |
| **Both migrations measured** with the tracked scripts: resources and code per stage, side by side. | — |
| **`main` of eShopModules swapped** to the redo, after the maintainer's review; `docs/migration.md` there is the case study: stages, what a team keeps at each, both migrations' numbers, experiments A–C, method and qualifications, "What is not done". | `manual-migration` and its tag still hold every commit the articles link |
| **eShop on this README's front page.** "From microservices to a modular monolith": the redo's headline numbers, seven modules / one host / one database / tests and Playwright throughout, links to the application, both histories and the measurements, and the qualification that the result includes simplifications of the application and was measured on one machine. | The qualification is in the same block as the numbers (done) |
| **The eShop report, published.** The HTML report of the original eShop and of the redone result, hosted with the documentation, so a reader sees what the tool says without installing it. | Linked from README |

## 1.0 — stabilize and show

| Item | Done when |
|---|---|
| **Feature maturity table** and the public contracts frozen for the stable parts: runtime API (`PublicAPI.Shipped.txt`, already locked), rule IDs and their default severities, CLI commands and exit codes, JSON schema, configuration file format. | Preview parts explicitly listed as outside SemVer |
| **The eShop case, closed for 1.0**: the redo re-run with the 1.0 packages end to end, start-up time and latency added to memory and threads (from [docs/performance.md](docs/performance.md)'s method), the way back to separate deployments, and what could still not be automated. | Reproducible from the bench workflow alone |
| **A second case** from another solution `join-regress.sh` runs (a smaller one, e.g. MultiShop or simple-store), so the claims do not rest on one reference application. | [Two passes](docs/experiments/run-aspnetcore-microservices.md) (done): the first with 0.15.0, the second with its findings fixed |
| **`modularize` for modules that are projects already.** Of 41 open solutions about 14 have a folder of projects for each module and one program that composes them, and no `ModuleBase`. Run after `convert`, `modularize` offers the modules as those projects draw them, beside its own proposals. | On such a solution the variant moves no type, and names the step that makes each project group a module; `join` and `convert` do not run it themselves (done: [`project-modules`](docs/modularize.md)) |
| **One reading of a project.** What decides an edit — a condition, a framework, an active reference — is MSBuild's answer or Roslyn's; reading the text only finds candidates. The packages' step does so since 0.24; `ProjectReferences`, `CentralPackages` and `SourceCopy` read files convert and join hold in memory, and follow. | No step decides by its own reading of imports or conditions |
| **Runtime diagnostics endpoint** (optional, off by default): `app.MapModuleDiagnostics()` showing known, active and excluded modules, which endpoints and hosted services belong to which module, and conflicts — built from data the startup report already has, no configuration values or secrets. | — |
| **Aspire**: a sample (or a tiny separate package) with `.WithModules("Orders", "Catalog")` on a project resource, so a topology is chosen in AppHost. Never a dependency of the runtime. | — |
| **Versioned documentation**: docs for each release reachable by tag, linked from each package's README. | — |
| The targets below measured and published. | — |

## Targets

| Measure | Target |
|---|---:|
| Time to a running modular app on a clean machine | < 5 min (13 s in a clean SDK container, 0.24) |
| Time to a useful architecture report on a small solution | < 5 min (8 s; 50 s on DrawTogether, the packages' download included) |
| Manual fixes needed for any quickstart or sample command | 0 |
| Sample and README commands passing in CI | 100 % |
| Recommendations with an explanation and links to code | 100 % |
| Analysis possible without changing the source | yes |
| Manual fixes after `join` on eShop | published each release, never rising |
| eShop Playwright journeys passing after `join` and the markers it leaves | 4 of 4 (after nine markers; 2 of 4 right after `join`, published each release) |

## Open decisions

These change what the releases above contain, and are the maintainers' call:

1. **Project templates.** README's "What is deliberately not here" rules them out: they would be
   something to depend on and learn. The argument for them is time-to-first-result. A middle way:
   templates that only produce plain projects referencing the packages, versioned with them, with
   no template-specific code — or no templates and a clonable starter instead.
2. **Positioning.** Whether the first thing README offers is the analysis tool (no code changes,
   useful even to systems that never adopt the runtime) or the runtime.
3. **The Tool on SDK 8.** Multi-target `FusionModules.Tool` to net8.0, or require a .NET 10 runtime
   for the tool while consumers may stay on SDK 8.
4. **Where the eShop bench runs.** Measurements need one fixed machine to be comparable between
   releases; a hosted runner is not one. Either a self-hosted runner, or measurements stay manual
   and only A, B and C (which are deterministic) run in CI.
5. **Release cadence.** Whether 0.8.x is one release or several, and whether 0.10 and 0.11 can swap
   if declared boundaries turn out to be what `check` needs first.
