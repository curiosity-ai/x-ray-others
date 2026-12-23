using System.Text;
using XRay.Pdf.Graphics;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Rendering.Tests;

/// <summary>
/// Issue 617 upstream, security review R4: <see cref="ImageSource"/> keeps the image it converted last, so that an image painted again is not
/// converted again. A conversion that throws partway (a converter or ICC evaluation) has overwritten part of the pixels, so the
/// source forgets the previous image before it converts: the next paint of that image converts it again instead of reading the
/// partly overwritten pixels.
/// </summary>
public sealed class ImageSourceFailureTests
{
    [Fact]
    public void A_conversion_that_throws_partway_does_not_leave_the_previous_image_cached()
    {
        var management = new FailingColorManagement();
        using PdfDocument document = PdfDocument.Open(TwoImages(), new PdfOptions().UseColorManagement(management));
        var recorder = new ImageRecorder();
        document.Pages[0].CreateDisplayList().Replay(recorder);
        Assert.Equal(2, recorder.Images.Count);
        DisplayImage red = recorder.Images[0];
        DisplayImage cyan = recorder.Images[1];
        DisplayImageSamples redSamples = red.GetSamplesAt(0, TestContext.Current.CancellationToken)!.Value;
        DisplayImageSamples cyanSamples = cyan.GetSamplesAt(0, TestContext.Current.CancellationToken)!.Value;
        PdfColorConverter redConverter = document.GetColorConverter(red.ColorSpace);
        PdfColorConverter cyanConverter = document.GetColorConverter(cyan.ColorSpace);

        using var source = new ImageSource();
        source.Prepare(red, redSamples, null, redConverter);
        uint[] expected = source.Pixels.ToArray();

        // The CMYK image's first row converts, its second throws: the first row of the pixels now holds cyan.
        management.FailAfter = 1;
        Assert.Throws<InvalidOperationException>(() => source.Prepare(cyan, cyanSamples, null, cyanConverter));
        management.FailAfter = int.MaxValue;

        source.Prepare(red, redSamples, null, redConverter);
        Assert.Equal(expected, source.Pixels.ToArray());
    }

    /// <summary>A page that paints a 4 x 4 DeviceRGB image of red, then a 4 x 4 DeviceCMYK image of cyan.</summary>
    private static byte[] TwoImages()
    {
        string red = ImageObject("/DeviceRGB", 3, [0xFF, 0x00, 0x00]);
        string cyan = ImageObject("/DeviceCMYK", 4, [0xFF, 0x00, 0x00, 0x00]);
        byte[] content = Encoding.Latin1.GetBytes("q 100 0 0 100 100 100 cm /A Do Q q 100 0 0 100 300 100 cm /B Do Q");
        return ContentSamples.OnePage(content, "/XObject << /A 5 0 R /B 6 0 R >>", red, cyan);

        static string ImageObject(string space, int components, byte[] pixel)
        {
            var data = new StringBuilder();
            for (int i = 0; i < 16; i++)
            {
                foreach (byte b in pixel)
                {
                    data.Append((char)b);
                }
            }

            return $"<< /Type /XObject /Subtype /Image /Width 4 /Height 4 /ColorSpace {space} /BitsPerComponent 8 /Length {16 * components} >>\nstream\n{data}\nendstream";
        }
    }

    /// <summary>The managed color management, whose DeviceCMYK converter throws once it has converted <see cref="FailAfter"/> rows.</summary>
    private sealed class FailingColorManagement : IColorManagement
    {
        private int _calls;

        public int FailAfter { get; set; } = int.MaxValue;

        public IColorConverter CreateConverter(PdfColorSpace source, ColorConversion conversion)
        {
            IColorConverter inner = ManagedColorManagement.Default.CreateConverter(source, conversion);
            return source is PdfDeviceCmykColorSpace ? new Failing(this, inner) : inner;
        }

        private sealed class Failing(FailingColorManagement owner, IColorConverter inner) : IColorConverter
        {
            public int InputCount => inner.InputCount;

            public int OutputCount => inner.OutputCount;

            public void Convert(ReadOnlySpan<float> source, Span<float> destination, int count)
            {
                if (owner.FailAfter != int.MaxValue && owner._calls++ >= owner.FailAfter)
                {
                    throw new InvalidOperationException("The test converter fails.");
                }

                inner.Convert(source, destination, count);
            }
        }
    }

    private sealed class ImageRecorder : IRenderingBackend
    {
        public List<DisplayImage> Images { get; } = [];

        public void DrawImage(DisplayImage image, PdfDefaultColorSpaces defaultColorSpaces, ColorConversion conversion) => Images.Add(image);

        public void SaveState()
        {
        }

        public void RestoreState()
        {
        }

        public void SetTransform(in Matrix transform)
        {
        }

        public void FillPath(PathView path, FillRule rule, in DisplayColor color)
        {
        }

        public void StrokePath(PathView path, in StrokeStyle style, in DisplayColor color)
        {
        }

        public void IntersectClip(PathView path, FillRule rule)
        {
        }

        public void DrawGlyphs(in GlyphRun run)
        {
        }

        public void DrawShading(in DisplayShading shading)
        {
        }

        public void FillPathWithShading(PathView path, FillRule rule, in DisplayShading shading)
        {
        }

        public void StrokePathWithShading(PathView path, in StrokeStyle style, in DisplayShading shading)
        {
        }

        public void FillPathWithTilingPattern(PathView path, FillRule rule, in DisplayTilingPattern pattern)
        {
        }

        public void StrokePathWithTilingPattern(PathView path, in StrokeStyle style, in DisplayTilingPattern pattern)
        {
        }

        public void FillImageMask(DisplayImageMask mask, in DisplayColor color)
        {
        }

        public void SetCompositing(double strokeAlpha, double fillAlpha, BlendMode blendMode)
        {
        }

        public void SetSoftMask(in DisplaySoftMask mask)
        {
        }

        public void SetDeviceParameters(in DisplayDeviceParameters parameters)
        {
        }

        public void DrawGroup(in DisplayGroup group) => group.Replay(this);

        public void BeginAnnotation(in DisplayAnnotation annotation)
        {
        }

        public void EndAnnotation()
        {
        }
    }
}
