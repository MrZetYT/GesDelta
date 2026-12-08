using GesDelta.Core.Models;

namespace GesDelta.Tests;

[TestFixture]
public class QaUtcRangeTests
{
    [Test]
    public void InclusiveLocalDates_BecomeHalfOpenUtcInterval()
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("test+2", TimeSpan.FromHours(2), "test+2", "test+2");
        var range = QaUtcRange.FromLocal(new QaDateRange(new(2026, 10, 2), new(2026, 10, 9)), zone);
        Assert.That(range.FromUtc, Is.EqualTo(new DateTime(2026, 10, 1, 22, 0, 0, DateTimeKind.Utc)));
        Assert.That(range.ToExclusiveUtc, Is.EqualTo(new DateTime(2026, 10, 9, 22, 0, 0, DateTimeKind.Utc)));
        Assert.That(range.FromUtc.Kind, Is.EqualTo(DateTimeKind.Utc));
    }

    [TestCase(3, 29, 23)]
    [TestCase(10, 25, 25)]
    public void DayWithClockChange_IsNotAlways24Hours(int month, int day, int hours)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Chisinau");
        var date = new DateOnly(2026, month, day);
        var range = QaUtcRange.FromLocal(new(date, date), zone);
        Assert.That((range.ToExclusiveUtc - range.FromUtc).TotalHours, Is.EqualTo(hours));
    }

    [Test]
    public void ReversedRange_IsRejected() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => QaUtcRange.FromLocal(
            new(new(2026, 10, 9), new(2026, 10, 2)), TimeZoneInfo.Utc));
}
