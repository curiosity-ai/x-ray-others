using System.Text;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Rendering.Tests;

/// <summary>
/// The page group of a page without a <c>Group</c> entry (ISO 32000-2 §11.4.7), text knockout (§9.3.8) and alpha is shape
/// (§11.6.4.4) through the software rasterizer, observed as pixels. Pages are 612 x 792 at 72 DPI, so pixel (x, y) has its center at
/// user (x + 0.5, 791.5 − y). Expected values come from the formulas of §11.4.6 worked by hand.
/// </summary>
public sealed class TransparencyRenderingTests
{
    private const string States =
        "/ExtGState << /Half << /ca 0.5 >> /Shape << /ca 0.5 /AIS true >> /Difference << /BM /Difference >> /Screen << /BM /Screen >> "
        + "/NoKnockout << /TK false >> >>";

    private static readonly Rgba White = new(255, 255, 255, 255);

    [Fact]
    public void A_blend_mode_painted_straight_onto_a_page_without_a_group_does_not_see_the_page_s_white()
    {
        // §11.4.7: the page group is isolated, so its backdrop is transparent and the first object's blend function has nothing to
        // blend with (§11.3.6: Cr = Cs at αb = 0); the group's result then composites onto the white page with Normal. Blended with
        // the white instead, Difference of white would give black and Screen of red would give white.
        using Bitmap bitmap = Render("/Difference gs 1 1 1 rg 100 100 100 100 re f /Screen gs 1 0 0 rg 300 100 100 100 re f");

        Assert.Equal(White, bitmap.At(150, 641));
        Assert.Equal(new Rgba(255, 0, 0, 255), bitmap.At(350, 641));
    }

    [Fact]
    public void Inside_the_page_group_a_blend_mode_still_sees_what_the_page_painted_before()
    {
        // Difference of white over the group's own orange (1, 0.5, 0) inverts it: (0, 0.5, 1).
        using Bitmap bitmap = Render("1 0.5 0 rg 50 50 500 500 re f /Difference gs 1 1 1 rg 100 100 100 100 re f");

        AssertNear(new Rgba(0, 127, 255, 255), bitmap.At(150, 641));
        AssertNear(new Rgba(255, 128, 0, 255), bitmap.At(60, 641));
    }

    [Theory]
    [InlineData("", 128)]
    [InlineData("/NoKnockout gs ", 64)]
    public void Overlapping_glyphs_of_one_text_object_knock_one_another_out_unless_text_knockout_is_off(string state, int gray)
    {
        // TextSamples draws "I" as a rectangle; the second Td leaves the text position where it was, so the two glyphs coincide.
        // §9.3.8: with TK true (the default) the text object is a knockout group, so the second glyph replaces the first and the
        // black at ca 0.5 shows once, 0.5; with TK false the glyphs composite on one another, 0.25.
        string content = state + "/Half gs BT /F1 200 Tf 100 300 Td (I) Tj 0 0 Td (I) Tj ET";
        using PdfDocument document = PdfDocument.Open(TextSamples.Page(Encoding.ASCII.GetBytes(content), States));
        using var rasterizer = new SoftwareRasterizer();
        using Bitmap bitmap = rasterizer.Render(document.Pages[0]);

        Rgba darkest = Darkest(bitmap, 100, 300, 291, 491);
        AssertNear(new Rgba((byte)gray, (byte)gray, (byte)gray, 255), darkest);
    }

    [Theory]
    [InlineData("", 128)]
    [InlineData("/NoKnockout gs ", 64)]
    public void Overlapping_glyphs_painted_in_a_pattern_knock_one_another_out_unless_text_knockout_is_off(string state, int gray)
    {
        // Text in a Pattern colour (§8.7.3.1, §8.7.4.1) is still text: §9.3.8 makes its glyphs the elements of the text object's
        // knockout group like any others. A shading pattern that is black everywhere at ca 0.5 shows once, 0.5, with TK true; with
        // TK false the two coincident glyphs composite on one another, 0.25.
        string content = state + "/Half gs /Pattern cs /P0 scn BT /F1 200 Tf 100 300 Td (I) Tj 0 0 Td (I) Tj ET";
        string resources = States
            + " /Pattern << /P0 << /PatternType 2 /Shading << /ShadingType 2 /ColorSpace /DeviceGray /Coords [0 0 612 0] "
            + "/Function << /FunctionType 2 /Domain [0 1] /C0 [0] /C1 [0] /N 1 >> >> >> >>";
        using PdfDocument document = PdfDocument.Open(TextSamples.Page(Encoding.ASCII.GetBytes(content), resources));
        using var rasterizer = new SoftwareRasterizer();
        using Bitmap bitmap = rasterizer.Render(document.Pages[0]);

        AssertNear(new Rgba((byte)gray, (byte)gray, (byte)gray, 255), Darkest(bitmap, 100, 300, 291, 491));
    }

