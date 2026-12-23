using System.Text;
using XRay.Pdf.Fonts;
using XRay.Pdf.Graphics;
using XRay.Pdf.Objects;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Rendering.Tests;

/// <summary>
/// Where the glyphs of a TrueType program whose "hhea" table states no maximum advance land on the page: a glyph is
/// placed by its "hmtx" left side bearing, so a table read one byte late moved it out of the page. ISO 32000-2 §9.4.4 and §9.9;
/// OpenType "hmtx".
/// </summary>
public sealed class GlyphPlacementRenderingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Glyphs_of_a_font_without_a_maximum_advance_land_at_their_bearings(bool embedded)
    {
        // At 100 units of text space per em: "A" covers x 110 to 510 of 1000 and "B" 88 to 288. The one advance is 512 (0x0200),
        // whose low byte reads as an advance of 0 one byte late.
        byte[] program = new TrueTypeBuilder
        {
            Glyphs = { Array.Empty<byte>(), TrueTypeBuilder.Rectangle(110, 0, 510, 700), TrueTypeBuilder.Rectangle(88, 0, 288, 700) },
            Metrics = [(512, 0), (512, 110), (512, 88)],
            HorizontalMetricCount = 1,
            AdvanceWidthMax = 0,
            Cmap = TrueTypeBuilder.CmapTable((3, 1, TrueTypeBuilder.Format4((65, 66, -64)))),
        }.Build();

        using PdfDocument document = PdfDocument.Create();
        PdfPage page = document.Pages[0];
        page.MediaBox = new PdfRectangle(0, 0, 200, 100);
        if (embedded)
        {
            ShowEmbedded(document, page, program);
        }
        else
        {
            ShowDirect(document, page, program);
        }

        using var output = new MemoryStream();
        document.Save(output);
        using PdfDocument reopened = PdfDocument.Open(output.ToArray());
        using var rasterizer = new SoftwareRasterizer();
        using Bitmap bitmap = rasterizer.Render(reopened.Pages[0], new RenderOptions { Scale = 1 });

        // Text starts at x = 20: "A" at 31 to 71, "B" (after an advance of 51.2) at 80 to 100. Row 50 crosses both.
        Assert.Equal([(31, 71), (80, 100)], DarkRuns(bitmap, 50));
        Assert.DoesNotContain(reopened.Diagnostics, diagnostic => diagnostic.Code == "FontTableInvalid");
    }

    /// <summary>The program embedded again by the library, as a subset.</summary>
    private static void ShowEmbedded(PdfDocument document, PdfPage page, byte[] program)
    {
        PdfCanvasFont font = document.EmbedFont(program);
        using PdfCanvas canvas = page.CreateCanvas();
        canvas.BeginText();
        canvas.SetFont(font, 100);
        canvas.MoveText(20, 10);
        canvas.ShowText("AB");
        canvas.EndText();
    }

    /// <summary>The program as it is, in a CIDFontType2 with Identity-H codes and a default width of 512.</summary>
    private static void ShowDirect(PdfDocument document, PdfPage page, byte[] program)
    {
        CosReference descriptor = document.AddObject(new CosDictionary
        {
            [new CosName("Type")] = new CosName("FontDescriptor"),
            [new CosName("FontName")] = new CosName("AAAAAA+Test"),
            [new CosName("Flags")] = new CosInteger(4),
            [new CosName("FontFile2")] = document.AddObject(new CosStream(new CosDictionary { [new CosName("Length1")] = new CosInteger(program.Length) }, program)),
        });
        CosReference descendant = document.AddObject(new CosDictionary
        {
            [new CosName("Type")] = new CosName("Font"),
            [new CosName("Subtype")] = new CosName("CIDFontType2"),
            [new CosName("BaseFont")] = new CosName("AAAAAA+Test"),
            [new CosName("CIDSystemInfo")] = new CosDictionary
            {
                [new CosName("Registry")] = new CosString("Adobe"u8),
                [new CosName("Ordering")] = new CosString("Identity"u8),
                [new CosName("Supplement")] = new CosInteger(0),
            },
            [new CosName("FontDescriptor")] = descriptor,
            [new CosName("DW")] = new CosInteger(512),
            [new CosName("CIDToGIDMap")] = new CosName("Identity"),
        });
        CosReference font = document.AddObject(new CosDictionary
        {
            [new CosName("Type")] = new CosName("Font"),
            [new CosName("Subtype")] = new CosName("Type0"),
            [new CosName("BaseFont")] = new CosName("AAAAAA+Test"),
            [new CosName("Encoding")] = new CosName("Identity-H"),
            [new CosName("DescendantFonts")] = new CosArray([descendant]),
        });
        page.Dictionary[new CosName("Resources")] = new CosDictionary { [new CosName("Font")] = new CosDictionary { [new CosName("F1")] = font } };
        page.Dictionary[new CosName("Contents")] = document.AddObject(new CosStream(new CosDictionary(), Encoding.ASCII.GetBytes("BT /F1 100 Tf 20 10 Td <00010002> Tj ET")));
    }

    /// <summary>The runs of dark pixels in a row, each from its first column to the column after its last.</summary>
    private static List<(int Start, int End)> DarkRuns(Bitmap bitmap, int y)
    {
        var runs = new List<(int Start, int End)>();
        int start = -1;
        for (int x = 0; x <= bitmap.Width; x++)
        {
            bool dark = x < bitmap.Width && bitmap.At(x, y) is { R: < 128, A: > 128 };
            if (dark && start < 0)
            {
                start = x;
            }
            else if (!dark && start >= 0)
            {
                runs.Add((start, x));
                start = -1;
            }
        }

        return runs;
    }
}
