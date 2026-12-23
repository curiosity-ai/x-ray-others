using XRay.Pdf.Annotations;
using XRay.Pdf.Content;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Filters;
using XRay.Pdf.Graphics;
using XRay.Pdf.Objects;
using XRay.Pdf.Structure;

namespace XRay.Pdf.Images.Editing;

/// <summary>
/// Replacing and removing images in existing content: one placement on one page, through <see cref="ImagePlacementLocator"/>
/// and <see cref="ImagePlacementEditor"/> with copy-on-write of the forms on the way, or every use of an image XObject in the document,
/// through <see cref="DocumentObjectWalker"/>. Each call changes the document under one change log, so a failure leaves it as it was.
/// </summary>
/// <remarks>
/// ISO 32000-2 §7.8.3, §8.8, §8.9.1, §8.9.4, §8.9.5, §8.9.7, §8.10.1 and §14.7.5. Document-model views never become stale: resource entries are retargeted and content
/// is rewritten; the old image stream is never written into, so <see cref="PdfImage"/> views of it stay valid.
/// </remarks>
internal static class ImageEditing
{
    /// <summary>The stream dictionary entries that describe the old data's encoding (Table 5), dropped from a form copy.</summary>
    private static readonly CosName[] EncodingEntries = [FilterNames.Filter, FilterNames.DecodeParms, FilterNames.F, new("FFilter"), new("FDecodeParms"), FilterNames.DL, KnownNames.Length];

    private static ContentOptions Options => ContentInterpreter.DefaultOptions;

    /// <summary>Replaces (<paramref name="replacement"/> set) or removes one placement on <paramref name="page"/>.</summary>
    public static void EditPlacement(PdfPage page, in ExtractedImage placement, PdfImage? replacement, PdfImageFit fit)
    {
        if (placement.Image is not { } image)
        {
            throw new ArgumentException("The placement is empty; pass one that PdfPage.ExtractImages returned.", nameof(placement));
        }

        PdfDocument document = page.Document;
        if (!ReferenceEquals(image.Document, document))
        {
            throw new ArgumentException("The placement was extracted from another document.", nameof(placement));
        }

        var locator = new ImagePlacementLocator(placement);
        ContentInterpreter.RunPage(page, document, locator, Options);
        if (locator.Unreachable)
        {
            throw new NotSupportedException("The placement is painted inside a pattern cell, a soft mask or a Type 3 glyph, which the placement calls do not reach; use PdfDocument.ReplaceImage or PdfDocument.RemoveImage.");
        }

        if (locator.Path is not { } path)
        {
            throw new InvalidOperationException("The placement is not painted on this page as its content reads now (the content changed since it was extracted, or it is from another page).");
        }

        Matrix ctm = placement.Ctm;
        AnnotationEditing.Atomically(() =>
        {
            CosReference? paint = replacement is null ? null : Import(document, replacement);
            Matrix? matrix = paint is null ? null : FitMatrix(ctm, replacement!, fit);
            CosReference? child = null;
            for (int level = path.Count - 1; level >= 0; level--)
            {
                PlacementStep step = path[level];
                var editor = new ImagePlacementEditor();
                bool leaf = level == path.Count - 1;
                ImageEditMode mode = !leaf ? ImageEditMode.RetargetAt : paint is null ? ImageEditMode.RemoveAt : ImageEditMode.ReplaceAt;
                CosStream? copy = step.Form is { } form ? CopyForm(document, form, step.Resources) : null;
                CosDictionary owner = copy?.Dictionary ?? page.Dictionary;
                CosDictionary? resources = copy is null ? page.Resources : document.Resolve(owner.TryGetValue(KnownNames.Resources, out CosObject? value) ? value : null) as CosDictionary;
                editor.Configure(document, owner, resources, mode);
                editor.Target(step.Operator);
                if (!leaf)
                {
                    editor.Paint(child!, "Fm");
                }
                else if (paint is not null)
                {
                    editor.Paint(paint, "Im", matrix, fit == PdfImageFit.Fill);
                }

                if (copy is null)
                {
                    page.RewriteContent(editor, Options);
                }
                else
                {
                    ContentRewriting.RewriteForm(new PdfFormXObject(document, copy, reference: null), document, editor, Options);
                }

                if (editor.Hits != 1)
                {
                    throw new InvalidOperationException("The placement's painting operator could not be found again in the content.");
                }

                if (copy is null)
                {
                    RemoveStructure(document, page.Dictionary, editor.RemovedMcids);
                    page.Dictionary.Remove(FileAndLayerNames.Thumb);
                }
                else
                {
                    child = document.AddObject(copy);
                    document.DiagnosticSink.Report(
                        ContentDiagnostics.ContentFormCopied,
                        DiagnosticSeverity.Information,
                        "A form XObject painted around an edited image is copied and the copy edited; whatever else paints the original keeps it.",
                        objectReference: step.Form!.Reference);
                }
            }

            return true;
        });
    }

