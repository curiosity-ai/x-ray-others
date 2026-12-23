using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;

namespace XRay.Pdf.Images.Import;

/// <summary>
/// Reads a WebP file (RFC 9649): the RIFF container (§2.3, §2.4), the simple lossy and lossless formats (§2.5, §2.6) and the
/// extended format (§2.7) with its alpha (<c>ALPH</c>), color profile (<c>ICCP</c>) and animation (<c>ANIM</c>, <c>ANMF</c>), into
/// 8-bit RGB <see cref="ImportedImage"/>s with their alpha.
/// </summary>
/// <remarks>
/// Lossy frames decode through <see cref="Vp8Decoder"/>, lossless ones and compressed alpha through <see cref="Vp8LDecoder"/>. The
/// frames of an animation are composited on the canvas as §2.7.2 describes: transparent at the start, each frame alpha-blended or
/// not as its blending method says, its rectangle cleared when its disposal method says so before the next. Metadata (<c>EXIF</c>,
/// <c>XMP </c>) and unknown chunks are skipped. Malformed data throws <see cref="InvalidDataException"/>.
/// <para>ISO 32000-2 §8.9.5 (the image XObjects they become) and §11.6.5.2 (the alpha as a soft mask).</para>
/// </remarks>
internal static class WebPReader
{
    /// <summary>Returns whether <paramref name="data"/> starts with a RIFF header of form type <c>WEBP</c>.</summary>
    public static bool IsWebP(ReadOnlySpan<byte> data) => data.Length >= 12 && data.StartsWith("RIFF"u8) && data.Slice(8, 4).SequenceEqual("WEBP"u8);

    /// <summary>Returns the number of frames: one for a still image, the number of <c>ANMF</c> chunks for an animation.</summary>
    /// <exception cref="InvalidDataException">The container is malformed.</exception>
    public static int CountFrames(ReadOnlySpan<byte> webp)
    {
        ReadOnlySpan<byte> chunks = Chunks(webp);
        if (!IsAnimated(chunks))
        {
            return 1;
        }

        int frames = 0;
        for (int at = 0; Next(chunks, ref at, out ReadOnlySpan<byte> type, out _);)
        {
            if (type.SequenceEqual("ANMF"u8))
            {
                frames++;
            }
        }

        if (frames == 0)
        {
            throw new InvalidDataException("The animated WebP file has no ANMF frame (RFC 9649 §2.7.1.1).");
        }

        return frames;
    }

    /// <summary>
    /// Decodes the image, or the first <paramref name="limit"/> composited frames of an animation, passing each to
    /// <paramref name="frame"/> (which disposes it). The frames decode to four bytes a pixel together; the animation ends before a
    /// frame after the first that would take them past <paramref name="maxBytes"/>, with the repair in <paramref name="repairs"/>.
    /// </summary>
    /// <exception cref="InvalidDataException">The file is malformed or larger than <paramref name="maxPixels"/>.</exception>
    public static void ReadFrames(ReadOnlySpan<byte> webp, long maxPixels, long maxBytes, int limit, List<string> repairs, Action<ImportedImage> frame)
    {
        ReadOnlySpan<byte> chunks = Chunks(webp);
        int at = 0;
        Next(chunks, ref at, out ReadOnlySpan<byte> type, out ReadOnlySpan<byte> payload);
        if (type.SequenceEqual("VP8 "u8) || type.SequenceEqual("VP8L"u8))
        {
            (int width, int height) = BitstreamSize(type, payload);
            CheckSize(width, height, maxPixels);
            byte[] rgba = DecodeFrame(default, type, payload, width, height, out string? repair);
            try
            {
#pragma warning disable CA2000 // The callback takes the image and disposes it.
                ImportedImage image = ImportCanvas.FromRgba(rgba, width, height);
#pragma warning restore CA2000
                Report(image, repair);
                frame(image);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rgba);
            }

            return;
        }

