using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;

namespace XRay.Pdf.Images.Import;

/// <summary>
/// Reads a GIF file (GIF87a and GIF89a, CompuServe 1990): the first image into an <see cref="ImportedImage"/> of palette indices, or
/// every frame of an animation composited on the logical screen. Both use the global or local color table, the Graphic Control
/// Extension's transparent index, LZW decoding (Appendix F) and interlaced rows put back in order (Appendix E).
/// </summary>
/// <remarks>
/// <see cref="Read"/> returns the first image descriptor's rectangle, at its own size. <see cref="ReadFrames"/> draws each image on
/// a canvas of the logical screen's size, transparent at the start, and applies each frame's disposal method (§23) before the next:
/// 0 and 1 leave the frame, 2 restores its rectangle to the background (transparent, as browsers show it), 3 restores what was
/// there before. Malformed data throws <see cref="InvalidDataException"/>. Image data that ends early, the usual damage in GIF
/// files, keeps the rows decoded and is listed in <see cref="ImportedImage.Repairs"/>; so is an index past the end of the color
/// table, which reads as black, and a damaged frame after the first, which ends the animation. Indices are written at the fewest
/// bits the color table needs (1, 2, 4 or 8), and decoding allocates nothing per row.
/// <para>ISO 32000-2 §8.9.5 (the image XObject it becomes), §8.6.6.3 (Indexed) and §8.9.6.4 (the color key mask).</para>
/// </remarks>
internal static class GifReader
{
    /// <summary>Returns whether <paramref name="data"/> starts with a GIF signature and version.</summary>
    public static bool IsGif(ReadOnlySpan<byte> data) => data.StartsWith("GIF87a"u8) || data.StartsWith("GIF89a"u8);

    /// <summary>Reads the first image.</summary>
    /// <exception cref="InvalidDataException">The file is malformed, has no image, or is larger than <paramref name="maxPixels"/>.</exception>
    public static ImportedImage Read(ReadOnlySpan<byte> gif, long maxPixels)
    {
        int position = ReadHeader(gif, out ReadOnlySpan<byte> global, out _, out _);
        Control control = Control.None;
        if (!NextImage(gif, ref position, ref control))
        {
            throw new InvalidDataException("The GIF file has no image (GIF89a §20).");
        }

        return ReadImage(gif, position, global, control.Transparent, maxPixels);
    }

    /// <summary>
    /// Counts the images without decoding them, and says whether the first covers the logical screen from its top-left corner
    /// (so that it is its own composited frame).
    /// </summary>
    /// <exception cref="InvalidDataException">The header is malformed or the file has no image.</exception>
    public static (int Frames, bool FirstCoversScreen) Scan(ReadOnlySpan<byte> gif)
    {
        int position = ReadHeader(gif, out _, out int screenWidth, out int screenHeight);
        Control control = Control.None;
        int frames = 0;
        bool covers = false;
        while (NextImage(gif, ref position, ref control, lenient: frames > 0))
        {
            if (position + 9 > gif.Length)
            {
                break;
            }

            if (frames++ == 0)
            {
                int left = BinaryPrimitives.ReadUInt16LittleEndian(gif[position..]);
                int top = BinaryPrimitives.ReadUInt16LittleEndian(gif[(position + 2)..]);
                int width = BinaryPrimitives.ReadUInt16LittleEndian(gif[(position + 4)..]);
                int height = BinaryPrimitives.ReadUInt16LittleEndian(gif[(position + 6)..]);
                covers = left == 0 && top == 0 && width >= screenWidth && height >= screenHeight;
            }

            position = SkipImage(gif, position);
            control = Control.None;
        }

        if (frames == 0)
        {
            throw new InvalidDataException("The GIF file has no image (GIF89a §20).");
        }

        return (frames, covers);
    }

