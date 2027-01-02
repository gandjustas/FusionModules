# Boundaries — evaluate

For the monolith → modules direction. Services that are to be merged already have boundaries, and
the question there is what collides ([Assess](assess.md)). A monolith's question is where the
boundaries are, and that one can be measured before anybody argues about it.

`dotnet modules evaluate`, described in full in the repository's `docs/reference/evaluate.md`, says how
coupled and how cohesive the code is as it is laid out now, along the calls that run from the
entries — by project, folder, file and type — and the cut of that tree with the most cohesive
links. It reads; it changes no file of the solution. It is a **preview**: the numbers are the
numbers for the inventory they were taken with, and the repository's Known limits (the end of
`docs/reference/evaluate.md`) say what they do not prove.

`evaluate` measures the structure of the code; `dotnet modules topology` checks whether hosts can
merge. Do not use one for the other's question.

To keep the structure from getting worse while the work goes on, from the first day and before there is any module:

```bash
dotnet modules baseline create <solution>   # the present state is the norm; commit .fusionmodules
dotnet modules check <solution>             # 0 passed, 1 worse, 4 not compared
```

With fewer than two modules it compares the projects, later the modules. Renewing the baseline accepts what has changed:
the user decides that, not a red check.

## Measure first

```bash
dotnet modules evaluate <solution> -o fusion-modules/steps/00-main --label main
```

It reads the source: nothing is built or started. The entries are those the source shows, and an
interface call goes to every implementation. When its first finding is that most of the code is
reached by no entry, add `--probe`: it builds and starts the hosts, and everything
[Assess](assess.md) says about making them start applies (`--environment`, `--env`,
`--launch-profile`). A host that does not start stops it, with the reason; fix that, or — said in the
assessment — measure with `--allow-partial-inventory`. Compare steps taken the same way only.

Exit codes: **0**, the report is written — also when some projects could not be read,
and then the report's Notes say which: read them, the code of those projects is not in the numbers.
**4**, nothing written: a wrong command line, an inventory that is not complete, or no project
that could be read, or none whose code an entry reaches (the first error lines are printed). With
an inventory taken in the same run the solution's `bin` and `obj` are what the inventory left; the
analysis's own restore goes into the tool's work directory, without NuGet's audit.

What to read in `evaluate.md`, in this order:

1. **Entries.** If an endpoint, a worker or a consumer you know of is not counted, the walk does
   not start there, and everything behind it is "not reached". Find out why before reading on.
2. **The projects' level against the cut.** The projects are the boundaries the code has; the cut
   is the best the folders and files it has could give. A cut much better than the projects says
   the modules are already there as folders. A cut that is the whole project says they are not.
3. **Kept whole.** The nodes whose parts use each other in a cycle. One `DbContext` with every
   feature's entities, used by every feature, is the usual one — and the reason a monolith's cut
   is so often the monolith. That is what [Data](data.md) undoes.
4. **Types whose methods fall into several groups.** The classes that are two classes.
5. **Not reached.** Wiring and dead code. Dead code is not migrated; say what you found and ask.
6. **The footprint of the entries, the propagation cost and the share of links through contracts.**
   Numbers, not verdicts: how many modules the code behind an entry is in, the share of pairs of
   types in which one depends on the other, and how much of what runs between modules goes to an
   interface or an abstract class. They are structure, a lower bound for what a change reaches
   (what changes together in the history is not in them), and the docs give no threshold: compare
   them with the earlier evaluation, and say what moved. Where a node is kept whole, the links
   that hold its cycle are a set found greedily, not the lightest there is.
7. **The radius of a change and the use of the project references.** Two more numbers, shown and
   never a criterion: how many projects a change to one project rebuilds (over the references
   between projects — not the propagation cost, which is over the types the entries reach) and
   how near the tests are; and, for each reference, how many of the types of the dependency its
   dependent names. A reference that names no type, or a tenth of them (`--underused-below`), is
   where to look for a dependency that is wider than its use. What the walk does not read —
   reflection, assembly scanning, a type only `var` carries — counts as unused. Generated code is read: a
   mapper a source generator writes is measured like the code that calls it, and the report tells it
   from the code written by hand. How the methods of a type hold together (and the cohesion of every
   level above it) is counted over the methods written by hand: a class whose only methods a
   generator gave it is a type without methods.
   The same two ideas are shown over the modules of each level of the tree and of the cut (`Radius and
   contract by level`): how many modules a change to a module reaches, at which distance, how near a
   test is, and how many of a module's types the others name. Shown, never a criterion.

## What the walk starts from, for each kind of project

The entries are where the application is entered, and which they are depends on what the solution
is — the report's Entries section says where each kind came from:

- **A web or worker host**: what the inventory and the source say it maps and starts — endpoints,
  hubs, consumers, hosted services. Its `Main` is wiring.
- **A console program or a client application** (WPF, Windows Forms, MAUI, Blazor WebAssembly):
  its `Main`, always; a client also the methods that look like an event's handler. What markup
  wires to a control is not in the code that was read: expect most of a client to be "not reached",
  and say so rather than read it as dead code.
