# `dotnet modules evaluate`: reference

> Every option, rule and limit, to look things up in. For what the command does and how to use it,
> read [evaluate](../evaluate.md).

How coupled and how cohesive is the code, as it is laid out now? `evaluate` measures it along the
calls that actually run, starting from where requests, messages and timers come in — by project,
folder, file and type — and finds the cut of that tree with the most cohesive links. It is what a
monolith is measured with before it is split into modules, and after every step of the split.

```bash
dotnet modules evaluate path/to/Shop.slnx -o evaluation
dotnet modules evaluate path/to/Shop.slnx -o steps/01-orders --label "orders out" --compare steps/00-main
```

`evaluate` measures the structure of the code; [`topology`](inventory.md#previewing-a-topology)
checks whether hosts can merge. They answer different questions and do not share inputs: one reads
the source, the other an inventory.

> **Preview.** `evaluate` has been run on open solutions, with an inventory of every
> host, a partial one and none, and give the same report run after run (the Markdown byte for byte,
> the JSON but for `generatedAtUtc`). What the numbers do not promise is listed in
> [Known limits](#known-limits); read it before you take a number for a fact about a solution.

## Input

`evaluate` takes [an inventory](inventory.md) first — the same path and the same options: a
solution, a project, or a directory that holds one — and then reads the source.

**The projects it reads** are the solution's startup projects — its hosts, its console programs
and its client applications (WPF, Windows Forms, MAUI, Blazor WebAssembly) — with the projects they
reference, transitively, and the libraries nothing else in the solution references (below; read all,
entered only when packable). A
solution with no startup project (libraries only) is read whole. A project in another language
(F#, Visual Basic) is not read, and a note says so. Left out, and each one said in the report's notes:

- test projects (`--include-tests` reads them; a solution of nothing but tests is exit 4, and the
  message names the option);
- benchmarks and load tests: executables that reference BenchmarkDotNet or NBomber;
- Aspire app hosts.

`--include <glob>` and `--exclude <glob>` narrow that further, by project name or path.

**The inventory decides two things.** Where the application is entered — an endpoint's handler, a
hosted service — beyond what the source says; and where a call to an interface goes: to what the
container registers for the service, rather than to every implementation in the solution.
`evaluate` therefore wants every host's inventory:

| Host's inventory | What `evaluate` does |
|---|---|
| `started` | Uses it: *complete*. |
| `built` or `timeout`, with the registrations | Uses it, and says the inventory is *partial*: the registrations were captured when the host was built, and the endpoints are those mapped by then. |
| `skipped`: a program with no host | Enters the program at `Main`. So it does a console program that built its host and returned — a migration, a seeder. |
| did not build, `failed`, not probed | Stops, and says which host and why. |
| can not be probed for its platform: .NET Framework, or `netcoreapp3.1` to `net7.0` that did not start on the newer runtime | Is not an error and does not make the inventory partial: state `platform`, a note says why, and the entries are what the source says. |

A library or a client application has no host in the inventory, and an `--inventory` file without
one for it is not an error. `--no-inventory` takes none for any project.

When nothing in the code is an entry at all, every program is entered at `Main`.

Three options change that:

- `--allow-partial-inventory` measures though a host did not build or start. The report says so,
  and the next evaluation, taken the same way, is the one to compare it with.
- `--no-inventory` takes no inventory at all: no build and no probe. The entries are what the
  source says, and a call to an interface goes to every implementation.
- `--inventory <file>` uses an inventory taken before instead of taking one.

To make a host start, give it what the inventory would: `--environment`, `--env`,
`--launch-profile` ([inventory.md](inventory.md)).

## How the source is read

Nothing is compiled, and nothing has to have been built — only restored, for the packages.

1. MSBuild runs each project's `Compile` target with the compiler switched off and hands back the
   command line it would have given `csc` (`ProvideCommandLineArgs`, the way an IDE's design-time
   build asks).
   - **The restore.** With an inventory taken in the same run the projects have been restored and
     built already, **in the solution's own tree** — `bin` and `obj` are what the inventory left, as
     `inventory` leaves them, not something `evaluate` adds. With `--inventory <file>`,
     `--no-inventory` or `--static` there is no such build, and `evaluate` restores by itself:
     into the tool's work directory (`--work-dir`), through MSBuild's artifacts output, so that it
     writes nothing into the solution's tree of its own. `--no-restore` skips that, for a solution
     restored already.
   - **No NuGet audit.** That restore, and the read of the compiler's arguments, run with
     `NuGetAudit=false`: what is measured is the code, and a vulnerability warning (or a failure to
     reach the vulnerability feed) is no reason for a restore to fail. The inventory's own restore
     and builds are unchanged and audit as the solution says.
2. Roslyn's own command-line parser turns that into source files, references and options.
3. A reference to another project of the set becomes a reference to that project's compilation,
   so a call into it lands on its source.
4. The project's source generators run, as the compiler would run them: what they declare — a
   Razor component's class, FusionModules' `ValidateModules`, a logger's methods — is code the
   project's own source calls, and without it those calls would resolve to nothing. A generator
   that is itself a project of the solution exists only once the solution is built, which the
   inventory does; with `--no-inventory` it is compiled from the source that was read and written
   into the work directory, never into the solution's tree. A generator that does not load or
   compile is skipped, and the report's notes say so: one line for each generator, with the projects
   that use it. The SDK's own generators (Razor, ASP.NET Core) are built for the SDK's compiler, and
   load when the tool's is at least as new (the tool reads with Roslyn 5.12, which SDK 11.0.1xx's Razor
   needs); for a newer SDK the note names the version the generator wants and the one the tool has.

Generated code — what a generator writes, `obj/`, `*.g.cs`, `*.designer.cs`, files marked
`<auto-generated>` — is code like the rest: it is in the graph, a mapper a generator writes is
reached from the code that calls it, and what it calls is reached through it, and it is measured with the
rest. What the report sets apart is what it *lists*. A type is **generated** when every file it is declared in is: a type with a
part written by hand is the author's, and is in that part's file. The generated types are not listed among
*Not reached* nor among the types whose methods fall into several groups: they are counted, by project, in
a line under each ("Not listed: 201 generated type(s) — …"), since they are not wiring or dead code of the
author's to read through, nor a type to split. `unreachedGenerated` and `splitTypesGenerated` of the JSON say the same.
A file marked `<auto-generated>` in the solution's own tree (the classes `protoc` writes into `Protos/`) is
generated by that mark, the one the compiler and the IDE's analyzers go by; it stays in the folder it is in.

What a generator writes is placed like the compiler's `EmitCompilerGeneratedFiles` names it
(`Host/obj/generated/<generator's assembly>/<generator>/<file>.g.cs`) but as one file: a hint name may have folders of its
own (a Razor page's path), and a generator's output would be a forest of folders deeper than the project's; the folders of the
hint name are dots in the file's name (`Host/obj/generated/<assembly>.<generator>.<folders and file>.g.cs`). A file the build
writes into its intermediate directory is `Host/obj/<file>`, wherever that directory is (in the
solution's tree, or in the work directory when the tool restores for itself), so the two modes
name it alike. The verbose log says how many generated files there were.

**A Razor component or view is at its `.razor` (`.cshtml`) file**, in the folders the author put it in, and is not
generated: it is what the author wrote, in the generator's words. The generator says which file it read: the
`#pragma checksum "<file>"` it writes first in `X_razor.g.cs` (and, for a hint name, the declaration `X_razor.decl.g.cs`
goes with the file of the same name, which has none). A file the pragma names outside the project — the views of a package —
has no author's file here, and stays generated. A component has no line (an entry's `Where` is the file), since the line of
the generated file is not one of the `.razor`; a type the generator writes for its own use in a component's file (`__Blazor…`) is generated. Not measured, because they are not the project's code:
EF migrations and the model snapshot, the compiler's embedded attributes, and the stand-ins for
the framework — an internal type of `System.*` that a generator or the project itself carries
for a target that lacks it (`IsExternalInit`, the regex generator's helpers).

There is no `MSBuildWorkspace` and no MSBuild in the tool's process: the tool starts
`dotnet msbuild`, as `inventory` does, so the solution's own SDK (`global.json`) evaluates it.

## Entries

From the inventory:

- endpoint handlers — a controller's action, a minimal API's delegate, a hub, a gRPC service, a
  component;
- the application's hosted services.

From the source, whatever the project kind:

- **`main`** — the `Main` of every console program and client application in the solution, whatever
  else is an entry; a host that runs is entered at what it maps and starts, and its `Main` is
  wiring;
- **`public-api`** — the open members that have code, of the open types, of each library that no
  other project of the solution references (tests do not count) **and that is packable**: what a library
  offers to whoever uses it, in a solution that has no program for it. Packable is the property MSBuild
  evaluates, `IsPackable` (true of a library unless the project says not, whatever file says it), not the text of the
  project. A type with no such member (a contract, a record) is an entry itself. The report names those
  libraries. A library that nothing uses and that is not packable is not shipped, and offers nothing: it is read,
  has no entry of its own, and what no other entry reaches is under *Not reached*; a note and `entries.notPackable` of the
  JSON name it. A solution with no program and no packable library has no entry at all: the report says
  "None: nothing in the code is entered" and why, and lists the code as not reached; it is not an error;
- **`ui-handler`** — in a client application, an instance method `(object, <EventArgs>)` that
  returns nothing or a `Task`: what a control's event calls. What XAML or a designer file wires to
  a control, and the generated `InitializeComponent`, are not in the code that was read;
- **`function`** — a method with `[Function]` (isolated worker) or `[FunctionName]` (in-process),
  static or not: the Functions host calls it from its trigger.

When a rule other than the inventory's gives entries, the report's Entries section says which, and
counts the entries by project.

Besides:

- minimal API handlers: a lambda passed to `MapX` is a node of its own, apart from the method that
  maps it — `Main` is wiring, the lambda is a feature;
- controller actions, hub methods, Razor page handlers (a page with no handler of its own is an entry itself), gRPC services,
  routable components;
- the handler of a FastEndpoints endpoint; a method with Wolverine's `[WolverineGet]` and the like, and its
  message handlers (`…Handler`, `…Consumer`); a Quartz job; a method with CAP's `[CapSubscribe]`;
- hosted services, and event handlers: MediatR's notifications, MassTransit's consumers,
  NServiceBus' handlers, and `I…EventHandler<T>`;
- middleware, filters, authentication and exception handlers, HTTP message handlers.

An inventory entry is marked on the node of the assembly that owns it: two programs both have a
`Program`. What the source has no node for — the framework's own health check, mostly — is listed
in the report.

## The walk

The graph has one node per member: a method, a constructor, a property, a field, an event. A
primary constructor's captured parameter is a field. A link goes from a member to:

- another member: a call, a property or a field read or written, a construction, a user-defined
  operator, an attribute;
- a type: a variable's, a parameter's, a return's, a cast, a pattern, a generic argument, `typeof`.
  Not the type a `new` constructs (that is the constructor), and not the type written before a
  member (`Type.Member`, `Namespace.Type.Member`: that is the member).

From the entries, every link out of a member that is reached is counted.

- **Interface and override calls.** A call to an interface, abstract or virtual member goes on to
  its implementations: those the container registers for the service when the inventory knows
  them, otherwise every one in the solution. Each counts as a link from the implementation to the
  member, the way the code depends.
- **Construction.** A type whose instance member is reached has been constructed — by `new`, the
  container or the framework. Its constructors, its initializers and the framework's callbacks on
  it (a `DbContext`'s `OnModelCreating`) are then reached as well.
- **Mediator requests.** Code that names a request reaches its handler (`IRequestHandler`,
  `ICommandHandler`, `IQueryHandler`).
- **Events.** Publishing an event does not reach its handlers: an event's handler is an entry of
  its own, which is what lets two modules talk through it.
- **Not reached.** Wiring (`Program`, registrations) and dead code. They are listed, not measured; the generated ones are counted, not listed.

## The forest and its metrics

The links are summed over a tree for each project: project → folders → file → type. Every node is
a candidate module, and each one is measured.

- **Nested types** belong to their container.
- **A file the project compiles from elsewhere** (`<Compile Include="..\Shared\X.cs" Link="…">`)
  is where the project shows it, under its link's folders.
- **A type without methods** — a DTO, an enum, an options class — is part of the one type with
  methods in its project that has more than half of its links. On its own it would add nothing to
  a module's cohesion, and a cut would leave it a module of one type. Two exceptions stay where
  they are: a contract (an interface, an abstract class, an event's message), which keeps its
  users and its implementations apart; and a type many use about equally.
  The methods are the author's, as in the [cohesion](#cohesion): a class by hand whose only methods a
  generator gave it (a `JsonSerializerContext`) is a type without methods, and is part of the type that
  uses it.

### Cohesion

As Aivosto defines a class's cohesion, over the members the entries reach.

- **Methods** are methods, operators, mapped handlers, and properties or events written with code.
  Constructors and empty methods are not methods.
- **State** is fields, auto-properties, field-like events and captured parameters. In a module
  larger than a type, its constructors and types connect methods as well: two methods that build
  or name the same entity belong together.

| Metric | Meaning |
|---|---|
| LCOM4 | The groups of methods held together by shared state or by a call inside the module. 1 is cohesive; 2 or more means the module could be split into that many; 0 means it has no methods. |
| TCC | The share of pairs of visible methods directly connected: their call trees inside the module reach common state. |
| LCC | The same, connected directly or through other methods. |

A type's visible methods are those not private, and those that implement an interface's member or
override one. A file's, a folder's or a project's are those used from outside it — called from
there, or resolved from a contract of the module that is called from there — plus its entries. A
call leaving the module is not followed; a call to an abstract member inside it goes on to the
implementations the walk resolved it to.

**A class by hand that a generator gave members to.** A type with a part written by hand and a part
generated (a `JsonSerializerContext`, a view model with `[ObservableProperty]` or `[RelayCommand]`) is
measured *as a type* by the methods its author wrote. A member is the author's by the file it is declared in, and a
generated file is the one the [generated code](#how-the-source-is-read) paragraph names; a partial property
whose implementation a generator writes is the generator's. A generated member is in the graph and a
link goes through it, but it is not counted among the methods and is not visible by itself:

- two of the author's methods that call or read the same generated member are held together by it, as by state
  (both read the `[ObservableProperty]` property), and one that calls a generated member goes on to what that calls;
- a private method of the author's that a visible generated member calls (the `XCommand` of `[RelayCommand]`)
  is visible as the command is;
- a type left with no method of its own has no LCOM4 (0) and is not among the types whose methods fall into several groups.

A type a generator wrote whole is measured as it is written. The same goes **above a type** — a file, a folder, a
project, a module of the cut: the author's methods are counted there too, so a file has the methods of the types in it. A module
left with none of its own (a context's file) has a cohesion of nothing, and is not in the mean of TCC and LCC of a level
(see [Coupling](#coupling)); its links stay in the coupling and in the share of cohesive links.

### Coupling

Martin's metrics, in types:

| Metric | Meaning |
|---|---|
| Ca | The types outside that depend on a type inside. |
| Ce | The types inside that depend on a type outside. |
| I | `Ce / (Ca + Ce)`: 0 is stable, 1 is unstable. |
| A | The share of interfaces and abstract classes. |
| D | `\|A + I − 1\|`, the distance from the main sequence. |

And two in links: the links in and out, and the share of a node's links that cross its edge.

## Levels, the front and the cut

A set of modules — a cut of the forest — is scored by a profile:

- **coupling**: the share of all links that run between modules;
- **TCC and LCC**: the modules' values, weighted by their internal links. A module with no method has no
  cohesion to average and is left out of the mean (one with methods and none visible counts, as 0);
- **cohesive links**: `Σ i·TCC / m`, the share of all links that are inside a module whose methods
  are directly connected. It is a share of *all* links, not a mean, and a module with no method adds nothing to it; it
  equals `(1 − coupling) × TCC` when every module has methods;
- **fragmentation**: `Σ (LCOM4 − 1)`, the groups beyond one per module; and the share of methods
  in modules whose LCOM4 is 1;
- **dependencies** between modules, and the **cycles** among them;
- the modules' mean **I** and **D**; and, for reference, modularity and MQ.

Three kinds of cut are scored.

**The levels** cut every branch the same way: projects; the folders at each depth, where a shorter
branch is cut at its file; files; types. Coupling only grows from one level to the next.

**The front.** Both axes add up over modules — a module's coupling is its `e/2m`, its cohesive
links `i·TCC/m` — so one pass from the leaves up builds the Pareto front of all the tree's cuts.

- *TCC, not LCC.* Through a shared kernel everything is connected indirectly, so LCC grows with a
  module's size as coupling falls, and the whole project would beat every cut.
- *A node whose parts use each other in a cycle is never cut.* Parts that depend on each other
  both ways are one module: cut apart, they could not become projects, because project references
  cannot form a cycle. So no cut on the front has a cycle between its modules, and the report
  lists the nodes kept whole with their parts in the cycle. One `DbContext` that every feature's
  entities are in, used by every feature, is such a cycle.

**The cut** (`--objective pareto`, the default) is the point of the front with the most cohesive
links, and of equal ones the least coupled. Cutting a module apart pays when the cohesion gained
on the links that stay inside outweighs the links that become links between modules; the coupling
is already in the measure, so it is not subtracted a second time. The axes are not scaled to the
front's range: on a front whose cohesion hardly varies, scaling would make a small gain look as
large as a large cost. `--objective modularity` or `mq` takes the best acyclic cut by that measure
instead.

## What the entries run through, and what holds a cycle

Four measures more, all taken from the graph and the cut already built — no history, no network —
and all numbers only: the report gives no threshold, and says nothing is good or bad. None of them
takes part in the choice of the cut.

**The footprint of an entry.** For each entry, the modules that hold something it reaches — the
walk run from that entry alone, by the same rules as the walk from all of them, so that the union
over the entries is exactly what all reach. For each level and for the cut: the number of entries;
the median and the 95th percentile (nearest rank) of the modules per entry; the share of entries
that stay within one module and within two; and, as a second number, the weight of the links the
entry reaches that run between modules, its median and 95th percentile. For the cut, the ten
entries that run through the most modules, with where they are. An entry is in the module that
holds its own code, so the footprint of an entry is at least one. What the number does not say:
how often the entry runs, how much of a module it runs, or whether a module on the way is one the
entry's author could change; a footprint of five can be five small modules or one large one and
four stubs. With no entries the fields are absent and the notes say so.

**The propagation cost.** Over the types the entries reach: a type depends on another when a
member of the first links to a member of the second or to the second itself. The propagation
cost is `Σ |reach(i)| / N²`, where `reach(i)` is the types a type depends on, directly or through
others, itself included, and `N` the number of types — the share of pairs of types in which the
first depends on the second. It is one number for the whole evaluation (`totals.propagationCost`,
over `totals.propagationTypes` types), not one for each cut What it
does not say: how likely a change in a type is to reach another, or which types are the cause —
it counts that a path exists, once, whatever the weight of the links on it.

**Links through abstraction.** Of the weight of the links between modules, the share whose target
is an interface, an abstract class, or a member of one: the same definition of a contract that the
forest's abstractness uses. The share for each level and for the cut (`abstractShare`, with
`abstractBetween` its weight), and, for each node, the share of the links out of it
(`abstractOut`). A call to an interface member and an implementation's link to the member it
implements both count. What it does not say: whether the abstraction is a good one — an interface
with one implementation, a mirror of a class, counts as much as a seam two features agree on.
Where nothing runs between modules there is no share.

**Links that hold a cycle.** For each node kept whole because its parts use each other in a cycle,
and for each level whose modules use each other in one, a set of links among the parts whose
removal leaves no cycle, as light as a greedy ordering of the parts finds: parts are put in an
order that keeps most of the weight pointing one way (by the weight each sends out against what
it takes in, a tie going to the lower part), the links that point back are the set, and each of
those is given back when that closes no cycle. It is a set and not the lightest there is. Each
link has its two parts, its weight, and up to ten of the places in the code that make it,
heaviest first, as `file:line` — the graph stores up to five lines for each link between members,
and a link that is not a call in the source, an implementation's link to what it implements, has
none. The report shows the set's weight against the weight of all links between the parts of a
cycle, and up to 20 links for each node; the JSON has all. What it does not say: that taking
these links out is how the cycle should be broken. It is the cheapest in links, and may be the
wrong place in the design.

## The modules of the solution

With two projects or more that have a `ModuleBase`, the report opens with the section "Modules". What
belongs to what is read from the project references:

- A **module** is a project with a `ModuleBase` and every project it references, directly or through
  others, that no other module and no host uses. It is named after the project with the `ModuleBase`.
- A project that two modules use, or a module and a host past its modules, is **shared**. A reference
  that stops at another module's project is a use of that module, not of what is behind it.
- A **host** is a program that is not a module and has endpoints or loads modules. What only it uses is in
  no module. Test projects, client programs and tools such as a migrator are not users.
- References the compiler does not get (an analyzer, a build order) are not counted.

Links to shared libraries are counted apart from links between modules, so that code moved to a common
library does not make the modules look less coupled.

**What a module needs of another**: a service it takes that only another module implements, and an
entity it queries (`Set<T>()`, a `DbSet`) that another module configures. Every module that gives it is
listed. *Checked at startup* is yes where the module's own project uses the types of the one that gives
it: the module then does not start without it. A project reference that nothing uses, and a use from a
library of the module, are not checked, and the failure comes when the service is resolved or the query
runs. A service the module can do without (`GetService<T>()`, `IEnumerable<T>`, a parameter with a
default) is marked *optional*. With an inventory the table also says when no host registers the service.
[`topology --modules`](../topology.md) says what a chosen list of modules lacks.
These are facts of the code: `check` does not fail on them.

## The radius of a change and the use of the references

Two more measures, from work on the cost of a change rather than on the shape of the code: the
**distance** of Memon et al., "Taming Google-Scale Continuous Testing" (ICSE-SEIP 2017), and the
**underused dependency** of Vakilian et al., "Automated Decomposition of Build Targets" (ICSE 2015)
and Morgenthaler et al., "Searching for Build Debt" (2012). `evaluate` shows them and nothing
decides by them.
Both are over the projects with code that were read, and the references between them that the
code can name — a `ProjectReference` the compilation does not see (an analyzer, with
`ReferenceOutputAssembly` off) is no edge, and neither is a NuGet package.

**The radius of a change** (`radius`). Take the references between projects backwards: the
projects that depend on a project at distance 1 are those that reference it, at 2 those that
reference one of those, and so on, each project at its shortest distance. For each project: how
many projects depend on it at 1, 2, 3, … (the *radius* is their total: what a build rebuilds when
that project changes), and the distance of the farthest. For the solution: the mean and the
largest radius, the mean as a share of the other projects, the median and the largest distance
(over every pair of a project and a project that depends on it), and the depth — the longest chain
of references. Where the propagation cost counts, over the types the entries' walk reaches, the
share of pairs of types in which one depends on the other, the radius counts, over the references
between projects, how many projects a change to one rebuilds — a different level and a different
question, not the same number at another level.

*The tests.* Test projects (those `--include-tests` would read) are read for the references they
make and are left out of every other measure and of the means above. For each project the report
says how many test projects reach it, at which distance, and the distance of the nearest; for the
solution, how many projects no test project reaches, and the median distance to the nearest test
among those that one does. A project the tests reach only at distance 4 is one whose changes the
tests see through three others.

**The use of the references** (`underused`). For a reference A → B: the types of B that the code
of A names, out of the types of B that A can see — the public top-level types, and the internal
ones when B has an `InternalsVisibleTo` for A's assembly, and any it names — and their share.
"Names" is what the walk reads — a link from a member of A to a member of a type of B, or to the
type itself, or an implementation of an interface of B — and what a declaration of A says: a type
that derives from a type of B, implements its interface or carries its attribute (generated code
is read like the rest). It counts
types, not members: a project that calls one method of a type of fifty methods uses the type. A
reference is then one of

- *used* — A names at least one type of B;
- *unused* — A names none, and nothing else needs the reference: A, and every project above it, compiles
  without it and without the other unused ones (the usings left over aside);
- *transitive* — A names none, but A, or a project that references A, uses what it reaches through this reference
  alone: another project or a package of B's (the build flows both on). The reference is there for what it brings in;
- *found at run time* — A names none, and without the reference B would not be beside a program that finds it
  there: B has controllers or other entries, or the program goes through its assemblies (`GetAssemblies()`, `*.dll`).
  A modular monolith loads its modules this way: the reference stays;
- *by design* — a program's reference to a module it composes (the module is a FusionModules one,
  the program is not): it never names the module's types, and it should not (MOD0004). Left out
  of the counts below.

For each project B: how many of the types it shows (public, and internal ones a dependent can
see) no other project names, and their share. For the solution: the number of references, the
median share (over the references that are not by design and whose target shows a type), the
number of references under a threshold, and the number of unused and of transitive ones.

*The threshold* is `--underused-below` (default **0.1**, or `10%`): a reference is thin when the
dependent names less than a tenth of what it can see. It is a reading aid and not a standard: a
tenth leaves out a dependency that is a facade over many types (a reference to a project of a
hundred types for the one that is used is what the number is meant to find), and keeps what
splitting the dependency would not help. It changes nothing but the count and the word *thin*.

What the walk does not read counts as not named, so a share can be too low: a type found by
reflection, by scanning an assembly or from configuration, a type only `var` carries (the
declaration names none; what the code does with the value is a link to its members, and is
counted), and the types of NuGet packages, which are not nodes of the graph.

## The radius and the contract over the modules of a level

The same two measures as the project ones above, over the **modules of each level of the tree** —
the nodes `Levels` is made of (projects, folders at each depth, files, types) and of the cut — rather
than over the projects' references. `evaluate` shows them and nothing decides by them. The section is `## Radius and contract by level`, after the two project
sections.

*The edges* are the ones the cut is built on: a link between two top-level types the entries'
walk reached (member to member, taken to the types they belong to), and what a declaration names — a
type's base type, its interfaces and the attributes on it (and the type arguments of those). A
module depends on another when a type of the first names a type of the second. The project rows of
this table count that, **not** the project references the sections above count, so the two do not
give the same number for the projects; a reference that no type names is no edge here.

**Radius.** For a module: the modules that depend on it at distance 1, 2, 3, … on the shortest
way (the *radius* is their total), and the distance of the farthest. Where modules use each other in
a cycle the walk is finite and each member of the cycle is in the others' radius. For a level: the
mean and the largest radius (and which module), and the median and the largest distance over every
pair of a module and a module that depends on it.

*Relation to the propagation cost.* The mean radius is the same quantity as the propagation cost,
over modules instead of types: at the level of types, with every type a node of its own and the same
links, the propagation cost times the number of types, less one, is the mean radius (a test holds
it). So the mean is not a second number under another name; what is new is the breakdown by
distance, the modules with the largest radius, the tests and the contract. A declaration's edge
(a base type) is in the radius and not in the propagation cost, so the two differ a little where
there are any.

**Tests.** A test project (those `--include-tests` would read) is read for the types it names —
by what its code says: a type, or a member of a type, in a test project's source. A test is at
distance **0** from a module that holds a type it names, and at distance 1, 2, … from the modules
that module depends on (a test of a module also exercises what it uses). For a level: how many
modules no test reaches and the median distance of the nearest test among those one does.

**Contract.** For a module: how many of its types a type of *another* module names, and the share
of its types (the types the entries reach — a type no entry reaches is in no module here, and is
listed under *Not reached*). A module all of whose types are named has a contract as wide as itself;
one none of whose types another names is not used from outside. For a dependency A → B of the cut:
how many of B's types A names, and the share. For a level: the median share (over the modules, and
over those another module uses), the number of modules all of whose types are named and the number
none of whose are.

Each level has one row; the chosen cut also has a table of its modules, the widest radius first,
and one of its dependencies, the widest first, both limited by `--detail` as the project tables are.

What the walk does not read counts as not named and not depended on: reflection, scanning an
assembly, configuration, and the types of packages.

## Options

```
dotnet modules evaluate [path] [options]
```

| Option | |
|---|---|
| `--inventory <file>` | Use an inventory taken before instead of taking one. |
| `--no-inventory` | No build and no probe: the entries are what the source says. `--static` means the same. |
| `--allow-partial-inventory` | Measure though a host did not build or start. |
| `--no-restore` | Do not restore before reading the source. An inventory taken in the same run has restored already. |
| `--include-tests` | Read the test projects too. |
| `--include <glob>`, `--exclude <glob>` | Read only, or leave out, the projects whose name or path matches. `*` and `?`. Repeatable. |
| `--objective <pareto\|modularity\|mq>` | What the cut is the best by. Default `pareto`. |
| `--format <md\|json\|html>` | What to write. Repeatable. `html` is [one page](#the-html-report) with the report inside it. |
| `-o`, `--output <file\|dir>` | A file for one format (`.md`, `.json` or `.html`), or a directory for `evaluate.md`, `evaluate.json` and, asked for, `evaluate.html`. Without it, Markdown goes to standard output. A `--format` that is not the file's extension, and several formats without `-o`, are refused before the analysis runs. |
| `--detail <folders\|files\|types>` | How far down the Markdown shows the forest. Default `folders`. The JSON has every node. |
| `--label <text>` | Name this evaluation: a step of a migration. |
| `--compare <file\|dir>` | An earlier `evaluate.json`, or the directory that holds it: what changed since. |
| `--underused-below <share>` | A reference is thin when the dependent names less than this share of the types of the dependency it can see: `0.1` (default) or `10%`. |
| `--boundaries <file>` | The [declared boundaries](../boundaries.md), instead of `.fusionmodules/boundaries.json` beside the input: the report gains a Declared boundaries section, and a crossed separation is the summary's first finding. `modularize`, `baseline create` and `check` take it too. |
| `-v`, `--verbose` | On standard error: each host's inventory, the projects read, every entry, every abstract call with what it was resolved to, the forest and the cut. |

Every [inventory option](inventory.md#usage) applies as well — `-c`, `-f`, `--timeout`,
`--environment`, `--env`, `--launch-profile`, `--compose-file`, `--no-docker`, `--work-dir`,
`--parallel`, `-q` — except `-o` and `--compare`, which are `evaluate`'s own here.

## Exit codes

| Code | Meaning |
|---|---|
| 0 | The report is written. Projects that could not be read are lines in its Notes (`Not read — …`) and a finding of its summary, before the five; a solution that was read in part is still a result. |
| 4 | Nothing is written: the command line is wrong (`--objective` not one of three, `--inventory` with `--no-inventory`); the path or the inventory file cannot be read; a host's inventory is not complete and `--allow-partial-inventory` or `--no-inventory` is not given; **no project could be read** (a solution of test projects only says so and names `--include-tests`); or some could not and **no entry reaches any code of the rest** — the report would say the solution is empty, and the error lines (the first three) are what is printed instead. |

## The report

Markdown, JSON (`"kind": "evaluate"`, `"schemaVersion": 2`) and, asked for, HTML. The JSON's
schema is [schemas/evaluate.schema.json](../../schemas/evaluate.schema.json): it is made from the report's
types, and the tests check the reports they make against it. A field is added within a version; one
removed or renamed takes the next. `--compare` still reads a report of version 1.

### The summary

The report opens with it, and with `-o` the console prints it too: the solution's size, then at
most five findings, each in plain words with what to do and the evidence — the references or types,
with their files. In order: projects in a cycle; a reference that names nothing; a reference there
for one type of many (a reference whose types are all static, a `UseX()` wiring call, is not one);
types named by a quarter of the projects or more (static classes left out); a project a change to
which reaches 30 % of the projects or more; folders in a cycle when the projects are not; no test
project. Then **one first step**, with its command where there is one: an unused reference, then a
project cycle, then a thin reference, then a folder cycle; with none of them, `modularize`. The
metrics come after it: the propagation cost opens "Levels".

### The HTML report

`--format html` writes one file: the page, with the report's JSON inside it. It loads nothing — no
script, style or font from anywhere (its Content-Security-Policy says so) — opens from a file or a
zip, and no source leaves the machine. Its views: the overview (the summary, the levels, the
inventory); the projects' dependencies drawn in layers, a cycle in red, an arrow as wide as its
links; the dependency structure matrix, a use below the diagonal closing a cycle; the change impact
of a project (what depends on it, by distance, and the tests that reach it); the references and the
types the most projects name; the cycles and the links to take out; the entries, filtered as you
type; before/after with `--compare`. It reads the same model as the Markdown and the JSON: it shows
nothing they do not have.

### The JSON's sections

The Markdown follows them:

| Section | |
|---|---|
| `summary` | `size`; `findings`, each with `kind`, `text`, `do` and `evidence`; `firstStep` with `text` and `command`. |
| `step` | `label`, and `commit`: the solution's, with `-dirty` for tracked files changed and not committed (a file git does not track — a report written into the tree, a build's output — is not a change). |
| `inventory` | `source` (`probe`, `file`, `none`), `partial`, each host with how its inventory went (`complete`, `partial`, `program`, `static`, `platform`, `incomplete`), and how many abstract calls were resolved to what the container registers and how many to every implementation. |
| `entries` | By kind; each entry with its file and line; the programs entered at `Main`; `notPackable`, the libraries read that nothing uses and that are not packable (absent when none); the inventory entries the source has no node for. When a program's `Main` (always), a library's open members, a client's handlers or a function is among the entries: `sources`, a sentence for each kind, and `byProject`, the entries of each project. Absent otherwise. |
| `totals` | Projects, types and members reached, links; the propagation cost and the types it is over. |
| `levels` | Each level's profile — with the entries' footprint and the share of links through abstraction — and, where its modules use each other in a cycle, the links that hold it. The projects level also has `dependencies`: every pair of projects with its links each way. |
| `modules` | The [modules of the solution](#the-modules-of-the-solution): `modules`, each with its libraries, the shared ones it uses, the modules it uses, what it needs and what it offers; `shared`, each library with its users; `outside`, the projects in no module. Absent with fewer than two projects that have a `ModuleBase`. |
| `front` | The front's cuts — modules, coupling, cohesive links — with the knee among them. |
| `cut` | Its profile; the modules with their metrics; every dependency between them with the links back; `diagram`, Mermaid, an arrow for each direction two modules use each other in, labelled with the links; `keptWhole`, the nodes never cut, with their parts in the cycle and the links that hold it; `largestFootprints`, the ten entries that run through the most modules. |
| `splitTypes` | The types whose methods fall into several groups (LCOM4 above 1), the ones that are not generated; `splitTypesGenerated`, how many generated ones there are besides (absent when none). |
| `projects` | Each project read: whether it is a FusionModules module, what it references, its node. |
| `forest` | Every node, parents before children, with its metrics and what it absorbed. |
| `unreached` | The types no entry reaches, the ones that are not generated; `unreachedGenerated`, the generated ones by project (absent when none). |
| `notes` | What was left out, and what went wrong without stopping the analysis. |
| `radius` | The radius of a change: `totals`, and for each project the projects that depend on it by distance and the test projects that reach it; `notes`, a test project that could not be read (said here, once, and not again under the measures of the levels). Absent in an evaluation taken before it was measured. |
| `underused` | The use of the references: `totals` (with the threshold), each reference with the types named (`usedTypes`, when one to three), the types visible, its status and `wiring` (every type named is static); each project's types no other project names; `shared`, the types three projects or more name. Absent as `radius` is. |
| `levelMeasures` | The radius of a change and the contract over the modules of each level of the tree and of the cut: `levels` (a row for each), and for the cut `modules` (dependents by distance, nearest test, types named) and `edges` (types named of the dependency). Absent as `radius` is. |
| `comparison` | With `--compare`: see below. |

### `--label` and `--compare`: an evaluation as a step

`--compare` puts an earlier evaluation of the same solution beside this one:

- the projects' level and the cut side by side, with the change of each measure (shares in
  percentage points);
- the entries by kind, the types and members reached, the links;
- the projects, the cut's modules and the nodes kept whole for a cycle that came and went;
- the radius of a change and the use of the references of the two, as a line each (the solution's
  numbers, which the two JSONs hold; nothing is rebuilt) — left out when either evaluation was
  taken before they were measured;
- the radius and the contract of the cut's modules, as one more line, in the same way.

It is a report, not a check: the exit code does not depend on it.

## An example

[samples/03-modular-data](../../samples/03-modular-data) is two modules, each with its entities in a
project of its own, and a host: small enough to read the whole report. Taken from its host
project, with the inventory (`--no-docker`, no PostgreSQL to migrate its database against) and
without it.

```bash
dotnet modules evaluate samples/03-modular-data/Host/Host.csproj --no-docker -o with-inventory
dotnet modules evaluate samples/03-modular-data/Host/Host.csproj --no-inventory -o without
```

| | With the inventory (partial) | `--no-inventory` |
|---|---|---|
| Projects read, types and members reached, links | 5, 8, 27, 36 | 4, 7, 26, 36 |
| Entries | 4 endpoints | 3 endpoints |
| The projects' level: modules, coupling, TCC, cohesive links | 5, 77.8 %, 0.50, 11.1 % | 4, 77.8 %, 0.50, 11.1 % |
| The cut: modules, coupling, TCC, cohesive links | 6, 80.6 %, 1.00, 19.4 % (`BillingModule` cut into `Module.cs` and `OverdueOrders.cs`) | 5, 80.6 %, 1.00, 19.4 % |

- **The inventory moved the numbers, and the report says why.** The host migrates its database
  between `Build()` and `Run()`; with no PostgreSQL the probe stopped there (`built`), so the
  registrations are complete and the endpoints are those mapped before it stopped: *partial*, said
  in the table at the top and in the first line of the report. The source alone finds three
  endpoints; the probe lists a fourth, `MapGet /` in the host's own program, and with it the host
  project and its `Program` are reached — a project and a type more, with the same 36 links. This
  is the case to keep in mind (see [Known limits](#known-limits)): **a number is the number for that inventory**; the
  report says what the inventory was.
- **Nothing here is a finding.** Four in five links run between modules, which is what a solution
  of two small modules and their entities looks like: the cut of the most cohesive links goes
  below the projects only to separate `BillingModule`'s two files. A report of a solution this
  small is a way to read the sections.

## Known limits

What `evaluate` does not see, and what its numbers do not prove.

**What is measured**
- **C# only.** A project in another language is not read, and a note says so; what it declares is
  unknown to the walk.
- **Calls only.** What reflection calls is not a link. A type the container builds from a
  registration is reached when something asks for its service; a handler found by scanning an
  assembly is reached when it is an entry (above) or an inventory says so; anything else found by
  name at runtime is not.
- **Publishing an event does not reach its handlers.** An event's handler is an entry of its own.
  That is what lets two modules talk through an event, and also why a feature that only publishes
  shows no link to the features that handle: the coupling of a system that talks by events is
  lower in these numbers than in its deployment.
- **Generated code is measured with the rest** — what a generator writes, `obj/`, `*.g.cs`,
  `*.designer.cs`, files marked `<auto-generated>`. A large generated file (a proto's classes) is a
  large part of the numbers, and a generator the tool could not run leaves the code that calls it
  with nothing to reach. What a generated type does to a measure is not told apart from the rest in the
  measures themselves, only in what is listed and in the cohesion of a *type* that has a part by hand
  (the author's methods are counted, at every level; [see Cohesion](#cohesion)). Left out: EF
  migrations and the model snapshot, the compiler's embedded attributes, internal `System.*`
  stand-ins.
- **A generator compiled against a newer Roslyn than the tool's** does not load; the project is
  read without what it generates, and the notes say so (the generator, the versions, the projects).
  The SDK's Razor generator is the one that matters: without it a Blazor page is a `.razor` file
  nothing reads, and the page's entry has no source.

**What an entry is, for each kind of project** ([Entries](#entries))
- **A library's entries are its open members, and only the surface's.** In a solution with no
  program for a library, what a library offers is what its open members run; the libraries
  measured that way are those that are packable and that nothing else in the solution references (a
  library that is not shipped offers nothing). A library that another
  project of the solution references (a facade over a core library, say) is measured through the
  code its dependents' entries reach, so the core's own open members that nothing in the surface
  calls are "not reached". FusionMapper is the example: its `Testing` project references the core,
  so the surface is `Testing`. Which libraries are the surface is a rule of the tool, not a fact
  about the solution; the report names them.
- **An open member is not a use.** A member that the library's callers never call is an entry like
  the rest: this measures the code behind what could be called, not what is called.
- **A client application is entered at what the source shows.** The entry point, the routable
  components, and the methods with the shape of an event handler. What XAML, `.axaml`, `.razor`
  markup or a designer file wires to a control, a page a shell navigates to by name, commands bound
  in markup, and the generated `InitializeComponent` are not in the code that was read, so most of
  a client's code is "not reached". A method that has the
  shape of a handler but is called by nothing is still an entry. Code of a platform other than the
  one the project is evaluated for (`Platforms/Android/…` in a MAUI project) is not compiled in.
- **A function is an entry by its attribute.** Triggers, bindings and the isolated worker's
  middleware are not read; a function that the Functions host runs by a name in configuration
  (`function.json`) and not by an attribute is not an entry.
- **A host that cannot be probed is read from its source alone.** .NET Framework, and
  `netcoreapp3.1` to `net7.0` that did not start on the newer runtime, are state `platform`: the
  report says so, and what only the container knows (the registrations, the endpoints a startup
  maps) is missing, as with `--no-inventory`.
- **Only C# is read.** An F# or Visual Basic project is a line in the notes, and what it declares is
  unknown to the walk; a C# project's calls into it resolve to nothing.

**What the inventory changes**
- **The numbers depend on the inventory** — complete, partial or none (the example above). With
  none, entries the source cannot see are missed, an interface call goes to every implementation,
  and a generator the solution builds itself does not run, so calls to what it generates,
  `ValidateModules()` among them, resolve to nothing. With a partial one the endpoints are those
  mapped before the host stopped. Compare evaluations only when they were taken the same way;
  the report says how each was taken.
- **A solution read in part gives exit 0 and notes.** A project that did not restore or could not
  be read is a `Not read — …` line, and the code of the others is measured without it: its types
  are unknown to the walk, and calls into it resolve to nothing. Only when no project was read, or
  none that was read has code an entry reaches, is it an input error (exit 4).
- **`--allow-partial-inventory` measures a host that did not start.** Nothing says how much of the
  host the walk missed.

**What the new measures are**
- **The footprint and the propagation cost are structural.** They count what the code's links
  reach: a lower bound on what a change reaches. What changes together in the history of the
  repository, and what two types share through a database table or a message, is not in them.
- **The radius is over references, not over what changes together.** A project that many reference
  has a large radius whatever its code does; the shortest chain stands for the distance, and a
  reference that carries nothing (the dependent names no type of it) still counts, as it does in a
  build. An analyzer reference, a NuGet package and a reference to a project that was not read are
  not edges. A test project that was not read (the notes of the radius section say so) is not
  counted as reaching anything.
- **The use of a reference is the use the walk reads.** Reflection, assembly scanning,
  configuration and a type only `var` carries are not names; the types of NuGet
  packages are not counted at all. Types are counted, not members, and the threshold
  (`--underused-below`) is a choice. A low share is a reason to look at a dependency, not proof
  that it is wrong.
- **The radius and the contract over a level's modules are over what the walk reads.** The edges
  are the links between the types the entries reach and what declarations name; reflection,
  assembly scanning, configuration and the types of packages are not edges, so a
  radius can be too small and a contract too narrow. A type no entry reaches is in no module. A
  test names a type by what its source says (a call, a member, the type itself); a test that
  reaches code through reflection or a host started in another process does not.
- **No threshold is given for the rest.** What a footprint of three modules or a propagation cost of a third
  means depends on the size and the kind of the system; the numbers are for comparing a solution
  with its earlier self.
- **The links that hold a cycle are an approximation.** A set, not the lightest.

**What the history of a migration showed** ([experiment B](../experiments/eshop.md#b-the-measures-along-the-manual-migration),
evaluate at each of the 37 commits of a migration from services to modules)
- **Calls between processes are not links.** Services that call each other over HTTP, gRPC or a
  broker look loosely coupled: the step that made those calls in-process raised the coupling of
  the projects from 7.0 % to 8.4 % and lowered the cohesive links from 25.3 % to 23.0 %, while the
  design did not get worse — the coupling was there and became visible. Compare a distributed
  solution with its joined self only for what the join did not change; from the join on, the
  history compares like with like.
- **The propagation cost is a share of the types reached.** Removing code that was internal to
  modules (MediatR's handlers, the event bus) took the types from 401 to 270 and raised the cost
  from 1.69 % to 1.83 %: fewer types, the same links between the parts. Read it with the type count.
- **The cohesive links fall when internal code goes.** The same removals took the share of links
  inside projects from 24 % to 18.5 % while the coupling went down too (8.6 % to 5.6 %): a share
  of the links, not a grade. A step that removes code is judged by the coupling and the radius,
  which moved the right way (largest radius 10 to 9 projects, mean 2.7 to 2.0).
- **Without an inventory, wiring is not code that runs.** The five first steps moved the services'
  wiring into modules; `--no-inventory` saw no change at all. With an inventory a module's
  `ConfigureServices` is an entry.

**What the cut is**
- **The cut is the best the tree allows, not the best there is.** Its modules are projects,
  folders, files and types the code already has; code that belongs together in different folders
  is two nodes.
- **One entry is the degenerate case.** Every method of a console program is behind `Main`, so
  there is nothing to tell apart and the program whole beats every cut.

**Where it was tried**
- **On Windows only.** `evaluate` has been run there and nowhere else.
- **On open solutions**, from their sources, with and without an inventory, among them
  MyWarehouse, VerticalSliceArchitecture, eShop, FusionMapper (libraries and a console program),
  and chapters of evolutionary-architecture-by-example. Client applications and Azure Functions
  were tried on small projects written for the tests, and on one MAUI project; not on a WPF,
  Windows Forms or Functions application of its own.
  Where a solution needs a package feed that is not public (two of Fitnet's chapters), no project
  is read and the command stops with exit 4 and the first errors.
