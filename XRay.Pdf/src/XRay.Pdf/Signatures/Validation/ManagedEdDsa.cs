using System.Numerics;
using System.Security.Cryptography;
using XRay.Pdf.Security.Cryptography;

namespace XRay.Pdf.Signatures.Validation;

/// <summary>
/// Ed25519 and Ed448 signature verification in managed code (RFC 8032), which the base class library does not implement on any
/// platform: point decoding, the curve group law and the verification equation, with <see cref="BigInteger"/> field arithmetic.
/// </summary>
/// <remarks>
/// <para>
/// ISO/TS 32002 §5.1.1, §5.1.2 and §5.1.3, Table 4: PDF signatures may use EdDSA on Ed25519 (with a SHA-512 message digest) or Ed448 (with a
/// SHAKE256 one, ISO/TS 32001 §5.1.4). RFC 8419 §3.1: both are used in their pure form (PureEdDSA, no pre-hash) over the
/// DER-encoded signed attributes, with an empty context for Ed448. RFC 8032 §5.1.7 (Ed25519) and §5.2.7 (Ed448) give the checks:
/// both points decode (§5.1.3, §5.2.3), the scalar S is less than the group order L, and the cofactored equation
/// [c][S]B = [c]R + [c][k]A' holds with c = 8 or 4, which every signature that satisfies the cofactorless one also satisfies.
/// </para>
/// <para>
/// Verification only: there is no managed EdDSA signing, so no secret ever passes through this code and it need not run in
/// constant time. It allocates per field operation; a verification costs a few milliseconds, paid once per signature.
/// </para>
/// </remarks>
internal static class ManagedEdDsa
{
    /// <summary>The length of an Ed25519 public key (RFC 8032 §5.1.5).</summary>
    public const int Ed25519KeyLength = 32;

    /// <summary>The length of an Ed25519 signature (RFC 8032 §5.1.6).</summary>
    public const int Ed25519SignatureLength = 64;

    /// <summary>The length of an Ed448 public key (RFC 8032 §5.2.5).</summary>
    public const int Ed448KeyLength = 57;

    /// <summary>The length of an Ed448 signature (RFC 8032 §5.2.6).</summary>
    public const int Ed448SignatureLength = 114;

    /// <summary>Verifies a PureEdDSA Ed25519 signature (RFC 8032 §5.1.7).</summary>
    /// <param name="publicKey">The 32-byte encoded public key A.</param>
    /// <param name="message">The message M.</param>
    /// <param name="signature">The 64-byte signature R || S.</param>
    /// <returns><see langword="true"/> when the signature verifies; <see langword="false"/> when it does not or the encodings are malformed.</returns>
    public static bool VerifyEd25519(ReadOnlySpan<byte> publicKey, ReadOnlySpan<byte> message, ReadOnlySpan<byte> signature)
    {
        if (publicKey.Length != Ed25519KeyLength || signature.Length != Ed25519SignatureLength)
        {
            return false;
        }

        // Step 1: decode R and A, read S and require S < L.
        ReadOnlySpan<byte> encodedR = signature[..32];
        if (Ed25519.Decode(publicKey) is not { } a || Ed25519.Decode(encodedR) is not { } r)
        {
            return false;
        }

        BigInteger s = LittleEndian(signature[32..]);
        if (s >= Ed25519.L)
        {
            return false;
        }

        // Step 2: k = SHA-512(dom2(F, C) || R || A || PH(M)); for Ed25519 dom2 is empty and PH is the identity.
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
        hash.AppendData(encodedR);
        hash.AppendData(publicKey);
        hash.AppendData(message);
        Span<byte> digest = stackalloc byte[64];
        hash.GetHashAndReset(digest);
        BigInteger k = LittleEndian(digest) % Ed25519.L;

        // Step 3: [8][S]B = [8]R + [8][k]A'.
        Ed25519.Point left = Ed25519.Multiply(Ed25519.B, s);
        Ed25519.Point right = Ed25519.Add(r, Ed25519.Multiply(a, k));
        return Ed25519.Equal(Ed25519.TimesCofactor(left), Ed25519.TimesCofactor(right));
    }

