using Meziantou.Framework;

namespace FusionModules.Tool.Tests;

/// <summary>MODULE-JOIN markers: written above their statement, read back, taken out and written anew alike.</summary>
public class MarkerTests
{
    private static Card Collision(string file, int senderLine = 6) => new()
    {
        Kind = "service-collision",
        Key = "service-collision|IEmailSender",
        Title = "IEmailSender: each module registers its own, and one host resolves one",
        Why = "basket and ordering each register it. In one host the last one wins.\nA TODO line quoted from the code is not a TODO of ours.",
        Choice = "Each registers its own keyed by its service.",
        Places =
        [
            new CardPlace { File = file, Line = 3, Quote = "services.AddScoped<IEmailSender, SmtpSender>();", Was = "services.AddScoped<IEmailSender, SmtpSender>();", Became = "services.AddKeyedScoped<IEmailSender, SmtpSender>(\"basket\");" },
            new CardPlace { File = file, Line = senderLine, Quote = "public Sender(IEmailSender sender)", Was = "public Sender(IEmailSender sender)", Became = "public Sender([FromKeyedServices(\"basket\")] IEmailSender sender)" },
        ],
    };

    [Test]
    public async Task AMarker_StandsAboveItsStatement_NamesThePlacesAsTheyAreAfterIt_AndIsReadBack()
    {
        using var temporary = TemporaryDirectory.Create();
        var root = temporary.FullPath.Value;
        var file = Path.Combine(root, "Basket.cs");
        await File.WriteAllTextAsync(file, "class Basket\n{\n    services.AddScoped<IEmailSender, SmtpSender>();\n}\nclass Sender\n{\npublic Sender(IEmailSender sender)\n}\n");

        Markers.Insert(root, [Collision("Basket.cs", 7)]);
        var markers = Markers.Read(root);

        await Assert.That(markers.Count).IsEqualTo(1);
        var marker = markers[0];
        await Assert.That(marker.Kind).IsEqualTo("service-collision");
        await Assert.That(marker.Line).IsEqualTo(3);
        await Assert.That(marker.Text).Contains("Then delete this comment.");
        await Assert.That(marker.Text).DoesNotContain("TODO");
        var lines = await File.ReadAllLinesAsync(file);
        await Assert.That(lines[marker.EndLine]).IsEqualTo("    services.AddScoped<IEmailSender, SmtpSender>();");

        // The second place is named where it is once the marker is in.
        var sender = Array.FindIndex(lines, line => line.StartsWith("public Sender(", StringComparison.Ordinal)) + 1;
        await Assert.That(marker.Text).Contains($"Basket.cs:{sender}");
        await Assert.That(marker.OneLine).StartsWith("Basket.cs:3 service-collision — IEmailSender");

        // Taken out, the code is as it was; written again, the same.
        var withMarker = await File.ReadAllTextAsync(file);
        Markers.StripAll(root);
        await Assert.That(Markers.Read(root).Count).IsEqualTo(0);
        Markers.Insert(root, [Collision("Basket.cs", 7)]);
        await Assert.That(await File.ReadAllTextAsync(file)).IsEqualTo(withMarker);
    }

    [Test]
    public async Task AMarkerWhosePlaceIsALineInsideAStatement_StandsAboveTheStatement()
    {
        // eShop's third pass (0.12): the content-root marker of Catalog's Program.cs:29 stood between the lines of its statement.
        using var temporary = TemporaryDirectory.Create();
        var root = temporary.FullPath.Value;
        var file = Path.Combine(root, "Program.cs");
        await File.WriteAllTextAsync(file, "var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddKeyedSingleton<IFileProvider>(\"pics\", (services, _) =>\n    new PhysicalFileProvider(Path.Combine(\n        services.GetRequiredService<IWebHostEnvironment>().ContentRootPath, \"Pics\")));\nvar app = builder.Build();\n");
        var card = new Card
        {
            Kind = "content-root",
            Key = "content-root|catalog",
            Title = "catalog finds files by its content root",
            Why = "One host's content root is the host's folder.",
            Choice = "Find them by the module's assembly.",
            Places = [new CardPlace { File = "Program.cs", Line = 4, Quote = "services.GetRequiredService<IWebHostEnvironment>().ContentRootPath, \"Pics\")));" }],
        };

        Markers.Insert(root, [card]);
        var lines = await File.ReadAllLinesAsync(file);
        var marker = Markers.Read(root).Single();

        await Assert.That(lines[1]).StartsWith("// MODULE-JOIN(content-root)");
        await Assert.That(lines[marker.EndLine]).StartsWith("builder.Services.AddKeyedSingleton<IFileProvider>(").Because(string.Join("\n", lines));
        // It names the place where it is now, below the marker.
        var place = Array.FindIndex(lines, line => line.Contains("ContentRootPath", StringComparison.Ordinal) && !line.TrimStart().StartsWith("//", StringComparison.Ordinal)) + 1;
        await Assert.That(marker.Text).Contains($"Program.cs:{place}");
    }

