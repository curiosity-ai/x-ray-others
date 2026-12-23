using System.Security.Cryptography;
using XRay.Pdf.Security.Cryptography;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Security;

/// <summary>
/// SHAKE256 (FIPS 202 §6.2), which ISO/TS 32001 §5.1.1 and §5.1.4 add to the message digests of signatures with its output fixed at
/// 512 bits (id-shake256, RFC 8419 §2.3) and which Ed448 hashes with (RFC 8032 §5.2): NIST's example messages, the rate boundaries,
/// outputs longer than one block, and agreement with the base class library where the platform has SHAKE256.
/// </summary>
public sealed class Shake256Tests
{
    // NIST's SHAKE256 examples (FIPS 202 example values, csrc.nist.gov): the empty message and the 1600-bit message of 0xA3 bytes,
    // with their 4096-bit outputs. Cross-checked with Python's hashlib (OpenSSL).
    private const string EmptyOutput =
        "46b9dd2b0ba88d13233b3feb743eeb243fcd52ea62b81b82b50c27646ed5762fd75dc4ddd8c0f200cb05019d67b592f6fc821c49479ab48640292eacb3b7c4be"
        + "141e96616fb13957692cc7edd0b45ae3dc07223c8e92937bef84bc0eab862853349ec75546f58fb7c2775c38462c5010d846c185c15111e595522a6bcd16cf86"
        + "f3d122109e3b1fdd943b6aec468a2d621a7c06c6a957c62b54dafc3be87567d677231395f6147293b68ceab7a9e0c58d864e8efde4e1b9a46cbe854713672f5c"
        + "aaae314ed9083dab4b099f8e300f01b8650f1f4b1d8fcf3f3cb53fb8e9eb2ea203bdc970f50ae55428a91f7f53ac266b28419c3778a15fd248d339ede785fb7f"
        + "5a1aaa96d313eacc890936c173cdcd0fab882c45755feb3aed96d477ff96390bf9a66d1368b208e21f7c10d04a3dbd4e360633e5db4b602601c14cea737db3dc"
        + "f722632cc77851cbdde2aaf0a33a07b373445df490cc8fc1e4160ff118378f11f0477de055a81a9eda57a4a2cfb0c83929d310912f729ec6cfa36c6ac6a75837"
        + "143045d791cc85eff5b21932f23861bcf23a52b5da67eaf7baae0f5fb1369db78f3ac45f8c4ac5671d85735cdddb09d2b1e34a1fc066ff4a162cb263d6541274"
        + "ae2fcc865f618abe27c124cd8b074ccd516301b91875824d09958f341ef274bdab0bae316339894304e35877b0c28a9b1fd166c796b9cc258a064a8f57e27f2a";

    private const string A3Output =
        "cd8a920ed141aa0407a22d59288652e9d9f1a7ee0c1e7c1ca699424da84a904d2d700caae7396ece96604440577da4f3aa22aeb8857f961c4cd8e06f0ae6610b"
        + "1048a7f64e1074cd629e85ad7566048efc4fb500b486a3309a8f26724c0ed628001a1099422468de726f1061d99eb9e93604d5aa7467d4b1bd6484582a384317"
        + "d7f47d750b8f5499512bb85a226c4243556e696f6bd072c5aa2d9b69730244b56853d16970ad817e213e470618178001c9fb56c54fefa5fee67d2da524bb3b0b"
        + "61ef0e9114a92cdbb6cccb98615cfe76e3510dd88d1cc28ff99287512f24bfafa1a76877b6f37198e3a641c68a7c42d45fa7acc10dae5f3cefb7b735f12d4e58"
        + "9f7a456e78c0f5e4c4471fffa5e4fa0514ae974d8c2648513b5db494cea847156d277ad0e141c24c7839064cd08851bc2e7ca109fd4e251c35bb0a04fb05b364"
        + "ff8c4d8b59bc303e25328c09a882e952518e1a8ae0ff265d61c465896973d7490499dc639fb8502b39456791b1b6ec5bcc5d9ac36a6df622a070d43fed781f5f"
        + "149f7b62675e7d1a4d6dec48c1c7164586eae06a51208c0b791244d307726505c3ad4b26b6822377257aa152037560a739714a3ca79bd605547c9b78dd1f596f"
        + "2d4f1791bc689a0e9b799a37339c04275733740143ef5d2b58b96a363d4e08076a1a9d7846436e4dca5728b6f760eef0ca92bf0be5615e96959d767197a0beeb";

    // The bytes i mod 251 for lengths one short of, equal to, one past and twice the 136-byte rate, where the suffix and the last
    // padding bit share a byte, a block is filled exactly, or the padding spills into a new block. Expected outputs from hashlib.
    public static TheoryData<int, string> BoundaryVectors => new()
    {
        { 135, "c45dae624ad8a2f5aa7bac9d7557737fd91c96eedb70a6be5574d57a844eade07f4056bf081a1098101cea8132188c422136feb4687d1e2209f3fd28bedfb8f4" },
        { 136, "b7ff4073b3f5a8eabd6e17705ca7f6761a31058f9df781a6a47e3a3063b9d67a757e8dbf043dac48d2154e46d59c0b9e8bc36ba035153691fbe83b9eff5dae4a" },
        { 137, "01d90952c642a5eb2a8fc9d713f843a45d7ac05132dddcb2efc9bebc27e37bcbe42130c36f3540250ab11796980e773683f28d07f0f838606fb9c45e452bd38f" },
        { 272, "e3299fa992163e7ffc875aff708dac93d2157e9b4ccaa2a13ba1ca4ef0b40f29a8922462cee9739430c22a70d36a91fdf654d7457d79b942d7e1ad573b139bd7" },
    };

