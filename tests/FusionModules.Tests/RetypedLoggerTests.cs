using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FusionModules.Tests;

/// <summary>
/// What dotnet modules convert writes for <c>app.Logger</c> when it retypes a method from
/// <c>WebApplication</c> to <c>IHost</c> — mgms's SchemaGate, shared by fifteen services — logs
/// under the category WebApplication's own logger does: the application's name. Run on a real
/// WebApplication, with a provider that records each logger's category as it is created.
/// </summary>
public class RetypedLoggerTests
{
    [Test]
    [Arguments(null)]
    [Arguments("Orders.Api")]
    public async Task TheLoggerReadFromAHost_HasWebApplicationsCategory(string? applicationName)
    {
        var categories = new List<string>();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ApplicationName = applicationName });
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new Recording(categories));
        await using var app = builder.Build();

        _ = app.Logger;
        var own = categories.Last();

        // As convert writes it, on the application read as a host.
        IHost host = app;
        _ = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger(host.Services.GetRequiredService<IHostEnvironment>().ApplicationName ?? "WebApplication");
        var retyped = categories.Last();

        await Assert.That(retyped).IsEqualTo(own);
        await Assert.That(own).IsEqualTo(app.Environment.ApplicationName);
    }

    private sealed class Recording(List<string> categories) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName)
        {
            categories.Add(categoryName);
            return Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
        }

        public void Dispose()
        {
        }
    }
}