        if (!type.SequenceEqual("VP8X"u8) || payload.Length < 10)
        {
            throw new InvalidDataException("The first chunk of a WebP file is none of 'VP8 ', 'VP8L' and 'VP8X' (RFC 9649 §2.5 to §2.7).");
        }

        int canvasWidth = ReadUInt24(payload[4..]) + 1;
        int canvasHeight = ReadUInt24(payload[7..]) + 1;
        CheckSize(canvasWidth, canvasHeight, maxPixels);
        byte[]? profile = null;
        if ((payload[0] & 0x02) == 0)
        {
            ReadOnlySpan<byte> alpha = default;
            while (Next(chunks, ref at, out type, out payload))
            {
                if (type.SequenceEqual("ICCP"u8))
                {
                    profile = payload.ToArray();
                }
                else if (type.SequenceEqual("ALPH"u8))
                {
                    alpha = payload;
                }
                else if (type.SequenceEqual("VP8 "u8) || type.SequenceEqual("VP8L"u8))
                {
                    (int width, int height) = BitstreamSize(type, payload);
                    if (width != canvasWidth || height != canvasHeight)
                    {
                        throw new InvalidDataException(string.Create(
                            CultureInfo.InvariantCulture,
                            $"The {width} x {height} bitstream is not the {canvasWidth} x {canvasHeight} canvas of its VP8X chunk (RFC 9649 §2.7.1)."));
                    }

                    byte[] rgba = DecodeFrame(alpha, type, payload, width, height, out string? repair);
                    try
                    {
#pragma warning disable CA2000 // The callback takes the image and disposes it.
                        ImportedImage image = ImportCanvas.FromRgba(rgba, width, height);
#pragma warning restore CA2000
                        image.IccProfile = profile;
                        Report(image, repair);
                        frame(image);
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(rgba);
                    }

                    return;
                }
            }

            throw new InvalidDataException("The WebP file has no 'VP8 ' or 'VP8L' bitstream chunk (RFC 9649 §2.7.1.3).");
        }

        using var canvas = new ImportCanvas(canvasWidth, canvasHeight);
        int frames = 0;
        bool clearPrevious = false;
        (int Left, int Top, int Width, int Height) previous = default;
        while (frames < limit && Next(chunks, ref at, out type, out payload))
        {
            if (type.SequenceEqual("ICCP"u8))
            {
                profile = payload.ToArray();
                continue;
            }

            if (!type.SequenceEqual("ANMF"u8))
            {
                continue;
            }

            if (ImportCanvas.ExceedsBudget(frames, canvasWidth, canvasHeight, maxBytes, out string? stop))
            {
                repairs.Add(stop);
                break;
            }

            if (payload.Length < 16)
            {
                throw new InvalidDataException("An ANMF chunk is shorter than its 16-byte header (RFC 9649 §2.7.1.1).");
            }

            int left = 2 * ReadUInt24(payload);
            int top = 2 * ReadUInt24(payload[3..]);
            int frameWidth = ReadUInt24(payload[6..]) + 1;
            int frameHeight = ReadUInt24(payload[9..]) + 1;
            int flags = payload[15];
            if ((long)left + frameWidth > canvasWidth || (long)top + frameHeight > canvasHeight)
            {
                throw new InvalidDataException(string.Create(
                    CultureInfo.InvariantCulture,
                    $"Frame {frames} ({frameWidth} x {frameHeight} at {left}, {top}) leaves the {canvasWidth} x {canvasHeight} canvas (RFC 9649 §2.7.2)."));
            }

            ReadOnlySpan<byte> data = payload[16..];
            ReadOnlySpan<byte> alpha = default;
            ReadOnlySpan<byte> bitstream = default;
            ReadOnlySpan<byte> kind = default;
            for (int sub = 0; Next(data, ref sub, out ReadOnlySpan<byte> subType, out ReadOnlySpan<byte> subPayload);)
            {
                if (subType.SequenceEqual("ALPH"u8))
                {
                    alpha = subPayload;
                }
                else if (subType.SequenceEqual("VP8 "u8) || subType.SequenceEqual("VP8L"u8))
                {
                    kind = subType;
                    bitstream = subPayload;
                    break;
                }
            }

            if (kind.IsEmpty)
            {
                throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"Frame {frames} has no 'VP8 ' or 'VP8L' bitstream (RFC 9649 §2.7.1.1)."));
            }

            (int width, int height) = BitstreamSize(kind, bitstream);
            if (width != frameWidth || height != frameHeight)
            {
                throw new InvalidDataException(string.Create(
                    CultureInfo.InvariantCulture,
                    $"Frame {frames}'s bitstream is {width} x {height} pixels, not the {frameWidth} x {frameHeight} of its ANMF chunk (RFC 9649 §2.7.1.1)."));
            }

            if (clearPrevious)
            {
                canvas.Clear(previous.Left, previous.Top, previous.Width, previous.Height);
            }

            byte[] rgba = DecodeFrame(alpha, kind, bitstream, width, height, out string? repair);
            try
            {
                canvas.Draw(rgba, width, height, left, top, blend: (flags & 0x02) == 0);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rgba);
            }

