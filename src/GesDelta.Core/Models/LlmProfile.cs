namespace GesDelta.Core.Models;

public sealed record LlmProfile(
    double Temperature,
    int MaxOutputTokens,
    int CallTimeoutSec);