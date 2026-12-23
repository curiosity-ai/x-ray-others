using XRay.Pdf.Annotations;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Forms;

/// <summary>Removing and renaming fields.</summary>
public sealed partial class PdfAcroForm
{
    /// <summary>Removes a field of this form with its descendants and their widgets.</summary>
    /// <param name="field">A field of this form: terminal or non-terminal.</param>
    /// <returns><see langword="true"/> when the field was removed; <see langword="false"/> when it is not one of this form's fields (it was removed already, or belongs to another form).</returns>
    /// <remarks>
    /// <para>
    /// ISO 32000-2 §12.7.3 (Table 224, <c>Fields</c>, <c>CO</c>), §12.7.4.1 (Table 226, <c>Kids</c>) and §12.5.6.19. The field leaves
    /// the form's <c>Fields</c> or the <c>Kids</c> it is listed in; it and every descendant leave the calculation order (<c>CO</c>);
    /// every widget of its terminal fields leaves the <c>Annots</c> of the page that lists it, and the structure tree keeps no object
    /// reference or parent-tree entry for them. A signed signature field among them is cleared first, as
    /// <see cref="RemoveField(PdfSignatureField)"/> does, and the form's <c>SigFlags</c> is recomputed. A parent left without kids is kept.
    /// </para>
    /// <para>
    /// Actions that name the field (a reset-form, submit-form or hide action's targets, another field's calculation script) are left as
    /// they are. A widget that no page lists, so that <c>Fields</c> and <c>Annots</c> disagree, is reported as
    /// <c>FieldRemovalInconsistent</c> and the rest is removed. The removed objects stay objects of the document until a save with
    /// <see cref="PdfSaveOptions.RemoveUnreachableObjects"/> drops them. A mutation: no read may run concurrently with it; on failure
    /// nothing is changed.
    /// </para>
    /// </remarks>
    public bool RemoveField(PdfField field)
    {
        ArgumentNullException.ThrowIfNull(field);
        if (!ReferenceEquals(field.Form, this) || FindField(field.Dictionary) is not { } current)
        {
            return false;
        }

        FieldRemoval.Remove(current);
        return true;
    }

    /// <summary>Changes the partial name (<c>T</c>) of a field of this form, and so the fully qualified names of it and its descendants.</summary>
    /// <param name="field">A field of this form.</param>
    /// <param name="partialName">The new partial name: not empty, and without a period.</param>
    /// <returns>
    /// <see langword="true"/> when the field has the name (also when it had it already); <see langword="false"/>, changing nothing,
    /// when another field already has the fully qualified name the field would get (a sibling of that name, since fields with the same
    /// fully qualified name are one field), or the field is not one of this form's fields.
    /// </returns>
    /// <exception cref="ArgumentException"><paramref name="partialName"/> is empty or contains a period.</exception>
    /// <remarks>
    /// ISO 32000-2 §12.7.4.2: a partial name "shall not contain a period", so a field does not move to another parent by renaming; and
    /// fields with the same fully qualified name are the same field. The name is written as a text string (§7.9.2.2). Actions that
    /// name the field by its old name are left as they are. A mutation: no read may run concurrently with it.
    /// </remarks>
    public bool RenameField(PdfField field, string partialName)
    {
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(partialName);
        if (partialName.Length == 0 || partialName.Contains('.', StringComparison.Ordinal))
        {
            throw new ArgumentException($"'{partialName}' is not a partial field name: it shall be non-empty and shall not contain a period (ISO 32000-2 §12.7.4.2).", nameof(partialName));
        }

        if (!ReferenceEquals(field.Form, this) || FindField(field.Dictionary) is not { } current)
        {
            return false;
        }

        if (string.Equals(current.PartialName, partialName, StringComparison.Ordinal) && current.Dictionary.ContainsKey(FormNames.T))
        {
            return true;
        }

        string name = current.Parent is { } parent ? $"{parent.FullyQualifiedName}.{partialName}" : partialName;
        if (FindFields(name).Any(other => !ReferenceEquals(other.Dictionary, current.Dictionary)))
        {
            return false;
        }

        current.Dictionary[FormNames.T] = new CosString(TextStringEncoder.Encode(partialName));
        return true;
    }
}

/// <summary>Removes a field with its descendants and their widgets.</summary>
/// <remarks>ISO 32000-2 §12.7.3 (Table 224), §12.7.4.1 (Table 226), §12.5.6.19.</remarks>
internal static class FieldRemoval
{
    /// <summary>Removes <paramref name="field"/>, atomically: on failure the document is as it was.</summary>
    public static void Remove(PdfField field) =>
        AnnotationEditing.Atomically(() =>
        {
            PdfAcroForm form = field.Form;
            PdfDocument document = form.Document;
            var fields = new List<PdfField>();
            Collect(field, fields);

            bool signatures = false;
            var widgets = new List<PdfWidgetAnnotation>();
            foreach (PdfTerminalField terminal in fields.OfType<PdfTerminalField>())
            {
                if (terminal is PdfSignatureField signature)
                {
                    signatures = true;
                    SignatureRemoval.ClearCore(signature);
                }

                IReadOnlyList<PdfWidgetAnnotation> listed = terminal.Widgets;
                var onPages = new HashSet<CosDictionary>(listed.Where(widget => Lists(document, widget.Page, widget.Dictionary)).Select(static widget => widget.Dictionary), ReferenceEqualityComparer.Instance);
                foreach (CosObject element in terminal.WidgetElements)
                {
                    if (document.Resolve(element) is CosDictionary dictionary && PdfWidgetAnnotation.IsWidget(document, dictionary) && !onPages.Contains(dictionary))
                    {
                        terminal.Report(
                            Diagnostics.FormDiagnostics.FieldRemovalInconsistent,
                            $"A widget of the field {terminal.FullyQualifiedName} is listed in the field tree but in no page's Annots array; the field is removed from the tree.");
                    }
                }

                widgets.AddRange(listed);
            }

            AnnotationEditing.RemoveWidgets(document, widgets);
            foreach (PdfField removed in fields)
            {
                SignatureRemoval.RemoveFrom(document, form.Dictionary, FormNames.CO, removed.Dictionary);
            }

            SignatureRemoval.RemoveFrom(document, form.Dictionary, FormNames.Fields, field.Dictionary);
            foreach (CosDictionary container in field.Containers())
            {
                SignatureRemoval.RemoveFrom(document, container, FormNames.Kids, field.Dictionary);
            }

            if (signatures)
            {
                SignatureRemoval.UpdateFlags(form);
            }

            return true;
        });

    /// <summary>Whether <paramref name="page"/>'s own or inherited <c>Annots</c> lists <paramref name="widget"/>.</summary>
    private static bool Lists(PdfDocument document, PdfPage? page, CosDictionary widget)
    {
        if (page is null)
        {
            return false;
        }

        CosObject? own = page.Dictionary.TryGetValue(AnnotationNames.Annots, out CosObject? value) ? value : page.FindInheritedAnnots();
        return document.Resolve(own) is CosArray annots && annots.Any(element => ReferenceEquals(document.Resolve(element), widget));
    }

    private static void Collect(PdfField field, List<PdfField> into)
    {
        into.Add(field);
        if (field is PdfNonTerminalField parent)
        {
            foreach (PdfField child in parent.Children)
            {
                Collect(child, into);
            }
        }
    }
}
