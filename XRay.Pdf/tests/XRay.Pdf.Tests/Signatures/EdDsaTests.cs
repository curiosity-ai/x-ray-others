using System.Numerics;
using XRay.Pdf.Signatures.Validation;
using XRay.Pdf.Tests.Writing;

namespace XRay.Pdf.Tests.Signatures;

/// <summary>
/// The managed Ed25519 and Ed448 verification (RFC 8032 §5.1.7, §5.2.7) that ISO/TS 32002 §5.1.2 and §5.1.3 (Table 4) need: the
/// RFC's test vectors, every malformed or altered input refused, and signatures OpenSSL makes over messages of many lengths.
/// </summary>
/// <remarks>
/// The vectors are RFC 8032 §7.1 (Ed25519 TEST 1, 2 and 3) and §7.4 (Ed448 "blank", "1 octet" and "1 octet (with context)"). The
/// RFC's text is not in Specs/References; the vectors were checked against OpenSSL 3.5 (<c>pkeyutl -verify -rawin</c>) except the
/// two with an empty message, which OpenSSL's command line cannot read, and which verify here only if they are the RFC's.
/// </remarks>
public sealed class EdDsaTests
{
    public static TheoryData<string, string, string> Ed25519Vectors => new()
    {
        {
            "d75a980182b10ab7d54bfed3c964073a0ee172f3daa62325af021a68f707511a", "",
            "e5564300c360ac729086e2cc806e828a84877f1eb8e5d974d873e065224901555fb8821590a33bacc61e39701cf9b46bd25bf5f0595bbe24655141438e7a100b"
        },
        {
            "3d4017c3e843895a92b70aa74d1b7ebc9c982ccf2ec4968cc0cd55f12af4660c", "72",
            "92a009a9f0d4cab8720e820b5f642540a2b27b5416503f8fb3762223ebdb69da085ac1e43e15996e458f3613d0f11d8c387b2eaeb4302aeeb00d291612bb0c00"
        },
        {
            "fc51cd8e6218a1a38da47ed00230f0580816ed13ba3303ac5deb911548908025", "af82",
            "6291d657deec24024827e69c3abe01a30ce548a284743a445e3680d7db5ac3ac18ff9b538d16f290ae67f760984dc6594a7c15e9716ed28dc027beceea1ec40a"
        },
    };

    public static TheoryData<string, string, string, string> Ed448Vectors => new()
    {
        {
            "5fd7449b59b461fd2ce787ec616ad46a1da1342485a70e1f8a0ea75d80e96778edf124769b46c7061bd6783df1e50f6cd1fa1abeafe8256180", "", "",
            "533a37f6bbe457251f023c0d88f976ae2dfb504a843e34d2074fd823d41a591f2b233f034f628281f2fd7a22ddd47d7828c59bd0a21bfd3980ff0d2028d4b18a"
            + "9df63e006c5d1c2d345b925d8dc00b4104852db99ac5c7cdda8530a113a0f4dbb61149f05a7363268c71d95808ff2e652600"
        },
        {
            "43ba28f430cdff456ae531545f7ecd0ac834a55d9358c0372bfa0c6c6798c0866aea01eb00742802b8438ea4cb82169c235160627b4c3a9480", "03", "",
            "26b8f91727bd62897af15e41eb43c377efb9c610d48f2335cb0bd0087810f4352541b143c4b981b7e18f62de8ccdf633fc1bf037ab7cd779805e0dbcc0aae1cb"
            + "cee1afb2e027df36bc04dcecbf154336c19f0af7e0a6472905e799f1953d2a0ff3348ab21aa4adafd1d234441cf807c03a00"
        },
        {
            "43ba28f430cdff456ae531545f7ecd0ac834a55d9358c0372bfa0c6c6798c0866aea01eb00742802b8438ea4cb82169c235160627b4c3a9480", "03", "666f6f",
            "d4f8f6131770dd46f40867d6fd5d5055de43541f8c5e35abbcd001b32a89f7d2151f7647f11d8ca2ae279fb842d607217fce6e042f6815ea000c85741de5c8da"
            + "1144a6a1aba7f96de42505d7a7298524fda538fccbbb754f578c1cad10d54d0d5428407e85dcbc98a49155c13764e66c3c00"
        },
    };

    [Theory]
    [MemberData(nameof(Ed25519Vectors))]
    public void Ed25519_verifies_the_rfc_8032_test_vectors(string key, string message, string signature)
    {
        Assert.True(ManagedEdDsa.VerifyEd25519(Convert.FromHexString(key), Convert.FromHexString(message), Convert.FromHexString(signature)));
    }

    [Theory]
    [MemberData(nameof(Ed448Vectors))]
    public void Ed448_verifies_the_rfc_8032_test_vectors(string key, string message, string context, string signature)
    {
        Assert.True(ManagedEdDsa.VerifyEd448(Convert.FromHexString(key), Convert.FromHexString(message), Convert.FromHexString(context), Convert.FromHexString(signature)));
    }

