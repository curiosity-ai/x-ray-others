
namespace XRay.PS.Fonts;

/// <summary>The characters glyph names stand for, beyond the original's table
/// (<see cref="GlyphNameTable"/>), which had no digits: it left them to the character
/// code.</summary>
internal static class GlyphNames
{
    // Pairs of a name and its character.
    private const string Named =
        "zero 0 one 1 two 2 three 3 four 4 five 5 six 6 seven 7 eight 8 nine 9 quoteright \u2019 quoteleft \u2018 acute \u00B4 " +
        "dieresis \u00A8 cedilla \u00B8 copyright \u00A9 registered \u00AE trademark \u2122 degree \u00B0 brokenbar \u00A6 logicalnot \u00AC " +
        "plusminus \u00B1 onesuperior \u00B9 twosuperior \u00B2 threesuperior \u00B3 onequarter \u00BC onehalf \u00BD threequarters \u00BE " +
        "multiply \u00D7 divide \u00F7 minus \u2212 circumflex \u02C6 tilde \u02DC overscore \u00AF middot \u00B7 Euro \u20AC euro \u20AC " +
        "nbspace \u00A0 nonbreakingspace \u00A0 sfthyphen \u00AD softhyphen \u00AD Lslash \u0141 lslash \u0142 OE \u0152 oe \u0153 " +
        "Dcroat \u0110 dcroat \u0111 Dslash \u0110 dmacron \u0111 Hbar \u0126 hbar \u0127 IJ \u0132 ij \u0133 Eng \u014A eng \u014B Tbar \u0166 tbar \u0167 " +
        "Ldot \u013F ldot \u0140 longs \u017F kgreenlandic \u0138 napostrophe \u0149 dotlessj \u0237 schwa \u0259 Schwa \u018F " +
        "ff \uFB00 ffi \uFB03 ffl \uFB04 notequal \u2260 greaterequal \u2265 infinity \u221E partialdiff \u2202 summation \u2211 product \u220F " +
        "integral \u222B radical \u221A approxequal \u2248 equivalence \u2261 lozenge \u25CA Omega \u03A9 Delta \u0394 pi \u03C0 " +
        "Alpha \u0391 Beta \u0392 Gamma \u0393 Epsilon \u0395 Zeta \u0396 Eta \u0397 Theta \u0398 Iota \u0399 Kappa \u039A Lambda \u039B Mu \u039C Nu \u039D " +
        "Xi \u039E Omicron \u039F Pi \u03A0 Rho \u03A1 Sigma \u03A3 Tau \u03A4 Upsilon \u03A5 Phi \u03A6 Chi \u03A7 Psi \u03A8 " +
        "alpha \u03B1 beta \u03B2 gamma \u03B3 delta \u03B4 epsilon \u03B5 zeta \u03B6 eta \u03B7 theta \u03B8 iota \u03B9 kappa \u03BA lambda \u03BB nu \u03BD " +
        "xi \u03BE omicron \u03BF rho \u03C1 sigma1 \u03C2 sigma \u03C3 tau \u03C4 upsilon \u03C5 phi \u03C6 chi \u03C7 psi \u03C8 omega \u03C9 " +
        "theta1 \u03D1 Upsilon1 \u03D2 phi1 \u03D5 omega1 \u03D6 Alphatonos \u0386 Epsilontonos \u0388 Etatonos \u0389 Iotatonos \u038A Omicrontonos \u038C " +
        "Upsilontonos \u038E Omegatonos \u038F alphatonos \u03AC epsilontonos \u03AD etatonos \u03AE iotatonos \u03AF omicrontonos \u03CC " +
        "upsilontonos \u03CD omegatonos \u03CE iotadieresis \u03CA upsilondieresis \u03CB Iotadieresis \u03AA Upsilondieresis \u03AB " +
        "iotadieresistonos \u0390 upsilondieresistonos \u03B0 tonos \u0384 dieresistonos \u0385 anoteleia \u0387 " +
        "universal \u2200 existential \u2203 suchthat \u220B asteriskmath \u2217 congruent \u2245 therefore \u2234 perpendicular \u22A5 radicalex \uF8E5 " +
        "similar \u223C minute \u2032 second \u2033 club \u2663 diamond \u2666 heart \u2665 spade \u2660 arrowboth \u2194 arrowleft \u2190 arrowup \u2191 " +
        "arrowright \u2192 arrowdown \u2193 arrowupdn \u2195 proportional \u221D carriagereturn \u21B5 aleph \u2135 Ifraktur \u2111 Rfraktur \u211C weierstrass \u2118 " +
        "circlemultiply \u2297 circleplus \u2295 emptyset \u2205 intersection \u2229 union \u222A propersuperset \u2283 reflexsuperset \u2287 " +
        "notsubset \u2284 propersubset \u2282 reflexsubset \u2286 element \u2208 notelement \u2209 angle \u2220 gradient \u2207 dotmath \u22C5 " +
        "logicaland \u2227 logicalor \u2228 arrowdblboth \u21D4 arrowdblleft \u21D0 arrowdblup \u21D1 arrowdblright \u21D2 arrowdbldown \u21D3 " +
        "angleleft \u2329 angleright \u232A registerserif \u00AE copyrightserif \u00A9 trademarkserif \u2122 registersans \u00AE copyrightsans \u00A9 " +
        "trademarksans \u2122 integraltp \u2320 integralbt \u2321 apple \uF8FF filledbox \u25A0 H22073 \u25A1 triagup \u25B2 triagdn \u25BC circle \u25CB " +
        "invbullet \u25D8 invcircle \u25D9 openbullet \u25E6 smileface \u263A female \u2640 male \u2642 musicalnote \u266A checkmark \u2713 " +
        "estimated \u212E numero \u2116 oneeighth \u215B threeeighths \u215C fiveeighths \u215D seveneighths \u215E exclamdbl \u203C underscoredbl \u2017 " +
        "twodotenleader \u2025 franc \u20A3 lira \u20A4 peseta \u20A7 dong \u20AB Germandbls \u1E9E Tcommaaccent \u0162 tcommaaccent \u0163 " +
        "afii00208 \u2015 afii10023 \u0401 afii10071 \u0451 afii10050 \u0490 afii10098 \u0491 afii10051 \u0402 afii10052 \u0403 afii10053 \u0404 " +
        "afii10054 \u0405 afii10055 \u0406 afii10056 \u0407 afii10057 \u0408 afii10058 \u0409 afii10059 \u040A afii10060 \u040B afii10061 \u040C " +
        "afii10062 \u040E afii10145 \u040F afii10099 \u0452 afii10100 \u0453 afii10101 \u0454 afii10102 \u0455 afii10103 \u0456 afii10104 \u0457 " +
        "afii10105 \u0458 afii10106 \u0459 afii10107 \u045A afii10108 \u045B afii10109 \u045C afii10110 \u045E afii10193 \u045F";

