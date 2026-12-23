namespace XRay.Pdf;

/// <summary>Which credential opened an encrypted document.</summary>
/// <remarks>
/// ISO 32000-2 §7.6.4.1: the owner password gives full access; the user password (or the default, empty one) gives the access the
/// permissions allow. §7.6.5.2, Table 24: a certificate recipient whose permissions set bit 2 (change the encryption, every other
/// permission) has owner access; other recipients have user access.
/// </remarks>
public enum PdfAccessLevel
{
    /// <summary>User access: the document's permissions apply.</summary>
    User,

    /// <summary>Owner access: every operation is permitted.</summary>
    Owner,
}
