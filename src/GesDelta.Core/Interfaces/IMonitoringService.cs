using GesDelta.Core.Models;

namespace GesDelta.Core.Interfaces;

public interface IMonitoringService
{
    Task<long> StartMonitoringAsync(StartMonitoringRequest request, CancellationToken ct);
    Task<CollectReport> CollectAsync(long topicId, CancellationToken ct);
    Task<RunResult> RunNowAsync(long topicId, CancellationToken ct);
    Task<MonitoringStatus> GetStatusAsync(long topicId, CancellationToken ct);
    Task<DescriptionSnapshot> GetDescriptionAsync(long topicId, CancellationToken ct);

    Task<QaAnswer> AskAsync(long topicId, string question, CancellationToken ct);
    Task<QaAnswer> GetChangesSinceLastRunAsync(long topicId, CancellationToken ct);
    Task<QaChangelogAnswer> GetChangelogAsync(long topicId, DateTime? beforeUtc, CancellationToken ct);

    event Action<RunProgress>? Progress;
}
