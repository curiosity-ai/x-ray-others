using System.Globalization;

namespace XRay.Publisher.Internal;

/// <summary>Rules for text that need no layout: where lines may break, the direction of characters, symbol fonts.</summary>
internal static class TextRules
{
    /// <summary>Whether a line may end before the character at an index: after a space or a hyphen, and between ideographs.</summary>
    public static bool CanBreak(string text, int index)
    {
        if (index <= 0 || index >= text.Length || char.IsLowSurrogate(text[index]))
        {
            return false;
        }

        char before = text[index - 1], after = text[index];
        if (before == ' ')
        {
            return after != ' ';
        }

        if (after is ' ' or '\u00A0' || before == '\u00A0' || CharUnicodeInfo.GetUnicodeCategory(after) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format)
        {
            return false;
        }

        if (before is '-' or '\u2010' or '\u2013' or '\u2014' or '\u00AD')
        {
            return char.IsLetter(after) && index > 1 && before != after;
        }

        if (before == '\u200B')
        {
            return true;
        }

        if (!IsWide(before) && !IsWide(after))
        {
            return false;
        }

        // Closing marks do not start a line and opening ones do not end it.
        return !"!%),.:;?]}\u00A2\u00B0\u2019\u201D\u2026\u3001\u3002\u3009\u300B\u300D\u300F\u3011\u3015\u3017\u309B\u309C\u30FB\u30FC\u3041\u3043\u3045\u3047\u3049\u3063\u3083\u3085\u3087\u30A1\u30A3\u30A5\u30A7\u30A9\u30C3\u30E3\u30E5\u30E7\uFF01\uFF05\uFF09\uFF0C\uFF0E\uFF1A\uFF1B\uFF1F\uFF3D\uFF5D".Contains(after, StringComparison.Ordinal)
            && !"$([{\u00A3\u00A5\u2018\u201C\u3008\u300A\u300C\u300E\u3010\u3014\u3016\uFF04\uFF08\uFF3B\uFF5B\uFFE5".Contains(before, StringComparison.Ordinal);
    }

    private static bool IsWide(char c) => c is (>= '\u2E80' and <= '\uA4CF') or (>= '\uAC00' and <= '\uD7A3') or (>= '\uF900' and <= '\uFAFF') or (>= '\uFE30' and <= '\uFE4F') or (>= '\uFF00' and <= '\uFFEF') || (char.IsSurrogate(c) && c is >= '\uD840' and <= '\uD8BF');

    /// <summary>
    /// The direction level of each character. A reduced form of UAX #9: strong letters, numbers and what is between them; no explicit marks.
    /// </summary>
    public static int[] Levels(string text, bool rightToLeft)
    {
        var levels = new int[text.Length];
        var baseLevel = rightToLeft ? 1 : 0;
        var any = rightToLeft;
        foreach (var c in text)
        {
            any |= Direction(c) == 'R';
        }

        if (!any)
        {
            return levels;
        }

        var strong = rightToLeft ? 'R' : 'L';
        var kinds = new char[text.Length];
        for (var i = 0; i < text.Length; i++)
        {
            var kind = Direction(text[i]);
            if (kind is 'L' or 'R')
            {
                strong = kind;
            }

            // A number after right-to-left letters keeps its own direction within theirs.
            kinds[i] = kind == 'E' && strong == 'L' ? 'L' : kind;
        }

        for (var i = 0; i < text.Length; i++)
        {
            if (kinds[i] != 'N')
            {
                continue;
            }

            var end = i;
            while (end < text.Length && kinds[end] == 'N')
            {
                end++;
            }

            var before = i == 0 ? (rightToLeft ? 'R' : 'L') : kinds[i - 1] == 'E' ? 'R' : kinds[i - 1];
            var after = end == text.Length ? (rightToLeft ? 'R' : 'L') : kinds[end] == 'E' ? 'R' : kinds[end];
            var number = i > 0 && end < text.Length && end == i + 1 && kinds[i - 1] == 'E' && kinds[end] == 'E' && text[i] is '.' or ',' or ':' or '/';
            var fill = number ? 'E' : before == after ? before : rightToLeft ? 'R' : 'L';
            for (; i < end; i++)
            {
                kinds[i] = fill;
            }

            i--;
        }

        for (var i = 0; i < text.Length; i++)
        {
            levels[i] = kinds[i] switch
            {
                'R' => 1,
                'E' => 2,
                _ => baseLevel == 0 ? 0 : 2,
            };
        }

        return levels;
    }

