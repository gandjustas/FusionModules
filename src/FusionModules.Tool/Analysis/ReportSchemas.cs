using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using FusionModules.Tool.Modularize;
using FusionModules.Tool.Probe;

namespace FusionModules.Tool;

/// <summary>
/// The JSON schemas of the reports, made from the report types themselves, as the serializer writes them: schemas/*.schema.json in the
/// repository are these, and a test fails when a type changes and its schema is not written again. A report says its version in
/// schemaVersion; a change that removes or renames a field takes a new version.
/// </summary>
internal static class ReportSchemas
{
    public static readonly IReadOnlyDictionary<string, (Type Type, int Version, string Title)> Kinds = new Dictionary<string, (Type, int, string)>(StringComparer.Ordinal)
    {
        ["evaluate"] = (typeof(EvaluateDocument), new EvaluateDocument().SchemaVersion, "dotnet modules evaluate: the report"),
        ["modularize"] = (typeof(ModularizeDocument), 2, "dotnet modules modularize: the report"),
        ["baseline"] = (typeof(Check.BaselineDocument), 1, "dotnet modules baseline create: .fusionmodules/baseline.json"),
        ["check"] = (typeof(Check.CheckReport), 1, "dotnet modules check: the report"),
        ["check-config"] = (typeof(Check.CheckConfig), 1, "dotnet modules check: .fusionmodules/check.json"),
        ["boundaries"] = (typeof(BoundariesConfig), 1, "dotnet modules: .fusionmodules/boundaries.json, the declared boundaries"),
        ["join-decisions"] = (typeof(JoinDecisionsFile), 1, "dotnet modules join: .fusionmodules/join-decisions.json, the markers decided"),
    };

    public static string Of(string kind)
    {
        var (type, version, title) = Kinds[kind];
        var options = new JsonSerializerOptions(JsonFormat.Options) { TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver() };
        var exported = options.GetJsonSchemaAsNode(type, new JsonSchemaExporterOptions { TreatNullObliviousAsNonNullable = true });
        var schema = new JsonObject
        {
            ["$schema"] = "https://json-schema.org/draft/2020-12/schema",
            ["$id"] = $"https://raw.githubusercontent.com/gandjustas/FusionModules/master/schemas/{kind}.schema.json",
            ["title"] = title,
            ["description"] = $"schemaVersion {version}. Made from the report's types by ReportSchemas; docs/{(kind is "baseline" or "check-config" ? "check" : kind is "join-decisions" ? "reference/join" : kind is "evaluate" or "modularize" ? $"reference/{kind}" : kind)}.md describes the fields.",
        };
        foreach (var (name, value) in exported.AsObject().ToList())
        {
            exported.AsObject().Remove(name);
            schema[name] = value;
        }

        Optional(schema);

        // The version a report of this schema says it is.
        if (schema["properties"]?["schemaVersion"] is JsonObject schemaVersion)
        {
            schemaVersion["const"] = version;
        }

        return schema.ToJsonString(new JsonSerializerOptions { WriteIndented = true }).Replace("\r\n", "\n", StringComparison.Ordinal) + "\n";
    }

    // The reports leave a null out (WhenWritingNull): a property that may be null is not required, whatever a constructor says.
    private static void Optional(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                if (obj["required"] is JsonArray required && obj["properties"] is JsonObject properties)
                {
                    foreach (var name in required.Select(r => r!.GetValue<string>()).ToList())
                    {
                        if (properties[name]?["type"] is JsonArray types && types.Any(t => t!.GetValue<string>() == "null"))
                        {
                            required.Remove(required.First(r => r!.GetValue<string>() == name));
                        }
                    }

                    if (required.Count == 0) obj.Remove("required");
                }

                foreach (var (_, child) in obj.ToList()) Optional(child);
                break;
            case JsonArray array:
                foreach (var child in array) Optional(child);
                break;
        }
    }
}
