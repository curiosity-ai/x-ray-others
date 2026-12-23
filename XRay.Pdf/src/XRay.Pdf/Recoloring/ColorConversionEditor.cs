using System.Buffers;
using XRay.Pdf.Content;
using XRay.Pdf.Graphics;
using XRay.Pdf.Images;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Recoloring;

/// <summary>
/// The content pass of color conversion: one run per page, form XObject, tiling pattern cell, Type 3 glyph and annotation
/// appearance replaces each color operator whose color is not in the target space with the target operator and converted
/// components, and each inline image in another space with one in the target space.
/// </summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §8.6.8, Table 73. An operator's events arrive before it runs, so the color it set is read from the graphics state
/// when the next operator (or the end of the stream) arrives. <c>g rg k</c> and their stroking forms, <c>cs</c> (whose initial color
/// is written in the target space, which also selects it) and <c>sc scn</c> become <c>g rg k</c> or <c>G RG K</c>. Default color
/// spaces (§8.6.5.6) take part: a device color is converted from its default space. Colors already in the target device space with
/// no default space for it stay as they are.
/// </para>
/// <para>
/// Indexed spaces keep their operators (their codes stay; the session converts the table), and so do uncolored-pattern spaces, whose
/// <c>scn</c> components are converted while the session converts the underlying space; colored patterns, Separation and DeviceN
/// colors kept by the options and <c>/None</c> stay. A Type 3 glyph that starts with <c>d1</c> sets no color (§9.6.4) and is left
/// alone. Nested content (forms, glyphs, patterns) is not entered: each is rewritten in a run of its own. A reused editor allocates
/// nothing per operator.
/// </para>
/// </remarks>
internal sealed class ColorConversionEditor : ContentEditor
{
    private readonly ColorConversionSession _session;
    private readonly ContentWriter _writer = new();
    private int _pending = -1;
    private ContentOperatorCode _pendingCode;
    private bool _noColor;
    private bool _paintsInitialColor;
    private Unused[] _unused = new Unused[8];
    private int _unusedCount;

    public ColorConversionEditor(ColorConversionSession session) => _session = session;

    public override ContentEvents Events => ContentEvents.Operators | ContentEvents.Forms;

    /// <summary>Gets or sets whether the run writes the initial colors in the target space before its first operator (a page or an appearance).</summary>
    public bool WritesInitialColors { get; set; }

    /// <summary>Gets or sets the output intent of the run's page.</summary>
    public PdfOutputIntent? OutputIntent { get; set; }

    /// <summary>Gets the number of operators replaced since the editor was made.</summary>
    public int OperatorsRewritten { get; private set; }

    /// <summary>Gets the number of inline images replaced since the editor was made.</summary>
    public int InlineImages { get; private set; }

    public override ContentVisit BeginForm(in FormEvent form, ContentContext context) => ContentVisit.Skip;

    public override void BeginRun(ContentContext context)
    {
        _pending = -1;
        _noColor = false;
        _paintsInitialColor = false;
        _unusedCount = 0;
    }

    public override void EndRun(ContentContext context)
    {
        DropTrailing();
        if (WritesInitialColors && _paintsInitialColor && !_noColor && OperatorCount > 0)
        {
            WriteInitialColors(context);
        }
    }

    public override void VisitOperator(in ContentOperator op, ContentContext context)
    {
        if (context.Depth != 0)
        {
            return;
        }

        Flush(context);
        if (_noColor)
        {
            return;
        }

        switch (op.Code)
        {
            case ContentOperatorCode.SetGlyphWidthAndBoundingBox when CurrentOperator == 0:
                _noColor = true;
                break;
            case ContentOperatorCode.SetFillGray or ContentOperatorCode.SetFillRgb or ContentOperatorCode.SetFillCmyk
                or ContentOperatorCode.SetFillColorSpace or ContentOperatorCode.SetFillColor or ContentOperatorCode.SetFillColorExtended
                or ContentOperatorCode.SetStrokeGray or ContentOperatorCode.SetStrokeRgb or ContentOperatorCode.SetStrokeCmyk
                or ContentOperatorCode.SetStrokeColorSpace or ContentOperatorCode.SetStrokeColor or ContentOperatorCode.SetStrokeColorExtended:
                _pending = CurrentOperator;
                _pendingCode = op.Code;
                AddUnused(CurrentOperator, op.Code);
                break;
            case ContentOperatorCode.BeginInlineImage:
                NotePaint(context);
                InlineImage(op, context);
                break;
            case ContentOperatorCode.PaintShading:
                _unusedCount = 0;
                break;
            case ContentOperatorCode.Stroke or ContentOperatorCode.CloseAndStroke or ContentOperatorCode.Fill or ContentOperatorCode.FillObsolete
                or ContentOperatorCode.FillEvenOdd or ContentOperatorCode.FillAndStroke or ContentOperatorCode.FillEvenOddAndStroke
                or ContentOperatorCode.CloseFillAndStroke or ContentOperatorCode.CloseFillEvenOddAndStroke or ContentOperatorCode.ShowText
                or ContentOperatorCode.ShowTextAdjusted or ContentOperatorCode.NextLineShowText or ContentOperatorCode.NextLineShowTextWithSpacing
                or ContentOperatorCode.PaintXObject:
                NotePaint(context);
                break;
        }
    }

