using System.Runtime.CompilerServices;
using XRay.Pdf.Graphics;
using XRay.Pdf.Tests.Document;
using XRay.Pdf.TestSupport;
using XRay.Pdf.Text;

namespace XRay.Pdf.Tests.Text;

/// <summary>Indexable text output: normalized page text, word tokens with offsets, and stored hits back to quads.</summary>
public sealed class IndexTextTests
{
    [Fact]
    public void Normalization_matches_core_search_so_every_token_is_found_by_a_literal_query_at_its_place()
    {
        using PdfDocument document = PdfDocument.Open(Pages(["Café CAFE Naïve", "résumé x-ray"]));
        PageIndexText index = document.Pages[0].ExtractIndexText();

        Assert.Equal("cafe cafe naive resume x-ray", index.Text);
        Assert.Equal(["cafe", "cafe", "naive", "resume", "x", "ray"], index.Tokens.Select(token => token.Text));
        Assert.Equal("cafe naive", PageIndexText.Normalize("  CAFÉ\n  naïve "));
        foreach (IGrouping<string, IndexToken> word in index.Tokens.GroupBy(token => token.Text))
        {
            // Core search, folding the same way, finds each indexed word as often as it was indexed.
            Assert.Equal(word.Count(), document.Pages[0].FindText(new TextQuery(word.Key).WithWholeWord()).Count);
        }

        // The same text, case and diacritics kept: folding only what is asked for, as a query with MatchCase and MatchDiacritics.
        PageIndexText exact = document.Pages[0].ExtractIndexText(new IndexOptions().WithFoldCase(false).WithFoldDiacritics(false));
        Assert.Equal("Cafe\u0301 CAFE Nai\u0308ve re\u0301sume\u0301 x-ray", exact.Text); // decomposed, as core search folds
        Assert.Equal(PageIndexText.Normalize("Café", new IndexOptions().WithFoldCase(false).WithFoldDiacritics(false)), exact.Tokens[0].Text);
        Assert.Empty(document.Diagnostics);
    }

