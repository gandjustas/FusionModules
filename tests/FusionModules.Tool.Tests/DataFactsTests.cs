using FusionModules.Tool.Probe;
using static FusionModules.Tool.Tests.Code;

namespace FusionModules.Tool.Tests;

/// <summary>What data the code holds, and what it registers by scanning an assembly: the facts the module proposal moves types by.</summary>
public class DataFactsTests
{
    private const string Shop = """
        using Microsoft.EntityFrameworkCore;
        namespace Shop;
        public class Order { public int Id { get; set; } }
        public class Customer { public int Id { get; set; } }
        public class Product { public int Id { get; set; } }
        public class ShopContext : DbContext
        {
            public DbSet<Order> Orders { get; set; } = null!;
        }
        public class CustomerConfiguration : IEntityTypeConfiguration<Customer>
        {
            public void Configure(EntityTypeBuilder<Customer> builder) => builder.ToTable("customers");
        }
        """;

    [Test]
    public async Task WithoutAModel_TheSourceSaysTheSetsAndTheConfiguredEntities()
    {
        var graph = Of(("Shop.cs", Shop)).Graph;

        var facts = DataFacts.Entities(graph, null);

        var order = facts.Single(fact => graph[fact.Entity].Name == "Shop.Order");
        await Assert.That(order.Contexts.Select(context => graph[context].Name)).IsEquivalentTo(["Shop.ShopContext"]);
        // Only a configuration names the customer: an entity, its context the model's to say.
        var customer = facts.Single(fact => graph[fact.Entity].Name == "Shop.Customer");
        await Assert.That(customer.Contexts).IsEmpty();
        // Configured nowhere the source shows: OnModelCreating's Entity<T>() is the model's to say.
        await Assert.That(facts.Any(fact => graph[fact.Entity].Name == "Shop.Product")).IsFalse();
    }

    [Test]
    public async Task AModel_AddsWhatOnlyItKnows()
    {
        var context = new ProbeDbContext
        {
            Type = "Shop.ShopContext",
            Model = new ProbeDbModel
            {
                Entities =
                [
                    new ProbeDbEntity { Name = "Shop.Product", Lines = ["EntityType: Product", "  Annotations:", "    Relational:Schema: shop", "    Relational:TableName: products"] },
                    new ProbeDbEntity { Name = "Shop.Order", Lines = ["EntityType: Order", "  Annotations:", "    Relational:TableName: Orders"] },
                ],
            },
        };
        var analysis = Analyze([Program("App", [], ("Program.cs", "return;"), ("Shop.cs", Shop))], runtimes: ("App", new ProbeOutput { Status = "started", DbContexts = [context] }));

        var facts = DataFacts.Entities(analysis.Graph, analysis.Inventory);

        var product = facts.Single(fact => analysis.Graph[fact.Entity].Name == "Shop.Product");
        await Assert.That(product.Contexts.Select(c => analysis.Graph[c].Name)).IsEquivalentTo(["Shop.ShopContext"]);
        var order = facts.Single(fact => analysis.Graph[fact.Entity].Name == "Shop.Order");
        await Assert.That(order.Contexts.Count).IsEqualTo(1);
        await Assert.That(facts.Any(fact => analysis.Graph[fact.Entity].Name == "Shop.Customer")).IsTrue();
    }

    [Test]
    public async Task AScan_IsBoundToTheProjectItsArgumentNames()
    {
        var core = Library("Core", [], ("Handlers.cs", """
            using System.Reflection;
            using Microsoft.Extensions.DependencyInjection;
            namespace Core;
            public class Marker { }
            public static class CoreStartup
            {
                public static IServiceCollection AddCore(this IServiceCollection services) =>
                    services.AddMediatR(c => c.RegisterServicesFromAssembly(Assembly.GetExecutingAssembly()))
                        .AddValidatorsFromAssembly(typeof(Marker).Assembly, includeInternalTypes: true)
                        .AddAutoMapper(typeof(Marker));

                public static IServiceCollection AddBus(this IServiceCollection services, Assembly assembly) =>
                    services.AddMediatR(c => c.RegisterServicesFromAssembly(assembly));
            }
            """));
        var app = Program("App", ["Core"], ("Program.cs", """
            using System.Reflection;
            using Microsoft.Extensions.DependencyInjection;
            using Core;
            IServiceCollection services = null!;
            services.AddBus(Assembly.GetExecutingAssembly());
            services.AddValidatorsFromAssemblyContaining<Marker>();
            """));

        var scans = Analyze([core, app]).Graph.Scans.Select(scan => (scan.Call, scan.Kind, scan.Project, scan.Argument)).ToList();

        await Assert.That(scans).IsEquivalentTo(new (string, string, string?, string)[]
        {
            ("RegisterServicesFromAssembly", "handlers", "Core", "Assembly.GetExecutingAssembly()"),
            ("AddValidatorsFromAssembly", "validators", "Core", "typeof(Marker).Assembly"),
            ("AddAutoMapper", "mappings", "Core", "typeof(Marker)"),
            // Handed a parameter: which assembly is the caller's to say, and the caller's call is a scan of its own.
            ("RegisterServicesFromAssembly", "handlers", null, "assembly"),
            ("AddBus", "unknown", "App", "Assembly.GetExecutingAssembly()"),
            ("AddValidatorsFromAssemblyContaining", "validators", "Core", "<Marker>"),
        });
    }
}
