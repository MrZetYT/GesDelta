namespace GesDelta.Core.Models;

public sealed record AnalyzerAttemptResult(
    AnalyzerRequest EffectiveRequest,
    LlmRequest Request,
    LlmResult Completion,
    AnalyzerParseResult? Parsed,
    int PromptVersion,
    bool TextTruncated,
    bool DescriptionOverLimit)
{
    public bool IsSuccess =>
        Completion.Ok && Parsed?.IsSuccess == true;

    public AnalyzerResponse? Response =>
        Parsed?.Response;

    public string? Reason =>
        Completion.Ok
            ? Parsed?.Rejection?.Reason ?? Parsed?.Error
            : Completion.Reason;

    public string? RetryHint =>
        Completion.Reason == "length"
            ? "The response was truncated. Produce a shorter JSON response."
            : Parsed?.Rejection?.RetryHint
              ?? (Parsed?.Error is not null
                  ? "Return valid JSON matching the output schema."
                  : null);
}