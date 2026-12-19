# FusionModules.EntityFrameworkCore

One EF Core context whose model is composed from the
[FusionModules](https://www.nuget.org/packages/FusionModules) modules a host loads: each module
brings its entity configurations, the host's context applies those of the modules it runs, and EF
Core caches one model per set of modules.

```csharp
services.AddDbContext<ShopContext>(options => options
    .UseNpgsql(connectionString)
    .UseModules(builder.Configuration));   // the modules HOSTINGSTARTUPASSEMBLIES names

class ShopContext(DbContextOptions<ShopContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.ApplyModuleConfigurations(this);
}
```

The cache key is the part people miss by hand: without it every topology after the first gets the
first one's model, silently. `CheckModuleTableOwners` fails at startup when two modules map one
table.

Targets `net8.0` (EF Core 8.0.10 and later), `net10.0` and `net11.0`. Released with FusionModules,
at the same version.

- [Documentation for this version]({docs}/docs/ef-core.md)
- [The data sample]({docs}/samples/03-modular-data)
- [Changes]({docs}/CHANGELOG.md)
