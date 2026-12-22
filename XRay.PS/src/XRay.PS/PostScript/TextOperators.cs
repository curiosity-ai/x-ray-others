// Ported from ps/text_ops.py and since rewritten around the font dictionary: the show operators,
// the font operators, Type 3 glyph procedures, composite (Type 0) and CID-keyed fonts, and the
// CMap operators (PLRM chapter 5).

using XRay.PS.Fonts;
using XRay.PS.Internal;
using XRay.PS.Rendering;

namespace XRay.PS.PostScript;

/// <summary>Registers the text and font operators.</summary>
/// <remarks>
/// Deviation from the original, which reduced every font to a name, a size and widths by code: a
/// font is its dictionary here, as in PostScript. The full FontMatrix is applied, glyphs are found
/// by the name the encoding gives them, the glyph descriptions of a font the program brings are
/// drawn, and a program may read, copy and change the dictionary.
/// </remarks>
public static class TextOperators
{
    internal static readonly HashSet<string> StandardFonts =
    [
        "Helvetica", "Helvetica-Bold", "Helvetica-Oblique", "Helvetica-BoldOblique",
        "Times-Roman", "Times-Bold", "Times-Italic", "Times-BoldItalic",
        "Courier", "Courier-Bold", "Courier-Oblique", "Courier-BoldOblique",
        "Symbol", "ZapfDingbats",
    ];

    private static readonly Dictionary<string, TrueTypeFont> TtfCache = new(StringComparer.Ordinal);

