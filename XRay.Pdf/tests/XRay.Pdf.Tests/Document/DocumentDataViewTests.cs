using System.Text;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Graphics;
using XRay.Pdf.Images;
using XRay.Pdf.Objects;
using XRay.Pdf.Tests.Graphics;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Document;

/// <summary>
/// Typed views of document data that was only preserved: article threads, thumbnails, geospatial measures and point
/// data, page-piece dictionaries, Web Capture, document parts and the PDF 2.0 output intent entries. ISO 32000-2 §12.4.3, §12.3.4,
/// §12.10, §14.5, §14.10, §14.12, §14.11.5.
/// </summary>
public sealed class DocumentDataViewTests
{
    private static readonly PdfOptions Strict = new PdfOptions().UseStrict();

    [Fact]
    public void An_article_thread_reads_its_information_and_its_beads_in_reading_order()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("article-threads.pdf"), Strict);

        PdfArticleThread thread = Assert.Single(document.ArticleThreads);
        Assert.Equal("Man Bites Dog", thread.Information!.Title);
        Assert.Equal("Broadside", thread.Information.Author);
        Assert.Equal("Man Bites Dog", thread.ToString());
        Assert.Null(thread.Metadata);
        Assert.Equal(new CosReference(6, 0), thread.Reference);

        IReadOnlyList<PdfArticleBead> beads = thread.Beads;
        Assert.Equal([7, 8, 9], beads.Select(bead => bead.Reference!.ObjectNumber));
        Assert.Equal([0, 0, 1], beads.Select(bead => document.Pages.IndexOf(bead.Page!)));
        Assert.Equal(new PdfRectangle(322, 400, 540, 700), beads[1].Rectangle);
        Assert.Same(thread.Dictionary, beads[0].Thread!.Dictionary);
        Assert.Same(beads[0].Dictionary, thread.FirstBead!.Dictionary);
        Assert.Same(beads[0].Dictionary, beads[2].Next!.Dictionary);
        Assert.Same(beads[2].Dictionary, beads[0].Previous!.Dictionary);
        Assert.Empty(document.Diagnostics);
    }

    [Fact]
    public void A_page_lists_its_article_beads_in_drawing_order()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("article-threads.pdf"), Strict);

        Assert.Equal([7, 8], document.Pages[0].ArticleBeads.Select(bead => bead.Reference!.ObjectNumber));
        Assert.Equal(9, Assert.Single(document.Pages[1].ArticleBeads).Reference!.ObjectNumber);

        using PdfDocument none = PdfDocument.Open(Corpus.Path("empty-page.pdf"), Strict);
        Assert.Empty(none.ArticleThreads);
        Assert.Empty(none.Pages[0].ArticleBeads);
    }

    [Fact]
    public void A_broken_bead_chain_ends_where_it_breaks_and_is_reported()
    {
        // Object 4 is a thread whose first bead (5) points on to bead 6, which has no N; object 7's chain returns to bead 9, not 8.
        byte[] file = new TestPdf().Build(
            "<< /Type /Catalog /Pages 2 0 R /Threads [4 0 R 7 0 R 12 << >>] >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /Resources << >> /MediaBox [0 0 612 792] /B [5 0 R 12] >>",
            "<< /Type /Thread /F 5 0 R >>",
            "<< /Type /Bead /T 4 0 R /N 6 0 R /V 6 0 R /P 3 0 R /R [0 0 10 10] >>",
            "<< /Type /Bead /V 5 0 R /P 3 0 R /R [10 0 0 10] >>",
            "<< /Type /Thread /F 8 0 R >>",
            "<< /Type /Bead /N 9 0 R /P 3 0 R /R [0 0 10 10] >>",
            "<< /Type /Bead /N 10 0 R /P 3 0 R /R [0 0 10 10] >>",
            "<< /Type /Bead /N 9 0 R /P 3 0 R /R [0 0 10 10] >>");
        using PdfDocument document = PdfDocument.Open(file);

        IReadOnlyList<PdfArticleThread> threads = document.ArticleThreads;
        Assert.Equal(3, threads.Count);
        Assert.Equal("ArticleThreadInvalid", Assert.Single(document.Diagnostics).Code);

        Assert.Equal(2, threads[0].Beads.Count);
        Assert.Equal(new PdfRectangle(0, 0, 10, 10), threads[0].Beads[1].Rectangle);
        Assert.Equal(3, threads[1].Beads.Count);
        Assert.Empty(threads[2].Beads);
        Assert.Null(threads[2].FirstBead);
        Assert.Equal("Article thread", threads[2].ToString());
        Assert.Single(document.Pages[0].ArticleBeads);
        Assert.Equal(5, document.Diagnostics.Count);
        Assert.All(document.Diagnostics, diagnostic => Assert.Equal(DocumentDiagnostics.ArticleThreadInvalid.Name, diagnostic.Code));

        using PdfDocument strict = PdfDocument.Open(file, Strict);
        Assert.Equal("ArticleThreadInvalid", Assert.Throws<DiagnosticException>(() => strict.ArticleThreads).Diagnostic.Code);
        Assert.Equal("ArticleThreadInvalid", Assert.Throws<DiagnosticException>(() => strict.Pages[0].ArticleBeads).Diagnostic.Code);
    }

    [Fact]
    public void A_page_thumbnail_reads_as_an_image_and_decodes()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("page-thumbnail.pdf"), Strict);

        PdfImage thumbnail = Assert.IsType<PdfImage>(document.Pages[0].Thumbnail);
        Assert.Equal(8, thumbnail.Width);
        Assert.Equal(10, thumbnail.Height);
        using DecodedImage decoded = Assert.IsType<DecodedImage>(thumbnail.Decode());
        Assert.Equal(8, decoded.Geometry.Width);
        Assert.Equal(10, decoded.Geometry.Height);
        Assert.Empty(document.Diagnostics);

        using PdfDocument none = PdfDocument.Open(Corpus.Path("empty-page.pdf"), Strict);
        Assert.Null(none.Pages[0].Thumbnail);
    }

    [Fact]
    public void A_thumbnail_that_is_not_an_image_stream_is_ignored_and_reported()
    {
        byte[] file = TestPdf.OnePage("/MediaBox [0 0 612 792] /Thumb << /Width 8 >>");
        using PdfDocument document = PdfDocument.Open(file);

        Assert.Null(document.Pages[0].Thumbnail);
        Assert.Equal("ThumbnailInvalid", Assert.Single(document.Diagnostics).Code);

        using PdfDocument strict = PdfDocument.Open(file, Strict);
        Assert.Equal("ThumbnailInvalid", Assert.Throws<DiagnosticException>(() => strict.Pages[0].Thumbnail).Diagnostic.Code);
    }

    [Fact]
    public void A_thumbnail_set_on_a_page_reads_back_as_the_same_image()
    {
        using PdfDocument source = PdfDocument.Open(Corpus.Path("page-thumbnail.pdf"), Strict);
        using PdfDocument reopened = PdfDocument.Open(CanvasTests.Saved(source), Strict);

        Assert.Equal(8, reopened.Pages[0].Thumbnail!.Width);
        Assert.Empty(reopened.Diagnostics);
    }

    [Fact]
    public void A_geospatial_measure_reads_its_coordinate_systems_units_and_registration_points()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("measure-geospatial.pdf"), Strict);

        PdfViewport viewport = Assert.Single(document.Pages[0].Viewports);
        PdfMeasure measure = Assert.IsType<PdfMeasure>(viewport.Measure);
        Assert.Equal(PdfMeasureCoordinateSystem.Geospatial, measure.CoordinateSystem);
        PdfGeospatialMeasure geo = Assert.IsType<PdfGeospatialMeasure>(measure.Geospatial);
        Assert.Same(measure.Dictionary, geo.Dictionary);

        Assert.Equal([0, 0, 0, 1, 1, 1, 1, 0], geo.Bounds);
        Assert.False(geo.CoordinateSystem!.IsProjected);
        Assert.Equal(4326, geo.CoordinateSystem.Epsg);
        Assert.Null(geo.CoordinateSystem.WellKnownText);
        Assert.Equal("EPSG:4326", geo.CoordinateSystem.ToString());
        Assert.True(geo.DisplayCoordinateSystem!.IsProjected);
        Assert.Equal(32610, geo.DisplayCoordinateSystem.Epsg);
        Assert.StartsWith("PROJCS[\"WGS 84 / UTM zone 10N\"", geo.DisplayCoordinateSystem.WellKnownText, StringComparison.Ordinal);
        Assert.Equal("KM", geo.LinearDisplayUnit!.Value);
        Assert.Equal("SQKM", geo.AreaDisplayUnit!.Value);
        Assert.Equal("DEG", geo.AngularDisplayUnit!.Value);
        Assert.Equal([47.5, -122.5, 47.7, -122.5, 47.7, -122.2, 47.5, -122.2], geo.GeographicPoints);
        Assert.Equal([0, 0, 0, 1, 1, 1, 1, 0], geo.LocalPoints);
        Assert.Null(geo.ProjectionMatrix);

        PdfPointData cloud = Assert.Single(viewport.PointData);
        Assert.Equal(["LAT", "LON", "ALT"], cloud.Names.Select(name => name.Value));
        Assert.Equal(2, cloud.Points.Count);
        Assert.Equal([47.55, -122.3, 120], cloud.Points[1].Select(value => ((CosNumber)value).ToDouble()));
        Assert.Empty(document.Diagnostics);
    }

    [Fact]
    public void A_rectilinear_measure_has_no_geospatial_view()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("measure-viewport.pdf"), Strict);

        PdfViewport viewport = Assert.Single(document.Pages[0].Viewports);
        Assert.Null(viewport.Measure!.Geospatial);
        Assert.Empty(viewport.PointData);
    }

    [Fact]
    public void A_malformed_geospatial_measure_reads_what_it_can_and_reports_the_rest()
    {
        byte[] file = TestPdf.OnePage(
            "/MediaBox [0 0 612 792] /VP [<< /Type /Viewport /BBox [0 0 612 792] /PtData [12 << /Subtype /Cloud /Names [/LAT 3] /XPTS [[1 2] 4] >>] "
            + "/Measure << /Type /Measure /Subtype /GEO /Bounds [0 0 1] /GCS << /Type /Other >> /PDU [/M] /GPTS [1 2 3 4] /LPTS [0 0] /PCSM [1 2] >> >>]");
        using PdfDocument document = PdfDocument.Open(file);
        PdfViewport viewport = Assert.Single(document.Pages[0].Viewports);
        PdfGeospatialMeasure geo = viewport.Measure!.Geospatial!;

        Assert.Equal([0, 0, 0, 1, 1, 1, 1, 0], geo.Bounds);
        Assert.False(geo.CoordinateSystem!.IsProjected);
        Assert.Null(geo.CoordinateSystem.Epsg);
        Assert.Equal(string.Empty, geo.CoordinateSystem.ToString());
        Assert.Null(geo.DisplayCoordinateSystem);
        Assert.Null(geo.LinearDisplayUnit);
        Assert.Equal(4, geo.GeographicPoints.Count);
        Assert.Equal(2, geo.LocalPoints.Count);
        Assert.Null(geo.ProjectionMatrix);
        PdfPointData cloud = Assert.Single(viewport.PointData);
        Assert.Equal("LAT", Assert.Single(cloud.Names).Value);
        Assert.Single(cloud.Points);

        Assert.NotEmpty(document.Diagnostics);
        Assert.All(document.Diagnostics, diagnostic => Assert.Equal("GeospatialMeasureInvalid", diagnostic.Code));

        using PdfDocument strict = PdfDocument.Open(file, Strict);
        PdfViewport strictViewport = Assert.Single(strict.Pages[0].Viewports);
        Assert.Equal("GeospatialMeasureInvalid", Assert.Throws<DiagnosticException>(() => strictViewport.Measure!.Geospatial!.Bounds).Diagnostic.Code);
        Assert.Equal("GeospatialMeasureInvalid", Assert.Throws<DiagnosticException>(() => strictViewport.PointData).Diagnostic.Code);
    }

    [Fact]
    public void An_image_and_a_form_xobject_read_their_measure_and_point_data()
    {
        const string geo = "/Measure << /Type /Measure /Subtype /GEO /GCS << /Type /GEOGCS /EPSG 4326 >> /GPTS [0 0 0 1 1 1 1 0] >> "
            + "/PtData << /Type /PtData /Subtype /Cloud /Names [/LAT /LON] /XPTS [[1 2]] >>";
        byte[] file = new TestPdf().Build(
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /XObject << /Im1 4 0 R /Fm1 5 0 R >> >> >>",
            "<< /Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /ASCIIHexDecode " + geo + " /Length 3 >>\nstream\n80>\nendstream",
            "<< /Type /XObject /Subtype /Form /BBox [0 0 10 10] /PieceInfo << /BRDS_App << /LastModified (D:20240102030405Z) >> >> /LastModified (D:20240102030405Z) " + geo + " /Length 0 >>\nstream\n\nendstream");
        using PdfDocument document = PdfDocument.Open(file, Strict);

        PdfImage image = Assert.IsType<PdfImage>(document.GetImage(new CosReference(4, 0)));
        Assert.Equal(4326, image.Measure!.Geospatial!.CoordinateSystem!.Epsg);
        Assert.Equal(2, Assert.Single(image.PointData).Names.Count);

        // The form is object 5; a form XObject view is made for it by drawing on the document, so its entries are copied to a new one.
        var source = (CosStream)document.Resolve(new CosReference(5, 0));
        PdfFormXObject form = document.CreateFormXObject(new PdfRectangle(0, 0, 10, 10));
        foreach (string key in new[] { "Measure", "PtData", "PieceInfo" })
        {
            form.Dictionary[new CosName(key)] = source.Dictionary[new CosName(key)];
        }

        Assert.Equal(PdfMeasureCoordinateSystem.Geospatial, form.Measure!.CoordinateSystem);
        Assert.Single(form.PointData);
        Assert.Equal("BRDS_App", Assert.Single(form.PagePiece!.Entries).Name.Value);
        Assert.Empty(document.Diagnostics);
    }

    [Fact]
    public void A_page_piece_dictionary_lists_each_processor_s_data()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("page-piece-info.pdf"), Strict);

        PdfPagePiece ofDocument = Assert.IsType<PdfPagePiece>(document.PagePiece);
        Assert.Null(ofDocument.Reference);
        PdfPagePieceData editor = Assert.Single(ofDocument.Entries);
        Assert.Equal("BRDS_Editor", editor.Name.Value);
        Assert.Equal("BRDS_Editor", editor.ToString());
        Assert.Equal(new DateTimeOffset(2024, 1, 2, 3, 4, 5, TimeSpan.Zero), editor.LastModified!.Value.Value);
        Assert.Equal(2, ((CosInteger)Assert.IsType<CosDictionary>(editor.Private)[new CosName("Layers")]).Value);

        PdfPagePiece ofPage = Assert.IsType<PdfPagePiece>(document.Pages[0].PagePiece);
        Assert.Equal(new CosReference(5, 0), ofPage.Reference);
        Assert.Equal(["BRDS_Editor", "BRDS_Notes"], ofPage.Entries.Select(entry => entry.Name.Value));
        Assert.Null(ofPage.Find("BRDS_Notes")!.Private);
        Assert.Null(ofPage.Find("Other"));
        Assert.Same(ofPage.Entries[0].Dictionary, ofPage.Find("BRDS_Editor")!.Dictionary);
        Assert.Empty(document.Diagnostics);

        using PdfDocument none = PdfDocument.Open(Corpus.Path("empty-page.pdf"), Strict);
        Assert.Null(none.PagePiece);
        Assert.Null(none.Pages[0].PagePiece);
    }

    [Fact]
    public void A_malformed_page_piece_dictionary_is_repaired_and_reported()
    {
        byte[] file = TestPdf.OnePage(
            "/MediaBox [0 0 612 792] /PieceInfo << /A 12 /B << /Private (text) >> >>",
            "/PieceInfo [1 2]");
        using PdfDocument document = PdfDocument.Open(file);

        Assert.Null(document.PagePiece);
        PdfPagePieceData data = Assert.Single(document.Pages[0].PagePiece!.Entries);
        Assert.Equal("B", data.Name.Value);
        Assert.Null(data.LastModified);
        Assert.IsType<CosString>(data.Private);
        Assert.NotEmpty(document.Diagnostics);
        Assert.All(document.Diagnostics, diagnostic => Assert.Equal("PagePieceInvalid", diagnostic.Code));

        using PdfDocument strict = PdfDocument.Open(file, Strict);
        Assert.Equal("PagePieceInvalid", Assert.Throws<DiagnosticException>(() => strict.PagePiece).Diagnostic.Code);
    }

    [Fact]
    public void Web_capture_reads_its_commands_content_sets_and_sources()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("web-capture.pdf"), Strict);

        PdfWebCapture capture = Assert.IsType<PdfWebCapture>(document.WebCapture);
        Assert.Equal(1.0, capture.Version);
        PdfWebCaptureCommand command = Assert.Single(capture.Commands);
        Assert.Equal("http://www.example.com/index.html", command.Url);
        Assert.Equal("http://www.example.com/index.html", command.ToString());
        Assert.Equal(2, command.Levels);
        Assert.Equal(PdfWebCaptureCommandFlags.SameSite | PdfWebCaptureCommandFlags.SamePath, command.Flags);
        Assert.Null(command.PostedData);
        Assert.Equal("application/x-www-form-urlencoded", command.PostedContentType);
        Assert.Equal("Accept-Language: en\r\n", command.Headers);
        Assert.True(command.Settings!.ContainsKey(new CosName("G")));

        IReadOnlyList<PdfWebCaptureContentSet> sets = document.WebCaptureContentSets;
        Assert.Equal(2, sets.Count);
        PdfWebCaptureContentSet pageSet = sets[0];
        Assert.Equal(PdfWebCaptureContentSetKind.PageSet, pageSet.Kind);
        Assert.Equal(16, pageSet.Id.Length);
        Assert.True(pageSet.Id.Span.SequenceEqual(document.Pages[0].WebCaptureId.Span));
        Assert.Same(document.Pages[0].Dictionary, Assert.Single(pageSet.Pages).Dictionary);
        Assert.Empty(pageSet.Images);
        Assert.Equal("text/html", pageSet.ContentType);
        Assert.Equal("Example home page", pageSet.Title);
        Assert.Equal(16, pageSet.TextId.Length);
        Assert.Equal(2024, pageSet.Created!.Value.Value.Year);
        Assert.Empty(pageSet.ReferenceCounts);

        PdfWebCaptureSource source = Assert.Single(pageSet.Sources);
        Assert.Equal("http://www.example.com/index.html", source.Url);
        Assert.Equal(["http://example.com/", "http://www.example.com/"], Assert.Single(source.UrlChains));
        Assert.Equal(2024, source.Timestamp!.Value.Value.Year);
        Assert.Equal(2025, source.Expiration!.Value.Value.Year);
        Assert.Equal(PdfWebCaptureSubmission.Get, source.Submission);
        Assert.Same(command.Dictionary, source.Command!.Dictionary);

        PdfWebCaptureContentSet imageSet = sets[1];
        Assert.Equal(PdfWebCaptureContentSetKind.ImageSet, imageSet.Kind);
        Assert.Equal(2, Assert.Single(imageSet.Images).Width);
        Assert.Empty(imageSet.Pages);
        Assert.Equal([1], imageSet.ReferenceCounts);
        PdfWebCaptureSource imageSource = Assert.Single(imageSet.Sources);
        Assert.Equal("http://www.example.com/logo.gif", imageSource.Url);
        Assert.Empty(imageSource.UrlChains);
        Assert.Equal(PdfWebCaptureSubmission.None, imageSource.Submission);
        Assert.Null(imageSource.Command);

        Assert.Equal(1.25, document.Pages[0].PreferredZoom);
        Assert.Equal(2, document.Names!.Urls!.Count());
        Assert.Equal(2, document.Names.Ids!.Count());
        Assert.Empty(document.Diagnostics);
    }

    [Fact]
    public void A_document_without_web_capture_has_no_views_of_it()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("empty-page.pdf"), Strict);

        Assert.Null(document.WebCapture);
        Assert.Empty(document.WebCaptureContentSets);
        Assert.True(document.Pages[0].WebCaptureId.IsEmpty);
        Assert.Null(document.Pages[0].PreferredZoom);
    }

    [Fact]
    public void Malformed_web_capture_data_is_repaired_and_reported()
    {
        byte[] file = TestPdf.OnePage(
            "/MediaBox [0 0 612 792] /PZ 0",
            "/SpiderInfo << /C [12 << /L 3 >>] >> /Names << /URLS << /Names [(a) 12 (b) [<< /S /XYZ /SI << /S 7 >> >> 13]] >> >>");
        using PdfDocument document = PdfDocument.Open(file);

        PdfWebCapture capture = document.WebCapture!;
        Assert.Null(capture.Version);
        PdfWebCaptureCommand command = Assert.Single(capture.Commands);
        Assert.Null(command.Url);
        Assert.Equal(3, command.Levels);
        Assert.Equal(PdfWebCaptureCommandFlags.None, command.Flags);
        Assert.Equal(string.Empty, command.ToString());

        PdfWebCaptureContentSet set = Assert.Single(document.WebCaptureContentSets);
        Assert.Equal(PdfWebCaptureContentSetKind.Unknown, set.Kind);
        Assert.True(set.Id.IsEmpty);
        Assert.Empty(set.Objects);
        PdfWebCaptureSource source = Assert.Single(set.Sources);
        Assert.Null(source.Url);
        Assert.Equal(PdfWebCaptureSubmission.None, source.Submission);
        Assert.Null(document.Pages[0].PreferredZoom);

        Assert.NotEmpty(document.Diagnostics);
        Assert.All(document.Diagnostics, diagnostic => Assert.Equal("WebCaptureInvalid", diagnostic.Code));

        using PdfDocument strict = PdfDocument.Open(file, Strict);
        Assert.Equal("WebCaptureInvalid", Assert.Throws<DiagnosticException>(() => strict.WebCaptureContentSets).Diagnostic.Code);
        Assert.Equal("WebCaptureInvalid", Assert.Throws<DiagnosticException>(() => strict.WebCapture!.Version).Diagnostic.Code);
    }

    [Fact]
    public void The_document_part_hierarchy_reads_its_nodes_page_ranges_and_metadata()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("document-parts.pdf"), Strict);

        PdfDocumentPartRoot root = Assert.IsType<PdfDocumentPartRoot>(document.DocumentParts);
        Assert.Equal(1, root.RecordLevel);
        Assert.Equal(["Job", "Record"], root.NodeNames);
        PdfDocumentPart job = Assert.IsType<PdfDocumentPart>(root.RootNode);
        Assert.Null(job.Parent);
        Assert.Null(job.StartPage);
        Assert.Empty(job.Pages);
        Assert.Equal("Mailing", ((CosString)job.PartMetadata![new CosName("JobName")]).DecodeText());

        IReadOnlyList<PdfDocumentPart> records = job.Children;
        Assert.Equal(2, records.Count);
        Assert.Same(job.Dictionary, records[0].Parent!.Dictionary);
        Assert.Empty(records[0].Children);
        Assert.Equal([0, 1], records[0].Pages.Select(page => document.Pages.IndexOf(page)));
        Assert.Equal(1, document.Pages.IndexOf(records[0].EndPage!));
        Assert.Equal([2], records[1].Pages.Select(page => document.Pages.IndexOf(page)));
        Assert.Same(records[1].StartPage!.Dictionary, records[1].EndPage!.Dictionary);
        Assert.Equal("Grace", ((CosString)records[1].PartMetadata![new CosName("Recipient")]).DecodeText());
        Assert.Empty(records[1].AssociatedFiles);
        Assert.Null(records[1].Metadata);

        Assert.Same(records[0].Dictionary, document.Pages[1].DocumentPart!.Dictionary);
        Assert.Same(records[1].Dictionary, document.Pages[2].DocumentPart!.Dictionary);
        Assert.Empty(document.Diagnostics);

        using PdfDocument none = PdfDocument.Open(Corpus.Path("empty-page.pdf"), Strict);
        Assert.Null(none.DocumentParts);
        Assert.Null(none.Pages[0].DocumentPart);
    }

    [Fact]
    public void A_malformed_document_part_hierarchy_is_repaired_and_reported()
    {
        // The root node (5) lists itself as a child, a number, and a leaf (6) whose End comes without a Start.
        byte[] file = new TestPdf().Build(
            "<< /Type /Catalog /Pages 2 0 R /DPartRoot 4 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /Resources << >> /MediaBox [0 0 612 792] /DPart 12 >>",
            "<< /Type /DPartRoot /DPartRootNode 5 0 R /NodeNameList [/Job 3] >>",
            "<< /Type /DPart /Parent 4 0 R /DParts [[5 0 R 12 6 0 R]] /DPM 7 >>",
            "<< /Type /DPart /Parent 5 0 R /End 3 0 R >>");
        using PdfDocument document = PdfDocument.Open(file);

        PdfDocumentPartRoot root = document.DocumentParts!;
        Assert.Null(root.RecordLevel);
        Assert.Equal("Job", Assert.Single(root.NodeNames));
        PdfDocumentPart node = root.RootNode!;
        PdfDocumentPart leaf = Assert.Single(node.Children);
        Assert.Null(node.PartMetadata);
        Assert.Empty(leaf.Pages);
        Assert.Null(document.Pages[0].DocumentPart);

        Assert.NotEmpty(document.Diagnostics);
        Assert.All(document.Diagnostics, diagnostic => Assert.Equal("DocumentPartInvalid", diagnostic.Code));

        using PdfDocument strict = PdfDocument.Open(file, Strict);
        Assert.Equal("DocumentPartInvalid", Assert.Throws<DiagnosticException>(() => strict.Pages[0].DocumentPart).Diagnostic.Code);
        Assert.Equal("DocumentPartInvalid", Assert.Throws<DiagnosticException>(() => strict.DocumentParts!.RootNode!.Children).Diagnostic.Code);
    }

    [Fact]
    public void An_output_intent_reads_its_profile_reference_mixing_hints_and_spectral_data()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("output-intent-profile-ref.pdf"), Strict);

        PdfOutputIntent intent = Assert.Single(document.OutputIntents);
        Assert.Null(intent.DestinationProfile);
        Assert.Equal("FOGRA39", intent.OutputConditionIdentifier);

        PdfOutputProfileReference reference = Assert.IsType<PdfOutputProfileReference>(intent.DestinationProfileReference);
        Assert.Equal(16, reference.CheckSum.Length);
        Assert.Equal(["Cyan", "Magenta", "Yellow", "Black"], reference.ColorantTable);
        Assert.Equal([4, 0x20, 0, 0], reference.IccVersion.ToArray());
        Assert.Equal("CMYK", reference.ProfileColorSpace);
        Assert.Equal("Coated FOGRA39", reference.ProfileName);
        Assert.Equal("http://www.example.com/profiles/coated-fogra39.icc", Assert.Single(reference.Urls).FileName);

        PdfDeviceNMixingHints hints = Assert.IsType<PdfDeviceNMixingHints>(intent.MixingHints);
        Assert.Equal(0.8, hints.Solidities[new CosName("Gold")]);
        Assert.Equal("Gold", Assert.Single(hints.PrintingOrder).Value);

        KeyValuePair<CosName, CosStream> spectral = Assert.Single(intent.SpectralData);
        Assert.Equal("BroadsideOrange", spectral.Key.Value);
        Assert.Contains("SpotInkName=\"BroadsideOrange\"", Encoding.UTF8.GetString(document.DecodeStream(spectral.Value).Span), StringComparison.Ordinal);
        Assert.Empty(document.Diagnostics);

        using PdfDocument plain = PdfDocument.Open(Corpus.Path("output-intent-cmyk.pdf"), Strict);
        Assert.Null(plain.OutputIntents[0].DestinationProfileReference);
        Assert.Null(plain.OutputIntents[0].MixingHints);
        Assert.Empty(plain.OutputIntents[0].SpectralData);
    }

    [Fact]
    public void Malformed_output_intent_entries_of_pdf_2_0_are_repaired_and_reported()
    {
        byte[] file = TestPdf.OnePage(
            "/MediaBox [0 0 612 792]",
            "/OutputIntents [<< /Type /OutputIntent /S /GTS_PDFX /OutputConditionIdentifier (X) "
            + "/DestOutputProfileRef << /CheckSum <0102> /ColorantTable [/Cyan 3] /ICCVersion 4 /URLs [12] >> /MixingHints 3 /SpectralData << /Gold 5 >> >>]");
        using PdfDocument document = PdfDocument.Open(file);

        PdfOutputIntent intent = Assert.Single(document.OutputIntents);
        PdfOutputProfileReference reference = intent.DestinationProfileReference!;
        Assert.Equal(2, reference.CheckSum.Length);
        Assert.Equal("Cyan", Assert.Single(reference.ColorantTable));
        Assert.True(reference.IccVersion.IsEmpty);
        Assert.Null(reference.ProfileColorSpace);
        Assert.Empty(reference.Urls);
        Assert.Null(intent.MixingHints);
        Assert.Empty(intent.SpectralData);

        Assert.NotEmpty(document.Diagnostics);
        Assert.All(document.Diagnostics, diagnostic => Assert.Equal("OutputIntentInvalid", diagnostic.Code));

        using PdfDocument strict = PdfDocument.Open(file, Strict);
        Assert.Equal("OutputIntentInvalid", Assert.Throws<DiagnosticException>(() => strict.OutputIntents[0].MixingHints).Diagnostic.Code);
    }

    [Fact]
    public void An_output_intent_added_to_a_document_is_written_and_read_back()
    {
        byte[] profile = PdfIccBasedColorSpace.CreateSrgbProfileData();
        using PdfDocument document = PdfDocument.Create();

        PdfOutputIntent added = document.AddOutputIntent("GTS_PDFA1", "sRGB IEC61966-2.1", profile, "sRGB", "http://www.color.org", "The sRGB colour space");

        Assert.Same(added, Assert.Single(document.OutputIntents));
        Assert.NotNull(added.Reference);
        Assert.Equal(3, added.DestinationProfile!.ComponentCount);

        using PdfDocument reopened = PdfDocument.Open(CanvasTests.Saved(document), Strict);
        PdfOutputIntent intent = Assert.Single(reopened.OutputIntents);
        Assert.Equal("GTS_PDFA1", intent.Subtype);
        Assert.Equal("sRGB IEC61966-2.1", intent.OutputConditionIdentifier);
        Assert.Equal("sRGB", intent.OutputCondition);
        Assert.Equal("http://www.color.org", intent.RegistryName);
        Assert.Equal("The sRGB colour space", intent.Info);
        Assert.Equal(profile, reopened.DecodeStream(intent.DestinationProfile!.Stream).ToArray());
        Assert.Empty(reopened.Diagnostics);
    }

    [Fact]
    public void An_output_intent_without_a_profile_names_a_registered_condition()
    {
        using PdfDocument document = PdfDocument.Create();
        document.AddOutputIntent("GTS_PDFX", "FOGRA39", registryName: "http://www.color.org");
        PdfOutputIntent second = document.AddOutputIntent("ISO_PDFE1", "Custom");

        Assert.Equal(2, document.OutputIntents.Count);
        Assert.Null(document.OutputIntents[0].DestinationProfile);
        Assert.Same(second, document.OutputIntents[1]);

        using PdfDocument reopened = PdfDocument.Open(CanvasTests.Saved(document), Strict);
        Assert.Equal(["GTS_PDFX", "ISO_PDFE1"], reopened.OutputIntents.Select(intent => intent.Subtype));
        Assert.Null(reopened.OutputIntents[0].OutputCondition);
    }

    [Fact]
    public void Adding_an_output_intent_rejects_missing_names_and_data_that_is_not_an_icc_profile()
    {
        using PdfDocument document = PdfDocument.Create();

        Assert.ThrowsAny<ArgumentException>(() => document.AddOutputIntent(string.Empty, "Custom"));
        Assert.ThrowsAny<ArgumentException>(() => document.AddOutputIntent("GTS_PDFX", string.Empty));
        Assert.ThrowsAny<ArgumentException>(() => document.AddOutputIntent(null!, "Custom"));
        Assert.Throws<ArgumentException>(() => document.AddOutputIntent("GTS_PDFX", "Custom", new byte[] { 1, 2, 3 }));
        Assert.Throws<ArgumentNullException>(() => document.RemoveOutputIntent(null!));
        Assert.Empty(document.OutputIntents);
        Assert.False(document.Catalog.ContainsKey(new CosName("OutputIntents")));
    }

    [Fact]
    public void A_page_s_own_output_intent_raises_the_file_to_pdf_2_0()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfPage page = document.Pages[0];

        PdfOutputIntent added = page.AddOutputIntent("GTS_PDFX", "Custom", PdfIccBasedColorSpace.CreateSrgbProfileData());

        Assert.Same(added, Assert.Single(page.OutputIntents));
        Assert.Empty(document.OutputIntents);
        byte[] saved = CanvasTests.Saved(document);
        Assert.StartsWith("%PDF-2.0", Encoding.Latin1.GetString(saved, 0, 8), StringComparison.Ordinal);
        using PdfDocument reopened = PdfDocument.Open(saved, Strict);
        Assert.Equal("Custom", Assert.Single(reopened.Pages[0].OutputIntents).OutputConditionIdentifier);
        Assert.Empty(reopened.OutputIntents);
    }

    [Fact]
    public void Removing_an_output_intent_takes_it_out_of_its_array_and_the_last_takes_the_entry()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("output-intent-cmyk.pdf"));
        PdfOutputIntent ofDocument = Assert.Single(document.OutputIntents);
        PdfPage second = document.Pages[1];
        PdfOutputIntent ofPage = Assert.Single(second.OutputIntents);

        Assert.False(document.RemoveOutputIntent(ofPage));
        Assert.False(document.Pages[0].RemoveOutputIntent(ofDocument));
        Assert.True(second.RemoveOutputIntent(ofPage));
        Assert.Empty(second.OutputIntents);
        Assert.False(second.Dictionary.ContainsKey(new CosName("OutputIntents")));
        Assert.False(second.RemoveOutputIntent(ofPage));

        PdfOutputIntent extra = document.AddOutputIntent("GTS_PDFA1", "Custom");
        Assert.True(document.RemoveOutputIntent(ofDocument));
        Assert.Same(extra.Dictionary, Assert.Single(document.OutputIntents).Dictionary);

        using PdfDocument reopened = PdfDocument.Open(CanvasTests.Saved(document));
        Assert.Equal("GTS_PDFA1", Assert.Single(reopened.OutputIntents).Subtype);
        Assert.Empty(reopened.Pages[1].OutputIntents);
    }

    [Theory]
    [InlineData("article-threads.pdf")]
    [InlineData("page-thumbnail.pdf")]
    [InlineData("measure-geospatial.pdf")]
    [InlineData("page-piece-info.pdf")]
    [InlineData("web-capture.pdf")]
    [InlineData("document-parts.pdf")]
    [InlineData("output-intent-profile-ref.pdf")]
    public void Reading_the_views_changes_nothing_and_they_survive_a_full_save(string name)
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path(name), Strict);
        string before = Describe(document);

        using PdfDocument reopened = PdfDocument.Open(CanvasTests.Saved(document), Strict);
        Assert.Equal(before, Describe(reopened));
        Assert.Empty(reopened.Diagnostics);
    }

    /// <summary>Reads every view of this issue and writes what it finds, so two documents can be compared.</summary>
    private static string Describe(PdfDocument document)
    {
        var text = new StringBuilder();
        foreach (PdfArticleThread thread in document.ArticleThreads)
        {
            text.Append(thread).Append(':');
            foreach (PdfArticleBead bead in thread.Beads)
            {
                text.Append(document.Pages.IndexOf(bead.Page!)).Append(bead.Rectangle).Append(';');
            }
        }

        text.Append("|piece:").AppendJoin(',', document.PagePiece?.Entries.Select(entry => $"{entry.Name.Value}@{entry.LastModified}") ?? []);
        text.Append("|capture:").Append(document.WebCapture?.Version).Append('/').Append(document.WebCapture?.Commands.Count);
        foreach (PdfWebCaptureContentSet set in document.WebCaptureContentSets)
        {
            text.Append(set.Kind).Append(Convert.ToHexString(set.Id.Span)).Append(set.Pages.Count).Append(set.Images.Count)
                .AppendJoin(',', set.Sources.Select(source => source.Url));
        }

        if (document.DocumentParts is { } parts)
        {
            text.Append("|parts:").Append(parts.RecordLevel).AppendJoin(',', parts.NodeNames);
            foreach (PdfDocumentPart part in parts.RootNode?.Children ?? [])
            {
                text.Append('[').AppendJoin(',', part.Pages.Select(page => document.Pages.IndexOf(page))).Append(']');
            }
        }

        foreach (PdfOutputIntent intent in document.OutputIntents)
        {
            text.Append("|intent:").Append(intent.DestinationProfileReference?.ProfileName).Append(intent.MixingHints?.Solidities.Count)
                .AppendJoin(',', intent.SpectralData.Keys.Select(key => key.Value));
        }

        foreach (PdfPage page in document.Pages)
        {
            text.Append("|page:").Append(page.ArticleBeads.Count).Append(page.Thumbnail?.Width).Append(page.PagePiece?.Entries.Count)
                .Append(page.DocumentPart is null ? "-" : "part").Append(page.PreferredZoom).Append(Convert.ToHexString(page.WebCaptureId.Span));
            foreach (PdfViewport viewport in page.Viewports)
            {
                text.Append(viewport.Measure?.Geospatial?.CoordinateSystem).Append(viewport.Measure?.Geospatial?.GeographicPoints.Count)
                    .Append(viewport.PointData.Count);
            }
        }

        return text.ToString();
    }
}
