namespace XRay.Pdf.Forms;

/// <summary>Options for <see cref="PdfFormMerge"/>: whether each filled copy is flattened, and how its fields are named when merged.</summary>
/// <remarks>ISO 32000-2 §12.7 (field names §12.7.4.2, appearances §12.7.4.3) and §12.5.5 (flattening).</remarks>
public sealed class PdfFormMergeOptions
{
    /// <summary>
    /// Gets or sets a value indicating whether each filled copy is flattened: its fields' appearances become page content and the
    /// form is removed, as <see cref="PdfDocument.Flatten()"/> does. The default is <see langword="false"/>.
    /// </summary>
    /// <remarks>ISO 32000-2 §12.5.5.</remarks>
    public bool Flatten { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether <see cref="PdfFormMerge.Merge"/> renames the top-level fields of the copy for record
    /// <c>n</c> (0-based) to <c>name#n</c> when they are not flattened, so every record's fields have predictable, distinct names in
    /// the merged form. The default is <see langword="true"/>. <see cref="PdfFormMerge.Fill"/> never renames.
    /// </summary>
    /// <remarks>
    /// ISO 32000-2 §12.7.4.2: fields with the same fully qualified name are one field with one value, so one form cannot hold each
    /// record's value under the same name. Without renaming, merging still keeps every value: a top-level field whose name is taken
    /// is renamed by appending <c>_1</c>, <c>_2</c>, … (<see cref="PdfDocument.AppendPages(PdfDocument)"/>), so the first record keeps
    /// the template's names. Flattened copies have no fields, so this option has no effect with <see cref="Flatten"/>.
    /// </remarks>
    public bool RenameFields { get; set; } = true;

    /// <summary>Sets <see cref="Flatten"/>.</summary>
    /// <param name="flatten">Whether each filled copy is flattened.</param>
    /// <returns>These options.</returns>
    /// <remarks>ISO 32000-2 §12.5.5.</remarks>
    public PdfFormMergeOptions WithFlatten(bool flatten)
    {
        Flatten = flatten;
        return this;
    }

    /// <summary>Sets <see cref="RenameFields"/>.</summary>
    /// <param name="rename">Whether merged fields are renamed <c>name#n</c>.</param>
    /// <returns>These options.</returns>
    /// <remarks>ISO 32000-2 §12.7.4.2.</remarks>
    public PdfFormMergeOptions WithRenameFields(bool rename)
    {
        RenameFields = rename;
        return this;
    }
}
