using System.Globalization;
using System.Text;
using XRay.Pdf.Annotations;
using XRay.Pdf.Css;

namespace XRay.Pdf.Forms;

/// <summary>
/// The style of a piece of rich text: the CSS2 style attributes a rich text string may give, each <see langword="null"/> when not
/// given at this level.
/// </summary>
/// <remarks>
/// ISO 32000-2 §12.7.4.3, Table 228 (<c>RV</c>, <c>DS</c>); the attributes are those of PDF Reference 1.7 §8.6.2, Table 8.74.
/// </remarks>
internal readonly record struct RichTextStyle
{
    /// <summary>Gets the font names in order of preference (<c>font-family</c>), or <see langword="null"/>.</summary>
    public IReadOnlyList<string>? FontFamilies { get; init; }

    /// <summary>Gets the font size in points (<c>font-size</c>), or <see langword="null"/>.</summary>
    public double? FontSize { get; init; }

    /// <summary>Gets the weight, 100 to 900 (<c>font-weight</c>; normal is 400 and bold 700), or <see langword="null"/>.</summary>
    public int? FontWeight { get; init; }

    /// <summary>Gets whether the text is italic (<c>font-style</c>), or <see langword="null"/>.</summary>
    public bool? Italic { get; init; }

    /// <summary>Gets the color as sRGB components from 0 to 1 (<c>color</c>), or <see langword="null"/>.</summary>
    public (double Red, double Green, double Blue)? Color { get; init; }

    /// <summary>Gets the baseline shift in points, positive for a superscript (<c>vertical-align</c>), or <see langword="null"/>.</summary>
    public double? BaselineShift { get; init; }

    /// <summary>Gets whether the text is underlined (<c>text-decoration</c>), or <see langword="null"/>.</summary>
    public bool? Underline { get; init; }

    /// <summary>Gets whether a line is drawn through the text (<c>text-decoration</c>), or <see langword="null"/>.</summary>
    public bool? LineThrough { get; init; }

    /// <summary>Gets the horizontal alignment (<c>text-align</c>), or <see langword="null"/>.</summary>
    public PdfTextJustification? TextAlign { get; init; }

    /// <summary>Gets the width of the face asked for (<c>font-stretch</c>), in lower case, or <see langword="null"/>.</summary>
    public string? FontStretch { get; init; }

    /// <summary>Gets a value indicating whether the weight asks for a bold face: 600 or more.</summary>
    public bool IsBold => FontWeight >= 600;

    /// <summary>Returns this style with every attribute it does not give taken from <paramref name="parent"/>.</summary>
    /// <param name="parent">The enclosing element's style.</param>
    /// <returns>The combined style.</returns>
    public RichTextStyle Over(in RichTextStyle parent) => new()
    {
        FontFamilies = FontFamilies ?? parent.FontFamilies,
        FontSize = FontSize ?? parent.FontSize,
        FontWeight = FontWeight ?? parent.FontWeight,
        Italic = Italic ?? parent.Italic,
        Color = Color ?? parent.Color,
        BaselineShift = BaselineShift ?? parent.BaselineShift,
        Underline = Underline ?? parent.Underline,
        LineThrough = LineThrough ?? parent.LineThrough,
        TextAlign = TextAlign ?? parent.TextAlign,
        FontStretch = FontStretch ?? parent.FontStretch,
    };

    /// <summary>Parses CSS inline style declarations (<c>name:value</c>, separated by semicolons): a <c>style</c> attribute or a default style string.</summary>
    /// <param name="declarations">The declarations.</param>
    /// <returns>The attributes the text gives; a property or value outside Table 8.74 gives none.</returns>
    /// <remarks>PDF Reference 1.7 §8.6.2, Table 8.74. A later declaration of a property replaces an earlier one.</remarks>
    public static RichTextStyle Parse(ReadOnlySpan<char> declarations)
    {
        var parsed = new List<CssDeclaration>();
        CssStyleSheet.ParseDeclarations(declarations, parsed, onError: null);
        var style = default(RichTextStyle);
        foreach (CssDeclaration declaration in parsed)
        {
            string value = declaration.Value.Trim();
            switch (declaration.Property.Trim().ToLowerInvariant())
            {
                case "text-align":
                    style = value.ToLowerInvariant() switch
                    {
                        "left" => style with { TextAlign = PdfTextJustification.Left },
                        "center" => style with { TextAlign = PdfTextJustification.Centered },
                        "right" => style with { TextAlign = PdfTextJustification.Right },
                        _ => style,
                    };
                    break;
                case "vertical-align":
                    if (value.Equals("baseline", StringComparison.OrdinalIgnoreCase))
                    {
                        style = style with { BaselineShift = 0 };
                    }
                    else if (Points(value) is { } shift)
                    {
                        style = style with { BaselineShift = shift };
                    }

                    break;
                case "font-size":
                    if (Points(value) is > 0 and var size)
                    {
                        style = style with { FontSize = size };
                    }

                    break;
                case "font-style":
                    if (ItalicOf(value) is { } italic)
                    {
                        style = style with { Italic = italic };
                    }

                    break;
                case "font-weight":
                    if (WeightOf(value) is { } weight)
                    {
                        style = style with { FontWeight = weight };
                    }

                    break;
                case "font-family":
                    if (Families(value) is { Count: > 0 } families)
                    {
                        style = style with { FontFamilies = families };
                    }

                    break;
                case "font":
                    style = Shorthand(value, style);
                    break;
                case "color":
                    if (ColorOf(value) is { } color)
                    {
                        style = style with { Color = color };
                    }

                    break;
                case "text-decoration":
                    foreach (string word in value.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        style = word.ToLowerInvariant() switch
                        {
                            "underline" => style with { Underline = true },
                            "line-through" => style with { LineThrough = true },
                            "none" => style with { Underline = false, LineThrough = false },
                            _ => style,
                        };
                    }

                    break;
                case "font-stretch":
                    if (value.Length > 0)
                    {
                        style = style with { FontStretch = value.ToLowerInvariant() };
                    }

                    break;
            }
        }

        return style;
    }

    /// <summary>The shorthand <c>font: &lt;font-style&gt; &lt;font-weight&gt; &lt;font-size&gt; &lt;font-family&gt;</c>: styles and weights up to the size, then the family list.</summary>
    private static RichTextStyle Shorthand(string value, RichTextStyle style)
    {
        int position = 0;
        while (position < value.Length)
        {
            while (position < value.Length && char.IsWhiteSpace(value[position]))
            {
                position++;
            }

            int end = position;
            while (end < value.Length && !char.IsWhiteSpace(value[end]))
            {
                end++;
            }

            if (end == position)
            {
                break;
            }

            string word = value[position..end];
            if (ItalicOf(word) is { } italic && !word.Equals("normal", StringComparison.OrdinalIgnoreCase))
            {
                style = style with { Italic = italic };
            }
            else if (WeightOf(word) is { } weight && !word.Equals("normal", StringComparison.OrdinalIgnoreCase))
            {
                style = style with { FontWeight = weight };
            }
            else if (!word.Equals("normal", StringComparison.OrdinalIgnoreCase))
            {
                // The size, which may carry a line height after a slash; everything after it is the family list.
                int slash = word.IndexOf('/', StringComparison.Ordinal);
                if (Points(slash < 0 ? word : word[..slash]) is > 0 and var size)
                {
                    style = style with { FontSize = size };
                    position = end;
                }

                break;
            }

            position = end;
        }

        return position < value.Length && Families(value[position..]) is { Count: > 0 } families ? style with { FontFamilies = families } : style;
    }

    /// <summary>A length in points: a decimal number, an optional sign before it and an optional <c>pt</c> after it.</summary>
    private static double? Points(string value)
    {
        ReadOnlySpan<char> number = value.AsSpan().Trim();
        if (number.EndsWith("pt", StringComparison.OrdinalIgnoreCase))
        {
            number = number[..^2].TrimEnd();
        }

        return double.TryParse(number, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double points)
            && double.IsFinite(points) && Math.Abs(points) <= 10000
                ? points
                : null;
    }

    private static bool? ItalicOf(string value) => value.ToLowerInvariant() switch
    {
        "italic" or "oblique" => true,
        "normal" => false,
        _ => null,
    };

    private static int? WeightOf(string value) => value.ToLowerInvariant() switch
    {
        "normal" => 400,
        "bold" => 700,
        "100" => 100,
        "200" => 200,
        "300" => 300,
        "400" => 400,
        "500" => 500,
        "600" => 600,
        "700" => 700,
        "800" => 800,
        "900" => 900,
        _ => null,
    };

    /// <summary>A comma-separated list of font names, each without its quotes.</summary>
    private static List<string> Families(string value)
    {
        var families = new List<string>();
        foreach (string part in value.Split(','))
        {
            string name = part.Trim().Trim('\'', '"').Trim();
            if (name.Length > 0)
            {
                families.Add(name);
            }
        }

        return families;
    }

    /// <summary>A color: <c>#rrggbb</c> (or <c>#rgb</c>), or <c>rgb(r,g,b)</c> with decimal components from 0 to 255.</summary>
    private static (double, double, double)? ColorOf(string value)
    {
        if (value.StartsWith('#'))
        {
            ReadOnlySpan<char> digits = value.AsSpan(1);
            if (digits.Length == 6 && int.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int rgb))
            {
                return (((rgb >> 16) & 0xFF) / 255.0, ((rgb >> 8) & 0xFF) / 255.0, (rgb & 0xFF) / 255.0);
            }

            if (digits.Length == 3 && int.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int short3))
            {
                return (((short3 >> 8) & 0xF) / 15.0, ((short3 >> 4) & 0xF) / 15.0, (short3 & 0xF) / 15.0);
            }

            return null;
        }

        if (value.StartsWith("rgb(", StringComparison.OrdinalIgnoreCase) && value.EndsWith(')'))
        {
            string[] parts = value[4..^1].Split(',');
            if (parts.Length == 3
                && Component(parts[0]) is { } red && Component(parts[1]) is { } green && Component(parts[2]) is { } blue)
            {
                return (red, green, blue);
            }
        }

        return null;

        static double? Component(string text) =>
            double.TryParse(text.AsSpan().Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double component) && double.IsFinite(component)
                ? Math.Clamp(component, 0, 255) / 255.0
                : null;
    }
}

