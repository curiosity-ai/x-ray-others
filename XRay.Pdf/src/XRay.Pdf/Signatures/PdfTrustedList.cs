using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace XRay.Pdf.Signatures;

/// <summary>Something that was skipped while a trusted list was read: a malformed entry, or a territory's list that did not verify.</summary>
/// <remarks>ETSI TS 119 612. Reading is lenient: the entry is skipped and the rest of the list is still used. ISO 32000-2 §12.8.3.4.</remarks>
public sealed class PdfTrustedListProblem
{
    /// <summary>Initializes a new instance of the <see cref="PdfTrustedListProblem"/> class.</summary>
    /// <param name="territoryCode">The territory of the list the problem is in, or <see langword="null"/> when not known.</param>
    /// <param name="message">What was skipped and why, for a person to read.</param>
    /// <remarks>ETSI TS 119 612. ISO 32000-2 §12.8.3.4.</remarks>
    public PdfTrustedListProblem(string? territoryCode, string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        TerritoryCode = territoryCode;
        Message = message;
    }

    /// <summary>Gets the territory of the list the problem is in, or <see langword="null"/> when not known.</summary>
    /// <remarks>ETSI TS 119 612, <c>SchemeTerritory</c>. ISO 32000-2 §12.8.3.4.</remarks>
    public string? TerritoryCode { get; }

    /// <summary>Gets what was skipped and why, for a person to read.</summary>
    /// <remarks>ISO 32000-2 §12.8.3.4.</remarks>
    public string Message { get; }

    /// <inheritdoc/>
    public override string ToString() => TerritoryCode is null ? Message : $"{TerritoryCode}: {Message}";
}

/// <summary>
/// The trust services of one or more verified trusted lists (ETSI TS 119 612), such as the EU member states' lists reached through the
/// European Commission's list of trusted lists. Set it on <see cref="PdfSignatureValidationOptions.TrustedList"/> to trust the certificates of
/// qualified certification authorities at the times their status was granted. Immutable, so one instance may be shared by concurrent
/// validations.
/// </summary>
/// <remarks>
/// ETSI TS 119 612 (trusted lists); ISO 32000-2 §12.8.3.4 (CAdES signatures) and §12.8.4 (long-term validation). The core does not read
/// XML trusted lists or fetch anything: the <c>XRay.Pdf.Signatures.TrustedLists</c> package verifies and reads them
/// (<c>PdfTrustedLists.OpenSigned</c> and <c>PdfTrustedLists.OpenEuAsync</c>). <see cref="Save"/> and <see cref="OpenSnapshot"/> keep a
/// verified list for offline use without that package.
/// </remarks>
public sealed class PdfTrustedList
{
    private static ReadOnlySpan<byte> Magic => "BSTL"u8;

    // Version 2 adds the services' key identities; version 1 snapshots still open.
    private const int Version = 2;

    /// <summary>Initializes a new instance of the <see cref="PdfTrustedList"/> class. The caller vouches that the services come from verified lists.</summary>
    /// <param name="territoryCode">The territory of the list (<c>EU</c> for the list of trusted lists and the lists it points to).</param>
    /// <param name="issuedAt">When the list was issued.</param>
    /// <param name="nextUpdate">When the next list is due, or <see langword="null"/> for a list that will not be updated.</param>
    /// <param name="services">The trust services.</param>
    /// <param name="problems">What was skipped while reading.</param>
    /// <remarks>ETSI TS 119 612, <c>ListIssueDateTime</c> and <c>NextUpdate</c>. ISO 32000-2 §12.8.3.4.</remarks>
    public PdfTrustedList(
        string territoryCode,
        DateTimeOffset issuedAt,
        DateTimeOffset? nextUpdate,
        IEnumerable<PdfTrustService> services,
        IEnumerable<PdfTrustedListProblem> problems)
    {
        ArgumentNullException.ThrowIfNull(territoryCode);
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(problems);
        TerritoryCode = territoryCode;
        IssuedAt = issuedAt;
        NextUpdate = nextUpdate;
        Services = [.. services];
        Problems = [.. problems];
    }

    /// <summary>Gets the territory of the list: an ISO 3166-1 alpha-2 code, or <c>EU</c> for the lists reached through the list of trusted lists.</summary>
    /// <remarks>ETSI TS 119 612, <c>SchemeTerritory</c>. ISO 32000-2 §12.8.3.4.</remarks>
    public string TerritoryCode { get; }

    /// <summary>Gets when the list was issued (for lists read through the list of trusted lists, when that list was issued).</summary>
    /// <remarks>ETSI TS 119 612, <c>ListIssueDateTime</c>. ISO 32000-2 §12.8.3.4.</remarks>
    public DateTimeOffset IssuedAt { get; }

    /// <summary>
    /// Gets when the next list is due: the earliest of the lists this one was read from, or <see langword="null"/> when none will be
    /// updated. A list used after this time still counts, with a <see cref="PdfSignatureProblemKind.TrustedListExpired"/> warning.
    /// </summary>
    /// <remarks>ETSI TS 119 612, <c>NextUpdate</c>. ISO 32000-2 §12.8.3.4.</remarks>
    public DateTimeOffset? NextUpdate { get; }