    [Theory]
    [MemberData(nameof(Ed25519Vectors))]
    public void Ed25519_refuses_a_changed_message_key_or_signature(string key, string message, string signature)
    {
        byte[] publicKey = Convert.FromHexString(key);
        byte[] data = Convert.FromHexString(message);
        byte[] value = Convert.FromHexString(signature);

        Assert.False(ManagedEdDsa.VerifyEd25519(publicKey, [.. data, 0x00], value));
        for (int index = 0; index < value.Length; index += 7)
        {
            Assert.False(ManagedEdDsa.VerifyEd25519(publicKey, data, Flip(value, index)), $"Signature byte {index} changed.");
        }

        for (int index = 0; index < publicKey.Length; index += 5)
        {
            Assert.False(ManagedEdDsa.VerifyEd25519(Flip(publicKey, index), data, value), $"Key byte {index} changed.");
        }
    }

    [Theory]
    [MemberData(nameof(Ed448Vectors))]
    public void Ed448_refuses_a_changed_message_context_key_or_signature(string key, string message, string context, string signature)
    {
        byte[] publicKey = Convert.FromHexString(key);
        byte[] data = Convert.FromHexString(message);
        byte[] contextBytes = Convert.FromHexString(context);
        byte[] value = Convert.FromHexString(signature);

        Assert.False(ManagedEdDsa.VerifyEd448(publicKey, [.. data, 0x00], contextBytes, value));
        Assert.False(ManagedEdDsa.VerifyEd448(publicKey, data, [.. contextBytes, 0x00], value));
        for (int index = 0; index < value.Length; index += 11)
        {
            Assert.False(ManagedEdDsa.VerifyEd448(publicKey, data, contextBytes, Flip(value, index)), $"Signature byte {index} changed.");
        }

        for (int index = 0; index < publicKey.Length; index += 7)
        {
            Assert.False(ManagedEdDsa.VerifyEd448(Flip(publicKey, index), data, contextBytes, value), $"Key byte {index} changed.");
        }
    }

    [Fact]
    public void A_scalar_that_is_not_reduced_below_the_group_order_is_refused()
    {
        // RFC 8032 §5.1.7 and §5.2.7 step 1: S + L satisfies the group equation as S does, so only the range check refuses it,
        // which keeps signatures from being malleable.
        (string key, string message, string signature) = ("d75a980182b10ab7d54bfed3c964073a0ee172f3daa62325af021a68f707511a", "",
            "e5564300c360ac729086e2cc806e828a84877f1eb8e5d974d873e065224901555fb8821590a33bacc61e39701cf9b46bd25bf5f0595bbe24655141438e7a100b");
        byte[] value = Convert.FromHexString(signature);
        BigInteger order = (BigInteger.One << 252) + BigInteger.Parse("27742317777372353535851937790883648493", System.Globalization.CultureInfo.InvariantCulture);
        BigInteger s = new BigInteger(value.AsSpan(32), isUnsigned: true) + order;
        byte[] unreduced = (byte[])value.Clone();
        s.TryWriteBytes(unreduced.AsSpan(32), out _, isUnsigned: true);

        Assert.False(ManagedEdDsa.VerifyEd25519(Convert.FromHexString(key), Convert.FromHexString(message), unreduced));
    }

    [Fact]
    public void Inputs_of_the_wrong_length_or_with_coordinates_outside_the_field_are_refused()
    {
        byte[] key = Convert.FromHexString("d75a980182b10ab7d54bfed3c964073a0ee172f3daa62325af021a68f707511a");
        byte[] signature = Convert.FromHexString(
            "e5564300c360ac729086e2cc806e828a84877f1eb8e5d974d873e065224901555fb8821590a33bacc61e39701cf9b46bd25bf5f0595bbe24655141438e7a100b");

        Assert.False(ManagedEdDsa.VerifyEd25519(key.AsSpan(0, 31), [], signature));
        Assert.False(ManagedEdDsa.VerifyEd25519(key, [], signature.AsSpan(0, 63)));
        Assert.False(ManagedEdDsa.VerifyEd25519(key, [], [.. signature, 0]));
        Assert.False(ManagedEdDsa.VerifyEd448(new byte[57], [], [], new byte[113]));
        Assert.False(ManagedEdDsa.VerifyEd448(new byte[57], [], new byte[256], new byte[114]));

        // y = 2^255 - 1 is not below p = 2^255 - 19 (§5.1.3 step 1); 2^455 - 1 is not below p for Ed448 (§5.2.3 step 1).
        byte[] outside25519 = [.. Enumerable.Repeat((byte)0xFF, 31), 0x7F];
        Assert.False(ManagedEdDsa.VerifyEd25519(outside25519, [], signature));
        Assert.False(ManagedEdDsa.VerifyEd25519(key, [], [.. outside25519, .. signature[32..]]));
        byte[] outside448 = [.. Enumerable.Repeat((byte)0xFF, 56), 0x7F];
        Assert.False(ManagedEdDsa.VerifyEd448(outside448, [], [], new byte[114]));

        // x = 0 with the sign bit set (§5.1.3 step 4): y = 1 is the neutral point, whose x is 0.
        byte[] negativeZero = [0x01, .. new byte[30], 0x80];
        Assert.False(ManagedEdDsa.VerifyEd25519(negativeZero, [], signature));
    }

