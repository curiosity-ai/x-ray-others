using System.Collections.Frozen;

namespace XRay.Pdf.Fonts.Resolution;

/// <summary>
/// The installed fonts that stand in for a Chinese, Japanese or Korean font that is neither embedded nor installed, by family key and in
/// order of preference: those of the operating systems and of the usual Linux packages. No Standard 14 font has these characters, so
/// without them the text would not be drawn at all. ISO 32000-2 §9.7.3 (character collections) and §9.8.
/// </summary>
internal static class EastAsianFonts
{
    private static readonly Families Japanese = new(
        ["notosanscjkjp", "notosansjp", "sourcehansansjp", "hiraginosans", "hiraginokakugothicpron", "hiraginokakugothicpro", "yugothic", "meiryo", "mspgothic", "msgothic", "ipaexgothic", "ipapgothic", "ipagothic", "takaopgothic", "takaogothic", "vlgothic"],
        ["notoserifcjkjp", "notoserifjp", "sourcehanserifjp", "hiraginominchopron", "hiraginominchopro", "yumincho", "mspmincho", "msmincho", "ipaexmincho", "ipapmincho", "ipamincho", "takaopmincho", "takaomincho"]);

    private static readonly Families Korean = new(
        ["notosanscjkkr", "notosanskr", "sourcehansanskr", "applesdgothicneo", "applegothic", "malgungothic", "gulim", "dotum", "nanumgothic", "undotum"],
        ["notoserifcjkkr", "notoserifkr", "sourcehanserifkr", "applemyungjo", "batang", "nanummyeongjo", "unbatang"]);

    private static readonly Families SimplifiedChinese = new(
        ["notosanscjksc", "notosanssc", "sourcehansanssc", "sourcehansanscn", "pingfangsc", "hiraginosansgb", "heitisc", "stheiti", "microsoftyahei", "dengxian", "simhei", "wenquanyimicrohei", "wenquanyizenhei"],
        ["notoserifcjksc", "notoserifsc", "sourcehanserifsc", "sourcehanserifcn", "songtisc", "stsong", "simsun", "nsimsun", "arplumingcn", "arplsungtilgb"]);

    private static readonly Families TraditionalChinese = new(
        ["notosanscjktc", "notosanstc", "notosanscjkhk", "notosanshk", "sourcehansanstc", "pingfangtc", "pingfanghk", "heititc", "microsoftjhenghei"],
        ["notoserifcjktc", "notoseriftc", "notoserifcjkhk", "sourcehanseriftc", "songtitc", "pmingliu", "mingliu", "arplumingtw", "arplumingtwmbe", "arplumingcn"]);

    /// <summary>Fonts with the characters of several of these scripts, tried last.</summary>
    private static readonly string[] Shared = ["notosanscjksc", "notosanscjkjp", "arialunicodems", "droidsansfallback", "droidsansfallbackfull", "wenquanyizenhei", "wenquanyimicrohei", "unifont"];

    /// <summary>What the fonts above are for, so that a font named like one of them tells its script when its collection does not.</summary>
    private static readonly FrozenDictionary<string, Families> ByName = CreateByName();

    /// <summary>The family keys to look for, in order; none when the font is not known to be Chinese, Japanese or Korean.</summary>
    /// <param name="query">The font wanted.</param>
    /// <returns>The keys.</returns>
    public static IEnumerable<string> For(FontQuery query)
    {
        if (query.CidFontType is null)
        {
            return [];
        }

        Families? families = query.SystemInfo?.Ordering switch
        {
            "Japan1" or "Japan2" => Japanese,
            "Korea1" or "KR" => Korean,
            "GB1" => SimplifiedChinese,
            "CNS1" => TraditionalChinese,
            _ => ByName.GetValueOrDefault(query.FamilyKey),
        };
        return families is null ? []
            : query.IsSerif ? [.. families.Serif, .. families.Sans, .. Shared]
            : [.. families.Sans, .. families.Serif, .. Shared];
    }

    private static FrozenDictionary<string, Families> CreateByName()
    {
        var byName = new Dictionary<string, Families>(StringComparer.Ordinal);
        foreach (Families families in (ReadOnlySpan<Families>)[SimplifiedChinese, TraditionalChinese, Japanese, Korean])
        {
            foreach (string key in (IEnumerable<string>)[.. families.Sans, .. families.Serif])
            {
                byName.TryAdd(key, families);
            }
        }

        return byName.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private sealed record Families(string[] Sans, string[] Serif);
}
