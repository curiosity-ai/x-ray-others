using C = XRay.Cgm.Internal.ElementCode;

namespace XRay.Cgm.Internal;

internal sealed partial class Interpreter
{
    private TileArray? _tiles;

    /// <summary>BEGIN TILE ARRAY. Cell (0, 0) of the image is the first informative one: Offset says where it lies in the first tile.</summary>
    private sealed record TileArray(Pt Position, Pt U, Pt V, int TilesU, int TilesV, int CellsU, int CellsV, int OffsetU, int OffsetV, int ImageU, int ImageV)
    {
        public int Next { get; set; }
    }

    private void BeginTileArray(ParameterReader p)
    {
        _tiles = null;
        var position = p.Point();
        var path = p.Enum(EnumWords.CellDirection) & 3;
        var line = p.Enum(EnumWords.LineDirection);
        var (tilesU, tilesV, cellsU, cellsV) = (p.Integer(), p.Integer(), p.Integer(), p.Integer());
        var (perUnitU, perUnitV) = (p.Real(), p.Real());
        var (offsetU, offsetV, imageU, imageV) = (p.Integer(), p.Integer(), p.Integer(), p.Integer());
        if (tilesU <= 0 || tilesV <= 0 || cellsU <= 0 || cellsV <= 0 || !(perUnitU > 0) || !(perUnitV > 0) || offsetU < 0 || offsetV < 0 || imageU <= 0 || imageV <= 0)
        {
            throw new ParameterException("A tile array has sizes that are not positive.");
        }

        var u = path switch { 1 => new Pt(0, 1), 2 => new Pt(-1, 0), 3 => new Pt(0, -1), _ => new Pt(1, 0) };
        var v = line == 0 ? new Pt(-u.Y, u.X) : new Pt(u.Y, -u.X);

        // "Cell size" is a density: the number of cells in one VDC unit.
        _tiles = new TileArray(position, u * (1 / perUnitU), v * (1 / perUnitV), tilesU, tilesV, cellsU, cellsV, offsetU, offsetV, imageU, imageV);
    }

