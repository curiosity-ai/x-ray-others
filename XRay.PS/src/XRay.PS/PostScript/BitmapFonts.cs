// Not in the original.

using System.Text;

namespace XRay.PS.PostScript;

/// <summary>The bitmap CID fonts a printer driver fills glyph by glyph (PLRM3 5.11.3, CIDFontType 4,
/// and the BitmapFontInit procedure set). Written in the language itself: a glyph is what an
/// imagemask between the metrics it states would draw.</summary>
internal static class BitmapFonts
{
    // metrics bitmap cid font addglyph; font removeall; first last font removeglyphs. Parsed for each
    // interpreter, since a program can change a procedure it is given.
    private static readonly (string Name, string Body)[] Procedures =
    [
        ("addglyph", "{dup /GlyphBitmaps known not {dup /GlyphBitmaps 100 dict put} if /GlyphBitmaps get exch 4 2 roll 2 array astore put}"),
        ("removeall", "{/GlyphBitmaps 100 dict put}"),
        ("removeglyphs", "{dup /GlyphBitmaps known {/GlyphBitmaps get dup [ exch {pop} forall ] " +
            "{dup 4 index ge 1 index 4 index le and {1 index exch undef} {pop} ifelse} forall} if pop pop pop}"),
    ];

    /// <summary>Takes a font and a character identifier, as BuildGlyph does.</summary>
    public static PsProcedure BuildGlyph { get; } = Parse(
        "{6 dict begin /cid exch def /GlyphBitmaps get dup cid known not {/cid 0 def} if dup cid known " +
        "{cid get aload pop /bits exch def /m exch def m aload length 10 eq {setcachedevice2} {setcachedevice} ifelse " +
        "bits length 0 gt {m 4 get m 2 get sub m 5 get m 3 get sub true [1 0 0 1 m 2 get neg m 3 get neg] {bits} imagemask} if} " +
        "{pop 0 0 setcharwidth} ifelse end}");

    public static PsDict ProcSet(PsDict into)
    {
        foreach (var (name, body) in Procedures)
            into.Items[name] = Parse(body);
        return into;
    }

    private static PsProcedure Parse(string procedure) => (PsProcedure)new PsParser(new PsTokenizer(Encoding.ASCII.GetBytes(procedure))).ParseObject()!;
}
