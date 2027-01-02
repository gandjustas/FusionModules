using System.Text.Json;
using FusionModules.Tool.Probe;

namespace FusionModules.Tool.Tests;

/// <summary>.fusionmodules/join-decisions.json: a marker the owner has decided is none, until what it is about changes.</summary>
public class JoinDecisionsTests
{
    private const string Contract = "+ registration Singleton Contracts.IBasketService -> Basket.LocalBasketService (Basket)";

    private static Card Difference(string difference) => new()
    {
        Kind = "join-registration", Key = $"join-registration|{difference}", Title = $"The joined host composes {difference}",
        Places = [new CardPlace { File = "Basket/Module.cs", Line = 14, Quote = "builder.Services.AddSingleton<IBasketService, LocalBasketService>();" }],
    };

    private static Card Registry(string line, int at = 11) => new()
    {
        Kind = "join-name-registry", Key = "join-name-registry|OrderPaid", Title = $"OrderPaid is a type of two (EventBus/Bus.cs:{at}) at ⟪Basket/Program.cs:7⟫",
        Places = [new CardPlace { File = "Catalog/Extensions.cs", Line = at, Quote = "bus.AddSubscription<OrderPaid, Handler>();" }], Evidence = [$"EventBus/Bus.cs: {line}"],
    };

    private static Joiner Over(Fixture fixture, JoinOptions options, params string[] differences)
    {
        var joiner = Joiner.Over(fixture.Root, options);
        joiner.Report.Differences.AddRange(differences);
        joiner.ReadDecisions();
        return joiner;
    }

    [Test]
    public async Task Accept_WritesTheDecisions_AndTheNextRunHasNoMarker()
    {
        using var fixture = new Fixture(("App.slnx", "<Solution />\n"), (".fusionmodules/check.json", "{}\n"));
        var accepting = Over(fixture, new JoinOptions { Accept = true, Why = "in-process calls" }, Contract);

        var left = accepting.Undecided([Difference(Contract), Registry("EventTypes[typeof(T).Name] = types = [];")], joinsNow: false);

        await Assert.That(left).IsEmpty();
        await Assert.That(accepting.Report.Differences).IsEmpty();
        var file = await File.ReadAllTextAsync(fixture[Joiner.DecisionsFile]);
        var written = JsonSerializer.Deserialize<JoinDecisionsFile>(file, JsonFormat.Options)!.Decisions;
        await Assert.That(written.Select(decision => decision.Subject)).IsEquivalentTo(["OrderPaid", Contract]);
        await Assert.That(written.All(decision => decision.Why == "in-process calls")).IsTrue();
        await Assert.That(written.Single(decision => decision.Subject == Contract).Code).IsNull();
        await Assert.That(written.Single(decision => decision.Subject == "OrderPaid").Title).IsEqualTo("OrderPaid is a type of two (EventBus/Bus.cs) at Basket/Program.cs");

        // The next run, without --accept, its lines elsewhere in their files: nothing is marked, nothing written.
        var next = Over(fixture, new JoinOptions(), Contract);
        await Assert.That(next.Undecided([Difference(Contract), Registry("EventTypes[typeof(T).Name] = types = [];", at: 40)], joinsNow: false)).IsEmpty();
        await Assert.That(next.Report.Decided).Count().IsEqualTo(2);
        await Assert.That(next.Report.Notes).IsEmpty();
        await Assert.That(await File.ReadAllTextAsync(fixture[Joiner.DecisionsFile])).IsEqualTo(file);
    }

