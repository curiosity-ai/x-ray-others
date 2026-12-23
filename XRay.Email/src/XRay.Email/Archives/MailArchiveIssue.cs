namespace XRay.Email.Archives;

/// <summary>Something damaged that was skipped or read as far as possible.</summary>
/// <param name="Location">Where it is: a folder path, or the node or block it was found in.</param>
/// <param name="Message">What is wrong.</param>
public sealed record MailArchiveIssue(string Location, string Message);
