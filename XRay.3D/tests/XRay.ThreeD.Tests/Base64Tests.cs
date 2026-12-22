using XRay.ThreeD.Internal;
using Xunit;

namespace XRay.ThreeD.Tests;

public class Base64Tests
{
    [Theory]
    [InlineData("QQ==", "A")]
    [InlineData("QR==", "A")]
    [InlineData("QUI=", "AB")]
    [InlineData("QUL=", "AB")]
    [InlineData("", "")]
    public void Unused_bits_of_the_last_symbol_are_ignored(string text, string expected) =>
        Assert.Equal(expected, System.Text.Encoding.ASCII.GetString(BinaryHelpers.DecodeBase64(text)));

    [Theory]
    [InlineData("Q")]
    [InlineData("*Q==")]
    [InlineData("Q===")]
    public void What_is_not_base64_is_refused(string text) => Assert.Throws<FormatException>(() => BinaryHelpers.DecodeBase64(text));
}
