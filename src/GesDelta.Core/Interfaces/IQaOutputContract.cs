using GesDelta.Core.Models;

namespace GesDelta.Core.Interfaces;

public interface IQaOutputContract
{
    string JsonSchema { get; }
    string Clean(string? response);
    QaParseResult Parse(string? response, DateOnly today, int maxTerms);
}
