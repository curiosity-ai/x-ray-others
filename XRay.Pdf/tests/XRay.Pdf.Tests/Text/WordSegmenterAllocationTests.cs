using XRay.Pdf.Tests.Document;
using XRay.Pdf.TestSupport;
using XRay.Pdf.Text;

namespace XRay.Pdf.Tests.Text;

/// <summary>
/// Word segmentation allocates nothing per token (CLAUDE.md, "Code conventions", issue 856 upstream): finding the boundaries reads the text
/// in place, and each token is a view over the text, so tokenizing into a reused list allocates nothing. <c>WordSegmentationBenchmarks</c> in
/// <c>bench/XRay.Pdf.Benchmarks</c> is the measuring half.
/// </summary>
[Collection(HeavyTestCollection.Name)]
public sealed class WordSegmenterAllocationTests
{
    private static readonly string Text = string.Concat(Enumerable.Repeat(
        "the quick brown fox's 3,141.59 e.g. snake_case αβγ צה\"ל ภาษาไทยง่าย 漢字テキストとひらがな \U0001F469‍\U0001F4BB \U0001F1EB\U0001F1F7 ",
        200));

    [Fact]
    public void Finding_every_boundary_of_ten_thousand_characters_allocates_nothing()
    {
        int words = 0;

        long allocated = Allocations.Measure(() =>
        {
            words = 0;
            for (int start = 0; start < Text.Length;)
            {
                start = WordSegmenter.NextBoundary(Text, start, tailorSouthEastAsian: true, out bool isWord);
                words += isWord ? 1 : 0;
            }
        });

        Assert.True(words > 2_000, $"Only {words} words.");
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void Tokenizing_into_a_reused_list_allocates_nothing_as_each_token_is_a_view_over_the_text()
    {
        var tokens = new List<IndexToken>(4_096);
        WordSegmenter.Tokenize(Text, 0, tokens);
        int count = tokens.Count;

        long allocated = Allocations.Measure(() =>
        {
            tokens.Clear();
            WordSegmenter.Tokenize(Text, 0, tokens);
        });

        Assert.True(count > 2_000, $"Only {count} tokens.");
        Assert.Equal(0, allocated);
        Assert.True(tokens[0].Span.SequenceEqual("the"));
    }
}
