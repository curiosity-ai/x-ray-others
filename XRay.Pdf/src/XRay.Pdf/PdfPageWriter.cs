using System.Text;
using XRay.Pdf.Internal;

namespace XRay.Pdf;

/// <summary>
/// The page being written. Coordinates are points from its top left corner, Y growing downwards. What is drawn later
/// lies on top.
/// </summary>
public sealed class PdfPageWriter
{
    // Viewers accept no page side over this many units; a larger page states a larger unit instead.
    private const double LargestSide = 14400;

    private readonly PdfDocumentWriter _document;
    private readonly StringBuilder _content = new();
    private readonly SortedSet<int> _fonts = [], _images = [];
    private readonly SortedSet<byte> _opacities = [];
    private readonly double _unit;
    private bool _written;

    internal PdfPageWriter(PdfDocumentWriter document, double width, double height)
    {
        _document = document;
        Width     = width;
        Height    = height;
        _unit     = Math.Max(1, Math.Ceiling(Math.Max(width, height) / LargestSide));
        if (_unit > 1) _content.Append($"{Number(1 / _unit, 10)} 0 0 {Number(1 / _unit, 10)} 0 0 cm\n");
    }

    /// <summary>The width in points.</summary>
    public double Width { get; }

    /// <summary>The height in points.</summary>
    public double Height { get; }

    /// <summary>Draws an image, stretched to fill a rectangle.</summary>
    /// <param name="image">An image of the same document.</param>
    /// <param name="box">Where it goes.</param>
    /// <param name="applyOrientation">
    /// Turn a photograph the way its Exif orientation says. Off by default, because text recognized on the stored
    /// pixels would no longer lie over them.
    /// </param>
    public void DrawImage(PdfImage image, PdfBox box, bool applyOrientation = false)
    {
        ArgumentNullException.ThrowIfNull(image);
        RequireOpen();
        RequireSame(image.Document);
        _images.Add(image.ObjectNumber);

        // The image fills the unit square, its first row at the top. Each case maps that square to the upright one.
        string turn = (applyOrientation ? image.Orientation : 1) switch
        {
            2 => "-1 0 0 1 1 0 cm ",
            3 => "-1 0 0 -1 1 1 cm ",
            4 => "1 0 0 -1 0 1 cm ",
            5 => "0 -1 -1 0 1 1 cm ",
            6 => "0 -1 1 0 0 1 cm ",
            7 => "0 1 1 0 0 0 cm ",
            8 => "0 1 -1 0 1 0 cm ",
            _ => "",
        };
        _content.Append($"q {N(box.Width)} 0 0 {N(box.Height)} {N(box.X)} {N(Height - box.Y - box.Height)} cm {turn}/I{image.ObjectNumber} Do Q\n");
    }

    /// <summary>
    /// Writes a line of text that is not drawn but can be searched, selected and copied: what a recognizer read at
    /// this place of a scanned page. Any script can be written, right-to-left ones included; no font is needed.
    /// </summary>
    /// <param name="line">The text in reading order.</param>
    /// <param name="box">The place of the line. Its characters are spread evenly over the width.</param>
    /// <param name="rotation">Degrees the box is turned clockwise about its center.</param>
    public void AddHiddenText(string line, PdfBox box, double rotation = 0)
    {
        ArgumentNullException.ThrowIfNull(line);
        RequireOpen();
        line = OneLine(line);
        if (line.Length == 0 || !(box.Width > 0 && box.Height > 0)) return;

        var runs = TextRuns.Split(line);
        int count = runs.Sum(run => run.Text.Length);
        HiddenFont font = _document.HiddenFontFor(count);
        _fonts.Add(font.ObjectNumber);

        double advance = box.Width / count, size = box.Height;
        double stretch = advance / (size * HiddenFont.Width / 1000);
        var (sin, cos) = Math.SinCos(-rotation * Math.PI / 180);
        double centerX = box.X + box.Width / 2, centerY = Height - box.Y - box.Height / 2;

        _content.Append($"q BT 3 Tr /F{font.ObjectNumber} {N(size)} Tf {Number(stretch * 100, 5)} Tz\n");
        double left = -box.Width / 2, baseline = -box.Height * 0.3; // the font reaches from -0.2 to 0.8
        foreach (TextRun run in runs)
        {
            // Right-to-left text goes from left to right as it is seen, which is what readers expect to find and turn around.
            // Mirrored text in reading order is the alternative; pdf.js and MuPDF return its letters backwards.
            if (run.RightToLeft) Array.Reverse(run.Text);
            _content.Append($"{Number(cos, 8)} {Number(sin, 8)} {Number(-sin, 8)} {Number(cos, 8)} ");
            _content.Append($"{N(centerX + left * cos - baseline * sin)} {N(centerY + left * sin + baseline * cos)} Tm <");
            font.Encode(run.Text, _content);
            _content.Append("> Tj\n");
            left += advance * run.Text.Length;
        }

        _content.Append("ET Q\n");
    }

