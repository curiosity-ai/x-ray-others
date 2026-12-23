using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace XRay.Pdf.Signatures;

/// <summary>
/// Creates self-signed digital IDs (a certificate with its private key) for signing documents, and exports them as PKCS #12 files.
/// </summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §12.8.3.3 (the signer's certificate); RFC 5280 §4.2.1.3 (key usage) and §4.2.1.12 (extended key usage). The
/// certificate is built with the platform's <see cref="CertificateRequest"/>: key usage <c>digitalSignature</c> and
/// <c>nonRepudiation</c> (critical), extended key usage <c>id-kp-emailProtection</c> and Adobe's document signing
/// (<c>1.2.840.113583.1.1.5</c>), a subject key identifier, and basic constraints that say it is not a certificate authority
/// (critical). The serial number is 16 random bytes, and the certificate is valid from one minute before it is made.
/// </para>
/// <para>
/// A self-signed ID is trusted by no one but you. It signs with <see cref="PdfCertificateSigner"/> like any other certificate, but
/// <see cref="PdfDocument.ValidateSignatures(PdfSignatureValidationOptions?)"/> reports
/// <see cref="PdfSignatureProblemKind.ChainUntrusted"/> for its signatures unless the certificate is one of
/// <see cref="PdfSignatureValidationOptions.TrustAnchors"/>, and other readers show them as unknown until their user trusts it. Use
/// it to try signing, for tests and for documents signed and checked within your own organization; sign documents others must
/// trust with a certificate a certificate authority issued.
/// </para>
/// <para>The methods are stateless and safe to call from any thread. The browser (WebAssembly) has no X.509 support, so both throw there.</para>
/// </remarks>
public static class PdfDigitalId
{
    /// <summary>The extended key usage <c>id-kp-emailProtection</c> (RFC 5280 §4.2.1.12).</summary>
    private const string EmailProtectionOid = "1.3.6.1.5.5.7.3.4";

    /// <summary>Adobe's extended key usage for document signing, which Acrobat honors for signing certificates.</summary>
    private const string AdobeDocumentSigningOid = "1.2.840.113583.1.1.5";

    /// <summary>The PBKDF2 iteration count of <see cref="SavePfx"/>.</summary>
    private const int PfxIterations = 100_000;

    /// <summary>Creates a self-signed certificate with a new private key, ready to sign with <see cref="PdfCertificateSigner"/>.</summary>
    /// <param name="options">The subject, the key type and the validity.</param>
    /// <returns>The certificate with its private key. Dispose it when done.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// The common name is empty; the country code is not two letters; the email address is not an ASCII address with an <c>@</c>;
    /// the key type is not defined; or the validity is not positive.
    /// </exception>
    /// <exception cref="PlatformNotSupportedException">The browser (WebAssembly), which cannot create certificates.</exception>
    /// <remarks>ISO 32000-2 §12.8.3.3; RFC 5280 §4.2.1.3 and §4.2.1.12.</remarks>
    public static X509Certificate2 CreateSelfSigned(PdfDigitalIdOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        string commonName = options.CommonName?.Trim() ?? string.Empty;
        if (commonName.Length == 0)
        {
            throw new ArgumentException("A digital ID needs a common name (PdfDigitalIdOptions.CommonName).", nameof(options));
        }

        string? country = Country(options.CountryCode, nameof(options));
        string? email = Email(options.Email, nameof(options));
        if (!Enum.IsDefined(options.KeyType))
        {
            throw new ArgumentException($"{options.KeyType} is not a PdfDigitalIdKeyType.", nameof(options));
        }

        if (options.Validity <= TimeSpan.Zero)
        {
            throw new ArgumentException("A digital ID's validity (PdfDigitalIdOptions.Validity) must be positive.", nameof(options));
        }

        ThrowIfBrowser();

        // The builder encodes the names in the reverse of the order they are added: added E, CN, OU, O, C, they are encoded in the
        // conventional order C, O, OU, CN, E (most significant first, RFC 5280 §4.1.2.4).
        var builder = new X500DistinguishedNameBuilder();
        if (email is not null)
        {
            builder.AddEmailAddress(email);
        }

        builder.AddCommonName(commonName);
        if (!string.IsNullOrWhiteSpace(options.OrganizationalUnit))
        {
            builder.AddOrganizationalUnitName(options.OrganizationalUnit.Trim());
        }

        if (!string.IsNullOrWhiteSpace(options.Organization))
        {
            builder.AddOrganizationName(options.Organization.Trim());
        }

        if (country is not null)
        {
            builder.AddCountryOrRegion(country);
        }

        X500DistinguishedName subject = builder.Build();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        DateTimeOffset notBefore = now.AddMinutes(-1);
        DateTimeOffset notAfter = now + options.Validity;
        byte[] serialNumber = SerialNumber();

        switch (options.KeyType)
        {
            case PdfDigitalIdKeyType.EcdsaP256:
            case PdfDigitalIdKeyType.EcdsaP384:
                {
                    bool p384 = options.KeyType == PdfDigitalIdKeyType.EcdsaP384;
                    using ECDsa key = ECDsa.Create(p384 ? ECCurve.NamedCurves.nistP384 : ECCurve.NamedCurves.nistP256);
                    HashAlgorithmName hash = p384 ? HashAlgorithmName.SHA384 : HashAlgorithmName.SHA256;
                    var request = new CertificateRequest(subject, key, hash);
                    AddExtensions(request, email);
                    using X509Certificate2 certificate = request.Create(subject, X509SignatureGenerator.CreateForECDsa(key), notBefore, notAfter, serialNumber);
                    return certificate.CopyWithPrivateKey(key);
                }

            default:
                {
                    int bits = options.KeyType switch
                    {
                        PdfDigitalIdKeyType.Rsa2048 => 2048,
                        PdfDigitalIdKeyType.Rsa4096 => 4096,
                        _ => 3072,
                    };
                    using RSA key = RSA.Create(bits);
                    var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                    AddExtensions(request, email);
                    using X509Certificate2 certificate = request.Create(
                        subject, X509SignatureGenerator.CreateForRSA(key, RSASignaturePadding.Pkcs1), notBefore, notAfter, serialNumber);
                    return certificate.CopyWithPrivateKey(key);
                }
        }
    }

