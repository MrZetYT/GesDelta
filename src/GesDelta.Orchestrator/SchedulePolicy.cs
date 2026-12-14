namespace GesDelta.Orchestrator;

public enum ScheduleDecision
{
    Disabled, Running, InvalidInterval, NotDue, FirstRun, IntervalElapsed
}

public static class SchedulePolicy
{
    public static ScheduleDecision Evaluate(bool enabled, bool running,
        TimeSpan interval, DateTime? lastStartedAtUtc, DateTime nowUtc)
    {
        if (!enabled) return ScheduleDecision.Disabled;
        if (running) return ScheduleDecision.Running;
        if (interval <= TimeSpan.Zero) return ScheduleDecision.InvalidInterval;
        if (lastStartedAtUtc is null) return ScheduleDecision.FirstRun;
        return nowUtc - lastStartedAtUtc.Value >= interval
            ? ScheduleDecision.IntervalElapsed : ScheduleDecision.NotDue;
    }
}
