# FusionModules

A modular monolith for ASP.NET Core with no framework: a module is an ordinary class library,
activated by naming its assembly in `HOSTINGSTARTUPASSEMBLIES`. One image, any deployment
topology, chosen by an environment variable rather than a rebuild. The package is one base class
over `IHostingStartup` and `IStartupFilter`, plus the analyzers that stop the architecture from
leaking.

```csharp
// OrdersModule/Module.cs
using FusionModules;

[assembly: HostingStartup(typeof(Module))]

class Module : ModuleBase
{
    protected override void ConfigureServices(IHostApplicationBuilder builder)
        => builder.Services.AddScoped<IOrderService, OrderService>();

    protected override void Configure(IApplicationBuilder app)
        => app.UseEndpoints(e => e.MapGroup("/orders").MapGet("/unpaid", (IOrderService s) => s.Unpaid()));
}
```

```csharp
// the host: it knows nothing about any module
var builder = WebApplication.CreateBuilder(args).ValidateModules();
var app = builder.Build();
app.UseRouting();
app.Run();
```

`ValidateModules()` and `KnownModules` are generated from the host's references. The analyzers
(MOD0001–MOD0017) come with the package: modules expose no public types, the host never uses a
module's types, a module that would never load fails the build.

Targets `net8.0`, `net10.0` and `net11.0`; the analyzers load in the compiler of .NET SDK 8.0.100
and later.

- [Documentation for this version]({docs}/README.md)
- [The rules]({docs}/docs/rules)
- [Samples]({docs}/samples)
- [Compatibility]({docs}/docs/compatibility.md)
- [Changes]({docs}/CHANGELOG.md)