/// <summary>A run of rich text in one style.</summary>
/// <param name="Text">The text; white-space is already collapsed.</param>
/// <param name="Style">The style, every inherited attribute resolved down to the default style string.</param>
/// <remarks>ISO 32000-2 §12.7.4.3 (<c>RV</c>); PDF Reference 1.7 §8.6.2.</remarks>
internal readonly record struct RichTextRun(string Text, RichTextStyle Style);

/// <summary>A paragraph of rich text: runs laid out on one or more lines with one alignment. A forced line break is a run of one line feed.</summary>
/// <param name="Runs">The runs in order.</param>
/// <param name="Style">The paragraph's own style, which gives its alignment.</param>
/// <remarks>ISO 32000-2 §12.7.4.3 (<c>RV</c>); PDF Reference 1.7 §8.6.2, Table 8.72 (<c>p</c>).</remarks>
internal sealed record RichTextParagraph(IReadOnlyList<RichTextRun> Runs, RichTextStyle Style);

/// <summary>
/// A rich text string parsed into paragraphs of styled runs: the XHTML subset a field's <c>RV</c> entry holds, with the CSS2 style
/// attributes of its <c>style</c> attributes and of the default style string (<c>DS</c>).
/// </summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §12.7.4.3, Table 228 (<c>RV</c>, <c>DS</c>), which refers to the XFA specification for the syntax; the elements and
/// attributes read here are those PDF Reference 1.7 §8.6.2 lists (Tables 8.72 to 8.74): <c>body</c> at the root, <c>p</c>, <c>b</c>,
/// <c>i</c> and <c>span</c>, and the style attributes <c>text-align</c>, <c>vertical-align</c>, <c>font-size</c>, <c>font-style</c>,
/// <c>font-weight</c>, <c>font-family</c>, <c>font</c>, <c>color</c>, <c>text-decoration</c> and <c>font-stretch</c>.
/// </para>
/// <para>
/// Reading is lenient about everything but XML well-formedness: the <c>body</c> element is found in any namespace and its
/// attributes are not checked, <c>br</c> breaks the line, any other element only groups its content, an unknown property or value
/// gives no attribute, and text directly in <c>body</c> forms a paragraph of its own. White-space is collapsed as in XHTML: a run of
/// spaces, tabs and line ends is one space, and none starts or ends a paragraph.
/// </para>
/// </remarks>
internal sealed class RichTextString
{
    /// <summary>The longest rich text string read, in characters; a longer one is not well-formed to this reader.</summary>
    public const int MaxCharacters = 1 << 20;

