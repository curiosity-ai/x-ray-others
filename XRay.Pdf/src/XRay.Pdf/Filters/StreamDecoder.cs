using System.Buffers;
using System.Globalization;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Images;
using XRay.Pdf.Objects;
using XRay.Pdf.Parsing;

namespace XRay.Pdf.Filters;

/// <summary>
/// The filter pipeline of one document: reads a stream's <c>Filter</c> and <c>DecodeParms</c>, runs the filters in order with the
/// predictor stage after LZW and Flate, routes <c>Crypt</c> to the security handler, enforces the decoded-length limit, and turns
/// every failure into a diagnostic (or, in strict mode, a <see cref="DiagnosticException"/>).
/// </summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §7.3.8.2 (Table 5), §7.4.1, §7.4.4.4, §7.4.10. Deviations from Table 5 are repaired the way most readers do: a
/// <c>DecodeParms</c> array for a single filter uses its first element; a single dictionary for several filters is ignored; an
/// element that is not a dictionary means defaults; an abbreviation of §8.9.7 Table 92 outside an inline image is expanded; a chain
/// stops at the first filter it cannot run and the data decoded so far is the result. A stream with no data decodes to nothing,
/// with no diagnostic, whatever its filters.
/// </para>
/// <para>Thread-safe: stateless apart from <see cref="CryptFilter"/>, which is set once during open.</para>
/// </remarks>
internal sealed class StreamDecoder
{
    /// <summary>How many streams may decode one inside another (a JBIG2 stream decoding its globals) before the inner one is empty.</summary>
    public const int MaxDepth = 8;

    private readonly FilterRegistry _filters;
    private readonly DiagnosticSink _diagnostics;
    private readonly Func<CosObject?, CosObject> _resolve;
    private volatile ICryptFilterHandler _cryptFilter = IdentityCryptFilterHandler.Instance;

    /// <summary>Initializes a new instance of the <see cref="StreamDecoder"/> class.</summary>
    /// <param name="filters">The engine's filters.</param>
    /// <param name="maxDecodedLength">The most bytes one stream may decode to.</param>
    /// <param name="diagnostics">Where to report deviations; its strictness is the reading mode.</param>
    /// <param name="resolve">Resolves indirect references of the document.</param>
    public StreamDecoder(FilterRegistry filters, long maxDecodedLength, DiagnosticSink diagnostics, Func<CosObject?, CosObject> resolve)
    {
        _filters = filters;
        _diagnostics = diagnostics;
        _resolve = resolve;
        MaxDecodedLength = maxDecodedLength;
    }

    /// <summary>Gets the reading mode the diagnostics sink applies.</summary>
    public PdfReadingMode ReadingMode => _diagnostics.IsStrict ? PdfReadingMode.Strict : PdfReadingMode.Lenient;

    /// <summary>Gets the most bytes one stream may decode to.</summary>
    public long MaxDecodedLength { get; }

    /// <summary>Gets the most pixels one image may have.</summary>
    public long MaxImagePixels { get; init; } = PdfOptions.DefaultMaxImagePixels;

    /// <summary>
    /// Gets or sets the security handler's crypt filters. Set once during open, after the <c>Encrypt</c> dictionary is read.
    /// </summary>
    public ICryptFilterHandler CryptFilter
    {
        get => _cryptFilter;
        set => _cryptFilter = value;
    }

    /// <summary>Creates the decoder a stand-alone <see cref="FilterContext"/> uses: no document, its own diagnostics.</summary>
    /// <param name="filters">The filters: <see cref="ImageCodecRegistry.All"/>, the defaults.</param>
    /// <param name="readingMode">The reading mode.</param>
    /// <param name="maxDecodedLength">The decoded-length limit.</param>
    /// <returns>The decoder.</returns>
    public static StreamDecoder Standalone(FilterRegistry filters, PdfReadingMode readingMode, long maxDecodedLength) =>
        new(
            filters,
            maxDecodedLength,
            new DiagnosticSink(readingMode == PdfReadingMode.Strict),
            static value => value is null or CosReference ? CosNull.Instance : value);

    /// <summary>Resolves an indirect reference of the document.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The direct object.</returns>
    public CosObject Resolve(CosObject? value) => _resolve(value);

