using System.Security.Cryptography;
using System.Text;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Objects;
using XRay.Pdf.Security;
using XRay.Pdf.Tests.Document;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Security;

/// <summary>
/// The security handler extension point: handlers chosen by <c>Filter</c> or <c>SubFilter</c>, the standard handler as the
/// default, and the errors for encryption no handler implements. ISO 32000-2 §7.6.2, Table 20; §7.6.6, Table 25.
/// </summary>
public sealed class SecurityHandlerExtensionPointTests
{
    /// <summary>The file encryption key generate.py fixed for encrypted-aes-256.pdf.</summary>
    private static readonly byte[] Aes256FileKey = SHA256.HashData("broadside-corpus:encrypted-aes-256:file-key:0"u8);

    [Fact]
    public void The_standard_handler_is_registered_by_default()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("encrypted-aes-256.pdf"));

        Assert.Equal(new StandardSecurityHandler().Filter, document.Security!.Handler);
    }

    [Fact]
    public void A_handler_registered_for_standard_replaces_the_default()
    {
        var handler = new CountingHandler(new StandardSecurityHandler());

        using PdfDocument document = PdfDocument.Open(Corpus.Path("encrypted-aes-256.pdf"), new PdfOptions().UseSecurityHandler(handler));

        Assert.Equal(1, handler.Calls);
        Assert.Equal("BT /F1 24 Tf 72 700 Td (AES-256 (R6)) Tj ET", EncryptedCorpusTests.ContentText(document));
    }

    [Fact]
    public void Two_engines_with_different_handlers_do_not_interfere()
    {
        var handler = new CountingHandler(new StandardSecurityHandler());
        var custom = new PdfEngine(new PdfOptions().UseSecurityHandler(handler));

        using (PdfDocument document = PdfDocument.Open(Corpus.Path("encrypted-aes-256.pdf")))
        {
            Assert.NotNull(document.Security);
        }

        using (PdfDocument document = custom.Open(Corpus.Path("encrypted-aes-256.pdf")))
        {
            Assert.NotNull(document.Security);
        }

        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public void A_handler_that_supplies_the_key_another_way_decrypts_the_document()
    {
        var escrow = new KeyEscrowHandler(new CosName("Escrow"), [], Aes256FileKey);

        using PdfDocument document = PdfDocument.Open(WithEncryption("encrypted-aes-256.pdf", "/Filter /Standard", "/Filter /Escrow"), new PdfOptions().UseSecurityHandler(escrow));

        Assert.Equal("BT /F1 24 Tf 72 700 Td (AES-256 (R6)) Tj ET", EncryptedCorpusTests.ContentText(document));
        Assert.Equal(new CosName("Escrow"), document.Security!.Handler);
        Assert.Null(document.Security.Revision);
        Assert.Equal(PdfPermissions.Print, document.Permissions);
        Assert.Empty(document.Diagnostics);
    }

    [Fact]
    public void A_handler_reports_its_own_prefixed_code_on_the_document()
    {
        var escrow = new KeyEscrowHandler(new CosName("Escrow"), [], Aes256FileKey) { Notice = KeyEscrowHandler.EscrowKeyAged };

        using PdfDocument document = PdfDocument.Open(WithEncryption("encrypted-aes-256.pdf", "/Filter /Standard", "/Filter /Escrow"), new PdfOptions().UseSecurityHandler(escrow));

        Diagnostic diagnostic = Assert.Single(document.Diagnostics);
        Assert.Equal("Contoso.Escrow.KeyAged", diagnostic.Code);
        Assert.Equal(DiagnosticSeverity.Information, diagnostic.Severity);
        Assert.Same(KeyEscrowHandler.EscrowKeyAged, diagnostic.Kind);
        Assert.Equal("Contoso.Escrow", diagnostic.Kind.Owner);
        Assert.Equal(DiagnosticArea.None, diagnostic.Kind.Area);
    }

    [Fact]
    public void A_handler_cannot_make_a_code_with_the_reserved_owner() =>
        Assert.Throws<ArgumentException>(() => DiagnosticCode.Create("XRay.Pdf", "EncryptDictionaryInvalid", DiagnosticSeverity.Error));

    [Fact]
    public void A_handler_is_chosen_by_subfilter_when_no_handler_has_the_filter_name()
    {
        var escrow = new KeyEscrowHandler(new CosName("Escrow"), [new CosName("x.escrow")], Aes256FileKey);

        using PdfDocument document = PdfDocument.Open(
            WithEncryption("encrypted-aes-256.pdf", "/Filter /Standard", "/Filter /Vendor /SubFilter /x.escrow"),
            new PdfOptions().UseSecurityHandler(escrow));

        Assert.Equal(new CosName("Escrow"), document.Security!.Handler);
        Assert.Equal(new CosName("x.escrow"), document.Security.SubFilter);
    }

    [Fact]
    public void A_document_whose_handler_is_not_registered_is_not_supported()
    {
        var exception = Assert.Throws<PdfEncryptionNotSupportedException>(
            () => PdfDocument.Open(WithEncryption("encrypted-aes-256.pdf", "/Filter /Standard", "/Filter /Vendor")));

        Assert.Equal(PdfEncryptionNotSupportedReason.Handler, exception.Reason);
    }

    [Fact]
    public void An_unknown_crypt_filter_method_is_an_unsupported_algorithm()
    {
        string text = Encoding.Latin1.GetString(Corpus.Bytes("encrypted-aes-256.pdf")).Replace("/CFM /AESV3", "/CFM /AESV9", StringComparison.Ordinal);

        var exception = Assert.Throws<PdfEncryptionNotSupportedException>(() => PdfDocument.Open(Encoding.Latin1.GetBytes(text)));

        Assert.Equal(PdfEncryptionNotSupportedReason.Algorithm, exception.Reason);
    }

    [Fact]
    public void An_undefined_revision_is_an_unsupported_algorithm()
    {
        string text = Encoding.Latin1.GetString(Corpus.Bytes("encrypted-aes-256.pdf")).Replace("/R 6", "/R 9", StringComparison.Ordinal);

        var exception = Assert.Throws<PdfEncryptionNotSupportedException>(() => PdfDocument.Open(Encoding.Latin1.GetBytes(text)));

        Assert.Equal(PdfEncryptionNotSupportedReason.Algorithm, exception.Reason);
    }

    [Fact]
    public void Registering_no_handler_is_an_argument_error() =>
        Assert.Throws<ArgumentNullException>(() => new PdfOptions().UseSecurityHandler(null!));

    [Fact]
    public void The_standard_handler_reads_permissions_by_revision()
    {
        // Table 22: revision 2 knows bits 3-6 only; later bits follow the one that covered them.
        Assert.Equal(PdfPermissions.All, StandardSecurityHandler.UserPermissions(-4, 2));
        Assert.Equal(PdfPermissions.Print | PdfPermissions.PrintHighQuality, StandardSecurityHandler.UserPermissions(-60, 2));
        Assert.Equal(PdfPermissions.Print | PdfPermissions.Extract, StandardSecurityHandler.UserPermissions(-3372, 3));
        Assert.Equal(PdfPermissions.Annotate | PdfPermissions.FillForms, StandardSecurityHandler.UserPermissions(unchecked((int)0xFFFFF0E0), 3));
        Assert.Equal(PdfPermissions.FillForms | PdfPermissions.Assemble, StandardSecurityHandler.UserPermissions(unchecked((int)0xFFFFF5C0), 4));
        Assert.Equal(PdfPermissions.None, StandardSecurityHandler.UserPermissions(unchecked((int)0xFFFFF8C0) & ~(1 << 11), 6));
    }

    [Fact]
    public void A_handler_with_a_nonstandard_filter_opens_a_file_whose_crypt_filters_have_their_own_keys()
    {
        var handler = new CustomHandlerCorpusHandler();

        using PdfDocument document = PdfDocument.Open(Corpus.Path(CustomHandlerCorpus.FileName), new PdfOptions().UseSecurityHandler(handler));

        Assert.Equal(["BT /F1 24 Tf 72 700 Td (Custom security handler) Tj ET", "BT /F1 24 Tf 72 660 Td (Second crypt filter) Tj ET"], ContentTexts(document));
        Assert.Equal("Rights-managed", EncryptedCorpusTests.InfoTitle(document));
        Assert.Equal(CustomHandlerCorpus.Filter, document.Security!.Handler);
        Assert.Null(document.Security.Revision);
        Assert.Equal(5, document.Security.Version);
        Assert.Equal(1, handler.Calls);
        Assert.Empty(document.Diagnostics);
    }

    [Fact]
    public void A_custom_handler_maps_the_rights_its_license_grants_to_permissions()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path(CustomHandlerCorpus.FileName), CustomHandlerCorpus.Options);

        Assert.Equal(PdfAccessLevel.User, document.Security!.Access);
        Assert.Equal(PdfPermissions.Print | PdfPermissions.PrintHighQuality | PdfPermissions.Extract, document.Permissions);
    }

    [Fact]
    public void A_custom_handler_that_denies_view_raises_the_usual_credentials_exception()
    {
        // The license is a hexadecimal string in the encryption dictionary: replacing VIEW keeps every offset.
        string text = Encoding.Latin1.GetString(Corpus.Bytes(CustomHandlerCorpus.FileName));
        string view = Convert.ToHexStringLower("VIEW"u8);
        Assert.Contains(view, text, StringComparison.Ordinal);
        byte[] denied = Encoding.Latin1.GetBytes(text.Replace(view, Convert.ToHexStringLower("NONE"u8), StringComparison.Ordinal));

        var exception = Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(denied, CustomHandlerCorpus.Options));

        Assert.Equal(PdfPasswordFailure.Incorrect, exception.Failure);
    }

    [Fact]
    public void A_custom_handler_that_withholds_a_crypt_filter_key_leaves_that_data_encrypted()
    {
        var handler = new CustomHandlerCorpusHandler { SuppliesAttachmentKey = false };

        using PdfDocument document = PdfDocument.Open(Corpus.Path(CustomHandlerCorpus.FileName), new PdfOptions().UseSecurityHandler(handler));
        string[] texts = ContentTexts(document);

        Assert.Equal("BT /F1 24 Tf 72 700 Td (Custom security handler) Tj ET", texts[0]);
        Assert.NotEqual("BT /F1 24 Tf 72 660 Td (Second crypt filter) Tj ET", texts[1]);
        Assert.Contains(document.Diagnostics, diagnostic => diagnostic.Kind == SecurityDiagnostics.CryptFilterNotAuthorized);
    }

    [Fact]
    public void A_file_for_a_custom_handler_is_not_supported_without_it()
    {
        var exception = Assert.Throws<PdfEncryptionNotSupportedException>(() => PdfDocument.Open(Corpus.Path(CustomHandlerCorpus.FileName)));

        Assert.Equal(PdfEncryptionNotSupportedReason.Handler, exception.Reason);
    }

    private static string[] ContentTexts(PdfDocument document)
    {
        var contents = (CosArray)document.Pages[0].Dictionary[new CosName("Contents")];
        return [.. contents.Select(reference => Encoding.Latin1.GetString(document.DecodeStream((CosStream)document.Resolve(reference)).Span))];
    }

    /// <summary>Replaces the encryption dictionary (object 6) through an incremental update: its strings are never encrypted.</summary>
    private static byte[] WithEncryption(string fileName, string find, string replace)
    {
        byte[] original = Corpus.Bytes(fileName);
        string text = Encoding.Latin1.GetString(original);
        int start = text.IndexOf("6 0 obj\n", StringComparison.Ordinal) + "6 0 obj\n".Length;
        string encryption = text[start..text.IndexOf("\nendobj", start, StringComparison.Ordinal)];
        int idStart = text.IndexOf("/ID [", StringComparison.Ordinal);
        string id = text[idStart..(text.IndexOf(']', idStart) + 1)];
        return TestPdf.AppendUpdate(original, $"/Size 7 /Root 1 0 R /Encrypt 6 0 R {id}", (6, 0, encryption.Replace(find, replace, StringComparison.Ordinal)));
    }

    private sealed class CountingHandler(ISecurityHandler inner) : ISecurityHandler
    {
        public int Calls { get; private set; }

        public CosName Filter => inner.Filter;

        public IReadOnlyCollection<CosName> SubFilters => inner.SubFilters;

        public SecurityHandlerResult Authenticate(SecurityHandlerContext context)
        {
            Calls++;
            return inner.Authenticate(context);
        }
    }

    private sealed class KeyEscrowHandler(CosName filter, IReadOnlyCollection<CosName> subFilters, byte[] key) : ISecurityHandler
    {
        public static DiagnosticCode EscrowKeyAged { get; } = DiagnosticCode.Create("Contoso.Escrow", "KeyAged", DiagnosticSeverity.Information);

        public CosName Filter => filter;

        public IReadOnlyCollection<CosName> SubFilters => subFilters;

        public DiagnosticCode? Notice { get; init; }

        public SecurityHandlerResult Authenticate(SecurityHandlerContext context)
        {
            Assert.NotNull(context.EncryptionDictionary);
            Assert.Equal(16, context.DocumentId.Length);
            if (Notice is not null)
            {
                context.Report(Notice, DiagnosticSeverity.Information, "The escrowed key is older than a year; it still opens the document.");
            }

            return new SecurityHandlerResult(key, PdfAccessLevel.User, PdfPermissions.Print, -4);
        }
    }
}