    [Test]
    public async Task KeepContexts_GivenOnce_IsEveryLaterRuns_WhereThereIsAContext()
    {
        using var fixture = new Fixture(("App.slnx", "<Solution />\n"), (".fusionmodules/check.json", "{}\n"));
        static HostInfo Service(params ProbeDbContext[] contexts) => new() { Service = "Basket", Runtime = new ProbeOutput { DbContexts = [.. contexts] } };

        // No context, nothing to remember: no file for it.
        Over(fixture, new JoinOptions { KeepContexts = true }).KeepContextsFrom([Service()]);
        await Assert.That(File.Exists(fixture[Joiner.DecisionsFile])).IsFalse();

        Over(fixture, new JoinOptions { KeepContexts = true }).KeepContextsFrom([Service(new ProbeDbContext { Type = "Basket.BasketContext" })]);
        await Assert.That(Joiner.KeepsContexts(fixture.Root)).IsTrue();

        var forgot = new JoinOptions();
        var next = Over(fixture, forgot);
        next.RememberContexts();
        await Assert.That(forgot.KeepContexts).IsTrue();
        await Assert.That(next.Report.Notes.Single()).StartsWith("--keep-contexts, as an earlier run was given it (.fusionmodules/join-decisions.json)");

        // A decision taken later keeps it, and without it the file does not mention it.
        Over(fixture, new JoinOptions { Accept = true, Why = "on purpose" }, Contract).Undecided([Difference(Contract)], joinsNow: false);
        await Assert.That(Joiner.KeepsContexts(fixture.Root)).IsTrue();
        File.Delete(fixture[Joiner.DecisionsFile]);
        Over(fixture, new JoinOptions { Accept = true, Why = "on purpose" }, Contract).Undecided([Difference(Contract)], joinsNow: false);
        await Assert.That(await File.ReadAllTextAsync(fixture[Joiner.DecisionsFile])).DoesNotContain("keepContexts");
    }

    [Test]
    public async Task WhatADecisionIsAbout_Changed_BringsTheMarkerBack()
    {
        using var fixture = new Fixture(("App.slnx", "<Solution />\n"), (".fusionmodules/check.json", "{}\n"));
        Over(fixture, new JoinOptions { Accept = true, Why = "so on purpose" }, Contract).Undecided([Difference(Contract), Registry("EventTypes[typeof(T).Name] = types = [];")], joinsNow: false);

        // Another lifetime is another difference; the registry holds one type of a name again.
        var scoped = Contract.Replace("Singleton", "Scoped", StringComparison.Ordinal);
        var next = Over(fixture, new JoinOptions(), scoped);
        var left = next.Undecided([Difference(scoped), Registry("EventTypes[typeof(T).Name] = typeof(T);")], joinsNow: false);

        await Assert.That(left.Select(card => card.Kind)).IsEquivalentTo(["join-registration", "join-name-registry"]);
        await Assert.That(next.Report.Differences).IsEquivalentTo([scoped]);
        await Assert.That(next.Report.Notes).Contains(note => note.Contains("join-name-registry OrderPaid: decided for other code", StringComparison.Ordinal));
        await Assert.That(next.Report.Notes).Contains(note => note.Contains(Contract + ": decided, and no longer found", StringComparison.Ordinal));

        // Decided again: the old decision is replaced, not doubled.
        Over(fixture, new JoinOptions { Accept = true, Why = "again" }).Undecided([Registry("EventTypes[typeof(T).Name] = typeof(T);")], joinsNow: false);
        var registry = JsonSerializer.Deserialize<JoinDecisionsFile>(await File.ReadAllTextAsync(fixture[Joiner.DecisionsFile]), JsonFormat.Options)!.Decisions.Single(decision => decision.Kind == "join-name-registry");
        await Assert.That(registry.Why).IsEqualTo("again");
    }

