# FusionModules.EntityFrameworkCore

One EF Core `DbContext` for all the [FusionModules](https://www.nuget.org/packages/FusionModules)
modules of an application. Each module keeps its entities and their configuration; the context is
composed of the modules that are loaded.

## Why

With a context for each module you lose joins, transactions and foreign keys between them, and get a
set of migrations for each. With one ordinary context, the project that holds it has to know every
entity, and the modules stop being separate.

Here the context knows no entity: it takes the configurations of the modules the host loaded. Doing
it by hand is ten lines and one trap. EF Core caches the model by the type of the context, so a
second host in the same process, as in any integration test project, silently gets the first one's
tables. This package keeps one model for each set of modules.

## When to use it

**Use it** when modules share a database and you want one transaction, one set of migrations, and
queries across modules.

**Do not use it** when each module has a database of its own (an ordinary `DbContext` in the module is
enough), or without FusionModules: the package reads the set of modules from it.

To test the context with different sets of modules, take
[FusionModules.Testing](https://www.nuget.org/packages/FusionModules.Testing). To merge the contexts
of existing services into one, [FusionModules.Tool](https://www.nuget.org/packages/FusionModules.Tool).

## Get started

You need a host and a module, here `Shop.Host` and `Orders`, both with the FusionModules package and
the first referencing the second.

```bash
dotnet add Shop.Host package FusionModules.EntityFrameworkCore
dotnet add Shop.Host package Microsoft.EntityFrameworkCore.Sqlite
dotnet add Orders package Microsoft.EntityFrameworkCore.Relational
```

The module has the entity, its configuration and the queries. It asks for a `DbContext`, not for a
particular one:

```csharp
// Orders/Module.cs
using FusionModules;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

[assembly: HostingStartup(typeof(Module))]

sealed class Module : ModuleBase
{
    protected override void Configure(IApplicationBuilder app) =>
        app.UseEndpoints(endpoints => endpoints.MapGet("/orders", (DbContext db) => db.Set<Order>().ToListAsync()));
}

sealed class Order
{
    public int Id { get; set; }
    public string Number { get; set; } = "";
}

sealed class OrderConfiguration : IEntityTypeConfiguration<Order>
{
    public void Configure(EntityTypeBuilder<Order> builder)
    {
        builder.ToTable("Orders");
        builder.HasData(new Order { Id = 1, Number = "A-1" });
    }
}
```

The host has the context and names no entity:

```csharp
// Shop.Host/Program.cs
using FusionModules.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args).ValidateModules();
builder.Services.AddDbContext<ShopContext>(options => options
    .UseSqlite("Data Source=shop.db")
    .UseModules(builder.Configuration)      // the modules HOSTINGSTARTUPASSEMBLIES names
    .CheckModuleTableOwners());             // two modules on one table fail the first use of the model
builder.Services.AddTransient<DbContext>(services => services.GetRequiredService<ShopContext>());

var app = builder.Build();
using (var scope = app.Services.CreateScope())
{
    // For a first look. A real application has migrations: see below.
    scope.ServiceProvider.GetRequiredService<ShopContext>().Database.EnsureCreated();
}

app.UseRouting();
app.Run();

sealed class ShopContext(DbContextOptions<ShopContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.ApplyModuleConfigurations(this);
}
```

```bash
HOSTINGSTARTUPASSEMBLIES=Orders dotnet run --project Shop.Host -- --urls http://localhost:5080
curl http://localhost:5080/orders      # [{"id":1,"number":"A-1"}]
```

## Common tasks

**Create migrations.** Add `Microsoft.EntityFrameworkCore.Design` to the host. `dotnet ef` runs without
your deployment's settings, so name all the modules; `KnownModules` is generated from the host's
references:

```csharp
// Shop.Host/ShopContextFactory.cs
using FusionModules;
using FusionModules.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

sealed class ShopContextFactory : IDesignTimeDbContextFactory<ShopContext>
{
    public ShopContext CreateDbContext(string[] args) => new(new DbContextOptionsBuilder<ShopContext>()
        .UseSqlite("Data Source=shop.db")
        .UseModules(KnownModules.Names)
        .Options);
}
```

**Use another module's entity.** Give the entity and its configuration a module of their own, for
example `Orders.Entities`. The modules that need it reference that one, and every deployment that runs
them names it too. See the [data sample]({docs}/samples/03-modular-data).

**Split an existing context.** `dotnet format analyzers --diagnostics MOD0016 --severity info` moves
each entity's configuration into a class of its own, which can then move to a module.

## If it does not work

- **"Cannot create a DbSet for 'Order'".** The module that configures it is not loaded. The log line
  that starts with `Model of ShopContext:` says which modules gave configurations.
- **A migration drops tables.** It was made with some of the modules. Use the factory above.
- **`ApplyModuleConfigurations` throws.** The context's options never called `UseModules`.

## More

[Documentation]({docs}/docs/ef-core.md) · [Data sample]({docs}/samples/03-modular-data) ·
[Changes]({docs}/CHANGELOG.md) · `net8.0` (EF Core 8.0.10 and later), `net10.0`, `net11.0`; the same
version as FusionModules
