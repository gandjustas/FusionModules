# Declared boundaries: `.fusionmodules/boundaries.json`

`evaluate` and `modularize` say where the code could be divided; the architect decides where it is.
`.fusionmodules/boundaries.json`, beside the solution, writes that decision down, and the tools take
it from there:

- **`check`** keeps it: at the level `declared`, the modules are the declared ones, and every
  separation is a rule ([check](check.md)).
- **`evaluate`** reports what crosses it: a Declared boundaries section, and a finding at the top of
  the summary when the code uses across a separation ([evaluate](evaluate.md)).
- **`modularize`** respects it: it never merges the features of two declared modules into one, it
  names a proposed module after the declared module most of its types are in, and it says when a
  module's types lie in more than one ([modularize](modularize.md)).

The file is read from `.fusionmodules/boundaries.json` beside the solution or project given, or from
`--boundaries <file>`. Without one, nothing changes. A file the tools cannot read the way it is
written — an unknown field, a module declared twice, a separation naming a module that is not
declared — is an error (exit 4), not a warning: a boundary that silently means nothing is worse than
none.

## The file

```jsonc
{
  "$schema": "https://raw.githubusercontent.com/gandjustas/FusionModules/master/schemas/boundaries.schema.json",
  "modules": [
    { "name": "Ordering", "include": ["Ordering.*", "eShop.Ordering.*"] },
    { "name": "Catalog", "include": ["Catalog.API", "eShop.Catalog.*"] },
    { "name": "Basket", "include": ["Basket.API"] }
  ],
  "separate": [
    { "between": ["Basket", "Ordering"], "why": "the basket hands over to ordering by an event only" }
  ],
  "shared": ["eShop.ServiceDefaults", "EventBus*", "eShop.Contracts"]
}
```

Comments and trailing commas are allowed.

- **`modules`**: a name and `include` globs. A glob is matched against the whole of a top-level
  type's namespace and against its project's name (`*` any run of characters, `?` one; case as
  written). A type is the **first** module's that matches it, so a catch-all goes last. Nested types
  go with the type they are in.
- **`separate`**: pairs of declared modules neither of which may use the other, with why. A use is
  any link the walk follows from the code of one to the code of the other: a call, a type named, an
  implementation reached through an abstraction.
- **`shared`**: globs, matched the same way, for what anyone may use — service defaults, an event
  bus, a contracts project. They are checked before `modules`: a shared type is no module's, and
  links to it or from it are not counted.

A type no glob matches is undeclared: it is no module's either. `evaluate` lists the namespaces of
the undeclared types, the largest first — what to declare next.

## With check

```
dotnet modules baseline create MySolution.slnx --no-inventory --level declared
dotnet modules check MySolution.slnx --no-inventory
```

At the level `declared` the modules are the declared ones, the dependencies are the links between
them (shared and undeclared code left out), and every separation is a pair of `forbid` rules, one
each way, with its `why`. A separation the code crosses at the baseline is a warning on every run;
a new crossing fails the check, with the files and lines that make it. `check.json`'s own `forbid`
rules and thresholds apply as well.

## With evaluate

The section Declared boundaries gives each declared module's reached types, the shared and the
undeclared, and a table of the separations crossed: the pair, the links, why it is separate, and
where the code makes them. A crossed separation is the summary's first finding. In the JSON it is
`boundaries` (null without the file).

## With modularize

`modularize` builds its modules from the features the entries serve, and merges them while they
share code. With declared boundaries it does not merge two groups whose entries are in different
declared modules — the same wall it keeps between projects that are modules already. A proposed
module most of whose types are in one declared module takes that module's name. A module whose
types lie in more than one declared module says so in its reasons (`declared` in the JSON, "crosses
declared modules" in the Markdown): a feature reaches code of another declared module alone, and
either that code belongs to it or the declaration does not hold.

## Known limits

- The walls are between entries: a type is placed with the features that reach it, whatever module
  it is declared in. The reasons say where that happens; `modularize` does not move it for you.
- Globs match namespaces and project names, not folders. A folder that is not a namespace is
  declared by the namespace its types are in.
- **Only code an entry reaches counts**, as everywhere in `evaluate` and `check`: a use of the other
  module in a method nothing calls yet crosses nothing, and fails the check of the change that first
  calls it.
- **What no separation names is allowed.** A new dependency between two declared modules is in
  check's "Dependencies added", and passes unless a rule forbids it or it makes a cycle.
- A separation is symmetric. A one-way rule ("Web may use Core, not the reverse") is a `forbid`
  rule in `check.json` at the level `declared`.
