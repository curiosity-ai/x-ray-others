using System.Buffers.Binary;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Fonts;
using XRay.Pdf.Fonts.OpenType;
using XRay.Pdf.TestSupport;

namespace XRay.Pdf.Tests.Fonts;

/// <summary>
/// The work bound of OpenType lookups on damaged tables: every contextual rule and lookup record examined is charged to
/// the run's budget, so a table that names tens of thousands of them positions a run in bounded work.
/// </summary>
public sealed class LayoutWorkBoundTests
{
    [Fact]
    public void A_context_lookup_with_thousands_of_unusable_records_examines_no_more_than_the_budget()
    {
        // OpenType "GPOS — Glyph Positioning Table", lookup type 7 format 3: one input glyph, covered whatever it is, and 16,000
        // PosLookupRecords that all name a sequence index past the input. Before the fix each glyph examined every record uncharged:
        // 48 glyphs × 16,000 records. Now the run's budget, 48 × 512 for one lookup, bounds them.
        const int records = 16_000;
        LayoutTable gpos = LayoutTable.ReadPositioning(ContextTable(records))!;
        GlyphBuffer buffer = GlyphBuffer.Rent();
        for (int index = 0; index < 48; index++)
        {
            buffer.Add(new ShapingGlyph { Glyph = index, Cluster = index, Mask = ShapePlan.Global, Class = GdefTable.BaseGlyph, XAdvance = 500 });
        }

        int steps = OpenTypeShaper.ApplyPositioning(gpos, null, 1, [new LookupStep(0, ShapePlan.Global)], buffer, rightToLeft: false);

        Assert.InRange(steps, 1, 48 * OpenTypeShaper.BudgetPerGlyph);
        Assert.All(Enumerable.Range(0, buffer.Length), index => Assert.Equal(500, buffer[index].XAdvance));
        GlyphBuffer.Return(buffer);
    }

    [Fact]
    public void Shaping_that_runs_out_of_the_budget_reports_it_once_through_the_font_s_document()
    {
        // Issue 991 upstream: the dist feature's one lookup is a context positioning subtable (type 7, format 3) covering "a" with 12,000
        // records that all name a sequence index past its one-glyph input, more than the budget of a short run (1,024 steps).
        using PdfDocument document = PdfDocument.Create();
        PdfCanvasFont font = document.EmbedTrueTypeFont(PositioningTestFont.Build(PositioningTestFont.ExhaustingGpos(12_000)));

        ShapedText shaped = font.Shape("aaaa", TextShaping.Default);
        double width = font.MeasureWidth("aaaa", 10, TextShaping.Default);

        Assert.Equal(4, shaped.Glyphs.Length);
        Assert.Equal(4 * PositioningTestFont.Width(PositioningTestFont.Letter('a')) * 10 / 1000.0, width, 9);
        Diagnostic diagnostic = Assert.Single(document.Diagnostics, diagnostic => diagnostic.Kind == FontDiagnostics.ShapingBudgetExhausted);
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.Contains("GPOS", diagnostic.Message, StringComparison.Ordinal);
        Assert.NotNull(diagnostic.ObjectReference);

        // The character API's kerning positions each pair with the same lookups, and reports through the same document.
        using PdfDocument kerned = PdfDocument.Create();
        PdfCanvasFont kernedFont = kerned.EmbedTrueTypeFont(PositioningTestFont.Build(PositioningTestFont.ExhaustingGpos(12_000)));
        _ = kernedFont.MeasureWidth("aa", 10, kerning: true);
        Assert.Single(kerned.Diagnostics, diagnostic => diagnostic.Kind == FontDiagnostics.ShapingBudgetExhausted);

        using PdfDocument strict = PdfDocument.Create(new PdfOptions().UseStrict());
        PdfCanvasFont strictFont = strict.EmbedTrueTypeFont(PositioningTestFont.Build(PositioningTestFont.ExhaustingGpos(12_000)));
        DiagnosticException thrown = Assert.Throws<DiagnosticException>(() => strictFont.Shape("aaaa", TextShaping.Default));
        Assert.Equal(FontDiagnostics.ShapingBudgetExhausted, thrown.Diagnostic.Kind);
    }

    [Fact]
    public void Shaping_within_the_budget_reports_nothing()
    {
        // The same lookup with 100 records: 400 steps for four glyphs, within the run's 1,024.
        using PdfDocument document = PdfDocument.Create();
        PdfCanvasFont font = document.EmbedTrueTypeFont(PositioningTestFont.Build(PositioningTestFont.ExhaustingGpos(100)));

        _ = font.Shape("aaaa", TextShaping.Default);
        _ = font.Shape("to te ava", TextShaping.Default);

        Assert.DoesNotContain(document.Diagnostics, diagnostic => diagnostic.Kind == FontDiagnostics.ShapingBudgetExhausted);
    }

    [Fact]
    public void The_applier_reports_whether_its_budget_ran_out()
    {
        LayoutTable gpos = LayoutTable.ReadPositioning(ContextTable(16_000))!;
        GlyphBuffer buffer = GlyphBuffer.Rent();
        for (int index = 0; index < 48; index++)
        {
            buffer.Add(new ShapingGlyph { Glyph = index, Cluster = index, Mask = ShapePlan.Global, Class = GdefTable.BaseGlyph, XAdvance = 500 });
        }

        OpenTypeShaper.ApplyPositioning(gpos, null, 1, [new LookupStep(0, ShapePlan.Global)], buffer, rightToLeft: false, out bool exhausted);
        GlyphBuffer.Return(buffer);
        Assert.True(exhausted);

        LayoutTable few = LayoutTable.ReadPositioning(ContextTable(8))!;
        buffer = GlyphBuffer.Rent();
        buffer.Add(new ShapingGlyph { Glyph = 1, Mask = ShapePlan.Global, Class = GdefTable.BaseGlyph, XAdvance = 500 });
        OpenTypeShaper.ApplyPositioning(few, null, 1, [new LookupStep(0, ShapePlan.Global)], buffer, rightToLeft: false, out exhausted);
        GlyphBuffer.Return(buffer);
        Assert.False(exhausted);
    }

    /// <summary>A GPOS table with one context positioning lookup (type 7, format 3) of <paramref name="records"/> unusable records.</summary>
    private static byte[] ContextTable(int records)
    {
        const int subtable = 22;
        int coverage = 8 + (records * 4);
        byte[] table = new byte[subtable + coverage + 10];
        void Put(int at, int value) => BinaryPrimitives.WriteUInt16BigEndian(table.AsSpan(at), (ushort)value);

        Put(0, 1); // version 1.0, no script or feature list
        Put(8, 10); // LookupList
        Put(10, 1);
        Put(12, 4); // the lookup at 14
        Put(14, 7); // context positioning, no flags, one subtable at 22
        Put(18, 1);
        Put(20, subtable - 14);
        Put(subtable, 3); // format 3: one input glyph, the record count, its coverage
        Put(subtable + 2, 1);
        Put(subtable + 4, records);
        Put(subtable + 6, coverage);
        for (int record = 0; record < records; record++)
        {
            Put(subtable + 8 + (record * 4), 1); // sequence index 1 of a one-glyph input, lookup 0
        }

        Put(subtable + coverage, 2); // coverage format 2: glyphs 0 to 65535
        Put(subtable + coverage + 2, 1);
        Put(subtable + coverage + 6, 0xFFFF);
        return table;
    }
}
