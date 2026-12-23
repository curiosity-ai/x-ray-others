using System.Security.Cryptography;

namespace XRay.Pdf.Security.Cryptography;

/// <summary>
/// An incremental message digest over SHA-1, SHA-2, SHA-3 or SHAKE256, the last two from the base class library where the platform
/// has them and from <see cref="ManagedSha3"/> elsewhere (<see cref="CryptographyBackend"/>).
/// </summary>
/// <remarks>
/// <para>
/// ISO/TS 32001 §5.1 adds SHA3-256, SHA3-384, SHA3-512 and SHAKE256 (FIPS 202) to the digests a signature may use, and ISO/TS 32004
/// Table 8 adds the first three to those a PDF MAC token may use. The base class library implements SHA-3 only where the operating
/// system's library does (Windows 11 and Linux with OpenSSL 1.1.1 or later, not macOS, iOS or the browser), so SHA-3 goes through
/// this facade and works everywhere. SHA-256, SHA-384 and SHA-512 exist on every platform and pass straight through to
/// <see cref="IncrementalHash"/>, as does SHA-1, which signature validation still needs for signatures made before PDF 2.0
/// deprecated it (ISO 32000-2 Table 260).
/// </para>
/// <para>
/// SHAKE256 is an extendable-output function; as a message digest it is always the 512-bit output that ISO/TS 32001 §5.1.4 fixes
/// with id-shake256 (RFC 8419 §2.3), named <see cref="Shake256"/>.
/// </para>
/// <para>
/// Byte ranges are hashed with <see cref="AppendData"/> a window at a time; no implementation allocates per call, so a signed range
/// of any length costs one digest object. One instance per hashing operation; not thread-safe.
/// </para>
/// </remarks>
internal sealed class IncrementalDigest : IDisposable
{
    /// <summary>The digest length of <see cref="Shake256"/>: 512 bits (ISO/TS 32001 §5.1.4).</summary>
    public const int Shake256Length = 64;

    private readonly IncrementalHash? _platform;
    private readonly System.Security.Cryptography.Shake256? _platformShake;
    private readonly ManagedSha3? _managed;

    private IncrementalDigest(HashAlgorithmName algorithm, IncrementalHash? platform, System.Security.Cryptography.Shake256? platformShake, ManagedSha3? managed, int hashLengthInBytes)
    {
        AlgorithmName = algorithm;
        _platform = platform;
        _platformShake = platformShake;
        _managed = managed;
        HashLengthInBytes = hashLengthInBytes;
    }

    /// <summary>Gets the name of SHAKE256 with its 512-bit digest (id-shake256, RFC 8419 §2.3; ISO/TS 32001 §5.1.4).</summary>
    public static HashAlgorithmName Shake256 { get; } = new("SHAKE256");

    /// <summary>Gets the digest algorithm.</summary>
    public HashAlgorithmName AlgorithmName { get; }

    /// <summary>Gets the digest length in bytes.</summary>
    public int HashLengthInBytes { get; }

    /// <summary>Returns a value indicating whether <paramref name="algorithm"/> is one this facade computes (on every platform).</summary>
    /// <param name="algorithm">SHA-1, SHA-256, SHA-384, SHA-512, SHA3-256, SHA3-384, SHA3-512 or <see cref="Shake256"/>.</param>
    /// <returns><see langword="true"/> for those eight.</returns>
    public static bool IsSupported(HashAlgorithmName algorithm) => HashLength(algorithm) > 0;

    /// <summary>Returns a value indicating whether <paramref name="algorithm"/> is <see cref="Shake256"/>.</summary>
    /// <param name="algorithm">The algorithm.</param>
    /// <returns><see langword="true"/> for SHAKE256.</returns>
    public static bool IsShake256(HashAlgorithmName algorithm) => algorithm == Shake256;

