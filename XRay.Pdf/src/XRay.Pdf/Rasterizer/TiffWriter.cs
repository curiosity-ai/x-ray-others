using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;
using XRay.Pdf.Filters;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Rendering;

/// <summary>
/// Writes bitmaps as the pages of one TIFF file, one image file directory (IFD) per page: RGB, gray or bitonal, uncompressed or
/// compressed with LZW, Deflate, PackBits, CCITT Group 4 or JPEG.
/// </summary>
/// <remarks>
/// <para>
/// TIFF 6.0 (Adobe, 1992): a little-endian header (§2), then per page the strips of image data and an IFD of tags sorted by
/// number, linked from the header or the previous IFD (§2, "Image File Directory"). Each page writes <c>ImageWidth</c>,
/// <c>ImageLength</c>, <c>BitsPerSample</c>, <c>Compression</c>, <c>PhotometricInterpretation</c>, <c>StripOffsets</c>,
/// <c>SamplesPerPixel</c>, <c>RowsPerStrip</c>, <c>StripByteCounts</c>, <c>XResolution</c>, <c>YResolution</c>,
/// <c>PlanarConfiguration</c> 1, <c>ResolutionUnit</c> 2 (inch) and <c>PageNumber</c> (its index and 0, the total being unknown
/// while streaming), with <c>T6Options</c> for Group 4, <c>ExtraSamples</c> 2 (unassociated alpha) when alpha is kept, and
/// <c>YCbCrSubSampling</c> and <c>ReferenceBlackWhite</c> for JPEG color.
/// </para>
/// <para>
/// Pixels are un-premultiplied from the bitmap's premultiplied BGRA and composited over white unless <see cref="TiffOptions.Alpha"/>
/// keeps them. Gray and RGB are 8 bits per sample (photometric 1 and 2). Bitonal pages are binarized
/// (<see cref="TiffOptions.Binarization"/>) and written with photometric 0, white is zero, the fax convention; Group 4 codes them
/// with <see cref="CcittFaxEncoder"/> (ITU-T T.6) in one strip per page. JPEG (TIFF Technical Note 2, compression 7) writes one
/// strip per page holding a complete baseline JPEG stream from <see cref="DctEncoder"/>: YCbCr 4:2:0 (photometric 6) for RGB, one
/// component for gray. The other compressions write strips of about 64 KB of uncompressed data: LZW as libtiff codes it (TIFF 6.0
/// §13), Deflate as zlib streams (compression 8), PackBits row by row (§9).
/// </para>
/// <para>
/// The writer streams: each page is encoded and written when it is added, and its IFD is linked by patching the previous IFD's
/// next-IFD offset (or the header's first one), so the stream must be seekable. Every IFD is written with a next-IFD offset of 0,
/// so the file is complete after each page; <see cref="Complete"/> flushes and closes the writer. The stream is the caller's: it is
/// never closed. TIFF offsets are 32-bit: a page that would end the file past 4 GB throws before anything of it is written
/// (BigTIFF is not written).
/// </para>
/// <para>
/// Thread safety: one thread uses a writer. Rendering pages in parallel and adding them in order is the caller's choice. Encoding
/// keeps pooled row and page buffers; nothing is allocated per row (Deflate allocates the BCL deflater once per strip).
/// </para>
/// </remarks>
public sealed class TiffWriter : IDisposable
{
    private const int StripTarget = 64 * 1024;
    private const int MaxTags = 20;
    private static readonly CosName WidthName = new("Width");
    private static readonly CosName HeightName = new("Height");

