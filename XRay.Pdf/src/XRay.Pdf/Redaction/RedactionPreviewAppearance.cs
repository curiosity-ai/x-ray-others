using System.Globalization;
using System.Text;
using XRay.Pdf.Annotations;
using XRay.Pdf.Fonts;
using XRay.Pdf.Forms;
using XRay.Pdf.Graphics;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Redaction;

/// <summary>
/// Display-only appearances of Redact annotations as they will look once applied: the <c>RO</c> form fitted to the
/// rectangle, or the <c>IC</c> fill of each marked area, then the <c>OverlayText</c>, as applying draws the overlay. The form is no
/// object of the document and names no font object of it, so drawing a preview leaves the document unchanged.
/// </summary>
/// <remarks>
/// ISO 32000-2 §12.5.6.23 (Table 195). The text is shown in Helvetica (WinAnsiEncoding, not embedded); a character it cannot show
/// is drawn as a question mark.
/// </remarks>
internal static class RedactionPreviewAppearance
{
    private static readonly CosName FontKey = new("Font");
    private static readonly CosName XObjectKey = new("XObject");
    private static readonly CosName OverlayName = new("RO");
    private static readonly CosName HelveticaName = new("Helv");
    private const double Leading = 1.2;

    /// <summary>Builds the preview of a Redact annotation, or <see langword="null"/> when its rectangle has no area.</summary>
    /// <param name="redact">The annotation.</param>
    /// <returns>A form XObject whose bounding box is the annotation's rectangle, or <see langword="null"/>.</returns>
    public static PdfFormXObject? Create(PdfRedactAnnotation redact)
    {
        PdfRectangle rect = redact.Rect;
        if (!(rect.Width > 0) || !(rect.Height > 0) || !double.IsFinite(rect.Width) || !double.IsFinite(rect.Height))
        {
            return null;
        }

        PdfDocument document = redact.Document;
        var resources = new CosDictionary();
        var content = new StringBuilder();
        PdfFormXObject? overlay = redact.Overlay;
        PdfDeviceColor? fill = redact.InteriorColor;
        if (overlay is { Reference: { } reference })
        {
            // The RO form, its bounding box (through its matrix) fitted to the rectangle (§12.5.5).
            PdfRectangle box = overlay.BoundingBox ?? rect;
            PdfRectangle mapped = Quad.FromRectangle(overlay.Matrix, box.Left, box.Bottom, box.Right, box.Top).Bounds;
            double sx = mapped.Width > 0 ? rect.Width / mapped.Width : 1;
            double sy = mapped.Height > 0 ? rect.Height / mapped.Height : 1;
            resources[XObjectKey] = new CosDictionary { [OverlayName] = reference };
            Append(content, $"q {N(sx)} 0 0 {N(sy)} {N(rect.Left - (mapped.Left * sx))} {N(rect.Bottom - (mapped.Bottom * sy))} cm /RO Do Q\n");
        }
        else if (fill is { IsTransparent: false })
        {
            Append(content, $"{FillOperator(fill.Components)}\n");
            IReadOnlyList<PdfQuadrilateral> quads = redact.QuadPoints;
            if (quads.Count == 0)
            {
                Append(content, $"{N(rect.Left)} {N(rect.Bottom)} {N(rect.Width)} {N(rect.Height)} re\n");
            }

            foreach (PdfQuadrilateral quad in quads)
            {
                Quad hull = RedactionGeometry.Hull(new Quad(quad.Point1, quad.Point2, quad.Point3, quad.Point4));
                Append(content, $"{N(hull.BottomLeft.X)} {N(hull.BottomLeft.Y)} m {N(hull.BottomRight.X)} {N(hull.BottomRight.Y)} l ");
                Append(content, $"{N(hull.TopRight.X)} {N(hull.TopRight.Y)} l {N(hull.TopLeft.X)} {N(hull.TopLeft.Y)} l h\n");
            }

            content.Append("f\n");
        }

        if (redact.OverlayText is { Length: > 0 } text)
        {
            resources[FontKey] = new CosDictionary
            {
                [HelveticaName] = new CosDictionary
                {
                    [KnownNames.Type] = FontNames.Font,
                    [FontNames.Subtype] = FontNames.Type1,
                    [FontNames.BaseFont] = new CosName("Helvetica"),
                    [FontNames.Encoding] = FontNames.WinAnsiEncoding,
                },
            };
            AppendText(content, redact, rect, text, fill);
        }

        var dictionary = new CosDictionary
        {
            [KnownNames.Type] = XObjectKey,
            [FileAndLayerNames.Subtype] = new CosName("Form"),
            [new CosName("BBox")] = new CosArray { Number(rect.Left), Number(rect.Bottom), Number(rect.Right), Number(rect.Top) },
            [new CosName("Resources")] = resources,
        };
        return new PdfFormXObject(document, new CosStream(dictionary, Encoding.Latin1.GetBytes(content.ToString())), reference: null);
    }