    /// <summary>Starts a digest.</summary>
    /// <param name="algorithm">SHA-1, SHA-256, SHA-384, SHA-512, SHA3-256, SHA3-384, SHA3-512 or <see cref="Shake256"/>.</param>
    /// <returns>The digest; dispose it.</returns>
    /// <exception cref="CryptographicException"><paramref name="algorithm"/> is not one of the eight.</exception>
    public static IncrementalDigest Create(HashAlgorithmName algorithm)
    {
        int length = HashLength(algorithm);
        if (length == 0)
        {
            throw new CryptographicException($"The digest algorithm '{algorithm.Name}' is not supported.");
        }

        if (IsShake256(algorithm))
        {
            return CryptographyBackend.UseManagedShake256
                ? new IncrementalDigest(algorithm, null, null, ManagedSha3.CreateShake256(length), length)
                : new IncrementalDigest(algorithm, null, new System.Security.Cryptography.Shake256(), null, length);
        }

        return IsSha3(algorithm) && CryptographyBackend.UseManagedSha3(algorithm)
            ? new IncrementalDigest(algorithm, null, null, new ManagedSha3(length), length)
            : new IncrementalDigest(algorithm, IncrementalHash.CreateHash(algorithm), null, null, length);
    }

    /// <summary>Hashes <paramref name="source"/> in one call.</summary>
    /// <param name="algorithm">SHA-1, SHA-256, SHA-384, SHA-512, SHA3-256, SHA3-384, SHA3-512 or <see cref="Shake256"/>.</param>
    /// <param name="source">The data.</param>
    /// <returns>The digest.</returns>
    public static byte[] HashData(HashAlgorithmName algorithm, ReadOnlySpan<byte> source)
    {
        using IncrementalDigest digest = Create(algorithm);
        digest.AppendData(source);
        return digest.GetHashAndReset();
    }

    /// <summary>Adds the next bytes of the message.</summary>
    /// <param name="data">The bytes.</param>
    public void AppendData(ReadOnlySpan<byte> data)
    {
        if (_managed is not null)
        {
            _managed.AppendData(data);
        }
        else if (_platformShake is not null)
        {
            _platformShake.AppendData(data);
        }
        else
        {
            _platform!.AppendData(data);
        }
    }

    /// <summary>Writes the digest of the message so far and starts over with an empty one.</summary>
    /// <param name="destination">At least <see cref="HashLengthInBytes"/> bytes.</param>
    /// <returns>The bytes written, <see cref="HashLengthInBytes"/>.</returns>
    public int GetHashAndReset(Span<byte> destination)
    {
        if (_managed is not null)
        {
            _managed.GetHashAndReset(destination);
            return HashLengthInBytes;
        }

        if (_platformShake is not null)
        {
            if (destination.Length < HashLengthInBytes)
            {
                throw new ArgumentException("The destination is shorter than the digest.", nameof(destination));
            }

            _platformShake.GetHashAndReset(destination[..HashLengthInBytes]);
            return HashLengthInBytes;
        }

        return _platform!.GetHashAndReset(destination);
    }

    /// <summary>Returns the digest of the message so far and starts over with an empty one.</summary>
    /// <returns>The digest.</returns>
    public byte[] GetHashAndReset()
    {
        byte[] digest = new byte[HashLengthInBytes];
        GetHashAndReset(digest);
        return digest;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _platform?.Dispose();
        _platformShake?.Dispose();
    }

    private static bool IsSha3(HashAlgorithmName algorithm) =>
        algorithm == HashAlgorithmName.SHA3_256 || algorithm == HashAlgorithmName.SHA3_384 || algorithm == HashAlgorithmName.SHA3_512;

    private static int HashLength(HashAlgorithmName algorithm) =>
        algorithm == HashAlgorithmName.SHA1 ? 20
        : algorithm == HashAlgorithmName.SHA256 || algorithm == HashAlgorithmName.SHA3_256 ? 32
        : algorithm == HashAlgorithmName.SHA384 || algorithm == HashAlgorithmName.SHA3_384 ? 48
        : algorithm == HashAlgorithmName.SHA512 || algorithm == HashAlgorithmName.SHA3_512 || algorithm == Shake256 ? 64
        : 0;
}
