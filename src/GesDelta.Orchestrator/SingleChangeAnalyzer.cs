using System.Diagnostics;
using System.Text.Json;
using GesDelta.Core;
using GesDelta.Core.Enums;
using GesDelta.Core.Interfaces;
using GesDelta.Core.Models;
using GesDelta.Storage;
using GesDelta.Tools;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace GesDelta.Orchestrator;

public sealed class SingleChangeAnalyzer(
    GesDeltaDbContext db,
    DescriptionReader reader,
    IAnalyzer analyzer,
    ICritic critic,
    IDescriptionWriter writer,
    DescriptionCommitter committer,
    ISignificanceJudge significanceJudge,
    LlmTraceStore traces,
    TimeProvider time,
    ILogger<SingleChangeAnalyzer> logger)
{
    public async Task<SingleAnalysisResult> AnalyzeAsync(
        long changeId,
        CancellationToken ct)
    {
        var change = await db.Changes
            .AsNoTracking()
            .Include(c => c.Material!)
                .ThenInclude(m => m.Source!)
                    .ThenInclude(s => s.Topic)
            .Include(c => c.NewSnapshot)
            .Include(c => c.PrevSnapshot)
            .SingleOrDefaultAsync(c => c.Id == changeId, ct)
            ?? throw new ArgumentException(
                $"Change {changeId} not found.");

        if (change.Status != ChangeStatus.Pending)
        {
            throw new InvalidOperationException(
                "Only Pending changes can be analyzed.");
        }

        var material = change.Material!;
        var topic = material.Source!.Topic!;
        var topicId = topic.Id;

        if (await db.Runs.AnyAsync(
                r => r.TopicId == topicId &&
                     r.Status == RunStatus.Running,
                ct))
        {
            throw new InvalidOperationException(
                "The topic already has an active Run.");
        }

        var current = await reader.ReadAsync(topicId, ct);

        var existingClaims = await LoadExistingClaimsAsync(
            topicId,
            current.Document,
            ct);

        var text = change.NewSnapshot!.CleanText;
        var textIsFragment = false;

        if (change.Kind == ChangeKind.Updated)
        {
            text = GetAddedText(change);
            textIsFragment = true;
        }

        var request = new AnalyzerRequest(
            ChangeId: change.Id,
            Topic: topic.Name,
            Kind: change.Kind,
            Material: new AnalyzerMaterial(
                material.Title,
                material.Url,
                material.PublishedAt),
            Text: text,
            TextIsFragment: textIsFragment,
            Description: current.Document.ToAnalyzerDescription(),
            ExistingClaims: existingClaims,
            Feedback: null);

        var run = new Run
        {
            TopicId = topicId,
            Trigger = RunTrigger.Manual,
            Status = RunStatus.Running,
            StartedAt = time.GetUtcNow().UtcDateTime
        };

        db.Runs.Add(run);
        await db.SaveChangesAsync(ct);

        var tokensUsed = 0;

        try
        {
            var stopwatch = Stopwatch.StartNew();

            var attempt = await analyzer.AnalyzeAsync(
                request, ct);

            tokensUsed = attempt.Completion.TokensUsed;

            CriticResult? verdict = null;

            if (attempt.Completion.Ok ||
                attempt.Completion.Reason is "length" or "empty")
            {
                verdict = critic.Validate(attempt);
            }

            stopwatch.Stop();

            if (attempt.DescriptionOverLimit)
            {
                logger.LogWarning(
                    "Description exceeds configured limit for topic {TopicId}",
                    topicId);
            }

            await WriteTraceAsync(
                LlmTraceFactory.Create(
                    run.Id,
                    1,
                    attempt,
                    verdict,
                    stopwatch.Elapsed),
                ct);

            if (verdict is null)
            {
                var reason = attempt.Reason ?? "llm_failed";

                await FinishFailedAsync(
                    run.Id, reason, tokensUsed, ct);

                return new SingleAnalysisResult(
                    run.Id,
                    changeId,
                    ChangeStatus.Pending,
                    null,
                    reason);
            }

            if (!verdict.Ok)
            {
                await db.Changes
                    .Where(c => c.Id == changeId)
                    .ExecuteUpdateAsync(
                        setters => setters
                            .SetProperty(c => c.Status, ChangeStatus.Failed)
                            .SetProperty(c => c.Error, verdict.Reason),
                        ct);

                await FinishFailedAsync(
                    run.Id,
                    "critic_rejected",
                    tokensUsed,
                    ct);

                return new SingleAnalysisResult(
                    run.Id,
                    changeId,
                    ChangeStatus.Failed,
                    null,
                    verdict.Reason);
            }

            var result = await writer.ApplyAsync(
                topicId,
                change,
                current.Document,
                attempt,
                verdict,
                ct);

            var stats = JsonSerializer.Serialize(new
            {
                analyzerCalls = 1,
                done = result.DescriptionChanged ? 1 : 0,
                skipped = result.TargetStatus == ChangeStatus.Skipped ? 1 : 0,
                confirmOnly = result.ConfirmOnly ? 1 : 0,
                descriptionOverLimit = attempt.DescriptionOverLimit ? 1 : 0
            });

            if (!attempt.Response!.Relevant)
            {
                await db.Changes
                    .Where(c => c.Id == changeId)
                    .ExecuteUpdateAsync(
                        setters => setters
                            .SetProperty(c => c.Status, ChangeStatus.Skipped)
                            .SetProperty(c => c.Error, (string?)null),
                        ct);

                await committer.CommitAsync(
                    run.Id,
                    current.VersionNo,
                    [],
                    stats,
                    tokensUsed,
                    ct);

                return new SingleAnalysisResult(
                    run.Id,
                    changeId,
                    ChangeStatus.Skipped,
                    null,
                    null);
            }

            var version = await committer.CommitAsync(
                run.Id,
                current.VersionNo,
                [result],
                stats,
                tokensUsed,
                ct);

            return new SingleAnalysisResult(
                run.Id,
                changeId,
                result.TargetStatus,
                version?.VersionNo,
                null);
        }
        catch (OperationCanceledException)
            when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            db.ChangeTracker.Clear();

            using var timeout = new CancellationTokenSource(
                TimeSpan.FromSeconds(10));

            try
            {
                await FinishFailedAsync(
                    run.Id,
                    "analysis_failed",
                    tokensUsed,
                    timeout.Token);
            }
            catch (Exception)
            {
                logger.LogError(
                    "Unable to finalize failed Run {RunId}",
                    run.Id);
            }

            throw;
        }
    }

    private async Task<IReadOnlyList<AnalyzerExistingClaim>>
        LoadExistingClaimsAsync(
            long topicId,
            DescriptionDocument document,
            CancellationToken ct)
    {
        var claims = await db.Claims
            .AsNoTracking()
            .Where(c => c.TopicId == topicId)
            .ToListAsync(ct);

        var sectionByClaim = new Dictionary<long, string>();

        foreach (var section in document.Sections)
        {
            foreach (var id in ClaimMarkers.ExtractIds(section.Text))
            {
                sectionByClaim.TryAdd(id, section.SectionId);
            }
        }

        var existingIds = claims
            .Select(c => c.Id)
            .ToHashSet();

        if (sectionByClaim.Keys.Any(
                id => !existingIds.Contains(id)))
        {
            throw new InvalidOperationException(
                "Description contains an unknown Claim marker.");
        }

        return claims.Select(claim =>
        {
            if (!sectionByClaim.TryGetValue(
                    claim.Id, out var sectionId))
            {
                throw new InvalidOperationException(
                    $"Claim {claim.Id} is missing from Description.");
            }

            return new AnalyzerExistingClaim(
                claim.Id,
                sectionId,
                claim.Text);
        }).ToArray();
    }

    private string GetAddedText(Change change)
    {
        if (change.PrevSnapshot is null)
        {
            throw new InvalidOperationException(
                "Updated Change has no previous Snapshot.");
        }

        var previous = change.PrevSnapshot.CleanText;
        var current = change.NewSnapshot!.CleanText;

        var result = significanceJudge.Evaluate(previous, current);

        return string.Join("\n\n", result.AddedFragments);
    }

    private async Task WriteTraceAsync(
        LlmTrace trace,
        CancellationToken ct)
    {
        try
        {
            await traces.WriteAsync(trace, ct);
        }
        catch (Exception ex)
            when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(
                "Unable to write LLM trace for Run {RunId}, Change {ChangeId}",
                trace.RunId,
                trace.ChangeId);
        }
    }

    private async Task FinishFailedAsync(
        long runId,
        string reason,
        int tokensUsed,
        CancellationToken ct)
    {
        var now = time.GetUtcNow().UtcDateTime;

        await db.Runs
            .Where(r => r.Id == runId &&
                        r.Status == RunStatus.Running)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(r => r.Status, RunStatus.Failed)
                    .SetProperty(r => r.Error, reason)
                    .SetProperty(r => r.TokensUsed, tokensUsed)
                    .SetProperty(r => r.FinishedAt, now),
                ct);
    }
}

public sealed record SingleAnalysisResult(
    long RunId,
    long ChangeId,
    ChangeStatus Status,
    int? VersionNo,
    string? Error);