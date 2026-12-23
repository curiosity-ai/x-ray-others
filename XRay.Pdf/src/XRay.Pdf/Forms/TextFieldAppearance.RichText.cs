using System.Text;
using XRay.Pdf.Annotations;
using XRay.Pdf.Content;
using XRay.Pdf.Fonts;
using XRay.Pdf.Fonts.Resolution;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Forms;

/// <summary>The appearance of a rich text field: its <c>RV</c> string laid out in the styles it gives.</summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §12.7.4.3 (Table 228, <c>RV</c> and <c>DS</c>; for a field with the RichText flag the whole appearance is
/// regenerated, never updated in place) and §12.7.5.3, Table 231. The rich text conventions are those of PDF Reference 1.7 §8.6.2
/// (<see cref="RichTextString"/>).
/// </para>
/// <para>
/// Layout: each paragraph starts a line and is aligned by its <c>text-align</c>, else the default style's, else the field's
/// quadding; a multi-line field wraps between words to the widget's width from the top, any other field shows everything on one
/// line centered vertically. Each run is shown in its own font, size (<c>font-size</c>, else the default style's, else the default
/// appearance's, else 12 points), color (<c>color</c> as <c>rg</c>, else the default appearance's, else black) and text rise
/// (<c>vertical-align</c>, <c>Ts</c>); <c>text-decoration</c> draws a line under or through the run. <c>font-stretch</c> is read but
/// selects no face.
/// </para>
/// <para>
/// Fonts: each font name of <c>font-family</c> in turn is looked up, in the weight and style asked for, among the default resources
/// the default appearance's font was found in (the precedence the Reference recommends), then among the Standard 14 fonts
/// (Helvetica or Arial, Times or Times New Roman, Courier or Courier New, and the generic families), then in the default resources
/// in any style. Without a usable name, plain text is shown as a plain text field would show it and bold or italic text in the
/// matching face of the default appearance font's family, else of Helvetica. Text no such font can encode is shown through an
/// embedded subset, as for plain text.
/// </para>
/// </remarks>
internal sealed partial class TextFieldAppearance
{
    private const double RichDefaultSize = 12;

    /// <summary>Builds the appearances of every widget of <paramref name="field"/> showing <paramref name="rich"/>.</summary>
    /// <param name="field">The field.</param>
    /// <param name="rich">The field's rich text value, parsed.</param>
    /// <param name="transient">Whether the appearances are for display only and must not change the document: no font is embedded.</param>
    /// <returns>The appearances, not yet placed on the widgets (<see cref="Apply"/>).</returns>
    /// <exception cref="InvalidOperationException">A character has no glyph in any font the appearance may use.</exception>
    public static TextFieldAppearance BuildRich(PdfTextField field, RichTextString rich, bool transient)
    {
        PdfDocument document = field.Document;
        PdfDefaultAppearance? appearance = field.ParsedDefaultAppearance;
        CosDictionary fontResources = CopyFontResources(document, appearance?.FontResources);

        // Every text a face shows is known before the face is chosen, so one font per face can encode all of it.
        var faceTexts = new Dictionary<FaceKey, (IReadOnlyList<string>? Families, StringBuilder Text)>();
        foreach (RichTextParagraph paragraph in rich.Paragraphs)
        {
            foreach (RichTextRun run in paragraph.Runs)
            {
                if (run.Text == "\n")
                {
                    continue;
                }

                var key = FaceKey.Of(run.Style);
                if (!faceTexts.TryGetValue(key, out (IReadOnlyList<string>? Families, StringBuilder Text) entry))
                {
                    faceTexts[key] = entry = (run.Style.FontFamilies, new StringBuilder());
                }

                entry.Text.Append(run.Text);
            }
        }

        var fonts = new RichFonts(document, appearance, fontResources, transient);
        var faces = new Dictionary<FaceKey, Face>();
        foreach (KeyValuePair<FaceKey, (IReadOnlyList<string>? Families, StringBuilder Text)> entry in faceTexts)
        {
            faces[entry.Key] = fonts.Resolve(entry.Value.Families, entry.Key.Bold, entry.Key.Italic, entry.Value.Text.ToString());
        }

        double defaultSize = Math.Abs(appearance?.FontSize ?? 0) is > 0 and var size ? size : RichDefaultSize;
        double[] defaultColor = [0];
        if (appearance?.Color is { } color)
        {
            defaultColor = new double[color.ComponentCount];
            for (int index = 0; index < defaultColor.Length; index++)
            {
                defaultColor[index] = color.Components[index];
            }
        }

        var layout = new RichLayout(rich, faces, defaultSize, defaultColor, field.Quadding, field.IsMultiline);
        var appearances = new List<(PdfWidgetAnnotation, CosStream)>();
        foreach (PdfWidgetAnnotation widget in field.Widgets)
        {
            appearances.Add((widget, BuildStream(document, widget, appearance?.FontResources, fontResources, (content, box, _) =>
            {
                content.Name(Tx).Operator("BMC").Operator("q");
                content.Rectangle(box.Left, box.Bottom, box.Width, box.Height).Operator("W").Operator("n");
                layout.Write(content, box);
                content.Operator("Q").Operator("EMC");
            })));
        }

        return new TextFieldAppearance(document, appearances, 0);
    }