    /// <summary>Records a diagnostic; throws it in strict mode.</summary>
    /// <param name="diagnostic">The diagnostic.</param>
    public void Report(Diagnostic diagnostic)
    {
        // Passed on as made: a plain-string code stays a string, so its Kind is looked up only if someone reads it, and nothing
        // here keeps the whole catalog.
        if (diagnostic.TypedKind is { } kind)
        {
            _diagnostics.Report(kind, diagnostic.Severity, diagnostic.Message, diagnostic.Offset, diagnostic.ObjectReference);
        }
        else
        {
            _diagnostics.Report(diagnostic.Code, diagnostic.Severity, diagnostic.Message, diagnostic.Offset, diagnostic.ObjectReference);
        }
    }

    /// <summary>Decodes a stream into a new array.</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="depth">How many decodes are in progress beneath this one.</param>
    /// <param name="cancellationToken">Cancels the decode (<see cref="FilterContext.CancellationToken"/>).</param>
    /// <returns>The decoded data; for a stream without filters, its encoded data itself.</returns>
    /// <param name="limit">The most bytes to decode, when that is less than <see cref="MaxDecodedLength"/>; 0 for that limit.</param>
    public ReadOnlyMemory<byte> Decode(CosStream stream, int depth = 0, CancellationToken cancellationToken = default, long limit = 0)
    {
        if (!HasFilters(stream))
        {
            CheckExternalFile(stream);
            return stream.EncodedData;
        }

        long most = limit > 0 ? Math.Min(limit, MaxDecodedLength) : MaxDecodedLength;
        using var output = new PooledBufferWriter(InitialCapacity(stream), most);
        Decode(stream, output, depth, stopBeforeImageFilter: false, out _, cancellationToken);
        int length = output.WrittenSpan.Length;
        return length > WorkingArrays.MaxPooledBytes && output.Detach(length) is { } own ? own.AsMemory(0, length) : output.WrittenSpan.ToArray();
    }

    /// <summary>Decodes a stream into <paramref name="output"/>.</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="output">Where to write the decoded data.</param>
    /// <param name="depth">How many decodes are in progress beneath this one.</param>
    public void Decode(CosStream stream, IBufferWriter<byte> output, int depth = 0) => Decode(stream, output, depth, stopBeforeImageFilter: false, out _);

    /// <summary>
    /// Decodes a stream into <paramref name="output"/>, optionally stopping before a last filter that has an image facet
    /// (<see cref="IImageFilter"/>), which the image layer then runs itself.
    /// </summary>
    /// <param name="stream">The stream.</param>
    /// <param name="output">Where to write the decoded data.</param>
    /// <param name="depth">How many decodes are in progress beneath this one.</param>
    /// <param name="stopBeforeImageFilter">Whether to leave a last image filter to the caller.</param>
    /// <param name="outcome">
    /// Whether every filter ran, and the image filter left to the caller, if any. When that filter is the only one, nothing is
    /// written to <paramref name="output"/>: <see cref="ChainOutcome.Codestream"/> is the stream's data itself, not a copy.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the decode: given to every filter's context (<see cref="FilterContext.CancellationToken"/>), and the
    /// <see cref="OperationCanceledException"/> a filter throws for it passes through instead of becoming a diagnostic.
    /// </param>
    /// <param name="expectedLength">The length the caller expects the result to have, or 0: the size of the last stage's first buffer.</param>
    public void Decode(CosStream stream, IBufferWriter<byte> output, int depth, bool stopBeforeImageFilter, out ChainOutcome outcome, CancellationToken cancellationToken = default, long expectedLength = 0)
    {
        cancellationToken.ThrowIfCancellationRequested();
        outcome = new ChainOutcome(Complete: true, ImageFilter: null, ImageContext: null);
        CheckExternalFile(stream);
        if (depth > MaxDepth)
        {
            Report(FilterDiagnostics.StreamDecodingTooDeep, DiagnosticSeverity.Error, string.Create(
                CultureInfo.InvariantCulture,
                $"Decoding the stream needs more than {MaxDepth} nested stream decodes; it decodes to nothing."));
            return;
        }

        if (CryptFilter.IsLocked(stream.Dictionary))
        {
            // Encrypted with a crypt filter the credentials do not unlock: decoding the ciphertext would only report damage.
            outcome = outcome with { Complete = false };
            output.Write(stream.EncodedData.Span);
            return;
        }

        List<FilterStage> chain = ReadChain(stream.Dictionary);
        if (stopBeforeImageFilter && chain.Count > 0 && _filters.TryGet(chain[^1].Name, out IStreamFilter? last) && last is IImageFilter imageFilter)
        {
            FilterStage stage = chain[^1];
            chain.RemoveAt(chain.Count - 1);
            outcome = outcome with
            {
                ImageFilter = imageFilter,
                ImageContext = new FilterContext(this, depth) { Parameters = stage.Parameters, StreamDictionary = stream.Dictionary, CancellationToken = cancellationToken },
            };
        }

        ReadOnlyMemory<byte> data = stream.EncodedData;
        if (outcome.ImageFilter is not null && chain.Count == 0)
        {
            // The image filter is the only one. A stream's data is never written in place (it is replaced, or read anew from the
            // source), so the caller can keep it instead of a copy.
            outcome = outcome with { Codestream = data, HasCodestream = true };
            return;
        }

        long limit = output is PooledBufferWriter destination ? destination.Limit : MaxDecodedLength;
        PooledBufferWriter? current = null;
        PooledBufferWriter? next = null;
        try
        {
            for (int index = 0; index < chain.Count && !data.IsEmpty; index++)
            {
                next ??= CreateBuffer(stream, index == chain.Count - 1 ? expectedLength : 0, limit);
                next.Clear();
                FilterStage stage = chain[index];
                var context = new FilterContext(this, depth) { Parameters = stage.Parameters, StreamDictionary = stream.Dictionary, CancellationToken = cancellationToken };
                bool stop = !RunStage(stage, index, data, next, context);
                if (!stop && FilterNames.TakesPredictor(stage.Name))
                {
                    stop = !RunPredictor(next, context);
                }

                (current, next) = (next, current);

                data = current!.WrittenMemory;
                if (stop)
                {
                    outcome = outcome with { Complete = false, ImageFilter = null, ImageContext = null };
                    break;
                }
            }

            HandOver(current, data, output);
        }
        finally
        {
            current?.Dispose();
            next?.Dispose();
        }
    }

