namespace GesDelta.Core.Models;

public sealed record LlmResult(
    bool Ok,
    string? Text,
    string? Reason,
    int TokensUsed,
    string ModelUsed)
{
    public string? RawText { get; init; }
}