    [Test]
    public async Task ACardWhoseFirstPlaceIsARazorPage_StandsAtItsFirstPlaceInCSharp()
    {
        // eShop D1 (round 6, 1.10): route-collision / of two `@page "/"` — Home.razor:1 first, Program.cs:24 next — was
        // "not written as a marker — no line of C# to stand above", a line of the summary, with exit 0.
        using var temporary = TemporaryDirectory.Create();
        var root = temporary.FullPath.Value;
        await File.WriteAllTextAsync(Path.Combine(root, "Home.razor"), "@page \"/\"\n<h1>Home</h1>\n");
        await File.WriteAllTextAsync(Path.Combine(root, "Program.cs"), "var app = builder.Build();\napp.MapRazorComponents<App>();\napp.Run();\n");
        var card = new Card
        {
            Kind = "route-collision",
            Key = "route-collision|/",
            Title = "The route / is served by webapp, webhooksclient",
            Why = "One host routes it to one endpoint.",
            Choice = "Give one of them another route.",
            Places =
            [
                new CardPlace { File = "Home.razor", Line = 1, Quote = "@page \"/\"" },
                new CardPlace { File = "Program.cs", Line = 2, Quote = "app.MapRazorComponents<App>();" },
            ],
        };

        Markers.CodeFirst([card]);
        Markers.Insert(root, [card]);

        var marker = Markers.Read(root).Single();
        await Assert.That(marker.File).IsEqualTo("Program.cs");
        await Assert.That(marker.Text).Contains("Home.razor:1");
    }

    [Test]
    public async Task WithTheSolutionBelowTheRepositorysRoot_PlacesAreNamedFromTheRoot_WhereAReaderStands()
    {
        using var temporary = TemporaryDirectory.Create();
        var repository = temporary.FullPath.Value;
        Directory.CreateDirectory(Path.Combine(repository, ".git"));
        var root = Path.Combine(repository, "src");
        Directory.CreateDirectory(Path.Combine(root, "Basket"));
        await File.WriteAllTextAsync(Path.Combine(root, "Basket", "Basket.cs"), "class Basket\n{\n    services.AddScoped<IEmailSender, SmtpSender>();\n}\nclass Sender\n{\npublic Sender(IEmailSender sender)\n}\n");

        Markers.Insert(root, [Collision("Basket/Basket.cs", 7)]);
        var marker = Markers.Read(root).Single();

        await Assert.That(marker.File).IsEqualTo("src/Basket/Basket.cs");
        await Assert.That(marker.Text).Contains("At src/Basket/Basket.cs:");
        await Assert.That(marker.Text).DoesNotContain("At Basket/Basket.cs:");

        var block = string.Join("\n", Markers.Lines(Collision("Basket/Basket.cs"), (_, line) => line, "", root));
        await Assert.That(block).Contains("At src/Basket/Basket.cs:3, now:");

        // A place in the title too (the second case, 0.15: "Shop.Host/Program.cs:51" in src/).
        var titled = Collision("Basket/Basket.cs");
        titled.Title = $"One answers for all: {Markers.LineToken("Host/Program.cs", 5)}";
        await Assert.That(Markers.Lines(titled, (_, line) => line + 2, "", root)[0]).EndsWith("One answers for all: src/Host/Program.cs:7.");
    }

