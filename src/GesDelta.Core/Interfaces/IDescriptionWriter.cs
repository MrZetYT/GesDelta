using GesDelta.Core.Models;

namespace GesDelta.Core.Interfaces;

public interface IDescriptionWriter
{
    Task<DescriptionWriteResult> ApplyAsync(
        long topicId,
        Change change,
        DescriptionDocument document,
        AnalyzerAttemptResult attempt,
        CriticResult verdict,
        CancellationToken ct);
}