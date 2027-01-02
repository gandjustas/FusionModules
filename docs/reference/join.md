# `dotnet modules join`: reference

> Every option, rule and limit, to look things up in. For what the command does and how to use it,
> read [join](../join.md).

`join` puts the services of a solution into one host, each as a module. It starts from what
[`convert`](convert.md) makes: every service a module of its own project.

1. **All or nothing.** Either everything is proved and written, or nothing is, convert's result included. After exit code 2
   `git status` is as before the run.
2. **Exit code 0 is a proof** that the joined solution builds, that its host starts, and that it composes what the services
   composed: registrations, hosted services, endpoints, `DbContext`s, authentication schemes. Differences you
   [decided on](#decisions) are listed every time.
3. **Every problem and every marker has a place and one thing to do.** The edit is yours: join writes no fix it has not proved.

What it does not prove is under [Known limits](#known-limits).

- [Options](#options), [exit codes](#exit-codes), [what was verified](#what-was-verified).
- [What join does](#what-join-does), step by step; [DbContexts](#dbcontexts).
- [Problems](#problems), [markers](#markers), [decisions](#decisions), [running it again](#running-it-again).

## Options

```
dotnet modules join [solution] --host <project> [options]
```

| Option | |
|---|---|
| `--host <project>` | The host: a project file, or a directory to make one in. A new host is a web project of the modules' highest framework, added to the solution. |
| `--dry-run` | Everything but the writing, with the same output and exit code. |
| `--verify-command <cmd>` | Your command (`dotnet test …`), run in a copy with the result before anything is written. Not exit 0: nothing is written. |
| `--setting <key>=<value>` | The one value of a key the services disagree on. Repeatable. `Identity__Url` is `Identity:Url`; `Items:0` is one item of a list; a list or a section is given whole as JSON, `--setting 'Items=[1,2]'`. |
| `--keep-contexts` | Each module keeps its own `DbContext`. Given once, it holds for [later runs](#decisions). Without it, contexts of one database [are merged](#dbcontexts) where that can be proved. |
| `--accept [join-<kind>]` | On a joined solution: the differences join marks, of this kind or all, are intended. See [Decisions](#decisions). |
| `--subject <glob>`, `--why <text>` | With `--accept`: only the markers about what matches; and the reason, which is required. |
| `--details` | The whole report in the console. Without it, the console has what is left to you, and its last line names the file with the rest. |
| `--report <file>` | The report as JSON: modules, files, markers, problems, `steps`, `notes`, `verification`, convert's report, `phases`. |

The other options are [`inventory`'s](inventory.md#usage): join builds and starts the services itself.

## Exit codes

| Code | Meaning | Written |
|---|---|---|
| 0 | Joined. The host composes what the services composed, but for what is decided. | Everything |
| 1 | Something is left to you, as `MODULE-JOIN` comments. Join's own (`join-…`): the solution is joined. Convert's: join has not begun, and they come first. | Everything; only convert's result if the comments are convert's |
| 2 | A problem: something does not build or start, a key has two values, a program cannot be moved, `--verify-command` failed. | Nothing |
| 4 | The command line or its input is wrong. | Nothing |

Codes 3 and 130 are [every command's](../compatibility.md#exit-codes); nothing is written with either. If a file cannot be written, or
changed while join worked, those written already are put back.

## What was verified

The report ends with what the run checked and what it did not:

```
What was verified:
  ✓ builds
  ✓ host starts
  ✓ endpoints
  …
  ✓ your command: dotnet test tests/Functional: exit 0
  ? authentication behaviour — not verified: the schemes are compared, not which user a request is
  ? data and migrations — not verified: no database is opened: data is not moved, migrations are not run
Structural verification passed; your command passed.
```

✓ verified, ≠ differs and is marked in the code, ≈ differs as decided, ✗ failed, · not reached, ? not checked by any run. In the JSON the
`guarantee` is `structural`, `structural-with-differences` or `none`.

**`--verify-command`** runs from the solution's directory in a copy, by `cmd /c` on Windows and `/bin/sh -c` elsewhere, for at most 60 minutes.
The copy is of the solution's folder without `bin`, `obj` and `.git`. Of the folders above it, it has the build files
(`Directory.Build.props`, `nuget.config`, `global.json`…) and what they import, not other sources.

## What join does

1. **Builds** the services, the host, the projects that reference them (tests, an AppHost) and what those reference. A project outside
   that set is not built, and a line says so. One that only references the services and does not build is left as it is, with a line. A
   service, the host or a library of theirs that does not build is a problem.
2. **Runs convert**, with the host left out. Its markers or problems end the run.
3. **Makes or takes the host.** It references each module with the alias `modules`, and its launch profile names them in
   `ASPNETCORE_HOSTINGSTARTUPASSEMBLIES`.
4. **Merges the [settings](#settings)**, **5. the [programs](#programs)**, **6. makes the services [libraries](#libraries)** and
   **7. mends [what is around them](#tests-the-apphost-and-addresses)**.
8. **Proves it.** A copy with the result is built, the host is started without its databases, and what it composes is compared with what the
   services composed after convert. What differs gets a marker at its cause.
9. **Writes** everything at once, for exit codes 0 and 1.

### Settings

The services' `appsettings*.json` and launch profiles go into the host's files of the same name.

- **One key with two values** is a problem. It names every place and value, and says where the code reads the key: a module can read its own
  value there, or `--setting` gives one for all. A list is compared whole.
- **`Logging`**: the host's levels apply, with a line.
- **`Kestrel`**: endpoints are the host's. A module that served gRPC without TLS needs an `Http2` endpoint. A new host gets one,
  `grpc`, at the address the service had; for a host of yours, the problem says what to add. A client that calls the module by `http://`
  while the host serves HTTP/2 by TLS only is a problem at its line.

### Programs

What convert left in each `Program.cs` goes into the host's program:

- registrations before `Build()`; a registration that names the service's own code into its module's `ConfigureServices`;
- a library's client that only one service uses (`builder.AddRedisClient("redis")`) into its module too, where no other program, module or
  the host's code makes the call or registers of that library. What belongs to the application (`AddGrpc`, `AddControllers`) stays in the
  host's program;
- the pipeline in one order: exception handling, HSTS and forwarded headers first; then each middleware on the side of routing and
  authentication it stood on in its service; then the endpoints; last what ends the pipeline (a SPA, Ocelot);
- what one service had between routing and authentication (`UseIdentityServer`) into its module's `ConfigureRouting`. What several had there
  stays there once, between a `UseModuleRouting(authentication: false, …)` and the calls it leaves out;
- a statement that is the same in several programs once; so is what a pipeline makes once (Swagger, OpenAPI);
- a method of the solution's own that makes the builder or is given the application is replaced by its statements;
- `MapRazorComponents<App>()` into its module's `Configure`, if it is the only Blazor app;
- local variables with a clashing name get the service's name as a suffix.

The service's `Program.cs` is deleted. Types it declared stay, in `ProgramTypes.cs`.

These are problems at their lines, because one process has one of each: a middleware the services have on different sides of authentication; an
`AuthorizeFilter` in MVC's options; files found by the content root; two `AddMarten` with their own options; one method of the solution's called
with different arguments; a second Blazor app.

### Libraries

- `OutputType` goes; `Sdk.Web` and `Sdk.Worker` become `Microsoft.NET.Sdk`, or `Sdk.Razor` with views, components or a `wwwroot`.
- `AssemblyName` is stated. The tests see the internals (`InternalsVisibleTo`).
- What reflection finds among public types stays public (Carter modules, MassTransit consumers, view components…), listed in the module's
  `.editorconfig` with the reason.
- `wwwroot` is served where it was, or under the service's path if the host has a file of that name.
- FusionModules' own fixes (MOD0001 to MOD0012) are applied until none is left.

### Tests, the AppHost and addresses

- **Tests**: `WebApplicationFactory<Program>` becomes `ModularWebApplicationFactory<…>` with the module's name.
- **AppHost**: the services' resources become one, of the host, with what they had.
- **Addresses**: a joined service's own address in the host's settings becomes the host's, and service discovery gets
  `services:<name>:http`. What join leaves is under "Before the first run" in the output.
- **Compose files, Dockerfiles, Kubernetes manifests, gateways** and code outside the modules that points at a joined service are named, as
  `file:line — points at <service>, which is a module of <host> now`. They are not edited.
- **A service left out**: one that has a module and that no deployment runs is the problem `not-deployed`; one without a module gets the marker
  `join-not-joined`. To keep a service out on purpose, take its FusionModules reference out.

## DbContexts

Without `--keep-contexts`, contexts of **one database** (provider, server, port and database name; for SQLite, the file) become one context of the
host, as in [samples/03-modular-data](../../samples/03-modular-data/): the host's `ApplicationDbContext` composes its model from the modules, and
`DbContext` resolves to it.

A context is merged only when it

- derives from `DbContext` itself, and has nothing of its own beyond its options and its entities' configurations: no `SaveChanges`, no
  `OnConfiguring`, no interface, no constructor with services;
- is registered once, by `AddDbContext<X>(options => …)`, with the same options as the others of its group and no migrations assembly of its own;
- is declared in the module's own project, and named only where `DbContext` can take its place;
- maps no table and no entity that another of the group maps.

One group is merged, the largest. Every context that stays has a line that says why.

join then writes `<host>/ApplicationDbContext.cs` and its registration with `UseModules(…)`, deletes the modules' registrations, and puts
`DbContext` where the old type was. A context's class goes unless its migrations name it.

**Migrations are yours.** join neither makes nor moves any. The host's context needs a baseline migration, marked as applied in each existing
database: scenario C of [data.md](../../skill/skills/fusion-modules-migration/references/data.md). Until then `Migrate` applies nothing.

The proof includes the model: the host's context has every entity of the contexts it replaces, line by line.

## Problems

One line each: the place, what is wrong and why, and one thing to do.

```
Alpha/appsettings.json(3,1): join settings: Site:Title is 'Alpha' here (Alpha); 'Beta' in Beta/appsettings.json:2 (Beta). One process has one value of a key Do: …; then run join again.
```

Paths are from the current folder; in the JSON report they are from the solution's. The JSON has `stage`, `file`, `line`, `column`, `code`,
`message` and `do`:

| Stage | Codes |
|---|---|
| `build` | the compiler's or MSBuild's at their places; `build`, `built-again`, `build-limit` |
| `convert` | `convert`: its report is printed |
| `program` | `program` (a statement join cannot move), `own-call`, `pipeline-side`, `pipeline-chain`, `module-order`, `global-filter`, `content-root`, `package-store`, `service-collision` |
| `settings` | `key-conflict`, `grpc-endpoint`, `grpc-client` |
| `tests`, `apphost`, `deployment` | `test-fixture`; `apphost`; `not-deployed` |
| `fix` | `restore`: the joined solution does not restore |
| `verify` | the compiler's, at the moved statement's line in its service; `host` |
| `start` | `start`, `service-collision`, `once-per-process`, `auth-scheme`, `missing-file`, `grpc-client-name`, `no-modules` |
| `input` | `input`; `not-built`, a project the solution's configuration leaves out |
| `write` | `write`: the file that could not be written |
| `internal` | `exception`: run again with `--report`; if it repeats, it is a defect of FusionModules |

Problems of `program` and `settings` do not stop the build and the start of the copy, so what those find comes in the same run.

## Markers

A `MODULE-JOIN` comment says what differs, why, one thing to do, and ends with "Then delete this comment." It stands at the line that names what
differs, or at the module's class or the host's program. `dotnet modules markers` lists join's and convert's together.

| Kind | |
|---|---|
| `join-endpoint`, `join-registration`, `join-framework-registrations`, `join-hosted-service`, `join-health-check`, `join-authentication-scheme`, `join-dbcontext`, `join-model`, `join-environment`, `join-status`, `join-error`, `join-difference` | The host composes this otherwise than the services did |
| `join-default-scheme` | Endpoints or code that name no scheme now authenticate with the host's. Also: the host's policy scheme chooses `Bearer` by the `Authorization` header alone, and a request without a token gets a login page, not 401 |
| `join-https-redirection` | The host redirects http to https for every module, and the services of some did not: their clients over http get a 307 |
| `join-signing-key` | IdentityServer's `AddDeveloperSigningCredential()` reads `tempkey.jwk` in the working directory, now the host's folder: the service's key is not read, and the host makes another |
| `join-identity-server-scheme` | IdentityServer takes its login page from the default scheme's cookie, and the host's default is another: its options need `CookieAuthenticationScheme` |
| `join-dbcontext` | Also: a module opens the host's database, by a connection string its service did not have |
| `join-static-file` | A file a service served, and the host does not |
| `join-consumer-endpoint` | Two modules' MassTransit consumers of one name would share an endpoint |
| `join-name-registry` | Two modules' types of one name in a registry that goes by `typeof(T).Name` and holds one type of a name; not where it adds each to a collection |
| `join-twice` | A call in a module that the host's program makes too |
| `join-exception-handler` | A module's handler answers for every module's exceptions |
| `join-entry-assembly` | `Assembly.GetEntryAssembly()` in a module is the host's assembly now. Names the types that several modules have: look them up by `Type.FullName` |
| `join-not-joined`, `join-not-compared` | A service without a module; one that did not start before the join, so there is nothing to compare |

## Running it again

The state is read from the code. A run on a joined solution takes join's markers out, checks again and writes them anew; a marker whose cause is
fixed goes.

It compares with `<host>/Properties/modules-before-join.json`, the services' inventory after convert with its secrets masked. **Commit that file.**

After exit code 1 or 2, fix and run again until 0: one build error can hide another.

## Decisions

A marker comes back for as long as its reason is there. When the difference is intended, say so once:

```
dotnet modules join MySolution.slnx --host src/Host --accept join-registration --why "in-process calls"
```

It goes into `.fusionmodules/join-decisions.json` beside the solution. **Commit it**: it is the list of what the host does otherwise, and why.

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

- What is decided is no marker and no exit code 1. The report lists it, and marks it ≈.
- **A decision holds for what it was made about**: the whole `subject`, and the lines in `code`. When one of them changes, the marker is back. A line
  that only moved does not matter.
- One that is no longer found is a note: take it out.
- `"keepContexts": true` is there once a run was given `--keep-contexts` and a module has a `DbContext`: later runs of `join`, and of `convert`, keep the
  contexts without the flag. Take the key out to have them merged.
- `--accept` takes nothing on the run that joins the services, never a problem (exit code 2), and never `join-not-compared`, `join-error`
  or `join-status`.
- The file can be written by hand. An unknown key, or a decision without a `why`, is an error (exit code 4). `--accept` writes the file anew, without
  comments.

## Known limits

**Authentication**
- `join-default-scheme` names the endpoints and the code that reads the user. It does not see Blazor's authentication state, `<AuthorizeView>`, or
  `HttpContext.User` in the host's own code and pages: those get the host's scheme without a line.
- In a host of yours, middleware that relied on `WebApplication`'s implicit routing can stand before routing after the join, without a line.
- A module's `Configure` runs after the host's authentication. Middleware that sets the user or answers before it behaves otherwise there.

**What is yours to edit**
- Moving local variables and `UseMiddleware<T>` into a module, `Kestrel:Endpoints` of a host that was there, health checks of an AppHost's resources,
  duplicates in the host's program ("runs twice … keep one").
- Compose files, Dockerfiles, manifests and gateways. Environment variables there that nothing reads any more are not named.

**What is not done**
- Programs with a `Main` of their own are a problem: only top-level statements are read.
- Contexts of several databases are not merged, and neither are pooled ones, `IdentityDbContext`, or those of Aspire's `AddNpgsqlDbContext<X>("name")`.
- A shared method that reads a setting by a name the module gives it is not seen when settings are compared.
- Stores that a process has one of are checked for Marten only.

**What a run does not try**
- No database or broker is opened, no request is sent, and no AppHost is run under Aspire. Run your functional tests with `--verify-command`.
