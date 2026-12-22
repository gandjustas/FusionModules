# eShop: what `modularize` and `evaluate` say about a migration done by hand

[eShopModules](https://github.com/gandjustas/eShopModules) is eShop turned into a modular monolith
by hand, with FusionModules 0.4, in 37 commits from `ab10e4c` (eShop as Microsoft left it: nine
services, a broker, Aspire) to `0dbb855` (one host, seven modules, one DbContext, no broker). Two
experiments run the 0.9 tools on that history: does `modularize` find the boundaries the people
chose (A), and do `evaluate`'s measures move the way everyone agrees the code moved (B)? Both ran on
Windows with FusionModules 0.9 before its release; the numbers are this run's.

## A: the boundaries `modularize` finds

**At the start (`ab10e4c`).** Nine services, none a module: modularize says phase 1 (`convert`,
`join`) comes first and shows its variants as a preview. With `--group-by folder` it measures 16
variants; only the code as it is (`now-projects`, 18 projects) is on the front. The variant it
would give steps for with `--variant merge-7` has 35 modules:

- **No proposed module crosses two services.** Each module's types come from one service's
  projects (with the shared libraries — EventBus, IntegrationEventLogEF, ServiceDefaults). At this
  commit the services talk over HTTP, gRPC and the broker, so no in-process link crosses a service
  either: the result is close to given, and says that the walk does not invent links.
- **Each service is two to five modules.** Ordering is five (its API's verticals, Application,
  Domain, Infrastructure), Identity four, Basket, Catalog, Webhooks, WebApp and WebhookClient three
  each, the processors one or two. The manual migration has one module per service.

**At the end (`0dbb855`).** One host and WebhookClient, seven modules, calls between them
in-process through `eShop.Contracts`. The question is now the one the hidden-boundaries idea asks:
with the projects' lines ignored (`--group-by folder` builds modules from the entries' folders,
not from the projects), does modularize draw them again? Of 12 variants, again only the code as it
is is on the front. The smallest built from the features, `merge+overlap-8`, has 24 modules:

- 22 stay inside one of the seven modules.
- **The checkout is one vertical**: WebApp's Cart and Checkout pages, Ordering's API and the
  Basket service the checkout calls — 31 types, reached by those entries and no other. A feature
  slice through the UI; the manual design keeps the UI in the host.
- **Payment joins the order worker**: `PaymentService` is reached only from OrderProcessor's
  grace-period worker, through `IPaymentService`, so it goes with it. The manual design keeps the
  payment gateway a module of its own for a reason the calls do not show.

**What matched, what did not, and why.** The services' boundaries are an upper bound modularize
respects; it proposes nothing across them that the calls do not support. It does not merge back
up to them: its merges stop where the features stop sharing types no one else reaches, and the
merge families end at 24–35 modules. Where it differs from the manual design, the calls are on its
side and the reasons of the design (a gateway, the UI in the host) are not in the code. Both are
[documented limits](../reference/modularize.md#known-limits); the second is what declared boundaries (0.11)
are for. The run also found two naming bugs, fixed in 0.9: a folder at a project's root named a
module `eShop.EventBusRabbitMQ.`, and four services' `Microsoft.AspNetCore.Hosting` extensions
were `…Extensions2` to `…Extensions4` (now named by their project: `Identity.API.Extensions`).

Not done: a hidden-boundaries mode of its own (a run that merges the projects into one before it
groups) — the folder grouping at the joined stage answers most of the question, and is what was
run.

## B: the measures along the manual migration

`evaluate --no-inventory` at each of the 37 commits, each `--compare`d with the one before, by a
local script; the redo of the migration makes it eShopModules' own `scripts/measure-history`, so
both histories are measured the same way. Ten of the 37 rows:

| Stage | Commit | Projects | Types | Propagation cost | Coupling (projects) | Cohesive links (projects) | Largest / mean radius | Unused references |
|---|---|---:|---:|---:|---:|---:|---|---:|
| eShop as it was | `ab10e4c` | 17 | 401 | 1.69 % | 7.0 % | 25.3 % | 10 / 2.0 | 1 |
| wiring in modules | `b0c6dad` | 17 | 401 | 1.69 % | 7.0 % | 25.3 % | 10 / 2.0 | 1 |
| one process | `046e046` | 17 | 400 | 1.70 % | 7.0 % | 25.3 % | 10 / 2.6 | 1 |
| modules as libraries | `d54050c` | 17 | 401 | 1.69 % | 7.0 % | 25.3 % | 10 / 2.6 | 5 |
| calls in-process | `76a86a8` | 18 | 399 | 1.74 % | 8.4 % | 23.0 % | 10 / 2.7 | 5 |
| one DbContext | `8d3596a` | 18 | 384 | 1.70 % | 8.4 % | 22.7 % | 10 / 2.7 | 4 |
| MediatR out of Ordering | `df1b257` | 18 | 345 | 1.47 % | 7.0 % | 24.0 % | 10 / 2.7 | 4 |
| no repositories | `00ee9bc` | 18 | 340 | 1.47 % | 6.6 % | 24.1 % | 10 / 2.7 | 4 |
| broker removed | `d38fde7` | 15 | 280 | 1.78 % | 5.5 % | 19.8 % | 9 / 2.0 | 2 |
| the end | `0dbb855` | 15 | 270 | 1.83 % | 5.6 % | 18.5 % | 9 / 2.0 | 2 |

What it showed, and what the metrics' docs now say ([evaluate.md](../reference/evaluate.md#known-limits)):

- **The step that made the calls in-process looks like a step back.** Coupling 7.0 % → 8.4 %,
  cohesive links 25.3 % → 23.0 %. The calls were there over HTTP and the broker; in one process the
  walk sees them. A measure of in-process structure cannot compare a distributed system with its
  joined self.
- **The propagation cost rose while the system got smaller.** 1.69 % → 1.83 % with 401 → 270 types:
  the code removed (MediatR's handlers, the event bus, the event log) was mostly internal to the
  services, so the links between the parts became a larger share. Read with the type count.
- **The cohesive links fell for the same reason**, 24 % → 18.5 %, while the coupling went down
  (8.6 % → 5.6 %) and the radius narrowed (largest 10 → 9 projects, mean 2.7 → 2.0). Those two moved
  the way the migration did.
- **Without an inventory the first five steps are invisible**: moving the wiring into modules
  changes no code the walk reaches from the endpoints.
- **The summary found something to fix in the result**: at `0dbb855` OrderProcessor and
  PaymentProcessor still reference `eShop.ServiceDefaults` and use nothing of it (checked by hand:
  their modules call nothing of it), and three modules reference `eShop.Contracts` for one
  interface each — the tool-made migration should not repeat them.