    [Test]
    public async Task Accept_TakesOneKind_NothingUnread_AndNothingJoinCouldNotCheck()
    {
        using var fixture = new Fixture(("App.slnx", "<Solution />\n"), (".fusionmodules/check.json", "{}\n"));
        var notCompared = new Card { Kind = "join-not-compared", Key = "join-not-compared|basket", Title = "basket did not start" };

        var one = Over(fixture, new JoinOptions { Accept = true, AcceptKind = "join-registration", Why = "so on purpose" }, Contract);
        await Assert.That(one.Undecided([Difference(Contract), Registry("x"), notCompared], joinsNow: false).Select(card => card.Kind)).IsEquivalentTo(["join-name-registry", "join-not-compared"]);

        File.Delete(fixture[Joiner.DecisionsFile]);
        var all = Over(fixture, new JoinOptions { Accept = true, Why = "so on purpose" }, Contract);
        await Assert.That(all.Undecided([Difference(Contract), notCompared], joinsNow: false)).IsEquivalentTo([notCompared]);

        File.Delete(fixture[Joiner.DecisionsFile]);
        var first = Over(fixture, new JoinOptions { Accept = true, Why = "so on purpose" }, Contract);
        await Assert.That(first.Undecided([Difference(Contract)], joinsNow: true)).Count().IsEqualTo(1);
        await Assert.That(first.Report.Notes.Single()).StartsWith("--accept decided nothing: this run joins services");
        await Assert.That(File.Exists(fixture[Joiner.DecisionsFile])).IsFalse();
    }

    [Test]
    public async Task Accept_TakesTheSubjectsNamed_AndSaysWhich()
    {
        using var fixture = new Fixture(("App.slnx", "<Solution />\n"), (".fusionmodules/check.json", "{}\n"));
        const string Other = "- registration Scoped Basket.BasketClient (Basket)";

        var one = Over(fixture, new JoinOptions { Accept = true, AcceptSubject = "*ibasketservice*", Why = "in-process calls" }, Contract, Other);
        var left = one.Undecided([Difference(Contract), Difference(Other), Registry("x")], joinsNow: false);

        await Assert.That(left.Select(card => card.Key)).IsEquivalentTo([$"join-registration|{Other}", "join-name-registry|OrderPaid"]);
        await Assert.That(one.Report.Notes).IsEquivalentTo(["--accept decided 1 on this run, because \"in-process calls\":", $"  join-registration {Contract}"]);

        var none = Over(fixture, new JoinOptions { Accept = true, AcceptKind = "join-registration", AcceptSubject = "*IOrders*", Why = "x" }, Contract, Other);
        await Assert.That(none.Undecided([Difference(Contract), Difference(Other)], joinsNow: false)).Count().IsEqualTo(1);
        await Assert.That(none.Report.Notes).IsEquivalentTo(["--accept decided nothing: no marker join-registration about \"*IOrders*\" is left to decide"]);
    }

    [Test]
    [Arguments("{ \"decisions\": [ { \"kind\": \"join-registration\", \"subject\": \"x\" } ] }", "needs a why")]
    [Arguments("{ \"decisions\": [ { \"kind\": \"auth-scheme\", \"subject\": \"x\", \"why\": \"y\" } ] }", "the kind of a marker of join's")]
    [Arguments("{ \"decisions\": [ { \"kind\": \"join-not-compared\", \"subject\": \"x\", \"why\": \"y\" } ] }", "nothing to decide")]
    [Arguments("{ \"decisions\": [ { \"kind\": \"join-twice\", \"subject\": \"x\", \"why\": \"y\" }, { \"kind\": \"join-twice\", \"subject\": \"x\", \"why\": \"z\" } ] }", "decided twice")]
    [Arguments("{ \"decision\": [] }", "is not a decisions file")]
    [Arguments("{ \"decisions\": null }", "\"decisions\" is null")]
    [Arguments("{ \"decisions\": [ null ] }", "(empty): a decision needs the kind")]
    [Arguments("{ \"decisions\": [ { \"kind\": null, \"subject\": \"x\", \"why\": \"y\" } ] }", "a decision needs the kind")]
    [Arguments("{ \"decisions\": [ { \"kind\": \"join-twice\", \"subject\": null, \"why\": \"y\" } ] }", "and its subject")]
    [Arguments("{ \"decisions\": [ { \"kind\": \"join-twice\", \"subject\": \"x\", \"why\": null } ] }", "needs a why")]
    [Arguments("{ \"decisions\": [ { \"kind\": \"join-twice\", \"subject\": \"x\", \"why\": \"y\", \"code\": [ null ] } ] }", "its code is null")]
    public async Task AFileThatMeansNothing_IsAnError(string json, string says)
    {
        using var fixture = new Fixture((Joiner.DecisionsFile, json));

        var thrown = await Assert.That(() => Joiner.Over(fixture.Root).ReadDecisions()).Throws<InventoryInputException>();
        await Assert.That(thrown!.Message).Contains(says);
    }

