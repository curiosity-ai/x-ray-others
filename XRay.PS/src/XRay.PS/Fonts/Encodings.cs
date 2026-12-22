// PostScript encoding vectors. Symbol and ZapfDingbats are the tables of the original library.
// Deviation from the original: StandardEncoding and ISOLatin1Encoding are those of the PostScript
// Language Reference, appendix E. The original's had characters where they have names ("!" for
// exclam, so a font's CharStrings had no such glyph), the ASCII quotes at 39 and 96, and an
// ISOLatin1Encoding that was StandardEncoding in most of its upper half. ZapfDingbats was without
// the brackets at 128 to 141.

namespace XRay.PS.Fonts;

/// <summary>PostScript encoding vectors (code to glyph name).</summary>
public static class Encodings
{
    public static readonly IReadOnlyDictionary<int, string> Standard = Build(new (int, string)[]
    {
        (32, "space"), (33, "exclam"), (34, "quotedbl"), (35, "numbersign"), (36, "dollar"), (37, "percent"),
        (38, "ampersand"), (39, "quoteright"), (40, "parenleft"), (41, "parenright"), (42, "asterisk"), (43, "plus"),
        (44, "comma"), (45, "hyphen"), (46, "period"), (47, "slash"), (48, "zero"), (49, "one"),
        (50, "two"), (51, "three"), (52, "four"), (53, "five"), (54, "six"), (55, "seven"),
        (56, "eight"), (57, "nine"), (58, "colon"), (59, "semicolon"), (60, "less"), (61, "equal"),
        (62, "greater"), (63, "question"), (64, "at"), (65, "A"), (66, "B"), (67, "C"),
        (68, "D"), (69, "E"), (70, "F"), (71, "G"), (72, "H"), (73, "I"),
        (74, "J"), (75, "K"), (76, "L"), (77, "M"), (78, "N"), (79, "O"),
        (80, "P"), (81, "Q"), (82, "R"), (83, "S"), (84, "T"), (85, "U"),
        (86, "V"), (87, "W"), (88, "X"), (89, "Y"), (90, "Z"), (91, "bracketleft"),
        (92, "backslash"), (93, "bracketright"), (94, "asciicircum"), (95, "underscore"), (96, "quoteleft"), (97, "a"),
        (98, "b"), (99, "c"), (100, "d"), (101, "e"), (102, "f"), (103, "g"),
        (104, "h"), (105, "i"), (106, "j"), (107, "k"), (108, "l"), (109, "m"),
        (110, "n"), (111, "o"), (112, "p"), (113, "q"), (114, "r"), (115, "s"),
        (116, "t"), (117, "u"), (118, "v"), (119, "w"), (120, "x"), (121, "y"),
        (122, "z"), (123, "braceleft"), (124, "bar"), (125, "braceright"), (126, "asciitilde"), (161, "exclamdown"),
        (162, "cent"), (163, "sterling"), (164, "fraction"), (165, "yen"), (166, "florin"), (167, "section"),
        (168, "currency"), (169, "quotesingle"), (170, "quotedblleft"), (171, "guillemotleft"), (172, "guilsinglleft"), (173, "guilsinglright"),
        (174, "fi"), (175, "fl"), (177, "endash"), (178, "dagger"), (179, "daggerdbl"), (180, "periodcentered"),
        (182, "paragraph"), (183, "bullet"), (184, "quotesinglbase"), (185, "quotedblbase"), (186, "quotedblright"), (187, "guillemotright"),
        (188, "ellipsis"), (189, "perthousand"), (191, "questiondown"), (193, "grave"), (194, "acute"), (195, "circumflex"),
        (196, "tilde"), (197, "macron"), (198, "breve"), (199, "dotaccent"), (200, "dieresis"), (202, "ring"),
        (203, "cedilla"), (205, "hungarumlaut"), (206, "ogonek"), (207, "caron"), (208, "emdash"), (225, "AE"),
        (227, "ordfeminine"), (232, "Lslash"), (233, "Oslash"), (234, "OE"), (235, "ordmasculine"), (241, "ae"),
        (245, "dotlessi"), (248, "lslash"), (249, "oslash"), (250, "oe"), (251, "germandbls"),
    });

