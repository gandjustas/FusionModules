# Upgrading from 0.3 and earlier

What later versions changed is in the [changelog](../CHANGELOG.md).

## From 0.3

- MOD0001 reports a public `PageModel` in a module, as it does a controller: a public one takes the
  services it is built with and the models it binds public with it. Razor Pages finds an internal
  one as it is. `dotnet format analyzers --diagnostics MOD0001` makes them internal and leaves their
  constructors and handler methods public, as they have to stay.
- MOD0001 reports a public SignalR hub the same way, and the same command makes it internal. The
  client interface of a `Hub<TClient>` stays exempt and public: SignalR's generated proxy needs it
  ([MOD0010](rules/MOD0010.md)).

## From 0.1

0.2 numbers the rules by severity — errors first, then warnings — and that moves most of them.
**Every `#pragma warning disable`, `<NoWarn>` and `.editorconfig` severity that names a rule has to
be renumbered**, or it silently applies to a different rule:

| 0.1 | 0.2 | Rule |
|---|---|---|
| MOD0001 | MOD0001 | A module must not expose public types — controllers included now |
| MOD0002 | MOD0002 | The type named by HostingStartup must be a module — now with a code fix |
| MOD0005 | MOD0003 | A module must be named by an assembly-level HostingStartup attribute |
| MOD0003 | MOD0004 | The host must not use types from a module |
| — | MOD0005 | A library that is not a module must not use types from a module |
| — | MOD0006 | The host's builder does not load modules (`CreateSlimBuilder`, `CreateEmptyBuilder`) |
| MOD0004 | MOD0007 | The host must not declare an ApplicationPart for a module |
| MOD0006 | MOD0008 | A module must not replace the application pipeline |
| MOD0007 | MOD0009 | A module must not register itself as a startup filter — was "Redundant IStartupFilter registration"; now an error, only for the module itself, with a code fix |
| MOD0009 | MOD0010 | A hub's client interface must be reachable from SignalR's generated proxy |
| — | MOD0011 | MVC never discovers the module's controllers or pages — with a code fix |
| — | MOD0012 | The host does not validate its modules |
| MOD0020 | MOD0013 | The FusionModules package is not referenced |
| MOD0008 | — | A hosted service in a module: removed. Delete its suppressions — under 0.2, MOD0008 is an error |

Besides the numbers:

- A module overrides `ConfigureServices(IHostApplicationBuilder)`. The
  `ConfigureServices(WebHostBuilderContext, IServiceCollection)` overload still runs, after it, but is
  obsolete; the code fix for CS0672 moves its body across.
- A module's controllers are internal, like the rest of it: MOD0001 reports a public one and its
  fix makes it internal, and MOD0011 reports a module that then never calls
  `AllowInternalControllers()` — its fix writes the call.
- `GetLoadedModules` returns the host's own assembly first, as before, then each module after the
  modules it references, and by name otherwise, whatever order `HOSTINGSTARTUPASSEMBLIES` lists them
  in; a composing module no longer has to be listed last.
- The host checks `HOSTINGSTARTUPASSEMBLIES` itself: call the generated `builder.ValidateModules()`
  where the builder is created. MOD0012 says where it is missing, and its code fix adds it.
