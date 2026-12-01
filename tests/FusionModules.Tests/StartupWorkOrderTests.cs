using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace FusionModules.Tests;

/// <summary>
/// The order MOD0015's <c>StartupWork</c> relies on: a module's startup work, registered first in
/// its <c>ConfigureServices</c>, runs in <c>StartingAsync</c> — before any hosted service starts,
/// the module's own and the host's, as the program's statements ran before <c>Run()</c> — and the
/// modules' startup work runs in the modules' order.
/// </summary>
public class StartupWorkOrderTests
{
    [Test]
    public async Task StartupWork_RunsInTheModulesOrder_BeforeEveryHostedServiceStarts()
    {
        var events = new List<string>();
        var result = await ModuleHost.StartAsync(
            [new Migrating("orders", events), new Migrating("catalog", events)],
            configureHost: services => services.AddSingleton<IHostedService>(new Recording("host", events)));

        await Assert.That(result.Failure).IsNull();
        await Assert.That(events.Take(2)).IsEquivalentTo(["orders: startup work", "catalog: startup work"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(events.Skip(2).All(e => e.EndsWith(": started", StringComparison.Ordinal))).IsTrue();
        await Assert.That(events).Contains("host: started");
        await Assert.That(events).Contains("orders: started");
    }

    /// <summary>A module as MOD0015 writes one with startup work: StartupWork first, then the service's own hosted service.</summary>
    private sealed class Migrating(string name, List<string> events) : ModuleBase
    {
        protected override void ConfigureServices(IHostApplicationBuilder builder)
        {
            builder.Services.AddSingleton<IHostedService>(new StartupWork(name, events));
            builder.Services.AddSingleton<IHostedService>(new Recording(name, events));
        }

        private sealed class StartupWork(string name, List<string> events) : IHostedLifecycleService
        {
            public Task StartingAsync(CancellationToken cancellationToken)
            {
                lock (events)
                {
                    events.Add(name + ": startup work");
                }

                return Task.CompletedTask;
            }

            public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

            public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

            public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

            public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

            public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        }
    }

    private sealed class Recording(string name, List<string> events) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            lock (events)
            {
                events.Add(name + ": started");
            }

            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
