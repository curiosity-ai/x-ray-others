// Fonts as dictionaries (PLRM3 chapter 5), the glyphs of the fonts a program brings (Type 1, Type
// 42, Type 3, composite and CID-keyed), and how the PDF shows and names them. The programs of the
// theories were run through Ghostscript with the same result.

using System.Text;
using XRay.PS.Fonts;
using XRay.PS.Pdf;
using XRay.PS.PostScript;
using XRay.PS.Rendering;

namespace XRay.PS.Tests;

public class FontDictionaryTests
{
    private static void Leaves(string program, string expected) => LanguageTests.Leaves(program, expected);

    private static List<RenderCommand> Draw(string program) => LanguageTests.Execute(program).Model.Pages[0].Commands;

    // A Type 1 font of one glyph, a box 500 wide and 700 high with an advance of 600, under a name.
    internal static string BoxFont(string font, string glyph, string more = "") =>
        $"/{font} 12 dict begin /FontType 1 def /PaintType 0 def /FontName /{font} def /FontMatrix [.001 0 0 .001 0 0] def /FontBBox [0 0 600 700] def " +
        $"/Encoding 256 array 0 1 255 {{1 index exch /.notdef put}} for dup 65 /{glyph} put def /Private 4 dict dup begin /lenIV 4 def /BlueValues [] def " +
        $"/password 5839 def end def /CharStrings 2 dict dup begin /.notdef <{Charstring(Blank)}> def /{glyph} <{Charstring(Box)}> def end def {more} currentdict end definefont pop\n";

    // 0 600 hsbw, and for the box 0 0 rmoveto 500 hlineto 700 vlineto -500 hlineto closepath; endchar.
    private static readonly byte[] Blank = [139, 248, 236, 13, 14];
    private static readonly byte[] Box = [139, 248, 236, 13, 139, 139, 21, 248, 136, 6, 249, 80, 7, 252, 136, 6, 9, 14];

    internal static byte[] Encrypt(byte[] plain, int key)
    {
        var output = new byte[plain.Length];
        for (int i = 0; i < plain.Length; i++)
        {
            output[i] = (byte)(plain[i] ^ (key >> 8));
            key = ((output[i] + key) * 52845 + 22719) & 0xFFFF;
        }
        return output;
    }

    private static string Charstring(byte[] code) => Convert.ToHexString(Encrypt([0, 0, 0, 0, .. code], 4330));

    private const string Triangle =
        "/T 8 dict begin /FontType 3 def /FontMatrix [.001 0 0 .001 0 0] def /FontBBox [0 0 1000 1000] def " +
        "/Encoding 256 array 0 1 255 {1 index exch /.notdef put} for dup 65 /A put dup 66 /B put def " +
        "/BuildGlyph {exch pop 800 0 0 0 1000 1000 setcachedevice /A eq {0 0 moveto 500 0 lineto 250 900 lineto closepath fill} if} bind def " +
        "/BuildChar {1 index /Encoding get exch get 1 index /BuildGlyph get exec} bind def currentdict end definefont pop ";

