---
description: Convert one service or feature into a module
---

Continue the migration of the `fusion-modules-migration` skill for $ARGUMENTS.

Read `fusion-modules-migration.md` first. If it does not exist, the assessment has not been done — run
`/fusion-modules:assess` instead and stop.

Convert exactly one service or feature, following the skill's Modules reference: project shape,
`Program.cs` into `Module.cs`, the five silent collisions, visibility. Then run the per-module
gate — build with `-warnaserror`, compare the route inventory, add the smoke tests — and record
what was done in `fusion-modules-migration.md`.

In a monolith that is being split, the step is one the user has agreed, in the order agreed. After
it builds, evaluate it against the step before — `dotnet modules evaluate <solution> -o
fusion-modules/steps/<nn>-<name> --label "<name>" --compare fusion-modules/steps/<previous>` — and
say what changed: the skill's Boundaries reference says what a good step looks like. A step that
raises coupling or opens a cycle is reported, not followed by the next one.

One at a time. Do not start a second while the first is unfinished.
