using XRay.Pdf.Annotations;
using XRay.Pdf.Graphics;
using XRay.Pdf.Objects;
using XRay.Pdf.Tests.Document;
using XRay.Pdf.Tests.Graphics;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Annotations;

/// <summary>Measure dictionaries, number formats and viewports. ISO 32000-2 §12.9.</summary>
public sealed class MeasureTests
{
    // The example of §12.9.2: x in miles, distances in miles, feet and eighths of an inch, areas in acres.
    private const string SpecExample =
        "/VP [<< /Type /Viewport /BBox [0 0 612 792] /Measure << /Type /Measure /Subtype /RL /R (1in = 0.1 mi) "
        + "/X [<< /U (mi) /C .00139 /D 100000 >>] "
        + "/D [<< /U (mi) /C 1 >> << /U (ft) /C 5280 >> << /U (in) /C 12 /F /F /D 8 >>] "
        + "/A [<< /U (acres) /C 640 >>] >> >>]";

    [Fact]
    public void The_spec_example_formats_a_distance_in_miles_feet_and_eighths_of_an_inch()
    {
        using PdfDocument document = PdfDocument.Open(TestPdf.OnePage("/MediaBox [0 0 612 792] " + SpecExample));
        PdfMeasure measure = Assert.IsType<PdfMeasure>(Assert.Single(document.Pages[0].Viewports).Measure);

        Assert.Equal("1 mi 2,378 ft 7 5/8 in", measure.FormatDistance(1.4505));
        Assert.Equal("1in = 0.1 mi", measure.ScaleRatio);
        Assert.Equal("mi", measure.DistanceUnit);
        Assert.Equal("acres", measure.AreaUnit);
        Assert.Equal(PdfMeasureCoordinateSystem.Rectilinear, measure.CoordinateSystem);
        Assert.Empty(document.Diagnostics);
    }

    [Fact]
    public void A_distance_and_an_area_scale_default_user_space_by_the_first_factors()
    {
        // 72 points are one inch, 12 inches one foot: a 144-point line is 2 in, a 72-point square is 1 sq in.
        PdfMeasure measure = PdfMeasure.CreateRectilinear(
            "1 in = 1 in", [new PdfNumberFormat("in", 1.0 / 72)], [new PdfNumberFormat("in", 1)], [new PdfNumberFormat("sq in", 1)]);
        Assert.Equal(2, measure.GetDistance([new PathPoint(0, 0), new PathPoint(144, 0)]), 9);
        Assert.Equal(3, measure.GetDistance([new PathPoint(0, 0), new PathPoint(72, 0), new PathPoint(72, 144)]), 9);
        Assert.Equal(1, measure.GetArea([new PathPoint(0, 0), new PathPoint(72, 0), new PathPoint(72, 72), new PathPoint(0, 72)]), 9);
        Assert.Equal(0, measure.GetArea([new PathPoint(0, 0), new PathPoint(72, 0), new PathPoint(144, 0)]));
        Assert.Equal("2 in", measure.FormatDistance(2));
        Assert.Equal("1.5 sq in", measure.FormatArea(1.5));
    }

    [Fact]
    public void A_y_scale_and_its_cyx_factor_measure_a_non_uniform_drawing()
    {
        // x: 1 pt = 1 m; y: 1 pt = 2 cm, and 100 cm = 1 m.
        PdfMeasure measure = PdfMeasure.CreateRectilinear(
            "in X 1 pt = 1 m, in Y 1 pt = 2 cm",
            [new PdfNumberFormat("m", 1)],
            [new PdfNumberFormat("m", 1)],
            [new PdfNumberFormat("sq m", 1)],
            y: [new PdfNumberFormat("cm", 2)],
            yToX: 0.01);
        Assert.Equal(0.02 * 300, measure.GetDistance([new PathPoint(0, 0), new PathPoint(0, 300)]), 9);
        Assert.Equal(5, measure.GetDistance([new PathPoint(0, 0), new PathPoint(3, 200)]), 9);
        Assert.Equal(10 * 0.02 * 50, measure.GetArea([new PathPoint(0, 0), new PathPoint(10, 0), new PathPoint(10, 50), new PathPoint(0, 50)]), 9);
    }

