using GesDelta.Core.Enums;
using GesDelta.Core.Models;
using GesDelta.Orchestrator;
using GesDelta.Tests.Support;
using Microsoft.EntityFrameworkCore;

namespace GesDelta.Tests;

public class SchedulerStorageTests : DbTestBase
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 14, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Test]
    public async Task DueTopics_RespectLatestRunAndEnabledAndRunning()
    {
        var clock = new Clock();
        await using var db = NewDb();
        var ct = CancellationToken.None;
        async Task<Topic> Add(bool enabled = true)
        {
            var topic = new Topic { Name = Guid.NewGuid().ToString(), Enabled = enabled,
                CheckInterval = TimeSpan.FromHours(1) };
            db.Topics.Add(topic);
            await db.SaveChangesAsync(ct);
            return topic;
        }
        void Run(Topic t, RunStatus status, int minutes, RunTrigger trigger = RunTrigger.Manual) =>
            db.Runs.Add(new Run { TopicId = t.Id, Status = status, Trigger = trigger,
                StartedAt = clock.Now.UtcDateTime.AddMinutes(-minutes) });
        var first = await Add();
        var due = await Add();
        var recent = await Add();
        var disabled = await Add(false);
        var running = await Add();
        Run(due, RunStatus.Failed, 60);
        Run(recent, RunStatus.Succeeded, 120, RunTrigger.Scheduled);
        Run(recent, RunStatus.NoChanges, 59);
        Run(running, RunStatus.Running, 120);
        await db.SaveChangesAsync(ct);
        var scheduler = new Scheduler(db, clock);
        var ids = await scheduler.GetDueTopicsAsync(ct);
        Assert.Multiple(() =>
        {
            Assert.That(ids, Does.Contain(first.Id));
            Assert.That(ids, Does.Contain(due.Id));
            Assert.That(ids, Does.Not.Contain(recent.Id));
            Assert.That(ids, Does.Not.Contain(disabled.Id));
            Assert.That(ids, Does.Not.Contain(running.Id));
        });
        clock.Now = clock.Now.AddMinutes(1);
        Assert.That(await scheduler.GetDueTopicsAsync(ct), Does.Contain(recent.Id));
        await db.Runs.Where(r => r.TopicId == running.Id).ExecuteDeleteAsync(ct);
    }

    [Test]
    public async Task Recovery_ClosesRunningAndMakesOverdueTopicEligible()
    {
        var clock = new Clock();
        await using var db = NewDb();
        var ct = CancellationToken.None;
        var topic = new Topic { Name = Guid.NewGuid().ToString(), CheckInterval = TimeSpan.FromHours(1) };
        db.Topics.Add(topic);
        await db.SaveChangesAsync(ct);
        var running = new Run { TopicId = topic.Id, Status = RunStatus.Running,
            Trigger = RunTrigger.Scheduled, StartedAt = clock.Now.UtcDateTime.AddHours(-2),
            TokensUsed = 12, Stats = "{\"pending\":2}" };
        var done = new Run { TopicId = topic.Id, Status = RunStatus.Succeeded,
            Trigger = RunTrigger.Manual, StartedAt = clock.Now.UtcDateTime.AddHours(-3),
            FinishedAt = clock.Now.UtcDateTime.AddHours(-3) };
        db.Runs.AddRange(running, done);
        await db.SaveChangesAsync(ct);
        var scheduler = new Scheduler(db, clock);
        Assert.That(await scheduler.GetDueTopicsAsync(ct), Does.Not.Contain(topic.Id));
        var recovery = new InterruptedRunRecovery(db, clock);
        Assert.That(await recovery.RecoverAsync(ct), Is.EqualTo(1));
        Assert.That(await recovery.RecoverAsync(ct), Is.Zero);
        var saved = await db.Runs.AsNoTracking().SingleAsync(r => r.Id == running.Id, ct);
        var untouched = await db.Runs.AsNoTracking().SingleAsync(r => r.Id == done.Id, ct);
        Assert.Multiple(() =>
        {
            Assert.That(saved.Status, Is.EqualTo(RunStatus.Failed));
            Assert.That(saved.Error, Is.EqualTo("interrupted"));
            Assert.That(saved.FinishedAt, Is.EqualTo(clock.Now.UtcDateTime));
            Assert.That(saved.TokensUsed, Is.EqualTo(12));
            using var stats = System.Text.Json.JsonDocument.Parse(saved.Stats);
            Assert.That(stats.RootElement.GetProperty("pending").GetInt32(), Is.EqualTo(2));
            Assert.That(untouched.Status, Is.EqualTo(RunStatus.Succeeded));
        });
        Assert.That(await scheduler.GetDueTopicsAsync(ct), Does.Contain(topic.Id));
    }
}
