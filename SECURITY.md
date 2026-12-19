# Security

## Reporting a vulnerability

Report it privately, through GitHub's
[private vulnerability reporting](https://github.com/gandjustas/FusionModules/security/advisories/new),
not in a public issue. Say which package and version, what an attacker can do, and how to
reproduce it.

## What runs whose code

`dotnet modules inventory`, `evaluate` without `--no-inventory`, `convert` and `join` build the
solution they are given and start each of its hosts with a probe inside, which runs the hosts'
startup code. MSBuild evaluation and package restore run code of their own too. None of it is
isolated from the machine: run these commands only on solutions you would build and run yourself.
`evaluate --no-inventory`, `inventory --static` and `topology` over an inventory file read the
sources without starting anything.

## Supported versions

Fixes go into the latest release. Before 1.0 there are no maintenance branches.
