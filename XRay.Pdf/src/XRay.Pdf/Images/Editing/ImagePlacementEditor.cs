using System.Globalization;
using XRay.Pdf.Content;
using XRay.Pdf.Graphics;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Images.Editing;

/// <summary>What an <see cref="ImagePlacementEditor"/> run does.</summary>
internal enum ImageEditMode
{
    /// <summary>The image paint at the target operator is replaced by a <c>Do</c> of the replacement.</summary>
    ReplaceAt,

    /// <summary>The image paint at the target operator is removed, with a marked-content sequence it sits alone in.</summary>
    RemoveAt,

    /// <summary>The form <c>Do</c> at the target operator is rewritten to paint a copy of the form.</summary>
    RetargetAt,

    /// <summary>Every <c>Do</c> of one image XObject is removed, each with a marked-content sequence it sits alone in.</summary>
    RemoveAll,
}

/// <summary>
/// The editor behind image replacement and removal, shared by the placement and the document-wide calls: in one run over a
/// page's or a form's own content it rewrites the painting operator of a placement (<c>Do</c> or <c>BI</c> … <c>EI</c>), the <c>Do</c>
/// of a form that leads to it, or every <c>Do</c> of one image, and removes a marked-content sequence a removed paint sits alone in.
/// </summary>
/// <remarks>
/// ISO 32000-2 §8.8 (<c>Do</c>), §8.9.4 (the unit square under the CTM), §8.9.5, §8.9.7 (inline images), §8.10.1, §7.8.3 (resources)
/// and §14.6 (marked content). A new image or form copy is named in the run's own resources, copied first (once per run) so that pages
/// and forms sharing them keep theirs. Allocates nothing per operator once its buffers have grown.
/// </remarks>
internal sealed class ImagePlacementEditor : ContentEditor
{
    private readonly ContentWriter _writer = new();
    private readonly List<RemovedPaint> _removed = [];
    private readonly List<(int Operator, int Mcid)> _marks = [];
    private readonly List<int> _removedMcids = [];
    private Frame[] _frames = new Frame[8];
    private int _frameCount;

    private PdfDocument _document = null!;
    private CosDictionary _owner = null!;
    private CosDictionary? _resources;
    private bool _privateResources;
    private ImageEditMode _mode;
    private int _target = -1;
    private CosStream? _image;
    private CosReference? _replacement;
    private string _prefix = "Im";
    private Matrix? _fitMatrix;
    private bool _clip;

    /// <inheritdoc/>
    public override ContentEvents Events => ContentEvents.Operators | ContentEvents.MarkedContent | ContentEvents.Forms;

    /// <summary>Gets how many paints the last run edited.</summary>
    public int Hits { get; private set; }

    /// <summary>Gets the MCIDs of the marked-content sequences the last run removed.</summary>
    public IReadOnlyList<int> RemovedMcids => _removedMcids;

    /// <summary>Prepares the next run.</summary>
    /// <param name="document">The document.</param>
    /// <param name="owner">The dictionary whose <c>Resources</c> the run's names resolve in: the page's, or the form stream's.</param>
    /// <param name="resources">The resources the run uses (a page's may be inherited).</param>
    /// <param name="mode">What the run does.</param>
    public void Configure(PdfDocument document, CosDictionary owner, CosDictionary? resources, ImageEditMode mode)
    {
        _document = document;
        _owner = owner;
        _resources = resources;
        _privateResources = false;
        _mode = mode;
        _target = -1;
        _image = null;
        _replacement = null;
        _fitMatrix = null;
        _clip = false;
    }

    /// <summary>Sets the operator the run edits, for every mode but <see cref="ImageEditMode.RemoveAll"/>.</summary>
    public void Target(int index) => _target = index;

    /// <summary>Sets the image whose every <c>Do</c> goes, for <see cref="ImageEditMode.RemoveAll"/>.</summary>
    public void TargetImage(CosStream image) => _image = image;

