using System.Text;

namespace XRay.Pdf.TestSupport;

/// <summary>
/// Pages of text in the corpus's minimal TrueType font. Apart from <see cref="ContentSamples"/> because it reads the corpus, which
/// the projects that link that file do not have.
/// </summary>
public static class TrueTypeTextSamples
{
    /// <summary>
    /// A page like <see cref="ContentSamples.OnePage"/>'s whose font /F1 is the two-glyph TrueType font of text-truetype-embedded.pdf: H, and I,
    /// a rectangle from (100, 0) to (300, 700) in an em of 1000, 800 and 400 wide. <paramref name="objects"/> are numbered from 8.
    /// </summary>
    public static byte[] Page(string content, string resources = "", params string[] objects)
    {
        string source = Encoding.Latin1.GetString(Corpus.Bytes("text-truetype-embedded.pdf"));
        int program = source.IndexOf("stream\n", source.IndexOf("7 0 obj", StringComparison.Ordinal), StringComparison.Ordinal) + "stream\n".Length;
        return ContentSamples.OnePage(
            Encoding.Latin1.GetBytes(content),
            "/Font << /F1 5 0 R >> " + resources,
            [
                "<< /Type /Font /Subtype /TrueType /BaseFont /BroadsideMinimal /FirstChar 72 /LastChar 73 /Widths [800 400] /Encoding /WinAnsiEncoding /FontDescriptor 6 0 R >>",
                "<< /Type /FontDescriptor /FontName /BroadsideMinimal /Flags 32 /FontBBox [0 0 700 700] /ItalicAngle 0 /Ascent 800 /Descent -200 /CapHeight 700 /StemV 200 /FontFile2 7 0 R >>",
                ContentSamples.Stream(source.Substring(program, 768), "/Length1 768"),
                .. objects,
            ]);
    }
}