    /// <summary>How deep elements may nest before the content of deeper ones is read as their ancestor's.</summary>
    private const int MaxDepth = 64;

    private RichTextString(List<RichTextParagraph> paragraphs, RichTextStyle defaultStyle)
    {
        Paragraphs = paragraphs;
        DefaultStyle = defaultStyle;
    }

    /// <summary>Gets the paragraphs in order; one without runs is an empty line.</summary>
    public IReadOnlyList<RichTextParagraph> Paragraphs { get; }

    /// <summary>Gets the default style: what the default style string gives.</summary>
    public RichTextStyle DefaultStyle { get; }

    /// <summary>Gets the character data of the string, its paragraphs and forced line breaks separated by carriage returns: the flat text a field keeps in <c>V</c>.</summary>
    /// <remarks>PDF Reference 1.7 §8.6.2: the flat text of a rich text string is preserved in <c>V</c> for processors that do not read <c>RV</c>.</remarks>
    public string PlainText
    {
        get
        {
            var builder = new StringBuilder();
            for (int index = 0; index < Paragraphs.Count; index++)
            {
                if (index > 0)
                {
                    builder.Append('\r');
                }

                foreach (RichTextRun run in Paragraphs[index].Runs)
                {
                    builder.Append(run.Text == "\n" ? "\r" : run.Text);
                }
            }

            return builder.ToString();
        }
    }

