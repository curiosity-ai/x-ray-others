using System.Globalization;
using XRay.Pdf.Content;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Fonts.TrueType;
using XRay.Pdf.Graphics;
using XRay.Pdf.Images;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Fonts.Color;

/// <summary>
/// The color data of one font program: its <c>COLR</c> and <c>CPAL</c>, <c>sbix</c>, or <c>CBLC</c> and <c>CBDT</c> tables, which
/// glyphs have color, and the Type 3 glyph procedure that draws each one.
/// </summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §9.6.4 (Type 3 glyph procedures, <c>d0</c>, which lets a glyph set its own colors), §8.9.5 (image XObjects) and
/// §8.10 (form XObjects). A <c>COLR</c> glyph becomes a form XObject in font units, painted by <see cref="ColrPainter"/>; a bitmap
/// glyph becomes an image XObject (through <see cref="PdfDocument.CreateImageFromPng"/>) placed by its strike's metrics. When a
/// program has several color tables, <c>COLR</c> wins, then <c>sbix</c>, then <c>CBDT</c>.
/// </para>
/// <para>
/// Leniency: reading repairs and reports rather than throwing, so a table that cannot be read is dropped with a <see cref="FontDiagnostics.ColorGlyphTableInvalid"/> warning
/// (strict mode throws); a glyph whose own data is malformed is drawn from its outline instead, with the same warning.
/// </para>
/// </remarks>
internal sealed class ColorGlyphSource
{
    private static readonly uint Colr = SfntFile.Tag("COLR");
    private static readonly uint Cpal = SfntFile.Tag("CPAL");
    private static readonly uint Sbix = SfntFile.Tag("sbix");
    private static readonly uint Cblc = SfntFile.Tag("CBLC");
    private static readonly uint Cbdt = SfntFile.Tag("CBDT");
    private static readonly uint Svg = SfntFile.Tag("SVG ");

    private readonly ColrTable? _colr;
    private readonly CpalTable? _cpal;
    private readonly SbixTable? _sbix;
    private readonly CbdtTable? _cbdt;
    private readonly FontProgram _program;
    private readonly FontProgramContext _context;
    private readonly Dictionary<int, bool> _hasColor = [];
    private readonly HashSet<int> _broken = [];

    private ColorGlyphSource(ColrTable? colr, CpalTable? cpal, SbixTable? sbix, CbdtTable? cbdt, FontProgram program, FontProgramContext context)
    {
        _colr = colr;
        _cpal = cpal;
        _sbix = sbix;
        _cbdt = cbdt;
        _program = program;
        _context = context;
    }

    /// <summary>Gets a value indicating whether glyphs are drawn from bitmaps rather than <c>COLR</c> layers.</summary>
    public bool IsBitmap => _colr is null;

    /// <summary>Whether the program has a color table this source reads (<c>COLR</c>, <c>sbix</c>, or <c>CBLC</c> with <c>CBDT</c>).</summary>
    public static bool HasColorTables(SfntFile sfnt) => sfnt.Has(Colr) || sfnt.Has(Sbix) || (sfnt.Has(Cblc) && sfnt.Has(Cbdt));

    /// <summary>Whether the program's only color table is one X-Ray.Pdf does not translate (<c>SVG </c>).</summary>
    public static bool HasOnlyUnsupportedColor(SfntFile sfnt) => sfnt.Has(Svg) && !HasColorTables(sfnt);

