namespace XRay.Email.Archives;

/// <summary>The file format of the messages of an Outlook store.</summary>
public enum PstMessageFormat
{
    /// <summary>
    /// Outlook messages. Everything that the store has is kept: all properties, all bodies, attachments, embedded messages,
    /// and items that are not mail.
    /// </summary>
    Msg,

    /// <summary>
    /// Internet messages for mail and posts, which most mail programs read. The message is rebuilt from its properties, so
    /// what has no place in one (categories, flags, voting buttons, most Outlook properties) is lost. Contacts, appointments, tasks and
    /// other items stay Outlook messages.
    /// </summary>
    Eml,
}

/// <summary>How an Outlook store is read. The options decide the paths and contents of its entries, so keep to one choice.</summary>
public sealed record PstArchiveOptions
{
    /// <summary>The format of the entries.</summary>
    public PstMessageFormat Format { get; init; } = PstMessageFormat.Msg;

    /// <summary>Whether to list folders that Outlook marks as hidden, which hold its settings and logs.</summary>
    public bool IncludeHiddenFolders { get; init; }
}
