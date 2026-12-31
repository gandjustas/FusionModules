# `dotnet modules check`

`check` stops the architecture from getting worse. It compares the dependencies between modules with
a saved baseline, and fails a pull request that adds a cycle or a dependency you forbid.

**Use it** in CI, from the first day: old problems do not fail it, only new ones. There is nothing to
describe first: it takes the modules from your code.

## Quick start

```
dotnet modules baseline create MySolution.slnx
git add .fusionmodules
git commit -m "Architecture baseline"

dotnet modules check MySolution.slnx
```

| Exit code | Meaning |
|---|---|
| 0 | Passed. New dependencies may still be listed: look at them |
| 1 | Failed: a new cycle, a new forbidden dependency, or a limit you set was passed |
| 4 | Not compared: the command line, the configuration or the baseline is wrong |

**No modules in the solution?** Make the baseline with `--level folders`: it watches for cycles between the
folders inside the projects. Without it the projects are compared, and the build already keeps those out of cycles.
Projects with no folders have no such level: say which project must not use which in
[check.json](#the-configuration-fusionmodulescheckjson).

When the architecture is meant to change, run `baseline create` again and commit the new baseline.
To run it on GitHub or Azure DevOps, see [In CI](#in-ci).

## What it takes for a module

A project with a `ModuleBase`, together with the libraries that only it uses:

```text
Orders.Module → Orders.Application → Orders.Infrastructure     the module Orders.Module
Catalog.Module → Catalog.Application                           the module Catalog.Module
both → Shop.Common                                             shared: belongs to neither
```

A solution with fewer than two such projects is compared project by project.

## When a library gets another user

Suppose Catalog starts to reference `Orders.Infrastructure`. No analyzer objects, because that library
is not a module. `check` says so, even before anything is called, and names what is:

```text
### Libraries with another user

- Orders.Infrastructure: only Orders.Module used it, and Catalog.Module uses it now. Its code uses OrderStore.Read.
  - `Catalog.Application/Catalog.Application.csproj:8`
  - `Catalog.Application/CatalogService.cs:14`
```

This does not fail the check, because sharing a library is often right. Look at what it holds:

- **Fine to share**: contracts, common types, helpers. They have no data and no rules of one module.
- **Dangerous to share**: a module's entities, its `DbContext`, its rules. Catalog can now change orders
  past Orders. Ask Orders for it through a contract instead.

To make such a use fail, compare project by project (`--level projects`) and
[forbid](#the-configuration-fusionmodulescheckjson) `Catalog*` → `Orders.*`.

The rest of this page is the detail.

## How the code is read

Both read the code as [`evaluate`](evaluate.md) does and take its input and inventory options
(`--include`, `--exclude`, `--no-restore`, `--include-tests`, `--probe`, `--inventory <file>`).
Without `--probe` nothing is built or started, and the answer is the same on every machine: the usual
choice in CI. `check` refuses to compare a run with a baseline made the other way, since the
dependencies would differ for that alone.

## Levels

The rules are over the modules of one level. `baseline create` takes the first that the solution has,
unless `--level` or `check.json` names one, and `check` keeps the baseline's:

- `modules`: the modules of the code, as [above](#what-it-takes-for-a-module). A link to a shared library is
  not a link between modules. `baseline create` says which projects are in no module and are not
  compared.
- `projects`: each project is a module. The default with fewer than two projects with a `ModuleBase`. The build
  already keeps projects out of cycles, so give this level [rules](#the-configuration-fusionmodulescheckjson), or
  choose `folders`.
- `folders`: the first level of folders under the projects; a file at a project's top is a module
  of its own. Or a level's name as evaluate writes it — `folders, depth 2`.
- `declared`: modules [you write down yourself](boundaries.md), for the rare case when the projects do
  not show them.

A level where the modules are already in one large cycle is a poor one to check: every new file
that joins the cycle grows it. Choose the level where the boundaries you mean to keep are.

## The configuration: `.fusionmodules/check.json`

Beside the solution, committed with the baseline. Every part is optional; with no file at all, a
new cycle is the one rule.

```jsonc
{
  "$schema": "https://raw.githubusercontent.com/gandjustas/FusionModules/master/schemas/check-config.schema.json",
  "forbid": [
    { "from": "Orders*", "to": "Catalog*", "why": "Orders reads the catalog through Shop.Contracts" }
  ],
  "thresholds": {
    "coupling": { "maxIncrease": 0.01 },
    "cohesiveLinks": { "min": 0.6 }
  }
}
```

Comments and trailing commas are fine; a key the tool does not know is an error (exit 4), so a typo
does not switch a rule off without a word. `from` and `to` are globs over the level's module names:
`*` any run of characters, `?` one, the case as written; the whole name must match. `why` is said
with each finding.

## The rules

### new-cycle

A dependency the baseline does not have that puts modules in a cycle — a new one, or a cycle of the
baseline grown by a module. The finding names the dependencies the change added that close it, each
with the lines that make it. A cycle the baseline has already does not fail the check; breaking it
is evaluate's [Cycles](evaluate.md) section's job.

### forbidden

A dependency a `forbid` rule matches. One the baseline does not have is an error; one it has is a
warning on every run, so it is not forgotten.

### library-user

A library that one module used has another user, or a shared one has a new user. Only reported: a note
in SARIF, a line on the console, never a failure. It names the reference in the `.csproj`, what else comes
with it, and the types the new user's code uses, or that none does. At the level `modules` only.

### threshold

A measure of the level outside its limits: `max`, `min`, `maxIncrease` and `maxDecrease` (against
the baseline), for `coupling` (the share of links between modules), `cohesiveLinks` (the share
inside them) and `propagationCost` (the share of pairs of types one reaches from the other). Off
unless set. The measures move a little with the SDK's generators and with the machine; set a
threshold with that margin.

## What it writes

`--format md|json|sarif`, repeatable; with `-o <dir>` all three (`check.md`, `check.json`,
`check.sarif`), with `-o <file>` the one its extension names, without `-o` Markdown to standard
output.

- **Markdown**: the verdict, the findings with their lines, a table of the measures (baseline, now,
  delta), the libraries with another user, the dependencies added with up to five places each, those
  removed. Made to be a pull
  request's comment or a job's summary.
- **JSON**: the same, `schemaVersion` 1, [schemas/check.schema.json](../schemas/check.schema.json).
- **SARIF 2.1.0**: a result per finding, located at each line that makes its dependencies, paths
  from the repository's root — what code scanning and other SARIF viewers annotate.

The baseline is [schemas/baseline.schema.json](../schemas/baseline.schema.json): the modules, every
dependency with its number of links, the cycles, the measures, and the tool and commit it was made
with. Nothing in it changes between two runs on the same code, so a change to it is a change to
review. Make it again (`baseline create`) when the architecture is meant to change: a module
renamed, a dependency accepted, a cycle that was broken.

## Exit codes

- **0** — passed: no error. Warnings and deltas may be in the report.
- **1** — failed: a new cycle, a new forbidden dependency, or a threshold crossed.
- **4** — nothing compared: a wrong command line, configuration or baseline, no baseline, or an
  input `evaluate` would refuse.

`baseline create` exits 0 when the baseline is written and 4 on the same input errors. These codes
are part of the [stability promise](compatibility.md#feature-maturity).

## In CI

### GitHub Actions

The repository's action runs `check`, writes the Markdown to the job's summary, annotates each
finding on its lines, and — with `comment: true` — posts it on the pull request, updating its
earlier comment. The job fails when the check does.

```yaml
jobs:
  architecture:
    runs-on: ubuntu-latest
    permissions:
      contents: read
      pull-requests: write # only for comment: true
    steps:
      - uses: actions/checkout@v7
      - uses: actions/setup-dotnet@v6
        with:
          dotnet-version: 10.0.x
      - uses: gandjustas/FusionModules/.github/actions/check@v0.30.0 # a release tag
        with:
          solution: MySolution.slnx
          tool-version: 0.30.0 # the tool of the same release
          comment: true
```

Inputs: `solution`; `args` (check's other options); `tool-version` (default: the
release of the action's tag; the latest one for a branch, a commit, or a tag up to `v0.30.0`);
`tool` (a command instead of installing the tool); `annotate` (default `true`); `comment` (default
`false`; a pull request from a fork gets no write permission: the run says that the comment was not
posted, and does not fail for it); `token`. Up to `v0.30.0` the action neither annotated nor commented.
Outputs: `passed`, `report` (the directory of the three files), `comment-posted` (`true` when this run
posted the comment or updated it). To show the SARIF in code scanning
as well, upload `${{ steps.<id>.outputs.report }}/check.sarif` with `github/codeql-action/upload-sarif`.

This repository checks itself with the action, the tool built from the same commit: see the
`architecture` job in [ci.yml](../.github/workflows/ci.yml) and [.fusionmodules/](../.fusionmodules).

### Azure DevOps

```yaml
steps:
  - task: UseDotNet@2
    inputs:
      version: 10.0.x
  - script: |
      dotnet tool install --global FusionModules.Tool --version 0.30.0
      echo "##vso[task.prependpath]$HOME/.dotnet/tools"
    displayName: Install dotnet-modules
  - script: dotnet-modules check MySolution.slnx -o "$(Agent.TempDirectory)/check"
    displayName: Architecture check
  - script: |
      echo "##vso[task.uploadsummary]$(Agent.TempDirectory)/check/check.md"
      jq -r '.findings[] as $f | ([$f.dependencies[]?.places[]?] | if length == 0 then [null] else . end)[]
        | "##vso[task.logissue type=\($f.severity)" + (if . == null then "" else ";sourcepath=\(.file);linenumber=\(.line)" end) + "]\($f.text)"' \
        "$(Agent.TempDirectory)/check/check.json"
    displayName: Architecture summary
    condition: always()
  - publish: $(Agent.TempDirectory)/check/check.sarif
    artifact: CodeAnalysisLogs # what the SARIF SAST Scans Tab extension shows
    condition: always()
```

The summary appears on the run's Extensions tab; the findings as errors and warnings on the run,
at their files and lines.

## Known limits

- **A renamed module** is a module removed and one added: its dependencies count as removed and
  added, and a forbid rule written for the old name no longer matches. The report says which
  modules of the baseline are gone. Make the baseline again with the rename.
- **The places** are where the walk found a link: a call, a type named, a member read, along the
  calls from the entries. A dependency through code no entry reaches is not a dependency here, as
  in `evaluate`.
- **A dependency through an abstraction** resolved by the inventory (an interface to its one
  implementation in another module) is there with the inventory and not without it; that is why
  `check` takes the baseline's mode.
- **Not checked**: what the references of the project files allow, the packages, the runtime's
  composition. `check` is about the code's dependencies; the [analyzers](../README.md#rules) check
  the modules' rules at build time.