    /// <summary>
    /// Starts a decode of <paramref name="stream"/> into <paramref name="output"/> that <see cref="ChainJob.Continue"/> runs in slices
    ///: <see cref="Decode(CosStream, IBufferWriter{byte}, int, bool, out ChainOutcome, CancellationToken, long)"/> with its Flate
    /// and predictor stages resumable a few chunks or rows at a time; any other stage runs in one step.
    /// </summary>
    /// <param name="stream">The stream.</param>
    /// <param name="output">Where to write the decoded data; written only when the job is done.</param>
    /// <param name="stopBeforeImageFilter">Whether to leave a last image filter to the caller.</param>
    /// <param name="cancellationToken">Cancels the decode, as for the one-step decode.</param>
    /// <returns>The job; it decodes nothing until it is continued.</returns>
    /// <remarks>ISO 32000-2 §7.3.8.2, §7.4.1 and §7.4.4. The bytes, the outcome and the diagnostics equal the one-step decode's.</remarks>
    /// <param name="expectedLength">The length the caller expects the result to have, or 0: the size of the last stage's first buffer.</param>
    public ChainJob BeginDecode(CosStream stream, IBufferWriter<byte> output, bool stopBeforeImageFilter, CancellationToken cancellationToken, long expectedLength = 0) =>
        new(this, stream, output, stopBeforeImageFilter, cancellationToken, expectedLength);

    private static bool HasFilters(CosStream stream) => stream.Dictionary.ContainsKey(FilterNames.Filter);

    /// <summary>
    /// The buffer of a stage: of the length the caller expects its result to have (an image's, from its size), when the encoded data
    /// can inflate to that (Flate reaches 1032 bytes for one), else of a guess.
    /// </summary>
    private PooledBufferWriter CreateBuffer(CosStream stream, long expectedLength, long limit) =>
        expectedLength > 0 && expectedLength <= stream.EncodedLength * 1032L
            ? new PooledBufferWriter(expectedLength + PooledBufferWriter.Slack, limit, known: true)
            : new PooledBufferWriter(InitialCapacity(stream), limit);

    private static long InitialCapacity(CosStream stream) =>
        stream.Dictionary.TryGetValue(FilterNames.DL, out CosObject? hint) && hint is CosInteger { Value: > 0 } length
            ? length.Value
            : (long)stream.EncodedLength * 4;

