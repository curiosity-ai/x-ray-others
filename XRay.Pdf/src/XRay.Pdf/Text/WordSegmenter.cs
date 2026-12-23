namespace XRay.Pdf.Text;

/// <summary>
/// Splits normalized text into the words a search index stores: the word segments of the Unicode word boundary rules (UAX #29,
/// every rule WB1 to WB999) that hold a letter, a digit or an ideograph, so each Han ideograph and each Hiragana character is a
/// token of its own.
/// </summary>
/// <remarks>
/// <para>
/// UAX #29 (Unicode text segmentation) §4.1.1, Unicode 16.0.0. The Word_Break and Extended_Pictographic properties come from a
/// table generated from the Unicode Character Database (<see cref="WordBreakData"/>, by <c>tools/WordBreakData</c>); with the
/// tailoring off the boundaries are those of the default algorithm, which the conformance test <c>WordBreakTest.txt</c> checks.
/// </para>
/// <para>
/// One tailoring, which UAX #29 §4.1.1 allows: the scripts of Line_Break SA (Thai, Lao, Myanmar, Khmer and others) write words
/// without spaces, and the default rules break between every two of their letters. There is no dictionary, so instead a run of their
/// letters, with the marks inside it, is one segment: an index finds a Thai word inside such a run by a prefix or n-gram query, as
/// Lucene's standard tokenizer leaves it.
/// </para>
/// <para>Allocation-free: segmenting reads the text in place and each token is a view over it (<see cref="IndexToken.Span"/>).</para>
/// </remarks>
internal static class WordSegmenter
{
    /// <summary>Adds the tokens of <paramref name="text"/> to <paramref name="tokens"/>, in order.</summary>
    /// <param name="text">The normalized text.</param>
    /// <param name="pageIndex">The page each token reports.</param>
    /// <param name="tokens">The list to add to.</param>
    public static void Tokenize(string text, int pageIndex, List<IndexToken> tokens)
    {
        for (int start = 0; start < text.Length;)
        {
            int end = NextBoundary(text, start, tailorSouthEastAsian: true, out bool isWord);
            if (isWord)
            {
                tokens.Add(new IndexToken(text, pageIndex, start, end - start, view: true));
            }

            start = end;
        }
    }

    /// <summary>Finds the end of the word segment that starts at <paramref name="start"/>, a boundary.</summary>
    /// <param name="text">The text.</param>
    /// <param name="start">Where the segment starts: 0 or the end of the previous segment.</param>
    /// <param name="tailorSouthEastAsian">Whether a run of letters of the Line_Break SA scripts is one segment.</param>
    /// <param name="isWord">Whether the segment holds a letter, a digit or an ideograph (<see cref="WordBreakData.WordCharacter"/>).</param>
    /// <returns>The next boundary after <paramref name="start"/>.</returns>
    /// <remarks>UAX #29 §4.1.1, rules WB1 to WB999.</remarks>
    internal static int NextBoundary(ReadOnlySpan<char> text, int start, bool tailorSouthEastAsian, out bool isWord)
    {
        byte value = Read(text, start, out int width);
        WordBreakProperty first = Property(value);
        isWord = (value & WordBreakData.WordCharacter) != 0;
        int i = start + width;

        // WB3, WB3a: CR × LF, and a break after any line break.
        if (first == WordBreakProperty.CR)
        {
            return i < text.Length && text[i] == '\n' ? i + 1 : i;
        }

        if (first is WordBreakProperty.LF or WordBreakProperty.Newline)
        {
            return i;
        }

        WordBreakProperty adjacent = first; // the character before i, for WB3c and WB3d
        WordBreakProperty last = first; // the last character WB4 does not ignore
        WordBreakProperty beforeLast = WordBreakProperty.Other; // the one before it, in this segment
        bool lastSouthEastAsian = (value & WordBreakData.SouthEastAsian) != 0;
        int regionalIndicators = first == WordBreakProperty.RegionalIndicator ? 1 : 0; // run ending at last, for WB15 and WB16
        while (i < text.Length)
        {
            byte nextValue = Read(text, i, out width);
            WordBreakProperty next = Property(nextValue);
            if (next is WordBreakProperty.CR or WordBreakProperty.LF or WordBreakProperty.Newline)
            {
                break; // WB3b
            }

            bool joins = (adjacent == WordBreakProperty.ZWJ && (nextValue & WordBreakData.Pictographic) != 0) // WB3c
                || (adjacent == WordBreakProperty.WSegSpace && next == WordBreakProperty.WSegSpace); // WB3d
            if (!joins && next is WordBreakProperty.Extend or WordBreakProperty.Format or WordBreakProperty.ZWJ)
            {
                // WB4: absorbed by the character before; the rules below see through it.
                adjacent = next;
                i += width;
                continue;
            }

            bool nextSouthEastAsian = (nextValue & WordBreakData.SouthEastAsian) != 0;
            if (!joins
                && !Joins(text, i + width, beforeLast, last, next, regionalIndicators)
                && !(tailorSouthEastAsian && lastSouthEastAsian && nextSouthEastAsian))
            {
                break; // WB999
            }

            isWord |= (nextValue & WordBreakData.WordCharacter) != 0;
            regionalIndicators = next == WordBreakProperty.RegionalIndicator ? regionalIndicators + 1 : 0;
            beforeLast = last;
            last = next;
            adjacent = next;
            lastSouthEastAsian = nextSouthEastAsian;
            i += width;
        }

        return i;
    }

