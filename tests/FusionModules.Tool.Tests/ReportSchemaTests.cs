using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using FusionModules.Tool.Modularize;
using FusionModules.Tool.Probe;
using static FusionModules.Tool.Tests.Code;

namespace FusionModules.Tool.Tests;

/// <summary>
/// The reports' JSON is a format others read: schemas/*.schema.json is its contract. The schema is made from the report types, so a
/// change to a type is a change to the schema someone reviews; and the reports the tests make are checked against it.
/// </summary>
public class ReportSchemaTests
{
    private static string RepositoryRoot { get; } = typeof(ReportSchemaTests).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(attribute => attribute.Key == "RepositoryRoot")
        .Value!;

    private static string SchemaFile(string kind) => Path.Combine(RepositoryRoot, "schemas", $"{kind}.schema.json");

    [Test]
    [Arguments("evaluate")]
    [Arguments("modularize")]
    [Arguments("baseline")]
    [Arguments("check")]
    [Arguments("check-config")]
    [Arguments("boundaries")]
    [Arguments("join-decisions")]
    public async Task TheSchemaInTheRepository_IsTheReportsTypes(string kind)
    {
        var made = ReportSchemas.Of(kind);
        var file = SchemaFile(kind);
        if (Environment.GetEnvironmentVariable("FUSIONMODULES_WRITE_SCHEMAS") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllTextAsync(file, made);
        }

        var kept = File.Exists(file) ? (await File.ReadAllTextAsync(file)).Replace("\r\n", "\n", StringComparison.Ordinal) : "(none)";
        await Assert.That(kept).IsEqualTo(made)
            .Because($"the {kind} report's types changed: write the schema again with FUSIONMODULES_WRITE_SCHEMAS=1 and this test, and raise schemaVersion when a field is removed or renamed");
    }

    private static (string File, string Source)[] Features() =>
    [
        ("Program.cs", "return;"),
        ("Orders/OrdersController.cs", "namespace App.Orders; public class OrdersController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => new OrderService().Run(); }"),
        ("Orders/OrderService.cs", "namespace App.Orders; public class OrderService { public string Run() => App.Core.Clock.Now() + new App.Core.Calendar().Day + new App.Billing.Invoices().Run(); }"),
        ("Billing/BillingController.cs", "namespace App.Billing; public class BillingController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => new Invoices().Run(); }"),
        ("Billing/Invoices.cs", "namespace App.Billing; public class Invoices { public string Run() => App.Core.Clock.Now() + new App.Core.Calendar().Day; }"),
        ("Core/Clock.cs", "namespace App.Core; public static class Clock { public static string Now() => \"now\"; }"),
        ("Core/Calendar.cs", "namespace App.Core; public class Calendar { public string Day => \"day\"; }"),
    ];

    [Test]
    public async Task ACheckReport_ItsBaseline_AndAConfiguration_AreValidByTheirSchemas()
    {
        var baseline = new Check.BaselineDocument
        {
            Tool = "1.0.0", Commit = "abc", Modules = ["A", "B"],
            Dependencies = [new Check.BaselineDependency { From = "A", To = "B", Links = 2 }],
            Measures = new Check.CheckMeasures { Modules = 2, Dependencies = 1, Coupling = 0.1, CohesiveLinks = 0.9 },
        };
        var report = new Check.CheckReport
        {
            Tool = "1.0.0", Passed = false, BaselineCommit = "abc",
            Findings = [new Check.CheckFinding { Rule = "new-cycle", Text = "A new cycle", Dependencies = [new Check.DependencyChange { From = "B", To = "A", Links = 1, Places = [new Check.CodePlace { File = "B/X.cs", Line = 3 }], PlacesTotal = 1 }] }],
            Added = [new Check.DependencyChange { From = "B", To = "A", Links = 1 }],
            Measures = [new Check.MeasureDelta { Name = "coupling", Before = 0.1, After = 0.2 }, new Check.MeasureDelta { Name = "propagationCost" }],
        };
        var config = new Check.CheckConfig
        {
            Forbid = [new Check.ForbiddenDependency { From = "B", To = "A", Why = "layers" }],
            Thresholds = new Check.CheckThresholds { Coupling = new Check.Limit { MaxIncrease = 0.01 } },
        };

        await Assert.That(await ValidateAsync("baseline", baseline)).IsEmpty();
        await Assert.That(await ValidateAsync("check", report)).IsEmpty();
        await Assert.That(await ValidateAsync("check-config", config)).IsEmpty();
    }

    private static async Task<IReadOnlyList<string>> ValidateAsync(string kind, object document)
    {
        var schema = JsonNode.Parse(await File.ReadAllTextAsync(SchemaFile(kind)))!;
        var instance = JsonNode.Parse(JsonSerializer.Serialize(document, JsonFormat.Options));
        var errors = new List<string>();
        SchemaCheck.Check(schema, schema, instance, "$", errors);
        return errors;
    }

