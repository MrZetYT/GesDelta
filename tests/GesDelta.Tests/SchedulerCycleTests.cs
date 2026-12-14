using GesDelta.Core.Enums;
using GesDelta.Core.Interfaces;
using GesDelta.Core.Models;
using GesDelta.Core.Options;
using GesDelta.Orchestrator;
using GesDelta.Storage;
using GesDelta.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace GesDelta.Tests;

public class SchedulerCycleTests : DbTestBase
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 14, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Pipeline(RunLifecycle lifecycle) : IRunPipeline
    {
        public async Task<RunResult> ExecuteAsync(RunContext context, CancellationToken ct)
        {
            await lifecycle.FinishAsync(context, RunStatus.NoChanges, null, ct);
            return new RunResult(context.RunId, RunStatus.NoChanges, context.Stats, 0);
        }
    }

    private async Task<long> AddTopicAsync()
    {
        await using var db = NewDb();
        var topic = new Topic { Name = Guid.NewGuid().ToString(), Enabled = true,
            CheckInterval = TimeSpan.FromHours(1) };
        db.Topics.Add(topic);
        await db.SaveChangesAsync();
        return topic.Id;
    }

    private ServiceProvider Provider(Clock clock)
    {
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(clock);
        services.AddScoped<GesDeltaDbContext>(_ => NewDb());
        services.AddScoped<IScheduler, Scheduler>();
        services.AddScoped<RunLifecycle>();
        services.AddScoped<IRunPipeline, Pipeline>();
        services.AddSingleton<IOptions<SourcesOptions>>(Options.Create(new SourcesOptions()));
        services.AddScoped<MonitoringService>(sp => new MonitoringService(
            sp.GetRequiredService<GesDeltaDbContext>(), null!, sp.GetRequiredService<IServiceScopeFactory>()));
        services.AddScoped<IMonitoringService>(sp => sp.GetRequiredService<MonitoringService>());
        services.AddScoped<InterruptedRunRecovery>();
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    [Test]
    public async Task Check_CatchUpThenScheduled_OnlySelectedTopicAndOnlyWhenDue()
    {
        var clock = new Clock();
        var selected = await AddTopicAsync();
        var other = await AddTopicAsync();
        await using var provider = Provider(clock);
        var progress = new List<RunProgress>();
        var cycle = new SchedulerCycle(provider.GetRequiredService<IServiceScopeFactory>(),
            new SchedulerSettings(selected, TimeSpan.FromMinutes(1), progress.Add),
            NullLogger<SchedulerCycle>.Instance);
        await cycle.CheckAsync(RunTrigger.CatchUp, default);
        clock.Now = clock.Now.AddMinutes(59);
        await cycle.CheckAsync(RunTrigger.Scheduled, default);
        clock.Now = clock.Now.AddMinutes(1);
        await cycle.CheckAsync(RunTrigger.Scheduled, default);
        await using var db = NewDb();
        var runs = await db.Runs.Where(r => r.TopicId == selected).OrderBy(r => r.Id).ToListAsync();
        Assert.That(runs.Select(r => r.Trigger), Is.EqualTo(new[] { RunTrigger.CatchUp, RunTrigger.Scheduled }));
        Assert.That(runs.All(r => r.Status == RunStatus.NoChanges && r.TokensUsed == 0), Is.True);
        Assert.That(await db.Runs.AnyAsync(r => r.TopicId == other), Is.False);
        Assert.That(progress.Select(p => p.RunId).Distinct(), Is.EquivalentTo(runs.Select(r => r.Id)));
    }

    [Test]
    public async Task Recovery_OnlySelectedTopic()
    {
        var clock = new Clock();
        var selected = await AddTopicAsync();
        var other = await AddTopicAsync();
        await using var db = NewDb();
        db.Runs.AddRange(new[] { selected, other }.Select(id => new Run { TopicId = id,
            StartedAt = clock.Now.UtcDateTime.AddHours(-2), Status = RunStatus.Running,
            Trigger = RunTrigger.Manual }));
        await db.SaveChangesAsync();
        Assert.That(await new InterruptedRunRecovery(db, clock).RecoverAsync(selected, default), Is.EqualTo(1));
        var saved = await db.Runs.AsNoTracking().SingleAsync(r => r.TopicId == selected);
        Assert.That(saved.Status, Is.EqualTo(RunStatus.Failed));
        Assert.That(saved.Error, Is.EqualTo("interrupted"));
        Assert.That(await db.Runs.AnyAsync(r => r.TopicId == other && r.Status == RunStatus.Running), Is.True);
    }

    [Test]
    public async Task HostedService_StartRecoversAndRunsCatchUp_StopCancelsTimer()
    {
        var clock = new Clock();
        var selected = await AddTopicAsync();
        await using (var seed = NewDb())
        {
            seed.Runs.Add(new Run { TopicId = selected, StartedAt = clock.Now.UtcDateTime.AddHours(-2),
                Status = RunStatus.Running, Trigger = RunTrigger.Manual });
            await seed.SaveChangesAsync();
        }
        await using var provider = Provider(clock);
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var settings = new SchedulerSettings(selected, TimeSpan.FromHours(1), p =>
        {
            if (p.Stage == RunStage.Finished) completed.TrySetResult();
        });
        var scopes = provider.GetRequiredService<IServiceScopeFactory>();
        var cycle = new SchedulerCycle(scopes, settings, NullLogger<SchedulerCycle>.Instance);
        using var worker = new SchedulerHostedService(scopes, cycle, settings, clock,
            NullLogger<SchedulerHostedService>.Instance);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            await worker.StartAsync(deadline.Token);
            await completed.Task.WaitAsync(deadline.Token);
        }
        finally { await worker.StopAsync(deadline.Token); }
        await using var db = NewDb();
        var runs = await db.Runs.Where(r => r.TopicId == selected).OrderBy(r => r.Id).ToListAsync();
        Assert.That(runs, Has.Count.EqualTo(2));
        Assert.That(runs[0].Error, Is.EqualTo("interrupted"));
        Assert.That(runs[1].Trigger, Is.EqualTo(RunTrigger.CatchUp));
        Assert.That(runs[1].Status, Is.EqualTo(RunStatus.NoChanges));
    }
}
