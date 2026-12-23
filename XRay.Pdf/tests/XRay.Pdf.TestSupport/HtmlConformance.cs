using System.Text.RegularExpressions;

namespace XRay.Pdf.TestSupport;

/// <summary>
/// A schema check of the HTML the layout tree export writes, kept in the test projects in place of the Nu validator: it
/// tokenizes the markup and checks it against the WHATWG HTML rules for the elements the export uses. Elements are closed explicitly
/// and nest; void elements have no end tag; each element sits in a parent its content model allows (list items in lists, rows in
/// table sections, phrasing content in paragraphs, headings and inline elements, no link inside a link); character references are
/// well formed; ids are unique and every <c>#id</c> link and <c>headers</c> token names one; every image has <c>alt</c>; no script,
/// event handler, inline style or unsafe URL scheme appears.
/// </summary>
public static partial class HtmlConformance
{
    private static readonly HashSet<string> Void = new(StringComparer.Ordinal) { "meta", "img", "br" };

    private static readonly HashSet<string> Phrasing = new(StringComparer.Ordinal) { "a", "strong", "em", "span", "sup", "img", "br" };

    private static readonly HashSet<string> PhrasingOnly = new(StringComparer.Ordinal) { "p", "h1", "h2", "h3", "h4", "h5", "h6", "a", "strong", "em", "span", "sup", "title" };

    private static readonly HashSet<string> Flow = new(StringComparer.Ordinal) { "section", "h1", "h2", "h3", "h4", "h5", "h6", "p", "ul", "ol", "dl", "table", "figure", "aside", "a", "strong", "em", "span", "sup", "img", "br" };

    private static readonly Dictionary<string, HashSet<string>> Parents = new(StringComparer.Ordinal)
    {
        ["li"] = ["ul", "ol"],
        ["dt"] = ["dl"],
        ["dd"] = ["dl"],
        ["caption"] = ["table"],
        ["thead"] = ["table"],
        ["tbody"] = ["table"],
        ["tr"] = ["thead", "tbody"],
        ["th"] = ["tr"],
        ["td"] = ["tr"],
        ["figcaption"] = ["figure"],
        ["head"] = ["html"],
        ["body"] = ["html"],
        ["meta"] = ["head"],
        ["title"] = ["head"],
        ["style"] = ["head"],
    };

    private static readonly Dictionary<string, HashSet<string>> Children = new(StringComparer.Ordinal)
    {
        ["ul"] = ["li"],
        ["ol"] = ["li"],
        ["dl"] = ["dt", "dd"],
        ["table"] = ["caption", "thead", "tbody"],
        ["thead"] = ["tr"],
        ["tbody"] = ["tr"],
        ["tr"] = ["th", "td"],
        ["html"] = ["head", "body"],
        ["head"] = ["meta", "title", "style"],
    };

    private static readonly string[] SafeSchemes = ["http:", "https:", "mailto:", "ftp:", "tel:", "data:image/png;base64,", "data:image/jpeg;base64,"];