#pragma warning disable CA2000 // The callback takes the image and disposes it.
            ImportedImage image = canvas.ToImage();
#pragma warning restore CA2000
            image.IccProfile = profile;
            Report(image, repair);
            frame(image);
            frames++;
            clearPrevious = (flags & 0x01) != 0;
            previous = (left, top, frameWidth, frameHeight);
        }

        if (frames == 0)
        {
            throw new InvalidDataException("The animated WebP file has no ANMF frame (RFC 9649 §2.7.1.1).");
        }
    }

    private static void Report(ImportedImage image, string? repair)
    {
        if (repair is not null)
        {
            image.Repairs.Add(repair);
        }
    }

    private static void CheckSize(int width, int height, long maxPixels)
    {
        if ((long)width * height > Math.Min(maxPixels, Array.MaxLength / 4))
        {
            throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"The {width} x {height} image has more pixels than the {maxPixels} allowed (PdfOptions.MaxImagePixels)."));
        }
    }

    private static int ReadUInt24(ReadOnlySpan<byte> data) => data[0] | (data[1] << 8) | (data[2] << 16);

    private static bool IsAnimated(ReadOnlySpan<byte> chunks)
    {
        int at = 0;
        return Next(chunks, ref at, out ReadOnlySpan<byte> type, out ReadOnlySpan<byte> payload)
            && type.SequenceEqual("VP8X"u8) && payload.Length >= 10 && (payload[0] & 0x02) != 0;
    }

    /// <summary>The chunks after the RIFF header, up to the end the header gives (or of the data, if that is sooner).</summary>
    private static ReadOnlySpan<byte> Chunks(ReadOnlySpan<byte> webp)
    {
        if (!IsWebP(webp))
        {
            throw new InvalidDataException("The data does not start with a RIFF header of form type 'WEBP' (RFC 9649 §2.4).");
        }

        long end = Math.Min(webp.Length, 8L + BinaryPrimitives.ReadUInt32LittleEndian(webp[4..]));
        return webp[12..(int)Math.Max(end, 12)];
    }

    /// <summary>Reads the chunk at <paramref name="at"/> (RFC 9649 §2.3) and moves past it and its padding; false at the end.</summary>
    private static bool Next(ReadOnlySpan<byte> chunks, scoped ref int at, out ReadOnlySpan<byte> type, out ReadOnlySpan<byte> payload)
    {
        if (at + 8 > chunks.Length)
        {
            type = payload = [];
            return false;
        }

        type = chunks.Slice(at, 4);
        long size = BinaryPrimitives.ReadUInt32LittleEndian(chunks[(at + 4)..]);
        if (at + 8 + size > chunks.Length)
        {
            throw new InvalidDataException(string.Create(
                CultureInfo.InvariantCulture,
                $"The '{System.Text.Encoding.ASCII.GetString(type)}' chunk of {size} bytes runs past the end of the file (RFC 9649 §2.3)."));
        }

        payload = chunks.Slice(at + 8, (int)size);
        at += 8 + (int)size + (int)(size & 1);
        return true;
    }

    private static (int Width, int Height) BitstreamSize(ReadOnlySpan<byte> type, ReadOnlySpan<byte> payload) =>
        type.SequenceEqual("VP8L"u8) ? Vp8LDecoder.ReadSize(payload) : Vp8Decoder.ReadSize(payload);

    /// <summary>Decodes one frame's bitstream, and its alpha for a lossy one, into a pooled RGBA buffer.</summary>
    private static byte[] DecodeFrame(ReadOnlySpan<byte> alpha, ReadOnlySpan<byte> type, ReadOnlySpan<byte> payload, int width, int height, out string? repair)
    {
        int count = width * height;
        byte[] rgba = ArrayPool<byte>.Shared.Rent(count * 4);
        try
        {
            repair = null;
            if (type.SequenceEqual("VP8L"u8))
            {
                uint[] argb = ArrayPool<uint>.Shared.Rent(count);
                try
                {
                    Vp8LDecoder.Decode(payload, argb.AsSpan(0, count));
                    for (int i = 0; i < count; i++)
                    {
                        uint pixel = argb[i];
                        rgba[4 * i] = (byte)(pixel >> 16);
                        rgba[(4 * i) + 1] = (byte)(pixel >> 8);
                        rgba[(4 * i) + 2] = (byte)pixel;
                        rgba[(4 * i) + 3] = (byte)(pixel >> 24);
                    }
                }
                finally
                {
                    ArrayPool<uint>.Shared.Return(argb);
                }

                return rgba;
            }

            repair = Vp8Decoder.Decode(payload, rgba.AsSpan(0, count * 4));
            if (!alpha.IsEmpty)
            {
                DecodeAlpha(alpha, width, height, rgba);
            }

            return rgba;
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(rgba);
            throw;
        }
    }

    /// <summary>Decodes an <c>ALPH</c> chunk (RFC 9649 §2.7.1.2) into the alpha bytes of <paramref name="rgba"/>.</summary>
    private static void DecodeAlpha(ReadOnlySpan<byte> alph, int width, int height, byte[] rgba)
    {
        int count = width * height;
        int compression = alph[0] & 3;
        int filter = (alph[0] >> 2) & 3;
        byte[] plane = ArrayPool<byte>.Shared.Rent(count);
        try
        {
            Span<byte> values = plane.AsSpan(0, count);
            if (compression == 0)
            {
                if (alph.Length - 1 < count)
                {
                    throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"The raw alpha holds {alph.Length - 1} of the {count} values (RFC 9649 §2.7.1.2)."));
                }

                alph.Slice(1, count).CopyTo(values);
            }
            else if (compression == 1)
            {
                Vp8LDecoder.DecodeGreen(alph[1..], width, height, values);
            }
            else
            {
                throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"The alpha compression method is {compression}; it shall be 0 or 1 (RFC 9649 §2.7.1.2)."));
            }

            Unfilter(values, width, height, filter);
            for (int i = 0; i < count; i++)
            {
                rgba[(4 * i) + 3] = values[i];
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(plane);
        }
    }

    /// <summary>Undoes the alpha filtering (RFC 9649 §2.7.1.2), in place: horizontal, vertical or gradient prediction.</summary>
    internal static void Unfilter(Span<byte> values, int width, int height, int filter)
    {
        if (filter == 0)
        {
            return;
        }

        for (int x = 1; x < width; x++)
        {
            values[x] += values[x - 1];
        }

        for (int y = 1; y < height; y++)
        {
            Span<byte> row = values.Slice(y * width, width);
            ReadOnlySpan<byte> above = values.Slice((y - 1) * width, width);
            row[0] += above[0];
            for (int x = 1; x < width; x++)
            {
                int predictor = filter switch
                {
                    1 => row[x - 1],
                    2 => above[x],
                    _ => Math.Clamp(row[x - 1] + above[x] - above[x - 1], 0, 255),
                };
                row[x] += (byte)predictor;
            }
        }
    }
}