    /// <summary>
    /// Composites every image on the logical screen and passes each composited frame, an 8-bit RGB image with its alpha, to
    /// <paramref name="frame"/> (which disposes it); repairs that end the animation early go to <paramref name="repairs"/>. The
    /// frames decode to four bytes a pixel together; the animation ends before a frame after the first that would take them past
    /// <paramref name="maxBytes"/> (a few bytes per frame can otherwise ask for a whole screen each).
    /// </summary>
    /// <exception cref="InvalidDataException">The header or the first image is malformed, or the screen is larger than <paramref name="maxPixels"/>.</exception>
    public static void ReadFrames(ReadOnlySpan<byte> gif, long maxPixels, long maxBytes, List<string> repairs, Action<ImportedImage> frame)
    {
        int position = ReadHeader(gif, out ReadOnlySpan<byte> global, out int screenWidth, out int screenHeight);
        int start = position;
        if (screenWidth < 1 || screenHeight < 1)
        {
            // A zero-sized logical screen: take the first image's extent.
            Control first = Control.None;
            if (NextImage(gif, ref start, ref first) && start + 9 <= gif.Length)
            {
                screenWidth = BinaryPrimitives.ReadUInt16LittleEndian(gif[start..]) + BinaryPrimitives.ReadUInt16LittleEndian(gif[(start + 4)..]);
                screenHeight = BinaryPrimitives.ReadUInt16LittleEndian(gif[(start + 2)..]) + BinaryPrimitives.ReadUInt16LittleEndian(gif[(start + 6)..]);
            }
        }

        CheckSize(screenWidth, screenHeight, maxPixels, "logical screen");
        using var canvas = new ImportCanvas(screenWidth, screenHeight);
        ImportCanvas? saved = null;
        try
        {
            Control control = Control.None;
            int frames = 0;
            while (true)
            {
                bool found;
                try
                {
                    found = NextImage(gif, ref position, ref control, lenient: frames > 0);
                }
                catch (InvalidDataException e) when (frames > 0)
                {
                    repairs.Add(string.Create(CultureInfo.InvariantCulture, $"The animation stops after frame {frames}: {e.Message}"));
                    break;
                }

                if (!found)
                {
                    break;
                }

                if (ImportCanvas.ExceedsBudget(frames, screenWidth, screenHeight, maxBytes, out string? stop))
                {
                    repairs.Add(stop);
                    break;
                }

                Indices indices;
                try
                {
                    indices = DecodeIndices(gif, ref position, global, maxPixels);
                }
                catch (InvalidDataException e) when (frames > 0)
                {
                    repairs.Add(string.Create(CultureInfo.InvariantCulture, $"The animation stops after frame {frames}: {e.Message}"));
                    break;
                }

                try
                {
                    if (control.Disposal == 3)
                    {
                        saved ??= new ImportCanvas(screenWidth, screenHeight);
                        canvas.CopyTo(saved);
                    }

                    ReadOnlySpan<byte> table = indices.TableStart >= 0 ? gif.Slice(indices.TableStart, indices.TableLength) : global;
                    int past = Draw(canvas, table, indices, control.Transparent);
#pragma warning disable CA2000 // The callback takes the image and disposes it.
                    ImportedImage image = canvas.ToImage();
#pragma warning restore CA2000
                    AddRepairs(image, indices);
                    if (past >= 0)
                    {
                        image.Repairs.Add(string.Create(CultureInfo.InvariantCulture, $"Index {past} is past the {table.Length / 3}-entry color table; such indices read as black."));
                    }

                    frame(image);
                    frames++;
                    switch (control.Disposal)
                    {
                        case 2:
                            canvas.Clear(indices.Left, indices.Top, indices.Width, indices.Height);
                            break;
                        case 3:
                            saved!.CopyTo(canvas);
                            break;
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(indices.Buffer);
                }

                control = Control.None;
            }
        }
        finally
        {
            saved?.Dispose();
        }
    }

    /// <summary>Checks the signature and reads the logical screen descriptor and global color table (§17 to §19); returns the position after them.</summary>
    private static int ReadHeader(ReadOnlySpan<byte> gif, out ReadOnlySpan<byte> global, out int screenWidth, out int screenHeight)
    {
        if (gif.Length < 13 || !IsGif(gif))
        {
            throw new InvalidDataException("The data does not start with a GIF87a or GIF89a header (GIF89a §17).");
        }

        screenWidth = BinaryPrimitives.ReadUInt16LittleEndian(gif[6..]);
        screenHeight = BinaryPrimitives.ReadUInt16LittleEndian(gif[8..]);
        int packed = gif[10];
        int position = 13;
        global = [];
        if ((packed & 0x80) != 0)
        {
            int length = 3 << ((packed & 7) + 1);
            if (position + length > gif.Length)
            {
                throw new InvalidDataException("The global color table runs past the end of the file (GIF89a §19).");
            }

            global = gif.Slice(position, length);
            position += length;
        }

        return position;
    }

    /// <summary>
    /// Skips extensions up to the next image descriptor, reading its Graphic Control Extension (§23); leaves the position after the
    /// separator and returns true, or returns false at the trailer or the end of the data.
    /// </summary>
    private static bool NextImage(ReadOnlySpan<byte> gif, ref int position, ref Control control, bool lenient = false)
    {
        while (position < gif.Length)
        {
            byte block = gif[position++];
            if (block == 0x3B)
            {
                return false;
            }

            if (block == 0x21)
            {
                if (position >= gif.Length)
                {
                    return false;
                }

                byte label = gif[position++];
                if (label == 0xF9 && position + 5 < gif.Length && gif[position] >= 4)
                {
                    int flags = gif[position + 1];
                    control = new Control((flags >> 2) & 7, (flags & 1) != 0 ? gif[position + 4] : -1);
                }

                position = SkipSubBlocks(gif, position);
                continue;
            }

            if (block == 0x2C)
            {
                return true;
            }

            if (lenient && block == 0)
            {
                continue;
            }

            throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"An unknown block 0x{block:X2} at offset {position - 1} (GIF89a §15)."));
        }