    public static readonly IReadOnlyDictionary<int, string> IsoLatin1 = Build(new (int, string)[]
    {
        (32, "space"), (33, "exclam"), (34, "quotedbl"), (35, "numbersign"), (36, "dollar"), (37, "percent"),
        (38, "ampersand"), (39, "quoteright"), (40, "parenleft"), (41, "parenright"), (42, "asterisk"), (43, "plus"),
        (44, "comma"), (45, "minus"), (46, "period"), (47, "slash"), (48, "zero"), (49, "one"),
        (50, "two"), (51, "three"), (52, "four"), (53, "five"), (54, "six"), (55, "seven"),
        (56, "eight"), (57, "nine"), (58, "colon"), (59, "semicolon"), (60, "less"), (61, "equal"),
        (62, "greater"), (63, "question"), (64, "at"), (65, "A"), (66, "B"), (67, "C"),
        (68, "D"), (69, "E"), (70, "F"), (71, "G"), (72, "H"), (73, "I"),
        (74, "J"), (75, "K"), (76, "L"), (77, "M"), (78, "N"), (79, "O"),
        (80, "P"), (81, "Q"), (82, "R"), (83, "S"), (84, "T"), (85, "U"),
        (86, "V"), (87, "W"), (88, "X"), (89, "Y"), (90, "Z"), (91, "bracketleft"),
        (92, "backslash"), (93, "bracketright"), (94, "asciicircum"), (95, "underscore"), (96, "quoteleft"), (97, "a"),
        (98, "b"), (99, "c"), (100, "d"), (101, "e"), (102, "f"), (103, "g"),
        (104, "h"), (105, "i"), (106, "j"), (107, "k"), (108, "l"), (109, "m"),
        (110, "n"), (111, "o"), (112, "p"), (113, "q"), (114, "r"), (115, "s"),
        (116, "t"), (117, "u"), (118, "v"), (119, "w"), (120, "x"), (121, "y"),
        (122, "z"), (123, "braceleft"), (124, "bar"), (125, "braceright"), (126, "asciitilde"), (144, "dotlessi"),
        (145, "grave"), (146, "acute"), (147, "circumflex"), (148, "tilde"), (149, "macron"), (150, "breve"),
        (151, "dotaccent"), (152, "dieresis"), (154, "ring"), (155, "cedilla"), (157, "hungarumlaut"), (158, "ogonek"),
        (159, "caron"), (160, "space"), (161, "exclamdown"), (162, "cent"), (163, "sterling"), (164, "currency"),
        (165, "yen"), (166, "brokenbar"), (167, "section"), (168, "dieresis"), (169, "copyright"), (170, "ordfeminine"),
        (171, "guillemotleft"), (172, "logicalnot"), (173, "hyphen"), (174, "registered"), (175, "macron"), (176, "degree"),
        (177, "plusminus"), (178, "twosuperior"), (179, "threesuperior"), (180, "acute"), (181, "mu"), (182, "paragraph"),
        (183, "periodcentered"), (184, "cedilla"), (185, "onesuperior"), (186, "ordmasculine"), (187, "guillemotright"), (188, "onequarter"),
        (189, "onehalf"), (190, "threequarters"), (191, "questiondown"), (192, "Agrave"), (193, "Aacute"), (194, "Acircumflex"),
        (195, "Atilde"), (196, "Adieresis"), (197, "Aring"), (198, "AE"), (199, "Ccedilla"), (200, "Egrave"),
        (201, "Eacute"), (202, "Ecircumflex"), (203, "Edieresis"), (204, "Igrave"), (205, "Iacute"), (206, "Icircumflex"),
        (207, "Idieresis"), (208, "Eth"), (209, "Ntilde"), (210, "Ograve"), (211, "Oacute"), (212, "Ocircumflex"),
        (213, "Otilde"), (214, "Odieresis"), (215, "multiply"), (216, "Oslash"), (217, "Ugrave"), (218, "Uacute"),
        (219, "Ucircumflex"), (220, "Udieresis"), (221, "Yacute"), (222, "Thorn"), (223, "germandbls"), (224, "agrave"),
        (225, "aacute"), (226, "acircumflex"), (227, "atilde"), (228, "adieresis"), (229, "aring"), (230, "ae"),
        (231, "ccedilla"), (232, "egrave"), (233, "eacute"), (234, "ecircumflex"), (235, "edieresis"), (236, "igrave"),
        (237, "iacute"), (238, "icircumflex"), (239, "idieresis"), (240, "eth"), (241, "ntilde"), (242, "ograve"),
        (243, "oacute"), (244, "ocircumflex"), (245, "otilde"), (246, "odieresis"), (247, "divide"), (248, "oslash"),
        (249, "ugrave"), (250, "uacute"), (251, "ucircumflex"), (252, "udieresis"), (253, "yacute"), (254, "thorn"),
        (255, "ydieresis"),
    });

