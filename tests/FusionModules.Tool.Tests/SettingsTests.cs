using System.Text;

namespace FusionModules.Tool.Tests;

/// <summary>Settings files read by configuration key: the line a key stands on.</summary>
public class SettingsTests
{
    private const string AppSettings = """
        {
          // The usual first section: its Default is not the connection string's.
          "Logging": {
            "LogLevel": {
              "Default": "Information"
            }
          },
          "ConnectionStrings": {
            "Default": "Host=db;Database=app",
          },
          "Kafka": {
            "Brokers": [ "a:9092", { "Host": "b" } ]
          }
        }
        """;

    private static int Line(string json, string key) => AppSettingsReader.KeyLine(Encoding.UTF8.GetBytes(json), key);

    [Test]
    public async Task AKey_IsFoundByItsWholePath_NotByItsLastSegment()
    {
        var lines = AppSettings.Split('\n');

        await Assert.That(lines[Line(AppSettings, "ConnectionStrings:Default")]).Contains("Host=db");
        await Assert.That(lines[Line(AppSettings, "Logging:LogLevel:Default")]).Contains("Information");
        await Assert.That(lines[Line(AppSettings, "connectionstrings:default")]).Contains("Host=db");
    }

    [Test]
    public async Task ArrayItems_AreKeyedByTheirIndex_AndAMissingKeyIsNone()
    {
        var lines = AppSettings.Split('\n');

        await Assert.That(lines[Line(AppSettings, "Kafka:Brokers:0")]).Contains("a:9092");
        await Assert.That(lines[Line(AppSettings, "Kafka:Brokers:1:Host")]).Contains("\"Host\"");
        await Assert.That(Line(AppSettings, "ConnectionStrings:Other")).IsEqualTo(-1);
        await Assert.That(Line(AppSettings, "Default")).IsEqualTo(-1);
        await Assert.That(Line("{ not json", "A")).IsEqualTo(-1);
    }

    [Test]
    public async Task AByteOrderMark_DoesNotMoveTheLines()
    {
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(AppSettings)).ToArray();

        await Assert.That(AppSettingsReader.KeyLine(bytes, "ConnectionStrings:Default")).IsEqualTo(Line(AppSettings, "ConnectionStrings:Default"));
    }
}
