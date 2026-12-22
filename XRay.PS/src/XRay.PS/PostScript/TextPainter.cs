using XRay.PS.Fonts;
using XRay.PS.Internal;
using XRay.PS.Rendering;

namespace XRay.PS.PostScript;

/// <summary>Shows strings: decodes the characters, draws each glyph or adds it to the path, and
/// moves the current point.</summary>
internal sealed class TextPainter(RenderModelBuilder builder, PsInterpreter interpreter)
{
    // A composite font may select composite fonts (PLRM 5.10); the reference allows five levels.
    private const int MaxFontDepth = 6;

    // Enough for the codes of every level below another; no more of the string is handed on.
    private const int MaxNestedBytes = 32;

    // A Type 3 glyph may show text in a Type 3 font, which PostScript bounds by its stacks.
    private const int MaxGlyphDepth = 32;

    private int _glyphDepth;
    private FontResource? _textLayerFont;

    // The glyphs that called setcachedevice and are one stencil, as those of a bitmap font are: the
    // procedure need not run again for the same size (PLRM 5.7.1). The programs of TeX's fonts unpack
    // the bitmap, a loop of thousands of operators, each time.
    private const int MaxStencils = 10_000;

    private readonly record struct StencilKey(PsDict Font, int Code, object Glyph, double A, double B, double C, double D);

    private readonly Dictionary<StencilKey, (ImageCommand Image, double Wx, double Wy)> _stencils = [];

    /// <summary>What <c>rootfont</c> returns: the composite font a glyph procedure runs for.</summary>
    public PsDict? Root { get; private set; }

    /// <summary>One character of a string: its font, with the matrices of the composite fonts it
    /// was reached through, its code and its glyph (a name, or a number in a CID font).</summary>
    private readonly record struct Character(LoadedFont Font, int Code, object Glyph);

    private enum Purpose
    {
        Paint,
        Path,
        Measure,
    }

    private static GraphicsState State(PsExecutionContext ctx) => ctx.GraphicsStateStack.Peek();

    // --- the operators ---

    /// <summary>Shows a string.</summary>
    /// <param name="ctx">The context.</param>
    /// <param name="text">The string.</param>
    /// <param name="adjust">Gives the displacement after a character from its index, its code and its
    /// own width.</param>
    /// <param name="between">Runs between two characters, with their codes on the stack (<c>kshow</c>).</param>
    /// <param name="toPath">Adds the outlines to the current path instead of painting.</param>
    public void Show(PsExecutionContext ctx, byte[] text, Func<int, int, (double X, double Y), (double X, double Y)>? adjust = null,
        PsProcedure? between = null, bool toPath = false)
    {
        var purpose = toPath ? Purpose.Path : Purpose.Paint;
        var run = new Run(builder);
        var decoder = new Decoder(ctx, PsFonts.Current(ctx));
        int index = 0, previous = -1;
        for (int at = 0; at < text.Length;)
        {
            Guard.Check();
            if (decoder.Next(text, ref at) is not { } character)
                continue;
            if (between is not null && index > 0)
            {
                run.Flush();
                ctx.OperandStack.Push((long)previous);
                ctx.OperandStack.Push((long)character.Code);
                interpreter.ExecuteProcedure(between, ctx);
                // The procedure may have set another font for the characters to come.
                var font = PsFonts.Current(ctx);
                if (!ReferenceEquals(font, decoder.Root))
                {
                    decoder = new Decoder(ctx, font);
                    character = decoder.Again(text, at, character);
                }
            }
            var width = Draw(ctx, character, purpose, run, decoder.Root);
            var move = adjust?.Invoke(index, character.Code, width) ?? width;
            if (Math.Abs(move.X - width.X) + Math.Abs(move.Y - width.Y) > 1e-9)
                run.Flush();
            TextOperators.AdvanceText(ctx, move.X, move.Y);
            previous = character.Code;
            index++;
        }
        run.Flush();
    }

