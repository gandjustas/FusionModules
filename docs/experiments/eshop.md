# eShop: the tools on a real migration

[eShopModules](https://github.com/gandjustas/eShopModules) is Microsoft's eShop turned from nine services
into a modular monolith, twice: first by hand, with FusionModules 0.4, then with `dotnet modules`. This page
keeps what the tools said about it.

**In short:**

- `convert` and `join` bring nine processes to two. With 0.23 they leave 12 places to a person; sign-in is
  the largest. One database, no broker and simpler code are a person's work after that.
- Both ways end in the same place: 231 types and 369 MB idle with the tools, 230 and 376 MB by hand, 340
  and 1294 MB before.
- `modularize` finds nearly the seven modules at the end, when it is told to ignore the projects.
- `evaluate` shows what each module needs of another. No earlier version did.

The second migration was not a blind trial: it reuses the manual one's code wherever the tools stop. The
first two parts below are about the manual migration, measured with 0.9;
[the last one](#023-on-both-migrations) is about both, with 0.23.

## A: the boundaries `modularize` finds

Experiments A and B ran 0.9 on the manual history: 37 commits from `ab10e4c` (eShop as Microsoft left it) to
`0dbb855` (one host, seven modules, one DbContext, no broker). Does `modularize` find the boundaries the
people chose (A)? Do `evaluate`'s measures move the way everyone agrees the code moved (B)?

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

## 0.23 on both migrations

The tools' migration is the branch
[`tool-migration`](https://github.com/gandjustas/eShopModules/tree/tool-migration); its
[log](https://github.com/gandjustas/eShopModules/blob/tool-migration/docs/tool-migration-log.md) has every
problem found. The numbers here are of `eShop.Web.slnf`, without the mobile clients, and since 0.14 links are
counted otherwise than in 0.9: compare them with each other, not with the table above.

### The modules, at three stages

`modularize --no-inventory`, with features grouped by file and by folder:

| Stage | On the front | What it means |
|---|---|---|
| The services, `ab10e4c` | the code as it is | join the services first |
| One process, `7d49a01` | the code as it is, and one variant from the features | the variant moves 87 types for 2 % more of them in verticals |
| The end, `df2dbbd` | the code as it is, and one variant from the features | see below |

The variant from the features does not look at the projects. By folder it has Basket, Identity, Ordering,
OrderProcessor, PaymentProcessor and Webhooks each as they are, Ordering with its Domain and Infrastructure.
Catalog is one module with the storefront's pages, which show little but the catalog. With 0.9, at the end
of the manual migration, the closest variant had 24 modules.

### The measures

| Stage | Types | Coupling | Largest / mean radius | A module needs another |
|---|---:|---:|---|---:|
| The services, `ab10e4c` | 298 | 12.9 % | 10 / 2.1 | |
| In-process calls, `7d49a01` | 295 | 17.0 % | 10 / 2.9 | 0 |
| One `DbContext`, `ec3fcc3` | 280 | 17.0 % | 10 / 2.9 | 0 |
| No MediatR, `876a51e` | 241 | 15.0 % | 10 / 2.9 | 1 |
| No broker, `4cf9b27` | 176 | 13.6 % | 9 / 2.1 | 5 |
| The end, `df2dbbd` | 166 | 14.2 % | 9 / 2.1 | 5 |

The manual migration has the same number of types at each of these stages, and a coupling lower by 1 to 2
points. The last column is new: Ordering needs four modules and OrderProcessor needs Ordering, all through
contracts. Through the broker that was invisible, and a zero there does not mean independence.

### Start and response

On one machine, three starts each. The storefront showed its products 21 to 30 s after the start of the AppHost
with the services, 17 to 23 s with the tools' migration and 19 to 30 s with the manual one. The catalog's page
took 5 to 8 ms (median) in all three. Memory and threads fell; the answer of a page did not change.

### `convert` and `join` again

The first two steps, on the original services:

| | 0.12 | 0.14 | 0.23 |
|---|---:|---:|---:|
| Places left to a person | 21 | 12 | 12 |
| Faults that only browser tests found | 2 | 0 | 0 |
| Lines changed by hand to get one working process | 298 | 242 | 190 |

The fixes by hand were known by the second run, so this compares the tools, not the time. The result passes
all 129 tests and four browser tests. What 0.23 leaves: two places of `convert`, the address of one gRPC
client, the default sign-in scheme (4), an event registry keyed by a type's name (4), and
`Assembly.GetEntryAssembly()`. The four of the registry stay after they are fixed: `join` does not read
that the registry keeps every type of a name.

### `check` along the way

A baseline at level `modules`, then 28 commits that change the code: one database, contracts for events, no
broker. No commit failed, and no module started to depend on another. No file describes the modules.
