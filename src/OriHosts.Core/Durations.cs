namespace OriHosts;

/// <summary>How a length of time is written everywhere: 45s, 12m, 3h 20m, 2d 5h.</summary>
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
}