    [Fact]
    public void Quads_of_a_stored_hit_equal_the_quads_core_search_highlights_for_the_same_text()
    {
        using PdfDocument document = PdfDocument.Open(Pages(["alpha beta", "gamma delta beta"]));
        PageIndexText index = document.Pages[0].ExtractIndexText();
        IReadOnlyList<TextMatch> betas = document.Pages[0].FindText(new TextQuery("beta").WithWholeWord());

        IndexToken[] tokens = [.. index.Tokens.Where(token => token.Text == "beta")];
        Assert.Equal(2, tokens.Length);
        for (int i = 0; i < tokens.Length; i++)
        {
            Assert.Equal(0, tokens[i].PageIndex);
            Assert.Equal(betas[i].Quads, index.GetQuads(tokens[i].Start, tokens[i].Length));
        }

        // A phrase across the line break: one quad per line, as core search has them.
        int start = index.Text.IndexOf("beta gamma", StringComparison.Ordinal);
        TextMatch phrase = Assert.Single(document.Pages[0].FindText(new TextQuery("beta gamma")));
        IReadOnlyList<Quad> quads = index.GetQuads(start, "beta gamma".Length);
        Assert.Equal(2, quads.Count);
        Assert.Equal(phrase.Quads, quads);

        Assert.Empty(index.GetQuads(start, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => index.GetQuads(-1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => index.GetQuads(index.Text.Length - 1, 2));
    }

    [Fact]
    public void A_word_hyphenated_at_a_line_end_is_one_token_whose_quads_cover_both_lines()
    {
        using PdfDocument document = PdfDocument.Open(Pages(["an exam-", "ple and Jean-", "Paul"]));
        PageIndexText index = document.Pages[0].ExtractIndexText();

        Assert.Equal("an example and jean- paul", index.Text);
        Assert.Equal(["an", "example", "and", "jean", "paul"], index.Tokens.Select(token => token.Text));
        IndexToken example = index.Tokens[1];
        IReadOnlyList<Quad> quads = index.GetQuads(example.Start, example.Length);
        Assert.Equal(2, quads.Count);
        Assert.Equal(document.Pages[0].FindText(new TextQuery("exam-")).Single().Quads[0], quads[0]);
        Assert.Equal(document.Pages[0].FindText(new TextQuery("ple")).Single().Quads[0], quads[1]);

        PageIndexText unjoined = document.Pages[0].ExtractIndexText(new IndexOptions().WithJoinHyphenation(false));
        Assert.Equal(["an", "exam", "ple", "and", "jean", "paul"], unjoined.Tokens.Select(token => token.Text));
    }

    [Fact]
    public void Words_follow_the_word_boundary_rules_and_ideographs_are_one_token_each()
    {
        Assert.Equal(
            ["漢", "字", "テキスト", "と", "pdf", "2.0", "don't", "e.g", "3,141.5", "snake_case"],
            PageIndexText.Tokenize("漢字テキストとPDF 2.0, don't (e.g. 3,141.5) snake_case!").Select(token => token.Text));

        IReadOnlyList<IndexToken> tokens = PageIndexText.Tokenize("ＡＢ ﬁne");
        Assert.Equal(["ab", "fine"], tokens.Select(token => token.Text)); // compatibility characters fold first
        Assert.All(tokens, token => Assert.Equal(-1, token.PageIndex));
        Assert.Equal(3, tokens[1].Start);
        Assert.Empty(PageIndexText.Tokenize(" -- ... __ "));
    }

    [Fact]
    public void A_token_is_a_view_over_the_text_equal_to_a_token_made_from_its_word()
    {
        IndexToken token = PageIndexText.Tokenize("alpha beta")[1];

        Assert.True(token.Span.SequenceEqual("beta"));
        Assert.Equal("beta", token.Text);
        Assert.Equal(new IndexToken("beta", -1, 6, 4), token);
        Assert.Equal(new IndexToken("beta", -1, 6, 4).GetHashCode(), token.GetHashCode());
        Assert.NotEqual(new IndexToken("beta", -1, 0, 4), token);
        Assert.True(token != new IndexToken("bets", -1, 6, 4));
        (string text, int page, int start, int length) = token;
        Assert.Equal(("beta", -1, 6, 4), (text, page, start, length));
        Assert.Equal("IndexToken { Text = beta, PageIndex = -1, Start = 6, Length = 4 }", token.ToString());

        Assert.Equal(string.Empty, default(IndexToken).Text);
        Assert.Throws<ArgumentException>(() => new IndexToken("beta", -1, 6, 3));
        Assert.Throws<ArgumentNullException>(() => new IndexToken(null!, -1, 6, 4));
    }

    [Fact]
    public void Artifacts_are_left_out_unless_asked_for_and_an_empty_page_has_no_tokens()
    {
        string content = "BT /F1 12 Tf 72 700 Td (Body) Tj ET /Artifact BMC BT /F1 12 Tf 72 40 Td (Footer) Tj ET EMC";
        using PdfDocument document = PdfDocument.Open(Build([content, "BT ET"]));

        Assert.Equal(["body"], document.Pages[0].ExtractIndexText().Tokens.Select(token => token.Text));
        Assert.Equal(["body", "footer"], document.Pages[0].ExtractIndexText(new IndexOptions().WithArtifacts()).Tokens.Select(token => token.Text));

        PageIndexText empty = document.Pages[1].ExtractIndexText();
        Assert.Equal(1, empty.PageIndex);
        Assert.Empty(empty.Text);
        Assert.Empty(empty.Tokens);
    }

    [Fact]
    public void The_document_yields_pages_in_order_and_keeps_none_of_them_after_the_next_is_read()
    {
        string[][] pages = [.. Enumerable.Range(0, 120).Select(page => new[] { $"page{page} alpha beta gamma", "delta epsilon zeta eta theta" })];
        using PdfDocument document = PdfDocument.Open(Pages(pages));

        (int count, int retained) = Enumerate(document);

        Assert.Equal(120, count);
        Assert.Equal(0, retained);
    }

    /// <summary>Enumerates the document's index text, after each page counting the earlier pages still alive once collected.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (int Count, int Retained) Enumerate(PdfDocument document)
    {
        var earlier = new List<WeakReference>();
        int count = 0, retained = 0;
        foreach (PageIndexText page in document.ExtractIndexText())
        {
            Assert.Equal(count, page.PageIndex);
            Assert.Equal($"page{count}", page.Tokens[0].Text);
            if (count % 20 == 19)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                retained = Math.Max(retained, earlier.Count(reference => reference.IsAlive));
            }

            earlier.Add(new WeakReference(page));
            count++;
        }

        return (count, retained);
    }

    /// <summary>A file of Letter pages, each showing its lines in Helvetica 12 (WinAnsiEncoding) from (72, 700) down 14 points a line.</summary>
    private static byte[] Pages(params string[][] pages) =>
        Build([.. pages.Select(lines => "BT /F1 12 Tf 14 TL 72 700 Td" + string.Concat(lines.Select((line, i) => (i == 0 ? " (" : " T* (") + line + ") Tj")) + " ET")]);

    /// <summary>A file of Letter pages with the given content streams and Helvetica (WinAnsiEncoding) as /F1.</summary>
    private static byte[] Build(string[] contents)
    {
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            $"<< /Type /Pages /Kids [{string.Join(' ', contents.Select((_, i) => $"{4 + (2 * i)} 0 R"))}] /Count {contents.Length} >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
        };
        foreach (string content in contents)
        {
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 3 0 R >> >> /Contents {objects.Count + 2} 0 R >>");
            objects.Add(Content.ContentPdf.Stream(content));
        }

        return new TestPdf().Build([.. objects]);
    }
}
