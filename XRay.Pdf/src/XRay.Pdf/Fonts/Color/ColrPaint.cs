using XRay.Pdf.Graphics;

namespace XRay.Pdf.Fonts.Color;

/// <summary>
/// One node of a color glyph's paint graph, decoded from a <c>COLR</c> table: version 0 layers become <see cref="ColrLayersPaint"/>
/// of <see cref="ColrGlyphPaint"/> over <see cref="ColrSolidPaint"/>; version 1 paint tables map one to one, every transform format
/// normalized to a matrix and every variable format read at the default instance.
/// </summary>
/// <remarks>OpenType specification, "COLR — Color Table", version 0 and version 1 paint formats 1 to 32.</remarks>
internal abstract record ColrPaint;

/// <summary>Layers painted in order, each composited source-over on the ones before (<c>PaintColrLayers</c>, or a version 0 base glyph).</summary>
/// <param name="Layers">The layers, bottom first.</param>
internal sealed record ColrLayersPaint(ColrPaint[] Layers) : ColrPaint;

/// <summary>A solid color (<c>PaintSolid</c>, <c>PaintVarSolid</c>, or a version 0 layer's color).</summary>
/// <param name="PaletteIndex">The CPAL entry, or <see cref="ColrTable.Foreground"/> for the text's fill color.</param>
/// <param name="Alpha">The alpha the palette color's own is multiplied by, 0 to 1.</param>
internal sealed record ColrSolidPaint(int PaletteIndex, double Alpha) : ColrPaint;

/// <summary>A linear gradient (<c>PaintLinearGradient</c>): p0 and p1 set the color line, p2 its rotation.</summary>
/// <param name="Line">The color line.</param>
/// <param name="P0">Where offset 0 lies.</param>
/// <param name="P1">Where offset 1 lies before the rotation.</param>
/// <param name="P2">The rotation point: the gradient's lines of equal color run parallel to p0 to p2.</param>
internal sealed record ColrLinearGradientPaint(ColrColorLine Line, PathPoint P0, PathPoint P1, PathPoint P2) : ColrPaint;

/// <summary>A two-circle radial gradient (<c>PaintRadialGradient</c>).</summary>
/// <param name="Line">The color line.</param>
/// <param name="Center0">The centre of the circle at offset 0.</param>
/// <param name="Radius0">Its radius.</param>
/// <param name="Center1">The centre of the circle at offset 1.</param>
/// <param name="Radius1">Its radius.</param>
internal sealed record ColrRadialGradientPaint(ColrColorLine Line, PathPoint Center0, double Radius0, PathPoint Center1, double Radius1) : ColrPaint;

/// <summary>A sweep (conic) gradient (<c>PaintSweepGradient</c>): angles in degrees, counter-clockwise from the x axis.</summary>
/// <param name="Line">The color line.</param>
/// <param name="Center">The centre.</param>
/// <param name="StartAngle">The angle at offset 0.</param>
/// <param name="EndAngle">The angle at offset 1.</param>
internal sealed record ColrSweepGradientPaint(ColrColorLine Line, PathPoint Center, double StartAngle, double EndAngle) : ColrPaint;

/// <summary>A paint clipped to a glyph's outline (<c>PaintGlyph</c>).</summary>
/// <param name="GlyphId">The glyph whose outline clips.</param>
/// <param name="Paint">What fills it.</param>
internal sealed record ColrGlyphPaint(int GlyphId, ColrPaint Paint) : ColrPaint;

/// <summary>A paint drawn in a transformed space (<c>PaintTransform</c>, translate, scale, rotate and skew formats 12 to 31).</summary>
/// <param name="Matrix">The transform, from the paint's space to the enclosing one.</param>
/// <param name="Paint">The transformed paint.</param>
internal sealed record ColrTransformPaint(Matrix Matrix, ColrPaint Paint) : ColrPaint;

/// <summary>Two paints composited (<c>PaintComposite</c>).</summary>
/// <param name="Source">The source.</param>
/// <param name="Mode">The composite mode (OpenType <c>CompositeMode</c>, 0 to 27).</param>
/// <param name="Backdrop">The backdrop.</param>
internal sealed record ColrCompositePaint(ColrPaint Source, int Mode, ColrPaint Backdrop) : ColrPaint;

/// <summary>A gradient's color line (<c>ColorLine</c>, <c>VarColorLine</c>).</summary>
/// <param name="Extend">0 pad, 1 repeat, 2 reflect (another value reads as pad).</param>
/// <param name="Stops">The stops in table order (not necessarily sorted).</param>
internal sealed record ColrColorLine(int Extend, ColrColorStop[] Stops);

/// <summary>One stop of a color line.</summary>
/// <param name="Offset">Where on the line it lies.</param>
/// <param name="PaletteIndex">The CPAL entry, or <see cref="ColrTable.Foreground"/>.</param>
/// <param name="Alpha">The alpha the palette color's own is multiplied by.</param>
internal readonly record struct ColrColorStop(double Offset, int PaletteIndex, double Alpha);
