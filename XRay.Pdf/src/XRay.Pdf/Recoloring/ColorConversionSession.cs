using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using XRay.Pdf.Annotations;
using XRay.Pdf.Content;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Filters;
using XRay.Pdf.Graphics;
using XRay.Pdf.Graphics.Colors;
using XRay.Pdf.Graphics.Shadings;
using XRay.Pdf.Images;
using XRay.Pdf.Objects;
using XRay.Pdf.Writing;

namespace XRay.Pdf.Recoloring;

/// <summary>What the conversion does with a color space.</summary>
internal enum ColorAction
{
    /// <summary>Already in the target space, or paints nothing: kept.</summary>
    Keep,

    /// <summary>Converted to the target device space.</summary>
    Convert,

    /// <summary>An Indexed space whose table is converted; its codes stay.</summary>
    ConvertIndexed,

    /// <summary>An uncolored-pattern space whose underlying space is converted.</summary>
    ConvertUnderlying,

    /// <summary>A Separation or DeviceN space kept by the options.</summary>
    KeepSpot,
}

/// <summary>
/// Runs <see cref="PdfDocument.ConvertColors(DeviceColorModel, PdfColorConversionOptions)"/>: every content stream the
/// chosen pages reach is rewritten first, against the resources as they were, and then the resources those streams use are converted
/// (color spaces, images, shadings, shading patterns, soft masks and transparency groups), so every stream sees the same original
/// spaces however the resources are shared.
/// </summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §8.6.4 to §8.6.6, §8.6.8, §8.7.3, §8.7.4, §7.10.2, §8.9.5, §11.6.5.1, §11.6.6 and §14.11.5. Objects shared between
/// resources are converted once (by identity). With a page range, every resource dictionary, form, pattern, font, soft mask and
/// appearance that a page outside the range also reaches is copied before it is changed, and the copy is changed: the pages outside
/// keep their colors.
/// </para>
/// <para>
/// In strict mode the whole conversion first runs without changing anything, so the first diagnostic throws before any change.
/// </para>
/// </remarks>
internal sealed class ColorConversionSession : IDisposable
{
    private static readonly CosName AP = new("AP");
    private static readonly CosName BC = new("BC");
    private static readonly CosName BitsPerComponentKey = new("BitsPerComponent");
    private static readonly CosName BitsPerSample = new("BitsPerSample");
    private static readonly CosName CharProcs = new("CharProcs");
    private static readonly CosName CS = new("CS");
    private static readonly CosName ColorTransform = new("ColorTransform");
    private static readonly CosName DecodeKey = new("Decode");
    private static readonly CosName DestOutputProfile = new("DestOutputProfile");
    private static readonly CosName Domain = new("Domain");
    private static readonly CosName ExtGState = new("ExtGState");
    private static readonly CosName Font = new("Font");
    private static readonly CosName FunctionType = new("FunctionType");
    private static readonly CosName G = new("G");
    private static readonly CosName Group = new("Group");
    private static readonly CosName GtsPdfx = new("GTS_PDFX");
    private static readonly CosName Info = new("Info");
    private static readonly CosName Matte = new("Matte");
    private static readonly CosName Width = new("Width");
    private static readonly CosName Height = new("Height");
    private static readonly CosName N = new("N");
    private static readonly CosName S = new("S");
    private static readonly CosName Subtype = new("Subtype");
    private static readonly CosName ColorSpaceKey = new("ColorSpace");
    private static readonly CosName OutputCondition = new("OutputCondition");
    private static readonly CosName OutputConditionIdentifier = new("OutputConditionIdentifier");
    private static readonly CosName OutputIntentKey = new("OutputIntent");
    private static readonly CosName OutputIntents = new("OutputIntents");
    private static readonly CosName PageType = new("Page");
    private static readonly CosName PagesType = new("Pages");
    private static readonly CosName PaintType = new("PaintType");
    private static readonly CosName Parent = new("Parent");
    private static readonly CosName P = new("P");
    private static readonly CosName PatternKey = new("Pattern");
    private static readonly CosName PatternType = new("PatternType");
    private static readonly CosName RangeKey = new("Range");
    private static readonly CosName Shading = new("Shading");
    private static readonly CosName Size = new("Size");
    private static readonly CosName SMask = new("SMask");
    private static readonly CosName TypeKey = KnownNames.Type;
    private static readonly CosName XObject = new("XObject");

    /// <summary>The stream dictionary entries that describe encoded data (Table 5), dropped when the data is written again.</summary>
    private static readonly CosName[] EncodingEntries =
    [
        FilterNames.Filter,
        FilterNames.DecodeParms,
        FilterNames.F,
        new("FFilter"),
        new("FDecodeParms"),
        FilterNames.DL,
        new("Length"),
    ];

    private readonly PdfDocument _document;
    private readonly PdfColorConversionOptions _options;
    private readonly bool _dry;
    private readonly HashSet<CosObject> _outside = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<CosObject, CosObject> _clones = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<CosObject> _queued = new(ReferenceEqualityComparer.Instance);
    private readonly Queue<Unit> _units = new();
    private readonly List<ResourceUse> _resources = [];
    private readonly HashSet<CosDictionary> _seenResources = new(ReferenceEqualityComparer.Instance);
    private readonly List<(CosDictionary Owner, PdfDefaultColorSpaces Defaults)> _groups = [];
    private readonly List<(CosDictionary Mask, PdfDefaultColorSpaces Defaults)> _softMasks = [];
    private readonly Dictionary<CosObject, CosObject?> _converted = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<CosObject> _spots = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<CosObject> _kept = new(ReferenceEqualityComparer.Instance);
    private readonly List<Diagnostic> _diagnostics = [];
    private readonly ColorConversionEditor _editor;
    private bool _subset;
    private int _images;
    private int _shadings;

