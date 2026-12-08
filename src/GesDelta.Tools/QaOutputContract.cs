using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using GesDelta.Core.Enums;
using GesDelta.Core.Interfaces;
using GesDelta.Core.Models;
using Microsoft.Extensions.AI;

namespace GesDelta.Tools;

public sealed class QaOutputContract : IQaOutputContract
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        PropertyNameCaseInsensitive = false,
        AllowDuplicateProperties = false
    };

    public string JsonSchema { get; } = CreateSchema();
    public string Clean(string? response) => LlmResponseCleaner.CleanJson(response);

    private static string CreateSchema()
    {
        var schema = AIJsonUtilities.CreateJsonSchema(typeof(QaWireResponse),
            serializerOptions: Options,
            inferenceOptions: new AIJsonSchemaCreateOptions
            {
                IncludeSchemaKeyword = false,
                TransformOptions = new AIJsonSchemaTransformOptions
                {
                    DisallowAdditionalProperties = true,
                    RequireAllProperties = true,
                    MoveDefaultKeywordToDescription = true
                }
            });
        var root = JsonNode.Parse(schema.GetRawText())!.AsObject();
        var properties = root["properties"]!.AsObject();
        properties["type"] = JsonNode.Parse("""
            {"type":"string","enum":["WhatChanged","WhenFirst","Explain","Unknown"]}
            """);
        // JsonElement is the wire representation of the documented union.
        properties["params"]!["properties"]!["period"] = JsonNode.Parse("""
            {"anyOf":[{"type":"null"},{"type":"string","enum":["sinceLastRun"]},
              {"type":"object","properties":{"from":{"type":"string"},"to":{"type":"string"}},
               "required":["from","to"],"additionalProperties":false}]}
            """);
        return root.ToJsonString();
    }

    public QaParseResult Parse(string? response, DateOnly today, int maxTerms)
    {
        try
        {
            var wire = JsonSerializer.Deserialize<QaWireResponse>(Clean(response), Options);
            if (wire is null || wire.Params is null || wire.Params.Terms is null)
                return Invalid("Required fields are missing.");
            if (!Enum.TryParse<QaQuestionType>(wire.Type, false, out var type) ||
                !Enum.IsDefined(type) || type.ToString() != wire.Type)
                return Invalid("Invalid question type.");
            var terms = wire.Params.Terms;
            if (terms.Length > maxTerms || terms.Any(t => string.IsNullOrWhiteSpace(t) || t.Length > 60 || t.Contains('\0')))
                return Invalid("Terms must be non-empty, at most 60 characters each, within the configured limit.");
            QaDateRange? range = null;
            var period = wire.Params.Period;
            switch (period.ValueKind)
            {
                case JsonValueKind.Null: break;
                case JsonValueKind.String when period.GetString() == "sinceLastRun": break;
                case JsonValueKind.Object:
                    if (period.EnumerateObject().Count() != 2 ||
                        !period.TryGetProperty("from", out var from) ||
                        !period.TryGetProperty("to", out var to) ||
                        !TryDate(from, out var start) || !TryDate(to, out var end) ||
                        start > end || end > today || end == DateOnly.MaxValue)
                        return Invalid("Period must contain valid ISO dates with from <= to <= today.");
                    range = new(start, end);
                    break;
                default: return Invalid("Invalid period.");
            }
            if ((type is QaQuestionType.WhenFirst or QaQuestionType.Explain) && terms.Length == 0)
                return Parsed(new(QaQuestionType.Unknown, null, []));
            if (type == QaQuestionType.Unknown)
                return Parsed(new(type, null, []));
            if (type != QaQuestionType.WhatChanged && range is not null)
                return Invalid("Only WhatChanged accepts a date range.");
            return Parsed(new(type, range, terms.Select(t => t.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()));
        }
        catch (JsonException)
        {
            return Invalid("Invalid JSON or required fields.");
        }
    }

    private static bool TryDate(JsonElement value, out DateOnly date)
    {
        date = default;
        return value.ValueKind == JsonValueKind.String &&
            DateOnly.TryParseExact(value.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out date);
    }

    private static QaParseResult Invalid(string reason) => new(QaParseStatus.Invalid, null, reason);
    private static QaParseResult Parsed(QaQuestion question) => new(QaParseStatus.Parsed, question, null);
}