        return false;
    }

    private static int SkipSubBlocks(ReadOnlySpan<byte> gif, int position)
    {
        while (position < gif.Length)
        {
            int size = gif[position++];
            if (size == 0)
            {
                break;
            }

            position += size;
        }

        return Math.Min(position, gif.Length);
    }

    /// <summary>Skips an image descriptor, its local color table and its data; returns the position after them.</summary>
    private static int SkipImage(ReadOnlySpan<byte> gif, int position)
    {
        int packed = gif[position + 8];
        position += 9;
        if ((packed & 0x80) != 0)
        {
            position += 3 << ((packed & 7) + 1);
        }

        return position + 1 >= gif.Length ? gif.Length : SkipSubBlocks(gif, position + 1);
    }

    private static void CheckSize(int width, int height, long maxPixels, string what)
    {
        if (width < 1 || height < 1)
        {
            throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"The {what} is {width} x {height} pixels; both shall be at least 1."));
        }

        if ((long)width * height > Math.Min(maxPixels, Array.MaxLength))
        {
            throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"The {width} x {height} {what} has more pixels than the {maxPixels} allowed (PdfOptions.MaxImagePixels)."));
        }
    }

    /// <summary>Decodes an image's indices (§20 to §22): the descriptor, its color table, and the LZW data, in stored row order.</summary>
    private static Indices DecodeIndices(ReadOnlySpan<byte> gif, ref int position, ReadOnlySpan<byte> global, long maxPixels)
    {
        if (position + 9 > gif.Length)
        {
            throw new InvalidDataException("The image descriptor runs past the end of the file (GIF89a §20).");
        }

        int left = BinaryPrimitives.ReadUInt16LittleEndian(gif[position..]);
        int top = BinaryPrimitives.ReadUInt16LittleEndian(gif[(position + 2)..]);
        int width = BinaryPrimitives.ReadUInt16LittleEndian(gif[(position + 4)..]);
        int height = BinaryPrimitives.ReadUInt16LittleEndian(gif[(position + 6)..]);
        int packed = gif[position + 8];
        position += 9;
        CheckSize(width, height, maxPixels, "image");
        ReadOnlySpan<byte> table = global;
        int tableStart = -1;
        int tableLength = global.Length;
        if ((packed & 0x80) != 0)
        {
            int length = 3 << ((packed & 7) + 1);
            if (position + length > gif.Length)
            {
                throw new InvalidDataException("The local color table runs past the end of the file (GIF89a §21).");
            }

            tableStart = position;
            tableLength = length;
            table = gif.Slice(position, length);
            position += length;
        }

        if (table.IsEmpty)
        {
            throw new InvalidDataException("The image has neither a local nor a global color table (GIF89a §19, §21).");
        }

        if (position >= gif.Length)
        {
            throw new InvalidDataException("The image data is missing (GIF89a §22).");
        }

        int codeSize = gif[position++];
        if (codeSize is < 2 or > 8)
        {
            if (codeSize != 1)
            {
                throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"The LZW minimum code size is {codeSize}; it shall be 2 to 8 (GIF89a §22, Appendix F)."));
            }

            codeSize = 2;
        }

        int dataLength = 0;
        for (int at = position; at < gif.Length;)
        {
            int size = gif[at++];
            if (size == 0)
            {
                break;
            }

            size = Math.Min(size, gif.Length - at);
            dataLength += size;
            at += size;
        }

        byte[] data = ArrayPool<byte>.Shared.Rent(Math.Max(dataLength, 1));
        byte[] indices = ArrayPool<byte>.Shared.Rent(width * height);
        try
        {
            int written = 0;
            while (position < gif.Length)
            {
                int size = gif[position++];
                if (size == 0)
                {
                    break;
                }

                size = Math.Min(size, gif.Length - position);
                gif.Slice(position, size).CopyTo(data.AsSpan(written));
                written += size;
                position += size;
            }

            Span<byte> pixels = indices.AsSpan(0, width * height);
            pixels.Clear();
            using var lzw = new ImportLzwDecoder();
            int decoded = lzw.Decode(data.AsSpan(0, dataLength), pixels, codeSize, msbFirst: false, earlyChange: false, out bool invalid);
            return new Indices(indices, left, top, width, height, (packed & 0x40) != 0, tableStart, tableLength, decoded, invalid);
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(indices);
            throw;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(data);
        }
    }

    private static void AddRepairs(ImportedImage image, in Indices indices)
    {
        int count = indices.Width * indices.Height;
        if (indices.Decoded < count)
        {
            image.Repairs.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"The image data {(indices.Invalid ? "has an invalid LZW code" : "ends")} after {indices.Decoded} of {count} pixels; the rest are index 0."));
        }
    }

    /// <summary>
    /// Draws an image's opaque pixels (all but the transparent index) on the canvas, rows put back in order and clipped to it; returns
    /// the largest index past the color table, which reads as black, or -1.
    /// </summary>
    private static int Draw(ImportCanvas canvas, ReadOnlySpan<byte> table, in Indices indices, int transparent)
    {
        int entries = table.Length / 3;
        int past = -1;
        Span<byte> pixels = canvas.Pixels;
        for (int y = 0; y < indices.Height; y++)
        {
            int row = indices.Top + (indices.Interlaced ? InterlacedRow(y, indices.Height) : y);
            if (row >= canvas.Height)
            {
                continue;
            }

            ReadOnlySpan<byte> source = indices.Buffer.AsSpan(y * indices.Width, indices.Width);
            int columns = Math.Min(indices.Width, canvas.Width - indices.Left);
            for (int x = 0; x < columns; x++)
            {
                int index = source[x];
                if (index == transparent)
                {
                    continue;
                }

                Span<byte> pixel = pixels.Slice(((row * canvas.Width) + indices.Left + x) * 4, 4);
                if (index < entries)
                {
                    table.Slice(index * 3, 3).CopyTo(pixel);
                }
                else
                {
                    pixel[..3].Clear();
                    past = Math.Max(past, index);
                }

                pixel[3] = 255;
            }
        }

        return past;
    }

    private static ImportedImage ReadImage(ReadOnlySpan<byte> gif, int position, ReadOnlySpan<byte> global, int transparent, long maxPixels)
    {
        Indices frame = DecodeIndices(gif, ref position, global, maxPixels);
        ReadOnlySpan<byte> table = frame.TableStart >= 0 ? gif.Slice(frame.TableStart, frame.TableLength) : global;
        int width = frame.Width;
        int height = frame.Height;
        int entries = table.Length / 3;
        int bits = entries <= 2 ? 1 : entries <= 4 ? 2 : entries <= 16 ? 4 : 8;
        ImportedImage? image = null;
        try
        {
            ReadOnlySpan<byte> pixels = frame.Buffer.AsSpan(0, width * height);
            image = new ImportedImage(width, height, bits, ImportedColor.Palette);
            AddRepairs(image, frame);
            int maxIndex = 0;
            foreach (byte index in pixels)
            {
                maxIndex = Math.Max(maxIndex, index);
            }

            byte[] palette = table.ToArray();
            if (maxIndex >= entries)
            {
                List<string> repairs = [.. image.Repairs];
                repairs.Add(string.Create(CultureInfo.InvariantCulture, $"Index {maxIndex} is past the {entries}-entry color table; such indices read as black."));
                Array.Resize(ref palette, 3 * (maxIndex + 1));
                bits = 8;
                image.Dispose();
                image = new ImportedImage(width, height, 8, ImportedColor.Palette);
                image.Repairs.AddRange(repairs);
            }

            image.Palette = palette;
            image.TransparentIndex = transparent >= 0 && transparent < palette.Length / 3 ? transparent : -1;
            Span<byte> plane = image.RentColor();
            int stride = image.ColorStride;
            for (int y = 0; y < height; y++)
            {
                int row = frame.Interlaced ? InterlacedRow(y, height) : y;
                Pack(pixels.Slice(y * width, width), plane.Slice(row * stride, stride), bits);
            }

            ImportedImage result = image;
            image = null;
            return result;
        }
        finally
        {
            image?.Dispose();
            ArrayPool<byte>.Shared.Return(frame.Buffer);
        }
    }

    /// <summary>A Graphic Control Extension's disposal method and transparent index (-1 for none).</summary>
    private readonly record struct Control(int Disposal, int Transparent)
    {
        /// <summary>No Graphic Control Extension: no disposal, no transparency.</summary>
        public static Control None => new(0, -1);
    }

    /// <summary>An image's decoded indices (a pooled buffer, in stored row order) with its rectangle and color table.</summary>
    private readonly record struct Indices(byte[] Buffer, int Left, int Top, int Width, int Height, bool Interlaced, int TableStart, int TableLength, int Decoded, bool Invalid);

    /// <summary>Returns the image row that the <paramref name="index"/>-th stored row of an interlaced image is (GIF89a Appendix E).</summary>
    internal static int InterlacedRow(int index, int height)
    {
        int pass1 = (height + 7) / 8;
        if (index < pass1)
        {
            return index * 8;
        }

        index -= pass1;
        int pass2 = (height + 3) / 8;
        if (index < pass2)
        {
            return 4 + (index * 8);
        }

        index -= pass2;
        int pass3 = (height + 1) / 4;
        if (index < pass3)
        {
            return 2 + (index * 4);
        }

        index -= pass3;
        return 1 + (index * 2);
    }

    /// <summary>Packs 8-bit indices into a row of <paramref name="bits"/>-bit samples, MSB first.</summary>
    internal static void Pack(ReadOnlySpan<byte> indices, Span<byte> row, int bits)
    {
        if (bits == 8)
        {
            indices.CopyTo(row);
            return;
        }

        row.Clear();
        int perByte = 8 / bits;
        for (int x = 0; x < indices.Length; x++)
        {
            int shift = 8 - bits - ((x % perByte) * bits);
            row[x / perByte] |= (byte)(indices[x] << shift);
        }
    }
}
