using XRay.Pdf.Graphics;
using XRay.Pdf.Tests.Content;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Document;

/// <summary>
/// Redacted content is gone from the saved bytes, not covered: after a save with
/// <see cref="PdfRedactionResult.CreateSaveOptions"/> and a reopen, text and image extraction over each area return nothing, and no
/// stream of the file, decoded, holds the redacted text.
/// </summary>
public sealed class RedactionVerificationTests
{
    private static readonly PdfRectangle SecretBox = new(70, 690, 106, 715);

    [Fact]
    public void Text_removed_by_a_redact_annotation_is_gone_from_the_saved_file()
    {
        using PdfDocument document = RedactionSamples.Open(
            "BT /F1 12 Tf 72 700 Td (Secret Public) Tj ET BT /F1 12 Tf 3 Tr 72 650 Td (Secret) Tj ET BT /F1 12 Tf 72 600 Td [(Sec) -10 (ret)] TJ ET");
        PdfPage page = document.Pages[0];
        page.AddRedactAnnotation(new PdfRectangle(70, 590, 106, 715));

        PdfRedactionResult result = document.Redact();
        byte[] saved = RedactionSamples.Save(document, result);

        RedactionSamples.AssertGone(saved, "Secret");
        RedactionSamples.AssertGone(saved, "Sec");
        using PdfDocument reopened = PdfDocument.Open(saved);
        Assert.Equal(string.Empty, RedactionSamples.TextIn(reopened.Pages[0], new PdfRectangle(70, 590, 106, 715)));
        Assert.Equal("Public", reopened.Pages[0].ExtractText().Text.Trim());
        Assert.Empty(reopened.Pages[0].Annotations);
    }

    [Fact]
    public void An_image_under_an_area_is_gone_from_the_saved_file()
    {
        using PdfDocument document = RedactionSamples.Open(
            "q 30 0 0 20 72 690 cm /Im0 Do Q",
            "/XObject << /Im0 6 0 R >>",
            ContentSamples.Stream("SecretPixels", "/Type /XObject /Subtype /Image /Width 12 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8"));
        PdfPage page = document.Pages[0];

        PdfRedactionResult result = page.Redact([Quad.FromRectangle(Matrix.Identity, SecretBox.Left, SecretBox.Bottom, SecretBox.Right, SecretBox.Top)]);
        byte[] saved = RedactionSamples.Save(document, result);

        RedactionSamples.AssertGone(saved, "SecretPixels");
        using PdfDocument reopened = PdfDocument.Open(saved);
        Assert.Empty(reopened.Pages[0].ExtractImages());
    }

    [Fact]
    public void The_original_content_stream_is_not_written_by_a_full_save()
    {
        using PdfDocument document = RedactionSamples.Open("BT /F1 12 Tf 72 700 Td (Secret Public) Tj ET");
        PdfPage page = document.Pages[0];

        PdfRedactionResult result = page.Redact([Quad.FromRectangle(Matrix.Identity, SecretBox.Left, SecretBox.Bottom, SecretBox.Right, SecretBox.Top)]);
        byte[] saved = RedactionSamples.Save(document, result);

        RedactionSamples.AssertGone(saved, "Secret");
        using PdfDocument reopened = PdfDocument.Open(saved);
        Assert.Equal(string.Empty, RedactionSamples.TextIn(reopened.Pages[0], SecretBox));
        Assert.False(result.CreateSaveOptions().IncrementalUpdate);
        Assert.True(result.CreateSaveOptions().RemoveUnreachableObjects);
    }

    [Fact]
    public void Removing_a_path_after_an_inline_image_does_not_turn_hidden_bytes_into_content_under_the_area()
    {
        // Fuzz finding (redact target, run 48654281359), minimized. The inline image has no L, so its EI is the first one followed by
        // 75 bytes that read as content, and the control byte lies one past that window. Removing the rectangle under the area
        // pulled the control byte into the window: read again, the image ended at the later EI, and the text that had been inside
        // the unterminated string was shown inside the area. The image is now written with L (ISO 32000-2 §8.9.7).
        const string head = "BI ID ]EI Q 72 250 120 40 re f (";
        int window = head.Length - (head.IndexOf("EI", StringComparison.Ordinal) + 2);
        using PdfDocument document = RedactionSamples.Open(head + new string('a', 75 - window) + "\u0001EI BT /F1 12 Tf 80 260 Td (Secret) Tj ET");
        PdfPage page = document.Pages[0];
        var area = new PdfRectangle(58, 177, 227, 297);
        Assert.Equal(string.Empty, RedactionSamples.TextIn(page, area));

        PdfRedactionResult result = page.Redact([Quad.FromRectangle(Matrix.Identity, area.Left, area.Bottom, area.Right, area.Top)], new PdfRedactionOptions().WithFillColor(null));

        Assert.Equal(1, result.PathsRemoved);
        Assert.Equal(string.Empty, RedactionSamples.TextIn(page, area));
        Assert.DoesNotContain("Secret", page.ExtractText().Text, StringComparison.Ordinal);
        using PdfDocument reopened = PdfDocument.Open(RedactionSamples.Save(document, result));
        Assert.Equal(string.Empty, RedactionSamples.TextIn(reopened.Pages[0], area));
    }

    [Fact]
    public void Cutting_a_path_after_an_abandoned_inline_image_does_not_make_the_image_valid()
    {
        // Fuzz finding (redact target, run 50101753899), minimized. The keyword after the image dictionary is ID glued to "71b18", so
        // the image is abandoned and the glued keyword reads as ID, 71, b (painting the rectangle) and 18. Cutting the rectangle wrote
        // its pieces in place of "71b", which left ID standing alone: read again, the image was valid, the cut pieces were its data,
        // and the f after it painted the whole rectangle inside the area. The abandoned image is now written with L 0 and no data
        // (ISO 32000-2 §8.9.7).
        using PdfDocument document = RedactionSamples.Open("460 360 100 100 re BI /W 1 /H 1 /BPC 8 /CS /G ID71b18 EI 0 0 5 5 re f");
        PdfPage page = document.Pages[0];
        Quad area = Quad.FromRectangle(Matrix.Identity, 437, 448, 601, 503);

        PdfRedactionResult result = page.Redact([area], new PdfRedactionOptions().WithFillColor(null));

        Assert.Equal(1, result.PathsRemoved);
        Assert.Contains("/L 0 ID", RedactionSamples.Content(document, page), StringComparison.Ordinal);
        Assert.Equal(0, page.Redact([area], new PdfRedactionOptions().WithFillColor(null)).PathsRemoved);
    }
}