    public static void Register(OperatorRegistry registry, RenderModelBuilder builder, FontResolver fontResolver)
    {
        var interpreter = new PsInterpreter(registry);
        var text = new TextPainter(builder, interpreter);
        registry.Register("show", ctx => text.Show(ctx, PopString(ctx)), 1);
        registry.Register("ashow", ctx => OpWidthShow(ctx, text, every: true, some: false), 3);
        registry.Register("widthshow", ctx => OpWidthShow(ctx, text, every: false, some: true), 4);
        registry.Register("awidthshow", ctx => OpWidthShow(ctx, text, every: true, some: true), 6);
        registry.Register("xshow", ctx => OpXyShow(ctx, text, interpreter, "x"), 2);
        registry.Register("yshow", ctx => OpXyShow(ctx, text, interpreter, "y"), 2);
        registry.Register("xyshow", ctx => OpXyShow(ctx, text, interpreter, "xy"), 2);
        registry.Register("kshow", ctx =>
        {
            byte[] shown = PopString(ctx);
            text.Show(ctx, shown, between: PopProcedure(ctx));
        }, 2);
        registry.RegisterFallback("cshow", ctx =>
        {
            byte[] shown = PopString(ctx);
            text.ForEachCharacter(ctx, shown, PopProcedure(ctx));
        }, 2);
        registry.Register("glyphshow", ctx => text.ShowGlyph(ctx, ctx.OperandStack.Pop()), 1);
        registry.Register("stringwidth", ctx =>
        {
            var (x, y) = text.Measure(ctx, PopString(ctx));
            ctx.OperandStack.Push(x);
            ctx.OperandStack.Push(y);
        }, 1);
        registry.Register("charpath", ctx =>
        {
            ctx.OperandStack.Pop(); // for stroking or filling: the outline is the same
            text.Show(ctx, PopString(ctx), toPath: true);
        }, 2);

        registry.Register("setfont", ctx => SetFont(ctx, PopFont(ctx)), 1);
        registry.Register("currentfont", ctx => ctx.OperandStack.Push(State(ctx).FontDict is null && State(ctx).Font is null
            ? PsFonts.Dictionary(ctx, fontResolver.Resolve("Courier")) : PsFonts.Current(ctx)));
        registry.RegisterFallback("rootfont", ctx => ctx.OperandStack.Push(text.Root ?? PsFonts.Current(ctx)));
        registry.Register("findfont", ctx =>
        {
            var key = ctx.OperandStack.Pop();
            ctx.OperandStack.Push(FindFont(ctx, fontResolver, key));
        }, 1);
        registry.Register("definefont", OpDefineFont, 2);
        registry.RegisterFallback("undefinefont", ctx =>
        {
            if (ctx.OperandStack.Pop() is { } key)
                Directory(ctx).Items.Remove(BaseOperators.CoerceKey(key));
        }, 1);
        registry.Register("scalefont", ctx =>
        {
            double size = PopNumber(ctx);
            ctx.OperandStack.Push(PsFonts.Transform(PopFont(ctx), new Matrix(size, 0, 0, size, 0, 0)));
        }, 2);
        registry.Register("makefont", ctx =>
        {
            var matrix = PopMatrix(ctx);
            ctx.OperandStack.Push(PsFonts.Transform(PopFont(ctx), matrix));
        }, 2);
        registry.Register("selectfont", ctx =>
        {
            Matrix matrix;
            if (PsOps.IsNumeric(ctx.OperandStack.Peek()))
            {
                double size = PopNumber(ctx);
                matrix = new Matrix(size, 0, 0, size, 0, 0);
            }
            else
            {
                matrix = PopMatrix(ctx);
            }
            SetFont(ctx, PsFonts.Transform(FindFont(ctx, fontResolver, ctx.OperandStack.Pop()), matrix));
        }, 2);
        registry.Register("composefont", ctx => OpComposeFont(ctx, interpreter), 3);

        RegisterCMapOperators(registry, interpreter);
        registry.RegisterFallback("StartData", ctx => OpStartData(ctx, interpreter), 2);

        registry.Register("setcharwidth", ctx => { double wy = PopNumber(ctx); double wx = PopNumber(ctx); State(ctx).Type3CharWidth = (wx, wy); }, 2);
        registry.Register("setcachedevice", OpSetCacheDevice, 6);
        registry.Register("setcachedevice2", ctx =>
        {
            for (int i = 0; i < 4; i++)
                PopNumber(ctx); // the vertical metrics
            OpSetCacheDevice(ctx);
        }, 10);

        if (registry.Get("moveto") is null)
        {
            registry.Register("moveto", ctx =>
            {
                double y = PopNumber(ctx);
                double x = PopNumber(ctx);
                State(ctx).TextMatrix = new Matrix(1.0, 0.0, 0.0, 1.0, x, y);
                State(ctx).TextLineMatrix = State(ctx).TextMatrix;
            }, 2);
        }
        if (registry.Get("rmoveto") is null)
        {
            registry.Register("rmoveto", ctx =>
            {
                double y = PopNumber(ctx);
                double x = PopNumber(ctx);
                AdvanceText(ctx, x, y);
            }, 2);
        }
    }

    private static GraphicsState State(PsExecutionContext ctx) => ctx.GraphicsStateStack.Peek();

    // --- show variants ---

    private static void OpWidthShow(PsExecutionContext ctx, TextPainter text, bool every, bool some)
    {
        byte[] shown = PopString(ctx);
        double ax = 0, ay = 0, cx = 0, cy = 0;
        if (every)
        {
            ay = PopNumber(ctx);
            ax = PopNumber(ctx);
        }
        long target = -1;
        if (some)
        {
            // The character is an integer code; the original took a one-character string.
            var character = ctx.OperandStack.Pop();
            target = character switch
            {
                PsString s => s.Length > 0 ? s.Span[0] : -1,
                _ when PsOps.IsNumeric(character) => Py.Int(PsOps.ToDouble(character)),
                _ => throw new PsTypeError("character code expected"),
            };
            cy = PopNumber(ctx);
            cx = PopNumber(ctx);
        }
        text.Show(ctx, shown, adjust: (_, code, w) => code == target ? (w.X + ax + cx, w.Y + ay + cy) : (w.X + ax, w.Y + ay));
    }

