using System.Text;
using XRay.Email.Msg.Mime;

namespace XRay.Email.Archives.Mbox;

/// <summary>What the line looks like that starts a message in a mailbox (RFC 4155, and what is found in practice).</summary>
internal static class MboxFormat
{
    public const int MaxLine = 1024;

    // A line without a date only counts when one of these follows
    private static readonly HashSet<string> KnownHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Received", "Return-Path", "Delivered-To", "Date", "From", "To", "Cc", "Subject", "Message-ID", "MIME-Version", "Content-Type", "Reply-To",
        "Status", "X-Status", "X-UIDL", "X-Mozilla-Status", "X-GM-THRID", "X-Gmail-Labels", "Envelope-To", "Sender", "Path", "Newsgroups", "Xref",
    };

    /// <summary>The number of bytes before the first message: a byte order mark and empty lines.</summary>
    public static int LeadingLength(ReadOnlySpan<byte> data)
    {
        var offset = data.StartsWith("\uFEFF"u8) ? 3 : 0;
        while (offset < data.Length && data[offset] is (byte)'\r' or (byte)'\n')
        {
            offset++;
        }

        return offset;
    }

    /// <summary>Whether <paramref name="data"/> starts with a line that starts a message.</summary>
    /// <param name="data">The line and what follows it.</param>
    /// <param name="afterBlankLine">Whether the line before is empty, as it should be.</param>
    /// <param name="isWhole">Whether the data goes to the end of the file, so that a missing line is not just cut off.</param>
    public static bool IsSeparator(ReadOnlySpan<byte> data, bool afterBlankLine, bool isWhole)
    {
        if (!data.StartsWith("From "u8))
        {
            return false;
        }

        var end = data[..Math.Min(MaxLine, data.Length)].IndexOf((byte)'\n');
        if (end < 0)
        {
            return afterBlankLine && isWhole && data.Length <= MaxLine && ParseDate(data) is not null;
        }

        var next = data[(end + 1)..];
        var name = HeaderName(next);
        var sender = data[5..end].Trim("\r "u8);

        // Netscape and its successors wrote "From -", at first without a date and an empty line before it
        if (!sender.SequenceEqual("-"u8) && ParseDate(data[..end]) is null)
        {
            return afterBlankLine && name is not null && KnownHeaders.Contains(name) && !sender.Contains((byte)' ');
        }

        return name is not null || next.StartsWith(">From "u8) || (afterBlankLine && (next.IsEmpty || next[0] is (byte)'\r' or (byte)'\n'));
    }

    /// <summary>The date in a line such as <c>From ann@example.com Mon Jan  5 09:00:00 2026</c>. Without a zone it is taken as UTC.</summary>
    public static DateTimeOffset? ParseDate(ReadOnlySpan<byte> line)
    {
        var text = Encoding.Latin1.GetString(line.TrimEnd("\r\n"u8));
        for (var start = 4; start >= 0; start = text.IndexOf(' ', start + 1))
        {
            var rest = text.AsSpan(start).TrimStart();
            if (rest.Length > 3 && !char.IsAsciiLetterOrDigit(rest[3]) && IsWeekday(rest[..3]) && rest.Contains(':'))
            {
                // "Mon Jan  5": the parser expects the day before the month
                var parts = rest[3..].ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length > 1 && char.IsAsciiLetter(parts[0][0]))
                {
                    (parts[0], parts[1]) = (parts[1], parts[0]);
                }

                return HeaderParser.ParseDateHeader(string.Join(' ', parts));
            }
        }

        return null;
    }

    private static bool IsWeekday(ReadOnlySpan<char> text)
    {
        foreach (var day in (ReadOnlySpan<string>)["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"])
        {
            if (text.Equals(day, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string? HeaderName(ReadOnlySpan<byte> line)
    {
        var end = line[..Math.Min(line.Length, 256)].IndexOfAnyExceptInRange((byte)'!', (byte)'~');
        var name = end < 0 ? line[..Math.Min(line.Length, 256)] : line[..end];
        var colon = name.IndexOf((byte)':');
        if (colon < 0 && end > 0 && line[end..].TrimStart(" \t"u8).StartsWith(":"u8))
        {
            colon = end; // a space before the colon is an old form
        }

        return colon > 0 ? Encoding.ASCII.GetString(line[..colon]) : null;
    }
}
