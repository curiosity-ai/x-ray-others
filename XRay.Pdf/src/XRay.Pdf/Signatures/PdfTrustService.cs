using System.Security.Cryptography.X509Certificates;

namespace XRay.Pdf.Signatures;

/// <summary>
/// The status a trusted list gives a trust service (ETSI TS 119 612, <c>ServiceStatus</c>): the eIDAS statuses, the statuses of lists
/// drawn up under Directive 1999/93/EC before 1 July 2016, and <see cref="NotListed"/> before the service's first status.
/// </summary>
/// <remarks>
/// ETSI TS 119 612 (the <c>http://uri.etsi.org/TrstSvc/TrustedList/Svcstatus/</c> URIs). Used to decide whether a service's certificates are
/// trust anchors at a time, for ISO 32000-2 §12.8.3.4 signatures (§12.8.3.4.7 and §12.8.3.4.8 for the time).
/// </remarks>
public enum PdfTrustServiceStatus
{
    /// <summary>The list gives the service no status at that time: before its first status, or a status URI this library does not know.</summary>
    NotListed,

    /// <summary><c>granted</c>: the supervisory body granted the qualified status.</summary>
    Granted,

    /// <summary><c>withdrawn</c>: the qualified status was withdrawn.</summary>
    Withdrawn,

    /// <summary><c>recognisedatnationallevel</c>: a non-qualified service recognized under national law.</summary>
    RecognizedAtNationalLevel,

    /// <summary><c>deprecatedatnationallevel</c>: national recognition was withdrawn.</summary>
    DeprecatedAtNationalLevel,

    /// <summary><c>undersupervision</c> (before eIDAS): supervised; treated as granted for a qualified certificate service.</summary>
    UnderSupervision,

    /// <summary><c>supervisionincessation</c> (before eIDAS): supervision ending; treated as granted for a qualified certificate service.</summary>
    SupervisionInCessation,

    /// <summary><c>supervisionceased</c> (before eIDAS): no longer supervised.</summary>
    SupervisionCeased,

    /// <summary><c>supervisionrevoked</c> (before eIDAS): supervision revoked.</summary>
    SupervisionRevoked,

    /// <summary><c>accredited</c> (before eIDAS): accredited; treated as granted for a qualified certificate service.</summary>
    Accredited,

    /// <summary><c>accreditationceased</c> (before eIDAS): accreditation ended.</summary>
    AccreditationCeased,

    /// <summary><c>accreditationrevoked</c> (before eIDAS): accreditation revoked.</summary>
    AccreditationRevoked,
}

/// <summary>One entry of a trust service's status history: the status and the time it took effect.</summary>
/// <remarks>
/// ETSI TS 119 612, <c>ServiceStatus</c> and <c>StatusStartingTime</c> of <c>ServiceInformation</c> and of each <c>ServiceHistoryInstance</c>.
/// <para>ISO 32000-2 §12.8.3.4.</para>
/// </remarks>
public sealed class PdfTrustServiceStatusChange
{
    /// <summary>Initializes a new instance of the <see cref="PdfTrustServiceStatusChange"/> class.</summary>
    /// <param name="statusIdentifier">The status identifier (a URI) as the list gives it.</param>
    /// <param name="startsAt">The time the status took effect.</param>
    /// <remarks>ETSI TS 119 612, <c>ServiceStatus</c>. ISO 32000-2 §12.8.3.4.</remarks>
    public PdfTrustServiceStatusChange(string statusIdentifier, DateTimeOffset startsAt)
    {
        ArgumentNullException.ThrowIfNull(statusIdentifier);
        StatusIdentifier = statusIdentifier;
        Status = StatusOf(statusIdentifier);
        StartsAt = startsAt;
    }

    /// <summary>Gets the status identifier (a URI) as the list gives it.</summary>
    /// <remarks>ETSI TS 119 612, <c>ServiceStatus</c>. ISO 32000-2 §12.8.3.4.</remarks>
    public string StatusIdentifier { get; }

    /// <summary>Gets the status the URI names; <see cref="PdfTrustServiceStatus.NotListed"/> for a URI this library does not know.</summary>
    /// <remarks>ETSI TS 119 612, <c>ServiceStatus</c>. ISO 32000-2 §12.8.3.4.</remarks>
    public PdfTrustServiceStatus Status { get; }

