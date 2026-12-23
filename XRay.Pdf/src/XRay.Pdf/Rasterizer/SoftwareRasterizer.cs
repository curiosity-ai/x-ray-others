using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using XRay.Pdf.Content;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Graphics;

namespace XRay.Pdf.Rendering;

/// <summary>
/// The software rasterizer: the fully managed backend that renders a page or a <see cref="DisplayList"/> into a <see cref="Bitmap"/>
/// of premultiplied BGRA pixels with analytic anti-aliasing. It is the reference every other backend is compared with.
/// </summary>
/// <remarks>
/// <para>
/// It consumes display lists only, replaying them through its own <see cref="IRenderingBackend"/>. Paths are mapped to
/// device space, curves flattened to within a tenth of a pixel (ISO 32000-2 §10.7.2 lets a processor choose its flatness), open
/// subpaths closed, a trailing lone moveto ignored and a degenerate subpath given the pixel under it (§8.5.3.3.1), then scan
/// converted with the non-zero winding or even-odd rule (§8.5.3.3.2, §8.5.3.3.3, §10.7.4; see the remarks on coverage there). Colours
/// convert to RGB through <see cref="PdfDocument.GetColorConverter(PdfColorSpace, ColorConversion, PdfDefaultColorSpaces?)"/>, so
/// the engine's colour management (<see cref="IColorManagement"/>) decides them (§8.6, §10).
/// </para>
/// <para>
/// Clipping (§8.5.4): the clip starts as the rendered page area and is intersected with each clipping path the list hands over,
/// saved and restored with the graphics state; a form is clipped to its bounding box (§8.10.1). Clips are anti-aliased: a rectangle
/// that stays aligned with the pixel axes only narrows a clip rectangle (no mask), any other path becomes a pooled coverage mask.
/// Every paint's coverage is multiplied by the clip's.
/// </para>
/// <para>
/// Tiles and regions (spec #33 story 14): <see cref="RenderOptions.Region"/>, or a cached <see cref="DisplayList"/> rendered with
/// <see cref="Render(DisplayList, Bitmap, in Matrix)"/> under the page's device transform moved by a tile's offset, draws only the
/// paints whose bounds reach the bitmap. A tile has the pixels of the whole render at the same place: exactly where the arithmetic
/// is exact, and otherwise within one level at a pixel whose coverage sits on a rounding boundary.
/// </para>
/// <para>
/// Reuse one instance for many renders: its working buffers are pooled and kept, so a warm render allocates nothing per path, cell or
/// scanline. An instance renders one page at a time; use one per thread to render in parallel (a document is safe for concurrent
/// renders while nobody changes it).
/// </para>
/// <para>
/// Viewer capability 2: a page render takes a cancellation token and a progress receiver from its
/// <see cref="RenderOptions"/>, and <see cref="BeginRender(PdfPage, Bitmap, RenderOptions)"/> draws in time slices that resume
/// where they stopped (<see cref="ProgressiveRender"/>), for hosts that must not block.
/// </para>
/// </remarks>
public sealed partial class SoftwareRasterizer : IDisposable
{
    /// <summary>
    /// The diagnostic code recorded, once per render, when a render has flattened more curve and round join or cap points than its
    /// budget allows (8,388,608, many times what real pages need); the rest of its curves, joins and caps are flattened into at most
    /// 16 segments, so the shapes are still painted, more coarsely.
    /// </summary>
    /// <remarks>ISO 32000-2 §8.5.3.2 and §10.7.4 (flatness). Issue 992 upstream: a huge glyph stroked with a huge pen flattened every curve near the
    /// bitmap into a thousand segments.</remarks>
    public const string FlatteningBudgetExceededCode = "RenderFlatteningBudgetExceeded";

    /// <summary>
    /// The diagnostic code recorded, once per render, when a render has scan converted more coverage cells than its budget allows
    /// (16,777,216 plus 2 per pixel, many times what real pages need); later fills, strokes and glyphs are left out, and a later clip
    /// path clips everything.
    /// </summary>
    /// <remarks>ISO 32000-2 §8.5.3 and §10.7.4. Issue 992 upstream: tens of thousands of glyphs far larger than the bitmap, each crossing all of it.</remarks>
    public const string CoverageBudgetExceededCode = "RenderCoverageBudgetExceeded";

    private static readonly Diagnostic FlatteningBudgetExceeded = new(
        FlatteningBudgetExceededCode,
        DiagnosticSeverity.Information,
        "The render flattened more curve, round join and round cap points than its budget allows (ISO 32000-2 §10.7.4); the rest were flattened into at most 16 segments each.");

    private static readonly Diagnostic CoverageBudgetExceeded = new(
        CoverageBudgetExceededCode,
        DiagnosticSeverity.Warning,
        "The render scan converted more coverage cells than its budget allows (ISO 32000-2 §8.5.3); later fills, strokes and glyphs were left out, and later clip paths clip everything.");

    private static readonly RenderOptions DefaultOptions = new();
    private static readonly Content.ContentOptions DefaultContentOptions = new();

    private const uint White = uint.MaxValue;

    private const uint Transparent = 0;

    /// <summary>
    /// How many device pixels beyond a paint's bounds it may still touch: a degenerate subpath's pixel, the one-pixel pen of the
    /// thinnest line and stroke adjustment's rounding and snapping (ISO 32000-2 §8.5.3.3.1, §10.7.5). Region culling widens the
    /// bitmap by this much.
    /// </summary>
    private const double RegionMargin = 2;

    private readonly Backend _backend = new();
    private DisplayListReplay? _progressive;

    /// <summary>
    /// Gets or sets a value indicating whether the paths of this render's own paints are culled to the bitmap (<see cref="PathCuller"/>);
    /// on by default, off only to measure the culling or to compare with the unculled output.
    /// </summary>
    internal bool CullPaths
    {
        get => _backend.Culler.Enabled;
        set => _backend.Culler.Enabled = value;
    }

    /// <summary>Gets the culler of this rasterizer's paths, for tests that tune it.</summary>
    internal PathCuller Culler => _backend.Culler;

    /// <summary>
    /// Gets or sets a value indicating whether a stroke of this render's own paints that covers the whole bitmap is drawn as the
    /// bitmap (<see cref="Stroker.CoversAreas"/>); on by default, off only to compare with the outlined stroke.
    /// </summary>
    internal bool CoverStrokedAreas
    {
        get => _backend.Stroker.CoversAreas;
        set => _backend.Stroker.CoversAreas = value;
    }

    /// <summary>
    /// Gets or sets a value indicating whether runs of a flattened curve that a wide pen's outline cannot carry to the bitmap are
    /// stroked as their chords (<see cref="Stroker.CullsRuns"/>); on by default, off only to compare with the full outline.
    /// </summary>
    internal bool CullStrokeRuns
    {
        get => _backend.Stroker.CullsRuns;
        set => _backend.Stroker.CullsRuns = value;
    }

    /// <summary>
    /// Gets the number of outline edges this rasterizer's own paints have given its scan converter since it was made
    /// (<see cref="ScanlineRasterizer.EdgesAdded"/>): the work of filling and stroking, for tests that bound it without a clock.
    /// </summary>
    internal long EdgesScanned => _backend.EdgesScanned;

    /// <summary>Gets the curve and arc points this rasterizer's last render flattened, for tests that bound it without a clock.</summary>
    internal long PointsFlattened => _backend.Work.Points;

    /// <summary>Gets the coverage cells this rasterizer's last render swept.</summary>
    internal long CellsSwept => _backend.Work.Cells;

    /// <summary>Lowers this rasterizer's work budgets for tests, which count what a budget does without spending millions of points.</summary>
    /// <param name="points">The point budget.</param>
    /// <param name="cells">The cell budget's base.</param>
    /// <param name="cellsPerPixel">The cell budget's term per pixel.</param>
    internal void SetWorkBudgets(long points, long cells, long cellsPerPixel) => _backend.Work.SetBudgets(points, cells, cellsPerPixel);

