using System.Text;

namespace XRay.Cgm.Internal;

/// <summary>Turns the bytes of a string into text: the character set of the CHARACTER SET LIST, or the ISO 2022 escapes inside the string.</summary>
internal static class CharacterSets
{
    private static readonly Encoding Utf8 = new UTF8Encoding(false, false);
    private static readonly Encoding Utf16 = new UnicodeEncoding(bigEndian: true, byteOrderMark: false, throwOnInvalidBytes: false);

    // Latin-1 as files write it: bytes 128 to 159, which are control codes there, are Windows-1252's quotes and dashes.
    private static readonly Encoding Western = CodePagesEncodingProvider.Instance.GetEncoding(1252)!;

    /// <summary>The encoding a CHARACTER SET LIST entry selects.</summary>
    public static Encoding ForDesignation(int type, byte[] tail)
    {
        if (tail.Length == 0)
        {
            return Western;
        }

        var last = (char)tail[^1];
        if (type == 4)
        {
            // ESC 2/5 2/15 F: G, H and I are UTF-8 at levels 1 to 3, J, K and L are UTF-16.
            return last switch
            {
                'G' or 'H' or 'I' => Utf8,
                'J' or 'K' or 'L' => Utf16,
                _ => Western,
            };
        }

        var codePage = type switch
        {
            1 => last switch
            {
                'B' => 28592,
                'C' => 28593,
                'D' => 28594,
                'L' => 28595,
                'G' => 28596,
                'F' => 28597,
                'H' => 28598,
                'M' => 28599,
                'V' => 28605,
                'b' => 28605,
                _ => 1252,
            },
            2 => last switch
            {
                'A' => 936,
                'B' => 51932,
                'C' => 949,
                _ => 1252,
            },
            _ => 1252,
        };

        return CodePagesEncodingProvider.Instance.GetEncoding(codePage) ?? Western;
    }

    public static string Decode(byte[] bytes, Encoding encoding)
    {
        if (bytes.AsSpan().IndexOf((byte)0x1B) < 0 && !ReferenceEquals(encoding, Utf16))
        {
            return Clean(encoding.GetString(bytes));
        }

        var text = new StringBuilder();
        var start = 0;
        for (var i = 0; i < bytes.Length; i++)
        {
            if (bytes[i] != 0x1B)
            {
                continue;
            }

            // ESC % / F switches to a complete code, ESC % @ returns. Anything else is a designation this has no use for.
            var (length, next) = Switch(bytes.AsSpan(i));
            if (next is null && ReferenceEquals(encoding, Utf16))
            {
                continue;
            }

            text.Append(encoding.GetString(bytes, start, i - start));
            encoding = next ?? encoding;
            i += length - 1;
            start = i + 1;
        }

        if (start < bytes.Length)
        {
            text.Append(encoding.GetString(bytes, start, bytes.Length - start));
        }

        return Clean(text.ToString());
    }

    private static (int Length, Encoding? Next) Switch(ReadOnlySpan<byte> s)
    {
        if (s.Length >= 4 && s[1] == '%' && s[2] == '/')
        {
            return (4, ForDesignation(4, [s[3]]));
        }

        if (s.Length >= 3 && s[1] == '%')
        {
            return (3, s[2] switch { (byte)'G' => Utf8, (byte)'@' => Western, _ => null });
        }

        // Intermediate bytes 2/0 to 2/15, then one final byte.
        var length = 1;
        while (length < s.Length && s[length] is >= 0x20 and <= 0x2F)
        {
            length++;
        }

        return (Math.Min(length + 1, s.Length), null);
    }

    /// <summary>Removes what neither SVG nor a reader can use: control characters and unpaired surrogates.</summary>
    private static string Clean(string text)
    {
        var clean = true;
        foreach (var c in text)
        {
            if (c < ' ' || c is '\uFEFF' or '\u007F' || char.IsSurrogate(c))
            {
                clean = false;
                break;
            }
        }

        if (clean)
        {
            return text;
        }

        var builder = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            if (rune.Value is '\r' or '\n' or '\t')
            {
                builder.Append(' ');
            }
            else if (rune.Value >= ' ' && rune.Value is not (0xFEFF or 0x7F or 0xFFFD))
            {
                builder.Append(rune.ToString());
            }
        }

        return builder.ToString();
    }

    /// <summary>The characters of the Symbol font for codes 0x20 to 0xFE, as Unicode.</summary>
    public static string FromSymbol(byte[] bytes)
    {
        const string Low =
            " !∀#∃%&∋()∗+,−./0123456789:;<=>?≅ΑΒΧΔΕΦΓΗΙϑΚΛΜΝΟΠΘΡΣΤΥςΩΞΨΖ[∴]⊥_\u203Eαβχδεφγηιϕκλμνοπθρστυϖωξψζ{|}∼";
        const string High =
            "€ϒ′≤⁄∞ƒ♣♦♥♠↔←↑→↓°±″≥×∝∂•÷≠≡≈…⏐⎯↵ℵℑℜ℘⊗⊕∅∩∪⊃⊇⊄⊂⊆∈∉∠∇®©™∏√⋅¬∧∨⇔⇐⇑⇒⇓◊〈®©™∑⎛⎜⎝⎡⎢⎣⎧⎨⎩⎪ 〉∫⌠⎮⌡⎞⎟⎠⎤⎥⎦⎫⎬⎭";
        var text = new StringBuilder(bytes.Length);
        foreach (var b in bytes)
        {
            if (b >= 0xA0 && b - 0xA0 < High.Length)
            {
                text.Append(High[b - 0xA0]);
            }
            else if (b >= 0x20 && b - 0x20 < Low.Length)
            {
                text.Append(Low[b - 0x20]);
            }
        }

        return text.ToString();
    }

    /// <summary>Zapf Dingbats codes 0x21 to 0x7E are, with a few exceptions, U+2701 onwards.</summary>
    public static string FromDingbats(byte[] bytes)
    {
        var text = new StringBuilder(bytes.Length);
        foreach (var b in bytes)
        {
            text.Append(b switch
            {
                0x25 => '☎',
                0x2A => '☛',
                0x2B => '☞',
                0x48 => '★',
                0x6C => '●',
                0x6E => '■',
                0x73 => '▲',
                0x74 => '▼',
                0x75 => '◆',
                0x77 => '◗',
                >= 0x21 and <= 0x7E => (char)(0x2700 + b - 0x20),
                >= 0xA1 and <= 0xFE => (char)(0x2761 + b - 0xA1),
                _ => ' ',
            });
        }

        return text.ToString();
    }
}
