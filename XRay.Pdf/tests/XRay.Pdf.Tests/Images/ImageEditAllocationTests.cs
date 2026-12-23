using XRay.Pdf.Content;
using XRay.Pdf.Images;
using XRay.Pdf.Images.Editing;
using XRay.Pdf.Objects;
using XRay.Pdf.Tests.Document;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Images;

/// <summary>
/// Finding a placement and rewriting content for image replacement and removal run over every operator of a page, so they allocate
/// nothing per operator once warm (issue 668 upstream; CLAUDE.md, "Code conventions"): four times the operators allocate the same.
/// </summary>
[Collection(HeavyTestCollection.Name)]
public sealed class ImageEditAllocationTests
{
    private static readonly byte[] Block = [.. ContentSamples.TextHeavy(5_000), .. "\n"u8, .. ContentSamples.PathHeavy(64 * 1024), .. "\n"u8];

    [Fact]
    public void Looking_for_a_placement_the_content_does_not_paint_allocates_nothing_per_operator()
    {
        using PdfDocument document = ImageEditSamples.Open("q 100 0 0 100 0 0 cm /Im0 Do Q");
        ExtractedImage placement = document.Pages[0].ExtractImages()[0];
        var locator = new ImagePlacementLocator(placement);
        byte[] small = Block;
        byte[] large = [.. Block, .. Block, .. Block, .. Block];

        long once = Allocations.Measure(() => ContentInterpreter.RunBytes(small, document, locator, ContentInterpreter.DefaultOptions), 20);
        long four = Allocations.Measure(() => ContentInterpreter.RunBytes(large, document, locator, ContentInterpreter.DefaultOptions), 20);

        Assert.Null(locator.Path);
        Assert.Equal(once, four);
    }

    [Fact]
    public void Removing_an_image_the_content_does_not_paint_allocates_nothing_per_operator()
    {
        using PdfDocument document = ImageEditSamples.Open("q 100 0 0 100 0 0 cm /Im0 Do Q");
        var editor = new ImagePlacementEditor();
        editor.Configure(document, new CosDictionary(), null, ImageEditMode.RemoveAll);
        editor.TargetImage(document.Pages[0].ExtractImages()[0].Image.Stream!);
        ReadOnlyMemory<byte> small = Block;
        ReadOnlyMemory<byte> large = (byte[])[.. Block, .. Block, .. Block, .. Block];
        int written = 0;

        long once = Allocations.Measure(() => written = ContentRewriting.RewriteBytes(small, document, editor, ContentInterpreter.DefaultOptions).Length, 20);
        long four = Allocations.Measure(() => written = ContentRewriting.RewriteBytes(large, document, editor, ContentInterpreter.DefaultOptions).Length, 20);

        Assert.Equal(large.Length, written);
        Assert.Equal(0, editor.Hits);
        Assert.Equal(once, four);
    }
}