    /// <summary>What chooses a font for a run: the font names asked for, and whether bold and italic.</summary>
    private readonly record struct FaceKey(string Families, bool Bold, bool Italic)
    {
        public static FaceKey Of(in RichTextStyle style) =>
            new(style.FontFamilies is { } families ? string.Join('\n', families) : string.Empty, style.IsBold, style.Italic == true);
    }

    /// <summary>A font chosen for a face and the name it has in the appearance's resources.</summary>
    private sealed record Face(AppearanceFont Font, CosName Name);

    /// <summary>Chooses the fonts of a rich text appearance and names them in its font resources.</summary>
    private sealed class RichFonts
    {
        private readonly PdfDocument _document;
        private readonly PdfDefaultAppearance? _appearance;
        private readonly CosDictionary _fonts;
        private readonly bool _transient;
        private readonly List<ResourceFont> _resourceFonts = [];
        private readonly Dictionary<Standard14Font, Face> _standard = [];

        public RichFonts(PdfDocument document, PdfDefaultAppearance? appearance, CosDictionary fonts, bool transient)
        {
            _document = document;
            _appearance = appearance;
            _fonts = fonts;
            _transient = transient;
            foreach (KeyValuePair<CosName, CosObject> entry in fonts)
            {
                if (document.GetFont(entry.Value) is PdfSimpleFont { BaseFont: { Length: > 0 } baseFont } simple)
                {
                    PdfFontDescriptor? descriptor = simple.Descriptor;
                    var query = new FontQuery(baseFont)
                    {
                        Standard14 = simple.Standard14,
                        Flags = descriptor?.Flags ?? PdfFontFlags.None,
                        FontWeight = descriptor?.FontWeight,
                        ItalicAngle = descriptor?.ItalicAngle ?? 0,
                        StemV = descriptor?.StemV ?? 0,
                    };
                    _resourceFonts.Add(new ResourceFont(entry.Key, entry.Value, simple, query.FamilyKey, query.IsBold, query.IsItalic));
                }
            }
        }

