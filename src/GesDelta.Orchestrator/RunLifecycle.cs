using GesDelta.Core.Enums;
using GesDelta.Core.Models;
using GesDelta.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace GesDelta.Orchestrator;

public sealed class RunLifecycle(
    GesDeltaDbContext db,
    TimeProvider time,
    ILogger<RunLifecycle>? logger = null)
{
    public async Task<long?> TryStartAsync(long topicId, RunTrigger trigger, CancellationToken ct)
    {
        if (!await db.Topics.AnyAsync(t => t.Id == topicId, ct))
            throw new ArgumentException($"Topic {topicId} not found", nameof(topicId));

        if (await db.Runs.AnyAsync(r => r.TopicId == topicId &&
                                       r.Status == RunStatus.Running, ct))
            return null;

        if (db.ChangeTracker.HasChanges())
            throw new InvalidOperationException("Starting a Run requires a clean DbContext.");

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var run = new Run
        {
            TopicId = topicId,
            Trigger = trigger,
            Status = RunStatus.Pending,
            StartedAt = time.GetUtcNow().UtcDateTime
        };

        try
        {
            db.Runs.Add(run);
            await db.SaveChangesAsync(ct);
            run.Status = RunStatus.Running;
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return run.Id;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException pg &&
            pg.SqlState == PostgresErrorCodes.UniqueViolation &&
            pg.ConstraintName == "ix_runs_topic_id")
        {
            return null;
        }
        finally
        {
            db.Entry(run).State = EntityState.Detached;
        }
    }

    public Task<int> CountPendingAsync(long topicId, CancellationToken ct) =>
        db.Changes.CountAsync(c => c.Status == ChangeStatus.Pending &&
                                   c.Material!.Source!.TopicId == topicId, ct);

    public async Task<bool> FinishAsync(
        RunContext context, RunStatus status, string? error, CancellationToken ct)
    {
        if (status is not (RunStatus.Succeeded or RunStatus.NoChanges or RunStatus.Failed))
            throw new ArgumentOutOfRangeException(nameof(status));

        var now = time.GetUtcNow().UtcDateTime;
        var statsJson = context.Stats.ToJson();
        var updated = await db.Runs
            .Where(r => r.Id == context.RunId && r.TopicId == context.TopicId &&
                        r.Status == RunStatus.Running)
            .ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Status, status)
                .SetProperty(r => r.Error, error)
                .SetProperty(r => r.FinishedAt, now)
                .SetProperty(r => r.TokensUsed, context.TokensUsed)
                .SetProperty(r => r.Stats, statsJson), ct);

        return updated == 1;
    }

    public async Task TryFailAsync(RunContext context, string error)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            db.ChangeTracker.Clear();
            context.Stats.Pending = await CountPendingAsync(context.TopicId, timeout.Token);
            await FinishAsync(context, RunStatus.Failed, error, timeout.Token);
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "Unable to close failed Run {RunId}", context.RunId);
        }
    }
}