    /// <summary><c>glyphshow</c>.</summary>
    public void ShowGlyph(PsExecutionContext ctx, object? glyph)
    {
        var dict = PsFonts.Current(ctx);
        var font = PsFonts.Load(ctx, dict);
        if (font.Type == 0)
            throw new PsError("invalidfont", "glyphshow with a composite font");
        object name = glyph switch
        {
            PsName n => n.Value,
            string s => s,
            _ when PsOps.IsNumeric(glyph) && font.IsCid => Py.Int(PsOps.ToDouble(glyph)),
            _ => throw new PsTypeError("glyphshow expects glyph name"),
        };
        var run = new Run(builder);
        var width = Draw(ctx, new Character(font, -1, name), Purpose.Paint, run, dict);
        run.Flush();
        TextOperators.AdvanceText(ctx, width.X, width.Y);
    }

    /// <summary><c>stringwidth</c>.</summary>
    public (double X, double Y) Measure(PsExecutionContext ctx, byte[] text)
    {
        double x = 0, y = 0;
        var decoder = new Decoder(ctx, PsFonts.Current(ctx));
        for (int at = 0; at < text.Length;)
        {
            Guard.Check();
            if (decoder.Next(text, ref at) is not { } character)
                continue;
            var width = Draw(ctx, character, Purpose.Measure, null, decoder.Root);
            x += width.X;
            y += width.Y;
        }
        return (x, y);
    }

    /// <summary><c>cshow</c>: runs a procedure for each character with its code and width on the
    /// stack and its base font as the current font.</summary>
    public void ForEachCharacter(PsExecutionContext ctx, byte[] text, PsProcedure procedure)
    {
        var root = PsFonts.Current(ctx);
        var decoder = new Decoder(ctx, root);
        for (int at = 0; at < text.Length;)
        {
            Guard.Check();
            if (decoder.Next(text, ref at) is not { } character)
                continue;
            var width = Draw(ctx, character, Purpose.Measure, null, root);
            ctx.OperandStack.Push(character.Glyph is long cid ? cid : character.Code);
            ctx.OperandStack.Push(width.X);
            ctx.OperandStack.Push(width.Y);
            TextOperators.SetFont(ctx, character.Font.Dict);
            interpreter.ExecuteProcedure(procedure, ctx);
        }
        TextOperators.SetFont(ctx, root);
    }

    // --- decoding (PLRM 5.10) ---

    private sealed class Decoder(PsExecutionContext ctx, PsDict root)
    {
        // The font a modal mapping (escape, shift) has selected, by composite font.
        private readonly Dictionary<PsDict, int> _selected = new(ReferenceEqualityComparer.Instance);

        // Descendants with their composite's matrix after their own.
        private readonly Dictionary<(PsDict Parent, PsDict Child), LoadedFont> _descendants = [];

        public PsDict Root => root;

        public Character? Next(byte[] text, ref int at) => Next(text, ref at, root, PsFonts.Load(ctx, root), 0);

        /// <summary>A character already read, in another font.</summary>
        public Character Again(byte[] text, int end, Character character)
        {
            if (PsFonts.Load(ctx, root).Type == 0 || end == 0)
                return character;
            int at = end - 1;
            return Next(text, ref at) ?? character;
        }

        private static int Number(PsDict dict, string key, int fallback) =>
            dict.Get(key) is { } value && PsOps.IsNumeric(value) ? (int)Math.Clamp(PsOps.ToDouble(value), -1, 0xFFFF) : fallback;

        private Character? Next(byte[] text, ref int at, PsDict dict, LoadedFont font, int depth)
        {
            if (font.Type != 0)
            {
                int code = text[at++];
                return font.IsCid ? new Character(font, code, (long)code) : new Character(font, code, font.NameOf(code));
            }
            if (depth >= MaxFontDepth)
                throw new PsError("invalidfont", "composite fonts nested too deep");
            int selector;
            switch (Number(dict, "FMapType", 2))
            {
                case 9:
                    return FromCMap(text, ref at, dict, depth);
                case 3 or 7:
                    int escape = Number(dict, "EscChar", 255);
                    bool wide = Number(dict, "FMapType", 3) == 7;
                    while (at < text.Length && text[at] == escape)
                    {
                        // The escape and the number after it select a font; two escapes in a row,
                        // with FMapType 7, one of the second 256.
                        int bank = 0;
                        at++;
                        if (wide && at < text.Length && text[at] == escape)
                        {
                            bank = 256;
                            at++;
                        }
                        if (at >= text.Length)
                            return null;
                        _selected[dict] = bank + text[at++];
                    }
                    if (at >= text.Length)
                        return null;
                    selector = _selected.GetValueOrDefault(dict);
                    break;
                case 8:
                    int shiftIn = Number(dict, "ShiftIn", 15), shiftOut = Number(dict, "ShiftOut", 14);
                    while (at < text.Length && (text[at] == shiftIn || text[at] == shiftOut))
                        _selected[dict] = text[at++] == shiftOut ? 1 : 0;
                    if (at >= text.Length)
                        return null;
                    selector = _selected.GetValueOrDefault(dict);
                    break;
                case 4:
                    selector = text[at] >> 7;
                    return Child(text, ref at, dict, selector, depth, text[at++] & 0x7F);
                case 5:
                {
                    if (at + 1 >= text.Length)
                    {
                        at = text.Length;
                        return null;
                    }
                    int pair = text[at] << 8 | text[at + 1];
                    at += 2;
                    return Child(text, ref at, dict, pair >> 7, depth, pair & 0x7F);
                }
                case 6:
                    return FromRanges(text, ref at, dict, depth);
                default:
                    // 8/8: one byte selects the font, the next is the character in it.
                    selector = text[at++];
                    if (at >= text.Length)
                        return null;
                    break;
            }
            return Child(text, ref at, dict, selector, depth, null);
        }

