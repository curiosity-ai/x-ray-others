using XRay.Cgm.Internal;

namespace XRay.Cgm.Tests;

public sealed class RasterTests
{
    [Fact]
    public void TheFaxCodesArePrefixFree()
    {
        foreach (var black in new[] { false, true })
        {
            var codes = FaxDecoder.Codes(black).Select(c => c.Code).ToList();
            Assert.Equal(104, codes.Count);
            Assert.DoesNotContain(codes, a => codes.Any(b => !ReferenceEquals(a, b) && b.StartsWith(a, StringComparison.Ordinal)));
        }
    }

    [Fact]
    public void APngIsPutTogetherFromItsParts()
    {
        var file = Png.Bitonal([0x80], 1, 1, new Rgba(255, 255, 255, 255), new Rgba(1, 2, 3, 255), TestContext.Current.CancellationToken);
        var header = file[8..33];
        Assert.Equal(file, Png.Assemble([.. header, 0], file[33..]));
        Assert.Equal(file, Png.Assemble([], file));
        Assert.Empty(Png.Assemble([1, 2], file[33..]));
    }
}