    /// <summary>
    /// Reads the program's color tables; <see langword="null"/> when none is usable (each unusable one reported through
    /// <paramref name="context"/>).
    /// </summary>
    /// <param name="sfnt">The program's table directory.</param>
    /// <param name="program">The parsed program: its glyph count, outlines and metrics.</param>
    /// <param name="context">Where problems are reported (the document's diagnostics, once per code against the font).</param>
    public static ColorGlyphSource? Open(SfntFile sfnt, FontProgram program, FontProgramContext context)
    {
        ColrTable? colr = null;
        CpalTable? cpal = null;
        SbixTable? sbix = null;
        CbdtTable? cbdt = null;
        if (sfnt.TryGetTable(Colr, out ReadOnlyMemory<byte> colrData))
        {
            colr = ColrTable.Read(colrData, context);
            if (colr is not null && sfnt.TryGetTable(Cpal, out ReadOnlyMemory<byte> cpalData))
            {
                cpal = CpalTable.Read(cpalData, context);
            }
        }

        if (sfnt.TryGetTable(Sbix, out ReadOnlyMemory<byte> sbixData))
        {
            sbix = SbixTable.Read(sbixData, program.GlyphCount, context);
        }

        if (sfnt.TryGetTable(Cblc, out ReadOnlyMemory<byte> cblcData) && sfnt.TryGetTable(Cbdt, out ReadOnlyMemory<byte> cbdtData))
        {
            cbdt = CbdtTable.Read(cblcData, cbdtData, context);
        }

        return colr is null && sbix is null && cbdt is null ? null : new ColorGlyphSource(colr, cpal, sbix, cbdt, program, context);
    }

    /// <summary>Whether <paramref name="glyphId"/> has color data that has not turned out to be malformed.</summary>
    public bool HasColor(int glyphId)
    {
        if (_broken.Contains(glyphId))
        {
            return false;
        }

        if (!_hasColor.TryGetValue(glyphId, out bool color))
        {
            color = _colr is not null ? _colr.HasColor(glyphId) : (_sbix?.HasColor(glyphId) ?? false) || (_cbdt?.HasColor(glyphId) ?? false);
            _hasColor[glyphId] = color;
        }

        return color;
    }

    /// <summary>
    /// The strike a bitmap glyph shown at <paramref name="fontSize"/> is drawn from (<see cref="ColorBitmap.ChooseStrike"/> among
    /// the strikes that have the glyph), or 0 for a <c>COLR</c> glyph or one without color.
    /// </summary>
    public int StrikeFor(int glyphId, double fontSize)
    {
        if (_colr is not null || !HasColor(glyphId))
        {
            return 0;
        }

        // Strikes are numbered across both tables: sbix first.
        ReadOnlySpan<int> sbixSizes = _sbix is null ? default : _sbix.StrikeSizes;
        ReadOnlySpan<int> cbdtSizes = _cbdt is null ? default : _cbdt.StrikeSizes;
        Span<int> sizes = sbixSizes.Length + cbdtSizes.Length <= 64 ? stackalloc int[sbixSizes.Length + cbdtSizes.Length] : new int[sbixSizes.Length + cbdtSizes.Length];
        for (int strike = 0; strike < sizes.Length; strike++)
        {
            sizes[strike] = TryGetBitmap(glyphId, strike, out _) ? (strike < sbixSizes.Length ? sbixSizes[strike] : cbdtSizes[strike - sbixSizes.Length]) : int.MaxValue;
        }

        int chosen = ColorBitmap.ChooseStrike(sizes, fontSize);
        return chosen < 0 || sizes[chosen] == int.MaxValue ? 0 : chosen;
    }

    private bool TryGetBitmap(int glyphId, int strike, out ColorBitmap bitmap)
    {
        int sbixCount = _sbix is null ? 0 : _sbix.StrikeSizes.Length;
        if (strike < sbixCount)
        {
            return _sbix!.TryGetBitmap(glyphId, strike, out bitmap);
        }

        bitmap = default;
        return _cbdt is not null && _cbdt.TryGetBitmap(glyphId, strike - sbixCount, out bitmap);
    }

    /// <summary>
    /// Writes the glyph procedure of <paramref name="glyphId"/>: <c>d0</c> with <paramref name="width"/> (thousandths of text space,
    /// the font matrix being <c>[0.001 0 0 0.001 0 0]</c>), then the drawing of its color data, naming its XObject in
    /// <paramref name="resources"/>. A glyph without color data draws nothing.
    /// </summary>
    /// <returns>The procedure and its bounds in glyph space, or <see langword="null"/> when its color data is malformed (reported, and the glyph's color is given up).</returns>
    public (byte[] Procedure, PdfRectangle Bounds)? Write(PdfDocument document, int glyphId, int strike, double width, CanvasResources resources)
    {
        var writer = new ContentWriter();
        writer.Number(width).Number(0).Operator("d0");
        if (!HasColor(glyphId))
        {
            return (writer.ToArray(), default);
        }

        try
        {
            PdfRectangle? bounds = _colr is not null ? WriteColr(document, glyphId, resources, writer) : WriteBitmap(document, glyphId, strike, resources, writer);
            if (bounds is { } drawn)
            {
                return (writer.ToArray(), drawn);
            }
        }
        catch (ArgumentException failure)
        {
            Fail(glyphId, $"its color data cannot be written ({failure.Message})");
        }

        return null;
    }

