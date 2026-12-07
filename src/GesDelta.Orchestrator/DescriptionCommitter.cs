using GesDelta.Core.Enums;
using GesDelta.Core.Models;
using GesDelta.Storage;
using GesDelta.Tools;
using Microsoft.EntityFrameworkCore;

namespace GesDelta.Orchestrator;

public sealed class DescriptionCommitter(
    GesDeltaDbContext db,
    DescriptionFileStore files,
    TimeProvider time)
{
    public async Task<DocumentVersion?> CommitAsync(
        long runId,
        int expectedVersionNo,
        IReadOnlyList<DescriptionWriteResult> results,
        string statsJson,
        int tokensUsed,
        CancellationToken ct,
        bool markFailedOnError = true)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(runId);
        ArgumentOutOfRangeException.ThrowIfNegative(expectedVersionNo);
        ArgumentOutOfRangeException.ThrowIfNegative(tokensUsed);
        ArgumentNullException.ThrowIfNull(results);
        ArgumentException.ThrowIfNullOrWhiteSpace(statsJson);

        if (db.ChangeTracker.HasChanges())
        {
            throw new InvalidOperationException(
                "Commit requires a clean DbContext.");
        }

        var run = await db.Runs.SingleAsync(
            r => r.Id == runId, ct);

        if (run.Status != RunStatus.Running)
        {
            throw new InvalidOperationException(
                "Only a Running run can be committed.");
        }

        try
        {
            return await CommitCoreAsync(
                run,
                expectedVersionNo,
                results,
                statsJson,
                tokensUsed,
                ct);
        }
        catch (OperationCanceledException)
            when (ct.IsCancellationRequested)
        {
            db.ChangeTracker.Clear();

            throw;
        }
        catch (Exception)
        {
            db.ChangeTracker.Clear();

            if (markFailedOnError)
                await TryMarkFailedAsync(runId, tokensUsed);

            throw;
        }
    }

    private async Task<DocumentVersion?> CommitCoreAsync(
        Run run,
        int expectedVersionNo,
        IReadOnlyList<DescriptionWriteResult> results,
        string statsJson,
        int tokensUsed,
        CancellationToken ct)
    {
        var document = await db.Documents.SingleAsync(
            d => d.TopicId == run.TopicId &&
                 d.Kind == DocumentKind.Description,
            ct);

        var currentVersionNo = await db.DocumentVersions
            .Where(v => v.DocumentId == document.Id)
            .MaxAsync(v => (int?)v.VersionNo, ct) ?? 0;

        if (currentVersionNo != expectedVersionNo)
        {
            throw new InvalidOperationException(
                "Description version changed during analysis.");
        }

        var changeIds = results
            .Select(r => r.ChangeId)
            .ToArray();

        if (changeIds.Distinct().Count() != changeIds.Length)
        {
            throw new InvalidOperationException(
                "Duplicate Change results.");
        }

        var changes = await db.Changes
            .Where(c =>
                changeIds.Contains(c.Id) &&
                c.Material!.Source!.TopicId == run.TopicId)
            .ToDictionaryAsync(c => c.Id, ct);

        var knownClaimIds = (await db.Claims
                .Where(c => c.TopicId == run.TopicId)
                .Select(c => c.Id)
                .ToListAsync(ct))
            .ToHashSet();

        foreach (var result in results)
        {
            ValidateResult(
                result, changes, knownClaimIds, run.TopicId);
        }

        var finalDocument = results.LastOrDefault()?.Document;

        var descriptionChanged = results.Any(
            r => r.DescriptionChanged);

        DocumentVersion? version = null;

        if (descriptionChanged)
        {
            if (finalDocument is null)
            {
                throw new InvalidOperationException(
                    "Final Description is missing.");
            }

            ValidateFinalDescription(
                finalDocument, knownClaimIds);

            var nextVersionNo = checked(currentVersionNo + 1);

            var file = await files.WriteAsync(
                run.TopicId,
                nextVersionNo,
                finalDocument,
                ct);

            version = new DocumentVersion
            {
                DocumentId = document.Id,
                VersionNo = nextVersionNo,
                FilePath = file.FilePath,
                FileHash = file.FileHash,
                RunId = run.Id,
                CreatedAt = time.GetUtcNow().UtcDateTime
            };
        }

        await using var transaction =
            await db.Database.BeginTransactionAsync(ct);

        var now = time.GetUtcNow().UtcDateTime;

        foreach (var result in results)
        {
            db.Claims.AddRange(result.NewClaims);
            db.ClaimEvidences.AddRange(result.NewEvidence);

            var change = changes[result.ChangeId];

            change.Status = result.TargetStatus;
            change.Summary = result.Summary;
            change.Error = null;

            change.DoneAt = result.TargetStatus == ChangeStatus.Done
                ? now
                : null;
        }

        if (version is not null)
        {
            version.CreatedAt = now;

            db.DocumentVersions.Add(version);
        }

        run.Status = RunStatus.Succeeded;
        run.Stats = statsJson;
        run.FinishedAt = now;
        run.TokensUsed = tokensUsed;
        run.Error = null;

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        return version;
    }

    private static void ValidateResult(
        DescriptionWriteResult result,
        IReadOnlyDictionary<long, Change> changes,
        HashSet<long> knownClaimIds,
        long topicId)
    {
        if (!changes.TryGetValue(result.ChangeId, out var change) ||
            change.Status != ChangeStatus.Pending)
        {
            throw new InvalidOperationException(
                $"Change {result.ChangeId} is not Pending " +
                "or belongs to another topic.");
        }

        if (result.DescriptionChanged)
        {
            if (result.TargetStatus != ChangeStatus.Done ||
                result.ConfirmOnly)
            {
                throw new InvalidOperationException(
                    "Invalid Description change result.");
            }
        }
        else if (result.TargetStatus != ChangeStatus.Skipped ||
                 !result.ConfirmOnly ||
                 result.NewClaims.Count != 0 ||
                 result.NewEvidence.Count == 0)
        {
            throw new InvalidOperationException(
                "Only confirms-only results can be committed " +
                "without modifying Description.");
        }

        foreach (var claim in result.NewClaims)
        {
            if (claim.TopicId != topicId ||
                claim.CreatedByChangeId != change.Id ||
                claim.Id <= 0 ||
                !knownClaimIds.Add(claim.Id))
            {
                throw new InvalidOperationException(
                    $"Invalid new Claim: {claim.Id}");
            }
        }

        foreach (var evidence in result.NewEvidence)
        {
            if (evidence.SnapshotId != change.NewSnapshotId ||
                !knownClaimIds.Contains(evidence.ClaimId))
            {
                throw new InvalidOperationException(
                    "Evidence references an unknown Claim " +
                    "or an incorrect Snapshot.");
            }
        }

        foreach (var claim in result.NewClaims)
        {
            if (!result.NewEvidence.Any(
                    e => e.ClaimId == claim.Id))
            {
                throw new InvalidOperationException(
                    $"Claim {claim.Id} has no Evidence.");
            }
        }
    }

    private static void ValidateFinalDescription(
        DescriptionDocument document,
        HashSet<long> knownClaimIds)
    {
        foreach (var id in document.GetClaimIds())
        {
            if (!knownClaimIds.Contains(id))
            {
                throw new InvalidOperationException(
                    $"Unknown Claim marker: {id}");
            }
        }

        foreach (var section in document.Sections)
        {
            if (Core.ClaimMarkers.ContainsLocalMarker(section.Text))
            {
                throw new InvalidOperationException(
                    "Unresolved local Claim marker.");
            }
        }
    }

    private async Task TryMarkFailedAsync(
        long runId,
        int tokensUsed)
    {
        using var timeout = new CancellationTokenSource(
            TimeSpan.FromSeconds(10));

        try
        {
            var now = time.GetUtcNow().UtcDateTime;

            await db.Runs
                .Where(r => r.Id == runId &&
                            r.Status == RunStatus.Running)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(r => r.Status, RunStatus.Failed)
                        .SetProperty(r => r.Error,
                            "description_commit_failed")
                        .SetProperty(r => r.FinishedAt, now)
                        .SetProperty(r => r.TokensUsed, tokensUsed),
                    timeout.Token);
        }
        catch (Exception)
        {
            // Не скрываем первоначальную ошибку коммита.
            // Если БД недоступна, Run остаётся Running.
            // Startup recovery обработает его как interrupted.
        }
    }
}
