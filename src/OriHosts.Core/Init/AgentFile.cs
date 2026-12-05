using System.Text;

namespace OriHosts.Init;

/// <summary>
/// A CLAUDE.md or AGENTS.md as 'orihosts init --agent' reads and writes it: its text, and the encoding it is written
/// back in. UTF-8 (with or without a byte order mark) and UTF-16 with a byte order mark are read, and written back as
/// they were; the mark stays in the text, as <see cref="AgentSection.Apply"/> keeps it. Anything else is refused with
/// <see cref="Problem"/>: read as UTF-8, a file saved in a code page would have every accented letter replaced. Pure:
/// reads and writes no file.
/// </summary>
public sealed class AgentFile
{
    private const string SaveAsUtf8 = "Save it as UTF-8 and run again.";

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly Encoding _encoding;

    private AgentFile(string? text, Encoding encoding, string? problem)
    {
        Text = text;
        _encoding = encoding;
        Problem = problem;
    }

    /// <summary>The text, with the byte order mark as its first character when the file has one; null for a new file.</summary>
    public string? Text { get; }

    /// <summary>Why the file is left alone, as the end of a sentence that starts with its name; null when it can be read.</summary>
    public string? Problem { get; }

    /// <summary>A file that is not there yet: it is written as UTF-8 without a byte order mark.</summary>
    public static AgentFile New { get; } = new(null, Utf8, null);

    /// <summary>A file's bytes, told what they are: UTF-8, UTF-16 with a byte order mark, or something refused.</summary>
    public static AgentFile Read(byte[] bytes)
    {
        ReadOnlySpan<byte> start = bytes.AsSpan(0, Math.Min(4, bytes.Length));
        if (start.StartsWith((byte[])[0xFF, 0xFE, 0x00, 0x00]) || start.StartsWith((byte[])[0x00, 0x00, 0xFE, 0xFF])) {
            return Refused($"is saved as UTF-32, which this tool does not write. {SaveAsUtf8}");
        }

        if (start.StartsWith((byte[])[0xFF, 0xFE])) {
            return Decode(bytes, new UnicodeEncoding(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true), "UTF-16");
        }

        if (start.StartsWith((byte[])[0xFE, 0xFF])) {
            return Decode(bytes, new UnicodeEncoding(bigEndian: true, byteOrderMark: false, throwOnInvalidBytes: true), "UTF-16");
        }

        AgentFile read = Decode(bytes, Utf8, "UTF-8");
        return read.Text?.Contains('\0', StringComparison.Ordinal) == true ?
            Refused($"holds NUL characters, as a UTF-16 file without a byte order mark does. {SaveAsUtf8}") :
            read;
    }

    /// <summary>The bytes of a text for this file, in its own encoding; a byte order mark only when the text starts with one.</summary>
    public byte[] Encode(string text) => _encoding.GetBytes(text);

    private static AgentFile Decode(byte[] bytes, Encoding encoding, string name)
    {
        try {
            return new AgentFile(encoding.GetString(bytes), encoding, null);
        }
        catch (DecoderFallbackException) {
            return name == "UTF-8" ?
                Refused($"is not UTF-8: it holds bytes UTF-8 does not allow, as a file saved in a code page does. {SaveAsUtf8}") :
                Refused($"starts like {name} but is not valid {name}. {SaveAsUtf8}");
        }
    }

    private static AgentFile Refused(string problem) => new(null, Utf8, problem);
}
