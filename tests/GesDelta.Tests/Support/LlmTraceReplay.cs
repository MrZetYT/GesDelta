using System.Text.Json;
using GesDelta.Core.Interfaces;
using GesDelta.Core.Models;
using GesDelta.Tools;

namespace GesDelta.Tests.Support;

public sealed class LlmTraceReplay(
    ICritic critic,
    Func<string, string> cleanResponse)
{
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web);

    public LlmReplayResult Offline(LlmTrace trace)
    {
        ArgumentNullException.ThrowIfNull(trace);

        if (trace.CompletionOk &&
            trace.RawResponse is null)
        {
            throw new InvalidOperationException(
                "Raw response is unavailable for offline replay.");
        }

        var cleaned = trace.RawResponse is not null
            ? cleanResponse(trace.RawResponse)
            : null;

        var completion = new LlmResult(
            Ok: trace.CompletionOk,
            Text: cleaned,
            Reason: trace.CompletionReason,
            TokensUsed: trace.Tokens,
            ModelUsed: trace.Model,
            RawResponse: trace.RawResponse,
            FinishReason: trace.FinishReason);

        var request = CreateLlmRequest(
            trace,
            new LlmProfile(0.2, 2000, 120));

        return Evaluate(trace, request, completion);
    }

    public async Task<LlmReplayResult> LiveAsync(
        LlmTrace trace,
        ILlmClient client,
        LlmProfile profile,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(trace);
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(profile);

        var request = CreateLlmRequest(trace, profile);

        var completion = await client.CompleteAsync(
            request, ct);

        return Evaluate(trace, request, completion);
    }

    private LlmReplayResult Evaluate(
        LlmTrace trace,
        LlmRequest llmRequest,
        LlmResult completion)
    {
        var effectiveRequest = ReadAnalyzerRequest(trace.User);

        if (effectiveRequest.ChangeId != trace.ChangeId)
        {
            throw new FormatException(
                "Trace ChangeId does not match Analyzer input.");
        }

        var parsed = completion.Ok
            ? AnalyzerResponseParser.Parse(completion.Text)
            : null;

        var attempt = new AnalyzerAttemptResult(
            EffectiveRequest: effectiveRequest,
            Request: llmRequest,
            Completion: completion,
            Parsed: parsed,
            PromptVersion: trace.PromptVersion,
            TextTruncated: trace.User.StartsWith(
                "Analyze the input below. Material text truncated.",
                StringComparison.Ordinal),
            DescriptionOverLimit: false);

        var shouldValidate =
            completion.Ok ||
            completion.Reason is "length" or "empty";

        var verdict = shouldValidate
            ? critic.Validate(attempt)
            : null;

        return new LlmReplayResult(
            attempt,
            trace.CriticVerdict,
            verdict);
    }

    private static LlmRequest CreateLlmRequest(
        LlmTrace trace,
        LlmProfile profile) =>
        new(
            System: trace.System,
            User: trace.User,
            JsonSchema: AnalyzerJsonSchema.Value,
            Profile: profile);

    private static AnalyzerRequest ReadAnalyzerRequest(
        string user)
    {
        var start = user.IndexOf('{');

        if (start < 0)
        {
            throw new FormatException(
                "Analyzer input JSON is missing from the trace.");
        }

        var request = JsonSerializer
            .Deserialize<AnalyzerRequest>(
                user[start..],
                JsonOptions);

        return request ?? throw new FormatException(
            "Analyzer input JSON is empty.");
    }
}

public sealed record LlmReplayResult(
    AnalyzerAttemptResult Attempt,
    CriticResult? OriginalVerdict,
    CriticResult? CurrentVerdict);