    // xshow, yshow, xyshow (PLRM chapter 8): each character is followed by the displacement given
    // for it, not by its own width.
    private static void OpXyShow(PsExecutionContext ctx, TextPainter text, PsInterpreter interpreter, string mode)
    {
        var operand = ctx.OperandStack.Pop();
        byte[] shown = PopString(ctx);
        var numbers = operand switch
        {
            PsString encoded => GraphicsOperators.NumberString(encoded),
            PsArray array => Numbers(ctx, interpreter, array.Items),
            PsProcedure procedure => Numbers(ctx, interpreter, procedure.Items),
            _ => throw new PsTypeError("adjustment array expected"),
        };
        int step = mode == "xy" ? 2 : 1;
        text.Show(ctx, shown, adjust: (index, _, w) =>
        {
            // Real files leave out the last displacement; the character's own width stands in.
            if ((index + 1L) * step > numbers.Count)
                return w;
            return mode switch
            {
                "x" => (numbers[index], 0.0),
                "y" => (0.0, numbers[index]),
                _ => (numbers[index * 2], numbers[index * 2 + 1]),
            };
        });
    }

    private static List<double> Numbers(PsExecutionContext ctx, PsInterpreter interpreter, List<object?> values)
    {
        if (values.All(PsOps.IsNumeric))
            return values.ConvertAll(PsOps.ToDouble);
        // As the original: an array written with braces may hold names, which are looked up.
        int baseline = ctx.OperandStack.Count;
        foreach (var item in values.ToArray())
        {
            if (PsOps.IsNumeric(item))
                ctx.OperandStack.Push(item);
            else
                interpreter.ExecuteObject(item, ctx);
        }
        var result = new List<double>();
        while (ctx.OperandStack.Count > baseline)
            result.Add(PopNumber(ctx));
        result.Reverse();
        return result;
    }

    // --- fonts ---

    private static PsDict Directory(PsExecutionContext ctx)
    {
        if (ctx.Systemdict.Get("FontDirectory") is PsDict directory)
            return directory;
        directory = new PsDict { Global = true };
        ctx.Systemdict.Items["FontDirectory"] = directory;
        return directory;
    }

    private static PsDict FindFont(PsExecutionContext ctx, FontResolver resolver, object? key)
    {
        if (key is PsDict dict)
            return dict;
        if (key is null or PsMark)
            throw new PsTypeError("font name expected");
        var directory = Directory(ctx);
        object name = BaseOperators.CoerceKey(key);
        if (directory.Items.TryGetValue(name, out var defined) && defined is PsDict known)
            return known;
        if (PsFonts.TextOf(name) is not { Length: > 0 } text)
            throw new PsError("invalidfont", $"no font {PsOps.Str(name)}");
        var found = PsFonts.Dictionary(ctx, resolver.Resolve(text));
        directory.Items[name] = found;
        return found;
    }

    private static void OpDefineFont(PsExecutionContext ctx)
    {
        if (ctx.OperandStack.Pop() is not PsDict font)
            throw new PsTypeError("definefont expects dictionary");
        // Any object can be the key (dvips uses the font dictionary itself).
        if (ctx.OperandStack.Pop() is not { } key || key is PsMark)
            throw new PsTypeError("definefont expects name key");
        DefineFont(ctx, key, font);
        ctx.OperandStack.Push(font);
    }

    internal static void DefineFont(PsExecutionContext ctx, object key, PsDict font)
    {
        ctx.Touch(font);
        font.Items["FID"] = new PsFontId(font);
        if (font.Get("FontName") is null && PsFonts.TextOf(key) is { } name && font.Get("CIDFontName") is null)
            font.Items["FontName"] = new PsName(name, true);
        var directory = Directory(ctx);
        ctx.Touch(directory);
        directory.Items[BaseOperators.CoerceKey(key)] = font;
    }

