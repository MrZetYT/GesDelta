using GesDelta.Core.Enums;
using GesDelta.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace GesDelta.Orchestrator;

public sealed class InterruptedRunRecovery(GesDeltaDbContext db, TimeProvider time,
    ILogger<InterruptedRunRecovery>? logger = null)
{
    public async Task<int> RecoverAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var count = await db.Runs.Where(r => r.Status == RunStatus.Running)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, RunStatus.Failed)
                .SetProperty(r => r.Error, "interrupted")
                .SetProperty(r => r.FinishedAt, now), ct);
        logger?.LogInformation("Recovered {Count} interrupted Runs", count);
        return count;
    }
}