    [Theory]
    [InlineData(12.5, "DecimalPlaces", null, false, "12.5 ft")]
    [InlineData(12.5, "DecimalPlaces", 1000, true, "12.500 ft")]
    [InlineData(1234567.891, "DecimalPlaces", null, false, "1,234,567.89 ft")]
    [InlineData(12.5, "Round", null, false, "13 ft")]
    [InlineData(12.9, "Truncate", null, false, "12 ft")]
    [InlineData(12.75, "Fraction", 8, false, "12 3/4 ft")]
    [InlineData(12.75, "Fraction", 8, true, "12 6/8 ft")]
    [InlineData(0.5, "Fraction", null, false, "1/2 ft")]
    [InlineData(-3.25, "DecimalPlaces", null, false, "-3.25 ft")]
    public void A_number_format_shows_its_fraction_as_its_entries_say(double value, string style, int? denominator, bool keep, string expected)
    {
        var format = new PdfNumberFormat("ft", 1) { FractionStyle = Enum.Parse<PdfFractionStyle>(style), Denominator = denominator, KeepsPrecision = keep };
        Assert.Equal(expected, PdfNumberFormat.Format(value, [format]));
    }

    [Fact]
    public void Separators_spacing_and_a_prefix_label_follow_the_format()
    {
        var euros = new PdfNumberFormat("EUR", 1) { ThousandsSeparator = ".", DecimalSeparator = ",", LabelPosition = PdfUnitLabelPosition.Prefix, LabelSuffix = " " };
        Assert.Equal("EUR 1.234,5", PdfNumberFormat.Format(1234.5, [euros]));
        var tight = new PdfNumberFormat("m", 0.5) { LabelPrefix = string.Empty };
        Assert.Equal("5m", PdfNumberFormat.Format(10, [tight]));
        Span<char> small = stackalloc char[3];
        Assert.False(PdfNumberFormat.TryFormat(1234.5, [euros], small, out _));
    }

    [Fact]
    public void A_measure_without_x_d_and_a_falls_back_to_points_with_a_diagnostic()
    {
        using PdfDocument document = PdfDocument.Open(TestPdf.OnePage("/MediaBox [0 0 612 792] /VP [<< /BBox [0 0 300 300] /Measure << /Type /Measure /X [] >> >>]"));
        PdfViewport viewport = Assert.Single(document.Pages[0].Viewports);
        PdfMeasure measure = Assert.IsType<PdfMeasure>(viewport.Measure);

        Assert.Equal(10, measure.GetDistance([new PathPoint(0, 0), new PathPoint(6, 8)]), 9);
        Assert.Equal("10 pt", measure.FormatDistance(10));
        Assert.Equal("sq pt", measure.AreaUnit);
        Assert.Contains(document.Diagnostics, d => d.Code == "MeasureInvalid" && d.Message.Contains("X entry", StringComparison.Ordinal));
    }

    [Fact]
    public void A_viewport_without_a_bounding_box_is_skipped_with_a_diagnostic()
    {
        using PdfDocument document = PdfDocument.Open(TestPdf.OnePage("/MediaBox [0 0 612 792] /VP [<< /Name (no box) >> << /BBox [0 0 10 10] >>]"));
        Assert.Equal(new PdfRectangle(0, 0, 10, 10), Assert.Single(document.Pages[0].Viewports).BoundingBox);
        Assert.Contains(document.Diagnostics, d => d.Code == "MeasureInvalid" && d.Message.Contains("BBox", StringComparison.Ordinal));
    }

    [Fact]
    public void A_geospatial_measure_is_read_as_stored_and_measures_nothing()
    {
        using PdfDocument document = PdfDocument.Open(TestPdf.OnePage(
            "/MediaBox [0 0 612 792] /VP [<< /BBox [0 0 300 300] /Measure << /Type /Measure /Subtype /GEO /GPTS [0 0 1 1 2 2 3 3] >> >>]"));
        PdfMeasure measure = Assert.IsType<PdfMeasure>(Assert.Single(document.Pages[0].Viewports).Measure);
        Assert.Equal(PdfMeasureCoordinateSystem.Geospatial, measure.CoordinateSystem);
        Assert.False(measure.CanMeasure);
        Assert.Equal(0, measure.GetDistance([new PathPoint(0, 0), new PathPoint(100, 0)]));
        Assert.Empty(document.Diagnostics);
    }

    [Fact]
    public void The_last_viewport_that_contains_a_point_applies()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfPage page = document.Pages[0];
        page.AddViewport(new PdfRectangle(0, 0, 600, 800), PdfMeasure.CreateUniform(72, "in"), "Sheet");
        page.AddViewport(new PdfRectangle(100, 100, 300, 300), PdfMeasure.CreateUniform(7.2, "ft", precision: 1), "Detail");

        Assert.Equal("Detail", page.FindViewport(200, 200)?.Name);
        Assert.Equal("Sheet", page.FindViewport(400, 400)?.Name);
        Assert.Null(page.FindViewport(700, 900));

