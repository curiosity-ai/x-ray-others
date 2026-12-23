using System.Text;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Graphics;
using XRay.Pdf.Images;
using XRay.Pdf.Objects;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Writing;

/// <summary>
/// Saving as PDF/A-1b and PDF/A-1a: a PDF 1.4 file with a classic cross-reference table, an ICC version 2 sRGB output
/// intent, and a document information dictionary and XMP packet that agree; what PDF/A-1 forbids (transparency, JPEG 2000, optional
/// content, embedded files, LZW, 16-bit images, cross-reference streams) is refused under the rule of veraPDF's PDF/A-1 profile that
/// forbids it, never rewritten. veraPDF validates the files in <see cref="PdfA1VeraPdfTests"/>; ISO 19005-1 clause citations come
/// with the purchase of the standard.
/// </summary>
public sealed class PdfA1ConformanceTests
{
    private static readonly string NonConformant = SavingDiagnostics.PdfANonConformant.Name;

    [Fact]
    public void A_canvas_document_saves_as_pdf_a_1b_with_a_1_4_header_a_classic_table_matching_metadata_and_an_icc_2_output_intent()
    {
        using PdfDocument document = PdfDocument.Create();
        document.Properties.Title = "Archive";
        document.Properties.Author = "Broadside";
        PdfA2u3bConformanceTests.DrawRgbSquare(document);

        byte[] saved = PdfA2u3bConformanceTests.Save(document, PdfAConformance.PdfA1b);

        Assert.DoesNotContain(document.Diagnostics, diagnostic => diagnostic.Severity != DiagnosticSeverity.Information);
        string text = Encoding.Latin1.GetString(saved);
        Assert.StartsWith("%PDF-1.4\n", text, StringComparison.Ordinal);
        Assert.Contains("\nxref\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("/XRef", text, StringComparison.Ordinal);
        Assert.DoesNotContain("/ObjStm", text, StringComparison.Ordinal);
        using PdfDocument reopened = PdfDocument.Open(saved);
        Assert.Equal(new PdfVersion(1, 4), reopened.Version);
        PdfOutputIntent intent = Assert.Single(reopened.OutputIntents);
        Assert.Equal("GTS_PDFA1", intent.Subtype);
        byte[] profile = reopened.DecodeStream(intent.DestinationProfile!.Stream).ToArray();
        Assert.Equal(2, profile[8]);
        Assert.Equal("mntr", Encoding.ASCII.GetString(profile, 12, 4));
        Assert.False(reopened.Metadata!.Stream.Dictionary.ContainsKey(new CosName("Filter")));
        string packet = PdfA4ConformanceTests.Packet(reopened);
        Assert.Contains("<pdfaid:part>1</pdfaid:part>", packet, StringComparison.Ordinal);
        Assert.Contains("<pdfaid:conformance>B</pdfaid:conformance>", packet, StringComparison.Ordinal);
        Assert.Equal("Archive", reopened.Metadata.Packet!.Title);
        Assert.Equal(reopened.Information!.Title, reopened.Metadata.Packet.Title);
        Assert.Equal(reopened.Information.Author, Assert.Single(reopened.Metadata.Packet.Creators!));
        Assert.Empty(reopened.ValidatePdfA(PdfAConformance.PdfA1b).Violations);
    }

    [Fact]
    public void A_document_information_entry_the_xmp_packet_disagrees_with_is_written_to_both()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Bytes("metadata-xmp.pdf"));
        string? inPacket = document.Metadata!.Packet!.Title;
        var info = new CosDictionary { [new CosName("Title")] = new CosString("In the dictionary"u8.ToArray()) };
        document.Trailer[KnownNames.Info] = document.AddObject(info);

        using PdfDocument reopened = PdfDocument.Open(PdfA2u3bConformanceTests.Save(document, PdfAConformance.PdfA1b));

