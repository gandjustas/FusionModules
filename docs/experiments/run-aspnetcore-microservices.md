# A second application: run-aspnetcore-microservices

[run-aspnetcore-microservices](https://github.com/aspnetrun/run-aspnetcore-microservices) is a well-known
teaching application: a shop of six programs — Catalog, Basket, Discount (gRPC), Ordering, a YARP gateway and
a Razor Pages storefront. It shares little with [eShop](eshop.md), on which the tools grew up: Docker Compose
and not Aspire, .NET 8, Marten, Carter, SQL Server and SQLite, MassTransit.

This page is one pass of the tool 0.15.0 over it, from commit `e3549ab`.

**In short:**

- Six programs became one with `convert`, `join` and 112 changed lines by hand (47 added, 65 removed).
- The joined host answered all 27 checks of a user's path the first time it was started.
- **One change of behaviour got through the tools' own checks**: a storefront page that failed showed the
  APIs' JSON and not its error page. A person had to find it.
- The gateway still calls the modules over HTTP, now in the same process. Calling them directly is the next
  step, not made here.

## The steps

| Step | Result | By hand after it |
|---|---|---|
| Reference FusionModules | | 6 lines |
| `convert` | 2 places left | One MassTransit bus for the process; the route `/`, which two programs served |
| `join`, first run | wrote nothing, named 2 problems | A Marten store of Basket's own; Ordering's start-up calls written out in its `Program.cs` |
| `join`, second run | one host, 1 place left | Accepted with a reason: it was a false alarm |
| Running it | | The error page; the gateway's addresses |
| `join`, `baseline create`, `check` | exit code 0 | |

What the tools found without help: three services read `ConnectionStrings:Database` and meant three databases
beside Basket's, three endpoint names were given twice, and both Catalog and Basket register Marten, so that
one of them would have silently used the other's database.

## Before and after

| | Six programs | One host |
|---|---:|---:|
| .NET processes | 6 | 1 |
| Memory of the processes | 1012 MB | 744 MB |
| Threads | 239 | 56 |

Measured twice, ten seconds after the script below: 1009 and 1012 MB, 742 and 744 MB. One development machine,
debug builds; memory is the sum of the working sets, which counts pages the processes share more than once.

The database, cache and broker containers are the same before and after.

## How the behaviour was compared

One script asks both versions the same 27 questions through the gateway and the storefront: products, a
basket with a discount from the gRPC service, a checkout that becomes an order through RabbitMQ, errors 400
and 404, the limit of 5 calls in 10 seconds. The original passes it, the six converted services pass it, and
so does the joined host, also on empty databases. The error page was not in the script; it was looked at
because `join` had noted two `UseExceptionHandler` calls. The application has no tests of its own.

Not done: the Compose files and Dockerfiles still describe six services. `join` lists the places.

## What the tools got wrong

| | Finding |
|---|---|
| 1 | `join`: an `IExceptionHandler` of one service handles every module's exceptions in one process. The storefront's page answers with JSON. `join` said "middleware order ✓", and "keep one" of the two `UseExceptionHandler` calls, which does not help |
| 2 | `join`: its advice for a program's own `UseXyz(this WebApplication)` is to move the call into `Module.Configure`, which has no `WebApplication` |
| 3 | `join`: reading a setting (`GetConnectionString`) in a module and in the host is marked as registered twice |
| 4 | `convert`: two Marten stores in one process are not mentioned; only `join` stops at them |
| 5 | `modularize`: the YARP gateway is called "a migrator, a seeder", a part of Basket |
| 6 | `evaluate`: advises to cut a link to `obj`, to code that Refit generates |
| 7 | `convert`: when the solution is in a subfolder, a place in a new `Module.cs` is printed as `src/src/…`. The file itself is right |
