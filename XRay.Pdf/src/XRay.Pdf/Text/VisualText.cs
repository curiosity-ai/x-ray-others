using System.Text;

namespace XRay.Pdf.Text;

/// <summary>
/// Puts recognized text in the order it stands on the page, left to right: a page shows text in that order, and readers turn
/// right-to-left text around again when they extract it. A cut-down form of the Unicode bidirectional algorithm, enough for the words
/// and lines a text recognizer returns: strong characters and digits set the direction, everything else takes that of its neighbours, or
/// of the text where they differ.
/// </summary>
internal static class VisualText
{
    /// <summary>Whether the text has a character that runs from right to left.</summary>
    public static bool HasRightToLeft(string text)
    {
        foreach (char unit in text)
        {
            // Nothing below U+0590 does; surrogates are looked at as characters.
            if (unit >= 0x0590)
            {
                foreach (Rune rune in text.EnumerateRunes())
                {
                    if (IsRightToLeft(rune))
                    {
                        return true;
                    }
                }

                return false;
            }
        }

        return false;
    }

    /// <summary>Where each character of the text stands on the page, counted from the left.</summary>
    /// <param name="runes">The characters in reading order.</param>
    /// <returns>The position of each.</returns>
    public static int[] Positions(ReadOnlySpan<Rune> runes)
    {
        var rightToLeft = new bool?[runes.Length];
        for (int i = 0; i < runes.Length; i++)
        {
            rightToLeft[i] = IsRightToLeft(runes[i]) ? true : Rune.IsLetterOrDigit(runes[i]) ? false : null;
        }

        bool whole = false;
        foreach (Rune rune in runes)
        {
            if (IsRightToLeft(rune) || Rune.IsLetter(rune))
            {
                whole = IsRightToLeft(rune);
                break;
            }
        }

        for (int i = 0; i < runes.Length;)
        {
            if (rightToLeft[i] is not null)
            {
                i++;
                continue;
            }

            int end = i;
            while (end < runes.Length && rightToLeft[end] is null)
            {
                end++;
            }

            bool before = i == 0 ? whole : rightToLeft[i - 1] == true;
            bool after = end == runes.Length ? whole : rightToLeft[end] == true;
            for (; i < end; i++)
            {
                rightToLeft[i] = before == after ? before : whole;
            }
        }

        // The runs in the text's direction, the characters of a right-to-left run turned around.
        var positions = new int[runes.Length];
        int left = 0;
        for (int run = whole ? runes.Length - 1 : 0; run >= 0 && run < runes.Length;)
        {
            int first = run;
            int last = run;
            while (first > 0 && rightToLeft[first - 1] == rightToLeft[run])
            {
                first--;
            }

            while (last < runes.Length - 1 && rightToLeft[last + 1] == rightToLeft[run])
            {
                last++;
            }

            for (int i = first; i <= last; i++)
            {
                positions[i] = left + (rightToLeft[run] == true ? last - i : i - first);
            }

            left += last - first + 1;
            run = whole ? first - 1 : last + 1;
        }

        return positions;
    }

    // Hebrew to Arabic Extended-A, the presentation forms, and the right-to-left blocks above U+FFFF. Arabic digits run from left to right.
    private static bool IsRightToLeft(Rune rune) =>
        rune.Value is (>= 0x0590 and <= 0x08FF and not (>= 0x0660 and <= 0x066C) and not (>= 0x06F0 and <= 0x06F9))
            or 0x200F or (>= 0xFB1D and <= 0xFDFF) or (>= 0xFE70 and <= 0xFEFE) or (>= 0x10800 and <= 0x10FFF) or (>= 0x1E800 and <= 0x1EFFF);
}
