using GesDelta.Core.Models;

namespace GesDelta.Core.Interfaces;

public interface IQaQuestionParser
{
    Task<QaParseResult> ParseAsync(string question, CancellationToken ct);
}
