using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.Hosting;

namespace ModularData.Tests;

/// <summary>
/// What each topology's model looks like, checked through the running application.
/// </summary>
/// <remarks>
/// Modules appear here only as the names handed to the factory, exactly as they appear in a
/// deployment — so these tests assert on tables and schemas rather than on entity types. A test
/// that wants a module's types is testing that module's business logic, and belongs beside it
/// without a host: see the Billing.UnitTests project.
/// </remarks>
public class ModelCompositionTests
{
    private static IModel ModelFor(params string[] modules)
    {
        using var factory = new TopologyFactory(modules);
        using var scope = factory.Services.CreateScope();

        // Modules depend on DbContext, so a test can too, and never needs the host's context type.
        return scope.ServiceProvider.GetRequiredService<DbContext>().Model;
    }

    private static string[] TablesIn(IModel model) =>
        [.. model.GetEntityTypes()
            .Select(entity => $"{entity.GetSchema()}.{entity.GetTableName()}")
            .Order(StringComparer.Ordinal)];

    [Test]
    public async Task OrdersAlone_BringsOnlyItsOwnTable() =>
        await Assert.That(TablesIn(ModelFor(Modules.OrdersEntities))).IsEquivalentTo(["Sales.Orders"]);

    [Test]
    public async Task EachModuleOwnsItsSchema() =>
        await Assert.That(TablesIn(ModelFor(Modules.OrdersEntities, Modules.CustomersEntities)))
            .IsEquivalentTo(["Marketing.Customers", "Sales.Orders"]);

    [Test]
    public async Task WithoutTheComposingModule_ThereIsNoRelationship()
    {
        // Orders and Customers in one database with no foreign key between them: the two modules
        // do not know about each other, and in this topology nothing else does either.
        var model = ModelFor(Modules.OrdersEntities, Modules.CustomersEntities);

        await Assert.That(model.GetEntityTypes().SelectMany(entity => entity.GetForeignKeys())).IsEmpty();
    }

    [Test]
    public async Task TheComposingModuleAddsTheRelationship()
    {
        var model = ModelFor(Modules.All);

        var foreignKeys = model.GetEntityTypes().SelectMany(entity => entity.GetForeignKeys()).ToArray();

        await Assert.That(foreignKeys).HasSingleItem();
        await Assert.That(foreignKeys[0].DeclaringEntityType.GetSchema()).IsEqualTo("Sales");
        await Assert.That(foreignKeys[0].PrincipalEntityType.GetSchema()).IsEqualTo("Marketing");
        await Assert.That(foreignKeys[0].Properties.Single().Name).IsEqualTo("CustomerId");
    }

    [Test]
    public async Task TopologiesInOneProcessDoNotShareAModel()
    {
        // The reason UseModules replaces the model cache key. EF Core caches a built model in an
        // internal service provider shared by every context with the same options, keyed by
        // context type — so without it the second topology here silently gets the first one's
        // model, complete with tables it was never meant to have.
        var monolith = TablesIn(ModelFor(Modules.All));
        var ordersOnly = TablesIn(ModelFor(Modules.OrdersEntities));

        await Assert.That(monolith).Contains("Marketing.Customers");
        await Assert.That(ordersOnly).DoesNotContain("Marketing.Customers");
    }

    [Test]
    public async Task AModuleWhoseDependenciesAreMissingFailsStartup()
    {
        // BillingModule uses types from both entity modules, so the compiler records references
        // to them, so ModuleBase requires them to be activated. Nothing had to be declared.
        var log = new StartupErrors();
        using var topology = new TopologyFactory(Modules.OrdersEntities, Modules.Billing);
        using var factory = topology.WithWebHostBuilder(builder => builder.ConfigureLogging(logging => logging.AddProvider(log)));

        Exception? thrown = null;
        try
        {
            factory.CreateClient();
        }
        catch (Exception exception)
        {
            thrown = exception;
        }

        // The host does not start. What CreateClient throws is the startup's exception, or — when the
        // application's own Run() has failed and disposed the host first — that the host is disposed:
        // a race in WebApplicationFactory's host for a top-level Program. The startup's exception is
        // logged either way, and that is the one that says what is missing.
        await Assert.That(thrown).IsNotNull();
        await Assert.That(log.Messages.Any(message => message.Contains("requires 'Customers.Entities'", StringComparison.Ordinal))).IsTrue();
    }

    /// <summary>The exceptions the host logs, as their messages.</summary>
    private sealed class StartupErrors : ILoggerProvider, ILogger
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> messages = new();

        public IEnumerable<string> Messages => messages;

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (exception is not null)
            {
                messages.Enqueue(exception.Message);
            }
        }

        public void Dispose()
        {
        }
    }
}
