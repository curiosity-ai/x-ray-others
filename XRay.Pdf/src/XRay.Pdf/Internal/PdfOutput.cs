// Derived from Fop.Render.Pdf.Native.PdfFile of the C# port of Apache FOP, licensed to the Apache Software
// Foundation under the Apache License, Version 2.0 (see NOTICE and LICENSE-Apache-2.0.txt).
// Changed: an object is written as soon as its body is known instead of being held until the end, the catalog
// may have any number, and strings are written as PDFDocEncoding or UTF-16.

using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace XRay.Pdf.Internal;

/// <summary>The physical structure of a PDF file: numbered objects, the cross-reference table and the trailer.</summary>
internal sealed class PdfOutput(Stream output)
{
    private readonly List<long> _offsets = [0];
    private long _position;

    // The marker is four bytes over 127, so that tools treat the file as binary.
    public void WriteHeader() => Emit(Encoding.Latin1.GetBytes("%PDF-1.7\n%\u00e2\u00e3\u00cf\u00d3\n"));

    public int Reserve()
    {
        _offsets.Add(0);
        return _offsets.Count - 1;
    }

    public void WriteObject(int number, string body)
    {
        Begin(number);
        Emit(Encoding.Latin1.GetBytes(body));
        Emit("\nendobj\n"u8);
    }

    public int WriteObject(string body)
    {
        int number = Reserve();
        WriteObject(number, body);
        return number;
    }

    /// <summary>Writes a stream object whose data is already encoded as <paramref name="entries"/> says.</summary>
    public int WriteStream(string entries, ReadOnlySpan<byte> data, CancellationToken cancellationToken = default)
    {
        int number = Reserve();
        Begin(number);
        Emit(Encoding.Latin1.GetBytes($"<< {entries} /Length {data.Length} >>\nstream\n"));
        for (int at = 0; at < data.Length; at += 1 << 20)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Emit(data[at..Math.Min(data.Length, at + (1 << 20))]);
        }

        Emit("\nendstream\nendobj\n"u8);
        return number;
    }

    public int WriteCompressed(string entries, ReadOnlySpan<byte> data, CancellationToken cancellationToken = default)
    {
        byte[] packed = Compress(data, cancellationToken);
        return WriteStream($"{entries} /Filter /FlateDecode", packed, cancellationToken);
    }

    public void WriteTrailer(int catalog, int info)
    {
        long xref = _position;
        var table = new StringBuilder($"xref\n0 {_offsets.Count}\n0000000000 65535 f \n");
        for (int i = 1; i < _offsets.Count; i++)
            table.Append(_offsets[i].ToString("D10", CultureInfo.InvariantCulture)).Append(" 00000 n \n");
        table.Append($"trailer\n<< /Size {_offsets.Count} /Root {catalog} 0 R /Info {info} 0 R >>\nstartxref\n");
        table.Append(xref.ToString(CultureInfo.InvariantCulture)).Append("\n%%EOF\n");
        Emit(Encoding.Latin1.GetBytes(table.ToString()));
        output.Flush();
    }

    public static byte[] Compress(ReadOnlySpan<byte> data, CancellationToken cancellationToken = default)
    {
        using var packed = new MemoryStream();
        using (var deflate = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true))
        {
            for (int at = 0; at < data.Length; at += 1 << 20)
            {
                cancellationToken.ThrowIfCancellationRequested();
                deflate.Write(data[at..Math.Min(data.Length, at + (1 << 20))]);
            }
        }

        return packed.ToArray();
    }

    /// <summary>A number as PDF writes it: no exponent, at most <paramref name="digits"/> decimals.</summary>
    public static string Number(double value, int digits = 5)
    {
        if (!double.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value), "Coordinates have to be finite numbers.");
        string text = Math.Round(value, digits).ToString("0.##########", CultureInfo.InvariantCulture);
        return text == "-0" ? "0" : text;
    }

    /// <summary>A text string: as it is when it is plain ASCII, else UTF-16 in hexadecimal.</summary>
    public static string TextString(string text)
    {
        if (text.All(c => c is >= ' ' and <= '~'))
            return "(" + text.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)") + ")";
        return "<FEFF" + Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(text)) + ">";
    }

    private void Begin(int number)
    {
        _offsets[number] = _position;
        Emit(Encoding.Latin1.GetBytes($"{number} 0 obj\n"));
    }

    private void Emit(ReadOnlySpan<byte> bytes)
    {
        output.Write(bytes);
        _position += bytes.Length;
    }
}
