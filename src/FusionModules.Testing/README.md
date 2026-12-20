# FusionModules.Testing

Integration tests for a [FusionModules](https://www.nuget.org/packages/FusionModules) host, one
topology at a time, with any test framework.

```csharp
using var factory = new ModularWebApplicationFactory<Program>("Orders.Entities", "OrdersModule");
using var client = factory.CreateClient();

var response = await client.GetAsync("/orders/unpaid");

// Which module serves which route, attribute routes and minimal APIs alike.
var routes = factory.Services.Routes();
```

`ModularWebApplicationFactory` starts the host with exactly the modules a test names.
`UseConnectionStrings` gives a topology test connection strings that parse and are never opened,
and `WithoutApplicationHostedServices` takes the modules' workers out while keeping what builds
the pipeline.

Targets `net8.0`, `net10.0` and `net11.0`. Released with FusionModules, at the same version.

- [Documentation for this version]({docs}/docs/testing.md)
- [Changes]({docs}/CHANGELOG.md)
