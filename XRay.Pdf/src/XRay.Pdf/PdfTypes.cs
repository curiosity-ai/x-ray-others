namespace XRay.Pdf;

/// <summary>A color, with an opacity from 0 (invisible) to 255 (opaque).</summary>
public readonly record struct PdfColor(byte R, byte G, byte B, byte A = 255)
{
    /// <summary>Opaque black.</summary>
    public static PdfColor Black => new(0, 0, 0);

    /// <summary>Opaque white.</summary>
    public static PdfColor White => new(255, 255, 255);
}

/// <summary>
/// A rectangle on a page, in points (1/72 inch) from the page's top left corner, Y growing downwards.
/// </summary>
public readonly record struct PdfBox(double X, double Y, double Width, double Height);

/// <summary>How the pixels handed to <see cref="PdfDocumentWriter.AddImage(ReadOnlySpan{byte}, int, int, PdfPixelFormat, CancellationToken)"/> are stored.</summary>
public enum PdfPixelFormat
{
    /// <summary>One bit per pixel, most significant first, rows padded to a byte; 1 is white.</summary>
    Gray1,

    /// <summary>One byte per pixel.</summary>
    Gray8,

    /// <summary>Red, green, blue.</summary>
    Rgb24,

    /// <summary>Red, green, blue and alpha (not premultiplied).</summary>
    Rgba32,

    /// <summary>Blue, green, red and alpha (not premultiplied).</summary>
    Bgra32,
}

/// <summary>The document properties a viewer shows.</summary>
public sealed class PdfWriterOptions
{
    /// <summary>The document's title.</summary>
    public string? Title { get; init; }

    /// <summary>The document's author.</summary>
    public string? Author { get; init; }

    /// <summary>The document's subject.</summary>
    public string? Subject { get; init; }

    /// <summary>The document's keywords.</summary>
    public string? Keywords { get; init; }

    /// <summary>The program the content came from.</summary>
    public string? Creator { get; init; }

    /// <summary>The program that wrote the file.</summary>
    public string? Producer { get; init; } = "X-Ray.Pdf";

    /// <summary>When the document was created. Left out when not set, so the same input gives the same bytes.</summary>
    public DateTimeOffset? Created { get; init; }

    /// <summary>The language of the text, as a BCP 47 tag such as <c>de-DE</c>.</summary>
    public string? Language { get; init; }

    /// <summary>The most pixels an image may have. A larger one is refused, because its header alone can ask for any amount of memory.</summary>
    public long MaxImagePixels { get; init; } = 1_000_000_000;

    /// <summary>Leave the output stream open when the writer is disposed.</summary>
    public bool LeaveOpen { get; init; } = true;
}
