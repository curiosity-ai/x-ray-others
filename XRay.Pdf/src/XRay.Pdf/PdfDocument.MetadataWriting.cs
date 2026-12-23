using XRay.Pdf.Objects;

namespace XRay.Pdf;

/// <content>Writing document metadata and dating modifications on save: ISO 32000-2 §14.3.</content>
public sealed partial class PdfDocument
{
    /// <summary>Whether the document was made by <see cref="Create()"/> and has not been re-pointed at a written file since.</summary>
    private bool _isNew;

    /// <summary>Whether a modification date was set through <see cref="PdfDocumentProperties.ModificationDate"/> since the last save.</summary>
    private bool _modificationDateSet;

    /// <summary>The Info dates written since the last save, in the form of the document's version then.</summary>
    private readonly HashSet<MetadataEntry> _writtenDates = [];

    /// <summary>Writes one metadata entry to the Info dictionary and the XMP packet (<see cref="DocumentMetadataWriter"/>).</summary>
    internal void WriteMetadata(MetadataEntry entry, object? value)
    {
        new DocumentMetadataWriter(this).Set(entry, value).Commit(Now(), createPacket: true);
        if (entry is MetadataEntry.CreationDate or MetadataEntry.ModificationDate)
        {
            _writtenDates.Add(entry);
        }

        if (entry == MetadataEntry.ModificationDate)
        {
            _modificationDateSet = true;
        }
    }

    /// <summary>
    /// Once a save has passed every check that can refuse it, before it plans the file it writes: when
    /// <paramref name="options"/> asks for it and the document changed (or is new), dates the modification (and, for a new document
    /// without one, the creation) in the Info dictionary and the XMP packet (§14.3.4).
    /// </summary>
    /// <returns>Whether the document changed: dated, or a new document's placeholder identifiers dropped.</returns>
    private bool DateModification(PdfSaveOptions options)
    {
        bool changed = false;
        if (_isNew && !options.IncrementalUpdate)
        {
            // §14.4: "When a PDF file is first written, both identifiers shall be set to the same value." The identifiers of the
            // in-memory file Create() built are placeholders; without them the writer derives both from what it writes.
            changed = Trailer.Remove(KnownNames.ID);
        }

        if (!options.UpdateModificationDate || !(_isNew || _loader.HasChanges))
        {
            _modificationDateSet = false;
            return changed;
        }

        MetadataDate now = Now();
        var writer = new DocumentMetadataWriter(this);
        if (!_modificationDateSet)
        {
            writer.Set(MetadataEntry.ModificationDate, now);
            _writtenDates.Add(MetadataEntry.ModificationDate);
        }

        if (_isNew && !writer.Has(MetadataEntry.CreationDate))
        {
            writer.Set(MetadataEntry.CreationDate, now);
            _writtenDates.Add(MetadataEntry.CreationDate);
        }

        writer.Commit(now, createPacket: false);
        _modificationDateSet = false;
        return true;
    }

    /// <summary>
    /// Once a save has passed every check that can refuse it and the version plan has decided the version
    /// <paramref name="written"/> it writes, before the catalog declares it: lays the metadata out for that version. A save that raises the document from <paramref name="before"/> to PDF 2.0 applies the
    /// layout a PDF 2.0 document's metadata edits get (<see cref="DocumentMetadataWriter.Commit"/>): the entries Table 349 deprecates
    /// move from the Info dictionary to the XMP packet, which is created when the document has none, and Info keeps only
    /// <c>CreationDate</c>, <c>ModDate</c> and keys Table 349 does not define (ISO 32000-2 §14.3.3; issue 301 upstream). Then the dates written
    /// since the last save take the form of <paramref name="written"/> (<see cref="FormatDatesFor"/>).
    /// </summary>
    /// <remarks>
    /// The layout is written when there is something for it to do, as a PDF 2.0 document's would be: when Info holds a deprecated
    /// entry, or a date was written since the last save (the dating, or a date property set). A raise of a document whose metadata
    /// nobody touched and that has nothing to move adds no packet.
    /// </remarks>
    /// <returns>Whether objects the plan had already planned changed or were added, so the save must be planned again.</returns>
    private bool LayOutMetadataFor(PdfVersion before, PdfVersion written)
    {
        bool laidOut = false;
        if (before < Pdf20 && written >= Pdf20)
        {
            var writer = new DocumentMetadataWriter(this);
            if (_writtenDates.Count > 0 || writer.HasDeprecatedInfoEntry())
            {
                writer.Commit(Now(), createPacket: true, layout: written);
                laidOut = true;
            }
        }
        else if (before >= Pdf20 && written < Pdf20 && Metadata is { Packet: not null })
        {
            // Issue 687 upstream: a full save under PdfSaveOptions.MaximumVersion lowers a PDF 2.0 document, a new one or one read. Its
            // metadata takes the layout of the version written, as a PDF/A-2 save's does: the Info dictionary gets back the entries
            // the 2.0 layout keeps only in the XMP packet (§14.3.3). No packet is added, so no versioned feature is.
            new DocumentMetadataWriter(this).Commit(Now(), createPacket: false, layout: written);
            laidOut = true;
        }

        FormatDatesFor(written);
        return laidOut;
    }

    /// <summary>
    /// Once the version plan has decided the version <paramref name="written"/> the save writes: writes the dates written since the last
    /// save (by <see cref="DateModification"/> or through <see cref="PdfDocumentProperties"/>, in the form of the version the document
    /// had then) again in the form of <paramref name="written"/>: without the terminating apostrophe for PDF 2.0 or later (ISO 32000-2
    /// §7.9.4 NOTE 2), with it for a 2.0 document a save lowers under <see cref="PdfSaveOptions.MaximumVersion"/>. The
    /// Info dictionary they are in changed, so the plan already writes it; the writer serializes it as it is when it writes.
    /// </summary>
    private void FormatDatesFor(PdfVersion written)
    {
        if (_writtenDates.Count > 0)
        {
            new DocumentMetadataWriter(this).FormatDatesFor(_writtenDates, written);
        }

        _writtenDates.Clear();
    }

    /// <summary>
    /// Adds to <paramref name="changes"/> the undoing of what a save's dating records outside the COS graph: the dates
    /// written since the last save, which a save raising the version formats again, and whether the modification date was set
    /// explicitly, which keeps the dating from replacing it.
    /// </summary>
    private void KeepMetadataSaveState(CosChangeLog changes)
    {
        MetadataEntry[] writtenDates = [.. _writtenDates];
        bool modificationDateSet = _modificationDateSet;
        changes.Add(() =>
        {
            _writtenDates.Clear();
            _writtenDates.UnionWith(writtenDates);
            _modificationDateSet = modificationDateSet;
        });
    }

    private MetadataDate Now() => MetadataDate.FromInstant(TimeProvider.GetLocalNow());
}
