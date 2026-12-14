using GesDelta.Orchestrator;

namespace GesDelta.Tests;

public class SchedulePolicyTests
{
    private static readonly DateTime Now = new(2026, 12, 14, 0, 0, 0, DateTimeKind.Utc);

    [TestCase(true, false, null, ScheduleDecision.FirstRun)]
    [TestCase(false, false, null, ScheduleDecision.Disabled)]
    [TestCase(true, true, null, ScheduleDecision.Running)]
    [TestCase(true, false, 59, ScheduleDecision.NotDue)]
    [TestCase(true, false, 60, ScheduleDecision.IntervalElapsed)]
    [TestCase(true, false, 61, ScheduleDecision.IntervalElapsed)]
    [TestCase(true, false, -1, ScheduleDecision.NotDue)]
    public void Evaluate_UsesIntervalFromStart(bool enabled, bool running, int? minutes,
        ScheduleDecision expected)
    {
        DateTime? last = minutes.HasValue ? Now.AddMinutes(-minutes.Value) : null;
        Assert.That(SchedulePolicy.Evaluate(enabled, running, TimeSpan.FromHours(1), last, Now),
            Is.EqualTo(expected));
    }

    [TestCase(0)]
    [TestCase(-1)]
    public void InvalidInterval_DoesNotStart(int minutes)
    {
        Assert.That(SchedulePolicy.Evaluate(true, false, TimeSpan.FromMinutes(minutes), null, Now),
            Is.EqualTo(ScheduleDecision.InvalidInterval));
    }
}
