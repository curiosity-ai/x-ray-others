using System.Globalization;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Parsing;

/// <summary>
/// Checks a linearized file's parts against its cross-reference sections and hint tables (Annex F, F.3), and an appended update
/// against the hints (Annex G, G.7). Both only report: nothing here changes how an object is found or read.
/// </summary>
/// <remarks>
/// <para>
/// The structure check uses what the cross-reference sections and hint tables already hold, never an object's bytes: the original
/// revision is a first-page section and a main section (F.3.1, F.3.4, F.3.11); the first-page section is one run of numbers with no
/// free entry, the linearization parameter dictionary first and the primary hint stream in it (F.3.4, F.3.6); the main section is
/// numbered from 1 without gaps, below every first-page number (F.3.1); <c>O</c> is in the first-page section and inside the first
/// page the page offset table places (F.3.7, Table F.3 item 2), and <c>E</c> is where the first page ends (Table F.1); every
/// other page starts with its page object, after the first page, where its hint places it (F.3.8, Table F.4); every shared object
/// group starts with its first object (F.3.9, Table F.6); <c>T</c> is the main section (Table F.1).
/// </para>
/// <para>ISO 32000-2 Annex F.3, Annex F.3.1, Annex F.3.4 to Annex F.3.11, Annex F.4.2, Annex F.4.3 and Annex G.7.</para>
/// </remarks>
internal static class LinearizationChecker
{
    /// <summary>Runs the structure check and reports each problem as a <c>LinearizationStructureInvalid</c> diagnostic.</summary>
    /// <param name="linearization">The linearization information.</param>
    /// <param name="context">The document's cross-reference information and diagnostics.</param>
    /// <returns>What does not hold, or an empty list.</returns>
    public static IReadOnlyList<string> CheckAndReport(PdfLinearization linearization, LinearizationCheckContext context)
    {
        IReadOnlyList<string> problems = CheckStructure(context.CrossReference, context.FileLength, context.HeaderOffset, linearization, linearization.Hints);
        foreach (string problem in problems)
        {
            context.Diagnostics.Report(FileStructureDiagnostics.LinearizationStructureInvalid, DiagnosticSeverity.Information, problem, objectReference: context.Reference);
        }

        return problems;
    }

    /// <summary>Finds the outdated objects and reports them in one <c>LinearizationHintsOutdated</c> diagnostic.</summary>
    /// <param name="linearization">The linearization information.</param>
    /// <param name="context">The document's cross-reference information and diagnostics.</param>
    /// <returns>The outdated object numbers, or an empty list.</returns>
    public static IReadOnlyList<int> FindAndReportOutdated(PdfLinearization linearization, LinearizationCheckContext context)
    {
        // The update is checked against every table the hints have, the optional ones included.
        PdfLinearizationHints.UseOptionalTables();
        IReadOnlyList<int> outdated = FindOutdated(context.CrossReference, linearization.Hints);
        if (outdated.Count > 0)
        {
            context.Diagnostics.Report(FileStructureDiagnostics.LinearizationHintsOutdated, DiagnosticSeverity.Information, Describe(outdated), objectReference: context.Reference);
        }

        return outdated;
    }

    /// <summary>The most object numbers an outdated-hints diagnostic lists.</summary>
    private const int ListedObjects = 10;

    /// <summary>How far past a classic main section's <c>xref</c> keyword <c>T</c> may point: the keyword and the subsection header line.</summary>
    private const long TableHeaderSlack = 64;

