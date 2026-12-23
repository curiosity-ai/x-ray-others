using System.Globalization;
using System.Text;

namespace XRay.Pdf.TestSupport;

/// <summary>
/// Tagged pages with one figure each (ISO 32000-2 §14.7, §14.8.4.8.5), for the HTML export of figures: a paragraph, then a
/// <c>Figure</c> element whose marked-content sequence paints an image XObject or draws paths, followed by a <c>Caption</c>.
/// </summary>
public static class FigureSamples
{
    /// <summary>The paths of a small bar chart: an axis and three filled bars in 72 500 to 272 600.</summary>
    public const string BarChart = "0.5 w 72 500 m 272 500 l S 0.2 0.4 0.8 rg 82 500 40 60 re f 0.8 0.2 0.2 rg 142 500 40 90 re f 0.2 0.7 0.3 rg 202 500 40 30 re f";

    /// <summary>Builds a tagged page whose figure paints the image XObject <paramref name="image"/> through <paramref name="matrix"/>.</summary>
    /// <param name="image">The image XObject object, such as <see cref="ContentSamples.Stream"/> gives.</param>
    /// <param name="matrix">The <c>cm</c> operands placing the unit square of the image.</param>
    /// <param name="alt">The figure's <c>Alt</c>, or <see langword="null"/> for none.</param>
    /// <returns>The file.</returns>
    public static byte[] Image(string image, string matrix = "120 0 0 90 72 500", string? alt = "A photo") =>
        Build($"q {matrix} cm /Im1 Do Q", alt, image);

    /// <summary>Builds a tagged page whose figure draws <paramref name="paths"/>, with <c>BBox</c> <paramref name="box"/>.</summary>
    /// <param name="paths">The path operators.</param>
    /// <param name="alt">The figure's <c>Alt</c>, or <see langword="null"/> for none.</param>
    /// <param name="box">The figure's <c>BBox</c> attribute.</param>
    /// <returns>The file.</returns>
    public static byte[] Vector(string paths = BarChart, string? alt = "A bar chart", string box = "72 500 272 600") =>
        Build(paths, alt, null, box);

    /// <summary>An image XObject of <paramref name="data"/>, written as Latin-1 characters, with its dictionary entries.</summary>
    /// <param name="data">The stream data.</param>
    /// <param name="entries">The entries, such as <c>/Width 2 /Height 2 /ColorSpace /DeviceRGB /BitsPerComponent 8</c>.</param>
    /// <returns>The object.</returns>
    public static string ImageObject(ReadOnlySpan<byte> data, string entries) =>
        ContentSamples.Stream(Encoding.Latin1.GetString(data), "/Type /XObject /Subtype /Image " + entries);

    private static byte[] Build(string painting, string? alt, string? image, string? box = null)
    {
        string altEntry = alt is null ? string.Empty : $"/Alt ({alt})";
        string boxEntry = box is null ? string.Empty : $"/A << /O /Layout /BBox [{box}] >>";
        string content = "/P <</MCID 0>> BDC BT /F1 10 Tf 72 700 Td (Before the figure.) Tj ET EMC\n"
            + $"/Figure <</MCID 1>> BDC {painting} EMC\n"
            + "/Caption <</MCID 2>> BDC BT /F1 10 Tf 72 480 Td (Figure 1. A sample.) Tj ET EMC\n";
        string resources = "/Font << /F1 << /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >> >>"
            + (image is null ? string.Empty : " /XObject << /Im1 10 0 R >>");
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R /MarkInfo << /Marked true >> /StructTreeRoot 5 0 R /Lang (en) >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << {resources} >> /Contents 4 0 R /StructParents 0 >>",
            ContentSamples.Stream(content),
            "<< /Type /StructTreeRoot /K [6 0 R] /ParentTree << /Nums [0 [7 0 R 8 0 R 9 0 R]] >> >>",
            "<< /Type /StructElem /S /Document /P 5 0 R /K [7 0 R 8 0 R] >>",
            "<< /Type /StructElem /S /P /P 6 0 R /Pg 3 0 R /K [0] >>",
            string.Create(CultureInfo.InvariantCulture, $"<< /Type /StructElem /S /Figure /P 6 0 R /Pg 3 0 R /K [1 9 0 R] {altEntry} {boxEntry} >>"),
            "<< /Type /StructElem /S /Caption /P 8 0 R /Pg 3 0 R /K [2] >>",
            image ?? "null",
        ];
        return ContentSamples.File(objects);
    }
}
