using System.Globalization;

namespace XRay.Email.Msg;

/// <summary>Options for <see cref="MailHtmlWriter"/> and <see cref="MapiMessage.ToHtml(MailHtmlOptions?, CancellationToken)"/>.</summary>
public sealed class MailHtmlOptions
{
    /// <summary>
    /// Rebuild the body from a list of known harmless elements, attributes and URL schemes, and leave out
    /// everything else: scripts, event handlers, <c>javascript:</c> and <c>file:</c> URLs, frames,
    /// embedded objects, SVG and MathML, form controls, <c>base</c> and meta refresh, and CSS
    /// <c>expression()</c>, <c>behavior</c> and <c>@import</c>. Remote pictures stay, so opening the page can still
    /// contact the sender's server. On by default.
    /// </summary>
    public bool SanitizeHtml { get; init; } = true;

    /// <summary>
    /// Replace <c>cid:</c> image references (and references matching an attachment's content
    /// location) with <c>data:</c> URIs of the attachment, so the page needs nothing else. On by default.
    /// </summary>
    public bool EmbedInlineImages { get; init; } = true;

    /// <summary>Largest single image embedded as a data URI; a larger one keeps its <c>cid:</c> reference. Default 10 MiB.</summary>
    public int MaxInlineImageBytes { get; init; } = 10 * 1024 * 1024;

    /// <summary>
    /// Largest total of embedded images, counting an image once per reference to it because each one repeats
    /// it in the page. References past the limit are kept as written. Default 64 MiB.
    /// </summary>
    public long MaxTotalInlineImageBytes { get; init; } = 64 * 1024 * 1024;

    /// <summary>Write the From/Sent/To/Cc/Bcc/Subject/Attachments block above the body. On by default.</summary>
    public bool IncludeHeader { get; init; } = true;

    /// <summary>List attachments the body already shows inline (embedded images) in the header too. Off by default.</summary>
    public bool ListInlineAttachments { get; init; }

    /// <summary>Turn http, https and www addresses in a plain text body into links. Off by default.</summary>
    public bool LinkifyPlainText { get; init; }

    /// <summary>
    /// Write a complete document (doctype, head with the charset and styles, body). When false the
    /// result is a fragment: a style element, the header and the body, for placing inside another page.
    /// </summary>
    public bool FullDocument { get; init; } = true;

    /// <summary>Format of the Sent line. Default <c>dddd, MMMM d, yyyy h:mm tt</c>, as Outlook writes it.</summary>
    public string DateFormat { get; init; } = "dddd, MMMM d, yyyy h:mm tt";

    /// <summary>The zone the Sent time is shown in. Default UTC, so output does not depend on the machine.</summary>
    public TimeZoneInfo TimeZone { get; init; } = TimeZoneInfo.Utc;

    /// <summary>Append the zone to the Sent line: <c>UTC</c>, or an offset such as <c>UTC+02:00</c>. On by default.</summary>
    public bool ShowTimeZone { get; init; } = true;

    /// <summary>Culture for the Sent line and attachment sizes. Default invariant (English month and day names).</summary>
    public CultureInfo Culture { get; init; } = CultureInfo.InvariantCulture;
}
