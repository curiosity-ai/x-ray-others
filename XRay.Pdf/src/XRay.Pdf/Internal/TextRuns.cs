using System.Text;

namespace XRay.Pdf.Internal;

/// <summary>A stretch of a line whose characters all advance in one direction.</summary>
internal readonly record struct TextRun(Rune[] Text, bool RightToLeft);

/// <summary>
/// Splits a line in reading order into runs from left to right. A cut-down form of the Unicode bidirectional
/// algorithm, enough for the lines a text recognizer returns: strong characters and digits set the direction,
/// everything else takes that of its neighbours, or of the line where they differ.
/// </summary>
internal static class TextRuns
{
    public static List<TextRun> Split(string line)
    {
        Rune[] text = line.EnumerateRunes().ToArray();
        if (!text.Any(IsRightToLeft)) return [new TextRun(text, false)];

        bool lineIsRightToLeft = false;
        var directions = new bool?[text.Length];
        for (int i = 0; i < text.Length; i++)
            directions[i] = IsRightToLeft(text[i]) ? true : Rune.IsLetterOrDigit(text[i]) ? false : null;
        foreach (Rune rune in text)
        {
            if (!IsRightToLeft(rune) && !Rune.IsLetter(rune)) continue;
            lineIsRightToLeft = IsRightToLeft(rune);
            break;
        }

        for (int i = 0; i < text.Length;)
        {
            if (directions[i] is not null) { i++; continue; }
            int end = i;
            while (end < text.Length && directions[end] is null) end++;
            bool before = i == 0 ? lineIsRightToLeft : directions[i - 1]!.Value;
            bool after  = end == text.Length ? lineIsRightToLeft : directions[end]!.Value;
            for (; i < end; i++) directions[i] = before == after ? before : lineIsRightToLeft;
        }

        var runs = new List<TextRun>();
        for (int i = 0; i < text.Length;)
        {
            int end = i;
            while (end < text.Length && directions[end] == directions[i]) end++;
            runs.Add(new TextRun(text[i..end], directions[i]!.Value));
            i = end;
        }

        if (lineIsRightToLeft) runs.Reverse();
        return runs;
    }

    // Hebrew to Arabic Extended-A, the presentation forms, and the right-to-left blocks above U+FFFF.
    // Arabic digits are written from left to right.
    private static bool IsRightToLeft(Rune rune) =>
        rune.Value is >= 0x0590 and <= 0x08FF and not (>= 0x0660 and <= 0x066C) and not (>= 0x06F0 and <= 0x06F9)
            or 0x200F or >= 0xFB1D and <= 0xFDFF or >= 0xFE70 and <= 0xFEFE or >= 0x10800 and <= 0x10FFF or >= 0x1E800 and <= 0x1EFFF;
}
