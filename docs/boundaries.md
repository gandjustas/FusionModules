# Declared boundaries

You rarely need this page. The tools take the modules from your code: a project with a `ModuleBase` and
the libraries only it uses ([how](check.md#what-it-takes-for-a-module)). To forbid one dependency, add a
rule to [`check.json`](check.md#the-configuration-fusionmodulescheckjson).

`.fusionmodules/boundaries.json` is for modules that the projects do not show:

- **several modules live in one project**, as namespaces;
- **there is no `ModuleBase` yet**, and you want to keep the future modules apart while you get there.

Delete the file when the modules have projects of their own.

## Quick start

1. Put the file beside the solution:

   ```jsonc
   {
     "$schema": "https://raw.githubusercontent.com/gandjustas/FusionModules/master/schemas/boundaries.schema.json",
     "modules": [
       { "name": "Orders", "include": ["Shop.Orders*"] },
       { "name": "Basket", "include": ["Shop.Basket*"] }
     ],
     "separate": [
       { "between": ["Basket", "Orders"], "why": "the basket hands over to orders by an event" }
     ],
     "shared": ["Shop.Contracts*"]
   }
   ```

2. See what crosses the boundaries today, then record it and commit the folder:

   ```
   dotnet modules evaluate MySolution.slnx --no-inventory
   dotnet modules baseline create MySolution.slnx --no-inventory --level declared
   ```

3. Run the [check](check.md) on every pull request:

   ```
   dotnet modules check MySolution.slnx --no-inventory
   ```

What is broken already is a warning; only new crossings fail:

```
Error (forbidden): Basket → Orders is forbidden by "Basket → Orders": the basket hands over to orders by an event.
  src/Basket/BasketService.cs:26
```

## The file

- **`modules`**: a name, and patterns for the namespaces or projects that belong to it. `*` is any
  text, `?` one character. `Shop.Basket*` takes `Shop.Basket` and what is under it; `Shop.Basket.*`
  only what is under it. The first module that matches wins, so put general patterns last.
- **`separate`**: two modules that must not use each other, in either direction, and why.
- **`shared`**: what every module may use. It belongs to no module, even if a module's pattern
  matches it.

Code that matches nothing is not checked; `evaluate` lists it. A mistake in the file, such as an
unknown name, is an error (exit code 4). `--boundaries <file>` reads another file.

[`modularize`](modularize.md) respects the file too: it never merges two declared modules.

## Known limits

- **What is not separated is allowed.** `check` lists a new dependency between two modules, and
  passes.
- **Code that nothing calls is not checked.** A forbidden call in an unused method is reported when
  something starts to call it.
- **Separation works both ways.** For one direction, add a `forbid` rule to `check.json`.
- Patterns match namespaces and project names, not folders.
- `modularize` can place a type in another module than the declared one. It says so, and does not
  move the type.
- `convert`, `join` and the level `modules` do not read the file.