    /// <summary>Gets the time the status took effect.</summary>
    /// <remarks>ETSI TS 119 612, <c>StatusStartingTime</c>. ISO 32000-2 §12.8.3.4.</remarks>
    public DateTimeOffset StartsAt { get; }

    /// <inheritdoc/>
    public override string ToString() => $"{Status} from {StartsAt:u}";

    private static PdfTrustServiceStatus StatusOf(string uri)
    {
        int slash = uri.LastIndexOf('/');
        string name = (slash < 0 ? uri : uri[(slash + 1)..]).Trim();
        return name.ToLowerInvariant() switch
        {
            "granted" => PdfTrustServiceStatus.Granted,
            "withdrawn" => PdfTrustServiceStatus.Withdrawn,
            "recognisedatnationallevel" => PdfTrustServiceStatus.RecognizedAtNationalLevel,
            "deprecatedatnationallevel" => PdfTrustServiceStatus.DeprecatedAtNationalLevel,
            "undersupervision" => PdfTrustServiceStatus.UnderSupervision,
            "supervisionincessation" => PdfTrustServiceStatus.SupervisionInCessation,
            "supervisionceased" => PdfTrustServiceStatus.SupervisionCeased,
            "supervisionrevoked" => PdfTrustServiceStatus.SupervisionRevoked,
            "accredited" => PdfTrustServiceStatus.Accredited,
            "accreditationceased" => PdfTrustServiceStatus.AccreditationCeased,
            "accreditationrevoked" => PdfTrustServiceStatus.AccreditationRevoked,
            _ => PdfTrustServiceStatus.NotListed,
        };
    }
}

/// <summary>
/// A trust service a trusted list names (ETSI TS 119 612, <c>TSPService</c>): its type, the certificates that identify it, its status
/// history and the qualifiers of its qualifications extension. Immutable, so one instance may be shared by concurrent validations.
/// </summary>
/// <remarks>
/// ETSI TS 119 612 (<c>ServiceInformation</c>, <c>ServiceHistory</c>, the <c>Qualifications</c> extension). When
/// <see cref="PdfSignatureValidationOptions.TrustedList"/> is set, the certificates of a <see cref="QualifiedCertificateAuthorityType"/>
/// service are trust anchors at the times its status is granted (ISO 32000-2 §12.8.3.4, with the time of §12.8.3.4.8; RFC 5280 §6.1.1 (d)).
/// </remarks>
public sealed class PdfTrustService
{
    /// <summary>The service type of a certification authority issuing qualified certificates (<c>CA/QC</c>).</summary>
    /// <remarks>ETSI TS 119 612, <c>ServiceTypeIdentifier</c>. ISO 32000-2 §12.8.3.4.</remarks>
    public const string QualifiedCertificateAuthorityType = "http://uri.etsi.org/TrstSvc/Svctype/CA/QC";

    /// <summary>The service type of a qualified time-stamping authority (<c>TSA/QTST</c>).</summary>
    /// <remarks>ETSI TS 119 612, <c>ServiceTypeIdentifier</c>. ISO 32000-2 §12.8.3.4 and §12.8.5.</remarks>
    public const string QualifiedTimestampAuthorityType = "http://uri.etsi.org/TrstSvc/Svctype/TSA/QTST";

