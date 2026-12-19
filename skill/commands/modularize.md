---
description: Plan a monolith's modules with dotnet modules modularize, then make them one verified step at a time
---

Run `dotnet modules modularize` against $ARGUMENTS (or the current repository if no path is given):
`dotnet modules modularize <solution> -o fusion-modules/plan`. It writes nothing into the solution.

Read `fusion-modules/plan/modularize.md` and show the user phase 1, the table of variants and
"Yours to decide". Explain the axes in a line each, say which variants are on the front, and ask
which variant to make and the answers to each decision. Do not choose for the user, and do not
choose by one number. If phase 1 has work — services to convert and join, a module not activated,
a host without `ValidateModules` — that comes first, by its own path, and `modularize` is run again
after it.

With the variant chosen, run `modularize` again with `--variant <id>` and the first run's options
(`--ceiling`, `--floor`, `--group-by`, `--host`, the inventory: other options make other variants;
each step's last verification command repeats them), and work through its steps in
`modularize.json`, **one at a time**: make the step's edits, run its verification, and record in
`fusion-modules-migration.md` what was done, what was measured and anything the step did not say.
A verification that fails, or a measure that is not what the step predicted, is a stop and a report
— not a fix and the next step. Do not start a step while the one before is unfinished.

`/fusion-modules:migrate` stays the command for one module; this one is for the plan.