    private static void AppendText(StringBuilder content, PdfRedactAnnotation redact, PdfRectangle rect, string text, PdfDeviceColor? fill)
    {
        string? da = redact.Dictionary.ContainsKey(AnnotationNames.DA) ? redact.DefaultAppearance : null;
        PdfDefaultAppearance? appearance = da is not null ? PdfDefaultAppearance.Parse(Encoding.Latin1.GetBytes(da)) : null;
        double size = appearance is { FontSize: > 0 and <= 1_000 } ? appearance.FontSize : Math.Clamp(rect.Height * 0.7, 1, 12);
        (byte[] codes, double width) = Encode(text, size);
        double ascent = Standard14Data.Metric(Standard14Font.Helvetica, Standard14Metric.Ascent) / 1000 * size;
        double leading = size * Leading;
        bool repeat = redact.RepeatsOverlayText;
        double baseline = repeat ? rect.Top - ascent : rect.Bottom + ((rect.Height - size) / 2) + (size * 0.2);
        int rows = repeat ? Math.Clamp((int)Math.Ceiling(rect.Height / leading), 1, 500) : 1;
        int columns = repeat && width > 0 ? Math.Clamp((int)Math.Ceiling(rect.Width / width), 1, 500) : 1;
        double lineWidth = width * columns;
        string color = appearance?.Color is { } chosen && chosen.ComponentCount is 1 or 3 or 4
            ? FillOperator([.. chosen.Components.ToArray().Select(static c => (double)c)])
            : fill is { } f && RedactionSession.Luminance(f) < 0.5 ? "1 g" : "0 g";
        var line = new StringBuilder("(");
        for (int column = 0; column < columns; column++)
        {
            foreach (byte code in codes)
            {
                _ = code switch
                {
                    (byte)'(' or (byte)')' or (byte)'\\' => line.Append('\\').Append((char)code),
                    < 32 or > 126 => line.Append('\\').Append(Convert.ToString(code, 8).PadLeft(3, '0')),
                    _ => line.Append((char)code),
                };
            }
        }

        line.Append(") Tj\n");
        Append(content, $"q {N(rect.Left)} {N(rect.Bottom)} {N(rect.Width)} {N(rect.Height)} re W n {color}\nBT /Helv {N(size)} Tf\n");
        double previousX = 0, previousY = 0;
        for (int row = 0; row < rows; row++)
        {
            double x = repeat ? rect.Left : redact.Justification switch
            {
                PdfTextJustification.Centered => rect.Left + ((rect.Width - lineWidth) / 2),
                PdfTextJustification.Right => rect.Right - lineWidth,
                _ => rect.Left,
            };
            Append(content, $"{N(x - previousX)} {N(baseline - previousY)} Td ");
            content.Append(line);
            (previousX, previousY) = (x, baseline);
            baseline -= leading;
        }

        content.Append("ET Q\n");
    }

    /// <summary>The WinAnsi codes of the text in Helvetica (a question mark for a character it cannot show) and its width at <paramref name="size"/>.</summary>
    private static (byte[] Codes, double Width) Encode(string text, double size)
    {
        var codes = new List<byte>(text.Length);
        double width = 0;
        foreach (Rune rune in text.EnumerateRunes())
        {
            if (!Standard14CanvasFont.TryEncode(Standard14Font.Helvetica, rune.Value, out byte code, out short advance))
            {
                _ = Standard14CanvasFont.TryEncode(Standard14Font.Helvetica, '?', out code, out advance);
            }

            codes.Add(code);
            width += Math.Max((short)0, advance);
        }

        return ([.. codes], width / 1000 * size);
    }

    private static string FillOperator(IReadOnlyList<double> components) => components.Count switch
    {
        1 => $"{N(components[0])} g",
        3 => $"{N(components[0])} {N(components[1])} {N(components[2])} rg",
        4 => $"{N(components[0])} {N(components[1])} {N(components[2])} {N(components[3])} k",
        _ => "0 g",
    };

    private static void Append(StringBuilder builder, FormattableString text) => builder.Append(text.ToString(CultureInfo.InvariantCulture));

    private static string N(double value) => Math.Round(value, 4).ToString("0.####", CultureInfo.InvariantCulture);

    private static CosReal Number(double value) => new(value);
}
