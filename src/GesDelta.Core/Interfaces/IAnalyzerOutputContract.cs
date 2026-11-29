using GesDelta.Core.Models;

namespace GesDelta.Core.Interfaces;

public interface IAnalyzerOutputContract
{
    string JsonSchema { get; }

    AnalyzerParseResult Parse(string? json);
}