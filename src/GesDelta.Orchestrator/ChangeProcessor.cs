using System.Diagnostics;
using GesDelta.Core.Enums;
using GesDelta.Core.Interfaces;
using GesDelta.Core.Models;
using GesDelta.Core.Options;
using GesDelta.Storage;
using GesDelta.Tools;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace GesDelta.Orchestrator;

// False means stop processing the queue, leaving the current Change Pending.
public sealed class ChangeProcessor(
    GesDeltaDbContext db,
    IAnalyzer analyzer,
    ICritic critic,
    IDescriptionWriter writer,
    ISignificanceJudge significanceJudge,
    LlmTraceStore traces,
    IOptions<LlmOrchestrationOptions> options,
    ILogger<ChangeProcessor> logger)
{
    public async Task<bool> ProcessAsync(RunContext context, long changeId, CancellationToken ct)
    {
        var change = await db.Changes.AsNoTracking()
            .Include(c => c.Material!).ThenInclude(m => m.Source!)
            .Include(c => c.NewSnapshot).Include(c => c.PrevSnapshot)
            .SingleAsync(c => c.Id == changeId && c.Material!.Source!.TopicId == context.TopicId, ct);
        if (change.Status != ChangeStatus.Pending)
            throw new InvalidOperationException("Only Pending Changes can be analyzed.");

        var input = new ChangeAnalysisInput(db, significanceJudge);
        var existing = await input.LoadExistingClaimsAsync(context.TopicId, context.Description, ct,
            context.AcceptedResults.SelectMany(r => r.NewClaims));
        var material = change.Material!;
        var updated = change.Kind == ChangeKind.Updated;
        var request = new AnalyzerRequest(change.Id, context.Description.Topic, change.Kind,
            new AnalyzerMaterial(material.Title, material.Url, material.PublishedAt),
            updated ? input.GetAddedText(change) : change.NewSnapshot!.CleanText,
            updated, context.Description.ToAnalyzerDescription(), existing, null);

        for (var number = 1; number <= 3; number++)
        {
            ct.ThrowIfCancellationRequested();
            if (options.Value.MaxTokensPerRun is int limit && context.TokensUsed >= limit)
            {
                logger.LogWarning("Run {RunId} reached its token budget", context.RunId);
                context.ReportProgress(RunStage.Analyzing, "Token budget reached; remaining changes stay Pending.", changeId);
                return false;
            }

            context.ReportProgress(RunStage.Analyzing, $"Change {changeId}: attempt {number}/3.", changeId, number);
            context.Stats.AnalyzerCalls++;
            var timer = Stopwatch.StartNew();
            var attempt = await analyzer.AnalyzeAsync(request, ct);
            context.AddTokens(attempt.Completion.TokensUsed);
            context.Stats.LlmModelUsed = attempt.Completion.ModelUsed;
            context.Stats.PromptVersion = attempt.PromptVersion;
            if (attempt.DescriptionOverLimit)
            {
                context.Stats.DescriptionOverLimit++;
                logger.LogWarning("Description exceeds configured limit for topic {TopicId}", context.TopicId);
            }

            var verdict = attempt.Completion.Ok || attempt.Completion.Reason is "length" or "empty"
                ? critic.Validate(attempt) : null;
            timer.Stop();
            logger.LogInformation("Run {RunId} Change {ChangeId} attempt {Attempt}: {Accepted}, reason {Reason}, tokens {Tokens}",
                context.RunId, changeId, number, verdict?.Ok, verdict?.Reason ?? attempt.Reason, attempt.Completion.TokensUsed);
            try
            {
                await traces.WriteAsync(LlmTraceFactory.Create(context.RunId, number, attempt, verdict, timer.Elapsed), ct);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "Unable to write LLM trace for Run {RunId}, Change {ChangeId}", context.RunId, changeId);
            }

            if (verdict is null)
            {
                context.ReportProgress(RunStage.Analyzing, "Model unavailable; remaining changes stay Pending.", changeId, number);
                return false;
            }
            context.ReportProgress(RunStage.Reviewing,
                verdict.Ok ? "Critic accepted the response." : "Critic rejected the response.", changeId, number);
            if (verdict.Ok)
            {
                var result = await writer.ApplyAsync(context.TopicId, change, context.Description, attempt, verdict, ct);
                if (!attempt.Response!.Relevant)
                {
                    await SetStatusAsync(changeId, ChangeStatus.Skipped, null, ct);
                    context.Stats.Skipped++;
                }
                else
                    context.Accept(result);
                return true;
            }
            if (number == 3)
            {
                await SetStatusAsync(changeId, ChangeStatus.Failed, verdict.Reason ?? "critic_rejected", ct);
                context.Stats.AnalysisFailed++;
                return true;
            }
            request = request with { Feedback = new AnalyzerFeedback(number + 1,
                verdict.Reason ?? "critic_rejected", verdict.RetryHint ?? "Correct the response.") };
        }
        throw new InvalidOperationException("Unreachable retry state.");
    }

    private async Task SetStatusAsync(long id, ChangeStatus status, string? error, CancellationToken ct)
    {
        var count = await db.Changes.Where(c => c.Id == id && c.Status == ChangeStatus.Pending)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.Status, status)
                .SetProperty(c => c.Error, error), ct);
        if (count != 1)
            throw new InvalidOperationException("Change is no longer Pending.");
    }
}