- **Azure Functions**: the methods with `[Function]` or `[FunctionName]`.
- **A solution of libraries**: the open members of the libraries nothing else in the solution
  references and that are packable (`IsPackable`, as MSBuild evaluates it); the report names them,
  and names the unreferenced libraries that are not packable, which are read but have no entry of
  their own. A library the others reference is measured through what those reach. A solution of
  nothing but libraries that are not packable has no entry: the report says so, and everything is
  "not reached".
- **Not C#, or not probed**: an F# or Visual Basic project is a line in the notes and is not in
  the numbers; a .NET Framework host (or an old `netcoreapp`) is read from its source alone, and
  the notes say so.

## Then decide where the boundaries are

`evaluate` measures; `dotnet modules modularize` (preview; the repository's `docs/reference/modularize.md`)
proposes. It builds modules from the features the entries serve — a type one feature reaches is
that feature's vertical, a type several reach is shared — and shows the variants on a front, from
the code as it is to small modules, on five axes: types to move, contract work, the share of types
in verticals, modules per entry, modules in cycles. Git's history is a reference column, never an
axis. Phase 1 is the way to one host; then the steps to the variant chosen, each with its edits and
its verification. It writes nothing into the solution.

```bash
dotnet modules modularize <solution> -o fusion-modules/plan
```

The variant is the user's to choose, and so is everything under "Yours to decide": the host's
name, the owner of an entity two verticals reach, the form of each contract. Module names become
`HOSTINGSTARTUPASSEMBLIES` values: the proposed ones come from namespaces and go to the user as
questions. Ask in the batch at the end of Phase 0, with the table of variants beside the evaluation.
`/fusion-modules:modularize` shows the table, waits for the choice and makes the steps one at a
time.

What the evaluation still gives to ask with, beside the variants:

- every class whose methods fall into groups: a split is a design decision somebody will have to
  live with;
- every dependency that would have to be inverted to open a cycle: an interface or an event, and
  an event changes delivery semantics, which is never decided silently ([Transports](transport.md));
- everything "not reached": reflection and serializers reach what calls do not, so check first.

Do not invent modules the measures do not see; one feature is one module.

## Mechanical modules first

Do not start with moving code. Start with what changes nothing:

1. The package, `UseRouting()`, and MOD0015's fix: the program's own registrations and maps move
   into a module of the same project, the host works as before ([Modules](modules.md)).
2. `evaluate` again. Nothing should have changed but the place of the wiring.
3. Then the steps the user has agreed, each one small enough to build after: the projects, the
   context's sets to their entities ([Data](data.md)), the classes to split, MOD0001's repairs,
   the moves, the inversions, and last the modules themselves.

## Evaluate every step

After each step that builds:

```bash
dotnet modules evaluate <solution> -o fusion-modules/steps/02-orders-out --label "orders out" \
    --compare fusion-modules/steps/01-module
```

Name the directories so that their order is the steps' order. `--compare` says what the step did:
the projects' level and the cut before and now, the projects and modules that came and went, the
cycles that opened or closed.

What a good step looks like: the projects' level moves toward the cut — more of the links inside
projects whose methods hold together — and no cycle appears between projects. What a bad one looks
like: coupling up and cohesive links down, or a node newly "kept whole". Stop and look before the
next step, not after three more.

This is beside the gates of [Verification](verify.md), not instead of them: the measures say the
structure is better, the route inventory and the smoke tests say the application is the same.

## Then keep them

Once the modules are there, `dotnet modules check` (the repository's `docs/check.md`) keeps
them from drifting. It takes them from the code: a project with a `ModuleBase` and the libraries only
it uses; there is nothing to declare. `baseline create` writes them and their dependencies to
`.fusionmodules/baseline.json`, which is committed, and the check runs on every pull request: exit 1 on
a dependency that makes or grows a cycle, with the file and line that made it.

```bash
dotnet modules baseline create <solution>
dotnet modules check <solution>
```

It also reports, without failing, a library of one module that another module starts to use. Read what
the library holds before you call it fine: contracts and helpers are made to be shared; a module's
entities, `DbContext` or rules are not, and the other module should ask for them through a contract.

Offer it when the last step is done. Add a rule to `.fusionmodules/check.json` (`forbid`, `from` and `to`
globs over module names, each with its `why`) only for a pair the user said must stay apart: most new
dependencies are visible in the pull request, and a rule for each is noise. Make the baseline again only
when the user means the architecture to change.

Two cases need the modules written down, in `.fusionmodules/boundaries.json` (the repository's
`docs/boundaries.md`): several modules inside one project, and a solution with no `ModuleBase` yet. Do not
propose the file otherwise.

## Limits to keep in mind

- C# only, and calls only: what reflection reaches is not a link.
- An interface call goes where the container sends it only when the inventory is there.
- Two structures with close scores are both reasonable, and the choice between them is the user's:
  the measures do not know which boundary is there for a team, a release cadence or a compliance
  scope.