    /// <summary><c>setfont</c>.</summary>
    internal static void SetFont(PsExecutionContext ctx, PsDict font)
    {
        var state = State(ctx);
        state.FontDict = font;
        var em = PsFonts.Load(ctx, font).EmMatrix;
        var (size, shape) = SizeAndShape(em);
        state.FontSize = size;
        state.FontShape = shape;
        state.Font = null;
    }

    /// <summary>Splits a font's matrix into a size and what is left: a flip, a slant, a
    /// translation; null when it is the size alone.</summary>
    internal static (double Size, Matrix? Shape) SizeAndShape(Matrix em)
    {
        double size = Math.Max(Py.Hypot(em.A, em.B), 0.0);
        if (size == 0)
            size = Py.Hypot(em.C, em.D);
        if (size == 0 || !double.IsFinite(size))
            return (1.0, new Matrix(0, 0, 0, 0, 0, 0));
        var shape = new Matrix(em.A / size, em.B / size, em.C / size, em.D / size, em.E, em.F);
        bool plain = Math.Abs(shape.A - 1) < 1e-9 && Math.Abs(shape.D - 1) < 1e-9 && Math.Abs(shape.B) < 1e-9 && Math.Abs(shape.C) < 1e-9 && shape.E == 0 && shape.F == 0;
        return (Math.Round(size, 12), plain ? null : shape);
    }

    private static PsDict PopFont(PsExecutionContext ctx) => ctx.OperandStack.Pop() switch
    {
        PsDict font => font,
        FontResource resource => PsFonts.Dictionary(ctx, resource),
        _ => throw new PsTypeError("font expected"),
    };

    // name cmap [font ...] composefont (PLRM chapter 8).
    private static void OpComposeFont(PsExecutionContext ctx, PsInterpreter interpreter)
    {
        var descendants = ctx.OperandStack.Pop() switch
        {
            PsArray array => array.Items,
            PsProcedure procedure => procedure.Items,
            { } one => [one],
            _ => throw new PsTypeError("font array expected"),
        };
        var map = ctx.OperandStack.Pop();
        var key = ctx.OperandStack.Pop() ?? throw new PsTypeError("font name expected");
        object? Resource(object? name, string category)
        {
            if (name is PsDict)
                return name;
            ctx.OperandStack.Push(name);
            ctx.OperandStack.Push(new PsName(category, true));
            interpreter.ExecuteOperator("findresource", ctx);
            return ctx.OperandStack.Pop();
        }
        var fonts = new List<object?>();
        foreach (var item in descendants)
        {
            object? font = item;
            if (item is not PsDict)
                font = Resource(item, BaseOperators.ResourceStore(ctx).TryGetValue("CIDFont", out var cid) && cid.Items.ContainsKey(BaseOperators.CoerceKey(item)) ? "CIDFont" : "Font");
            fonts.Add(font);
        }
        var cmap = Resource(map, "CMap") as PsDict;
        var composite = new PsDict();
        composite.Items["FontType"] = 0L;
        composite.Items["FMapType"] = 9L;
        composite.Items["FontMatrix"] = PsFonts.ToArray(Matrix.Identity);
        composite.Items["FontName"] = new PsName(PsFonts.TextOf(key) ?? "Composite", true);
        composite.Items["Encoding"] = new PsArray([.. Enumerable.Range(0, fonts.Count).Select(i => (object?)(long)i)]);
        composite.Items["FDepVector"] = new PsArray(fonts);
        composite.Items["WMode"] = cmap?.Get("WMode") ?? (PsFonts.TextOf(map)?.EndsWith("-V", StringComparison.Ordinal) == true ? 1L : 0L);
        composite.Items["CMap"] = cmap;
        DefineFont(ctx, key, composite);
        ctx.OperandStack.Push(composite);
    }

    // --- CMaps ---

    private const string CMapKey = "_cmap";

