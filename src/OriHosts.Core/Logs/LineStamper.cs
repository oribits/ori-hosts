using System.Text;

namespace OriHosts.Logs;

/// <summary>
/// Puts the time before every line of one file. Text may come in pieces that hold several lines or end in the middle
/// of one, so the stamp goes where a line begins, not where a piece does: it remembers whether the last piece ended a
/// line, and a line is stamped with the time its first character came.
/// </summary>
public sealed class LineStamper
{
    private bool _atLineStart = true;

    /// <summary>The text to write for this piece, stamped with <paramref name="now"/> where a line begins.</summary>
    public string Apply(string piece, DateTimeOffset now)
    {
        if (piece.Length == 0) {
            return piece;
        }

        string stamp = LogLine.Stamp(now);
        var text = new StringBuilder(piece.Length + stamp.Length);
        foreach (char c in piece) {
            if (_atLineStart) {
                text.Append(stamp);
                _atLineStart = false;
            }

            text.Append(c);
            if (c == '\n') {
                _atLineStart = true;
            }
        }

        return text.ToString();
    }
}