        public Face Resolve(IReadOnlyList<string>? families, bool bold, bool italic, string text)
        {
            foreach (string family in families ?? [])
            {
                string key = FontNameParser.FamilyKey(family);
                if (key.Length == 0)
                {
                    continue;
                }

                if (FromResources(key, bold, italic, text, exact: true) is { } found)
                {
                    return found;
                }

                if (StandardFamily(key) is { } standardFamily && Standard(standardFamily, bold, italic, text) is { } standard)
                {
                    return standard;
                }

                if (FromResources(key, bold, italic, text, exact: false) is { } close)
                {
                    return close;
                }
            }

            // No usable name: the default appearance's font, as plain text gets it, or the face of its family that has the style.
            if (!bold && !italic)
            {
                return Plain(text);
            }

            Standard14Font? fallbackFamily = Standard14Font.Helvetica;
            if (_appearance?.Font?.BaseFont is { Length: > 0 } baseFont)
            {
                string key = new FontQuery(baseFont).FamilyKey;
                if (FromResources(key, bold, italic, text, exact: true) is { } found)
                {
                    return found;
                }

                fallbackFamily = StandardFamily(key) ?? (_appearance.Font is PdfSimpleFont { Standard14: { } own } && own <= Standard14Font.TimesBoldItalic
                    ? (Standard14Font)((int)own / 4 * 4)
                    : Standard14Font.Helvetica);
            }

            if (Standard(fallbackFamily.Value, bold, italic, text) is { } styled)
            {
                return styled;
            }

            // Text the Standard 14 face cannot encode: a TrueType program in that style from the engine's font resolvers, embedded.
            var face = (Standard14Font)((int)fallbackFamily.Value + (bold ? 1 : 0) + (italic ? 2 : 0));
            if (!_transient && CanvasAppearanceFont.CreateEmbedded(_document, Standard14Data.PostScriptName(face), face, [text], out _) is { } embedded)
            {
                CosName name = UniqueName(_fonts, "BrsF");
                _fonts[name] = embedded.FontObject;
                return new Face(embedded, name);
            }

            return Plain(text);
        }

        private Face Plain(string text)
        {
            (AppearanceFont font, CosName name) = ChooseFont(_document, _appearance, _fonts, text, _transient);
            _fonts[name] = font.FontObject;
            return new Face(font, name);
        }

        /// <summary>A simple font of the default resources of the family, in the style asked for (or any, when not <paramref name="exact"/>), that encodes the text.</summary>
        private Face? FromResources(string familyKey, bool bold, bool italic, string text, bool exact)
        {
            foreach (ResourceFont candidate in _resourceFonts)
            {
                if (candidate.FamilyKey == familyKey && (!exact || (candidate.Bold == bold && candidate.Italic == italic)))
                {
                    AppearanceFont font = candidate.Appearance ??= new SimpleAppearanceFont(candidate.Font, candidate.Entry);
                    if (font.CanEncode(text))
                    {
                        return new Face(font, candidate.Name);
                    }
                }
            }

            return null;
        }

        /// <summary>The Standard 14 family a font name stands for: its own, the common metric-compatible names, or a generic family.</summary>
        private static Standard14Font? StandardFamily(string familyKey) => familyKey switch
        {
            "helvetica" or "arial" or "sansserif" or "helv" => Standard14Font.Helvetica,
            "times" or "timesnewroman" or "timesroman" or "serif" => Standard14Font.TimesRoman,
            "courier" or "couriernew" or "monospace" => Standard14Font.Courier,
            _ => null,
        };

        /// <summary>The face of a Standard 14 family, not embedded, in WinAnsiEncoding (§9.6.2.2), when it encodes the text.</summary>
        private Face? Standard(Standard14Font family, bool bold, bool italic, string text)
        {
            var standard = (Standard14Font)((int)family + (bold ? 1 : 0) + (italic ? 2 : 0));
            if (!_standard.TryGetValue(standard, out Face? face))
            {
                var dictionary = new CosDictionary
                {
                    [KnownNames.Type] = FontNames.Font,
                    [Subtype] = FontNames.Type1,
                    [FontNames.BaseFont] = new CosName(Standard14Data.PostScriptName(standard)),
                    [FontNames.Encoding] = FontNames.WinAnsiEncoding,
                };
                if (_document.GetFont(dictionary) is not PdfSimpleFont font)
                {
                    return null;
                }

                var candidate = new Face(new SimpleAppearanceFont(font, dictionary), new CosName("Rich"));
                if (!candidate.Font.CanEncode(text))
                {
                    return null;
                }

                CosName name = UniqueName(_fonts, standard switch
                {
                    <= Standard14Font.CourierBoldOblique => "Cour",
                    <= Standard14Font.HelveticaBoldOblique => "Helv",
                    _ => "Time",
                } + (bold ? "B" : string.Empty) + (italic ? "I" : string.Empty));
                _fonts[name] = dictionary;
                _standard[standard] = face = candidate with { Name = name };
                return face;
            }

            return face.Font.CanEncode(text) ? face : null;
        }