    public static readonly IReadOnlyDictionary<int, string> Symbol = Build(new (int, string)[]
    {
        (0, ".notdef"), (1, ".notdef"), (2, ".notdef"), (3, ".notdef"), (4, ".notdef"), (5, ".notdef"),
        (6, ".notdef"), (7, ".notdef"), (8, ".notdef"), (9, ".notdef"), (10, ".notdef"), (11, ".notdef"),
        (12, ".notdef"), (13, ".notdef"), (14, ".notdef"), (15, ".notdef"), (16, ".notdef"), (17, ".notdef"),
        (18, ".notdef"), (19, ".notdef"), (20, ".notdef"), (21, ".notdef"), (22, ".notdef"), (23, ".notdef"),
        (24, ".notdef"), (25, ".notdef"), (26, ".notdef"), (27, ".notdef"), (28, ".notdef"), (29, ".notdef"),
        (30, ".notdef"), (31, ".notdef"), (32, "space"), (33, "exclam"), (34, "universal"), (35, "numbersign"),
        (36, "existential"), (37, "percent"), (38, "ampersand"), (39, "suchthat"), (40, "parenleft"), (41, "parenright"),
        (42, "asteriskmath"), (43, "plus"), (44, "comma"), (45, "minus"), (46, "period"), (47, "slash"),
        (48, "zero"), (49, "one"), (50, "two"), (51, "three"), (52, "four"), (53, "five"),
        (54, "six"), (55, "seven"), (56, "eight"), (57, "nine"), (58, "colon"), (59, "semicolon"),
        (60, "less"), (61, "equal"), (62, "greater"), (63, "question"), (64, "congruent"), (65, "Alpha"),
        (66, "Beta"), (67, "Chi"), (68, "Delta"), (69, "Epsilon"), (70, "Phi"), (71, "Gamma"),
        (72, "Eta"), (73, "Iota"), (74, "theta1"), (75, "Kappa"), (76, "Lambda"), (77, "Mu"),
        (78, "Nu"), (79, "Omicron"), (80, "Pi"), (81, "Theta"), (82, "Rho"), (83, "Sigma"),
        (84, "Tau"), (85, "Upsilon"), (86, "sigma1"), (87, "Omega"), (88, "Xi"), (89, "Psi"),
        (90, "Zeta"), (91, "bracketleft"), (92, "therefore"), (93, "bracketright"), (94, "perpendicular"), (95, "underscore"),
        (96, "radicalex"), (97, "alpha"), (98, "beta"), (99, "chi"), (100, "delta"), (101, "epsilon"),
        (102, "phi"), (103, "gamma"), (104, "eta"), (105, "iota"), (106, "phi1"), (107, "kappa"),
        (108, "lambda"), (109, "mu"), (110, "nu"), (111, "omicron"), (112, "pi"), (113, "theta"),
        (114, "rho"), (115, "sigma"), (116, "tau"), (117, "upsilon"), (118, "omega1"), (119, "omega"),
        (120, "xi"), (121, "psi"), (122, "zeta"), (123, "braceleft"), (124, "bar"), (125, "braceright"),
        (126, "similar"), (127, ".notdef"), (128, ".notdef"), (129, ".notdef"), (130, ".notdef"), (131, ".notdef"),
        (132, ".notdef"), (133, ".notdef"), (134, ".notdef"), (135, ".notdef"), (136, ".notdef"), (137, ".notdef"),
        (138, ".notdef"), (139, ".notdef"), (140, ".notdef"), (141, ".notdef"), (142, ".notdef"), (143, ".notdef"),
        (144, ".notdef"), (145, ".notdef"), (146, ".notdef"), (147, ".notdef"), (148, ".notdef"), (149, ".notdef"),
        (150, ".notdef"), (151, ".notdef"), (152, ".notdef"), (153, ".notdef"), (154, ".notdef"), (155, ".notdef"),
        (156, ".notdef"), (157, ".notdef"), (158, ".notdef"), (159, ".notdef"), (160, "Euro"), (161, "Upsilon1"),
        (162, "minute"), (163, "lessequal"), (164, "fraction"), (165, "infinity"), (166, "florin"), (167, "club"),
        (168, "diamond"), (169, "heart"), (170, "spade"), (171, "arrowboth"), (172, "arrowleft"), (173, "arrowup"),
        (174, "arrowright"), (175, "arrowdown"), (176, "degree"), (177, "plusminus"), (178, "second"), (179, "greaterequal"),
        (180, "multiply"), (181, "proportional"), (182, "partialdiff"), (183, "bullet"), (184, "divide"), (185, "notequal"),
        (186, "equivalence"), (187, "approxequal"), (188, "ellipsis"), (189, "arrowvertex"), (190, "arrowhorizex"), (191, "carriagereturn"),
        (192, "aleph"), (193, "Ifraktur"), (194, "Rfraktur"), (195, "weierstrass"), (196, "circlemultiply"), (197, "circleplus"),
        (198, "emptyset"), (199, "intersection"), (200, "union"), (201, "propersuperset"), (202, "reflexsuperset"), (203, "notsubset"),
        (204, "propersubset"), (205, "reflexsubset"), (206, "element"), (207, "notelement"), (208, "angle"), (209, "gradient"),
        (210, "registerserif"), (211, "copyrightserif"), (212, "trademarkserif"), (213, "product"), (214, "radical"), (215, "dotmath"),
        (216, "logicalnot"), (217, "logicaland"), (218, "logicalor"), (219, "arrowdblboth"), (220, "arrowdblleft"), (221, "arrowdblup"),
        (222, "arrowdblright"), (223, "arrowdbldown"), (224, "lozenge"), (225, "angleleft"), (226, "registersans"), (227, "copyrightsans"),
        (228, "trademarksans"), (229, "summation"), (230, "parenlefttp"), (231, "parenleftex"), (232, "parenleftbt"), (233, "bracketlefttp"),
        (234, "bracketleftex"), (235, "bracketleftbt"), (236, "bracelefttp"), (237, "braceleftmid"), (238, "braceleftbt"), (239, "braceex"),
        (240, ".notdef"), (241, "angleright"), (242, "integral"), (243, "integraltp"), (244, "integralex"), (245, "integralbt"),
        (246, "parenrighttp"), (247, "parenrightex"), (248, "parenrightbt"), (249, "bracketrighttp"), (250, "bracketrightex"), (251, "bracketrightbt"),
        (252, "bracerighttp"), (253, "bracerightmid"), (254, "bracerightbt"), (255, ".notdef"),
    });