        // The descendant a selector stands for, and the character read by it, or given.
        private Character? Child(byte[] text, ref int at, PsDict dict, int selector, int depth, int? code)
        {
            if (Descendant(dict, Mapped(dict, selector)) is not { } child)
            {
                at += code is null ? 1 : 0;
                return null;
            }
            if (code is not { } given)
                return Next(text, ref at, child.Dict, child, depth + 1);
            // For another composite font it is the first byte of a sequence that goes on in the string.
            ReadOnlySpan<byte> rest = child.Type == 0 ? text.AsSpan(at, Math.Min(MaxNestedBytes, text.Length - at)) : [];
            int one = 0;
            var character = Next([(byte)given, .. rest], ref one, child.Dict, child, depth + 1);
            at += Math.Max(0, one - 1);
            return character;
        }

        private static int Mapped(PsDict dict, int selector) =>
            dict.Get("Encoding") is PsArray { Items: { } encoding } && selector >= 0 && selector < encoding.Count && PsOps.IsNumeric(encoding[selector])
                ? (int)Math.Clamp(PsOps.ToDouble(encoding[selector]), -1, int.MaxValue) : selector;

        private LoadedFont? Descendant(PsDict dict, int index)
        {
            if (dict.Get("FDepVector") is not PsArray vector || vector.Items.Count == 0)
                return null;
            if (index < 0 || index >= vector.Items.Count)
                index = 0;
            if (vector.Items[index] is not PsDict child)
                return null;
            if (_descendants.TryGetValue((dict, child), out var known))
                return known;
            var outer = PsFonts.MatrixOf(dict.Get("FontMatrix")) ?? Matrix.Identity;
            return _descendants[(dict, child)] = PsFonts.Load(ctx, outer == Matrix.Identity ? child : PsFonts.Transform(child, outer));
        }

        // FMapType 6: SubsVector gives the bytes of a code, less one, then the length of each range.
        private Character? FromRanges(byte[] text, ref int at, PsDict dict, int depth)
        {
            if (dict.Get("SubsVector") is not PsString { Length: > 0 } ranges)
                return null;
            int bytes = Math.Clamp(ranges.Span[0] + 1, 1, 4);
            if (at + bytes > text.Length)
            {
                at = text.Length;
                return null;
            }
            long code = 0;
            for (int i = 0; i < bytes; i++)
                code = code << 8 | text[at++];
            int selector = 0;
            for (int i = 1; i + bytes <= ranges.Length; i += bytes, selector++)
            {
                long length = 0;
                for (int k = 0; k < bytes; k++)
                    length = length << 8 | ranges.Span[i + k];
                if (length == 0)
                    length = 1L << 8 * bytes;
                if (code < length)
                    break;
                code -= length;
            }
            return Child(text, ref at, dict, selector, depth, (int)(code & 0xFF));
        }

