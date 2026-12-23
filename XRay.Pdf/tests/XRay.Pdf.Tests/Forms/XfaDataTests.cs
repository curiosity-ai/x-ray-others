using System.Text;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Forms;
using XRay.Pdf.Objects;
using XRay.Pdf.Tests.Document;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Forms;

/// <summary>Reading and writing the XFA datasets packet as data, without rendering XFA (ISO 32000-2 Annex K; XFA 3.3 "Data Model"; issue 692 upstream).</summary>
public sealed class XfaDataTests
{
    private const string DatasetsStart = "<xfa:datasets xmlns:xfa=\"http://www.xfa.org/schema/xfa-data/1.0/\">";

    [Fact]
    public void The_datasets_packet_of_a_packet_array_reads_its_values_and_paths()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("xfa-hybrid.pdf"));
        PdfXfaData data = document.AcroForm!.Xfa!.Data!;

        Assert.Equal(["form1.name", "form1.address.city", "form1.agree", "form1.notes", "form1.phone"], data.Paths);
        Assert.Equal("Ada", data.GetValue("form1.name"));
        Assert.Equal("Ada", data.GetValue("form1[0].name[0]"));
        Assert.Equal("Paris", data.GetValue("form1.address.city"));
        Assert.Equal(string.Empty, data.GetValue("form1.phone"));
        Assert.Null(data.GetValue("form1"));
        Assert.Null(data.GetValue("form1.name[1]"));
        Assert.Null(data.GetValue("form1.missing"));
        _ = Assert.Throws<ArgumentException>(() => data.GetValue("form1..name"));
        _ = Assert.Throws<ArgumentException>(() => data.GetValue("form1.name[x]"));
        Assert.Equal(["XfaFormPresent"], document.Diagnostics.Select(diagnostic => diagnostic.Code));
    }

    [Fact]
    public void A_set_value_is_escaped_written_to_the_same_flate_stream_and_survives_a_save()
    {
        byte[] saved;
        using (PdfDocument document = PdfDocument.Open(Corpus.Path("xfa-hybrid.pdf")))
        {
            PdfXfaPacket packet = document.AcroForm!.Xfa!.Packets[2];
            string before = Decode(document, packet.Stream);
            PdfXfaData data = document.AcroForm.Xfa.Data!;

            data.SetValue("form1.name", "Grace & <Co>\r\n");

            Assert.Equal("Grace & <Co>\r\n", data.GetValue("form1.name"));
            Assert.Equal(before.Replace("<name>Ada</name>", "<name>Grace &amp; &lt;Co&gt;&#xD;\n</name>", StringComparison.Ordinal), Decode(document, packet.Stream));
            Assert.Equal(22, document.AcroForm.Xfa.Packets[2].Reference!.ObjectNumber);
            Assert.Equal("FlateDecode", ((CosName)packet.Stream.Dictionary[new CosName("Filter")]).Value);
            using var output = new MemoryStream();
            document.Save(output);
            saved = output.ToArray();
        }

        using PdfDocument reopened = PdfDocument.Open(saved);
        Assert.Equal("Grace & <Co>\r\n", reopened.AcroForm!.Xfa!.Data!.GetValue("form1.name"));
        Assert.Equal("Paris", reopened.AcroForm.Xfa.Data.GetValue("form1.address.city"));
    }

    [Fact]
    public void Missing_values_are_created_under_existing_data_groups_and_empty_elements_are_opened()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("xfa-hybrid.pdf"));
        PdfXfaData data = document.AcroForm!.Xfa!.Data!;

        data.SetValue("form1.phone", "555");
        data.SetValue("form1.email", "ada@example.com");
        data.SetValue("form1.name[1]", "Second");
        data.SetValue("form1.address.zip", "75001");

        Assert.Equal(
            ["form1.name[0]", "form1.name[1]", "form1.address.city", "form1.address.zip", "form1.agree", "form1.notes", "form1.phone", "form1.email"],
            data.Paths);
        string xml = Decode(document, document.AcroForm.Xfa.Packets[2].Stream);
        Assert.Contains("<name>Ada</name><name>Second</name>", xml, StringComparison.Ordinal);
        Assert.Contains("<address xfa:dataNode=\"dataGroup\"><city>Paris</city><zip>75001</zip></address>", xml, StringComparison.Ordinal);
        Assert.Contains("<phone>555</phone>", xml, StringComparison.Ordinal);
        Assert.Contains("<email>ada@example.com</email></form1>", xml, StringComparison.Ordinal);
        Assert.Contains("<dd:dataDescription xmlns:dd=\"http://ns.adobe.com/data-description/\" dd:name=\"form1\"><form1><name/><address><city/></address></form1></dd:dataDescription>", xml, StringComparison.Ordinal);

        _ = Assert.Throws<ArgumentException>(() => data.SetValue("form1.nope.x", "1"));
        _ = Assert.Throws<ArgumentException>(() => data.SetValue("form1.name[3]", "1"));
        _ = Assert.Throws<ArgumentException>(() => data.SetValue("form1.name", "\u0001"));
        _ = Assert.Throws<InvalidOperationException>(() => data.SetValue("form1.address", "1"));
        _ = Assert.Throws<InvalidOperationException>(() => data.SetValue("form1.name.first", "1"));
    }

    [Fact]
    public void Unchanged_data_round_trips_byte_for_byte()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("xfa-hybrid.pdf"));
        CosStream stream = document.AcroForm!.Xfa!.Packets[2].Stream;
        byte[] encoded = stream.EncodedData.ToArray();
        PdfXfaData data = document.AcroForm.Xfa.Data!;

        data.SetValue("form1.name", "Ada");
        data.SetValue("form1.phone", null);
        data.SetValue("form1.phone", string.Empty);

        Assert.Equal(encoded, stream.EncodedData.ToArray());
    }

    [Fact]
    public void A_single_stream_xdp_changes_only_the_bytes_of_the_value_and_keeps_its_line_ends_and_other_packets()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("xfa-single-stream.pdf"));
        PdfXfaForm xfa = document.AcroForm!.Xfa!;
        PdfXfaPacket packet = Assert.Single(xfa.Packets);
        string before = Decode(document, packet.Stream);

        xfa.Data!.SetValue("form1.name", "Grace");
        xfa.Data.SetValue("form1.phone", "555");

        string after = Decode(document, packet.Stream);
        Assert.Equal(before.Replace("<name>Ada</name>", "<name>Grace</name>", StringComparison.Ordinal).Replace("<phone/>", "<phone>555</phone>", StringComparison.Ordinal), after);
        Assert.Contains("</xfa:datasets>\r\n<!-- localeSet", after, StringComparison.Ordinal);
        Assert.Equal(["form1.name", "form1.address.city", "form1.agree", "form1.notes", "form1.phone"], xfa.Data.Paths);
    }

    [Fact]
    public void A_malformed_datasets_packet_gives_no_data_and_a_warning_and_stays_unchanged()
    {
        byte[] file = XfaFile($"{DatasetsStart}<xfa:data><form1><name>Ada</nom></form1></xfa:data></xfa:datasets>");
        using (PdfDocument document = PdfDocument.Open(file))
        {
            PdfXfaForm xfa = document.AcroForm!.Xfa!;
            byte[] encoded = xfa.Packets[1].Stream.EncodedData.ToArray();

            Assert.Null(xfa.Data);

            Diagnostic warning = Assert.Single(document.Diagnostics, diagnostic => diagnostic.Code == "XfaDatasetsInvalid");
            Assert.Equal(DiagnosticSeverity.Warning, warning.Severity);
            Assert.Equal(encoded, xfa.Packets[1].Stream.EncodedData.ToArray());
            Assert.Equal(0, document.AcroForm.SynchronizeXfaData());
        }

        using PdfDocument strict = PdfDocument.Open(file, new PdfOptions().UseStrict());
        DiagnosticException exception = Assert.Throws<DiagnosticException>(() => strict.AcroForm!.Xfa!.Data);
        Assert.Equal("XfaDatasetsInvalid", exception.Diagnostic.Code);
    }

    [Fact]
    public void Bytes_that_are_not_utf8_are_malformed_and_a_packet_without_data_has_none()
    {
        byte[] latin1 = Encoding.Latin1.GetBytes($"{DatasetsStart}<xfa:data><a>café</a></xfa:data></xfa:datasets>");
        using (PdfDocument document = PdfDocument.Open(XfaFile(latin1)))
        {
            Assert.Null(document.AcroForm!.Xfa!.Data);
            Assert.Contains(document.Diagnostics, diagnostic => diagnostic.Code == "XfaDatasetsInvalid");
        }

        using PdfDocument empty = PdfDocument.Open(XfaFile($"{DatasetsStart}</xfa:datasets>"));
        Assert.Null(empty.AcroForm!.Xfa!.Data);
        Assert.DoesNotContain(empty.Diagnostics, diagnostic => diagnostic.Code == "XfaDatasetsInvalid");
    }

    [Fact]
    public void Rich_text_values_and_data_groups_are_not_values()
    {
        using PdfDocument document = PdfDocument.Open(XfaFile(
            $"﻿{DatasetsStart}<xfa:data><form1><memo><body xmlns=\"http://www.w3.org/1999/xhtml\"><p>Hi</p></body></memo>"
            + "<group xfa:dataNode=\"dataGroup\"/><plain>&#x41;&amp;<![CDATA[<b>]]></plain></form1></xfa:data></xfa:datasets>"));
        PdfXfaData data = document.AcroForm!.Xfa!.Data!;

        Assert.Equal(["form1.plain"], data.Paths);
        Assert.Null(data.GetValue("form1.memo"));
        Assert.Null(data.GetValue("form1.memo.body.p"));
        Assert.Equal("A&<b>", data.GetValue("form1.plain"));
        _ = Assert.Throws<InvalidOperationException>(() => data.SetValue("form1.memo", "x"));

        data.SetValue("form1.group.item", "1");
        Assert.Equal("1", data.GetValue("form1.group.item"));
        Assert.StartsWith("﻿", Encoding.UTF8.GetString(document.DecodeStream(document.AcroForm.Xfa.Packets[1].Stream).Span), StringComparison.Ordinal);
    }

    internal static string Decode(PdfDocument document, CosStream stream) => Encoding.UTF8.GetString(document.DecodeStream(stream).Span);

    /// <summary>A static form with no fields and an XFA array of a template and the given datasets packet.</summary>
    internal static byte[] XfaFile(string datasets) => XfaFile(Encoding.UTF8.GetBytes(datasets));

    private static byte[] XfaFile(byte[] datasets)
    {
        string body = Encoding.Latin1.GetString(datasets);
        return new TestPdf().Build(
            "<< /Type /Catalog /Pages 2 0 R /AcroForm 4 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << >> >>",
            "<< /Fields [] /XFA [(template) 5 0 R (datasets) 6 0 R] >>",
            "<< /Length 10 >>\nstream\n<template>\nendstream",
            $"<< /Length {datasets.Length} >>\nstream\n{body}\nendstream");
    }
}
