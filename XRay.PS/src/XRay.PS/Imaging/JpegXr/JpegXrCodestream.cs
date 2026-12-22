// The order of a JPEG XR codestream: tiles, and the macroblocks and bands in them (ITU-T T.832, 8.6).
// Ported from jxrlib 1.2, image/decode/strdec.c, whose licence is next to this file.

using XRay.PS.Internal;

namespace XRay.PS.Imaging.JpegXr;

internal static class JpegXrCodestream
{
    /// <summary>Decodes a codestream and hands over its lines from top to bottom. The data has the spare
    /// bytes at its end that <see cref="JpegXrBitReader"/> wants.</summary>
    public static void Decode(byte[] padded, JpegXrHeader header, JpegXrLine line)
    {
        int columns = header.MacroblockColumns, rows = header.MacroblockRows;
        int tileColumns = header.TileColumns.Length - 1;
        Guard.Charge(JpegXrPlane.RowBytes(header.Primary, columns), "JPEG XR rows");
        // The planes in the order their macroblocks come: the picture, then its alpha channel.
        JpegXrPlane[] planes = header.Alpha is null
            ? [new JpegXrPlane(header.Primary, columns, tileColumns)]
            : [new JpegXrPlane(header.Primary, columns, tileColumns), new JpegXrPlane(header.Alpha, columns, tileColumns)];
        if (header.Alpha is { } alpha && alpha.Bands != header.Primary.Bands)
            throw JpegXrBitReader.Damaged("the alpha plane has other bands than the picture");
        var transforms = planes.Select(plane => new JpegXrTransform(plane, header)).ToArray();
        var output = new JpegXrOutput(header, planes[0], planes.Length > 1 ? planes[1] : null);
        var streams = new JpegXrBitReader[tileColumns * header.StreamsPerTile];

        int tileRow = 0;
        int next = 0;
        for (int row = 0; row < rows; row++)
        {
            Guard.Check();
            bool top = row == header.TileRows[tileRow];
            if (top)
            {
                OpenTiles(padded, header, planes, streams, tileRow);
                tileRow++;
            }
            foreach (var plane in planes)
                plane.StartRow(row);
            for (int tile = 0; tile < tileColumns; tile++)
            {
                int first = header.TileColumns[tile], end = header.TileColumns[tile + 1];
                var bands = streams.AsSpan(tile * header.StreamsPerTile, header.StreamsPerTile);
                if (top)
                    ReadTileHeaders(header, planes, bands, tile);
                for (int column = first; column < end; column++)
                {
                    foreach (var plane in planes)
                        plane.DecodeMacroblock(row, column, plane.Context(tile), bands, column - first, column == first, top, column == end - 1);
                }
            }
            foreach (var transform in transforms)
                transform.Advance(row);

            // The filters are done with all but the last two lines of the row above, which are up to four of
            // the picture; the chroma lines in between take one more.
            int ready = row == rows - 1 ? header.Height : Math.Min(row * 16 - 8 - header.Top, header.Height);
            for (; next < ready; next++)
                line(next, output.Line(next));
        }
    }

    private static void OpenTiles(byte[] padded, JpegXrHeader header, JpegXrPlane[] planes, JpegXrBitReader[] streams, int tileRow)
    {
        for (int i = 0; i < streams.Length; i++)
        {
            var reader = streams[i] = new JpegXrBitReader(padded, header.Streams[tileRow * streams.Length + i]);
            int band = header.Frequency ? i % header.StreamsPerTile : 0;
            // The low bits are no reason to give up a picture.
            if ((reader.Read(24) != 1) && band < 3)
                throw JpegXrBitReader.Damaged("a tile does not start where the index says");
            reader.Skip(8);
            // jxrlib's decoder forgets about this in the alpha plane, but its encoder does not.
            int trim = header.TrimFlexbits && (!header.Frequency || band == 3) ? reader.Read(4) : 0;
            foreach (var plane in planes)
            {
                var context = plane.Context(i / header.StreamsPerTile);
                if (band == 0)
                    context.Reset();
                context.Trim = trim;
            }
        }
    }

    private static void ReadTileHeaders(JpegXrHeader header, JpegXrPlane[] planes, ReadOnlySpan<JpegXrBitReader> bands, int tile)
    {
        for (int band = 0; band < Math.Min(header.Primary.Bands + 1, 3); band++)
        {
            foreach (var plane in planes)
                plane.ReadTileQuantizers(plane.Context(tile), bands[header.Frequency ? band : 0], band);
        }
    }
}
