using XRay.Pdf.Objects;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.OptionalContent;

/// <summary>
/// Sanitizing optional content inside nested content: a tiling pattern's cell (<c>optional-content-pattern.pdf</c>),
/// a Type 3 glyph description shared by pages that resolve its names differently (<c>optional-content-type3.pdf</c>) and image
/// alternates (<c>image-alternates.pdf</c>). ISO 32000-2 §8.7.3.1, §9.6.4, §8.9.5.4 and §8.11.3.
/// </summary>
public sealed class SanitizeNestedOptionalContentTests
{
    private static readonly CosName OC = new("OC");
    private static readonly CosName Alternates = new("Alternates");
    private static readonly CosName XObject = new("XObject");
    private static readonly CosName Font = new("Font");
    private static readonly CosName Pattern = new("Pattern");
    private static readonly CosName CharProcs = new("CharProcs");

    [Fact]
    public void Remove_hidden_empties_the_hidden_section_of_a_pattern_cell()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Bytes("optional-content-pattern.pdf"));

        PdfSanitization result = document.Sanitize();

        string cell = Decode(document, PatternStream(document));
        Assert.Contains("/OC /s BDC", cell, StringComparison.Ordinal);
        Assert.DoesNotContain("/OC /h", cell, StringComparison.Ordinal);
        Assert.DoesNotContain("10 10 10 10 re f", cell, StringComparison.Ordinal);
        Assert.Contains("hidden content operators (optional content): 1", result.Removed);
        Assert.Contains("optional content markers (BDC /OC … EMC): 1", result.Removed);
        Assert.Contains("optional content groups: 1", result.Removed);
    }

    [Fact]
    public void Flatten_visible_leaves_no_marker_in_a_pattern_cell()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Bytes("optional-content-pattern.pdf"));

        _ = document.Sanitize(new PdfSanitizeOptions().WithOptionalContent(PdfSanitizeOptionalContent.FlattenVisible));

        string cell = Decode(document, PatternStream(document));
        Assert.DoesNotContain("/OC", cell, StringComparison.Ordinal);
        Assert.Contains("0 0 10 10 re f", cell, StringComparison.Ordinal);
        Assert.DoesNotContain("10 10 10 10 re f", cell, StringComparison.Ordinal);
        Assert.Null(document.OptionalContent);
    }

    [Fact]
    public void Remove_hidden_rewrites_a_shared_resourceless_glyph_once_per_page_that_resolves_it_differently()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Bytes("optional-content-type3.pdf"));

        _ = document.Sanitize();

        // Page 1 names the hidden group /L: the glyph in place lost its right half. Page 2's /L is shown: it gets a copy of the
        // font whose glyph still paints it, under a copy of its Font dictionary.
        CosDictionary first = Type3Font(document, 0);
        CosDictionary second = Type3Font(document, 1);
        Assert.NotSame(first, second);
        string hidden = Decode(document, Glyph(document, first));
        string shown = Decode(document, Glyph(document, second));
        Assert.StartsWith("1000 0 d0", hidden, StringComparison.Ordinal);
        Assert.DoesNotContain("500 0 500 1000 re f", hidden, StringComparison.Ordinal);
        Assert.Contains("/OC /L BDC 500 0 500 1000 re f EMC", shown, StringComparison.Ordinal);
    }

    [Fact]
    public void Flatten_visible_gives_each_page_the_glyph_it_showed_without_markers()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Bytes("optional-content-type3.pdf"));

        _ = document.Sanitize(new PdfSanitizeOptions().WithOptionalContent(PdfSanitizeOptionalContent.FlattenVisible));

        string hidden = Decode(document, Glyph(document, Type3Font(document, 0)));
        string shown = Decode(document, Glyph(document, Type3Font(document, 1)));
        Assert.DoesNotContain("/OC", hidden, StringComparison.Ordinal);
        Assert.DoesNotContain("/OC", shown, StringComparison.Ordinal);
        Assert.DoesNotContain("500 0 500 1000 re f", hidden, StringComparison.Ordinal);
        Assert.Contains("500 0 500 1000 re f", shown, StringComparison.Ordinal);
    }

    [Fact]
    public void A_glyph_that_resolves_alike_on_every_page_is_not_copied()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Bytes("optional-content-type3.pdf"));
        var properties = (CosDictionary)document.Resolve(document.Pages[1].Resources![new CosName("Properties")]);
        properties[new CosName("L")] = ((CosDictionary)document.Resolve(document.Pages[0].Resources![new CosName("Properties")]))[new CosName("L")];

        _ = document.Sanitize();

        Assert.Same(Type3Font(document, 0), Type3Font(document, 1));
    }

    [Fact]
    public void Remove_hidden_paints_the_shown_alternate_directly_and_drops_hidden_alternates()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Bytes("image-alternates.pdf"));
        CosDictionary xobjects = XObjects(document);
        CosObject cyan = ((CosArray)document.Resolve(Image(document, xobjects, "Im3").Dictionary[Alternates])).Select(item => ((CosDictionary)document.Resolve(item))[new CosName("Image")]).Last();
        CosStream grey = Image(document, xobjects, "Im4");

        PdfSanitization result = document.Sanitize();

        // Im3: the red base is hidden, the magenta alternate too; cyan is what showed, and the name now paints it.
        Assert.Same(document.Resolve(cyan), Image(document, xobjects, "Im3"));
        Assert.Contains("hidden images replaced by their alternates (optional content): 1", result.Removed);
        // Im4: its only alternate is hidden; it goes, and Alternates with it.
        Assert.False(grey.Dictionary.ContainsKey(Alternates));
        Assert.Contains("hidden alternate images (optional content): 1", result.Removed);
        // Im1 and Im2 are untouched.
        Assert.True(Image(document, xobjects, "Im1").Dictionary.ContainsKey(Alternates));
        Assert.True(Image(document, xobjects, "Im2").Dictionary.ContainsKey(OC));
    }

    [Fact]
    public void Flatten_visible_leaves_no_optional_content_on_images_or_alternates()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Bytes("image-alternates.pdf"));

        _ = document.Sanitize(new PdfSanitizeOptions().WithOptionalContent(PdfSanitizeOptionalContent.FlattenVisible));

        Assert.Null(document.OptionalContent);
        Assert.DoesNotContain(Security.SanitizeTests.ReachableDictionaries(document), dictionary => dictionary.ContainsKey(OC));
    }

    private static CosStream PatternStream(PdfDocument document) =>
        (CosStream)document.Resolve(((CosDictionary)document.Resolve(document.Pages[0].Resources![Pattern]))[new CosName("P")]);

    private static CosDictionary Type3Font(PdfDocument document, int page) =>
        (CosDictionary)document.Resolve(((CosDictionary)document.Resolve(document.Pages[page].Resources![Font]))[new CosName("T")]);

    private static CosStream Glyph(PdfDocument document, CosDictionary font) =>
        (CosStream)document.Resolve(((CosDictionary)document.Resolve(font[CharProcs]))[new CosName("a")]);

    private static CosDictionary XObjects(PdfDocument document) => (CosDictionary)document.Resolve(document.Pages[0].Resources![XObject]);

    private static CosStream Image(PdfDocument document, CosDictionary xobjects, string name) => (CosStream)document.Resolve(xobjects[new CosName(name)]);

    private static string Decode(PdfDocument document, CosStream stream) => System.Text.Encoding.Latin1.GetString(document.DecodeStream(stream).Span);
}
