// The operators, checked against the PostScript Language Reference (third edition). Each case is
// a program and what it leaves on the operand stack, written the way == writes it. The expected
// values were derived from the reference, and every program of the theories was also run through
// Ghostscript with the same result, apart from the default matrix of its device and its 64-bit
// integers.

using System.Globalization;
using System.Text;
using XRay.PS.Fonts;
using XRay.PS.Imaging;
using XRay.PS.PostScript;
using XRay.PS.Rendering;

namespace XRay.PS.Tests;

public class LanguageTests
{
    internal static (PsExecutionContext Ctx, RenderDocument Model) Execute(string program, PsInterpreterLimits? limits = null)
    {
        var builder = new RenderModelBuilder();
        builder.SetDefaultPageSize(612, 792);
        var registry = new OperatorRegistry();
        var fonts = new FontResolver();
        var images = new PsImageStore();
        BaseOperators.Register(registry);
        GraphicsOperators.Register(registry, builder);
        ColorOperators.Register(registry, builder);
        TextOperators.Register(registry, builder, fonts);
        ImageOperators.Register(registry, builder, images);
        ExtraOperators.Register(registry, builder);
        var ctx = PsPipeline.CreateDefaultContext(fonts, images);
        ctx.DefaultPageSize = (612, 792);
        ctx.Limits = limits ?? ctx.Limits;
        new PsInterpreter(registry).Execute(Encoding.Latin1.GetBytes(program), ctx);
        return (ctx, builder.Document());
    }

    private static string Write(object? value) => value switch
    {
        null => "null",
        bool b => b ? "true" : "false",
        double d => (Math.Round(d, 3) + 0.0).ToString("0.0##", CultureInfo.InvariantCulture),
        PsString s => $"({s.Text})",
        PsArray a => $"[{string.Join(" ", a.Items.Select(Write))}]",
        PsProcedure p => $"{{{string.Join(" ", p.Items.Select(Write))}}}",
        PsName n => n.Literal ? "/" + n.Value : n.Value,
        string s => "/" + s,
        PsMark => "-mark-",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.GetType().Name,
    };

    internal static void Leaves(string program, string expected) =>
        Assert.Equal(expected, string.Join(" ", Execute(program).Ctx.OperandStack.Items.Select(Write)));

    [Theory]
    // 3.6: a file is executed where it is read, so currentfile reads on after the token.
    [InlineData("currentfile 3 string readstring abcpop /x 1 def x", "(abc) 1")]
    [InlineData("currentfile 20 string readline\nfirst line\npop 7", "(first line) 7")]
    [InlineData("currentfile token 42 7", "42 true 7")]
    [InlineData("/s 4 string def currentfile s readhexstring 01 02\n41 4243 pop exch pop (rest)", "true (rest)")]
    [InlineData("(1 2 add 9) cvx exec", "3 9")]
    [InlineData("/f (3 4 mul) 0 () /SubFileDecode filter def f cvx exec", "12")]
    // 3.13: filters over the program and over each other.
    [InlineData("currentfile /ASCIIHexDecode filter 5 string readstring 48656c6c6f>\npop", "(Hello)")]
    [InlineData("currentfile 0 (END) /SubFileDecode filter 20 string readstring one two END pop 3", "(one two ) 3")]
    [InlineData("/f currentfile 0 (END) /SubFileDecode filter /ReusableStreamDecode filter\nxyzEND def f 3 string readstring pop f 0 setfileposition f 2 string readstring pop", "(xyz) (xy)")]
    public void Files_are_read_where_the_program_stands(string program, string expected) => Leaves(program, expected);