    /// <summary>Gets the trust services, in list order.</summary>
    /// <remarks>ETSI TS 119 612, <c>TSPService</c>. ISO 32000-2 §12.8.3.4.</remarks>
    public IReadOnlyList<PdfTrustService> Services { get; }

    /// <summary>Gets what was skipped while reading: malformed entries, and territories whose lists could not be fetched or did not verify.</summary>
    /// <remarks>ETSI TS 119 612. ISO 32000-2 §12.8.3.4.</remarks>
    public IReadOnlyList<PdfTrustedListProblem> Problems { get; }

    /// <summary>
    /// Writes a snapshot of this list to <paramref name="cache"/>, for <see cref="OpenSnapshot"/>. The snapshot holds what was read, not the
    /// signed XML, so it cannot be verified again: keep it where only the application can write it.
    /// </summary>
    /// <param name="cache">The stream to write to.</param>
    /// <remarks>ETSI TS 119 612; ISO 32000-2 §12.8.4 (validation data kept for later).</remarks>
    public void Save(Stream cache)
    {
        ArgumentNullException.ThrowIfNull(cache);
        using var writer = new BinaryWriter(cache, Encoding.UTF8, leaveOpen: true);
        writer.Write(Magic);
        writer.Write(Version);
        writer.Write(TerritoryCode);
        WriteTime(writer, IssuedAt);
        writer.Write(NextUpdate.HasValue);
        if (NextUpdate is { } next)
        {
            WriteTime(writer, next);
        }

        writer.Write(Services.Count);
        foreach (PdfTrustService service in Services)
        {
            writer.Write(service.TerritoryCode);
            writer.Write(service.ProviderName);
            writer.Write(service.ServiceName);
            writer.Write(service.ServiceType);
            writer.Write(service.Certificates.Count);
            foreach (X509Certificate2 certificate in service.Certificates)
            {
                writer.Write(certificate.RawDataMemory.Length);
                writer.Write(certificate.RawDataMemory.Span);
            }

            writer.Write(service.History.Count);
            foreach (PdfTrustServiceStatusChange change in service.History)
            {
                writer.Write(change.StatusIdentifier);
                WriteTime(writer, change.StartsAt);
            }

            WriteStrings(writer, service.Qualifiers);
            WriteStrings(writer, service.AdditionalInformation);
            writer.Write(service.KeyIdentities.Count);
            foreach (PdfTrustServiceIdentity identity in service.KeyIdentities)
            {
                writer.Write(identity.SubjectKeyIdentifier.Length);
                writer.Write(identity.SubjectKeyIdentifier.Span);
                writer.Write(identity.SubjectName is not null);
                if (identity.SubjectName is { } subject)
                {
                    writer.Write(subject);
                }
            }
        }

        writer.Write(Problems.Count);
        foreach (PdfTrustedListProblem problem in Problems)
        {
            writer.Write(problem.TerritoryCode is not null);
            if (problem.TerritoryCode is { } territory)
            {
                writer.Write(territory);
            }

            writer.Write(problem.Message);
        }
    }