    /// <summary>
    /// Checks the parts of a linearized file that has not been updated. An updated file (more than one revision, or a length other
    /// than <c>L</c>) is read as an ordinary file (G.7), and is not checked: <see cref="FindOutdated"/> checks its hints instead.
    /// </summary>
    /// <param name="crossReference">The cross-reference information, read completely.</param>
    /// <param name="fileLength">The length of the file.</param>
    /// <param name="headerOffset">The absolute offset of the header.</param>
    /// <param name="linearization">The linearization information.</param>
    /// <param name="hints">The hint tables, or <see langword="null"/> when they cannot be read (their own diagnostic says why).</param>
    /// <returns>What does not hold, or an empty list.</returns>
    public static IReadOnlyList<string> CheckStructure(CrossReference crossReference, long fileLength, long headerOffset, PdfLinearization linearization, PdfLinearizationHints? hints)
    {
        var problems = new List<string>();
        if (crossReference.Revisions.Count != 1 || linearization.FileLength != fileLength)
        {
            return problems;
        }

        XrefRevision original = crossReference.Revisions[0];
        if (!original.IsLinearizedPair)
        {
            problems.Add("The original revision is not one first-page cross-reference section followed by one main section (F.3.1, F.3.4).");
            return problems;
        }

        // A hybrid-reference file adds a cross-reference stream to a section (§7.5.8.4); its parts are not checked.
        if (original.Sections.Count != 2)
        {
            return problems;
        }

        XrefSection firstPage = original.Sections[0];
        XrefSection main = original.Sections[1];
        int[] firstNumbers = [.. firstPage.Entries.Where(static entry => entry.Value.Kind != XrefEntryKind.Free).Select(static entry => entry.Key).Order()];
        int[] mainNumbers = [.. main.Entries.Where(static entry => entry.Value.Kind != XrefEntryKind.Free).Select(static entry => entry.Key).Order()];
        if (firstNumbers.Length == 0)
        {
            problems.Add("The first-page cross-reference section lists no object (F.3.4).");
            return problems;
        }

        if (firstPage.Entries.Values.Any(static entry => entry.Kind == XrefEntryKind.Free) || firstNumbers[^1] - firstNumbers[0] + 1 != firstNumbers.Length)
        {
            problems.Add("The first-page cross-reference section is not a single run of numbers without free entries (F.3.4).");
        }

        if (mainNumbers.Length > 0 && (mainNumbers[0] != 1 || mainNumbers[^1] != mainNumbers.Length))
        {
            problems.Add("The main cross-reference section's objects are not numbered consecutively from 1 (F.3.1, F.3.11).");
        }

        if (mainNumbers.Length > 0 && mainNumbers[^1] >= firstNumbers[0])
        {
            problems.Add("The first-page objects are not numbered after the objects of the main cross-reference section (F.3.1).");
        }

        if (linearization.Reference.ObjectNumber != firstNumbers[0])
        {
            problems.Add("The linearization parameter dictionary is not the first object of the first-page cross-reference section (F.3.4).");
        }

        // F.3.6 gives the hint streams the last numbers, but F.3.1 lets them be numbered out of sequence, and qpdf (validated against
        // Acrobat) does: only their being in the first-page section is checked.
        long[] hintStreams = HintStreams(linearization);
        if (hintStreams.Length < 2 || NumberAt(firstPage, hintStreams[0]) is null)
        {
            problems.Add("The first-page cross-reference section has no object at the primary hint stream's offset, H[0] (F.3.4, F.3.6).");
        }

        int first = linearization.FirstPageObjectNumber;
        if (!firstPage.Entries.TryGetValue(first, out XrefEntry firstEntry) || firstEntry.Kind != XrefEntryKind.InUse)
        {
            problems.Add("The first page's page object, O, is not an uncompressed object of the first-page cross-reference section (F.3.1, F.3.7).");
        }
        else if (hints is { Pages.Count: > 0 }
            && (headerOffset + firstEntry.Offset < hints.Pages[0].Offset || headerOffset + firstEntry.Offset >= hints.Pages[0].Offset + hints.Pages[0].Length))
        {
            // Table F.3 item 2 names the page object's location, but Acrobat gives the first object of the first page's group,
            // which may precede it; only that the page object is inside the hinted first page is checked.
            problems.Add("The page offset hint table's first page does not hold the first page's page object, O (Table F.3, item 2).");
        }

        if (hints is { Pages.Count: > 0 })
        {
            CheckPages(problems, main, headerOffset, linearization, hints);
        }

        CheckMainSection(problems, main, headerOffset, linearization);
        return problems;
    }