    [Theory]
    // 3.3.4 and 8: composite objects share their value.
    [InlineData("/s (abcdef) def s 2 3 getinterval 0 (X) putinterval s", "(abXdef)")]
    [InlineData("/a [1 2 3 4] def a 1 2 getinterval 0 9 put a", "[1 9 3 4]")]
    [InlineData("(ab=cd) (=) search", "(cd) (=) (ab) true")]
    [InlineData("(abc) (ab) anchorsearch", "(c) (ab) true")]
    [InlineData("12 10 string cvs length 255 16 10 string cvrs", "2 (FF)")]
    [InlineData("(abc) (abd) lt (abc) (abc) ge (b) (a) gt", "true true true")]
    // 3.3.1, 3.3.2: integers and reals.
    [InlineData("16#FF 2#1010 8#17", "255 10 15")]
    [InlineData("7 2 idiv -7 2 idiv -5 3 mod", "3 -3 -2")]
    [InlineData("6 2 div -4.8 cvi 3.5 round -6.5 round", "3.0 -4 4.0 -6.0")]
    [InlineData("2147483647 1 add", "2147483648.0")]
    [InlineData("7 3 bitshift 142 -3 bitshift 99 1 and true false xor", "56 17 1 true")]
    // 3.3.10 and 3.7: dictionaries.
    [InlineData("/d 5 dict def d maxlength d length", "5 0")]
    [InlineData("3 dict begin /add {pop pop 5} def 1 2 add end 1 2 add", "5 3")]
    [InlineData("globaldict /gx 5 put gx", "5")]
    [InlineData("<< /a 1 /b 2 >> dup length exch /b get", "2 2")]
    [InlineData("/d 2 dict def d (key) 3 put d /key get", "3")]
    // 3.7.3: restore undoes stores in local VM.
    [InlineData("/x 1 def save /x 2 def restore x", "1")]
    [InlineData("/a [1 2] def save a 0 7 put restore a", "[1 2]")]
    [InlineData("/s (ab) def save s 0 65 put restore s", "(Ab)")]
    // Control.
    [InlineData("0 1 0.25 2 {add} for", "7.5")]
    [InlineData("{1 {2 exit 3} loop 4 stop 5} stopped", "1 2 4 true")]
    [InlineData("{1 0 div} stopped $error /errorname get", "1 0 true /undefinedresult")]
    [InlineData("{/nosuch load} stopped $error /errorname get", "/nosuch true /undefined")]
    [InlineData("{pop} stopped $error /errorname get", "true /stackunderflow")]
    [InlineData("{1 (a) add} stopped $error /errorname get", "1 (a) true /typecheck")]
    [InlineData("[1 2 3] {dup mul} forall", "1 4 9")]
    [InlineData("1 2 3 4 5 3 -1 roll 2 copy", "1 2 4 5 3 5 3")]
    [InlineData("/p {1 //true} def /p load length", "2")]
    public void Objects_and_operators_follow_the_reference(string program, string expected) => Leaves(program, expected);

    [Theory]
    // 8, "matrix" forms: the coordinates pass through the operand matrix and the result matrix
    // is filled in; the current transformation is left alone.
    [InlineData("3 4 [2 0 0 2 10 20] transform", "16.0 28.0")]
    [InlineData("16 28 [2 0 0 2 10 20] itransform", "3.0 4.0")]
    [InlineData("3 4 [2 0 0 5 10 20] dtransform", "6.0 20.0")]
    [InlineData("6 20 [2 0 0 5 10 20] idtransform", "3.0 4.0")]
    [InlineData("5 6 matrix translate", "[1.0 0.0 0.0 1.0 5.0 6.0]")]
    [InlineData("2 3 matrix scale", "[2.0 0.0 0.0 3.0 0.0 0.0]")]
    [InlineData("90 matrix rotate", "[0.0 1.0 -1.0 0.0 0.0 0.0]")]
    [InlineData("2 3 matrix scale pop matrix currentmatrix", "[1.0 0.0 0.0 1.0 0.0 0.0]")]
    [InlineData("[1 0 0 1 5 5] [2 0 0 2 0 0] matrix concatmatrix", "[2.0 0.0 0.0 2.0 10.0 10.0]")]
    [InlineData("[2 0 0 4 2 4] matrix invertmatrix", "[0.5 0.0 0.0 0.25 -1.0 -1.0]")]
    public void Matrix_operands_are_used_instead_of_the_ctm(string program, string expected) => Leaves(program, expected);

