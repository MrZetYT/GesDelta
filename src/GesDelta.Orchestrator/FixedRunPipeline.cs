using GesDelta.Core.Enums;
using GesDelta.Core.Interfaces;
using GesDelta.Core.Models;
using GesDelta.Core.Options;
using GesDelta.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace GesDelta.Orchestrator;

public sealed class FixedRunPipeline(
    GesDeltaDbContext db,
    RunLifecycle lifecycle,
    DescriptionReader reader,
    CollectRunner collector,
    ChangeProcessor processor,
    DescriptionCommitter committer,
    IOptions<RunOptions> options,
    TimeProvider time,
    ILogger<FixedRunPipeline> logger) : IRunPipeline
{
    public async Task<RunResult> ExecuteAsync(RunContext context, CancellationToken ct)
    {
        if (!await db.Runs.AnyAsync(r => r.Id == context.RunId && r.TopicId == context.TopicId &&
                r.Trigger == context.Trigger && r.Status == RunStatus.Running, ct))
            throw new InvalidOperationException("Pipeline requires an acquired Running Run.");

        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(options.Value.TimeoutMin), time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        var token = linked.Token;
        var error = "description_unreadable";
        var stagedStats = false;
        try
        {
            context.ReportProgress(RunStage.LoadingDescription, "Loading current description.");
            var current = await reader.ReadAsync(context.TopicId, token);
            context.InitializeDescription(current.Document, current.VersionNo);
            error = "pipeline_failed";
            context.ReportProgress(RunStage.LoadingPending, "Loading pending changes.");
            var pending = await db.Changes.AsNoTracking()
                .Where(c => c.Status == ChangeStatus.Pending && c.Material!.Source!.TopicId == context.TopicId)
                .OrderBy(c => c.Id).Select(c => c.Id).ToListAsync(token);
            foreach (var id in pending)
                context.EnqueueChange(id);

            context.ReportProgress(RunStage.LoadingPending, $"Pending changes: {pending.Count}.");
            var report = await collector.CollectIntoRunAsync(context, token);
            // Detector has persisted its work. Discard tracked Pending entities
            // before analysis uses ExecuteUpdate for terminal Change statuses.
            db.ChangeTracker.Clear();
            if (context.QueueCount == 0)
            {
                var allFailed = report.Sources.Count > 0 && report.Sources.All(s => !s.FetchOk);
                context.Stats.Pending = await lifecycle.CountPendingAsync(context.TopicId, token);
                var status = allFailed ? RunStatus.Failed : RunStatus.NoChanges;
                var reason = allFailed ? "all sources failed" : null;
                await FinishAsync(context, status, reason, token);
                return Result(context, status, reason);
            }

            while (context.TryDequeueChange(out var id))
            {
                if (!await processor.ProcessAsync(context, id, token))
                    break;
            }

            token.ThrowIfCancellationRequested();
            context.Stats.Pending = await lifecycle.CountPendingAsync(context.TopicId, token)
                - context.AcceptedResults.Count;
            if (context.AcceptedResults.Count == 0)
            {
                await FinishAsync(context, RunStatus.Succeeded, null, token);
                return Result(context, RunStatus.Succeeded);
            }

            context.Stats.Done = context.AcceptedResults.Count(r => r.DescriptionChanged);
            context.Stats.ConfirmOnly = context.AcceptedResults.Count(r => r.ConfirmOnly);
            context.Stats.Skipped += context.Stats.ConfirmOnly;
            stagedStats = true;
            error = "description_commit_failed";
            context.ReportProgress(RunStage.Committing, $"Committing {context.AcceptedResults.Count} accepted changes.");
            var version = await committer.CommitAsync(context.RunId, context.ExpectedVersionNo,
                context.AcceptedResults, context.Stats.ToJson(), context.TokensUsed, token,
                markFailedOnError: false);
            return Result(context, RunStatus.Succeeded, versionNo: version?.VersionNo);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Application shutdown: leave Running for startup recovery (07, section 4).
            db.ChangeTracker.Clear();
            throw;
        }
        catch (Exception ex)
        {
            if (stagedStats)
            {
                context.Stats.Skipped -= context.Stats.ConfirmOnly;
                context.Stats.ConfirmOnly = 0;
                context.Stats.Done = 0;
            }
            if (timeout.IsCancellationRequested)
                error = "timeout";
            logger.LogError(ex, "Run {RunId} failed: {Reason}", context.RunId, error);
            await lifecycle.TryFailAsync(context, error);
            return Result(context, RunStatus.Failed, error);
        }
    }

    private async Task FinishAsync(RunContext context, RunStatus status, string? error, CancellationToken ct)
    {
        if (!await lifecycle.FinishAsync(context, status, error, ct))
            throw new InvalidOperationException("Run is no longer Running.");
        logger.LogInformation("Run {RunId} finished: {Status}", context.RunId, status);
    }

    private static RunResult Result(RunContext context, RunStatus status, string? error = null, int? versionNo = null) =>
        new(context.RunId, status, context.Stats, context.TokensUsed, versionNo, error);
}
