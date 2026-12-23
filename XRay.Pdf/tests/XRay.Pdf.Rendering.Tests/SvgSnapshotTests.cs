using System.Text;
using XRay.Pdf.GoldenImages;

namespace XRay.Pdf.Rendering.Tests;

/// <summary>The SVG text <see cref="SvgBackend"/> writes for five corpus pages without images, as reviewed snapshots.</summary>
public sealed class SvgSnapshotTests
{
    [Theory]
    [InlineData("paths-fill-rules.pdf")]
    [InlineData("paths-strokes.pdf")]
    [InlineData("clipping-paths.pdf")]
    [InlineData("text-standard14.pdf")]
    [InlineData("shading-type2-axial.pdf")]
    public async Task A_page_writes_its_reviewed_svg(string fileName)
    {
        using PdfDocument document = GoldenCorpus.Open(fileName);
        using var stream = new MemoryStream();
        document.Pages[0].SaveSvg(stream, new SvgOptions().WithText(SvgTextMode.PathsWithSelectableText));

        await Verify(Encoding.UTF8.GetString(stream.ToArray()), "svg").UseParameters(Path.GetFileNameWithoutExtension(fileName));
    }
}
