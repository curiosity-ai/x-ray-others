using System.Text;
using System.Xml.Linq;

namespace XRay.Cgm.Tests;

internal static class TestFiles
{
    public static readonly XNamespace Svg = "http://www.w3.org/2000/svg";

    private static readonly string Root = Path.Combine(AppContext.BaseDirectory, "dataset");

    public static TheoryData<string> All() =>
        [.. Directory.EnumerateFiles(Root, "*.cgm", SearchOption.AllDirectories).Select(f => Path.GetFileNameWithoutExtension(f)).Order(StringComparer.Ordinal)];

    public static byte[] Bytes(string name) => File.ReadAllBytes(Directory.EnumerateFiles(Root, name + ".cgm", SearchOption.AllDirectories).Single());

    public static CgmDocument Load(string name) => CgmDocument.Load(Bytes(name), cancellationToken: TestContext.Current.CancellationToken);

    /// <summary>A clear-text metafile of one picture, 1000 x 1000.</summary>
    public static string ClearText(string body, string descriptor = "", string picture = "") =>
        $"BEGMF 'test'; MFVERSION 4; MFELEMLIST 'DRAWINGPLUS'; {descriptor} BEGPIC 'picture'; {picture} VDCEXT (0,0) (1000,1000); BEGPICBODY; {body} ENDPIC; ENDMF;";

    public static CgmDocument Parse(string clearText) => CgmDocument.Load(Encoding.Latin1.GetBytes(clearText), cancellationToken: TestContext.Current.CancellationToken);

    public static CgmDocument Draw(string body, string descriptor = "", string picture = "") => Parse(ClearText(body, descriptor, picture));

    public static XElement ToXml(CgmDocument document, CgmSvgOptions? options = null) => XElement.Parse(document.Pictures[0].ToSvg(options, TestContext.Current.CancellationToken));

    /// <summary>The visible elements of a drawing, without the background.</summary>
    public static List<XElement> Shapes(string body, string descriptor = "", string picture = "", CgmSvgOptions? options = null)
    {
        var document = Draw(body, descriptor, picture);
        Assert.Empty(document.Warnings);
        return [.. ToXml(document, options).Elements().Where(e => e.Name != Svg + "title" && e.Name != Svg + "defs").Skip(options?.IncludeBackground == false ? 0 : 1)];
    }
}