        private sealed record ResourceFont(CosName Name, CosObject Entry, PdfSimpleFont Font, string FamilyKey, bool Bold, bool Italic)
        {
            public AppearanceFont? Appearance { get; set; }
        }
    }

    /// <summary>A run's style resolved to what the content stream needs.</summary>
    private sealed record Resolved(Face Face, double Size, double[] Color, double Rise, bool Underline, bool LineThrough)
    {
        public double Ascent => Face.Font.Ascent * Size / 1000;

        public double Descent => -Math.Min(0, Face.Font.Descent) * Size / 1000;

        public double LineHeight => Math.Max(1000, Face.Font.Ascent - Face.Font.Descent) * Size / 1000;

        public double Measure(string text) => Face.Font.Measure(text) * Size / 1000;
    }

    /// <summary>A piece of a line in one style.</summary>
    private readonly record struct Piece(string Text, Resolved Style);

    /// <summary>A word: pieces with no break opportunity between them, and the space before it when it does not start a line.</summary>
    private sealed class Word
    {
        public List<Piece> Pieces { get; } = [];

        public Resolved? SpaceStyle { get; set; }

        public bool BreakBefore { get; set; }

        public double Width { get; set; }
    }

    /// <summary>A laid out line: its pieces, its width and its alignment.</summary>
    private sealed class Line(PdfTextJustification alignment, Resolved fallback)
    {
        public List<Piece> Pieces { get; } = [];

        public PdfTextJustification Alignment { get; } = alignment;

        public double Width { get; set; }

        public double Ascent => Pieces.Count == 0 ? fallback.Ascent : Pieces.Max(static piece => piece.Style.Ascent + Math.Max(0, piece.Style.Rise));

        public double Descent => Pieces.Count == 0 ? fallback.Descent : Pieces.Max(static piece => piece.Style.Descent + Math.Max(0, -piece.Style.Rise));

        public double Height => Pieces.Count == 0 ? fallback.LineHeight : Pieces.Max(static piece => piece.Style.LineHeight);

        public void Add(Piece piece)
        {
            Pieces.Add(piece);
            Width += piece.Style.Measure(piece.Text);
        }
    }

    /// <summary>The field-wide part of a rich text layout; <see cref="Write"/> lays it out in one widget's box.</summary>
    private sealed class RichLayout
    {
        private readonly RichTextString _rich;
        private readonly Dictionary<FaceKey, Face> _faces;
        private readonly double _defaultSize;
        private readonly double[] _defaultColor;
        private readonly PdfTextJustification _quadding;
        private readonly bool _multiline;
        private readonly Dictionary<RichTextStyle, Resolved> _resolved = [];
        private readonly Face _fallbackFace;

        public RichLayout(RichTextString rich, Dictionary<FaceKey, Face> faces, double defaultSize, double[] defaultColor, PdfTextJustification quadding, bool multiline)
        {
            _rich = rich;
            _faces = faces;
            _defaultSize = defaultSize;
            _defaultColor = defaultColor;
            _quadding = quadding;
            _multiline = multiline;
            _fallbackFace = faces.Values.FirstOrDefault()!;
        }