    [Test]
    public async Task AnEvaluation_MatchesItsSchema()
    {
        var document = Evaluation([Library("Core", [], ("Clock.cs", "namespace Core; public static class Clock { public static string Now() => \"now\"; } public class Unused { }")),
            Program("App", ["Core"], ("Program.cs", "return;"), ("OrdersController.cs", "namespace App; public class OrdersController : Microsoft.AspNetCore.Mvc.ControllerBase { public string Get() => Core.Clock.Now(); }"))], label: "schema");

        await Assert.That(document.Summary).IsNotNull();
        await Assert.That(await ValidateAsync("evaluate", document)).IsEmpty();
    }

    [Test]
    [Arguments(null)]
    [Arguments("merge-0")]
    public async Task AModularizeReport_MatchesItsSchema(string? variant)
    {
        var document = await Modularizer.RunAsync(Analyze([Program("App", [], Features())]), new ModularizeOptions { NoHistory = true, Variant = variant }, _ => { }, CancellationToken.None);

        await Assert.That(document.Summary).IsNotNull();
        await Assert.That(await ValidateAsync("modularize", document)).IsEmpty();
    }
}

/// <summary>
/// The part of JSON Schema the exporter writes — type, properties, required, items, additionalProperties, enum, const, $ref — checked
/// strictly: a property the schema does not name is an error too, so a field no schema describes cannot reach a report.
/// </summary>
internal static class SchemaCheck
{
    public static void Check(JsonNode root, JsonNode schema, JsonNode? value, string at, List<string> errors)
    {
        if (schema is JsonValue always && always.TryGetValue<bool>(out var accept))
        {
            if (!accept) errors.Add($"{at}: nothing is allowed here");
            return;
        }

        var s = schema.AsObject();
        if (s["$ref"] is { } reference)
        {
            Check(root, Resolve(root, reference.GetValue<string>()), value, at, errors);
            return;
        }

        if (s["type"] is { } type)
        {
            var types = type is JsonArray list ? list.Select(t => t!.GetValue<string>()).ToList() : [type.GetValue<string>()];
            var actual = TypeOf(value);
            if (!types.Contains(actual) && !(actual == "integer" && types.Contains("number")))
            {
                errors.Add($"{at}: {actual}, the schema says {string.Join(" | ", types)}");
                return;
            }
        }

        if (s["enum"] is JsonArray choices && !choices.Any(c => JsonNode.DeepEquals(c, value)))
        {
            errors.Add($"{at}: {value?.ToJsonString()} is not one of {choices.ToJsonString()}");
        }

        if (s["const"] is { } constant && !JsonNode.DeepEquals(constant, value))
        {
            errors.Add($"{at}: {value?.ToJsonString()}, the schema says {constant.ToJsonString()}");
        }

        if (value is JsonObject obj)
        {
            var properties = s["properties"]?.AsObject();
            foreach (var required in s["required"]?.AsArray() ?? [])
            {
                if (!obj.ContainsKey(required!.GetValue<string>())) errors.Add($"{at}: {required} is required");
            }

            foreach (var (name, child) in obj)
            {
                var path = $"{at}.{name}";
                if (properties?[name] is { } property) Check(root, property, child, path, errors);
                else if (s["additionalProperties"] is { } additional) Check(root, additional, child, path, errors);
                else errors.Add($"{path}: not in the schema");
            }
        }

        if (value is JsonArray array && s["items"] is { } items)
        {
            for (var i = 0; i < array.Count; i++) Check(root, items, array[i], $"{at}[{i}]", errors);
        }
    }

    private static string TypeOf(JsonNode? value) => value switch
    {
        null => "null",
        JsonObject => "object",
        JsonArray => "array",
        JsonValue v when v.GetValueKind() == JsonValueKind.String => "string",
        JsonValue v when v.GetValueKind() is JsonValueKind.True or JsonValueKind.False => "boolean",
        JsonValue v when v.GetValueKind() == JsonValueKind.Number => v.ToJsonString().Contains('.') || v.ToJsonString().Contains('e') || v.ToJsonString().Contains('E') ? "number" : "integer",
        _ => "unknown",
    };

    private static JsonNode Resolve(JsonNode root, string reference)
    {
        if (!reference.StartsWith('#')) throw new InvalidOperationException($"Only references within the schema are read: {reference}");
        var node = root;
        foreach (var part in reference[1..].Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var key = Uri.UnescapeDataString(part).Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
            node = node is JsonArray a ? a[int.Parse(key, System.Globalization.CultureInfo.InvariantCulture)]! : node[key]!;
        }

        return node;
    }
}
