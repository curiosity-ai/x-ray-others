using System.Buffers.Binary;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Fonts;
using XRay.Pdf.Graphics;
using XRay.Pdf.Objects;
using XRay.Pdf.TestSupport;
using XRay.Pdf.Text;

namespace XRay.Pdf.Tests.Fonts;

/// <summary>
/// The vertical variant of an embedded font: a Type 0 font with <c>Identity-V</c> over the same subset, whose CIDFont's
/// <c>W2</c> comes from the program's <c>vmtx</c> (and <c>VORG</c>, else the glyph's top side bearing above its top), or whose
/// <c>DW2</c> takes the defaults of ISO 32000-2 §9.7.4.3 when the program has no vertical metrics. Read back through
/// <see cref="PdfCidFont.GetVerticalMetrics"/> and text extraction. ISO 32000-2 §9.2.4, §9.7.4.3, §9.7.5.2 and §9.7.6.
/// </summary>
public sealed class VerticalCanvasFontTests
{
    [Fact]
    public void An_Identity_V_font_writes_W2_from_vmtx_and_round_trips_through_GetVerticalMetrics()
    {
        byte[] saved = ShowVertically(VerticalTestFont.Program, "吾輩。「", out PdfCanvasFont font);
        Assert.Equal(WritingMode.Vertical, font.WritingMode);

        using PdfDocument reopened = PdfDocument.Open(saved);
        var text = reopened.Pages[0].ExtractText();
        var type0 = Assert.IsType<PdfType0Font>(text.Glyphs[0].Font);
        Assert.Equal(WritingMode.Vertical, type0.WritingMode);
        Assert.Equal("Identity-V", ((CosName)type0.Dictionary[FontNames.Encoding]).Value);
        PdfCidFont descendant = type0.DescendantFont!;

        // Noto Sans JP: 吾 (glyph 296) and the vertical forms vert gives 。 (330) and 「 (340) advance 1000 down, their vertical
        // origins at VORG's default 880, v.x half the width.
        Assert.Equal(new CidVerticalMetrics(-1000, 500, 880), descendant.GetVerticalMetrics(296));
        Assert.Equal(new CidVerticalMetrics(-1000, 500, 880), descendant.GetVerticalMetrics(330));
        Assert.Equal(new CidVerticalMetrics(-1000, 500, 880), descendant.GetVerticalMetrics(340));
        Assert.Equal([296u, 330u, 340u], new[] { text.Glyphs[0].CharacterCode, text.Glyphs[2].CharacterCode, text.Glyphs[3].CharacterCode });
        Assert.All(text.Glyphs, glyph => Assert.True(glyph.IsVertical));

        // The shared ToUnicode CMap maps the vertical forms back to their characters, and extraction reads one vertical line.
        Assert.Equal("吾輩。「", text.Text);
        Assert.All(text.Lines, line => Assert.True(line.IsVertical));
        Assert.DoesNotContain(reopened.Diagnostics, diagnostic => diagnostic.Severity != DiagnosticSeverity.Information);
    }

    [Fact]
    public void The_vertical_font_is_a_second_view_over_the_horizontal_fonts_subset()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfCanvasFont horizontal = document.EmbedFont(VerticalTestFont.Program);
        PdfCanvasFont vertical = document.EmbedFont(VerticalTestFont.Program, WritingMode.Vertical);

        Assert.Same(vertical, horizontal.GetVerticalFont());
        Assert.Same(vertical, vertical.GetVerticalFont());
        Assert.Equal(WritingMode.Horizontal, horizontal.WritingMode);
        var h = (PdfType0Font)horizontal.Font;
        var v = (PdfType0Font)vertical.Font;
        Assert.Equal(h.Dictionary[CompositeFontNames.DescendantFonts], v.Dictionary[CompositeFontNames.DescendantFonts]);
        Assert.Equal(h.Dictionary[CompositeFontNames.ToUnicode], v.Dictionary[CompositeFontNames.ToUnicode]);

