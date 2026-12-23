using XRay.Pdf.Fonts;
using XRay.Pdf.Graphics;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Rendering.Tests;

/// <summary>
/// Color glyphs written as Type 3 fonts rendered with the software rasterizer and reviewed as snapshots: COLR version
/// 0 (Bungee Color), COLR version 1 (Noto Color Emoji's gradients, and a synthesized font with every paint format), sbix and CBDT
/// (Noto Color Emoji's PNG strike), each between outline glyphs of the same font where it has them. ISO 32000-2 §9.6.4,
/// §8.7.4.5.3, §8.7.4.5.4, §8.9.5 and §11.6.5.
/// </summary>
public sealed class ColorGlyphRenderingTests
{
    private const string Emoji = "\U0001F600 \U0001F468‍\U0001F469‍\U0001F467 ❤";

    [Theory]
    [InlineData("colrv0")]
    [InlineData("colrv1")]
    [InlineData("sbix")]
    [InlineData("cbdt")]
    [InlineData("synthesized")]
    public async Task Color_glyphs_match_their_reviewed_snapshot(string kind)
    {
        (ReadOnlyMemory<byte> program, string text) = kind switch
        {
            "colrv0" => (ColorFonts.BungeeColor, "HIHI"),
            "synthesized" => ((ReadOnlyMemory<byte>)ColorTableBuilder.Font(("COLR", ColorTableBuilder.ColrV1()), ("CPAL", ColorTableBuilder.Cpal())), "ABCDE"),
            _ => (ColorFonts.Get(kind), Emoji),
        };

        using PdfDocument document = PdfDocument.Create();
        PdfPage page = document.Pages[0];
        page.MediaBox = new PdfRectangle(0, 0, 480, 120);
        PdfCanvasFont font = document.EmbedFont(program, ColorGlyphs.Auto);
        Assert.True(font.HasColorGlyphs);
        using (PdfCanvas canvas = page.CreateCanvas())
        {
            canvas.SetFillColor(PdfColor.FromRgb(0.2f, 0.2f, 0.6f));
            canvas.BeginText();
            canvas.SetFont(font, 64);
            canvas.MoveText(16, 36);
            canvas.ShowText(font.Shape(text, TextShaping.Default));
            canvas.EndText();
        }

        using var output = new MemoryStream();
        await document.SaveAsync(output, TestContext.Current.CancellationToken);
        using PdfDocument reopened = await PdfDocument.OpenAsync(output.ToArray(), TestContext.Current.CancellationToken);
        using var rasterizer = new SoftwareRasterizer();
        using Bitmap bitmap = rasterizer.Render(reopened.Pages[0], new RenderOptions { Scale = 1 });
        Assert.DoesNotContain(reopened.Diagnostics, diagnostic => diagnostic.Severity != Diagnostics.DiagnosticSeverity.Information);
        using MemoryStream png = PngSnapshots.Encode(bitmap);
        await Verify(png, "png").UseParameters(kind);
    }
}