    /// <summary>Runs one filter; returns <see langword="false"/> when the chain cannot continue past it.</summary>
    private bool RunStage(FilterStage stage, int index, ReadOnlyMemory<byte> data, PooledBufferWriter output, FilterContext context)
    {
        CosName name = stage.Name;
        if (name.Equals(FilterNames.Crypt))
        {
            return RunCryptFilter(index, data, output, context);
        }

        if (!_filters.TryGet(name, out IStreamFilter? filter))
        {
            if (FilterNames.IsImageCodec(name))
            {
                // A standard image codec the options left out: legal content this engine was built not to decode, so
                // Information and strict mode still opens the file. Anything else is an error in the file.
                Report(
                    FilterDiagnostics.FilterCodecNotRegistered,
                    DiagnosticSeverity.Information,
                    $"The image codec /{name.Value} is not registered in this engine's options; the stream is left encoded from that filter on.");
            }
            else
            {
                string kind = FilterNames.IsStandard(name) ? "is a standard filter this version does not implement" : "is not a filter this engine knows";
                Report(FilterDiagnostics.FilterUnsupported, DiagnosticSeverity.Error, $"The filter /{name.Value} {kind}; the stream is left encoded from that filter on.");
            }

            output.Write(data.Span);
            return false;
        }

        return Guard(output, name, () => filter.Decode(data, output, context), context.CancellationToken);
    }

