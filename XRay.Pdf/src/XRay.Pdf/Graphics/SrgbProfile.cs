using System.Buffers.Binary;
using System.Text;
using XRay.Pdf.Graphics.Colors;

namespace XRay.Pdf.Graphics;

/// <summary>Writes X-Ray.Pdf's own sRGB profile: IEC 61966-2-1 as an ICC version 4.4 display profile, generated, not copied.</summary>
/// <remarks>
/// <para>
/// ICC.1:2022 §7.2 (header: display class, RGB data, PCSXYZ, the D50 illuminant, perceptual rendering intent, no profile ID),
/// §7.3 (tag table), §8.4.3 (the required tags of a three-component matrix-based display profile: <c>desc</c>, <c>cprt</c>,
/// <c>wtpt</c>, <c>chad</c>, <c>rXYZ</c>, <c>gXYZ</c>, <c>bXYZ</c>, <c>rTRC</c>, <c>gTRC</c>, <c>bTRC</c>), §9.2.34 (a display's media
/// white point is the PCS white), §9.2.15 and Annex E (the Bradford D65 to D50 adaptation as <c>chad</c>), §10.15
/// (multiLocalizedUnicodeType), §10.18 (the sRGB curve as parametric function type 3), §10.22 and §10.31.
/// </para>
/// <para>
/// The colorants are the IEC 61966-2-1 primaries (the columns of its RGB to XYZ matrix, under D65) adapted to D50 by the Bradford
/// transform, rounded to s15Fixed16Number as the tags store them. Deterministic: every byte follows from these definitions.
/// </para>
/// <para>
/// <see cref="CreateVersion2"/> writes the same colorimetry as an ICC version 2.1 display profile (ICC.1:2001-04), for PDF/A-1,
/// whose output intent profile must be below version 3 (veraPDF PDF/A-1 rule 6.2.2-1, issue 672 upstream): <c>desc</c> as a
/// textDescriptionType, <c>cprt</c> as a textType, the curve as a 1024-entry curveType (version 2 has no parametric curves), the
/// media white point D65 and no <c>chad</c> tag (version 4 introduced it).
/// </para>
/// <para>ISO 19005-2 §6.2.3.</para>
/// <para>ISO 32000-2 §10.3.</para>
/// </remarks>
internal static class SrgbProfile
{
    /// <summary>The linear sRGB to XYZ (D65) matrix of IEC 61966-2-1, row-major.</summary>
    private static readonly double[] SrgbToXyz = [0.4124564, 0.3575761, 0.1804375, 0.2126729, 0.7151522, 0.0721750, 0.0193339, 0.1191920, 0.9503041];

    /// <summary>Writes the profile.</summary>
    /// <returns>A new array holding the profile.</returns>
    public static byte[] Create() => Build(version2: false);

    /// <summary>Writes the profile as ICC version 2.1, for PDF/A-1 (veraPDF PDF/A-1 rule 6.2.2-1).</summary>
    /// <remarks>veraPDF PDF/A-1 profile §6.2.2.</remarks>
    /// <returns>A new array holding the profile.</returns>
    public static byte[] CreateVersion2() => Build(version2: true);

