# `dotnet modules inventory`

`inventory` writes down what a solution consists of: its projects, how they are deployed, and what
each service sets up when it starts — registrations, endpoints, hosted services and `DbContext`s.
The result is one JSON file.

**Use it** to compare a system before and after a change, and to see what would clash if services
shared one host. The other commands take an inventory themselves when they need one.

> **It runs your code.** Each service is started up to the point where it would begin to serve, with
> made-up connection strings and without its hosted services. Code in `Program.cs` before `Run()`
> does run. `--static` reads the projects only and runs nothing.

## Install

```
dotnet tool install --global FusionModules.Tool
```

The tool needs .NET 10 or later. For a private feed, see the
[reference](reference/inventory.md#dotnet-modules-inventory-reference).

## Quick start

```
dotnet modules inventory MySolution.slnx -o before.json
```

The services come from the Aspire AppHost or the compose files. Without either, every program is
taken for a service. No database or broker is needed. A service that does not start is an error in
the file, not the end of the run.

### Did my change break anything?

```
dotnet modules inventory MySolution.slnx -o after.json --compare before.json
```

It prints what is gone (`-`) and what is new (`+`) in each service. Exit code 0: the same. 2:
different.

### Can these services share a host?

```
dotnet modules topology before.json orders catalog
```

It lists what would clash: routes, service registrations, settings, endpoint names, databases. Exit
code 2: the host would not start.

For modules that share a host already, [topology --modules](topology.md) says which of them a
deployment needs.

## Main options

| Option | |
|---|---|
| `-o <file>` | Where to write the JSON |
| `--static` | Read the projects only: seconds, and none of your code runs |
| `--env NAME=VALUE` | A variable for every service; `--env orders:NAME=VALUE` for one |
| `--environment <name>` | Start the services in this environment |
| `--timeout <seconds>` | How long a service may take to start |

## Known limits

- Passwords and keys are masked by their names. Look the file over before you share it.
- Middleware order is not in the file.

## More

[Reference](reference/inventory.md): [options](reference/inventory.md#usage),
[the document](reference/inventory.md#the-document),
[how a service is started](reference/inventory.md#the-probe),
[comparing](reference/inventory.md#comparing-two-inventories),
[topology](reference/inventory.md#previewing-a-topology).
