using XRay.Pdf.Caching;
using XRay.Pdf.Fonts;
using XRay.Pdf.Fonts.Resolution;
using XRay.Pdf.Objects;

namespace XRay.Pdf;

/// <summary>Font programs: parsing embedded programs through the engine's font program parsers.</summary>
public sealed partial class PdfDocument
{
    private readonly OnceCache<SubstituteKey, FontProgram?> _substitutePrograms = new();

    /// <summary>Gets the engine's font resolvers: fonts that are not embedded, predefined CMaps, CID-to-Unicode tables.</summary>
    internal FontResolverChain FontResolvers { get; }

    /// <summary>
    /// Returns the parsed program a font resolver found, parsing it on first use with the engine's font program parsers:
    /// once per document for each distinct program bytes and face, however many fonts and threads use it.
    /// </summary>
    /// <param name="resolution">What the resolver found.</param>
    /// <param name="reference">The reference of the first font asking, which the program's diagnostics carry.</param>
    /// <returns>The program, or <see langword="null"/> when no parser reads it.</returns>
    /// <remarks>ISO 32000-2 §9.6.2.2 and §9.9.</remarks>
    internal FontProgram? GetSubstituteProgram(FontResolution resolution, CosReference? reference) =>
        _substitutePrograms.GetOrCreate(
            new SubstituteKey(resolution.Data, resolution.FaceIndex),
            (Document: this, Reference: reference),
            static (key, state) => new Created<FontProgram?>(state.Document._fontProgramParsers.Parse(
                key.Data,
                new FontProgramContext(state.Document._diagnostics, state.Reference) { FaceIndex = key.FaceIndex })),
            static (_, _) => null);

    private Fonts.SharedFontSubsets? _fontSubsets;

    /// <summary>
    /// Gets the subset fonts canvases and filled fields share: one per resolved program, grown as fields need glyphs and subset again
    /// before every save. Used only by mutations and saves.
    /// </summary>
    /// <remarks>ISO 32000-2 §9.9.2 and §12.7.4.3.</remarks>
    internal Fonts.SharedFontSubsets FontSubsets => _fontSubsets ??= new Fonts.SharedFontSubsets();

    /// <summary>
    /// Gets the color programs canvases show text with: one per embedded program, kept beside the document so a
    /// document that embeds none carries nothing more. Used only by mutations.
    /// </summary>
    /// <remarks>ISO 32000-2 §9.6.4.</remarks>
    internal Fonts.Color.ColorFontStates ColorFonts => Fonts.Color.ColorFontStates.Of(this);

    /// <summary>A parse context whose diagnostics go to this document, once per code against <paramref name="reference"/> (strict mode throws).</summary>
    internal FontProgramContext CreateFontProgramContext(CosReference? reference) => new(_diagnostics, reference);

    /// <summary>
    /// Once a save has passed every check that can refuse it: subsets every shared font that grew since it was last
    /// subset.
    /// </summary>
    /// <returns>Whether any font program changed.</returns>
    private bool CompleteFontSubsets() => _fontSubsets?.Complete(this) ?? false;

    private PdfFont? _fallbackFont;

    /// <summary>
    /// Gets the font text is measured with when no usable font is selected (text shown before <c>Tf</c>, or a <c>Tf</c> name missing
    /// from the resources): non-embedded Helvetica with its Standard 14 metrics, as PDFBox does. It belongs to no page.
    /// </summary>
    internal PdfFont FallbackFont
    {
        get
        {
            if (_fallbackFont is { } font)
            {
                return font;
            }

            var dictionary = new CosDictionary
            {
                [Objects.KnownNames.Type] = FontNames.Font,
                [FontNames.Subtype] = FontNames.Type1,
                [FontNames.BaseFont] = new CosName("Helvetica"),
            };
            Interlocked.CompareExchange(ref _fallbackFont, PdfFont.Create(this, dictionary, reference: null), null);
            return _fallbackFont;
        }
    }

    /// <summary>Decodes a font file stream and hands it to the parser the engine picks (ISO 32000-2 §9.9, Tables 124 and 125).</summary>
    private FontProgram? ParseFontProgram(CosStream stream, CosReference? reference, FontProgramSource source, bool isCidFont, string? faceName)
    {
        CosDictionary dictionary = stream.Dictionary;
        var context = new FontProgramContext(_diagnostics, reference)
        {
            Source = source,
            Subtype = Resolve(dictionary.TryGetValue(FontNames.Subtype, out CosObject? subtype) ? subtype : null) as CosName,
            Length1 = ReadLength(dictionary, FontNames.Length1),
            Length2 = ReadLength(dictionary, FontNames.Length2),
            Length3 = ReadLength(dictionary, FontNames.Length3),
            IsCidFont = isCidFont,
            FaceName = faceName,
        };

        ReadOnlyMemory<byte> data = _streams.Decode(stream);
        return _fontProgramParsers.Parse(data, context);
    }

    private long? ReadLength(CosDictionary dictionary, CosName key) =>
        dictionary.TryGetValue(key, out CosObject? value) && Resolve(value) is CosInteger length ? length.Value : null;

    /// <summary>
    /// A font file stream at one version of its data and dictionary: a changed stream is parsed again. A stream whose <c>Filter</c>
    /// or <c>DecodeParms</c> holds an indirect reference is also parsed again after an object is added or removed (§7.3.10, issue
    /// #305); the dictionary's version decides which streams those are.
    /// </summary>
    private readonly record struct FontFileKey(CosStream Stream, int Version, int DictionaryVersion);

    /// <summary>A resolver's program: the same memory and face is parsed once.</summary>
    private readonly record struct SubstituteKey(ReadOnlyMemory<byte> Data, int FaceIndex);
}