    [Theory]
    // 5.2: what every font dictionary has, a font of the interpreter included.
    [InlineData("/Helvetica findfont dup /FontInfo known exch dup /CharStrings known exch /FontBBox get length", "true true 4")]
    [InlineData("/Times-Roman findfont /CharStrings get dup /A known exch /nosuchglyph known", "true false")]
    [InlineData("/Helvetica findfont dup /FontType get exch /Encoding get 65 get", "1 /A")]
    [InlineData("/Helvetica findfont 12 scalefont /FontMatrix get 0 get 1000 mul", "12.0")]
    [InlineData("/Helvetica findfont [2 0 1 -3 0 0] makefont /FontMatrix get {1000 mul} forall", "2.0 0.0 1.0 -3.0 0.0 0.0")]
    [InlineData("/F /Helvetica findfont dup length 1 add dict copy definefont type /F findfont /FontName get", "dicttype /Helvetica")]
    // 5.3: selectfont takes a matrix as well as a size.
    [InlineData("/Helvetica [10 0 0 -20 0 0] selectfont currentfont /FontMatrix get 3 get 1000 mul", "-20.0")]
    // 5.4 and chapter 8: the show operators.
    [InlineData("/Helvetica 10 selectfont 0 0 moveto {exch} (abc) kshow", "98 97 99 98")]
    [InlineData("/Helvetica 10 selectfont {pop pop} (ab) cshow", "97 98")]
    [InlineData("/Courier 10 selectfont 0 0 moveto 1 0 97 (aba) widthshow currentpoint", "20.0 0.0")]
    [InlineData("/Courier 10 selectfont 0 0 moveto 1 0 97 .5 0 (aba) awidthshow currentpoint", "21.5 0.0")]
    [InlineData("/Courier 10 selectfont 5 5 moveto (ab) [3 4] yshow currentpoint", "5.0 12.0")]
    [InlineData("/Courier [0 10 -10 0 0 0] selectfont (ab) stringwidth", "0.0 12.0")]
    // 5.6: glyphshow takes the glyph by its name, whatever the encoding.
    [InlineData("/Courier 10 selectfont 0 0 moveto /Aacute glyphshow currentpoint pop", "6.0")]
    // 5.7: the width of a Type 3 glyph is the one its procedure states.
    [InlineData(Triangle + "/T 10 selectfont (AB) stringwidth", "16.0 0.0")]
    [InlineData(Triangle + "/T 10 selectfont 0 0 moveto (A) true charpath flattenpath pathbbox", "0.0 0.0 5.0 9.0")]
    // 5.9.2: Metrics replaces the width of a glyph.
    [InlineData("/F /Courier findfont dup length 1 add dict copy dup /Metrics 1 dict dup /A 1000 put put definefont pop /F 10 selectfont (AB) stringwidth pop", "16.0")]
    // 5.10: a composite font; the first byte selects the descendant.
    [InlineData("/C 8 dict begin /FontType 0 def /FMapType 2 def /FontMatrix [1 0 0 1 0 0] def /Encoding [0 1] def " +
        "/FDepVector [/Courier findfont /Helvetica findfont] def currentdict end definefont pop /C 10 selectfont (\\000A\\001A) stringwidth pop", "12.67")]
    [InlineData("/C 8 dict begin /FontType 0 def /FMapType 4 def /FontMatrix [1 0 0 1 0 0] def /Encoding [0 1] def " +
        "/FDepVector [/Courier findfont /Helvetica findfont] def currentdict end definefont pop /C 10 selectfont (A\\301) stringwidth pop", "12.67")]
    public void Fonts_are_dictionaries(string program, string expected) => Leaves(program, expected);

    [Fact]
    public void Makefont_keeps_the_whole_matrix()
    {
        var text = Assert.IsType<TextCommand>(Assert.Single(Draw("/Helvetica findfont [20 0 5 -10 0 0] makefont setfont 100 100 moveto (A) show")));
        var m = text.Matrix;
        Assert.Equal((20.0, 0.0, 5.0, -10.0), (m.A * text.FontSize, m.B * text.FontSize, m.C * text.FontSize, m.D * text.FontSize));
    }

    [Fact]
    public void A_type1_font_is_drawn_from_its_charstrings()
    {
        var (ctx, model) = LanguageTests.Execute(BoxFont("Boxes", "A") + "/Boxes 10 selectfont 0 0 moveto (AA) show currentpoint");
        Assert.Equal("Boxes", Assert.IsType<TextCommand>(Assert.Single(model.Pages[0].Commands)).FontRef);
        Assert.Equal(12.0, Assert.IsType<double>(ctx.OperandStack.Items[0]), 6);
        var font = ctx.FontResolver!.Resolve("Boxes");
        var outline = Assert.Single(new TrueTypeFont(font.FontProgram!).GlyphOutline(1));
        double em = font.UnitsPerEm;
        Assert.Equal((0.5, 0.7), (outline.Max(p => p.X) / em, outline.Max(p => p.Y) / em));
    }

    [Fact]
    public void The_units_of_a_font_are_those_it_was_defined_with()
    {
        // 1 / 2048, shown first at a size that would read as an em of 292 units.
        string font = BoxFont("Fine", "A").Replace("[.001 0 0 .001 0 0]", "[.00048828125 0 0 .00048828125 0 0]");
        var (ctx, _) = LanguageTests.Execute(font + "/Fine 7 selectfont 0 0 moveto (A) show");
        Assert.Equal(0, ctx.FontResolver!.Resolve("Fine").UnitsPerEm % 2048);
    }

