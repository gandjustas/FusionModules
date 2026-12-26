# `dotnet modules modularize` (preview)

`modularize` proposes modules for your solution and the steps to get there. It groups the code by
the features it serves and shows several ways to divide it, from a few large modules to many small
ones. It writes a plan and changes nothing.

**Use it** when you know the code should be split but not where.

## Quick start

```
dotnet modules modularize MySolution.slnx --no-inventory --format html -o plan.html
dotnet modules modularize MySolution.slnx --no-inventory -o plan --variant merge-3
```

The first command shows the variants. The second gives the steps to the one you chose.

## Reading the plan

Start with the summary: which variant is proposed, what is left for you to decide, and the first
step.

A **variant** is one way to divide the code. Each is measured by the work it takes (types to move,
contracts to extract) and by what it gives (types that belong to one feature, modules a request goes
through, modules in cycles). A variant marked ● has no rival that is at least as good in every measure and better in one.

Each **module** says why its types are together, what it shares and what it depends on.

Each **step** ends with a check to run before the next one. If the result differs from what the step
says, stop and look.

If the solution is still several services, the plan starts with putting them into one host, with
[`convert`](convert.md) and [`join`](join.md).

If your projects are laid out as modules already (`Orders.Api` with its `Orders.Core`, `Catalog.Api`
with its own, and one program that puts them together), the proposed variant is `project-modules`: those
modules, as they are. No type moves for it. Each step makes one of them a FusionModules module, and says
which calls of the program go into its class. Run it after [`convert`](convert.md), or without it when
there is one program. The other variants are measured beside it: ask for one with `--variant`.

If the solution has modules already, the first variant is the code as it is, `now-modules`. The plan
proposes something else only where that is better, and does not move a type between the libraries of one
module or ask you to remove shared libraries.

## Main options

| Option | |
|---|---|
| `--variant <id>` | Give the steps for this variant |
| `--variants <n>` | How many variants to show |
| `--group-by file\|folder` | What makes one feature: the entries of a file, or of a folder |
| `--ceiling <n\|share>`, `--floor <n>` | The largest and the smallest module |

Exit code 0: the plan is written. 4: nothing is written, and the message says why.

## Known limits

- It tends to propose smaller modules than a team would. Merge those that belong together.
- It sees calls, not intentions. If a part must stay separate for another reason, such as its owner
  or its deployment, [write the boundary down](boundaries.md).
- The names of modules and contracts are suggestions.
- `project-modules` goes by references and names. A project it takes for shared code, or for a module by
  mistake, is yours to correct: the steps are separate, one module each.

## More

[Reference](reference/modularize.md): [variants](reference/modularize.md#phase-2-the-variants),
[steps](reference/modularize.md#steps), [options](reference/modularize.md#input).