    private static CMapData CurrentCMap(PsExecutionContext ctx)
    {
        if (ctx.Extras.TryGetValue(CMapKey, out var value) && value is CMapData map)
            return map;
        map = new CMapData();
        ctx.Extras[CMapKey] = map;
        return map;
    }

    private static void RegisterCMapOperators(OperatorRegistry registry, PsInterpreter interpreter)
    {
        registry.Register("begincmap", ctx => ctx.Extras[CMapKey] = new CMapData());
        registry.Register("endcmap", ctx => ctx.DictionaryStack.Peek().Items["CodeMap"] = CurrentCMap(ctx));
        registry.RegisterFallback("usefont", ctx => CurrentCMap(ctx).CurrentFont = (int)Math.Clamp(PopNumber(ctx), 0, 255), 1);
        registry.RegisterFallback("usecmap", ctx =>
        {
            ctx.OperandStack.Push(new PsName("CMap", true));
            interpreter.ExecuteOperator("findresource", ctx);
            if (ctx.OperandStack.Pop() is PsDict other)
                CurrentCMap(ctx).Use(other.Get("CodeMap") as CMapData ?? CMapData.Identity);
        }, 1);
        // Each block is `n begin... entries end...`; the entries wait on the operand stack.
        void Block(string name, int width, Action<CMapData, object?[]> add)
        {
            string count = "_cmap_" + name;
            registry.Register("begin" + name, ctx => ctx.Extras[count] = Math.Max(0, Py.Int(PopNumber(ctx))), 1);
            registry.Register("end" + name, ctx =>
            {
                long entries = ctx.Extras.TryGetValue(count, out var v) && v is long l ? l : 0;
                var items = new object?[width];
                for (long i = 0; i < entries && ctx.OperandStack.Count >= width; i++)
                {
                    Guard.Check();
                    for (int k = width - 1; k >= 0; k--)
                        items[k] = ctx.OperandStack.Pop();
                    if (items[0] is PsString)
                        add(CurrentCMap(ctx), items);
                }
            });
        }
        Block("codespacerange", 2, (map, e) => map.AddCodespace((PsString)e[0]!, e[1] as PsString ?? (PsString)e[0]!));
        foreach (string kind in (string[])["cid", "bf", "notdef"])
        {
            bool notDefined = kind == "notdef";
            Block(kind + "range", 3, (map, e) => map.Add((PsString)e[0]!, e[1] as PsString ?? (PsString)e[0]!, e[2], notDefined));
            Block(kind + "char", 2, (map, e) => map.Add((PsString)e[0]!, (PsString)e[0]!, e[1], notDefined));
        }
    }

    // --- fonts in binary form ---

