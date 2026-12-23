using System.Text;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Fonts;
using XRay.Pdf.Graphics;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Writing;

/// <summary>
/// A lenient PDF/A save that cannot meet the level asked for and so does not identify the file: a PDF/A identification
/// the document already has is removed from the XMP packet, with the extension schema entries that describe <c>pdfaid</c>, so the file
/// claims no level it was saved without meeting; every other property and extension schema entry is kept, the
/// <c>PdfANotIdentified</c> message says what was removed, and strict mode still refuses with the document unchanged.
/// </summary>
public sealed class PdfAStaleClaimTests
{
    private const string PdfAIdNamespace = "http://www.aiim.org/pdfa/ns/id/";
    private const string ExtensionNamespace = "http://www.aiim.org/pdfa/ns/extension/";
    private const string SchemaNamespace = "http://www.aiim.org/pdfa/ns/schema#";

    /// <summary>
    /// A packet another producer wrote: the PDF/A-2b identification in attribute form, a PDF/UA identification, a property of a
    /// custom schema, and extension schemas describing both <c>pdfaid</c> (which PDF/A predefines, but some producers describe anyway)
    /// and <c>pdfuaid</c>.
    /// </summary>
    private const string ThirdPartyPacket =
        "<?xpacket begin=\"﻿\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?>\n"
        + "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\">\n"
        + " <rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">\n"
        + "  <rdf:Description rdf:about=\"\" xmlns:pdfaid=\"http://www.aiim.org/pdfa/ns/id/\" pdfaid:part=\"2\" pdfaid:conformance=\"B\"/>\n"
        + "  <rdf:Description rdf:about=\"\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\" xmlns:pdfuaid=\"http://www.aiim.org/pdfua/ns/id/\" xmlns:ex=\"http://example.com/ns/\">\n"
        + "   <dc:title><rdf:Alt><rdf:li xml:lang=\"x-default\">Print</rdf:li></rdf:Alt></dc:title>\n"
        + "   <pdfuaid:part>1</pdfuaid:part>\n"
        + "   <ex:Custom>kept</ex:Custom>\n"
        + "  </rdf:Description>\n"
        + "  <rdf:Description rdf:about=\"\" xmlns:pdfaExtension=\"http://www.aiim.org/pdfa/ns/extension/\" xmlns:pdfaSchema=\"http://www.aiim.org/pdfa/ns/schema#\" xmlns:pdfaProperty=\"http://www.aiim.org/pdfa/ns/property#\">\n"
        + "   <pdfaExtension:schemas><rdf:Bag>\n"
        + "    <rdf:li rdf:parseType=\"Resource\"><pdfaSchema:schema>PDF/A ID Schema</pdfaSchema:schema><pdfaSchema:namespaceURI>http://www.aiim.org/pdfa/ns/id/</pdfaSchema:namespaceURI><pdfaSchema:prefix>pdfaid</pdfaSchema:prefix>"
        + "<pdfaSchema:property><rdf:Seq><rdf:li rdf:parseType=\"Resource\"><pdfaProperty:name>part</pdfaProperty:name><pdfaProperty:valueType>Integer</pdfaProperty:valueType><pdfaProperty:category>internal</pdfaProperty:category><pdfaProperty:description>Part of PDF/A standard</pdfaProperty:description></rdf:li></rdf:Seq></pdfaSchema:property></rdf:li>\n"
        + "    <rdf:li rdf:parseType=\"Resource\"><pdfaSchema:schema>PDF/UA Universal Accessibility Schema</pdfaSchema:schema><pdfaSchema:namespaceURI>http://www.aiim.org/pdfua/ns/id/</pdfaSchema:namespaceURI><pdfaSchema:prefix>pdfuaid</pdfaSchema:prefix>"
        + "<pdfaSchema:property><rdf:Seq><rdf:li rdf:parseType=\"Resource\"><pdfaProperty:name>part</pdfaProperty:name><pdfaProperty:valueType>Integer</pdfaProperty:valueType><pdfaProperty:category>internal</pdfaProperty:category><pdfaProperty:description>Indicates, which part of ISO 14289 standard is followed</pdfaProperty:description></rdf:li></rdf:Seq></pdfaSchema:property></rdf:li>\n"
        + "   </rdf:Bag></pdfaExtension:schemas>\n"
        + "  </rdf:Description>\n"
        + " </rdf:RDF>\n"
        + "</x:xmpmeta>\n"
        + "<?xpacket end=\"w\"?>";