    [Theory]
    [InlineData("10 20 moveto 5 5 rlineto currentpoint", "15.0 25.0")]
    [InlineData("2 2 scale 10 20 moveto 1 1 translate currentpoint", "9.0 19.0")]
    [InlineData("0 0 moveto 10 0 lineto 10 5 lineto pathbbox", "0.0 0.0 10.0 5.0")]
    [InlineData("2 3 scale 1 2 moveto 3 4 lineto {[ 3 1 roll ]} {[ 3 1 roll ]} {} {} pathforall", "[1.0 2.0] [3.0 4.0]")]
    [InlineData("5 setlinewidth gsave 9 setlinewidth grestore currentlinewidth", "5.0")]
    // 4.4.4: the clip path belongs to the graphics state.
    [InlineData("gsave 10 10 20 20 rectclip clippath pathbbox grestore", "10.0 10.0 30.0 30.0")]
    // showpage does the equivalent of initgraphics.
    [InlineData("7 setlinewidth 2 2 scale 5 5 moveto showpage currentlinewidth matrix currentmatrix {currentpoint} stopped", "1.0 [1.0 0.0 0.0 1.0 0.0 0.0] true")]
    // 6.1: the page device dictionary keeps what was set.
    [InlineData("<< /PageSize [300 400] >> setpagedevice currentpagedevice /PageSize get", "[300 400]")]
    public void Graphics_state_and_paths_follow_the_reference(string program, string expected) => Leaves(program, expected);

    [Theory]
    [InlineData("/DeviceGray setcolorspace currentgray", "0.0")]
    [InlineData("1 0 0 setrgbcolor currentcmykcolor", "0.0 1.0 1.0 0.0")]
    [InlineData("0.5 setgray currentrgbcolor", "0.5 0.5 0.5")]
    // 4.8.2: setcolorspace sets the initial colour, black for DeviceCMYK.
    [InlineData("1 setgray /DeviceCMYK setcolorspace currentcolor", "0.0 0.0 0.0 1.0")]
    [InlineData("[/Indexed /DeviceRGB 1 <FF000000FF00>] setcolorspace 1 setcolor currentcolorspace 0 get", "/Indexed")]
    public void Colour_operators_follow_the_reference(string program, string expected) => Leaves(program, expected);

    // ps-04: 4.9: the pattern matrix is concatenated with the CTM at makepattern.
    [Fact]
    public void Makepattern_uses_the_current_transformation()
    {
        var model = Execute("2 2 scale 10 10 translate << /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 5 5] /XStep 5 /YStep 5 "
            + "/PaintProc {pop 0 0 3 3 rectfill} >> matrix makepattern setpattern 0 0 50 50 rectfill").Model;
        var pattern = Assert.IsType<TilingPattern>(Assert.Single(model.Resources.Patterns.Values));
        Assert.Equal(new Matrix(2, 0, 0, 2, 20, 20), pattern.Matrix);
    }

    // ps-17: the second page starts from the initial graphics state.
    [Fact]
    public void Showpage_starts_the_next_page_afresh()
    {
        var model = Execute("0.5 0.5 scale 0 0 10 10 rectfill showpage 0 0 10 10 rectfill showpage").Model;
        double Right(int page) => ((PathCommand)model.Pages[page].Commands[0]).Path.Segments.SelectMany(s => s.Points).Max(p => p.X);
        Assert.Equal(5.0, Right(0), 6);
        Assert.Equal(10.0, Right(1), 6);
    }