    /// <summary>
    /// Notes a paint (or a form, which inherits the colors) that may use a DeviceGray color the stream never set: the initial black
    /// (§8.4.1), which then has to be written in the target space at the start.
    /// </summary>
    private void NotePaint(ContentContext context)
    {
        _unusedCount = 0;
        if (_paintsInitialColor || !WritesInitialColors)
        {
            return;
        }

        ref readonly GraphicsState state = ref context.State;
        _paintsInitialColor = (state.FillColor.ColorSpace is PdfDeviceGrayColorSpace || state.StrokeColor.ColorSpace is PdfDeviceGrayColorSpace)
            && _session.Classify(PdfDeviceGrayColorSpace.Instance, context.DefaultColorSpaces) == ColorAction.Convert;
    }

    private static bool IsFill(ContentOperatorCode code) => code is ContentOperatorCode.SetFillGray or ContentOperatorCode.SetFillRgb
        or ContentOperatorCode.SetFillCmyk or ContentOperatorCode.SetFillColorSpace or ContentOperatorCode.SetFillColor
        or ContentOperatorCode.SetFillColorExtended;

    /// <summary>Converts the color the pending operator set, now in the graphics state.</summary>
    private void Flush(ContentContext context)
    {
        if (_pending < 0)
        {
            return;
        }

        int index = _pending;
        ContentOperatorCode code = _pendingCode;
        _pending = -1;
        bool fill = IsFill(code);
        ref readonly GraphicsState state = ref context.State;
        ref readonly PdfColor color = ref fill ? ref state.FillColor : ref state.StrokeColor;
        PdfColorSpace space = color.ColorSpace;
        PdfDefaultColorSpaces defaults = context.DefaultColorSpaces;
        ColorAction action = _session.Classify(space, defaults);
        Span<float> converted = stackalloc float[4];
        switch (action)
        {
            case ColorAction.Convert:
                ColorTarget target = _session.Target;
                target.Convert(target.GetConverter(space, defaults, OutputIntent), color.Components, converted);
                _writer.Clear();
                WriteComponents(converted[..target.Components]);
                _writer.Write(fill ? target.FillOperator : target.StrokeOperator);
                Edit(index, _writer.Written);
                break;
            case ColorAction.ConvertUnderlying when code is ContentOperatorCode.SetFillColorExtended or ContentOperatorCode.SetStrokeColorExtended
                && color.PatternName is { } name && space is PdfPatternColorSpace { Underlying: { } underlying }:
                _session.Target.Convert(_session.Target.GetConverter(underlying, defaults, OutputIntent), color.Components, converted);
                _writer.Clear();
                WriteComponents(converted[.._session.Target.Components]);
                _writer.Name(name);
                _writer.Write(fill ? "scn"u8 : "SCN"u8);
                Edit(index, _writer.Written);
                break;
            case ColorAction.KeepSpot:
                _session.RecordSpot(space);
                return;
            default:
                return;
        }

        OperatorsRewritten++;
        if (_unusedCount > 0 && _unused[_unusedCount - 1].Operator == index)
        {
            _unused[_unusedCount - 1].Rewritten = true;
        }
    }

    private void AddUnused(int index, ContentOperatorCode code)
    {
        if (_unusedCount == _unused.Length)
        {
            Array.Resize(ref _unused, Math.Max(8, _unused.Length * 2));
        }

        _unused[_unusedCount++] = new Unused { Operator = index, Code = code };
    }

    /// <summary>
    /// The color operators after the stream's last paint set colors nothing paints with, and the graphics state may no longer show
    /// the last one (a stream ends by restoring any state it saved and did not restore): they are removed, except the target's own
    /// device operators, so converting the result again changes nothing.
    /// </summary>
    private void DropTrailing()
    {
        _pending = -1;
        for (int i = 0; i < _unusedCount; i++)
        {
            ContentOperatorCode code = _unused[i].Code;
            bool target = _session.Target.Model switch
            {
                DeviceColorModel.Gray => code is ContentOperatorCode.SetFillGray or ContentOperatorCode.SetStrokeGray,
                DeviceColorModel.Cmyk => code is ContentOperatorCode.SetFillCmyk or ContentOperatorCode.SetStrokeCmyk,
                _ => code is ContentOperatorCode.SetFillRgb or ContentOperatorCode.SetStrokeRgb,
            };
            if (target)
            {
                continue;
            }

            if (!_session.IsDryRun)
            {
                Remove(_unused[i].Operator);
            }

            if (!_unused[i].Rewritten)
            {
                OperatorsRewritten++;
            }
        }

        _unusedCount = 0;
    }