    /// <summary>Retargets every <c>XObject</c> resource entry naming <paramref name="image"/> to <paramref name="replacement"/>; returns the count.</summary>
    public static int ReplaceEverywhere(PdfDocument document, PdfImage image, PdfImage replacement)
    {
        CosStream stream = Owned(document, image, nameof(image));
        return AnnotationEditing.Atomically(() =>
        {
            CosReference target = Import(document, replacement);
            if (ReferenceEquals(document.Resolve(target), stream))
            {
                return 0;
            }

            return Retarget(document, stream, target);
        });
    }

    /// <summary>
    /// Points every <c>XObject</c> resource entry naming <paramref name="image"/> (pages, forms, patterns, Type 3 fonts) at
    /// <paramref name="target"/>; returns the count. Run it inside <c>AnnotationEditing.Atomically</c>.
    /// </summary>
    internal static int Retarget(PdfDocument document, CosStream image, CosReference target)
    {
        int count = 0;
        foreach (CosDictionary xobjects in XObjectDictionaries(document, Walk(document), includeType3: true))
        {
            foreach (CosName key in Naming(document, xobjects, image))
            {
                xobjects[key] = target;
                count++;
            }
        }

        return count;
    }

    /// <summary>Removes every paint of <paramref name="image"/> and the resource entries naming it; returns the count of entries removed.</summary>
    public static int RemoveEverywhere(PdfDocument document, PdfImage image)
    {
        CosStream stream = Owned(document, image, nameof(image));
        return AnnotationEditing.Atomically(() =>
        {
            List<ObjectVisit> visits = Walk(document);
            var editor = new ImagePlacementEditor();
            foreach (PdfPage page in document.Pages)
            {
                editor.Configure(document, page.Dictionary, page.Resources, ImageEditMode.RemoveAll);
                editor.TargetImage(stream);
                if (page.RewriteContent(editor, Options))
                {
                    RemoveStructure(document, page.Dictionary, editor.RemovedMcids);
                    page.Dictionary.Remove(FileAndLayerNames.Thumb);
                }
            }

            foreach (ObjectVisit visit in visits)
            {
                if (visit.Role is not (ObjectRole.FormXObject or ObjectRole.TilingPattern) || visit.Value is not CosStream content)
                {
                    continue;
                }

                var form = new PdfFormXObject(document, content, visit.Reference);
                editor.Configure(document, content.Dictionary, form.Resources, ImageEditMode.RemoveAll);
                editor.TargetImage(stream);
                if (ContentRewriting.RewriteForm(form, document, editor, Options))
                {
                    RemoveStructure(document, content, editor.RemovedMcids);
                }
            }

            // Type 3 glyph procedures are not rewritten (they run in the font's resources, not as forms), so their entries stay.
            int count = 0;
            foreach (CosDictionary xobjects in XObjectDictionaries(document, visits, includeType3: false))
            {
                foreach (CosName key in Naming(document, xobjects, stream))
                {
                    xobjects.Remove(key);
                    count++;
                }
            }

            return count;
        });
    }

    /// <summary>
    /// The matrix that places an image of the replacement's aspect in the unit square, for <see cref="PdfImageFit.Fit"/> (inside,
    /// centered) and <see cref="PdfImageFit.Fill"/> (covering, centered); <see langword="null"/> for <see cref="PdfImageFit.Stretch"/>
    /// or when either aspect is undefined.
    /// </summary>
    internal static Matrix? FitMatrix(Matrix ctm, PdfImage replacement, PdfImageFit fit)
    {
        if (fit == PdfImageFit.Stretch)
        {
            return null;
        }

        double width = Math.Sqrt((ctm.A * ctm.A) + (ctm.B * ctm.B));
        double height = Math.Sqrt((ctm.C * ctm.C) + (ctm.D * ctm.D));
        double pixelsWide = replacement.Width;
        double pixelsHigh = replacement.Height;
        if (!(width > 0) || !(height > 0) || !(pixelsWide > 0) || !(pixelsHigh > 0) || !double.IsFinite(width) || !double.IsFinite(height))
        {
            return null;
        }

        double scale = fit == PdfImageFit.Fit ? Math.Min(width / pixelsWide, height / pixelsHigh) : Math.Max(width / pixelsWide, height / pixelsHigh);
        double sx = scale * pixelsWide / width;
        double sy = scale * pixelsHigh / height;
        return new Matrix(sx, 0, 0, sy, (1 - sx) / 2, (1 - sy) / 2);
    }

    /// <summary>The replacement as an indirect image XObject of <paramref name="document"/>: copied in from another document first.</summary>
    private static CosReference Import(PdfDocument document, PdfImage replacement)
    {
        if (replacement.IsInline || replacement.Stream is not { } stream)
        {
            throw new ArgumentException("An inline image cannot replace another; create an image XObject with PdfDocument.CreateImage.", nameof(replacement));
        }

        if (ReferenceEquals(replacement.Document, document))
        {
            return replacement.Reference ?? document.AddObject(stream);
        }

        CosObject copy = new PdfObjectCopier(replacement.Document, document).Copy((CosObject?)replacement.Reference ?? stream);
        return copy as CosReference ?? document.AddObject(copy);
    }

