namespace GesDelta.Core.Models;

public sealed record LlmTrace(
    long RunId,
    long ChangeId,
    int Attempt,
    string Model,
    int PromptVersion,
    string System,
    string User,
    string? RawResponse,
    string? CleanedResponse,
    CriticResult? CriticVerdict,
    int Tokens,
    long DurationMs,
    string? FinishReason,
    bool CompletionOk,
    string? CompletionReason);