    /// <summary>The objects an appended update redefines that the first-page section or the hints describe (G.7).</summary>
    /// <param name="crossReference">The cross-reference information, read completely.</param>
    /// <param name="hints">The hint tables, or <see langword="null"/>.</param>
    /// <returns>The object numbers, in order; empty when the file has no update or the update leaves them alone.</returns>
    public static IReadOnlyList<int> FindOutdated(CrossReference crossReference, PdfLinearizationHints? hints)
    {
        IReadOnlyList<XrefRevision> revisions = crossReference.Revisions;
        if (revisions.Count < 2 || !revisions[0].IsLinearizedPair)
        {
            return [];
        }

        var updated = new SortedSet<int>();
        for (int revision = 1; revision < revisions.Count; revision++)
        {
            foreach (XrefSection section in revisions[revision].Sections)
            {
                updated.UnionWith(section.Entries.Keys.Where(static number => number > 0));
            }
        }

        var outdated = new List<int>();
        IReadOnlyDictionary<int, XrefEntry> firstPage = revisions[0].Sections[0].Entries;
        List<(long First, long End)> runs = Runs(hints);
        foreach (int number in updated)
        {
            if (firstPage.ContainsKey(number) || Covers(runs, number))
            {
                outdated.Add(number);
            }
        }

        return outdated;
    }

    /// <summary>The message of the outdated-hints diagnostic.</summary>
    /// <param name="outdated">The outdated objects.</param>
    /// <returns>The message.</returns>
    public static string Describe(IReadOnlyList<int> outdated)
    {
        string listed = string.Join(", ", outdated.Take(ListedObjects).Select(static number => number.ToString(CultureInfo.InvariantCulture)));
        string more = outdated.Count > ListedObjects ? ", …" : string.Empty;
        return $"An update appended to the linearized file changes {outdated.Count} object(s) its first-page section or hint tables describe ({listed}{more}); the hints no longer describe them, and they are read through the update (G.7).";
    }

    /// <summary>Every page after the first starts with its page object where the hints place it, after the first page; <c>E</c> ends the first page.</summary>
    private static void CheckPages(List<string> problems, XrefSection main, long headerOffset, PdfLinearization linearization, PdfLinearizationHints hints)
    {
        PdfPageHint firstPage = hints.Pages[0];
        long firstPageEnd = firstPage.Offset + firstPage.Length;
        if (linearization.Dictionary.TryGetValue(PdfLinearization.Names.E, out Objects.CosObject? e)
            && e is Objects.CosInteger { Value: var end }
            && headerOffset + end != firstPageEnd)
        {
            problems.Add("The linearization parameter dictionary's E is not where the page offset hint table ends the first page (Table F.1, Table F.4 item 2).");
        }

        for (int page = 1; page < hints.Pages.Count; page++)
        {
            PdfPageHint hint = hints.Pages[page];
            if (!main.Entries.TryGetValue(hint.FirstObjectNumber, out XrefEntry entry) || entry.Kind != XrefEntryKind.InUse || headerOffset + entry.Offset != hint.Offset)
            {
                problems.Add(string.Create(CultureInfo.InvariantCulture, $"Page {page} does not start with its page object, object {hint.FirstObjectNumber}, where the page offset hint table places it (F.3.8, Table F.4)."));
                return;
            }

            if (hint.Offset < firstPageEnd)
            {
                problems.Add(string.Create(CultureInfo.InvariantCulture, $"Page {page} is stored before the end of the first page (F.3.8)."));
                return;
            }
        }

        int sharedIndex = 0;
        foreach (PdfSharedObjectHint group in hints.SharedObjects)
        {
            bool inFirstPage = group.Offset >= firstPage.Offset && group.Offset < firstPageEnd;
            if (!inFirstPage
                && (!main.Entries.TryGetValue(group.FirstObjectNumber, out XrefEntry entry) || entry.Kind != XrefEntryKind.InUse || headerOffset + entry.Offset != group.Offset))
            {
                problems.Add(string.Create(CultureInfo.InvariantCulture, $"Shared object group {sharedIndex} does not start with object {group.FirstObjectNumber} where the shared object hint table places it (F.3.9, Table F.6)."));
                return;
            }

            sharedIndex++;
        }
    }

    /// <summary>
    /// <c>T</c> gives the main section: its cross-reference stream, or just past a classic table's <c>xref</c> keyword (Table F.1).
    /// qpdf (validated against Acrobat) points at the white-space before a cross-reference stream's header, which is accepted too.
    /// </summary>
    private static void CheckMainSection(List<string> problems, XrefSection main, long headerOffset, PdfLinearization linearization)
    {
        if (!linearization.Dictionary.TryGetValue(PdfLinearization.Names.T, out Objects.CosObject? t) || t is not Objects.CosInteger { Value: var offset })
        {
            return;
        }

        long position = headerOffset + offset;
        bool matches = main.Kind == XrefSectionKind.Stream
            ? position == main.Offset || position == main.Offset - 1
            : position > main.Offset && position - main.Offset <= TableHeaderSlack;
        if (!matches)
        {
            problems.Add("The linearization parameter dictionary's T does not give the main cross-reference section (Table F.1).");
        }
    }

