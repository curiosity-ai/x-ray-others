using System.Formats.Asn1;
using System.Security.Cryptography.X509Certificates;

namespace XRay.Pdf.Signatures.Validation;

/// <summary>
/// Decides whether a signer's certificate is a qualified certificate for electronic signatures with its key in a qualified device, from
/// its QC statements and the qualifiers of the trusted list service that issued it.
/// </summary>
/// <remarks>
/// RFC 3739 §3.2.6 (the <c>qcStatements</c> extension); ETSI EN 319 412-5 (<c>id-etsi-qcs-QcCompliance</c>, <c>QcSSCD</c>, <c>QcType</c>);
/// ETSI TS 119 612 (the <c>Qualifications</c> extension's qualifiers, whose criteria lists are not evaluated here).
/// <para>ISO 32000-2 §12.8.3.4.</para>
/// </remarks>
internal static class QualifiedCertificate
{
    private const string QcStatementsOid = "1.3.6.1.5.5.7.1.3";
    private const string QcComplianceOid = "0.4.0.1862.1.1";
    private const string QcSscdOid = "0.4.0.1862.1.4";
    private const string QcTypeOid = "0.4.0.1862.1.6";
    private const string QcTypeESignOid = "0.4.0.1862.1.6.1";

    /// <summary>Whether <paramref name="signer"/>, issued under <paramref name="service"/>, is qualified for electronic signatures with a qualified device.</summary>
    public static bool IsQualified(X509Certificate2 signer, PdfTrustService service)
    {
        if (service.HasQualifier("NotQualified") || service.HasQualifier("QCNoQSCD") || service.HasQualifier("QCNoSSCD")
            || service.HasQualifier("QCForESeal") || service.HasQualifier("QCForWSA"))
        {
            return false;
        }

        Statements statements = Read(signer);
        bool compliant = statements.Compliance || service.HasQualifier("QCStatement");
        bool forSignatures = statements.ESign || service.HasQualifier("QCForESig") || service.HasAdditionalInformation("ForeSignatures");
        bool device = statements.Sscd || service.HasQualifier("QCWithQSCD") || service.HasQualifier("QCWithSSCD");
        return compliant && forSignatures && device;
    }

    /// <summary>Reads the QC statements a certificate carries; none when it has no readable <c>qcStatements</c> extension.</summary>
    internal static Statements Read(X509Certificate2 certificate)
    {
        X509Extension? extension = certificate.Extensions[QcStatementsOid];
        if (extension is null)
        {
            return default;
        }

        bool compliance = false, sscd = false, esign = false;
        try
        {
            AsnReader sequence = new AsnReader(extension.RawData, AsnEncodingRules.BER).ReadSequence();
            while (sequence.HasData)
            {
                AsnReader statement = sequence.ReadSequence();
                string id = statement.ReadObjectIdentifier();
                switch (id)
                {
                    case QcComplianceOid:
                        compliance = true;
                        break;
                    case QcSscdOid:
                        sscd = true;
                        break;
                    case QcTypeOid when statement.HasData:
                        AsnReader types = statement.ReadSequence();
                        while (types.HasData)
                        {
                            esign |= types.ReadObjectIdentifier() == QcTypeESignOid;
                        }

                        break;
                }
            }
        }
        catch (AsnContentException)
        {
            // A malformed extension states nothing that can be relied on.
            return default;
        }

        return new Statements(compliance, sscd, esign);
    }

    /// <summary>The QC statements of a certificate this validation uses.</summary>
    internal readonly record struct Statements(bool Compliance, bool Sscd, bool ESign);
}