    [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "The stream is the caller's; the writer never closes it.")]
    private readonly Stream _stream;
    private readonly long _origin;
    private readonly long _limit;
    private readonly TiffCompression _compression;
    private readonly TiffColor _color;
    private readonly Binarization _binarization;
    private readonly byte _threshold;
    private readonly bool _alpha;
    private readonly (uint Numerator, uint Denominator) _resolution;
    private readonly RasterBuffer _data = new(64 * 1024);
    private readonly RasterBuffer _directory = new(512);
    private readonly List<uint> _stripOffsets = [];
    private readonly List<uint> _stripCounts = [];
    private readonly StreamEncoderContext _g4Context = new();
    private LzwEncoder? _lzw;
    private Binarizer? _binarizer;
    private CcittFaxEncoder? _g4;
    private long _patch;
    private int _pages;
    private bool _completed;
    private bool _disposed;

    /// <summary>Initializes a new instance of the <see cref="TiffWriter"/> class and writes the TIFF header.</summary>
    /// <param name="stream">A writable, seekable stream; the file starts at its current position.</param>
    /// <param name="options">How pages are written, or <see langword="null"/> for the defaults (LZW, RGB, 72 DPI).</param>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// The stream cannot seek or write, or the options combine Group 4 with a color other than bitonal, JPEG with bitonal, or alpha
    /// with bitonal or JPEG.
    /// </exception>
    /// <remarks>TIFF 6.0 §2 (image file header).</remarks>
    public TiffWriter(Stream stream, TiffOptions? options = null)
        : this(stream, options, uint.MaxValue)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="TiffWriter"/> class with a smaller size limit, so tests can reach it.</summary>
    internal TiffWriter(Stream stream, TiffOptions? options, long limit)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanSeek || !stream.CanWrite)
        {
            throw new ArgumentException("A TIFF file is written to a writable, seekable stream: each page's directory is linked by patching the one before it.", nameof(stream));
        }

        options ??= new TiffOptions();
        _compression = options.Compression;
        _color = options.Color;
        _binarization = options.Binarization;
        _threshold = options.Threshold;
        _alpha = options.Alpha;
        _resolution = Rational(options.Dpi);
        if (Invalid(_compression, _color, _alpha) is { } problem)
        {
            throw new ArgumentException(problem, nameof(options));
        }

        _stream = stream;
        _origin = stream.Position;
        _limit = limit;
        Span<byte> header = stackalloc byte[8];
        header[0] = (byte)'I';
        header[1] = (byte)'I';
        BinaryPrimitives.WriteUInt16LittleEndian(header[2..], 42);
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], 0);
        stream.Write(header);
        _patch = _origin + 4;
    }

    /// <summary>Gets the number of pages written.</summary>
    public int PageCount => _pages;

    /// <summary>Encodes <paramref name="bitmap"/> as the next page and writes it, with its IFD linked after the previous page's.</summary>
    /// <param name="bitmap">The page's pixels; the writer does not keep or dispose it.</param>
    /// <exception cref="ArgumentNullException"><paramref name="bitmap"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">JPEG compression and the bitmap is wider or taller than 65535 pixels.</exception>
    /// <exception cref="InvalidOperationException">The writer was completed, or the page would end the file past 4 GB.</exception>
    /// <exception cref="ObjectDisposedException">The writer was disposed.</exception>
    /// <remarks>TIFF 6.0 §2 (IFD), §3 to §6 (bilevel, grayscale, RGB), §8 (baseline fields).</remarks>
    public void AddPage(Bitmap bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_completed)
        {
            throw new InvalidOperationException("The TIFF file was completed; no page can be added.");
        }

        if (_compression == TiffCompression.Jpeg && (bitmap.Width > ushort.MaxValue || bitmap.Height > ushort.MaxValue))
        {
            throw new ArgumentException("A JPEG page's width and height must be at most 65535 pixels (ITU-T T.81 §B.2.2).", nameof(bitmap));
        }

        int samples = (_color == TiffColor.Rgb ? 3 : 1) + (_alpha ? 1 : 0);
        int bits = _color == TiffColor.Bitonal ? 1 : 8;
        _data.Clear();
        _stripOffsets.Clear();
        _stripCounts.Clear();
        int rowsPerStrip = EncodeStrips(bitmap, samples);

        long dataStart = _stream.Position - _origin;
        long ifd = dataStart + _data.Length;
        int pad = (int)(ifd & 1);
        ifd += pad;
        BuildDirectory(bitmap, samples, bits, rowsPerStrip, (uint)Math.Min(dataStart, uint.MaxValue), (uint)Math.Min(ifd, uint.MaxValue));
        if (ifd + _directory.Length > _limit)
        {
            throw new InvalidOperationException("The page would end the TIFF file past 4 GB, the most its 32-bit offsets reach; BigTIFF is not written.");
        }

        if (pad != 0)
        {
            // The IFD starts on a word boundary (TIFF 6.0 §2). The pad byte goes through the page buffer, not Stream.WriteByte, whose
            // base implementation allocates a one-byte array on every call for a stream that does not override it.
            _data.WriteByte(0);
        }

        _stream.Write(_data.WrittenSpan);
        _stream.Write(_directory.WrittenSpan);
        long end = _stream.Position;
        Span<byte> offset = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(offset, (uint)ifd);
        _stream.Position = _patch;
        _stream.Write(offset);
        _stream.Position = end;
        int entries = BinaryPrimitives.ReadUInt16LittleEndian(_directory.WrittenSpan);
        _patch = _origin + ifd + 2 + (12 * entries);
        _pages++;
    }

    /// <summary>Flushes the stream and closes the writer to further pages. The last IFD already ends the chain with a next-IFD offset of 0.</summary>
    /// <exception cref="InvalidOperationException">No page was added: a TIFF file has at least one IFD.</exception>
    /// <exception cref="ObjectDisposedException">The writer was disposed.</exception>
    /// <remarks>TIFF 6.0 §2: the offset of the next IFD, 0 after the last.</remarks>
    public void Complete()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_completed)
        {
            return;
        }

        if (_pages == 0)
        {
            throw new InvalidOperationException("A TIFF file has at least one page.");
        }

        _stream.Flush();
        _completed = true;
    }

    /// <summary>Completes the file when a page was added, and returns the pooled buffers. The stream stays open.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        if (!_completed && _pages > 0)
        {
            Complete();
        }

        _disposed = true;
        _data.Dispose();
        _directory.Dispose();
        _lzw?.Dispose();
        _binarizer?.Dispose();
    }

    /// <summary>Why a combination of options cannot be written, or <see langword="null"/> when it can.</summary>
    internal static string? Invalid(TiffCompression compression, TiffColor color, bool alpha) => (compression, color) switch
    {
        (TiffCompression.CcittGroup4, not TiffColor.Bitonal) => "CCITT Group 4 codes bitonal pages only; set the color to Bitonal.",
        (TiffCompression.Jpeg, TiffColor.Bitonal) => "JPEG cannot code bitonal pages; use CCITT Group 4 or another compression.",
        _ when alpha && (color == TiffColor.Bitonal || compression == TiffCompression.Jpeg) => "Alpha is kept only for RGB and gray pages without JPEG compression.",
        _ => null,
    };

    /// <summary>A resolution as a TIFF rational: whole numbers over 1, others in thousandths.</summary>
    private static (uint, uint) Rational(double dpi) => dpi == Math.Floor(dpi) ? ((uint)dpi, 1u) : ((uint)Math.Round(dpi * 1000), 1000u);

    /// <summary>Encodes the page's strips into <see cref="_data"/>, recording each one's offset and length; returns the rows per strip.</summary>
    private int EncodeStrips(Bitmap bitmap, int samples)
    {
        int width = bitmap.Width;
        int height = bitmap.Height;
        if (_compression == TiffCompression.CcittGroup4)
        {
            EncodeGroup4(bitmap);
            return height;
        }

        if (_compression == TiffCompression.Jpeg)
        {
            EncodeJpeg(bitmap);
            return height;
        }

        int rowBytes = _color == TiffColor.Bitonal ? (width + 7) >> 3 : checked(width * samples);
        int rowsPerStrip = Math.Clamp(StripTarget / Math.Max(1, rowBytes), 1, height);
        byte[] rented = ArrayPool<byte>.Shared.Rent(rowBytes);
        Binarizer? binarizer = _color == TiffColor.Bitonal ? StartBinarizer(width) : null;
        try
        {
            Span<byte> row = rented.AsSpan(0, rowBytes);
            for (int top = 0; top < height; top += rowsPerStrip)
            {
                int start = _data.Length;
                int bottom = Math.Min(height, top + rowsPerStrip);
                switch (_compression)
                {
                    case TiffCompression.Lzw:
                        _lzw ??= new LzwEncoder(gif: false);
                        _lzw.Begin(_data);
                        for (int y = top; y < bottom; y++)
                        {
                            Convert(bitmap.GetRow(y), row, binarizer);
                            _lzw.Write(row);
                        }

                        _lzw.End();
                        break;
                    case TiffCompression.Deflate:
                        using (var zlib = new ZLibStream(_data.Stream, CompressionLevel.Optimal, leaveOpen: true))
                        {
                            for (int y = top; y < bottom; y++)
                            {
                                Convert(bitmap.GetRow(y), row, binarizer);
                                zlib.Write(row);
                            }
                        }

                        break;
                    case TiffCompression.PackBits:
                        for (int y = top; y < bottom; y++)
                        {
                            Convert(bitmap.GetRow(y), row, binarizer);
                            PackBits.Encode(row, _data);
                        }

                        break;
                    default:
                        for (int y = top; y < bottom; y++)
                        {
                            Convert(bitmap.GetRow(y), row, binarizer);
                            _data.Write(row);
                        }

                        break;
                }

                _stripOffsets.Add((uint)start);
                _stripCounts.Add((uint)(_data.Length - start));
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }

        return rowsPerStrip;
    }

    private void Convert(ReadOnlySpan<byte> bgra, Span<byte> row, Binarizer? binarizer)
    {
        switch (_color)
        {
            case TiffColor.Rgb:
                RasterRows.ToRgb(bgra, row, _alpha);
                break;
            case TiffColor.Gray:
                RasterRows.ToGray(bgra, row, _alpha);
                break;
            default:
                binarizer!.Binarize(bgra, row);
                break;
        }
    }

    private void EncodeGroup4(Bitmap bitmap)
    {
        int rowBytes = (bitmap.Width + 7) >> 3;
        int length = checked(rowBytes * bitmap.Height);
        byte[] packed = ArrayPool<byte>.Shared.Rent(length);
        Binarizer binarizer = StartBinarizer(bitmap.Width);
        try
        {
            for (int y = 0; y < bitmap.Height; y++)
            {
                binarizer.Binarize(bitmap.GetRow(y), packed.AsSpan(y * rowBytes, rowBytes));
            }

            if (_g4 is null || _g4.Columns != bitmap.Width)
            {
                _g4 = new CcittFaxEncoder(bitmap.Width, blackIs1: true);
            }

            _g4.Encode(packed.AsSpan(0, length), _data, _g4Context);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(packed);
        }

        _stripOffsets.Add(0);
        _stripCounts.Add((uint)_data.Length);
    }

    private Binarizer StartBinarizer(int width)
    {
        _binarizer ??= new Binarizer(_binarization, _threshold);
        _binarizer.Begin(width);
        return _binarizer;
    }

    private void EncodeJpeg(Bitmap bitmap)
    {
        int samples = _color == TiffColor.Rgb ? 3 : 1;
        int rowBytes = bitmap.Width * samples;
        int length = checked(rowBytes * bitmap.Height);
        byte[] pixels = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            for (int y = 0; y < bitmap.Height; y++)
            {
                Convert(bitmap.GetRow(y), pixels.AsSpan(y * rowBytes, rowBytes), null);
            }

            var dictionary = new CosDictionary
            {
                [WidthName] = new CosInteger(bitmap.Width),
                [HeightName] = new CosInteger(bitmap.Height),
            };
            new DctEncoder().Encode(pixels.AsSpan(0, length), _data, new StreamEncoderContext { StreamDictionary = dictionary });
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(pixels);
        }

        _stripOffsets.Add(0);
        _stripCounts.Add((uint)_data.Length);
    }

    /// <summary>Writes the page's IFD into <see cref="_directory"/>: the entry count, the entries in tag order, a next-IFD offset of 0, then the values that do not fit in an entry.</summary>
    private void BuildDirectory(Bitmap bitmap, int samples, int bits, int rowsPerStrip, uint dataStart, uint ifd)
    {
        Span<Entry> entries = stackalloc Entry[MaxTags];
        int count = 0;
        bool jpegColor = _compression == TiffCompression.Jpeg && _color == TiffColor.Rgb;
        ushort compression = _compression switch
        {
            TiffCompression.None => 1,
            TiffCompression.Lzw => 5,
            TiffCompression.Deflate => 8,
            TiffCompression.PackBits => 32773,
            TiffCompression.CcittGroup4 => 4,
            _ => 7,
        };
        ushort photometric = _color switch
        {
            TiffColor.Bitonal => 0,
            TiffColor.Gray => 1,
            _ => jpegColor ? (ushort)6 : (ushort)2,
        };
        int strips = _stripOffsets.Count;

        entries[count++] = new Entry(256, Long, 1, (uint)bitmap.Width);                // ImageWidth
        entries[count++] = new Entry(257, Long, 1, (uint)bitmap.Height);               // ImageLength
        entries[count++] = new Entry(258, Short, samples, 0, Extra.BitsPerSample);     // BitsPerSample
        entries[count++] = new Entry(259, Short, 1, compression);                      // Compression
        entries[count++] = new Entry(262, Short, 1, photometric);                      // PhotometricInterpretation
        entries[count++] = new Entry(273, Long, strips, 0, Extra.StripOffsets);        // StripOffsets
        entries[count++] = new Entry(277, Short, 1, (uint)samples);                    // SamplesPerPixel
        entries[count++] = new Entry(278, Long, 1, (uint)rowsPerStrip);                // RowsPerStrip
        entries[count++] = new Entry(279, Long, strips, 0, Extra.StripCounts);         // StripByteCounts
        entries[count++] = new Entry(282, RationalType, 1, 0, Extra.Resolution);       // XResolution
        entries[count++] = new Entry(283, RationalType, 1, 0, Extra.Resolution);       // YResolution
        entries[count++] = new Entry(284, Short, 1, 1);                                // PlanarConfiguration: chunky
        if (_compression == TiffCompression.CcittGroup4)
        {
            entries[count++] = new Entry(293, Long, 1, 0);                             // T6Options: no uncompressed mode
        }

        entries[count++] = new Entry(296, Short, 1, 2);                                // ResolutionUnit: inch
        entries[count++] = new Entry(297, Short, 2, (uint)_pages & 0xFFFF);            // PageNumber: this page, total unknown
        if (_alpha)
        {
            entries[count++] = new Entry(338, Short, 1, 2);                            // ExtraSamples: unassociated alpha
        }

        if (jpegColor)
        {
            entries[count++] = new Entry(530, Short, 2, 2 | (2u << 16));               // YCbCrSubSampling: 2, 2
            entries[count++] = new Entry(532, RationalType, 6, 0, Extra.ReferenceBlackWhite);
        }

        // Out-of-line values follow the entries and the next-IFD offset, each on a word boundary.
        _directory.Clear();
        uint values = ifd + 2 + (uint)(12 * count) + 4;
        Span<byte> head = _directory.GetSpan(2 + (12 * count) + 4);
        BinaryPrimitives.WriteUInt16LittleEndian(head, (ushort)count);
        int extraLength = 0;
        for (int i = 0; i < count; i++)
        {
            Entry entry = entries[i];
            Span<byte> field = head.Slice(2 + (12 * i), 12);
            BinaryPrimitives.WriteUInt16LittleEndian(field, entry.Tag);
            BinaryPrimitives.WriteUInt16LittleEndian(field[2..], entry.Type);
            BinaryPrimitives.WriteUInt32LittleEndian(field[4..], (uint)entry.Count);
            int size = entry.Count * (entry.Type == Short ? 2 : entry.Type == Long ? 4 : 8);
            if (entry.Extra == Extra.None)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(field[8..], entry.Value);
            }
            else if (size <= 4)
            {
                WriteValues(field.Slice(8, 4), entry.Extra, dataStart, samples);
            }
            else
            {
                BinaryPrimitives.WriteUInt32LittleEndian(field[8..], values + (uint)extraLength);
                extraLength += (size + 1) & ~1;
            }
        }

        BinaryPrimitives.WriteUInt32LittleEndian(head[(2 + (12 * count))..], 0);
        _directory.Advance(2 + (12 * count) + 4);
        for (int i = 0; i < count; i++)
        {
            Entry entry = entries[i];
            int size = entry.Count * (entry.Type == Short ? 2 : entry.Type == Long ? 4 : 8);
            if (entry.Extra != Extra.None && size > 4)
            {
                int padded = (size + 1) & ~1;
                Span<byte> span = _directory.GetSpan(padded)[..padded];
                span.Clear();
                WriteValues(span, entry.Extra, dataStart, samples);
                _directory.Advance(padded);
            }
        }
    }

    private void WriteValues(Span<byte> span, Extra extra, uint dataStart, int samples)
    {
        switch (extra)
        {
            case Extra.BitsPerSample:
                ushort bits = _color == TiffColor.Bitonal ? (ushort)1 : (ushort)8;
                for (int i = 0; i < samples; i++)
                {
                    BinaryPrimitives.WriteUInt16LittleEndian(span[(2 * i)..], bits);
                }

                break;
            case Extra.StripOffsets:
                for (int i = 0; i < _stripOffsets.Count; i++)
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(span[(4 * i)..], dataStart + _stripOffsets[i]);
                }

                break;
            case Extra.StripCounts:
                for (int i = 0; i < _stripCounts.Count; i++)
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(span[(4 * i)..], _stripCounts[i]);
                }

                break;
            case Extra.Resolution:
                BinaryPrimitives.WriteUInt32LittleEndian(span, _resolution.Numerator);
                BinaryPrimitives.WriteUInt32LittleEndian(span[4..], _resolution.Denominator);
                break;
            case Extra.ReferenceBlackWhite:
                ReadOnlySpan<uint> reference = [0, 255, 128, 255, 128, 255];
                for (int i = 0; i < reference.Length; i++)
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(span[(8 * i)..], reference[i]);
                    BinaryPrimitives.WriteUInt32LittleEndian(span[((8 * i) + 4)..], 1);
                }

                break;
        }
    }

    private const ushort Short = 3;
    private const ushort Long = 4;
    private const ushort RationalType = 5;

    private enum Extra : byte
    {
        None,
        BitsPerSample,
        StripOffsets,
        StripCounts,
        Resolution,
        ReferenceBlackWhite,
    }

    private readonly record struct Entry(ushort Tag, ushort Type, int Count, uint Value, Extra Extra = Extra.None);
}
