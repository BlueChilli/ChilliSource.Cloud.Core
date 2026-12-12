using NodaTime;
using System;
using System.Linq;

namespace ChilliSource.Cloud.Core;

/// <summary>
/// Current time helpers for IANA (tzdb) time zones.
/// </summary>
public static class TimeZoneHelper
{
    /// <summary>
    /// The current time in <paramref name="timezone"/>, with that zone's current UTC offset.
    /// </summary>
    /// <param name="timezone">IANA time zone id, e.g. "Australia/Sydney".</param>
    /// <param name="includeTimeComponent">False to return midnight at the start of today in that time zone.</param>
    public static DateTimeOffset DateTimeOffsetUtcNow(string timezone, bool includeTimeComponent = true)
    {
        if (includeTimeComponent) return DateTime.UtcNow.ToDateTimeOffset(timezone);

        var time = DateTime.UtcNow.ToTimezone(timezone);
        return time.Date.ToDateTimeOffset(timezone, alreadyInTimeZone: true);
    }

    /// <summary>
    /// The current time in the first IANA time zone (by id) whose current UTC offset is <paramref name="offset"/>.
    /// </summary>
    /// <param name="offset">UTC offset, e.g. +10:00.</param>
    /// <param name="includeTimeComponent">False to return midnight at the start of today in that time zone.</param>
    /// <exception cref="ArgumentException">No time zone currently has that offset.</exception>
    public static DateTimeOffset DateTimeOffsetUtcNow(TimeSpan offset, bool includeTimeComponent = true)
    {
        var now = NodaTime.SystemClock.Instance.GetCurrentInstant();
        var timezone = DateTimeZoneProviders.Tzdb.Ids.FirstOrDefault(x => DateTimeZoneProviders.Tzdb[x].GetUtcOffset(now).ToTimeSpan() == offset)
            ?? throw new ArgumentException($"No time zone currently has the UTC offset {offset}.", nameof(offset));

        return DateTimeOffsetUtcNow(timezone, includeTimeComponent);
    }
}
