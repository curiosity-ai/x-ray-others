using XRay.Pdf.Graphics;

namespace XRay.Pdf.Tests.Graphics;

/// <summary>
/// The inline component storage of <see cref="PdfColor"/> (ISO 32000-2 §8.6.2) and the inline dash array of
/// <see cref="GraphicsState"/> (§8.4.3.6): every component survives a copy of the value, however the copy is made. Issue 902 upstream: code
/// compiled ahead of time for WebAssembly returned a color read through <c>IReadOnlyList&lt;PdfColor&gt;</c> with no components
/// while the storage was an inline array; <c>LabsTests</c> in the browser tests checks that build, these check the storage itself.
/// </summary>
public sealed class PdfColorStorageTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(31)]
    [InlineData(PdfColor.MaxComponents)]
    public void A_color_keeps_every_component_it_was_given(int count)
    {
        float[] components = Ramp(count);

        var color = new PdfColor(PdfDeviceGrayColorSpace.Instance, components);

        Assert.Equal(count, color.ComponentCount);
        Assert.Equal(components, color.Components.ToArray());
        for (int i = 0; i < count; i++)
        {
            Assert.Equal(components[i], color[i]);
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => color[count]);
        Assert.Throws<ArgumentOutOfRangeException>(() => color[-1]);
    }

    [Fact]
    public void More_components_than_a_color_stores_are_refused()
    {
        Assert.Throws<ArgumentException>(() => new PdfColor(PdfDeviceGrayColorSpace.Instance, new float[PdfColor.MaxComponents + 1]));
    }

    [Fact]
    public void A_default_color_is_DeviceGray_without_components()
    {
        PdfColor color = default;

        Assert.Same(PdfDeviceGrayColorSpace.Instance, color.ColorSpace);
        Assert.Equal(0, color.ComponentCount);
        Assert.True(color.Components.IsEmpty);
    }

    [Fact]
    public void Colors_differ_by_any_component_and_not_by_what_lies_past_the_last()
    {
        float[] components = Ramp(PdfColor.MaxComponents);
        var all = new PdfColor(PdfDeviceGrayColorSpace.Instance, components);
        components[^1] += 1;
        var lastChanged = new PdfColor(PdfDeviceGrayColorSpace.Instance, components);

        Assert.NotEqual(all, lastChanged);
        Assert.Equal(PdfColor.FromRgb(0.1f, 0.2f, 0.3f), PdfColor.FromRgb(0.1f, 0.2f, 0.3f));
        Assert.Equal(PdfColor.FromRgb(0.1f, 0.2f, 0.3f).GetHashCode(), PdfColor.FromRgb(0.1f, 0.2f, 0.3f).GetHashCode());
        Assert.NotEqual(PdfColor.FromRgb(0.1f, 0.2f, 0.3f), PdfColor.FromRgb(0.1f, 0.2f, 0.4f));
    }

    // The ways a palette or a gradient's stops hand a color on: each returns the value from a generic interface method.
    // The interface types and the enumerable call are the point of the test, so the hints to avoid them are off here.
#pragma warning disable CA1859, CA1826
    [Fact]
    public void A_color_read_through_a_generic_interface_keeps_its_components()
    {
        PdfColor[] colors = [PdfColor.FromGray(0.5f), PdfColor.FromRgb(0.1f, 0.2f, 0.3f), PdfColor.FromCmyk(0.1f, 0.2f, 0.3f, 0.4f)];
        IReadOnlyList<PdfColor> literal = [PdfColor.FromGray(0.5f), PdfColor.FromRgb(0.1f, 0.2f, 0.3f), PdfColor.FromCmyk(0.1f, 0.2f, 0.3f, 0.4f)];
        IReadOnlyList<PdfColor> array = colors;
        IList<PdfColor> list = new List<PdfColor>(colors);
        PdfColor[] spread = [.. literal];

        for (int i = 0; i < colors.Length; i++)
        {
            Assert.Equal(colors[i], literal[i]);
            Assert.Equal(colors[i], array[i]);
            Assert.Equal(colors[i], list[i]);
            Assert.Equal(colors[i], spread[i]);
            Assert.Equal(colors[i].ColorSpace.ComponentCount, literal[i].ComponentCount);
        }

        Assert.Equal(colors, literal.AsEnumerable());
        Assert.Equal(colors[2], literal.Last());

        IReadOnlyList<PdfGradientStop> stops = [new PdfGradientStop(0, colors[1]), new PdfGradientStop(1, colors[2])];
        Assert.Equal(colors[1], stops[0].Color);
        Assert.Equal(colors[2], stops[1].Color);
    }
#pragma warning restore CA1859, CA1826

    [Theory]
    [InlineData(1)]
    [InlineData(8)]
    [InlineData(9)]
    public void A_copy_of_the_graphics_state_keeps_its_dash_array(int count)
    {
        double[] dashes = [.. Enumerable.Range(1, count).Select(static i => (double)i)];
        GraphicsState state = GraphicsState.CreateInitial();
        state.SetDash(dashes, 2);

        IReadOnlyList<GraphicsState> states = [state];
        GraphicsState copy = states[0];

        Assert.Equal(dashes, copy.DashArray.ToArray());
        Assert.Equal(2, copy.DashPhase);

        // A shorter pattern after a longer one shows nothing of the longer one.
        copy.SetDash([7], 0);
        Assert.Equal([7d], copy.DashArray.ToArray());
        Assert.Equal(dashes, states[0].DashArray.ToArray());
    }

    private static float[] Ramp(int count)
    {
        float[] components = new float[count];
        for (int i = 0; i < count; i++)
        {
            components[i] = (i + 1) / 64f;
        }

        return components;
    }
}