    private static byte[] Build(bool version2)
    {
        double[] chad = ColorMath.Adapt(CieXyz.D65, CieXyz.D50);
        double[] colorants = ColorMath.Multiply(chad, SrgbToXyz);
        byte[] curve = version2 ? SampledCurve() : Parametric(3, 2.4, 1 / 1.055, 0.055 / 1.055, 1 / 12.92, 0.04045);
        (string Signature, byte[] Data)[] tags = version2
            ?
            [
                ("desc", TextDescription("sRGB IEC61966-2.1 (X-Ray.Pdf)")),
                ("cprt", PlainText("No copyright, use freely")),
                ("wtpt", Xyz(CieXyz.D65.X, CieXyz.D65.Y, CieXyz.D65.Z)),
                ("rXYZ", Xyz(colorants[0], colorants[3], colorants[6])),
                ("gXYZ", Xyz(colorants[1], colorants[4], colorants[7])),
                ("bXYZ", Xyz(colorants[2], colorants[5], colorants[8])),
                ("rTRC", curve),
                ("gTRC", curve),
                ("bTRC", curve),
            ]
            :
            [
                ("desc", Text("sRGB IEC61966-2.1 (X-Ray.Pdf)")),
                ("cprt", Text("No copyright, use freely")),
                ("wtpt", Xyz(CieXyz.D50.X, CieXyz.D50.Y, CieXyz.D50.Z)),
                ("chad", [.. "sf32"u8, 0, 0, 0, 0, .. chad.SelectMany(Fixed)]),
                ("rXYZ", Xyz(colorants[0], colorants[3], colorants[6])),
                ("gXYZ", Xyz(colorants[1], colorants[4], colorants[7])),
                ("bXYZ", Xyz(colorants[2], colorants[5], colorants[8])),
                ("rTRC", curve),
                ("gTRC", curve),
                ("bTRC", curve),
            ];

        // The three TRC tags share one data element (§7.3.1 allows tags to share data).
        var offsets = new Dictionary<byte[], int>(ReferenceEqualityComparer.Instance);
        var data = new List<byte>();
        int start = IccProfileHeader.Length + 4 + (12 * tags.Length);
        var table = new List<byte>();
        foreach ((string signature, byte[] body) in tags)
        {
            if (!offsets.TryGetValue(body, out int offset))
            {
                offset = start + data.Count;
                offsets.Add(body, offset);
                data.AddRange(body);
                data.AddRange(new byte[(4 - (body.Length % 4)) % 4]);
            }

            table.AddRange(Encoding.ASCII.GetBytes(signature));
            table.AddRange(UInt32(offset));
            table.AddRange(UInt32(body.Length));
        }

        byte[] profile = new byte[start + data.Count];
        Span<byte> header = profile;
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)profile.Length);
        header[8] = version2 ? (byte)2 : (byte)4;
        header[9] = version2 ? (byte)0x10 : (byte)0x40;
        "mntr"u8.CopyTo(header[12..]);
        "RGB "u8.CopyTo(header[16..]);
        "XYZ "u8.CopyTo(header[20..]);

        // §7.2.8 date and time: 2026-01-01 00:00:00, fixed so the bytes never change.
        BinaryPrimitives.WriteUInt16BigEndian(header[24..], 2026);
        BinaryPrimitives.WriteUInt16BigEndian(header[26..], 1);
        BinaryPrimitives.WriteUInt16BigEndian(header[28..], 1);
        "acsp"u8.CopyTo(header[36..]);
        Fixed(CieXyz.D50.X).CopyTo(header[68..]);
        Fixed(CieXyz.D50.Y).CopyTo(header[72..]);
        Fixed(CieXyz.D50.Z).CopyTo(header[76..]);
        BinaryPrimitives.WriteUInt32BigEndian(header[IccProfileHeader.Length..], (uint)tags.Length);
        table.CopyTo(profile, IccProfileHeader.Length + 4);
        data.CopyTo(profile, start);
        return profile;
    }

    private static byte[] Xyz(double x, double y, double z) => [.. "XYZ "u8, 0, 0, 0, 0, .. Fixed(x), .. Fixed(y), .. Fixed(z)];

    private static byte[] Parametric(ushort function, params double[] parameters) =>
        [.. "para"u8, 0, 0, 0, 0, (byte)(function >> 8), (byte)function, 0, 0, .. parameters.SelectMany(Fixed)];

    /// <summary>The sRGB curve of IEC 61966-2-1 as a version 2 curveType of 1024 samples (ICC.1:2001-04 §6.5.3).</summary>
    private static byte[] SampledCurve()
    {
        const int samples = 1024;
        byte[] curve = new byte[12 + (2 * samples)];
        "curv"u8.CopyTo(curve);
        BinaryPrimitives.WriteUInt32BigEndian(curve.AsSpan(8), samples);
        for (int i = 0; i < samples; i++)
        {
            double encoded = i / (double)(samples - 1);
            double linear = encoded <= 0.04045 ? encoded / 12.92 : Math.Pow((encoded + 0.055) / 1.055, 2.4);
            BinaryPrimitives.WriteUInt16BigEndian(curve.AsSpan(12 + (2 * i)), (ushort)Math.Round(linear * 65535));
        }

        return curve;
    }

    /// <summary>A version 2 textDescriptionType (ICC.1:2001-04 §6.5.17): the ASCII description, no Unicode or ScriptCode one.</summary>
    private static byte[] TextDescription(string text)
    {
        byte[] ascii = Encoding.ASCII.GetBytes(text + "\0");
        return [.. "desc"u8, 0, 0, 0, 0, .. UInt32(ascii.Length), .. ascii, .. UInt32(0), .. UInt32(0), 0, 0, 0, .. new byte[67]];
    }

    /// <summary>A version 2 textType (ICC.1:2001-04 §6.5.18): null-terminated ASCII.</summary>
    private static byte[] PlainText(string text) => [.. "text"u8, 0, 0, 0, 0, .. Encoding.ASCII.GetBytes(text + "\0")];

    /// <summary>A multiLocalizedUnicodeType with one en-US record (§10.15).</summary>
    private static byte[] Text(string text)
    {
        byte[] utf16 = Encoding.BigEndianUnicode.GetBytes(text);
        return [.. "mluc"u8, 0, 0, 0, 0, .. UInt32(1), .. UInt32(12), .. "enUS"u8, .. UInt32(utf16.Length), .. UInt32(28), .. utf16];
    }

    /// <summary>An s15Fixed16Number, rounded to the nearest (§4.6).</summary>
    private static byte[] Fixed(double value)
    {
        byte[] bytes = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(bytes, (int)Math.Round(value * 65536));
        return bytes;
    }

    private static byte[] UInt32(int value)
    {
        byte[] bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)value);
        return bytes;
    }
}
