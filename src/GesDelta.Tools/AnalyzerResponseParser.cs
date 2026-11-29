using System.Text.Json;
using System.Text.Json.Serialization;
using GesDelta.Core.Models;

namespace GesDelta.Tools;

public static class AnalyzerResponseParser
{
    private static readonly JsonSerializerOptions Options =
        new(JsonSerializerDefaults.Web)
        {
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true,
            UnmappedMemberHandling =
                JsonUnmappedMemberHandling.Disallow,
            NumberHandling = JsonNumberHandling.Strict,
            PropertyNameCaseInsensitive = false,
            AllowDuplicateProperties = false
        };

    public static AnalyzerParseResult Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return AnalyzerParseResult.Invalid(
                "Ответ Analyzer пуст.");
        }

        try
        {
            using var document = JsonDocument.Parse(
                json,
                new JsonDocumentOptions
                {
                    AllowDuplicateProperties = false
                });

            var root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object)
            {
                return AnalyzerParseResult.Invalid(
                    "Ответ Analyzer должен быть JSON-объектом.");
            }

            if (!root.TryGetProperty("ok", out var ok) ||
                ok.ValueKind is not (
                    JsonValueKind.True or JsonValueKind.False))
            {
                return AnalyzerParseResult.Invalid(
                    "Отсутствует или некорректно поле ok.");
            }

            return ok.GetBoolean()
                ? ParseResponse(root)
                : ParseRejection(root);
        }
        catch (JsonException exception)
        {
            return AnalyzerParseResult.Invalid(
                $"Некорректный JSON Analyzer: {exception.Message}");
        }
    }

    private static AnalyzerParseResult ParseResponse(
        JsonElement root)
    {
        var response =
            root.Deserialize<AnalyzerResponse>(Options)!;

        if (response.Claims.Any(x => x is null) ||
            response.Confirms.Any(x => x is null) ||
            response.Operations.Any(x => x is null))
        {
            return AnalyzerParseResult.Invalid(
                "Коллекции Analyzer не должны содержать null.");
        }

        return AnalyzerParseResult.Success(response);
    }

    private static AnalyzerParseResult ParseRejection(
        JsonElement root)
    {
        var rejection =
            root.Deserialize<AnalyzerRejection>(Options)!;

        if (string.IsNullOrWhiteSpace(rejection.Reason) ||
            string.IsNullOrWhiteSpace(rejection.RetryHint))
        {
            return AnalyzerParseResult.Invalid(
                "Отказ Analyzer должен содержать reason и retryHint.");
        }

        return AnalyzerParseResult.Rejected(rejection);
    }
}