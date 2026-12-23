using System.Text;
using XRay.Pdf.Graphics;
using XRay.Pdf.Images;
using XRay.Pdf.Objects;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Images;

/// <summary>Hand-written files and helpers for image replacement and removal.</summary>
internal static class ImageEditSamples
{
    /// <summary>A 3x1 DeviceGray image XObject whose samples are the bytes <c>QZX</c>, so its data can be looked for in a saved file.</summary>
    public static string Image { get; } = ContentSamples.Stream("QZX", "/Type /XObject /Subtype /Image /Width 3 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8");

    /// <summary>A one-page file whose content is <paramref name="content"/>, with <c>/Im0</c> the image <see cref="Image"/> (object 5) and further objects from 6.</summary>
    public static PdfDocument Open(string content, string resources = "/XObject << /Im0 5 0 R >>", params string[] objects) =>
        PdfDocument.Open(ContentSamples.OnePage(Encoding.ASCII.GetBytes(content), resources, [Image, .. objects]));

    /// <summary>A form XObject (for <see cref="Open"/>'s further objects) that paints <c>/Im0</c> into a 100 x 50 rectangle.</summary>
    public static string Form(string content = "q 100 0 0 50 0 0 cm /Im0 Do Q") =>
        ContentSamples.Stream(content, "/Type /XObject /Subtype /Form /BBox [0 0 200 200] /Resources << /XObject << /Im0 5 0 R >> >>");

    /// <summary>A 2x2 DeviceGray image created in <paramref name="document"/>: black, white, white, black.</summary>
    public static PdfImage Square(PdfDocument document) =>
        document.CreateImage([0, 255, 255, 0], new PdfImageLayout(2, 2, PdfDeviceGrayColorSpace.Instance), PdfImageCompression.Flate);

    /// <summary>The page's content, decoded.</summary>
    public static string PageContent(PdfDocument document, int page = 0) => Tests.Content.RedactionSamples.Content(document, document.Pages[page]);

    /// <summary>Saves as a full rewrite without unreachable objects and without compression.</summary>
    public static byte[] Save(PdfDocument document)
    {
        using var stream = new MemoryStream();
        document.Save(stream, new PdfSaveOptions().WithIncrementalUpdate(false).WithRemoveUnreachableObjects(true).WithStreamCompression(PdfStreamCompression.None));
        return stream.ToArray();
    }

    /// <summary>Whether two image views share an image dictionary: they are the same image XObject.</summary>
    public static bool Same(PdfImage left, PdfImage right) => ReferenceEquals(left.Dictionary, right.Dictionary);

    /// <summary>The structure element dictionaries reachable from the root, by their <c>S</c>.</summary>
    public static List<string> ElementTypes(PdfDocument document) =>
        [.. document.StructureTree!.Elements.Select(static element => element.StructureType?.Value ?? "?")];

    /// <summary>A matrix's entries rounded to 6 places, for comparisons.</summary>
    public static double[] Entries(Matrix matrix) =>
        [Math.Round(matrix.A, 6), Math.Round(matrix.B, 6), Math.Round(matrix.C, 6), Math.Round(matrix.D, 6), Math.Round(matrix.E, 6), Math.Round(matrix.F, 6)];

    /// <summary>The resolved value of a page resource entry.</summary>
    public static CosObject? XObject(PdfDocument document, CosDictionary resources, string name) =>
        document.Resolve(resources[new CosName("XObject")]) is CosDictionary xobjects && xobjects.TryGetValue(new CosName(name), out CosObject? value)
            ? document.Resolve(value)
            : null;
}
