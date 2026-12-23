using XRay.Pdf.TestSupport;
using XRay.Pdf.Text;

namespace XRay.Pdf.Tests.Text;

/// <summary>
/// Tagged PDF reading through text extraction: soft hyphens (ISO 32000-2 §14.8.2.3), reverse-order show strings
/// (§14.8.2.5.3), and <c>Lang</c>, <c>Alt</c>, <c>ActualText</c> and <c>E</c> in marked-content property lists with the language
/// escapes of text strings (§14.9.2 to §14.9.5, §7.9.2.2.2).
/// </summary>
public sealed class TaggedSequenceTests
{
    private const string Sequences = "text-tagged-sequences.pdf";

    [Theory]
    [InlineData(TextReadingOrder.Structure)]
    [InlineData(TextReadingOrder.Content)]
    public void A_soft_hyphen_at_the_end_of_a_line_joins_the_word_in_the_plain_text(TextReadingOrder order)
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path(Sequences));

        TextPage text = document.Pages[0].ExtractText(new TextExtractionOptions().WithReadingOrder(order));

        Assert.StartsWith("The document is long.\n", text.PlainText, StringComparison.Ordinal);
        Assert.DoesNotContain('­', text.PlainText);
        Assert.Empty(document.Diagnostics);
    }

    [Fact]
    public void A_joined_line_starts_where_the_line_before_it_ends_and_the_word_keeps_its_soft_hyphen()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path(Sequences));

        TextPage text = document.Pages[0].ExtractText();

        TextLine first = text.Lines[0];
        TextLine second = text.Lines[1];
        Assert.Equal("The docu", text.GetLineText(first).ToString());
        Assert.Equal("ment is long.", text.GetLineText(second).ToString());
        Assert.Equal(first.PlainTextStart + first.PlainTextLength, second.PlainTextStart);

        // The glyph is still on the page: the word that ends the line has it, only the plain text drops it.
        Assert.Contains(text.Words, word => text.GetWordText(word).SequenceEqual("docu­"));
        Assert.Equal(text.Lines[1].PlainTextStart + text.Lines[1].PlainTextLength + 1, text.Lines[2].PlainTextStart);
    }

    [Fact]
    public void A_word_divided_by_a_soft_hyphen_is_found_as_one_word()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path(Sequences));

        TextPage text = document.Pages[0].ExtractText();

        TextMatch match = Assert.Single(text.Find(new TextQuery("document")));
        Assert.Equal(2, match.Quads.Count);
    }

    [Theory]
    [InlineData(TextReadingOrder.Structure)]
    [InlineData(TextReadingOrder.Content)]
    public void Show_strings_in_a_ReversedChars_sequence_are_read_last_character_first(TextReadingOrder order)
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path(Sequences));

        TextPage text = document.Pages[0].ExtractText(new TextExtractionOptions().WithReadingOrder(order));

        // ( olleH) then ( .dlrow), the second string to the left of the first: the EXAMPLE of 14.8.2.5.3.
        Assert.Equal("Hello world.", text.GetLineText(text.Lines[2]).ToString());
        TextGlyph[] reversed = [.. text.Glyphs.Where(static glyph => glyph.Flags.HasFlag(TextGlyphFlags.Reversed))];
        Assert.Equal(13, reversed.Length);
        Assert.Equal("Hello world. ", string.Concat(reversed.Select(glyph => text.GetGlyphText(glyph).ToString())));

        // Each string is reversed by itself: its glyphs keep their places, so they now run from right to left.
        Assert.True(reversed[0].Origin.X > reversed[4].Origin.X);
        Assert.True(reversed[5].Origin.X > reversed[6].Origin.X);
        Assert.Equal(["Hello", "world."], text.Words.Where(word => text.Glyphs[word.GlyphStart].Flags.HasFlag(TextGlyphFlags.Reversed)).Select(word => text.GetWordText(word).ToString()));
    }

    [Theory]
    [InlineData(TextReadingOrder.Structure)]
    [InlineData(TextReadingOrder.Content)]
    public void A_property_list_Lang_is_the_language_of_the_glyphs_in_its_sequence(TextReadingOrder order)
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path(Sequences));

        TextPage text = document.Pages[0].ExtractText(new TextExtractionOptions().WithReadingOrder(order));

        TextLine line = text.Lines[3];
        Assert.Equal("Said bonjour to * and Dr. Who", text.GetLineText(line).ToString());
        string?[] languages = [.. text.Glyphs.Skip(line.GlyphStart).Take(line.GlyphCount).Select(static glyph => glyph.Language)];
        string? prevailing = order == TextReadingOrder.Structure ? "en-US" : languages[0];
        Assert.Equal(Enumerable.Repeat(prevailing, 5), languages[..5]);
        Assert.Equal(Enumerable.Repeat("fr-FR", 7), languages[5..12]);
        Assert.All(languages[12..], language => Assert.Equal(prevailing, language));
    }

    [Theory]
    [InlineData(TextReadingOrder.Structure)]
    [InlineData(TextReadingOrder.Content)]
    public void An_ActualText_that_starts_with_a_language_escape_gives_its_text_that_language(TextReadingOrder order)
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path(Sequences));

        TextPage text = document.Pages[0].ExtractText(new TextExtractionOptions().WithReadingOrder(order));

        TextGlyph replacement = Assert.Single(text.Glyphs, glyph => glyph.Flags.HasFlag(TextGlyphFlags.ActualText) && glyph.TextLength > 0);
        Assert.Equal("Hola", text.GetGlyphText(replacement).ToString());
        Assert.Equal("es", replacement.Language);
        Assert.Equal("Hola", text.GetLineText(text.Lines[4]).ToString());
    }

    [Fact]
    public void Property_list_Alt_and_E_are_left_alone_unless_asked_for()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path(Sequences));

        TextPage text = document.Pages[0].ExtractText();

        Assert.Equal("The document is long.\nHello world.\nSaid bonjour to * and Dr. Who\nHola\n*", text.PlainText);
        Assert.DoesNotContain(text.Glyphs, static glyph => (glyph.Flags & (TextGlyphFlags.AlternateDescription | TextGlyphFlags.Expansion)) != 0);
    }

    [Theory]
    [InlineData(TextReadingOrder.Structure, "The document is long.\nHello world.\nSaid bonjour to a star and Doctor Who\nHola\nStern")]
    [InlineData(TextReadingOrder.Content, "The document is long.\nHello world.\nSaid bonjour to a star and Doctor Who\nHola\n*")]
    public void Property_list_Alt_and_E_replace_their_sequences_on_request(TextReadingOrder order, string expected)
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path(Sequences));

        TextPage text = document.Pages[0].ExtractText(
            new TextExtractionOptions().WithReadingOrder(order).WithAlternateDescriptions().WithExpansions());

        // The last line's Alt is its structure element's, so content order, which applies no structure, leaves it alone.
        Assert.Equal(expected, text.PlainText);
        TextGlyph expansion = Assert.Single(text.Glyphs, glyph => glyph.Flags.HasFlag(TextGlyphFlags.Expansion) && glyph.TextLength > 0);
        Assert.Equal("Doctor", text.GetGlyphText(expansion).ToString());
        Assert.Contains(text.Glyphs, glyph => glyph.Flags.HasFlag(TextGlyphFlags.AlternateDescription) && text.GetGlyphText(glyph).SequenceEqual("a star"));
    }

    [Fact]
    public void An_element_Alt_that_starts_with_a_language_escape_gives_its_text_that_language()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path(Sequences));

        TextPage text = document.Pages[0].ExtractText(new TextExtractionOptions().WithAlternateDescriptions());

        TextGlyph alternate = Assert.Single(text.Glyphs, glyph => text.GetGlyphText(glyph).SequenceEqual("Stern"));
        Assert.True(alternate.Flags.HasFlag(TextGlyphFlags.AlternateDescription));
        Assert.Equal("de-CH", alternate.Language);
    }
}