    [Test]
    public async Task TheCommandLine()
    {
        var options = CommandLine.Join().Of(["--host", "Host", "--accept", "join-registration", "--why", "in-process calls", "App.slnx"]);
        await Assert.That((options.Accept, options.AcceptKind, options.Why, options.Inventory.Path)).IsEqualTo((true, "join-registration", "in-process calls", "App.slnx"));

        // What follows --accept and is no kind is the solution.
        var all = CommandLine.Join().Of(["--host", "Host", "--accept", "App.slnx", "--subject", "*IBasketService*", "--why", "x"]);
        await Assert.That(all.AcceptSubject).IsEqualTo("*IBasketService*");
        await Assert.That((all.Accept, all.AcceptKind, all.Inventory.Path)).IsEqualTo((true, null, "App.slnx"));
        await Assert.That(() => CommandLine.Join().Of(["--host", "Host", "--why", "x"])).Throws<Program.UsageException>();
        await Assert.That(() => CommandLine.Join().Of(["--host", "Host", "--subject", "x"])).Throws<Program.UsageException>();
        await Assert.That(() => CommandLine.Join().Of(["--host", "Host", "--accept"])).Throws<Program.UsageException>();
    }

    [Test]
    public async Task TheVerification_SaysADecidedDifference_IsNotTheSame()
    {
        var stages = new VerifiedStages(true, true, true);

        var decided = Verification.Of(stages, [], null, differencesFail: false, [Contract, "- endpoint GET /x (a; anonymous)"]);
        await Assert.That(decided.Guarantee).IsEqualTo("structural-with-differences");
        await Assert.That(decided.Verdict).IsEqualTo("Structural verification passed but for the 2 differences decided in .fusionmodules/join-decisions.json.");
        await Assert.That(decided.Items.Single(item => item.Check == "endpoints").Status).IsEqualTo("decided");

        // What no comparison shows is named, not counted as the same; the guarantee is about what was compared.
        var markers = Verification.Of(stages, [], null, differencesFail: false, [], [Decision("join-name-registry", "A"), Decision("join-name-registry", "B"), Decision("join-not-joined", "images")]);
        await Assert.That(markers.Guarantee).IsEqualTo("structural");
        await Assert.That(markers.Verdict).IsEqualTo("Structural verification passed; it does not cover what the source alone shows, decided in .fusionmodules/join-decisions.json: 2 join-name-registry; left out of the host, as decided: images.");

        static JoinDecision Decision(string kind, string subject) => new() { Kind = kind, Subject = subject, Why = "x" };

        var both = Verification.Of(stages, ["+ registration Scoped IFoo -> Foo"], null, differencesFail: false, [Contract]);
        await Assert.That(both.Items.Single(item => item.Check == "DI registrations").Status).IsEqualTo("differs");
        await Assert.That(both.Verdict).IsEqualTo("Structural verification passed but for what the MODULE-JOIN markers name.");

        // A marker only the source shows, still open (the second case, 0.15): "passed." said nothing of it.
        var open = Verification.Of(new VerifiedStages(true, true, true), [], null, differencesFail: false, open: ["join-exception-handler"]);
        await Assert.That(open.Guarantee).IsEqualTo("structural");
        await Assert.That(open.Verdict).IsEqualTo("Structural verification passed; it does not cover what the MODULE-JOIN markers name: 1 join-exception-handler.");
    }
}