    /// <summary>Verifies an Ed448 signature (RFC 8032 §5.2.7), pure, with the context <paramref name="context"/>.</summary>
    /// <param name="publicKey">The 57-byte encoded public key A.</param>
    /// <param name="message">The message M.</param>
    /// <param name="context">The context C, at most 255 bytes; empty for CMS signatures (RFC 8419 §3.1).</param>
    /// <param name="signature">The 114-byte signature R || S.</param>
    /// <returns><see langword="true"/> when the signature verifies; <see langword="false"/> when it does not or the encodings are malformed.</returns>
    public static bool VerifyEd448(ReadOnlySpan<byte> publicKey, ReadOnlySpan<byte> message, ReadOnlySpan<byte> context, ReadOnlySpan<byte> signature)
    {
        if (publicKey.Length != Ed448KeyLength || signature.Length != Ed448SignatureLength || context.Length > 255)
        {
            return false;
        }

        // Step 1: decode R and A, read S and require S < L.
        ReadOnlySpan<byte> encodedR = signature[..57];
        if (Ed448.Decode(publicKey) is not { } a || Ed448.Decode(encodedR) is not { } r)
        {
            return false;
        }

        BigInteger s = LittleEndian(signature[57..]);
        if (s >= Ed448.L)
        {
            return false;
        }

        // Step 2: k = SHAKE256(dom4(0, C) || R || A || M, 114), dom4(x, y) = "SigEd448" || octet(x) || octet(OLEN(y)) || y.
        ManagedSha3 shake = ManagedSha3.CreateShake256(114);
        shake.AppendData("SigEd448"u8);
        shake.AppendData([0, (byte)context.Length]);
        shake.AppendData(context);
        shake.AppendData(encodedR);
        shake.AppendData(publicKey);
        shake.AppendData(message);
        Span<byte> digest = stackalloc byte[114];
        shake.GetHashAndReset(digest);
        BigInteger k = LittleEndian(digest) % Ed448.L;

        // Step 3: [4][S]B = [4]R + [4][k]A'.
        Ed448.Point left = Ed448.Multiply(Ed448.B, s);
        Ed448.Point right = Ed448.Add(r, Ed448.Multiply(a, k));
        return Ed448.Equal(Ed448.TimesCofactor(left), Ed448.TimesCofactor(right));
    }

    private static BigInteger LittleEndian(ReadOnlySpan<byte> value) => new(value, isUnsigned: true, isBigEndian: false);

    private static BigInteger Mod(BigInteger value, BigInteger modulus)
    {
        BigInteger remainder = value % modulus;
        return remainder.Sign < 0 ? remainder + modulus : remainder;
    }

    /// <summary>
    /// edwards25519 (RFC 8032 §5.1): -x^2 + y^2 = 1 + d x^2 y^2 over GF(2^255 - 19), in extended homogeneous coordinates (§5.1.4).
    /// </summary>
    private static class Ed25519
    {
        public static readonly BigInteger P = (BigInteger.One << 255) - 19;

        public static readonly BigInteger L = (BigInteger.One << 252) + BigInteger.Parse("27742317777372353535851937790883648493", System.Globalization.CultureInfo.InvariantCulture);

        private static readonly BigInteger D = Mod(-121665 * BigInteger.ModPow(121666, P - 2, P), P);

        private static readonly BigInteger D2 = Mod(2 * D, P);

        private static readonly BigInteger SqrtMinusOne = BigInteger.ModPow(2, (P - 1) / 4, P);

        /// <summary>The base point: y = 4/5 with x even, encoded as 0x58 followed by 31 bytes of 0x66 (§5.1).</summary>
        public static readonly Point B = Decode([0x58, .. Enumerable.Repeat((byte)0x66, 31)])!.Value;

        private static readonly Point Neutral = new(BigInteger.Zero, BigInteger.One, BigInteger.One, BigInteger.Zero);

