# FusionModules.Testing

Integration tests for a [FusionModules](https://www.nuget.org/packages/FusionModules) application:
start the host with the modules you name, call it, and see which routes it serves.

## Why

An application of modules is deployed in several ways: all in one process, or each apart. Each way can
break by itself: a module needs a service that is registered in a neighbour, or two modules map one
route. You find out in the deployment, unless a test starts that very set of modules.

`WebApplicationFactory` does not know about modules. By hand you would set the variable, take the
workers out, invent connection strings that never connect, and list the routes; the usual mistakes
in that code hide the failures it is for. This package is that code.

## When to use it

**Use it** to test each set of modules you deploy, or one module alone.

**Do not use it** for unit tests of a class: they need no host. It works with any test framework and
depends on none.

## Get started

You need a host with modules: here `Shop.Host` with `Orders`, which serves `/orders`, and `Catalog`,
which serves `/catalog`.

```bash
dotnet new xunit -n Shop.Tests
dotnet add Shop.Tests package FusionModules.Testing
dotnet add Shop.Tests reference Shop.Host
```

```csharp
// Shop.Tests/TopologyTests.cs
using System.Net;
using FusionModules.Testing;
using Xunit;

public class TopologyTests
{
    [Fact]
    public async Task Orders_works_alone()
    {
        using var factory = new ModularWebApplicationFactory<Program>("Orders");
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/orders")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/catalog")).StatusCode);
    }

    [Fact]
    public void The_monolith_serves_every_route()
    {
        using var factory = new ModularWebApplicationFactory<Program>("Orders", "Catalog");

        Assert.Equal(
            ["GET / (host)", "GET /catalog (Catalog)", "GET /orders (Orders)"],
            factory.Services.Routes().Select(route => route.ToString()));
    }
}
```

`dotnet test Shop.Tests` runs both. The second test fails when a route appears, disappears or moves to
another module, so a change to the public surface shows in a review.

On .NET 8, end the host's `Program.cs` with `public partial class Program;`, so that the tests see it.

## Common tasks

**Test without a database or background work.** Override `ConfigureWebHost` once and use this class
everywhere:

```csharp
// Shop.Tests/OfflineFactory.cs
using FusionModules.Testing;
using Microsoft.AspNetCore.Hosting;

sealed class OfflineFactory(params string[] modules) : ModularWebApplicationFactory<Program>(modules)
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder
            // Parses, and connects to nothing.
            .UseConnectionStrings(("Shop", "Host=127.0.0.1;Port=1;Database=none;Username=none;Password=none"))
            // The modules' workers do not start; the pipeline is still built.
            .WithoutApplicationHostedServices();
        base.ConfigureWebHost(builder);
    }
}
```

**Replace a service.** `builder.ConfigureTestServices(...)` in the same method, as in any
`WebApplicationFactory`.

**Check that the host starts with nothing.** `new ModularWebApplicationFactory<Program>()`: no names is
a set of modules too.

## If it does not work

- **"ASPNETCORE_HOSTINGSTARTUPASSEMBLIES is set".** The variable in your shell would add its modules to
  every test. Unset it.
- **The host fails to start and names a module.** The name in the test is misspelt, or the host does
  not reference that project.
- **A module runs in every test.** The test project itself has `[assembly: HostingStartup]`. Move that
  module to a project of its own.

## More

[Documentation]({docs}/docs/testing.md), with connection strings for other clients ·
[Changes]({docs}/CHANGELOG.md) · `net8.0`, `net10.0`, `net11.0`; the same version as FusionModules
