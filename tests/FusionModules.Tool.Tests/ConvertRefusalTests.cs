using FusionModules.Tool.Probe;

namespace FusionModules.Tool.Tests;

/// <summary>What 0.24's check on open solutions found convert say badly, or refuse for nothing.</summary>
public class ConvertRefusalTests
{
    private static ProbeService Self(string lifetime) => new() { ServiceType = "Shop.OrderConsumer", ImplementationType = "Shop.OrderConsumer", Assembly = "Shop", Lifetime = lifetime };

    private static InventoryDocument WithError(string message) => new()
    {
        Hosts = [new HostInfo { Service = "trips", Project = "Trips/Trips.csproj", Runtime = new ProbeOutput { Status = "built", Errors = [new ProbeError { Stage = "startup", Type = "System.InvalidOperationException", Message = message }] } }],
    };

    /// <summary>SaaStack: one call registers everything and builds the application. Its module is empty, and what the call registers is the program's.</summary>
    [Test]
    public async Task WhatAServiceRegisters_IsItsPrograms_WhereNothingMovedOrTheStatementStays()
    {
        var moved = new ServiceConversion { Project = "A/A.csproj", Service = "a", Outcome = "converted", Moved = 2 };
        moved.KeptRegistrations[3] = ("Program.cs", 4);

        await Assert.That(Converter.IsPrograms(moved, 3)).IsTrue();
        await Assert.That(Converter.IsPrograms(moved, 1)).IsFalse();
        await Assert.That(Converter.IsPrograms(new ServiceConversion { Project = "B/B.csproj", Service = "b", Outcome = "converted" }, 1)).IsTrue();
        await Assert.That(Converter.IsPrograms(null, 1)).IsFalse();
    }

    [Test]
    public async Task AClassRegisteredAsItselfTwice_AndOnceNow_IsNoDifference()
    {
        // SampleBank: MassTransit's AddConsumer adds the consumer only where the module's AddScoped has not yet.
        var name = Names.Implementation(Self("Scoped"));
        List<string> differences = [$"- registration Scoped Shop.OrderConsumer -> {name}", "- endpoint GET /x"];

        await Assert.That(Converter.RegisteredOnceNow(differences, new ProbeOutput { Services = [Self("Scoped")] })).IsEquivalentTo(["- endpoint GET /x"]);
        // Gone altogether, or of another lifetime now: a difference.
        await Assert.That(Converter.RegisteredOnceNow(differences, new ProbeOutput { Services = [] })).Count().IsEqualTo(2);
        await Assert.That(Converter.RegisteredOnceNow(differences, new ProbeOutput { Services = [Self("Singleton")] })).Count().IsEqualTo(2);
    }

    [Test]
    public async Task AServiceThatUsesTheTypesOfOtherServices_IsNamed_WithThem()
    {
        var after = WithError("Module 'Trips' requires 'Hotels', 'Tickets', which were not activated.\r\nHOSTINGSTARTUPASSEMBLIES = ''");

        var failure = Converter.NeedsModules(WithError("Connection refused"), after).Single();
        await Assert.That(failure).Contains("trips uses types of Hotels, Tickets, services too");
        // Its endpoints collected all the same: the check's words after the probe's own.
        await Assert.That(Converter.NeedsModules(WithError("Connection refused"), WithError("Warning: the startup filter Trips.Module threw. Module 'Trips' requires 'Hotels', which was not activated."))).Count().IsEqualTo(1);
        // It was so before convert: not convert's doing.
        await Assert.That(Converter.NeedsModules(after, after)).IsEmpty();
    }

    [Test]
    public async Task WhereNoServiceCanBeAModule_TheHeadlineSaysSo()
    {
        var report = new ConvertReport { Solution = "Shop.sln" };
        report.Services.Add(new ServiceConversion { Service = "orders", Outcome = "not taken", Reason = "targets net6.0: FusionModules needs net8.0 or later" });
        using var writer = new StringWriter();

        await Converter.WriteBriefAsync(report, writer);

        await Assert.That(writer.ToString()).StartsWith("Nothing to convert in Shop.sln: its one service cannot be a module (nothing written).");
        await Assert.That(writer.ToString()).Contains("needs net8.0 or later");
    }
}
