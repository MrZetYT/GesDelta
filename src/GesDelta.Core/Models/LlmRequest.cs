namespace GesDelta.Core.Models;

public sealed record LlmRequest(
    string System,
    string User,
    string? JsonSchema,
    LlmProfile Profile);