    private static CosStream Owned(PdfDocument document, PdfImage image, string parameter)
    {
        ArgumentNullException.ThrowIfNull(image, parameter);
        if (!ReferenceEquals(image.Document, document))
        {
            throw new ArgumentException("The image belongs to another document.", parameter);
        }

        return image.Stream ?? throw new ArgumentException("An inline image is not named in any resources; remove its placement with PdfPage.RemoveImage.", parameter);
    }

    /// <summary>A copy of a form XObject with its content decoded, its resources made explicit when it inherits the painter's.</summary>
    private static CosStream CopyForm(PdfDocument document, PdfFormXObject form, CosDictionary? resources)
    {
        CosStream original = form.Stream;
        var dictionary = new CosDictionary();
        foreach (KeyValuePair<CosName, CosObject> pair in original.Dictionary)
        {
            if (Array.IndexOf(EncodingEntries, pair.Key) < 0)
            {
                dictionary[pair.Key] = pair.Value;
            }
        }

        if (!dictionary.ContainsKey(KnownNames.Resources) && resources is not null)
        {
            dictionary[KnownNames.Resources] = resources;
        }

        return new CosStream(dictionary, document.DecodeStream(original).ToArray());
    }

    private static List<ObjectVisit> Walk(PdfDocument document) => [.. new DocumentObjectWalker(document).Walk()];

    /// <summary>The distinct <c>XObject</c> dictionaries of every resource dictionary the walk reaches: pages, forms, patterns and (optionally) Type 3 fonts.</summary>
    private static List<CosDictionary> XObjectDictionaries(PdfDocument document, List<ObjectVisit> visits, bool includeType3)
    {
        var seen = new HashSet<CosDictionary>(ReferenceEqualityComparer.Instance);
        var result = new List<CosDictionary>();
        foreach (ObjectVisit visit in visits)
        {
            CosDictionary? resources = visit.Role switch
            {
                ObjectRole.Page when visit.PageIndex is int index => document.Pages[index].Resources,
                ObjectRole.FormXObject or ObjectRole.TilingPattern => Resources(document, visit.Dictionary),
                ObjectRole.Type3Font when includeType3 => Resources(document, visit.Dictionary),
                _ => null,
            };
            if (resources is not null
                && document.Resolve(resources.TryGetValue(FileAndLayerNames.XObject, out CosObject? value) ? value : null) is CosDictionary xobjects
                && seen.Add(xobjects))
            {
                result.Add(xobjects);
            }
        }

        return result;
    }

    private static CosDictionary? Resources(PdfDocument document, CosDictionary? owner) =>
        owner is not null && owner.TryGetValue(KnownNames.Resources, out CosObject? value) ? document.Resolve(value) as CosDictionary : null;

    private static List<CosName> Naming(PdfDocument document, CosDictionary xobjects, CosStream image)
    {
        var keys = new List<CosName>();
        foreach (KeyValuePair<CosName, CosObject> pair in xobjects)
        {
            if (ReferenceEquals(document.Resolve(pair.Value), image))
            {
                keys.Add(pair.Key);
            }
        }

        return keys;
    }

    /// <summary>
    /// Removes the structure tree's references to the marked-content sequences <paramref name="mcids"/> of a content stream (a page
    /// object, or a form's stream), and a <c>Figure</c> element left with no content (§14.7.5.2, §14.8.4.7.2).
    /// </summary>
    private static void RemoveStructure(PdfDocument document, CosObject streamKey, IReadOnlyList<int> mcids)
    {
        if (mcids.Count == 0 || !document.Catalog.ContainsKey(StructureNames.StructTreeRoot) || document.StructureTree is not { } tree)
        {
            return;
        }

        StructureContext context = tree.Context;
        var found = new List<PdfMarkedContentReference>();
        foreach (PdfStructureElement element in context.Walk.Elements)
        {
            foreach (PdfStructureItem item in element.Children)
            {
                if (item is PdfMarkedContentReference content && ReferenceEquals(content.StreamKey, streamKey) && mcids.Contains(content.Mcid))
                {
                    found.Add(content);
                }
            }
        }

        var parents = new List<PdfStructureElement>();
        foreach (PdfMarkedContentReference content in found)
        {
            StructureWriter.RemoveMarkedContent(context, content);
            if (!parents.Contains(content.Parent))
            {
                parents.Add(content.Parent);
            }
        }

        foreach (PdfStructureElement element in parents)
        {
            bool empty = !element.Dictionary.TryGetValue(StructureNames.K, out CosObject? kids) || document.Resolve(kids) is CosArray { Count: 0 };
            if (empty && element.ResolvedStandardType is { Name: "Figure" })
            {
                StructureWriter.Remove(context, element);
            }
        }
    }
}
