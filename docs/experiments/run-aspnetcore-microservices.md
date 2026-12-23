# A second application: run-aspnetcore-microservices

[run-aspnetcore-microservices](https://github.com/aspnetrun/run-aspnetcore-microservices) is a well-known
teaching application: a shop of six programs — Catalog, Basket, Discount (gRPC), Ordering, a YARP gateway and
a Razor Pages storefront. It shares little with [eShop](eshop.md), on which the tools grew up: Docker Compose
and not Aspire, .NET 8, Marten, Carter, SQL Server and SQLite, MassTransit.

The tools went over it three times from commit `e3549ab`: with 0.15.0; with what that pass found corrected,
which is in 0.16.0; and with what a person had still done by hand taken over, which is in 0.17.0.

**In short:**

- Six programs became one with `convert`, `join` and 40 lines by hand (25 added, 15 removed), not counting the
  comments the tools leave and one deletes. The first two passes needed 99.
- The joined host answered all 27 checks of a user's path the first time it was started.
- **In the first pass one change of behaviour got through the tools' own checks**: a storefront page that
  failed showed the APIs' JSON and not its error page. A person had to find it. In the second pass `join`
  names it itself.
- Ten faults of the tools were found and corrected.
- The gateway still calls the modules over HTTP, now in the same process. Calling them directly is the next
  step, not made here.

## The steps of the first pass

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

## What is still by hand

| | Lines | The first two passes |
|---|---:|---:|
| The FusionModules references | none, `convert` adds them | 6 |
| One MassTransit bus; the route `/`, which two programs served | 14 | 14 |
| A Marten store of Basket's own | 12 | 12 |
| Ordering's `UseApiServices(this WebApplication)` | none, `join` writes its statements in the host | 54 |
| The exception handler registered twice: `join` names the place | 1 | in the 54 |
| The error page | 5 | 5 |
| The gateway's addresses | 8 | 8 |

What is left is decisions: which bus, whose database, who answers an error.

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
so does the joined host, also on empty databases, and in the second pass published with `dotnet publish` and
run in Production. The error page was not in the script; it was looked at
because `join` had noted two `UseExceptionHandler` calls. The application has no tests of its own.

Not done: the Compose files and Dockerfiles still describe six services. `join` lists the places.

## What the tools got wrong, and what the second pass showed

| | The first pass, 0.15.0 | The second pass |
|---|---|---|
| 1 | `join`: an `IExceptionHandler` of one service answers every module's exceptions in one process. The report said "middleware order ✓" | A marker at the handler names the error page that is never shown. It goes when the handler leaves the page's requests alone |
| 2 | `join` advised to move `UseXyz(this WebApplication)` into `Module.Configure`, which has no `WebApplication` | The advice is to write the method's statements in the program, which is what worked |
| 3 | `join`: reading a setting in a module and in the host was marked as registered twice | No marker, and no decision to record |
| 4 | `convert` did not mention two Marten stores in one process; `join` stopped at them | A marker of `convert`, a step earlier |
| 5 | `modularize` called the YARP gateway "a migrator, a seeder", a part of Basket | A service of its own |
| 6 | `evaluate` advised to cut a link to `obj`, to code that Refit generates | Generated folders are in no cycle; the other links are as before |
| 7 | `convert` printed `src/src/…` for a file it was about to create | The right path |

The second pass showed three more, now corrected as well:

- With a marker open, `join` still ended with "Structural verification passed." It now names the markers
  that no comparison shows.
- **The joined host could not be published**: the storefront's `appsettings.json` and the host's went to one
  path. The first pass did not notice, since the host ran from its build's output. Since
  0.17.0 `join` publishes the host itself before it writes anything.
- In a module with pages, a file copied by `<Content Update>` was not copied any more.
