namespace GesDelta.Core.Models;

public sealed record LlmResult(
    bool Ok,
    string? Text,
    string? Reason,
    int TokensUsed,
    string ModelUsed,
    string? RawResponse = null,
    string? FinishReason = null);