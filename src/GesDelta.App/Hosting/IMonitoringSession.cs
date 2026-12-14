using GesDelta.Core.Models;

namespace GesDelta.App.Hosting;

// Presentation boundary: host lifetime and independent facade scopes.
public interface IMonitoringSession
{
    long TopicId { get; }
    event Action<RunProgress>? Progress;
    Task StartAsync(CancellationToken ct);
    Task<MonitoringStatus> GetStatusAsync(CancellationToken ct);
    Task<RunResult> RunNowAsync(CancellationToken ct);
    Task StopAsync();
}
