using System.Diagnostics;
using System.Text.Json;
using GesDelta.Core.Interfaces;
using GesDelta.Core.Models;
using Microsoft.Extensions.Logging;
using System.Text.Encodings.Web;

namespace GesDelta.Agents;

public sealed class QaQuestionParser(
    ILlmClient llm, IQaOutputContract contract, IQaTraceStore traces,
    LlmProfile profile, int maxTerms, TimeProvider time,
    ILogger<QaQuestionParser> logger) : IQaQuestionParser
{
    private static readonly JsonSerializerOptions PromptJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    public async Task<QaParseResult> ParseAsync(string question, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(question);
        ct.ThrowIfCancellationRequested();
        var qaId = Guid.NewGuid();
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        var calls = new List<QaTraceCall>();
        var tokens = 0;
        string? feedback = null;
        QaParseResult result = new(QaParseStatus.Invalid, null, "Invalid question.");
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            var user = JsonSerializer.Serialize(
                new { question, today, feedback },
                PromptJsonOptions);
            var request = new LlmRequest(QaParsePrompt.Text, user, contract.JsonSchema, profile);
            var timer = Stopwatch.StartNew();
            var completion = await llm.CompleteAsync(request, ct);
            ct.ThrowIfCancellationRequested();
            tokens += completion.TokensUsed;
            var cleaned = contract.Clean(completion.Text ?? completion.RawResponse);
            result = completion.Ok
                ? contract.Parse(cleaned, today, maxTerms)
                : completion.Reason is "length" or "empty"
                    ? new(QaParseStatus.Invalid, null, completion.Reason == "length" ? "Response truncated; return shorter JSON." : "Empty response; return JSON.")
                    : new(QaParseStatus.ModelUnavailable, null, completion.Reason);
            calls.Add(new(1, attempt, completion.ModelUsed, QaParsePrompt.Version,
                request.System, request.User, completion.RawResponse ?? completion.Text, cleaned,
                result.Status, result.Reason, completion.TokensUsed, timer.ElapsedMilliseconds,
                completion.FinishReason, completion.Ok, completion.Reason));
            logger.LogInformation("QA parse {QaId}: attempt={Attempt}, promptVersion={Version}, model={Model}, status={Status}, type={Type}, period={Period}, terms={TermCount}, tokens={Tokens}, durationMs={Duration}",
                qaId, attempt, QaParsePrompt.Version, completion.ModelUsed, result.Status,
                result.Question?.Type, result.Question?.Period, result.Question?.Terms.Count ?? 0,
                completion.TokensUsed, timer.ElapsedMilliseconds);
            // Persist after each completed attempt so cancellation during retry does not lose it.
            try
            {
                await traces.WriteQaAsync(new(qaId, question, calls.ToArray()), ct);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning("Unable to write QA trace {QaId}.", qaId);
            }
            if (result.Status != QaParseStatus.Invalid) break;
            feedback = result.Reason;
        }
        return result with { TokensUsed = tokens, QaId = qaId };
    }
}
