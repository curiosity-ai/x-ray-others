using XRay.Pdf.Graphics;

namespace XRay.Pdf.Rendering;

/// <summary>Direct access to the rasterizer's backend, for vector backends that rasterize single operations they cannot express.</summary>
public sealed partial class SoftwareRasterizer
{
    /// <summary>
    /// Starts drawing into <paramref name="target"/> through the rasterizer's own <see cref="IRenderingBackend"/>: the caller hands it
    /// individual operations (after a <see cref="IRenderingBackend.SetTransform"/> and <see cref="IRenderingBackend.SetCompositing"/>
    /// of its own state), then calls <see cref="EndDirect"/>.
    /// </summary>
    /// <param name="document">The document whose colour management converts the operations' colours.</param>
    /// <param name="target">The bitmap; drawing is clipped to it.</param>
    /// <param name="deviceTransform">The transform from default user space to the bitmap's pixels.</param>
    /// <returns>The backend, valid until <see cref="EndDirect"/>.</returns>
    internal IRenderingBackend BeginDirect(PdfDocument document, Bitmap target, in Matrix deviceTransform)
    {
        ThrowIfBusy();
        _backend.GlyphPositioning = GlyphPositioning;
        _backend.Begin(document, target, deviceTransform, target.Width, target.Height, preview: false, AntiAliasing.All);
        return _backend;
    }

    /// <summary>Ends what <see cref="BeginDirect"/> started.</summary>
    internal void EndDirect()
    {
        _backend.EndPreparation();
        _backend.End();
    }
}
