using Meziantou.Framework;

namespace FusionModules.Tool.Tests;

/// <summary>The rule of 29.11.2026: the tool's own edit, a line of the report, or a marker.</summary>
public class SettleTests
{
    private static CardPlace Place(string file, int line, string quote, string became) => new() { File = file, Line = line, Quote = quote, Was = quote, Became = became };

    private static CardPlace Waiting(string file, int line, string quote) => new() { File = file, Line = line, Quote = quote, Was = quote };

    [Test]
    public async Task WhatHadALiteralEdit_IsTheTools_OfEveryKind()
    {
        // The kinds whose markers and blocks said "Was → Make it" in round 4: the tool makes them now.
        foreach (var kind in new[] { "grpc-client", "user-secrets", "auth-scheme", "one-per-process", "settings-key", "service-collision", "host-statement", "route-collision" })
        {
            var card = new Card { Kind = kind, Key = $"{kind}|x", Title = "t", Places = [Place("A.cs", 1, "services.AddGrpcClient<CatalogClient>(o => { });", "services.AddGrpcClient<CatalogClient>(\"basket.CatalogClient\", o => { });")] };
            await Assert.That(Settle.Of(card)).IsEqualTo(Settlement.Apply);
        }
    }

    [Test]
    public async Task WhatDoesNotStopTheStart_IsALineOfTheReport_ThoughItsEditDidNotHold()
    {
        // A key valued otherwise, user secrets, a hosted service per caller, what one process has one
        // of, a registration a program keeps back: no edit of convert's, or one that did not build.
        foreach (var kind in new[] { "settings-key", "user-secrets", "one-per-process", "convert-statement" })
        {
            var card = new Card { Kind = kind, Key = $"{kind}|x", Title = "t", OwnersEdit = true, Places = [Waiting("A.cs", 1, "x();")] };
            await Assert.That(Settle.Of(card)).IsEqualTo(Settlement.Difference);
            await Assert.That(Settle.Unmade(card)).IsEqualTo(Settlement.Difference);
        }
    }

    [Test]
    public async Task WhatStopsTheStart_AndHasNoEdit_IsAMarker_AndSoIsAnEditThatDidNotHold()
    {
        foreach (var card in new[]
        {
            new Card { Kind = "service-collision", Key = "service-collision|IGreeter", Title = "IGreeter: each module registers its own", OwnersEdit = true, StopsStart = true, Places = [Place("A.cs", 3, "services.AddSingleton<IGreeter, A>();", "services.AddKeyedSingleton<IGreeter, A>(\"a\");")] },
            new Card { Kind = "shared-table", Key = "shared-table|Orders", Title = "The table Orders", StopsStart = true, Places = [Waiting("Context.cs", 3, "class OrdersContext : DbContext")] },
        })
        {
            await Assert.That(Settle.Of(card)).IsEqualTo(Settlement.Mark);
        }

        // An auth-scheme rename is convert's edit; undone, it is a marker again.
        var scheme = new Card { Kind = "auth-scheme", Key = "auth-scheme|Cookies", Title = "t", StopsStart = true, Places = [Place("A.cs", 4, "AddCookie(o => { });", "AddCookie(\"ACookies\", o => { });")] };
        await Assert.That(Settle.Of(scheme)).IsEqualTo(Settlement.Apply);
        await Assert.That(Settle.Unmade(scheme)).IsEqualTo(Settlement.Mark);
    }

    [Test]
    public async Task AnEdit_IsMadeWhereItsLineIs_OrWhereItsTextMovedTo_AndUndone()
    {
        using var temporary = TemporaryDirectory.Create();
        var root = temporary.FullPath.Value;
        var file = Path.Combine(root, "Program.cs");
        const string text = "var builder = WebApplication.CreateBuilder(args);\r\n    builder.Services.AddGrpcClient<CatalogClient>(o => { });\r\nbuilder.Services.AddScoped<Old>();\r\nvar app = builder.Build();\r\n";
        await File.WriteAllTextAsync(file, text);
        var card = new Card
        {
            Kind = "grpc-client",
            Places =
            [
                // Its line moved by two: found by its text.
                Place("Program.cs", 4, "builder.Services.AddGrpcClient<CatalogClient>(o => { });", "builder.Services.AddGrpcClient<CatalogClient>(\"basket.CatalogClient\", o => { });"),
                new CardPlace { File = "Program.cs", Line = 3, Quote = "builder.Services.AddScoped<Old>();", Was = "builder.Services.AddScoped<Old>();", Removed = true },
                Place("Program.cs", 4, "var app = builder.Build();", "builder.Services.AddScoped<New>();\nvar app = builder.Build();"),
            ],
        };

        var originals = Settle.Apply(root, card);

        await Assert.That(originals).IsNotNull();
        await Assert.That(await File.ReadAllTextAsync(file)).IsEqualTo("var builder = WebApplication.CreateBuilder(args);\r\n    builder.Services.AddGrpcClient<CatalogClient>(\"basket.CatalogClient\", o => { });\r\nbuilder.Services.AddScoped<New>();\r\nvar app = builder.Build();\r\n");

        Settle.Undo(originals!);
        await Assert.That(await File.ReadAllTextAsync(file)).IsEqualTo(text);

        // A line not there once: nothing written.
        card.Places.Add(Place("Program.cs", 1, "builder.Services.AddNothing();", "builder.Services.AddSomething();"));
        await Assert.That(Settle.Apply(root, card)).IsNull();
        await Assert.That(await File.ReadAllTextAsync(file)).IsEqualTo(text);
    }