    /// <summary>
    /// Reads a snapshot <see cref="Save"/> wrote. Nothing is verified again: the snapshot is trusted as the caller stored it, so it must come
    /// from storage only the application can write.
    /// </summary>
    /// <param name="cache">The stream to read from.</param>
    /// <returns>The list.</returns>
    /// <exception cref="InvalidDataException">The stream is not a snapshot this version wrote, or is truncated.</exception>
    /// <remarks>ETSI TS 119 612; ISO 32000-2 §12.8.4.</remarks>
    public static PdfTrustedList OpenSnapshot(Stream cache)
    {
        ArgumentNullException.ThrowIfNull(cache);
        try
        {
            using var reader = new BinaryReader(cache, Encoding.UTF8, leaveOpen: true);
            if (!reader.ReadBytes(Magic.Length).AsSpan().SequenceEqual(Magic))
            {
                throw new InvalidDataException("The stream is not a trusted list snapshot.");
            }

            int version = reader.ReadInt32();
            if (version is not (1 or Version))
            {
                throw new InvalidDataException("The stream is not a trusted list snapshot.");
            }

            string territory = reader.ReadString();
            DateTimeOffset issuedAt = ReadTime(reader);
            DateTimeOffset? nextUpdate = reader.ReadBoolean() ? ReadTime(reader) : null;
            int serviceCount = ReadCount(reader);
            var services = new List<PdfTrustService>(Math.Min(serviceCount, 4096));
            for (int index = 0; index < serviceCount; index++)
            {
                string serviceTerritory = reader.ReadString();
                string provider = reader.ReadString();
                string name = reader.ReadString();
                string type = reader.ReadString();
                int certificateCount = ReadCount(reader);
                var certificates = new List<X509Certificate2>();
                for (int certificate = 0; certificate < certificateCount; certificate++)
                {
                    int length = ReadCount(reader);
                    byte[] raw = reader.ReadBytes(length);
                    if (raw.Length != length)
                    {
                        throw new EndOfStreamException();
                    }

                    X509Certificate2 loaded = X509CertificateLoader.LoadCertificate(raw);
                    _ = loaded.RawDataMemory;
                    _ = loaded.SubjectName.Name;
                    _ = loaded.Extensions.Count;
                    certificates.Add(loaded);
                }

                int changeCount = ReadCount(reader);
                var history = new List<PdfTrustServiceStatusChange>();
                for (int change = 0; change < changeCount; change++)
                {
                    history.Add(new PdfTrustServiceStatusChange(reader.ReadString(), ReadTime(reader)));
                }

                List<string> qualifiers = ReadStrings(reader);
                List<string> additional = ReadStrings(reader);
                var identities = new List<PdfTrustServiceIdentity>();
                int identityCount = version >= 2 ? ReadCount(reader) : 0;
                for (int identity = 0; identity < identityCount; identity++)
                {
                    int length = ReadCount(reader);
                    byte[] keyIdentifier = reader.ReadBytes(length);
                    if (keyIdentifier.Length != length)
                    {
                        throw new EndOfStreamException();
                    }

                    identities.Add(new PdfTrustServiceIdentity(keyIdentifier, reader.ReadBoolean() ? reader.ReadString() : null));
                }

                services.Add(new PdfTrustService(serviceTerritory, provider, name, type, certificates, history, qualifiers, additional, identities));
            }

            int problemCount = ReadCount(reader);
            var problems = new List<PdfTrustedListProblem>();
            for (int index = 0; index < problemCount; index++)
            {
                string? problemTerritory = reader.ReadBoolean() ? reader.ReadString() : null;
                problems.Add(new PdfTrustedListProblem(problemTerritory, reader.ReadString()));
            }

            return new PdfTrustedList(territory, issuedAt, nextUpdate, services, problems);
        }
        catch (Exception exception) when (exception is IOException or FormatException or CryptographicException or ArgumentException)
        {
            throw new InvalidDataException($"The trusted list snapshot is malformed: {exception.Message}", exception);
        }
    }

    /// <summary>The service that holds <paramref name="certificate"/>, preferring one granted at <paramref name="time"/>.</summary>
    internal PdfTrustService? FindService(X509Certificate2 certificate, DateTimeOffset time)
    {
        PdfTrustService? found = null;
        foreach (PdfTrustService service in Services)
        {
            if (service.Holds(certificate))
            {
                if (service.IsGrantedAt(time))
                {
                    return service;
                }

                found ??= service;
            }
        }

        return found;
    }

    /// <summary>
    /// The trust anchors the services of <paramref name="types"/> granted at <paramref name="time"/> give: their certificates, and the
    /// certificates of <paramref name="pool"/> (those a signature carries) that represent one of their keys, which is how a service identified
    /// by a certificate of the same key or by a subject key identifier alone becomes an anchor (ETSI TS 119 612 §5.5.3 and §5.6.3).
    /// </summary>
    internal IEnumerable<X509Certificate2> AnchorsAt(DateTimeOffset time, IReadOnlyList<X509Certificate2> pool, params string[] types)
    {
        foreach (PdfTrustService service in Services)
        {
            if (!types.Contains(service.ServiceType, StringComparer.OrdinalIgnoreCase) || !service.IsGrantedAt(time))
            {
                continue;
            }

            foreach (X509Certificate2 certificate in service.Certificates)
            {
                yield return certificate;
            }

            foreach (X509Certificate2 candidate in pool)
            {
                if (service.Holds(candidate))
                {
                    yield return candidate;
                }
            }
        }
    }

    private static void WriteTime(BinaryWriter writer, DateTimeOffset time)
    {
        writer.Write(time.UtcTicks);
        writer.Write((short)time.TotalOffsetMinutes);
    }

    private static DateTimeOffset ReadTime(BinaryReader reader)
    {
        long ticks = reader.ReadInt64();
        short offset = reader.ReadInt16();
        return new DateTimeOffset(ticks, TimeSpan.Zero).ToOffset(TimeSpan.FromMinutes(offset));
    }

    private static void WriteStrings(BinaryWriter writer, IReadOnlyList<string> values)
    {
        writer.Write(values.Count);
        foreach (string value in values)
        {
            writer.Write(value);
        }
    }

    private static List<string> ReadStrings(BinaryReader reader)
    {
        int count = ReadCount(reader);
        var values = new List<string>();
        for (int index = 0; index < count; index++)
        {
            values.Add(reader.ReadString());
        }

        return values;
    }

    private static int ReadCount(BinaryReader reader)
    {
        int count = reader.ReadInt32();
        return count is >= 0 and <= 1 << 24 ? count : throw new InvalidDataException("The trusted list snapshot holds an impossible count.");
    }
}