        private Character? FromCMap(byte[] text, ref int at, PsDict dict, int depth)
        {
            var map = (dict.Get("CMap") as PsDict)?.Get("CodeMap") as CMapData ?? CMapData.Identity;
            var (code, selector, value) = map.Read(text, ref at);
            if (Descendant(dict, Mapped(dict, selector)) is not { } font)
                return null;
            switch (value)
            {
                case long number when font.Type == 0:
                    int one = 0;
                    return Next([(byte)number], ref one, font.Dict, font, depth + 1);
                case long cid when font.IsCid:
                    return new Character(font, (int)code, cid);
                case long character:
                    // A character code of the base font; one no byte can hold is a Unicode character.
                    return new Character(font, (int)character, character < 256 ? font.NameOf((int)character)
                        : "uni" + character.ToString("X4", System.Globalization.CultureInfo.InvariantCulture));
                case PsName name:
                    return new Character(font, (int)code, name.Value);
                case string name:
                    return new Character(font, (int)code, name);
                default:
                    return font.IsCid ? new Character(font, (int)code, 0L) : new Character(font, (int)code, ".notdef");
            }
        }
    }

    // --- drawing ---

    /// <summary>Consecutive glyphs of one font that follow each other by their own widths, which
    /// become one text command.</summary>
    private sealed class Run(RenderModelBuilder builder)
    {
        private readonly System.Text.StringBuilder _text = new();
        private string _font = "";
        private double _size;
        private Matrix _matrix = Matrix.Identity;
        private Paint? _paint;
        private Matrix _em = Matrix.Identity;

        public void Add(string text, string font, Matrix em, GraphicsState state)
        {
            if (_text.Length > 0 && (font != _font || em != _em))
                Flush();
            if (_text.Length == 0)
            {
                (_size, var shape) = TextOperators.SizeAndShape(em);
                var origin = TextOperators.Multiply(state.Ctm, state.TextMatrix);
                _matrix = shape is { } s ? TextOperators.Multiply(origin, s) : origin;
                (_font, _em, _paint) = (font, em, state.FillPaint);
            }
            _text.Append(text);
        }

        public void Flush()
        {
            if (_text.Length > 0)
                builder.AddText(_text.ToString(), _font, _size, _matrix, _paint);
            _text.Clear();
        }
    }

    /// <summary>Draws a character at the current point; returns its width in user space.</summary>
    private (double X, double Y) Draw(PsExecutionContext ctx, Character character, Purpose purpose, Run? run, PsDict root)
    {
        var font = character.Font;
        if (font.Type == 3 || font.Type == 10)
        {
            run?.Flush();
            return DrawProcedure(ctx, character, purpose, root);
        }
        var state = State(ctx);
        if (Find(ctx, character) is { } found)
        {
            var shape = found.Glyph.Shape;
            double units = font.Program!.Glyphs.UnitsPerEm;
            double advance = shape.AdvanceX, shift = 0;
            if (font.Dict.Get("Metrics") is PsDict metrics)
                (advance, shift) = Metrics(font, metrics, character.Glyph, shape);
            var width = font.Vector(advance / units, shape.AdvanceY / units);
            if (IsVertical(root))
                return Vertical(ctx, character, found.Glyph, purpose, run, width);
            Paint(ctx, font, found.Glyph, purpose, run, shift / units, 0);
            if (advance != shape.AdvanceX || shift != 0 || shape.AdvanceY != 0 || found.Glyph.Character.Length == 0)
                run?.Flush();
            return width;
        }
        // A font the interpreter supplies, or a glyph the font does not have.
        if (BuiltIn(ctx, character) is not { } glyph)
            return font.IsCid ? font.Vector(1.0, 0) : (0, 0);
        var (text, thousandths) = PsFonts.Describe(glyph.Font, glyph.Name);
        if (font.Dict.Get("Metrics") is PsDict own)
            (thousandths, _) = Metrics(font, own, character.Glyph, new GlyphShape([], thousandths));
        if (text is null && glyph.Font.Substitute && character.Code is > 32 and < 127 or > 160 && !PsFonts.IsSymbolic(glyph.Font.Name))
            text = Py.Chr(character.Code); // a name of the missing font's own: its code is the best guess
        var step = font.Vector(thousandths / 1000.0, 0);
        if (text is null || purpose == Purpose.Measure)
            return step;
        if (purpose == Purpose.Path || PaintType(font) == 2)
        {
            run?.Flush();
            Outline(ctx, font, OutlineOf(ctx, glyph.Font, text, thousandths), purpose, 0, 0);
            return step;
        }
        if (!ctx.CharpathMode)
            run!.Add(text, glyph.Font.Name, font.EmMatrix, state);
        // No installed font has the widths of these two, so each character is placed.
        if (PsFonts.IsSymbolic(glyph.Font.Name) || font.Dict.Get("Metrics") is PsDict || state.CharSpacing != 0)
            run!.Flush();
        return state.CharSpacing != 0 || state.WordSpacing != 0 ? (step.X + state.CharSpacing + (text == " " ? state.WordSpacing : 0), step.Y) : step;
    }

