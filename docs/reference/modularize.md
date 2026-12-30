# `dotnet modules modularize`: reference

> Every option, rule and limit, to look things up in. For what the command does and how to use it,
> read [modularize](../modularize.md).

What modules a solution could have, and the way to them. `modularize` reads what
[`evaluate`](evaluate.md) reads, builds modules from the features the code serves, shows the
variants on a front, and gives the steps to the one chosen, each with what to check after it. It
writes nothing into the solution.

```bash
dotnet modules modularize path/to/Shop.slnx -o plan
dotnet modules modularize path/to/Shop.slnx -o plan --variant merge-3
echo $?   # 0 or 4
```

## Input

As evaluate's ([evaluate.md](evaluate.md), "Input"): a solution, a project or a directory; the
inventory is taken (the hosts built and probed), or `--inventory <file>`, or `--no-inventory`;
`--allow-partial-inventory`; every option of the inventory. The test projects are read as evaluate
reads them for its radius — apart from the code, for the types they name: a test project is never
a program or a module.

| Option | What | Default |
|---|---|---|
| `-o`, `--output <file\|dir>` / `--format md\|json\|html` | A file for one format, or a directory for `modularize.md` and `modularize.json` (and `modularize.html`, asked for). | Markdown to standard output |
| `--host <project>` | The host phase 1 proposes `join` into. | a proposed name, `<Solution>.Host`, and a line that the choice is yours |
| `--variants <n>` | How many points of the front the Markdown shows; the JSON has every variant. | 6 |
| `--ceiling <n\|share>` | The most types a module may hold: a number, or a share (`0.5`, `50%`). | half the types the entries reach |
| `--floor <n>` | A vertical under this many types is under the floor. | 3 |
| `--group-by file\|folder` | How entries make features: the entries of one file, or of one folder. | `file` |
| `--variant <id>` | The variant to give the steps for. | the first point of the front past the code as it is (`merge+overlap` last) |
| `--no-history` | Do not read git's history. | read it |
| `--label <text>` | A name for the report. | — |

evaluate's own `--objective`, `--detail`, `--compare`, `--include-tests` and `--underused-below`
are refused: they choose evaluate's report.

**The report** opens with a summary, as evaluate's does ([evaluate.md](evaluate.md#the-summary)):
the size; whether phase 1 comes first; whether one host starts; the variant proposed, or that none
built from the features is on the front; entities two modules write; verticals under the floor;
what is yours to decide; and the first step — phase 1's first command, or the first step of the
variant. JSON `"kind": "modularize"`, `"schemaVersion": 2`, schema in
[schemas/modularize.schema.json](../../schemas/modularize.schema.json). `--format html` writes one page
as evaluate's does: the overview, the variants (a plot of types moved against contract work, the
front in green, and the table), the modules of a variant drawn by kind with their reasons, and the
steps.

