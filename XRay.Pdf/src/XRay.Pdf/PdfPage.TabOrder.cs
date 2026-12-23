using XRay.Pdf.Annotations;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Objects;
using XRay.Pdf.Structure;

namespace XRay.Pdf;

/// <summary>A page's annotation tab order (<c>Tabs</c>, issue 532 upstream).</summary>
public sealed partial class PdfPage
{
    private static readonly CosName TabsKey = new("Tabs");

    /// <summary>Gets or sets the order in which the page's annotations are visited with the keyboard (<c>Tabs</c>, PDF 1.5).</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value set is not a member of <see cref="PdfTabOrder"/>.</exception>
    /// <exception cref="DiagnosticException">In strict mode, for an entry that is not one of the names R, C, S, A and W.</exception>
    /// <remarks>
    /// <para>
    /// ISO 32000-2 §12.5.1 and §7.7.3.3, Table 31. Not inheritable. An entry that is not one of the five names reads as
    /// <see cref="PdfTabOrder.Unspecified"/> with a <c>PageTabsInvalid</c> diagnostic.
    /// </para>
    /// <para>
    /// Setting writes the name and records the version it needs: PDF 1.5 for row, column and structure order, PDF 2.0 for annotations
    /// array and widget order. <see cref="PdfTabOrder.Unspecified"/> removes the entry. A mutation: no read may run concurrently
    /// with it.
    /// </para>
    /// </remarks>
    public PdfTabOrder TabOrder
    {
        get
        {
            switch (_document.Resolve(Dictionary.GetValueOrDefault(TabsKey)))
            {
                case null or CosNull:
                    return PdfTabOrder.Unspecified;
                case CosName { Value: "R" }:
                    return PdfTabOrder.Row;
                case CosName { Value: "C" }:
                    return PdfTabOrder.Column;
                case CosName { Value: "S" }:
                    return PdfTabOrder.Structure;
                case CosName { Value: "A" }:
                    return PdfTabOrder.Annotations;
                case CosName { Value: "W" }:
                    return PdfTabOrder.Widgets;
                case var other:
                    _document.DiagnosticSink.Report(
                        PageDiagnostics.PageTabsInvalid,
                        DiagnosticSeverity.Warning,
                        $"The page's Tabs entry shall be one of the names R, C, S, A and W (Table 31); {(other is CosName name ? "/" + name.Value : "an object of another type")} is read as no tab order.",
                        objectReference: Reference);
                    return PdfTabOrder.Unspecified;
            }
        }

        set
        {
            switch (value)
            {
                case PdfTabOrder.Unspecified:
                    Dictionary.Remove(TabsKey);
                    return;
                case PdfTabOrder.Row or PdfTabOrder.Column or PdfTabOrder.Structure:
                    _document.RequireFeature(Writing.VersionedFeatures.PageTabOrder);
                    break;
                case PdfTabOrder.Annotations or PdfTabOrder.Widgets:
                    _document.RequireFeature(Writing.VersionedFeatures.PageTabOrder20);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(value), value, "The tab order is not a member of PdfTabOrder.");
            }

            Dictionary[TabsKey] = new CosName(value switch
            {
                PdfTabOrder.Row => "R",
                PdfTabOrder.Column => "C",
                PdfTabOrder.Structure => "S",
                PdfTabOrder.Annotations => "A",
                _ => "W",
            });
        }
    }

    /// <summary>Returns the page's annotations in the order its <see cref="TabOrder"/> visits them.</summary>
    /// <returns>Every annotation of <see cref="Annotations"/>, once per place in the <c>Annots</c> array, in tab order; a new list.</returns>
    /// <exception cref="DiagnosticException">In strict mode, for the first deviation found in the <c>Annots</c> array, the <c>Tabs</c> entry or, for structure order, the structure tree.</exception>
    /// <remarks>
    /// <para>
    /// ISO 32000-2 §12.5.1. Every annotation is listed, hidden ones and pop-ups included: which of them take the keyboard focus is the
    /// interactive processor's decision. The rules, with the page seen in the orientation its <see cref="Rotation"/> gives:
    /// </para>
    /// <list type="bullet">
    /// <item><description>
    /// Row order: rows from the top of the page down. A row is the topmost annotation not yet placed and every other one whose vertical
    /// center lies within its height; within a row the annotations run in the viewer preference <c>Direction</c> (§12.2), left to
    /// right by default.
    /// </description></item>
    /// <item><description>
    /// Column order: columns ordered in the <c>Direction</c>, each from its top down. A column is the first annotation not yet placed
    /// (the leftmost, or the rightmost when the direction is right to left) and every other one whose horizontal center lies within
    /// its width.
    /// </description></item>
    /// <item><description>
    /// Structure order: the annotations the structure tree holds as object references (§14.7.5.3), in the tree's order, then the
    /// others in <c>Annots</c> array order (the clause leaves their order to the processor). The whole tree is walked.
    /// </description></item>
    /// <item><description>Annotations array order: the order of <see cref="Annotations"/>.</description></item>
    /// <item><description>Widget order: the widget annotations in array order, then the others in row order.</description></item>
    /// <item><description>No <c>Tabs</c> entry: array order, as other processors visit them.</description></item>
    /// </list>
    /// <para>
    /// Annotations placed equally keep their array order. How rows and columns are formed is this library's reading of the clause,
    /// which does not say.
    /// </para>
    /// </remarks>
    public IReadOnlyList<PdfAnnotation> GetAnnotationsInTabOrder()
    {
        IReadOnlyList<PdfAnnotation> annotations = Annotations;
        var ordered = new List<PdfAnnotation>(annotations.Count);
        switch (TabOrder)
        {
            case PdfTabOrder.Row:
                AddInRowsOrColumns(annotations, static _ => true, columns: false, ordered);
                break;
            case PdfTabOrder.Column:
                AddInRowsOrColumns(annotations, static _ => true, columns: true, ordered);
                break;
            case PdfTabOrder.Structure:
                AddInStructureOrder(annotations, ordered);
                break;
            case PdfTabOrder.Widgets:
                foreach (PdfAnnotation annotation in annotations)
                {
                    if (annotation is PdfWidgetAnnotation)
                    {
                        ordered.Add(annotation);
                    }
                }

                AddInRowsOrColumns(annotations, static annotation => annotation is not PdfWidgetAnnotation, columns: false, ordered);
                break;
            default:
                ordered.AddRange(annotations);
                break;
        }

        return ordered;
    }

    /// <summary>
    /// Appends the annotations <paramref name="include"/> accepts in row order, or in column order: bands formed from the first
    /// annotation not yet placed (§12.5.1, in the orientation <c>Rotate</c> gives and the direction <c>Direction</c> gives).
    /// </summary>
    private void AddInRowsOrColumns(IReadOnlyList<PdfAnnotation> annotations, Func<PdfAnnotation, bool> include, bool columns, List<PdfAnnotation> ordered)
    {
        bool rightToLeft = _document.ViewerPreferences?.Direction == PdfReadingDirection.RightToLeft;
        int rotation = Rotation;
        var remaining = new List<Placed>();
        for (int index = 0; index < annotations.Count; index++)
        {
            if (!include(annotations[index]))
            {
                continue;
            }

            (double left, double right, double bottom, double top) = Viewed(annotations[index].Rect, rotation);
            if (!(double.IsFinite(left) && double.IsFinite(right) && double.IsFinite(bottom) && double.IsFinite(top)))
            {
                (left, right, bottom, top) = (0, 0, 0, 0);
            }

            // Both orders become one pass with ascending keys: bands are formed across (rows: top down; columns: in the direction)
            // and ordered along (rows: in the direction; columns: top down).
            (double horizontalStart, double horizontalEnd) = rightToLeft ? (-right, -left) : (left, right);
            (double verticalStart, double verticalEnd) = (-top, -bottom);
            remaining.Add(columns
                ? new Placed(index, horizontalStart, horizontalEnd, verticalStart)
                : new Placed(index, verticalStart, verticalEnd, horizontalStart));
        }

        remaining.Sort(static (a, b) => a.AcrossStart.CompareTo(b.AcrossStart) is int across and not 0 ? across : a.Index.CompareTo(b.Index));
        var band = new List<Placed>();
        while (remaining.Count > 0)
        {
            Placed anchor = remaining[0];
            band.Clear();
            int kept = 0;
            for (int index = 0; index < remaining.Count; index++)
            {
                Placed candidate = remaining[index];
                double center = (candidate.AcrossStart + candidate.AcrossEnd) / 2;
                if (index == 0 || (center >= anchor.AcrossStart && center <= anchor.AcrossEnd))
                {
                    band.Add(candidate);
                }
                else
                {
                    remaining[kept++] = candidate;
                }
            }

            remaining.RemoveRange(kept, remaining.Count - kept);
            band.Sort(static (a, b) => a.Along.CompareTo(b.Along) is int along and not 0 ? along : a.Index.CompareTo(b.Index));
            foreach (Placed placed in band)
            {
                ordered.Add(annotations[placed.Index]);
            }
        }
    }

    /// <summary>The rectangle's edges on the page turned clockwise by <paramref name="rotation"/> degrees (§7.7.3.3, <c>Rotate</c>).</summary>
    private static (double Left, double Right, double Bottom, double Top) Viewed(PdfRectangle rect, int rotation)
    {
        double left = Math.Min(rect.Left, rect.Right);
        double right = Math.Max(rect.Left, rect.Right);
        double bottom = Math.Min(rect.Bottom, rect.Top);
        double top = Math.Max(rect.Bottom, rect.Top);

        // A point (x, y) of the page is seen at (y, -x) after a quarter turn clockwise, at (-x, -y) after a half turn and at (-y, x)
        // after three quarters.
        return rotation switch
        {
            90 => (bottom, top, -right, -left),
            180 => (-right, -left, -top, -bottom),
            270 => (-top, -bottom, left, right),
            _ => (left, right, bottom, top),
        };
    }

    /// <summary>
    /// Appends the annotations in structure order: those the structure tree refers to (object references, §14.7.5.3), in the order a
    /// depth-first walk of the tree meets them, then the others in array order.
    /// </summary>
    private void AddInStructureOrder(IReadOnlyList<PdfAnnotation> annotations, List<PdfAnnotation> ordered)
    {
        bool[] placed = new bool[annotations.Count];
        if (annotations.Count > 0 && _document.StructureTree is { } tree)
        {
            var byDictionary = new Dictionary<CosDictionary, List<int>>(ReferenceEqualityComparer.Instance);
            for (int index = 0; index < annotations.Count; index++)
            {
                if (!byDictionary.TryGetValue(annotations[index].Dictionary, out List<int>? indices))
                {
                    byDictionary[annotations[index].Dictionary] = indices = [];
                }

                indices.Add(index);
            }

            // An explicit stack and a visited set: a damaged tree may be deep or hold an element twice.
            var visited = new HashSet<CosDictionary>(ReferenceEqualityComparer.Instance);
            var work = new Stack<PdfStructureItem>();
            IReadOnlyList<PdfStructureElement> roots = tree.Children;
            for (int index = roots.Count - 1; index >= 0; index--)
            {
                work.Push(roots[index]);
            }

            while (work.TryPop(out PdfStructureItem? item))
            {
                if (item is PdfObjectReference reference)
                {
                    if (reference.ReferencedObject is CosDictionary target && byDictionary.TryGetValue(target, out List<int>? indices))
                    {
                        foreach (int index in indices)
                        {
                            if (!placed[index])
                            {
                                placed[index] = true;
                                ordered.Add(annotations[index]);
                            }
                        }
                    }
                }
                else if (item is PdfStructureElement element && visited.Add(element.Dictionary))
                {
                    IReadOnlyList<PdfStructureItem> children = element.Children;
                    for (int index = children.Count - 1; index >= 0; index--)
                    {
                        work.Push(children[index]);
                    }
                }
            }
        }

        for (int index = 0; index < annotations.Count; index++)
        {
            if (!placed[index])
            {
                ordered.Add(annotations[index]);
            }
        }
    }

    /// <summary>An annotation's place for row or column order: its extent across the bands and its start along one.</summary>
    private readonly record struct Placed(int Index, double AcrossStart, double AcrossEnd, double Along);
}
