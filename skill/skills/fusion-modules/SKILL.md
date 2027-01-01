---
name: fusion-modules
description: >-
  Analyze the architecture of a .NET solution with the `dotnet modules` command line: dependency cycles,
  coupling, unneeded project references, which projects a change reaches, where to split a monolith, whether
  services can be merged, which modules must be deployed together or can go without each other, whether a
  change or a pull request made the structure worse. Use for any question about how C# projects, modules or
  services depend on each other, even when FusionModules is not named. Анализ архитектуры .NET: циклы,
  лишние ссылки, границы модулей, проверка PR, план модульного монолита. Reads the code and does not edit it.
---

# FusionModules: analysis

Pick one command, run it on the solution file, answer from the summary it prints.

| The question | Command |
|---|---|
| Cycles, coupling, unneeded references, how far a change reaches, "what is wrong here" | `dotnet modules evaluate <sln>` |
| Which modules to make, how to split a monolith or merge services | `dotnet modules modularize <sln>` |
| Did this branch or PR make the structure worse | `dotnet modules check <sln>` |
| What a set of modules needs to be deployed together | `dotnet modules topology <sln> --modules Orders,Billing` |
| Which services and programs there are, how they are deployed | `dotnet modules inventory <sln> --static` |
| What convert or join left to do | `dotnet modules markers <sln>` |

If `dotnet modules` is not installed, `dnx --yes FusionModules.Tool evaluate <sln>` runs the same without
installing anything (.NET 10 SDK or later).

- `<sln>` is the .slnx, .sln or .slnf file. Several of them, and the user named none: ask.
- The summary comes from the code itself: answer from it, without reading the projects again to confirm it.
- The whole report is in `.fusionmodules/reports/` beside the solution, which git ignores. It can be hundreds of
  kilobytes: search it for a project's name or a heading (`## Radius of a change`, `## Use of the project references`).
- These commands evaluate the projects with MSBuild and restore packages, and start no service. `--probe`, and
  `inventory` without `--static`, build and start the user's services: only when the user asks for it.
- `check` compares with a committed baseline: 0 passed, 1 worse, 4 not compared. With no baseline, say so. `dotnet
  modules baseline create <sln>` accepts the present state as the norm, so that is the user's decision.
- `topology` exits 2 when something is missing. On any other error, quote it and stop.

Answer in the user's language: the answer first, then up to three findings with their projects or files, the projects
that could not be read if the summary names any, and one next step. The numbers have no "good" value, only better or
worse than before. A folder's name does not make it a module.

To change the code (make modules, convert and join services, move data or calls), use the skill
`fusion-modules-migration`.