    /// <summary>
    /// Saves a certificate and its private key to <paramref name="output"/> as a PKCS #12 (PFX) file, encrypted with AES-256-CBC under PBES2 (PBKDF2 with
    /// HMAC-SHA-256, 100,000 iterations) and protected by an HMAC-SHA-256 MAC, never the legacy 3DES and RC2 encryption.
    /// </summary>
    /// <param name="certificate">The certificate, with its private key.</param>
    /// <param name="output">The stream the file is written to, from its current position. It is not closed.</param>
    /// <param name="password">
    /// The password that protects the file. X-Ray.Pdf neither keeps nor logs it. <see langword="null"/> exports with an empty
    /// password, which leaves the private key readable by anyone who gets the file: do not do that outside tests.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="certificate"/> or <paramref name="output"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="certificate"/> has no private key.</exception>
    /// <exception cref="PlatformNotSupportedException">The browser (WebAssembly), which cannot export certificates.</exception>
    /// <remarks>RFC 7292 (PKCS #12); RFC 8018 §6.2 (PBES2) and §5.2 (PBKDF2).</remarks>
    public static void SavePfx(X509Certificate2 certificate, Stream output, string? password)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        ArgumentNullException.ThrowIfNull(output);
        if (!certificate.HasPrivateKey)
        {
            throw new ArgumentException("The certificate has no private key; a digital ID is a certificate with its private key.", nameof(certificate));
        }

        ThrowIfBrowser();
        var parameters = new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, PfxIterations);
        byte[] pfx = certificate.ExportPkcs12(parameters, password ?? string.Empty);
        try
        {
            output.Write(pfx);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pfx);
        }
    }

    private static void AddExtensions(CertificateRequest request, string? email)
    {
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: false, hasPathLengthConstraint: false, 0, critical: true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, critical: true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(EmailProtectionOid), new Oid(AdobeDocumentSigningOid)], critical: false));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, critical: false));
        if (email is not null)
        {
            var alternativeName = new SubjectAlternativeNameBuilder();
            alternativeName.AddEmailAddress(email);
            request.CertificateExtensions.Add(alternativeName.Build(critical: false));
        }
    }

    private static string? Country(string? code, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return null;
        }

        string trimmed = code.Trim();
        if (trimmed.Length != 2 || !char.IsAsciiLetter(trimmed[0]) || !char.IsAsciiLetter(trimmed[1]))
        {
            throw new ArgumentException($"'{trimmed}' is not an ISO 3166 alpha-2 country code (two letters, such as US).", parameterName);
        }

        return trimmed.ToUpperInvariant();
    }

    private static string? Email(string? email, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return null;
        }

        string trimmed = email.Trim();
        int at = trimmed.IndexOf('@', StringComparison.Ordinal);
        if (at <= 0 || at == trimmed.Length - 1 || !System.Text.Ascii.IsValid(trimmed) || trimmed.Any(char.IsWhiteSpace))
        {
            throw new ArgumentException("The email address must be an ASCII address such as name@example.com (RFC 5280 §4.2.1.6).", parameterName);
        }

        return trimmed;
    }

    /// <summary>16 random bytes, the first made positive and nonzero so the DER integer keeps all 16 (RFC 5280 §4.1.2.2).</summary>
    private static byte[] SerialNumber()
    {
        byte[] serial = RandomNumberGenerator.GetBytes(16);
        serial[0] = (byte)((serial[0] & 0x7F) | 0x01);
        return serial;
    }

    private static void ThrowIfBrowser()
    {
        if (OperatingSystem.IsBrowser() || OperatingSystem.IsWasi())
        {
            throw new PlatformNotSupportedException(
                "Digital IDs cannot be created or exported in the browser: .NET on WebAssembly has no X.509 support. Create the ID on a server or desktop and sign there.");
        }
    }
}