        public void Write(ContentWriter content, Box box)
        {
            if (_faces.Count == 0)
            {
                return;
            }

            List<Line> lines = LayOut(Math.Max(1, box.Width - (2 * TextPadding)));
            if (lines.Count == 0)
            {
                return;
            }

            // A multi-line field starts at the top; any other centers its one line on the box's height.
            double top = _multiline
                ? box.Top - TextPadding
                : box.Bottom + ((box.Height + lines[0].Height) / 2);
            var decorations = new List<(double X, double Y, double Width, double Thickness, double[] Color)>();
            Resolved? current = null;
            content.Operator("BT");
            foreach (Line line in lines)
            {
                double baseline = _multiline ? top - line.Ascent : top - line.Height + line.Descent;
                double x = line.Alignment switch
                {
                    PdfTextJustification.Centered => box.Left + ((box.Width - line.Width) / 2),
                    PdfTextJustification.Right => box.Left + box.Width - TextPadding - line.Width,
                    _ => box.Left + TextPadding,
                };
                for (int index = 0; index < line.Pieces.Count;)
                {
                    // Adjacent pieces in one style are one string.
                    Resolved style = line.Pieces[index].Style;
                    var text = new StringBuilder();
                    for (; index < line.Pieces.Count && ReferenceEquals(line.Pieces[index].Style, style); index++)
                    {
                        text.Append(line.Pieces[index].Text);
                    }

                    string shown = text.ToString();
                    double width = style.Measure(shown);
                    if (current is null || !ReferenceEquals(current.Face, style.Face) || current.Size != style.Size)
                    {
                        content.Name(style.Face.Name).Number(style.Size).Operator("Tf");
                    }

                    if (current is null || !current.Color.AsSpan().SequenceEqual(style.Color))
                    {
                        WriteColor(content, style.Color, stroking: false);
                    }

                    if ((current?.Rise ?? 0) != style.Rise)
                    {
                        content.Number(style.Rise).Operator("Ts");
                    }

                    content.Number(1).Number(0).Number(0).Number(1).Number(x).Number(baseline).Operator("Tm");
                    content.String(style.Face.Font.Encode(shown), style.Face.Font.IsHexadecimal).Operator("Tj");
                    double thickness = Math.Max(0.25, style.Size * 0.05);
                    if (style.Underline)
                    {
                        decorations.Add((x, baseline + style.Rise - (style.Size * 0.1) - (thickness / 2), width, thickness, style.Color));
                    }

                    if (style.LineThrough)
                    {
                        decorations.Add((x, baseline + style.Rise + (style.Size * 0.28) - (thickness / 2), width, thickness, style.Color));
                    }

                    current = style;
                    x += width;
                }

                top -= line.Height;
                if (top < box.Bottom - line.Height)
                {
                    break;
                }
            }

            content.Operator("ET");
            foreach ((double x, double y, double width, double thickness, double[] color) in decorations)
            {
                WriteColor(content, color, stroking: false);
                content.Rectangle(x, y, width, thickness).Operator("f");
            }
        }