    /// <summary>The object of <paramref name="section"/> whose entry gives <paramref name="offset"/>, relative to the header.</summary>
    private static int? NumberAt(XrefSection section, long offset)
    {
        foreach ((int number, XrefEntry entry) in section.Entries)
        {
            if (entry.Kind == XrefEntryKind.InUse && entry.Offset == offset)
            {
                return number;
            }
        }

        return null;
    }

    private static long[] HintStreams(PdfLinearization linearization) =>
        linearization.Dictionary.TryGetValue(PdfLinearization.Names.H, out Objects.CosObject? h) && h is Objects.CosArray array
            ? [.. array.OfType<Objects.CosInteger>().Select(static item => item.Value)]
            : [];

    /// <summary>Every run of object numbers the hints describe, merged and in order: each <c>[First, End)</c>.</summary>
    private static List<(long First, long End)> Runs(PdfLinearizationHints? hints)
    {
        var runs = new List<(long First, long End)>();
        if (hints is null)
        {
            return runs;
        }

        runs.AddRange(hints.Pages.Select(static page => ((long)page.FirstObjectNumber, (long)page.FirstObjectNumber + page.ObjectCount)));
        runs.AddRange(hints.SharedObjects.Select(static group => ((long)group.FirstObjectNumber, (long)group.FirstObjectNumber + group.ObjectCount)));
        runs.AddRange(hints.OptionalGroups().Select(static group => ((long)group.FirstObjectNumber, (long)group.FirstObjectNumber + group.ObjectCount)));
        runs.Sort();
        var merged = new List<(long First, long End)>(runs.Count);
        foreach ((long first, long end) in runs)
        {
            if (merged.Count > 0 && first <= merged[^1].End)
            {
                merged[^1] = (merged[^1].First, Math.Max(merged[^1].End, end));
            }
            else
            {
                merged.Add((first, end));
            }
        }

        return merged;
    }

    /// <summary>Whether one of the merged, ordered <paramref name="runs"/> holds <paramref name="number"/>.</summary>
    private static bool Covers(List<(long First, long End)> runs, int number)
    {
        int low = 0;
        int high = runs.Count - 1;
        while (low <= high)
        {
            int middle = low + ((high - low) / 2);
            if (number < runs[middle].First)
            {
                high = middle - 1;
            }
            else if (number >= runs[middle].End)
            {
                low = middle + 1;
            }
            else
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>What the structure and update checks of a linearized file need from the document that read it.</summary>
/// <remarks>ISO 32000-2 Annex F.3 and Annex G.7.</remarks>
internal sealed class LinearizationCheckContext
{
    /// <summary>Initializes a new instance of the <see cref="LinearizationCheckContext"/> class.</summary>
    /// <param name="crossReference">The document's cross-reference information.</param>
    /// <param name="fileLength">The length of the file.</param>
    /// <param name="headerOffset">The absolute offset of the header.</param>
    /// <param name="reference">The linearization parameter dictionary's reference, which the diagnostics name.</param>
    /// <param name="diagnostics">The document's diagnostics.</param>
    public LinearizationCheckContext(CrossReference crossReference, long fileLength, long headerOffset, CosReference reference, DiagnosticSink diagnostics)
    {
        CrossReference = crossReference;
        FileLength = fileLength;
        HeaderOffset = headerOffset;
        Reference = reference;
        Diagnostics = diagnostics;
    }

    /// <summary>Gets the document's cross-reference information.</summary>
    public CrossReference CrossReference { get; }

    /// <summary>Gets the length of the file.</summary>
    public long FileLength { get; }

    /// <summary>Gets the absolute offset of the header.</summary>
    public long HeaderOffset { get; }

    /// <summary>Gets the linearization parameter dictionary's reference.</summary>
    public CosReference Reference { get; }

    /// <summary>Gets the document's diagnostics.</summary>
    public DiagnosticSink Diagnostics { get; }
}
