# FusionModules.Tool

`dotnet modules`: see what depends on what in a .NET solution, keep it from getting worse in
CI, and move a set of services into one application of modules.

## Why

Architecture gets worse one small change at a time, and nothing in a build says so: a reference to a
neighbour's data library compiles, and so does the first link of a cycle. The tool reads the solution
with the compiler, reports what depends on what with the file and the line, and compares each pull
request with a saved baseline.

For a system of services that did not need to be services, it does the mechanical part of the way
back: moves each service's registrations and endpoints into a module, composes the modules in one
host, checks that the host is set up as the services were, and marks what is left for you to decide.

## When to use it

**Use it** on any ASP.NET Core solution to analyse and check it: the solution does not need
FusionModules. Moving services to modules adds the
[FusionModules](https://www.nuget.org/packages/FusionModules) package to it.

**It is not** a style checker, and it does not replace your tests: it does not try sign-in, real data
or messages.

## Get started

```bash
dotnet tool install --global FusionModules.Tool
dotnet modules evaluate MySolution.slnx -o architecture
```

The console shows the few findings that matter; `architecture/evaluate.md` has the rest. For a solution
that has modules it starts with them:

```text
| Module  | Types | Its libraries                              | Shared libraries                    |
|---------|------:|--------------------------------------------|-------------------------------------|
| Catalog |     2 | Catalog.Application                        | Shop.Common (2), Shop.Contracts (3) |
| Orders  |     4 | Orders.Application, Orders.Infrastructure  | Shop.Common (2), Shop.Contracts (2) |

| Module | Needs    | Kind    | Given by | Checked at startup | Where                              |
|--------|----------|---------|----------|--------------------|------------------------------------|
| Orders | `IStock` | service | Catalog  | no                 | Orders.Application/PlaceOrder.cs:3 |
```

Nobody wrote this down: the modules come from the code. A module is the project with a `ModuleBase` and
the libraries only it uses.

## Common tasks

**Keep the architecture in CI.** Save a baseline once and commit it; run `check` on each pull request:

```bash
dotnet modules baseline create MySolution.slnx
dotnet modules check MySolution.slnx
```

A new cycle between modules fails it. In a solution without modules, make the baseline with
`--level folders`, if its projects have folders: a new cycle between the folders inside a project fails it. Other news is only reported:

```text
### Libraries with another user

- Orders.Infrastructure: only Orders used it, and Catalog uses it now. Its code uses OrderStore.Read.
  - `Catalog.Application/Catalog.Application.csproj:10`
  - `Catalog.Application/CatalogService.cs:14`
```

**Check a deployment before it runs.** What does this list of modules lack?

```bash
dotnet modules topology MySolution.slnx --modules Orders
```

```text
Orders: 1 module missing.

  Catalog
    Orders calls IStock, and fails when it is resolved — Orders.Application/PlaceOrder.cs:3

Complete: HOSTINGSTARTUPASSEMBLIES=Catalog;Orders
```

**See what modules a monolith could have.** `dotnet modules modularize MySolution.slnx` proposes ways to
divide it, with what each costs, and the steps to one. Projects laid out as modules already are taken as they are.

**Move services to one application.** Commit first. Choose the host, the project all of them will run in:

```bash
# A new project, made there. convert first: a step to review and commit on its own.
dotnet modules convert MySolution.slnx
dotnet modules join MySolution.slnx --host src/Shop.Host

# Or a website you have. No convert before: it would make the website a module too.
dotnet modules join MySolution.slnx --host src/Shop.Web/Shop.Web.csproj
```

`--dry-run` with either shows the result and writes nothing.

**Know what runs and what writes:**

| Command | Runs your startup code | Changes files |
|---|---|---|
| `evaluate`, `check`, `modularize` without `--probe`; `inventory --static` | no | no |
| the same with `--probe`; `inventory` | yes, without its infrastructure | no |
| `convert`, `join` with `--dry-run` | yes | no |
| `convert`, `join` | yes | yes |

All of them evaluate MSBuild and restore packages.

## If it does not work

- **`dotnet modules` is not found.** Open a new terminal: the folder of global tools was just added to
  `PATH`. The tool needs the .NET 10 runtime or later, whatever the solution targets.
- **"no baseline", exit code 4.** `check` needs `baseline create` first, with the same options.
- **A `MODULE-JOIN` comment in the code.** A decision `convert` or `join` leaves to you. Do what it says,
  delete it, run the command again.

`dotnet modules --help` lists the commands, `dotnet modules <command> --help` a command's options
and exit codes.

## More

[Documentation]({docs}/docs/README.md) · [evaluate]({docs}/docs/evaluate.md) ·
[check]({docs}/docs/check.md) · [modularize]({docs}/docs/modularize.md) ·
[convert]({docs}/docs/convert.md) · [join]({docs}/docs/join.md) · [Changes]({docs}/CHANGELOG.md)