    private ColorConversionSession(PdfDocument document, DeviceColorModel target, PdfColorConversionOptions options, bool dry)
    {
        _document = document;
        _options = options;
        _dry = dry;
        Target = new ColorTarget(document, target, options);
        _editor = new ColorConversionEditor(this);
    }

    /// <summary>Gets the target.</summary>
    public ColorTarget Target { get; }

    /// <summary>Gets whether this run only looks: it records what it would keep and changes nothing.</summary>
    public bool IsDryRun => _dry;

    /// <summary>Gets the image recolorer, whose buffers every image of the run shares.</summary>
    public ImageRecolorer Recolorer { get; } = new();

    /// <summary>Converts <paramref name="document"/>'s colors.</summary>
    public static PdfColorConversionResult Run(PdfDocument document, DeviceColorModel target, PdfColorConversionOptions options)
    {
        (int first, int count) = (options.Pages ?? Range.All).GetOffsetAndLength(document.Pages.Count);
        ReadOnlyMemory<byte> profile = OutputProfile(document, target, options);
        if (document.DiagnosticSink.IsStrict)
        {
            using var dry = new ColorConversionSession(document, target, options, dry: true);
            dry.Execute(first, count);
        }

        using var session = new ColorConversionSession(document, target, options, dry: false);
        if (!profile.IsEmpty)
        {
            session.AddOutputIntent(profile);
        }

        session.Execute(first, count);
        return new PdfColorConversionResult(session._editor.OperatorsRewritten, session._images + session._editor.InlineImages, session._shadings, [.. session._diagnostics]);
    }

    public void Dispose() => Recolorer.Dispose();

    /// <summary>What the conversion does with colors in <paramref name="space"/> painted where <paramref name="defaults"/> are in effect.</summary>
    /// <remarks>ISO 32000-2 §8.6.5.6, §8.6.6.3 to §8.6.6.5 and §8.7.3.3.</remarks>
    public ColorAction Classify(PdfColorSpace space, PdfDefaultColorSpaces defaults)
    {
        switch (space.Family)
        {
            case PdfColorSpaceFamily.DeviceGray or PdfColorSpaceFamily.DeviceRgb or PdfColorSpaceFamily.DeviceCmyk:
                return ReferenceEquals(defaults.Remap(space), space) && space.Family == Target.Family ? ColorAction.Keep : ColorAction.Convert;
            case PdfColorSpaceFamily.Indexed:
                return Classify(((PdfIndexedColorSpace)space).Base, defaults) switch
                {
                    ColorAction.Keep => ColorAction.Keep,
                    ColorAction.KeepSpot => ColorAction.KeepSpot,
                    _ => ColorAction.ConvertIndexed,
                };
            case PdfColorSpaceFamily.Pattern:
                return ((PdfPatternColorSpace)space).Underlying is not { } underlying
                    ? ColorAction.Keep
                    : Classify(underlying, defaults) switch
                    {
                        ColorAction.Keep => ColorAction.Keep,
                        ColorAction.KeepSpot => ColorAction.KeepSpot,
                        _ => ColorAction.ConvertUnderlying,
                    };
            case PdfColorSpaceFamily.Separation or PdfColorSpaceFamily.DeviceN:
                // A space that paints nothing (the colorant None, every DeviceN colorant None) stays so; converting it would paint.
                return Target.GetConverter(space, defaults, null).PaintsNothing ? ColorAction.Keep
                    : _options.ConvertSpotColors ? ColorAction.Convert : ColorAction.KeepSpot;
            default:
                return ColorAction.Convert;
        }
    }

    /// <summary>Records a Separation or DeviceN space kept (once per space).</summary>
    public void RecordSpot(PdfColorSpace space)
    {
        PdfColorSpace spot = space switch
        {
            PdfIndexedColorSpace indexed => indexed.Base,
            PdfPatternColorSpace { Underlying: { } underlying } => underlying is PdfIndexedColorSpace inner ? inner.Base : underlying,
            _ => space,
        };
        if (!_spots.Add(spot.CosObject))
        {
            return;
        }

        string name = spot is PdfSeparationColorSpace separation ? $"the Separation space of /{separation.ColorantName.Value}" : "a DeviceN space";
        Report(ColorDiagnostics.ColorConversionSpotKept, $"{name} is kept; its colors are not converted.", spot.Reference);
    }

    /// <summary>Records an image kept as it was.</summary>
    public void RecordImageKept(CosReference? reference, string what) =>
        Report(ColorDiagnostics.ColorConversionImageKept, $"{what} is kept in its own color space: its samples cannot be converted.", reference);

    /// <summary>Whether an image's Decode array is its space's default one (Table 88) at <paramref name="bitsPerComponent"/>.</summary>
    public static bool IsDefaultDecode(PdfImage image, PdfColorSpace space, int bitsPerComponent)
    {
        IReadOnlyList<double> decode = image.DecodeArray;
        double[] standard = space.GetDefaultDecode(bitsPerComponent);
        if (decode.Count < standard.Length)
        {
            return true;
        }

        for (int i = 0; i < standard.Length; i++)
        {
            if (Math.Abs(decode[i] - standard[i]) > 1e-9)
            {
                return false;
            }
        }

        return true;
    }

