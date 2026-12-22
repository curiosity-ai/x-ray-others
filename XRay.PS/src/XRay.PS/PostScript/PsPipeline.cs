// Ported from ps/pipeline.py.

using XRay.PS.Fonts;
using XRay.PS.Internal;
using XRay.PS.Rendering;

namespace XRay.PS.PostScript;

/// <summary>Converts PS/EPS byte streams into render documents.</summary>
public sealed class PsPipeline(PsInterpreter interpreter, OperatorRegistry operators, RenderModelBuilder builder,
    FontResolver? fontResolver = null, PsImageStore? imageStore = null)
{
    /// <summary>The product string published in systemdict.</summary>
    public const string ProductName = "XRay.PS";

    public OperatorRegistry Operators => operators;

    /// <summary>Parses PS/EPS bytes and returns the render document.</summary>
    public RenderDocument BuildRenderModel(byte[] data) => BuildRenderModel(data, null, false, null, default);

    /// <summary>Parses PS/EPS bytes and returns the render document, under resource limits.</summary>
    /// <param name="data">The job.</param>
    /// <param name="limits">Ceilings on work and memory; the defaults when null.</param>
    /// <param name="suppressErrors">On an error, report it and go on with the next object of the
    /// program, instead of throwing.</param>
    /// <param name="warnings">Receives a warning for every suppressed error.</param>
    /// <param name="cancellationToken">Polled by the interpreter loop.</param>
    public RenderDocument BuildRenderModel(byte[] data, PsInterpreterLimits? limits, bool suppressErrors,
        List<ConversionWarning>? warnings, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Deviation from the original: interpret the PostScript inside a DOS EPS binary file or a
        // PJL job rather than the wrapper's bytes. Any other input is passed through unchanged.
        // The jobs of a print file follow each other in one document, each starting afresh (PLRM
        // 3.7.7, the job server loop).
        PsExecutionContext? previous = null;
        foreach (byte[] job in PsInput.Jobs(data))
        {
            builder.EndJob();
            previous = RunJob(job, previous, limits, suppressErrors, warnings, cancellationToken);
        }
        return builder.Document();
    }

    // What a job without a limit of its own costs, against a file of nothing but job headers.
    private const int OperatorsPerJob = 1000;

    private PsExecutionContext RunJob(byte[] data, PsExecutionContext? previous, PsInterpreterLimits? limits, bool suppressErrors,
        List<ConversionWarning>? warnings, CancellationToken cancellationToken)
    {
        var ctx = CreateDefaultContext(fontResolver, imageStore);
        ctx.Limits = limits ?? PsInterpreterLimits.Default;
        ctx.SuppressErrors = suppressErrors;
        ctx.Warnings = warnings;
        ctx.CancellationToken = cancellationToken;
        var dsc = DscMetadata.Parse(data);
        ctx.Dsc = dsc;
        bool isEps = IsEpsDocument(data);
        (double Width, double Height) size;
        if (isEps || dsc.CropBox is not null || dsc.DocumentMediaSize is not null)
        {
            size = PageGeometry.PageSizeFromDsc(dsc);
        }
        else
        {
            // For non-EPS jobs %%BoundingBox often describes content extents, not the page
            // device size; keep the default A4 page unless an explicit size is provided.
            size = PageGeometry.PageSizeFromDsc(null);
        }
        ctx.DefaultPageSize = size;
        if (isEps)
        {
            var origin = BBoxOriginFromDsc(dsc);
            if (origin is { } o && (o.X != 0.0 || o.Y != 0.0))
                ctx.GraphicsStateStack.Peek().Ctm = new Matrix(1.0, 0.0, 0.0, 1.0, -o.X, -o.Y);
        }
        // What initmatrix and defaultmatrix (fallback operators, not in the original) return.
        ctx.Extras[ExtraOperators.DefaultMatrixKey] = ctx.GraphicsStateStack.Peek().Ctm;
        builder.SetDefaultPageSize(size.Width, size.Height);
        if (previous is not null)
        {
            // The limits are those of the file.
            ctx.OperatorCount = previous.OperatorCount + OperatorsPerJob;
            ctx.PagesShown = previous.PagesShown;
            ctx.HeapBaseline = previous.HeapBaseline;
        }
        interpreter.Execute(data, ctx);
        return ctx;
    }

    internal static bool IsEpsDocument(byte[] data)
    {
        if (data.Length == 0)
            return false;
        string head = Py.Latin1String(data.AsSpan(0, Math.Min(2048, data.Length)));
        var lines = Py.SplitLines(head);
        string firstLine = lines.Count > 0 ? lines[0] : "";
        return firstLine.StartsWith("%!PS-Adobe-", StringComparison.Ordinal) && firstLine.Contains("EPSF", StringComparison.Ordinal);
    }

    private static (double X, double Y)? BBoxOriginFromDsc(DscMetadata? dsc)
    {
        if (dsc is null || dsc.CropBox is not null || dsc.DocumentMediaSize is not null)
            return null;
        if (dsc.HiResBoundingBox is { } hires)
            return (hires.Llx, hires.Lly);
        if (dsc.BoundingBox is { } bbox)
            return (bbox.Llx, bbox.Lly);
        return null;
    }

    /// <summary>Creates the initial interpreter context: systemdict with the standard
    /// encodings, userdict, an initial graphics state.</summary>
    public static PsExecutionContext CreateDefaultContext(FontResolver? fontResolver = null, PsImageStore? imageStore = null)
    {
        var systemdict = new PsDict { Global = true };
        var userdict = new PsDict { Capacity = 200 };
        var globaldict = new PsDict { Global = true };
        var items = systemdict.Items;
        items["true"] = true;
        items["false"] = false;
        items["null"] = null;
        items["languagelevel"] = 3L;
        items["userdict"] = userdict;
        items["globaldict"] = globaldict;
        items["systemdict"] = systemdict;
        items["statusdict"] = BuildStatusDict();
        items["errordict"] = BuildErrorDict();
        items["$error"] = new PsDict();
        items["FontDirectory"] = new PsDict();
        items["version"] = PsString.FromText("3017");
        items["product"] = PsString.FromText(ProductName);
        items["StandardEncoding"] = BuildEncodingArray(Encodings.Standard);
        items["ISOLatin1Encoding"] = BuildEncodingArray(Encodings.IsoLatin1);
        items["ISOLatin1"] = BuildEncodingArray(Encodings.IsoLatin1);
        items["SymbolEncoding"] = BuildEncodingArray(Encodings.Symbol);
        items["ZapfDingbatsEncoding"] = BuildEncodingArray(Encodings.ZapfDingbats);
        // Deviation from the original, which left globaldict off the dictionary stack: what a
        // program defines in it is found by name (PLRM 3.7.4).
        var dictStack = new PsStack<PsDict>([systemdict, globaldict, userdict]);
        return new PsExecutionContext(new PsStack<object?>(), new PsStack<object?>(), dictStack, new PsStack<GraphicsState>([new GraphicsState()]), userdict, systemdict)
        {
            ImageStore = imageStore ?? new PsImageStore(),
            FontResolver = fontResolver ?? new FontResolver(),
            PermanentDictionaries = dictStack.Count,
        };
    }

    // Deviation from the original, whose statusdict was empty: the Level 1 printer procedures
    // that print-ready files call unguarded inside %%BeginFeature (0 statusdict /setpapertray get
    // exec) exist and do nothing; the queries answer as a simple printer would.
    private static PsDict BuildStatusDict()
    {
        static PsProcedure Pops(int count) => new([.. Enumerable.Repeat<object?>(new PsName("pop"), count)]);
        var statusdict = new PsDict();
        foreach (string name in (string[])["setpapertray", "setduplexmode", "settumble", "setjobtimeout", "setmanualfeed",
            "setresolution", "setdostartpage", "setpagetype", "setpage", "setprintername", "setsccbatch"])
            statusdict.Items[name] = Pops(1);
        statusdict.Items["setpageparams"] = Pops(4);
        statusdict.Items["setmargins"] = Pops(2);
        statusdict.Items["setdefaulttimeouts"] = Pops(3);
        statusdict.Items["papertray"] = new PsProcedure([1L]);
        statusdict.Items["duplexmode"] = new PsProcedure([false]);
        statusdict.Items["manualfeed"] = false;
        statusdict.Items["jobtimeout"] = new PsProcedure([0L]);
        statusdict.Items["processcolors"] = new PsProcedure([4L]);
        return statusdict;
    }

    // Deviation from the original, whose errordict was empty: every error name maps to a
    // procedure that stops, and handleerror does nothing, so a prolog that looks a handler up
    // (errordict /handleerror get) finds one.
    private static PsDict BuildErrorDict()
    {
        var errordict = new PsDict();
        foreach (string name in (string[])["configurationerror", "dictfull", "dictstackoverflow", "dictstackunderflow", "execstackoverflow",
            "interrupt", "invalidaccess", "invalidexit", "invalidfileaccess", "invalidfont", "invalidrestore", "ioerror", "limitcheck",
            "nocurrentpoint", "rangecheck", "stackoverflow", "stackunderflow", "syntaxerror", "timeout", "typecheck", "undefined",
            "undefinedfilename", "undefinedresource", "undefinedresult", "unmatchedmark", "unregistered", "VMerror"])
            errordict.Items[name] = new PsProcedure([new PsName("stop")]);
        errordict.Items["handleerror"] = new PsProcedure([]);
        return errordict;
    }

    private static PsArray BuildEncodingArray(IReadOnlyDictionary<int, string> mapping)
    {
        // The names are built once per encoding and shared: a PsName is an immutable value, while
        // the array holding them is a fresh one per document because a program may `put` into it.
        PsName[] names = EncodingNames.GetValue(mapping, static m =>
        {
            var built = new PsName[256];
            for (int i = 0; i < 256; i++)
                built[i] = new PsName(".notdef", true);
            foreach (var (code, name) in m)
            {
                if (code is >= 0 and < 256)
                    built[code] = new PsName(name, true);
            }
            return built;
        });
        return new PsArray(new List<object?>(names));
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IReadOnlyDictionary<int, string>, PsName[]> EncodingNames = new();
}
