using System.Text.Json;
using System.Text.Json.Serialization;
using GesDelta.Core.Models;
using Microsoft.Extensions.AI;

namespace GesDelta.Tools;

public static class AnalyzerJsonSchema
{
    public static string Value { get; } = Create();

    private static string Create()
    {
        var serializerOptions =
            new JsonSerializerOptions(JsonSerializerDefaults.Web)
            {
                RespectNullableAnnotations = true,
                RespectRequiredConstructorParameters = true,
                NumberHandling = JsonNumberHandling.Strict
            };

        var schemaOptions = new AIJsonSchemaCreateOptions
        {
            IncludeSchemaKeyword = false,
            TransformOptions = new AIJsonSchemaTransformOptions
            {
                DisallowAdditionalProperties = true,
                RequireAllProperties = true,
                MoveDefaultKeywordToDescription = true
            }
        };

        return AIJsonUtilities.CreateJsonSchema(
                typeof(AnalyzerResponse),
                serializerOptions: serializerOptions,
                inferenceOptions: schemaOptions)
            .GetRawText();
    }
}