    public static readonly IReadOnlyDictionary<int, string> ZapfDingbats = Build(new (int, string)[]
    {
        (0, ".notdef"), (1, ".notdef"), (2, ".notdef"), (3, ".notdef"), (4, ".notdef"), (5, ".notdef"),
        (6, ".notdef"), (7, ".notdef"), (8, ".notdef"), (9, ".notdef"), (10, ".notdef"), (11, ".notdef"),
        (12, ".notdef"), (13, ".notdef"), (14, ".notdef"), (15, ".notdef"), (16, ".notdef"), (17, ".notdef"),
        (18, ".notdef"), (19, ".notdef"), (20, ".notdef"), (21, ".notdef"), (22, ".notdef"), (23, ".notdef"),
        (24, ".notdef"), (25, ".notdef"), (26, ".notdef"), (27, ".notdef"), (28, ".notdef"), (29, ".notdef"),
        (30, ".notdef"), (31, ".notdef"), (32, "space"), (33, "a1"), (34, "a2"), (35, "a202"),
        (36, "a3"), (37, "a4"), (38, "a5"), (39, "a119"), (40, "a118"), (41, "a117"),
        (42, "a11"), (43, "a12"), (44, "a13"), (45, "a14"), (46, "a15"), (47, "a16"),
        (48, "a105"), (49, "a17"), (50, "a18"), (51, "a19"), (52, "a20"), (53, "a21"),
        (54, "a22"), (55, "a23"), (56, "a24"), (57, "a25"), (58, "a26"), (59, "a27"),
        (60, "a28"), (61, "a6"), (62, "a7"), (63, "a8"), (64, "a9"), (65, "a10"),
        (66, "a29"), (67, "a30"), (68, "a31"), (69, "a32"), (70, "a33"), (71, "a34"),
        (72, "a35"), (73, "a36"), (74, "a37"), (75, "a38"), (76, "a39"), (77, "a40"),
        (78, "a41"), (79, "a42"), (80, "a43"), (81, "a44"), (82, "a45"), (83, "a46"),
        (84, "a47"), (85, "a48"), (86, "a49"), (87, "a50"), (88, "a51"), (89, "a52"),
        (90, "a53"), (91, "a54"), (92, "a55"), (93, "a56"), (94, "a57"), (95, "a58"),
        (96, "a59"), (97, "a60"), (98, "a61"), (99, "a62"), (100, "a63"), (101, "a64"),
        (102, "a65"), (103, "a66"), (104, "a67"), (105, "a68"), (106, "a69"), (107, "a70"),
        (108, "a71"), (109, "a72"), (110, "a73"), (111, "a74"), (112, "a203"), (113, "a75"),
        (114, "a204"), (115, "a76"), (116, "a77"), (117, "a78"), (118, "a79"), (119, "a81"),
        (120, "a82"), (121, "a83"), (122, "a84"), (123, "a97"), (124, "a98"), (125, "a99"),
        (126, "a100"), (127, ".notdef"), (128, "a89"), (129, "a90"), (130, "a93"), (131, "a94"),
        (132, "a91"), (133, "a92"), (134, "a205"), (135, "a85"), (136, "a206"), (137, "a86"),
        (138, "a87"), (139, "a88"), (140, "a95"), (141, "a96"), (142, ".notdef"), (143, ".notdef"),
        (144, ".notdef"), (145, ".notdef"), (146, ".notdef"), (147, ".notdef"), (148, ".notdef"), (149, ".notdef"),
        (150, ".notdef"), (151, ".notdef"), (152, ".notdef"), (153, ".notdef"), (154, ".notdef"), (155, ".notdef"),
        (156, ".notdef"), (157, ".notdef"), (158, ".notdef"), (159, ".notdef"), (160, ".notdef"), (161, "a101"),
        (162, "a102"), (163, "a103"), (164, "a104"), (165, "a106"), (166, "a107"), (167, "a108"),
        (168, "a112"), (169, "a111"), (170, "a110"), (171, "a109"), (172, "a120"), (173, "a121"),
        (174, "a122"), (175, "a123"), (176, "a124"), (177, "a125"), (178, "a126"), (179, "a127"),
        (180, "a128"), (181, "a129"), (182, "a130"), (183, "a131"), (184, "a132"), (185, "a133"),
        (186, "a134"), (187, "a135"), (188, "a136"), (189, "a137"), (190, "a138"), (191, "a139"),
        (192, "a140"), (193, "a141"), (194, "a142"), (195, "a143"), (196, "a144"), (197, "a145"),
        (198, "a146"), (199, "a147"), (200, "a148"), (201, "a149"), (202, "a150"), (203, "a151"),
        (204, "a152"), (205, "a153"), (206, "a154"), (207, "a155"), (208, "a156"), (209, "a157"),
        (210, "a158"), (211, "a159"), (212, "a160"), (213, "a161"), (214, "a163"), (215, "a164"),
        (216, "a196"), (217, "a165"), (218, "a192"), (219, "a166"), (220, "a167"), (221, "a168"),
        (222, "a169"), (223, "a170"), (224, "a171"), (225, "a172"), (226, "a173"), (227, "a162"),
        (228, "a174"), (229, "a175"), (230, "a176"), (231, "a177"), (232, "a178"), (233, "a179"),
        (234, "a193"), (235, "a180"), (236, "a199"), (237, "a181"), (238, "a200"), (239, "a182"),
        (240, ".notdef"), (241, "a201"), (242, "a183"), (243, "a184"), (244, "a197"), (245, "a185"),
        (246, "a194"), (247, "a198"), (248, "a186"), (249, "a195"), (250, "a187"), (251, "a188"),
        (252, "a189"), (253, "a190"), (254, "a191"), (255, ".notdef"),
    });

