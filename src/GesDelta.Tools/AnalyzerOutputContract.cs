using GesDelta.Core.Interfaces;
using GesDelta.Core.Models;

namespace GesDelta.Tools;

public sealed class AnalyzerOutputContract
    : IAnalyzerOutputContract
{
    public string JsonSchema =>
        AnalyzerJsonSchema.Value;

    public AnalyzerParseResult Parse(string? json) =>
        AnalyzerResponseParser.Parse(json);
}