    private static readonly PdfSaveOptions PdfA2b = new PdfSaveOptions().WithPdfAConformance(PdfAConformance.PdfA2b);

    /// <summary>PDF/A-2b and PDF/X-4 with a press profile other than the PDF/A file's sRGB one, which breaks veraPDF rule 6.2.3-2.</summary>
    private static PdfSaveOptions PdfA2bAndPdfX4() =>
        new PdfSaveOptions().WithPdfAConformance(PdfAConformance.PdfA2b).WithPdfXConformance(PdfXConformance.PdfX4, PdfXConformanceTests.Press());

    private static byte[] Archived()
    {
        using PdfDocument created = PdfDocument.Create();
        created.Properties.Title = "Print";
        created.Pages[0].TrimBox = new PdfRectangle(36, 36, 400, 600);
        return PdfXConformanceTests.Save(created, PdfA2b);
    }

    private static Diagnostic NotIdentified(PdfDocument document) =>
        Assert.Single(document.Diagnostics, diagnostic => diagnostic.Code == SavingDiagnostics.PdfANotIdentified.Name);

    [Fact]
    public void A_lenient_save_that_breaks_a_rule_removes_the_document_s_pdf_a_identification_and_says_so()
    {
        using PdfDocument document = PdfDocument.Open(Archived());
        Assert.Equal(2, document.Metadata!.Packet!.PdfAPart);

        byte[] saved = PdfXConformanceTests.Save(document, PdfA2bAndPdfX4());

        Assert.Contains(document.Diagnostics, diagnostic => diagnostic.Code == SavingDiagnostics.PdfANonConformant.Name && diagnostic.Message.Contains("veraPDF rule 6.2.3-2,", StringComparison.Ordinal));
        Diagnostic notIdentified = NotIdentified(document);
        Assert.Equal(DiagnosticSeverity.Information, notIdentified.Severity);
        Assert.Contains("The document's existing PDF/A-2b identification is removed from its XMP packet", notIdentified.Message, StringComparison.Ordinal);
        Assert.Contains("the saved file makes no PDF/A claim", notIdentified.Message, StringComparison.Ordinal);
        using PdfDocument reopened = PdfDocument.Open(saved);
        XmpPacket packet = reopened.Metadata!.Packet!;
        Assert.DoesNotContain(packet.Properties, property => property.NamespaceName == PdfAIdNamespace);
        Assert.Null(packet.PdfAPart);
        Assert.Null(packet.PdfAConformance);
        Assert.DoesNotContain("pdfaid", PdfA4ConformanceTests.Packet(reopened), StringComparison.Ordinal);
        Assert.Equal("Print", packet.Title);
        Assert.Equal("Print", reopened.Information!.Title);
    }

    [Fact]
    public void Only_the_pdf_a_identification_and_the_extension_schema_describing_it_are_removed()
    {
        using PdfDocument document = PdfDocument.Open(Archived());
        document.Metadata!.Stream.EncodedData = Encoding.UTF8.GetBytes(ThirdPartyPacket);
        Assert.Equal(2, document.Metadata.Packet!.PdfAPart);

        byte[] saved = PdfXConformanceTests.Save(document, PdfA2bAndPdfX4());

        Assert.Contains("existing PDF/A-2b identification is removed", NotIdentified(document).Message, StringComparison.Ordinal);
        using PdfDocument reopened = PdfDocument.Open(saved);
        XmpPacket packet = reopened.Metadata!.Packet!;
        Assert.DoesNotContain(packet.Properties, property => property.NamespaceName == PdfAIdNamespace);
        Assert.Equal("Print", packet.Title);
        Assert.Equal(1, packet.PdfUAPart);
        Assert.Equal("kept", packet.GetText("http://example.com/ns/", "Custom"));
        XmpProperty schemas = packet.GetProperty(ExtensionNamespace, "schemas")!;
        XmpProperty described = Assert.Single(schemas.Items);
        Assert.Equal("http://www.aiim.org/pdfua/ns/id/", described.GetField(SchemaNamespace, "namespaceURI")!.Value);
        Assert.Equal("pdfuaid", described.GetField(SchemaNamespace, "prefix")!.Value);
    }