    /// <summary>Parses a rich text string.</summary>
    /// <param name="richText">The string: an XML document whose root is <c>body</c>.</param>
    /// <param name="defaultStyle">The default style string (<c>DS</c>), or <see langword="null"/>.</param>
    /// <param name="error">Why the string cannot be read (not well-formed XML, or no <c>body</c> element), or <see langword="null"/>.</param>
    /// <returns>The parsed string, or <see langword="null"/> with <paramref name="error"/> set.</returns>
    public static RichTextString? Parse(string richText, string? defaultStyle, out string? error)
    {
        ArgumentNullException.ThrowIfNull(richText);
        XmpXmlElement? body = XmpXmlReader.ReadElement(richText, MaxCharacters, namespaceName: null, "body", keepTextRuns: true, out error);
        if (body is null)
        {
            error ??= "the string has no body element";
            return null;
        }

        RichTextStyle defaults = defaultStyle is null ? default : RichTextStyle.Parse(defaultStyle);
        var builder = new Builder(defaults);
        builder.Read(body);
        return new RichTextString(builder.Finish(), defaults);
    }

    /// <summary>Whether <paramref name="value"/> is the flat text of this string, white-space apart.</summary>
    /// <param name="value">The field's <c>V</c> text.</param>
    /// <returns><see langword="false"/> when the texts differ in anything but white-space: the value was changed by a processor that does not keep <c>RV</c>.</returns>
    /// <remarks>
    /// PDF Reference 1.7 §8.6.2: a processor compares the flat text with the rich text's character data and, when they differ, takes
    /// the flat text. White-space is left out of the comparison because writers disagree on what separates paragraphs in the flat text.
    /// </remarks>
    public bool Matches(string? value)
    {
        string flat = PlainText;
        int left = 0;
        int right = 0;
        value ??= string.Empty;
        while (true)
        {
            while (left < flat.Length && char.IsWhiteSpace(flat[left]))
            {
                left++;
            }

            while (right < value.Length && char.IsWhiteSpace(value[right]))
            {
                right++;
            }

            if (left == flat.Length || right == value.Length)
            {
                return left == flat.Length && right == value.Length;
            }

            if (flat[left++] != value[right++])
            {
                return false;
            }
        }
    }

    private static string? StyleAttribute(XmpXmlElement element)
    {
        foreach (XmpXmlAttribute attribute in element.Attributes)
        {
            if (attribute.LocalName.Equals("style", StringComparison.OrdinalIgnoreCase) && attribute.NamespaceName.Length == 0)
            {
                return attribute.Value;
            }
        }

        return null;
    }

    /// <summary>Collects paragraphs while the element tree is walked in document order.</summary>
    private sealed class Builder(RichTextStyle defaults)
    {
        private readonly List<RichTextParagraph> _paragraphs = [];
        private readonly List<RichTextRun> _runs = [];
        private RichTextStyle _paragraphStyle;
        private bool _open;
        private bool _pendingSpace;