    // (Binary) length StartData, of the CIDInit procedure set (Technical Note 5014), and
    // /name length StartData, of FontSetInit (Technical Note 5176, appendix): the data follows in
    // the program after one blank.
    private static void OpStartData(PsExecutionContext ctx, PsInterpreter interpreter)
    {
        long length = Py.Int(PopNumber(ctx));
        var form = ctx.OperandStack.Pop();
        if (length < 0)
            throw new PsRangeError("StartData length");
        var source = ctx.CurrentSource ?? throw new PsIOError("StartData needs a file");
        bool hexadecimal = form is PsString { Text: "Hex" };
        var data = new MemoryStream();
        int polls = 0;
        if (hexadecimal)
        {
            int high = -1;
            while (data.Length < length && source.ReadByte() is >= 0 and int c)
            {
                Guard.Every(ref polls, 0xFFFF);
                if (!char.IsAsciiHexDigit((char)c))
                    continue;
                int digit = PsTokenizer.HexValue((byte)c);
                if (high < 0)
                {
                    high = digit;
                    continue;
                }
                data.WriteByte((byte)(high << 4 | digit));
                high = -1;
            }
        }
        else
        {
            while (data.Length < length && source.ReadByte() is >= 0 and int c)
            {
                Guard.Every(ref polls, 0xFFFF);
                data.WriteByte((byte)c);
            }
        }
        if (form is PsString)
        {
            var dict = ctx.DictionaryStack.Peek();
            dict.Items["GlyphData"] = new PsString(data.ToArray());
            ctx.OperandStack.Push(dict.Get("CIDFontName"));
            interpreter.ExecuteOperator("currentdict", ctx);
            interpreter.ExecuteOperator("end", ctx);
            ctx.OperandStack.Push(new PsName("CIDFont", true));
            interpreter.ExecuteOperator("defineresource", ctx);
            ctx.OperandStack.Pop();
            return;
        }
        foreach (var font in CompactFont.Read(data.ToArray()))
        {
            var dict = new PsDict();
            dict.Items["FontMatrix"] = new PsArray([.. font.FontMatrix.Select(v => (object?)v)]);
            dict.Items["FontBBox"] = new PsArray([.. font.FontBBox.Select(v => (object?)v)]);
            dict.Items["PaintType"] = 0L;
            dict.Items["FontInfo"] = new PsDict();
            dict.Items["Private"] = new PsDict();
            dict.Items[PsFonts.CompactFontKey] = font;
            if (font.GlyphNames is not { } names)
            {
                dict.Items["CIDFontName"] = new PsName(font.Name, true);
                dict.Items["CIDFontType"] = 0L;
                dict.Items["CIDCount"] = (long)font.GlyphCount;
                ctx.OperandStack.Push(new PsName(font.Name, true));
                ctx.OperandStack.Push(dict);
                ctx.OperandStack.Push(new PsName("CIDFont", true));
                interpreter.ExecuteOperator("defineresource", ctx);
                ctx.OperandStack.Pop();
                continue;
            }
            dict.Items["FontType"] = 2L;
            dict.Items["FontName"] = new PsName(font.Name, true);
            var encoding = new List<object?>(256);
            for (int code = 0; code < 256; code++)
                encoding.Add(new PsName(font.Encoding.TryGetValue(code, out string? glyph) ? glyph : ".notdef", true));
            dict.Items["Encoding"] = new PsArray(encoding);
            var charStrings = new PsDict();
            for (int gid = 0; gid < names.Length; gid++)
                charStrings.Items.TryAdd(names[gid], (long)gid);
            dict.Items["CharStrings"] = charStrings;
            DefineFont(ctx, new PsName(font.Name, true), dict);
        }
        // `/name length StartData` leaves the font set to the defineresource that follows it.
    }

    private static void OpSetCacheDevice(PsExecutionContext ctx)
    {
        double ury = PopNumber(ctx), urx = PopNumber(ctx), lly = PopNumber(ctx), llx = PopNumber(ctx);
        double wy = PopNumber(ctx), wx = PopNumber(ctx);
        var state = State(ctx);
        state.Type3CharWidth = (wx, wy);
        state.Type3CacheBBox = (llx, lly, urx, ury);
    }

    // --- helpers shared with the rest of the package ---

