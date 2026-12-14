using GesDelta.Core.Interfaces;
using GesDelta.Core.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace GesDelta.Orchestrator;

public static class SchedulerRegistrationExtensions
{
    public static IHostApplicationBuilder AddScheduler(this IHostApplicationBuilder builder,
        long topicId, Action<RunProgress>? onProgress = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(topicId);
        var tickSec = builder.Configuration.GetValue("Orchestration:Schedule:TickSec", 60);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(tickSec);
        builder.Services.AddSingleton(new SchedulerSettings(topicId, TimeSpan.FromSeconds(tickSec), onProgress));
        builder.Services.AddScoped<IScheduler, Scheduler>();
        builder.Services.AddScoped<InterruptedRunRecovery>();
        builder.Services.AddSingleton<SchedulerCycle>();
        builder.Services.AddHostedService<SchedulerHostedService>();
        return builder;
    }
}

public sealed record SchedulerSettings(long TopicId, TimeSpan TickInterval,
    Action<RunProgress>? OnProgress = null);
