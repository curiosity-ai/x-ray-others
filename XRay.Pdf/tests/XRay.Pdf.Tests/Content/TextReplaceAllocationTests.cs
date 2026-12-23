using XRay.Pdf.Content;
using XRay.Pdf.Graphics;
using XRay.Pdf.Objects;
using XRay.Pdf.Tests.Document;
using XRay.Pdf.TestSupport;
using XRay.Pdf.Text.Editing;

namespace XRay.Pdf.Tests.Content;

/// <summary>
/// The text edit editor runs over every operator of a page, so on a page without the match it allocates nothing per glyph or operator
/// once warm (issue 641 upstream; CLAUDE.md, "Code conventions"). <c>TextReplaceBenchmarks</c> is the measuring half. A run has a small fixed
/// cost of the interpreter's own (the content names a font no resources hold, which it reports once per run), so the test proves the
/// editor's share does not grow with the content: four times the operators and glyphs allocate the same.
/// </summary>
[Collection(HeavyTestCollection.Name)]
public sealed class TextReplaceAllocationTests
{
    [Fact]
    public void Looking_for_a_match_the_content_does_not_hold_allocates_nothing_per_operator_or_glyph()
    {
        byte[] block = [.. ContentSamples.TextHeavy(5_000), .. "\n"u8, .. ContentSamples.PathHeavy(64 * 1024), .. "\n"u8];
        ReadOnlyMemory<byte> small = block;
        ReadOnlyMemory<byte> large = (byte[])[.. block, .. block, .. block, .. block];
        using PdfDocument document = PdfDocument.Create();
        var session = new TextEditSession(document, new PdfTextReplaceOptions());
        TextEditMatch match = TextEditMatch.OfGlyph(0xFFFF, new PathPoint(-500, -500), document.Pages[0].ExtractText());
        Assert.True(session.Prepare([match]));
        var editor = new TextEditEditor(session);
        editor.Configure(new CosDictionary(), null);
        int written = 0;

        Action rewriteSmall = () => written = ContentRewriting.RewriteBytes(small, document, editor, ContentInterpreter.DefaultOptions).Length;
        Action rewriteLarge = () => written = ContentRewriting.RewriteBytes(large, document, editor, ContentInterpreter.DefaultOptions).Length;

        // Dynamic PGO's instrumented tier allocates 48 bytes more per run than the final tier (408 against 456 here, none of it
        // per operator or glyph; with DOTNET_TieredPGO=0 every run is 408). It lasts a few dozen runs, starting around the fiftieth,
        // so it can cover every measured call of whichever size is measured then, small or large depending on timing. Measuring both
        // sizes again after it and keeping the fewest bytes each allocated rides it out; a cost per operator or glyph would show in
        // every round, so the sizes never come to agree.
        long once = long.MaxValue;
        long four = long.MaxValue;
        for (int round = 0; round < 4 && (round == 0 || once != four); round++)
        {
            once = Math.Min(once, Allocations.Measure(rewriteSmall, 20));
            four = Math.Min(four, Allocations.Measure(rewriteLarge, 20));
        }

        Assert.Equal(large.Length, written);
        Assert.False(match.Anchored);
        Assert.Equal(once, four);
        Assert.True(four < 1024, $"A run allocated {four} bytes.");
    }
}