    private void Report(DiagnosticCode code, string message, CosReference? reference)
    {
        var diagnostic = new Diagnostic(code, code.DefaultSeverity, message, objectReference: reference);
        _diagnostics.Add(diagnostic);
        _document.ReportDiagnostic(diagnostic);
    }

    /// <summary>The output intent profile to add, checked before anything changes; empty when none is to be added.</summary>
    private static ReadOnlyMemory<byte> OutputProfile(PdfDocument document, DeviceColorModel target, PdfColorConversionOptions options)
    {
        if (!options.AddOutputIntent)
        {
            return ReadOnlyMemory<byte>.Empty;
        }

        int components = target switch { DeviceColorModel.Gray => 1, DeviceColorModel.Cmyk => 4, _ => 3 };
        if (document.OutputIntents.Any(intent => intent.DestinationProfile is { } existing && existing.ComponentCount == components))
        {
            return ReadOnlyMemory<byte>.Empty;
        }

        ReadOnlyMemory<byte> profile = options.OutputIntentProfile;
        if (profile.IsEmpty)
        {
            return target == DeviceColorModel.Rgb
                ? PdfIccBasedColorSpace.CreateSrgbProfileData()
                : throw new InvalidOperationException("An output intent for a gray or CMYK target needs the device's ICC profile: set PdfColorConversionOptions.OutputIntentProfile (ISO 32000-2 §14.11.5, Table 401).");
        }

        if (IccProfileHeader.Parse(profile.Span) is not { IsSupportedForPdf: true } header || header.ComponentCount != components)
        {
            throw new ArgumentException(
                string.Create(CultureInfo.InvariantCulture, $"The output intent profile shall be an ICC profile of {components} components, the target's (ISO 32000-2 §14.11.5)."),
                nameof(options));
        }

        return profile;
    }

    /// <summary>Adds a <c>GTS_PDFX</c> output intent with <paramref name="profile"/> before every other output intent (§14.11.5, Table 401).</summary>
    private void AddOutputIntent(ReadOnlyMemory<byte> profile)
    {
        var stream = new CosStream(new CosDictionary { [N] = new CosInteger(Target.Components) }, ReadOnlyMemory<byte>.Empty);
        stream.Dictionary[FilterNames.Filter] = FilterNames.FlateDecode;
        _document.EncodeStream(stream, profile.Span);
        var intent = new CosDictionary
        {
            [TypeKey] = OutputIntentKey,
            [S] = GtsPdfx,
            [OutputConditionIdentifier] = Text("Custom"),
            [OutputCondition] = Text(string.Create(CultureInfo.InvariantCulture, $"The {Target.Model} device of PdfDocument.ConvertColors")),
            [Info] = Text("Custom"),
            [DestOutputProfile] = _document.AddObject(stream),
        };
        CosReference reference = _document.AddObject(intent);
        if (_document.Resolve(_document.Catalog.GetValueOrDefault(OutputIntents)) is CosArray intents)
        {
            intents.Insert(0, reference);
        }
        else
        {
            _document.Catalog[OutputIntents] = new CosArray([reference]);
        }

        _document.RequireFeature(VersionedFeatures.OutputIntent);

        static CosString Text(string text) => new(System.Text.Encoding.ASCII.GetBytes(text));
    }

    private void Execute(int first, int count)
    {
        _subset = count < _document.Pages.Count;
        if (_subset)
        {
            MarkOutside(first, count);
        }

        for (int index = first; index < first + count; index++)
        {
            _units.Enqueue(new Unit(UnitKind.Page, null, null, _document.Pages[index], null));
        }

        while (_units.Count > 0)
        {
            Process(_units.Dequeue());
        }

        foreach (ResourceUse use in _resources)
        {
            ConvertResources(use);
        }

        foreach ((CosDictionary mask, PdfDefaultColorSpaces defaults) in _softMasks)
        {
            ConvertBackdrop(mask, defaults);
        }

        foreach ((CosDictionary owner, PdfDefaultColorSpaces defaults) in _groups)
        {
            ConvertGroup(owner, defaults);
        }

        foreach (ResourceUse use in _resources)
        {
            RemoveTargetDefault(use.Resources);
        }
    }

    // ---- Phase 1: content ----

    private void Process(Unit unit)
    {
        PdfPage page = unit.Page;
        _editor.OutputIntent = _document.GetOutputIntent(page);
        switch (unit.Kind)
        {
            case UnitKind.Page:
                CosDictionary? resources = OwnPageResources(page);
                _editor.WritesInitialColors = true;
                _ = page.RewriteContent(_editor);

                PdfDefaultColorSpaces defaults = _document.ColorSpaces.GetDefaults(resources);
                if (_document.Resolve(page.Dictionary.GetValueOrDefault(Group)) is CosDictionary)
                {
                    _groups.Add((page.Dictionary, defaults));
                }

                Collect(resources, page);
                if (_options.IncludeAnnotations)
                {
                    CollectAppearances(page);
                }

                break;
            case UnitKind.Form or UnitKind.Appearance:
                CosStream stream = unit.Stream!;
                var form = new PdfFormXObject(_document, stream, unit.Reference);
                _editor.WritesInitialColors = unit.Kind == UnitKind.Appearance;
                CosDictionary? formResources = OwnEntry(stream.Dictionary, KnownNames.Resources) as CosDictionary;
                Rewrite(form);
                PdfDefaultColorSpaces formDefaults = _document.ColorSpaces.GetDefaults(formResources);
                if (_document.Resolve(stream.Dictionary.GetValueOrDefault(Group)) is CosDictionary)
                {
                    _groups.Add((stream.Dictionary, formDefaults));
                }

                Collect(formResources, page);
                break;
            case UnitKind.Glyph:
                _editor.WritesInitialColors = false;
                RewriteGlyph(unit.Stream!, unit.Resources);
                break;
        }
    }

