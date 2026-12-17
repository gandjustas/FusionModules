namespace FusionModules.Tool.Tests;

/// <summary>
/// A monolith in one project, the way one grows: features as folders (Catalog, Orders, Billing),
/// one DbContext with every feature's entities, a clock and an event bus they all share, a helper
/// class everything puts its odd methods in, and a feature that calls into another's service.
/// </summary>
internal static class Shop
{
    public static Code.Project[] Projects() =>
    [
        Code.Program("Shop", [],
            ("Program.cs", """
                using Microsoft.AspNetCore.Builder;
                using Shop.Catalog;
                using Shop.Orders;

                var app = WebApplication.Create();
                app.MapGet("/health", () => "ok");
                CatalogEndpoints.Map(app);
                OrderEndpoints.Map(app);
                app.Run();
                """),
            ("Common/Clock.cs", """
                namespace Shop.Common;

                public interface IClock { DateTime Now { get; } }

                public sealed class SystemClock : IClock { public DateTime Now => DateTime.UtcNow; }
                """),
            ("Common/EventBus.cs", """
                namespace Shop.Common;

                public interface IEventBus { Task Publish(object message); }

                public sealed class InMemoryEventBus : IEventBus
                {
                    private readonly List<object> published = new();

                    public Task Publish(object message)
                    {
                        published.Add(message);
                        return Task.CompletedTask;
                    }
                }
                """),
            ("Common/Helpers.cs", """
                namespace Shop.Common;

                public static class Helpers
                {
                    public static string FormatPrice(decimal price) => Round(price).ToString("0.00");

                    private static decimal Round(decimal price) => Math.Round(price, 2);

                    public static string OrderNumber(int id) => Pad(id);

                    private static string Pad(int id) => id.ToString("D8");

                    public static string Unused(string text) => text.Trim();
                }
                """),
            ("Data/ShopContext.cs", """
                using Microsoft.EntityFrameworkCore;
                using Shop.Billing;
                using Shop.Catalog;
                using Shop.Orders;

                namespace Shop.Data;

                public class ShopContext : DbContext
                {
                    public DbSet<Product> Products => Set<Product>();

                    public DbSet<Order> Orders => Set<Order>();

                    public DbSet<Invoice> Invoices => Set<Invoice>();

                    protected override void OnModelCreating(ModelBuilder modelBuilder)
                    {
                        modelBuilder.Entity<Product>().ToTable("products");
                        modelBuilder.Entity<Order>().ToTable("orders");
                        modelBuilder.Entity<Invoice>()
                            .ToTable("invoices")
                            .HasKey("Id");
                    }
                }
                """),
            ("Catalog/Product.cs", """
                namespace Shop.Catalog;

                public class Product
                {
                    public int Id { get; set; }

                    public string Name { get; set; } = "";

                    public decimal Price { get; set; }
                }

                public record ProductView(int Id, string Name, string Price);
                """),
            ("Catalog/CatalogService.cs", """
                using Shop.Common;
                using Shop.Data;

                namespace Shop.Catalog;

                public class CatalogService(ShopContext context, IClock clock)
                {
                    public List<ProductView> List() =>
                        context.Products.ToList().Select(p => new ProductView(p.Id, p.Name, Helpers.FormatPrice(p.Price))).ToList();

                    public Product? Find(int id) => context.Products.Find(id);

                    public DateTime Refreshed() => clock.Now;
                }
                """),
            ("Catalog/CatalogEndpoints.cs", """
                using Microsoft.AspNetCore.Builder;

                namespace Shop.Catalog;

                public static class CatalogEndpoints
                {
                    public static void Map(WebApplication app)
                    {
                        app.MapGet("/catalog/items", (CatalogService catalog) => catalog.List());
                        app.MapGet("/catalog/refreshed", (CatalogService catalog) => catalog.Refreshed());
                    }
                }
                """),
            ("Orders/Order.cs", """
                namespace Shop.Orders;

                public class Order
                {
                    public int Id { get; set; }

                    public int ProductId { get; set; }

                    public decimal Total { get; set; }

                    public DateTime PlacedAt { get; set; }
                }

                public record OrderPlaced(int OrderId, decimal Total);
                """),
            ("Orders/OrderService.cs", """
                using Shop.Catalog;
                using Shop.Common;
                using Shop.Data;

                namespace Shop.Orders;

                public class OrderService(ShopContext context, CatalogService catalog, IClock clock, IEventBus bus)
                {
                    public async Task<string> Place(int productId)
                    {
                        var product = catalog.Find(productId) ?? throw new InvalidOperationException("No such product.");
                        var order = new Order { ProductId = product.Id, Total = product.Price, PlacedAt = clock.Now };
                        context.Orders.Add(order);
                        context.SaveChanges();
                        await bus.Publish(new OrderPlaced(order.Id, order.Total));
                        return Helpers.OrderNumber(order.Id);
                    }

                    public Order? Get(int id) => context.Orders.Find(id);
                }
                """),
            ("Orders/OrderEndpoints.cs", """
                using Microsoft.AspNetCore.Builder;

                namespace Shop.Orders;

                public static class OrderEndpoints
                {
                    public static void Map(WebApplication app)
                    {
                        app.MapPost("/orders", (OrderService orders, int productId) => orders.Place(productId));
                        app.MapGet("/orders/{id}", (OrderService orders, int id) => orders.Get(id));
                    }
                }
                """),
            ("Billing/Invoice.cs", """
                namespace Shop.Billing;

                public class Invoice
                {
                    public int Id { get; set; }

                    public int OrderId { get; set; }

                    public decimal Amount { get; set; }

                    public bool Reminded { get; set; }
                }
                """),
            ("Billing/InvoiceService.cs", """
                using Shop.Data;

                namespace Shop.Billing;

                public class InvoiceService(ShopContext context)
                {
                    public void Issue(int orderId, decimal amount)
                    {
                        context.Invoices.Add(new Invoice { OrderId = orderId, Amount = amount });
                        context.SaveChanges();
                    }

                    public List<Invoice> Unreminded() => context.Invoices.ToList().Where(i => !i.Reminded).ToList();
                }
                """),
            ("Billing/OrderPlacedHandler.cs", """
                using MediatR;
                using Shop.Orders;

                namespace Shop.Billing;

                public class OrderPlacedHandler(InvoiceService invoices) : INotificationHandler<OrderPlaced>
                {
                    public Task Handle(OrderPlaced notification, CancellationToken cancellationToken)
                    {
                        invoices.Issue(notification.OrderId, notification.Total);
                        return Task.CompletedTask;
                    }
                }
                """),
            ("Billing/InvoiceReminder.cs", """
                using Microsoft.Extensions.Hosting;

                namespace Shop.Billing;

                public class InvoiceReminder(InvoiceService invoices) : BackgroundService
                {
                    protected override Task ExecuteAsync(CancellationToken stoppingToken)
                    {
                        foreach (var invoice in invoices.Unreminded())
                        {
                            invoice.Reminded = true;
                        }

                        return Task.CompletedTask;
                    }
                }
                """),
            ("Legacy/ReportPrinter.cs", """
                namespace Shop.Legacy;

                public class ReportPrinter
                {
                    public string Print() => "report";
                }
                """)),
    ];
}
