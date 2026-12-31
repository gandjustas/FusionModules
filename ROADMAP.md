# Road to 1.0

What is left before 1.0, and what 1.0 means. What has been done is in the [changelog](CHANGELOG.md).

## What 1.0 promises

1.0 is a promise of compatibility, not a list of features. It ships when all of these hold:

| | Now |
|---|---|
| **Every supported SDK builds an application** with the packages, checked in CI | holds |
| **Every command in the documentation runs**, checked in CI | holds |
| **The documentation is of the version installed** | each package has its own README; the pages in `docs/` are not kept for each release yet |
| **A migration never changes behaviour in silence**: `convert` and `join` keep the meaning of what they move, or refuse and say where and why | holds for what they [verify](docs/reference/join.md#what-was-verified); the rest is said to be not verified |
| **What is stable is stated**, and kept from then on | [stated](docs/compatibility.md#feature-maturity), to be frozen |
| **A first result in under five minutes**, without changing the source | holds |
| **The tools are measured on a real migration** before each release | holds: [the eShop bench](.github/workflows/eshop-bench.yml) |

## Left to do

1. **Freeze the contracts** of the stable parts: the public API, the rules' IDs and severities, the commands with their exit codes and
   JSON, the files in `.fusionmodules/`.
2. **Keep the documentation of each release** reachable, linked from the package's README.
3. **Show the result before the installation**: the HTML reports of a few public solutions as pages to open, eShop first.
4. **Close the eShop case.** [eShopModules](https://github.com/gandjustas/eShopModules) is Microsoft's eShop as one modular application,
   migrated twice: by hand (`manual-migration`) and with these tools (`tool-migration`). Left: a run with the 1.0 packages from end to end,
   start-up time and latency beside memory and threads, the way back to separate deployments, and
   `tool-migration` as `main`.
5. **Watch a newcomer** go from nothing to a running application and to a report on a solution of their own, and fix what stops them.

## Perhaps

None of these holds 1.0 up.

- **Calls inside the process.** After `join` the services still call each other over HTTP. The tool could show each such call with the
  contract that would replace it; which are replaced is the owner's choice.
- **`init`**: one command that pins the tool, makes the baseline at the level that suits the solution, and writes the workflow for `check`.
- **`evaluate --open`**: the HTML report made and shown in the browser.
- **A diagnostics endpoint**, off by default: the modules in the process, and whose each endpoint and hosted service is.
- **An Aspire sample** that chooses the modules of a resource in the AppHost.
- **A finding accepted in the code**, and the same findings in the IDE.

## Targets

| Measure | Target | Now |
|---|---:|---:|
| Time to a running modular application on a clean machine | < 5 min | 13 s in a clean SDK container |
| Time to a report on a small solution | < 5 min | 8 s; 50 s with the packages to download |
| Fixes by hand for a quickstart or sample command | 0 | 0 |
| eShop's Playwright journeys after `join` | 4 of 4 | 4 of 4 once its nine markers are done; 2 of 4 right after it |