    private void Tile(int code, ParameterReader p)
    {
        if (_tiles is not { } tiles)
        {
            throw new ParameterException("It is outside a tile array.");
        }

        var index = tiles.Next++;
        if (index >= (long)tiles.TilesU * tiles.TilesV)
        {
            throw new ParameterException("A tile array has more tiles than it declares.");
        }

        var compression = p.Index();
        var padding = p.Integer();
        Rgba background = default;
        Rgba foreground = default;
        var bitonal = code == C.BitonalTile;
        var precision = 1;
        if (bitonal)
        {
            (background, foreground) = (CellColour(p.Colour(_format)), CellColour(p.Colour(_format)));
        }
        else
        {
            precision = p.LocalColourPrecision();
        }

        var record = p.Record();
        var data = p.HasMore ? p.Bitstream() : [];

        // Tiles of one row follow each other with an int each, and an array can declare more than that holds.
        var fromU = Math.Max(0L, tiles.OffsetU - ((long)(index % tiles.TilesU) * tiles.CellsU));
        var fromV = Math.Max(0L, tiles.OffsetV - ((long)(index / tiles.TilesU) * tiles.CellsV));
        var atU = ((long)(index % tiles.TilesU) * tiles.CellsU) + fromU - tiles.OffsetU;
        var atV = ((long)(index / tiles.TilesU) * tiles.CellsV) + fromV - tiles.OffsetV;
        var width = Math.Min(tiles.CellsU - fromU, tiles.ImageU - atU);
        var height = Math.Min(tiles.CellsV - fromV, tiles.ImageV - atV);
        if (width <= 0 || height <= 0)
        {
            return; // nothing but border
        }

        var item = new ImageItem
        {
            Origin = tiles.Position + (tiles.U * atU) + (tiles.V * atV),
            U = tiles.U * width,
            V = tiles.V * height,
            Data = [],
            MediaType = Png.MediaType,
            IsCells = true,
            Clip = Clip,
            Opacity = _state.Opacity,
        };

        // Registered types 7 and 9 are JPEG and PNG, which already are what an SVG embeds.
        // The header chunk of a PNG is in the data record, and the signature nowhere.
        if (compression == 9)
        {
            data = Png.Assemble(record.SelectMany(m => m.Strings).FirstOrDefault() ?? [], data);
        }
        if (Png.IsPng(data) || data.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]))
        {
            Emit(new ImageItem
            {
                Origin = tiles.Position + (tiles.U * (atU - fromU)) + (tiles.V * (atV - fromV)),
                U = tiles.U * tiles.CellsU,
                V = tiles.V * tiles.CellsV,
                Data = data,
                MediaType = Png.IsPng(data) ? Png.MediaType : "image/jpeg",
                Clip = Clip,
                Opacity = _state.Opacity,
            });
            return;
        }

        if (compression is < 0 or > 6)
        {
            throw new ParameterException($"Compression type {compression} is not supported.");
        }

        var padded = padding > 1 ? (((long)tiles.CellsU + padding - 1) / padding) * padding : tiles.CellsU;
        var runBits = (int)(record.SelectMany(m => m.Numbers).FirstOrDefault(n => n is >= 1 and <= 32));
        if (bitonal || (precision == 1 && !_format.DirectColour))
        {
            if (!bitonal)
            {
                (background, foreground) = (CellColour(ColourSpec.FromIndex(0)), CellColour(ColourSpec.FromIndex(1)));
            }

            if (padded * tiles.CellsV > _options.MaxCells)
            {
                throw new ParameterException("A tile has more cells than CgmLoadOptions.MaxCells allows.");
            }

            Spend(padded * tiles.CellsV / 8);
            var rows = Bits(compression, data, (int)padded, tiles.CellsV, runBits);
            Emit(item.With(Png.Bitonal(Crop(rows, (int)padded, (int)fromU, (int)fromV, (int)width, (int)height), (int)width, (int)height, background, foreground, _token)));
            return;
        }

        CheckCells((int)Math.Min(padded, int.MaxValue), tiles.CellsV, bytesPerCell: 4);
        Spend(width * height * 4);
        var image = new CellImage((int)width, (int)height);
        Colours(image, compression, data, (int)padded, (int)fromU, (int)fromV, precision, runBits);
        Emit(item.With(Png.Rgba(image, _token)));
    }

    /// <summary>The cells of a tile with one bit a cell, as packed rows.</summary>
    private byte[] Bits(int compression, byte[] data, int width, int height, int runBits)
    {
        var stride = (width + 7) / 8;
        switch (compression)
        {
            case 2 or 3 or 4:
                return FaxDecoder.Decode(data, width, height, compression, _token);
            case 0 or 1:
                var plain = new byte[stride * height];
                if (compression == 1)
                {
                    plain.AsSpan().Fill(0xFF);
                }

                return plain;
        }

        var rows = new byte[stride * height];
        var reader = new BitCursor(data);
        var run = 0L;
        var value = 0u;
        for (var y = 0; y < height && !reader.AtEnd; y++)
        {
            if ((y & 0xFF) == 0)
            {
                _token.ThrowIfCancellationRequested();
            }

            for (var x = 0; x < width; x++)
            {
                if (compression == 5)
                {
                    value = reader.Read(1);
                }
                else if (run-- == 0)
                {
                    run = Math.Max(1, reader.Read(runBits == 0 ? 8 : runBits)) - 1;
                    value = reader.Read(1);
                }

                if (value != 0)
                {
                    rows[(y * stride) + (x >> 3)] |= (byte)(0x80 >> (x & 7));
                }
            }
        }

        return rows;
    }

    private static byte[] Crop(byte[] rows, int width, int fromX, int fromY, int cropWidth, int cropHeight)
    {
        var stride = (width + 7) / 8;
        var target = (cropWidth + 7) / 8;
        if (fromX == 0 && fromY == 0 && stride == target)
        {
            return rows;
        }

        var cropped = new byte[target * cropHeight];
        for (var y = 0; y < cropHeight; y++)
        {
            var source = rows.AsSpan((fromY + y) * stride, stride);
            var row = cropped.AsSpan(y * target, target);
            if ((fromX & 7) == 0)
            {
                source.Slice(fromX >> 3, target).CopyTo(row);
                continue;
            }

            for (var x = 0; x < cropWidth; x++)
            {
                if ((source[(fromX + x) >> 3] & (0x80 >> ((fromX + x) & 7))) != 0)
                {
                    row[x >> 3] |= (byte)(0x80 >> (x & 7));
                }
            }
        }

        return cropped;
    }

    private void Colours(CellImage image, int compression, byte[] data, int width, int fromX, int fromY, int precision, int runBits)
    {
        if (compression is 2 or 3 or 4)
        {
            throw new ParameterException("Fax compression needs cells of one bit.");
        }

        var direct = _format.DirectColour;
        var components = direct ? _format.ColourComponents : 1;
        var bits = precision > 0 ? precision : direct ? _format.ColourBits : _format.ColourIndexBits;
        if (bits > 32)
        {
            throw new ParameterException($"Unsupported cell colour precision {bits}.");
        }

        var reader = new BitCursor(data);
        var run = 0L;
        var colour = CellColour(direct ? new ColourSpec(false, 0, uint.MaxValue, uint.MaxValue, uint.MaxValue, 0) : ColourSpec.FromIndex(compression));
        for (var y = 0; y < fromY + image.Height; y++)
        {
            if ((y & 0xFF) == 0)
            {
                _token.ThrowIfCancellationRequested();
            }

            for (var x = 0; x < width; x++)
            {
                if (compression >= 5 && run-- == 0)
                {
                    run = compression == 5 ? 0 : Math.Max(1, reader.Read(runBits == 0 ? 8 : runBits)) - 1;
                    colour = CellColour(direct
                        ? new ColourSpec(false, 0, reader.Read(bits), reader.Read(bits), reader.Read(bits), components == 4 ? reader.Read(bits) : 0)
                        : ColourSpec.FromIndex((int)Math.Min(int.MaxValue, reader.Read(bits))));
                }

                if (x >= fromX && x < fromX + image.Width && y >= fromY)
                {
                    image.Set(((y - fromY) * image.Width) + x - fromX, colour);
                }
            }
        }
    }
}
