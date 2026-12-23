namespace XRay.Email.Archives;

/// <summary>
/// How a mailbox marks lines of a message that look like the start of the next one. Nothing in the file says which it is.
/// </summary>
public enum MboxVariant
{
    /// <summary>
    /// Not known. Messages are returned as they are stored, so a line that got a <c>&gt;</c> keeps it: a mark too many does less
    /// harm than one that is taken from a line that was written like that.
    /// </summary>
    Unknown,

    /// <summary>Lines that start with <c>From </c> got a <c>&gt;</c>. It is taken off <c>&gt;From </c>.</summary>
    Mboxo,

    /// <summary>So did lines that start with <c>&gt;From </c>, <c>&gt;&gt;From </c> and so on. One is taken off each.</summary>
    Mboxrd,

    /// <summary>As <see cref="Mboxo"/>, with the size of each message in a Content-Length header.</summary>
    Mboxcl,

    /// <summary>The size of each message is in a Content-Length header and no line is changed.</summary>
    Mboxcl2,
}

/// <summary>How a mailbox is read.</summary>
public sealed record MboxArchiveOptions
{
    /// <summary>The form of the mailbox, if it is known.</summary>
    public MboxVariant Variant { get; init; }
}
