using System.Globalization;
using System.Text;

namespace XRay.Pdf.Internal;

/// <summary>The table that says which character each code of a font stands for: what copying and searching read.</summary>
internal static class ToUnicodeMap
{
    public static int Write(PdfOutput output, IEnumerable<KeyValuePair<int, int>> characterOfCode)
    {
        var map = new StringBuilder(
            "/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n" +
            "/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n" +
            "/CMapName /Adobe-Identity-UCS def\n/CMapType 2 def\n" +
            "1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange\n");

        foreach (var chunk in characterOfCode.Chunk(100))
        {
            map.Append(CultureInfo.InvariantCulture, $"{chunk.Length} beginbfchar\n");
            foreach (var (code, character) in chunk)
                map.Append(CultureInfo.InvariantCulture, $"<{code:X4}> <{Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(char.ConvertFromUtf32(character)))}>\n");
            map.Append("endbfchar\n");
        }

        map.Append("endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n");
        return output.WriteCompressed("", Encoding.ASCII.GetBytes(map.ToString()));
    }
}
