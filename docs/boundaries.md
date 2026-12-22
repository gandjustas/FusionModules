# Declared boundaries

You decide what the modules are and which of them must not use each other. Write it in
`.fusionmodules/boundaries.json`, and the tools keep to it: a pull request that crosses a boundary
fails.

**Use it** as soon as the team agrees on the modules, even if the code does not follow them yet. What
is broken already is a warning; only new crossings fail.

## Quick start

1. Put the file beside the solution:

   ```jsonc
   {
     "$schema": "https://raw.githubusercontent.com/gandjustas/FusionModules/master/schemas/boundaries.schema.json",
     "modules": [
       { "name": "Orders", "include": ["Shop.Orders.*"] },
       { "name": "Basket", "include": ["Shop.Basket.*"] }
     ],
     "separate": [
       { "between": ["Basket", "Orders"], "why": "the basket hands over to orders by an event" }
     ],
     "shared": ["Shop.Contracts*"]
   }
   ```

2. See what crosses the boundaries today:

   ```
   dotnet modules evaluate MySolution.slnx --no-inventory
   ```

3. Record that state, and commit the folder:

   ```
   dotnet modules baseline create MySolution.slnx --no-inventory --level declared
   ```

4. Run the [check](check.md) on every pull request:

   ```
   dotnet modules check MySolution.slnx --no-inventory
   ```

## What a developer sees

Someone calls the orders from the basket. The check fails and shows where:

```
Error (forbidden): Basket → Orders is forbidden: the basket hands over to orders by an event.
  src/Basket/BasketService.cs:26
```

They can send an event, move what is needed into a shared contract, or, if the boundary is wrong,
change `boundaries.json` in the same pull request, where the reviewer sees it.

## The file

- **`modules`**: a name, and patterns for the namespaces or projects that belong to it. `*` is any
  text, `?` one character. The first module that matches wins, so put general patterns last.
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
- **Separation works both ways.** For "Web may use Core, but not the reverse", add a `forbid` rule to
  [`check.json`](check.md#the-configuration-fusionmodulescheckjson).
- Patterns match namespaces and project names, not folders.
- `modularize` can place a type in another module than the declared one. It says so, and does not
  move the type.
- `convert` and `join` do not read the file.
