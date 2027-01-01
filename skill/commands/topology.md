---
description: Say what a set of modules lacks to be deployed together
---

Use the `fusion-modules` skill: run `dotnet modules topology <solution> --modules $ARGUMENTS`. With no modules given, ask
which ones. Change nothing.

Say whether they can be deployed together; if not, which module is missing, and which code needs it.