    // A dry run's editor makes no edits, so these store nothing.
    private void Rewrite(PdfFormXObject form) => _ = form.RewriteContent(_editor);

    private void RewriteGlyph(CosStream stream, CosDictionary? resources) =>
        _ = ContentRewriting.RewriteStream(stream, resources, _document, _editor, ContentInterpreter.DefaultOptions);

    /// <summary>Queues the content a resource dictionary reaches (forms, colored tiling patterns, soft mask groups, Type 3 glyphs) and keeps it for phase 2.</summary>
    private void Collect(CosDictionary? resources, PdfPage page)
    {
        if (resources is null || !_seenResources.Add(resources))
        {
            return;
        }

        PdfDefaultColorSpaces defaults = _document.ColorSpaces.GetDefaults(resources);
        _resources.Add(new ResourceUse(resources, defaults, page));
        if (OwnEntry(resources, XObject) is CosDictionary xobjects)
        {
            foreach (CosName name in xobjects.Keys.ToArray())
            {
                if (_document.Resolve(xobjects[name]) is CosStream { Dictionary: var dictionary } && IsName(dictionary, Subtype, "Form"))
                {
                    QueueStream(xobjects, name, UnitKind.Form, page, null);
                }
            }
        }

        if (OwnEntry(resources, PatternKey) is CosDictionary patterns)
        {
            foreach (CosName name in patterns.Keys.ToArray())
            {
                if (_document.Resolve(patterns[name]) is CosStream { Dictionary: var dictionary }
                    && Integer(dictionary, PatternType) == 1 && Integer(dictionary, PaintType) == 1)
                {
                    QueueStream(patterns, name, UnitKind.Form, page, null);
                }
            }
        }

        if (OwnEntry(resources, ExtGState) is CosDictionary states)
        {
            foreach (CosName name in states.Keys.ToArray())
            {
                if (_document.Resolve(states[name]) is not CosDictionary state || _document.Resolve(state.GetValueOrDefault(SMask)) is not CosDictionary)
                {
                    continue;
                }

                CosDictionary ownedState = (CosDictionary)OwnEntry(states, name)!;
                CosDictionary mask = (CosDictionary)OwnEntry(ownedState, SMask)!;
                if (_document.Resolve(mask.GetValueOrDefault(G)) is CosStream)
                {
                    if (!_softMasks.Any(entry => ReferenceEquals(entry.Mask, mask)))
                    {
                        _softMasks.Add((mask, defaults));
                    }

                    QueueStream(mask, G, UnitKind.Form, page, null);
                }
            }
        }

        if (OwnEntry(resources, Font) is CosDictionary fonts)
        {
            foreach (CosName name in fonts.Keys.ToArray())
            {
                if (_document.Resolve(fonts[name]) is not CosDictionary font || !IsName(font, Subtype, "Type3"))
                {
                    continue;
                }

                CosDictionary ownedFont = (CosDictionary)OwnEntry(fonts, name)!;
                CosDictionary? glyphResources = OwnEntry(ownedFont, KnownNames.Resources) as CosDictionary;
                if (OwnEntry(ownedFont, CharProcs) is CosDictionary procs)
                {
                    foreach (CosName glyph in procs.Keys.ToArray())
                    {
                        QueueStream(procs, glyph, UnitKind.Glyph, page, glyphResources ?? resources);
                    }
                }

                Collect(glyphResources, page);
            }
        }
    }

    private void CollectAppearances(PdfPage page)
    {
        foreach (PdfAnnotation annotation in page.Annotations)
        {
            if (OwnEntry(annotation.Dictionary, AP) is not CosDictionary appearances)
            {
                continue;
            }

            foreach (CosName key in appearances.Keys.ToArray())
            {
                switch (_document.Resolve(appearances[key]))
                {
                    case CosStream:
                        QueueStream(appearances, key, UnitKind.Appearance, page, null);
                        break;
                    case CosDictionary:
                        CosDictionary states = (CosDictionary)OwnEntry(appearances, key)!;
                        foreach (CosName state in states.Keys.ToArray())
                        {
                            if (_document.Resolve(states[state]) is CosStream)
                            {
                                QueueStream(states, state, UnitKind.Appearance, page, null);
                            }
                        }

                        break;
                }
            }
        }
    }

    private void QueueStream(CosDictionary holder, CosName key, UnitKind kind, PdfPage page, CosDictionary? resources)
    {
        if (OwnEntry(holder, key) is not CosStream stream || !_queued.Add(stream))
        {
            return;
        }

        _units.Enqueue(new Unit(kind, stream, holder[key] as CosReference, page, resources));
    }

    // ---- Phase 2: resources ----

