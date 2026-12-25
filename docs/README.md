# Documentation

New here? Read the [README](../README.md) first: it shows what a module and a host look like.

## Writing a modular application

| I want to… | Read |
|---|---|
| know what is checked at startup, and how to configure it | [runtime.md](runtime.md) |
| share one EF Core context between modules | [ef-core.md](ef-core.md) |
| test a host with a chosen set of modules | [testing.md](testing.md) |
| know which modules a deployment needs | [topology.md](topology.md) |
| understand a build error or warning, `MOD0001` and on | [rules/](rules/) |
| change what the package does to a build | [msbuild.md](msbuild.md) |

## Moving an existing system to modules

Each step is one command of the `dotnet modules` tool. You can stop after any of them.

| Step | Command | Changes the code? |
|---|---|---|
| 1. See what the services are and do | [inventory](inventory.md) | no |
| 2. See how the code hangs together | [evaluate](evaluate.md) | no |
| 3. See what modules it could have | [modularize](modularize.md) | no |
| 4. Turn each service into a module | [convert](convert.md) | yes |
| 5. Put the modules into one host | [join](join.md) | yes |
| 6. Keep it from getting worse, in CI | [check](check.md) | no |

## Details

- [reference/](reference/): every option, rule and limit of the five larger commands. Look things
  up there; it is not meant to be read through.
- [boundaries.md](boundaries.md): modules that the projects do not show. Rarely needed.
- [compatibility.md](compatibility.md): supported SDKs and frameworks, and what may still change.
- [upgrading.md](upgrading.md): from 0.3 and earlier.
- [performance.md](performance.md): what the package costs a build and a request.
- [experiments/](experiments/): the tools tried on a real migration, with numbers.