    /// <summary>Whether rules WB5 to WB16 keep <paramref name="last"/> and <paramref name="next"/> together.</summary>
    /// <param name="text">The text.</param>
    /// <param name="after">Where the character after <paramref name="next"/> starts, for the rules that look ahead.</param>
    /// <param name="beforeLast">The character before <paramref name="last"/>, Extend, Format and ZWJ ignored.</param>
    /// <param name="last">The character before <paramref name="next"/>, Extend, Format and ZWJ ignored.</param>
    /// <param name="next">The character after the position.</param>
    /// <param name="regionalIndicators">The regional indicators in a row that end at <paramref name="last"/>.</param>
    private static bool Joins(ReadOnlySpan<char> text, int after, WordBreakProperty beforeLast, WordBreakProperty last, WordBreakProperty next, int regionalIndicators)
    {
        switch (last)
        {
            case WordBreakProperty.ALetter or WordBreakProperty.HebrewLetter:
                if (next is WordBreakProperty.ALetter or WordBreakProperty.HebrewLetter or WordBreakProperty.Numeric or WordBreakProperty.ExtendNumLet)
                {
                    return true; // WB5, WB9, WB13a
                }

                if (next is WordBreakProperty.MidLetter or WordBreakProperty.MidNumLet or WordBreakProperty.SingleQuote
                    && IsAHLetter(Following(text, after)))
                {
                    return true; // WB6
                }

                return last == WordBreakProperty.HebrewLetter
                    && (next == WordBreakProperty.SingleQuote // WB7a
                        || (next == WordBreakProperty.DoubleQuote && Following(text, after) == WordBreakProperty.HebrewLetter)); // WB7b
            case WordBreakProperty.Numeric:
                return next is WordBreakProperty.Numeric or WordBreakProperty.ALetter or WordBreakProperty.HebrewLetter or WordBreakProperty.ExtendNumLet // WB8, WB10, WB13a
                    || (next is WordBreakProperty.MidNum or WordBreakProperty.MidNumLet or WordBreakProperty.SingleQuote
                        && Following(text, after) == WordBreakProperty.Numeric); // WB12
            case WordBreakProperty.Katakana:
                return next is WordBreakProperty.Katakana or WordBreakProperty.ExtendNumLet; // WB13, WB13a
            case WordBreakProperty.ExtendNumLet:
                return next is WordBreakProperty.ALetter or WordBreakProperty.HebrewLetter or WordBreakProperty.Numeric or WordBreakProperty.Katakana
                    or WordBreakProperty.ExtendNumLet; // WB13b, WB13a
            case WordBreakProperty.MidLetter or WordBreakProperty.MidNumLet or WordBreakProperty.SingleQuote:
                return (IsAHLetter(beforeLast) && IsAHLetter(next)) // WB7
                    || (beforeLast == WordBreakProperty.Numeric && next == WordBreakProperty.Numeric && last != WordBreakProperty.MidLetter); // WB11
            case WordBreakProperty.MidNum:
                return beforeLast == WordBreakProperty.Numeric && next == WordBreakProperty.Numeric; // WB11
            case WordBreakProperty.DoubleQuote:
                return beforeLast == WordBreakProperty.HebrewLetter && next == WordBreakProperty.HebrewLetter; // WB7c
            case WordBreakProperty.RegionalIndicator:
                return next == WordBreakProperty.RegionalIndicator && (regionalIndicators & 1) == 1; // WB15, WB16
            default:
                return false;
        }
    }

    private static bool IsAHLetter(WordBreakProperty property) => property is WordBreakProperty.ALetter or WordBreakProperty.HebrewLetter;

    /// <summary>The property of the first character at or after <paramref name="at"/> that WB4 does not ignore; Other at the end.</summary>
    private static WordBreakProperty Following(ReadOnlySpan<char> text, int at)
    {
        while (at < text.Length)
        {
            WordBreakProperty property = Property(Read(text, at, out int width));
            if (property is not (WordBreakProperty.Extend or WordBreakProperty.Format or WordBreakProperty.ZWJ))
            {
                return property;
            }

            at += width;
        }

        return WordBreakProperty.Other;
    }

    private static WordBreakProperty Property(byte value) => (WordBreakProperty)(value & WordBreakData.PropertyMask);

    /// <summary>The table value of the code point at <paramref name="at"/>, and its width in UTF-16 code units; a lone surrogate is itself.</summary>
    private static byte Read(ReadOnlySpan<char> text, int at, out int width)
    {
        char c = text[at];
        if (char.IsHighSurrogate(c) && at + 1 < text.Length && char.IsLowSurrogate(text[at + 1]))
        {
            width = 2;
            return WordBreakData.Lookup(char.ConvertToUtf32(c, text[at + 1]));
        }

        width = 1;
        return WordBreakData.Lookup(c);
    }
}
