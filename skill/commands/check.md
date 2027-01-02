---
description: Say whether this branch made the architecture worse than its baseline
---

Use the `fusion-modules` skill: run `dotnet modules check` on $ARGUMENTS (or the solution of the current repository if no path
is given). Change nothing.

Say whether it passed, and name each new dependency and each rule broken, with the code that broke it. With no baseline,
say that and ask whether to make one from the present state. Do not renew a baseline to make the check pass.
