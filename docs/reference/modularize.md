# `dotnet modules modularize`: reference

> Every option, rule and limit, to look things up in. For what the command does and how to use it,
> read [modularize](../modularize.md).

`modularize` reads what [`evaluate`](evaluate.md) reads, builds modules from the features the code serves, shows
the ways to divide the solution, and gives the steps to one of them, each with what to check after it. It writes
nothing into the solution.

- [Input](#input) and options, [exit codes](#exit-codes), [the report](#the-report).
- [Phase 1](#phase-1-one-host): several services become one host first. [Phase 2](#phase-2-the-variants): how the
  variants are made, measured and chosen.
- [Steps](#steps): what a step contains. [Known limits](#known-limits).

## Input

As [evaluate's](evaluate.md#input): a solution, a project or a directory, read from its source; `--probe` starts the hosts
too, and `--inventory <file>` takes an inventory made before. The input and inventory options are
[evaluate's](evaluate.md#options) as well.

| Option | What | Default |
|---|---|---|
| `-o`, `--output <file\|dir>`, `--format md\|json\|html` | A file for one format, or a directory; a format without `-o` goes whole to standard output. | `modularize.md` and `.json` in `.fusionmodules/reports`, which git ignores; the summary on the console |
| `--variant <id>` | The variant to give the steps for. | [chosen](#the-front) |
| `--variants <n>` | How many variants the Markdown shows; the JSON has all. | 6 |
| `--group-by file\|folder` | What makes one feature: the entries of a file, or of a folder. | `file` |
| `--ceiling <n\|share>` | The most types a module may hold: a number or a share (`0.5`, `50%`). | half the types the entries reach |
| `--floor <n>` | A feature's module under this many types is too small. | 3 |
| `--host <project>` | The host phase 1 joins into. | `<Solution>.Host` |
| `--no-history` | Do not read git's history. | read it |
| `--label <text>` | A name for the report. | — |

## Exit codes

| Code | When |
|---|---|
| 0 | The report is written. "Nothing to propose" and "not read" are lines of it. |
| 4 | Nothing is written: the command line or its input is wrong, [as for evaluate](evaluate.md#exit-codes). |

## The report

It opens with a summary: the size, whether phase 1 comes first, the variant proposed, what is yours to decide, and the first
step. JSON is `"kind": "modularize"`, `"schemaVersion": 2`, [schema](../../schemas/modularize.schema.json). HTML is one page
that loads nothing from the network.

**Every module explains itself**: why it is one, the types it shares and with whom, each module it depends on with the work that
takes (`extract` a contract, `invert` behind an interface, or a plain `reference`) and a place in the code, the cycles left
after that work, and its entries.

## Phase 1: one host

| The solution | What comes first |
|---|---|
| `libraries`: no program | Nothing to modularize. |
| `services`: programs that do different things | Reference FusionModules, [`convert`](convert.md), [`join`](join.md), then `modularize` again. |
| `converted-services`: services that are modules | `join`, then `modularize` again. |
| `one-host-with-modules` | Checks that the host loads its modules and calls `ValidateModules` ([MOD0012](../rules/MOD0012.md)). |
| `one-host-without-modules` | Nothing. |

A program whose only entry is its `Main` and that reaches only what another one reaches (a migrator, a seeder) is part of
that one's application. Client programs are applications of their own and seed no module.

Until phase 1 is done, the variants are a preview without steps, unless `--variant` asks for one. With `--probe` and
two hosts or more, phase 1 also says [what they would collide on](inventory.md#previewing-a-topology).

## Phase 2: the variants

**From features to modules.** An [entry](evaluate.md#entries) belongs to the feature of its file. Then:

- what one feature alone reaches is that feature's **vertical**;
- what several reach is **horizontal**, by the project it is in: a module when it holds data or entries, a **library**
  otherwise;
- entries that serve every feature (authentication, filters, middleware) are the host's, and so is the code that puts the
  application together: `Main` and the methods given a service collection or a builder.

A type moves whole, so a module names whatever any member of its types names.

| Variant | |
|---|---|
| `now-modules` | The modules the solution has, [as evaluate reads them](evaluate.md#the-modules-of-the-solution) |
| `now-projects`, `now-folders`, `now-cut` | The code as it is: by project, by first folder, by the cut evaluate chose |
| `project-modules` | The modules [the projects draw](#the-modules-the-projects-draw) |
| `merge-k` | The features after k merges of two that share types no other reaches |
| `merge+overlap-k` | Further, by the types they share at all |
| `merge+floor-k` | Further, joining those under `--floor` |

No merge goes over the ceiling, across programs, or across modules the solution has or that are
[declared](../boundaries.md). Variants that come to one division are one row.

### The modules the projects draw

`project-modules` is there when one program puts together two groups of projects or more, with entries of their own, that are no
modules yet. A group is the projects of one name less the layer it ends in: `Shop.Orders` of `Shop.Orders.Api` and
`Shop.Orders.Infrastructure`. The project no other of the group references gets the `ModuleBase`. A group without entries
is a module when others call it by a public project of its own (`.PublicApi`, `.Contracts`, `.IntegrationEvents`).

Not a module: a kernel every group references, a group only one other reaches, what several services share, the layers of one
application (`Shop.Infrastructure`, `Shop.Presentation`).

No type moves, but for those others name of a module's own project: they go to the contracts.

### The front

| Axis | Better | |
|---|---|---|
| Types moved | lower | The work: types not in their module's project |
| Contract work | lower | The work: what verticals name of each other, and shared code that names a vertical |
| Types in verticals | higher | How much belongs to one feature |
| Modules per entry, p95 | lower | How many modules a request goes through |
| Modules in cycles | lower | The cycles left after the contract work |

A variant is **on the front** (●) when no other is as good on every axis and better on one. One with a module over the ceiling
never is. Steps are for `project-modules` when it is there, else for the first variant of the front past the code as it is.

A module's home is a project that holds three in five of its types. The host's code is never moved.

**History** is a column for reference: the share of commits whose files are all in one module, against the same by chance. It is
read with `git log` alone, from 20 commits up. History written in the old layout favours the old layout.

## Steps

First what every module needs: frameworks below `net8.0`, FusionModules in the host, and one library for the contracts. Then
one step a module, so that what a module names exists when it moves: libraries, horizontal modules, verticals.

**A contract** is a type whose code leads nowhere but to other contracts. An entity, a `DbContext` and an entry cannot be
one: whose they are is a `decide`, listed under "Yours to decide". A vertical's type that cannot be a contract stays where it is
(`stays`), and a horizontal module that has one stays a library (`hold-…`).

Each step lists its edits:

| Edit | What |
|---|---|
| `framework`, `package`, `create-project`, `add-to-solution`, `empty-project` | Projects: what to raise, add, make and take out, with the commands |
| `move`, `namespace` | Files that move whole, and declarations that move by their lines. Code no entry reaches moves along when all it names is the module's |
| `module-class` | `Module.cs`, with what goes into its methods ([MOD0015](../rules/MOD0015.md)) |
| `registration`, `scan`, `mvc`, `flag`, `own-module` | The host's calls that become the module's: `Add…`, `Use…`, `Map…`; assembly scans to repeat; controllers ([MOD0011](../rules/MOD0011.md)); checks that the module is enabled; a module class of the solution's own kind |
| `host-reference`, `activate`, `web-host`, `validate`, `severity` | The host: its reference ([MOD0004](../rules/MOD0004.md)), every place that names the modules to load, `ValidateModules()` |
| `marker`, `nameof` | Lines where the host names a module's types only for their assembly |
| `reference`, `internals`, `internal`, `visibility` | What the module references, and which types become internal ([MOD0001](../rules/MOD0001.md)) |
| `tests`, `test-host` | Test projects that name moved types, and hosts that tests build by hand |
| `global-usings`, `ambiguity` | Usings to bring along, and names that are in two namespaces |
| `stays` | Types that stay in a library the module references |

What the source cannot show is the step's `unknown`: a project not restored, an assembly scanned by a name it does not have.

**Each step ends with a check**: the build without new diagnostics, an inventory that has the same endpoints, the tests, and
`modularize --variant <id>` again, which should give the number of types left to move that the step names. If it does not, stop
and look.

## Known limits

- Evaluate's [limits](evaluate.md#known-limits) apply: what only reflection or a scan finds is in no module.
- **It splits finer than a team does.** Read the modules of one service as one candidate.
- **It sees calls, not reasons.** A module kept apart for its owner or its deployment is not proposed:
  [declare it](../boundaries.md).
- **Every program is a service to join.** Leave a program that should stay a process of its own out by hand.
- Names are suggestions, from the common namespace of a module's types. Contracts are named, not designed.
- The steps are checked by you, with the check each ends with, not by the tool.