    // ps-18: 4.5.1: a pen under a transformation that is not a similarity is an ellipse.
    [Fact]
    public void A_pen_under_an_unequal_scale_is_drawn_as_an_ellipse()
    {
        var model = Execute("10 1 scale 1 setlinewidth 5 0 moveto 5 100 lineto stroke").Model;
        var stroke = (PathCommand)model.Pages[0].Commands.Single();
        Assert.NotNull(stroke.Fill);
        var xs = stroke.Path.Segments.SelectMany(s => s.Points).Select(p => p.X).ToList();
        Assert.Equal(45.0, xs.Min(), 1);
        Assert.Equal(55.0, xs.Max(), 1);
    }

    // ps-01: image data behind a reusable stream over the program is data, not a program.
    [Fact]
    public void Image_data_in_a_reusable_stream_is_read_once_and_reused()
    {
        var model = Execute("/d currentfile /ASCIIHexDecode filter /ReusableStreamDecode filter\n00FF FF00>\ndef "
            + "/DeviceGray setcolorspace "
            + "2 { << /ImageType 1 /Width 2 /Height 2 /BitsPerComponent 8 /Decode [0 1] /ImageMatrix [2 0 0 2 0 0] /DataSource d >> image d 0 setfileposition } repeat").Model;
        Assert.Equal(2, model.Pages[0].Commands.OfType<ImageCommand>().Count());
    }

    // The amplifier: a suppressed error costs the failing object, not the rest of the page.
    [Fact]
    public void A_suppressed_error_costs_only_the_object_that_failed()
    {
        var doc = PsDocument.FromBytes("%!PS\n0 0 10 10 rectfill nosuchoperator 20 20 10 10 rectfill showpage"u8.ToArray(), TestContext.Current.CancellationToken);
        var warnings = new List<ConversionWarning>();
        var model = doc.BuildRenderModel(null, null, true, warnings, TestContext.Current.CancellationToken);
        Assert.Equal(2, Assert.Single(model.Pages).Commands.Count);
        Assert.Contains(warnings, w => w.Message.Contains("nosuchoperator", StringComparison.Ordinal));
        Assert.ThrowsAny<PsError>(() => doc.BuildRenderModel(null, null, false, null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void The_filters_a_program_applied_are_not_applied_to_an_image_again()
    {
        var model = Execute("/DeviceGray setcolorspace << /ImageType 1 /Width 2 /Height 2 /BitsPerComponent 8 /Decode [0 1] /ImageMatrix [2 0 0 -2 0 2] " +
            "/Filter /ASCIIHexDecode /DataSource currentfile /ASCIIHexDecode filter >> image\n00FF4142>\nshowpage").Model;
        Assert.Single(model.Pages[0].Commands.OfType<ImageCommand>());
    }

    [Fact]
    public void The_page_size_changes_until_something_is_painted()
    {
        // 6.1.1: a driver asks for one size, clips to it, and an embedded page asks for another.
        var pages = Execute("<</PageSize [612 792]>> setpagedevice 0 0 612 792 rectclip <</PageSize [595 842]>> setpagedevice 0 0 9 9 rectfill showpage").Model.Pages;
        Assert.Equal((595.0, 842.0), (pages[0].Width, pages[0].Height));
    }

    [Theory]
    // 4.6.2: a user path as operands and a string of operator codes.
    [InlineData("newpath [0 0 10 20 0 0 10 0 10 20] <00 01 03 03 0A> cvlit 2 array astore uappend pathbbox", "0.0 0.0 10.0 20.0")]
    // 7.4.2: a spot function is called for points inside the cell, never for its middle.
    [InlineData("60 0 {pop 1 exch div 0 mul} setscreen 7", "7")]
    // Appendix E.
    [InlineData("ISOLatin1Encoding dup 233 get exch 33 get", "/eacute /exclam")]
    [InlineData("StandardEncoding dup 225 get exch 46 get", "/AE /period")]
    public void Paths_screens_and_encodings_are_those_of_the_reference(string program, string expected) => Leaves(program, expected);
}