    private static Dictionary<int, string> Build((int Code, string Name)[] entries)
    {
        var map = new Dictionary<int, string>(entries.Length);
        foreach (var (code, name) in entries)
            map[code] = name;
        return map;
    }

    /// <summary>The characters StandardEncoding has a code for.</summary>
    internal static readonly HashSet<char> StandardCharacters =
        [.. Standard.Values.Select(n => GlyphNames.Find(n) ?? n).Where(t => t.Length == 1).Select(t => t[0])];

    // What the Latin standard fonts have beyond StandardEncoding.
    private static readonly Dictionary<char, string> OtherLatin = BuildOtherLatin();

    private static Dictionary<char, string> BuildOtherLatin()
    {
        const string names = "Euro trademark minus multiply degree copyright registered brokenbar logicalnot plusminus " +
            "onesuperior twosuperior threesuperior onequarter onehalf threequarters divide eth Eth thorn Thorn Zcaron zcaron Scaron scaron " +
            "Ydieresis quotesingle grave mu Lslash lslash OE oe dotlessi germandbls oslash Oslash ae AE";
        var map = new Dictionary<char, string>();
        foreach (string name in names.Split(' '))
        {
            if (GlyphNames.Find(name) is { Length: 1 } text)
                map.TryAdd(text[0], name);
        }
        foreach (string accent in (string[])["Agrave", "Aacute", "Acircumflex", "Atilde", "Adieresis", "Aring", "Ccedilla", "Egrave", "Eacute", "Ecircumflex",
            "Edieresis", "Igrave", "Iacute", "Icircumflex", "Idieresis", "Ntilde", "Ograve", "Oacute", "Ocircumflex", "Otilde", "Odieresis", "Ugrave", "Uacute",
            "Ucircumflex", "Udieresis", "Yacute"])
        {
            foreach (string name in (string[])[accent, char.ToLowerInvariant(accent[0]) + accent[1..]])
                map.TryAdd(GlyphNames.Find(name)![0], name);
        }
        map.TryAdd('\u00FF', "ydieresis");
        map.TryAdd('\u00A0', "space");
        return map;
    }

