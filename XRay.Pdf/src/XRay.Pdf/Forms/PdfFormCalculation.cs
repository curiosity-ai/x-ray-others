namespace XRay.Pdf.Forms;

/// <summary>What <see cref="PdfAcroForm.Recalculate"/> did: the fields it calculated, the fields it formatted, and the fields whose scripts it did not run.</summary>
/// <remarks>
/// ISO 32000-2 §12.6.3, Table 199 (calculate <c>C</c> and format <c>F</c> triggers), and §12.7.3, Table 224 (<c>CO</c>). Only the
/// recognized Acrobat calls are evaluated, in C#; no JavaScript is executed: recognizing a fixed call is not running a script.
/// </remarks>
public sealed class PdfFormCalculation
{
    internal PdfFormCalculation(IReadOnlyList<PdfField> calculated, IReadOnlyList<PdfField> formatted, IReadOnlyList<PdfField> unrecognized)
    {
        Calculated = calculated;
        Formatted = formatted;
        Unrecognized = unrecognized;
    }

    /// <summary>Gets the fields whose recognized calculate script was evaluated, in calculation order (<c>CO</c>).</summary>
    /// <remarks>ISO 32000-2 §12.7.3, Table 224.</remarks>
    public IReadOnlyList<PdfField> Calculated { get; }

    /// <summary>Gets the text fields whose appearance shows the display string of their recognized format script: the calculated ones in calculation order, then the others in form order.</summary>
    /// <remarks>ISO 32000-2 §12.6.3, Table 199 (<c>F</c>), and §12.7.4.3.</remarks>
    public IReadOnlyList<PdfField> Formatted { get; }

    /// <summary>Gets the fields with a calculate or format script that was not recognized, and so not run; each has a <c>FormScriptNotRecognized</c> diagnostic.</summary>
    /// <remarks>ISO 32000-2 §12.6.3, Table 199.</remarks>
    public IReadOnlyList<PdfField> Unrecognized { get; }
}