        Assert.NotEqual("In the dictionary", inPacket);
        Assert.DoesNotContain(document.Diagnostics, diagnostic => diagnostic.Severity != DiagnosticSeverity.Information);
        Assert.Equal("In the dictionary", reopened.Information!.Title);
        Assert.Equal("In the dictionary", reopened.Metadata!.Packet!.Title);
    }

    public static TheoryData<string, string> Refusals => new()
    {
        { "fill alpha", "6.4-6" },
        { "stroke alpha", "6.4-5" },
        { "blend mode", "6.4-4" },
        { "soft mask", "6.4-1" },
        { "image soft mask", "6.4-2" },
        { "JPEG 2000", "6.1.10-1" },
        { "optional content", "6.1.13-1" },
        { "embedded file", "6.1.11-2" },
        { "LZW", "6.1.10-1" },
        { "16-bit image", "6.2.4-4" },
        { "cross-reference stream", "6.1.4-3" },
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public void What_pdf_a_1_forbids_is_refused_with_its_rule_and_the_file_saved_without_the_identification(string feature, string rule)
    {
        using PdfDocument document = PdfDocument.Create();
        PdfSaveOptions options = Break(document, feature, new PdfSaveOptions().WithPdfAConformance(PdfAConformance.PdfA1b));

        using var stream = new MemoryStream();
        document.Save(stream, options);

        Assert.Contains(document.Diagnostics, diagnostic => diagnostic.Code == NonConformant
            && diagnostic.Message.Contains($"veraPDF rule {rule},", StringComparison.Ordinal) && diagnostic.Message.Contains("PDF/A-1b", StringComparison.Ordinal));
        Assert.Contains(document.Diagnostics, diagnostic => diagnostic.Code == SavingDiagnostics.PdfANotIdentified.Name);
        using PdfDocument reopened = PdfDocument.Open(stream.ToArray());
        Assert.Null(reopened.Metadata?.Packet?.PdfAPart);
    }

    [Fact]
    public void A_transparency_group_of_the_corpus_is_refused_in_strict_mode_and_the_document_left_as_it_was()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Bytes("transparency-groups.pdf"), new PdfOptions().UseStrict());
        string before = CosSnapshot.Of(document);

        DiagnosticException refused = Assert.Throws<DiagnosticException>(() => PdfA2u3bConformanceTests.Save(document, PdfAConformance.PdfA1b));

        Assert.Equal(NonConformant, refused.Diagnostic.Code);
        Assert.Contains("veraPDF rule 6.4-", refused.Diagnostic.Message, StringComparison.Ordinal);
        Assert.Equal(before, CosSnapshot.Of(document));
        Assert.Contains(Rules(document, PdfAConformance.PdfA1b), rule => rule == "6.4-3");
    }

    [Fact]
    public void A_pdf_a_2b_save_of_the_same_transparency_reports_nothing()
    {
        using PdfDocument document = PdfDocument.Create();
        Break(document, "fill alpha", new PdfSaveOptions());

        Assert.Empty(Rules(document, PdfAConformance.PdfA2b));
        Assert.Equal(["6.4-6"], Rules(document, PdfAConformance.PdfA1b));
    }

    [Fact]
    public void Level_a_requires_tags_and_a_tagged_document_saves_as_pdf_a_1a()
    {
        using PdfDocument untagged = PdfDocument.Create();
        PdfA2u3bConformanceTests.DrawType3Text(untagged, "g1", toUnicode: "<41> <0041>");
        using PdfDocument tagged = PdfALevelAConformanceTests.TaggedDocument();

        byte[] saved = PdfA2u3bConformanceTests.Save(tagged, PdfAConformance.PdfA1a);

        Assert.Equal(["6.8.3.3-1", "6.8.2.2-1"], Rules(untagged, PdfAConformance.PdfA1a));
        Assert.Empty(Rules(untagged, PdfAConformance.PdfA1b));
        Assert.DoesNotContain(tagged.Diagnostics, diagnostic => diagnostic.Severity != DiagnosticSeverity.Information);
        using PdfDocument reopened = PdfDocument.Open(saved);
        Assert.Contains("<pdfaid:conformance>A</pdfaid:conformance>", PdfA4ConformanceTests.Packet(reopened), StringComparison.Ordinal);
        Assert.True(reopened.MarkInfo.Marked);
    }

    [Fact]
    public void Converting_transparency_to_pdf_a_1b_reports_it_not_converted()
    {
        using PdfDocument document = PdfDocument.Create();
        Break(document, "fill alpha", new PdfSaveOptions());

        PdfAConversion conversion = document.ConvertToPdfA(PdfAConformance.PdfA1b);

        Assert.False(conversion.IsConformant);
        Assert.Contains(conversion.NotConverted, item => item.Contains("transparency", StringComparison.Ordinal) && item.Contains("6.4-5, 6.4-6", StringComparison.Ordinal));
        Assert.Contains(conversion.Violations, violation => violation.Rule == "6.4-6");
    }

    [Fact]
    public void Converting_a_pdf_a_2b_file_to_pdf_a_1b_writes_its_srgb_output_intent_as_icc_version_2()
    {
        using PdfDocument original = PdfDocument.Create();
        PdfA2u3bConformanceTests.DrawRgbSquare(original);
        using PdfDocument document = PdfDocument.Open(PdfA2u3bConformanceTests.Save(original, PdfAConformance.PdfA2b));
        Assert.Contains("6.2.2-1", Rules(document, PdfAConformance.PdfA1b));

        PdfAConversion conversion = document.ConvertToPdfA(PdfAConformance.PdfA1b);

        Assert.True(conversion.IsConformant);
        Assert.Contains(conversion.Changes, item => item.Contains("ICC version 2 (rule 6.2.2-1)", StringComparison.Ordinal));
    }

    [Fact]
    public void A_file_validated_as_pdf_a_1b_reports_a_transparency_group_by_its_pdf_a_1_rule()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Bytes("transparency-groups.pdf"));

        IReadOnlyList<string> rules = [.. document.ValidatePdfA(PdfAConformance.PdfA1b).Violations.Select(violation => violation.Rule)];

        Assert.Contains("6.4-3", rules);
        Assert.DoesNotContain(rules, rule => rule.StartsWith("6.2.10-", StringComparison.Ordinal) || rule.StartsWith("6.9-", StringComparison.Ordinal));
    }

    public static TheoryData<string, PdfAConformance, string> RenumberedRules => new()
    {
        { "file attachment annotation", PdfAConformance.PdfA1b, "6.5.2-1" },
        { "polygon annotation", PdfAConformance.PdfA1b, "6.5.2-1" },
        { "annotation opacity", PdfAConformance.PdfA1b, "6.5.3-1" },
        { "hidden annotation", PdfAConformance.PdfA1b, "6.5.3-2" },
        { "JavaScript open action", PdfAConformance.PdfA1b, "6.6.1-1" },
        { "GoToE open action", PdfAConformance.PdfA1b, "6.6.1-1" },
        { "catalog additional actions", PdfAConformance.PdfA1b, "6.6.2-3" },
        { "NeedAppearances", PdfAConformance.PdfA1b, "6.9-1" },
        { "language with digits", PdfAConformance.PdfA1a, "6.8.4-1" },
    };

    [Theory]
    [MemberData(nameof(RenumberedRules))]
    public void A_rule_pdf_a_1_shares_with_pdf_a_2_is_reported_by_its_pdf_a_1_identifier(string violation, PdfAConformance conformance, string rule)
    {
        using PdfDocument document = PdfALevelAConformanceTests.TaggedDocument();
        CosDictionary catalog = document.Catalog;
        var annotation = new CosDictionary
        {
            [new CosName("Type")] = new CosName("Annot"),
            [new CosName("Subtype")] = new CosName("Square"),
            [new CosName("Rect")] = new CosArray([new CosInteger(0), new CosInteger(0), new CosInteger(10), new CosInteger(10)]),
            [new CosName("F")] = new CosInteger(4),
            [new CosName("AP")] = new CosDictionary { [new CosName("N")] = Form(document) },
        };
        switch (violation)
        {
            case "file attachment annotation":
                annotation[new CosName("Subtype")] = new CosName("FileAttachment");
                break;
            case "polygon annotation":
                annotation[new CosName("Subtype")] = new CosName("Polygon");
                break;
            case "annotation opacity":
                annotation[new CosName("CA")] = new CosReal(0.5);
                break;
            case "hidden annotation":
                annotation[new CosName("F")] = new CosInteger(4 | 2);
                break;
            case "JavaScript open action":
                catalog[new CosName("OpenAction")] = new CosDictionary { [new CosName("S")] = new CosName("JavaScript"), [new CosName("JS")] = new CosString("app.alert(1)"u8.ToArray()) };
                break;
            case "GoToE open action":
                catalog[new CosName("OpenAction")] = new CosDictionary { [new CosName("S")] = new CosName("GoToE"), [new CosName("D")] = new CosName("Top") };
                break;
            case "catalog additional actions":
                catalog[new CosName("AA")] = new CosDictionary();
                break;
            case "NeedAppearances":
                catalog[new CosName("AcroForm")] = new CosDictionary { [new CosName("Fields")] = new CosArray(), [new CosName("NeedAppearances")] = CosBoolean.True };
                break;
            default:
                catalog[new CosName("Lang")] = new CosString("en-12"u8.ToArray());
                break;
        }

        document.Pages[0].Dictionary[new CosName("Annots")] = new CosArray([document.AddObject(annotation)]);

        Assert.Contains(rule, Rules(document, conformance));
    }

    [Fact]
    public void The_pdf_a_1_levels_are_part_1_based_on_pdf_1_4()
    {
        Assert.Equal(1, XRay.Pdf.Writing.PdfALevels.Part(PdfAConformance.PdfA1b));
        Assert.Equal("B", XRay.Pdf.Writing.PdfALevels.Level(PdfAConformance.PdfA1b));
        Assert.Equal("A", XRay.Pdf.Writing.PdfALevels.Level(PdfAConformance.PdfA1a));
        Assert.Equal(new PdfVersion(1, 4), XRay.Pdf.Writing.PdfALevels.BaseVersion(PdfAConformance.PdfA1a));
        Assert.Equal("PDF/A-1a", XRay.Pdf.Writing.PdfALevels.Describe(PdfAConformance.PdfA1a));
    }

    /// <summary>Adds what <paramref name="feature"/> names to <paramref name="document"/>, and returns the save options that write it.</summary>
    private static PdfSaveOptions Break(PdfDocument document, string feature, PdfSaveOptions options)
    {
        PdfPage page = document.Pages[0];
        switch (feature)
        {
            case "fill alpha" or "stroke alpha" or "blend mode":
                using (PdfCanvas canvas = page.CreateCanvas())
                {
                    if (feature == "fill alpha")
                    {
                        canvas.SetFillAlpha(0.5);
                    }
                    else if (feature == "stroke alpha")
                    {
                        canvas.SetStrokeAlpha(0.5);
                    }
                    else
                    {
                        canvas.SetBlendMode(BlendMode.Multiply);
                    }

                    canvas.SetFillColor(PdfColor.FromRgb(1, 0, 0));
                    canvas.Rectangle(72, 600, 100, 100);
                    canvas.Fill();
                }

                return options;
            case "soft mask":
                Resources(document, page)[new CosName("ExtGState")] = new CosDictionary
                {
                    [new CosName("GS1")] = new CosDictionary { [new CosName("SMask")] = new CosDictionary { [new CosName("S")] = new CosName("Luminosity"), [new CosName("G")] = Form(document) } },
                };
                SetContent(document, page, "/GS1 gs 0 0 1 rg 72 600 100 100 re f");
                return options;
            case "image soft mask" or "JPEG 2000" or "LZW":
                var image = new CosStream(
                    new CosDictionary
                    {
                        [new CosName("Type")] = new CosName("XObject"),
                        [new CosName("Subtype")] = new CosName("Image"),
                        [new CosName("Width")] = new CosInteger(1),
                        [new CosName("Height")] = new CosInteger(1),
                        [new CosName("ColorSpace")] = new CosName("DeviceGray"),
                        [new CosName("BitsPerComponent")] = new CosInteger(8),
                    },
                    new byte[] { 0x80 });
                if (feature == "image soft mask")
                {
                    image.Dictionary[new CosName("SMask")] = document.AddObject(new CosStream(
                        new CosDictionary
                        {
                            [new CosName("Type")] = new CosName("XObject"),
                            [new CosName("Subtype")] = new CosName("Image"),
                            [new CosName("Width")] = new CosInteger(1),
                            [new CosName("Height")] = new CosInteger(1),
                            [new CosName("ColorSpace")] = new CosName("DeviceGray"),
                            [new CosName("BitsPerComponent")] = new CosInteger(8),
                        },
                        "@"u8.ToArray()));
                }
                else
                {
                    image.Dictionary[new CosName("Filter")] = new CosName(feature == "LZW" ? "LZWDecode" : "JPXDecode");
                }

                Resources(document, page)[new CosName("XObject")] = new CosDictionary { [new CosName("Im1")] = document.AddObject(image) };
                SetContent(document, page, "q 100 0 0 100 72 600 cm /Im1 Do Q");
                return options;
            case "optional content":
                PdfOptionalContentGroup group = document.CreateOptionalContentGroup("Layer");
                using (PdfCanvas canvas = page.CreateCanvas())
                {
                    canvas.BeginOptionalContent(group);
                    canvas.Rectangle(72, 600, 100, 100);
                    canvas.Fill();
                    canvas.EndMarkedContent();
                }

                return options;
            case "embedded file":
                document.AddEmbeddedFile("notes.txt", document.CreateEmbeddedFile("notes.txt", "notes"u8, new PdfEmbeddedFileOptions().WithMediaType("text/plain")));
                return options;
            case "16-bit image":
                PdfImage deep = document.CreateImage(new byte[2 * 2 * 2], new PdfImageLayout(2, 2, PdfDeviceGrayColorSpace.Instance, 16), PdfImageCompression.Flate);
                using (PdfCanvas canvas = page.CreateCanvas())
                {
                    canvas.DrawImage(deep, 72, 600, 100, 100);
                }

                return options;
            default:
                return options.WithCrossReferenceLayout(PdfCrossReferenceLayout.Stream);
        }
    }

    private static CosDictionary Resources(PdfDocument document, PdfPage page)
    {
        if (document.Resolve(page.Dictionary.GetValueOrDefault(KnownNames.Resources)) is not CosDictionary resources)
        {
            resources = [];
            page.Dictionary[KnownNames.Resources] = resources;
        }

        return resources;
    }

    private static CosReference Form(PdfDocument document) => document.AddObject(new CosStream(
        new CosDictionary
        {
            [new CosName("Type")] = new CosName("XObject"),
            [new CosName("Subtype")] = new CosName("Form"),
            [new CosName("BBox")] = new CosArray([new CosInteger(0), new CosInteger(0), new CosInteger(100), new CosInteger(100)]),
            [new CosName("Resources")] = new CosDictionary(),
        },
        "0.5 g 0 0 100 100 re f"u8.ToArray()));

    private static void SetContent(PdfDocument document, PdfPage page, string content) =>
        page.Dictionary[new CosName("Contents")] = document.AddObject(new CosStream(new CosDictionary(), Encoding.ASCII.GetBytes(content)));

    /// <summary>The rules the check step of a save at <paramref name="conformance"/> reports, in order.</summary>
    private static string[] Rules(PdfDocument document, PdfAConformance conformance) =>
        [.. XRay.Pdf.Writing.PdfAChecker.Check(document, new PdfSaveOptions().WithPdfAConformance(conformance)).Select(violation => violation.Rule)];
}
