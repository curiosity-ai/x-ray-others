using XRay.Pdf.Graphics;
using XRay.Pdf.Graphics.Colors;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Recoloring;

/// <summary>
/// The device color model a document is converted to, and the conversion that takes colors there: the same converters rendering
/// uses (<see cref="PdfDocument.GetColorConverter(PdfColorSpace, ColorConversion, PdfDefaultColorSpaces?)"/>), so the document's
/// <see cref="IColorManagement"/> decides, with the options' intent and black point compensation.
/// </summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §8.6.5.8, §8.6.5.9 and §10.3. RGB and CMYK targets convert directly. A gray target converts to RGB first, as
/// rendering does, and takes the luma Y = 0.30 R + 0.59 G + 0.11 B (§10.4.2.2), so a converted page looks like the original seen
/// through the grayscale filter of <c>XRay.Pdf.Rendering</c>; on 8-bit samples the luma is (77 R + 151 G + 28 B + 128) / 256,
/// that filter's own arithmetic.
/// </para>
/// </remarks>
internal sealed class ColorTarget
{
    private readonly PdfDocument _document;
    private readonly ColorConversion _conversion;

    public ColorTarget(PdfDocument document, DeviceColorModel model, PdfColorConversionOptions options)
    {
        _document = document;
        Model = model;
        _conversion = new ColorConversion
        {
            Target = model == DeviceColorModel.Gray ? DeviceColorModel.Rgb : model,
            Intent = options.Intent,
            BlackPointCompensation = options.BlackPointCompensation ? BlackPointCompensation.On : BlackPointCompensation.Off,
        };
        (Components, Space, Name, Family, FillOperator, StrokeOperator, Abbreviation) = model switch
        {
            DeviceColorModel.Gray => (1, (PdfColorSpace)PdfDeviceGrayColorSpace.Instance, ColorSpaceNames.DeviceGray, PdfColorSpaceFamily.DeviceGray, "g"u8.ToArray(), "G"u8.ToArray(), ColorSpaceNames.G),
            DeviceColorModel.Cmyk => (4, PdfDeviceCmykColorSpace.Instance, ColorSpaceNames.DeviceCmyk, PdfColorSpaceFamily.DeviceCmyk, "k"u8.ToArray(), "K"u8.ToArray(), ColorSpaceNames.Cmyk),
            _ => (3, PdfDeviceRgbColorSpace.Instance, ColorSpaceNames.DeviceRgb, PdfColorSpaceFamily.DeviceRgb, "rg"u8.ToArray(), "RG"u8.ToArray(), ColorSpaceNames.Rgb),
        };
    }

    /// <summary>Gets the target model.</summary>
    public DeviceColorModel Model { get; }

    /// <summary>Gets the number of components of a target color: 1, 3 or 4.</summary>
    public int Components { get; }

    /// <summary>Gets the target device space.</summary>
    public PdfColorSpace Space { get; }

    /// <summary>Gets the target device space's name: DeviceGray, DeviceRGB or DeviceCMYK.</summary>
    public CosName Name { get; }

    /// <summary>Gets the abbreviation of the target space in an inline image: G, RGB or CMYK (Table 92).</summary>
    public CosName Abbreviation { get; }

    /// <summary>Gets the target device space's family.</summary>
    public PdfColorSpaceFamily Family { get; }

    /// <summary>Gets the operator that sets a nonstroking color in the target space: <c>g</c>, <c>rg</c> or <c>k</c>.</summary>
    public byte[] FillOperator { get; }

    /// <summary>Gets the operator that sets a stroking color in the target space: <c>G</c>, <c>RG</c> or <c>K</c>.</summary>
    public byte[] StrokeOperator { get; }

    /// <summary>Gets the number of components the converters produce: 3 for a gray target, whose luma is taken after.</summary>
    public int ConverterComponents => Model == DeviceColorModel.Gray ? 3 : Components;

    /// <summary>Returns the converter of colors in <paramref name="space"/>, painted where <paramref name="defaults"/> are in effect.</summary>
    /// <remarks>ISO 32000-2 §8.6.5.6 (the default spaces replace device spaces) and §14.11.5 (the output intent, for color management that uses it).</remarks>
    public PdfColorConverter GetConverter(PdfColorSpace space, PdfDefaultColorSpaces defaults, PdfOutputIntent? outputIntent) =>
        _document.GetColorConverter(space, _conversion with { OutputIntent = outputIntent }, defaults);

    /// <summary>Converts one color to the target.</summary>
    /// <param name="converter">From <see cref="GetConverter"/>.</param>
    /// <param name="components">The source components.</param>
    /// <param name="output">At least <see cref="Components"/> values.</param>
    public void Convert(PdfColorConverter converter, ReadOnlySpan<float> components, Span<float> output)
    {
        if (Model != DeviceColorModel.Gray)
        {
            converter.Convert(components, output);
            return;
        }

        Span<float> rgb = stackalloc float[3];
        converter.Convert(components, rgb);
        output[0] = Luma(rgb[0], rgb[1], rgb[2]);
    }

    /// <summary>Converts <paramref name="count"/> colors of 8-bit samples to 8-bit target colors.</summary>
    /// <param name="converter">From <see cref="GetConverter"/>.</param>
    /// <param name="source">The samples, <see cref="PdfColorConverter.InputCount"/> per color (the default Decode mapping, §8.9.5.2).</param>
    /// <param name="output">At least <paramref name="count"/> × <see cref="Components"/> bytes.</param>
    /// <param name="count">The number of colors.</param>
    /// <param name="rgb">For a gray target, room for <paramref name="count"/> × 3 bytes; else unused.</param>
    public void Convert(PdfColorConverter converter, ReadOnlySpan<byte> source, Span<byte> output, int count, Span<byte> rgb)
    {
        if (Model != DeviceColorModel.Gray)
        {
            converter.Convert(source, output, count);
            return;
        }

        converter.Convert(source, rgb, count);
        for (int i = 0; i < count; i++)
        {
            output[i] = Luma(rgb[3 * i], rgb[(3 * i) + 1], rgb[(3 * i) + 2]);
        }
    }

    /// <summary>Converts <paramref name="count"/> colors of component values to target components, each 0 to 1.</summary>
    /// <param name="converter">From <see cref="GetConverter"/>.</param>
    /// <param name="source">The components, <see cref="PdfColorConverter.InputCount"/> per color.</param>
    /// <param name="output">At least <paramref name="count"/> × <see cref="ConverterComponents"/> values; the target colors are its first <paramref name="count"/> × <see cref="Components"/>.</param>
    /// <param name="count">The number of colors.</param>
    public void Convert(PdfColorConverter converter, ReadOnlySpan<float> source, Span<float> output, int count)
    {
        converter.Convert(source, output, count);
        if (Model != DeviceColorModel.Gray)
        {
            return;
        }

        for (int i = 0; i < count; i++)
        {
            output[i] = Luma(output[3 * i], output[(3 * i) + 1], output[(3 * i) + 2]);
        }
    }

    /// <summary>The luma of an RGB color, components 0 to 1, with the weights of the 8-bit form (77, 151 and 28 of 256).</summary>
    public static float Luma(float r, float g, float b) => Math.Clamp(((77f * r) + (151f * g) + (28f * b)) / 256f, 0f, 1f);

    /// <summary>The luma of an 8-bit RGB color in 8-bit fixed point, as the grayscale filter computes it.</summary>
    public static byte Luma(byte r, byte g, byte b) => (byte)(((77 * r) + (151 * g) + (28 * b) + 128) >> 8);
}
