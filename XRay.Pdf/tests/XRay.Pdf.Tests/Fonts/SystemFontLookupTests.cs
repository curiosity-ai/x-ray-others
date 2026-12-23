using XRay.Pdf.Diagnostics;
using XRay.Pdf.Fonts;
using XRay.Pdf.Objects;
using XRay.Pdf.Security;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Fonts;

/// <summary>
/// The operating-system font resolver reads only the font files whose names point at the font asked for, and finds exactly what
/// reading every font file found before, checked against the machine's own fonts. ISO 32000-2 §9.6.2.2, §9.8; ADR 0009.
/// </summary>
public sealed class SystemFontLookupTests
{
    [Fact]
    public void Lookups_on_this_machine_find_what_reading_every_font_file_finds()
    {
        var resolver = new SystemFontResolver();
        List<FontQuery> queries =
        [
            .. Enum.GetValues<Standard14Font>().Select(font => new FontQuery(font.ToString()) { Standard14 = font }),
            .. new[] { "Arial", "Arial,Bold", "ArialMT", "Arial-BoldItalicMT", "TimesNewRomanPSMT", "TimesNewRoman,Italic", "CourierNew", "Verdana", "Georgia", "Calibri", "Cambria", "Tahoma", "SegoeUI", "LucidaGrande", "HelveticaNeue-Bold", "Menlo-Regular", "DejaVuSans", "LiberationSerif-Bold", "NotoSans-Regular", "MS-Mincho", "HiraMinProN-W3", "SimSun", "Wingdings", "Broadside-NoSuchFont" }
                .Select(name => new FontQuery(name)),
        ];

        foreach (FontQuery query in queries)
        {
            Assert.Equal(Describe(resolver.ResolveFontFromEveryFile(query)), Describe(resolver.ResolveFont(query)));
        }
    }

    private static string Describe(FontResolution? resolution) =>
        resolution is null ? "none" : $"{resolution.Name}#{resolution.FaceIndex} {resolution.MatchKind}";
}