    /// <summary>Runs an image filter's facet, converting its failures into a diagnostic and <see langword="null"/>.</summary>
    /// <typeparam name="T">The result.</typeparam>
    /// <param name="name">The filter's name.</param>
    /// <param name="action">The call.</param>
    /// <param name="cancellationToken">The decode's token: an <see cref="OperationCanceledException"/> for it passes through.</param>
    /// <returns>The result; <see langword="null"/> when the filter threw.</returns>
    public T? RunImageFilter<T>(CosName name, Func<T?> action, CancellationToken cancellationToken = default)
        where T : class
    {
        try
        {
            return action();
        }
        catch (DiagnosticException) when (_diagnostics.IsStrict)
        {
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // A filter is an extension point; whatever it throws becomes a diagnostic, never a crash (ADR 0005).
        catch (Exception exception) when (exception is not (OutOfMemoryException or PdfRangeNotLoadedException))
#pragma warning restore CA1031
        {
            Report(
                FilterDiagnostics.FilterFailed,
                DiagnosticSeverity.Error,
                $"The filter /{name.Value} failed to decode the image ({exception.GetType().Name}: {exception.Message}); the image is not decoded.");
            return null;
        }
    }

    /// <summary>Gives <paramref name="output"/> the result of the chain: the last stage's buffer itself when the output is one that is still empty.</summary>
    private static void HandOver(PooledBufferWriter? result, ReadOnlyMemory<byte> data, IBufferWriter<byte> output)
    {
        if (result is not null && output is PooledBufferWriter writer && writer.WrittenSpan.IsEmpty && writer.Limit == result.Limit)
        {
            writer.Take(result);
        }
        else
        {
            output.Write(data.Span);
        }
    }

    private bool RunPredictor(PooledBufferWriter buffer, FilterContext context)
    {
        // In place: a predicted row is written where it was read, or one byte per row before.
        ReadOnlyMemory<byte> data = buffer.Rewrite();
        return Guard(buffer, filterName: null, () => Predictor.Decode(data.Span, buffer, context), context.CancellationToken);
    }

    private bool RunCryptFilter(int index, ReadOnlyMemory<byte> data, PooledBufferWriter output, FilterContext context)
    {
        if (index != 0)
        {
            Report(FilterDiagnostics.CryptFilterNotFirst, DiagnosticSeverity.Warning, "The Crypt filter shall be the first filter in the Filter array; it is applied where it is.");
        }

        CosName cryptFilterName = context.Resolve(context.Parameters?.TryGetValue(FilterNames.Name, out CosObject? named) == true ? named : null) as CosName
            ?? FilterNames.Identity;
        bool decrypted = false;
        bool completed = Guard(output, FilterNames.Crypt, () => decrypted = CryptFilter.TryDecrypt(cryptFilterName, data.Span, output, context), context.CancellationToken);
        if (completed && !decrypted)
        {
            Report(
                FilterDiagnostics.CryptFilterUnsupported,
                DiagnosticSeverity.Error,
                $"The crypt filter /{cryptFilterName.Value} is not known to the document's security handler; the stream is left encrypted.");
            output.Clear();
            output.Write(data.Span);
            return false;
        }

        return completed;
    }

    /// <summary>Runs a stage, converting its failures into diagnostics; returns <see langword="false"/> when the chain should stop.</summary>
    /// <param name="output">The stage's output.</param>
    /// <param name="filterName">The filter the stage runs, or <see langword="null"/> for the predictor stage.</param>
    /// <param name="action">The stage.</param>
    /// <param name="cancellationToken">The decode's token: an <see cref="OperationCanceledException"/> for it passes through.</param>
    private bool Guard(PooledBufferWriter output, CosName? filterName, Action action, CancellationToken cancellationToken)
    {
        try
        {
            action();
            return !output.Exceeded;
        }
        catch (DiagnosticException) when (_diagnostics.IsStrict)
        {
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (DecodedLengthExceededException)
        {
            ReportLengthExceeded(output.Limit);
            return false;
        }
#pragma warning disable CA1031 // A filter is an extension point; whatever it throws becomes a diagnostic, never a crash (ADR 0005).
        catch (Exception exception) when (exception is not (OutOfMemoryException or PdfRangeNotLoadedException))
#pragma warning restore CA1031
        {
            if (output.Exceeded)
            {
                ReportLengthExceeded(output.Limit);
                return false;
            }

            Report(
                FilterDiagnostics.FilterFailed,
                DiagnosticSeverity.Error,
                $"{(filterName is null ? "The predictor" : $"The filter /{filterName.Value}")} failed ({exception.GetType().Name}: {exception.Message}); the bytes it decoded before failing are kept.");
            return true;
        }
    }

    /// <summary>
    /// One slice of a resumable stage under <see cref="Guard"/>'s rules: <see langword="null"/> when the slice paused, otherwise what
    /// <see cref="Guard"/> returns for the whole stage. With <paramref name="always"/> the step's own result is ignored: it ran to its end.
    /// </summary>
    private bool? GuardStep(PooledBufferWriter output, CosName? filterName, Func<bool> step, CancellationToken cancellationToken, bool always = false)
    {
        bool? done = null;
        bool completed = Guard(output, filterName, () => done = step() || always, cancellationToken);
        return done is false && completed ? null : completed;
    }

    private void ReportLengthExceeded(long limit) =>
        Report(FilterDiagnostics.StreamDecodedLengthExceeded, DiagnosticSeverity.Error, string.Create(
            CultureInfo.InvariantCulture,
            $"The stream decodes to more than the limit of {limit} bytes; it is truncated there."));

    private void CheckExternalFile(CosStream stream)
    {
        if (stream.Dictionary.ContainsKey(FilterNames.F))
        {
            Report(
                FilterDiagnostics.StreamExternalFileUnsupported,
                DiagnosticSeverity.Information,
                "The stream's data is in an external file (F), which is not read; the bytes in the stream itself are decoded instead.");
        }
    }

    /// <summary>Reads <c>Filter</c> and <c>DecodeParms</c> into the chain of filters to run, repairing deviations from Table 5.</summary>
    private List<FilterStage> ReadChain(CosDictionary dictionary)
    {
        var chain = new List<FilterStage>();
        CosObject filterEntry = Resolve(dictionary.TryGetValue(FilterNames.Filter, out CosObject? filter) ? filter : null);
        CosObject parametersEntry = Resolve(dictionary.TryGetValue(FilterNames.DecodeParms, out CosObject? parameters) ? parameters : null);
        switch (filterEntry)
        {
            case CosNull:
                return chain;
            case CosName name:
                chain.Add(new FilterStage(Expand(name), SingleParameters(parametersEntry)));
                return chain;
            case CosArray names:
                ReadArrayChain(names, parametersEntry, chain);
                return chain;
            default:
                Report(FilterDiagnostics.FilterInvalid, DiagnosticSeverity.Error, "The Filter entry shall be a name or an array of names; the stream is left encoded.");
                return chain;
        }
    }

    private void ReadArrayChain(CosArray names, CosObject parametersEntry, List<FilterStage> chain)
    {
        CosArray? parameterArray = parametersEntry as CosArray;
        switch (parametersEntry)
        {
            case CosNull or CosArray:
                break;
            case CosDictionary when names.Count == 1:
                break;
            case CosDictionary:
                Report(
                    FilterDiagnostics.DecodeParmsInvalid,
                    DiagnosticSeverity.Warning,
                    "DecodeParms shall be an array with one entry per filter when Filter is an array of several; the dictionary is ignored.");
                break;
            default:
                Report(FilterDiagnostics.DecodeParmsInvalid, DiagnosticSeverity.Warning, "DecodeParms shall be a dictionary or an array; it is ignored.");
                break;
        }

        if (parameterArray is not null && parameterArray.Count != names.Count)
        {
            Report(
                FilterDiagnostics.DecodeParmsInvalid,
                DiagnosticSeverity.Warning,
                "The DecodeParms array shall have one entry per filter; missing entries take the defaults.");
        }

        for (int index = 0; index < names.Count; index++)
        {
            if (Resolve(names[index]) is not CosName name)
            {
                Report(FilterDiagnostics.FilterInvalid, DiagnosticSeverity.Error, "Every element of the Filter array shall be a name; the chain stops before the first that is not.");
                return;
            }

            CosDictionary? stageParameters = parameterArray is not null
                ? index < parameterArray.Count ? ParametersElement(Resolve(parameterArray[index])) : null
                : names.Count == 1 ? parametersEntry as CosDictionary : null;
            chain.Add(new FilterStage(Expand(name), stageParameters));
        }
    }

    private CosDictionary? SingleParameters(CosObject parametersEntry)
    {
        switch (parametersEntry)
        {
            case CosNull:
                return null;
            case CosDictionary dictionary:
                return dictionary;
            case CosArray array:
                Report(
                    FilterDiagnostics.DecodeParmsInvalid,
                    DiagnosticSeverity.Warning,
                    "DecodeParms shall be a dictionary when Filter is a single name; the first element of the array is used.");
                return array.Count > 0 ? Resolve(array[0]) as CosDictionary : null;
            default:
                Report(FilterDiagnostics.DecodeParmsInvalid, DiagnosticSeverity.Warning, "DecodeParms shall be a dictionary; it is ignored.");
                return null;
        }
    }

    private CosDictionary? ParametersElement(CosObject element)
    {
        switch (element)
        {
            case CosNull:
                return null;
            case CosDictionary dictionary:
                return dictionary;
            default:
                Report(FilterDiagnostics.DecodeParmsInvalid, DiagnosticSeverity.Warning, "Each element of the DecodeParms array shall be a dictionary or null; this one is ignored.");
                return null;
        }
    }

    /// <summary>
    /// Whether every filter <paramref name="dictionary"/>'s <c>Filter</c> entry names is one this engine decodes (<c>Crypt</c>
    /// included), without reporting anything.
    /// </summary>
    public bool CanDecode(CosDictionary dictionary)
    {
        CosObject entry = Resolve(dictionary.TryGetValue(FilterNames.Filter, out CosObject? filter) ? filter : null);
        IEnumerable<CosObject> names = entry switch
        {
            CosNull => [],
            CosArray array => array,
            _ => [entry],
        };
        foreach (CosObject item in names)
        {
            if (Resolve(item) is not CosName name)
            {
                return false;
            }

            CosName full = InlineImageAbbreviations.TryExpandFilter(name, out CosName? expanded) ? expanded : name;
            if (!full.Equals(FilterNames.Crypt) && !_filters.TryGet(full, out _))
            {
                return false;
            }
        }

        return true;
    }

    private CosName Expand(CosName name)
    {
        if (!InlineImageAbbreviations.TryExpandFilter(name, out CosName? fullName))
        {
            return name;
        }

        Report(
            FilterDiagnostics.FilterAbbreviationNotAllowed,
            DiagnosticSeverity.Warning,
            $"The abbreviation /{name.Value} is valid only in inline images; it is read as /{fullName.Value}.");
        return fullName;
    }

    private void Report(DiagnosticCode code, DiagnosticSeverity severity, string message) => _diagnostics.Report(code, severity, message);

    /// <summary>
    /// A decode of one stream run in slices: what the one-step decode does, stage by stage, with the Flate filter (the
    /// built-in one) and the predictor stage paused between chunks or rows when the deadline passes.
    /// </summary>
    /// <remarks>Not thread-safe. A job that throws, or is disposed unfinished, keeps nothing; dispose it either way.</remarks>
    internal sealed class ChainJob : IDisposable
    {
        private readonly StreamDecoder _owner;
        private readonly CosStream _stream;
        private readonly IBufferWriter<byte> _output;
        private readonly CancellationToken _cancellationToken;
        private readonly bool _stopBeforeImageFilter;
        private readonly long _expectedLength;
        private List<FilterStage>? _chain;
        private ReadOnlyMemory<byte> _data;
        private PooledBufferWriter? _current;
        private PooledBufferWriter? _next;
        private FilterContext? _context;
        private FlateDecodeFilter.Inflation? _inflation;
        private Predictor.Run _predictor;
        private ReadOnlyMemory<byte> _predicted;
        private int _index;
        private Phase _phase;

        internal ChainJob(StreamDecoder owner, CosStream stream, IBufferWriter<byte> output, bool stopBeforeImageFilter, CancellationToken cancellationToken, long expectedLength)
        {
            _expectedLength = expectedLength;
            _owner = owner;
            _stream = stream;
            _output = output;
            _stopBeforeImageFilter = stopBeforeImageFilter;
            _cancellationToken = cancellationToken;
        }

        private enum Phase
        {
            NotStarted,
            NextStage,
            Filter,
            Predictor,
            Done,
        }

        /// <summary>Gets what the decode did, once <see cref="Continue"/> returned <see langword="true"/>.</summary>
        public ChainOutcome Outcome { get; private set; }

        /// <summary>
        /// Decodes until the stream is done or, after at least one unit of work (a chunk, a few rows or a whole other stage),
        /// <see cref="System.Diagnostics.Stopwatch"/> reaches <paramref name="deadline"/>.
        /// </summary>
        /// <param name="deadline">The timestamp at which to pause; <see cref="long.MaxValue"/> decodes to the end.</param>
        /// <returns><see langword="true"/> when the decode is done.</returns>
        public bool Continue(long deadline)
        {
            try
            {
                return Run(deadline);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            _phase = Phase.Done;
            _inflation?.Dispose();
            _inflation = null;
            _predictor.Release();
            _current?.Dispose();
            _current = null;
            _next?.Dispose();
            _next = null;
        }

        private bool Run(long deadline)
        {
            if (_phase == Phase.Done)
            {
                return true;
            }

            if (_phase == Phase.NotStarted && !Start())
            {
                _phase = Phase.Done;
                return true;
            }

            bool worked = false;
            while (true)
            {
                if (worked && deadline != long.MaxValue && System.Diagnostics.Stopwatch.GetTimestamp() >= deadline)
                {
                    return false;
                }

                worked = true;
                switch (_phase)
                {
                    case Phase.NextStage:
                        if (_index >= _chain!.Count || _data.IsEmpty)
                        {
                            Finish();
                            return true;
                        }

                        StartStage();
                        break;
                    case Phase.Filter:
                        if (StepFilter(deadline) is not { } filtered)
                        {
                            return false;
                        }

                        EndFilter(stop: !filtered);
                        break;
                    case Phase.Predictor:
                        if (StepPredictor(deadline) is not { } predicted)
                        {
                            return false;
                        }

                        EndStage(stop: !predicted);
                        break;
                    default:
                        return true;
                }

                if (_phase == Phase.Done)
                {
                    return true;
                }
            }
        }

        /// <summary>As the head of the one-step decode; returns <see langword="false"/> when the decode is already over.</summary>
        private bool Start()
        {
            _cancellationToken.ThrowIfCancellationRequested();
            Outcome = new ChainOutcome(Complete: true, ImageFilter: null, ImageContext: null);
            _owner.CheckExternalFile(_stream);
            if (_owner.CryptFilter.IsLocked(_stream.Dictionary))
            {
                Outcome = Outcome with { Complete = false };
                _output.Write(_stream.EncodedData.Span);
                return false;
            }

            List<FilterStage> chain = _owner.ReadChain(_stream.Dictionary);
            if (_stopBeforeImageFilter && chain.Count > 0 && _owner._filters.TryGet(chain[^1].Name, out IStreamFilter? last) && last is IImageFilter imageFilter)
            {
                FilterStage stage = chain[^1];
                chain.RemoveAt(chain.Count - 1);
                Outcome = Outcome with
                {
                    ImageFilter = imageFilter,
                    ImageContext = new FilterContext(_owner, 0) { Parameters = stage.Parameters, StreamDictionary = _stream.Dictionary, CancellationToken = _cancellationToken },
                };
            }

            _data = _stream.EncodedData;
            if (Outcome.ImageFilter is not null && chain.Count == 0)
            {
                Outcome = Outcome with { Codestream = _data, HasCodestream = true };
                return false;
            }

            _chain = chain;
            _index = 0;
            _phase = Phase.NextStage;
            return true;
        }

        private void StartStage()
        {
            _next ??= _owner.CreateBuffer(_stream, _index == _chain!.Count - 1 ? _expectedLength : 0, _owner.MaxDecodedLength);
            _next.Clear();
            FilterStage stage = _chain![_index];
            _context = new FilterContext(_owner, 0) { Parameters = stage.Parameters, StreamDictionary = _stream.Dictionary, CancellationToken = _cancellationToken };
            if (!stage.Name.Equals(FilterNames.Crypt) && _owner._filters.TryGet(stage.Name, out IStreamFilter? filter) && filter is FlateDecodeFilter)
            {
                _inflation = FlateDecodeFilter.BeginInflate(_data, _context);
                _phase = Phase.Filter;
                return;
            }

            // Any other filter decodes in one step, as in the one-step decode.
            bool stop = !_owner.RunStage(stage, _index, _data, _next, _context);
            EndFilter(stop);
        }

        /// <summary>One slice of the Flate stage under the one-step decode's guard: <see langword="null"/> when it paused.</summary>
        private bool? StepFilter(long deadline)
        {
            FlateDecodeFilter.Inflation inflation = _inflation!;
            bool? result = _owner.GuardStep(_next!, FilterNames.FlateDecode, () => inflation.Continue(_next!, deadline), _cancellationToken);
            if (result is not null)
            {
                inflation.Dispose();
                _inflation = null;
            }

            return result;
        }

        private void EndFilter(bool stop)
        {
            if (!stop && FilterNames.TakesPredictor(_chain![_index].Name))
            {
                (_current, _next) = (_next, _current);
                _predicted = _current!.Rewrite();
                _predictor = default;
                _phase = Phase.Predictor;
                bool rows = false;
                bool? begun = _owner.GuardStep(_current, filterName: null, () => rows = _predictor.Begin(_predicted.Span, _current, _context!), _cancellationToken, always: true);
                if (begun is false || !rows)
                {
                    _predictor.Release();
                    EndStage(stop: begun is false);
                }

                return;
            }

            (_current, _next) = (_next, _current);
            EndStage(stop);
        }

        /// <summary>One slice of the predictor stage under the one-step decode's guard: <see langword="null"/> when it paused.</summary>
        private bool? StepPredictor(long deadline)
        {
            bool? result = _owner.GuardStep(
                _current!,
                filterName: null,
                () =>
                {
                    if (!_predictor.Continue(_predicted.Span, _current!, deadline))
                    {
                        return false;
                    }

                    _predictor.End(_context!);
                    return true;
                },
                _cancellationToken);
            if (result is not null)
            {
                _predictor.Release();
            }

            return result;
        }

        private void EndStage(bool stop)
        {
            _data = _current!.WrittenMemory;
            if (stop)
            {
                Outcome = Outcome with { Complete = false, ImageFilter = null, ImageContext = null };
                Finish();
                return;
            }

            _index++;
            _phase = Phase.NextStage;
        }

        private void Finish()
        {
            HandOver(_current, _data, _output);
            Dispose();
        }
    }

    /// <summary>One filter of a chain and its parameters.</summary>
    private readonly record struct FilterStage(CosName Name, CosDictionary? Parameters);

    /// <summary>What <see cref="Decode(CosStream, IBufferWriter{byte}, int, bool, out ChainOutcome, CancellationToken, long)"/> did.</summary>
    /// <param name="Complete">Whether every filter ran; <see langword="false"/> when the chain stopped at a filter it could not run.</param>
    /// <param name="ImageFilter">The last filter, left to the caller because it has an image facet; <see langword="null"/> otherwise.</param>
    /// <param name="ImageContext">The context for that filter: its parameters and the stream dictionary.</param>
    internal readonly record struct ChainOutcome(bool Complete, IImageFilter? ImageFilter, FilterContext? ImageContext)
    {
        /// <summary>Gets the image filter's data when it is the stream's own (no filter runs before it); otherwise the output holds it.</summary>
        public ReadOnlyMemory<byte> Codestream { get; init; }

        /// <summary>Gets a value indicating whether <see cref="Codestream"/> holds the image filter's data.</summary>
        public bool HasCodestream { get; init; }
    }
}
