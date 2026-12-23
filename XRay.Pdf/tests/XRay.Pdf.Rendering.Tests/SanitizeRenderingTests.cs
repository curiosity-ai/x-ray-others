using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Rendering.Tests;

/// <summary>
/// Sanitizing optional content on <c>optional-content.pdf</c>, rendered by the software rasterizer before and after
/// each mode and compared with reviewed snapshots: removing hidden layers, or flattening the visible ones, leaves the default view
/// pixel for pixel. ISO 32000-2 §8.11.2 to §8.11.4.
/// </summary>
public sealed class SanitizeRenderingTests
{
    public static TheoryData<string> Modes => new("Original", nameof(PdfSanitizeOptionalContent.Keep), nameof(PdfSanitizeOptionalContent.RemoveHidden), nameof(PdfSanitizeOptionalContent.FlattenVisible));

    [Theory]
    [MemberData(nameof(Modes))]
    public async Task Optional_content_pdf_renders_its_default_view_under_each_mode(string mode)
    {
        using var rasterizer = new SoftwareRasterizer();
        using PdfDocument original = await PdfDocument.OpenAsync(Corpus.Bytes("optional-content.pdf"), TestContext.Current.CancellationToken);
        using Bitmap expected = rasterizer.Render(original.Pages[0]);

        using PdfDocument document = await PdfDocument.OpenAsync(Corpus.Bytes("optional-content.pdf"), TestContext.Current.CancellationToken);
        byte[] bytes = Corpus.Bytes("optional-content.pdf");
        if (mode != "Original")
        {
            PdfSanitization result = document.Sanitize(new PdfSanitizeOptions().WithOptionalContent(Enum.Parse<PdfSanitizeOptionalContent>(mode)));
            using var output = new MemoryStream();
            await document.SaveAsync(output, result.CreateSaveOptions(), TestContext.Current.CancellationToken);
            bytes = output.ToArray();
        }

        using PdfDocument reopened = await PdfDocument.OpenAsync(bytes, TestContext.Current.CancellationToken);
        using Bitmap bitmap = rasterizer.Render(reopened.Pages[0]);
        using MemoryStream png = PngSnapshots.Encode(bitmap);
        using MemoryStream expectedPng = PngSnapshots.Encode(expected);
        Assert.Equal(PngSnapshots.Decode(expectedPng).Data, PngSnapshots.Decode(png).Data);
        png.Position = 0;
        await Verify(png, "png").UseParameters(mode);
    }

    public static TheoryData<string, int, PdfSanitizeOptionalContent> NestedCases
    {
        get
        {
            var data = new TheoryData<string, int, PdfSanitizeOptionalContent>();
            foreach (PdfSanitizeOptionalContent mode in (PdfSanitizeOptionalContent[])[PdfSanitizeOptionalContent.RemoveHidden, PdfSanitizeOptionalContent.FlattenVisible])
            {
                data.Add("optional-content-pattern.pdf", 0, mode);
                data.Add("optional-content-type3.pdf", 0, mode);
                data.Add("optional-content-type3.pdf", 1, mode);
                data.Add("image-alternates.pdf", 0, mode);
            }

            return data;
        }
    }

    /// <summary>
    /// Optional content inside a tiling pattern's cell, a Type 3 glyph shared by pages that resolve it differently, and image
    /// alternates: after sanitizing and saving, each page renders pixel for pixel as the original did (its golden
    /// image). ISO 32000-2 §8.7.3.1, §9.6.4, §8.9.5.4 and §8.11.3.
    /// </summary>
    [Theory]
    [MemberData(nameof(NestedCases))]
    public async Task Nested_optional_content_renders_its_default_view(string file, int page, PdfSanitizeOptionalContent mode)
    {
        using var rasterizer = new SoftwareRasterizer();
        using PdfDocument original = await PdfDocument.OpenAsync(Corpus.Bytes(file), TestContext.Current.CancellationToken);
        using Bitmap expected = rasterizer.Render(original.Pages[page]);

        using PdfDocument document = await PdfDocument.OpenAsync(Corpus.Bytes(file), TestContext.Current.CancellationToken);
        PdfSanitization result = document.Sanitize(new PdfSanitizeOptions().WithOptionalContent(mode));
        using var output = new MemoryStream();
        await document.SaveAsync(output, result.CreateSaveOptions(), TestContext.Current.CancellationToken);

        using PdfDocument reopened = await PdfDocument.OpenAsync(output.ToArray(), TestContext.Current.CancellationToken);
        using Bitmap bitmap = rasterizer.Render(reopened.Pages[page]);
        using MemoryStream png = PngSnapshots.Encode(bitmap);
        using MemoryStream expectedPng = PngSnapshots.Encode(expected);
        Assert.Equal(PngSnapshots.Decode(expectedPng).Data, PngSnapshots.Decode(png).Data);
    }
}