    // PLRM 5.9.2: a number is the width; an array of two or four the side bearing and the width.
    private static (double Advance, double Shift) Metrics(LoadedFont font, PsDict metrics, object glyph, GlyphShape shape)
    {
        double scale = font.Type is 42 or 11 ? font.Program?.Glyphs.UnitsPerEm ?? 1.0 : 1.0;
        var value = metrics.Get(glyph);
        if (value is not null && PsOps.IsNumeric(value))
            return (PsOps.ToDouble(value) * scale, 0);
        if (value is PsArray { Items: { Count: 2 or 4 } items } && items.All(PsOps.IsNumeric))
            return (PsOps.ToDouble(items[items.Count / 2]) * scale, PsOps.ToDouble(items[0]) * scale - shape.BearingX);
        return (shape.AdvanceX, 0);
    }

    private static int PaintType(LoadedFont font) => font.Dict.Get("PaintType") is { } value && PsOps.IsNumeric(value) ? (int)Math.Clamp(PsOps.ToDouble(value), 0, 9) : 0;

    private static bool IsVertical(PsDict root) => root.Get("WMode") is { } mode && PsOps.IsNumeric(mode) && PsOps.ToDouble(mode) == 1;

    // Writing mode 1 without metrics of its own (PLRM 5.11.1 gives the defaults of CID fonts): the
    // character hangs centred below the current point, and the next one em further down.
    private (double X, double Y) Vertical(PsExecutionContext ctx, Character character, ProgramFont.Glyph glyph, Purpose purpose, Run? run, (double X, double Y) width)
    {
        double units = character.Font.Program!.Glyphs.UnitsPerEm;
        run?.Flush();
        Paint(ctx, character.Font, glyph, purpose, run, -glyph.Shape.AdvanceX / units / 2, -0.88);
        run?.Flush();
        return character.Font.Vector(0, -1);
    }

    private (ProgramFont.Glyph Glyph, bool Exact)? Find(PsExecutionContext ctx, Character character)
    {
        var font = character.Font;
        if (font.Program is not { } program)
            return null;
        if (character.Glyph is long cid)
            return program.FindCid(cid, () => TextOf(ctx, font, character)) is { } byNumber ? (byNumber, true) : null;
        string name = (string)character.Glyph;
        object? description = font.CharStrings?.Get(name);
        if (description is null && font.Type == 42)
        {
            // Without CharStrings, or an entry in them, the font's own character map is asked.
            string? text = TextOperators.GlyphNameToUnicode(name);
            description = text is { Length: 1 } && program.IndexOf(text[0]) is { } index ? (long)index : null;
        }
        if (program.Find(name, description, () => TextOf(ctx, font, character)) is { } found)
            return (found, true);
        if (description is BuiltInGlyph)
            return null;
        return program.Find(".notdef", font.CharStrings?.Get(".notdef"), () => "") is { } missing ? (missing, false) : null;
    }

    // The text a glyph of a program's font stands for: what FontInfo says (the printer drivers put
    // GlyphNames2Unicode there), what its name says, or else its code when that is a letter.
    private static string? TextOf(PsExecutionContext ctx, LoadedFont font, Character character)
    {
        if (((font.Dict.Get("FontInfo") as PsDict)?.Get("GlyphNames2Unicode") as PsDict)?.Get(character.Glyph) is PsString { Length: >= 2 } known)
            return System.Text.Encoding.BigEndianUnicode.GetString(known.Span[..(known.Length & ~1)]);
        if (character.Glyph is not string name || name == ".notdef")
            return null;
        if (TextOperators.GlyphNameToUnicode(name) is { Length: > 0 } text)
            return text;
        return character.Code is > 32 and < 127 or > 160 and < 256 ? Py.Chr(character.Code) : null;
    }