    [Fact]
    public void The_managed_shake256_matches_nists_example_for_the_empty_message()
    {
        Assert.Equal(EmptyOutput, Squeeze([], 512));
    }

    [Fact]
    public void The_managed_shake256_matches_nists_example_for_the_1600_bit_message()
    {
        Assert.Equal(A3Output, Squeeze(Enumerable.Repeat((byte)0xA3, 200).ToArray(), 512));
    }

    [Fact]
    public void An_output_that_ends_inside_a_lane_or_a_block_is_the_prefix_of_a_longer_one()
    {
        // 300 bytes are two full 136-byte blocks and 28 bytes of a third; 13 bytes end inside the second lane.
        Assert.Equal(
            "483366601360a8771c6863080cc4114d8db44530f8f1e1ee4f94ea37e78b5739d5a15bef186a5386c75744c0527e1faa9f8726e462a12a4feb06bd8801e751e4"
            + "1385141204f329979fd3047a13c5657724ada64d2470157b3cdc288620944d78dbcddbd912993f0913f164fb2ce95131a2d09a3e6d51cbfc622720d7a75c6334"
            + "e8a2d7ec71a7cc29cf0ea610eeff1a588290a53000faa79932becec0bd3cd0b33a7e5d397fed1ada9442b99903f4dcfd8559ed3950faf40fe6f3b5d710ed3b67"
            + "7513771af6bfe11934817e8762d9896ba579d88d84ba7aa3cdc7055f6796f195bd9ae788f2f5bb96100d6bbaff7fbc6eea24d4449a2477d172a5507dcc931412"
            + "fc346b1bb39b878330e026b12ddf384af3334560ea1d363966caa7d8ddcbec7da52b42215c11d5f8ee57f341",
            Squeeze("abc"u8.ToArray(), 300));
        Assert.Equal(EmptyOutput[..26], Squeeze([], 13));
    }

    [Theory]
    [MemberData(nameof(BoundaryVectors))]
    public void The_digest_through_the_facade_is_the_512_bit_output_at_every_rate_boundary(int length, string digest)
    {
        byte[] message = [.. Enumerable.Range(0, length).Select(static i => (byte)(i % 251))];

        byte[] managed;
        using (CryptographyBackend.ForceManaged())
        {
            managed = IncrementalDigest.HashData(IncrementalDigest.Shake256, message);
        }

        Assert.Equal(digest, Convert.ToHexStringLower(managed));
        Assert.Equal(digest, Convert.ToHexStringLower(IncrementalDigest.HashData(IncrementalDigest.Shake256, message)));
    }

    [Fact]
    public void Appending_in_ragged_pieces_gives_the_digest_of_the_whole()
    {
        byte[] message = FilterEncoders.SampleData(10_000, alphabet: 256);
        byte[] whole = IncrementalDigest.HashData(IncrementalDigest.Shake256, message);
        foreach (bool managed in new[] { false, true })
        {
            using IDisposable? scope = managed ? CryptographyBackend.ForceManaged() : null;
            using IncrementalDigest digest = IncrementalDigest.Create(IncrementalDigest.Shake256);
            for (int offset = 0, step = 1; offset < message.Length; offset += step, step = (step * 7 % 301) + 1)
            {
                digest.AppendData(message.AsSpan(offset, Math.Min(step, message.Length - offset)));
            }

            Assert.Equal(whole, digest.GetHashAndReset());
        }
    }

    [Fact]
    public void The_managed_shake256_agrees_with_the_platform_where_it_has_one()
    {
        if (!Shake256.IsSupported)
        {
            Assert.Skip("The platform has no SHAKE256 (macOS, iOS, the browser).");
        }

        byte[] message = FilterEncoders.SampleData(5_000, alphabet: 256);
        byte[] managed;
        using (CryptographyBackend.ForceManaged())
        {
            managed = IncrementalDigest.HashData(IncrementalDigest.Shake256, message);
        }

        Assert.Equal(Shake256.HashData(message, 64), managed);
    }

    [Fact]
    public void Shake256_is_a_supported_digest_of_512_bits()
    {
        Assert.True(IncrementalDigest.IsSupported(IncrementalDigest.Shake256));
        using IncrementalDigest digest = IncrementalDigest.Create(IncrementalDigest.Shake256);
        Assert.Equal(64, digest.HashLengthInBytes);
        Assert.Equal("SHAKE256", digest.AlgorithmName.Name);
    }

    private static string Squeeze(byte[] message, int length)
    {
        ManagedSha3 shake = ManagedSha3.CreateShake256(length);
        shake.AppendData(message);
        byte[] output = new byte[length];
        shake.GetHashAndReset(output);
        return Convert.ToHexStringLower(output);
    }
}