    /// <summary>
    /// Sets what the edited <c>Do</c> paints: the replacement image, for <see cref="ImageEditMode.ReplaceAt"/>, or the form copy, for
    /// <see cref="ImageEditMode.RetargetAt"/>; and, for an image, the matrix prepended to place it in the unit square and whether the
    /// unit square clips it.
    /// </summary>
    public void Paint(CosReference value, string prefix, Matrix? fitMatrix = null, bool clip = false)
    {
        _replacement = value;
        _prefix = prefix;
        _fitMatrix = fitMatrix;
        _clip = clip;
    }

    /// <inheritdoc/>
    public override void BeginRun(ContentContext context)
    {
        Hits = 0;
        _frameCount = 0;
        _removed.Clear();
        _marks.Clear();
        _removedMcids.Clear();
    }

    /// <inheritdoc/>
    public override ContentVisit BeginForm(in FormEvent form, ContentContext context) => ContentVisit.Skip;

    /// <inheritdoc/>
    public override void VisitOperator(in ContentOperator op, ContentContext context)
    {
        if (context.Depth != 0)
        {
            return;
        }

        int index = CurrentOperator;
        bool hit = _mode switch
        {
            ImageEditMode.ReplaceAt or ImageEditMode.RemoveAt => index == _target && op.Code is ContentOperatorCode.PaintXObject or ContentOperatorCode.BeginInlineImage,
            ImageEditMode.RetargetAt => index == _target && op.Code == ContentOperatorCode.PaintXObject,
            _ => op.Code == ContentOperatorCode.PaintXObject && PaintsImage(op, context),
        };

        bool removes = _mode is ImageEditMode.RemoveAt or ImageEditMode.RemoveAll;
        if (IsPaint(op.Code))
        {
            for (int frame = 0; frame < _frameCount; frame++)
            {
                ref Frame open = ref _frames[frame];
                open.Paints++;
                if (hit && removes)
                {
                    open.Removed = _removed.Count;
                }
            }
        }

        if (!hit)
        {
            return;
        }

        Hits++;
        switch (_mode)
        {
            case ImageEditMode.ReplaceAt or ImageEditMode.RetargetAt:
                Replace(index, PaintBytes());
                break;
            default:
                _removed.Add(new RemovedPaint(index, -1, -1));
                break;
        }
    }

    /// <inheritdoc/>
    public override void BeginMarkedContent(in MarkedContentEvent mc, ContentContext context)
    {
        if (context.Depth != 0)
        {
            return;
        }

        if (_frameCount == _frames.Length)
        {
            Array.Resize(ref _frames, _frames.Length * 2);
        }

        _frames[_frameCount++] = new Frame(CurrentOperator, 0, -1);
        if (mc.Mcid is int mcid)
        {
            _marks.Add((CurrentOperator, mcid));
        }
    }

    /// <inheritdoc/>
    public override void EndMarkedContent(in MarkedContentEvent mc, ContentContext context)
    {
        if (context.Depth != 0 || _frameCount == 0)
        {
            return;
        }

        // §14.6: a sequence whose only paint is the removed one goes whole; an enclosing one that holds nothing else replaces it.
        Frame frame = _frames[--_frameCount];
        if (frame.Paints == 1 && frame.Removed >= 0)
        {
            _removed[frame.Removed] = _removed[frame.Removed] with { First = frame.First, Last = CurrentOperator };
        }
    }

    /// <inheritdoc/>
    public override void EndRun(ContentContext context)
    {
        foreach (RemovedPaint paint in _removed)
        {
            if (paint.First < 0)
            {
                Remove(paint.Operator);
                continue;
            }

            for (int index = paint.First; index <= paint.Last; index++)
            {
                Remove(index);
            }

            foreach ((int @operator, int mcid) in _marks)
            {
                if (@operator >= paint.First && @operator <= paint.Last)
                {
                    _removedMcids.Add(mcid);
                }
            }
        }
    }