    private static BuiltInGlyph? BuiltIn(PsExecutionContext ctx, Character character)
    {
        var font = character.Font;
        if (character.Glyph is not string name)
            return null;
        if (font.CharStrings?.Get(name) is BuiltInGlyph glyph)
            return glyph;
        // A name the dictionary lacks but the font may still have (uni0411), or .notdef.
        foreach (string known in (string[])[".notdef", "space"])
        {
            if (font.CharStrings?.Get(known) is BuiltInGlyph other)
                return other with { Name = name };
        }
        // A font without glyphs of any kind: the interpreter's font of that name.
        if (font.Program is null && ctx.FontResolver is { } resolver && PsFonts.TextOf(font.Dict.Get("FontName") ?? font.Dict.Get("CIDFontName")) is { Length: > 0 } fontName)
            return new BuiltInGlyph(resolver.Resolve(fontName), name);
        return null;
    }

    private void Paint(PsExecutionContext ctx, LoadedFont font, ProgramFont.Glyph glyph, Purpose purpose, Run? run, double dx, double dy)
    {
        if (purpose == Purpose.Measure || ctx.CharpathMode)
            return;
        if (purpose == Purpose.Path || PaintType(font) == 2)
        {
            run?.Flush();
            double units = font.Program!.Glyphs.UnitsPerEm;
            Outline(ctx, font, Scale(glyph.Shape.Contours, units), purpose, dx, dy);
            return;
        }
        if (glyph.Character.Length == 0)
            return;
        var em = font.EmMatrix;
        if (dx != 0 || dy != 0)
        {
            run!.Flush();
            var (x, y) = font.Vector(dx, dy);
            em = em with { E = em.E + x, F = em.F + y };
        }
        run!.Add(glyph.Character, font.Program!.Glyphs.Name, em, State(ctx));
    }

    private static List<List<GlyphPoint>> Scale(List<List<GlyphPoint>> contours, double units) =>
        contours.ConvertAll(c => c.ConvertAll(p => new GlyphPoint(p.X / units, p.Y / units, p.OnCurve)));

    // The outline of a glyph of an interpreter font; when no installed font has it, a box.
    private static List<List<GlyphPoint>> OutlineOf(PsExecutionContext ctx, FontResource font, string text, double thousandths)
    {
        if (TextOperators.ResolveTtfFont(ctx, font.Name) is { } outlines)
        {
            int gid = Encodings.GlyphOf(outlines, font.Name, Py.Ord(text));
            if (gid != 0 || text == " ")
                return Scale(outlines.GlyphOutline(gid), Math.Max(1, outlines.UnitsPerEm));
        }
        if (text == " ")
            return [];
        double right = thousandths / 1000.0;
        return [[new(0, 0, true), new(right, 0, true), new(right, 0.7, true), new(0, 0.7, true)]];
    }

    // Adds an outline to the path, or strokes it for a font of PaintType 2.
    private void Outline(PsExecutionContext ctx, LoadedFont font, List<List<GlyphPoint>> contours, Purpose purpose, double dx, double dy)
    {
        if (ctx.CharpathMode && purpose != Purpose.Path)
            return;
        var state = State(ctx);
        var matrix = TextOperators.Multiply(TextOperators.Multiply(state.Ctm, state.TextMatrix), font.EmMatrix);
        var segments = new List<PathSegment>();
        foreach (var contour in contours)
            AddContour(segments, contour, p => new Point(
                matrix.A * (p.X + dx) + matrix.C * (p.Y + dy) + matrix.E, matrix.B * (p.X + dx) + matrix.D * (p.Y + dy) + matrix.F));
        if (purpose == Purpose.Path)
        {
            GraphicsOperators.AppendPath(state.CurrentPath, segments);
            return;
        }
        // StrokeWidth is in glyph space.
        double width = font.Dict.Get("StrokeWidth") is { } value && PsOps.IsNumeric(value) ? PsOps.ToDouble(value) : 0;
        double em = font.Type is 42 or 11 ? 1.0 : font.Program?.Glyphs.UnitsPerEm ?? 1000.0;
        double scale = Math.Sqrt(Math.Abs(matrix.A * matrix.D - matrix.B * matrix.C));
        builder.AddPath(new RenderPath(segments), new StrokeStyle(width / em * scale, state.LineCap, state.LineJoin, state.MiterLimit, [], 0), null,
            strokePaint: state.FillPaint);
    }

