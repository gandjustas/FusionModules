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
        var root = Directory.CreateTempSubdirectory("markers").FullName;
        try
        {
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
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task WithTheSolutionBelowTheRepositorysRoot_PlacesAreNamedFromTheRoot_WhereAReaderStands()
    {
        var repository = Directory.CreateTempSubdirectory("markers").FullName;
        try
        {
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
        }
        finally
        {
            Directory.Delete(repository, recursive: true);
        }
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
}