    [Fact]
    public void An_extension_schema_left_empty_is_removed_with_the_identification()
    {
        using PdfDocument document = PdfDocument.Open(Archived());
        string onlyPdfAId = ThirdPartyPacket[..ThirdPartyPacket.IndexOf("    <rdf:li rdf:parseType=\"Resource\"><pdfaSchema:schema>PDF/UA", StringComparison.Ordinal)]
            + ThirdPartyPacket[ThirdPartyPacket.IndexOf("   </rdf:Bag>", StringComparison.Ordinal)..];
        document.Metadata!.Stream.EncodedData = Encoding.UTF8.GetBytes(onlyPdfAId);

        byte[] saved = PdfXConformanceTests.Save(document, PdfA2bAndPdfX4());

        using PdfDocument reopened = PdfDocument.Open(saved);
        XmpPacket packet = reopened.Metadata!.Packet!;
        Assert.Null(packet.GetProperty(ExtensionNamespace, "schemas"));
        Assert.DoesNotContain(packet.Properties, property => property.NamespaceName == PdfAIdNamespace);
        Assert.Equal(1, packet.PdfUAPart);
    }

    [Fact]
    public void A_pdf_a_4_claim_loses_its_revision_too()
    {
        using PdfDocument created = PdfDocument.Create();
        byte[] archived = PdfXConformanceTests.Save(created, new PdfSaveOptions().WithPdfAConformance(PdfAConformance.PdfA4));
        using PdfDocument document = PdfDocument.Open(archived);
        Assert.NotNull(document.Metadata!.Packet!.GetText(PdfAIdNamespace, "rev"));
        DrawStandard14Text(document);

        byte[] saved = PdfXConformanceTests.Save(document, new PdfSaveOptions().WithPdfAConformance(PdfAConformance.PdfA4));

        Assert.Contains(document.Diagnostics, diagnostic => diagnostic.Code == SavingDiagnostics.PdfANonConformant.Name);
        Assert.Contains("existing PDF/A-4 identification is removed", NotIdentified(document).Message, StringComparison.Ordinal);
        using PdfDocument reopened = PdfDocument.Open(saved);
        Assert.DoesNotContain(reopened.Metadata!.Packet!.Properties, property => property.NamespaceName == PdfAIdNamespace);
    }

    [Fact]
    public void Strict_mode_still_refuses_and_leaves_the_claim_in_place()
    {
        using PdfDocument strict = PdfDocument.Open(Archived(), new PdfOptions().UseStrict());
        string before = CosSnapshot.Of(strict);

        DiagnosticException refused = Assert.Throws<DiagnosticException>(() => PdfXConformanceTests.Save(strict, PdfA2bAndPdfX4()));

        Assert.Equal(SavingDiagnostics.PdfANonConformant.Name, refused.Diagnostic.Code);
        Assert.Equal(before, CosSnapshot.Of(strict));
        Assert.Equal(2, strict.Metadata!.Packet!.PdfAPart);
    }

    [Fact]
    public void A_conformant_save_of_a_pdf_a_file_keeps_writing_the_claim()
    {
        using PdfDocument document = PdfDocument.Open(Archived());

        byte[] saved = PdfXConformanceTests.Save(document, PdfA2b);

        Assert.DoesNotContain(document.Diagnostics, diagnostic => diagnostic.Code == SavingDiagnostics.PdfANotIdentified.Name || diagnostic.Code == SavingDiagnostics.PdfANonConformant.Name);
        using PdfDocument reopened = PdfDocument.Open(saved);
        Assert.Equal(2, reopened.Metadata!.Packet!.PdfAPart);
        Assert.Equal("B", reopened.Metadata.Packet.PdfAConformance);
        Assert.Empty(reopened.ValidatePdfA(PdfAConformance.PdfA2b).Violations);
    }

    [Fact]
    public void A_document_without_a_claim_gets_the_message_without_a_removal()
    {
        using PdfDocument document = PdfDocument.Create();
        DrawStandard14Text(document);

        _ = PdfXConformanceTests.Save(document, PdfA2b);

        Diagnostic notIdentified = NotIdentified(document);
        Assert.DoesNotContain("removed", notIdentified.Message, StringComparison.Ordinal);
    }

    private static void DrawStandard14Text(PdfDocument document)
    {
        using PdfCanvas canvas = document.Pages[0].CreateCanvas();
        canvas.BeginText();
        canvas.SetFont(document.GetStandard14Font(Standard14Font.Helvetica), 12);
        canvas.MoveText(72, 720);
        canvas.ShowText("Hello");
        canvas.EndText();
    }
}
