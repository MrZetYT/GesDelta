namespace GesDelta.Core.Models;

public sealed record QaUtcRange(DateTime FromUtc, DateTime ToExclusiveUtc)
{
    public static QaUtcRange FromLocal(QaDateRange range, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(range);
        ArgumentNullException.ThrowIfNull(zone);
        if (range.From > range.To || range.To == DateOnly.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(range));
        return new QaUtcRange(StartOfDay(range.From, zone),
            StartOfDay(range.To.AddDays(1), zone));
    }

    private static DateTime StartOfDay(DateOnly date, TimeZoneInfo zone)
    {
        var midnight = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        var local = midnight;
        // Some time zones advance their clocks at midnight. Find the first
        // valid local instant, including a skipped calendar day if necessary.
        if (zone.IsInvalidTime(local))
        {
            do { local = local.AddMinutes(1); } while (zone.IsInvalidTime(local));
            long lo = midnight.Ticks, hi = local.Ticks;
            while (hi - lo > 1)
            {
                long mid = lo + (hi - lo) / 2;
                if (zone.IsInvalidTime(new DateTime(mid, DateTimeKind.Unspecified))) lo = mid;
                else hi = mid;
            }
            local = new DateTime(hi, DateTimeKind.Unspecified);
        }
        // On an ambiguous midnight include both occurrences in the day.
        if (zone.IsAmbiguousTime(local))
            return new DateTimeOffset(local, zone.GetAmbiguousTimeOffsets(local).Max()).UtcDateTime;
        return TimeZoneInfo.ConvertTimeToUtc(local, zone);
    }
}