        public void Read(XmpXmlElement body)
        {
            RichTextStyle bodyStyle = StyleOf(body, defaults);
            _paragraphStyle = bodyStyle;

            // Document order with an explicit stack: a frame is an element, the style its content has, and how far it has been read.
            var stack = new Stack<Frame>();
            stack.Push(new Frame(body, bodyStyle, IsParagraph: false));
            while (stack.TryPop(out Frame? frame))
            {
                XmpXmlElement element = frame.Element;
                IReadOnlyList<(int Before, string Text)> texts = element.TextRuns;
                bool descended = false;
                while (frame.Child <= element.Children.Count)
                {
                    while (frame.Text < texts.Count && texts[frame.Text].Before == frame.Child)
                    {
                        AddText(texts[frame.Text].Text, frame.Style, bodyStyle);
                        frame.Text++;
                    }

                    if (frame.Child == element.Children.Count)
                    {
                        frame.Child++;
                        break;
                    }

                    XmpXmlElement child = element.Children[frame.Child++];
                    string name = child.LocalName.ToLowerInvariant();
                    if (name == "br")
                    {
                        AddBreak(frame.Style, bodyStyle);
                        continue;
                    }

                    RichTextStyle childStyle = StyleOf(child, frame.Style);
                    childStyle = name switch
                    {
                        "b" => childStyle with { FontWeight = 700 },
                        "i" => childStyle with { Italic = true },
                        _ => childStyle,
                    };
                    bool paragraph = name == "p";
                    if (paragraph)
                    {
                        Close();
                        _paragraphStyle = childStyle;
                        _open = true;
                    }

                    if (stack.Count >= MaxDepth)
                    {
                        // Too deep to follow: the element's character data, without its markup, in the style reached so far.
                        AddText(Flatten(child), childStyle, bodyStyle);
                        if (paragraph)
                        {
                            Close();
                            _paragraphStyle = bodyStyle;
                        }

                        continue;
                    }

                    stack.Push(frame);
                    stack.Push(new Frame(child, childStyle, paragraph));
                    descended = true;
                    break;
                }

                if (!descended && frame.IsParagraph)
                {
                    Close();
                    _paragraphStyle = bodyStyle;
                }
            }
        }

        public List<RichTextParagraph> Finish()
        {
            Close();
            return _paragraphs;
        }

        private static RichTextStyle StyleOf(XmpXmlElement element, in RichTextStyle parent) =>
            StyleAttribute(element) is { } style ? RichTextStyle.Parse(style).Over(parent) : parent;

        /// <summary>The character data of an element and everything in it, in document order, read without recursion.</summary>
        private static string Flatten(XmpXmlElement element)
        {
            var builder = new StringBuilder();
            var work = new Stack<XmpXmlElement>();
            work.Push(element);
            while (work.TryPop(out XmpXmlElement? current))
            {
                builder.Append(current.Text).Append(' ');
                for (int index = current.Children.Count - 1; index >= 0; index--)
                {
                    work.Push(current.Children[index]);
                }
            }

            return builder.ToString();
        }

        /// <summary>Adds text in a style, collapsing white-space across runs; text outside a paragraph opens one in the body's style.</summary>
        private void AddText(string text, in RichTextStyle style, in RichTextStyle bodyStyle)
        {
            StringBuilder? run = null;
            foreach (char character in text)
            {
                if (character is ' ' or '\t' or '\n' or '\r')
                {
                    _pendingSpace = true;
                    continue;
                }

                if (!_open)
                {
                    _paragraphStyle = bodyStyle;
                    _open = true;
                }

                run ??= new StringBuilder();
                if (_pendingSpace && (run.Length > 0 || HasTextOnLine()))
                {
                    run.Append(' ');
                }

                _pendingSpace = false;
                run.Append(character);
            }

            if (run is { Length: > 0 })
            {
                Append(run.ToString(), style);
            }
        }

        private void AddBreak(in RichTextStyle style, in RichTextStyle bodyStyle)
        {
            if (!_open)
            {
                _paragraphStyle = bodyStyle;
                _open = true;
            }

            _pendingSpace = false;
            _runs.Add(new RichTextRun("\n", style));
        }

        /// <summary>Whether the current line already has text, so that collapsed white-space before more text is a space.</summary>
        private bool HasTextOnLine() => _runs.Count > 0 && _runs[^1].Text != "\n";

        private void Append(string text, in RichTextStyle style)
        {
            if (_runs.Count > 0 && _runs[^1].Text != "\n" && _runs[^1].Style.Equals(style))
            {
                _runs[^1] = new RichTextRun(_runs[^1].Text + text, style);
            }
            else
            {
                _runs.Add(new RichTextRun(text, style));
            }
        }

        private void Close()
        {
            if (_open)
            {
                _paragraphs.Add(new RichTextParagraph([.. _runs], _paragraphStyle));
            }

            _runs.Clear();
            _open = false;
            _pendingSpace = false;
        }

        private sealed record Frame(XmpXmlElement Element, RichTextStyle Style, bool IsParagraph)
        {
            public int Child { get; set; }

            public int Text { get; set; }
        }
    }
}
