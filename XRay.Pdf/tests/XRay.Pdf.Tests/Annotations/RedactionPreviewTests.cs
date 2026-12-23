using XRay.Pdf.Annotations;
using XRay.Pdf.Content;
using XRay.Pdf.Rendering;
using XRay.Pdf.Tests.Content;

namespace XRay.Pdf.Tests.Annotations;

/// <summary>
/// <see cref="ContentOptions.RedactionPreview"/>: a display list draws each Redact annotation as it will look once applied,
/// display only, cached apart from the outline (ISO 32000-2 §12.5.6.23, Table 195).
/// </summary>
public sealed class RedactionPreviewTests
{
    [Fact]
    public void A_preview_fills_the_mark_and_draws_its_overlay_text_without_changing_the_document()
    {
        using PdfDocument document = RedactionSamples.Open("BT /F1 12 Tf 72 700 Td (Secret Public) Tj ET");
        PdfPage page = document.Pages[0];
        page.AddRedactAnnotation(new PdfRectangle(70, 690, 140, 715), new PdfRedactionOptions().WithOverlayText("REDACTED (1)").WithRepeatOverlayText(true));
        long epoch = document.Epoch;

        DisplayList outline = page.CreateDisplayList(DisplayLayers.Annotations, DisplayIntent.View, new ContentOptions());
        DisplayList preview = page.CreateDisplayList(DisplayLayers.Annotations, DisplayIntent.View, new ContentOptions().WithRedactionPreview(true));

        Assert.Empty(outline.GlyphRuns);
        Assert.NotEmpty(preview.GlyphRuns); // the overlay text, repeated
        Assert.NotSame(outline, preview);
        Assert.Same(preview, page.CreateDisplayList(DisplayLayers.Annotations, DisplayIntent.View, new ContentOptions().WithRedactionPreview(true)));
        Assert.Equal(epoch, document.Epoch);
        Assert.Single(page.Annotations);
        Assert.Contains("Secret", page.ExtractText().Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_preview_of_a_mark_with_an_overlay_form_draws_the_form()
    {
        using PdfDocument document = RedactionSamples.Open("BT /F1 12 Tf 72 700 Td (Secret) Tj ET");
        PdfPage page = document.Pages[0];
        PdfRedactAnnotation mark = page.AddRedactAnnotation(new PdfRectangle(70, 690, 140, 715));
        XRay.Pdf.Graphics.PdfFormXObject form = document.CreateFormXObject(new PdfRectangle(0, 0, 10, 10));
        using (XRay.Pdf.Graphics.PdfCanvas canvas = form.CreateCanvas())
        {
            canvas.Rectangle(0, 0, 10, 10);
            canvas.Fill();
        }

        mark.Dictionary[new XRay.Pdf.Objects.CosName("RO")] = form.Reference!;
        DisplayList preview = page.CreateDisplayList(DisplayLayers.Annotations, DisplayIntent.View, new ContentOptions().WithRedactionPreview(true));
        DisplayList outline = page.CreateDisplayList(DisplayLayers.Annotations, DisplayIntent.View, new ContentOptions());
        Assert.True(preview.OperationCount > 0);
        Assert.True(outline.OperationCount > 0);
        Assert.Empty(preview.GlyphRuns);
    }
}
