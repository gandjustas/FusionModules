# `dotnet modules join` (preview)

`join` puts several services into one host, so that they run as one process. Each service becomes a
module, and its project becomes a library.

**Use it** when the services should be deployed together. Run [`convert`](convert.md) first; `join`
starts from its result.

## Quick start

```
dotnet modules join MySolution.slnx --host src/Host --dry-run
dotnet modules join MySolution.slnx --host src/Host --verify-command "dotnet test"
```

`--host` is an existing project, or a folder for a new one. `--dry-run` shows the result and writes
nothing.

`join` makes the changes in a copy, builds it, starts the host without its databases and brokers,
compares what the host sets up with what the services set up, and publishes the host. Only then does
it write to your solution.

The `FusionModules` packages of the solution are raised to the tool's version: the code `join`
writes needs it.

## What to do next

| Exit code | What happened | What to do |
|---|---|---|
| 0 | Joined, and nothing is left to look at | Run your own tests, then commit |
| 1 | Written, but something in the host differs | Find the `MODULE-JOIN` comments and follow each |
| 2 | Nothing written | Fix each problem printed: it has a file, a line and a `Do:` |
| 4 | Wrong command line or input | Read the message |

Once it is joined, let CI keep the modules apart: `baseline create --level modules`, then
[`check`](check.md) on each pull request.

After an edit, delete its comment and run `join` again. If `convert` left comments, `join` does
nothing but list them (exit 1).

`dotnet modules markers` lists all the comments that are left.

The console shows what is left to you and what the host does otherwise. What `join` moved and changed,
step by step, is in a file the last line names.

## When a difference is intended

A comment comes back for as long as its reason is there. If the difference is what you want, record
that instead:

```
dotnet modules join MySolution.slnx --host src/Host --accept join-registration --why "called in process now"
```

To take some of a kind, add `--subject "*IBasketService*"`. The decision goes to
`.fusionmodules/join-decisions.json`. Commit the file. The comment returns only
if the code the decision was about changes.

Commit `Properties/modules-before-join.json` in the host too: later runs compare with it.

## Main options

| Option | |
|---|---|
| `--host <project>` | The host to join into |
| `--dry-run` | Show the result, write nothing |
| `--verify-command <cmd>` | Run your tests on the result; if they fail, nothing is written |
| `--setting <key>=<value>` | Choose the value of a setting on which the services disagree |
| `--keep-contexts` | Leave every `DbContext` as it is |
| `--accept [join-<kind>]`, `--subject <glob>`, `--why <text>` | Record a difference as intended |
| `--details` | Print the whole report; without it, the console gets a short one and names the file with the rest |
| `--report <file>` | Write the report as JSON |

## Known limits

Exit 0 means that the host builds, starts and is set up like the services were. It does not mean
that every request behaves the same. Check yourself:

- **Sign-in.** One host has one default authentication scheme. Pages and code that name no scheme
  now use the host's.
- **Data.** Nothing is migrated or moved, and no database is opened.
- **Messages.** No message is sent or received.
- **Deployment.** Compose files, Dockerfiles, Kubernetes manifests and gateways are named in the
  report, not edited.

The full list is in the [reference](reference/join.md#known-limits).

## More

[Reference](reference/join.md): [every step](reference/join.md#what-join-does),
[markers](reference/join.md#markers), [problems](reference/join.md#problems),
[DbContexts](reference/join.md#dbcontexts), [decisions](reference/join.md#decisions).