    private void Fail(int glyphId, string problem)
    {
        _broken.Add(glyphId);
        _context.Report(
            FontDiagnostics.ColorGlyphTableInvalid,
            DiagnosticSeverity.Warning,
            string.Create(CultureInfo.InvariantCulture, $"Color glyph {glyphId}: {problem}. The glyph is written from its outline, without color."));
    }

    private PdfRectangle? WriteColr(PdfDocument document, int glyphId, CanvasResources resources, ContentWriter writer)
    {
        if (_colr!.GetPaint(glyphId, out string? problem) is not { } paint)
        {
            Fail(glyphId, problem ?? "it has no paint");
            return null;
        }

        double scale = _program.FontMatrix.A * 1000;
        PdfRectangle box = _program.FontBBox;
        if (_colr.TryGetClipBox(glyphId, out PdfRectangle clip) && clip.Right > clip.Left && clip.Top > clip.Bottom)
        {
            box = clip;
        }
        else if (!(box.Right > box.Left && box.Top > box.Bottom))
        {
            double em = 1 / _program.FontMatrix.A;
            box = new PdfRectangle(0, -0.25 * em, em, em);
        }

        PdfFormXObject form = document.CreateFormXObject(box);
        var painter = new ColrPainter(document, _cpal, _program, box);
        using (PdfCanvas canvas = form.CreateCanvas())
        {
            painter.Paint(canvas, paint);
        }

        if (painter.Approximated)
        {
            _context.Report(
                FontDiagnostics.ColorGlyphApproximated,
                DiagnosticSeverity.Information,
                string.Create(CultureInfo.InvariantCulture, $"Color glyph {glyphId} uses a sweep gradient, a Porter-Duff composite mode or the text color in a gradient, which PDF draws only approximately."));
        }

        writer.Operator("q").Number(scale).Number(0).Number(0).Number(scale).Number(0).Number(0).Operator("cm");
        writer.Name(resources.Name(CanvasResources.XObject, "Fm", form.Reference!)).Operator("Do").Operator("Q");
        return new PdfRectangle(box.Left * scale, box.Bottom * scale, box.Right * scale, box.Top * scale);
    }

    private PdfRectangle? WriteBitmap(PdfDocument document, int glyphId, int strike, CanvasResources resources, ContentWriter writer)
    {
        if (!TryGetBitmap(glyphId, strike, out ColorBitmap bitmap) && !TryGetAnyBitmap(glyphId, out bitmap))
        {
            Fail(glyphId, "its bitmap cannot be read");
            return null;
        }

        PdfImage image = bitmap.Format == ColorBitmapFormat.Png ? document.CreateImageFromPng(bitmap.Data.Span) : document.CreateImageFromJpeg(bitmap.Data.Span);
        double scale = 1000.0 / bitmap.PixelsPerEm;
        double x = bitmap.Left * scale, y = bitmap.Bottom * scale, width = bitmap.Width * scale, height = bitmap.Height * scale;
        writer.Operator("q").Number(width).Number(0).Number(0).Number(height).Number(x).Number(y).Operator("cm");
        writer.Name(resources.Name(CanvasResources.XObject, "Im", image.Reference!)).Operator("Do").Operator("Q");
        return new PdfRectangle(x, y, x + width, y + height);
    }

    private bool TryGetAnyBitmap(int glyphId, out ColorBitmap bitmap)
    {
        int count = (_sbix is null ? 0 : _sbix.StrikeSizes.Length) + (_cbdt is null ? 0 : _cbdt.StrikeSizes.Length);
        for (int strike = 0; strike < count; strike++)
        {
            if (TryGetBitmap(glyphId, strike, out bitmap))
            {
                return true;
            }
        }

        bitmap = default;
        return false;
    }
}
