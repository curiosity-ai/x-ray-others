using XRay.Pdf.Diagnostics;
using XRay.Pdf.Filters;
using XRay.Pdf.IO;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Parsing;

/// <summary>Detects a linearized file: its first object is a linearization parameter dictionary (Annex F, F.3.3).</summary>
/// <remarks>
/// <para>
/// ISO 32000-2 F.3.3 and Table F.1. The first indirect object after the header is looked at only when the first 1024 bytes hold
/// the name <c>/Linearized</c>, so no other file pays for loading its first object. The object is loaded through the cross-reference
/// information like any other, so it is the instance <see cref="PdfDocument.Resolve"/> returns.
/// </para>
/// <para>
/// A dictionary with a <c>Linearized</c> entry whose required entries are missing or of the wrong type is ignored with a
/// <see cref="FileStructureDiagnostics.LinearizationDictionaryInvalid"/> diagnostic (pdf.js and qpdf ignore it too). The <c>L</c> check
/// against the file length is the caller's: a mismatch is not a deviation, it is what appending an update does (G.7).
/// </para>
/// <para>
/// The structure of the parts (F.3) and an appended update's effect on the hints (G.7) are checked by <see cref="LinearizationChecker"/>
/// once the hints are read and the cross-reference sections are all known; neither check changes what is read.
/// </para>
/// <para>ISO 32000-2 Annex F.3, Annex G.2 and Annex G.7.</para>
/// </remarks>
internal static class LinearizationReader
{
    /// <summary>The parameter dictionary shall be within the first 1024 bytes of the file (F.3.3).</summary>
    private const int SearchLength = 1024;

    /// <summary>Reads the linearization information of the file, if it has any.</summary>
    /// <param name="source">The file.</param>
    /// <param name="loader">The object loader.</param>
    /// <param name="streams">The document's filter pipeline, for filtered hint streams.</param>
    /// <param name="diagnostics">Where to report an invalid parameter dictionary or hint table.</param>
    /// <returns>The information, or <see langword="null"/> when the file does not start with a valid parameter dictionary.</returns>
    public static PdfLinearization? Read(PdfSource source, ObjectLoader loader, StreamDecoder streams, DiagnosticSink diagnostics)
    {
        long headerOffset = loader.Header.Offset;
        Span<byte> buffer = stackalloc byte[SearchLength];
        ReadOnlySpan<byte> start = buffer[..source.Read(headerOffset, buffer)];
        if (start.IndexOf("/Linearized"u8) < 0)
        {
            return null;
        }

        var lexer = new CosLexer(start);
        if (!StructureTokens.TryReadUnsigned(ref lexer, out long number)
            || !StructureTokens.TryReadUnsigned(ref lexer, out long generation)
            || !StructureTokens.TryReadKeyword(ref lexer, "obj"u8)
            || number is 0 or > int.MaxValue
            || generation > CosReference.MaxGeneration)
        {
            return null;
        }

        var reference = new CosReference((int)number, (int)generation);
        if (loader.Load(reference) is not CosDictionary dictionary || !dictionary.ContainsKey(PdfLinearization.Names.Linearized))
        {
            return null;
        }

        if (!TryValidate(dictionary, out long[] hintStreams))
        {
            diagnostics.Report(
                FileStructureDiagnostics.LinearizationDictionaryInvalid,
                DiagnosticSeverity.Warning,
                "The linearization parameter dictionary lacks a required entry or has one of the wrong type (Linearized, L, H, O, E, N, T, P); the file is read as not linearized.",
                objectReference: reference);
            return null;
        }

        IReadOnlyList<CosReference> firstPageObjects = FirstPageObjects(loader.CrossReference.FirstPageSection);
        var checks = new LinearizationCheckContext(loader.CrossReference, source.Length, headerOffset, reference, diagnostics);
        return new PdfLinearization(
            dictionary,
            reference,
            firstPageObjects,
            () => HintTableReader.Read(source, loader, dictionary, hintStreams, streams, diagnostics),
            checks);
    }

    /// <summary>Checks the entries of Table F.1: all required ones present, direct and of the right type and range.</summary>
    private static bool TryValidate(CosDictionary dictionary, out long[] hintStreams)
    {
        hintStreams = [];
        if (!dictionary.TryGetValue(PdfLinearization.Names.Linearized, out CosObject? version) || version is not CosNumber { } number || number.ToDouble() <= 0)
        {
            return false;
        }

        if (!IsInteger(dictionary, PdfLinearization.Names.L, minimum: 1)
            || !IsInteger(dictionary, PdfLinearization.Names.O, minimum: 1)
            || !IsInteger(dictionary, PdfLinearization.Names.E, minimum: 1)
            || !IsInteger(dictionary, PdfLinearization.Names.N, minimum: 1)
            || !IsInteger(dictionary, PdfLinearization.Names.T, minimum: 1)
            || (dictionary.ContainsKey(PdfLinearization.Names.P) && !IsInteger(dictionary, PdfLinearization.Names.P, minimum: 0)))
        {
            return false;
        }

        if (!dictionary.TryGetValue(PdfLinearization.Names.H, out CosObject? h) || h is not CosArray { Count: 2 or 4 } array)
        {
            return false;
        }

        hintStreams = new long[array.Count];
        for (int index = 0; index < array.Count; index++)
        {
            if (array[index] is not CosInteger { Value: > 0 } item)
            {
                return false;
            }

            hintStreams[index] = item.Value;
        }

        return true;
    }