    // Accented letters are named after the letter and the accent: pairs of a letter and the letter
    // with the accent. Written out, because composing them needs the culture data an application
    // may leave out.
    private static readonly (string Name, string Letters)[] Accents =
    [
        ("hungarumlaut", "O\u0150U\u0170o\u0151u\u0171"),
        ("circumflex", "A\u00C2C\u0108E\u00CAG\u011CH\u0124I\u00CEJ\u0134O\u00D4S\u015CU\u00DBW\u0174Y\u0176a\u00E2c\u0109e\u00EAg\u011Dh\u0125i\u00EEj\u0135o\u00F4s\u015Du\u00FBw\u0175y\u0177"),
        ("commaaccent", "C\u00C7E\u0228G\u0122K\u0136L\u013BN\u0145R\u0156S\u015ET\u0162c\u00E7e\u0229g\u0123k\u0137l\u013Cn\u0146r\u0157s\u015Ft\u0163"),
        ("dotaccent", "A\u0226C\u010AE\u0116G\u0120I\u0130O\u022EZ\u017Ba\u0227c\u010Be\u0117g\u0121o\u022Fz\u017C"),
        ("dieresis", "A\u00C4E\u00CBI\u00CFO\u00D6U\u00DCY\u0178a\u00E4e\u00EBi\u00EFo\u00F6u\u00FCy\u00FF"),
        ("cedilla", "C\u00C7E\u0228G\u0122K\u0136L\u013BN\u0145R\u0156S\u015ET\u0162c\u00E7e\u0229g\u0123k\u0137l\u013Cn\u0146r\u0157s\u015Ft\u0163"),
        ("ogonek", "A\u0104E\u0118I\u012EO\u01EAU\u0172a\u0105e\u0119i\u012Fo\u01EBu\u0173"),
        ("macron", "A\u0100E\u0112I\u012AO\u014CU\u016AY\u0232a\u0101e\u0113i\u012Bo\u014Du\u016By\u0233"),
        ("acute", "A\u00C1C\u0106E\u00C9G\u01F4I\u00CDL\u0139N\u0143O\u00D3R\u0154S\u015AU\u00DAY\u00DDZ\u0179a\u00E1c\u0107e\u00E9g\u01F5i\u00EDl\u013An\u0144o\u00F3r\u0155s\u015Bu\u00FAy\u00FDz\u017A"),
        ("breve", "A\u0102E\u0114G\u011EI\u012CO\u014EU\u016Ca\u0103e\u0115g\u011Fi\u012Do\u014Fu\u016D"),
        ("caron", "A\u01CDC\u010CD\u010EE\u011AG\u01E6H\u021EI\u01CFK\u01E8L\u013DN\u0147O\u01D1R\u0158S\u0160T\u0164U\u01D3Z\u017Da\u01CEc\u010Dd\u010Fe\u011Bg\u01E7h\u021Fi\u01D0j\u01F0k\u01E9l\u013En\u0148o\u01D2r\u0159s\u0161t\u0165u\u01D4z\u017E"),
        ("grave", "A\u00C0E\u00C8I\u00CCN\u01F8O\u00D2U\u00D9a\u00E0e\u00E8i\u00ECn\u01F9o\u00F2u\u00F9"),
        ("tilde", "A\u00C3I\u0128N\u00D1O\u00D5U\u0168a\u00E3i\u0129n\u00F1o\u00F5u\u0169"),
        ("ring", "A\u00C5U\u016Ea\u00E5u\u016F"),
        ("dot", "A\u0226C\u010AE\u0116G\u0120I\u0130O\u022EZ\u017Ba\u0227c\u010Be\u0117g\u0121o\u022Fz\u017C"),
    ];