    [Test]
    public async Task AMarker_IsTheProblemAndOneInstruction_AndAPlaceWithoutAnEditSaysOnlyWhere()
    {
        // 29.11.2026: the problem, one instruction with its places, the last line; nothing else.
        var card = new Card
        {
            Kind = "auth-scheme",
            Key = "auth-scheme|Bearer",
            Title = "Authentication scheme 'Bearer': basket-api, ordering-api each register it, and one process has one of a name",
            Why = "In one host the second AddScheme throws (\"Scheme already exists: Bearer\") and the host does not start.",
            Choice = "The shared method registers it once per process: at its start, return when the scheme is there already.",
            OwnersEdit = true,
            Places = [new CardPlace { File = "Auth.cs", Line = 3, Quote = "services.AddAuthentication().AddJwtBearer(options =>", Was = "services.AddAuthentication().AddJwtBearer(options =>", Became = "services.AddAuthentication().AddJwtBearer(options =>" }],
        };

        var marker = string.Join("\n", Markers.Lines(card, (_, line) => line, Markers.Last));

        await Assert.That(marker).StartsWith("MODULE-JOIN(auth-scheme): Authentication scheme 'Bearer'");
        await Assert.That(marker).Contains("The shared method registers it once per process: at its start, return when the scheme is there already.");
        // The place says where; its line has no edit of its own, so no "Was / Make it".
        await Assert.That(marker).Contains("At Auth.cs:3, now: services.AddAuthentication().AddJwtBearer(options =>");
        await Assert.That(marker).DoesNotContain("Make it:");
        await Assert.That(marker).EndsWith("Then delete this comment.");
    }

    [Test]
    public async Task AMarkersText_WithoutALastLine()
    {
        var text = string.Join("\n", Markers.Lines(Collision("Basket.cs"), (_, line) => line, ""));

        await Assert.That(text).StartsWith("MODULE-JOIN(service-collision): IEmailSender");
        await Assert.That(text).Contains("At Basket.cs:3, now: services.AddScoped<IEmailSender, SmtpSender>();");
        await Assert.That(text).Contains("Make it: services.AddKeyedScoped<IEmailSender, SmtpSender>(\"basket\");");
        await Assert.That(text).Contains("Each registers its own keyed by its service.");
        await Assert.That(text).DoesNotContain("TODO");
        await Assert.That(text).DoesNotContain("Then delete this comment.");
    }

    [Test]
    public async Task AMarkersTextOfSeveralLines_IsALineOfTheCommentEach()
    {
        // progcoder 1: join-twice quoted the host's health-check block, several lines, in its title; the
        // comment had "//" on its first only, and Discount.Api, Inventory.Api, … did not compile at exit 1.
        var card = new Card
        {
            Kind = "join-twice",
            Key = "join-twice|Catalog/Extensions.cs:12",
            Title = "AddHealthChecks() is called here and in the host's program (builder.Services.AddHealthChecks()\n    .AddSqlServer(connection)\r\n    .AddRedis(redis);): one host makes it twice",
            Why = "Why.",
            Places = [new CardPlace { File = "Catalog/Extensions.cs", Line = 12, Quote = "services.AddHealthChecks();" }],
        };

        var lines = Markers.Lines(card, (_, line) => line, Markers.Last);

        await Assert.That(lines.Any(line => line.Contains('\n', StringComparison.Ordinal) || line.Contains('\r', StringComparison.Ordinal))).IsFalse();
        await Assert.That(lines).Contains("    .AddSqlServer(connection)");
    }

    [Test]
    public async Task WhatTheToolSays_NamesNoRoundOrSessionOfItsOwnMaking()
    {
        // simple-store (round 7, 3.1): the MultiBus marker read "(simple-store D5, round 6, 3.4)" — a reference of the tool's
        // own rounds, nothing to the solution's owner. The tool's string literals hold none; its comments may.
        var reference = new System.Text.RegularExpressions.Regex(@"\bround \d+\b|\b(?:arcade|eShop|progcoder|run-aspnetcore|simple-store|MultiShop|ms-sample) (?:D|Д)\d+");
        var found = Directory.EnumerateFiles(Path.Combine(Fixture.RepositoryRoot, "src", "FusionModules.Tool"), "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(file => Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(File.ReadAllText(file)).GetRoot().DescendantTokens()
                .Where(token => token.Text.Contains('"', StringComparison.Ordinal) && reference.IsMatch(token.Text))
                .Select(token => $"{Path.GetFileName(file)}:{token.GetLocation().GetLineSpan().StartLinePosition.Line + 1}: {reference.Match(token.Text).Value}"))
            .ToList();

        await Assert.That(found).IsEmpty().Because(string.Join("\n", found));
    }
}
