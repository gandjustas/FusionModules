# `dotnet modules topology --modules`

One build of a modular application can run as several deployments, each with its own list of modules
in `HOSTINGSTARTUPASSEMBLIES`. A module often needs another one: it calls a service the other
registers, or queries an entity the other maps. Leave that one out, and the deployment fails,
sometimes only at the first request.

`topology --modules` reads the code and says **what a list of modules lacks, before you deploy it**.
It changes nothing and does not run your application.

(Without `--modules`, `topology` answers another question: [can these services share a
host?](inventory.md#can-these-services-share-a-host))

## Quick start

```
dotnet modules topology MySolution.slnx --modules Orders,Billing
```

```text
Billing, Orders: 2 modules missing.

  Customers
    Billing does not start without it: it uses its types — Billing/Module.cs:23
  Pricing or Pricing.Http
    Orders calls IPricing, and fails when it is resolved — Orders/PlaceOrder.cs:12

Complete: HOSTINGSTARTUPASSEMBLIES=Billing;Customers;Orders;Pricing
Pricing is one choice; Pricing.Http would do too.
```

Exit code 0: nothing is missing. 2: something is. 4: the command line or the solution is wrong.

### What does each module need?

Without names, it gives the smallest list each module works in:

```
dotnet modules topology MySolution.slnx --modules
```

```text
Customers: works alone
Orders: with Pricing
  …
  HOSTINGSTARTUPASSEMBLIES=Orders;Pricing
```

A module that takes half of the application with it cannot be deployed apart yet. The lines under it
say which calls hold it.

### In CI

One line for each deployment you have, with the list it uses:

```
dotnet modules topology MySolution.slnx --modules "Orders;Pricing"
```

Put the list in quotes: `;` ends a command in most shells.

## What it looks for

| A module… | Without the other one |
|---|---|
| uses another module's types in its own project | does not start, and says which module is missing |
| takes a service that only other modules register | fails when the service is resolved |
| queries an entity that only another module puts in the model | the query fails |

- **The class is in a shared library**: that does not register it. What counts is the module whose
  `ConfigureServices` does, itself or by a method of the library, and the line of the
  report says where. The same goes for an entity's configuration.
- **No registration in the code** (a package scans assemblies, another container): the module that has the class
  is taken for the one that gives it.
- **Several modules register the service**: any one is enough. The list has the one that brings the
  fewest others; which is right for a deployment is yours to say.
- **The module can do without the service**: it asks by `GetService<T>()`, takes `IEnumerable<T>` or has a
  default for the parameter. That is listed apart and is not missing.
- **The host's own pages use a module**: that is listed too, and is not missing. A deployment
  that only runs background work does not need them.

## Main options

| Option | |
|---|---|
| `--inventory <file>` | Use an [inventory](inventory.md) you have: it adds whether a host registers the service |
| `--probe` | Take that inventory now: build the solution and start its hosts |
| `-o <file>` | Write the same as JSON |
| `--include <glob>`, `--exclude <glob>` | Choose the projects |

A module is named by its project or its assembly.

## Known limits

- It needs two projects or more with a `ModuleBase`.
- It sees contracts and entities, not settings, authentication schemes, middleware or calls over the
  network. "Nothing is missing" is not a promise that the deployment works: [test each
  list](testing.md) as well.
- A minimal API handler that takes a missing service breaks every endpoint of the host, not only its own.
- It reads the usual registrations: `AddScoped` and the like, keyed ones, `ServiceDescriptor`, `AddHttpClient`,
  `AddDbContext`, and a method of yours that is given the contract and the class. One under an `if` counts as made.
