namespace XRay.Pdf.Signatures;

/// <summary>
/// What <see cref="PdfDigitalId.CreateSelfSigned"/> puts in a self-signed digital ID: the subject's name, the key type and how
/// long the certificate is valid. Only <see cref="CommonName"/> is required.
/// </summary>
/// <remarks>
/// ISO 32000-2 §12.8.3.3 (the signer's certificate); RFC 5280 §4.1.2.6 (subject). The values are checked when the ID is created,
/// not when they are set.
/// </remarks>
public sealed class PdfDigitalIdOptions
{
    private string _commonName = "";

    /// <summary>
    /// Gets or sets the subject's common name (CN), such as a person's full name. Required. Setting <see langword="null"/> sets the
    /// empty string.
    /// </summary>
    public string CommonName
    {
        get => _commonName;
        set => _commonName = value ?? "";
    }

    /// <summary>Gets or sets the subject's organization (O), or <see langword="null"/> for none.</summary>
    public string? Organization { get; set; }

    /// <summary>Gets or sets the subject's organizational unit (OU), or <see langword="null"/> for none.</summary>
    public string? OrganizationalUnit { get; set; }

    /// <summary>
    /// Gets or sets the subject's email address, or <see langword="null"/> for none. It goes in the subject name (E) and in the
    /// subject alternative name (RFC 5280 §4.2.1.6), where mail software looks for it.
    /// </summary>
    public string? Email { get; set; }

    /// <summary>Gets or sets the subject's country (C) as an ISO 3166 alpha-2 code such as <c>US</c>, or <see langword="null"/> for none.</summary>
    public string? CountryCode { get; set; }

    /// <summary>Gets or sets the key pair to generate. The default is <see cref="PdfDigitalIdKeyType.Rsa3072"/>.</summary>
    public PdfDigitalIdKeyType KeyType { get; set; } = PdfDigitalIdKeyType.Rsa3072;

    /// <summary>Gets or sets how long the certificate is valid from now. The default is five years (1,825 days).</summary>
    public TimeSpan Validity { get; set; } = TimeSpan.FromDays(365 * 5);

    /// <summary>Sets <see cref="CommonName"/>.</summary>
    /// <param name="name">The subject's common name.</param>
    /// <returns>These options.</returns>
    public PdfDigitalIdOptions WithCommonName(string name)
    {
        CommonName = name;
        return this;
    }

    /// <summary>Sets <see cref="Organization"/>.</summary>
    /// <param name="organization">The subject's organization, or <see langword="null"/> for none.</param>
    /// <returns>These options.</returns>
    public PdfDigitalIdOptions WithOrganization(string? organization)
    {
        Organization = organization;
        return this;
    }

    /// <summary>Sets <see cref="OrganizationalUnit"/>.</summary>
    /// <param name="unit">The subject's organizational unit, or <see langword="null"/> for none.</param>
    /// <returns>These options.</returns>
    public PdfDigitalIdOptions WithOrganizationalUnit(string? unit)
    {
        OrganizationalUnit = unit;
        return this;
    }

    /// <summary>Sets <see cref="Email"/>.</summary>
    /// <param name="email">The subject's email address, or <see langword="null"/> for none.</param>
    /// <returns>These options.</returns>
    public PdfDigitalIdOptions WithEmail(string? email)
    {
        Email = email;
        return this;
    }

    /// <summary>Sets <see cref="CountryCode"/>.</summary>
    /// <param name="code">The subject's ISO 3166 alpha-2 country code, or <see langword="null"/> for none.</param>
    /// <returns>These options.</returns>
    public PdfDigitalIdOptions WithCountryCode(string? code)
    {
        CountryCode = code;
        return this;
    }

    /// <summary>Sets <see cref="KeyType"/>.</summary>
    /// <param name="keyType">The key pair to generate.</param>
    /// <returns>These options.</returns>
    public PdfDigitalIdOptions WithKeyType(PdfDigitalIdKeyType keyType)
    {
        KeyType = keyType;
        return this;
    }

    /// <summary>Sets <see cref="Validity"/>.</summary>
    /// <param name="validity">How long the certificate is valid from now; positive.</param>
    /// <returns>These options.</returns>
    public PdfDigitalIdOptions WithValidity(TimeSpan validity)
    {
        Validity = validity;
        return this;
    }
}
