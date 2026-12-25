# FusionModules

Build one ASP.NET Core application from modules, and choose at deployment which of them each
instance runs. The same build is a monolith or a set of services; an environment variable decides.

## Why

A monolith split into folders is hard to take apart later. A set of services costs containers,
network calls and version skew from the first day. With FusionModules you write ordinary class
libraries and postpone the choice: run everything in one process now, move a module to a process of
its own when it needs one, without a rebuild.

ASP.NET Core can do this by itself (`IHostingStartup`), but it fails quietly: a misspelt name or a
forgotten attribute gives a 404, not an error. This package is one small base class, a check at startup
that names the module that did not load, and analyzers that fail the build when an attribute is
missing or one module reaches into another.

## When to use it

**Use it** when an application has parts that different people change, or that may be deployed apart.

**Do not use it** for a small application with one part, or when you need `PublishTrimmed` or
`PublishAot`: modules are loaded by name.

The other packages are optional: [EntityFrameworkCore](https://www.nuget.org/packages/FusionModules.EntityFrameworkCore)
shares one `DbContext` between modules, [Testing](https://www.nuget.org/packages/FusionModules.Testing)
starts a chosen set of them in a test, and the [Tool](https://www.nuget.org/packages/FusionModules.Tool)
analyses a solution or moves existing services to modules.

## Get started

```bash
dotnet new web -n Shop.Host
dotnet new classlib -n Orders          # then delete Orders/Class1.cs
dotnet add Orders package FusionModules
dotnet add Shop.Host package FusionModules
dotnet add Shop.Host reference Orders
```

The module registers its own services and endpoints. Nothing in it is public:

```csharp
// Orders/Module.cs
using FusionModules;

[assembly: HostingStartup(typeof(Module))]

sealed class Module : ModuleBase
{
    protected override void ConfigureServices(IHostApplicationBuilder builder) =>
        builder.Services.AddSingleton<OrderList>();

    protected override void Configure(IApplicationBuilder app) =>
        app.UseEndpoints(endpoints => endpoints.MapGet("/orders", (OrderList orders) => orders.All));
}

sealed class OrderList
{
    public string[] All => ["Order 1", "Order 2"];
}
```

The host references the module, so that it is copied next to it, and uses none of its types:

```csharp
// Shop.Host/Program.cs
var builder = WebApplication.CreateBuilder(args).ValidateModules();
var app = builder.Build();
app.UseRouting();
app.MapGet("/", () => "shop");
app.Run();
```

Run it with the module, then without:

```bash
HOSTINGSTARTUPASSEMBLIES=Orders dotnet run --project Shop.Host -- --urls http://localhost:5080
curl http://localhost:5080/orders      # ["Order 1","Order 2"]; without the variable, 404
```

In PowerShell, set it first: `$env:HOSTINGSTARTUPASSEMBLIES = "Orders"`.

## Common tasks

**Make a module of several libraries.** One project has the `ModuleBase`; the rest are ordinary
libraries it references. They need neither this package nor internal types.

```text
Shop.Host              references Orders and Catalog
Orders                 the module: Module.cs, endpoints
Orders.Application     its libraries; only Orders references them
Orders.Infrastructure
Catalog                another module
Shop.Contracts         interfaces the modules call each other through
```

**Call another module.** Put an interface in a shared library. One module implements it, another
asks for it in a constructor or a handler:

```csharp
// Shop.Contracts/IStock.cs
public interface IStock
{
    int Left(string product);
}
```

```csharp
// Catalog/Module.cs
using FusionModules;

[assembly: HostingStartup(typeof(Module))]

sealed class Module : ModuleBase
{
    protected override void ConfigureServices(IHostApplicationBuilder builder) =>
        builder.Services.AddSingleton<IStock, Stock>();

    protected override void Configure(IApplicationBuilder app) =>
        app.UseEndpoints(endpoints => endpoints.MapGet("/catalog", () => "catalog"));
}

sealed class Stock : IStock
{
    public int Left(string product) => 5;
}
```

When the two run apart, a third module implements the interface over HTTP: see the
[transports sample]({docs}/samples/06-transports).

**Deploy one image as several services.** Separate names with `;`:

```yaml
orders:   { environment: { HOSTINGSTARTUPASSEMBLIES: "Orders" } }
monolith: { environment: { HOSTINGSTARTUPASSEMBLIES: "Orders;Catalog" } }
```

**Use controllers.** In `ConfigureServices`:
`builder.Services.AddControllers().AddApplicationPart(typeof(Module).Assembly).AllowInternalControllers();`

## If it does not work

- **404 on a module's route.** The module is not named in `HOSTINGSTARTUPASSEMBLIES` where the
  application runs. The log line that starts with `Topology:` lists the modules that loaded, or says
  `modules: none` and names those the host knows.
- **MOD0001, a public type in a module.** Make it `internal`. If another module needs it, move it to
  a shared library.
- **MOD0004, the host uses a module's type.** Move that code into the module.

Every rule has a [page of its own]({docs}/docs/rules).

## More

[Documentation]({docs}/docs/README.md) · [Samples]({docs}/samples) ·
[Compatibility]({docs}/docs/compatibility.md): `net8.0`, `net10.0`, `net11.0`, SDK 8.0.100 and later ·
[Changes]({docs}/CHANGELOG.md)