    // The quadratic contour as cubic segments; between two control points lies an implied point.
    private static void AddContour(List<PathSegment> segments, List<GlyphPoint> contour, Func<GlyphPoint, Point> map)
    {
        if (contour.Count < 2)
            return;
        static GlyphPoint Middle(GlyphPoint a, GlyphPoint b) => new((a.X + b.X) / 2, (a.Y + b.Y) / 2, true);
        int first = contour.FindIndex(p => p.OnCurve);
        var start = first >= 0 ? contour[first] : Middle(contour[^1], contour[0]);
        int from = first >= 0 ? first + 1 : 0;
        int count = first >= 0 ? contour.Count - 1 : contour.Count;
        segments.Add(new PathSegment(PathSegmentKind.Move, [map(start)]));
        var current = start;
        void Curve(GlyphPoint control, GlyphPoint end)
        {
            var c1 = new GlyphPoint(current.X + 2.0 / 3 * (control.X - current.X), current.Y + 2.0 / 3 * (control.Y - current.Y), false);
            var c2 = new GlyphPoint(end.X + 2.0 / 3 * (control.X - end.X), end.Y + 2.0 / 3 * (control.Y - end.Y), false);
            segments.Add(new PathSegment(PathSegmentKind.Curve, [map(c1), map(c2), map(end)]));
            current = end;
        }
        GlyphPoint? pending = null;
        for (int i = 0; i < count; i++)
        {
            var point = contour[(from + i) % contour.Count];
            if (!point.OnCurve)
            {
                if (pending is { } before)
                    Curve(before, Middle(before, point));
                pending = point;
                continue;
            }
            if (pending is { } control)
                Curve(control, point);
            else
                segments.Add(new PathSegment(PathSegmentKind.Line, [map(point)]));
            current = point;
            pending = null;
        }
        if (pending is { } last)
            Curve(last, start);
        segments.Add(PathSegment.ClosePath());
    }

    // --- Type 3 (PLRM 5.7) ---

