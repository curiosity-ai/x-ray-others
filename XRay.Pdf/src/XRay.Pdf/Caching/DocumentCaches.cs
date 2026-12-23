using XRay.Pdf.Fonts;
using XRay.Pdf.Objects;
using XRay.Pdf.Rendering;

namespace XRay.Pdf.Caching;

/// <summary>The byte budgets of a document's render caches, copied from <see cref="PdfOptions"/>.</summary>
/// <param name="Content">Decoded content streams.</param>
/// <param name="Images">Decoded images and masks.</param>
/// <param name="Glyphs">Glyph outlines.</param>
/// <param name="DisplayLists">Display lists.</param>
internal sealed record CacheBudgets(long Content, long Images, long Glyphs, long DisplayLists)
{
    /// <summary>Gets the defaults of <see cref="PdfOptions"/>.</summary>
    public static CacheBudgets Default { get; } = new(
        PdfOptions.DefaultContentCacheBudget,
        PdfOptions.DefaultImageCacheBudget,
        PdfOptions.DefaultGlyphCacheBudget,
        PdfOptions.DefaultDisplayListCacheBudget);
}

/// <summary>
/// A document's render caches, each bounded by its byte budget and evicted least recently used (spec #33 viewer capability 13, issue
/// #103): decoded content (§7.8.2), decoded images and masks (§8.9), glyph outlines (§9.2.4) and display lists.
/// </summary>
/// <remarks>
/// Safe for concurrent renders of an unchanged document (CLAUDE.md thread-safety contract): each cache has its own lock, and two
/// threads missing the same entry both build it, the later addition replacing the earlier (both are equal, so either is right).
/// <para>ISO 32000-2 §7.8.2 and §8.5.3.</para>
/// </remarks>
internal sealed class DocumentCaches(CacheBudgets budgets)
{
    /// <summary>Gets the decoded content streams and joined <c>Contents</c> arrays, keyed by the stream or array.</summary>
    public ByteBudgetCache<object, IBudgetedEntry> Content { get; } = new(budgets.Content, ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Gets the decoded images and stencil masks (<see cref="DisplayImageEntry"/>), keyed by the image XObject's stream and
    /// <see cref="DisplayImageEntry.ImageSlot"/> or <see cref="DisplayImageEntry.StencilSlot"/>; and the samples of images kept
    /// encoded (<see cref="DisplayImageSamplesEntry"/>), keyed by the <see cref="DisplayImage"/> and the reduction decoded.
    /// </summary>
    public ByteBudgetCache<(object Source, int Slot), IBudgetedEntry> Images { get; } = new(budgets.Images);

    /// <summary>Gets the glyph outlines, keyed by the font program and glyph id.</summary>
    public ByteBudgetCache<(FontProgram Program, int GlyphId), GlyphOutlineEntry> Glyphs { get; } = new(budgets.Glyphs);

    /// <summary>Gets the display lists, keyed by the page object, the layers and intent, and the content limits they were built with.</summary>
    public ByteBudgetCache<DisplayListKey, DisplayListEntry> DisplayLists { get; } = new(budgets.DisplayLists);

    /// <summary>Returns every cache's counters.</summary>
    /// <returns>The counters.</returns>
    public PdfDocumentCacheStatistics GetStatistics() =>
        new(Content.GetStatistics(), Images.GetStatistics(), Glyphs.GetStatistics(), DisplayLists.GetStatistics());

    /// <summary>Gets the bytes all four caches hold.</summary>
    public long Bytes => Content.Bytes + Images.Bytes + Glyphs.Bytes + DisplayLists.Bytes;

    /// <summary>Drops least recently used entries, content first and display lists last, until the caches hold at most <paramref name="maxBytes"/>.</summary>
    /// <param name="maxBytes">The most bytes kept.</param>
    /// <returns>The bytes held afterwards.</returns>
    public long Trim(long maxBytes)
    {
        long excess = Bytes - maxBytes;
        excess -= Content.Trim(excess);
        excess -= Images.Trim(excess);
        excess -= Glyphs.Trim(excess);
        DisplayLists.Trim(excess);
        return Bytes;
    }

    /// <summary>Drops every entry of every cache.</summary>
    public void Clear()
    {
        Content.Clear();
        Images.Clear();
        Glyphs.Clear();
        DisplayLists.Clear();
    }
}

/// <summary>
/// An entry derived from many objects of a document: current while none of the document's COS objects has changed through the public
/// API and no object was added or removed since the derivation started (<see cref="PdfDocument.Epoch"/>, read before it reads
/// anything). Changes to other documents' objects leave it current.
/// </summary>
/// <param name="owner">The document's owner (<see cref="PdfDocument.Owner"/>).</param>
/// <param name="epoch">The document's epoch read before the derivation.</param>
/// <remarks>The check is two volatile reads and allocates nothing: it runs on every lookup, once per tile a viewer draws.</remarks>
internal abstract class EpochEntry(CosOwner owner, long epoch) : IBudgetedEntry
{
    /// <inheritdoc/>
    public abstract long Bytes { get; }

    /// <inheritdoc/>
    public bool IsCurrent => CosMutation.EpochOf(owner) == epoch;
}