    /// <summary>Checks <paramref name="html"/>, a whole document or, with <paramref name="fragment"/>, the content of a body.</summary>
    /// <param name="html">The markup.</param>
    /// <param name="fragment">Whether it is a fragment.</param>
    /// <returns>A description of each rule broken; empty when it conforms.</returns>
    public static IReadOnlyList<string> Check(string html, bool fragment = false)
    {
        var errors = new List<string>();
        var stack = new List<(string Name, int ElementChildren)>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var headerIds = new HashSet<string>(StringComparer.Ordinal);
        var references = new List<string>();
        var headerReferences = new List<string>();
        var figcaptions = new List<(int Depth, int Index)>();
        int titles = 0;
        int position = 0;
        if (!fragment)
        {
            if (!html.StartsWith("<!DOCTYPE html>\n", StringComparison.Ordinal))
            {
                errors.Add("the document does not start with <!DOCTYPE html>");
            }
            else
            {
                position = "<!DOCTYPE html>\n".Length;
            }
        }

        while (position < html.Length)
        {
            int open = html.IndexOf('<', position);
            string text = html[position..(open < 0 ? html.Length : open)];
            CheckText(text, stack.Count > 0 ? stack[^1].Name : null);
            if (open < 0)
            {
                break;
            }

            int close = html.IndexOf('>', open);
            if (close < 0)
            {
                errors.Add($"unterminated tag at {open}");
                break;
            }

            string tag = html[(open + 1)..close];
            position = close + 1;
            if (tag.StartsWith('/'))
            {
                string name = tag[1..];
                if (stack.Count == 0 || stack[^1].Name != name)
                {
                    errors.Add($"</{name}> closes {(stack.Count == 0 ? "nothing" : $"<{stack[^1].Name}>")}");
                    continue;
                }

                if (name == "figure")
                {
                    int depth = stack.Count;
                    int count = stack[^1].ElementChildren;
                    foreach ((int captionDepth, int index) in figcaptions.Where(entry => entry.Depth == depth).ToList())
                    {
                        if (index != 0 && index != count - 1)
                        {
                            errors.Add("a figcaption is neither the first nor the last child of its figure");
                        }
                    }

                    figcaptions.RemoveAll(entry => entry.Depth == depth);
                }

                stack.RemoveAt(stack.Count - 1);
                continue;
            }

            Match match = TagPattern().Match(tag);
            if (!match.Success)
            {
                errors.Add($"malformed tag <{tag}>");
                continue;
            }

            string element = match.Groups["name"].Value;
            var attributes = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (Match attribute in AttributePattern().Matches(match.Groups["attributes"].Value))
            {
                string name = attribute.Groups["name"].Value;
                string value = attribute.Groups["value"].Value;
                if (!attributes.TryAdd(name, value))
                {
                    errors.Add($"<{element}> repeats {name}");
                }

                CheckReferences(value, $"<{element} {name}>");
            }

            if (AttributePattern().Replace(match.Groups["attributes"].Value, string.Empty).Trim().Length > 0)
            {
                errors.Add($"<{element}> has a malformed attribute in <{tag}>");
            }

            CheckElement(element, attributes);
            if (!Void.Contains(element))
            {
                stack.Add((element, 0));
            }
        }

        foreach ((string name, _) in stack)
        {
            errors.Add($"<{name}> is never closed");
        }

        if (!fragment && titles != 1)
        {
            errors.Add($"the document has {titles} title elements");
        }

        foreach (string reference in references.Where(reference => !ids.Contains(reference)))
        {
            errors.Add($"href=\"#{reference}\" names no id");
        }

        foreach (string reference in headerReferences.Where(reference => !headerIds.Contains(reference)))
        {
            errors.Add($"headers names {reference}, which is no th's id");
        }

        return errors;

        void CheckElement(string element, Dictionary<string, string> attributes)
        {
            string? parent = stack.Count > 0 ? stack[^1].Name : null;
            if (!Flow.Contains(element) && !Parents.ContainsKey(element) && element is not ("html" or "li" or "dt" or "dd"))
            {
                errors.Add($"<{element}> is not an element the export writes");
            }

            if (parent is null)
            {
                if (fragment ? !Flow.Contains(element) : element != "html")
                {
                    errors.Add($"<{element}> stands at the top level");
                }
            }
            else
            {
                if (Parents.TryGetValue(element, out HashSet<string>? parents) && !parents.Contains(parent))
                {
                    errors.Add($"<{element}> is inside <{parent}>");
                }

                if (Children.TryGetValue(parent, out HashSet<string>? children) && !children.Contains(element))
                {
                    errors.Add($"<{element}> is a child of <{parent}>");
                }

                if (PhrasingOnly.Contains(parent) && !Phrasing.Contains(element))
                {
                    errors.Add($"<{element}> (not phrasing content) is inside <{parent}>");
                }

                if (parent == "body" && !Flow.Contains(element))
                {
                    errors.Add($"<{element}> is a child of <body>");
                }

                if (element == "a" && stack.Any(static entry => entry.Name == "a"))
                {
                    errors.Add("a link is inside a link");
                }

                if (element is "table" or "thead" or "tbody" && parent == "caption")
                {
                    errors.Add("a table is inside a caption");
                }

                if (element == "caption" && stack[^1].ElementChildren != 0)
                {
                    errors.Add("a caption is not the first child of its table");
                }

                if (element == "figcaption")
                {
                    figcaptions.Add((stack.Count, stack[^1].ElementChildren));
                }

                stack[^1] = (stack[^1].Name, stack[^1].ElementChildren + 1);
            }

            titles += element == "title" ? 1 : 0;
            foreach ((string name, string value) in attributes)
            {
                if (name.StartsWith("on", StringComparison.OrdinalIgnoreCase) || name == "style")
                {
                    errors.Add($"<{element}> has a {name} attribute");
                }

                if (name == "id" && !ids.Add(value))
                {
                    errors.Add($"the id {value} is repeated");
                }

                if (name == "id" && element == "th")
                {
                    headerIds.Add(value);
                }

                if (name == "id" && (value.Length == 0 || value.Any(char.IsWhiteSpace)))
                {
                    errors.Add($"the id \"{value}\" is empty or has spaces");
                }

                if (name == "headers")
                {
                    headerReferences.AddRange(value.Split(' ', StringSplitOptions.RemoveEmptyEntries));
                }

                if (name is "href" or "src")
                {
                    CheckUrl(element, name, value);
                }

                if (name is "rowspan" or "colspan" or "start" or "width" or "height" && !int.TryParse(value, out _))
                {
                    errors.Add($"<{element} {name}=\"{value}\"> is not an integer");
                }
            }

            if (element == "img" && !attributes.ContainsKey("alt"))
            {
                errors.Add("an img has no alt");
            }

            if (element == "img" && !attributes.ContainsKey("src"))
            {
                errors.Add("an img has no src");
            }
        }

        void CheckUrl(string element, string name, string value)
        {
            string decoded = value.Replace("&amp;", "&", StringComparison.Ordinal);
            if (decoded.StartsWith('#'))
            {
                references.Add(decoded[1..]);
                return;
            }

            int colon = decoded.IndexOfAny([':', '/', '?', '#']);
            if (colon >= 0 && decoded[colon] == ':' && !SafeSchemes.Any(scheme => decoded.StartsWith(scheme, StringComparison.OrdinalIgnoreCase)))
            {
                errors.Add($"<{element} {name}> has an unsafe scheme: {value}");
            }

            if (decoded.Any(static unit => unit is ' ' or '"' or '<' or '>' or '\\' || char.IsControl(unit)))
            {
                errors.Add($"<{element} {name}> has a character a URL cannot hold: {value}");
            }
        }

        void CheckText(string text, string? parent)
        {
            if (text.Length == 0)
            {
                return;
            }

            if (text.Contains('>', StringComparison.Ordinal))
            {
                errors.Add($"a bare > in text: {text}");
            }

            if (parent is "ul" or "ol" or "dl" or "table" or "thead" or "tbody" or "tr" or "html" or "head" && text.Trim().Length > 0)
            {
                errors.Add($"text inside <{parent}>: {text}");
            }

            if (text.Any(static unit => char.IsControl(unit) && unit != '\n'))
            {
                errors.Add($"a control character in text: {text}");
            }

            CheckReferences(text, parent is null ? "text" : $"text in <{parent}>");
        }

        void CheckReferences(string value, string where)
        {
            foreach (Match reference in AmpersandPattern().Matches(value))
            {
                if (!reference.Groups["entity"].Success)
                {
                    errors.Add($"a bare & in {where}: {value}");
                }
            }

            if (value.Contains('<', StringComparison.Ordinal) || (where.StartsWith('<') && value.Contains('"', StringComparison.Ordinal)))
            {
                errors.Add($"an unescaped character in {where}: {value}");
            }
        }
    }

    [GeneratedRegex(@"^(?<name>[a-z][a-z0-9]*)(?<attributes>(\s[^>]*)?)$")]
    private static partial Regex TagPattern();

    [GeneratedRegex(@"\s(?<name>[a-z][a-z-]*)=""(?<value>[^""]*)""")]
    private static partial Regex AttributePattern();

    [GeneratedRegex(@"&(?<entity>amp;|lt;|gt;|quot;|#39;)?")]
    private static partial Regex AmpersandPattern();
}