    /// <summary>Draws a line of text.</summary>
    /// <param name="line">The text.</param>
    /// <param name="font">A font of the same document.</param>
    /// <param name="size">The font size in points.</param>
    /// <param name="x">The left end of the text.</param>
    /// <param name="baseline">The distance of the baseline from the top of the page.</param>
    /// <param name="color">Black when not given.</param>
    public void DrawText(string line, PdfFont font, double size, double x, double baseline, PdfColor? color = null)
    {
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(font);
        RequireOpen();
        RequireSame(font.Document);
        line = OneLine(line);
        if (line.Length == 0) return;

        _fonts.Add(font.ObjectNumber);
        PdfColor ink = color ?? PdfColor.Black;
        _content.Append($"q {Opacity(ink)}{Rgb(ink)} rg BT /F{font.ObjectNumber} {N(size)} Tf {N(x)} {N(Height - baseline)} Td <");
        font.Encode(line, _content);
        _content.Append("> Tj ET Q\n");
    }

    /// <summary>Draws a rectangle, filled, outlined or both.</summary>
    /// <param name="box">The rectangle.</param>
    /// <param name="fill">The color inside, none when not given.</param>
    /// <param name="stroke">The color of the outline, none when not given.</param>
    /// <param name="lineWidth">The width of the outline in points.</param>
    /// <param name="dash">The length of the dashes and gaps in points, solid when not given.</param>
    public void DrawRectangle(PdfBox box, PdfColor? fill = null, PdfColor? stroke = null, double lineWidth = 1, double? dash = null)
    {
        RequireOpen();
        string path = $"{N(box.X)} {N(Height - box.Y - box.Height)} {N(box.Width)} {N(box.Height)} re";
        if (fill is { } inside) _content.Append($"q {Opacity(inside)}{Rgb(inside)} rg {path} f Q\n");
        if (stroke is { } outline) _content.Append($"q {Opacity(outline)}{Rgb(outline)} RG {N(lineWidth)} w {Dash(dash)}{path} S Q\n");
    }

    /// <summary>Draws a straight line.</summary>
    public void DrawLine(double x1, double y1, double x2, double y2, PdfColor color, double lineWidth = 1, double? dash = null)
    {
        RequireOpen();
        _content.Append($"q {Opacity(color)}{Rgb(color)} RG {N(lineWidth)} w {Dash(dash)}{N(x1)} {N(Height - y1)} m {N(x2)} {N(Height - y2)} l S Q\n");
    }

    internal int Write(PdfOutput output, int parent, CancellationToken cancellationToken)
    {
        _written = true;
        int content = output.WriteCompressed("", Encoding.ASCII.GetBytes(_content.ToString()), cancellationToken);
        _content.Clear();

        var resources = new StringBuilder("<<");
        if (_images.Count > 0) resources.Append($" /XObject << {string.Join(' ', _images.Select(n => $"/I{n} {n} 0 R"))} >>");
        if (_fonts.Count > 0) resources.Append($" /Font << {string.Join(' ', _fonts.Select(n => $"/F{n} {n} 0 R"))} >>");
        if (_opacities.Count > 0) resources.Append($" /ExtGState << {string.Join(' ', _opacities.Select(a => $"/A{a} << /ca {N(a / 255.0)} /CA {N(a / 255.0)} >>"))} >>");
        resources.Append(" >>");

        string unit = _unit > 1 ? $" /UserUnit {N(_unit)}" : "";
        return output.WriteObject($"<< /Type /Page /Parent {parent} 0 R /MediaBox [0 0 {N(Width / _unit)} {N(Height / _unit)}]{unit} /Resources {resources} /Contents {content} 0 R >>");
    }

    private string Opacity(PdfColor color)
    {
        if (color.A == 255) return "";
        _opacities.Add(color.A);
        return $"/A{color.A} gs ";
    }

    // A line break or tab inside a line is a space; other control characters have no place in a page.
    private static string OneLine(string text)
    {
        if (!text.Any(char.IsControl)) return text.Trim();
        return string.Concat(text.Select(c => c is '\t' or '\n' or '\r' ? ' ' : c).Where(c => !char.IsControl(c))).Trim();
    }

    private static string Rgb(PdfColor color) => $"{N(color.R / 255.0)} {N(color.G / 255.0)} {N(color.B / 255.0)}";
    private static string Dash(double? dash) => dash is { } length ? $"[{N(length)}] 0 d " : "";
    private static string N(double value) => PdfOutput.Number(value);
    private static string Number(double value, int digits) => PdfOutput.Number(value, digits);

    private void RequireOpen()
    {
        if (_written) throw new InvalidOperationException("The page is finished: a new one was added, or the document ended.");
    }

    private void RequireSame(PdfDocumentWriter document)
    {
        if (document != _document) throw new ArgumentException("Images and fonts belong to the document they were added to.");
    }
}