    [Test]
    public async Task AnEditWhoseLineMovedToAnotherFile_IsMadeWhereItsLineIsNow()
    {
        // MultiShop: the default scheme's places name each API's Program.cs, which went; the
        // statement is in its module now.
        using var temporary = TemporaryDirectory.Create();
        var root = temporary.FullPath.Value;
        Directory.CreateDirectory(Path.Combine(root, "Basket"));
        var module = Path.Combine(root, "Basket", "Module.cs");
        await File.WriteAllTextAsync(module, "class Module\n{\n        builder.Services.AddAuthentication(\"BasketBearer\").AddJwtBearer(\"BasketBearer\", o => { });\n}\n");
        var card = new Card
        {
            Kind = "auth-scheme",
            Places = [Place("Basket/Program.cs", 12, "builder.Services.AddAuthentication(\"BasketBearer\").AddJwtBearer(\"BasketBearer\", o => { });", "builder.Services.AddAuthentication().AddJwtBearer(\"BasketBearer\", o => { });")],
        };

        await Assert.That(Settle.Apply(root, card)).IsNotNull();
        await Assert.That(await File.ReadAllTextAsync(module)).Contains("        builder.Services.AddAuthentication().AddJwtBearer(\"BasketBearer\", o => { });");
    }

    [Test]
    public async Task ASchemeConvertRenamed_IsNoDifferenceOfItsVerify()
    {
        var differences = new List<string>
        {
            "- authentication scheme Bearer (Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerHandler)",
            "+ authentication scheme MultiShopBasketBearer (Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerHandler)",
            "- endpoint DELETE /api/Baskets (controller, MultiShop.Basket; authenticated)",
            "+ endpoint DELETE /api/Baskets (controller, MultiShop.Basket; schemes=MultiShopBasketBearer)",
            "- endpoint GET /other (controller, MultiShop.Basket; authenticated)",
            // simple-store's Admin: its roles kept, the scheme named after them.
            "- endpoint GET,POST /categories (component, SimpleStore.Admin; roles=Admin)",
            "+ endpoint GET,POST /categories (component, SimpleStore.Admin; roles=Admin;schemes=SimpleStoreAdminBearer)",
        };

        await Assert.That(Converter.SchemesRenamed(differences)).IsEquivalentTo(["- endpoint GET /other (controller, MultiShop.Basket; authenticated)"]);
    }

    [Test]
    public async Task TheInstruction_IsTheChoice_OnOneLine()
    {
        await Assert.That(Settle.Instruction("Each its own.")).IsEqualTo("Each its own.");
        await Assert.That(Settle.Instruction("A bus per module, each as it was: the calls configure more than consumers —\n  - catalog: an outbox\n  - checkout: a saga")).IsEqualTo("A bus per module, each as it was: the calls configure more than consumers — - catalog: an outbox - checkout: a saga");
        await Assert.That(Settle.Instruction(null)).IsNull();
        await Assert.That(Settle.Instruction(" ")).IsNull();
    }

    [Test]
    public async Task AnEditConvertMade_SaysWhere_SharedCodeToo()
    {
        // mgms: the guard in shared/utils' ConfigureMinigmzServices was in no service's "edited" list, nor in the "made" line.
        var card = new Card
        {
            Kind = "one-per-process",
            Key = "one-per-process|minigmz.utils.ConfigureMinigmzServices",
            Title = "ConfigureMinigmzServices starts a hosted service for each caller",
            Choice = "The method returns at its start when AccessListSubscriber is registered already.",
            Places =
            [
                Place("shared/utils/Platform/Extensions/StartupExtension.cs", 82, "var serviceName = name;", "if (services.Any(d => d.ImplementationType == typeof(AccessListSubscriber))) return services;\nvar serviceName = name;"),
                new CardPlace { File = "auth/Program.cs", Line = 3, Quote = "builder.Build();", Was = "builder.Build();" },
            ],
        };

        await Assert.That(Settle.Line(card) + Settle.EditedAt(card)).EndsWith(" Edited at shared/utils/Platform/Extensions/StartupExtension.cs:82.");
    }
}
