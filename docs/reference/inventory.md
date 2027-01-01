# `dotnet modules inventory`: reference

> Every option, rule and limit, to look things up in. For what the command does and how to use it,
> read [inventory](../inventory.md).

One JSON document about a solution: how it is deployed, what every project is and depends on, and what each
service composes when it starts — registrations, hosted services, `DbContext`s and endpoints, each with the assembly
that owns it. The services are started without their infrastructure, the way `dotnet ef` starts one.

- [Usage](#usage), [what it reads](#what-it-reads-in-order).
- [The probe](#the-probe): how a service is started, with what configuration, and what happens when it stops.
- [The document](#the-document), [comparing two](#comparing-two-inventories),
  [previewing a topology](#previewing-a-topology), [the work directory](#the-work-directory).

**Installing from a private feed.** In a repository whose `nuget.config` has `<packageSourceMapping>`,
`dotnet tool install --add-source <feed>` does not work: the mapping does not know the added source. Add the feed to
`nuget.config`, with a mapping for `FusionModules*`.

**Runtimes.** The tool needs .NET 10 or later. The applications it starts run in their own runtime, `net8.0` or later,
which must be installed. One on `netcoreapp3.x` to `net7.0` is run on the newest runtime there is. .NET Framework
applications are read, not started.

## Usage

```
dotnet modules inventory [path] [options]
```

`path` is a solution (`.sln`, `.slnx`, `.slnf`), a project, or a directory with exactly one of them. A directory with none
at its top is searched three levels down. Default: the current directory.

| Option | |
|---|---|
| `-o`, `--output <file>` | Write the JSON there. Without it, the JSON goes to `.fusionmodules/reports/inventory.json` beside the solution, which git ignores, and the console gets it in short: what is deployed, which programs there are, what failed. |
| `--format json` | The whole JSON to standard output; progress goes to standard error. |
| `--static` | Read the projects and the deployment files only: no restore, no build, nothing started. |
| `--compare <file>` | Compare with an inventory taken before, as [`compare`](#comparing-two-inventories) does. |
| `--environment <name>` | `ASPNETCORE_ENVIRONMENT` and `DOTNET_ENVIRONMENT` for every host. Default: what the deployment sets, else `Development`. |
| `--env NAME=VALUE` | A variable for every host, on top of the deployment's. Repeatable. `--env HOSTINGSTARTUPASSEMBLIES=A;B` starts a modular host with those modules. |
| `--env host:NAME=VALUE` | The same for one host, by its service, project or assembly name. A prefix that names no host is part of the variable's name (`Logging:LogLevel:Default=Debug`). |
| `--launch-profile <name>` | The `launchSettings.json` profile for a host without orchestration. Default: the first with `"commandName": "Project"`. |
| `--timeout <seconds>` | How long one host may take to start. Default 60. |
| `--parallel <n>` | Hosts started at once. Default: half the processors, at most 4. |
| `-c`, `--configuration <c>` | Build configuration. Default `Debug`. |
| `-f`, `--framework <tfm>` | The framework multi-targeted projects are read, built and started with. Default: the highest plain `netX.Y`. |
| `--compose-file <file>` | Read these compose files, instead of discovering them and instead of an Aspire AppHost. Repeatable, in override order. |
| `--no-docker` | Read compose files directly, not through `docker compose config`. |
| `--all-services` | List every registration. By default only those touching the solution's own assemblies are listed, and the rest are counted. |
| `--statements` | Start each host a second time to learn what each statement of its `Program` does. `convert` and `join` do it themselves. |
| `--work-dir <dir>` | Where the tool keeps [what is its own](#the-work-directory). |
| `--no-cache` | Start every host and read every project anew. |
| `-q`, `--quiet` | No progress. |

| Exit code | Meaning |
|---|---|
| 0 | A document was written. Services that did not build or start are in its `errors`. |
| 2 | With `--compare`: the two differ. |
| 4 | The command line or its input is wrong. |

## What it reads, in order

1. **The projects** of the solution, and every project they reference, by MSBuild evaluation: the same properties and items the
   build sees.
2. **The deployment**, the first of these there is:
   - the files given with `--compose-file`;
   - an **Aspire AppHost** in the solution;
   - **compose files** (`compose.yaml`, `docker-compose.yml` and their `.override`) beside the solution, up to two levels below it,
     or above it in the repository, when at least one of their services is a project of the solution;
   - every executable project that is not a test, as a service of its own.
3. **The restored packages.**
4. **The hosts**: every service that is a web, worker or console project. They are built in one run of MSBuild, then each is started
   in its own process.

`deployment.notes` says what was chosen and what was passed over.

### Compose

With the docker CLI, `docker compose config` normalises the files as `up` would; it needs no daemon. Without it, or with
`--no-docker`, the tool merges the files and fills in `${VAR}` from the shell and `.env`.

A service with a `build` is the project whose assembly its `ENTRYPOINT` or `CMD` runs, else the project its Dockerfile publishes or
builds, else the project beside the Dockerfile. A service with an image only is `infrastructure` when the image is a known one
(`postgres`, `redis`, `rabbitmq`…); else the project of the same name as the service or the image, ignoring case and `-`, `_`, `.`;
else a `container`, which is not started. `mappedBy` and `evidence` say what matched.

### Aspire

The AppHost is built and started like any other host, and its `DistributedApplicationModel` is read: every resource with its
type, project, endpoints, replicas, references and environment. The environment has expressions
(`{catalogdb.connectionString}`), not addresses. If the model cannot be read, an Aspire 8 or 9 AppHost is asked for its
manifest; if that fails too, the compose files are read, or the projects the AppHost references.

## The probe

Each host is built and started in a process of its own, in its own runtime and with its own `deps.json`, with a small program of the
tool's around it. That program runs the application's entry point and hooks the events of `Microsoft.Extensions.Hosting`:

1. **While the host is being built** it copies the registrations. Then it makes the host harmless: the application's hosted services
   and health checks are taken out, and the server is replaced by one that listens on nothing.
2. **After `Build()`** the application's code goes on, to `Run()`.
3. **When the server would start**, every endpoint is mapped. The probe reads them and the `DbContext`s, and stops the application.

The content root is the project's directory, so `appsettings.json` and user secrets are found. The working directory is a scratch one.

### What it does when the application does not cooperate

One service that fails never fails the inventory: the reason is in `errors`, with the place in the code and a hint.

| What happens | `status` | What is known |
|---|---|---|
| The code before `Build()` throws, or `Build()` does | `failed` | The error only |
| The code between `Build()` and `Run()` throws: a migration with no database | `built` | The registrations; the endpoints mapped by then, the modules' and the controllers |
| It waits instead of throwing: a retry policy | `timeout` | The same |
| A registration needs a connection string | started again, up to three times, with a made-up one | `fakedEnvironment` names it |
| It is no host: a console program without `Microsoft.Extensions.Hosting`, a .NET Framework application | `skipped` | Not started |

`endpoints` is `null`, not `[]`, when they could not be read. An old-style `Startup` whose `Configure` throws has mapped nothing yet.

To get further, start what the code needs, or send it another way with `--environment` or `--env`. When several hosts fail on one
database's schema at once, run again with `--parallel 1`: their startup migrations race.

### The configuration it fakes

A host gets the environment its deployment gives it, with `Development` where that names none, and `--env` on top. What is not
known (connection strings, addresses, parameters) becomes a value of the right shape that points at `127.0.0.1` and a port nothing
listens on. Passwords and parameters are one made-up secret, long enough for a signing key.

The shell's own configuration is not passed on: variables with `__` or `:` in their names, `ASPNETCORE_*`, most of `DOTNET_*`,
`HOSTINGSTARTUPASSEMBLIES`, cloud credentials (`AZURE_*`, `AWS_*`, `GOOGLE_*`) and anything named like a secret.

What the deployment, a launch profile or `appsettings*.json` says is used as written. If `Development` points at a database on this
machine, the code before `Run()` connects to it.

### Secrets

A value is masked as `***` when its **name** ends in `password`, `passwd`, `pwd`, `secret`, `token`, `key`, `credential(s)`,
`passphrase` or `signature`. So are the same parts of a connection string, the credentials and signatures in a URI, flags such as
`--requirepass`, and every occurrence of a value found under such a name, in error messages too.

A secret under an ordinary name is not masked: look the document over before you share it.

### Limits

- **The application's code runs** up to `Run()`, and an AppHost's to its end if it is asked for its manifest. Code that does something
  irreversible before `Run()` does it here.
- **The solution builds in place**, into its own `bin/` and `obj/`, with its own targets.
- **Middleware order is not captured.**
- **Startup filters run** even when the host stopped early, to learn what they map.
- **One set of modules per run** for a modular host: the one its environment selects.

## The document

Paths are relative to `root`, with forward slashes, unless they lie outside it. Properties that would be empty are left out.

```jsonc
{
  "schemaVersion": 1,
  "tool": "FusionModules.Tool 0.3.0",
  "generatedAtUtc": "2026-11-07T15:02:46Z",
  "durationMs": 11498,
  "root": "D:\\src\\Shop",
  "input": { "path": "D:\\src\\Shop\\Shop.slnx", "kind": "solution", "solution": "Shop.slnx" },

  "deployment": {
    "kind": "aspire",                     // aspire | compose | executables | project | none
    "sources": ["src/Shop.AppHost/Shop.AppHost.csproj"],
    "readBy": "probe",                    // probe | manifest | project-references | docker-compose-config | yaml | msbuild
    "notes": ["10 resource(s) the AppHost adds for its own development loop are left out …"],
    "services": [
      {
        "name": "catalog-api",
        "kind": "project",                // project | container | executable | parameter | infrastructure | other
        "type": "ProjectResource",        // Aspire resource type, image class (postgres…) or project kind (web…)
        "project": "src/Catalog.API/Catalog.API.csproj",
        "replicas": 2,
        "environment": { "ConnectionStrings__catalogdb": "{catalogdb.connectionString}" },
        "references": [
          { "name": "catalogdb", "type": "Reference" },   // Reference | WaitFor | Parent | depends_on | environment
          { "name": "eventbus", "type": "WaitFor" }
        ],
        "ports": [ { "name": "http", "scheme": "http", "protocol": "http", "port": 5222, "external": false } ]
      },
      { "name": "catalogdb", "kind": "infrastructure", "type": "PostgresDatabaseResource", "parent": "postgres",
        "connectionString": "{postgres.connectionString};Database=catalogdb" },
      // compose: "image", "build": { "context", "dockerfile", "mappedBy": "entrypoint", "evidence": "Catalog.API.dll" };
      //          without a build: "mappedBy": "service-name" | "image-name", "evidence": "catalog-api matches project Catalog.Api"
      // executables: "launchProfile", and the profile's environment and applicationUrl ports
    ]
  },

  "projects": [
    {
      "path": "src/Catalog.API/Catalog.API.csproj",
      "name": "Catalog.API",
      "assemblyName": "Catalog.API",
      "sdk": "Microsoft.NET.Sdk.Web",
      "kind": "web",                      // aspire-host | web | worker | console | client | test | library
      "outputType": "Exe",
      "targetFrameworks": ["net10.0"],
      "isTestProject": false,
      "inSolution": true,
      "projectReferences": ["src/Shop.ServiceDefaults/Shop.ServiceDefaults.csproj", "…"],
      "transitiveProjectReferences": ["…"],
      "packageReferences": [
        { "id": "Aspire.Npgsql.EntityFrameworkCore.PostgreSQL", "requested": "13.6.0", "resolved": "13.6.0" },
        { "id": "Microsoft.NET.ILLink.Tasks", "requested": "10.0.3", "resolved": "10.0.3", "implicit": true }
      ],
      "frameworkReferences": ["Microsoft.AspNetCore.App"],
      "properties": { "UserSecretsId": "…" },
      "error": null                       // the evaluation error, for a project MSBuild could not evaluate
    }
  ],

  "hosts": [
    {
      "service": "catalog-api",
      "project": "src/Catalog.API/Catalog.API.csproj",
      "targetFramework": "net10.0",
      "environment": { "ConnectionStrings__catalogdb": "Host=127.0.0.1;Port=1;Database=catalogdb;…;Password=***" },
      "fakedEnvironment": ["ConnectionStrings__catalogdb"],
      "launchProfiles": ["http"],
      "configuration": { "appsettings.json": { "EventBus:SubscriptionClientName": "Catalog" } },
      "buildError": null,
      "runtime": {
        "mode": "service",
        "status": "started",              // started | built | timeout | failed | skipped
        "runtime": ".NET 10.0.14",        // the runtime the probe ran in
        "rolledForwardFrom": null,        // "net6.0": an older application, run rolled forward onto runtime
        "durationMs": 524,
        "environmentName": "Development",
        "hostingStartupAssemblies": ["CatalogModule"],
        "applicationAssemblies": ["Catalog.API", "EventBus", "…"],  // deps.json "project" libraries
        "totalServices": 378,
        "services": [
          { "serviceType": "Shop.IntegrationEventLogEF.Services.IIntegrationEventLogService", "lifetime": "Scoped",
            "implementation": "type",     // type | instance | factory
            "implementationType": "Shop.IntegrationEventLogEF.Services.IntegrationEventLogService<Shop.Catalog.API.Infrastructure.CatalogContext>",
            "assembly": "IntegrationEventLogEF", "serviceAssembly": "IntegrationEventLogEF",
            "module": "Catalog.API" },   // the module whose ConfigureServices made it; null for the program's
          { "serviceType": "…", "implementation": "factory", "factory": "Microsoft.Extensions.DependencyInjection.Foo.<AddFoo>b__0_0", "key": "orders" },
          { "serviceType": "Duende.IdentityServer.Services.IProfileService", "implementationType": "…ProfileService", "wins": false },
          { "serviceType": "Duende.IdentityServer.Services.IProfileService", "implementationType": "…ProfileService<…ApplicationUser>", "wins": true }
        ],
        "frameworkServices": { "Microsoft.Extensions.Options": 42 },
        "modules": [ { "type": "Catalog.API.Module", "assembly": "Catalog.API" } ],   // FusionModules modules the host activated
        "hostedServices": [ { "type": "Shop.OrderProcessor.Services.GracePeriodManagerService", "assembly": "OrderProcessor", "application": true } ],
        "dbContexts": [
          { "type": "Shop.Catalog.API.Infrastructure.CatalogContext", "assembly": "Catalog.API", "lifetime": "Scoped", "pooled": true,
            "provider": "Npgsql.EntityFrameworkCore.PostgreSQL",
            "connectionString": "Host=127.0.0.1;Port=1;Database=catalogdb;Username=postgres;Password=***",
            "migrationsAssembly": null, "migrationsHistoryTable": null,
            "model": {                       // null: not read — "modelError" says why
              "lines": [ "Annotations:", "  Relational:MaxIdentifierLength: 63" ],
              "entities": [
                { "name": "Shop.Catalog.API.Model.CatalogBrand",
                  "lines": [ "EntityType: CatalogBrand", "  Properties:", "    Id (int) Required PK AfterSave:Throw ValueGenerated.OnAdd",
                             "    Brand (string) Required MaxLength(100)", "  Keys:", "    Id PK",
                             "  Annotations:", "    Relational:TableName: CatalogBrand" ] }
              ] } }
        ],
        "endpointsReadFrom": "pipeline",  // pipeline | application | startup-filters | action-descriptors, joined with +
        "staticAssetEndpoints": null,     // 2096: what MapStaticAssets mapped, one static-assets entry below
        "endpoints": [                    // null: not read (not a web host, or it stopped first — errors say why)
          { "route": "/api/catalog/items/{id:int}", "methods": ["GET"], "kind": "minimal",   // minimal | controller | page | component | hub | grpc | static-assets | other
            "handler": "Shop.Catalog.API.CatalogApi.GetItemById", "assembly": "Catalog.API",
            "name": "GetItemById", "authorization": ["policy=Admin"], "allowAnonymous": false },
          { "route": "/Account/Login/{id?}", "template": "{controller=Home}/{action=Index}/{id?}", "kind": "controller",
            "handler": "IdentityServerHost.Quickstart.UI.AccountController.Login", "assembly": "Identity.API" }
        ],
        "errors": [ { "stage": "startup", "type": "Npgsql.NpgsqlException", "message": "Failed to connect to 127.0.0.1:5432",
                      "detail": "thrown at Npgsql.…\ncalled from the application's code:\n  at Catalog.API.Extensions.MigrateDbContext in …:line 40\n…\ncaused by System.Net.Sockets.SocketException: …",
                      "hint": "The application's code after Build() failed (in Catalog.API.Extensions.MigrateDbContext): PostgreSQL is not running or not reachable. Start it, or pass --environment/--env …" } ]
      }
    }
  ],

  "aspire": { "version": "13.6.0", "resources": [ /* every resource, with its annotation type names */ ] },

  "collisions": {
    "services": [
      { "serviceType": "Shop.IntegrationEventLogEF.Services.IIntegrationEventLogService", "byModules": true,
        "sites": [ { "service": "catalog-api", "module": "Catalog.API", "implementations": ["…<CatalogContext> (IntegrationEventLogEF)"] },
                   { "service": "ordering-api", "module": "Ordering.API", "implementations": ["…<OrderingContext> (IntegrationEventLogEF)"] } ] }
    ],
    "routes": [
      { "route": "/health", "sharedHandler": true,
        "sites": [ { "service": "catalog-api", "route": "/health", "handler": "…HealthCheckMiddleware.InvokeAsync", "assembly": "…" } ] }
    ],
    "endpointNames": [ { "name": "GetItemById", "sites": [ { "service": "catalog-api", "where": "GET /api/catalog/items/{id:int}" } ] } ],
    "typeNames": [ { "name": "Basket.API.Grpc.BasketClient", "sites": [ { "service": "webapp", "where": "WebApp" } ] } ],
    "configurationKeys": [
      { "key": "Identity:Audience", "source": "appsettings.json",
        "values": [ { "service": "basket-api", "value": "basket" }, { "service": "ordering-api", "value": "orders" } ] }
    ],
    "dbContexts": [ { "type": "…", "sites": [ { "service": "…", "provider": "…", "connectionString": "…" } ] } ]
  },

  "errors": [ { "stage": "probe", "subject": "ordering.api", "message": "built: Microsoft.Data.SqlClient.SqlException: …" } ]
}
```

### Notes on the fields

- **`projects[].kind`**: `test` is decided first, so a test project that starts an AppHost is a test. `client` is MAUI, WPF, Windows
  Forms and Blazor WebAssembly.
- **`packageReferences[]`**: `requested` is what the project asks for, `resolved` what the restore chose.
- **`runtime.services`** has the registrations whose service, implementation or factory belongs to the solution's assemblies. The rest are
  counted in `frameworkServices`.
  - `wins` is set when one service is registered more than once and is not used as a collection: `true` on the one a resolution returns.
  - `module` is the module whose `ConfigureServices` made it.
- **`runtime.dbContexts[].model`** is the model in EF Core's own words, with its query filters and seed data. `modelError` says why there is
  none: a context that needs a request or a tenant cannot be created there.
- **`runtime.endpoints[]`**: `route` is what the endpoint answers; `template` the conventional MVC template it comes from. `assembly` is
  the owner. What `MapStaticAssets` maps is one entry, counted in `staticAssetEndpoints`.
- **`collisions`**: what the hosts would collide on in one process, by the rules of FusionModules' startup checks.
  - `services`: one service registered by two owners with different implementations. With `byModules: true` the startup check fails; else the
    difference is settled in the host's program.
  - `routes`: one route in two services, compared as routing compares them. `sharedHandler`: all serve it with the same handler.
  - `endpointNames`: a name must be unique in a host.
  - `typeNames`: one full type name in two assemblies; named HTTP and gRPC clients and options would see one.
  - `dbContexts`: one context on two databases or providers.
  - `configurationKeys`: one key with two values, in the same settings file or in the deployment's environment.

## Comparing two inventories

```bash
dotnet modules inventory Shop.slnx -o before.json
# … a change …
dotnet modules inventory Shop.slnx -o after.json --compare before.json
dotnet modules compare before.json after.json          # the same, from two files
```

Host by host: endpoints with their authorization, registrations and which of them wins, hosted services and their order,
`DbContext`s with their databases and models, status and errors. `-` is gone, `+` is new. Exit code 0 the same, 2 different, 4 when a file
is not an inventory.

What a conversion changes by design is no difference: a lambda that moved within its assembly, FusionModules' own registrations.
Modules that come or go, and errors that are gone, are notes.

A model is compared entity by entity, which makes this the check for a change of `OnModelCreating`
([MOD0016](../rules/MOD0016.md)):

```text
ordering-api: 1 difference
  - model Ordering.OrderingContext: Ordering.Order: EntityType / Properties / Total / Annotations / Precision: 18
  + model Ordering.OrderingContext: Ordering.Order: EntityType / Properties / Total / Annotations / Precision: 10
```

When services join one host, `--merged` compares the host with the services it took in:

```bash
dotnet modules compare before.json after.json --merged webapp catalog-api basket-api ordering-api
```

The host has to have all their endpoints, registrations, contexts and entity types, and each hosted service no more times than one
service had it.

## Previewing a topology

For services that do not share a host yet. What a deployment of a modular host lacks is [`topology --modules`](../topology.md).

```bash
dotnet modules topology inventory.json                           # every host of the inventory
dotnet modules topology inventory.json catalog-api ordering-api  # these, as one host
dotnet modules topology inventory.json --pairs                   # which pairs merge cleanly
dotnet modules topology inventory.json -o topology.json          # and the same as JSON
```

It lists the [`collisions`](#notes-on-the-fields) of the hosts named, the worst first, each kind with what to do about it. Exit code 2: the
host would not start.

It sees what the services register and map, not options (two `AddJwtBearer` with different audiences), nor what factories return. It
reports a contract the startup check allows (`[MultipleImplementations]`, `FusionModules:AllowedServiceCollisions`) all the same.

The JSON is `kind: "topology"`, `schemaVersion: 1`, with `hosts`, `withoutRuntime`, `withoutModules`, `failsStartup`, `counts` and
`collisions`; with `--pairs`, `pairs`, each `a`, `b` and `counts`.

## The work directory

By default `%TEMP%/fusion-modules-inventory/<solution>-<hash>`. Delete it at will.

- `probes/`, `cwd/`, `convert/`: what a run needs while it runs.
- `probe-cache/`: each host that started, by the tool's build, the options, the host's environment, and every file of its project and of
  those it references. A host with the same key is not started again. One that did not start is always tried again.
- `msbuild-cache/`: what MSBuild said about each project. It is asked again when a build file, the set of files, the restored packages,
  the SDK or an environment variable a build reads has changed. What no run took for a week goes.

`--no-cache` uses neither.