    private (double X, double Y) DrawProcedure(PsExecutionContext ctx, Character character, Purpose purpose, PsDict root)
    {
        var font = character.Font;
        object? procedure = font.Dict.Get("BuildGlyph");
        object? argument = character.Glyph is string name ? new PsName(name, true) : character.Glyph;
        bool descriptions = false;
        if (procedure is not PsProcedure && font.Dict.Get("CIDFontType") is 4L)
            procedure = BitmapFonts.BuildGlyph;
        if (procedure is not PsProcedure)
        {
            procedure = font.Dict.Get("BuildChar");
            argument = (long)character.Code;
        }
        if (procedure is not PsProcedure)
        {
            // Neither, against the reference: the glyph descriptions themselves are run.
            procedure = (font.Dict.Get("CharProcs") as PsDict)?.Get(character.Glyph);
            descriptions = true;
        }
        if (procedure is not PsProcedure build)
            return (0, 0);
        if (_glyphDepth >= MaxGlyphDepth)
            throw new PsError("limitcheck", "Type 3 glyphs nested too deep");

        var outer = State(ctx);
        var glyphCtm = TextOperators.Multiply(TextOperators.Multiply(outer.Ctm, outer.TextMatrix), font.EmMatrix);
        var key = new StencilKey(font.Dict, character.Code, character.Glyph, glyphCtm.A, glyphCtm.B, glyphCtm.C, glyphCtm.D);
        bool cacheable = purpose != Purpose.Path && !ctx.CharpathMode && _glyphDepth == 0;
        if (cacheable && _stencils.TryGetValue(key, out var known))
        {
            var vector = font.Vector(known.Wx, known.Wy);
            if (purpose == Purpose.Paint)
            {
                var m = known.Image.Matrix;
                builder.AddImage(known.Image.ImageId, known.Image.Width, known.Image.Height,
                    m with { E = m.E + glyphCtm.E, F = m.F + glyphCtm.F }, true, outer.FillPaint);
                AddTextLayer(ctx, character, vector);
            }
            return vector;
        }
        int depth = ctx.GraphicsStateStack.Count, dictionaries = ctx.DictionaryStack.Count;
        int operands = ctx.OperandStack.Count;
        long drawn = builder.Drawn;
        var state = outer.Clone();
        ctx.GraphicsStateStack.Push(state);
        state.Ctm = glyphCtm;
        state.TextMatrix = Matrix.Identity;
        state.TextLineMatrix = Matrix.Identity;
        state.CurrentPath = new RenderPath();
        state.CurrentPoint = null;
        state.Type3CharWidth = null;
        state.Type3CacheBBox = null;
        var (previousRoot, previousFlag, previousMode, previousOutline) = (Root, ctx.InType3Glyph, ctx.CharpathMode, ctx.CharpathOutline);
        var outline = new List<PathSegment>();
        Root = root;
        ctx.InType3Glyph = true;
        if (purpose == Purpose.Path)
            (ctx.CharpathMode, ctx.CharpathOutline) = (true, outline);
        else if (purpose == Purpose.Measure)
            builder.Muted++;
        int texts = builder.TextCount;
        _glyphDepth++;
        (double Wx, double Wy)? stated;
        try
        {
            if (descriptions)
            {
                ctx.DictionaryStack.Push(font.Dict);
            }
            else
            {
                ctx.OperandStack.Push(font.Dict);
                ctx.OperandStack.Push(argument);
            }
            interpreter.ExecuteProcedure(build, ctx);
        }
        finally
        {
            _glyphDepth--;
            if (purpose == Purpose.Measure)
                builder.Muted--;
            Root = previousRoot;
            (ctx.InType3Glyph, ctx.CharpathMode, ctx.CharpathOutline) = (previousFlag, previousMode, previousOutline);
            // The procedure ran as between gsave and grestore, whatever it left behind.
            stated = state.Type3CharWidth;
            while (ctx.GraphicsStateStack.Count > depth)
                ctx.GraphicsStateStack.Pop();
            if (descriptions)
            {
                while (ctx.DictionaryStack.Count > dictionaries)
                    ctx.DictionaryStack.Pop();
            }
            builder.SetClip(State(ctx).Clip);
        }
        var width = stated is { } w ? font.Vector(w.Wx, w.Wy) : (0.0, 0.0);
        if (cacheable && purpose == Purpose.Paint && stated is { } advance && state.Type3CacheBBox is not null && builder.Drawn == drawn + 1
            && builder.LastImage is { Mask: true } stencil && ReferenceEquals(builder.LastImageClip, outer.Clip)
            && Equals(stencil.MaskPaint, outer.FillPaint) && ctx.OperandStack.Count == operands)
        {
            if (_stencils.Count >= MaxStencils)
                _stencils.Clear();
            var m = stencil.Matrix;
            _stencils[key] = (stencil with { Matrix = m with { E = m.E - glyphCtm.E, F = m.F - glyphCtm.F } }, advance.Wx, advance.Wy);
        }
        if (purpose == Purpose.Path)
            GraphicsOperators.AppendPath(State(ctx).CurrentPath, outline);
        else if (purpose == Purpose.Paint && !ctx.CharpathMode && _glyphDepth == 0 && builder.TextCount == texts)
            AddTextLayer(ctx, character, width);
        return width;
    }

    // The glyph is a drawing; its text goes under it unseen, so that a PDF can be searched. It is
    // set in Helvetica at the size that makes it as wide as the glyph.
    private void AddTextLayer(PsExecutionContext ctx, Character character, (double X, double Y) width)
    {
        if (TextOf(ctx, character.Font, character) is not { Length: > 0 } text || ctx.FontResolver is null)
            return;
        double length = Py.Hypot(width.X, width.Y);
        if (length <= 0 || !double.IsFinite(length))
            return;
        // Looking a font up can mean searching the machine for it, and this is per glyph.
        var helvetica = _textLayerFont ??= ctx.FontResolver.Resolve("Helvetica");
        double natural = 0;
        foreach (char c in text)
        {
            if (!Encodings.StandardCharacters.Contains(c))
                return;
            natural += helvetica.CodeWidths is not null && helvetica.CodeWidths.TryGetValue(c, out double w) && w > 0 ? w / helvetica.UnitsPerEm : 0.5;
        }
        double size = length / natural;
        var state = State(ctx);
        var along = new Matrix(width.X / length, width.Y / length, -width.Y / length, width.X / length, 0, 0);
        builder.AddCommand(new TextCommand(text, "Helvetica", size,
            TextOperators.Multiply(TextOperators.Multiply(state.Ctm, state.TextMatrix), along), Rendering.Paint.Gray(0)) { Invisible = true });
    }
}