        /// <summary>Decodes a point (§5.1.3), or returns <see langword="null"/> when the encoding is not one.</summary>
        public static Point? Decode(ReadOnlySpan<byte> encoded)
        {
            Span<byte> copy = stackalloc byte[32];
            encoded.CopyTo(copy);
            int sign = copy[31] >> 7;
            copy[31] &= 0x7F;
            BigInteger y = LittleEndian(copy);
            if (y >= P)
            {
                return null;
            }

            // x^2 = (y^2 - 1) / (d y^2 + 1) = u / v; the candidate root is u v^3 (u v^7)^((p - 5) / 8).
            BigInteger y2 = y * y % P;
            BigInteger u = Mod(y2 - 1, P);
            BigInteger v = (D * y2 + 1) % P;
            BigInteger v3 = v * v % P * v % P;
            BigInteger v7 = v3 * v3 % P * v % P;
            BigInteger x = u * v3 % P * BigInteger.ModPow(u * v7 % P, (P - 5) / 8, P) % P;
            BigInteger check = v * x % P * x % P;
            if (check != u)
            {
                if (check != Mod(-u, P))
                {
                    return null;
                }

                x = x * SqrtMinusOne % P;
            }

            if (x.IsZero && sign == 1)
            {
                return null;
            }

            if ((int)(x & 1) != sign)
            {
                x = P - x;
            }

            return new Point(x, y, BigInteger.One, x * y % P);
        }

        /// <summary>Point addition (§5.1.4), complete: it also doubles.</summary>
        public static Point Add(Point p, Point q)
        {
            BigInteger a = Mod(p.Y - p.X, P) * Mod(q.Y - q.X, P) % P;
            BigInteger b = (p.Y + p.X) * (q.Y + q.X) % P;
            BigInteger c = p.T * D2 % P * q.T % P;
            BigInteger d = 2 * p.Z * q.Z % P;
            BigInteger e = Mod(b - a, P);
            BigInteger f = Mod(d - c, P);
            BigInteger g = (d + c) % P;
            BigInteger h = (b + a) % P;
            return new Point(e * f % P, g * h % P, f * g % P, e * h % P);
        }

        /// <summary>[n]P by double-and-add from the most significant bit.</summary>
        public static Point Multiply(Point point, BigInteger scalar)
        {
            Point result = Neutral;
            for (long bit = scalar.GetBitLength() - 1; bit >= 0; bit--)
            {
                result = Add(result, result);
                if (!((scalar >> (int)bit) & 1).IsZero)
                {
                    result = Add(result, point);
                }
            }

            return result;
        }

        /// <summary>[8]P.</summary>
        public static Point TimesCofactor(Point point)
        {
            for (int i = 0; i < 3; i++)
            {
                point = Add(point, point);
            }

            return point;
        }

        /// <summary>Whether two points in projective form are the same point: X1 Z2 = X2 Z1 and Y1 Z2 = Y2 Z1.</summary>
        public static bool Equal(Point p, Point q) =>
            p.X * q.Z % P == q.X * p.Z % P && p.Y * q.Z % P == q.Y * p.Z % P;

        /// <summary>A point (X, Y, Z, T) with x = X/Z, y = Y/Z and x y = T/Z.</summary>
        public readonly record struct Point(BigInteger X, BigInteger Y, BigInteger Z, BigInteger T);
    }

    /// <summary>
    /// edwards448 (RFC 8032 §5.2): x^2 + y^2 = 1 + d x^2 y^2 over GF(2^448 - 2^224 - 1), d = -39081, in projective coordinates (§5.2.4).
    /// </summary>
    private static class Ed448
    {
        public static readonly BigInteger P = (BigInteger.One << 448) - (BigInteger.One << 224) - 1;

        public static readonly BigInteger L = (BigInteger.One << 446) - BigInteger.Parse("13818066809895115352007386748515426880336692474882178609894547503885", System.Globalization.CultureInfo.InvariantCulture);

        private static readonly BigInteger D = P - 39081;

