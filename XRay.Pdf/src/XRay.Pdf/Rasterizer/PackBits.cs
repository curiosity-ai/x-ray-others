namespace XRay.Pdf.Rendering;

/// <summary>Macintosh PackBits run-length coding, one row at a time (a run never crosses rows), as TIFF compression 32773 requires.</summary>
/// <remarks>
/// TIFF 6.0 §9 (PackBits compression): a header byte n of 0 to 127 copies the next n + 1 bytes literally; −1 to −127 repeats the next
/// byte 1 − n times; −128 is never written. Runs of three or more equal bytes are repeated, shorter ones join the literals.
/// </remarks>
internal static class PackBits
{
    /// <summary>Appends the PackBits code of <paramref name="row"/> to <paramref name="output"/>.</summary>
    public static void Encode(ReadOnlySpan<byte> row, RasterBuffer output)
    {
        int i = 0;
        while (i < row.Length)
        {
            int run = 1;
            while (i + run < row.Length && run < 128 && row[i + run] == row[i])
            {
                run++;
            }

            if (run >= 3)
            {
                output.WriteByte((byte)(sbyte)(1 - run));
                output.WriteByte(row[i]);
                i += run;
                continue;
            }

            int start = i;
            while (i < row.Length && i - start < 128)
            {
                if (i + 2 < row.Length && row[i] == row[i + 1] && row[i] == row[i + 2])
                {
                    break;
                }

                i++;
            }

            output.WriteByte((byte)(i - start - 1));
            output.Write(row[start..i]);
        }
    }
}
