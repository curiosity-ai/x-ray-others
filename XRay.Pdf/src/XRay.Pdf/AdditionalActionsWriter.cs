using XRay.Pdf.Diagnostics;
using XRay.Pdf.Objects;
using XRay.Pdf.Writing;

namespace XRay.Pdf;

/// <summary>Writes one trigger of an owner's additional-actions dictionary (<c>AA</c>): the setters of the document, pages, fields and widgets.</summary>
/// <remarks>
/// ISO 32000-2 §12.6.3, Tables 197 to 200. The dictionary is created (direct) when absent and removed when its last trigger is; an
/// indirect one is changed in place. An <c>AA</c> that is not a dictionary is replaced, with an <c>AdditionalActionsInvalid</c>
/// diagnostic, so the repair is visible. The typed views read the dictionary live, so they see the change at once. A mutation.
/// </remarks>
internal static class AdditionalActionsWriter
{
    /// <summary>Sets or removes <paramref name="trigger"/> in <paramref name="owner"/>'s <c>AA</c>.</summary>
    /// <param name="document">The document the owner belongs to.</param>
    /// <param name="owner">The catalog, a page object, a field dictionary or an annotation dictionary.</param>
    /// <param name="ownerReference">The owner's reference, for the diagnostic.</param>
    /// <param name="trigger">The trigger key, such as <c>C</c> or <c>WC</c>.</param>
    /// <param name="action">The action; <see langword="null"/> removes the trigger.</param>
    /// <param name="feature">The versioned feature the entry needs, recorded when an action is set.</param>
    /// <exception cref="ArgumentException"><paramref name="action"/> belongs to another document.</exception>
    public static void Set(PdfDocument document, CosDictionary owner, CosReference? ownerReference, CosName trigger, PdfAction? action, VersionedFeature feature)
    {
        CosObject? value = action is null ? null : ActionValue(document, action, nameof(action));
        CosDictionary? triggers = null;
        if (owner.TryGetValue(ActionNames.AA, out CosObject? entry))
        {
            switch (document.Resolve(entry))
            {
                case CosDictionary existing:
                    triggers = existing;
                    break;
                case CosNull:
                    owner.Remove(ActionNames.AA);
                    break;
                default:
                    document.DiagnosticSink.Report(
                        ActionDiagnostics.AdditionalActionsInvalid,
                        DiagnosticSeverity.Warning,
                        "An AA entry shall be an additional-actions dictionary; it is not one, and is replaced.",
                        objectReference: entry as CosReference ?? ownerReference);
                    owner.Remove(ActionNames.AA);
                    break;
            }
        }

        if (value is null)
        {
            if (triggers is not null && triggers.Remove(trigger) && triggers.Count == 0)
            {
                owner.Remove(ActionNames.AA);
            }

            return;
        }

        if (triggers is null)
        {
            triggers = new CosDictionary();
            owner[ActionNames.AA] = triggers;
        }

        triggers[trigger] = value;
        document.RequireFeature(feature);
    }

    /// <summary>The value an entry holding <paramref name="action"/> stores: its reference, or the dictionary when it is direct.</summary>
    /// <exception cref="ArgumentException">The action belongs to another document.</exception>
    public static CosObject ActionValue(PdfDocument document, PdfAction action, string parameterName)
    {
        if (!ReferenceEquals(action.OwningDocument, document))
        {
            throw new ArgumentException("The action belongs to another document.", parameterName);
        }

        return action.Reference ?? (CosObject)action.Dictionary;
    }
}
