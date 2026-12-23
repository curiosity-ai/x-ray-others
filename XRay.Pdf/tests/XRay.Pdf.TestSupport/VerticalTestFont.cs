namespace XRay.Pdf.TestSupport;

/// <summary>
/// A 531-glyph subset of Noto Sans JP Regular 2.004 (SIL Open Font License 1.1, text beside it in <c>Fonts/</c>): ASCII, kana, CJK
/// punctuation and the kanji the vertical text tests set, with its <c>vhea</c>, <c>vmtx</c> and <c>VORG</c> tables and the
/// <c>vert</c> and <c>vrt2</c> features. Made with fontTools <c>pyftsubset</c>; see docs/specs-sources.md.
/// </summary>
public static class VerticalTestFont
{
    private static readonly Lazy<byte[]> Bytes = new(() =>
    {
        using Stream stream = typeof(VerticalTestFont).Assembly.GetManifestResourceStream("NotoSansJP-Vertical-Subset.otf")
            ?? throw new InvalidOperationException("The vertical test font is not embedded in the test support assembly.");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    });

    /// <summary>Gets the program: an OpenType font with CFF outlines.</summary>
    public static ReadOnlyMemory<byte> Program => Bytes.Value;

    /// <summary>Japanese text every glyph of which the subset has: a sentence from Natsume Sōseki's 吾輩は猫である (1905, public domain).</summary>
    public const string Sentence = "吾輩は猫である。名前はまだ無い。どこで生れたかとんと見当がつかぬ。";
}