    private void ConvertResources(ResourceUse use)
    {
        CosDictionary resources = use.Resources;
        PdfDefaultColorSpaces defaults = use.Defaults;
        PdfOutputIntent? intent = _document.GetOutputIntent(use.Page);
        if (Sub(resources, ColorSpaceKey) is { } spaces)
        {
            foreach (CosName name in spaces.Keys.ToArray())
            {
                if (name.Equals(ColorSpaceNames.DefaultGray) || name.Equals(ColorSpaceNames.DefaultRgb) || name.Equals(ColorSpaceNames.DefaultCmyk))
                {
                    continue;
                }

                if (ConvertSpaceEntry(spaces[name], defaults, intent) is { } replacement)
                {
                    Own(resources, ColorSpaceKey)![name] = replacement;
                }
            }
        }

        if (Sub(resources, XObject) is { } xobjects)
        {
            foreach (CosName name in xobjects.Keys.ToArray())
            {
                if (_document.Resolve(xobjects[name]) is CosStream { Dictionary: var dictionary } && IsName(dictionary, Subtype, "Image")
                    && ConvertImage(xobjects[name], defaults, intent) is { } replacement)
                {
                    Own(resources, XObject)![name] = replacement;
                }
            }
        }

        if (Sub(resources, Shading) is { } shadings)
        {
            foreach (CosName name in shadings.Keys.ToArray())
            {
                if (ConvertShading(shadings[name], defaults, intent) is { } replacement)
                {
                    Own(resources, Shading)![name] = replacement;
                }
            }
        }

        if (Sub(resources, PatternKey) is { } patterns)
        {
            foreach (CosName name in patterns.Keys.ToArray())
            {
                if (ConvertShadingPattern(patterns[name], defaults, intent) is { } replacement)
                {
                    Own(resources, PatternKey)![name] = replacement;
                }
            }
        }
    }

    private CosDictionary? Sub(CosDictionary resources, CosName key) => _document.Resolve(resources.GetValueOrDefault(key)) as CosDictionary;

    /// <summary>Converts an Indexed space's table or an uncolored-pattern space's underlying space; <see langword="null"/> when the entry stays.</summary>
    private CosObject? ConvertSpaceEntry(CosObject value, PdfDefaultColorSpaces defaults, PdfOutputIntent? intent)
    {
        CosObject resolved = _document.Resolve(value);
        if (resolved is not CosArray)
        {
            return null;
        }

        if (_converted.TryGetValue(resolved, out CosObject? known))
        {
            return known;
        }

        PdfColorSpace space = _document.ColorSpaces.Get(value);
        CosObject? replacement = Classify(space, defaults) switch
        {
            ColorAction.ConvertIndexed => ConvertIndexed((PdfIndexedColorSpace)space, defaults, intent) is { } indexed ? indexed.Reference ?? indexed.CosObject : null,
            ColorAction.ConvertUnderlying when !_dry => new CosArray([ColorSpaceNames.Pattern, Target.Name]),
            _ => null,
        };
        _converted[resolved] = replacement;
        return replacement;
    }

    /// <summary>A new Indexed space over the target with the converted table (§8.6.6.3); the codes are unchanged.</summary>
    private PdfIndexedColorSpace? ConvertIndexed(PdfIndexedColorSpace space, PdfDefaultColorSpaces defaults, PdfOutputIntent? intent)
    {
        if (_dry)
        {
            return null;
        }

        PdfColorSpace baseSpace = space.Base;
        int entries = space.HighValue + 1;
        int inputs = baseSpace.ComponentCount;
        byte[] lookup = new byte[entries * inputs];
        space.GetLookup().Span[..Math.Min(lookup.Length, space.GetLookup().Length)].CopyTo(lookup);
        byte[] converted = new byte[entries * Target.Components];
        byte[] rgb = new byte[entries * 3];
        Target.Convert(Target.GetConverter(baseSpace, defaults, intent), lookup, converted, entries, rgb);
        return _document.CreateIndexedColorSpace(Target.Space, converted);
    }

    /// <summary>Converts an image XObject (§8.9.5); <see langword="null"/> when it stays as it is.</summary>
    private CosObject? ConvertImage(CosObject value, PdfDefaultColorSpaces defaults, PdfOutputIntent? intent)
    {
        CosObject resolved = _document.Resolve(value);
        if (_converted.TryGetValue(resolved, out CosObject? known))
        {
            return known;
        }

        CosObject? replacement = ConvertImageCore(value, defaults, intent);
        _converted[resolved] = replacement;
        if (replacement is not null)
        {
            _images++;
        }

        return replacement;
    }

