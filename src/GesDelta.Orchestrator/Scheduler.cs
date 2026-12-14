using GesDelta.Core.Enums;
using GesDelta.Core.Interfaces;
using GesDelta.Storage;
using Microsoft.EntityFrameworkCore;

namespace GesDelta.Orchestrator;

public sealed class Scheduler(GesDeltaDbContext db, TimeProvider time) : IScheduler
{
    public async Task<IReadOnlyList<long>> GetDueTopicsAsync(CancellationToken ct)
    {
        var topics = await db.Topics.AsNoTracking().OrderBy(t => t.Id)
            .Select(t => new
            {
                t.Id, t.Enabled, t.CheckInterval,
                Running = db.Runs.Any(r => r.TopicId == t.Id && r.Status == RunStatus.Running),
                LastStartedAt = db.Runs.Where(r => r.TopicId == t.Id && r.Status != RunStatus.Running)
                    .Max(r => (DateTime?)r.StartedAt)
            }).ToListAsync(ct);
        var now = time.GetUtcNow().UtcDateTime;
        return topics.Where(t => SchedulePolicy.Evaluate(t.Enabled, t.Running,
                t.CheckInterval, t.LastStartedAt, now) is
                ScheduleDecision.FirstRun or ScheduleDecision.IntervalElapsed)
            .Select(t => t.Id).ToArray();
    }
}
