// What programs and XPS pages look like once written: images and colors, the content streams of
// the PDF, print files of several jobs, and the parts of ECMA-388 a page is drawn by. The colors
// and pixels expected here follow from the specifications; the PostScript cases give the same
// result in Ghostscript, the XPS ones in MuPDF.

using System.Text;
using XRay.PS.Imaging;
using XRay.PS.PostScript;
using XRay.PS.Xps;

namespace XRay.PS.Tests;

public class OutputTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static PsDocument Program(string program, string head = "%!PS\n")
    {
        using var input = new MemoryStream(Encoding.Latin1.GetBytes(head + program));
        return PsDocument.FromStream(input);
    }

    private static string Pdf(string program) =>
        Encoding.Latin1.GetString(PsConverter.ToPdf(Program(program + " showpage"), new PdfSaveOptions { NoCompression = true }, Token));

    // The color in the middle of a square of the page, 1 pixel to the point, from the bottom left.
    private static (int R, int G, int B) Pixel(DecodedImage image, int x, int y)
    {
        byte[] rgb = image.ToRgb();
        int at = ((image.Height - 1 - y) * image.Width + x) * 3;
        return (rgb[at], rgb[at + 1], rgb[at + 2]);
    }

    private static DecodedImage Raster(string program) =>
        DecodedImage.Open(Program("<</PageSize [100 100]>> setpagedevice " + program + " showpage").ToImage(new ImageSaveOptions(ImageFormat.Png, 72) { OpaqueBackground = true }, Token))!;

    private static void Near((int R, int G, int B) expected, (int R, int G, int B) actual) =>
        Assert.True(Math.Abs(expected.R - actual.R) <= 3 && Math.Abs(expected.G - actual.G) <= 3 && Math.Abs(expected.B - actual.B) <= 3, $"expected {expected}, got {actual}");

    // An 8 by 8 CMYK JPEG with an Adobe marker whose samples are 255 0 0 255.
    private const string CmykJpeg =
        "/9j/7gAOQWRvYmUAZAAAAAAA/9sAQwADAgIDAgIDAwMDBAMDBAUIBQUEBAUKBwcGCAwKDAwLCgsLDQ4SEA0OEQ4LCxAWEBETFBUVFQwPFxgWFBgSFBUU/8AAFAgACAAIBEMRAE0RAFkRAEsRAP/EABQAAQAA" +
        "AAAAAAAAAAAAAAAAAAn/xAAUEAEAAAAAAAAAAAAAAAAAAAAA/9oADgRDAE0AWQBLAAA/AFTFUKoqb//Z";

    private static string JpegProgram(string decode) =>
        "/DeviceCMYK setcolorspace 10 10 translate 80 80 scale << /ImageType 1 /Width 8 /Height 8 /BitsPerComponent 8 /ImageMatrix [8 0 0 -8 0 8] " +
        $"/Decode [{decode}] /DataSource currentfile /ASCIIHexDecode filter /DCTDecode filter >> image\n{Convert.ToHexString(Convert.FromBase64String(CmykJpeg))}>\n";

    [Fact]
    public void The_samples_of_a_cmyk_jpeg_mean_what_decode_says()
    {
        // PLRM 3.13.3 and 4.10.5: the filter gives the samples of the file; only Decode inverts them.
        Near((255, 0, 0), Pixel(Raster(JpegProgram("1 0 1 0 1 0 1 0")), 50, 50));
        Near((0, 0, 0), Pixel(Raster(JpegProgram("0 1 0 1 0 1 0 1")), 50, 50));
    }

    [Fact]
    public void An_image_finer_than_the_page_is_averaged()
    {
        // One black column in eight: single samples give white or black, never the gray of the area.
        var image = Raster("10 10 translate 80 80 scale 640 8 1 [640 0 0 8 0 0] {<7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F7F>} image");
        Near((223, 223, 223), Pixel(image, 50, 50));
        Near((223, 223, 223), Pixel(image, 53, 50));
    }

    [Theory]
    // PLRM 4.8.3. sRGB written as a CIE-based space gives the sRGB color back.
    [InlineData("1 0 0", 255, 0, 0)]
    [InlineData("0.5 0.5 0.5", 128, 128, 128)]
    [InlineData("0.2 0.6 0.4", 51, 153, 102)]
    public void A_cie_based_color_is_converted(string color, int r, int g, int b)
    {
        const string Space = "[/CIEBasedABC << /WhitePoint [0.9505 1 1.089] /MatrixLMN [0.4124 0.2126 0.0193 0.3576 0.7152 0.1192 0.1805 0.0722 0.9505] " +
            "/DecodeLMN [{dup 0.04045 le {12.92 div} {0.055 add 1.055 div 2.4 exp} ifelse} bind dup dup] >>] setcolorspace ";
        Near((r, g, b), Pixel(Raster(Space + color + " setcolor 10 10 80 80 rectfill"), 50, 50));
    }

    [Fact]
    public void Xyz_is_not_rgb()
    {
        // The space itself in CIE XYZ, no matrix: the white point is white, half of it a gray.
        const string Space = "[/CIEBasedABC << /WhitePoint [0.9505 1 1.089] /RangeABC [0 0.9505 0 1 0 1.089] /RangeLMN [0 0.9505 0 1 0 1.089] >>] setcolorspace ";
        Near((255, 255, 255), Pixel(Raster(Space + "0.9505 1 1.089 setcolor 10 10 80 80 rectfill"), 50, 50));
        Near((188, 188, 188), Pixel(Raster(Space + "0.47525 0.5 0.5445 setcolor 10 10 80 80 rectfill"), 50, 50));
    }

    // PLRM 4.8.3: CIEBasedDEF and CIEBasedDEFG look their components up in a table of A, B and C.
    private const string SrgbOfTable = "/WhitePoint [0.9505 1 1.089] /MatrixLMN [0.4124 0.2126 0.0193 0.3576 0.7152 0.1192 0.1805 0.0722 0.9505] " +
        "/DecodeLMN [{dup 0.04045 le {12.92 div} {0.055 add 1.055 div 2.4 exp} ifelse} bind dup dup] ";

    [Theory]
    [InlineData("1 0 0", 0, 0, 255)]
    [InlineData("0.2 0.6 0.4", 153, 102, 51)]
    public void A_color_of_a_three_dimensional_table_is_looked_up(string color, int r, int g, int b)
    {
        // The table turns D, E, F into C, A, B.
        const string Space = "[/CIEBasedDEF << " + SrgbOfTable + "/Table [2 2 2 [<000000 00ff00 ff0000 ffff00> <0000ff 00ffff ff00ff ffffff>]] >>] setcolorspace ";
        Near((r, g, b), Pixel(Raster(Space + color + " setcolor 10 10 80 80 rectfill"), 50, 50));
        // The samples of an image are colors of the space too.
        Near((0, 0, 255), Pixel(Raster(Space + "10 10 translate 80 80 scale << /ImageType 1 /Width 1 /Height 1 /BitsPerComponent 8 /ImageMatrix [1 0 0 1 0 0] " +
            "/Decode [0 1 0 1 0 1] /DataSource <ff0000> >> image"), 50, 50));
    }

    [Theory]
    [InlineData("20 0 40 50", 102, 128, 77)]
    [InlineData("0 0 0 100", 0, 0, 0)]
    [InlineData("0 0 0 0", 255, 255, 255)]
    [InlineData("0 100 0 0", 255, 0, 255)]
    public void A_color_of_a_four_dimensional_table_is_looked_up(string color, int r, int g, int b)
    {
        // Ink in percent; the strings hold the yellow and black of one cyan and one magenta.
        const string Space = "[/CIEBasedDEFG << " + SrgbOfTable + "/RangeDEFG [0 100 0 100 0 100 0 100] /DecodeDEFG [{100 div} bind dup dup dup] /Table [2 2 2 2 [" +
            "[<ffffff 000000 ffff00 000000> <ff00ff 000000 ff0000 000000>] [<00ffff 000000 00ff00 000000> <0000ff 000000 000000 000000>]]] >>] setcolorspace ";
        Near((r, g, b), Pixel(Raster(Space + color + " setcolor 10 10 80 80 rectfill"), 50, 50));
    }

    [Theory]
    [InlineData("[2 2 2 [<00> <00>]]")]
    [InlineData("[2 2 2 [<000000 00ff00 ff0000 ffff00>]]")]
    [InlineData("[0 2 2 []]")]
    [InlineData("[2 2 9999999999 [<00> <00>]]")]
    [InlineData("7")]
    public void A_damaged_table_leaves_the_components_as_they_are(string table) =>
        Near((255, 0, 0), Pixel(Raster("[/CIEBasedDEF << " + SrgbOfTable + "/Table " + table + " >>] setcolorspace 1 0 0 setcolor 10 10 80 80 rectfill"), 50, 50));

    [Fact]
    public void Four_components_nothing_converts_are_ink() =>
        Near((0, 255, 255), Pixel(Raster("[/CIEBasedDEFG << >>] setcolorspace 1 0 0 0 setcolor 10 10 80 80 rectfill"), 50, 50));

    [Fact]
    public void Pieces_of_a_line_are_written_as_one_text_operator()
    {
        // Text shown piece by piece with its own spacing, the way most drivers write it.
        string pdf = Pdf(FontDictionaryTests.BoxFont("Box", "A") + "/Box 10 selectfont 50 50 moveto (A) show 1.3 0 rmoveto (A) show 1.3 0 rmoveto (A) show");
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(pdf, @"\bTm\b"));
        Assert.Matches(@"-130", pdf);
    }

    [Fact]
    public void Colorant_names_are_written_as_pdf_names()
    {
        string pdf = Pdf("[/Separation (My Ink#1) /DeviceCMYK {0 exch 0 0}] setcolorspace 1 setcolor 10 10 50 50 rectfill");
        Assert.Contains("/My#20Ink#231", pdf, StringComparison.Ordinal);
    }

    [Fact]
    public void A_pattern_drawn_with_a_pattern_names_it_in_its_resources()
    {
        string pdf = Pdf(
            "/In << /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 4 4] /XStep 4 /YStep 4 /PaintProc {pop 1 0 0 setrgbcolor 0 0 2 2 rectfill} >> matrix makepattern def " +
            "/Out << /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 40 40] /XStep 40 /YStep 40 /PaintProc {pop In setpattern 0 0 20 20 rectfill} >> matrix makepattern def " +
            "Out setpattern 0 0 200 200 rectfill");
        Assert.Matches(@"/PatternType 1[^>]*(<<[^>]*>>[^>]*)*/Resources\s*<<.*?/Pattern\s*<<", pdf.ReplaceLineEndings(" "));
    }

    [Fact]
    public void A_pattern_made_while_another_is_drawn_is_not_mistaken_for_it()
    {
        string pdf = Pdf(
            "/In << /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 4 4] /XStep 4 /YStep 4 /PaintProc {pop 1 0 0 setrgbcolor 0 0 2 2 rectfill} >> def " +
            "<< /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 40 40] /XStep 40 /YStep 40 /PaintProc {pop In matrix makepattern setpattern 0 0 20 20 rectfill} >> matrix makepattern " +
            "setpattern 0 0 200 200 rectfill");
        // A cell that names itself has no end; PDFium hangs on it.
        var cells = System.Text.RegularExpressions.Regex.Matches(pdf, @"(\d+) 0 obj\s*<<\s*/Type /Pattern.*?endobj", System.Text.RegularExpressions.RegexOptions.Singleline);
        Assert.Equal(2, cells.Count);
        Assert.All(cells, c => Assert.DoesNotMatch(@"/P\d+ " + c.Groups[1].Value + " 0 R", c.Value));
    }

    [Fact]
    public void A_bitmap_drawn_twice_is_written_once()
    {
        string pdf = Pdf("/g {gsave translate 8 8 true [1 0 0 1 0 0] {<0102030405060708>} imagemask grestore} def 10 10 g 50 10 g " +
            "8 8 false [1 0 0 1 0 0] {<0102030405060708>} imagemask");
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(pdf, "/Subtype /Image").Count);
        Assert.Equal(3, System.Text.RegularExpressions.Regex.Matches(pdf, @"/Im\d+ Do").Count);
    }

    private const string Uel = "\x1b%-12345X";

    [Fact]
    public void Every_job_of_a_print_file_is_converted()
    {
        const string Job = "@PJL JOB\r\n@PJL ENTER LANGUAGE=POSTSCRIPT\r\n%!PS\n/x where {pop 500} {100} ifelse /x 1 def 100 moveto 10 0 rlineto stroke showpage\n";
        var document = Program(Uel + Job + Uel + Job + Uel, "");
        // Each job starts in a printer nothing was defined in.
        string pdf = Encoding.Latin1.GetString(PsConverter.ToPdf(document, new PdfSaveOptions { NoCompression = true }, Token));
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(pdf, @"/Type\s*/Page\b").Count);
        Assert.DoesNotContain("500 100 m", pdf, StringComparison.Ordinal);
    }

    [Theory]
    // Spoolers strip the escape sequence and leave the lines, and editors add a byte order mark.
    [InlineData("@PJL JOB\r\n@PJL ENTER LANGUAGE=POSTSCRIPT\r\n%!PS\n")]
    [InlineData("\u00EF\u00BB\u00BF%!PS\n")]
    public void What_precedes_the_program_is_not_run(string head)
    {
        string pdf = Encoding.Latin1.GetString(PsConverter.ToPdf(Program("0.2 setgray 10 10 20 20 rectfill showpage", head), new PdfSaveOptions { NoCompression = true }, Token));
        Assert.Contains("0.2 g", pdf, StringComparison.Ordinal);
    }

    [Fact]
    public void A_character_range_ends_with_the_characters()
    {
        // A cmap subtable of format 12 declaring one group for every 32-bit number, then a good one.
        byte[] table = [0, 12, 0, 0, 0, 0, 0, 40, 0, 0, 0, 0, 0, 0, 0, 2, 0, 0, 0, 65, 0xFF, 0xFF, 0xFF, 0xFF, 0, 0, 0xFF, 0xF0, 0, 1, 0xF6, 0, 0, 1, 0xF6, 1, 0, 0, 0, 7];
        var map = XRay.PS.Fonts.TtfMetrics.CmapFormat12(table, 0);
        Assert.Equal(18, map.Count);
        Assert.Equal(8, map[0x1F601]);
    }

    [Fact]
    public void Characters_past_the_first_plane_have_their_text()
    {
        Assert.Contains("<0001> <D83DDE00>", XRay.PS.Pdf.PdfEmbeddedFont.BuildToUnicode(new Dictionary<int, int> { [1] = 0x1F600, [0x100] = 65 }), StringComparison.Ordinal);
    }

    // ---- XPS -------------------------------------------------------------------------------

    private const string Ns = "http://schemas.microsoft.com/xps/2005/06";

    private static DecodedImage Page(string content, params (string, byte[])[] parts) =>
        DecodedImage.Open(XpsDocument.FromBytes(XpsTests.Package(
            $"<FixedPage xmlns=\"{Ns}\" xmlns:mc=\"http://schemas.openxmlformats.org/markup-compatibility/2006\" xmlns:v=\"urn:unknown\" Width=\"96\" Height=\"96\">{content}</FixedPage>",
            parts), Token).ToImage(new ImageSaveOptions(ImageFormat.Png, 96), null, Token))!;

    private const string Whole = "M 0,0 L 96,0 L 96,96 L 0,96 Z";

    [Fact]
    public void The_alpha_of_a_color_counts_once()
    {
        // ECMA-388 15.1.2: half transparent red over white is (255, 127, 127).
        Near((255, 127, 127), Pixel(Page($"<Path Data=\"{Whole}\" Fill=\"#80FF0000\" />"), 48, 48));
        Near((255, 127, 127), Pixel(Page($"<Path Data=\"{Whole}\"><Path.Fill><SolidColorBrush Color=\"#80FF0000\" /></Path.Fill></Path>"), 48, 48));
        // The PDF names the color as it is and leaves the alpha to the graphics state.
        string pdf = Encoding.Latin1.GetString(XpsDocument.FromBytes(XpsTests.Package($"<FixedPage xmlns=\"{Ns}\" Width=\"96\" Height=\"96\"><Path Data=\"{Whole}\" Fill=\"#80FF0000\" /></FixedPage>"), Token)
            .ToPdf(new PdfSaveOptions { NoCompression = true }, null, Token));
        Assert.Contains("1 0 0 rg", pdf, StringComparison.Ordinal);
    }

    [Theory]
    // ECMA-388 14.1 and 14.2: on a path, the canvas around it and the brush.
    [InlineData("<Path Opacity=\"0.5\" Data=\"{0}\" Fill=\"#FF0000\" />")]
    [InlineData("<Canvas Opacity=\"0.5\"><Path Data=\"{0}\" Fill=\"#FF0000\" /></Canvas>")]
    [InlineData("<Path Data=\"{0}\"><Path.Fill><SolidColorBrush Color=\"#FF0000\" Opacity=\"0.5\" /></Path.Fill></Path>")]
    public void Opacity_counts_wherever_it_stands(string content) =>
        Near((255, 127, 127), Pixel(Page(content.Replace("{0}", Whole)), 48, 48));

    [Theory]
    // ECMA-388 11.2.3: horizontal and vertical lines, absolute and relative.
    [InlineData("M 0,0 H 48 V 96 H 0 Z")]
    [InlineData("M 0,0 h 48 v 96 h -48 z")]
    public void Paths_have_horizontal_and_vertical_lines(string data)
    {
        var image = Page($"<Path Data=\"{data}\" Fill=\"#FF0000\" />");
        Near((255, 0, 0), Pixel(image, 24, 24));
        Near((255, 0, 0), Pixel(image, 24, 72));
        Near((255, 255, 255), Pixel(image, 72, 48));
    }

    [Fact]
    public void Alternate_content_shows_the_choice_a_reader_understands()
    {
        string Red = $"<Path Data=\"{Whole}\" Fill=\"#FF0000\" />", Blue = $"<Path Data=\"{Whole}\" Fill=\"#0000FF\" />";
        Near((0, 0, 255), Pixel(Page($"<mc:AlternateContent><mc:Choice Requires=\"v\">{Red}</mc:Choice><mc:Fallback>{Blue}</mc:Fallback></mc:AlternateContent>"), 48, 48));
    }

    [Theory]
    [InlineData("<Canvas><Canvas.Clip>{0}</Canvas.Clip><Path Data=\"{1}\" Fill=\"#FF0000\" /></Canvas>")]
    [InlineData("<Path Data=\"{1}\" Fill=\"#FF0000\"><Path.Clip>{0}</Path.Clip></Path>")]
    public void A_clip_may_be_an_element(string content)
    {
        var image = Page(content.Replace("{0}", "<PathGeometry Figures=\"M 0,0 L 48,0 L 48,96 L 0,96 Z\" />").Replace("{1}", Whole));
        Near((255, 0, 0), Pixel(image, 24, 48));
        Near((255, 255, 255), Pixel(image, 72, 48));
    }

    [Fact]
    public void Cropping_an_image_keeps_its_transparency()
    {
        byte[] png = RasterEncoders.EncodePng(RasterSurface.Create(8, 8, (255, 0, 0, 128)));
        var image = Page($"<Path Data=\"{Whole}\"><Path.Fill><ImageBrush ImageSource=\"/Documents/1/Resources/Images/half.png\" Viewbox=\"2,2,4,4\" ViewboxUnits=\"Absolute\" " +
            "Viewport=\"0,0,96,96\" ViewportUnits=\"Absolute\" TileMode=\"None\" /></Path.Fill></Path>", ("Documents/1/Resources/Images/half.png", png));
        Near((255, 127, 127), Pixel(image, 48, 48));
    }

    private const string Half = "/Documents/1/Resources/Images/half.png";

    [Fact]
    public void An_image_is_seen_through_its_opacity_mask()
    {
        // ECMA-388 14.5. The mask is a picture itself, which has no one opacity.
        string Brush(string source) => $"<ImageBrush ImageSource=\"{source}\" Viewbox=\"0,0,8,8\" ViewboxUnits=\"Absolute\" Viewport=\"0,0,96,96\" ViewportUnits=\"Absolute\" TileMode=\"None\" />";
        var mask = RasterSurface.Create(8, 8, (0, 0, 0, 0));
        for (int y = 0; y < 8; y++)
        {
            for (int x = 0; x < 4; x++)
                mask.SetPixel(x, y, new Rgba(0, 0, 0, 255));
        }
        var image = Page($"<Path Data=\"{Whole}\"><Path.OpacityMask>{Brush(Half)}</Path.OpacityMask><Path.Fill>{Brush(Half.Replace("half", "red"))}</Path.Fill></Path>",
            (Half[1..], RasterEncoders.EncodePng(mask)), (Half[1..].Replace("half", "red"), RasterEncoders.EncodePng(RasterSurface.Create(8, 8, (255, 0, 0, 255)))));
        Near((255, 0, 0), Pixel(image, 20, 48));
        Near((255, 255, 255), Pixel(image, 76, 48));
    }

    [Fact]
    public void A_gradient_and_a_mask_have_a_transform_of_their_own()
    {
        // ECMA-388 13.4 and 13.1.4: red to blue over the first unit, stretched over the page.
        const string gradient = "<LinearGradientBrush MappingMode=\"Absolute\" StartPoint=\"0,0\" EndPoint=\"1,0\" Transform=\"96,0,0,96,0,0\"><LinearGradientBrush.GradientStops>" +
            "<GradientStop Color=\"{0}\" Offset=\"0\" /><GradientStop Color=\"{1}\" Offset=\"1\" /></LinearGradientBrush.GradientStops></LinearGradientBrush>";
        var painted = Page($"<Path Data=\"{Whole}\"><Path.Fill>{gradient.Replace("{0}", "#FF0000").Replace("{1}", "#0000FF")}</Path.Fill></Path>");
        Near((128, 0, 128), Pixel(painted, 48, 48));
        var masked = Page($"<Path Data=\"{Whole}\" Fill=\"#FF0000\"><Path.OpacityMask>{gradient.Replace("{0}", "#FF000000").Replace("{1}", "#00000000")}</Path.OpacityMask></Path>");
        Near((255, 128, 128), Pixel(masked, 48, 48));
    }

    [Theory]
    // PLRM 4.9.3: axial and radial, extended or not, in any color space.
    [InlineData("/ShadingType 2 /ColorSpace /DeviceRGB /Coords [0 0 100 0] /Function <</FunctionType 2 /Domain [0 1] /C0 [1 0 0] /C1 [0 0 1] /N 1>>", 50, 128, 0, 128)]
    [InlineData("/ShadingType 2 /ColorSpace /DeviceGray /Coords [0 0 100 0] /Function <</FunctionType 2 /Domain [0 1] /C0 [0] /C1 [1] /N 1>>", 25, 64, 64, 64)]
    [InlineData("/ShadingType 2 /ColorSpace /DeviceRGB /Coords [0 0 40 0] /Function <</FunctionType 2 /Domain [0 1] /C0 [1 0 0] /C1 [0 0 1] /N 1>>", 70, 255, 255, 255)]
    [InlineData("/ShadingType 2 /ColorSpace /DeviceRGB /Coords [0 0 40 0] /Extend [true true] /Function <</FunctionType 2 /Domain [0 1] /C0 [1 0 0] /C1 [0 0 1] /N 1>>", 70, 0, 0, 255)]
    [InlineData("/ShadingType 3 /ColorSpace /DeviceRGB /Coords [50 50 0 50 50 40] /Function <</FunctionType 2 /Domain [0 1] /C0 [1 0 0] /C1 [0 0 1] /N 1>>", 70, 124, 0, 130)]
    // One function for each component.
    [InlineData("/ShadingType 2 /ColorSpace /DeviceRGB /Coords [0 0 100 0] /Function [" + Up + Down + Up + "]", 25, 64, 191, 64)]
    [InlineData("/ShadingType 3 /ColorSpace /DeviceRGB /Coords [50 50 0 50 50 40] /Function [" + Up + Down + Down + "]", 70, 130, 124, 124)]
    [InlineData("/ShadingType 2 /ColorSpace /DeviceGray /Coords [0 0 100 0] /Function [" + Up + "]", 25, 64, 64, 64)]
    [InlineData("/ShadingType 2 /ColorSpace /DeviceCMYK /Coords [0 0 100 0] /Function [" + Up + None + None + None + "]", 25, 191, 255, 255)]
    [InlineData("/ShadingType 2 /ColorSpace [/Separation (Ink) /DeviceCMYK {0 0 0}] /Coords [0 0 100 0] /Function [" + Up + "]", 25, 191, 255, 255)]
    public void Shadings_are_drawn_in_an_image(string shading, int x, int r, int g, int b) =>
        Near((r, g, b), Pixel(Raster($"<< {shading} >> shfill"), x, 50));

    [Fact]
    public void A_mask_drawn_in_a_small_box_has_its_shape()
    {
        var image = Page($"<Path Data=\"{Whole}\" Fill=\"#FF0000\"><Path.OpacityMask><VisualBrush Viewbox=\"0,0,2,2\" ViewboxUnits=\"Absolute\" Viewport=\"0,0,96,96\" ViewportUnits=\"Absolute\" TileMode=\"None\">" +
            "<VisualBrush.Visual><Path Data=\"M 0,0 L 1,0 L 1,2 L 0,2 Z\" Fill=\"#000000\" /></VisualBrush.Visual></VisualBrush></Path.OpacityMask></Path>");
        Near((255, 0, 0), Pixel(image, 20, 48));
        Near((255, 255, 255), Pixel(image, 76, 48));
    }

    [Fact]
    public void A_visual_brush_that_is_not_tiled_is_drawn_on_the_page()
    {
        string content = "<Path Data=\"M 0,0 L 48,0 L 48,96 L 0,96 Z\" Opacity=\"0.5\"><Path.Fill><VisualBrush Viewbox=\"0,0,10,10\" ViewboxUnits=\"Absolute\" Viewport=\"0,0,96,96\" ViewportUnits=\"Absolute\" TileMode=\"None\">" +
            "<VisualBrush.Visual><Path Data=\"M 0,0 L 10,0 L 10,5 L 0,5 Z\" Fill=\"#FF0000\" /></VisualBrush.Visual></VisualBrush></Path.Fill></Path>";
        var image = Page(content);
        Near((255, 127, 127), Pixel(image, 24, 72));
        Near((255, 255, 255), Pixel(image, 24, 24));
        Near((255, 255, 255), Pixel(image, 72, 72));
        string pdf = Encoding.Latin1.GetString(XpsDocument.FromBytes(XpsTests.Package($"<FixedPage xmlns=\"{Ns}\" Width=\"96\" Height=\"96\">{content}</FixedPage>"), Token)
            .ToPdf(new PdfSaveOptions { NoCompression = true }, null, Token));
        Assert.DoesNotContain("/PatternType", pdf, StringComparison.Ordinal);
    }

    private const string Up = "<</FunctionType 2 /Domain [0 1] /C0 [0] /C1 [1] /N 1>> ";
    private const string Down = "<</FunctionType 2 /Domain [0 1] /C0 [1] /C1 [0] /N 1>> ";
    private const string None = "<</FunctionType 2 /Domain [0 1] /C0 [0] /C1 [0] /N 1>> ";

    [Theory]
    // PLRM 4.9.3: a shading has one function, or an array with one for each color component.
    [InlineData("<< SHADING >> shfill")]
    [InlineData("<< /PatternType 2 /Shading << SHADING >> >> matrix makepattern setpattern 0 0 90 90 rectfill")]
    [InlineData("<< /PatternType 2 /Shading << SHADING >> >> matrix makepattern setpattern 5 setlinewidth 10 10 moveto 90 90 lineto stroke")]
    public void The_functions_of_a_shading_are_an_array_in_the_pdf(string program)
    {
        string pdf = Pdf(program.Replace("SHADING", $"/ShadingType 2 /ColorSpace /DeviceRGB /Coords [0 0 90 0] /Function [{Up}{Down}{Up}]", StringComparison.Ordinal));
        var refs = System.Text.RegularExpressions.Regex.Match(pdf, @"/Function \[(\d+) 0 R (\d+) 0 R (\d+) 0 R\]");
        Assert.True(refs.Success);
        // The first and the last are the same function and so the same object.
        Assert.Equal(refs.Groups[1].Value, refs.Groups[3].Value);
        Assert.Matches($@"\n{refs.Groups[1].Value} 0 obj\s*<<\s*/FunctionType 2[^>]*/C0 \[0\]\s*/C1 \[1\]", pdf);
        Assert.Matches($@"\n{refs.Groups[2].Value} 0 obj\s*<<\s*/FunctionType 2[^>]*/C0 \[1\]\s*/C1 \[0\]", pdf);
    }

    [Theory]
    [InlineData("/DeviceRGB", "[]", "rangecheck")]
    [InlineData("/DeviceRGB", "[" + Up + Up + "]", "rangecheck")]
    [InlineData("/DeviceRGB", "[" + Up + Up + Up + Up + "]", "rangecheck")]
    [InlineData("/DeviceGray", "[<</FunctionType 2 /Domain [0 1] /C0 [0 1] /C1 [1 0] /N 1>>]", "rangecheck")]
    [InlineData("/DeviceGray", "[<</FunctionType 2 /Domain [0 1] /Range [0 1] /C0 [0 1] /C1 [1 0] /N 1>>]", "rangecheck")]
    [InlineData("/DeviceGray", "[[" + Up + "]]", "typecheck")]
    [InlineData("/DeviceGray", "[1]", "typecheck")]
    [InlineData("/DeviceGray", "(text)", "typecheck")]
    [InlineData("[/Indexed /DeviceRGB 1 <000000FFFFFF>]", "[" + Up + "]", "typecheck")]
    [InlineData("[/Pattern]", "[]", "rangecheck")]
    public void An_array_of_functions_that_does_not_fit_the_color_space_is_refused(string space, string function, string error)
    {
        var refused = Assert.ThrowsAny<PsError>(() => Pdf($"<< /ShadingType 2 /ColorSpace {space} /Coords [0 0 90 0] /Function {function} >> shfill"));
        Assert.StartsWith(error, refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    // A PDF keeps the inks: the colors of DeviceCMYK, and of the spaces that stand on it.
    [InlineData("0.1 0.2 0.3 0.4 setcmykcolor 10 10 50 50 rectfill", "0.1 0.2 0.3 0.4 k")]
    [InlineData("0 0 0 1 setcmykcolor 5 setlinewidth 10 10 moveto 50 60 lineto stroke", "0 0 0 1 K")]
    [InlineData("0 0 0 1 setcmykcolor 1 setlinewidth 10 10 moveto 50 10 lineto stroke", "0 0 0 1 k")]
    [InlineData("0 1 0 0.5 setcmykcolor /Helvetica findfont 20 scalefont setfont 10 10 moveto (A) show", "0 1 0 0.5 k")]
    [InlineData("0 1 0 0.5 setcmykcolor 10 10 translate 8 8 scale 8 8 true [8 0 0 8 0 0] {<AA55AA55AA55AA55>} imagemask", "0 1 0 0.5 k")]
    [InlineData("/DeviceCMYK setcolorspace 0 0.25 2 -1 setcolor 10 10 50 50 rectfill", "0 0.25 1 0 k")]
    [InlineData("[/Separation (Ink) /DeviceCMYK {0 exch 0 0}] setcolorspace 0.5 setcolor 10 10 50 50 rectfill", "0 0.5 0 0 k")]
    [InlineData("[/DeviceN [(Ink)] /DeviceCMYK {0 exch 0 0}] setcolorspace 0.5 setcolor 10 10 50 50 rectfill", "0 0.5 0 0 k")]
    [InlineData("[/Indexed /DeviceCMYK 1 <00000000FF0000FF>] setcolorspace 1 setcolor 10 10 50 50 rectfill", "1 0 0 1 k")]
    [InlineData("<< /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 4 4] /XStep 4 /YStep 4 /PaintProc {pop 0 0 1 0.5 setcmykcolor 0 0 2 2 rectfill} >> matrix makepattern setpattern 0 0 90 90 rectfill",
        "0 0 1 0.5 k")]
    [InlineData("[/Pattern /DeviceCMYK] setcolorspace 0 1 0 0.5 << /PatternType 1 /PaintType 2 /TilingType 1 /BBox [0 0 4 4] /XStep 4 /YStep 4 /PaintProc {pop 0 0 2 2 rectfill} >> matrix makepattern setcolor " +
        "0 0 90 90 rectfill", "0 1 0 0.5 k")]
    public void Cmyk_colors_stay_cmyk_in_the_pdf(string program, string paint)
    {
        string pdf = Pdf(program);
        Assert.Contains("\n" + paint + "\n", pdf, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"\d (rg|RG)\n", pdf);
    }

    [Fact]
    public void Cmyk_colors_are_converted_in_an_image() =>
        Near((153, 102, 51), Pixel(Raster("0.2 0.4 0.6 0.2 setcmykcolor 0 0 100 100 rectfill"), 50, 50));
}
