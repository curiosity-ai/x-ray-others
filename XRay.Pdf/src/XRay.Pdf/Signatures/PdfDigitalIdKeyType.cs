namespace XRay.Pdf.Signatures;

/// <summary>The key pair <see cref="PdfDigitalId.CreateSelfSigned"/> generates: every value is one <see cref="PdfCertificateSigner"/> signs with.</summary>
/// <remarks>ISO 32000-2 §12.8.3.3 and Table 260 (RSA keys up to 4096 bits; ECDSA, PDF 2.0); ISO/TS 32002 §5.1.3 (curves).</remarks>
public enum PdfDigitalIdKeyType
{
    /// <summary>An RSA key of 2048 bits, signed with SHA-256 and PKCS #1 v1.5.</summary>
    Rsa2048,

    /// <summary>An RSA key of 3072 bits, signed with SHA-256 and PKCS #1 v1.5: the default.</summary>
    Rsa3072,

    /// <summary>An RSA key of 4096 bits, signed with SHA-256 and PKCS #1 v1.5.</summary>
    Rsa4096,

    /// <summary>An ECDSA key on the named curve P-256, signed with SHA-256. Signatures with it need PDF 2.0.</summary>
    EcdsaP256,

    /// <summary>An ECDSA key on the named curve P-384, signed with SHA-384. Signatures with it need PDF 2.0.</summary>
    EcdsaP384,
}