    private CosReference? ConvertImageCore(CosObject value, PdfDefaultColorSpaces defaults, PdfOutputIntent? intent)
    {
        if (PdfImage.Create(_document, value) is not { IsImageMask: false } image)
        {
            return null;
        }

        CosStream source = image.Stream!;
        if (image.ColorSpace is { } declared)
        {
            ColorAction action = Classify(declared, defaults);
            if (action == ColorAction.KeepSpot)
            {
                RecordSpot(declared);
                return null;
            }

            if (action == ColorAction.Keep)
            {
                return null;
            }

            if (action == ColorAction.ConvertIndexed)
            {
                if (_dry || ConvertIndexed((PdfIndexedColorSpace)declared, defaults, intent) is not { } indexed)
                {
                    return null;
                }

                CosStream palette = Copy(source, keepEncoding: true);
                palette.Dictionary[ColorSpaceKey] = indexed.Reference ?? indexed.CosObject;
                return _document.AddObject(palette);
            }
        }

        if (image.MaskKind == PdfImageMaskKind.ColorKey || image.SoftMaskInData != PdfSoftMaskInData.None)
        {
            Kept(image);
            return null;
        }

        using DecodedImage? decoded = image.Decode();
        PdfColorSpace? space = decoded is null ? null : image.ResolveColorSpace(decoded);
        if (decoded is null || space is null || space.ComponentCount != decoded.Geometry.Components)
        {
            Kept(image);
            return null;
        }

        if (Classify(space, defaults) is not (ColorAction.Convert or ColorAction.ConvertIndexed))
        {
            return null;
        }

        if (_dry)
        {
            return null;
        }

        int width = decoded.Geometry.Width;
        int height = decoded.Geometry.Height;
        int length = checked(width * height * Target.Components);
        byte[] samples = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            PdfColorConverter converter = Target.GetConverter(space, defaults, intent);
            Recolorer.Recolor(decoded, image.CreateDecodeMap(decoded), IsDefaultDecode(image, space, decoded.Geometry.BitsPerComponent), converter, Target, samples.AsSpan(0, length));
            CosStream stream = Copy(source, keepEncoding: false);
            CosDictionary dictionary = stream.Dictionary;
            dictionary.Remove(DecodeKey);
            dictionary[ColorSpaceKey] = Target.Name;
            dictionary[BitsPerComponentKey] = new CosInteger(8);
            dictionary[Width] = new CosInteger(width); // what the codec reported wins over the dictionary (§7.4.9)
            dictionary[Height] = new CosInteger(height);
            if (IsDct(source) && width <= ushort.MaxValue && height <= ushort.MaxValue)
            {
                // No color transform: the samples are coded as they are, so only the quantization of quality 100 changes them.
                var parameters = new CosDictionary { [ColorTransform] = new CosInteger(0) };
                dictionary[FilterNames.Filter] = FilterNames.DctDecode;
                if (Target.Components == 3)
                {
                    dictionary[FilterNames.DecodeParms] = parameters;
                }

                var output = new ArrayBufferWriter<byte>(Math.Max(256, length / 4));
                new DctEncoder(DctQuality, DctChromaSubsampling.None).Encode(samples.AsSpan(0, length), output, new StreamEncoderContext { StreamDictionary = dictionary, Parameters = parameters });
                stream.EncodedData = output.WrittenSpan.ToArray();
            }
            else
            {
                dictionary[FilterNames.Filter] = FilterNames.FlateDecode;
                _document.EncodeStream(stream, samples.AsSpan(0, length));
            }

            ConvertMatte(stream, space, defaults, intent);
            return _document.AddObject(stream);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(samples);
        }
    }

    /// <summary>The quality DCT images are encoded again with: high enough that a re-encoded photograph stays within a level or two of its original.</summary>
    internal const int DctQuality = 100;

    private void Kept(PdfImage image)
    {
        if (_kept.Add(image.Stream!))
        {
            RecordImageKept(image.Reference, "an image XObject");
        }
    }

    private bool IsDct(CosStream stream) => _document.Resolve(stream.Dictionary.GetValueOrDefault(FilterNames.Filter)) switch
    {
        CosName name => name.Equals(FilterNames.DctDecode),
        CosArray { Count: > 0 } filters => _document.Resolve(filters[^1]) is CosName last && last.Equals(FilterNames.DctDecode),
        _ => false,
    };

    /// <summary>
    /// The soft mask of a converted image keeps its samples; its <c>Matte</c> (the preblending color, in the parent's space,
    /// §11.6.5.3) is converted, in a copy of the mask.
    /// </summary>
    private void ConvertMatte(CosStream image, PdfColorSpace space, PdfDefaultColorSpaces defaults, PdfOutputIntent? intent)
    {
        if (_document.Resolve(image.Dictionary.GetValueOrDefault(SMask)) is not CosStream mask
            || _document.Resolve(mask.Dictionary.GetValueOrDefault(Matte)) is not CosArray matte)
        {
            return;
        }

        Span<float> input = stackalloc float[PdfColor.MaxComponents];
        int count = Math.Min(matte.Count, input.Length);
        for (int i = 0; i < count; i++)
        {
            input[i] = (float)(_document.Resolve(matte[i]) is CosNumber number ? number.ToDouble() : 0);
        }

        Span<float> output = stackalloc float[4];
        Target.Convert(Target.GetConverter(space, defaults, intent), input[..count], output);
        CosStream copy = Copy(mask, keepEncoding: true);
        copy.Dictionary[Matte] = Numbers(output[..Target.Components]);
        image.Dictionary[SMask] = _document.AddObject(copy);
    }

    /// <summary>Converts a shading (§8.7.4.3 to §8.7.4.5); <see langword="null"/> when it stays as it is.</summary>
    private CosObject? ConvertShading(CosObject value, PdfDefaultColorSpaces defaults, PdfOutputIntent? intent)
    {
        CosObject resolved = _document.Resolve(value);
        if (_converted.TryGetValue(resolved, out CosObject? known))
        {
            return known;
        }

        CosObject? replacement = _document.GetShading(value) is { IsValid: true } shading ? ShadingRecoloring.Convert(this, shading, defaults, intent) : null;
        _converted[resolved] = replacement;
        if (replacement is not null)
        {
            _shadings++;
        }

        return replacement;
    }

    /// <summary>Converts a shading pattern's shading in a copy of the pattern (§8.7.4.2); <see langword="null"/> when it stays.</summary>
    private CosObject? ConvertShadingPattern(CosObject value, PdfDefaultColorSpaces defaults, PdfOutputIntent? intent)
    {
        CosObject resolved = _document.Resolve(value);
        if (resolved is not CosDictionary pattern || Integer(pattern, PatternType) != 2 || !pattern.TryGetValue(Shading, out CosObject? shading))
        {
            return null;
        }

        if (_converted.TryGetValue(resolved, out CosObject? known))
        {
            return known;
        }

        CosObject? replacement = null;
        if (ConvertShading(shading, defaults, intent) is { } converted && !_dry)
        {
            CosDictionary copy = CopyDictionary(pattern);
            copy[Shading] = converted;
            replacement = _document.AddObject(copy);
        }

        _converted[resolved] = replacement;
        return replacement;
    }

    /// <summary>Converts a luminosity soft mask's backdrop color from its group's space to the target (§11.6.5.2, Table 144).</summary>
    private void ConvertBackdrop(CosDictionary mask, PdfDefaultColorSpaces defaults)
    {
        if (_document.Resolve(mask.GetValueOrDefault(BC)) is not CosArray backdrop
            || _document.Resolve(mask.GetValueOrDefault(G)) is not CosStream group
            || _document.Resolve(group.Dictionary.GetValueOrDefault(Group)) is not CosDictionary attributes
            || !attributes.TryGetValue(CS, out CosObject? groupSpace))
        {
            return;
        }

        PdfColorSpace space = _document.ColorSpaces.Get(groupSpace);
        if (Classify(space, defaults) != ColorAction.Convert || _dry)
        {
            return;
        }

        Span<float> input = stackalloc float[PdfColor.MaxComponents];
        int count = Math.Min(backdrop.Count, input.Length);
        for (int i = 0; i < count; i++)
        {
            input[i] = (float)(_document.Resolve(backdrop[i]) is CosNumber number ? number.ToDouble() : 0);
        }

        Span<float> output = stackalloc float[4];
        Target.Convert(Target.GetConverter(space, defaults, null), input[..count], output);
        mask[BC] = Numbers(output[..Target.Components]);
    }

    /// <summary>Sets a transparency group's color space to the target (§11.6.6, Table 145).</summary>
    private void ConvertGroup(CosDictionary owner, PdfDefaultColorSpaces defaults)
    {
        if (_dry || _document.Resolve(owner.GetValueOrDefault(Group)) is not CosDictionary attributes || !attributes.TryGetValue(CS, out CosObject? value))
        {
            return;
        }

        if (Classify(_document.ColorSpaces.Get(value), defaults) == ColorAction.Convert)
        {
            CosDictionary group = (CosDictionary)OwnEntry(owner, Group)!;
            group[CS] = Target.Name;
        }
    }

    /// <summary>
    /// Removes the default space of the target's own family (§8.6.5.6): every color painted through it is now written in the device
    /// space, which it would otherwise remap again.
    /// </summary>
    private void RemoveTargetDefault(CosDictionary resources)
    {
        CosName key = Target.Model switch
        {
            DeviceColorModel.Gray => ColorSpaceNames.DefaultGray,
            DeviceColorModel.Cmyk => ColorSpaceNames.DefaultCmyk,
            _ => ColorSpaceNames.DefaultRgb,
        };
        if (!_dry && Sub(resources, ColorSpaceKey) is { } spaces && spaces.ContainsKey(key))
        {
            Own(resources, ColorSpaceKey)!.Remove(key);
        }
    }

    // ---- Writing helpers ----

    /// <summary>Gets the document.</summary>
    public PdfDocument Document => _document;

    /// <summary>A number array of the components.</summary>
    internal static CosArray Numbers(ReadOnlySpan<float> values)
    {
        var array = new CosArray();
        foreach (float value in values)
        {
            array.Add(new CosReal(Math.Round(value, 5)));
        }

        return array;
    }

    /// <summary>Copies a stream: its dictionary entries, and its encoded data with the entries that describe it or none of them.</summary>
    internal static CosStream Copy(CosStream stream, bool keepEncoding)
    {
        CosDictionary dictionary = CopyDictionary(stream.Dictionary);
        if (!keepEncoding)
        {
            foreach (CosName key in EncodingEntries)
            {
                dictionary.Remove(key);
            }
        }

        return new CosStream(dictionary, keepEncoding ? stream.EncodedData : ReadOnlyMemory<byte>.Empty);
    }

    internal static CosDictionary CopyDictionary(CosDictionary dictionary)
    {
        var copy = new CosDictionary();
        foreach (KeyValuePair<CosName, CosObject> entry in dictionary)
        {
            copy[entry.Key] = entry.Value;
        }

        return copy;
    }

    /// <summary>Writes a Type 0 sampled function of <paramref name="samples"/> 16-bit values (§7.10.2, Table 39): first input varying fastest.</summary>
    internal CosReference SampledFunction(ReadOnlySpan<double> domain, int samplesPerInput, int outputs, ReadOnlySpan<ushort> samples)
    {
        int inputs = domain.Length / 2;
        var dictionary = new CosDictionary
        {
            [FunctionType] = new CosInteger(0),
            [Domain] = new CosArray(domain.ToArray().Select(static value => (CosObject)new CosReal(value))),
            [RangeKey] = new CosArray(Enumerable.Range(0, outputs).SelectMany(static _ => new CosObject[] { new CosInteger(0), new CosInteger(1) })),
            [Size] = new CosArray(Enumerable.Range(0, inputs).Select(_ => (CosObject)new CosInteger(samplesPerInput))),
            [BitsPerSample] = new CosInteger(16),
            [FilterNames.Filter] = FilterNames.FlateDecode,
        };
        byte[] data = new byte[samples.Length * 2];
        for (int i = 0; i < samples.Length; i++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(2 * i), samples[i]);
        }

        var stream = new CosStream(dictionary, ReadOnlyMemory<byte>.Empty);
        _document.EncodeStream(stream, data);
        _document.RequireFeature(VersionedFeatures.SampledFunction);
        return _document.AddObject(stream);
    }

    // ---- Ownership (page ranges) ----

    /// <summary>Marks every object a page outside the range reaches (not through Parent or P, nor into other pages), so it is copied before it is changed.</summary>
    private void MarkOutside(int first, int count)
    {
        var stack = new Stack<CosObject>();
        var starts = new HashSet<CosObject>(ReferenceEqualityComparer.Instance);
        for (int index = 0; index < _document.Pages.Count; index++)
        {
            if (index >= first && index < first + count)
            {
                continue;
            }

            PdfPage page = _document.Pages[index];
            starts.Add(page.Dictionary);
            stack.Push(page.Dictionary);
            if (page.Resources is { } inherited)
            {
                stack.Push(inherited);
            }
        }

        while (stack.Count > 0)
        {
            switch (_document.Resolve(stack.Pop()))
            {
                case CosDictionary dictionary when IsPageNode(dictionary) && !starts.Contains(dictionary):
                    break;
                case CosDictionary dictionary when _outside.Add(dictionary):
                    foreach (KeyValuePair<CosName, CosObject> entry in dictionary)
                    {
                        if (!entry.Key.Equals(Parent) && !entry.Key.Equals(P))
                        {
                            stack.Push(entry.Value);
                        }
                    }

                    break;
                case CosStream stream when _outside.Add(stream):
                    foreach (KeyValuePair<CosName, CosObject> entry in stream.Dictionary)
                    {
                        stack.Push(entry.Value);
                    }

                    break;
                case CosArray array when _outside.Add(array):
                    foreach (CosObject item in array)
                    {
                        stack.Push(item);
                    }

                    break;
            }
        }
    }

    private bool IsPageNode(CosDictionary? dictionary) =>
        dictionary is not null && _document.Resolve(dictionary.GetValueOrDefault(TypeKey)) is CosName type && (type.Equals(PageType) || type.Equals(PagesType));

    /// <summary>The page's resources, copied onto the page first when a page outside the range shares them.</summary>
    private CosDictionary? OwnPageResources(PdfPage page)
    {
        if (page.Resources is not { } resources)
        {
            return null;
        }

        if (!page.Dictionary.ContainsKey(KnownNames.Resources))
        {
            if (!_subset || _dry || !_outside.Contains(resources))
            {
                return resources;
            }

            CosDictionary copy = (CosDictionary)Clone(resources);
            page.Dictionary[KnownNames.Resources] = copy;
            return copy;
        }

        return OwnEntry(page.Dictionary, KnownNames.Resources) as CosDictionary;
    }

    /// <summary>The value of <paramref name="key"/> in <paramref name="holder"/>, resolved; first copied into the holder when a page outside the range reaches it.</summary>
    private CosObject? OwnEntry(CosDictionary holder, CosName key)
    {
        if (!holder.TryGetValue(key, out CosObject? value))
        {
            return null;
        }

        CosObject resolved = _document.Resolve(value);
        if (!_subset || _dry || resolved is not (CosDictionary or CosStream or CosArray) || !_outside.Contains(resolved))
        {
            return resolved;
        }

        CosObject copy = Clone(resolved);
        holder[key] = value is CosReference && copy is not CosArray ? IndirectOf(copy) : copy;
        return copy;
    }

    /// <summary>A resources subdictionary that may be changed: <see cref="OwnEntry"/>.</summary>
    private CosDictionary? Own(CosDictionary resources, CosName key) => OwnEntry(resources, key) as CosDictionary;

    private readonly Dictionary<CosObject, CosReference> _indirect = new(ReferenceEqualityComparer.Instance);

    private CosReference IndirectOf(CosObject copy)
    {
        if (!_indirect.TryGetValue(copy, out CosReference? reference))
        {
            reference = _document.AddObject(copy);
            _indirect[copy] = reference;
        }

        return reference;
    }

    private CosObject Clone(CosObject original)
    {
        if (_clones.TryGetValue(original, out CosObject? clone))
        {
            return clone;
        }

        clone = original switch
        {
            CosStream stream => Copy(stream, keepEncoding: true),
            CosDictionary dictionary => CopyDictionary(dictionary),
            CosArray array => new CosArray(array),
            _ => original,
        };
        _clones[original] = clone;
        return clone;
    }

    private bool IsName(CosDictionary dictionary, CosName key, string name) =>
        _document.Resolve(dictionary.GetValueOrDefault(key)) is CosName value && value.Value == name;

    private int? Integer(CosDictionary dictionary, CosName key) =>
        _document.Resolve(dictionary.GetValueOrDefault(key)) is CosInteger { Value: >= int.MinValue and <= int.MaxValue } value ? (int)value.Value : null;

    private enum UnitKind
    {
        Page,
        Form,
        Appearance,
        Glyph,
    }

    private readonly record struct Unit(UnitKind Kind, CosStream? Stream, CosReference? Reference, PdfPage Page, CosDictionary? Resources);

    private readonly record struct ResourceUse(CosDictionary Resources, PdfDefaultColorSpaces Defaults, PdfPage Page);
}