**Every module explains itself** (`reasons` in the JSON, a section per module under the chosen
variant's table in the Markdown, for the variants shown and the one chosen): why it is the kind it
is; how many of its types its own entries alone reach; the types it shares, with which modules and
where each is declared; each module it depends on, with the work it takes — `extract` a contract,
`invert` behind an interface, or a plain `reference` — the types and a place in the code that names
one; the modules it would be in a cycle with after that work; its entries, with file and line; and
the calls to its abstractions the walk could not resolve to one implementation (it took every one),
which make what it holds less certain.

## Phase 1: one host

Phase 2 needs one host. The kind of the solution decides what comes first:

| Kind | What | Phase 1 |
|---|---|---|
| `libraries` | No program. | Nothing to modularize: a modular monolith is an application. |
| `services` | Programs that load different sets of modules. A program whose only entry is its `Main` and that reaches only what another program reaches (a web app's migrator or seeder) is part of that one's application, not a service. | Reference FusionModules from each service, `convert --dry-run`, `convert` until exit 0, `join --host`, then `modularize` again. |
| `converted-services` | Services that are modules already. | `join --host`, then `modularize` again. |
| `one-host-with-modules` | One host and its modules. A program beside it that loads no module (a sample receiver, a worker) stays a process of its own, and a note names it. | Checks: each module the host references is loaded (as the inventory saw it run), and the host calls `ValidateModules` ([MOD0012](../rules/MOD0012.md)). |
| `one-host-without-modules` | One host, no module yet. | Nothing: phase 2 starts by introducing FusionModules. |

Until phase 1 is done, the variants are a preview on the solution as it is: no variant is chosen and
there are no steps, unless `--variant` asks for one.

Client programs (WPF, Windows Forms, MAUI, Blazor WebAssembly) are applications of their own: their
entries seed no module, and the report says how many it left out.

When the inventory probed two hosts or more, phase 1 previews what one host composing them would
say ([topology](inventory.md#previewing-a-topology)) and turns it into what `convert --dry-run`
should show: a marker for each collision, the settings key that `join` refuses with exit 2.
`convert --dry-run` checks it.

## Phase 2: the variants

**Functions.** An entry — an endpoint, a handler, a hosted service, a page (evaluate's
[Entries](evaluate.md)) — belongs to the function of its file (or folder, `--group-by folder`).
Entries that serve every feature — authentication, exception handlers, middleware, filters, HTTP
handlers — are the host's, and so is a function whose entries reach nothing outside their own files
(a redirect to the documentation, an error page).

**Modules.** A type one function reaches is that function's **vertical**; a type several reach is
**horizontal**, grouped by the project it is in (a **horizontal module** when it holds data or
entries, a **library** otherwise); a type that declares entries belongs to its entries' functions,
whoever else names it. What a vertical names of another vertical is contract work. In a layout as it
is, a module that holds feature entries is a vertical, even when another names it.

A type moves whole, so what a module names is what all the members of its types name, those no entry
reaches too (a method only an EF interceptor calls). Code that puts the application together is left
out: `Main`, and the methods given a service collection, the application or a builder of them. Its
calls go to the modules' classes.

**Variants.** The code as it is — by the modules the solution has (`now-modules`: a project with a
`ModuleBase` and the libraries only it uses, [as evaluate reads them](evaluate.md#the-modules-of-the-solution)),
by project (`now-projects`), by the projects' first folders
(`now-folders`), by the cut evaluate chose (`now-cut`) — the modules the projects draw
(`project-modules`, below), and the merges: `merge-k` after k merges
of two features of one program that share types no other feature reaches; `merge+overlap-k` goes on
from the last of them by the types they share at all; `merge+floor-k` goes on from it as well,
joining, again and again, the pair of verticals one of which is under the floor that shares the most
types — a vertical under the floor may join another under it, and one stays under it when every
join would go over the ceiling. No merge goes over the ceiling or across programs, and none joins
features whose entries are in different modules of the solution. When the merges come back to the
modules the solution has, the report says that there is nothing to propose. Variants that
come to one division are one row, under the first's name.

**The modules the projects draw.** `project-modules` is there when a program puts together two groups
of projects or more that are no modules yet, with entries of their own. A group is the projects of
one name less the layer it ends in: `Shop.Orders` of `Shop.Orders.Api`, `Shop.Orders.Infrastructure`
and `Shop.Orders.Application.Contracts`. Its root, the project no other of the group references, gets
the `ModuleBase`; the module is the root and the libraries only it uses, as for `now-modules`, so that
the solution reads the same once the steps are done. A group without entries is a module too when one of the
others, or several but not all, call it by a public project of its own (`Shop.Stocks.PublicApi`, `.Contracts`, `.IntegrationEvents`) and only the
program references the rest of it. Not a module:

- what every other group references past its contracts (a kernel), and what some do unless requests come to it;
- a group reached only through another group: it is part of that one's module;
- what services share: another program, one with requests of its own, references it and none of the others, or less than a quarter of the
  entries are in the groups and the rest in the programs;
- the layers of one application (`Shop.Infrastructure`, `Shop.Presentation`): they have one name less the layer.

No type moves, except those the others name of a module's own project, which go to the contracts as for
any variant. It is the variant the steps are for when none is asked, on the front or not. Once each
root has its `ModuleBase`, it is `now-modules` and the merges are proposed again.

**Axes.** Each variant is measured on five axes:

| Axis | Direction | Means |
|---|---|---|
| types moved | ↓ | work: the types not in their module's project |
| contract work (to extract + to invert) | ↓ | work: what verticals name of each other, and shared code that names a vertical |
| types in verticals | ↑ | goal |
| modules per entry, p95 | ↓ | goal: how many modules a request goes through |
| modules in cycles | ↓ | goal: the cycles the contract work leaves — a dependency whose every type is extracted or turned around is counted there |

A variant is **on the front** (●) when no other is as good on every axis and better on one. A
variant with a module over the ceiling is shown and is never on the front: one module of the whole
application is not modular, however well it scores. The Markdown shows the layouts as they are and
up to `--variants` points of the front, from large modules to small; `merge+overlap` only as the
last of them, as it merges through the core. The variant the steps are for is chosen from the whole
front, whatever `--variants` shows, and has its row even when it is not among them. When no merge
variant is within the ceiling and every module over it is the features' shared code, the report says
so: at this grouping the application is one module.

**A module's home** is a project that holds three in five of its types, the largest module first,
a horizontal module first in the project it is named after. A module the solution has is at home in
all its projects (`memberProjects`): a type in any of them is not left to move, and no step makes it a
module again. A library several modules share stays as it is. The host's code is never moved: it
stays where it is, in the program or in a library, and is not counted as left to move. A program is
the home of the libraries of its own that no module names; never of a module, unless it is one
already: a module in the host's project would be in every deployment. A type a step keeps where it
is (`stays`) is not left to move either: the last step leaves 0.

**History.** Git's history is a reference column, never an axis: the share of commits whose files
are all in one module, against the share if the same files were spread over modules of the same
sizes by chance. It is read with `git log` only — never `fetch` — over the whole repository the
input is in (the last 10 000 commits, renames not followed), for the files of the solution's code
wherever they are: a project given as the input has the history of its code, not of its folder. It
says nothing under 20 counted commits, in a shallow clone, outside a repository, or where git is not
installed. History written in the old layout
confirms the old layout: read it as a check that a variant is not worse, not as a score.

## Declared boundaries

With [`.fusionmodules/boundaries.json`](../boundaries.md) beside the solution (or `--boundaries
<file>`), two groups whose entries are in different declared modules are never merged; a proposed
module most of whose types are in one declared module is named after it; and a module whose types
lie in more than one says so in its reasons.

## Steps

Steps are given for one variant (`--variant`, or the first point of the front past the code as it
is; `project-modules` when it is there). First come the steps every module needs: a host or module
project on a framework FusionModules
does not target moves to `net8.0` (with the test projects that reference it); a host without the
package or `ValidateModules` gets them; and when anything outside a module names its types, the
contract library step moves them there (a library a run before made, `*.Contracts` or
`*.ModuleContracts`, is used, not made again). Then one step a module: libraries first, then
horizontal modules, then verticals, so that what a module names exists when it moves. Four things
change that order. The contract library follows the library steps whose projects its code names.
The dependencies of shared code on a vertical to turn around come before any step that moves one of
their types. A step that makes an existing project a module comes after the steps that move other
modules' types out of it, and after the step that makes a module of each project referencing it:
until then a plain library would use a module ([MOD0005](../rules/MOD0005.md)).

**What may be a contract.** Not an entity or an EF Core context: whose data it is — one owner and a
contract, a merge of the modules that name it, or a module of shared data — is a `decide`. Not an
entry (a controller, an endpoint): what names it is turned around. And only a type whose code —
base types, signatures, bodies — leads nowhere but to other contracts (which come along) and to
libraries the contracts may reference without a cycle. A horizontal module something of which is
named outside and cannot be a contract stays a library (`hold-…`, no module class; the table shows it
as a library, and when nothing moves into it and nothing changes in it, it has no step — the `hold-…`
decide is under "Yours to decide"); a vertical's such
type stays in its library (`stays`, `stays-…`). A type with nowhere to stay — in the host, or in a
project that becomes a module — goes to the contracts whole, with its public face, and the `decide`
says why. Migrations travel with their context. A registration class that moves with one module but
registers what others use too (MyWarehouse's repositories) moves with a `registrations-…` decide: keep
it for the host to register, or split it per module.

Each step lists its edits; `modularize.json` has every field of each:

| Edit | What |
|---|---|
| `framework` | The project's `TargetFramework` to raise, and the test projects that reference it. AutoMapper below 12.0.1, which builds on net8.0 and maps nothing at run time, is raised in this step (its `PackageVersion` where packages are managed centrally). |
| `validate`, `severity` | `ValidateModules()` on the host's builder; and where `.editorconfig` raises every diagnostic to error, `MOD0015` and `MOD0016` kept at `suggestion` — they are advice, and the steps leave them standing. |
| `move` (contracts step) | The contract library's types, moved to it in its own step, whole and public, with the packages they need and the libraries they name (`reference`); each project whose code names one references the library. The library is `<root namespace>.Contracts` (`.ModuleContracts` where that name is taken), a plain library the host and the modules reference. |
| `create-project`, `add-to-solution` | The new project — named as the solution names its projects, never as one there already or one another step creates (two modules of one name: the second takes its feature's name) — its SDK and framework (the contract library: the oldest of the projects that stay and reference it), its `AssemblyName` where the solution's projects set theirs each in its file, and the `dotnet sln add --include-references false` that puts it in the solution (the SDK otherwise adds its references again and may fail; or the `<Project Path="…" />` to add to a `.slnx` by hand). With a project as the input there is no solution to add to: the step says so. |
| `package` | FusionModules at the tool's version (a preview build names the release it follows), and the packages the moved code names (from `project.assets.json`: the direct reference that brings each assembly, not the assembly's own package; not what the shared framework has), with its version, or the `PackageVersion` to add where packages are managed centrally (a `Directory.Packages.props` in the project's folder or above it, and `ManagePackageVersionsCentrally` not turned off). A project not restored has no `project.assets.json`: the step says so in its `unknown`. |
| `module-class` | `Module.cs`, beside the project file: `[assembly: Microsoft.AspNetCore.Hosting.HostingStartup(typeof(<namespace>.Module))]` before the namespace, `ConfigureServices(IHostApplicationBuilder)`, `Configure(IApplicationBuilder)` with `app.UseEndpoints(…)` ([MOD0015](../rules/MOD0015.md)), `ConfigureAppConfiguration` for configuration sources. Each module's class has a namespace of its own. A module's `Configure` runs after the host's pipeline: `UseRouting`, `UseAuthentication` and `UseAuthorization` stay in the host. |
| `registration` | A call outside the module to an `Add…`, `Use…`, `Map…`, `Register…` or `Configure…` method of a type that arrives in it, or a registration of such a type that the top-level statements of a program make (`services.AddScoped<IStock, Stock>()`), made on the services, the configuration or the app: where it is, and where it goes by what it is made on — `ConfigureServices` (`builder.Services`), `ConfigureAppConfiguration` (the configuration) or `Configure`. It is deleted where it was. A method that calls the host's pipeline (`UseAuthentication`, `UseAuthorization`, …) leaves those calls in its place; one that extends `WebApplication` is made to extend `IApplicationBuilder`, one that extends `WebApplicationBuilder`, `HostApplicationBuilder`, `IHostBuilder` or `IWebHostBuilder` to work on the module's `IHostApplicationBuilder`; an argument internal to the host is replaced by its value. |
| `own-module` | A class that is a module by the solution's own interface (`IModule`, `ISubdomainModule`), which a loader finds by reflection: its bodies go into the module class, and it goes with them, or the module is registered twice. |
| `marker` | The lines where a host names a module's types only for their assembly: `typeof(X).Assembly`, a `typeof` in a list, the solution's own module class. They go; the scan they are for is the module's now. A type a host names this way alone is no contract. |
| `web-host` | A program on a generic host that references modules: it loads none until it is a web program. |
| `nameof` | `nameof(<namespace>)` in a host: the compiler counts every assembly with a type under it as used, and each module would fail MOD0004 there; the string is the same value. |
| `host-reference`, `activate` | The host's reference ([MOD0004](../rules/MOD0004.md): it names none of the module's types) and every place that sets `ASPNETCORE_HOSTINGSTARTUPASSEMBLIES`: launch settings, the deployment, `UseSetting`. |
| `move` | A file that moves whole, or a declaration that moves by its lines. Code no entry reaches (a validator, a migration, a registration class) moves with the module when every type of the solution it names is the module's, and so does such code of the same project only the moved code names; the other files of a partial type (a migration's Designer) go with it. A file moves once: whole when what moves of it is all it holds. A moved file keeps its path in the new project; two of one path from two projects each go under a folder named as its project (`path`). |
| `empty-project` | A project the step leaves with no code: `dotnet sln remove` it, and the `<ProjectReference>` to it in each project listed — or keep it, empty. |
| `stays` | A vertical's type that cannot be a contract and stays in its library, which the module references. |
| `namespace` | An extension method of a name the host calls, in a namespace the host imports, moves to the module's own: the compiler counts any such method as a candidate of the host's call, whatever its receiver, and MOD0004 then fails the host. |
| `reference` | The module's to the contract library, and to each project the moved code names that it does not reference yet. |
| `internals` | `InternalsVisibleTo` of the module's assembly in a project that stays, for its internal types the moved code names (CS0122). |
| `internal` | Every public type the module's assembly will hold after the step, the contracts aside ([MOD0001](../rules/MOD0001.md)). |
| `visibility` | Base types and interfaces of a moved type that stay outside (CS0060): of the types that move, not of those already in the module's project. |
| `scan` | An assembly scan of the source project (validators, handlers, mappings, configurations — of a type or of the types nested in it, as VSA's use cases hold their `Handler` and `Validator`) to repeat in the module's `ConfigureServices`, with `includeInternalTypes: true`: moved out, the types are not registered, and the build stays green. A scan by a method of the solution's that is private, or that reads `GetExportedTypes()` (no internal type), says how the module reaches it. None where the moved code already scans the assembly of a type that moves with it: a second scan registers each handler twice. |
| `mvc` | `AddApplicationPart` and `AllowInternalControllers` (with `using FusionModules;`) for a module with controllers ([MOD0011](../rules/MOD0011.md)). |
| `tests` | The test projects whose code names moved types: a reference, and `<InternalsVisibleTo Include="…" />` in the module's project file — and `DynamicProxyGenAssembly2` where the test project mocks (Moq, NSubstitute, FakeItEasy). |
| `test-host` | Each `WebApplicationFactory` or `TestServer` a test builds — named the module by `UseSetting(WebHostDefaults.HostingStartupAssembliesKey, …)` — and each host `Startup` it calls by hand (a `ConfigureServices` of a program's class, or of a class named `…Startup`, not an interface's method such as an entity configuration's `Configure`), which loads no module: the calls the module now makes are listed, to repeat after it ([MOD0012](../rules/MOD0012.md)). |
| `flag` | The checks that a module is enabled (`Modules:X:Enabled`) arriving with it, in the moved code or in the methods whose calls reach it: kept in the module class around what they guarded (in `Configure`, the configuration comes from `app.ApplicationServices`). A logger's or a trace source's `IsEnabled` is no such check. |
| `global-usings`, `ambiguity` | The source project's global usings, and simple names in two namespaces (CS0104). |

What the source cannot show — a scan of an assembly it does not name, registrations by reflection
or configuration — is the step's `unknown`, for the checks to catch. Each step ends with its
verification, said once above the steps when it is the same for each: the build (no MOD diagnostic and no warning it did not have before — not `-warnaserror`: a solution often has warnings of its own), an inventory compared with the one before (the
endpoints that must still be there are listed), the tests, and `modularize --variant <id>` again,
which should measure the types left to move that the step says; it repeats the run's own options
(`--host`, `--ceiling`, `--floor`, `--group-by`, the inventory), so that it makes the same variants.

Code no entry reaches that names an entry a step moves, and does not travel with it (VSA's
`SchedulingEndpoints`, which maps the use cases' endpoints), does not compile where it stays once the
entry moves: the step has an `entry-…` decide for it.

## Exit codes

| Code | When |
|---|---|
| 0 | The report is written — "not read" (a plan of the projects that could be), "nothing to propose" and "the hosts will not merge" (topology's findings) are lines of it. |
| 4 | Nothing is written: the command line or its input is wrong, as for evaluate ([evaluate.md](evaluate.md)). |

## Known limits

- A type no entry reaches is in no module: a validator only an assembly scan finds stays where it
  is unless the code that uses it names it. evaluate's Known limits ([evaluate.md](evaluate.md#known-limits))
  apply to everything the construction stands on.
- The proposed names come from the common namespace of a module's types: confirm them.
- Contracts are named, not designed: each moves whole, and which form it takes later (an interface,
  a message) is yours.
- The steps are checked by their verification, not by the tool: a deviation from what a step
  predicts is a stop, not a fix-and-go-on.

What [experiment A](../experiments/eshop.md#a-the-boundaries-modularize-finds) showed on a migration of seven services:
- **It splits finer than a team does.** Its modules stay inside the services' boundaries (no
  proposed module crosses two services at the starting commit), but each service comes out as two
  to five modules — the entries of one folder or file, with the libraries they share — and the
  merges stop at 24 modules or more where the manual migration has seven. Modules of one service
  are read as one candidate, merged by hand.
- **A boundary the calls do not demand is not proposed.** Code that only one module's entries reach
  goes with that module: a payment service, called only by the order worker through a
  contract, is proposed inside the worker's module; the checkout pages and Ordering's API, which
  only they call, are one vertical. A boundary kept for another reason — a gateway, an owner, a
  deployment — is the code as it is, or a declared one (0.11).
- **Every program is a service to join.** A program meant to stay its own process (a
  demo client) is in phase 1 all the same; leave it out of `join` by hand.
- **What the code as it is gets right, it says.** At the joined stages of the manual migration no
  variant built from the features was on the front: the seven modules were as good as any on every
  axis.
