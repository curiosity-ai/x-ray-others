using XRay.Pdf.Graphics;

namespace XRay.Pdf.Rendering;

/// <summary>Constant alpha and blend mode (ISO 32000-2 §11.3, §11.6.3, §11.6.4.4): the compositors every paint goes through.</summary>
public sealed partial class SoftwareRasterizer
{
    /// <summary>The backend's compositing half.</summary>
    private sealed partial class Backend
    {
        // The compositors of strokes (CA) and of every other paint (ca), and the pairs saved by SaveState.
        private Compositor _fillCompositor;
        private Compositor _strokeCompositor;
        private Compositor[] _savedCompositors = new Compositor[32];
        private DisplayDeviceParameters[] _savedDeviceParameters = new DisplayDeviceParameters[16];
        private int _savedCompositorCount;

        // Whether the alpha constants are shape (AIS, §11.6.4.4), and the flags saved by SaveState.
        private bool _alphaIsShape;
        private bool[] _savedAlphaIsShape = new bool[16];

        /// <summary>Sets the alpha constants and blend mode of the paints that follow (§11.6.4.4, §11.6.3).</summary>
        /// <remarks>
        /// Every paint composites through <see cref="Compositor"/> in RGB, the rasterizer's blending colour space (§11.3.4): its
        /// coverage times the alpha constant is the source's shape and opacity, and the blend function combines it with the pixels
        /// already painted (§11.3.3, §11.3.6).
        /// </remarks>
        public void SetCompositing(double strokeAlpha, double fillAlpha, BlendMode blendMode)
        {
            bool knockout = CurrentLayer?.Knockout == true;
            _strokeCompositor = new Compositor(strokeAlpha, blendMode).WithKnockout(knockout);
            _fillCompositor = new Compositor(fillAlpha, blendMode).WithKnockout(knockout);
            UseShape(stroke: false);
        }

        /// <summary>Sets whether the alpha constants are shape or opacity (§11.6.4.4, AIS).</summary>
        /// <remarks>
        /// The two differ only where a group keeps shape apart from opacity (§11.3.7.2): a knockout group, which replaces by shape
        /// (§11.4.6), and a group whose shape its parent needs. There the open <see cref="GroupLayer"/> scales each paint's shape by
        /// the constant (<see cref="GroupLayer.ShapeAlpha"/>); everywhere else a paint's alpha is the same product.
        /// </remarks>
        public void SetAlphaIsShape(bool alphaIsShape)
        {
            _alphaIsShape = alphaIsShape;
            UseShape(stroke: false);
        }

        /// <summary>
        /// Tells the open group which constant shape the paints that follow have: the stroking alpha for a stroke, the nonstroking
        /// one otherwise, when alpha is shape; 1 when it is opacity. Strokes set theirs around the paint and set the other back.
        /// </summary>
        private void UseShape(bool stroke)
        {
            if (_scan.Hook is { } hook)
            {
                hook.ShapeAlpha = !_alphaIsShape ? 255 : stroke ? _strokeCompositor.Alpha : _fillCompositor.Alpha;
            }
        }

        private void SaveCompositing()
        {
            if (_savedCompositorCount + 2 > _savedCompositors.Length)
            {
                Array.Resize(ref _savedCompositors, _savedCompositors.Length * 2);
            }

            if (_savedCompositorCount / 2 == _savedDeviceParameters.Length)
            {
                Array.Resize(ref _savedDeviceParameters, _savedDeviceParameters.Length * 2);
            }

            if (_savedCompositorCount / 2 == _savedAlphaIsShape.Length)
            {
                Array.Resize(ref _savedAlphaIsShape, _savedAlphaIsShape.Length * 2);
            }

            _savedAlphaIsShape[_savedCompositorCount / 2] = _alphaIsShape;
            _savedDeviceParameters[_savedCompositorCount / 2] = _deviceParameters;
            _savedCompositors[_savedCompositorCount++] = _fillCompositor;
            _savedCompositors[_savedCompositorCount++] = _strokeCompositor;
        }

        private void RestoreCompositing()
        {
            if (_savedCompositorCount >= 2)
            {
                _strokeCompositor = _savedCompositors[--_savedCompositorCount];
                _fillCompositor = _savedCompositors[--_savedCompositorCount];
                _deviceParameters = _savedDeviceParameters[_savedCompositorCount / 2];
                _alphaIsShape = _savedAlphaIsShape[_savedCompositorCount / 2];
                UseShape(stroke: false);
            }
        }

        private void ResetCompositing()
        {
            _fillCompositor = default;
            _strokeCompositor = default;
            _deviceParameters = default;
            _alphaIsShape = false;
            _savedCompositorCount = 0;
            Array.Clear(_savedDeviceParameters);
        }
    }
}