        /// <summary>Breaks the paragraphs into lines no wider than <paramref name="limit"/> (one line for a field that is not multi-line).</summary>
        private List<Line> LayOut(double limit)
        {
            var lines = new List<Line>();
            if (!_multiline)
            {
                // Everything on one line: paragraphs and forced breaks become spaces.
                Line? single = null;
                foreach (RichTextParagraph paragraph in _rich.Paragraphs)
                {
                    single ??= new Line(paragraph.Style.TextAlign ?? _quadding, Resolve(paragraph.Style));
                    foreach (Word word in Words(paragraph))
                    {
                        if (word.Pieces.Count == 0)
                        {
                            continue;
                        }

                        if (single.Pieces.Count > 0)
                        {
                            Resolved space = word.SpaceStyle ?? word.Pieces[0].Style;
                            single.Add(new Piece(" ", space));
                        }

                        foreach (Piece piece in word.Pieces)
                        {
                            single.Add(piece);
                        }
                    }
                }

                if (single is not null)
                {
                    lines.Add(single);
                }

                return lines;
            }

            foreach (RichTextParagraph paragraph in _rich.Paragraphs)
            {
                PdfTextJustification alignment = paragraph.Style.TextAlign ?? _quadding;
                Resolved fallback = Resolve(paragraph.Style);
                var line = new Line(alignment, fallback);
                foreach (Word word in Words(paragraph))
                {
                    if (word.BreakBefore)
                    {
                        lines.Add(line);
                        line = new Line(alignment, fallback);
                    }

                    double space = line.Pieces.Count > 0 && word.SpaceStyle is { } spaceStyle ? spaceStyle.Measure(" ") : 0;
                    if (line.Pieces.Count > 0 && line.Width + space + word.Width > limit)
                    {
                        lines.Add(line);
                        line = new Line(alignment, fallback);
                        space = 0;
                    }

                    if (space > 0)
                    {
                        line.Add(new Piece(" ", word.SpaceStyle!));
                    }

                    if (word.Width <= limit)
                    {
                        foreach (Piece piece in word.Pieces)
                        {
                            line.Add(piece);
                        }

                        continue;
                    }

                    // A word wider than a line breaks between characters.
                    foreach (Piece piece in word.Pieces)
                    {
                        foreach (Rune rune in piece.Text.EnumerateRunes())
                        {
                            string character = rune.ToString();
                            if (line.Pieces.Count > 0 && line.Width + piece.Style.Measure(character) > limit)
                            {
                                lines.Add(line);
                                line = new Line(alignment, fallback);
                            }

                            line.Add(new Piece(character, piece.Style));
                        }
                    }
                }

                lines.Add(line);
            }

            return lines;
        }

        /// <summary>The words of a paragraph: a word may span runs, and a space or a forced break ends it.</summary>
        private List<Word> Words(RichTextParagraph paragraph)
        {
            var words = new List<Word>();
            Word? open = null;
            Resolved? pendingSpace = null;
            bool pendingBreak = false;
            foreach (RichTextRun run in paragraph.Runs)
            {
                if (run.Text == "\n")
                {
                    if (pendingBreak || open is null)
                    {
                        // A break at the start of the paragraph or right after another: an empty line.
                        words.Add(new Word { BreakBefore = pendingBreak });
                    }

                    open = null;
                    pendingSpace = null;
                    pendingBreak = true;
                    continue;
                }

                Resolved style = Resolve(run.Style);
                string[] parts = run.Text.Split(' ');
                for (int index = 0; index < parts.Length; index++)
                {
                    if (index > 0)
                    {
                        open = null;
                        pendingSpace = style;
                    }

                    if (parts[index].Length == 0)
                    {
                        continue;
                    }

                    if (open is null)
                    {
                        open = new Word { SpaceStyle = pendingSpace, BreakBefore = pendingBreak };
                        words.Add(open);
                        pendingSpace = null;
                        pendingBreak = false;
                    }

                    open.Pieces.Add(new Piece(parts[index], style));
                    open.Width += style.Measure(parts[index]);
                }
            }

            if (pendingBreak)
            {
                words.Add(new Word { BreakBefore = true });
            }

            return words;
        }

        private Resolved Resolve(in RichTextStyle style)
        {
            if (!_resolved.TryGetValue(style, out Resolved? resolved))
            {
                Face face = _faces.GetValueOrDefault(FaceKey.Of(style)) ?? _fallbackFace;
                double[] color = style.Color is { } rgb ? [rgb.Red, rgb.Green, rgb.Blue] : _defaultColor;
                _resolved[style] = resolved = new Resolved(face, style.FontSize ?? _defaultSize, color, style.BaselineShift ?? 0, style.Underline == true, style.LineThrough == true);
            }

            return resolved;
        }
    }
}
