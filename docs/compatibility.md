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

| Feature | Status |
|---|---|
| `ModuleBase`, `ValidateModules()`, `KnownModules`, the startup checks | stable within 0.x: public API locked by `PublicAPI.Shipped.txt` |
| Rules MOD0001–MOD0017 | stable IDs and default severities, recorded in `AnalyzerReleases.Shipped.md` |
| FusionModules.EntityFrameworkCore, FusionModules.Testing | stable within 0.x, API locked the same way |
| `dotnet modules inventory`, `topology`, `compare` | preview |
| `dotnet modules evaluate`, `modularize` | preview: the commands and their Markdown and HTML may change |
| The JSON of `evaluate` and `modularize` | versioned: `schemaVersion` 2, schemas in [schemas/](../schemas); a field may be added within a version, one removed or renamed takes the next |
| `dotnet modules baseline create`, `check` | preview, but the exit codes (0 passed, 1 failed, 4 input error), the rule IDs (`new-cycle`, `forbidden`, `threshold`, `library-user`), the level names `modules` and `projects`, and the configuration's keys are kept within 0.x |
| `.fusionmodules/boundaries.json` | preview, but its keys (`modules`, `include`, `separate`, `between`, `why`, `shared`) and the level name `declared` are kept within 0.x |
| `.fusionmodules/join-decisions.json` | preview, but its keys (`decisions`, `kind`, `subject`, `title`, `why`, `code`) are kept within 0.x; a `subject` is as stable as the report line it is, and a release that words one otherwise says so |
| The baseline, the check report and `check.json` | versioned: `schemaVersion` 1, schemas in [schemas/](../schemas) |
| The verification at the end of `convert`'s and `join`'s reports | preview: the checks may grow; `guarantee` keeps its three values |
| `dotnet modules convert`, `join` | preview: read [what they verify](join.md) before relying on a result |

Preview means the command, its options, its exit codes and its output can change in any release.
