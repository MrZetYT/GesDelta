using GesDelta.Core.Models;

namespace GesDelta.Core.Interfaces;

public interface IMonitoringService
{
    Task<long> StartMonitoringAsync(StartMonitoringRequest request, CancellationToken ct);
    Task<CollectReport> CollectAsync(long topicId, CancellationToken ct);
    Task<RunResult> RunNowAsync(long topicId, CancellationToken ct);
    Task<MonitoringStatus> GetStatusAsync(long topicId, CancellationToken ct);

    event Action<RunProgress>? Progress;
}
