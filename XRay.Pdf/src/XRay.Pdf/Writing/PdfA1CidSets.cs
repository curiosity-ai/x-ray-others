using XRay.Pdf.Fonts;

namespace XRay.Pdf.Writing;

/// <summary>
/// The <c>CIDSet</c> PDF/A-1 requires of every CIDFont subset (veraPDF PDF/A-1 rule 6.3.5-3, issue 672 upstream): a table of bits indexed by
/// CID, high-order bit first, with a bit set for exactly the CIDs the embedded program holds (CID 0, the <c>.notdef</c> glyph, always).
/// ISO 19005-1 clause citations come with the purchase of the standard.
/// </summary>
/// <remarks>veraPDF PDF/A-1 profile §6.3.5; ISO 32000-2 §9.8.3.1, Table 122 (<c>CIDSet</c>, deprecated in PDF 2.0).</remarks>
internal static class PdfA1CidSets
{
    /// <summary>The CIDs a CIDFont can have: 0 to 65535 (veraPDF PDF/A-1 rule 6.1.12-10).</summary>
    private const int CidCount = 65536;

    /// <summary>
    /// The <c>CIDSet</c> of <paramref name="font"/>'s embedded program: a CID is present when it maps to a glyph of the program other
    /// than <c>.notdef</c> (through the <c>CIDToGIDMap</c> of a TrueType CIDFont, the charset of a CID-keyed CFF program).
    /// </summary>
    /// <returns>The bits, without trailing zero bytes; <see langword="null"/> when the program cannot be read.</returns>
    public static byte[]? Compute(PdfCidFont font)
    {
        if (!font.IsEmbedded || font.Program is not { } program)
        {
            return null;
        }

        int glyphs = program.GlyphCount;
        int last = 0;
        byte[] bits = new byte[CidCount / 8];
        bits[0] = 0x80;
        for (int cid = 1; cid < CidCount; cid++)
        {
            if (font.TryGetGlyphId(cid, out int glyph) && glyph > 0 && glyph < glyphs)
            {
                bits[cid / 8] |= (byte)(0x80 >> (cid % 8));
                last = cid;
            }
        }

        return bits[..((last / 8) + 1)];
    }

    /// <summary>The <c>CIDSet</c> that lists <paramref name="cids"/> and CID 0.</summary>
    public static byte[] FromCids(IEnumerable<int> cids)
    {
        int[] listed = [0, .. cids.Where(cid => cid is > 0 and < CidCount)];
        byte[] bits = new byte[(listed.Max() / 8) + 1];
        foreach (int cid in listed)
        {
            bits[cid / 8] |= (byte)(0x80 >> (cid % 8));
        }

        return bits;
    }

    /// <summary>
    /// Whether a <c>CIDSet</c> lists only CIDs the program holds (<paramref name="present"/>, as <see cref="Compute"/> gives it), as
    /// veraPDF's PDF/A-1 profile checks it (rule 6.3.5-3): a CID the program holds may be left out.
    /// </summary>
    public static bool ListsOnly(ReadOnlySpan<byte> listed, ReadOnlySpan<byte> present)
    {
        for (int i = 0; i < listed.Length; i++)
        {
            byte held = i < present.Length ? present[i] : (byte)0;
            if ((listed[i] & ~held) != 0)
            {
                return false;
            }
        }

        return true;
    }
}
