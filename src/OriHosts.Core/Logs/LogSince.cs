using System.Globalization;

namespace OriHosts.Logs;

/// <summary>Where a reading of a log begins: at a time, or at the last mark of a kind (the start, the last rebuild).</summary>
public readonly record struct LogSince(DateTimeOffset? Time, LogMarker Marker)
{
    /// <summary>
    /// Reads what a person typed: a length of time back from <paramref name="now"/> (90s, 5m, 2h), a time of day
    /// (HH:mm or HH:mm:ss, local: today's, or yesterday's when today's is still to come), a date and time
    /// (2026-12-05T14:30, local unless it says otherwise), or the words start and rebuild.
    /// </summary>
    public static bool TryParse(string? text, DateTimeOffset now, out LogSince since)
    {
        since = default;
        text = text?.Trim();
        if (string.IsNullOrEmpty(text)) {
            return false;
        }

        if (string.Equals(text, "start", StringComparison.OrdinalIgnoreCase)) {
            since = new LogSince(null, LogMarker.Start);
            return true;
        }

        if (string.Equals(text, "rebuild", StringComparison.OrdinalIgnoreCase)) {
            since = new LogSince(null, LogMarker.Rebuild);
            return true;
        }

        if (Durations.TryParse(text, out TimeSpan back)) {
            since = new LogSince(now - back, LogMarker.None);
            return true;
        }

        string[] times = ["HH:mm", "HH:mm:ss", "H:mm", "H:mm:ss"];
        if (TimeOnly.TryParseExact(text, times, CultureInfo.InvariantCulture, DateTimeStyles.None, out TimeOnly time)) {
            DateTime local = now.ToLocalTime().DateTime;
            DateTime day = local.Date + time.ToTimeSpan();
            if (day > local) {
                day = day.AddDays(-1);   // 23:50 typed at 00:10 is ten minutes before midnight, not a time to come
            }

            since = new LogSince(new DateTimeOffset(day, TimeZoneInfo.Local.GetUtcOffset(day)), LogMarker.None);
            return true;
        }

        if (text.Contains('-', StringComparison.Ordinal) &&
            DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out DateTimeOffset at)) {
            since = new LogSince(at, LogMarker.None);
            return true;
        }

        return false;
    }
}