        /// <summary>
        /// The base point (§5.2): its y-coordinate with x even, as RFC 8032 gives it, decoded so x is recovered and the point is
        /// known to be on the curve.
        /// </summary>
        public static readonly Point B = FromY(BigInteger.Parse(
            "298819210078481492676017930443930673437544040154080242095928241372331506189835876003536878655418784733982303233503462500531545062832660",
            System.Globalization.CultureInfo.InvariantCulture));

        private static readonly Point Neutral = new(BigInteger.Zero, BigInteger.One, BigInteger.One);

        /// <summary>Decodes a point (§5.2.3), or returns <see langword="null"/> when the encoding is not one.</summary>
        public static Point? Decode(ReadOnlySpan<byte> encoded)
        {
            Span<byte> copy = stackalloc byte[57];
            encoded.CopyTo(copy);
            int sign = copy[56] >> 7;
            copy[56] &= 0x7F;
            return Recover(LittleEndian(copy), sign);
        }

        /// <summary>Point addition (§5.2.4), complete: it also doubles.</summary>
        public static Point Add(Point p, Point q)
        {
            BigInteger a = p.Z * q.Z % P;
            BigInteger b = a * a % P;
            BigInteger c = p.X * q.X % P;
            BigInteger d = p.Y * q.Y % P;
            BigInteger e = D * c % P * d % P;
            BigInteger f = Mod(b - e, P);
            BigInteger g = (b + e) % P;
            BigInteger h = (p.X + p.Y) * (q.X + q.Y) % P;
            return new Point(a * f % P * Mod(h - c - d, P) % P, a * g % P * Mod(d - c, P) % P, f * g % P);
        }

        /// <summary>[n]P by double-and-add from the most significant bit.</summary>
        public static Point Multiply(Point point, BigInteger scalar)
        {
            Point result = Neutral;
            for (long bit = scalar.GetBitLength() - 1; bit >= 0; bit--)
            {
                result = Add(result, result);
                if (!((scalar >> (int)bit) & 1).IsZero)
                {
                    result = Add(result, point);
                }
            }

            return result;
        }

        /// <summary>[4]P.</summary>
        public static Point TimesCofactor(Point point) => Add(Add(point, point), Add(point, point));

        /// <summary>Whether two points in projective form are the same point.</summary>
        public static bool Equal(Point p, Point q) =>
            p.X * q.Z % P == q.X * p.Z % P && p.Y * q.Z % P == q.Y * p.Z % P;

        private static Point FromY(BigInteger y) => Recover(y, 0) ?? throw new InvalidOperationException("The Ed448 base point does not decode.");

        /// <summary>The point with y-coordinate <paramref name="y"/> and an x-coordinate whose parity is <paramref name="sign"/> (§5.2.3, steps 1-4).</summary>
        private static Point? Recover(BigInteger y, int sign)
        {
            if (y >= P)
            {
                return null;
            }

            // x^2 = (y^2 - 1) / (d y^2 - 1) = u / v; the candidate root is u^3 v (u^5 v^3)^((p - 3) / 4).
            BigInteger y2 = y * y % P;
            BigInteger u = Mod(y2 - 1, P);
            BigInteger v = Mod(D * y2 - 1, P);
            BigInteger u2 = u * u % P;
            BigInteger u3 = u2 * u % P;
            BigInteger u5 = u3 * u2 % P;
            BigInteger v3 = v * v % P * v % P;
            BigInteger x = u3 * v % P * BigInteger.ModPow(u5 * v3 % P, (P - 3) / 4, P) % P;
            if (v * x % P * x % P != u)
            {
                return null;
            }

            if (x.IsZero && sign == 1)
            {
                return null;
            }

            if ((int)(x & 1) != sign)
            {
                x = P - x;
            }

            return new Point(x, y, BigInteger.One);
        }

        /// <summary>A point (X, Y, Z) with x = X/Z and y = Y/Z.</summary>
        public readonly record struct Point(BigInteger X, BigInteger Y, BigInteger Z);
    }
}
