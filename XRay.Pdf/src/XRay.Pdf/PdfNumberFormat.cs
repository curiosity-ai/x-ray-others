using System.Globalization;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Objects;

namespace XRay.Pdf;

/// <summary>How a number format shows the fractional part of its value: a number format dictionary's <c>F</c> entry.</summary>
/// <remarks>ISO 32000-2 §12.9.1, Table 268.</remarks>
public enum PdfFractionStyle
{
    /// <summary>As a decimal, to the precision of <see cref="PdfNumberFormat.Denominator"/> (<c>D</c>, the default).</summary>
    DecimalPlaces,

    /// <summary>As a fraction whose denominator is <see cref="PdfNumberFormat.Denominator"/> (<c>F</c>).</summary>
    Fraction,

    /// <summary>No fractional part: rounded to the nearest whole unit (<c>R</c>).</summary>
    Round,

    /// <summary>No fractional part: truncated to whole units (<c>T</c>).</summary>
    Truncate,
}

/// <summary>Where a number format's unit label goes: a number format dictionary's <c>O</c> entry.</summary>
/// <remarks>ISO 32000-2 §12.9.1, Table 268.</remarks>
public enum PdfUnitLabelPosition
{
    /// <summary>After the value (<c>S</c>, the default).</summary>
    Suffix,

    /// <summary>Before the value (<c>P</c>).</summary>
    Prefix,
}

/// <summary>
/// One unit of a number format array (a number format dictionary): its label, the factor that converts into it, and how its value is
/// written. Arrays of them, largest unit first, turn a measurement into text such as <c>1 mi 2,378 ft 7 5/8 in</c>.
/// </summary>
/// <param name="Unit">The unit's label (<c>U</c>, required), such as <c>ft</c>.</param>
/// <param name="ConversionFactor">
/// The factor (<c>C</c>, required) that multiplies a value in the previous element's units into this unit; for the first element of an
/// array, the factor from the units the measure dictionary's entry names (default user space units for <c>X</c>).
/// </param>
/// <remarks>ISO 32000-2 §12.9.1, Table 268, and §12.9.2 (the formatting algorithm, <see cref="Format"/>).</remarks>
public sealed record PdfNumberFormat(string Unit, double ConversionFactor)
{
    private static readonly CosName TypeKey = new("Type");
    private static readonly CosName NumberFormatName = new("NumberFormat");
    private static readonly CosName UKey = new("U");
    private static readonly CosName CKey = new("C");
    private static readonly CosName FKey = new("F");
    private static readonly CosName DKey = new("D");
    private static readonly CosName FdKey = new("FD");
    private static readonly CosName RtKey = new("RT");
    private static readonly CosName RdKey = new("RD");
    private static readonly CosName PsKey = new("PS");
    private static readonly CosName SsKey = new("SS");
    private static readonly CosName OKey = new("O");

    /// <summary>Gets how the fractional part is shown (<c>F</c>; meaningful for the last element of an array). Default <see cref="PdfFractionStyle.DecimalPlaces"/>.</summary>
    /// <remarks>ISO 32000-2 §12.9.1, Table 268.</remarks>
    public PdfFractionStyle FractionStyle { get; init; }

    /// <summary>
    /// Gets the precision of a decimal (a multiple of 10: 100 shows hundredths) or the denominator of a fraction (<c>D</c>), or
    /// <see langword="null"/> for the default: 100 for a decimal, 16 for a fraction.
    /// </summary>
    /// <remarks>ISO 32000-2 §12.9.1, Table 268.</remarks>
    public int? Denominator { get; init; }

    /// <summary>Gets whether a fraction keeps its denominator unreduced and a decimal its low-order zeros (<c>FD</c>). Default <see langword="false"/>.</summary>
    /// <remarks>ISO 32000-2 §12.9.1, Table 268.</remarks>
    public bool KeepsPrecision { get; init; }

    /// <summary>Gets the text between orders of thousands (<c>RT</c>). Default a comma.</summary>
    /// <remarks>ISO 32000-2 §12.9.1, Table 268.</remarks>
    public string ThousandsSeparator { get; init; } = ",";

    /// <summary>Gets the decimal mark (<c>RD</c>; an empty string means the default). Default a period.</summary>
    /// <remarks>ISO 32000-2 §12.9.1, Table 268.</remarks>
    public string DecimalSeparator { get; init; } = ".";

    /// <summary>Gets the text before the unit label (<c>PS</c>). Default one space.</summary>
    /// <remarks>ISO 32000-2 §12.9.1, Table 268.</remarks>
    public string LabelPrefix { get; init; } = " ";

    /// <summary>Gets the text after the unit label (<c>SS</c>). Default one space.</summary>
    /// <remarks>ISO 32000-2 §12.9.1, Table 268.</remarks>
    public string LabelSuffix { get; init; } = " ";