    [Fact]
    public void Glyphs_of_separate_text_objects_composite_on_one_another()
    {
        // The knockout is within a text object (§9.3.8): a second BT ... ET over the first takes a second coat.
        string content = "/Half gs BT /F1 200 Tf 100 300 Td (I) Tj ET BT /F1 200 Tf 100 300 Td (I) Tj ET";
        using PdfDocument document = PdfDocument.Open(TextSamples.Page(Encoding.ASCII.GetBytes(content), States));
        using var rasterizer = new SoftwareRasterizer();
        using Bitmap bitmap = rasterizer.Render(document.Pages[0]);

        AssertNear(new Rgba(64, 64, 64, 255), Darkest(bitmap, 100, 300, 291, 491));
    }

    [Theory]
    [InlineData("/Half", 128, 128, 255)]
    [InlineData("/Shape", 128, 0, 128)]
    public void In_a_knockout_group_an_alpha_constant_is_opacity_or_shape_as_alpha_is_shape_says(string state, int red, int green, int blue)
    {
        // An isolated knockout group: opaque red, then blue at ca 0.5 over half of it. §11.4.6 with α0 = 0:
        // as opacity (fs = 1, αs = 0.5) the blue replaces the red and leaves alpha 0.5, over the white page (0.5, 0.5, 1);
        // as shape (fs = 0.5, αs = 0.5) it replaces half of the red, C = 0.5·red + 0.5·blue at alpha 1, (0.5, 0, 0.5).
        string group = Form(
            "/Group << /S /Transparency /I true /K true >>",
            $"1 0 0 rg 100 100 200 200 re f {state} gs 0 0 1 rg 200 100 200 200 re f");
        using Bitmap bitmap = Render("/Fm0 Do", group);

        AssertNear(new Rgba((byte)red, (byte)green, (byte)blue, 255), bitmap.At(250, 591));

        // Where the blue lies on nothing both readings give blue at alpha 0.5; the red alone is untouched.
        AssertNear(new Rgba(128, 128, 255, 255), bitmap.At(350, 591));
        AssertNear(new Rgba(255, 0, 0, 255), bitmap.At(150, 591));
    }

    [Theory]
    [InlineData("/Half", 128, 128, 255)]
    [InlineData("/Shape", 128, 0, 128)]
    public void A_group_painted_in_a_knockout_group_takes_its_alpha_constant_as_opacity_or_shape(string state, int red, int green, int blue)
    {
        // The same as above with the blue square inside a group of its own: the alpha constant in effect at Do multiplies the
        // group's opacity or its shape (§11.6.4.4, §11.4.8).
        string outer = Form(
            "/Group << /S /Transparency /I true /K true >>",
            $"1 0 0 rg 100 100 200 200 re f {state} gs /Fm1 Do",
            States + " /XObject << /Fm1 6 0 R >>");
        string inner = Form("/Group << /S /Transparency /I true >>", "0 0 1 rg 200 100 200 200 re f");
        using Bitmap bitmap = Render("/Fm0 Do", outer, inner);

        AssertNear(new Rgba((byte)red, (byte)green, (byte)blue, 255), bitmap.At(250, 591));
        AssertNear(new Rgba(128, 128, 255, 255), bitmap.At(350, 591));
        AssertNear(new Rgba(255, 0, 0, 255), bitmap.At(150, 591));
    }

    [Fact]
    public void Outside_a_knockout_group_alpha_is_shape_gives_the_same_color_as_opacity()
    {
        // §11.3.7.2: the source alpha is the product of shape and opacity either way; only a knockout group tells them apart.
        using Bitmap bitmap = Render("1 0 0 rg 100 100 200 200 re f /Shape gs 0 0 1 rg 200 100 200 200 re f");

        AssertNear(new Rgba(128, 0, 128, 255), bitmap.At(250, 591));
        AssertNear(new Rgba(128, 128, 255, 255), bitmap.At(350, 591));
    }

    private static Rgba Darkest(Bitmap bitmap, int left, int right, int top, int bottom)
    {
        Rgba darkest = White;
        for (int y = top; y <= bottom; y++)
        {
            for (int x = left; x < right; x++)
            {
                Rgba pixel = bitmap.At(x, y);
                if (pixel.R < darkest.R)
                {
                    darkest = pixel;
                }
            }
        }

        return darkest;
    }

    private static void AssertNear(Rgba expected, Rgba actual, int tolerance = 1)
    {
        bool near = Math.Abs(expected.R - actual.R) <= tolerance
            && Math.Abs(expected.G - actual.G) <= tolerance
            && Math.Abs(expected.B - actual.B) <= tolerance
            && Math.Abs(expected.A - actual.A) <= tolerance;
        Assert.True(near, $"Expected {expected} within {tolerance}, got {actual}.");
    }

    private static string Form(string entries, string content, string resources = States) =>
        ContentSamples.Stream(content, $"/Type /XObject /Subtype /Form /BBox [0 0 612 792] {entries} /Resources << {resources} >>");

    private static Bitmap Render(string content, params string[] objects)
    {
        using PdfDocument document = PdfDocument.Open(
            ContentSamples.OnePage(Encoding.Latin1.GetBytes(content), States + " /XObject << /Fm0 5 0 R >>", objects));
        using var rasterizer = new SoftwareRasterizer();
        return rasterizer.Render(document.Pages[0]);
    }
}
