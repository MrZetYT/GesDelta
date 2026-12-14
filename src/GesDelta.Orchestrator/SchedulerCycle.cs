using GesDelta.Core.Enums;
using GesDelta.Core.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace GesDelta.Orchestrator;

public sealed class SchedulerCycle(IServiceScopeFactory scopes, SchedulerSettings settings,
    ILogger<SchedulerCycle> logger)
{
    private bool? _lastDue;

    public async Task CheckAsync(RunTrigger trigger, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var due = (await services.GetRequiredService<IScheduler>().GetDueTopicsAsync(ct))
            .Contains(settings.TopicId);
        if (!due)
        {
            if (_lastDue != false)
                logger.LogInformation("Scheduler: topic {TopicId} is not due or not eligible", settings.TopicId);
            _lastDue = false;
            return;
        }

        _lastDue = true;
        logger.LogInformation("Scheduler: topic {TopicId} is due, trigger {Trigger}", settings.TopicId, trigger);
        var monitoring = services.GetRequiredService<MonitoringService>();
        if (settings.OnProgress is { } handler) monitoring.Progress += handler;
        try
        {
            var result = await monitoring.RunAsync(settings.TopicId, trigger, ct);
            logger.LogInformation("Scheduler: Run {RunId} finished as {Status}", result.RunId, result.Status);
        }
        finally
        {
            if (settings.OnProgress is { } callback) monitoring.Progress -= callback;
        }
    }
}
