using System.Text;

namespace XRay.Pdf.Tests.Writing;

/// <summary>
/// One complete UN/CEFACT Cross Industry Invoice (CII D16B) per Factur-X 1.0 and ZUGFeRD 2.x profile, valid against that
/// profile's schema and Schematron rules (EN 16931 business rules, and the XRechnung CIUS rules for
/// <see cref="PdfInvoiceProfile.XRechnung"/>), for the Mustang validator to check whole hybrid invoices.
/// </summary>
/// <remarks>
/// <para>
/// The invoice is the same in every profile: one line of 10 units at 10.00 EUR, standard-rated VAT at 19 %, 119.00 EUR due. Each
/// profile carries only the elements its schema allows, in the schema's order: MINIMUM the header and totals; BASIC WL adds the
/// addresses, the VAT breakdown and the payment terms; BASIC adds the line; EN 16931 and EXTENDED add the seller contact, the
/// electronic addresses and the payment means; XRECHNUNG adds the buyer reference (Leitweg-ID) and the business process, which
/// that CIUS requires.
/// </para>
/// <para>
/// Each profile is named by its <c>GuidelineSpecifiedDocumentContextParameter</c>, which the validator matches against the
/// <c>fx:ConformanceLevel</c> of the XMP packet.
/// </para>
/// </remarks>
internal static class CiiInvoices
{
    /// <summary>The CII XML of the sample invoice in <paramref name="profile"/>, UTF-8 encoded.</summary>
    public static byte[] For(PdfInvoiceProfile profile)
    {
        bool basicWl = profile != PdfInvoiceProfile.Minimum;
        bool lines = basicWl && profile != PdfInvoiceProfile.BasicWl;
        bool comfort = lines && profile != PdfInvoiceProfile.Basic;
        bool xrechnung = profile == PdfInvoiceProfile.XRechnung;

        var xml = new StringBuilder();
        xml.Append("""
            <?xml version="1.0" encoding="UTF-8"?>
            <rsm:CrossIndustryInvoice xmlns:rsm="urn:un:unece:uncefact:data:standard:CrossIndustryInvoice:100" xmlns:ram="urn:un:unece:uncefact:data:standard:ReusableAggregateBusinessInformationEntity:100" xmlns:udt="urn:un:unece:uncefact:data:standard:UnqualifiedDataType:100" xmlns:qdt="urn:un:unece:uncefact:data:standard:QualifiedDataType:100">
              <rsm:ExchangedDocumentContext>

            """);
        if (xrechnung)
        {
            xml.Append("""
                    <ram:BusinessProcessSpecifiedDocumentContextParameter><ram:ID>urn:fdc:peppol.eu:2017:poacc:billing:01:1.0</ram:ID></ram:BusinessProcessSpecifiedDocumentContextParameter>

                """);
        }

        xml.Append($"""
                <ram:GuidelineSpecifiedDocumentContextParameter><ram:ID>{Guideline(profile)}</ram:ID></ram:GuidelineSpecifiedDocumentContextParameter>
              </rsm:ExchangedDocumentContext>
              <rsm:ExchangedDocument>
                <ram:ID>INV-2026-0042</ram:ID>
                <ram:TypeCode>380</ram:TypeCode>
                <ram:IssueDateTime><udt:DateTimeString format="102">20261129</udt:DateTimeString></ram:IssueDateTime>
              </rsm:ExchangedDocument>
              <rsm:SupplyChainTradeTransaction>

            """);
        if (lines)
        {
            xml.Append("""
                    <ram:IncludedSupplyChainTradeLineItem>
                      <ram:AssociatedDocumentLineDocument><ram:LineID>1</ram:LineID></ram:AssociatedDocumentLineDocument>
                      <ram:SpecifiedTradeProduct><ram:Name>Printed manual</ram:Name></ram:SpecifiedTradeProduct>
                      <ram:SpecifiedLineTradeAgreement>
                        <ram:NetPriceProductTradePrice><ram:ChargeAmount>10.00</ram:ChargeAmount></ram:NetPriceProductTradePrice>
                      </ram:SpecifiedLineTradeAgreement>
                      <ram:SpecifiedLineTradeDelivery><ram:BilledQuantity unitCode="C62">10</ram:BilledQuantity></ram:SpecifiedLineTradeDelivery>
                      <ram:SpecifiedLineTradeSettlement>
                        <ram:ApplicableTradeTax><ram:TypeCode>VAT</ram:TypeCode><ram:CategoryCode>S</ram:CategoryCode><ram:RateApplicablePercent>19.00</ram:RateApplicablePercent></ram:ApplicableTradeTax>
                        <ram:SpecifiedTradeSettlementLineMonetarySummation><ram:LineTotalAmount>100.00</ram:LineTotalAmount></ram:SpecifiedTradeSettlementLineMonetarySummation>
                      </ram:SpecifiedLineTradeSettlement>
                    </ram:IncludedSupplyChainTradeLineItem>

                """);
        }

        xml.Append("""
                <ram:ApplicableHeaderTradeAgreement>

            """);
        if (xrechnung)
        {
            xml.Append("""
                      <ram:BuyerReference>04011000-12345-34</ram:BuyerReference>

                """);
        }

        xml.Append("""
                  <ram:SellerTradeParty>
                    <ram:Name>Broadside Test Seller GmbH</ram:Name>
                    <ram:SpecifiedLegalOrganization><ram:ID>HRB 12345</ram:ID></ram:SpecifiedLegalOrganization>

            """);
        if (comfort)
        {
            xml.Append("""
                        <ram:DefinedTradeContact>
                          <ram:PersonName>Erika Mustermann</ram:PersonName>
                          <ram:TelephoneUniversalCommunication><ram:CompleteNumber>+49 30 1234567</ram:CompleteNumber></ram:TelephoneUniversalCommunication>
                          <ram:EmailURIUniversalCommunication><ram:URIID>billing@seller.example</ram:URIID></ram:EmailURIUniversalCommunication>
                        </ram:DefinedTradeContact>

                """);
        }

        xml.Append(basicWl
            ? """
                    <ram:PostalTradeAddress><ram:PostcodeCode>10115</ram:PostcodeCode><ram:LineOne>Invalidenstrasse 1</ram:LineOne><ram:CityName>Berlin</ram:CityName><ram:CountryID>DE</ram:CountryID></ram:PostalTradeAddress>

            """
            : """
                    <ram:PostalTradeAddress><ram:CountryID>DE</ram:CountryID></ram:PostalTradeAddress>

            """);
        if (comfort)
        {
            xml.Append("""
                        <ram:URIUniversalCommunication><ram:URIID schemeID="EM">billing@seller.example</ram:URIID></ram:URIUniversalCommunication>

                """);
        }

        xml.Append("""
                    <ram:SpecifiedTaxRegistration><ram:ID schemeID="VA">DE123456789</ram:ID></ram:SpecifiedTaxRegistration>
                  </ram:SellerTradeParty>
                  <ram:BuyerTradeParty>
                    <ram:Name>Broadside Test Buyer AG</ram:Name>

            """);
        if (basicWl)
        {
            xml.Append("""
                        <ram:PostalTradeAddress><ram:PostcodeCode>80331</ram:PostcodeCode><ram:LineOne>Marienplatz 8</ram:LineOne><ram:CityName>Muenchen</ram:CityName><ram:CountryID>DE</ram:CountryID></ram:PostalTradeAddress>

                """);
        }

        if (comfort)
        {
            xml.Append("""
                        <ram:URIUniversalCommunication><ram:URIID schemeID="EM">invoices@buyer.example</ram:URIID></ram:URIUniversalCommunication>

                """);
        }

        xml.Append("""
                  </ram:BuyerTradeParty>
                </ram:ApplicableHeaderTradeAgreement>

            """);
        xml.Append(basicWl
            ? """
                <ram:ApplicableHeaderTradeDelivery>
                  <ram:ActualDeliverySupplyChainEvent><ram:OccurrenceDateTime><udt:DateTimeString format="102">20261127</udt:DateTimeString></ram:OccurrenceDateTime></ram:ActualDeliverySupplyChainEvent>
                </ram:ApplicableHeaderTradeDelivery>

            """
            : """
                <ram:ApplicableHeaderTradeDelivery/>

            """);
        xml.Append("""
                <ram:ApplicableHeaderTradeSettlement>
                  <ram:InvoiceCurrencyCode>EUR</ram:InvoiceCurrencyCode>

            """);
        if (comfort)
        {
            xml.Append("""
                      <ram:SpecifiedTradeSettlementPaymentMeans>
                        <ram:TypeCode>58</ram:TypeCode>
                        <ram:PayeePartyCreditorFinancialAccount><ram:IBANID>DE02120300000000202051</ram:IBANID></ram:PayeePartyCreditorFinancialAccount>
                      </ram:SpecifiedTradeSettlementPaymentMeans>

                """);
        }

        if (basicWl)
        {
            xml.Append("""
                      <ram:ApplicableTradeTax>
                        <ram:CalculatedAmount>19.00</ram:CalculatedAmount>
                        <ram:TypeCode>VAT</ram:TypeCode>
                        <ram:BasisAmount>100.00</ram:BasisAmount>
                        <ram:CategoryCode>S</ram:CategoryCode>
                        <ram:RateApplicablePercent>19.00</ram:RateApplicablePercent>
                      </ram:ApplicableTradeTax>
                      <ram:SpecifiedTradePaymentTerms>
                        <ram:Description>Payable within 30 days</ram:Description>
                        <ram:DueDateDateTime><udt:DateTimeString format="102">20261229</udt:DateTimeString></ram:DueDateDateTime>
                      </ram:SpecifiedTradePaymentTerms>

                """);
        }

        xml.Append("""
                  <ram:SpecifiedTradeSettlementHeaderMonetarySummation>

            """);
        if (basicWl)
        {
            xml.Append("""
                        <ram:LineTotalAmount>100.00</ram:LineTotalAmount>

                """);
        }

        xml.Append("""
                    <ram:TaxBasisTotalAmount>100.00</ram:TaxBasisTotalAmount>
                    <ram:TaxTotalAmount currencyID="EUR">19.00</ram:TaxTotalAmount>
                    <ram:GrandTotalAmount>119.00</ram:GrandTotalAmount>
                    <ram:DuePayableAmount>119.00</ram:DuePayableAmount>
                  </ram:SpecifiedTradeSettlementHeaderMonetarySummation>
                </ram:ApplicableHeaderTradeSettlement>
              </rsm:SupplyChainTradeTransaction>
            </rsm:CrossIndustryInvoice>

            """);
        return Encoding.UTF8.GetBytes(xml.ToString());
    }

    /// <summary>The specification identifier (BT-24) of each profile.</summary>
    private static string Guideline(PdfInvoiceProfile profile) => profile switch
    {
        PdfInvoiceProfile.Minimum => "urn:factur-x.eu:1p0:minimum",
        PdfInvoiceProfile.BasicWl => "urn:factur-x.eu:1p0:basicwl",
        PdfInvoiceProfile.Basic => "urn:cen.eu:en16931:2017#compliant#urn:factur-x.eu:1p0:basic",
        PdfInvoiceProfile.EN16931 => "urn:cen.eu:en16931:2017",
        PdfInvoiceProfile.Extended => "urn:cen.eu:en16931:2017#conformant#urn:factur-x.eu:1p0:extended",
        PdfInvoiceProfile.XRechnung => "urn:cen.eu:en16931:2017#compliant#urn:xeinkauf.de:kosit:xrechnung_3.0",
        _ => throw new ArgumentOutOfRangeException(nameof(profile), profile, null),
    };
}