    private static readonly Dictionary<string, string> Table = Build();

    private static Dictionary<string, string> Build()
    {
        var table = new Dictionary<string, string>(StringComparer.Ordinal);
        string[] parts = Named.Split(' ');
        for (int i = 0; i + 1 < parts.Length; i += 2)
            table[parts[i]] = parts[i + 1];
        // The Russian alphabet, in which only the letter io has a place of its own.
        for (int i = 0; i < 32; i++)
        {
            int number = i < 6 ? i : i + 1;
            table[string.Create(System.Globalization.CultureInfo.InvariantCulture, $"afii{10017 + number}")] = ((char)(0x410 + i)).ToString();
            table[string.Create(System.Globalization.CultureInfo.InvariantCulture, $"afii{10065 + number}")] = ((char)(0x430 + i)).ToString();
        }
        foreach (var (name, letters) in Accents)
        {
            for (int i = 0; i + 1 < letters.Length; i += 2)
                table.TryAdd(letters[i] + name, letters[i + 1].ToString());
        }
        foreach (var (name, text) in GlyphNameTable.Unicode)
            table[name] = text;
        return table;
    }

    public static IReadOnlyDictionary<string, string> All => Table;

    /// <summary>The text of a glyph name, or null when it has none.</summary>
    public static string? Find(string name) => Table.GetValueOrDefault(name);
}