    /// <summary>Gets where the unit label goes (<c>O</c>). Default <see cref="PdfUnitLabelPosition.Suffix"/>.</summary>
    /// <remarks>ISO 32000-2 §12.9.1, Table 268.</remarks>
    public PdfUnitLabelPosition LabelPosition { get; init; }

    /// <summary>
    /// Formats a measurement with a number format array by the algorithm of §12.9.2: the value is multiplied by the first element's
    /// factor, each element but the last shows its whole units and passes the fraction on to the next, and the last shows the
    /// fraction in its style. Leading and trailing white space is trimmed.
    /// </summary>
    /// <param name="value">The measurement in the units the array's entry starts from (default user space units for <c>X</c>, <c>D</c> and <c>A</c> after the axis factors).</param>
    /// <param name="formats">The number format array, largest unit first.</param>
    /// <returns>The text; the number alone, in invariant culture, when <paramref name="formats"/> is empty.</returns>
    /// <remarks>ISO 32000-2 §12.9.2.</remarks>
    public static string Format(double value, IReadOnlyList<PdfNumberFormat> formats)
    {
        ArgumentNullException.ThrowIfNull(formats);
        Span<char> buffer = stackalloc char[256];
        if (TryFormat(value, formats, buffer, out int written))
        {
            return new string(buffer[..written]);
        }

        char[] large = new char[4096];
        return TryFormat(value, formats, large, out written) ? new string(large, 0, written) : value.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Formats a measurement like <see cref="Format"/> into a buffer, without allocating.</summary>
    /// <param name="value">The measurement in the units the array's entry starts from.</param>
    /// <param name="formats">The number format array, largest unit first.</param>
    /// <param name="destination">Receives the text.</param>
    /// <param name="charsWritten">The number of characters written.</param>
    /// <returns>Whether the text fit.</returns>
    /// <remarks>ISO 32000-2 §12.9.2.</remarks>
    public static bool TryFormat(double value, IReadOnlyList<PdfNumberFormat> formats, Span<char> destination, out int charsWritten)
    {
        ArgumentNullException.ThrowIfNull(formats);
        double factor = formats.Count > 0 && double.IsFinite(formats[0].ConversionFactor) ? formats[0].ConversionFactor : 1;
        return TryFormatScaled(value * factor, formats, destination, out charsWritten);
    }

    /// <summary>Formats a value already in the first element's units (steps c to e of §12.9.2, after step b).</summary>
    internal static bool TryFormatScaled(double value, IReadOnlyList<PdfNumberFormat> formats, Span<char> destination, out int charsWritten)
    {
        var writer = new SpanWriter(destination);
        if (!double.IsFinite(value))
        {
            value = 0;
        }

        if (formats.Count == 0)
        {
            bool fit = value.TryFormat(destination, out charsWritten, "0.##", CultureInfo.InvariantCulture);
            return fit;
        }

        if (value < 0 && !IsZero(formats, value))
        {
            writer.Append("-");
            value = -value;
        }
        else
        {
            value = Math.Abs(value);
        }

        for (int i = 0; i < formats.Count; i++)
        {
            PdfNumberFormat format = formats[i];
            bool last = i == formats.Count - 1;
            if (last)
            {
                format.AppendLast(ref writer, value);
                break;
            }

            double whole = Math.Floor(value + 1e-9);
            double fraction = value - whole;
            if (fraction < 1e-9)
            {
                fraction = 0;
            }

            if (format.LabelPosition == PdfUnitLabelPosition.Prefix)
            {
                format.AppendLabel(ref writer);
                format.AppendWhole(ref writer, whole);
            }
            else
            {
                format.AppendWhole(ref writer, whole);
                format.AppendLabel(ref writer);
            }

            if (fraction == 0)
            {
                break;
            }

            PdfNumberFormat next = formats[i + 1];
            value = fraction * (double.IsFinite(next.ConversionFactor) ? next.ConversionFactor : 1);
        }

        return writer.Finish(out charsWritten);
    }

    // A negative value that rounds to zero is shown without its sign.
    private static bool IsZero(IReadOnlyList<PdfNumberFormat> formats, double value) =>
        formats.Count == 1 && formats[0].FractionStyle == PdfFractionStyle.DecimalPlaces && Math.Round(-value, formats[0].Digits) == 0;

    private int Digits
    {
        get
        {
            int precision = Denominator is > 0 ? Denominator.Value : 100;
            int digits = 0;
            while (precision >= 10 && digits < 10)
            {
                precision /= 10;
                digits++;
            }

            return digits;
        }
    }

    private void AppendLast(ref SpanWriter writer, double value)
    {
        bool prefix = LabelPosition == PdfUnitLabelPosition.Prefix;
        if (prefix)
        {
            AppendLabel(ref writer);
        }

        switch (FractionStyle)
        {
            case PdfFractionStyle.Round:
                AppendWhole(ref writer, Math.Round(value, MidpointRounding.AwayFromZero));
                break;
            case PdfFractionStyle.Truncate:
                AppendWhole(ref writer, Math.Floor(value + 1e-9));
                break;
            case PdfFractionStyle.Fraction:
                {
                    int denominator = Denominator is > 0 ? Denominator.Value : 16;
                    double whole = Math.Floor(value + 1e-9);
                    long numerator = (long)Math.Round((value - whole) * denominator, MidpointRounding.AwayFromZero);
                    if (numerator >= denominator)
                    {
                        whole++;
                        numerator = 0;
                    }

                    long shown = denominator;
                    if (!KeepsPrecision && numerator > 0)
                    {
                        long gcd = Gcd(numerator, shown);
                        numerator /= gcd;
                        shown /= gcd;
                    }

                    if (whole > 0 || numerator == 0)
                    {
                        AppendWhole(ref writer, whole);
                    }

                    if (numerator > 0)
                    {
                        if (whole > 0)
                        {
                            writer.Append(" ");
                        }

                        writer.AppendInteger(numerator);
                        writer.Append("/");
                        writer.AppendInteger(shown);
                    }

                    break;
                }

            default:
                {
                    int digits = Digits;
                    double rounded = Math.Round(value, digits, MidpointRounding.AwayFromZero);
                    double whole = Math.Floor(rounded);
                    AppendWhole(ref writer, whole);
                    long fraction = (long)Math.Round((rounded - whole) * Math.Pow(10, digits));
                    int shownDigits = digits;
                    if (!KeepsPrecision)
                    {
                        while (shownDigits > 0 && fraction % 10 == 0)
                        {
                            fraction /= 10;
                            shownDigits--;
                        }
                    }

                    if (shownDigits > 0)
                    {
                        writer.Append(DecimalSeparator.Length == 0 ? "." : DecimalSeparator);
                        writer.AppendInteger(fraction, shownDigits);
                    }

                    break;
                }
        }

        if (!prefix)
        {
            AppendLabel(ref writer);
        }
    }

    private static long Gcd(long a, long b)
    {
        while (b != 0)
        {
            (a, b) = (b, a % b);
        }

        return Math.Max(a, 1);
    }

    private void AppendWhole(ref SpanWriter writer, double whole)
    {
        if (whole >= long.MaxValue / 2)
        {
            writer.AppendInteger(long.MaxValue / 2);
            return;
        }

        long integer = (long)whole;
        Span<char> digits = stackalloc char[20];
        integer.TryFormat(digits, out int count, default, CultureInfo.InvariantCulture);
        for (int i = 0; i < count; i++)
        {
            if (i > 0 && (count - i) % 3 == 0)
            {
                writer.Append(ThousandsSeparator);
            }

            writer.Append(digits.Slice(i, 1));
        }
    }

    private void AppendLabel(ref SpanWriter writer)
    {
        writer.Append(LabelPrefix);
        writer.Append(Unit);
        writer.Append(LabelSuffix);
    }

    /// <summary>Writes the number format dictionary, with only the entries that differ from their defaults.</summary>
    internal CosDictionary ToCos()
    {
        var dictionary = new CosDictionary
        {
            [TypeKey] = NumberFormatName,
            [UKey] = Text(Unit),
            [CKey] = new CosReal(ConversionFactor),
        };
        if (FractionStyle != PdfFractionStyle.DecimalPlaces)
        {
            dictionary[FKey] = new CosName(FractionStyle switch
            {
                PdfFractionStyle.Fraction => "F",
                PdfFractionStyle.Round => "R",
                _ => "T",
            });
        }

        if (Denominator is { } denominator)
        {
            dictionary[DKey] = new CosInteger(denominator);
        }

        if (KeepsPrecision)
        {
            dictionary[FdKey] = CosBoolean.True;
        }

        if (ThousandsSeparator != ",")
        {
            dictionary[RtKey] = Text(ThousandsSeparator);
        }

        if (DecimalSeparator != ".")
        {
            dictionary[RdKey] = Text(DecimalSeparator);
        }

        if (LabelPrefix != " ")
        {
            dictionary[PsKey] = Text(LabelPrefix);
        }

        if (LabelSuffix != " ")
        {
            dictionary[SsKey] = Text(LabelSuffix);
        }

        if (LabelPosition == PdfUnitLabelPosition.Prefix)
        {
            dictionary[OKey] = new CosName("P");
        }

        return dictionary;
    }

    private static CosString Text(string value) => new(TextStringEncoder.Encode(value));

    /// <summary>Reads a number format array; an element that is not a dictionary is skipped and a missing U or C is repaired, each with a diagnostic.</summary>
    internal static IReadOnlyList<PdfNumberFormat> ReadArray(PdfDocument document, CosObject? value, CosName key, CosReference? owner)
    {
        if (document.Resolve(value) is not CosArray array)
        {
            if (value is not null && document.Resolve(value) is not CosNull)
            {
                Report(document, owner, $"The measure dictionary's {key.Value} entry shall be a number format array; it is ignored.");
            }

            return [];
        }

        var formats = new List<PdfNumberFormat>(array.Count);
        foreach (CosObject element in array)
        {
            if (document.Resolve(element) is not CosDictionary dictionary)
            {
                Report(document, owner, $"An element of the measure dictionary's {key.Value} array is not a number format dictionary; it is skipped.");
                continue;
            }

            formats.Add(Read(document, dictionary, owner));
        }

        return formats;
    }

    private static PdfNumberFormat Read(PdfDocument document, CosDictionary dictionary, CosReference? owner)
    {
        var report = new EntryReport(document, PageDiagnostics.MeasureInvalid, owner, "The number format");
        string? unit = EntryReader.Text(EntryReader.Get(document, dictionary, UKey), UKey, report);
        if (unit is null)
        {
            Report(document, owner, "A number format dictionary has no U entry, which Table 268 requires; it is read as an empty label.");
        }

        double? factor = EntryReader.Number(EntryReader.Get(document, dictionary, CKey), CKey, report);
        if (factor is not { } c || !double.IsFinite(c))
        {
            Report(document, owner, "A number format dictionary has no usable C entry, which Table 268 requires; a factor of 1 is used.");
            factor = 1;
        }

        PdfFractionStyle style = EntryReader.Typed<CosName>(EntryReader.Get(document, dictionary, FKey), FKey, "a name", report)?.Value switch
        {
            "F" => PdfFractionStyle.Fraction,
            "R" => PdfFractionStyle.Round,
            "T" => PdfFractionStyle.Truncate,
            _ => PdfFractionStyle.DecimalPlaces,
        };
        int? denominator = EntryReader.Int32(EntryReader.Get(document, dictionary, DKey), DKey, report);
        return new PdfNumberFormat(unit ?? string.Empty, factor.Value)
        {
            FractionStyle = style,
            Denominator = denominator is > 0 ? denominator : null,
            KeepsPrecision = EntryReader.Boolean(EntryReader.Get(document, dictionary, FdKey), FdKey, report) ?? false,
            ThousandsSeparator = EntryReader.Text(EntryReader.Get(document, dictionary, RtKey), RtKey, report) ?? ",",
            DecimalSeparator = EntryReader.Text(EntryReader.Get(document, dictionary, RdKey), RdKey, report) is { Length: > 0 } rd ? rd : ".",
            LabelPrefix = EntryReader.Text(EntryReader.Get(document, dictionary, PsKey), PsKey, report) ?? " ",
            LabelSuffix = EntryReader.Text(EntryReader.Get(document, dictionary, SsKey), SsKey, report) ?? " ",
            LabelPosition = EntryReader.Typed<CosName>(EntryReader.Get(document, dictionary, OKey), OKey, "a name", report)?.Value == "P"
                ? PdfUnitLabelPosition.Prefix
                : PdfUnitLabelPosition.Suffix,
        };
    }

    internal static void Report(PdfDocument document, CosReference? owner, string message) =>
        document.DiagnosticSink.Report(PageDiagnostics.MeasureInvalid, DiagnosticSeverity.Warning, message, offset: null, owner);

    /// <summary>Appends to a span, remembering whether everything fit, and trims white space at both ends when done.</summary>
    private ref struct SpanWriter(Span<char> destination)
    {
        private readonly Span<char> _destination = destination;
        private int _length;
        private bool _overflow;

        public void Append(scoped ReadOnlySpan<char> text)
        {
            if (_overflow || !text.TryCopyTo(_destination[_length..]))
            {
                _overflow = true;
                return;
            }

            _length += text.Length;
        }

        public void AppendInteger(long value, int minimumDigits = 0)
        {
            Span<char> digits = stackalloc char[20];
            value.TryFormat(digits, out int count, default, CultureInfo.InvariantCulture);
            for (int pad = count; pad < minimumDigits; pad++)
            {
                Append("0");
            }

            Append(digits[..count]);
        }

        public readonly bool Finish(out int written)
        {
            if (_overflow)
            {
                written = 0;
                return false;
            }

            Span<char> text = _destination[.._length];
            int start = 0, end = text.Length;
            while (start < end && char.IsWhiteSpace(text[start]))
            {
                start++;
            }

            while (end > start && char.IsWhiteSpace(text[end - 1]))
            {
                end--;
            }

            if (start > 0)
            {
                text[start..end].CopyTo(text);
            }

            written = end - start;
            return true;
        }
    }
}
