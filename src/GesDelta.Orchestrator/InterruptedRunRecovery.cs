using GesDelta.Core.Enums;
using GesDelta.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace GesDelta.Orchestrator;

public sealed class InterruptedRunRecovery(GesDeltaDbContext db, TimeProvider time,
    ILogger<InterruptedRunRecovery>? logger = null)
{
    public Task<int> RecoverAsync(CancellationToken ct) => RecoverCoreAsync(null, ct);

    public Task<int> RecoverAsync(long topicId, CancellationToken ct) => RecoverCoreAsync(topicId, ct);

    private async Task<int> RecoverCoreAsync(long? topicId, CancellationToken ct)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var count = await db.Runs.Where(r => r.Status == RunStatus.Running && (topicId == null || r.TopicId == topicId))
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, RunStatus.Failed)
                .SetProperty(r => r.Error, "interrupted")
                .SetProperty(r => r.FinishedAt, now), ct);
        logger?.LogInformation("Recovered {Count} interrupted Runs", count);
        return count;
    }
}
