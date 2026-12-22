// Cases found by rendering the PS and EPS fixtures with Ghostscript and with a second interpreter
// that shares no code with it, and following the PostScript Language Reference where they differ
// from this package.

using System.Buffers.Binary;
using System.Text;
using XRay.PS.Fonts;
using XRay.PS.Imaging;
using XRay.PS.PostScript;
using XRay.PS.Rendering;
using XRay.PS.Skia;

namespace XRay.PS.Tests;

public sealed class AgreementTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("xrayps-agree-").FullName;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static PsDocument Program(string program, string head = "%!PS\n") => PsDocument.FromBytes(Encoding.Latin1.GetBytes(head + program), Token);

    private static DecodedImage Raster(string program, bool skia = false) => DecodedImage.Open(
        Program("<</PageSize [100 100]>> setpagedevice " + program + " showpage").ToImage(
            new ImageSaveOptions(ImageFormat.Png, 72) { OpaqueBackground = true, RasterWriter = skia ? new SkiaRasterWriter() : null }, Token))!;

    // Whether the page is dark at a point, from the bottom left, 1 pixel to the point.
    private static bool Dark(DecodedImage image, int x, int y) => image.ToRgb()[((image.Height - 1 - y) * image.Width + x) * 3] < 128;

    private static string Pdf(string program) =>
        Encoding.Latin1.GetString(Program(program + " showpage").ToPdf(new PdfSaveOptions { NoCompression = true }, Token));

    // ---- masks ----

    // 16 by 16 samples, those of the top left quarter black: raw bits with black 0, and Group 4.
    private const string Quarter = "<00FF00FF00FF00FF00FF00FF00FF00FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFF>";
    private const string QuarterFax = "26a2fffffe3fe0020020>";

    private static string MaskDictionary(string decode, string source) =>
        "10 10 translate 80 80 scale << /ImageType 1 /Width 16 /Height 16 /BitsPerComponent 1 /ImageMatrix [16 0 0 -16 0 16] " +
        $"/Decode {decode} /DataSource {source} >> imagemask\n";

    private static string Fax(bool blackIs1) =>
        $"currentfile /ASCIIHexDecode filter << /K -1 /Columns 16 /Rows 16 /BlackIs1 {(blackIs1 ? "true" : "false")} >> /CCITTFaxDecode filter";

    // PLRM 4.10.6: with Decode [0 1] the samples that are 0 are painted, with [1 0] those that are 1.
    [Theory]
    [InlineData("[0 1]", true, false)]
    [InlineData("[0 1]", true, true)]
    [InlineData("[1 0]", false, false)]
    [InlineData("[1 0]", false, true)]
    public void A_mask_paints_the_samples_its_decode_array_says(string decode, bool quarter, bool skia)
    {
        var image = Raster(MaskDictionary(decode, Quarter), skia);
        Assert.Equal((quarter, !quarter, !quarter), (Dark(image, 30, 70), Dark(image, 70, 70), Dark(image, 30, 30)));
    }

    [Theory]
    [InlineData(false, "[0 1]", true)]
    [InlineData(false, "[1 0]", false)]
    [InlineData(true, "[1 0]", true)]
    [InlineData(true, "[0 1]", false)]
    public void A_mask_of_fax_data_is_the_same_as_one_of_plain_data(bool blackIs1, string decode, bool quarter)
    {
        string program = MaskDictionary(decode, Fax(blackIs1)) + QuarterFax;
        foreach (bool skia in new[] { false, true })
        {
            var image = Raster(program, skia);
            Assert.Equal((quarter, !quarter, !quarter), (Dark(image, 30, 70), Dark(image, 70, 70), Dark(image, 30, 30)));
        }
        string pdf = Pdf(program);
        Assert.Contains("80 0 0 80 10 10 cm", pdf, StringComparison.Ordinal);
        Assert.Contains($"/BlackIs1 {(blackIs1 ? "true" : "false")}", pdf, StringComparison.Ordinal);
        Assert.Equal(decode == "[1 0]", pdf.Contains("/Decode [1 0]", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_image_of_fax_data_stands_upright(bool skia)
    {
        var image = Raster("/DeviceGray setcolorspace " + MaskDictionary("[0 1]", Fax(false)).Replace("imagemask", "image", StringComparison.Ordinal) + QuarterFax, skia);
        Assert.Equal((true, false, false), (Dark(image, 30, 70), Dark(image, 70, 70), Dark(image, 30, 30)));
    }

    // ---- paths ----

    // PLRM 8.2, setlinejoin: a bevel join is the notch between the two lines filled with a triangle.
    [Theory]
    [InlineData("2 setlinejoin", false)]
    [InlineData("0 setlinejoin 1.2 setmiterlimit", false)]
    [InlineData("0 setlinejoin 10 setmiterlimit", true)]
    public void A_bevel_ends_at_the_corners_of_the_lines(string join, bool pointed)
    {
        // The lines meet at (50, 50) at a right angle: the bevel is at 57.07, the point at 64.14.
        var image = Raster($"{join} 20 setlinewidth 20 20 moveto 50 50 lineto 80 20 lineto strokepath fill");
        Assert.True(Dark(image, 50, 54));
        Assert.Equal(pointed, Dark(image, 50, 60));
    }

    // PLRM 8.2, moveto: one that follows another takes its place. pathbbox: a trailing one does not count.
    [Theory]
    [InlineData("0 0 moveto 50 50 moveto 60 60 lineto pathbbox", "50 50 60 60")]
    [InlineData("10 10 moveto 20 20 lineto 90 90 moveto pathbbox", "10 10 20 20")]
    [InlineData("30 40 moveto pathbbox", "30 40 30 40")]
    public void A_box_holds_only_the_points_of_the_path(string program, string expected)
    {
        var box = LanguageTests.Execute(program).Ctx.OperandStack.Items.Select(Convert.ToDouble).ToList();
        Assert.Equal(expected.Split(' ').Select(double.Parse).ToList(), box);
    }

    // ---- fonts ----

    [Theory]
    [InlineData("(n) show")]
    [InlineData("(n) false charpath fill")]
    public void A_dingbat_is_drawn(string how)
    {
        // The code n is a black square.
        var image = Raster($"/ZapfDingbats 90 selectfont 15 20 moveto {how}");
        Assert.True(Dark(image, 48, 50));
    }

    // Adobe's encoding of ZapfDingbats has fourteen brackets at 128 to 141.
    [Fact]
    public void The_brackets_of_the_dingbats_have_their_names()
    {
        string[] names = ["a89", "a90", "a93", "a94", "a91", "a92", "a205", "a85", "a206", "a86", "a87", "a88", "a95", "a96"];
        Assert.Equal(names, Enumerable.Range(128, 14).Select(code => Encodings.ZapfDingbats[code]));
        Assert.Contains("/a89", Pdf("/ZapfDingbats 20 selectfont 20 20 moveto (\\200) show"), StringComparison.Ordinal);
        Assert.DoesNotContain("/a89", Pdf("/ZapfDingbats 20 selectfont 20 20 moveto (n) show"), StringComparison.Ordinal);
    }

    private string Copy(string style, string name)
    {
        string path = Path.Combine(_folder, name);
        File.WriteAllBytes(path, FontLocation.Bundled($"LiberationSerif-{style}.ttf").ReadAllBytes());
        return path;
    }

    [Theory]
    [InlineData("Palatino-Roman", "P052-Regular.ttf")]
    [InlineData("Palatino-BoldItalic", "P052-BoldItalic.ttf")]
    [InlineData("NewCenturySchlbk-Bold", "C059-Bold.ttf")]
    public void A_font_of_a_printer_is_replaced_by_its_equivalent(string name, string file)
    {
        foreach (string family in new[] { "P052", "C059" })
        {
            foreach (string style in new[] { "Regular", "Bold", "Italic", "BoldItalic" })
                Copy(style, $"{family}-{style}.ttf");
        }
        var path = new FontResolver(_folder, new FontCache()).ResolveTtfPath(name);
        // An installed copy of the same family serves as well, whatever its extension.
        Assert.StartsWith(Path.GetFileNameWithoutExtension(file).Replace("Regular", "", StringComparison.Ordinal),
            Path.GetFileNameWithoutExtension(path!.Path), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("QuiteUnknownSans-Bold", "Helvetica-Bold")]
    [InlineData("QuiteUnknownMono", "Courier")]
    public void An_unknown_font_is_replaced_by_one_of_its_kind(string name, string expected)
    {
        // Which file that is depends on what is installed, so it is compared with the standard font's.
        var fonts = new FontResolver(_folder, new FontCache());
        Assert.Equal(fonts.ResolveTtfPath(expected)!.Path, fonts.ResolveTtfPath(name)!.Path);
    }

    // An OpenType font with CFF outlines: the tables of a bundled font, each glyph a square of 500
    // units at (100, 100).
    internal static byte[] CompactFontFile()
    {
        byte[] source = FontLocation.Bundled("LiberationSerif-Regular.ttf").ReadAllBytes();
        var tables = new List<(string Tag, byte[] Blob)>();
        for (int i = 0; i < BinaryPrimitives.ReadUInt16BigEndian(source.AsSpan(4)); i++)
        {
            var record = source.AsSpan(12 + i * 16, 16);
            string tag = Encoding.ASCII.GetString(record[..4]);
            if (tag is "head" or "hhea" or "hmtx" or "maxp" or "cmap" or "OS/2")
                tables.Add((tag, source.AsSpan(BinaryPrimitives.ReadInt32BigEndian(record[8..]), BinaryPrimitives.ReadInt32BigEndian(record[12..])).ToArray()));
        }
        static byte[] Number(int value) => [29, (byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];
        static byte[] Index(int count, byte[] entry)
        {
            var bytes = new List<byte> { (byte)(count >> 8), (byte)count, 4 };
            for (int i = 0; i <= count; i++)
                bytes.AddRange(Number(1 + i * entry.Length)[1..]);
            for (int i = 0; i < count; i++)
                bytes.AddRange(entry);
            return [.. bytes];
        }
        // 100 100 rmoveto 500 hlineto 500 vlineto -500 hlineto endchar
        byte[] square = [28, 0, 100, 28, 0, 100, 21, 28, 1, 244, 6, 28, 1, 244, 7, 28, 254, 12, 6, 14];
        byte[] head = [1, 0, 4, 4, .. Index(1, "F"u8.ToArray())];
        int at = head.Length + Index(1, [.. Number(0), 17]).Length + 4;
        tables.Add(("CFF ", [.. head, .. Index(1, [.. Number(at), 17]), 0, 0, 0, 0, .. Index(100, square)]));
        byte[] font = TtfSubset.Assemble([.. tables.OrderBy(t => t.Tag, StringComparer.Ordinal)]);
        "OTTO"u8.CopyTo(font);
        return font;
    }

    [Fact]
    public void An_opentype_font_with_compact_outlines_is_read()
    {
        string path = Path.Combine(_folder, "Compact.otf");
        File.WriteAllBytes(path, CompactFontFile());
        var font = TrueTypeFont.Load(FontLocation.File(path));
        var contour = Assert.Single(font.GlyphOutline(font.GlyphIdForCode('A')));
        Assert.Equal((100.0, 100.0, 600.0, 600.0), (contour.Min(p => p.X), contour.Min(p => p.Y), contour.Max(p => p.X), contour.Max(p => p.Y)));
        // The PDF has the font, and the page its glyphs.
        var document = Program("/Compact 100 selectfont 10 10 moveto (A) show showpage");
        string pdf = Encoding.Latin1.GetString(document.ToPdf(new PdfSaveOptions { NoCompression = true, AdditionalFontsFolder = _folder }, Token));
        Assert.Contains("/FontFile2", pdf, StringComparison.Ordinal);
    }

    // A bitmap font: every letter a square of 8 by 8 samples, 10 units to the em. The count goes up
    // each time the procedure runs.
    private static string BitmapFont(string metrics) =>
        "/runs 0 def /F 8 dict def F begin /FontType 3 def /FontMatrix [0.1 0 0 0.1 0 0] def /FontBBox [0 0 8 8] def /Encoding 256 array def " +
        "0 1 255 {Encoding exch /x put} for /BuildChar {pop pop /runs runs 1 add store 9 0 " + metrics +
        " 8 8 true [1 0 0 1 0 0] {<FF818181818181FF>} imagemask} def end /B F definefont pop ";

    [Theory]
    [InlineData("0 0 8 8 setcachedevice", 3)]
    [InlineData("setcharwidth", 7)]
    public void A_cached_glyph_is_not_built_again(string metrics, int runs)
    {
        // PLRM 5.7.1: once for a character at a size. The letters keep their places and colors.
        var (ctx, model) = LanguageTests.Execute("userdict begin " + BitmapFont(metrics) +
            "/B 10 selectfont 10.2 20.2 moveto (aab) show 1 0 0 setrgbcolor 10.2 40.2 moveto (a) show /B 20 selectfont (a) show (a) stringwidth pop pop (a) show runs showpage");
        Assert.Equal((long)runs, ctx.OperandStack.Items[^1]);
        var letters = model.Pages[0].Commands.OfType<ImageCommand>().ToList();
        Assert.Equal([10.2, 19.2, 28.2, 10.2, 19.2, 37.2], letters.Select(l => Math.Round(l.Matrix.E, 6)));
        Assert.Equal([20.2, 20.2, 20.2, 40.2, 40.2, 40.2], letters.Select(l => Math.Round(l.Matrix.F, 6)));
        Assert.Equal([8.0, 8, 8, 8, 16, 16], letters.Select(l => Math.Round(l.Matrix.A, 6)));
        Assert.Equal(["DeviceGray", "DeviceGray", "DeviceGray", "DeviceRGB", "DeviceRGB", "DeviceRGB"], letters.Select(l => l.MaskPaint!.Kind));
    }

    // ---- pages ----

    [Fact]
    public void A_page_without_a_background_stays_transparent()
    {
        byte[] png = Program("<</PageSize [100 100]>> setpagedevice 40 40 20 0 360 arc gsave fill grestore 1 setlinewidth stroke showpage").ToImage(new ImageSaveOptions(ImageFormat.Png, 72), Token);
        var image = DecodedImage.Open(png)!;
        Assert.Equal("RGBA", image.Mode);
        Assert.Equal(0, image.Pixels[3]);
        Assert.Equal(255, image.Pixels[((99 - 40) * 100 + 40) * 4 + 3]);
    }

    // The comment is the same for a page turned either way, and for the upright pages of the file.
    [Theory]
    [InlineData("90 rotate", 792, 612)]
    [InlineData("-90 rotate", 792, 612)]
    [InlineData("", 612, 792)]
    public void Viewing_orientation_leaves_the_text_upright(string turn, double width, double height)
    {
        var model = Program($"300 400 translate {turn} /Helvetica 12 selectfont 0 0 moveto (Upright) show showpage", "%!PS-Adobe-3.0\n%%DocumentMedia: A 612 792 0 () ()\n%%ViewingOrientation: 0 1 -1 0\n%%EndComments\n")
            .BuildRenderModel(null, null, false, null, Token);
        var page = Assert.Single(model.Pages);
        Assert.Equal((width, height), (page.Width, page.Height));
        var matrix = Assert.Single(page.Commands.OfType<TextCommand>()).Matrix;
        Assert.True(matrix.A > 0.5 && Math.Abs(matrix.B) < 1e-9, matrix.ToString());
        Assert.InRange(matrix.E, 0, width);
        Assert.InRange(matrix.F, 0, height);
    }

    [Fact]
    public void A_file_that_cannot_be_run_does_not_leave_its_name()
    {
        // The restore needs the save object the program left under the name of the file.
        var options = new PdfSaveOptions { SuppressErrors = true };
        byte[] pdf = Program("save /showpage {} def (form.eps) run restore 10 10 20 20 rectfill showpage 10 10 20 20 rectfill showpage").ToPdf(options, Token);
        Assert.Equal("undefinedfilename", Assert.Single(options.Warnings).Code);
        Assert.Contains("/Count 2", Encoding.Latin1.GetString(pdf), StringComparison.Ordinal);
    }
}