    [Fact]
    public void A_bitmap_cid_font_is_filled_glyph_by_glyph()
    {
        // 5.11.3: CIDFontType 4. The glyph is 8 by 2, its first row at the bottom.
        const string font = "8 dict begin /CIDFontName /B def /CIDFontType 4 def /FontMatrix [.1 0 0 .1 0 0] def /FontBBox [0 0 0 0] def " +
            "/CIDSystemInfo 3 dict dup begin /Registry (X) def /Ordering (Y) def /Supplement 0 def end def CIDFontName currentdict end /CIDFont defineresource pop " +
            "/BitmapFontInit /ProcSet findresource begin [10 0 1 -1 9 1] <FF0F> 7 /B /CIDFont findresource addglyph " +
            "[10 0 1 -1 9 1] <FFFF> 9 /B /CIDFont findresource addglyph 8 9 /B /CIDFont findresource removeglyphs end " +
            "/C /Identity-H [/B] composefont pop /C 10 selectfont 20 20 moveto <0007> show currentpoint";
        var (ctx, model) = LanguageTests.Execute(font);
        Assert.Equal([30.0, 20.0], ctx.OperandStack.Items.Select(PsOps.ToDouble));
        var image = Assert.Single(model.Pages[0].Commands.OfType<ImageCommand>());
        Assert.Equal((21.0, 8.0), (Math.Min(image.Matrix.E, image.Matrix.E + image.Matrix.A), Math.Abs(image.Matrix.A)));
    }

    [Fact]
    public void A_code_the_cmap_maps_counts_whatever_the_codespace_says()
    {
        const string map = "/CIDInit /ProcSet findresource begin 12 dict begin begincmap /CMapName /Odd def 1 begincodespacerange <0000> <FFFF> endcodespacerange " +
            "2 beginbfchar <41> <41> <2116> /B endbfchar endcmap CMapName currentdict /CMap defineresource pop end end /Font2 /Odd [/Courier] composefont pop ";
        var commands = Draw(map + "/Font2 10 selectfont 0 0 moveto (A\\041\\026A) show");
        Assert.Equal("ABA", string.Concat(commands.OfType<TextCommand>().Select(t => t.Text)));
    }

    [Fact]
    public void A_font_in_an_eexec_section_is_defined_and_the_program_goes_on()
    {
        // The line end after closefile is encrypted too: 0A, then zeros and cleartomark.
        string whole = BoxFont("Hidden", "A");
        string cipher = Convert.ToHexString(Encrypt(Encoding.Latin1.GetBytes("xxxx" + whole + "mark currentfile closefile\n"), 55665));
        var (ctx, model) = LanguageTests.Execute("currentfile eexec\n" + cipher + "\n" + new string('0', 64) + "\ncleartomark /Hidden 10 selectfont 0 0 moveto (A) show 42");
        Assert.Equal("Hidden", Assert.IsType<TextCommand>(Assert.Single(model.Pages[0].Commands)).FontRef);
        Assert.Equal(42L, Assert.Single(ctx.OperandStack.Items));
    }

    [Fact]
    public void Two_fonts_of_one_name_keep_their_own_glyphs()
    {
        var commands = Draw(BoxFont("Same", "A") + "/Same 10 selectfont 0 0 moveto (A) show " + BoxFont("Same", "B") + "/Same 10 selectfont 0 0 moveto (A) show");
        var texts = commands.OfType<TextCommand>().ToList();
        Assert.Equal(["A", "B"], texts.Select(t => t.Text));
        Assert.NotEqual(texts[0].FontRef, texts[1].FontRef);
    }

    [Fact]
    public void Charpath_gives_the_outline_of_an_embedded_font() =>
        Leaves(BoxFont("Boxes", "A") + "/Boxes 10 selectfont 1 2 moveto (A) false charpath pathbbox", "1.0 2.0 6.0 9.0");

