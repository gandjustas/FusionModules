# FusionModules.Tool

`dotnet modules`: analyse a .NET solution's architecture, and move a solution of services to a
[FusionModules](https://www.nuget.org/packages/FusionModules) modular monolith.

```bash
dotnet tool install --global FusionModules.Tool

# The architecture of a solution, without running any of its code
dotnet modules evaluate MySolution.slnx --no-inventory -o architecture
```

A pre-release version, or one from a local feed into a repository with `<packageSourceMapping>`:
see [installing]({docs}/docs/inventory.md).

The commands of this version are listed by `dotnet modules --help`; the documentation linked
below is the documentation of this version, not of the repository's `master`.

| Command | Runs the solution's startup code | Changes files |
|---|---|---|
| `evaluate --no-inventory`, `inventory --static`, `topology` (over an inventory file) | no | no |
| `inventory`, `evaluate` | yes (a probe in each host) | no |
| `convert --dry-run`, `join --dry-run` | yes | no |
| `convert`, `join` | yes | yes |

Every command also evaluates MSBuild and restores packages, which have effects of their own.

Needs a .NET 10 or newer runtime to run, whatever the solution targets.

- [Documentation for this version]({docs}/README.md#migrating-an-existing-system)
- [evaluate]({docs}/docs/evaluate.md) · [inventory]({docs}/docs/inventory.md) · [convert]({docs}/docs/convert.md) · [join]({docs}/docs/join.md)
- [Changes]({docs}/CHANGELOG.md)