    /// <summary>
    /// Reads the linearization parameter dictionary straight from the first 1024 bytes after the header, before any cross-reference
    /// information is known (Annex G, G.2: a reader of a linearized file "need not read the startxref"), and returns it when it is
    /// valid (Table F.1) and its <c>L</c> is the file's length, so the file is linearized.
    /// </summary>
    /// <param name="source">The file.</param>
    /// <param name="header">The header.</param>
    /// <returns>The parameters, or <see langword="null"/> when the file is not linearized or its first object does not parse cleanly.</returns>
    public static LinearizationParameters? ReadParameters(PdfSource source, FileHeader header)
    {
        Span<byte> buffer = stackalloc byte[SearchLength];
        ReadOnlySpan<byte> start = buffer[..source.Read(header.Offset, buffer)];
        if (start.IndexOf("/Linearized"u8) < 0)
        {
            return null;
        }

        var lexer = new CosLexer(start);
        if (!StructureTokens.TryReadUnsigned(ref lexer, out long number)
            || !StructureTokens.TryReadUnsigned(ref lexer, out long generation)
            || !StructureTokens.TryReadKeyword(ref lexer, "obj"u8)
            || number is 0 or > int.MaxValue
            || generation > CosReference.MaxGeneration)
        {
            return null;
        }

        var repairs = new CosRepairLog();
        var parser = new CosParser(start, repairs, lexer.Position);
        if (parser.ParseObject() is not CosDictionary dictionary || repairs.Count > 0)
        {
            return null;
        }

        var after = new CosLexer(start, parser.Position);
        if (!StructureTokens.TryReadKeyword(ref after, "endobj"u8)
            || !TryValidate(dictionary, out long[] hintStreams)
            || dictionary[PdfLinearization.Names.L] is not CosInteger { Value: var length }
            || length != source.Length - header.Offset)
        {
            return null;
        }

        return new LinearizationParameters(
            new CosReference((int)number, (int)generation),
            header.Offset,
            ((CosInteger)dictionary[PdfLinearization.Names.E]).Value,
            hintStreams,
            header.Offset + after.Position);
    }

    private static bool IsInteger(CosDictionary dictionary, CosName key, long minimum) =>
        dictionary.TryGetValue(key, out CosObject? value) && value is CosInteger integer && integer.Value >= minimum;

    /// <summary>
    /// The in-use objects of the first-page cross-reference section (F.3.4): the section the original revision's chain reaches first,
    /// whose <c>Prev</c> points forward to the main section.
    /// </summary>
    private static List<CosReference> FirstPageObjects(XrefSection? firstPage)
    {
        var objects = new List<CosReference>();
        if (firstPage is null)
        {
            return objects;
        }

        foreach ((int number, XrefEntry entry) in firstPage.Entries)
        {
            switch (entry.Kind)
            {
                case XrefEntryKind.InUse:
                    objects.Add(new CosReference(number, entry.Generation));
                    break;
                case XrefEntryKind.Compressed:
                    objects.Add(new CosReference(number, 0));
                    break;
                default:
                    break;
            }
        }

        objects.Sort((left, right) => left.ObjectNumber.CompareTo(right.ObjectNumber));
        return objects;
    }
}

/// <summary>A linearized file's parameter dictionary, read before its cross-reference information (Table F.1).</summary>
/// <param name="Reference">The dictionary's object number and generation.</param>
/// <param name="HeaderOffset">The absolute offset of the header, which the file's offsets count from.</param>
/// <param name="FirstPageEnd">The <c>E</c> entry: the end of the first page, relative to the header.</param>
/// <param name="HintStreams">The <c>H</c> entry: offset and length of the primary hint stream, then of the overflow stream.</param>
/// <param name="End">The absolute offset just past the dictionary's <c>endobj</c>, where the first-page section follows (F.3.4).</param>
internal sealed record LinearizationParameters(CosReference Reference, long HeaderOffset, long FirstPageEnd, long[] HintStreams, long End)
{
    /// <summary>
    /// Gets the absolute offset up to which the file holds everything opening it and displaying its first page needs: the end of
    /// the first page or of the primary hint stream, whichever is later (F.3.6: the hint stream may follow the first page).
    /// </summary>
    public long FirstPageSectionEnd => HeaderOffset + Math.Max(FirstPageEnd, HintStreams[0] + HintStreams[1]);
}
