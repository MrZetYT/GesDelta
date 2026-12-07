using GesDelta.Core.Enums;

namespace GesDelta.Core.Models;

public sealed record RunSummary(
    long RunId,
    RunTrigger Trigger,
    RunStatus Status,
    DateTime StartedAt,
    DateTime? FinishedAt,
    int TokensUsed,
    string StatsJson,
    string? Error);

public sealed record MonitoringStatus(
    long TopicId,
    string TopicName,
    bool Enabled,
    TimeSpan CheckInterval,
    long? ActiveRunId,
    RunSummary? LastRun,
    int? DescriptionVersionNo,
    int PendingChanges)
{
    public bool IsRunning => ActiveRunId.HasValue;
}
