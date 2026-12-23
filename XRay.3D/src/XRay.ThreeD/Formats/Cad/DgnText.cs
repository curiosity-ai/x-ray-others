using System.Text;

namespace XRay.ThreeD.Formats.Cad;

/// <summary>
/// Strings of DGN files. A marker says how they are stored: <c>FF FD</c> UTF-16, <c>FF FE 01 00</c> 8-bit text, a byte-order mark Unicode; without one
/// they are 8-bit text in the file's code page, which is never guessed from the bytes. Ported from cadkit's <c>crates/cadkit-dgn/src/text.rs</c>
/// (MIT); the V7 multi-byte form and RAD-50 follow GDAL's dgnlib (MIT/X). See THIRD_PARTY_NOTICES.md.
/// </summary>
internal static class DgnText
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly UnicodeEncoding StrictUtf16 = new(false, false, true);
    private static readonly UnicodeEncoding StrictUtf16BigEndian = new(true, false, true);

    /// <summary>The encoding of a Windows, ISO or DOS code page number, or null when the runtime does not know it.</summary>
    public static Encoding? ForCodePage(long codePage)
    {
        if (codePage is <= 0 or > 65535)
        {
            return null;
        }

        if (codePage == 65001)
        {
            return Encoding.UTF8;
        }

        if (codePage is 1200 or 1201 or 12000 or 12001)
        {
            // Files do name the page of UTF-16, next to texts that are marked and stored as 8-bit ones: it says nothing about those.
            return null;
        }

        try
        {
            return CodePagesEncodingProvider.Instance.GetEncoding((int)codePage) ?? (codePage == 28591 ? Encoding.Latin1 : null);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    public static string Decode8Bit(ReadOnlySpan<byte> bytes, Encoding encoding)
    {
        var end = bytes.IndexOf((byte)0);
        return encoding.GetString(end < 0 ? bytes : bytes[..end]);
    }

    /// <summary>UTF-16LE up to the first NUL; an odd last byte is ignored.</summary>
    public static string DecodeUtf16(ReadOnlySpan<byte> bytes)
    {
        var end = 0;
        while (end + 1 < bytes.Length && (bytes[end] | bytes[end + 1]) != 0)
        {
            end += 2;
        }

        return Encoding.Unicode.GetString(bytes[..end]);
    }

    /// <summary>A UTF-16 name field without a marker (model index, font table); a byte-order mark is not part of the name.</summary>
    public static string DecodeUtf16Name(ReadOnlySpan<byte> bytes) => DecodeUtf16(bytes is [0xFF, 0xFE, ..] ? bytes[2..] : bytes);

    /// <summary>A V8 text payload, or a string linkage (where <c>FF FE</c> not followed by <c>01 00</c> is always a byte-order mark).</summary>
    public static string Decode(ReadOnlySpan<byte> bytes, Encoding encoding, bool linkage = false)
    {
        if (bytes is [0xFF, 0xFD, ..])
        {
            return DecodeUtf16(bytes[2..]);
        }

        if (bytes is [0xFF, 0xFE, 0x01, 0x00, ..])
        {
            return Decode8Bit(bytes[4..], encoding);
        }

        if (bytes is [0xFF, 0xFE, ..] && linkage)
        {
            return DecodeUtf16(bytes[2..]);
        }

        // 8-bit text may start with the bytes of a UTF-16 mark too, so in a text it counts only when what follows is clean UTF-16.
        if (bytes is [0xFF, 0xFE, ..] or [0xFE, 0xFF, ..] && bytes.Length % 2 == 0 && TryUtf16(bytes[2..], bytes[0] == 0xFE, out var unicode))
        {
            return unicode;
        }

        return TryUtf8(bytes, out var utf8) ? utf8 : Decode8Bit(bytes, encoding);
    }

    private static bool TryUtf16(ReadOnlySpan<byte> bytes, bool bigEndian, out string text)
    {
        text = "";
        if (bytes is [.., 0, 0])
        {
            bytes = bytes[..^2];
        }

        try
        {
            text = (bigEndian ? StrictUtf16BigEndian : StrictUtf16).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return false;
        }

        foreach (var c in text)
        {
            if (char.IsControl(c) && c is not ('\t' or '\r' or '\n'))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryUtf8(ReadOnlySpan<byte> bytes, out string text)
    {
        text = "";
        if (bytes is not [0xEF, 0xBB, 0xBF, ..])
        {
            return false;
        }

        bytes = bytes[3..];
        var end = bytes.IndexOf((byte)0);
        try
        {
            text = StrictUtf8.GetString(end < 0 ? bytes : bytes[..end]);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    /// <summary>V7 text. After <c>FF FD</c>, 16-bit units: below 256 one byte, otherwise a double-byte character of the code page, high byte first.</summary>
    public static string DecodeV7(ReadOnlySpan<byte> bytes, Encoding encoding)
    {
        if (bytes is not [0xFF, 0xFD, ..])
        {
            return TryUtf8(bytes, out var utf8) ? utf8 : Decode8Bit(bytes, encoding);
        }

        bytes = bytes[2..];
        var raw = new byte[bytes.Length];
        var n = 0;
        for (var i = 0; i + 1 < bytes.Length && (bytes[i] | bytes[i + 1]) != 0; i += 2)
        {
            if (bytes[i + 1] != 0)
            {
                raw[n++] = bytes[i + 1];
            }

            raw[n++] = bytes[i];
        }

        return encoding.GetString(raw, 0, n);
    }

    /// <summary>A terminated string at <paramref name="offset"/> (8-bit, or <c>FF FD</c> and UTF-16), which moves past the terminator.</summary>
    public static bool TryTerminated(ReadOnlySpan<byte> b, ref int offset, Encoding encoding, out string text)
    {
        text = "";
        if (offset < 0 || offset > b.Length)
        {
            return false;
        }

        var rest = b[offset..];
        if (rest is [0xFF, 0xFD, ..])
        {
            for (var i = 2; i + 1 < rest.Length; i += 2)
            {
                if ((rest[i] | rest[i + 1]) == 0)
                {
                    text = DecodeUtf16(rest[2..i]);
                    offset += i + 2;
                    return true;
                }
            }

            return false;
        }

        var end = rest.IndexOf((byte)0);
        if (end < 0)
        {
            return false;
        }

        text = encoding.GetString(rest[..end]);
        offset += end + 1;
        return true;
    }

    /// <summary>Three characters of a RAD-50 word (V7 cell names).</summary>
    public static string Rad50(int word)
    {
        Span<char> c = [Char(word / 1600), Char(word / 40 % 40), Char(word % 40)];
        return new string(c);

        static char Char(int d) => d switch
        {
            >= 1 and <= 26 => (char)('A' + d - 1),
            27 => '$',
            28 => '.',
            >= 30 and <= 39 => (char)('0' + d - 30),
            _ => ' ',
        };
    }
}