    /// <summary>The glyph name of a character the Latin standard fonts have and StandardEncoding
    /// does not.</summary>
    internal static string? OtherLatinName(char character) => OtherLatin.GetValueOrDefault(character);

    /// <summary>True for a character every Latin standard font has.</summary>
    internal static bool IsStandardLatin(int code) =>
        code is < 0x20 || code <= char.MaxValue && (StandardCharacters.Contains((char)code) || OtherLatin.ContainsKey((char)code));

    /// <summary>The character at a code of the ZapfDingbats font. The Dingbats block of Unicode was
    /// laid out after it, but for what was encoded elsewhere already.</summary>
    internal static int DingbatCharacter(int code) => code switch
    {
        0x25 => 0x260E, 0x2A => 0x261B, 0x2B => 0x261E, 0x48 => 0x2605,
        0x6C => 0x25CF, 0x6E => 0x25A0, 0x73 => 0x25B2, 0x74 => 0x25BC, 0x75 => 0x25C6, 0x77 => 0x25D7,
        0xA8 => 0x2663, 0xA9 => 0x2666, 0xAA => 0x2665, 0xAB => 0x2660,
        >= 0xAC and <= 0xB5 => 0x2460 + (code - 0xAC),
        0xD5 => 0x2192, 0xD6 => 0x2194, 0xD7 => 0x2195,
        > 0x20 and < 0x7F => 0x2700 + (code - 0x20),
        >= 0x80 and <= 0x8D => 0x2768 + (code - 0x80),
        > 0xA0 and < 0xFF and not 0xF0 => 0x2700 + (code - 0x40),
        _ => code,
    };

    /// <summary>The glyph of a character of a text command. The text of the two symbolic fonts is
    /// codes of their own encoding, which a font that stands in for one may have under their characters.</summary>
    internal static int GlyphOf(TrueTypeFont font, string? fontRef, int code)
    {
        int glyph = font.GlyphIdForCode(code);
        int character = fontRef switch
        {
            "Symbol" when Symbol.TryGetValue(code, out string? name) && GlyphNames.Find(name) is { Length: 1 } text => text[0],
            // Deviation from the original, which drew nothing.
            "ZapfDingbats" or "Wingdings" or "Webdings" => DingbatCharacter(code),
            _ => code,
        };
        return character != code && font.GlyphIdForCode(character) is not 0 and var own ? own : glyph;
    }
}