    [Fact]
    public void An_outline_font_is_stroked()
    {
        var path = Assert.IsType<PathCommand>(Assert.Single(Draw(BoxFont("Lines", "A", "/PaintType 2 def /StrokeWidth 50 def") + "/Lines 10 selectfont 0 0 moveto (A) show")));
        Assert.Null(path.Fill);
        Assert.Equal(0.5, path.Stroke!.LineWidth, 6);
    }

    // A TrueType font of one box, as sfnts, with a glyph name that is no character.
    private static string TrueTypeProgram()
    {
        var source = new ProgramFont("Any", 1000);
        source.Get("box", "A", () => new GlyphShape([[new(0, 0, true), new(500, 0, true), new(500, 700, true), new(0, 700, true)]], 600));
        return "/TT 12 dict begin /FontType 42 def /FontName /TT def /PaintType 0 def /FontMatrix [1 0 0 1 0 0] def /FontBBox [0 0 1 1] def " +
            "/Encoding 256 array 0 1 255 {1 index exch /.notdef put} for dup 1 /afii10017 put dup 2 /c37 put def " +
            "/CharStrings 3 dict dup begin /.notdef 0 def /afii10017 1 def /c37 1 def end def " +
            $"/sfnts [<{Convert.ToHexString(source.Program)}00>] def currentdict end definefont pop\n";
    }

    [Fact]
    public void A_type42_font_finds_glyphs_by_name()
    {
        var (ctx, model) = LanguageTests.Execute(TrueTypeProgram() + "/TT 10 selectfont 0 0 moveto <0102> show currentpoint pop");
        var text = Assert.IsType<TextCommand>(Assert.Single(model.Pages[0].Commands));
        Assert.Equal('\u0410', text.Text[0]);
        Assert.InRange(text.Text[1], '\uE000', '\uF8FF');
        Assert.Equal(12.0, Assert.IsType<double>(Assert.Single(ctx.OperandStack.Items)), 3);
    }

    [Fact]
    public void A_type3_glyph_has_invisible_text_under_it()
    {
        var commands = Draw(Triangle + "/T 10 selectfont 0 0 moveto (AB) show");
        var texts = commands.OfType<TextCommand>().ToList();
        Assert.Equal(["A", "B"], texts.Select(t => t.Text));
        Assert.All(texts, t => Assert.True(t.Invisible));
        Assert.Single(commands.OfType<PathCommand>());
        // As wide as the glyph, so that the letters of a word stand together.
        var widths = new FontResolver().Resolve("Helvetica");
        Assert.Equal(8.0, texts[0].FontSize * widths.CodeWidths!['A'] / widths.UnitsPerEm, 6);
    }

    [Fact]
    public void Measuring_a_type3_glyph_draws_nothing() =>
        Assert.Empty(LanguageTests.Execute(Triangle + "/T 10 selectfont (A) stringwidth").Model.Pages);

    [Theory]
    [InlineData("")]
    [InlineData("/FontType 42 def /Encoding [/.null] def /CharStrings <</.notdef 0>> def ")] // PDFNET-50318: a CID font all the same
    public void A_cid_font_is_shown_through_its_cmap(string more)
    {
        string program = "20 dict begin " + more + " /CIDFontType 2 def /CIDFontName /Cid def /CIDCount 9 def /FontMatrix [1 0 0 1 0 0] def /FontBBox [0 0 1 1] def " +
            "/GDBytes 2 def /CIDMap <00000000000000000000000100000000> def /sfnts TTsfnts def currentdict end dup /CIDFontName get exch /CIDFont defineresource pop\n" +
            "/CIDInit /ProcSet findresource begin 12 dict begin begincmap /CMapName /Map def /CMapType 1 def 1 begincodespacerange <00> <FF> endcodespacerange " +
            "1 begincidrange <40> <4F> 4 endcidrange endcmap CMapName currentdict /CMap defineresource pop end end\n" +
            "/Composed /Map [/Cid] composefont pop /Composed 10 selectfont 0 0 moveto (A) show currentpoint pop";
        var (ctx, model) = LanguageTests.Execute(TrueTypeProgram() + "/TTsfnts /TT findfont /sfnts get def " + program);
        Assert.Equal("Cid", Assert.IsType<TextCommand>(Assert.Single(model.Pages[0].Commands)).FontRef);
        Assert.Equal(6.0, Assert.IsType<double>(Assert.Single(ctx.OperandStack.Items)), 3);
    }

