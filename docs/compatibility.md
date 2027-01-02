# Compatibility

What each package runs on, and what checks it. A row is here because a build proves it: CI, or
[`eng/pack-validate.sh`](../eng/pack-validate.sh), which consumes the packed packages from a
scratch project outside the repository.

## FusionModules (the runtime, the analyzers, the generators)

| | Supported | Checked by |
|---|---|---|
| Target frameworks | `net8.0`, `net10.0`, `net11.0` | pack-validate builds a consumer for each |
| .NET SDK that builds the consumer | 8.0.100 and later | pack-validate builds a net8.0 host with `ValidateModules()` and a module breaking MOD0001 under each SDK 8 installed; CI installs 8.0.100 and the latest 8.0 |
| Compiler (Roslyn) the analyzers load in | 4.8 and later | the analyzers and code fixes are built against Roslyn 4.8 |
| C# 14 extension blocks | recognised under a compiler that has them | the analyzer tests, run on Roslyn 5 |
| IDE | Visual Studio 2022 17.8 and later, Rider and VS Code with an SDK above | the compiler floor above; not run in CI |
| Trimming, Native AOT | not for the host: modules load by name at runtime | — |

The 0.7.0 packages and earlier were built against Roslyn 5.3: under SDK 8 the compiler refused the
analyzers (CS9057) and a host's `ValidateModules()` did not exist (CS1061). Use 0.8 or later with
SDK 8, or build with SDK 10 or later for any target framework.

## FusionModules.EntityFrameworkCore

| Target framework | EF Core |
|---|---|
| `net8.0` | 8.0.10 and later |
| `net10.0` | 10.0.0 and later |
| `net11.0` | 11.0.0 and later |

The floors are the package's dependencies, so it never raises a consumer's EF Core; pack-validate
checks each against the package's nuspec.

## FusionModules.Testing

| Target framework | Microsoft.AspNetCore.Mvc.Testing |
|---|---|
| `net8.0` | 8.0.0 and later |
| `net10.0` | 10.0.0 and later |
| `net11.0` | 11.0.0 and later |

No test framework: it works under any.

## FusionModules.Tool (`dotnet modules`)

| | Supported |
|---|---|
| Runtime the tool runs on | .NET 10 or later (`RollForward=Major`) |
| Solutions it reads | any target framework its SDK can build; `inventory` probes each host with the probe built for net8.0 |
| Roslyn it reads with | 5.12, its own, whatever the SDK |

A machine with only the .NET 8 SDK cannot run the tool; install the .NET 10 runtime beside it.
The solution under analysis keeps its own SDK through its `global.json`.

## Feature maturity

**Stable** follows semantic versioning from 1.0 on: what the table names changes only in the next major
version. Until 1.0 it is kept from one release to the next, and the changelog says so if it cannot be.
**Preview** may change in any release.

| Feature | Status | What is kept |
|---|---|---|
| `ModuleBase`, `ValidateModules()`, `KnownModules`, the startup checks | stable | the public API, locked by `PublicAPI.Shipped.txt` |
| FusionModules.EntityFrameworkCore, FusionModules.Testing | stable | the public API, locked the same way |
| Rules MOD0001–MOD0017 | stable | IDs and default severities, recorded in `AnalyzerReleases.Shipped.md` |
| `inventory`, `topology`, `compare`, `markers` | stable | the command, its options, its exit codes, its JSON |
| `baseline create`, `check` | stable | the same; also the rule IDs (`new-cycle`, `forbidden`, `threshold`, `library-user`), the level names `modules` and `projects`, the keys of `check.json`, and the [schemas](../schemas) of the baseline, the report and the configuration |
| `convert`, `join` | the command stable, the result preview | the options, the exit codes, the kinds of `MODULE-JOIN` markers, the three values of `guarantee`. Not kept: the code they write, the edits they make themselves, how many markers they leave, the JSON of `--report`. Read [what they verify](join.md) before relying on a result |
| `.fusionmodules/join-decisions.json` | stable | its keys (`keepContexts`, `decisions`, `kind`, `subject`, `title`, `why`, `code`); a `subject` is as stable as the report line it is, and a release that words one otherwise says so |
| `evaluate`, `modularize` | preview | only their JSON is versioned: `schemaVersion` 2, [schemas](../schemas) |
| `.fusionmodules/boundaries.json` and the level `declared` | preview | — |

Text for people is not a contract: the console output of any command, and its Markdown and HTML, may be
worded otherwise in any release. A script reads the exit code and the JSON. In JSON a field may be
added; one is renamed or removed only with the next `schemaVersion`, or in a major version.

### Exit codes

One meaning for every command:

| Code | Meaning |
|---|---|
| 0 | Done, and nothing is left to look at |
| 1 | Done, and something is left to you: `check` failed; `convert` or `join` left markers |
| 2 | The answer is no: `compare` found a difference, `topology` something missing or a start that would fail; `convert` or `join` wrote nothing |
| 3 | An error of the tool's own. The message names a file with the details to [report](https://github.com/gandjustas/FusionModules/issues) |
| 4 | The command line or its input is wrong: nothing was done |
| 130 | Stopped by Ctrl+C: `convert` and `join` wrote nothing |
