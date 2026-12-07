using GesDelta.Core.Enums;
using GesDelta.Core.Models;
using GesDelta.Orchestrator;
using GesDelta.Tests.Support;
using Microsoft.EntityFrameworkCore;

namespace GesDelta.Tests;

public class RunLifecycleTests : DbTestBase
{
    private async Task<long> CreateTopicAsync()
    {
        await using var db = NewDb();
        var topic = new Topic { Name = "lifecycle-" + Guid.NewGuid().ToString("N") };
        db.Topics.Add(topic);
        await db.SaveChangesAsync();
        return topic.Id;
    }

    [Test]
    public async Task StartAndFinish_PersistStatusAndStatistics()
    {
        var topicId = await CreateTopicAsync();
        await using var db = NewDb();
        var lifecycle = new RunLifecycle(db, TimeProvider.System);
        var ct = CancellationToken.None;
        var id = (await lifecycle.TryStartAsync(topicId, RunTrigger.Scheduled, ct))!.Value;
        var context = new RunContext(id, topicId, RunTrigger.Scheduled, 10);
        var running = await db.Runs.AsNoTracking().SingleAsync(r => r.Id == id);
        Assert.That(running.Status, Is.EqualTo(RunStatus.Running));
        context.AddTokens(42);
        context.Stats.AnalyzerCalls = 2;
        Assert.That(await lifecycle.FinishAsync(context, RunStatus.Succeeded, null, ct), Is.True);
        Assert.That(await lifecycle.FinishAsync(context, RunStatus.Failed, "late failure", ct), Is.False);
        var saved = await db.Runs.AsNoTracking().SingleAsync(r => r.Id == id);
        Assert.Multiple(() =>
        {
            Assert.That(saved.Status, Is.EqualTo(RunStatus.Succeeded));
            Assert.That(saved.Trigger, Is.EqualTo(RunTrigger.Scheduled));
            Assert.That(saved.TokensUsed, Is.EqualTo(42));
            Assert.That(saved.FinishedAt, Is.Not.Null);
            Assert.That(saved.Error, Is.Null);
        });
        using var json = System.Text.Json.JsonDocument.Parse(saved.Stats);
        Assert.That(json.RootElement.GetProperty("analyzerCalls").GetInt32(), Is.EqualTo(2));
    }

    [Test]
    public async Task ConcurrentStarts_OnlyOneWins_AndNoPendingRowRemains()
    {
        var topicId = await CreateTopicAsync();
        var ct = CancellationToken.None;
        async Task<long?> StartAsync()
        {
            await using var db = NewDb();
            return await new RunLifecycle(db, TimeProvider.System)
                .TryStartAsync(topicId, RunTrigger.Manual, ct);
        }
        var results = await Task.WhenAll(StartAsync(), StartAsync());
        Assert.That(results.Count(id => id.HasValue), Is.EqualTo(1));
        await using var check = NewDb();
        var runs = await check.Runs.AsNoTracking().Where(r => r.TopicId == topicId).ToListAsync();
        Assert.That(runs, Has.Count.EqualTo(1));
        Assert.That(runs[0].Status, Is.EqualTo(RunStatus.Running));
    }

    [Test]
    public async Task FailedRun_AllowsAnotherStart()
    {
        var topicId = await CreateTopicAsync();
        await using var db = NewDb();
        var lifecycle = new RunLifecycle(db, TimeProvider.System);
        var ct = CancellationToken.None;
        var id = (await lifecycle.TryStartAsync(topicId, RunTrigger.Manual, ct))!.Value;
        var context = new RunContext(id, topicId, RunTrigger.Manual, 10);
        await lifecycle.TryFailAsync(context, "test_failure");
        var saved = await db.Runs.AsNoTracking().SingleAsync(r => r.Id == id);
        Assert.That(saved.Status, Is.EqualTo(RunStatus.Failed));
        Assert.That(saved.Error, Is.EqualTo("test_failure"));
        Assert.That(saved.FinishedAt, Is.Not.Null);
        Assert.That(await lifecycle.TryStartAsync(topicId, RunTrigger.CatchUp, ct), Is.Not.Null);
    }
}