    private static char Direction(char c)
    {
        if (c is (>= '\u0660' and <= '\u0669') or (>= '\u06F0' and <= '\u06F9') || char.IsAsciiDigit(c))
        {
            return 'E';
        }

        if (c is (>= '\u0590' and <= '\u08FF') or (>= '\uFB1D' and <= '\uFDFF') or (>= '\uFE70' and <= '\uFEFC') or '\u200F')
        {
            return 'R';
        }

        return char.IsLetter(c) || char.IsSurrogate(c) || CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark ? 'L' : 'N';
    }

    /// <summary>The characters of the usual symbol fonts by their Unicode equivalents, so that another font can show them.</summary>
    public static string Symbols(string text, string font)
    {
        var wingdings = font.Equals("Wingdings", StringComparison.OrdinalIgnoreCase);
        var symbol = font.Equals("Symbol", StringComparison.OrdinalIgnoreCase);
        if (!wingdings && !symbol)
        {
            return text;
        }

        return string.Create(text.Length, (text, wingdings), static (span, state) =>
        {
            for (var i = 0; i < span.Length; i++)
            {
                var c = state.text[i];
                var code = c is >= '\uF000' and <= '\uF0FF' ? (char)(c - 0xF000) : c;
                span[i] = state.wingdings ? Wingding(code, c) : SymbolCharacter(code, c);
            }
        });

        static char Wingding(char code, char original) => code switch
        {
            '\x6C' => '\u25CF',
            '\x6E' => '\u25A0',
            '\x6F' => '\u25A1',
            '\x71' => '\u2751',
            '\x75' => '\u25C6',
            '\x76' => '\u2756',
            '\x9F' => '\u2022',
            '\xA7' => '\u25AA',
            '\xA8' => '\u25FB',
            '\xD8' => '\u27A2',
            '\xDF' => '\u2190',
            '\xE0' => '\u2192',
            '\xE1' => '\u2191',
            '\xE2' => '\u2193',
            '\xE8' => '\u2794',
            '\xF0' => '\u21E8',
            '\xFB' => '\u2717',
            '\xFC' => '\u2713',
            '\xFD' => '\u2612',
            '\xFE' => '\u2611',
            '\x4A' => '\u263A',
            '\x4C' => '\u2639',
            _ => original,
        };

        static char SymbolCharacter(char code, char original)
        {
            const string Upper = "\u0391\u0392\u03A7\u0394\u0395\u03A6\u0393\u0397\u0399\u03D1\u039A\u039B\u039C\u039D\u039F\u03A0\u0398\u03A1\u03A3\u03A4\u03A5\u03C2\u03A9\u039E\u03A8\u0396";
            const string Lower = "\u03B1\u03B2\u03C7\u03B4\u03B5\u03C6\u03B3\u03B7\u03B9\u03D5\u03BA\u03BB\u03BC\u03BD\u03BF\u03C0\u03B8\u03C1\u03C3\u03C4\u03C5\u03D6\u03C9\u03BE\u03C8\u03B6";
            return code switch
            {
                >= 'A' and <= 'Z' => Upper[code - 'A'],
                >= 'a' and <= 'z' => Lower[code - 'a'],
                '\xB7' => '\u2022',
                '\xB0' => '\u00B0',
                '\xB1' => '\u00B1',
                '\xB4' => '\u00D7',
                '\xA3' => '\u2264',
                '\xB3' => '\u2265',
                '\xB9' => '\u2260',
                '\xA5' => '\u221E',
                '\xAC' => '\u2190',
                '\xAD' => '\u2191',
                '\xAE' => '\u2192',
                '\xAF' => '\u2193',
                '\xD6' => '\u221A',
                '\xE5' => '\u2211',
                _ => original,
            };
        }
    }

    /// <summary>Whether the first letter with a direction runs from right to left.</summary>
    public static bool IsRightToLeft(string text)
    {
        foreach (var c in text)
        {
            if (Direction(c) is ('L' or 'R') and var direction)
            {
                return direction == 'R';
            }
        }

        return false;
    }
}