        using PdfDocument reopened = PdfDocument.Open(CanvasTests.Saved(document), new PdfOptions().UseStrict());
        IReadOnlyList<PdfViewport> viewports = reopened.Pages[0].Viewports;
        Assert.Equal(2, viewports.Count);
        PdfMeasure detail = Assert.IsType<PdfMeasure>(viewports[1].Measure);
        Assert.Equal("7.2 pt = 1 ft", detail.ScaleRatio);
        Assert.Equal(10, detail.GetDistance([new PathPoint(100, 100), new PathPoint(172, 100)]), 9);
        Assert.Equal("10 ft", detail.FormatDistance(10));
        Assert.Equal("1.2 sq ft", detail.FormatArea(1.23));
        Assert.Empty(reopened.Diagnostics);
    }

    [Fact]
    public void A_dimension_line_writes_its_measure_intent_and_caption_and_raises_a_pdf_1_4_file_to_1_7()
    {
        using PdfDocument document = PdfDocument.Open(TestPdf.OnePage("/MediaBox [0 0 612 792]", header: "%PDF-1.4"));
        PdfLineAnnotation line = document.Pages[0].AddLineAnnotation(new PathPoint(100, 400), new PathPoint(388, 400));
        PdfMeasure measure = PdfMeasure.CreateUniform(72, "in");
        line.SetMeasure(measure);
        line.Intent = new CosName("LineDimension");
        line.HasCaption = true;
        line.Contents = measure.FormatDistance(measure.GetDistance([line.Start, line.End]));
        PdfRectangle bare = line.Rect;
        line.RegenerateAppearance();

        Assert.Equal("4 in", line.Contents);
        Assert.True(line.Rect.Top > bare.Top, "The rectangle takes the caption in.");

        using PdfDocument reopened = PdfDocument.Open(CanvasTests.Saved(document), new PdfOptions().UseStrict());
        Assert.Equal(new PdfVersion(1, 7), reopened.Version);
        PdfLineAnnotation reread = Assert.IsType<PdfLineAnnotation>(Assert.Single(reopened.Pages[0].Annotations));
        Assert.Equal("LineDimension", reread.Intent?.Value);
        Assert.True(reread.HasCaption);
        PdfMeasure stored = Assert.IsType<PdfMeasure>(reread.ReadMeasure());
        Assert.Equal(4, stored.GetDistance([reread.Start, reread.End]), 9);
        Assert.Empty(reopened.Diagnostics);
    }

    [Fact]
    public void A_polygon_dimension_shows_its_area_inside_its_rectangle()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfPolygonAnnotation polygon = document.Pages[0].AddPolygonAnnotation([new PathPoint(100, 100), new PathPoint(244, 100), new PathPoint(244, 172), new PathPoint(100, 172)]);
        PdfMeasure measure = PdfMeasure.CreateUniform(72, "in");
        polygon.SetMeasure(measure);
        polygon.Intent = new CosName("PolygonDimension");
        polygon.Contents = measure.FormatArea(measure.GetArea([.. polygon.Vertices]));
        polygon.RegenerateAppearance();

        Assert.Equal("2 sq in", polygon.Contents);
        Assert.True(polygon.Rect.Left <= 100 && polygon.Rect.Right >= 244);
        using PdfDocument reopened = PdfDocument.Open(CanvasTests.Saved(document), new PdfOptions().UseStrict());
        PdfPolygonAnnotation reread = Assert.IsType<PdfPolygonAnnotation>(Assert.Single(reopened.Pages[0].Annotations));
        Assert.Equal("PolygonDimension", reread.Intent?.Value);
        Assert.Equal(2, reread.ReadMeasure()!.GetArea([.. reread.Vertices]), 9);
        Assert.Empty(reopened.Diagnostics);
    }

    [Fact]
    public void The_corpus_plan_measures_its_dimension_line_at_the_viewport_scale()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path("measure-viewport.pdf"), new PdfOptions().UseStrict());
        PdfPage page = document.Pages[0];
        PdfViewport viewport = Assert.IsType<PdfViewport>(page.FindViewport(72, 400));
        Assert.Equal("Plan", viewport.Name);
        PdfMeasure scale = Assert.IsType<PdfMeasure>(viewport.Measure);
        Assert.Equal("1 in = 10 ft", scale.ScaleRatio);

        PdfLineAnnotation line = Assert.IsType<PdfLineAnnotation>(Assert.Single(page.Annotations));
        Assert.Equal("LineDimension", line.Intent?.Value);
        Assert.True(line.HasCaption);
        PdfMeasure measure = Assert.IsType<PdfMeasure>(line.ReadMeasure());
        double feet = measure.GetDistance([line.Start, line.End]);
        Assert.Equal(40, feet, 3);
        Assert.Equal(line.Contents, measure.FormatDistance(feet));
        Assert.Equal("1,200 sq ft", scale.FormatArea(scale.GetArea([new PathPoint(72, 120), new PathPoint(360, 120), new PathPoint(360, 336), new PathPoint(72, 336)])));
        Assert.Empty(document.Diagnostics);
    }
}