        // Vertical measures go down the column; the vertical forms are what vert picks by default.
        Assert.Equal(30, vertical.MeasureWidth("吾輩。", 10), 9);
        Assert.Equal(330, vertical.Shape("。", TextShaping.Default).Glyphs[0].Code);
        Assert.Equal(100, horizontal.Shape("。", TextShaping.Default).Glyphs[0].Code);
    }

    [Fact]
    public void A_program_without_vertical_metrics_takes_the_clauses_defaults_in_DW2()
    {
        byte[] program = TrueType(vertical: false);
        byte[] saved = ShowVertically(program, "C", out PdfCanvasFont font);

        using PdfDocument reopened = PdfDocument.Open(saved);
        var type0 = Assert.IsType<PdfType0Font>(reopened.Pages[0].ExtractText().Glyphs[0].Font);
        PdfCidFont descendant = type0.DescendantFont!;
        var cidFont = (CosDictionary)reopened.Resolve(((CosArray)type0.Dictionary[CompositeFontNames.DescendantFonts])[0]);
        Assert.False(cidFont.ContainsKey(CompositeFontNames.W2));

        // DW2: the vertical origin at the ascent, and an advance of ascent minus descent; v.x half the glyph's width.
        CidVerticalMetrics metrics = descendant.GetVerticalMetrics(1);
        Assert.Equal(-(font.Ascent - font.Descent), metrics.VerticalAdvance);
        Assert.Equal(font.Ascent, metrics.PositionY);
        Assert.Equal(descendant.GetWidth(1) / 2, metrics.PositionX);
    }

    [Fact]
    public void A_TrueType_program_without_VORG_puts_the_vertical_origin_at_the_top_side_bearing_above_the_glyph()
    {
        byte[] saved = ShowVertically(TrueType(vertical: true), "C", out _);

        using PdfDocument reopened = PdfDocument.Open(saved);
        PdfCidFont descendant = Assert.IsType<PdfType0Font>(reopened.Pages[0].ExtractText().Glyphs[0].Font).DescendantFont!;

        // Glyph 1 is a rectangle up to 700 with a top side bearing of 150 and an advance height of 1100.
        Assert.Equal(new CidVerticalMetrics(-1100, descendant.GetWidth(1) / 2, 850), descendant.GetVerticalMetrics(1));
    }

    [Fact]
    public void A_Standard_14_font_has_no_vertical_variant()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfCanvasFont helvetica = document.GetStandard14Font(Standard14Font.Helvetica);

        Assert.Null(helvetica.GetVerticalFont());
        Assert.Equal(WritingMode.Horizontal, helvetica.WritingMode);
        Assert.Throws<ArgumentOutOfRangeException>(() => document.EmbedFont(VerticalTestFont.Program, (WritingMode)2));
    }

    /// <summary>Shows <paramref name="text"/> in the vertical font of <paramref name="program"/> at 20 points and saves.</summary>
    private static byte[] ShowVertically(ReadOnlyMemory<byte> program, string text, out PdfCanvasFont font)
    {
        using PdfDocument document = PdfDocument.Create();
        font = document.EmbedFont(program, WritingMode.Vertical);
        using (PdfCanvas canvas = document.Pages[0].CreateCanvas())
        {
            canvas.BeginText();
            canvas.SetFont(font, 20);
            canvas.MoveText(300, 700);
            canvas.ShowText(font.Shape(text, TextShaping.Default));
            canvas.EndText();
        }

        using var output = new MemoryStream();
        document.Save(output, new PdfSaveOptions().WithUpdateModificationDate(false));
        return output.ToArray();
    }

    /// <summary>A TrueType program with a rectangle for 'C' up to 700, with or without <c>vhea</c> and <c>vmtx</c> (advance 1100, top side bearing 150).</summary>
    private static byte[] TrueType(bool vertical)
    {
        var builder = new TrueTypeBuilder { Cmap = TrueTypeBuilder.CmapTable((3, 1, TrueTypeBuilder.Format4((67, 67, -66)))) };
        builder.Glyphs.AddRange([TrueTypeBuilder.Rectangle(50, 0, 450, 700), TrueTypeBuilder.Rectangle(100, 0, 500, 700)]);
        if (vertical)
        {
            byte[] vhea = new byte[36];
            BinaryPrimitives.WriteUInt32BigEndian(vhea, 0x00011000);
            BinaryPrimitives.WriteInt16BigEndian(vhea.AsSpan(4), 500);
            BinaryPrimitives.WriteInt16BigEndian(vhea.AsSpan(6), -500);
            BinaryPrimitives.WriteUInt16BigEndian(vhea.AsSpan(10), 1100);
            BinaryPrimitives.WriteUInt16BigEndian(vhea.AsSpan(34), 2);
            byte[] vmtx = new byte[8];
            for (int glyph = 0; glyph < 2; glyph++)
            {
                BinaryPrimitives.WriteUInt16BigEndian(vmtx.AsSpan(glyph * 4), 1100);
                BinaryPrimitives.WriteInt16BigEndian(vmtx.AsSpan((glyph * 4) + 2), 150);
            }

            builder.Overrides["vhea"] = vhea;
            builder.Overrides["vmtx"] = vmtx;
        }

        return builder.Build();
    }
}