    /// <summary>Initializes a new instance of the <see cref="PdfTrustService"/> class.</summary>
    /// <param name="territoryCode">The territory of the list that names the service (an ISO 3166-1 alpha-2 code, or <c>EU</c>).</param>
    /// <param name="providerName">The trust service provider's name.</param>
    /// <param name="serviceName">The service's name.</param>
    /// <param name="serviceType">The service type URI.</param>
    /// <param name="certificates">The X.509 certificates of its digital identity.</param>
    /// <param name="history">Its statuses, in any order: the current one and each history instance.</param>
    /// <param name="qualifiers">The qualifier URIs of its qualifications extension.</param>
    /// <param name="additionalInformation">The URIs of its <c>AdditionalServiceInformation</c> extensions.</param>
    /// <param name="keyIdentities">
    /// Its digital identities given without a certificate (a subject key identifier, a subject name, or both), such as those of its history
    /// instances; <see langword="null"/> for none.
    /// </param>
    /// <remarks>ETSI TS 119 612 §5.5 (<c>TSPService</c>), §5.5.3 and §5.6.3 (service digital identity). ISO 32000-2 §12.8.3.4.</remarks>
    public PdfTrustService(
        string territoryCode,
        string providerName,
        string serviceName,
        string serviceType,
        IEnumerable<X509Certificate2> certificates,
        IEnumerable<PdfTrustServiceStatusChange> history,
        IEnumerable<string> qualifiers,
        IEnumerable<string> additionalInformation,
        IEnumerable<PdfTrustServiceIdentity>? keyIdentities = null)
    {
        ArgumentNullException.ThrowIfNull(territoryCode);
        ArgumentNullException.ThrowIfNull(providerName);
        ArgumentNullException.ThrowIfNull(serviceName);
        ArgumentNullException.ThrowIfNull(serviceType);
        ArgumentNullException.ThrowIfNull(certificates);
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(qualifiers);
        ArgumentNullException.ThrowIfNull(additionalInformation);
        TerritoryCode = territoryCode;
        ProviderName = providerName;
        ServiceName = serviceName;
        ServiceType = serviceType;
        Certificates = [.. certificates];
        History = [.. history.OrderBy(static change => change.StartsAt)];
        Qualifiers = [.. qualifiers];
        AdditionalInformation = [.. additionalInformation];
        KeyIdentities = keyIdentities is null ? [] : [.. keyIdentities];
    }

    /// <summary>Gets the territory of the list that names the service: an ISO 3166-1 alpha-2 code (<c>EL</c> for Greece), or <c>EU</c>.</summary>
    /// <remarks>ETSI TS 119 612, <c>SchemeTerritory</c>. ISO 32000-2 §12.8.3.4.</remarks>
    public string TerritoryCode { get; }

    /// <summary>Gets the trust service provider's name (the first the list gives).</summary>
    /// <remarks>ETSI TS 119 612, <c>TSPName</c>. ISO 32000-2 §12.8.3.4.</remarks>
    public string ProviderName { get; }

    /// <summary>Gets the service's name (the first the list gives).</summary>
    /// <remarks>ETSI TS 119 612, <c>ServiceName</c>. ISO 32000-2 §12.8.3.4.</remarks>
    public string ServiceName { get; }

    /// <summary>Gets the service type URI, such as <see cref="QualifiedCertificateAuthorityType"/>.</summary>
    /// <remarks>ETSI TS 119 612, <c>ServiceTypeIdentifier</c>. ISO 32000-2 §12.8.3.4.</remarks>
    public string ServiceType { get; }

    /// <summary>Gets the X.509 certificates of the service's digital identity, current and historical.</summary>
    /// <remarks>ETSI TS 119 612 §5.5.3, <c>ServiceDigitalIdentity</c>. ISO 32000-2 §12.8.3.4; RFC 5280 §6.1.1 (d).</remarks>
    public IReadOnlyList<X509Certificate2> Certificates { get; }

    /// <summary>
    /// Gets the service's digital identities given without a certificate: a subject key identifier, a subject name, or both. History
    /// instances name the service this way (ETSI TS 119 612 §5.6.3). A certificate a signature carries is the service's when its subject key
    /// identifier is one of these and is the SHA-1 hash of its own public key (RFC 5280 §4.2.1.2 method 1), so that the identifier names the
    /// key. A subject name alone names no key and is not matched: §5.5.3 says applications should not process it by machine.
    /// </summary>
    /// <remarks>ETSI TS 119 612 §5.5.3 and §5.6.3, <c>X509SKI</c> and <c>X509SubjectName</c>. ISO 32000-2 §12.8.3.4.</remarks>
    public IReadOnlyList<PdfTrustServiceIdentity> KeyIdentities { get; }

    /// <summary>Gets the service's statuses, earliest first.</summary>
    /// <remarks>ETSI TS 119 612, <c>ServiceStatus</c> and <c>ServiceHistory</c>. ISO 32000-2 §12.8.3.4.</remarks>
    public IReadOnlyList<PdfTrustServiceStatusChange> History { get; }

    /// <summary>
    /// Gets the qualifier URIs of the service's qualifications extension, such as
    /// <c>http://uri.etsi.org/TrstSvc/TrustedList/SvcInfoExt/QCForESig</c> and <c>.../QCWithQSCD</c>.
    /// </summary>
    /// <remarks>ETSI TS 119 612, the <c>Qualifications</c> extension. Its criteria lists are not evaluated: every qualifier applies to every
    /// certificate the service issued. ISO 32000-2 §12.8.3.4.</remarks>
    public IReadOnlyList<string> Qualifiers { get; }

