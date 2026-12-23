using System.Security.Cryptography;
using System.Text;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Objects;
using XRay.Pdf.Security;

namespace XRay.Pdf.TestSupport;

/// <summary>
/// Reads the plain-text license in <c>PublishingLicense</c> (<c>...;rights=VIEW,PRINT,EXTRACT</c>), maps the rights to permissions,
/// and supplies the file key and the key of <see cref="CustomHandlerCorpus.AttachmentFilter"/>. Without VIEW it denies access.
/// </summary>
public sealed class CustomHandlerCorpusHandler : ISecurityHandler
{
    /// <summary>Gets or sets a value indicating whether the handler supplies the key of <see cref="CustomHandlerCorpus.AttachmentFilter"/>.</summary>
    public bool SuppliesAttachmentKey { get; init; } = true;

    /// <summary>Gets the number of times <see cref="Authenticate"/> ran.</summary>
    public int Calls { get; private set; }

    /// <inheritdoc/>
    public CosName Filter => CustomHandlerCorpus.Filter;

    /// <inheritdoc/>
    public IReadOnlyCollection<CosName> SubFilters => [];

    /// <inheritdoc/>
    public SecurityHandlerResult Authenticate(SecurityHandlerContext context)
    {
        Calls++;
        CosObject license = context.Resolve(context.EncryptionDictionary.TryGetValue(new CosName("PublishingLicense"), out CosObject? entry) ? entry : null);
        if (license is not CosString text)
        {
            context.Report(CustomHandlerCorpus.LicenseMissing, DiagnosticSeverity.Error, "The encryption dictionary has no PublishingLicense string.");
            throw new PdfPasswordException("The document's rights-management license cannot be read.");
        }

        string body = Encoding.ASCII.GetString(text.Bytes);
        int at = body.IndexOf("rights=", StringComparison.Ordinal);
        string[] rights = at < 0 ? [] : body[(at + "rights=".Length)..].Split(',');
        if (!rights.Contains("VIEW", StringComparer.Ordinal))
        {
            throw new PdfPasswordException("The rights-management license does not grant VIEW.");
        }

        PdfPermissions permissions = PdfPermissions.None;
        foreach (string right in rights)
        {
            permissions |= right switch
            {
                "PRINT" => PdfPermissions.Print | PdfPermissions.PrintHighQuality,
                "EXTRACT" => PdfPermissions.Extract,
                "EDIT" => PdfPermissions.Modify | PdfPermissions.Annotate | PdfPermissions.FillForms | PdfPermissions.Assemble,
                _ => PdfPermissions.None,
            };
        }

        return new SecurityHandlerResult(CustomHandlerCorpus.FileKey.Span, PdfAccessLevel.User, permissions, unchecked((int)0xFFFFF0C0) | (int)permissions)
        {
            CryptFilterKeys = new Dictionary<CosName, ReadOnlyMemory<byte>>
            {
                [CustomHandlerCorpus.AttachmentFilter] = SuppliesAttachmentKey ? CustomHandlerCorpus.AttachmentKey : ReadOnlyMemory<byte>.Empty,
            },
        };
    }
}
