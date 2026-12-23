using System.Diagnostics.CodeAnalysis;
using XRay.Pdf.Fonts.Type1;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Writing;

/// <summary>
/// Whether a font descriptor embeds the font program "as defined in ISO 32000-1:2008, 9.9", as PDF/A and PDF/UA require of every
/// font used for rendering: a <c>FontFile</c>, <c>FontFile2</c> or <c>FontFile3</c> stream, and for a Type 1 program in
/// <c>FontFile</c> the layout of Table 125 (clear text, then the encrypted portion in binary). A whole PFB file or a hexadecimal
/// encrypted portion is a layout the reader repairs (<c>FontType1PfbWrapped</c>, <c>FontType1HexEexec</c>), not an embedding of 9.9;
/// veraPDF finds no font program in either and fails its rule.
/// </summary>
/// <remarks>ISO 32000-2 §9.9, Table 125; ISO 19005-2 §6.2.11.4.1; ISO 19005-4 §6.2.10.4.1; ISO 14289-1 §7.21.4.1; ISO 14289-2 §8.4.5.5.1.</remarks>
internal static class EmbeddedFontFile
{
    private static readonly CosName FontFile = new("FontFile");
    private static readonly CosName FontFile2 = new("FontFile2");
    private static readonly CosName FontFile3 = new("FontFile3");
    private static readonly CosName Length1 = new("Length1");

    /// <summary>Whether the descriptor embeds the font program as 9.9 defines it.</summary>
    /// <param name="document">The document, to resolve and decode the font file stream.</param>
    /// <param name="descriptor">The font descriptor, or <see langword="null"/> when the font has none.</param>
    /// <param name="problem">Why it does not, as a predicate of the font ("is not embedded"); <see langword="null"/> when it does.</param>
    public static bool IsEmbedded(PdfDocument document, [NotNullWhen(true)] CosDictionary? descriptor, [NotNullWhen(false)] out string? problem)
    {
        problem = Problem(document, descriptor);
        return problem is null;
    }

    private static string? Problem(PdfDocument document, CosDictionary? descriptor)
    {
        if (descriptor is null)
        {
            return "is not embedded";
        }

        if (document.Resolve(descriptor.GetValueOrDefault(FontFile)) is CosStream type1)
        {
            ReadOnlyMemory<byte> data;
            try
            {
                data = document.DecodeStream(type1);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                return null;
            }

            long? length1 = document.Resolve(type1.Dictionary.GetValueOrDefault(Length1)) is CosInteger { Value: var stated } ? stated : null;
            return Type1Layout.HasDocumentLayout(data.Span, length1)
                ? null
                : "is embedded as a PFB file or with a hexadecimal encrypted portion, not as ISO 32000-2 §9.9 (Table 125) defines a Type 1 font program";
        }

        return document.Resolve(descriptor.GetValueOrDefault(FontFile2)) is CosStream || document.Resolve(descriptor.GetValueOrDefault(FontFile3)) is CosStream
            ? null
            : "is not embedded";
    }
}