    /// <summary>Gets the URIs of the service's <c>AdditionalServiceInformation</c> extensions, such as <c>.../SvcInfoExt/ForeSignatures</c>.</summary>
    /// <remarks>ETSI TS 119 612, <c>AdditionalServiceInformation</c>. ISO 32000-2 §12.8.3.4.</remarks>
    public IReadOnlyList<string> AdditionalInformation { get; }

    /// <summary>Returns the service's status at <paramref name="time"/>: the latest status that took effect at or before it.</summary>
    /// <param name="time">The time.</param>
    /// <returns>The status, or <see cref="PdfTrustServiceStatus.NotListed"/> before the first.</returns>
    /// <remarks>ETSI TS 119 612, <c>ServiceHistory</c>. ISO 32000-2 §12.8.3.4.8.</remarks>
    public PdfTrustServiceStatus StatusAt(DateTimeOffset time)
    {
        PdfTrustServiceStatus status = PdfTrustServiceStatus.NotListed;
        foreach (PdfTrustServiceStatusChange change in History)
        {
            if (change.StartsAt > time)
            {
                break;
            }

            status = change.Status;
        }

        return status;
    }

    /// <summary>
    /// Returns whether the service's status at <paramref name="time"/> is granted: <see cref="PdfTrustServiceStatus.Granted"/>, or one of the
    /// statuses before eIDAS that stand for it (<see cref="PdfTrustServiceStatus.UnderSupervision"/>,
    /// <see cref="PdfTrustServiceStatus.SupervisionInCessation"/>, <see cref="PdfTrustServiceStatus.Accredited"/>).
    /// </summary>
    /// <param name="time">The time.</param>
    /// <returns>Whether the status is granted at that time.</returns>
    /// <remarks>ETSI TS 119 612, <c>ServiceStatus</c>. ISO 32000-2 §12.8.3.4.8.</remarks>
    public bool IsGrantedAt(DateTimeOffset time) => StatusAt(time) is PdfTrustServiceStatus.Granted
        or PdfTrustServiceStatus.UnderSupervision
        or PdfTrustServiceStatus.SupervisionInCessation
        or PdfTrustServiceStatus.Accredited;

    /// <inheritdoc/>
    public override string ToString() => $"{TerritoryCode} {ServiceName} ({ServiceType})";

    /// <summary>Whether a qualifier whose URI ends with <paramref name="name"/> is present.</summary>
    internal bool HasQualifier(string name) => Qualifiers.Any(qualifier => qualifier.EndsWith("/" + name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether an additional service information URI ending with <paramref name="name"/> is present.</summary>
    internal bool HasAdditionalInformation(string name) => AdditionalInformation.Any(uri => uri.EndsWith("/" + name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Whether <paramref name="certificate"/> represents the service's public key: one of its certificates; a certificate with the same
    /// subject name and public key as one of them (ETSI TS 119 612 §5.5.3: certificates of one key and one subject name are one identifier);
    /// or a certificate whose key-bound subject key identifier is one of <see cref="KeyIdentities"/>.
    /// </summary>
    internal bool Holds(X509Certificate2 certificate)
    {
        foreach (X509Certificate2 own in Certificates)
        {
            if (own.RawDataMemory.Span.SequenceEqual(certificate.RawDataMemory.Span) || SameKeyAndSubject(own, certificate))
            {
                return true;
            }
        }

        foreach (PdfTrustServiceIdentity identity in KeyIdentities)
        {
            if (identity.Matches(certificate))
            {
                return true;
            }
        }

        return false;
    }

    private static bool SameKeyAndSubject(X509Certificate2 own, X509Certificate2 certificate) =>
        own.SubjectName.RawData.AsSpan().SequenceEqual(certificate.SubjectName.RawData)
        && own.PublicKey.Oid.Value == certificate.PublicKey.Oid.Value
        && own.PublicKey.EncodedKeyValue.RawData.AsSpan().SequenceEqual(certificate.PublicKey.EncodedKeyValue.RawData)
        && (own.PublicKey.EncodedParameters?.RawData ?? []).AsSpan().SequenceEqual(certificate.PublicKey.EncodedParameters?.RawData ?? []);
}
