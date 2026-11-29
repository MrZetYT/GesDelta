using GesDelta.Core.Models;

namespace GesDelta.Core.Interfaces;

public interface IAnalyzer
{
    Task<AnalyzerAttemptResult> AnalyzeAsync(
        AnalyzerRequest request,
        CancellationToken ct);
}