    /// <summary>
    /// Gets the number of cells and pieces this rasterizer's own paints have kept in its scan converter for the sweep since it was
    /// made (<see cref="ScanlineRasterizer.PiecesKept"/>): what the edges that reached the bitmap cost to sort and walk, for tests
    /// that bound it without a clock.
    /// </summary>
    internal long PiecesScanned => _backend.PiecesScanned;

    private bool _disposed;
    private double _imageSamplesPerPixel = RenderOptions.DefaultImageSamplesPerPixel;

    /// <summary>Renders <paramref name="page"/> at 72 DPI into a new pooled bitmap, on white.</summary>
    /// <param name="page">The page.</param>
    /// <returns>The bitmap; dispose it to return its buffer to the pool.</returns>
    /// <exception cref="ArgumentException">The page would need more pixels than a bitmap can hold.</exception>
    /// <remarks>ISO 32000-2 §8.3.2.3, §7.7.3.3 Table 31 and §14.11.2 for the page mapping (see <see cref="RenderOptions"/>); §12.5.5 and §12.5.3 for the annotation and form-field layers drawn over the content (see <see cref="PdfPage.CreateDisplayList(DisplayLayers, DisplayIntent, Content.ContentOptions)"/>).</remarks>
    public Bitmap Render(PdfPage page) => Render(page, DefaultOptions);

    /// <summary>Renders <paramref name="page"/> into a new pooled bitmap of <see cref="RenderOptions.GetPixelSize"/> pixels, on white.</summary>
    /// <param name="page">The page.</param>
    /// <param name="options">The scale, rotation, layers and intent.</param>
    /// <returns>The bitmap; dispose it to return its buffer to the pool.</returns>
    /// <exception cref="ArgumentException">The page would need more pixels than a bitmap can hold.</exception>
    /// <exception cref="OperationCanceledException"><see cref="RenderOptions.CancellationToken"/> was cancelled; the bitmap is returned to the pool.</exception>
    /// <remarks>ISO 32000-2 §8.3.2.3, §7.7.3.3 Table 31 and §14.11.2 for the page mapping (see <see cref="RenderOptions"/>); §12.5.5 and §12.5.3 for the annotation and form-field layers drawn over the content (see <see cref="PdfPage.CreateDisplayList(DisplayLayers, DisplayIntent, Content.ContentOptions)"/>). Cancellation and progress come from <paramref name="options"/> (viewer capability 2).</remarks>
    public Bitmap Render(PdfPage page, RenderOptions options)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(options);
        ThrowIfBusy();
        PageGeometry geometry = options.Measure(page);
        DisplayList list = Build(page, options);
        _backend.GlyphPositioning = options.GlyphPositioning;
        var bitmap = new Bitmap(geometry.PixelWidth, geometry.PixelHeight);
        try
        {
            Draw(list, bitmap, geometry.Transform, geometry.PixelWidth, geometry.PixelHeight, options.TransparentBackground ? null : White, options.AntiAliasing, cull: options.Region is not null, options.OverprintPreview, ImageSamples(options), options.ColorFilter, DrawingProgress(options), options.CancellationToken);
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }

        return bitmap;
    }

    /// <summary>
    /// Renders <paramref name="page"/> into the top-left <see cref="RenderOptions.GetPixelSize"/> pixels of <paramref name="target"/>,
    /// on white; pixels outside that area are left as they are.
    /// </summary>
    /// <param name="page">The page.</param>
    /// <param name="target">The bitmap, for example one over caller memory; at least the page's pixel size.</param>
    /// <param name="options">The scale, rotation, layers and intent.</param>
    /// <exception cref="ArgumentException"><paramref name="target"/> is smaller than the page's pixel size.</exception>
    /// <exception cref="OperationCanceledException">
    /// <see cref="RenderOptions.CancellationToken"/> was cancelled; the bitmap keeps what was drawn (nothing, when the build was cancelled).
    /// </exception>
    public void Render(PdfPage page, Bitmap target, RenderOptions options)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(options);
        ThrowIfBusy();
        PageGeometry geometry = CheckTarget(page, target, options);
        _backend.GlyphPositioning = options.GlyphPositioning;
        Draw(Build(page, options), target, geometry.Transform, geometry.PixelWidth, geometry.PixelHeight, Background(options), options.AntiAliasing, cull: options.Region is not null, options.OverprintPreview, ImageSamples(options), options.ColorFilter, DrawingProgress(options), options.CancellationToken);
    }
    /// <summary>
    /// Builds <paramref name="page"/>'s display list and starts drawing it into the top-left <see cref="RenderOptions.GetPixelSize"/>
    /// pixels of <paramref name="target"/>, on white, in time slices: each <see cref="ProgressiveRender.Continue"/> draws until its
    /// budget is used.
    /// </summary>
    /// <param name="page">The page.</param>
    /// <param name="target">The bitmap, at least the page's pixel size; pixels outside the page's area are left as they are.</param>
    /// <param name="options">The scale and rotation, the cancellation token and the progress receiver.</param>
    /// <returns>The render: the page area is white and nothing is drawn yet. Continue it to the end, or dispose it.</returns>
    /// <exception cref="ArgumentException"><paramref name="target"/> is smaller than the page's pixel size.</exception>
    /// <exception cref="OperationCanceledException"><see cref="RenderOptions.CancellationToken"/> was cancelled while the list was built.</exception>
    /// <exception cref="InvalidOperationException">Another progressive render of this rasterizer has not ended.</exception>
    /// <remarks>
    /// Viewer capability 2. The display list is built here, at once (cancellable, reporting progress from 0 to 0.5); the
    /// slices draw it, reporting from 0.5 to 1. To keep a long build off a thread that must not block, build the list elsewhere
    /// (<see cref="PdfPage.CreateDisplayList(ContentOptions)"/>) and use
    /// <see cref="BeginRender(DisplayList, Bitmap, in Matrix, IProgress{double}, CancellationToken)"/>.
    /// </remarks>
    public ProgressiveRender BeginRender(PdfPage page, Bitmap target, RenderOptions options)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(options);
        ThrowIfBusy();
        PageGeometry geometry = CheckTarget(page, target, options);
        DisplayList list = Build(page, options);
        Fill(target, geometry.PixelWidth, geometry.PixelHeight, Background(options));
        _backend.GlyphPositioning = options.GlyphPositioning;
        return Begin(list, target, geometry.Transform, geometry.PixelWidth, geometry.PixelHeight, options.AntiAliasing, cull: options.Region is not null, options.OverprintPreview, ImageSamples(options), options.ColorFilter, DrawingProgress(options), options.CancellationToken);
    }

    /// <summary>
    /// Starts drawing <paramref name="list"/> over the current pixels of <paramref name="target"/>, without a background, in time
    /// slices: each <see cref="ProgressiveRender.Continue"/> draws until its budget is used.
    /// </summary>
    /// <param name="list">The display list.</param>
    /// <param name="target">The bitmap; drawing is clipped to it.</param>
    /// <param name="deviceTransform">The transform from the list's default user space to the bitmap's pixels, as for <see cref="Render(DisplayList, Bitmap, in Matrix)"/>.</param>
    /// <param name="progress">Receives the share of the list's operations drawn so far, from 0 to 1 (see <see cref="DisplayList.BeginReplay(IRenderingBackend, IProgress{double}, CancellationToken)"/>), or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels the render before its next operation.</param>
    /// <returns>The render, with nothing drawn yet. Continue it to the end, or dispose it.</returns>
    /// <exception cref="InvalidOperationException">Another progressive render of this rasterizer has not ended.</exception>
    /// <remarks>Viewer capability 2. Continued to the end, it draws exactly what <see cref="Render(DisplayList, Bitmap, in Matrix)"/> draws.</remarks>
    public ProgressiveRender BeginRender(DisplayList list, Bitmap target, in Matrix deviceTransform, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(target);
        ThrowIfBusy();
        _backend.GlyphPositioning = GlyphPositioning;
        return Begin(list, target, deviceTransform, target.Width, target.Height, AntiAliasing.All, cull: true, preview: false, ListImageSamples, ColorFilter, progress, cancellationToken);
    }

    /// <summary>Draws <paramref name="list"/> over the current pixels of <paramref name="target"/>, without a background.</summary>
    /// <param name="list">The display list.</param>
    /// <param name="target">The bitmap; drawing is clipped to it.</param>
    /// <param name="deviceTransform">
    /// The transform from the list's default user space to the bitmap's pixels (origin top-left, y down), such as
    /// <see cref="RenderOptions.GetDeviceTransform"/>; a tile renderer adds its own offset (the tile's top-left pixel moved to the
    /// origin) and gets the same pixels as the whole page's render.
    /// </param>
    /// <remarks>
    /// ISO 32000-2 §8.3.2.2 (device space). Spec #33 story 14 (viewer capability 1): only the paints whose bounds reach the
    /// bitmap are drawn (<see cref="DisplayList.Replay(IRenderingBackend, PdfRectangle)"/>), so one cached list renders tiles at any
    /// scale, each costing what its own content costs. The list computes the bounds on its first such render.
    /// </remarks>
    public void Render(DisplayList list, Bitmap target, in Matrix deviceTransform)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(target);
        ThrowIfBusy();
        _backend.GlyphPositioning = GlyphPositioning;
        Draw(list, target, deviceTransform, target.Width, target.Height, background: null, AntiAliasing.All, cull: true, preview: false, ListImageSamples, ColorFilter, progress: null, CancellationToken.None);
    }

    /// <summary>Draws <paramref name="list"/> over the current pixels of <paramref name="target"/>, anti-aliasing only the kinds of painting given.</summary>
    /// <param name="list">The display list.</param>
    /// <param name="target">The bitmap; drawing is clipped to it.</param>
    /// <param name="deviceTransform">The transform from the list's default user space to the bitmap's pixels, as for <see cref="Render(DisplayList, Bitmap, in Matrix)"/>.</param>
    /// <param name="antiAliasing">The kinds anti-aliased; the others paint whole pixels only (see <see cref="Rendering.AntiAliasing"/>).</param>
    /// <remarks>ISO 32000-2 §8.3.2.2 (device space) and §10.7.4 (scan conversion rules).</remarks>
    public void Render(DisplayList list, Bitmap target, in Matrix deviceTransform, AntiAliasing antiAliasing)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(target);
        ThrowIfBusy();
        _backend.GlyphPositioning = GlyphPositioning;
        Draw(list, target, deviceTransform, target.Width, target.Height, background: null, antiAliasing, cull: true, preview: false, ListImageSamples, ColorFilter, progress: null, CancellationToken.None);
    }

    /// <summary>
    /// Draws one transparency group over the current pixels of <paramref name="target"/>, composited as
    /// <see cref="IRenderingBackend.DrawGroup"/> composites it (isolation, knockout, colour space, opacity, blend mode and soft mask),
    /// starting from the initial graphics state: the managed fallback of platform backends for groups their library cannot composite.
    /// </summary>
    /// <param name="group">The group, valid during the <see cref="IRenderingBackend.DrawGroup"/> call that handed it over.</param>
    /// <param name="document">The document of the group's display list, whose colour management converts its colours.</param>
    /// <param name="target">The bitmap; drawing is clipped to it. A transparent bitmap gets the group's result alone.</param>
    /// <param name="deviceTransform">The transform from the list's default user space to the bitmap's pixels, as for <see cref="Render(DisplayList, Bitmap, in Matrix)"/>.</param>
    /// <param name="transform">The transform the backend held when the group was handed over (its last <see cref="IRenderingBackend.SetTransform"/>), which the content starts with.</param>
    /// <param name="strokeAlpha">The stroking alpha the backend held (its last <see cref="IRenderingBackend.SetCompositing"/>).</param>
    /// <param name="fillAlpha">The nonstroking alpha the backend held.</param>
    /// <param name="blendMode">The blend mode the backend held.</param>
    /// <remarks>
    /// ISO 32000-2 §11.4 and §11.6.6. The content starts with the state the backend held at the group (<see cref="DisplayGroup"/>),
    /// so the transform and compositing state come with it; the clip does not (the caller clips the result) and the soft mask starts
    /// as None. Over a transparent bitmap, a non-isolated group sees a transparent backdrop, so its result is
    /// that of the same group isolated (§11.4.5). Allocates nothing once warm, as <see cref="Render(DisplayList, Bitmap, in Matrix)"/>.
    /// </remarks>
    public void Render(in DisplayGroup group, PdfDocument document, Bitmap target, in Matrix deviceTransform, in Matrix transform, double strokeAlpha, double fillAlpha, BlendMode blendMode)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(target);
        ThrowIfBusy();
        _backend.GlyphPositioning = GlyphPositioning;
        _backend.Begin(document, target, deviceTransform, target.Width, target.Height, preview: false, AntiAliasing.All);
        try
        {
            _backend.SetTransform(transform);
            _backend.SetCompositing(strokeAlpha, fillAlpha, blendMode);
            _backend.DrawGroup(group);
        }
        finally
        {
            _backend.EndPreparation();
            _backend.End();
        }
    }

    /// <summary>Returns the rasterizer's pooled working buffers; it renders no more after this.</summary>
    public void Dispose()
    {
        if (!_disposed)
        {
            if (_progressive is not null)
            {
                _progressive = null;
                _backend.End();
            }

            _disposed = true;
            _backend.Dispose();
        }
    }

    /// <summary>Returns whether <paramref name="replay"/> is the progressive render this rasterizer is drawing.</summary>
    internal bool IsDrawing(DisplayListReplay replay) => !_disposed && ReferenceEquals(_progressive, replay);

    /// <summary>
    /// Prepares the images of the progressive render of <paramref name="render"/> until they are ready or <paramref name="deadline"/>
    /// has passed (issue 365 upstream; see <see cref="ProgressiveRender.Continue"/>).
    /// </summary>
    internal bool ContinuePreparation(DisplayListReplay render, long deadline) =>
        !ReferenceEquals(_progressive, render) || _backend.ContinuePreparation(deadline);

    /// <summary>Sets the deadline of a progressive render's slice for its image paints (issue 365 upstream; <see cref="long.MaxValue"/>: none).</summary>
    internal void SetPaintDeadline(long deadline) => _backend.SetPaintDeadline(deadline);

    /// <summary>Finishes, until the paint deadline, an image paint a slice left; true when none is left.</summary>
    internal bool ContinueSlicedPaint() => _backend.ContinueSlicedPaint();

    /// <summary>Gets a value indicating whether an image paint a slice left is still to be finished.</summary>
    internal bool HasSlicedPaint => _backend.HasSlicedPaint;

    /// <summary>Ends the progressive render of <paramref name="render"/>: releases the per-render state, so the rasterizer may render again.</summary>
    internal void EndProgressive(DisplayListReplay render)
    {
        if (ReferenceEquals(_progressive, render))
        {
            _progressive = null;
            if (render.IsCompleted)
            {
                _backend.FinishPreview(); // As Draw does after the replay: a completed overprint preview is converted for display.
                _backend.FinishColorFilter(); // and the color filter runs over the finished pixels.
            }

            _backend.End();
        }
    }

    /// <summary>
    /// Gets or sets a value indicating whether the renders of a display list given to this rasterizer
    /// (<see cref="Render(DisplayList, Bitmap, in Matrix)"/> and <see cref="BeginRender(DisplayList, Bitmap, in Matrix, IProgress{double}, CancellationToken)"/>)
    /// decode images at the resolution they are drawn at rather than their own; <see langword="false"/> by default. Page renders
    /// take <see cref="RenderOptions.ScaledImageDecode"/> instead.
    /// </summary>
    /// <remarks>For viewers only, never for printing or export: see <see cref="RenderOptions.ScaledImageDecode"/>.</remarks>
    public bool ScaledImageDecode { get; set; }

    /// <summary>
    /// Gets or sets the color filter the renders of a display list given to this rasterizer apply when they finish
    /// (<see cref="Render(DisplayList, Bitmap, in Matrix)"/> and
    /// <see cref="BeginRender(DisplayList, Bitmap, in Matrix, IProgress{double}, CancellationToken)"/>);
    /// <see cref="Rendering.ColorFilter.None"/> by default. Page renders take <see cref="RenderOptions.ColorFilter"/> instead.
    /// </summary>
    /// <remarks>
    /// Spec #33 viewer capability 9. The filter runs over the whole bitmap the list is drawn into, the pixels it held before (a tile's
    /// white paper) included, so a viewer switches dark mode on and off by redrawing its tiles from the same display lists. For display
    /// only, never for printing or export: see <see cref="Rendering.ColorFilter.DarkMode"/>. ISO 32000-2 §10.7.1.
    /// </remarks>
    public ColorFilter ColorFilter { get; set; }

    /// <summary>The default of <see cref="GlyphCacheBudget"/>: 4 MiB.</summary>
    public const long DefaultGlyphCacheBudget = 4L << 20;

    /// <summary>
    /// Gets or sets how the renders of a display list given to this rasterizer
    /// (<see cref="Render(DisplayList, Bitmap, in Matrix)"/> and
    /// <see cref="BeginRender(DisplayList, Bitmap, in Matrix, IProgress{double}, CancellationToken)"/>) position filled glyphs;
    /// <see cref="Rendering.GlyphPositioning.Quantized"/> by default. Page renders take <see cref="RenderOptions.GlyphPositioning"/> instead.
    /// </summary>
    /// <remarks>See <see cref="Rendering.GlyphPositioning"/>. ISO 32000-2 §9.4.4 and §10.7.4.</remarks>
    public GlyphPositioning GlyphPositioning { get; set; } = GlyphPositioning.Quantized;

    /// <summary>
    /// Gets or sets the most bytes this rasterizer's glyph cache holds: the coverage of each filled glyph, kept per font program,
    /// glyph, size and rotation, and offset inside the pixel, so that a glyph shown again is painted without being scan converted
    /// again; <see cref="DefaultGlyphCacheBudget"/> by default. Zero keeps nothing. Setting a new value empties the cache.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    /// <remarks>
    /// <para>
    /// The output never depends on the budget: every glyph the cache takes is painted from the coverage computed for its key, whether
    /// the coverage was kept or not (see <see cref="Rendering.GlyphPositioning"/>). The least recently used glyphs are evicted when an
    /// addition would exceed the budget; a glyph larger than 512 pixels either way, under a transform that cannot be inverted, or
    /// shown in a clipping text rendering mode is filled in place and not cached.
    /// </para>
    /// <para>
    /// The cache belongs to this rasterizer and is used by one render at a time; a viewer's tile backends each have their own, so it
    /// needs no locking. It is emptied when the rasterizer renders another document. ISO 32000-2 §9.2.4 and §10.7.4.
    /// </para>
    /// </remarks>
    public long GlyphCacheBudget
    {
        get => _backend.Glyphs.Budget;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _backend.Glyphs.Budget = value;
        }
    }

    /// <summary>Gets the counters of this rasterizer's glyph cache (<see cref="GlyphCacheBudget"/>): bytes, entries, hits, misses and evictions.</summary>
    /// <remarks>
    /// One lookup is counted for each glyph painted from the cache: a hit when its coverage was kept, a miss when it was scan converted.
    /// Glyphs wholly outside the clip (another tile's) are not counted. ISO 32000-2 §10.7.4.
    /// </remarks>
    public PdfCacheStatistics GlyphCacheStatistics => _backend.Glyphs.Statistics;

    /// <summary>
    /// Gets or sets the fewest decoded samples per device pixel a reduced image keeps when <see cref="ScaledImageDecode"/> is on: 2
    /// by default; 1 is faster and coarser.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a finite number of at least 1.</exception>
    /// <remarks>See <see cref="RenderOptions.ImageSamplesPerPixel"/>.</remarks>
    public double ImageSamplesPerPixel
    {
        get => _imageSamplesPerPixel;
        set => _imageSamplesPerPixel = RenderOptions.CheckSamplesPerPixel(value);
    }

    /// <summary>
    /// Gets or sets a value indicating whether every image and stencil mask drawn larger than its samples is blended between them, as if
    /// its Interpolate entry were true; <see langword="false"/> by default, which shows a sample as a block unless the file asks.
    /// </summary>
    /// <remarks>
    /// For reading what a page shows, such as text recognition: a scan of 96 dots per inch drawn at 200 keeps smooth letters instead of
    /// stepped ones. Images drawn at their own size or smaller are the same either way. It holds for page renders and display lists alike.
    /// ISO 32000-2 §8.9.5.3 leaves the interpolation to the reader. Set it between renders; it takes effect on the next.
    /// </remarks>
    public bool InterpolateImages
    {
        get => _backend.InterpolateImages;
        set => _backend.InterpolateImages = value;
    }

    /// <summary>
    /// Gets or sets a value indicating whether this rasterizer keeps the images it converts in a cache shared by every
    /// <see cref="SoftwareRasterizer"/> that draws the same document with this set, instead of only the last one in its own buffers;
    /// <see langword="false"/> by default.
    /// </summary>
    /// <remarks>
    /// <para>
    /// For rasterizers that draw one document in parallel, such as a viewer's pool of tile backends (one per tile rendered at once):
    /// each image is converted once for all of them, by the first that draws it while the others wait for it, instead of once per
    /// rasterizer into buffers each keeps, and the converted pixels kept for all of them stay within the document's
    /// <see cref="PdfOptions.ImageCacheBudget"/> (the two used last that are larger than the whole budget outside it). A converted
    /// image is released once no rasterizer paints it and the budget has evicted it, or when the last rasterizer sharing the cache is
    /// disposed or stops sharing. The output is the same either way. Overprint preview converts its own.
    /// </para>
    /// <para>ISO 32000-2 §8.9.5. Set it between renders; it takes effect on the next.</para>
    /// </remarks>
    public bool ShareConvertedImages
    {
        get => _backend.Images.Share;
        set => _backend.Images.Share = value;
    }

    /// <summary>Gets the shared cache this rasterizer paints images from, when it shares them and has drawn an image.</summary>
    internal SharedImageCache<SharedPixels>? SharedImages => _backend.Images.SharedImages;

    /// <summary>Gets the samples per pixel a list render reduces images to, or 0 for the images' own resolution.</summary>
    private double ListImageSamples => ScaledImageDecode ? _imageSamplesPerPixel : 0;

    /// <summary>
    /// Has the engine's platform image decoders decode the images that a render of <paramref name="list"/> into a
    /// <paramref name="width"/> × <paramref name="height"/> bitmap under <paramref name="deviceTransform"/> will draw, at the
    /// reductions this rasterizer will ask for (<see cref="ScaledImageDecode"/>, <see cref="ImageSamplesPerPixel"/>): the
    /// asynchronous step to await before <see cref="BeginRender(DisplayList, Bitmap, in Matrix, IProgress{double}, CancellationToken)"/>.
    /// </summary>
    /// <param name="list">The display list to be rendered.</param>
    /// <param name="deviceTransform">The transform the render will use.</param>
    /// <param name="width">The bitmap's width in pixels.</param>
    /// <param name="height">The bitmap's height in pixels.</param>
    /// <param name="cancellationToken">Cancels the decodes only this call waits for.</param>
    /// <returns>A task that completes when the images are decoded or left to the managed codec; at once when there is nothing to do.</returns>
    /// <remarks>ISO 32000-2 §7.4.8 and §8.9.4. See <see cref="DisplayList.PrefetchImagesAsync"/>; the render works the same without it.</remarks>
    public ValueTask PrefetchImagesAsync(DisplayList list, in Matrix deviceTransform, int width, int height, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(list);
        return list.PrefetchImagesAsync(deviceTransform, TryGetRegion(deviceTransform, width, height, out PdfRectangle region) ? region : null, ListImageSamples, cancellationToken);
    }

    /// <summary>Gets the samples per pixel a page render reduces images to, or 0 for the images' own resolution.</summary>
    private static double ImageSamples(RenderOptions options) => options.ScaledImageDecode ? options.ImageSamplesPerPixel : 0;

    /// <summary>Builds the page's display list with the options' token, reporting its progress as the first half of the render's.</summary>
    private static DisplayList Build(PdfPage page, RenderOptions options)
    {
        if (options.Progress is null && !options.CancellationToken.CanBeCanceled && options.OptionalContentState is null
            && options.MaxNestedContentLength == ContentOptions.DefaultMaxNestedContentLength)
        {
            return page.CreateDisplayList(options.Layers, options.Intent, DefaultContentOptions);
        }

        return page.CreateDisplayList(options.Layers, options.Intent, new ContentOptions()
            .WithOptionalContentState(options.OptionalContentState)
            .WithCancellation(options.CancellationToken)
            .WithMaxNestedContentLength(options.MaxNestedContentLength)
            .WithProgress(options.Progress is { } progress ? new ScaledProgress(progress, 0, 0.5) : null));
    }

    /// <summary>The receiver of the drawing's progress: the second half of the render's.</summary>
    private static ScaledProgress? DrawingProgress(RenderOptions options) =>
        options.Progress is { } progress ? new ScaledProgress(progress, 0.5, 0.5) : null;

    private static PageGeometry CheckTarget(PdfPage page, Bitmap target, RenderOptions options)
    {
        PageGeometry geometry = options.Measure(page);
        if (target.Width < geometry.PixelWidth || target.Height < geometry.PixelHeight)
        {
            throw new ArgumentException($"The page needs {geometry.PixelWidth} x {geometry.PixelHeight} pixels; the bitmap has {target.Width} x {target.Height}.", nameof(target));
        }

        return geometry;
    }

    /// <summary>The background a page render into a caller's bitmap fills its area with: white, or transparent.</summary>
    private static uint Background(RenderOptions options) => options.TransparentBackground ? Transparent : White;

    private static void Fill(Bitmap target, int width, int height, uint pixel)
    {
        for (int y = 0; y < height; y++)
        {
            MemoryMarshal.Cast<byte, uint>(target.Pixels.Slice(y * target.Stride, width * 4)).Fill(pixel);
        }
    }

    private void ThrowIfBusy()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_progressive is not null)
        {
            throw new InvalidOperationException("The rasterizer is drawing a progressive render; continue it to the end or dispose it first.");
        }
    }

    private ProgressiveRender Begin(DisplayList list, Bitmap target, in Matrix device, int width, int height, AntiAliasing antiAliasing, bool cull, bool preview, double imageSamplesPerPixel, ColorFilter colorFilter, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        _backend.Begin(list.Document, target, device, width, height, preview, antiAliasing, imageSamplesPerPixel, colorFilter, cancellationToken);
        PdfRectangle region = default;
        bool culled = cull && TryGetRegion(device, width, height, out region);
        DisplayListReplay replay = culled
            ? list.BeginReplay(_backend, region, progress, cancellationToken)
            : list.BeginReplay(_backend, progress, cancellationToken);
        _backend.BeginPreparation(list, culled ? region : null);
        _progressive = replay;
        return new ProgressiveRender(this, replay, target);
    }

    private void Draw(DisplayList list, Bitmap target, in Matrix device, int width, int height, uint? background, AntiAliasing antiAliasing, bool cull, bool preview, double imageSamplesPerPixel, ColorFilter colorFilter, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        if (background is { } pixel)
        {
            Fill(target, width, height, pixel);
        }

        _backend.Begin(list.Document, target, device, width, height, preview, antiAliasing, imageSamplesPerPixel, colorFilter, cancellationToken);
        try
        {
            PdfRectangle region = default;
            bool culled = cull && TryGetRegion(device, width, height, out region);
            if (progress is null && !cancellationToken.CanBeCanceled)
            {
                if (culled)
                {
                    list.Replay(_backend, region);
                }
                else
                {
                    list.Replay(_backend);
                }
            }
            else if (culled)
            {
                // A cancellable or reported replay of a region: one slice without a deadline.
                ProgressiveReplay(list.BeginReplay(_backend, region, progress, cancellationToken));
            }
            else
            {
                list.Replay(_backend, progress, cancellationToken);
            }

            _backend.FinishPreview();
            _backend.FinishColorFilter();
        }
        finally
        {
            _backend.End();
        }
    }

    /// <summary>Runs a replay to its end in one slice.</summary>
    private static void ProgressiveReplay(DisplayListReplay replay) => replay.Continue(Timeout.InfiniteTimeSpan);

    /// <summary>Reports a part of a render's progress: <c>offset + value × scale</c>.</summary>
    private sealed class ScaledProgress(IProgress<double> target, double offset, double scale) : IProgress<double>
    {
        public void Report(double value) => target.Report(offset + (value * scale));
    }

    /// <summary>
    /// Returns the part of default user space that can change the pixels of a <paramref name="width"/> × <paramref name="height"/>
    /// bitmap under <paramref name="device"/>: the bitmap widened by <see cref="RegionMargin"/> pixels, mapped back. False when the
    /// transform has no inverse.
    /// </summary>
    private static bool TryGetRegion(in Matrix device, int width, int height, out PdfRectangle region)
    {
        region = default;
        if (!device.TryInvert(out Matrix inverse))
        {
            return false;
        }

        PathPoint a = inverse.Transform(-RegionMargin, -RegionMargin);
        PathPoint b = inverse.Transform(width + RegionMargin, -RegionMargin);
        PathPoint c = inverse.Transform(width + RegionMargin, height + RegionMargin);
        PathPoint d = inverse.Transform(-RegionMargin, height + RegionMargin);
        double left = Math.Min(Math.Min(a.X, b.X), Math.Min(c.X, d.X));
        double bottom = Math.Min(Math.Min(a.Y, b.Y), Math.Min(c.Y, d.Y));
        double right = Math.Max(Math.Max(a.X, b.X), Math.Max(c.X, d.X));
        double top = Math.Max(Math.Max(a.Y, b.Y), Math.Max(c.Y, d.Y));
        if (!(double.IsFinite(left) && double.IsFinite(bottom) && double.IsFinite(right) && double.IsFinite(top)))
        {
            return false;
        }

        region = new PdfRectangle(left, bottom, right, top);
        return true;
    }

    /// <summary>The backend the rasterizer replays display lists through: graphics state, path mapping and colour.</summary>
    private sealed partial class Backend : IRenderingBackend, IDisposable
    {
        /// <summary>The largest flattening error, in device pixels.</summary>
        private const double Tolerance = 0.1;

        /// <summary>The most line segments one curve is flattened into.</summary>
        private const int MaxCurveSegments = 1000;

        /// <summary>How far a device coordinate may stray past a pixel boundary by rounding and still count as on it.</summary>
        private const double PixelResidue = 1e-9;

        /// <summary>Device coordinates are kept within ±2^40 pixels so that the clipping arithmetic stays finite.</summary>
        private const double CoordinateLimit = 1099511627776.0;

        private readonly ScanlineRasterizer _scan = new();
        private readonly Stroker _stroker;
        private readonly RenderWork _ownWork = new();
        private RenderWork _work;
        private readonly PathCuller _culler = new();
        private readonly RasterClip _clip = new();
        private Matrix[] _stack = new Matrix[16];
        private int _depth;
        private Matrix _device;
        private Matrix _ctm;
        private Matrix _toDevice;
        private PdfDocument? _document;
        private Bitmap? _target;
        private int _width;
        private int _height;

        private PdfColorSpace? _space;
        private ColorConversion _conversion;
        private PdfDefaultColorSpaces? _defaults;
        private PdfColorConverter? _converter;

        public Backend()
        {
            _stroker = new Stroker(_scan);
            _work = _ownWork;
            UseWork(_ownWork);
        }

        /// <summary>Gets the work budget of the render this backend takes part in.</summary>
        public RenderWork Work => _work;

        /// <summary>Gets the culler of this backend's paths.</summary>
        public PathCuller Culler => _culler;

        /// <summary>Gets the stroker of this backend's paths.</summary>
        public Stroker Stroker => _stroker;

        /// <summary>Gets the number of edges the scan converter of this backend was given.</summary>
        public long EdgesScanned => _scan.EdgesAdded;

        /// <summary>Gets the number of cells and pieces the scan converter of this backend kept for its sweeps.</summary>
        public long PiecesScanned => _scan.PiecesKept;

        public void Begin(PdfDocument document, Bitmap target, in Matrix device, int width, int height, bool preview, AntiAliasing antiAliasing = AntiAliasing.All, double imageSamplesPerPixel = 0, ColorFilter colorFilter = ColorFilter.None, CancellationToken cancellationToken = default)
        {
            SetAntiAliasing(antiAliasing);
            _ownWork.Reset(width, height);
            UseWork(_ownWork);
            BeginGlyphs(document);
            BeginColorFilter(preview ? ColorFilter.None : colorFilter, width, height);
            _imageSamplesPerPixel = preview ? 0 : imageSamplesPerPixel;
            _cancellationToken = cancellationToken;
            _document = document;
            _target = target;
            _device = device;
            _ctm = Matrix.Identity;
            _toDevice = device;
            _depth = 0;
            _width = width;
            _height = height;
            _clip.Reset(width, height);
            _scan.Clip = _clip;
            ResetCompositing();
            BeginAnnotations();
            BeginPreview(preview);
            BeginPatches();
            BeginGroups();
            BeginSoftMasks(width, height);
        }

        public void End()
        {
            _clip.Release();
            _document = null;
            _target = null;
            _space = null;
            _defaults = null;
            _converter = null;
            EndImages();
            EndShadings();
            EndMeshes();
            EndPreview();
            EndGroups();
            EndSoftMasks();
            EndColorFilter();
        }

        public void SaveState()
        {
            if (_depth == _stack.Length)
            {
                Array.Resize(ref _stack, _stack.Length * 2);
            }

            _stack[_depth++] = _ctm;
            _clip.Save();
            SaveCompositing();
            SaveSoftMask();
        }

        public void RestoreState()
        {
            if (_depth > 0)
            {
                SetTransform(in _stack[--_depth]);
            }

            _clip.Restore();
            RestoreCompositing();
            RestoreSoftMask();
        }

        public void SetTransform(in Matrix transform)
        {
            _ctm = transform;
            _toDevice = transform * _device;
        }

        /// <summary>The kinds of painting this render anti-aliases; a tiling pattern's cell renders with the same.</summary>
        private AntiAliasing _antiAliasing = AntiAliasing.All;

        /// <summary>The coverage rule of paths, the one the scan converter holds between the paints of other kinds.</summary>
        private CoverageRule _pathRule;

        /// <summary>The coverage rule of glyphs.</summary>
        private CoverageRule _textRule;

        /// <summary>The coverage rule of image outlines, and whether reduced images average the samples under a pixel.</summary>
        private CoverageRule _imageRule;

        /// <summary>Chooses the coverage rule of each kind of paint (ISO 32000-2 §10.7.4; see <see cref="AntiAliasing"/>).</summary>
        private void SetAntiAliasing(AntiAliasing antiAliasing)
        {
            _antiAliasing = antiAliasing;
            _pathRule = (antiAliasing & AntiAliasing.Paths) != 0 ? CoverageRule.Exact : CoverageRule.AnyArea;
            _textRule = (antiAliasing & AntiAliasing.Text) != 0 ? CoverageRule.Exact : CoverageRule.AnyArea;
            _imageRule = (antiAliasing & AntiAliasing.Images) != 0 ? CoverageRule.Exact : CoverageRule.PixelCentre;
            _scan.Rule = _pathRule;
        }

        public void FillPath(PathView path, FillRule rule, in DisplayColor color)
        {
            PdfColorConverter converter = Converter(color);
            if (converter.PaintsNothing || path.IsEmpty || _clip.IsEmpty || _fillCompositor.PaintsNothing)
            {
                return;
            }

            uint pixel = 0;
            if (_previewing)
            {
                PrepareInk(color, _deviceParameters.FillOverprint, _fillInk);
            }
            else
            {
                Span<float> rgb = stackalloc float[4];
                converter.Convert(color.Components, rgb);
                pixel = Pack(rgb);
            }

            _scan.Reset(_width, _height);
            AddCulledPath(path);
            PaintSolid(rule, pixel, _fillCompositor, _fillInk);
        }

        public void StrokePath(PathView path, in StrokeStyle style, in DisplayColor color)
        {
            PdfColorConverter converter = Converter(color);
            if (converter.PaintsNothing || path.IsEmpty || _clip.IsEmpty || _strokeCompositor.PaintsNothing)
            {
                return;
            }

            uint pixel = 0;
            if (_previewing)
            {
                PrepareInk(color, _deviceParameters.StrokeOverprint, _strokeInk);
            }
            else
            {
                Span<float> rgb = stackalloc float[4];
                converter.Convert(color.Components, rgb);
                pixel = Pack(rgb);
            }

            _scan.Reset(_width, _height);
            StrokeCulled(path, style);
            UseShape(stroke: true);
            PaintSolid(FillRule.NonZero, pixel, _strokeCompositor, _strokeInk);
            UseShape(stroke: false);
        }

        /// <summary>
        /// Intersects the clip with the path (ISO 32000-2 §8.5.4): a rectangle that stays aligned with the pixel axes only narrows the
        /// clip rectangle; any other path is scan converted like a fill (§8.5.3.3) into the clip's coverage mask.
        /// </summary>
        public void IntersectClip(PathView path, FillRule rule)
        {
            if (_clip.IsEmpty)
            {
                return;
            }

            if (TryMapRectangle(path, out double left, out double top, out double right, out double bottom))
            {
                if (_pathRule != CoverageRule.Exact)
                {
                    // Whole pixels: every pixel the rectangle reaches into (§10.7.4: the clip is the pixels a fill would paint).
                    // A rectangle of no width or height is the line of pixels it lies in, as a fill of it paints (NOTE 1).
                    (double thinLeft, double thinTop) = (left == right ? Math.Floor(left) : double.NaN, top == bottom ? Math.Floor(top) : double.NaN);
                    (left, top, right, bottom) = (Math.Floor(left + PixelResidue), Math.Floor(top + PixelResidue), Math.Ceiling(right - PixelResidue), Math.Ceiling(bottom - PixelResidue));
                    if (!double.IsNaN(thinLeft))
                    {
                        (left, right) = (thinLeft, thinLeft + 1);
                    }

                    if (!double.IsNaN(thinTop))
                    {
                        (top, bottom) = (thinTop, thinTop + 1);
                    }
                }

                _clip.IntersectRectangle(left, top, right, bottom);
                return;
            }

            _scan.Reset(_width, _height);
            AddPath(_culler.Clip(path, _toDevice, 0, 0, _scan.Width, _scan.Height));
            _clip.IntersectPath(_scan, rule);
        }

        public void Dispose()
        {
            _scan.Dispose();
            _clip.Dispose();
            DisposeGlyphs();
            DisposeImages();
            DisposeGroups();
            DisposeTiling();
            DisposeSoftMasks();
            DisposeMeshes();
            DisposePreview();
            DisposeColorFilter();
        }

        /// <summary>
        /// Whether <paramref name="path"/> is one rectangle (four points, as <c>re</c> makes it, optionally back to its start and
        /// closed) whose sides map to device lines along the pixel axes, and its device bounds if so. Its inside is the same under
        /// either fill rule. A rectangle of a single point is a degenerate subpath, which is left to the general case.
        /// </summary>
        private bool TryMapRectangle(PathView path, out double left, out double top, out double right, out double bottom)
        {
            left = top = right = bottom = 0;
            ReadOnlySpan<PathVerb> verbs = path.Verbs;
            ReadOnlySpan<PathPoint> points = path.Points;
            int segments = verbs.Length > 0 && verbs[^1] == PathVerb.Close ? verbs.Length - 1 : verbs.Length;
            if (segments is not (4 or 5) || verbs[0] != PathVerb.MoveTo || points.Length != segments)
            {
                return false;
            }

            for (int index = 1; index < segments; index++)
            {
                if (verbs[index] != PathVerb.LineTo)
                {
                    return false;
                }
            }

            if (segments == 5 && points[4] != points[0])
            {
                return false;
            }

            Device a = Map(points[0]);
            Device b = Map(points[1]);
            Device c = Map(points[2]);
            Device d = Map(points[3]);
            bool horizontalFirst = a.Y == b.Y && b.X == c.X && c.Y == d.Y && d.X == a.X;
            bool verticalFirst = a.X == b.X && b.Y == c.Y && c.X == d.X && d.Y == a.Y;
            if (!(horizontalFirst || verticalFirst) || !double.IsFinite(a.X + a.Y + c.X + c.Y) || (a == b && b == c))
            {
                return false;
            }

            left = Math.Min(a.X, c.X);
            right = Math.Max(a.X, c.X);
            top = Math.Min(a.Y, c.Y);
            bottom = Math.Max(a.Y, c.Y);
            return true;
        }

        /// <summary>Packs a colour <see cref="Converter"/> converted as the opaque pixel the current target stores (RGB, or a group's gray or CMYK plane).</summary>
        private uint Pack(ReadOnlySpan<float> components) => _pixelModel.Pack(components);

        private PdfColorConverter Converter(in DisplayColor color)
        {
            ColorConversion conversion = _pixelModel.Convert(color.Conversion);
            if (_converter is null || !ReferenceEquals(_space, color.ColorSpace) || !ReferenceEquals(_defaults, color.DefaultColorSpaces) || _conversion != conversion)
            {
                _space = color.ColorSpace;
                _defaults = color.DefaultColorSpaces;
                _conversion = conversion;
                _converter = _document!.GetColorConverter(color.ColorSpace, conversion, color.DefaultColorSpaces);
            }

            return _converter;
        }

        /// <summary>
        /// Adds the subpaths of <paramref name="path"/> that can reach the bitmap to the scan converter (<see cref="PathCuller.Fill"/>:
        /// one wholly outside adds no winding inside it), applying the filling rules of §8.5.3.3.1.
        /// </summary>
        private void AddCulledPath(PathView path) => AddPath(_culler.Fill(path, _toDevice, 0, 0, _scan.Width, _scan.Height));

        /// <summary>
        /// Outlines the pieces of the stroke of <paramref name="path"/> that can reach the bitmap into the scan converter
        /// (<see cref="PathCuller.Stroke"/>: subpaths and runs of segments whose outline lies wholly outside are left out).
        /// </summary>
        private void StrokeCulled(PathView path, in StrokeStyle style)
        {
            if (!CoverageSpent())
            {
                _stroker.Stroke(_culler.Stroke(path, style, _toDevice, 0, 0, _scan.Width, _scan.Height), style, _toDevice);
                NoteFlattening();
            }
        }

        /// <summary>
        /// Makes this backend count its work against <paramref name="work"/>: a backend rendering a group, soft mask, tiling cell or
        /// overprint preview for another shares that render's budget. <see cref="Begin"/> starts the backend's own.
        /// </summary>
        /// <param name="work">The budget.</param>
        public void UseWork(RenderWork work)
        {
            _work = work;
            _scan.Work = work;
            _stroker.Work = work;
        }

        /// <summary>
        /// Whether the render has swept as many cells as its budget allows, so that the shape about to be scan converted
        /// is left empty: a fill, stroke or glyph paints nothing and a clip path clips everything. The first time, records
        /// <see cref="CoverageBudgetExceededCode"/> on the document.
        /// </summary>
        private bool CoverageSpent() => _work.CellsSpent && ReportCoverageSpent();

        /// <summary>The cold half of <see cref="CoverageSpent"/>: records the diagnostic the first time, and returns true.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool ReportCoverageSpent()
        {
            if (_work.ClaimCellsReport())
            {
                _document?.ReportDiagnostic(CoverageBudgetExceeded);
            }

            return true;
        }

        /// <summary>Records <see cref="FlatteningBudgetExceededCode"/> on the document once the render's flattened points pass their budget.</summary>
        private void NoteFlattening()
        {
            if (_work.PointsSpent)
            {
                ReportFlattening();
            }
        }

        /// <summary>The cold half of <see cref="NoteFlattening"/>.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private void ReportFlattening()
        {
            if (_work.ClaimPointsReport())
            {
                _document?.ReportDiagnostic(FlatteningBudgetExceeded);
            }
        }

        /// <summary>Adds every subpath of <paramref name="path"/> to the scan converter, applying the filling rules of §8.5.3.3.1.</summary>
        /// <param name="path">The path, mapped to the device by the current transform.</param>
        /// <param name="degenerateDots">Whether a degenerate subpath paints the pixel under it (path objects do; glyph outlines do not).</param>
        private void AddPath(PathView path, bool degenerateDots = true)
        {
            if (CoverageSpent())
            {
                return;
            }

            AddSubpaths(path, degenerateDots);
            NoteFlattening();
        }

        /// <summary>
        /// The body of <see cref="AddPath"/>, compiled on its own so the budget checks around it do not change the code
        /// of its loop: with them inlined, soft mask replay ran up to twice as slow on Intel Xeon in PR #993's bench gate.
        /// </summary>
        /// <param name="path">The path, mapped to the device by the current transform.</param>
        /// <param name="degenerateDots">Whether a degenerate subpath paints the pixel under it.</param>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private void AddSubpaths(PathView path, bool degenerateDots)
        {
            ReadOnlySpan<PathVerb> verbs = path.Verbs;
            ReadOnlySpan<PathPoint> points = path.Points;
            var subpath = default(Subpath);

            // Without anti-aliasing a subpath that encloses no area still paints the pixels it passes through (§10.7.4 NOTE 1).
            bool flat = degenerateDots && _scan.Rule == CoverageRule.AnyArea;
            int p = 0;
            foreach (PathVerb verb in verbs)
            {
                switch (verb)
                {
                    case PathVerb.MoveTo:
                        Finish(ref subpath, degenerateDots);
                        subpath = new Subpath(points[p], Map(points[p]), flat);
                        p++;
                        break;
                    case PathVerb.LineTo:
                        Line(ref subpath, points[p]);
                        p++;
                        break;
                    case PathVerb.QuadTo:
                        Quad(ref subpath, points[p], points[p + 1]);
                        p += 2;
                        break;
                    case PathVerb.CubicTo:
                        Cubic(ref subpath, points[p], points[p + 1], points[p + 2]);
                        p += 3;
                        break;
                    case PathVerb.Close:
                        subpath.HasSegments |= subpath.IsOpen;
                        Close(ref subpath);
                        break;
                }
            }

            Finish(ref subpath, degenerateDots);
        }

        /// <summary>
        /// Ends a subpath: closes it if open, gives a degenerate one the pixel under its point (§8.5.3.3.1) and, without
        /// anti-aliasing, one that encloses no area the pixels it passes through (§10.7.4 NOTE 1).
        /// </summary>
        private void Finish(ref Subpath subpath, bool degenerateDots)
        {
            if (!subpath.IsOpen)
            {
                return;
            }

            Close(ref subpath);
            if (degenerateDots && subpath.HasSegments && subpath.IsDegenerate)
            {
                _scan.AddPixel(subpath.Start.X, subpath.Start.Y);
            }
            else if (subpath.IsFlat && subpath.HasSegments)
            {
                // Every point is on one line, so the subpath is the segment between its two extreme points.
                _scan.AddTouchedLine(subpath.Least.X, subpath.Least.Y, subpath.Most.X, subpath.Most.Y);
            }

            subpath.IsOpen = false;
        }

        private void Close(ref Subpath subpath)
        {
            if (subpath.Current != subpath.Start)
            {
                _scan.AddLine(subpath.Current.X, subpath.Current.Y, subpath.Start.X, subpath.Start.Y);
                subpath.Current = subpath.Start;
            }
        }

        private void Line(ref Subpath subpath, PathPoint to)
        {
            subpath.Touch(to);
            Device end = Map(to);
            _scan.AddLine(subpath.Current.X, subpath.Current.Y, end.X, end.Y);
            subpath.Current = end;
            subpath.Reach(end);
        }

        private void Quad(ref Subpath subpath, PathPoint control, PathPoint to)
        {
            subpath.Touch(control);
            subpath.Touch(to);
            Device p0 = subpath.Current;
            Device p1 = Map(control);
            Device p2 = Map(to);
            double d = Length(p0.X - (2 * p1.X) + p2.X, p0.Y - (2 * p1.Y) + p2.Y);
            int n = Outside(p0, p1, p2, p2) ? 1 : Segments(d / (4 * Tolerance));
            _work.AddPoints(n);
            Device previous = p0;
            for (int i = 1; i <= n; i++)
            {
                double t = (double)i / n;
                double u = 1 - t;
                var point = i == n ? p2 : new Device(
                    (u * u * p0.X) + (2 * u * t * p1.X) + (t * t * p2.X),
                    (u * u * p0.Y) + (2 * u * t * p1.Y) + (t * t * p2.Y));
                _scan.AddLine(previous.X, previous.Y, point.X, point.Y);
                subpath.Reach(point);
                previous = point;
            }

            subpath.Current = p2;
        }

        private void Cubic(ref Subpath subpath, PathPoint control1, PathPoint control2, PathPoint to)
        {
            subpath.Touch(control1);
            subpath.Touch(control2);
            subpath.Touch(to);
            Device p0 = subpath.Current;
            Device p1 = Map(control1);
            Device p2 = Map(control2);
            Device p3 = Map(to);

            // Uniform subdivision: the chord error over a step h is at most h²/8 · max|B''| ≤ h²/8 · 6d, so n steps keep it within
            // the tolerance when n ≥ sqrt(3d / (4 · tolerance)).
            double d = Math.Max(
                Length(p0.X - (2 * p1.X) + p2.X, p0.Y - (2 * p1.Y) + p2.Y),
                Length(p1.X - (2 * p2.X) + p3.X, p1.Y - (2 * p2.Y) + p3.Y));
            int n = Outside(p0, p1, p2, p3) ? 1 : Segments(3 * d / (4 * Tolerance));
            _work.AddPoints(n);
            Device previous = p0;
            for (int i = 1; i <= n; i++)
            {
                double t = (double)i / n;
                double u = 1 - t;
                double a = u * u * u;
                double b = 3 * u * u * t;
                double c = 3 * u * t * t;
                double e = t * t * t;
                var point = i == n ? p3 : new Device(
                    (a * p0.X) + (b * p1.X) + (c * p2.X) + (e * p3.X),
                    (a * p0.Y) + (b * p1.Y) + (c * p2.Y) + (e * p3.Y));
                _scan.AddLine(previous.X, previous.Y, point.X, point.Y);
                subpath.Reach(point);
                previous = point;
            }

            subpath.Current = p3;
        }

        /// <summary>The segments a curve is flattened into: enough for the tolerance, at most <see cref="MaxCurveSegments"/>, or <see cref="RenderWork.DegradedSegments"/> once the render's points are spent.</summary>
        private int Segments(double squared)
        {
            int limit = _work.SegmentLimit(MaxCurveSegments);
            return double.IsFinite(squared) ? (int)Math.Clamp(Math.Ceiling(Math.Sqrt(squared)), 1, limit) : limit;
        }

        private static double Length(double x, double y) => Math.Sqrt((x * x) + (y * y));

        /// <summary>
        /// Whether a curve's control polygon lies wholly above, below, left or right of the bitmap. Such a curve changes no pixel's
        /// coverage differently from its chord: above and below show nothing, right affects nothing, and left adds the same cover to
        /// every row it spans as the chord does (only the endpoints' rows matter for the winding to their right).
        /// </summary>
        private bool Outside(Device p0, Device p1, Device p2, Device p3) =>
            (p0.X <= 0 && p1.X <= 0 && p2.X <= 0 && p3.X <= 0)
            || (p0.X >= _width && p1.X >= _width && p2.X >= _width && p3.X >= _width)
            || (p0.Y <= 0 && p1.Y <= 0 && p2.Y <= 0 && p3.Y <= 0)
            || (p0.Y >= _height && p1.Y >= _height && p2.Y >= _height && p3.Y >= _height);

        private Device Map(PathPoint point)
        {
            Matrix m = _toDevice;
            double x = (m.A * point.X) + (m.C * point.Y) + m.E;
            double y = (m.B * point.X) + (m.D * point.Y) + m.F;
            return new Device(Math.Clamp(x, -CoordinateLimit, CoordinateLimit), Math.Clamp(y, -CoordinateLimit, CoordinateLimit));
        }
    }

    /// <summary>A point in device pixels.</summary>
    private readonly record struct Device(double X, double Y);

    /// <summary>
    /// The subpath being added: where it started and is now, whether every point so far is its first point, and, when asked to
    /// track it, whether every point so far lies on one line and how far along it the subpath reaches.
    /// </summary>
    private struct Subpath
    {
        /// <summary>The largest sine of the angle between two directions from the first point that still counts as one line.</summary>
        private const double FlatTolerance = 1e-12;

        private PathPoint _second;
        private bool _hasSecond;

        public Subpath(PathPoint first, Device start, bool trackFlat)
        {
            First = first;
            Start = start;
            Current = start;
            IsOpen = true;
            IsDegenerate = true;
            IsFlat = trackFlat;
            Least = start;
            Most = start;
        }

        public PathPoint First { get; }

        public Device Start { get; }

        public Device Current { get; set; }

        public bool IsOpen { get; set; }

        public bool HasSegments { get; set; }

        public bool IsDegenerate { get; private set; }

        /// <summary>
        /// Gets a value indicating whether the subpath is tracked and every point so far (control points included: a curve lies
        /// within its control polygon) is on one line through its first point, so it encloses no area (§10.7.4 NOTE 1).
        /// </summary>
        public bool IsFlat { get; private set; }

        /// <summary>Gets the device point of a flat subpath that comes first by x, then y: one end of the segment it covers.</summary>
        public Device Least { get; private set; }

        /// <summary>Gets the device point of a flat subpath that comes last by x, then y: the other end of the segment it covers.</summary>
        public Device Most { get; private set; }

        /// <summary>
        /// Records a point of a segment: the subpath has a segment, is degenerate only while every point is its first, and is flat
        /// only while every point is on the line through its first two distinct points (decided in user space, where a rectangle of
        /// no width has exactly equal coordinates whatever the transform).
        /// </summary>
        public void Touch(PathPoint point)
        {
            HasSegments = true;
            IsDegenerate &= point == First;
            if (!IsFlat || point == First)
            {
                return;
            }

            if (!_hasSecond)
            {
                _second = point;
                _hasSecond = true;
                return;
            }

            double ax = _second.X - First.X;
            double ay = _second.Y - First.Y;
            double bx = point.X - First.X;
            double by = point.Y - First.Y;
            double cross = Math.Abs((ax * by) - (ay * bx));
            IsFlat = cross <= FlatTolerance * Math.Sqrt(((ax * ax) + (ay * ay)) * ((bx * bx) + (by * by)));
        }

        /// <summary>Records a device point the outline of a flat subpath reaches.</summary>
        public void Reach(Device point)
        {
            if (!IsFlat)
            {
                return;
            }

            if (point.X < Least.X || (point.X == Least.X && point.Y < Least.Y))
            {
                Least = point;
            }

            if (point.X > Most.X || (point.X == Most.X && point.Y > Most.Y))
            {
                Most = point;
            }
        }
    }
}