    private struct Unused
    {
        public int Operator;
        public ContentOperatorCode Code;
        public bool Rewritten;
    }

    /// <summary>Replaces an operator, except in a dry run, which only looks.</summary>
    private void Edit(int index, ReadOnlySpan<byte> content)
    {
        if (!_session.IsDryRun)
        {
            Replace(index, content);
        }
    }

    private void WriteComponents(ReadOnlySpan<float> components)
    {
        foreach (float component in components)
        {
            _writer.Number(component);
        }
    }

    /// <summary>Writes the initial DeviceGray black (§8.4.1, Table 51) in the target space before the first operator.</summary>
    private void WriteInitialColors(ContentContext context)
    {
        PdfDefaultColorSpaces defaults = context.DefaultColorSpaces;
        if (_session.Classify(PdfDeviceGrayColorSpace.Instance, defaults) != ColorAction.Convert)
        {
            return;
        }

        ColorTarget target = _session.Target;
        Span<float> converted = stackalloc float[4];
        target.Convert(target.GetConverter(PdfDeviceGrayColorSpace.Instance, defaults, OutputIntent), [0f], converted);
        _writer.Clear();
        WriteComponents(converted[..target.Components]);
        _writer.Write(target.FillOperator);
        _writer.Write((byte)' ');
        WriteComponents(converted[..target.Components]);
        _writer.Write(target.StrokeOperator);
        if (!_session.IsDryRun)
        {
            InsertBefore(0, _writer.Written);
        }
    }

    /// <summary>
    /// Replaces an inline image in another space with one in the target space: 8-bit samples, ASCIIHex-encoded so no byte of the data
    /// can read as <c>EI</c> (§8.9.7). Image masks are left; an image that cannot be decoded is kept and recorded.
    /// </summary>
    private void InlineImage(in ContentOperator op, ContentContext context)
    {
        PdfImage? image = context.GetInlineImage(op);
        if (image is null || image.IsImageMask)
        {
            return;
        }

        PdfDefaultColorSpaces defaults = context.DefaultColorSpaces;
        if (image.ColorSpace is { } declared && _session.Classify(declared, defaults) is var declaredAction and not (ColorAction.Convert or ColorAction.ConvertIndexed))
        {
            if (declaredAction == ColorAction.KeepSpot)
            {
                _session.RecordSpot(declared);
            }

            return;
        }

        using DecodedImage? decoded = image.Decode();
        PdfColorSpace? space = decoded is null ? null : image.ResolveColorSpace(decoded);
        if (decoded is null || space is null || space.ComponentCount != decoded.Geometry.Components)
        {
            _session.RecordImageKept(context.CurrentStream, "an inline image");
            return;
        }

        if (_session.Classify(space, defaults) is not (ColorAction.Convert or ColorAction.ConvertIndexed) || _session.IsDryRun)
        {
            return;
        }

        ColorTarget target = _session.Target;
        int width = decoded.Geometry.Width;
        int height = decoded.Geometry.Height;
        int length = width * height * target.Components;
        byte[] samples = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            PdfColorConverter converter = target.GetConverter(space, defaults, OutputIntent);
            _session.Recolorer.Recolor(decoded, image.CreateDecodeMap(decoded), ColorConversionSession.IsDefaultDecode(image, space, decoded.Geometry.BitsPerComponent), converter, target, samples.AsSpan(0, length));
            _writer.Clear();
            _writer.Write("BI /W "u8);
            _writer.Number(width);
            _writer.Write("/H "u8);
            _writer.Number(height);
            _writer.Write("/CS "u8);
            _writer.Name(target.Abbreviation);
            _writer.Write("/BPC 8 /F /AHx"u8);
            if (image.Interpolate)
            {
                _writer.Write(" /I true"u8);
            }

            if (image.Intent is { } intent)
            {
                _writer.Write(" /Intent "u8);
                _writer.Name(new CosName(intent.ToString()));
            }

            _writer.Write("\nID\n"u8);
            WriteHex(samples.AsSpan(0, length));
            _writer.Write(">\nEI"u8);
            Edit(CurrentOperator, _writer.Written);
            InlineImages++;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(samples);
        }
    }

    private void WriteHex(ReadOnlySpan<byte> data)
    {
        for (int i = 0; i < data.Length; i++)
        {
            Span<byte> span = _writer.GetSpan(3);
            span[0] = Hex(data[i] >> 4);
            span[1] = Hex(data[i] & 0xF);
            if (i % 64 == 63)
            {
                span[2] = (byte)'\n';
                _writer.Advance(3);
            }
            else
            {
                _writer.Advance(2);
            }
        }
    }

    private static byte Hex(int value) => (byte)(value < 10 ? '0' + value : 'A' + value - 10);
}
