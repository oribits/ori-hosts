using System.Globalization;

namespace OriHosts;

/// <summary>How a length of time is written everywhere: 45s, 12m, 3h 20m, 2d 5h; and read: 90s, 5m, 2h.</summary>
public static class Durations
{
    public static string Format(TimeSpan? span)
    {
        if (span is not { } s) {
            return "-";
        }

        if (s.TotalMinutes < 1) {
            return $"{(int)s.TotalSeconds}s";
        }

        if (s.TotalHours < 1) {
            return $"{(int)s.TotalMinutes}m";
        }

        return s.TotalDays < 1 ? $"{(int)s.TotalHours}h {s.Minutes}m" : $"{(int)s.TotalDays}d {s.Hours}h";
    }

    /// <summary>A length of time as a person types it: a whole number and a unit, as in 90s, 5m or 2h.</summary>
    public static bool TryParse(string? text, out TimeSpan span)
    {
        span = TimeSpan.Zero;
        if (text is not { Length: >= 2 }) {
            return false;
        }

        long unit = char.ToLowerInvariant(text[^1]) switch {
            's' => 1,
            'm' => 60,
            'h' => 3600,
            _ => 0,
        };
        if (unit == 0 ||
            !int.TryParse(text.AsSpan(0, text.Length - 1), NumberStyles.None, CultureInfo.InvariantCulture, out int count) ||
            count * unit > int.MaxValue) {
            return false;
        }

        span = TimeSpan.FromSeconds(count * unit);
        return true;
    }
}
