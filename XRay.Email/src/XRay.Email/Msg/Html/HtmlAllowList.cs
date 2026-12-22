using System.Collections.Frozen;

namespace XRay.Email.Msg.Html;

/// <summary>
/// What the sanitiser lets through. The page is rebuilt from these names, so an element or attribute
/// this list does not know cannot reach a browser. Nothing here may start script, load a document,
/// submit a form or change how the following text is tokenized (no svg, math, template, textarea, ...).
/// </summary>
internal static class HtmlAllowList
{
    private static readonly FrozenSet<string> Elements = Set(
        "a abbr acronym address article aside b basefont bdi bdo big blockquote br caption center cite code col " +
        "colgroup data dd del details dfn dir div dl dt em figcaption figure font footer h1 h2 h3 h4 h5 h6 header hr i " +
        "img ins kbd label legend li main map area mark menu nav nobr ol p pre q rp rt ruby s samp section small span " +
        "strike strong sub summary sup table tbody td tfoot th thead time tr tt u ul var wbr");

    /// <summary>Elements removed together with everything inside them; any other unknown element loses only its tags.</summary>
    private static readonly FrozenSet<string> DroppedWithContent = Set(
        "script object applet iframe frameset noscript noembed noframes svg math template xmp plaintext listing " +
        "audio video canvas select");

    private static readonly FrozenSet<string> Attributes = Set(
        "abbr align alt axis background bgcolor border bordercolor cellpadding cellspacing char charoff cite class clear " +
        "color cols colspan compact coords data-ogsb data-ogsc datetime dir face frame headers height href hreflang " +
        "hspace id lang longdesc lowsrc name noshade nowrap open rel reversed rowspan rules scope shape size span src " +
        "start style summary target title type usemap valign value vspace width xml:lang");

    /// <summary>Attributes that name something to load or open. Every other allowed attribute is inert text.</summary>
    private static readonly FrozenSet<string> UrlAttributes = Set("background cite href longdesc lowsrc src usemap");

    private static readonly FrozenSet<string> ImageAttributes = Set("background lowsrc src");

    private static readonly FrozenSet<string> Schemes = Set("http https mailto tel sms callto ftp cid mid news");

    public static bool IsElementAllowed(string name) => Elements.Contains(name);

    public static bool IsDroppedWithContent(string name) => DroppedWithContent.Contains(name);

    public static bool IsAttributeAllowed(string name) => Attributes.Contains(name);

    public static bool IsUrlAttribute(string name) => UrlAttributes.Contains(name);

    /// <summary>
    /// True for a URL whose scheme is known to be harmless, or that has none. A browser ignores white space and
    /// control characters inside a scheme, so they are dropped before it is read. <c>data:</c> is
    /// accepted only for a picture where a picture is shown.
    /// </summary>
    public static bool IsUrlAllowed(string attributeName, string value)
    {
        Span<char> scheme = stackalloc char[32];
        var length = 0;
        for (var i = 0; i < value.Length; i++)
        {
            var ch = value[i];
            if (ch <= ' ' || char.IsWhiteSpace(ch) || char.IsControl(ch) || ch is '\u00AD' or '\u200B' or '\uFEFF')
            {
                continue;
            }

            if (ch is '/' or '\\' or '?' or '#')
            {
                // Relative. Two leading backslashes name a Windows share, which a click would log on to.
                return !(length == 0 && ch == '\\');
            }

            if (ch == ':')
            {
                var name = scheme[..length].ToString();
                return name == "data"
                    ? ImageAttributes.Contains(attributeName) && value.AsSpan(i + 1).TrimStart().StartsWith("image/", StringComparison.OrdinalIgnoreCase)
                    : Schemes.Contains(name);
            }

            if (length == scheme.Length)
            {
                // Longer than any scheme on the list: acceptable only when no scheme follows at all.
                var rest = value.AsSpan(i);
                var end = rest.IndexOfAny("/\\?#:");
                return end < 0 || rest[end] != ':';
            }

            scheme[length++] = char.ToLowerInvariant(ch);
        }

        return true;
    }

    private static FrozenSet<string> Set(string names) => names.Split(' ').ToFrozenSet(StringComparer.Ordinal);
}