    /// <summary>The operators that paint: path painting other than <c>n</c>, text showing, <c>sh</c>, <c>Do</c> and inline images.</summary>
    private static bool IsPaint(ContentOperatorCode code) => code is ContentOperatorCode.Stroke or ContentOperatorCode.CloseAndStroke
        or ContentOperatorCode.Fill or ContentOperatorCode.FillObsolete or ContentOperatorCode.FillEvenOdd or ContentOperatorCode.FillAndStroke
        or ContentOperatorCode.FillEvenOddAndStroke or ContentOperatorCode.CloseFillAndStroke or ContentOperatorCode.CloseFillEvenOddAndStroke
        or ContentOperatorCode.ShowText or ContentOperatorCode.ShowTextAdjusted or ContentOperatorCode.NextLineShowText
        or ContentOperatorCode.NextLineShowTextWithSpacing or ContentOperatorCode.PaintShading or ContentOperatorCode.BeginInlineImage
        or ContentOperatorCode.PaintXObject;

    private static CosDictionary Shallow(CosDictionary? source)
    {
        var copy = new CosDictionary();
        if (source is not null)
        {
            foreach (KeyValuePair<CosName, CosObject> pair in source)
            {
                copy[pair.Key] = pair.Value;
            }
        }

        return copy;
    }

    /// <summary>Whether a <c>Do</c> names the image being removed in the run's resources.</summary>
    private bool PaintsImage(in ContentOperator op, ContentContext context)
    {
        if (_image is null || op.Operands.Count < 1 || op.Operands[0].Kind != ContentOperandKind.Name)
        {
            return false;
        }

        CosObject? value = _document.ColorSpaces.FindResource(context.Resources, FileAndLayerNames.XObject, op.Operands[0].Bytes, out _);
        return value is not null && ReferenceEquals(_document.Resolve(value), _image);
    }

    /// <summary>The <c>Do</c> that paints the replacement or the form copy, placed and clipped as configured.</summary>
    private ReadOnlySpan<byte> PaintBytes()
    {
        CosName name = Name(_replacement ?? throw new InvalidOperationException("Nothing to paint was configured."));
        _writer.Clear();
        if (_fitMatrix is { } matrix)
        {
            _writer.Operator("q");
            if (_clip)
            {
                _writer.Rectangle(0, 0, 1, 1).Operator("W").Operator("n");
            }

            _writer.Number(matrix.A).Number(matrix.B).Number(matrix.C).Number(matrix.D).Number(matrix.E).Number(matrix.F).Operator("cm");
        }

        _writer.Name(name).Operator("Do");
        if (_fitMatrix is not null)
        {
            _writer.Operator("Q");
        }

        return _writer.Written;
    }

    /// <summary>
    /// Names <paramref name="value"/> in the run's <c>XObject</c> resources: the resources and their <c>XObject</c> dictionary are copied
    /// first, once per run, so other pages and forms that share them keep theirs.
    /// </summary>
    private CosName Name(CosReference value)
    {
        if (!_privateResources)
        {
            CosDictionary resources = Shallow(_resources);
            resources[FileAndLayerNames.XObject] = Shallow(
                _document.Resolve(resources.TryGetValue(FileAndLayerNames.XObject, out CosObject? existing) ? existing : null) as CosDictionary);
            _owner[KnownNames.Resources] = resources;
            _resources = resources;
            _privateResources = true;
        }

        var xobjects = (CosDictionary)_resources![FileAndLayerNames.XObject];
        for (int number = 1; ; number++)
        {
            var name = new CosName(_prefix + number.ToString(CultureInfo.InvariantCulture));
            if (!xobjects.ContainsKey(name))
            {
                xobjects[name] = value;
                return name;
            }
        }
    }

    /// <summary>An open marked-content sequence: its <c>BDC</c> or <c>BMC</c>, the paints inside so far, and the removed paint among them.</summary>
    private record struct Frame(int First, int Paints, int Removed);

    /// <summary>A paint to remove, and the marked-content sequence that goes with it (-1 when none does).</summary>
    private readonly record struct RemovedPaint(int Operator, int First, int Last);
}
