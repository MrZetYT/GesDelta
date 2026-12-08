namespace GesDelta.Core.Models;

public sealed record QaTrace(Guid QaId, string Question, IReadOnlyList<QaTraceCall> Calls);

public sealed record QaTraceCall(
    int Step, int Attempt, string Model, int PromptVersion,
    string System, string User, string? RawResponse, string CleanedResponse,
    QaParseStatus ValidationStatus, string? ValidationReason,
    int Tokens, long DurationMs, string? FinishReason,
    bool CompletionOk, string? CompletionReason);
