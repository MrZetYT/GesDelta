namespace GesDelta.Core.Models;

public static class LlmTraceFactory
{
    public static LlmTrace Create(
        long runId,
        int attemptNumber,
        AnalyzerAttemptResult result,
        CriticResult? verdict,
        TimeSpan duration)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(runId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(
            attemptNumber);

        ArgumentNullException.ThrowIfNull(result);

        ArgumentOutOfRangeException.ThrowIfLessThan(
            duration, TimeSpan.Zero);

        return new LlmTrace(
            RunId: runId,
            ChangeId: result.EffectiveRequest.ChangeId,
            Attempt: attemptNumber,
            Model: result.Completion.ModelUsed,
            PromptVersion: result.PromptVersion,
            System: result.Request.System,
            User: result.Request.User,
            RawResponse: result.Completion.RawResponse,
            CleanedResponse: result.Completion.Text,
            CriticVerdict: verdict,
            Tokens: result.Completion.TokensUsed,
            DurationMs: (long)duration.TotalMilliseconds,
            FinishReason: result.Completion.FinishReason,
            CompletionOk: result.Completion.Ok,
            CompletionReason: result.Completion.Reason);
    }
}