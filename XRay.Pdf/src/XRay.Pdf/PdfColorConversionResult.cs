using XRay.Pdf.Diagnostics;

namespace XRay.Pdf;

/// <summary>What <see cref="PdfDocument.ConvertColors(Graphics.DeviceColorModel, PdfColorConversionOptions)"/> changed, and what it kept.</summary>
/// <remarks>ISO 32000-2 §8.6.8, §8.9.5 and §8.7.4.</remarks>
public sealed class PdfColorConversionResult
{
    internal PdfColorConversionResult(int operatorsRewritten, int imagesConverted, int shadingsConverted, IReadOnlyList<Diagnostic> diagnostics)
    {
        OperatorsRewritten = operatorsRewritten;
        ImagesConverted = imagesConverted;
        ShadingsConverted = shadingsConverted;
        Diagnostics = diagnostics;
    }

    /// <summary>Gets the number of color operators replaced in content streams (<c>g rg k cs sc scn</c> and their stroking forms).</summary>
    /// <remarks>ISO 32000-2 §8.6.8, Table 73.</remarks>
    public int OperatorsRewritten { get; }

    /// <summary>Gets the number of images converted: image XObjects written again or given a converted palette, and inline images.</summary>
    /// <remarks>ISO 32000-2 §8.9.5 and §8.9.7.</remarks>
    public int ImagesConverted { get; }

    /// <summary>Gets the number of shadings converted, those of shading patterns included.</summary>
    /// <remarks>ISO 32000-2 §8.7.4.</remarks>
    public int ShadingsConverted { get; }

    /// <summary>
    /// Gets what the conversion kept as it was: one <c>ColorConversionImageKept</c> per image it could not convert and one
    /// <c>ColorConversionSpotKept</c> per spot color space kept (<see cref="ColorDiagnostics"/>). They are also recorded on the document.
    /// </summary>
    public IReadOnlyList<Diagnostic> Diagnostics { get; }
}
