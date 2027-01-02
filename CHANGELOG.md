# Changelog

Every package — FusionModules, FusionModules.EntityFrameworkCore, FusionModules.Testing and
FusionModules.Tool — is released together, at one version. The rules of each release are in
[AnalyzerReleases.Shipped.md](src/FusionModules.Analyzers/AnalyzerReleases.Shipped.md), the public
API in each project's `PublicAPI.Shipped.txt`. Releases and their packages:
[GitHub releases](https://github.com/gandjustas/FusionModules/releases).

What is under **Unreleased** is on `master` and not on nuget.org yet: the commands and options it
names answer "Unknown command" in the installed tool until the next release.

## Unreleased

### Added

- join: a `join-signing-key` marker where a service's IdentityServer signed with a `tempkey.jwk` of its own. `AddDeveloperSigningCredential()` reads the
  file in the working directory: eShop's host made a new key beside itself at its first start, and the tokens of the old one were no longer valid.
- The marketplace lists five plugins of Microsoft's that a migration uses, from Microsoft's repositories: `dotnet` with the C# language
  server, `dotnet-aspnetcore`, `dotnet-data`, `dotnet-test` and `microsoft-docs`. Oh My Pi reads the same marketplace:
  [skill/README.md](skill/README.md#oh-my-pi).

### Changed

- join remembers `--keep-contexts` in `.fusionmodules/join-decisions.json`, and `convert` after it reads it there. A later run without the flag took
  the contexts of a joined host apart.

### Fixed

- join's advice to call a module's gRPC by https says that this fails where the host starts by http alone, when a launch profile of it does:
  eShop's storefront lost its basket there.
- join knows a policy scheme that was written into a module after the join for what it is, and says to move it into the host. It wrote the same
  `join-default-scheme` markers again, and one more for each scheme. The marker now names the host's program as the place for it.

## 0.33.0 — 2027-01-02

The tool for a coding agent, a small local one too: a migration of eShop by a 35-billion-parameter model on one graphics card showed
where it read too much, and where it was told too little.

### Changed

- evaluate, modularize and inventory without `-o` print a summary and write the whole report to `.fusionmodules/reports` beside the
  solution, which git ignores. evaluate printed 90,000 characters on eShop for the 2,000 worth reading. `--format md` (for inventory
  `--format json`) prints all of it, as before: a script that redirects the output needs it now.
- The whole reports of convert and join are in `.fusionmodules/reports` too, not in the system's temporary folder, which an agent that
  may read only the repository could not open.
- markers says, with none left, to run convert or join again: that the comments are gone does not mean that the host starts.
- Two skills in place of one. `fusion-modules` is now 700 tokens and answers questions about the architecture with one command;
  the migration is `fusion-modules-migration`. Whoever copied `skills/fusion-modules` by hand copies both directories.
  `dist/SKILL.md` is the migration as before, and `dist/fusion-modules-rules.md` the analysis.

### Added

- join marks an IdentityServer whose login page would be looked for in another scheme's cookie (`join-identity-server-scheme`): in the
  joined host `/connect/authorize` threw. Where the default is still right, the `join-default-scheme` markers, which ask to change it, say so.
- The `join-default-scheme` marker of a module with bearer tokens says how its requests are told apart: by their path, and how a gRPC path is made.
  A policy scheme that goes by the `Authorization` header alone is marked too: eShop's orders API answered a call without a token with the
  storefront's login page, and let the storefront's cookie in.
- join marks the host's `UseHttpsRedirection()` where it covers modules whose services did not redirect (`join-https-redirection`): eShop's
  mobile gateway got a 307, and its webhook client lost the token on the way.
- join says where a client outside the solution called a gRPC service without TLS, when the host serves HTTP/2 by TLS only.
- The migration skill: one database module by module, transactions across modules (`EnableRetryOnFailure`, a stale entity after
  `FOR UPDATE`), what takes the place of an event when the broker goes, reading the started host's log, all of FusionModules.Testing.
- evaluate's summary says that there are no cycles between the projects, when there are none.
- The summaries of evaluate and modularize on the console show every line they count, up to ten: of four unneeded references they named three.
- Plugin commands `evaluate`, `check` and `topology`.
- The `join-name-registry` marker says what its fix brings: two modules' handlers of one shared type need `[MultipleImplementations]`.
- join: a gRPC client's address of two schemes (`https+http://basket-api`) is a problem. An `HttpClient` takes it; a gRPC channel throws at
  its first call, and eShop's storefront answered every page with a 500 after an exit code of 0.
- join says which service waited for another in the AppHost (`WaitFor`) when both are in one process and nothing waits any more: eShop's
  order processor asked the database before the migrations.
- The migration skill: what only a client outside the process sees, and what delivery in the process has to keep when the broker goes.
- The `join-registration` marker says how to keep a registration that you changed on purpose: the `--accept` line, filled in.

### Fixed

- join: the .json and .config files that the Web and Worker SDKs copy to the output are copied by the library too. Microsoft.NET.Sdk copies
  none, and eShop's `Setup/catalog.json`, which its project never named, was missing in the joined host: an empty catalog, and no word of it.
- A file named `nul` in the solution's folder, which `2>nul` in Git Bash leaves on Windows, no longer stops every command with "The parameter is
  incorrect".
- join reads the schemes a policy scheme forwards to where the host names them by constants of its own. The `join-default-scheme`
  marker came back with every run.
- The `join-entry-assembly` marker asks for a lookup by the type's full name, and names the types that several modules have, those whose data
  differs first. By its advice before, eShop's event log took the storefront's copy of an event, without its items, and the order was never paid.
- join's markers about a registration stand at the type they are about, not at another of the same short name: the storefront's
  `BasketService` was marked in Basket. What the host's own code registers otherwise is a line, as it was where the host had been converted.

## 0.32.0 — 2027-01-01

join leaves a service's infrastructure to its module, and modularize moves only code that people write.

### Changed

- join writes a library's client that only one service uses into that service's module: `builder.AddRedisClient("redis")` of a basket went
  into the host's `Program.cs`, and every host connected to the basket's Redis. Where another program or module makes the same call,
  registers of the same library, or the inventory does not say what the call registers, it stays in the host's program as before.

### Fixed

- modularize no longer moves what a source generator wrote (`obj/generated/…`): it is written again where the code goes. Nor does it move a
  program's top-level statements, the host's `Program.cs`, into a module.
- join: no `join-name-registry` marker where the registry adds every type of a name to a collection, as the marker asks. It came back on
  every run until it was accepted.

## 0.31.0 — 2027-01-01

The first minutes with the tool: a command that needs no installation, and next steps that work as advised. The action `check` annotates and comments.

### Changed

- The action `check` installs the tool of the release it is used at: `check@v1.2.3` takes 1.2.3, where it took the latest. `tool-version`
  still says otherwise.
- baseline create says so when check will have little to fail for: projects compared, no cycle among them and no rules. In a solution
  without modules `--level folders` is the useful one, and the documentation says it. In one whose projects have no folders it advises
  rules instead, and `--level folders` says why it is refused. For a single project it says that there is nothing to compare.
- Run by dnx, the tool advises commands of dnx: `dnx FusionModules.Tool modularize …`, where it advised `dotnet modules`, which is not
  installed there. So do the reports and the help. A path with a space is in quotes in every command it advises.
- The README starts with what the tool does for a solution that has no modules.
- The action `check`: a comment that could not be posted is a warning on the run, and the job is not failed for it. The output
  `comment-posted` says whether this run posted it.

### Fixed

- The action `check` annotates the lines and comments on the pull request: since 0.10.0 both steps were skipped in every run, with nothing
  said. With `comment: true` the job needs `pull-requests: write`.
- evaluate `--format html`: "Used by" of a shared library is aligned as text.
- baseline create, check, evaluate and modularize say "1 module" and "1 dependency", not "1 modules".

## 0.30.0 — 2026-12-31

The analysis reads the source and starts nothing unless asked to; a service or a table is given by the module that registers it; large solutions are read much faster.

### Changed

- **evaluate, modularize, baseline create, check, topology --modules read the source only.** They built the solution and started
  its hosts unless told `--no-inventory`. `--probe` does that now, and is needed with `--environment`, `--env`, `--launch-profile`,
  `--timeout` and `--parallel`. `--no-inventory` is accepted and changes nothing. A baseline made with the hosts started is
  checked with `--probe`, or made again.
- The help of a command lists its own options first, then those for starting hosts, then those seldom needed.
- The references of evaluate, inventory, join and modularize are half as long or less.
- check: a library with another user is on the console too, not in the report alone, and says which of its types the new user's
  code uses, and where, or that only the reference is there. The JSON has them in `uses`.
- topology `--modules`: a missing service whose class is not in the module that gives it has the place it is registered in. The JSON
  has it for every service in `registeredAt`, and so has evaluate's.

### Fixed

- inventory, and what starts a host: a program that catches its own failure and ends is said to fail with it every time. Now and then it
  was only "exited without ever building an IHost".
- topology `--modules`, evaluate: a service whose class is in a shared library is given by the module that registers it. It was
  taken to be in every deployment, and "nothing is missing" was said of a list of modules that answers 500. So is an entity whose
  configuration is in a shared library, by the module that applies it.
- topology `--modules`, evaluate: a class without an interface is a service once it is registered; `[FromServices]`, `[Inject]`,
  a mapped handler's parameters and `GetRequiredService<T>()` ask for one; and what a shared library's class takes in its
  constructor is needed by the module that registers it.
- topology `--modules`, evaluate: a module that adds a relationship or an index to an entity of a shared library does not give the
  table that another module names (`ToTable`).
- evaluate, modularize, check, baseline create, topology --modules: an `--inventory` file taken before the code changed is said to be
  older, with the files that changed. It was used without a word.
- evaluate, modularize: a source generator of the solution that takes its texts from a `.resx` (`StronglyTypedClassName`) or embeds a
  template is compiled with them. The projects that use it were *Not read*, or read without what it writes.
- convert `--before`, on a project: a change in a project it references, beside its folder, makes the inventory older too.
- convert, join, modularize: a response file that `Directory.Build.rsp` names (`@flags.rsp`) is looked for in the folder the
  build is started in, the solution's, as MSBuild does. It was looked for beside the file that names it, and conditions on its
  properties went the wrong way. One that is not there, or is named twice, is an error, as it is of a build.
- modularize: a method given a `TagBuilder`, a `QueryBuilder` or another builder that puts no application together is code like
  any other, and what it names is a dependency of its module; a call of it is no registration to move into `ConfigureServices`.
  Every type whose name ends in Builder was taken for the application's.
- modularize: a module of a page, a folder or a project with a space in its name has the whole name: `Order History/Index` is
  `OrderHistory`. It was cut at the first space, and every page of a project "My App" was `My`.
- convert, join, modularize: a file or a folder that MSBuild looks for in a project's evaluation (an import that is not there yet,
  `Exists('Local.props')` in any condition, for each target framework) is seen once another program makes or deletes it while the
  tool works. So is a broken file that an import without a condition names, once it is mended, by itself or by an import above
  it taken out; a file made where the pattern of an import (`parts/*.props`) finds it; and a change of a file that only the
  project without a target framework imports, as one that lists its `TargetFrameworks`.
- modularize: only a configuration of `Microsoft.Extensions.Configuration` is the application's. A call on any type with
  Configuration in its name, Serilog's `LoggerConfiguration` for one, was to move into `ConfigureAppConfiguration`.
- evaluate, modularize, inventory: a project that writes its one framework in `TargetFrameworks` is read and built as any other. None
  was ("The target "Compile" does not exist"), which left all of OrchardCore out.
- modularize: the plan says which projects could not be read, in its notes and as the first finding of its summary; so does the
  summary of evaluate. The plan of what is left read as the plan of the solution, and only the console said otherwise.
- modularize: the summary says why nothing is proposed. It said "Nothing stands out", with the reason in the notes.
- modularize: `project-modules` has the modules no request comes to, when others call them by a `PublicApi`, `Contracts` or events
  project of their own. They were taken for libraries of the one that calls them. `PublicApi` is a layer of a name, as `Api` is.
- modularize: the merges of a large solution are found without counting every pair of groups again at each of them. On a solution
  of 12,700 types they took two and a half hours. The variants are the same.
- evaluate, modularize: the copy of the whole model that each EF migration carries (`BuildTargetModel`) is read for the types
  it names alone. With 1,300 migrations it was most of the time an analysis took.
- evaluate, modularize, check, inventory: all projects are read by one run of MSBuild, which evaluates each once. A run for every
  project evaluated its references again each time: the 236 projects of OrchardCore take 30 seconds, and 32 of them took 96.

## 0.29.0 — 2026-12-29

convert and join no longer lower a version of FusionModules that is higher than theirs; modularize on Razor Pages, and with all the dependencies of a module.

### Fixed

- convert, join: a property that several projects' FusionModules references read is judged in each project. With another
  package reading it too, the project read first decided for all: a version higher than the tool's was lowered, or a lower
  one stayed.
- convert, join, modularize: a project's target frameworks are those of each configuration. Only the default one's were
  read, and a reference, a package or a version of a framework that Release alone builds was not seen.
- convert, join, modularize: `Directory.Build.rsp` is read as MSBuild reads it: quotes, `,` between properties, environment
  variables and `@file`. `-p:Flavor="North America"` gave `"North`, and references on a condition were lost.
- convert, join, modularize: a project or an imported file that is no XML any more is an error. 0.28 went on with what it
  had read before, and took a broken import for none.
- convert, join, modularize: a `Directory.Build.props`, `.targets`, `.rsp` or `Directory.Packages.props` that another
  program makes or deletes while the tool works is seen.
- evaluate, modularize: a Razor page is an entry of its feature. `PageModel` implements the page filters' interfaces, so every
  page was taken for a filter of the whole application, its code for shared, and an application of pages was said to be one
  module. A page whose handlers are its base's, or that has none, is an entry too.
- modularize: a module made of a page is named after the page (`Lesson`, or `Users` for `Users/Index`), and by its folder where
  two are alike (`Admin.Lesson`, `Courses.Lesson`). They were `Lesson.cshtml` and `Lesson.cshtml2`.
- modularize: what a module depends on counts all the members of its types. A type moves whole, and what only the members no
  entry reaches name (a method an EF interceptor calls) was missing, to be found by the build after the move. The contract
  work of a variant may be larger than before.

## 0.28.0 — 2026-12-28

What a project references, and in which version, is MSBuild's own answer; join on hosts and partial types of more solutions.

### Fixed

- convert, join, modularize: which references, packages and central versions a project has is MSBuild's answer, for the
  edits a run holds in memory too. The tool had read conditions and imports by itself, and took what it could not tell for
  true. `Exists(...)`, `and`, `or`, a property set in an imported file and a `Choose` are now decided as the build decides
  them. Over 1,707 projects of 38 public solutions, 51 have other direct references than 0.27 read: 40 of
  modular-monolith-with-ddd had every branch of its `Directory.Build.targets`, and 8 lacked references written through a
  property or a pattern (the other 3 were listed twice).
- join: a reference to a module on a condition that the environment decides (`'$(CI)' != 'true'`) is not one of every
  build, and the host gets one of its own beside it.
- convert, join: central package management that an imported file turns on, and the versions of a file that
  `Directory.Packages.props` imports, are seen.
- join: a host made outside the folder whose `Directory.Packages.props` governs the modules references FusionModules with its
  version, and one made inside, without. The first did not restore (NU1015, found on food-delivery-modular-monolith).
- MOD0001's "Make internal" and MOD0010's "Make public", which join applies too, change every part of a partial type, in
  whichever file. One part was changed, and the others kept it from compiling (CS0262, found on
  food-delivery-modular-monolith).
- modularize: the central version it names is the version, where `$(AspireVersion)` had stood.
- convert, join: a solution below its repository's root is copied with every file its projects import from elsewhere in the
  repository, by whatever path. An import through a property was left out, and the copy did not build.
- join: the errors of a build are listed by file. Projects build at once, and two runs over the same solution listed them
  in two orders.

## 0.27.0 — 2026-12-27

Project files read as the XML they are, versions and references judged in every build.

### Fixed

- convert, join: `Exclude` and `Remove` of a `ProjectReference` are read. `../**/*.csproj` with an `Exclude` counted the
  excluded projects as referenced, so join left such a module without a reference.
- join: a module the host references only on a condition (`'$(Configuration)' == 'Debug'`) gets a reference for every
  build, beside that one and with its aliases. So does one that a conditional `Remove` may take away, or that is in a
  `Choose`'s `Otherwise`. The Release host had no module.
- convert, join: two paths or conditions that differ only in spaces (`A  B` and `A B`) are two. Taking one reference
  away could leave its path in the other.
- join: a folder with `&` in its name (`R&D`) is written as XML into the host's project and the `.slnx`. The files could
  not be read afterwards.
- convert, join: FusionModules' version is raised however the reference is written: in single quotes, or with
  `<Version>` after other elements. Central versions and the test of what is an AppHost or a test project read
  both quotes too, and skip comments.
- join: a host whose path is the end of another project's (`Host/Host.csproj` and `src/Host/Host.csproj`) is added
  to the solution.
- modularize: `OrdersWebApi` is a layer of `Orders`, as `Orders.WebApi` is. It was one of `OrdersWeb`.
- join: the type of a `.razor` component's parameter stays public, as do the other types the component's public
  members show. It became internal, and the host's build stopped at CS0053.
- join: the program of a new .NET 10 host has no `public partial class Program;`, which ASP.NET Core generates there.
  Under strict analyzers the line stopped the build (CA1515, S1118).
- convert, MOD0016: where the context's file keeps its usings inside the namespace, the new files do too. They were at
  the top, and IDE0065 stopped the build of a solution that makes it an error.
- convert: the errors that stop `dotnet build` include those of rules raised all together
  (`dotnet_analyzer_diagnostic.severity = error`) and of the SDK's style rules (`EnforceCodeStyleInBuild`). Where an
  analyzer needs a newer compiler than the tool has, the report says to run `dotnet build`.
- convert: a service that stopped before it mapped its endpoints, and maps them after the conversion, is named with "run
  convert once more", as one that did not start in time is. Its routes are compared with the others' only then.
- join: `--host` outside the solution's directory is refused with the path to give instead.
- convert, join: a FusionModules version written with properties (`$(Indirect)`, `$(Base)-rc.1`) or as a range is raised
  only where it is lower, as MSBuild evaluates it in every configuration and for every framework of the project. It was
  always taken for a lower one, so a newer package was lowered. Where MSBuild gives no version, it stays, with a line.
- convert, join: a FusionModules version written with an XML entity (`0.30.&#48;`) or with a comment inside it is read
  whole. The newer package was lowered, or half of the version stayed beside the new one.
- convert, join: a property that another's `FusionModules.*` package reads too stays, as with any other package.
- join: two lists of settings of different lengths are a problem also where an item holds nothing but comments
  (`{ "//note": 1 }`). The tool stopped with an exception, or the item was lost, by the services' order.
- join: `--setting Items:01=3` is refused where `Items` is a list, as configuration reads `01` as another key than `1`.

## 0.26.0 — 2026-12-26

Settings and package versions: nothing lost, nothing of others changed.

### Fixed

- join: a list that differs between two services' settings (`Cors:AllowedOrigins` of four and of five) is one problem,
  with both places. The host silently got the first service's list, so the result depended on the services' order.
  A key that is a value in one file and a section or a list in another is a problem too.
- join: `--setting Items:0=3` sets that item and keeps the rest of the list. The list became a section with one key,
  and the number a string. A list or a section is given whole as JSON (`--setting 'Items=[1,2]'`); a plain value for
  one is an input error, exit 4.
- convert, join: a file that has one FusionModules version in a property and another at a reference gets both raised.
  The property was left at the old version.
- convert, join: a property that something else reads too (`$(SharedVersion)` of another package, a condition, the
  solution's own `$(Version)`) stays, and the version is written at FusionModules' own reference, with a line. The
  other package was changed to FusionModules' version.

## 0.25.0 — 2026-12-26

The modules a solution's projects draw already.

### Added

- modularize: `project-modules`, the modules a solution's projects draw already: a group of projects for each
  module and a program that puts them together, with no `ModuleBase`. No type moves for it. It is the variant
  proposed where there are such projects, and its steps make each group a module, one at a time.
- modularize: a step names the class that is a module by the solution's own interface (`IModule`), whose loader
  would register the module a second time, and the programs on a generic host, which load no modules.
- modularize: a step names the lines where a host names a module's types only for their assembly
  (`typeof(OrdersModule).Assembly`, a `typeof` in a list). Such a type, and one only a source generator names in
  a program (Mediator's list of handlers), is no contract any more.

### Fixed

- modularize: a registration call in a chain (`services.AddOrders().AddCatalog()`) is named itself, on its own
  line. Each module's step named the first call of the chain.
- modularize: what the top-level statements of a program use of a module's is a contract, and the host's own
  registrations of it (`services.AddScoped<IStock, Stock>()`) go to the module's class. No step named either,
  and the host did not compile once the type was internal.
- modularize: a project that becomes a module with controllers in it already gets `AllowInternalControllers()`
  in its step, as one they move into does.

## 0.24.0 — 2026-12-26

What the tools met on 41 open solutions, and the last promises of 1.0 checked.

### Changed

- evaluate, `--no-inventory`: the handlers of FastEndpoints, Wolverine, Quartz and CAP are entries. Where the
  entries of the source lead to less than half of the code, that is the first thing the report says.
- evaluate: a reference that names no type, and puts a module beside a program that finds it at run time, is
  *found at run time* (`loaded` in the JSON). It was called unused, and the first step was to remove it: a
  modular monolith that looks for its modules among the loaded assemblies would have lost them.
- convert: where none of the services can be a module, on net6.0 for one, it says "Nothing to convert" with exit 2.
  It said "Converted" with exit 0.

### Fixed

- evaluate, modularize, baseline, check: projects that share a name (`Application`, `Domain` in each service)
  were read as one, and nothing said so; modularize stopped with an error of its own. Such a project is
  named with its directories, `Orders.Application`, and so is a host that shares its name.
- A missing SDK: when `global.json` asks for one that is not installed, every command says so once, with the
  SDKs there are. For a `.slnx` the answer was "the solution's projects are all tests".
- evaluate, inventory: a project NuGet cannot read, such as Visual Studio's `docker-compose.dcproj`, no longer
  stops the restore of the whole solution.
- join: when the joined solution does not restore, the message names the package that is missing. It
  used to show a side line of NuGet's error. A package of a release minutes old is asked for again without
  NuGet's cache.
- convert under central package versions that each project turns on itself: the reference it added had a
  version, and the solution did not restore (NU1008).
- convert added FusionModules to a project whose framework, set by a property in `Directory.Build.props`, is
  older than net8.0.
- convert where `.editorconfig` raises every analyzer diagnostic to an error: MOD0015 and MOD0016, advice on
  what can move into a module, stopped the build convert starts with. They stay suggestions there: convert
  adds the two lines.
- convert refused a service whose consumer is registered by its own `AddScoped` and by MassTransit's `AddConsumer`:
  the second no longer adds it, and nothing else changes.
- convert: a service that uses types of other services' projects cannot start alone as a module. That is
  the reason given now, with their names. It was "a host composes something else than before".
- evaluate: "remove the reference" is said only where the solution's source compiles without it: the project
  itself and every project above it, with the packages the reference brings taken away too. The use of a
  reference by EF Core's migrations and by generated code counts.
- convert, join, `--dry-run` too: a project file or a Directory.Packages.props you edit while the tool works stays as you have
  it. The version the tool had raised in it was put back over your edit. What the tool writes is compared with what it read
  by content, so a file deleted, made or copied over meanwhile stops the writing as well.
- evaluate, convert, join: a relative project reference in Directory.Build.targets or Directory.Build.props is read from
  the project's folder, as MSBuild does.
- convert, join: a reference to FusionModules on a condition counts where MSBuild says it holds; the framework of a project
  that does not spell it out is MSBuild's answer too.
- join: a project file without an end tag, `<Project Sdk="…" />`, or with a comment after it, did not take the references.
- convert, join: a project file keeps its XML declaration, the comments around the Project element, and both kinds of line
  ending where it has both. A property set only for one configuration gets its value in every one.
- FusionModules.EntityFrameworkCore: on EF Core 9 and later, a module whose configurations have no public constructor was
  skipped, though EF Core applies them. Configurations it cannot create reach EF Core's own warning.
- The startup warning of two modules on one route no longer names a route for any method beside one for `GET`:
  such a request is answered, not a 500.
- `AllowInternalControllers()` keeps the application's own subclass of `ControllerFeatureProvider`; it was removed.
- join: `this /* comment */ WebApplication app` hides no extension method, and a folder named `..generated` is inside
  its solution.
- markers: a large file written anew took gigabytes to follow its lines.
- convert, join: a reference added to a project file is one line of its diff. Every tag was written anew, with its own
  spacing and quotes, and every line with the line ending of the machine.
- convert, MOD0016: a `using` inside the namespace, `using Core;`, is written in full in the new file. The converted project did
  not compile (CS0246).
- convert leaves the `DbContext` of a test project as it is.
- convert: with "Nothing to convert" the FusionModules reference it had added is taken back. A framework set in a file that
  `Directory.Build.props` imports is seen.
- evaluate, convert, join: project references written as a pattern (`..\BuildingBlocks\**\*.csproj`). evaluate asked to remove
  a reference that has no line of its own; it says to write the projects used in the pattern's place. convert and
  join did not see the projects such a pattern brings.
- evaluate, modularize: a project named as tests (`Orders.Tests`, `OrderingTests`) is one, without a test
  package of its own too. It was a service.
- convert, MOD0015: `builder.Host.UseSerilog(…)` and the like add no configuration, so what reads a connection
  string after them moves into the module. Each such `AddDbContext` stayed in `Program.cs`.
- convert: a collision of a type from the solution's own library is not taken for a package's because their names
  begin with the same word. The second run dropped its marker.
- evaluate, modularize: where MSBuild reads no project, its reason is shown, and git submodules not
  fetched are named. The answer was "the solution's projects are all tests".
- The failure of a build task is shown with its exception, not with lines of its stack.
- convert said "builds" of a solution whose own analyzers then stopped `dotnet build`. It runs them over what it
  wrote, lists their errors and exits with 1. The same for a program beside the service that uses the types of what
  is a module now (MOD0004), such as a migration service that takes the web project's `DbContext`.
- The analyzers' package keeps CA1812, "an internal class that is apparently never instantiated", from a module,
  its controllers and its entity configurations: the framework makes them.
- convert, MOD0015: a connection string read once and used by a health check too kept every `AddDbContext` in
  `Program.cs`. It is declared in both places now.
- convert, MOD0015: a name that means something else in the module's namespace is written in full. The converted
  project did not compile (CS0118).
- convert refused two more kinds of service with "a host composes something else than before": one with Wolverine,
  which copies each startup filter, and one on EF Core's in-memory provider, where a table has no name.
- convert: the markers of a service that keeps all its registrations in `Program.cs` were gone with the second run.
- A service that does not start: where its program catches the exception itself, that exception is shown. The advice
  names `--env <service>:NAME=VALUE`.
- convert: one service that composed something else after what convert moved left the whole solution not converted. The
  statements that register what differs stay in that service's `Program.cs` now, or all of them do where that is not enough;
  convert checks again and says so in the report.
- inventory, convert, join: an application that reads a file by a path relative to its working directory, such as a
  gateway's `Configuration/Ocelot`, did not start under the probe. It gets a copy of that file or folder.
- convert, join, compare: seed data with a value made anew at each start (Identity's `ConcurrencyStamp`, a password's hash,
  `DateTime.Now`) and a table named as EF Core names it anyway were differences. The first is a note, the second is nothing.
- convert names a reason that stops several services once, with the services, and what to do once. A failure of a package's
  build task is shown by its error, not by the last line of its stack.
- convert, join: a file that is not UTF-8 stays in its encoding. A UTF-16 file was written back as UTF-8.
- convert moves in one run what took two: a method that had a mapping taken out, and is startup work with the rest, goes with it.
- convert: a project that calls a changed method of a library is compiled again for the check. Its old assembly failed with
  `MissingMethodException`, and the solution was not converted.
- convert: a method of the solution that takes the builder's `ConfigurationManager` takes `IConfigurationManager`, as
  a module's builder has it, where its body allows. Startup work that returns `Task<IApplicationBuilder>` returns
  `Task<IHost>`. Neither compiled in the module.
- convert: a service that stopped at its migrations before, and now starts with its routing written out, composes the
  same. It was a difference.
- join: a statement of a program that goes into the module takes what the module's builder has: the web environment is cast,
  and a `ConfigurationManager` parameter of the solution's method becomes `IConfigurationManager`. A service's own
  method that adds a configuration source is a problem that says where it goes. They were compiler errors.
- join: where the tests use `WebApplicationFactory<Program>` itself, the advice can be followed: a class of their own.
  A problem is one line, whatever code it quotes.
- join: a rule of your own analyzers at a statement in the host's program is said to be that, with the lines for
  .editorconfig; it was "the module's own code, which the host does not see". A blank line follows a block there.
- convert: in a solution with one program its libraries are its own, and what they register moves. It stayed, "shared
  with another program".
- convert: what each module registers is read the same way in the first run and in the next ones. The next one added
  `service-collision` markers for what a program keeps. Services that start only after convert are named: their routes
  are compared in the next run.
- MOD0002 is not reported for an `IHostingStartup` that a program keeps in its own assembly, as the Identity
  templates do.

## 0.23.0 — 2026-12-25

What a user meets when something goes wrong, and how long the analysis takes.

### Added

- join: a service's address that nobody answers at after join. In a host join makes, a setting with
  the launch address of a service that is a module now gets the host's; where the code asks service
  discovery (`https+http://catalog-api`), the host's `appsettings.Development.json` says where the module
  is. What join does not write is at the top of the output, under "Before the first run".
- join, convert: a line when the solution has changes not committed, or is in no git repository.
- Exit codes 3, an error of the tool's own, and 130, stopped by Ctrl+C.

### Changed

- join, convert: the result is written whole or not at all. When one file cannot be written, those
  written already are put back and the file is named, exit 2. The same when a file was edited while
  the tool worked: the edit is kept.
- Ctrl+C stops the builds the tool started, takes back the package version it raised, and says that
  nothing was written.
- An error of the tool's own is one line and a file with the details, not a stack trace.
- `join --dry-run` works on a solution not converted yet. It stopped with "run convert first".
- `evaluate`, `modularize`, `baseline create` and `check` take about half the time on a solution of 18
  projects. They read the projects in parallel, and what MSBuild said about a project is kept for the next command
  until something it reads changes. `--no-cache` asks it again.

### Fixed

- A host that failed to start is probed again on the next run. The failure came from the cache, also
  after the database it needed was started.

## 0.22.0 — 2026-12-25

What a first run in an empty container showed: the package's README, then the tool's, on a small shop and
on Microsoft's eShopLite.

### Added

- `ValidateModules()`: a host that knows modules and has none loaded says so in the log, with their
  names: `Topology: modules: none; HOSTINGSTARTUPASSEMBLIES is not set, or names none of this host's
  modules: Catalog, Orders`. Before, it logged nothing and answered 404.
- join: `join-static-file`, files a service served by `MapStaticAssets` and the host does not, by name.
  It replaces a pair of comments with the number of the files alone. An inventory has the files, `staticFiles`.
- The repository's README starts with a host and a module that run. `docs/join.md` says how to choose
  the host.

### Changed

- join: a website made a module keeps working. Its `MapRazorComponents<App>()` goes into its module
  (it was an error, `'App' could not be found`), the host gets Blazor's scripts, and the pages link the
  host's bundle of styles.
- join: `--host` naming a module says what to do about it. convert's last line proposes a new folder.
- join: a module that opens another service's database, by a connection string that service brought
  into the host join made, is a `join-dbcontext` marker on the first run. It was a line, "not a
  difference of the code", and exit 0; the second run, with the host's settings on the disk, left the marker.
- convert, join: a solution below its repository's root (`src/Shop.slnx`) builds in the copy. The
  copy has the files of the folders above it and what their `.props` and `.targets` import. Without
  them join stopped at "the joined solution does not restore".
- evaluate: a library the modules share, or one taken for its wiring, is no `wide-radius` finding, and
  neither is one fewer than five projects depend on. For a solution that has modules, the first step is
  `baseline create`, not `modularize`.
- topology `--modules`, evaluate: a service that only a constructor takes counts as needed. Without
  it the host fails when the class is resolved, in Development already at start, and the report said
  that nothing was missing.
- modularize: the solution's one contract library is used whatever its name begins with. A second one was
  proposed beside it.

## 0.21.0 — 2026-12-25

### Changed

- MOD0016: `context.Set<Order>()`, written inside an expression tree, names the entity shortly and the file
  imports its namespace. The full name stays where the import could change what the file's other names mean.
- convert: the report calls a project that the deployment does not run by its name, not its path.
- join: what it adds to an AppHost's chain of calls stands one call a line.
- join: a registration in a library several services call is one problem that names them all, not one for
  each service. Two long arguments are shown from where they differ.

### Fixed

- convert, join: right after a release NuGet may not see it for half an hour, and the run was refused with
  advice to add nuget.org. The sources are now asked again without NuGet's HTTP cache.

## 0.20.0 — 2026-12-24

### Added

- convert, join: a program that keeps its statements in local functions called once
  (`ConfigureServices(builder);`) is converted as any other. Its module used to be left empty.
- MOD0015: `using (var scope = app.Services.CreateScope()) { … }`, a `try` and a block that use only the
  application's services move into the module as startup work.
- join: a module that opens the host's database gets a `join-dbcontext` marker: the host's settings had a
  connection string the service ran without. Another setting of the host's it reads that way is a note.
- convert, join: with a `.slnf`, the services left outside and the projects outside that use what was
  changed are named.
- join: a `.slnf` beside its solution is taken; the host is added to both. A new host used to be refused
  after the whole build.

### Changed

- convert, join: a host that stopped before it mapped all its endpoints, or did not start in time, is
  compared as far as it was read, and the verdict says so. The run used to be refused.
- convert, join: a project the deployment runs twice is one module, named as the project is.

### Fixed

- join: the verdict no longer says "passed" when the hosts differ in something it has no line for.
- join: "Move the statement into the module" names a place where the code compiles.
- join: a resource of the AppHost that has no variable is given one.
- convert: the marker on a controller's route stands in the controller it is about.
- MOD0016: `ToTable(t => …)`, which only configures the table, is no longer taken for its name, and the
  table keeps the `DbSet`'s.
- MOD0015: the namespace of a handler's attribute (`[FromBody]`) goes to the module with it.

## 0.19.0 — 2026-12-24

### Changed

- convert, join: the console gets a short report: what is left to you, what will differ in one host, what
  was verified. The whole report goes to a file the last line names; `--details` prints it as before.
- `inventory`, `topology`, `compare`, `markers`: a wrong command line or input is exit code 4, as of every
  other command; it was 1.
- join: in the JSON of `--report`, what join did is in `steps`; `notes` keeps what you are to know.
- [Feature maturity](docs/compatibility.md#feature-maturity): which commands are stable from 1.0, and what
  exactly is kept.

### Fixed

- convert: a package with a known vulnerability is no longer reported as a project that failed to load.
- join: the line of the host's `Program.cs` a note names is the one it has there; it could be past the file's end.

## 0.18.0 — 2026-12-24

### Added

- `dotnet modules <command> --help`: each command has a help of its own, with its exit codes.
- join: `--report` has `phases`, the time of each stage; they are printed too, but with `-q`.

### Changed

- join, convert: a solution join has just built is not built, restored and loaded again. On two larger
  solutions the first join took 10 and 30 % less time, a repeated one about a third less; on a small
  one nothing changed.
- The command line: an option of one value given twice is an error; before, the last one won.
  `--option=value` and `--option:value` are taken.

### Fixed

- join, convert, evaluate: a worktree under `.claude`, and a repository below a folder named `bin` or
  `obj`, are read as any other.
- join, convert: your own extension methods of generic types and those in C# 14 `extension` blocks are
  found; so is a FusionModules reference in `Directory.Build.props`.
- convert: two web applications that sign in by OpenID Connect and keep the user in a cookie, as eShop's
  storefront and its webhook client, get a marker. convert gave each cookie scheme a name of its own and
  wrote it into `[Authorize]`, which sent the user to the cookie's `/Account/Login`; its own check then
  refused to write anything.
- join: an `.editorconfig` it wrote is named by its path from the current folder, as every other file.
- join: a launch profile's settings are read whatever the case of their names.
- A project whose name only ends in the letters "tests", such as `Contests`, is not taken for a test
  project.

## 0.17.0 — 2026-12-24

### Added

- join, convert: the FusionModules packages of the solution are raised to the tool's version before
  anything else. What the tool writes needs it: an older package gave join's own code a compile
  error (CS0115).
- convert: adds the `FusionModules` reference to every web service and worker when no project has it.
- join: publishes the host in the copy. A solution that builds but does not publish — two modules'
  files at one path, NETSDK1152 — is exit 2, with the file to change.
- join: a service's own method that takes the `WebApplication` or its builder, such as
  `UseApiServices(this WebApplication app)`, is replaced by its statements. It was a compile error
  and an edit by hand.

## 0.16.0 — 2026-12-23

Found by taking [a second application](docs/experiments/run-aspnetcore-microservices.md) through the
tools.

### Added

- join: `join-exception-handler`, a marker for an `IExceptionHandler` that answers every exception in
  a host where another module has an error page or a handler of its own. That page was never shown,
  and join's report said "middleware order ✓".
- convert: a `one-per-process` marker for two services' Marten stores. Only join named them before, a
  step later.

### Fixed

- join: a host with a module that has pages or a `wwwroot` could not be published when both have an
  `appsettings.json` (NETSDK1152): the module's files are no longer published. In a solution joined
  before, add `<Content Update="appsettings*.json" CopyToPublishDirectory="Never" />` to that
  module's project. The report says that publishing is not verified.
- join: a file that such a module copies by `<Content Update>` was not copied any more: the update
  became a `<None Update>`, and with the Razor SDK a `.json` or `.config` stays `Content`.
- join: a statement that calls the solution's own `UseXyz(this WebApplication)` is no longer to be
  moved into `Module.Configure`, where it does not compile: its body is to be written in the program.
- join: reading a setting in a module and in the host is not a `join-twice` marker.
- join: the verdict names the markers still open that no difference shows, instead of "Structural
  verification passed." alone; a place in a marker's title starts at the repository's root, as the
  others do.
- join: for two `UseExceptionHandler` the note says which one answers, not "keep one".
- modularize: a web program that references no other project (a reverse proxy) is a service, not
  another's "migrator or seeder".
- evaluate, check: a folder that only generators write (`obj`) is in no cycle, and no link to it is
  advised to be cut. A baseline of a folder level may show fewer cycles.
- convert: a place in a file it is about to create is printed right when the solution is in a
  subfolder (`src/…`, not `src/src/…`).

## 0.15.0 — 2026-12-23

### Added

- topology: `--modules <module>...` says what a list of modules lacks — a module whose types one uses, a
  service, an entity that only a module left out gives — with the place, and the smallest list that lacks
  nothing, as `HOSTINGSTARTUPASSEMBLIES` takes it. Exit code 2 when something is missing. Without names, the
  smallest list of each module ([docs/topology.md](docs/topology.md)).
- evaluate: a service a module can do without (`GetService<T>()`, `IEnumerable<T>`, a parameter with a
  default) is marked optional; `optional` in the JSON.

### Fixed

- evaluate: "Checked at startup" is yes only where the module's own project uses the other module's types.
  It was yes for any reference, a library's or an unused one too, which the runtime does not check.

## 0.14.0 — 2026-12-23

The tools take the modules from the code: a project with a `ModuleBase` and the libraries only it uses.
There is nothing to declare; `.fusionmodules/boundaries.json` works as before and is for modules that the
projects do not show.

### Added

- evaluate: the section "Modules", for a solution with two or more: what belongs to each, which libraries
  are shared, and what each module needs of another — a service another registers, an entity another
  configures — with its place, and whether a missing one is found at startup
  ([docs/evaluate.md](docs/evaluate.md#if-the-solution-has-modules)).
- baseline, check: the level `modules`. `check` reports a library of one module that another starts to
  use, by the reference in the `.csproj`, before anything is called; it does not fail for that
  ([docs/check.md](docs/check.md#when-a-library-gets-another-user)).
- modularize: the variant `now-modules`, the modules the solution has. A type in any library of its own
  module is at home, no step makes a module of what is one, and where the features lead back to the same
  modules the report says that there is nothing to propose.
- convert, join: the last line of a run with nothing left names the next command.
- Each package's README says what the package is for, when not to take it, and leads to a first result;
  the code in them is compiled and run against the packages before a release.

### Changed

- baseline create: with two or more projects that have a `ModuleBase` and no level given, the level is
  `modules`; it was `projects`. A baseline there already keeps its level.
- modularize: for a solution whose modules are single projects, `now-modules` stands where `now-projects`
  did; the division is the same.
- join: `--accept` needs `--why <text>` — a decision whose reason is "accepted on a date" tells its
  next reader nothing. It takes `--subject <glob>` too, the markers about one thing rather than all
  of a kind, and the report names each it took.

### Fixed

- join: a null in `.fusionmodules/join-decisions.json` — the list, a decision, its kind, subject, why
  or a line of its code — is an input error that says so (exit 4), not an exception (exit 2).
- join: the verdict names the decided markers no comparison shows (`join-name-registry`,
  `join-default-scheme`, …) and the services left out of the host by decision; it said "Structural
  verification passed" and no more.
- modularize: one host with its modules beside a program that loads none (the joined eShop and its
  webhook receiver) is one host with modules, not "2 services, none a module yet" to convert and join;
  a note names the program, and no step touches it.
- modularize: under `now-modules` a library says how many modules use it (it said 0), and a program
  is not said to have a `ModuleBase`.

## 0.13.0 — 2026-12-22

### Fixed

- evaluate: the next command it suggests names the input from the current folder and keeps
  `--no-inventory` — `evaluate Host/Host.csproj --no-inventory` suggested `modularize Host.csproj`,
  which was not found (exit 4).
- evaluate: without the inventory its summary says the hosts were found and not run, not
  "probed".
- join: a service's name answers at the host's https endpoint too, where the host has one
  (`services__<name>__https__0`, set only when the endpoint exists). With the http entry alone,
  `https://basket-api` fell back to DNS and was not found, and `https+http://ordering-api` took the
  http entry, which the host redirected to https without the Bearer token (eShop's redo).
- join: an endpoint that lets every caller in, "anonymous" in one and "no authorization" in the
  other, is a line, not a marker — they differ only under a fallback policy, which the line names
  (eShop's 8 markers on Basket's gRPC).
- join: an authentication scheme the host's own code registers by a constant
  (`AddPolicyScheme(AuthenticateScheme, …)`) is the host's decision, as one named by a literal is.
- join: the `join-default-scheme` marker names the host's policy schemes as the way when several
  modules need several schemes, and says that an endpoint naming a scheme authenticates again and
  replaces a user already set — what broke eShop's functional tests (401).

### Added

- join: `.fusionmodules/join-decisions.json` and `--accept [join-<kind>] --why <text>`
  ([docs/join.md](docs/reference/join.md#decisions)): a marker that names what is so on purpose is decided
  once, with the reason, and is no marker on later runs — until what it is about changes. The report
  lists what is decided, and the verification does not call it the same. eShop's rerun after its
  in-process calls had 16 such markers.
- join: a `join-entry-assembly` marker at each `Assembly.GetEntryAssembly()` in code a module
  reaches, not the host's own, instead of the line it was: in one host it is the host's assembly
  (eShop's event log found no event types there, and placing an order failed). One compared with a
  name asks which process runs, and is neither.

### Changed

- The documentation has a short page for each command (what it does, when to use it, a first run,
  what to do next) and an index, [docs/README.md](docs/README.md). The details moved to
  [docs/reference/](docs/reference/); links to a section of `docs/inventory.md`, `evaluate.md`,
  `modularize.md`, `convert.md` or `join.md` now point there.

### Security

- YamlDotNet 18.1.2, for [GHSA-r5w3-c3gf-w53h](https://github.com/advisories/GHSA-r5w3-c3gf-w53h):
  a crafted YAML file could exhaust the stack of the tool that reads it.

## 0.12.0 — 2026-12-20

### Fixed

- convert's and join's verification: the item of `--verify-command` is "your command", not
  "functional behaviour": a command of unit tests passed is not the application's behaviour.
- join: the host's own `UseAntiforgery()`, in a program that leaves routing to `WebApplication`, is
  taken out where join writes `UseModuleRouting()`: before routing it saw no endpoint, and the
  joined pipeline had two (eShop's WebApp).
- join: a host's `MapForwarder` to a module of its own is named as one — the request leaves the
  process and comes back to the module's path — not as an address that points at another service.
- join: a local two programs declare with the same value of the builder's — eShop's
  `withApiVersioning`, `AddApiVersioning(…)` in three programs — is one local in the host, and the
  call that uses it one call: no `own-call` problem to edit by hand. A local of another value, or
  a new object (`new List<string>()`), is still each program's own.
- convert: the `content-root` marker names the program's reads too — join moves them into the host
  or the module, and stopped on them a round after convert's (eShop's Catalog pictures).
- join: a gRPC module under a host with an https endpoint — HTTP/2 by TLS — is a problem of the
  clients that call it by `http://` only, at their lines; none, a line. The module's
  `Protocols: Http2` asked for an Http2 endpoint even after the clients called by https.
- A MODULE-JOIN marker whose place is a line inside a statement stands above the statement, not
  between its lines (eShop's content-root marker in Catalog's `AddKeyedSingleton(…)`).
- join: a line of the host's program named in a note ("points at", "MapForwarder to") is its
  line in the program as written: eShop's forwarder was `Program.cs:143` of a program of 51 lines,
  counted before the usings the host does not use were taken out.
- Docs: a pre-release tool is installed with `--prerelease` or `--version`.

### Added

- `ModuleBase.ConfigureRouting(IApplicationBuilder)`: a module's middleware between routing and
  authentication (`UseIdentityServer`, middleware that reads the chosen endpoint). The host's
  `UseModuleRouting()` calls it for every module in the process; a module that overrides it in a
  host without `UseModuleRouting()` fails at startup and says so ([docs/runtime.md](docs/runtime.md)).
  join writes what one service alone had there into its module's `ConfigureRouting`, not the
  host's program: eShop's host, started with Catalog alone in its functional tests, no longer
  fails for want of Identity's services.
- join: a `join-name-registry` marker where two modules give their own types of one name to a
  generic method of the solution's that keys a registry by `typeof(T).Name` — eShop's
  `AddSubscription<T, TH>`, whose `EventTypes[typeof(T).Name]` holds one type of a name in one
  process, so the other modules' handlers of the event were never called, without a word.
- join: a module's test fixture gives the host the settings the AppHost gives the host's resource
  (`IdentityUrl`, `CallBackUrl` in eShop; an endpoint as `http://localhost`): the host's own
  code reads them, and the module's functional tests start the host now.
- `join --setting <key>=<value>` (repeatable): the one value of a key in one process. The host's
  settings get it and the modules' values of it are no conflict; the key-conflict Do names the
  option where one value is the answer (code the modules share reads the key, or a package does).
- join: a policy scheme of the host's that forwards to a module's own scheme ends that module's
  `join-default-scheme` marker, with a line: eShop's redo wrote the forwarding by hand, and the
  next run wrote the four markers again.

## 0.11.0 — 2026-12-20

### Fixed

- The probe of a host whose entry point fails and disposes its container (`await using`) before the
  probe reads the host's lifetime reports the endpoints read at the disposal, not an
  `ObjectDisposedException` of its own and no endpoints.
- A `--work-dir` inside the solution's tree no longer makes join's copy of the sources copy itself
  until its path is too long.

### Added

- Declared boundaries, `.fusionmodules/boundaries.json` ([docs/boundaries.md](docs/boundaries.md)):
  modules by namespace or project glob, pairs declared separate, and what is shared. `check` keeps
  them at the new level `declared`, each separation a forbid rule both ways; `evaluate` reports the
  separations crossed, with where, as its first finding; `modularize` does not merge the features
  of two declared modules, names a module after the declared one most of its types are in, and
  says when a module's types lie in several. `--boundaries <file>` for all of them;
  `schemas/boundaries.schema.json`.
- `convert` and `join` end their report with what they verified — build, start, endpoints, DI
  registrations, middleware order, hosted services, health checks, authentication schemes,
  DbContexts — and what no run verifies, and the guarantee given: "structural verification
  passed", with differences, or not verified ([docs/join.md](docs/reference/join.md#what-was-verified)).
- `--verify-command <cmd>` on `convert` and `join`: your command, run in a copy with the result
  before it is written; not exit 0, nothing is written (exit 2).
- The eShop bench grows to the full set and runs before every release: modularize against the
  modules the manual migration made, evaluate of the original and of the manual migration's end,
  convert with eShop's unit tests as `--verify-command`; a result that is not the reference stops
  the push to nuget.org.

## 0.10.0 — 2026-12-20

### Added

- `dotnet modules baseline create` and `dotnet modules check` ([docs/check.md](docs/check.md)): the
  dependencies between the modules of a level, committed in `.fusionmodules/baseline.json`, and the
  code compared with them. Fails (exit 1) on a dependency that makes or grows a cycle, on a new
  dependency `.fusionmodules/check.json` forbids, and on a threshold it sets; lists every dependency
  added with its file and line. Markdown, JSON and SARIF.
- A GitHub Action, [.github/actions/check](.github/actions/check/action.yml): the check's summary
  on the job, annotations on the lines, a comment on the pull request. This repository checks
  itself with it.

## 0.9.0 — 2026-12-20

### Added

- `evaluate` and `modularize` open with a summary — the size, up to five findings with what to do
  and the evidence, and one first step — on the console and at the top of the report.
- `modularize`: every proposed module says why (`reasons`): its own types, the types it shares and
  with whom, the contracts it needs, cycles, its entries and the calls that could not be resolved.
- `--format html`: one page, offline, with the report inside it — graph, matrix, change impact,
  modules with their reasons, steps.
- The JSON reports' schemas in [schemas/](schemas), checked against the reports the tests make.
- [docs/experiments/eshop.md](docs/experiments/eshop.md): `modularize` against eShop's manual migration,
  and `evaluate` at each of its 37 commits; what they showed is in the commands' Known limits.

### Changed

- The JSON of `evaluate` and `modularize` is `schemaVersion` 2 (`summary`, `reasons` and the fields
  they need added). `evaluate --compare` still reads version 1.

### Fixed

- `modularize`: a module grouped from a project's root folder is no longer named with a trailing
  dot (`eShop.EventBusRabbitMQ.`); a module whose types are in a framework's namespace
  (`Microsoft.AspNetCore.Hosting`) is named by its folder, and modules of the same name in
  different projects by their project (`Identity.API.Extensions`) before a number.

## 0.8.0 — 2026-12-20

### Added

- `dotnet modules modularize` (preview): the modules a solution could have, the variants on a
  front, and the steps to the one chosen ([docs/modularize.md](docs/modularize.md)).
- `topology -o` writes what it prints as JSON.
- MOD0004 also reports an extension method of a module's that the host calls through a namespace
  it imports.
- Each package carries a README of its own on nuget.org, its links pinned to the release's tag.
- [docs/compatibility.md](docs/compatibility.md): SDKs, target frameworks, EF Core, the tool's
  runtime.
### Fixed

- The analyzers and generators load in the compiler of .NET SDK 8 (Roslyn 4.8 to 4.11). Built
  against Roslyn 5.3, 0.7.0 was refused there with CS9057, and a host's `ValidateModules()` did not
  exist (CS1061). They are now built against Roslyn 4.8; C# 14's extension blocks are still
  recognised under a compiler that has them.
- `join`: a chain of `Use…` calls that is the statement of an `if` or an `else` without braces is
  split into a block, so every call stays under its condition; before, the calls after the first
  ran unconditionally.
- `join`: a chain is split only after calls that return the application builder — a `Use…` of the
  solution's own that returns another builder keeps its chain whole.
- `join`: the method a statement calls first is read from its first call; central package versions
  are read in one place.
- `evaluate`: an MVC controller's entries are its actions, not a filter.
- `convert`: a solution whose restore fails, leaving FusionModules unresolved in its services, is a
  failure (exit 2) that names the restore's errors; before, every service was "not taken — the
  project does not reference FusionModules" and convert exited 0.
- The first two samples' READMEs run: their hosts multi-target, and `dotnet run` needs `-f`.

## 0.7.0 — 2026-12-17

- `dotnet modules evaluate` (preview): reachability from the entry points, coupling and cohesion
  at each level, change radius, Git history, `--compare` between two evaluations
  ([docs/evaluate.md](docs/evaluate.md)).

## 0.6.0 — 2026-12-15

- `join` and `convert` without `--keep-contexts`: the contexts of one database become one context
  of the host.

## 0.5.0 — 2026-12-10

- `dotnet modules join` (preview): the services of a solution into one host, each a module —
  proved in a copy, or not written ([docs/join.md](docs/join.md)).

## 0.4.3 — 2026-12-03

- The tool reads compose files with YamlDotNet again; the repository's own analyzers tightened.

## 0.4.2 — 2026-12-03

- `FusionModules.Tool` packed and validated: `inventory`, `compare`, `topology` and `convert`
  ([docs/convert.md](docs/convert.md), [docs/inventory.md](docs/inventory.md)).

## 0.4.1 — 2026-11-20

- MOD0017: a table or an entity mapped by two modules fails the host's build; EF Core's
  `CheckModuleTableOwners` refuses the same at startup.

## 0.4.0 — 2026-11-18

- `net11.0`.
- MOD0015 and MOD0016: a program and its contexts converted to a module; MOD0001 reports public
  SignalR hubs and page models.

## 0.3.0 — 2026-11-07

- `FusionModules.EntityFrameworkCore`: the model composed from the loaded modules.
- `FusionModules.Testing`: a host per topology for integration tests.
- Topology checks at startup, and MOD0014 in the host's build.

## 0.2.0 — 2026-11-07

- New rules and the builder API; rules and public API recorded as shipped.

## 0.1.0 – 0.1.2 — 2026-09-22 to 2026-09-24

- `ModuleBase`, the first analyzers, the samples.
