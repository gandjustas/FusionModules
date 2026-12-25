# `dotnet modules convert`

`convert` turns every service of a solution into a module. It moves the service's own registrations
and endpoints from `Program.cs` to a new `Module.cs`. Each service still runs on its own, as before.

**Use it** as the first change of a migration, before [`join`](join.md) puts the modules into a new
host. It is useful without `join` as well.

**Skip it** when an existing project, such as your website, is to be the host. `convert` would make
the website a module, and a module cannot be the host. Run [`join`](join.md#choose-the-host)
at once: it converts the other services itself.

## Quick start

```
dotnet modules convert MySolution.slnx --dry-run
dotnet modules convert MySolution.slnx --verify-command "dotnet test"
```

`convert` builds the services, changes the code in memory, and checks that each service still sets
up the same things. If it cannot prove that, it writes nothing.

The services need the `FusionModules` package. If none of them references it, `convert` adds it to
every web service and worker. If some do, only those are converted. An older version is raised to
the tool's own.

## What to do next

| Exit code | What happened | What to do |
|---|---|---|
| 0 | Converted | Go on to [`join`](join.md) |
| 1 | Converted, but some places would clash in one host | Follow each `MODULE-JOIN` comment, delete it, run `convert` again |
| 2 | Nothing written | Read the errors: a service does not build or start, or would change |
| 4 | Wrong command line or input | Read the message |

`convert` writes at its end, everything or nothing. Commit your changes first, so that `git diff` shows
only what it did.

A typical comment: two modules serve the same route, register the same service differently, or map
the same table. It says what clashes, where, and what to do. Clashes with one safe fix `convert`
makes itself, and lists.

The console shows what is left to you, what will differ in one host, and what was verified. The whole
report, with every statement and the reason it stays, is in a file the last line names.

## Main options

| Option | |
|---|---|
| `--dry-run` | Show the result, write nothing |
| `--verify-command <cmd>` | Run your tests on the result; if they fail, nothing is written |
| `--keep-contexts` | Leave every `DbContext` as it is; otherwise its entity configuration is split into classes |
| `--details` | Print the whole report; without it, the console gets a short one and names the file with the rest |
| `--report <file>` | Write the report as JSON |

## Known limits

- Only services that reference `FusionModules` are converted, and only on `net8.0` or later.
- A clash that shows only at run time in a library or in the environment is not seen.

## More

[Reference](reference/convert.md): [what a run does](reference/convert.md#what-a-run-does),
[every marker](reference/convert.md#module-join-markers),
[what is fixed for you](reference/convert.md#what-convert-edits-itself),
[limits](reference/convert.md#limits).
