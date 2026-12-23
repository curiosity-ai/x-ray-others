using System.Security.Cryptography;

namespace XRay.Pdf.Security.Cryptography;

/// <summary>
/// Chooses, at run time, between the base class library's implementation of a primitive and the managed one in this folder.
/// </summary>
/// <remarks>
/// The core is fully managed and runs on WebAssembly: the base class library has no MD5, AES or AES-GCM in the browser,
/// no AES-GCM before iOS and tvOS 13, and no RFC 3394 key wrap anywhere. Every primitive the security handlers use goes through the
/// facades here (<see cref="Md5"/>, <see cref="AesCipher"/>, <see cref="AesGcmCipher"/>, <see cref="AesKeyWrap"/>, <see cref="Rc4"/>,
/// <see cref="IncrementalDigest"/>), which use the base class library where the platform supports it and the managed implementation
/// elsewhere. SHA-3 (FIPS 202) is missing from the base class library on macOS, iOS and the browser, so <see cref="IncrementalDigest"/>
/// falls back to <see cref="ManagedSha3"/> there, as it does for SHAKE256. SHA-2, HMAC and HKDF are available on every platform and are called directly.
/// <para>ISO 32000-2 §7.6.3.</para>
/// <para>ISO/TS 32001 §5.1.1.</para>
/// </remarks>
internal static class CryptographyBackend
{
    private static readonly AsyncLocal<bool> ForcedManaged = new();

    /// <summary>Gets a value indicating whether MD5, AES and SHA-3 use the managed implementations.</summary>
    public static bool UseManaged => ForcedManaged.Value || OperatingSystem.IsBrowser();

    /// <summary>Gets a value indicating whether AES-GCM uses the managed implementation.</summary>
    public static bool UseManagedGcm => UseManaged || !AesGcm.IsSupported;

    /// <summary>Returns a value indicating whether the SHA-3 digest <paramref name="algorithm"/> uses the managed implementation.</summary>
    /// <param name="algorithm">SHA3-256, SHA3-384 or SHA3-512.</param>
    /// <returns><see langword="true"/> when the platform lacks it or the managed implementations are forced.</returns>
    public static bool UseManagedSha3(HashAlgorithmName algorithm) =>
        UseManaged
        || !(algorithm == HashAlgorithmName.SHA3_256 ? SHA3_256.IsSupported
            : algorithm == HashAlgorithmName.SHA3_384 ? SHA3_384.IsSupported
            : algorithm == HashAlgorithmName.SHA3_512 && SHA3_512.IsSupported);

    /// <summary>Gets a value indicating whether SHAKE256 uses the managed implementation: the platform lacks it, or the managed ones are forced.</summary>
    public static bool UseManagedShake256 => UseManaged || !Shake256.IsSupported;

    /// <summary>Makes the current asynchronous flow use the managed implementations until the result is disposed (tests).</summary>
    /// <returns>The scope.</returns>
    public static IDisposable ForceManaged()
    {
        bool previous = ForcedManaged.Value;
        ForcedManaged.Value = true;
        return new Scope(previous);
    }

    private sealed class Scope(bool previous) : IDisposable
    {
        public void Dispose() => ForcedManaged.Value = previous;
    }
}
