---
description: Inventory a .NET solution for a FusionModules migration, without changing anything
---

Run Phase 0 of the `fusion-modules-migration` skill against $ARGUMENTS (or the current repository if no path is
given).

Read-only. Do not modify a single file except `fusion-modules-assessment.md`.

Produce the assessment the skill's Assess reference describes — services, the call graph between
them, the data topology, deployment artefacts, the cross-cutting diff table, and the three kinds
of silent collision. For a monolith that is to be split, measure it as well — the skill's
Boundaries reference — and put the baseline in the assessment. End with the numbered batch of
questions only the user can answer, and stop there.
