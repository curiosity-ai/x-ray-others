using System.Globalization;
using System.Text;
using XRay.Pdf.Text;

namespace XRay.Pdf.Tests.Text;

/// <summary>Word boundaries of UAX #29 from the generated Unicode 16.0.0 table, checked by the Unicode conformance test.</summary>
public sealed class WordSegmenterTests
{
    private const string TestFile = "WordBreakTest-16.0.0.txt";

    [Fact]
    public void Every_line_of_the_unicode_word_break_test_finds_its_boundaries()
    {
        int lines = 0;
        var failures = new List<string>();
        foreach (string line in TestFileLines())
        {
            (string text, List<int> expected) = Parse(line);
            var actual = new List<int> { 0 };
            for (int start = 0; start < text.Length;)
            {
                start = WordSegmenter.NextBoundary(text, start, tailorSouthEastAsian: false, out _);
                actual.Add(start);
            }

            if (!actual.SequenceEqual(expected))
            {
                failures.Add($"{line}: got {string.Join(',', actual)}");
            }

            lines++;
        }

        Assert.Equal(1826, lines); // every test line of the file, none skipped
        Assert.Empty(failures);
    }

    [Fact]
    public void The_table_is_of_the_unicode_version_the_runtime_implements()
    {
        Assert.Equal("16.0.0", WordBreakData.UnicodeVersion);

        // U+1C89, CYRILLIC CAPITAL LETTER TJE, is new in Unicode 16.0: a letter to the runtime and ALetter in the table.
        Assert.Equal(UnicodeCategory.UppercaseLetter, CharUnicodeInfo.GetUnicodeCategory(0x1C89));
        Assert.Equal(WordBreakProperty.ALetter, (WordBreakProperty)(WordBreakData.Lookup(0x1C89) & WordBreakData.PropertyMask));

        // The folded planes: tags and variation selectors of plane 14 are Extend; planes 4 to 13 and private use are Other.
        Assert.Equal(WordBreakProperty.Extend, (WordBreakProperty)(WordBreakData.Lookup(0xE0100) & WordBreakData.PropertyMask));
        Assert.Equal(WordBreakProperty.Format, (WordBreakProperty)(WordBreakData.Lookup(0xE0001) & WordBreakData.PropertyMask));
        Assert.Equal(0, WordBreakData.Lookup(0x50000));
        Assert.Equal(0, WordBreakData.Lookup(0x10FFFF));
    }

    [Fact]
    public void The_committed_test_data_is_the_unicode_file_without_its_comments_when_that_file_is_present()
    {
        // Specs/References is local only (see tools/WordBreakData/README.md); CI checks the committed data through the test above.
        string? upstream = FindUpstreamTestFile();
        if (upstream is null)
        {
            return;
        }

        string[] expected = [.. File.ReadAllLines(upstream).Select(static line => (line.IndexOf('#', StringComparison.Ordinal) is var hash and >= 0 ? line[..hash] : line).Trim()).Where(static line => line.Length > 0)];
        Assert.Equal(expected, TestFileLines());
    }

    [Fact]
    public void Index_tokens_group_south_east_asian_runs_and_leave_out_emoji_and_flags()
    {
        // Thai has no spaces between words; without a dictionary a run of its letters, marks included, is one token.
        // (Normalized: folding diacritics drops the tone mark of the second word.)
        Assert.Equal(
            new[] { "ภาษาไทย", "ง่าย", "abc" }.Select(static word => PageIndexText.Normalize(word)),
            PageIndexText.Tokenize("ภาษาไทย ง่าย abc").Select(static token => token.Text));
        Assert.Equal(7, WordSegmenter.NextBoundary("ภาษาไทย", 0, tailorSouthEastAsian: true, out bool isWord));
        Assert.True(isWord);

        // The default rules break between every two Thai letters (the conformance test runs without the tailoring).
        Assert.Equal(1, WordSegmenter.NextBoundary("ภาษาไทย", 0, tailorSouthEastAsian: false, out isWord));
        Assert.True(isWord);

        // An emoji ZWJ sequence (WB3c) and a pair of regional indicators (WB15) are segments without a letter: not tokens.
        string text = "a\U0001F469‍\U0001F4BBb \U0001F1EB\U0001F1F7\U0001F1E9 c";
        Assert.Equal(["a", "b", "c"], PageIndexText.Tokenize(text).Select(static token => token.Text));
        int flag = text.IndexOf('\uD83C', StringComparison.Ordinal);
        Assert.Equal(flag + 4, WordSegmenter.NextBoundary(text, flag, tailorSouthEastAsian: true, out bool flagIsWord));
        Assert.False(flagIsWord);

        // Hebrew keeps its quotes (WB7a to WB7c); Katakana joins (WB13), Hiragana and Han do not.
        Assert.Equal(["צה\"ל", "ג'"], PageIndexText.Tokenize("צה\"ל ג'").Select(static token => token.Text));
        Assert.Equal(["カタカナ", "ひ", "ら", "漢"], PageIndexText.Tokenize("カタカナひら漢").Select(static token => token.Text));
    }

    /// <summary>The test lines of the committed conformance data, comments and blank lines left out.</summary>
    internal static IEnumerable<string> TestFileLines()
    {
        foreach (string line in File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Text", "Data", TestFile), Encoding.UTF8))
        {
            if (line.Length > 0 && line[0] != '#')
            {
                yield return line;
            }
        }
    }

    /// <summary>The text of a test line and the boundaries it expects, in UTF-16 code units.</summary>
    internal static (string Text, List<int> Boundaries) Parse(string line)
    {
        var text = new StringBuilder();
        var boundaries = new List<int>();
        foreach (string field in line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            switch (field)
            {
                case "÷":
                    boundaries.Add(text.Length);
                    break;
                case "×":
                    break;
                default:
                    text.Append(char.ConvertFromUtf32(int.Parse(field, NumberStyles.HexNumber, CultureInfo.InvariantCulture)));
                    break;
            }
        }

        return (text.ToString(), boundaries);
    }

    private static string? FindUpstreamTestFile()
    {
        for (string? directory = AppContext.BaseDirectory; directory is not null; directory = Path.GetDirectoryName(directory))
        {
            if (File.Exists(Path.Combine(directory, "Broadside.slnx")))
            {
                string path = Path.Combine(directory, "Specs", "References", "WordBreakTest.txt");
                return File.Exists(path) ? path : null;
            }
        }

        return null;
    }
}
