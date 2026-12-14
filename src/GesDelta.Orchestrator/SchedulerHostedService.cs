using GesDelta.Core.Enums;
using GesDelta.Core.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace GesDelta.Orchestrator;

public sealed class SchedulerHostedService(IServiceScopeFactory scopes, SchedulerCycle cycle,
    SchedulerSettings settings, TimeProvider time, ILogger<SchedulerHostedService> logger)
    : BackgroundService
{
    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        await using (var scope = scopes.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IMonitoringService>()
                .GetStatusAsync(settings.TopicId, cancellationToken);
            await scope.ServiceProvider.GetRequiredService<InterruptedRunRecovery>()
                .RecoverAsync(settings.TopicId, cancellationToken);
        }
        await base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await CheckSafelyAsync(RunTrigger.CatchUp, stoppingToken);
            using var timer = new PeriodicTimer(settings.TickInterval, time);
            while (await timer.WaitForNextTickAsync(stoppingToken))
                await CheckSafelyAsync(RunTrigger.Scheduled, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown. The existing Run lifecycle leaves interrupted Runs for recovery.
        }
    }

    private async Task CheckSafelyAsync(RunTrigger trigger, CancellationToken ct)
    {
        try { await cycle.CheckAsync(trigger, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Scheduler check failed for topic {TopicId}; next tick will retry", settings.TopicId);
        }
    }
}