    // PLRM 5.10.1: the character code a mapping leaves is the first byte of the code of a descendant
    // that is a composite font too (EUC text: PAGEJAVA-95-1). Ghostscript gives the same widths.
    public const string NestedComposite = "/Base { 8 dict begin /W exch def /FontName exch def /FontType 3 def /FontMatrix [1 0 0 1 0 0] def /FontBBox [0 0 1 1] def " +
        "/Encoding StandardEncoding def /BuildChar { exch /W get 0 setcharwidth pop } bind def FontName currentdict end definefont pop } def\n" +
        "/B0 1 Base /B1 2 Base /B2 5 Base\n" +
        "/Two << /FontType 0 /FontMatrix [1 0 0 1 0 0] /FMapType 2 /Encoding [0 1] /FDepVector [/B1 findfont /B2 findfont] >> definefont pop\n" +
        "/Main << /FontType 0 /FontMatrix [1 0 0 1 0 0] /FMapType 6 /Encoding [0 1] /SubsVector <0080> /FDepVector [/B0 findfont /Two findfont] >> definefont pop\n" +
        "/Main 10 selectfont ";

    [Theory]
    [InlineData("<41>", 10.0)]
    [InlineData("<8041>", 20.0)]
    [InlineData("<4181418041>", 80.0)]
    [InlineData("<4181>", 10.0)]
    public void A_code_goes_on_in_a_nested_composite_font(string text, double width)
    {
        var (ctx, _) = LanguageTests.Execute(NestedComposite + text + " stringwidth pop");
        Assert.Equal(width, PostScript.PsOps.ToDouble(Assert.Single(ctx.OperandStack.Items)), 3);
    }

    private static string Pdf(string program)
    {
        using var input = new MemoryStream(Encoding.Latin1.GetBytes("%!PS\n" + program + " showpage"));
        return Encoding.Latin1.GetString(PsConverter.ToPdf(PsDocument.FromStream(input), new PdfSaveOptions { NoCompression = true }));
    }

    [Fact]
    public void A_reencoded_standard_font_stays_the_standard_font()
    {
        string pdf = Pdf("/F /Times-Bold findfont dup length dict copy dup /Encoding ISOLatin1Encoding put definefont pop /F 10 selectfont 50 50 moveto (\\351\\251) show");
        Assert.Contains("/BaseFont /Times-Bold", pdf);
        Assert.DoesNotContain("/BaseFont /Helvetica", pdf);
        Assert.Matches(@"/Differences \[\d+ /copyright \d+ /eacute\]", pdf);
    }

    [Fact]
    public void The_text_of_an_embedded_font_can_be_copied()
    {
        string pdf = Pdf(TrueTypeProgram() + "/TT 10 selectfont 50 50 moveto <01> show");
        Assert.Contains("+TT", pdf);
        Assert.Contains("> <0410>", pdf);
        Assert.Contains("/CIDToGIDMap", pdf);
    }

    [Theory]
    [InlineData("one", "1")]
    [InlineData("afii10017", "\u0410")]
    [InlineData("afii10097", "\u044F")]
    [InlineData("Scaron", "\u0160")]
    [InlineData("uni0411", "\u0411")]
    [InlineData("a.alt", "a")]
    [InlineData("f_i", "fi")]
    public void Glyph_names_stand_for_characters(string name, string expected) => Assert.Equal(expected, TextOperators.GlyphNameToUnicode(name));

    [Fact]
    public void Damaged_fonts_do_not_escape()
    {
        string whole = BoxFont("Boxes", "A") + TrueTypeProgram() + "/Boxes 10 selectfont 0 0 moveto (A) show /TT 10 selectfont <0102> show";
        var random = new Random(7);
        for (int round = 0; round < 300; round++)
        {
            var bytes = whole.ToCharArray();
            for (int i = 0; i < 4; i++)
                bytes[random.Next(bytes.Length)] = (char)random.Next(32, 127);
            try
            {
                LanguageTests.Execute(new string(bytes));
            }
            catch (PsError)
            {
                // The only kind of error a program may end in.
            }
        }
    }
}