    internal static string? GlyphNameToUnicode(string? glyphName)
    {
        if (string.IsNullOrEmpty(glyphName))
            return null;
        if (Py.Len(glyphName) == 1)
            return glyphName;
        int dot = glyphName.IndexOf('.', StringComparison.Ordinal);
        string b = dot >= 0 ? glyphName[..dot] : glyphName;
        if (b.Length == 0)
            return "";
        if (Py.Len(b) == 1)
            return b;
        if (GlyphNames.Find(b) is { } direct)
            return direct;
        if (b.StartsWith("uni", StringComparison.Ordinal) && b.Length > 3)
        {
            string hexPart = b[3..];
            if (hexPart.Length % 4 == 0)
            {
                var chars = new System.Text.StringBuilder();
                for (int idx = 0; idx < hexPart.Length; idx += 4)
                {
                    if (!Py.TryInt(hexPart.Substring(idx, 4), 16, out long cp))
                        return null;
                    chars.Append(Py.Chr((int)cp));
                }
                return chars.ToString();
            }
        }
        if (b.StartsWith('u') && b.Length is 5 or 6 or 7)
        {
            if (!Py.TryInt(b[1..], 16, out long cp) || cp < 0 || cp > 0x10FFFF)
                return null;
            return Py.Chr((int)cp);
        }
        if (b.Contains('_', StringComparison.Ordinal))
        {
            var chars = new System.Text.StringBuilder();
            foreach (string part in b.Split('_'))
            {
                string? partChar = GlyphNameToUnicode(part);
                if (partChar is null)
                    return null;
                chars.Append(partChar);
            }
            return chars.ToString();
        }
        return null;
    }

    internal static void AdvanceText(PsExecutionContext ctx, double dx, double dy)
    {
        var state = State(ctx);
        var m = state.TextMatrix;
        double newE = m.E + m.A * dx + m.C * dy;
        double newF = m.F + m.B * dx + m.D * dy;
        state.TextMatrix = m with { E = newE, F = newF };
        state.CurrentPoint = (newE, newF);
    }

    internal static TrueTypeFont? ResolveTtfFont(PsExecutionContext ctx, string fontName)
    {
        if (string.IsNullOrEmpty(fontName) || ctx.FontResolver is null)
            return null;
        var path = ctx.FontResolver.ResolveTtfPath(fontName);
        if (path is null || !path.Exists)
            return null;
        string key = path.ToString();
        lock (TtfCache)
        {
            if (TtfCache.TryGetValue(key, out var cached))
                return cached;
        }
        TrueTypeFont font;
        try
        {
            font = TrueTypeFont.Load(path);
        }
        catch (Exception exc) when (exc is not (OperationCanceledException or PsResourceLimitError))
        {
            return null;
        }
        lock (TtfCache)
            TtfCache[key] = font;
        return font;
    }

    private static byte[] PopString(PsExecutionContext ctx) => ctx.OperandStack.Pop() switch
    {
        PsString s => s.Span.ToArray(),
        byte[] b => b,
        _ => throw new PsTypeError("string expected"),
    };

    private static PsProcedure PopProcedure(PsExecutionContext ctx) =>
        ctx.OperandStack.Pop() as PsProcedure ?? throw new PsTypeError("procedure expected");

    private static double PopNumber(PsExecutionContext ctx)
    {
        var value = ctx.OperandStack.Pop();
        if (PsOps.IsNumeric(value))
            return PsOps.ToDouble(value);
        throw new PsTypeError("number expected");
    }

    private static Matrix PopMatrix(PsExecutionContext ctx)
    {
        var value = ctx.OperandStack.Pop();
        var items = value switch
        {
            PsArray a => a.Items,
            PsProcedure p => p.Items,
            List<object?> l => l,
            _ => throw new PsTypeError("matrix array expected"),
        };
        if (items.Count != 6)
            throw new PsRangeError("matrix must have 6 elements");
        var v = items.Select(ColorOperators.PyFloat).ToArray();
        return Matrix.FromArray(v);
    }

    /// <summary><c>_multiply_matrix(ctm, matrix)</c>: apply <paramref name="matrix"/>, then
    /// <paramref name="ctm"/>.</summary>
    internal static Matrix Multiply(Matrix ctm, Matrix matrix) => new(
        ctm.A * matrix.A + ctm.C * matrix.B,
        ctm.B * matrix.A + ctm.D * matrix.B,
        ctm.A * matrix.C + ctm.C * matrix.D,
        ctm.B * matrix.C + ctm.D * matrix.D,
        ctm.A * matrix.E + ctm.C * matrix.F + ctm.E,
        ctm.B * matrix.E + ctm.D * matrix.F + ctm.F);
}
