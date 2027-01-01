# `dotnet modules evaluate` (preview)

`evaluate` shows how the parts of your code depend on each other: which projects are tangled, which
references are not needed, and where a cut into modules would break the fewest links. It only reads your code.

**Use it** before a split, to see where to start, and after each step, to see whether it helped.

## Quick start

```
dotnet modules evaluate MySolution.slnx
dotnet modules evaluate MySolution.slnx --format html -o evaluation.html
```

The first prints a summary and keeps the whole report in `.fusionmodules/reports`, a folder git ignores. The second
writes one page to open in a browser.

It reads the source: your services are not built or started. With `--probe` it also builds them and
starts them without their databases, to learn which class is behind each interface. That is more exact,
but every service has to build and start.

## Reading the report

Start with the summary: at most five findings, each with files and advice, then one first step. For
many solutions that is enough.

The numbers after it, in plain words:

| Measure | Question it answers | Better |
|---|---|---|
| Coupling | What share of the links goes from one module to another? | lower |
| Cohesive links | What share stays inside modules whose parts belong together? | higher |
| Cycles | Which modules need each other both ways? | none |
| Propagation cost | How much of the code can a change reach? | lower |
| Radius of a change | How many projects depend on this one? | lower |

There is no "good" value. Compare a solution with its earlier self, measured in the same way:

```
dotnet modules evaluate MySolution.slnx -o steps/00
# … a change …
dotnet modules evaluate MySolution.slnx -o steps/01 --compare steps/00
```

## If the solution has modules

With two or more projects that have a `ModuleBase`, the report starts with them:

- **What belongs to each**: the project with the `ModuleBase` and the libraries only it uses. A library
  several modules use is shared, and is shown apart. That is normal for contracts and common code, and
  dangerous for a module's data or rules: [why](check.md#when-a-library-gets-another-user).
- **What each needs of another**: a service another module registers, an entity another module
  configures. A deployment without that other module fails, sometimes only at the first request.
  [topology --modules](topology.md) checks a list of modules for that.

```text
| Module | Needs    | Kind    | Given by | Checked at startup | Where                              |
|--------|----------|---------|----------|--------------------|------------------------------------|
| Orders | `IStock` | service | Catalog  | no                 | Orders.Application/PlaceOrder.cs:3 |
```

To keep it from getting worse, run [`check`](check.md) in CI.

## Main options

| Option | |
|---|---|
| `--format md\|json\|html`, `-o <path>` | What to write, and where |
| `--compare <path>` | What changed since an earlier evaluation |
| `--include <glob>`, `--exclude <glob>` | Choose the projects |
| `--include-tests` | Read the test projects too |
| `--probe` | Build and start the services too, for what they set up |

Exit code 0: the report is written. 4: nothing is written, and the message says why.

## Known limits

- Calls made by reflection, over the network or through a message broker are not counted. Separate
  services therefore look less coupled than they are.
- Only code reached from an endpoint, a message handler, a worker, `Main` or a library's public API is measured. The rest is
  listed as "not reached", which does not always mean unused.
- C# only.

The full list is in the [reference](reference/evaluate.md#known-limits).

## More

[Reference](reference/evaluate.md): [how entries are found](reference/evaluate.md#entries),
[every metric](reference/evaluate.md#the-forest-and-its-metrics),
[the report](reference/evaluate.md#the-report), [options](reference/evaluate.md#options).
[Declared boundaries](boundaries.md), for modules that the projects do not show.
