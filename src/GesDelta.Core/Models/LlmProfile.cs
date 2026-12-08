namespace GesDelta.Core.Models;

public sealed record LlmProfile(
    double Temperature,
    int MaxOutputTokens,
    int CallTimeoutSec)
{
    // Null preserves the orchestration defaults; empty disables retries.
    public int[]? NetworkPausesSec { get; init; }
    public int[]? RateLimitPausesSec { get; init; }
}
