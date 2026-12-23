using System.Buffers;
using XRay.Pdf.Filters.Ccitt;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Filters;

/// <summary>
/// The <c>CCITTFaxDecode</c> encoder for Group 4 (<c>K</c> &lt; 0): bilevel rows coded two-dimensionally, each against the row above,
/// as fax machines, scanners and TIFF files code text pages. Lossless: <see cref="CcittFaxDecodeFilter"/> decodes the output to
/// exactly the rows it was given.
/// </summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §7.4.6, Table 11; ITU-T T.6 §2 (Modified Modified READ: pass, vertical and horizontal modes, §2.2; EOFB, §2.4) with the
/// code tables of ITU-T T.4 §4.1.2. Group 3 (<c>K</c> = 0 and <c>K</c> &gt; 0) is not written.
/// </para>
/// <para>
/// The data is <c>ceil(Columns / 8)</c> bytes per row, MSB first, as <see cref="CcittFaxDecodeFilter"/> outputs it: a 0 bit is black
/// unless <see cref="BlackIs1"/> is true; pad bits after the last column are ignored. The output ends with EOFB and is padded to
/// a byte with zero bits.
/// </para>
/// <para>
/// The stream's <c>DecodeParms</c> (<see cref="StreamEncoderContext.Parameters"/>) must describe what this encoder writes: <c>K</c>
/// negative, <c>Columns</c> and <c>BlackIs1</c> equal to this instance's (Table 11 defaults: 1728 and false), <c>EndOfLine</c>
/// false. <c>EncodedByteAlign</c> true starts each row's code on a byte boundary; <c>EndOfBlock</c> false leaves out EOFB (the
/// decoder then needs <c>Rows</c>). With no parameters and a stream dictionary that names no <c>Filter</c>, the encoder stands alone
/// (a TIFF strip, a test) and writes this instance's configuration with EOFB.
/// </para>
/// <para>
/// Not a default encoder, since its columns are fixed when it is constructed: register one with
/// <see cref="PdfOptions.UseStreamEncoder"/>, or call <see cref="Encode"/> directly. Thread safety: immutable and stateless; one
/// instance serves every thread. An encode allocates two pooled arrays of changing elements, nothing per row.
/// </para>
/// </remarks>
public sealed class CcittFaxEncoder : IStreamEncoder
{
    private static readonly CosName K = new("K");
    private static readonly CosName EndOfLine = new("EndOfLine");
    private static readonly CosName EncodedByteAlign = new("EncodedByteAlign");
    private static readonly CosName ColumnsName = new("Columns");
    private static readonly CosName EndOfBlock = new("EndOfBlock");
    private static readonly CosName BlackIs1Name = new("BlackIs1");
    private static readonly CosName Filter = new("Filter");

    /// <summary>Initializes a new instance of the <see cref="CcittFaxEncoder"/> class.</summary>
    /// <param name="columns">The pixels per row, 1 or more (the <c>Columns</c> parameter).</param>
    /// <param name="blackIs1">Whether a 1 bit of the data is black (the <c>BlackIs1</c> parameter); by default a 0 bit is black.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="columns"/> is not positive.</exception>
    /// <remarks>ISO 32000-2 §7.4.6, Table 11.</remarks>
    public CcittFaxEncoder(int columns, bool blackIs1 = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(columns);
        Columns = columns;
        BlackIs1 = blackIs1;
    }

    /// <summary>Gets the pixels per row.</summary>
    /// <remarks>ISO 32000-2 §7.4.6, Table 11: <c>Columns</c>.</remarks>
    public int Columns { get; }

    /// <summary>Gets a value indicating whether a 1 bit of the data is black.</summary>
    /// <remarks>ISO 32000-2 §7.4.6, Table 11: <c>BlackIs1</c>.</remarks>
    public bool BlackIs1 { get; }

    /// <inheritdoc/>
    /// <remarks>ISO 32000-2 §7.4.6: <c>CCITTFaxDecode</c>.</remarks>
    public CosName Name => FilterNames.CcittFaxDecode;

    /// <inheritdoc/>
    /// <exception cref="ArgumentException">
    /// The data is not a whole number of rows, or the parameters ask for Group 3, other columns or polarity, or EOLs.
    /// </exception>
    /// <remarks>ISO 32000-2 §7.4.6, Table 11; ITU-T T.6 §2.2 and §2.4.</remarks>
    public void Encode(ReadOnlySpan<byte> data, IBufferWriter<byte> output, StreamEncoderContext context)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(context);
        (bool byteAlign, bool endOfBlock) = ReadParameters(context);
        int rowBytes = (int)(((long)Columns + 7) >> 3);
        if (data.Length % rowBytes != 0)
        {
            throw new ArgumentException($"The data is not a whole number of rows of {rowBytes} bytes ({Columns} columns).", nameof(data));
        }

        G4Encoder.Encode(data, Columns, data.Length / rowBytes, BlackIs1, byteAlign, endOfBlock, output);
    }

    private (bool ByteAlign, bool EndOfBlock) ReadParameters(StreamEncoderContext context)
    {
        CosDictionary? parameters = context.Parameters;
        if (parameters is null)
        {
            if (context.StreamDictionary.ContainsKey(Filter))
            {
                throw new ArgumentException("A stream with no DecodeParms decodes as Group 3 (K 0, 1728 columns); Group 4 needs K -1 and its Columns in DecodeParms.", nameof(context));
            }

            return (false, true);
        }

        if (Integer(parameters, K, 0) >= 0)
        {
            throw new ArgumentException("Only Group 4 (K < 0) is encoded.", nameof(context));
        }

        if (Integer(parameters, ColumnsName, 1728) != Columns)
        {
            throw new ArgumentException($"DecodeParms Columns must be {Columns}, the encoder's columns.", nameof(context));
        }

        if (Boolean(parameters, BlackIs1Name, false) != BlackIs1)
        {
            throw new ArgumentException($"DecodeParms BlackIs1 must be {(BlackIs1 ? "true" : "false")}, the encoder's polarity.", nameof(context));
        }

        if (Boolean(parameters, EndOfLine, false))
        {
            throw new ArgumentException("EOLs (EndOfLine true) are not written.", nameof(context));
        }

        return (Boolean(parameters, EncodedByteAlign, false), Boolean(parameters, EndOfBlock, true));
    }

    private static long Integer(CosDictionary parameters, CosName key, long fallback) => parameters.TryGetValue(key, out CosObject? value) switch
    {
        false => fallback,
        true when value is CosInteger integer => integer.Value,
        _ => throw new ArgumentException($"DecodeParms {key} must be an integer.", nameof(parameters)),
    };

    private static bool Boolean(CosDictionary parameters, CosName key, bool fallback) => parameters.TryGetValue(key, out CosObject? value) switch
    {
        false => fallback,
        true when value is CosBoolean boolean => boolean.Value,
        _ => throw new ArgumentException($"DecodeParms {key} must be a boolean.", nameof(parameters)),
    };
}
