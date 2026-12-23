using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Security;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.StructureTree;

/// <summary>
/// The structure tree of every corpus file: the hand-written well-formed files read with no diagnostic.
/// ISO 32000-2 §14.7, §14.8.
/// </summary>
public sealed class StructureCorpusTests
{
    [Theory]
    [MemberData(nameof(Corpus.WellFormedFiles), MemberType = typeof(Corpus))]
    public void A_well_formed_file_reads_its_structure_tree_with_no_diagnostics(string fileName)
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path(fileName));

        int elements = StructureWalker.Walk(document);

        int expected = fileName switch
        {
            "tagged-structure.pdf" => 18,
            "layout-tagged.pdf" => 29, // Document > Sect > H, Para > Link, FENote, Figure > Caption, Formula, Table (THead, TBody, 4 TR, 4 TH, 6 TD), NonStruct > P, Artifact
            "layout-tagged-attributes.pdf" => 57, // Document > Sect > H1, P (two Links, Figure, Span), Figure, three L with two nested L (5 L, 6 LI, 6 Lbl, 6 LBody), P, Table (4 TR, 6 TH, 6 TD), P > Span > Em, Div > P, P > Span
            "layout-two-column-tagged.pdf" => 5, // Document over four P whose lines interleave across two columns
            "text-tagged-replacements.pdf" => 11, // Document, H1, two P with ActualText and E Spans, Figure, Artifact, three P (§14.8.2.5)
            "text-tagged-sequences.pdf" => 7, // Document, five P and the Span whose Alt starts with a language escape (§14.9.2.2)
            "text-tagged-spanning.pdf" => 5, // Document, two P, an ActualText Span and an Alt Figure whose content spans both pages
            "text-tagged-spanning-image.pdf" => 4, // Document, two P and an ActualText Span over an image on page 1 and text on page 2
            "associated-files.pdf" => 1, // the structure element that carries an AF entry (§14.13.6)
            "outline-full.pdf" => 1, // the H1 an outline item's /SE points to (§12.3.3)
            "actions-all.pdf" => 1, // the P a go-to action's SD points to (§12.6.4.2)
            _ => -1,
        };
        Assert.Equal(expected, elements);
        Assert.DoesNotContain(document.Diagnostics, diagnostic => diagnostic.Severity > XRay.Pdf.Diagnostics.DiagnosticSeverity.Information);
    }
}
