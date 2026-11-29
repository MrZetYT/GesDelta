namespace GesDelta.Core.Models;

public sealed record CriticResult(
    bool Ok,
    string? Reason,
    string? RetryHint)
{
    public static CriticResult Accepted { get; } =
        new(true, null, null);

    public static CriticResult Rejected(
        string reason,
        string retryHint) =>
        new(false, reason, retryHint);
}