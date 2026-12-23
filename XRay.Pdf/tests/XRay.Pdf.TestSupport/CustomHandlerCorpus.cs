using System.Security.Cryptography;
using System.Text;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Objects;
using XRay.Pdf.Security;

namespace XRay.Pdf.TestSupport;

/// <summary>
/// The security handler that opens <c>encrypted-custom-handler.pdf</c> (tests/Corpus/README.md, "Files for a custom security
/// handler"): a stand-in for a rights-management handler, with the keys <c>generate.py</c> fixed for that file.
/// </summary>
/// <remarks>ISO 32000-2 §7.6.2 (custom security handlers) and §7.6.6 (crypt filters with keys of their own).</remarks>
public static class CustomHandlerCorpus
{
    /// <summary>The corpus file.</summary>
    public const string FileName = "encrypted-custom-handler.pdf";

    /// <summary>Gets the handler name the file's <c>Filter</c> entry holds.</summary>
    public static CosName Filter { get; } = new("MicrosoftIRMServices");

    /// <summary>Gets the crypt filter whose key is not the file encryption key.</summary>
    public static CosName AttachmentFilter { get; } = new("AttachmentCF");

    /// <summary>Gets the file encryption key: <c>fixed_bytes("encrypted-custom-handler:file-key", 32)</c>.</summary>
    public static ReadOnlyMemory<byte> FileKey { get; } = SHA256.HashData("broadside-corpus:encrypted-custom-handler:file-key:0"u8);

    /// <summary>Gets the key of <see cref="AttachmentFilter"/>: <c>fixed_bytes("encrypted-custom-handler:attachment-key", 32)</c>.</summary>
    public static ReadOnlyMemory<byte> AttachmentKey { get; } = SHA256.HashData("broadside-corpus:encrypted-custom-handler:attachment-key:0"u8);

    /// <summary>Gets the code the handler reports when the encryption dictionary has no license it can read.</summary>
    public static DiagnosticCode LicenseMissing { get; } = DiagnosticCode.Create("Contoso.Rights", "LicenseMissing", DiagnosticSeverity.Error);

    /// <summary>Gets options that register a <see cref="CustomHandlerCorpusHandler"/>.</summary>
    public static PdfOptions Options => new PdfOptions().UseSecurityHandler(new CustomHandlerCorpusHandler());
}