    [Theory]
    [InlineData("ed25519")]
    [InlineData("ed448")]
    public void Signatures_openssl_makes_over_messages_of_many_lengths_verify(string algorithm)
    {
        string directory = Path.Combine(Path.GetTempPath(), $"xray-pdf-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            string keyPath = Path.Combine(directory, "key.pem");
            string publicPath = Path.Combine(directory, "public.der");
            Run("genpkey", "-algorithm", algorithm, "-out", keyPath);
            Run("pkey", "-in", keyPath, "-pubout", "-outform", "DER", "-out", publicPath);
            byte[] spki = File.ReadAllBytes(publicPath);
            byte[] publicKey = spki[(spki.Length - (algorithm == "ed25519" ? 32 : 57))..];

            foreach (int length in new[] { 1, 31, 64, 135, 136, 137, 1000, 4097 })
            {
                byte[] message = [.. Enumerable.Range(0, length).Select(i => (byte)((i * 167) + (i >> 3) + length))];
                string messagePath = Path.Combine(directory, "message.bin");
                string signaturePath = Path.Combine(directory, "signature.bin");
                File.WriteAllBytes(messagePath, message);
                Run("pkeyutl", "-sign", "-rawin", "-inkey", keyPath, "-in", messagePath, "-out", signaturePath);
                byte[] signature = File.ReadAllBytes(signaturePath);

                bool verified = algorithm == "ed25519"
                    ? ManagedEdDsa.VerifyEd25519(publicKey, message, signature)
                    : ManagedEdDsa.VerifyEd448(publicKey, message, [], signature);
                Assert.True(verified, $"A {length}-byte message.");
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }

        static void Run(params string[] arguments)
        {
            (int exitCode, string output) = ExternalTool.RunCommand("openssl", arguments);
            Assert.True(exitCode == 0, output);
        }
    }

    [Fact]
    public void The_signature_table_verifies_eddsa_over_the_message_with_a_key_of_the_same_curve()
    {
        byte[] key = Convert.FromHexString("3d4017c3e843895a92b70aa74d1b7ebc9c982ccf2ec4968cc0cd55f12af4660c");
        byte[] signature = Convert.FromHexString(
            "92a009a9f0d4cab8720e820b5f642540a2b27b5416503f8fb3762223ebdb69da085ac1e43e15996e458f3613d0f11d8c387b2eaeb4302aeeb00d291612bb0c00");
        var ed25519 = new AlgorithmIdentifier("1.3.101.112", ReadOnlyMemory<byte>.Empty);
        var ed448 = new AlgorithmIdentifier("1.3.101.113", ReadOnlyMemory<byte>.Empty);
        var publicKey = new System.Security.Cryptography.X509Certificates.PublicKey(
            new System.Security.Cryptography.Oid("1.3.101.112"), null, new System.Security.Cryptography.AsnEncodedData(key));

        Assert.True(SignatureAlgorithms.IsPure(ed25519));
        Assert.True(SignatureAlgorithms.IsPure(ed448));
        Assert.False(SignatureAlgorithms.IsPure(new AlgorithmIdentifier("1.2.840.10045.4.3.2", ReadOnlyMemory<byte>.Empty)));
        Assert.True(SignatureAlgorithms.TryGetSignatureDigest(ed448, null, out System.Security.Cryptography.HashAlgorithmName digest));
        Assert.Equal("SHAKE256", digest.Name);
        Assert.Equal(SignatureCheck.Valid, SignatureAlgorithms.VerifyMessage(ed25519, publicKey, [0x72], signature));
        Assert.Equal(SignatureCheck.Invalid, SignatureAlgorithms.VerifyMessage(ed25519, publicKey, [0x73], signature));

        // RFC 8410 §3: an Ed448 signature cannot come from an Ed25519 key; and a pure scheme is never checked against a digest.
        Assert.Equal(SignatureCheck.Invalid, SignatureAlgorithms.VerifyMessage(ed448, publicKey, [0x72], signature));
        Assert.Equal(SignatureCheck.Unsupported, SignatureAlgorithms.Verify(ed25519, System.Security.Cryptography.HashAlgorithmName.SHA512, publicKey, new byte[64], signature));
    }

    [Fact]
    public void Id_shake256_is_a_digest_and_id_shake256_len_is_not()
    {
        // ISO/TS 32001 §5.1.4, NOTE: only id-shake256 (RFC 8419 §2.3), whose output is fixed at 512 bits.
        Assert.True(SignatureAlgorithms.TryGetDigest("2.16.840.1.101.3.4.2.12", out System.Security.Cryptography.HashAlgorithmName digest));
        Assert.Equal("SHAKE256", digest.Name);
        Assert.False(SignatureAlgorithms.TryGetDigest("2.16.840.1.101.3.4.2.18", out _));
    }

    private static byte[] Flip(byte[] value, int index)
    {
        byte[] changed = (byte[])value.Clone();
        changed[index] ^= 0x01;
        return changed;
    }
}
