// RS0026: the open and save entry points follow one rule (every asynchronous overload mirrors a synchronous one and ends in a
// defaulted cancellation token), so several overloads of a name carry an optional parameter. Options are overloads, never optional.
#pragma warning disable RS0026
using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using XRay.Pdf.Annotations;
using XRay.Pdf.Caching;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Filters;
using XRay.Pdf.Fonts;
using XRay.Pdf.Fonts.Resolution;
using XRay.Pdf.Graphics;
using XRay.Pdf.Graphics.Colors;
using XRay.Pdf.Graphics.Functions;
using XRay.Pdf.IO;
using XRay.Pdf.Objects;
using XRay.Pdf.Parsing;
using XRay.Pdf.Security;
using XRay.Pdf.Structure;
using XRay.Pdf.Writing;

namespace XRay.Pdf;

/// <summary>A PDF document: the entry point for reading a file and the root of the document model.</summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §7.5 (file structure) and §7.7.2 (document catalog). Opening reads the header, the cross-reference information, the
/// trailer and the catalog; every other object, the page tree included, loads on first use. The document is a live view over its
/// COS objects (<see cref="Catalog"/>, <see cref="Trailer"/>, <see cref="Resolve"/>), so a change made through the COS layer is
/// visible through the document model.
/// </para>
/// <para>
/// Reading is lenient by default: deviations are repaired and recorded in <see cref="Diagnostics"/>. In strict mode the first
/// deviation throws a <see cref="DiagnosticException"/>; deviations in objects loaded after open (the page tree, for instance) throw
/// from the member that loads them, so strict validation at open is not exhaustive.
/// </para>
/// <para>
/// Repairs (ISO 32000-2 §7.5 describes the structure but not its repair): a wrong <c>startxref</c> or <c>Prev</c> offset
/// reads the nearest cross-reference section; an entry whose offset does not hold its object is looked up near that offset, then
/// anywhere in the file; a missing or unusable cross-reference table or trailer is rebuilt by scanning the file for object headers,
/// object streams and trailers, and the catalog is found by its type when no trailer leads to it; a wrong stream <c>Length</c> is
/// recovered from <c>endstream</c> (or <c>endobj</c>), without changing the <c>Length</c> entry; a missing <c>endobj</c> ends the
/// object at the next keyword.
/// </para>
/// <para>
/// Objects load lazily through the cross-reference table (§7.5.4: it "permits random access to indirect objects ... so that the
/// entire PDF file need not be read"), are parsed once, and are kept: every reference to an object resolves to the same instance.
/// A file opened from a path is memory-mapped and a seekable stream is read in place, so memory grows with the objects used, not
/// with the file: stream data stays in the file and is read each time it is asked for (<see cref="CosStream.EncodedData"/>). A
/// 2 GiB file opens and reads its last page in a few megabytes of managed memory. A non-seekable stream is copied when opened.
/// </para>
/// <para>
/// <b>Concurrency contract.</b> While nobody mutates the document, any number of threads may read it at the same time: resolve
/// objects, walk pages, decode streams, read diagnostics, render. Each object is still parsed once, and every thread sees the same
/// instance. Mutation (changing a COS object reachable from the document) is single-threaded and the caller's responsibility to
/// synchronize: no read may run while a mutation runs, and reading concurrently with a mutation is undefined. Disposing the
/// document while another thread reads it is a caller error too; reads after <see cref="Dispose"/> throw
/// <see cref="ObjectDisposedException"/>.
/// </para>
/// </remarks>
public sealed partial class PdfDocument : IDisposable
{
    private static readonly PdfVersion Pdf20 = new(2, 0);

    private readonly DiagnosticSink _diagnostics;
    private PdfSource _source;
    private readonly ObjectLoader _loader;
    private readonly StreamDecoder _streams;
    private readonly ConditionalWeakTable<CosDictionary, PdfFont> _fonts = [];
    private readonly FontProgramParserRegistry _fontProgramParsers;
    private readonly OnceCache<FontFileKey, FontProgram?> _fontPrograms = new();
    private readonly ConditionalWeakTable<CosDictionary, NameTreeReader> _nameTrees = [];
    private readonly ConditionalWeakTable<CosDictionary, NumberTreeReader> _numberTrees = [];
    private StructureContext? _structure;
    private AnnotationIndex? _annotationIndex;
    private PdfOptionalContentProperties? _optionalContent;

    private PdfDocument(
        PdfSource source,
        DiagnosticSink diagnostics,
        ObjectLoader loader,
        StreamDecoder streams,
        CosDictionary catalog,
        IReadOnlyList<PdfRevision> revisions,
        PdfLinearization? linearization,
        PdfSecurity? security,
        FontProgramParserRegistry fontProgramParsers,
        IColorManagement colorManagement,
        FontResolverChain fontResolvers)
    {
        _fontProgramParsers = fontProgramParsers;
        FontResolvers = fontResolvers;
        Security = security;
        _source = source;
        _diagnostics = diagnostics;
        _loader = loader;
        _streams = streams;
        Catalog = catalog;
        Revisions = revisions;
        Linearization = linearization;
        Pages = new PdfPageCollection(this, () => PageTreeReader.Read(this, diagnostics));
        Functions = new FunctionCache(this, diagnostics);
        ColorSpaces = new ColorSpaceCache(this, diagnostics, colorManagement);
    }

    /// <summary>Gets the engine's encoders, which <see cref="EncodeStream"/> and saving use.</summary>
    internal StreamEncoderRegistry StreamEncoders { get; private init; } = StreamEncoderRegistry.Default;

    /// <summary>Gets the engine's clock, which dates the metadata a save writes.</summary>
    internal TimeProvider TimeProvider { get; private init; } = TimeProvider.System;

    /// <summary>
    /// Gets the version of the specification the document conforms to: the header's version, or the catalog's <c>Version</c> entry
    /// when that is later.
    /// </summary>
    /// <remarks>
    /// ISO 32000-2 §7.5.2 and §7.7.2, Table 29. Read from the catalog on every call. When neither states a valid version, 1.4.
    /// </remarks>
    public PdfVersion Version
    {
        get
        {
            PdfVersion? catalogVersion = ReadCatalogVersion(Catalog, diagnostics: null);
            PdfVersion? headerVersion = _loader.Header.Version;
            return (headerVersion, catalogVersion) switch
            {
                ({ } header, { } catalog) => catalog > header ? catalog : header,
                ({ } header, null) => header,
                (null, { } catalog) => catalog,
                _ => FileHeader.DefaultVersion,
            };
        }
    }

    /// <summary>Gets the document catalog dictionary, the root of the document's object hierarchy.</summary>
    /// <remarks>ISO 32000-2 §7.7.2.</remarks>
    public CosDictionary Catalog { get; }

    /// <summary>Gets the trailer dictionary: the newest trailer, with entries only older trailers hold filled in.</summary>
    /// <remarks>ISO 32000-2 §7.5.5, Table 15.</remarks>
    public CosDictionary Trailer => _loader.CrossReference.Trailer;

    /// <summary>Gets the pages, in page order. The page tree is read on first use.</summary>
    /// <remarks>ISO 32000-2 §7.7.3.</remarks>
    public PdfPageCollection Pages { get; }

    /// <summary>Gets the document's name dictionary, or <see langword="null"/> when the catalog has none.</summary>
    /// <remarks>
    /// ISO 32000-2 §7.7.2, Table 29 (<c>Names</c>, PDF 1.2), and §7.7.4. Read from the catalog on every call. An entry that is not a
    /// dictionary reads as none, with a diagnostic.
    /// </remarks>
    public PdfNameDictionary? Names
    {
        get
        {
            if (!Catalog.TryGetValue(NavigationNames.Names, out CosObject? entry))
            {
                return null;
            }

            if (Resolve(entry) is CosDictionary names)
            {
                return new PdfNameDictionary(this, names);
            }

            _diagnostics.Report(
                NavigationDiagnostics.NameDictionaryInvalid,
                DiagnosticSeverity.Warning,
                "The catalog's Names entry is not a dictionary; the document is read as having no name dictionary.",
                objectReference: entry as CosReference);
            return null;
        }
    }

    /// <summary>Gets the document outline (bookmarks), or <see langword="null"/> when the catalog has none.</summary>
    /// <remarks>
    /// ISO 32000-2 §7.7.2, Table 29 (<c>Outlines</c>), and §12.3.3. Read from the catalog on every call. An entry that is not a
    /// dictionary reads as none, with a diagnostic.
    /// </remarks>
    public PdfOutline? Outline
    {
        get
        {
            if (!Catalog.TryGetValue(NavigationNames.Outlines, out CosObject? entry))
            {
                return null;
            }

            switch (Resolve(entry))
            {
                case CosDictionary outline:
                    return new PdfOutline(this, outline, entry as CosReference);
                case CosNull:
                    return null;
                default:
                    _diagnostics.Report(
                        NavigationDiagnostics.OutlineInvalid,
                        DiagnosticSeverity.Warning,
                        "The catalog's Outlines entry is not a dictionary; the document is read as having no outline.",
                        objectReference: entry as CosReference);
                    return null;
            }
        }
    }

    /// <summary>Gets the revisions of the file, oldest first: the original file, then one per incremental update.</summary>
    /// <remarks>
    /// ISO 32000-2 §7.5.6. The document itself always shows the newest revision: for every object number the most recent
    /// cross-reference section that lists it decides, and a number it marks free is deleted even when an older section has the
    /// object. A linearized file without updates has one revision. An incremental save adds the revision it wrote
    /// (<see cref="PdfSaveOptions.IncrementalUpdate"/>).
    /// </remarks>
    public IReadOnlyList<PdfRevision> Revisions { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the file is linearized: it starts with a linearization parameter dictionary whose file
    /// length (<c>L</c>) is the length of the file.
    /// </summary>
    /// <remarks>
    /// ISO 32000-2 Annex F, Table F.1: a file whose length does not match "shall be treated as ordinary PDF file, ignoring
    /// linearization information", which is what appending an update to a linearized file produces (G.7). Lengths count from the
    /// <c>%PDF-</c> header.
    /// </remarks>
    public bool IsLinearized => Linearization is { } linearization && linearization.FileLength == _source.Length - _loader.Header.Offset;

    /// <summary>
    /// Gets the linearization information when the file starts with a valid linearization parameter dictionary, whether or not the
    /// file is still linearized (<see cref="IsLinearized"/>); otherwise <see langword="null"/>.
    /// </summary>
    /// <remarks>ISO 32000-2 Annex F, F.3.3.</remarks>
    public PdfLinearization? Linearization { get; }

    /// <summary>Gets a value indicating whether the document is encrypted (its trailer's <c>Encrypt</c> entry is an encryption dictionary).</summary>
    /// <remarks>
    /// ISO 32000-2 §7.6.1, §7.6.2. An encrypted document opens transparently: strings and streams read through it are decrypted, so its
    /// COS objects hold plaintext. An <c>Encrypt</c> entry that is not a dictionary (a damaged file) is reported as an
    /// <c>EncryptDictionaryInvalid</c> error (strict mode throws) and the document is read as not encrypted; it then also saves as
    /// one: a complete file drops the entry. An incremental update would keep it in the file, so it is refused with a
    /// <see cref="NotSupportedException"/>; save a complete file instead.
    /// </remarks>
    public bool IsEncrypted => Security is not null;

    /// <summary>Gets how the document is encrypted and what the credential that opened it allows, or <see langword="null"/> when it is not encrypted.</summary>
    /// <remarks>ISO 32000-2 §7.6; ISO/TS 32003; ISO/TS 32004.</remarks>
    public PdfSecurity? Security { get; }

    /// <summary>
    /// Gets the operations the document permits: <see cref="PdfPermissions.All"/> when it is not encrypted or was opened with the
    /// owner password, otherwise those its security handler grants.
    /// </summary>
    /// <remarks>ISO 32000-2 §7.6.4.2, Table 22, and §7.6.5.2, Table 24. Readers are expected to respect them; PDF does not enforce them.</remarks>
    public PdfPermissions Permissions => Security?.Permissions ?? PdfPermissions.All;

    /// <summary>Gets the document's mark information: whether it is a tagged PDF (<see cref="PdfMarkInfo.Marked"/>) and which conventions it uses.</summary>
    /// <remarks>ISO 32000-2 §7.7.2, Table 29 (<c>MarkInfo</c>), §14.7.1, Table 353. Never <see langword="null"/>: without the dictionary every flag is false.</remarks>
    public PdfMarkInfo MarkInfo => new(this);

    /// <summary>Gets the root of the document's structure tree, or <see langword="null"/> when the document has none.</summary>
    /// <remarks>
    /// ISO 32000-2 §7.7.2, Table 29 (<c>StructTreeRoot</c>), §14.7.2. Read when first asked for; an untagged document has no structure
    /// tree and no diagnostic. A <c>StructTreeRoot</c> that is not a dictionary is ignored with a <c>StructTreeRootInvalid</c> diagnostic.
    /// The views share indexes built on first use (see <see cref="PdfStructureTreeRoot"/>); they are rebuilt when anything they were
    /// built from changes, and when the catalog's <c>StructTreeRoot</c> entry is replaced. <see cref="CreateStructureTree"/> adds one.
    /// </remarks>
    public PdfStructureTreeRoot? StructureTree
    {
        get
        {
            if (!Catalog.TryGetValue(StructureNames.StructTreeRoot, out CosObject? value))
            {
                return null;
            }

            CosReference? reference = value as CosReference;
            if (Resolve(value) is not CosDictionary root)
            {
                if (Resolve(value) is not CosNull)
                {
                    _diagnostics.Report(StructureDiagnostics.StructTreeRootInvalid, DiagnosticSeverity.Warning, "The catalog's StructTreeRoot is not a dictionary (Table 29); the document is read without a structure tree.", offset: null, reference);
                }

                return null;
            }

            StructureContext? current = Volatile.Read(ref _structure);
            if (current is null || !ReferenceEquals(current.Root, root))
            {
                if (root.TryGetValue(KnownNames.Type, out CosObject? type) && !StructureNames.StructTreeRoot.Equals(Resolve(type)))
                {
                    _diagnostics.Report(StructureDiagnostics.StructTreeRootInvalid, DiagnosticSeverity.Warning, "The structure tree root's Type is not StructTreeRoot (Table 354); read as the root.", offset: null, reference);
                }

                var created = new StructureContext(this, root, reference);
                StructureContext? previous = Interlocked.CompareExchange(ref _structure, created, current);
                current = ReferenceEquals(previous, current) ? created : previous!;
            }

            return new PdfStructureTreeRoot(current);
        }
    }

    /// <summary>Gets the deviations found so far, in the order they were found. Empty for a well-formed file.</summary>
    /// <remarks>
    /// A snapshot: objects load lazily, so reading more of the document can add diagnostics, which a later call returns.
    /// </remarks>
    public IReadOnlyList<Diagnostic> Diagnostics => _diagnostics.Snapshot();

    /// <summary>
    /// Records a diagnostic found while building or changing the document, such as one flow layout finds while laying content out, so
    /// that <see cref="Diagnostics"/> is the one list to look at. It is recorded like a diagnostic of reading: once per code, offset
    /// and object, observed by the engine's logger, and thrown in strict mode.
    /// </summary>
    /// <param name="diagnostic">The diagnostic; codes from the catalog (such as <see cref="LayoutDiagnostics"/>) or made with
    /// <see cref="DiagnosticCode.Create"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="diagnostic"/> is null.</exception>
    /// <exception cref="DiagnosticException">The document was opened or created in strict mode (<see cref="PdfOptions.UseStrict"/>) and
    /// the diagnostic's severity is not <see cref="DiagnosticSeverity.Information"/>; it is recorded first.</exception>
    /// <remarks>Repairs are recorded rather than swallowed, and refused in strict mode, the same for writing as for reading (ISO 32000-2 §7.5).</remarks>
    public void ReportDiagnostic(Diagnostic diagnostic)
    {
        ArgumentNullException.ThrowIfNull(diagnostic);
        _diagnostics.Report(diagnostic);
    }

    /// <summary>Opens the PDF file at <paramref name="path"/> with default options.</summary>
    /// <param name="path">The file path. The file is memory-mapped and shared for reading: do not change it until the document is disposed.</param>
    /// <returns>The document. Dispose it when done.</returns>
    /// <exception cref="DiagnosticException">The file cannot be read at all.</exception>
    /// <remarks>ISO 32000-2 §7.5. The same as <see cref="PdfEngine.Open(string)"/> on an engine with default options.</remarks>
    public static PdfDocument Open(string path) => PdfEngine.Default.Open(path);

    /// <summary>Opens the PDF file at <paramref name="path"/>.</summary>
    /// <param name="path">The file path.</param>
    /// <param name="options">The options.</param>
    /// <returns>The document. Dispose it when done.</returns>
    /// <exception cref="DiagnosticException">The file cannot be read at all, or, in strict mode, deviates from ISO 32000-2.</exception>
    /// <remarks>ISO 32000-2 §7.5. The same as <see cref="PdfEngine.Open(string)"/> on an engine built from <paramref name="options"/>.</remarks>
    public static PdfDocument Open(string path, PdfOptions options) => new PdfEngine(options).Open(path);

    /// <summary>Opens the PDF file held by <paramref name="stream"/>, from its current position, with default options.</summary>
    /// <param name="stream">The stream. It is not disposed; keep it open and unchanged until the document is disposed.</param>
    /// <returns>The document. Dispose it when done.</returns>
    /// <exception cref="DiagnosticException">The file cannot be read at all.</exception>
    /// <remarks>
    /// ISO 32000-2 §7.5. A seekable stream is read in place as objects are used, under a lock (a <see cref="FileStream"/> is
    /// memory-mapped instead); a non-seekable stream is copied first, into memory up to <see cref="PdfOptions.StreamBufferLimit"/> and
    /// into a temporary file beyond it.
    /// </remarks>
    public static PdfDocument Open(Stream stream) => PdfEngine.Default.Open(stream);

    /// <summary>Opens the PDF file held by <paramref name="stream"/>, from its current position, with default options; a non-seekable stream is read asynchronously.</summary>
    /// <param name="stream">The stream. It is not disposed; a seekable stream must stay open and unchanged until the document is disposed.</param>
    /// <param name="cancellationToken">Cancels reading a non-seekable stream.</param>
    /// <returns>The document. Dispose it when done.</returns>
    /// <exception cref="DiagnosticException">The file cannot be read at all.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <remarks>ISO 32000-2 §7.5. The same as <see cref="PdfEngine.OpenAsync(Stream, CancellationToken)"/> on an engine with default options.</remarks>
    public static Task<PdfDocument> OpenAsync(Stream stream, CancellationToken cancellationToken = default) =>
        PdfEngine.Default.OpenAsync(stream, cancellationToken);

    /// <summary>Opens the PDF file held by <paramref name="stream"/>, from its current position; a non-seekable stream is read asynchronously.</summary>
    /// <param name="stream">The stream. It is not disposed; a seekable stream must stay open and unchanged until the document is disposed.</param>
    /// <param name="options">The options.</param>
    /// <param name="cancellationToken">Cancels reading a non-seekable stream.</param>
    /// <returns>The document. Dispose it when done.</returns>
    /// <exception cref="DiagnosticException">The file cannot be read at all, or, in strict mode, deviates from ISO 32000-2.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <remarks>ISO 32000-2 §7.5. The same as <see cref="PdfEngine.OpenAsync(Stream, CancellationToken)"/> on an engine built from <paramref name="options"/>.</remarks>
    public static Task<PdfDocument> OpenAsync(Stream stream, PdfOptions options, CancellationToken cancellationToken = default) =>
        new PdfEngine(options).OpenAsync(stream, cancellationToken);

    /// <summary>Opens the PDF file held by <paramref name="stream"/>, from its current position.</summary>
    /// <param name="stream">The stream. It is not disposed; keep it open and unchanged until the document is disposed.</param>
    /// <param name="options">The options.</param>
    /// <returns>The document. Dispose it when done.</returns>
    /// <exception cref="DiagnosticException">The file cannot be read at all, or, in strict mode, deviates from ISO 32000-2.</exception>
    /// <remarks>ISO 32000-2 §7.5.</remarks>
    public static PdfDocument Open(Stream stream, PdfOptions options) => new PdfEngine(options).Open(stream);

    /// <summary>Opens the remote PDF file at <paramref name="uri"/> through HTTP range requests.</summary>
    /// <param name="httpClient">The client the requests go through; not disposed. It stays in use until the document is disposed.</param>
    /// <param name="uri">The file's address.</param>
    /// <param name="cancellationToken">Cancels the requests made while opening.</param>
    /// <returns>The document. Dispose it when done.</returns>
    /// <remarks>
    /// Spec #33, viewer capability 5. The same as <see cref="PdfEngine.OpenAsync(HttpClient, Uri, CancellationToken)"/> on an engine
    /// with default options.
    /// </remarks>
    public static Task<PdfDocument> OpenAsync(HttpClient httpClient, Uri uri, CancellationToken cancellationToken = default) =>
        PdfEngine.Default.OpenAsync(httpClient, uri, cancellationToken);

    /// <summary>Opens the remote PDF file at <paramref name="uri"/> through HTTP range requests.</summary>
    /// <param name="httpClient">The client the requests go through; not disposed. It stays in use until the document is disposed.</param>
    /// <param name="uri">The file's address.</param>
    /// <param name="options">The options, such as the range block size, cache limit and whether synchronous reads may fetch.</param>
    /// <param name="cancellationToken">Cancels the requests made while opening.</param>
    /// <returns>The document. Dispose it when done.</returns>
    /// <remarks>
    /// Spec #33, viewer capability 5. The same as <see cref="PdfEngine.OpenAsync(HttpClient, Uri, CancellationToken)"/> on an engine
    /// built from <paramref name="options"/>.
    /// </remarks>
    public static Task<PdfDocument> OpenAsync(HttpClient httpClient, Uri uri, PdfOptions options, CancellationToken cancellationToken = default) =>
        new PdfEngine(options).OpenAsync(httpClient, uri, cancellationToken);

    /// <summary>Opens the PDF file held in <paramref name="bytes"/> with default options.</summary>
    /// <param name="bytes">
    /// The file. Not copied: do not change it while the document or any of its objects is in use; stream data refers into it.
    /// </param>
    /// <returns>The document. Dispose it when done.</returns>
    /// <exception cref="DiagnosticException">The file cannot be read at all.</exception>
    /// <remarks>ISO 32000-2 §7.5.</remarks>
    public static PdfDocument Open(ReadOnlyMemory<byte> bytes) => PdfEngine.Default.Open(bytes);

    /// <summary>Opens the PDF file held in <paramref name="bytes"/>.</summary>
    /// <param name="bytes">The file. Not copied: do not change it until the document is disposed.</param>
    /// <param name="options">The options.</param>
    /// <returns>The document. Dispose it when done.</returns>
    /// <exception cref="DiagnosticException">The file cannot be read at all, or, in strict mode, deviates from ISO 32000-2.</exception>
    /// <remarks>ISO 32000-2 §7.5.</remarks>
    public static PdfDocument Open(ReadOnlyMemory<byte> bytes, PdfOptions options) => new PdfEngine(options).Open(bytes);

    /// <summary>Opens the PDF file at <paramref name="path"/> with default options; the asynchronous counterpart of <see cref="Open(string)"/>.</summary>
    /// <param name="path">The file path. The file is memory-mapped and shared for reading: do not change it until the document is disposed.</param>
    /// <param name="cancellationToken">Checked before the file is opened.</param>
    /// <returns>The document. Dispose it when done.</returns>
    /// <exception cref="DiagnosticException">The file cannot be read at all.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <remarks>ISO 32000-2 §7.5. The same as <see cref="PdfEngine.OpenAsync(string, CancellationToken)"/> on an engine with default options.</remarks>
    public static Task<PdfDocument> OpenAsync(string path, CancellationToken cancellationToken = default) =>
        PdfEngine.Default.OpenAsync(path, cancellationToken);

    /// <summary>Opens the PDF file at <paramref name="path"/>; the asynchronous counterpart of <see cref="Open(string, PdfOptions)"/>.</summary>
    /// <param name="path">The file path.</param>
    /// <param name="options">The options.</param>
    /// <param name="cancellationToken">Checked before the file is opened.</param>
    /// <returns>The document. Dispose it when done.</returns>
    /// <exception cref="DiagnosticException">The file cannot be read at all, or, in strict mode, deviates from ISO 32000-2.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <remarks>ISO 32000-2 §7.5. The same as <see cref="PdfEngine.OpenAsync(string, CancellationToken)"/> on an engine built from <paramref name="options"/>.</remarks>
    public static Task<PdfDocument> OpenAsync(string path, PdfOptions options, CancellationToken cancellationToken = default) =>
        new PdfEngine(options).OpenAsync(path, cancellationToken);

    /// <summary>Opens the PDF file held in <paramref name="bytes"/> with default options; the asynchronous counterpart of <see cref="Open(ReadOnlyMemory{byte})"/>.</summary>
    /// <param name="bytes">The file. Not copied: do not change it while the document or any of its objects is in use.</param>
    /// <param name="cancellationToken">Checked before the file is opened.</param>
    /// <returns>The document. Dispose it when done.</returns>
    /// <exception cref="DiagnosticException">The file cannot be read at all.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <remarks>ISO 32000-2 §7.5. The same as <see cref="PdfEngine.OpenAsync(ReadOnlyMemory{byte}, CancellationToken)"/> on an engine with default options.</remarks>
    public static Task<PdfDocument> OpenAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken = default) =>
        PdfEngine.Default.OpenAsync(bytes, cancellationToken);

    /// <summary>Opens the PDF file held in <paramref name="bytes"/>; the asynchronous counterpart of <see cref="Open(ReadOnlyMemory{byte}, PdfOptions)"/>.</summary>
    /// <param name="bytes">The file. Not copied: do not change it while the document or any of its objects is in use.</param>
    /// <param name="options">The options.</param>
    /// <param name="cancellationToken">Checked before the file is opened.</param>
    /// <returns>The document. Dispose it when done.</returns>
    /// <exception cref="DiagnosticException">The file cannot be read at all, or, in strict mode, deviates from ISO 32000-2.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <remarks>ISO 32000-2 §7.5. The same as <see cref="PdfEngine.OpenAsync(ReadOnlyMemory{byte}, CancellationToken)"/> on an engine built from <paramref name="options"/>.</remarks>
    public static Task<PdfDocument> OpenAsync(ReadOnlyMemory<byte> bytes, PdfOptions options, CancellationToken cancellationToken = default) =>
        new PdfEngine(options).OpenAsync(bytes, cancellationToken);

    /// <summary>Creates a new document with one empty US Letter page (612 by 792 points), with default options.</summary>
    /// <returns>The document. Dispose it when done.</returns>
    /// <remarks>
    /// ISO 32000-2 §7.7.2 (catalog), §7.7.3 (page tree) and §7.5.2: the document is PDF 2.0. The same as
    /// <see cref="PdfEngine.Create"/> on an engine with default options.
    /// </remarks>
    public static PdfDocument Create() => PdfEngine.Default.Create();

    /// <summary>Creates a new document with one empty US Letter page (612 by 792 points).</summary>
    /// <param name="options">The options.</param>
    /// <returns>The document. Dispose it when done.</returns>
    /// <remarks>
    /// ISO 32000-2 §7.7.2, §7.7.3 and §7.5.2. The same as <see cref="PdfEngine.Create"/> on an engine built from
    /// <paramref name="options"/>.
    /// </remarks>
    public static PdfDocument Create(PdfOptions options) => new PdfEngine(options).Create();

    /// <summary>
    /// Gets or sets the options the saves that take none use (<see cref="Save(Stream)"/>, <see cref="Save(string)"/> and their asynchronous
    /// counterparts), such as the PDF/A and PDF/UA conformance a document was built for; <see langword="null"/> (the default) for new
    /// default <see cref="PdfSaveOptions"/> each time.
    /// </summary>
    /// <remarks>
    /// ISO 19005 (PDF/A) and ISO 14289 (PDF/UA). Options passed to a save explicitly win; when their PDF/A or PDF/UA conformance differs from
    /// these, the save records a <c>ConformanceOverridden</c> diagnostic (Information). The options object is used as it is, not copied: a
    /// change to it applies to later saves. A mutation: no read may run concurrently with it.
    /// </remarks>
    public PdfSaveOptions? DefaultSaveOptions { get; set; }

    /// <summary>Writes the document to <paramref name="stream"/> as a complete file with a classic cross-reference table.</summary>
    /// <param name="stream">Where to write, from its current position. It is not disposed.</param>
    /// <exception cref="NotSupportedException">
    /// The save cannot be written as asked: the document's encryption is kept with an integrity MAC (ISO/TS 32004) it cannot compute
    /// again (opened without the file encryption key, or no <c>KDFSalt</c>), it holds
    /// data its credentials do not decrypt and is not saved with its own encryption, or an incremental update would change its encryption or need an object number past 2147483646 (a file that holds object 2147483647; save it whole instead), or is asked of a damaged file whose trailer has an <c>Encrypt</c> entry that is not an encryption dictionary (read as not encrypted with an <c>EncryptDictionaryInvalid</c> error; the update would keep the entry, so save a complete file instead), or of a damaged file whose cross-reference information had to be rebuilt (by scanning the whole file, or through a <c>Prev</c> or <c>XRefStm</c> offset that names no cross-reference section, or a <c>Prev</c> chain that loops; the update would lead back through the damaged sections, so save a complete file instead), or of a file whose newest cross-reference section lies before its <c>%PDF-</c> header (no <c>Prev</c> relative to the header can name it), or of a damaged file one of whose objects read so far runs to the end of the file (an unterminated string, array or dictionary: the update would be read as part of it).
    /// </exception>
    /// <exception cref="ArgumentException">The options both set and remove encryption, or set encryption its algorithm cannot write.</exception>
    /// <exception cref="DiagnosticException">In strict mode, for the first deviation found while loading the objects to write, or reported before writing (a destination showing a page removed through <see cref="PdfPageCollection.RemoveAt"/>, a version later than the document's, deprecated encryption, an object number past 8,388,607 that a save keeping the numbering would have to renumber, an incremental update refused for its object numbers); nothing is written then, and the document is left as it was: the save neither dates it nor changes its catalog or fonts.</exception>
    /// <remarks>ISO 32000-2 §7.5. As <see cref="Save(Stream, PdfSaveOptions)"/> with <see cref="DefaultSaveOptions"/>, or default <see cref="PdfSaveOptions"/> when it is null.</remarks>
    public void Save(Stream stream) => Save(stream, DefaultSaveOptions ?? new PdfSaveOptions());

    /// <summary>Writes the document to <paramref name="stream"/> as a complete file.</summary>
    /// <param name="stream">Where to write, from its current position. It is not disposed.</param>
    /// <param name="options">How to lay the file out.</param>
    /// <exception cref="NotSupportedException">
    /// The save cannot be written as asked: the document's encryption is kept with an integrity MAC (ISO/TS 32004) it cannot compute
    /// again (opened without the file encryption key, or no <c>KDFSalt</c>), it holds
    /// data its credentials do not decrypt and is not saved with its own encryption, or an incremental update would change its encryption or need an object number past 2147483646 (a file that holds object 2147483647; save it whole instead), or is asked of a damaged file whose trailer has an <c>Encrypt</c> entry that is not an encryption dictionary (read as not encrypted with an <c>EncryptDictionaryInvalid</c> error; the update would keep the entry, so save a complete file instead), or of a damaged file whose cross-reference information had to be rebuilt (by scanning the whole file, or through a <c>Prev</c> or <c>XRefStm</c> offset that names no cross-reference section, or a <c>Prev</c> chain that loops; the update would lead back through the damaged sections, so save a complete file instead), or of a file whose newest cross-reference section lies before its <c>%PDF-</c> header (no <c>Prev</c> relative to the header can name it), or of a damaged file one of whose objects read so far runs to the end of the file (an unterminated string, array or dictionary: the update would be read as part of it).
    /// </exception>
    /// <exception cref="ArgumentException">The options both set and remove encryption, or set encryption its algorithm cannot write.</exception>
    /// <exception cref="DiagnosticException">In strict mode, for the first deviation found while loading the objects to write, or reported before writing (a destination showing a page removed through <see cref="PdfPageCollection.RemoveAt"/>, a version later than the document's, deprecated encryption, an object number past 8,388,607 that a save keeping the numbering would have to renumber, an incremental update refused for its object numbers); nothing is written then, and the document is left as it was: the save neither dates it nor changes its catalog or fonts.</exception>
    /// <remarks>
    /// <para>
    /// ISO 32000-2 §7.5: a header, every object, the cross-reference information and the trailer. Objects keep their numbers and
    /// generations unless <see cref="PdfSaveOptions.ObjectNumbering"/> renumbers them, or the numbering is too large or too sparse to
    /// write compactly. A number past 8,388,607 (ISO 32000-1 Annex C, Table C.1), such as a damaged file's scan may find, renumbers
    /// the file with an <c>ObjectNumberOutOfRange</c> diagnostic (Information; in strict mode, a refusal); the cross-reference
    /// information never costs more than the objects written (§7.5.4, §7.5.8.2). <see cref="PdfSaveOptions.RemoveUnreachableObjects"/>
    /// leaves out objects the trailer does not reach. An object that has not changed since it was read, was read without any repair and holds no reference that was renumbered is written with
    /// exactly the bytes it was read from; other objects are serialized, stream data as stored. The revisions of an incrementally
    /// updated file collapse into one, and a linearized file is written unlinearized (Annex F) unless
    /// <see cref="PdfSaveOptions.Linearize"/> lays the file out linearized again.
    /// </para>
    /// <para>
    /// Unfiltered streams that are new or changed are written compressed with the engine's <c>FlateDecode</c> encoder when that makes
    /// them smaller (§7.4.4); <see cref="PdfSaveOptions.StreamCompression"/> and <see cref="PdfSaveOptions.CompressionLevel"/> change
    /// which and how hard. The document's own streams are not changed.
    /// </para>
    /// <para>
    /// The header keeps the document's version, raised to the highest minimum version of the features the file uses: 1.5
    /// for cross-reference and object streams, 1.2 for <c>FlateDecode</c> compression, the encryption's version, the <c>BaseVersion</c>
    /// of each developer extension (§7.12.4). An incremental update writes no header: it raises the catalog's <c>Version</c> entry
    /// instead (§7.5.6, §7.7.2 Table 29). A raise above <see cref="Version"/> is recorded as a <c>VersionRaised</c> diagnostic
    /// (Information); in strict mode it is refused, and the save throws naming the features, before anything is written. A feature of an
    /// ISO/TS extension (AES-GCM encryption, ISO/TS 32003; an integrity MAC, ISO/TS 32004) adds its developer extension to the
    /// catalog's <c>Extensions</c> (§7.12),
    /// keeping every other declaration. The trailer's first
    /// file identifier is kept; the second is derived from the written bytes, so saving the same document the same way always writes
    /// the same bytes (§14.4).
    /// </para>
    /// <para>
    /// An encrypted document is saved encrypted with the key it was opened with, unless <see cref="PdfSaveOptions.Encryption"/> gives
    /// new password encryption, <see cref="PdfSaveOptions.PublicKeyEncryption"/> new encryption for certificate recipients (§7.6.5), or
    /// <see cref="PdfSaveOptions.RemoveEncryption"/> drops it (§7.6). Either way every object of an encrypted
    /// document, or of an encrypted file, is serialized and its strings and streams encrypted again under its written number; nothing
    /// is copied from the source, whose bytes are ciphertext. New encryption raises the header to the version its algorithm needs, and
    /// encrypted output is not deterministic (random keys, salts and IVs). Saving with RC4 or AES-128, new or kept, records an
    /// <c>EncryptionDeprecated</c> warning first, so strict mode refuses it. A file with an integrity MAC (ISO/TS 32004), new
    /// (<see cref="PdfEncryptionOptions.IntegrityProtection"/>) or the document's own, gets a standalone PDF MAC token in its trailer's
    /// <c>AuthCode</c>, computed over every byte of the file but the token; an incremental update computes it over the whole updated file.
    /// </para>
    /// <para>
    /// A save checks everything that can refuse it before it changes the document: a save that throws has written nothing
    /// and left the document as it was. Only a save that goes ahead dates the modification (<see cref="PdfSaveOptions.UpdateModificationDate"/>,
    /// §14.3.4), subsets the fonts filled fields grew, and declares extensions and a raised version in the catalog.
    /// </para>
    /// <para>
    /// With <see cref="PdfSaveOptions.IncrementalUpdate"/>, the file is instead the document's file followed by an incremental update
    /// holding only what changed (§7.5.6), and once its last byte is written the document reads from it: a mutation, which no read
    /// may run concurrently with.
    /// </para>
    /// </remarks>
    public void Save(Stream stream, PdfSaveOptions options)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ReportOverriddenConformance(options);
        FileWriter writer = PlanSave(options);
        WriteTo(writer, stream);
        Rebase(writer);
    }

    /// <summary>Writes the document to the file at <paramref name="path"/>, replacing it, with a classic cross-reference table.</summary>
    /// <param name="path">The file path. Do not name the file the document was opened from.</param>
    /// <exception cref="NotSupportedException">
    /// The save cannot be written as asked: the document's encryption is kept with an integrity MAC (ISO/TS 32004) it cannot compute
    /// again (opened without the file encryption key, or no <c>KDFSalt</c>), it holds
    /// data its credentials do not decrypt and is not saved with its own encryption, or an incremental update would change its encryption or need an object number past 2147483646 (a file that holds object 2147483647; save it whole instead), or is asked of a damaged file whose trailer has an <c>Encrypt</c> entry that is not an encryption dictionary (read as not encrypted with an <c>EncryptDictionaryInvalid</c> error; the update would keep the entry, so save a complete file instead), or of a damaged file whose cross-reference information had to be rebuilt (by scanning the whole file, or through a <c>Prev</c> or <c>XRefStm</c> offset that names no cross-reference section, or a <c>Prev</c> chain that loops; the update would lead back through the damaged sections, so save a complete file instead), or of a file whose newest cross-reference section lies before its <c>%PDF-</c> header (no <c>Prev</c> relative to the header can name it), or of a damaged file one of whose objects read so far runs to the end of the file (an unterminated string, array or dictionary: the update would be read as part of it).
    /// </exception>
    /// <exception cref="ArgumentException">The options both set and remove encryption, or set encryption its algorithm cannot write.</exception>
    /// <exception cref="DiagnosticException">In strict mode, for the first deviation found while loading the objects to write, or reported before writing (a destination showing a page removed through <see cref="PdfPageCollection.RemoveAt"/>, a version later than the document's, deprecated encryption, an object number past 8,388,607 that a save keeping the numbering would have to renumber, an incremental update refused for its object numbers); nothing is written then, and the document is left as it was: the save neither dates it nor changes its catalog or fonts.</exception>
    /// <remarks>ISO 32000-2 §7.5. As <see cref="Save(string, PdfSaveOptions)"/> with <see cref="DefaultSaveOptions"/>, or default <see cref="PdfSaveOptions"/> when it is null.</remarks>
    public void Save(string path) => Save(path, DefaultSaveOptions ?? new PdfSaveOptions());

    /// <summary>Writes the document to the file at <paramref name="path"/>, replacing it.</summary>
    /// <param name="path">The file path. Do not name the file the document was opened from.</param>
    /// <param name="options">How to lay the file out.</param>
    /// <exception cref="NotSupportedException">
    /// The save cannot be written as asked: the document's encryption is kept with an integrity MAC (ISO/TS 32004) it cannot compute
    /// again (opened without the file encryption key, or no <c>KDFSalt</c>), it holds
    /// data its credentials do not decrypt and is not saved with its own encryption, or an incremental update would change its encryption or need an object number past 2147483646 (a file that holds object 2147483647; save it whole instead), or is asked of a damaged file whose trailer has an <c>Encrypt</c> entry that is not an encryption dictionary (read as not encrypted with an <c>EncryptDictionaryInvalid</c> error; the update would keep the entry, so save a complete file instead), or of a damaged file whose cross-reference information had to be rebuilt (by scanning the whole file, or through a <c>Prev</c> or <c>XRefStm</c> offset that names no cross-reference section, or a <c>Prev</c> chain that loops; the update would lead back through the damaged sections, so save a complete file instead), or of a file whose newest cross-reference section lies before its <c>%PDF-</c> header (no <c>Prev</c> relative to the header can name it), or of a damaged file one of whose objects read so far runs to the end of the file (an unterminated string, array or dictionary: the update would be read as part of it).
    /// </exception>
    /// <exception cref="ArgumentException">The options both set and remove encryption, or set encryption its algorithm cannot write.</exception>
    /// <exception cref="DiagnosticException">In strict mode, for the first deviation found while loading the objects to write, or reported before writing (a destination showing a page removed through <see cref="PdfPageCollection.RemoveAt"/>, a version later than the document's, deprecated encryption, an object number past 8,388,607 that a save keeping the numbering would have to renumber, an incremental update refused for its object numbers); nothing is written then, and the document is left as it was: the save neither dates it nor changes its catalog or fonts.</exception>
    /// <remarks>ISO 32000-2 §7.5. As <see cref="Save(Stream, PdfSaveOptions)"/>.</remarks>
    public void Save(string path, PdfSaveOptions options)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ReportOverriddenConformance(options);

        // Planned before the file is created, so a document that cannot be saved leaves an existing file alone.
        FileWriter writer = PlanSave(options);
        using (FileStream stream = File.Create(path))
        {
            WriteTo(writer, stream);
        }

        Rebase(writer);
    }

    /// <summary>Writes the document to <paramref name="stream"/> as a complete file with a classic cross-reference table, writing asynchronously.</summary>
    /// <param name="stream">Where to write, from its current position. It is not disposed.</param>
    /// <param name="cancellationToken">Cancels the writes; checked before each chunk is written.</param>
    /// <returns>A task that completes when the file is written.</returns>
    /// <exception cref="NotSupportedException">
    /// The save cannot be written as asked: the document's encryption is kept with an integrity MAC (ISO/TS 32004) it cannot compute
    /// again (opened without the file encryption key, or no <c>KDFSalt</c>), it holds
    /// data its credentials do not decrypt and is not saved with its own encryption, or an incremental update would change its encryption or need an object number past 2147483646 (a file that holds object 2147483647; save it whole instead), or is asked of a damaged file whose trailer has an <c>Encrypt</c> entry that is not an encryption dictionary (read as not encrypted with an <c>EncryptDictionaryInvalid</c> error; the update would keep the entry, so save a complete file instead), or of a damaged file whose cross-reference information had to be rebuilt (by scanning the whole file, or through a <c>Prev</c> or <c>XRefStm</c> offset that names no cross-reference section, or a <c>Prev</c> chain that loops; the update would lead back through the damaged sections, so save a complete file instead), or of a file whose newest cross-reference section lies before its <c>%PDF-</c> header (no <c>Prev</c> relative to the header can name it), or of a damaged file one of whose objects read so far runs to the end of the file (an unterminated string, array or dictionary: the update would be read as part of it).
    /// </exception>
    /// <exception cref="ArgumentException">The options both set and remove encryption, or set encryption its algorithm cannot write.</exception>
    /// <exception cref="DiagnosticException">In strict mode, for the first deviation found while loading the objects to write, or reported before writing (a destination showing a page removed through <see cref="PdfPageCollection.RemoveAt"/>, a version later than the document's, deprecated encryption, an object number past 8,388,607 that a save keeping the numbering would have to renumber, an incremental update refused for its object numbers); nothing is written then, and the document is left as it was: the save neither dates it nor changes its catalog or fonts.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled; nothing more is written and the document is left as it was.</exception>
    /// <remarks>
    /// ISO 32000-2 §7.5. The asynchronous counterpart of <see cref="Save(Stream)"/>.
    /// </remarks>
    public Task SaveAsync(Stream stream, CancellationToken cancellationToken = default) => SaveAsync(stream, DefaultSaveOptions ?? new PdfSaveOptions(), cancellationToken);

    /// <summary>Writes the document to <paramref name="stream"/> as a complete file, writing asynchronously.</summary>
    /// <param name="stream">Where to write, from its current position. It is not disposed.</param>
    /// <param name="options">How to lay the file out.</param>
    /// <param name="cancellationToken">Cancels the writes; checked before each chunk is written.</param>
    /// <returns>A task that completes when the file is written.</returns>
    /// <exception cref="NotSupportedException">
    /// The save cannot be written as asked: the document's encryption is kept with an integrity MAC (ISO/TS 32004) it cannot compute
    /// again (opened without the file encryption key, or no <c>KDFSalt</c>), it holds
    /// data its credentials do not decrypt and is not saved with its own encryption, or an incremental update would change its encryption or need an object number past 2147483646 (a file that holds object 2147483647; save it whole instead), or is asked of a damaged file whose trailer has an <c>Encrypt</c> entry that is not an encryption dictionary (read as not encrypted with an <c>EncryptDictionaryInvalid</c> error; the update would keep the entry, so save a complete file instead), or of a damaged file whose cross-reference information had to be rebuilt (by scanning the whole file, or through a <c>Prev</c> or <c>XRefStm</c> offset that names no cross-reference section, or a <c>Prev</c> chain that loops; the update would lead back through the damaged sections, so save a complete file instead), or of a file whose newest cross-reference section lies before its <c>%PDF-</c> header (no <c>Prev</c> relative to the header can name it), or of a damaged file one of whose objects read so far runs to the end of the file (an unterminated string, array or dictionary: the update would be read as part of it).
    /// </exception>
    /// <exception cref="ArgumentException">The options both set and remove encryption, or set encryption its algorithm cannot write.</exception>
    /// <exception cref="DiagnosticException">In strict mode, for the first deviation found while loading the objects to write, or reported before writing (a destination showing a page removed through <see cref="PdfPageCollection.RemoveAt"/>, a version later than the document's, deprecated encryption, an object number past 8,388,607 that a save keeping the numbering would have to renumber, an incremental update refused for its object numbers); nothing is written then, and the document is left as it was: the save neither dates it nor changes its catalog or fonts.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled; nothing more is written and the document is left as it was.</exception>
    /// <remarks>
    /// ISO 32000-2 §7.5. The asynchronous counterpart of <see cref="Save(Stream, PdfSaveOptions)"/>: it writes exactly the same bytes, from the same writer;
    /// only the writes to <paramref name="stream"/> are asynchronous. A canceled save may leave a partial file in <paramref name="stream"/>; save to a path for an all-or-nothing write.
    /// </remarks>
    public async Task SaveAsync(Stream stream, PdfSaveOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ReportOverriddenConformance(options);
        FileWriter writer = PlanSave(options);
        await WriteToAsync(writer, stream, cancellationToken).ConfigureAwait(false);
        Rebase(writer);
    }

    /// <summary>Writes the document to the file at <paramref name="path"/>, replacing it, with a classic cross-reference table, writing asynchronously.</summary>
    /// <param name="path">The file path. Do not name the file the document was opened from.</param>
    /// <param name="cancellationToken">Cancels the writes; checked before each chunk is written.</param>
    /// <returns>A task that completes when the file is written.</returns>
    /// <exception cref="NotSupportedException">
    /// The save cannot be written as asked: the document's encryption is kept with an integrity MAC (ISO/TS 32004) it cannot compute
    /// again (opened without the file encryption key, or no <c>KDFSalt</c>), it holds
    /// data its credentials do not decrypt and is not saved with its own encryption, or an incremental update would change its encryption or need an object number past 2147483646 (a file that holds object 2147483647; save it whole instead), or is asked of a damaged file whose trailer has an <c>Encrypt</c> entry that is not an encryption dictionary (read as not encrypted with an <c>EncryptDictionaryInvalid</c> error; the update would keep the entry, so save a complete file instead), or of a damaged file whose cross-reference information had to be rebuilt (by scanning the whole file, or through a <c>Prev</c> or <c>XRefStm</c> offset that names no cross-reference section, or a <c>Prev</c> chain that loops; the update would lead back through the damaged sections, so save a complete file instead), or of a file whose newest cross-reference section lies before its <c>%PDF-</c> header (no <c>Prev</c> relative to the header can name it), or of a damaged file one of whose objects read so far runs to the end of the file (an unterminated string, array or dictionary: the update would be read as part of it).
    /// </exception>
    /// <exception cref="ArgumentException">The options both set and remove encryption, or set encryption its algorithm cannot write.</exception>
    /// <exception cref="DiagnosticException">In strict mode, for the first deviation found while loading the objects to write, or reported before writing (a destination showing a page removed through <see cref="PdfPageCollection.RemoveAt"/>, a version later than the document's, deprecated encryption, an object number past 8,388,607 that a save keeping the numbering would have to renumber, an incremental update refused for its object numbers); nothing is written then, and the document is left as it was: the save neither dates it nor changes its catalog or fonts.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled; nothing more is written and the document is left as it was.</exception>
    /// <remarks>
    /// ISO 32000-2 §7.5. The asynchronous counterpart of <see cref="Save(string)"/>. The file is written to a temporary file beside <paramref name="path"/> and moved over it only once complete, so a canceled or failed save leaves an existing file at <paramref name="path"/> as it was and creates no file there.
    /// </remarks>
    public Task SaveAsync(string path, CancellationToken cancellationToken = default) => SaveAsync(path, DefaultSaveOptions ?? new PdfSaveOptions(), cancellationToken);

    /// <summary>Writes the document to the file at <paramref name="path"/>, replacing it, writing asynchronously.</summary>
    /// <param name="path">The file path. Do not name the file the document was opened from.</param>
    /// <param name="options">How to lay the file out.</param>
    /// <param name="cancellationToken">Cancels the writes; checked before each chunk is written.</param>
    /// <returns>A task that completes when the file is written.</returns>
    /// <exception cref="NotSupportedException">
    /// The save cannot be written as asked: the document's encryption is kept with an integrity MAC (ISO/TS 32004) it cannot compute
    /// again (opened without the file encryption key, or no <c>KDFSalt</c>), it holds
    /// data its credentials do not decrypt and is not saved with its own encryption, or an incremental update would change its encryption or need an object number past 2147483646 (a file that holds object 2147483647; save it whole instead), or is asked of a damaged file whose trailer has an <c>Encrypt</c> entry that is not an encryption dictionary (read as not encrypted with an <c>EncryptDictionaryInvalid</c> error; the update would keep the entry, so save a complete file instead), or of a damaged file whose cross-reference information had to be rebuilt (by scanning the whole file, or through a <c>Prev</c> or <c>XRefStm</c> offset that names no cross-reference section, or a <c>Prev</c> chain that loops; the update would lead back through the damaged sections, so save a complete file instead), or of a file whose newest cross-reference section lies before its <c>%PDF-</c> header (no <c>Prev</c> relative to the header can name it), or of a damaged file one of whose objects read so far runs to the end of the file (an unterminated string, array or dictionary: the update would be read as part of it).
    /// </exception>
    /// <exception cref="ArgumentException">The options both set and remove encryption, or set encryption its algorithm cannot write.</exception>
    /// <exception cref="DiagnosticException">In strict mode, for the first deviation found while loading the objects to write, or reported before writing (a destination showing a page removed through <see cref="PdfPageCollection.RemoveAt"/>, a version later than the document's, deprecated encryption, an object number past 8,388,607 that a save keeping the numbering would have to renumber, an incremental update refused for its object numbers); nothing is written then, and the document is left as it was: the save neither dates it nor changes its catalog or fonts.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled; nothing more is written and the document is left as it was.</exception>
    /// <remarks>
    /// ISO 32000-2 §7.5. The asynchronous counterpart of <see cref="Save(string, PdfSaveOptions)"/>. The file is written to a temporary file beside <paramref name="path"/> and moved over it only once complete, so a canceled or failed save leaves an existing file at <paramref name="path"/> as it was and creates no file there.
    /// </remarks>
    public async Task SaveAsync(string path, PdfSaveOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ReportOverriddenConformance(options);

        // Planned before any file is created, so a document that cannot be saved leaves an existing file alone.
        FileWriter writer = PlanSave(options);
        string temporary = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            FileStream stream = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 1, useAsync: true);
            await using (stream.ConfigureAwait(false))
            {
                await WriteToAsync(writer, stream, cancellationToken).ConfigureAwait(false);
            }

            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }

        Rebase(writer);
    }

    /// <summary>
    /// Makes <paramref name="value"/> a new indirect object of the document and returns the reference to it: the next object number
    /// the file does not use and no reference in it names, generation 0.
    /// </summary>
    /// <param name="value">The object; a stream must be indirect, so this is how a new stream joins the document.</param>
    /// <returns>The reference, which <see cref="Resolve"/> resolves to <paramref name="value"/> at once.</returns>
    /// <exception cref="ArgumentException"><paramref name="value"/> is a <see cref="CosReference"/>, which an indirect object cannot be.</exception>
    /// <exception cref="DiagnosticException">
    /// In strict mode, when the file holds object 2147483647, so no number is left above the ones it uses; nothing is added.
    /// </exception>
    /// <exception cref="InvalidOperationException">The document has used every object number.</exception>
    /// <remarks>
    /// ISO 32000-2 §7.3.10 and §7.5.4. Place the reference in the document (a dictionary entry, an array element) for the object to be reached.
    /// A reference to an object the file does not hold is a reference to null, and stays one: the new object never takes its number.
    /// The first call reads every object of the file once to find such references.
    /// A file that holds object 2147483647 (the largest a 32-bit integer states, ISO 32000-2 Annex C, Table C.1; only a damaged or
    /// hostile file does) leaves no number above it: the new object then takes the lowest number the file neither lists (in use or
    /// free) nor names in any reference, and the document records <c>ObjectNumberOutOfRange</c> (Warning; in strict mode the call
    /// throws instead). Such a file saves whole, renumbered; an incremental update of it is refused.
    /// The next save writes the object whether or not anything refers to it, unless it drops unreachable objects
    /// (<see cref="PdfSaveOptions.RemoveUnreachableObjects"/>). A mutation: no read may run concurrently with it.
    /// </remarks>
    public CosReference AddObject(CosObject value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return _loader.Add(value);
    }

    /// <summary>Removes the indirect object <paramref name="reference"/> names from the document.</summary>
    /// <param name="reference">The object's number and generation.</param>
    /// <returns><see langword="true"/> when the object was removed; <see langword="false"/> when the document holds no such object.</returns>
    /// <remarks>
    /// ISO 32000-2 §7.3.10 and §7.5.4. References to the object resolve to null from now on; remove them too, or they are written as
    /// references to a free object. A save writes the object's number as a free entry whose generation is one more than the
    /// object's, the generation a new object reusing the number would take (§7.5.6, H.7.4: an incremental update leaves the object's
    /// old bytes in the file). Views read before the removal (the structure tree, the outline, text extraction's reading order,
    /// annotation lists, the form's fields, optional content, name and number trees, functions, colour converters, font metrics and
    /// graphics state parameters) see it at their next read. A mutation: no read may run concurrently with it.
    /// </remarks>
    public bool RemoveObject(CosReference reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        return _loader.Remove(reference);
    }

    /// <summary>Puts back an object <see cref="RemoveObject"/> removed, under the same reference; see <see cref="ObjectLoader.Restore"/>.</summary>
    internal bool RestoreObject(CosReference reference, CosObject value) => _loader.Restore(reference, value);

    /// <summary>
    /// Gets a number that changes every time <see cref="AddObject"/> or <see cref="RemoveObject"/> changes which objects references
    /// resolve to (§7.3.10); live-view caches built from many containers record it with their <c>Version</c>s.
    /// </summary>
    internal int ObjectsVersion => _loader.ObjectsVersion;

    /// <summary>Gets the owner of the document's objects, whose changes advance <see cref="Epoch"/> (<see cref="CosMutation"/>).</summary>
    internal CosOwner Owner => _loader.Owner;

    /// <summary>
    /// Gets a number that changes on every change to the document's objects, and on every change to an object that belongs to no
    /// document or to several, but not on changes to other documents' objects: a cache derived from many of the
    /// document's objects records it before reading them and is current while it has not moved.
    /// </summary>
    internal long Epoch => CosMutation.EpochOf(_loader.Owner);

    /// <summary>Returns the object <paramref name="reference"/> refers to when it has already been loaded, without reading the file.</summary>
    /// <param name="reference">The reference.</param>
    /// <param name="value">The loaded object.</param>
    /// <returns><see langword="true"/> when the object has been loaded.</returns>
    internal bool TryGetLoaded(CosReference reference, [NotNullWhen(true)] out CosObject? value) => _loader.TryGetLoaded(reference, out value);

    /// <summary>
    /// Returns a reference to every object the file holds, in object number order: each entry the cross-reference information lists
    /// in use, and each object header found by scanning the file. For repairs only: the first call scans the whole file.
    /// </summary>
    /// <returns>The references, without repeats.</returns>
    internal IReadOnlyList<CosReference> ObjectsInFile()
    {
        var references = new HashSet<CosReference>();
        foreach ((int number, XrefEntry entry) in _loader.CrossReference.Entries)
        {
            int generation = entry.Kind == XrefEntryKind.Compressed ? 0 : entry.Generation;
            if (entry.Kind != XrefEntryKind.Free && number > 0 && generation is >= 0 and <= CosReference.MaxGeneration)
            {
                references.Add(new CosReference(number, generation));
            }
        }

        foreach (ScannedObject found in _loader.Scan.Value.Objects)
        {
            if (found.Number > 0 && found.Generation is >= 0 and <= CosReference.MaxGeneration)
            {
                references.Add(new CosReference(found.Number, found.Generation));
            }
        }

        return [.. references.OrderBy(static reference => reference.ObjectNumber).ThenBy(static reference => reference.Generation)];
    }

    /// <summary>Returns <paramref name="value"/>, or the indirect object it refers to when it is a <see cref="CosReference"/>.</summary>
    /// <param name="value">A COS object from this document, or <see langword="null"/>.</param>
    /// <returns>
    /// The direct object. A reference to an object that does not exist, and <see langword="null"/>, resolve to
    /// <see cref="CosNull.Instance"/>. Resolving the same reference twice returns the same instance.
    /// </returns>
    /// <remarks>ISO 32000-2 §7.3.10.</remarks>
    public CosObject Resolve(CosObject? value) => _loader.Resolve(value);

    /// <summary>Returns a view of the name tree whose root node is <paramref name="root"/>.</summary>
    /// <param name="root">The root node dictionary, or a reference to it, from this document.</param>
    /// <returns>
    /// The tree, read lazily; <see langword="null"/> when <paramref name="root"/> is <see langword="null"/> or resolves to null, or,
    /// with a diagnostic, to something other than a dictionary.
    /// </returns>
    /// <remarks>
    /// ISO 32000-2 §7.9.6. For name trees the document model does not expose by name. Views of the same root share one reader, so
    /// the index a damaged tree needs is built once per document.
    /// </remarks>
    public PdfNameTree? GetNameTree(CosObject? root) =>
        GetNameTreeReader(root) is { } reader ? new PdfNameTree(reader, this) : null;

    /// <summary>Returns a view of the number tree whose root node is <paramref name="root"/>.</summary>
    /// <param name="root">The root node dictionary, or a reference to it, from this document.</param>
    /// <returns>
    /// The tree, read lazily; <see langword="null"/> when <paramref name="root"/> is <see langword="null"/> or resolves to null, or,
    /// with a diagnostic, to something other than a dictionary.
    /// </returns>
    /// <remarks>
    /// ISO 32000-2 §7.9.7. For number trees such as the catalog's <c>PageLabels</c> or a structure tree's <c>ParentTree</c>. Views of
    /// the same root share one reader.
    /// </remarks>
    public PdfNumberTree? GetNumberTree(CosObject? root) =>
        GetNumberTreeReader(root) is { } reader ? new PdfNumberTree(reader, this) : null;

    /// <summary>Looks up the destination a name (PDF 1.1) or string (PDF 1.2) names, as text.</summary>
    /// <param name="name">The destination's name.</param>
    /// <returns>
    /// The explicit destination; <see langword="null"/> when the document has none of that name, or, with a diagnostic, when the
    /// value it has is not a destination.
    /// </returns>
    /// <remarks>
    /// ISO 32000-2 §12.3.2.4. The name dictionary's <c>Dests</c> tree first (the text as PDFDocEncoding, then UTF-16BE, then every key
    /// decoded: <see cref="PdfNameTree.TryGetValue(string, out CosObject)"/>), then the catalog's <c>Dests</c> dictionary (the text as a
    /// UTF-8 name). A value that is a dictionary resolves to its <c>D</c> entry.
    /// </remarks>
    public PdfExplicitDestination? GetNamedDestination(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (Names?.Dests is { } tree && tree.Reader.TryGetRawValue(name, out CosObject? value))
        {
            return ReadNamedDestinationValue(value);
        }

        if (!name.Contains('\0', StringComparison.Ordinal) && LegacyDestination(new CosName(name)) is { } legacy)
        {
            return ReadNamedDestinationValue(legacy);
        }

        return null;
    }

    /// <summary>Looks up the destination a byte string names (PDF 1.2).</summary>
    /// <param name="name">The destination's name.</param>
    /// <returns>The explicit destination, or <see langword="null"/>; see <see cref="GetNamedDestination(string)"/>.</returns>
    /// <remarks>ISO 32000-2 §12.3.2.4 and Annex J.3.3: the <c>Dests</c> tree first, then the catalog's <c>Dests</c> dictionary, by bytes.</remarks>
    public PdfExplicitDestination? GetNamedDestination(CosString name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return FindNamedDestination(name, out _);
    }

    /// <summary>Looks up the destination a name object names (PDF 1.1).</summary>
    /// <param name="name">The destination's name.</param>
    /// <returns>The explicit destination, or <see langword="null"/>; see <see cref="GetNamedDestination(string)"/>.</returns>
    /// <remarks>ISO 32000-2 §12.3.2.4 and Annex J.3.4: the catalog's <c>Dests</c> dictionary first, then the <c>Dests</c> tree, by bytes.</remarks>
    public PdfExplicitDestination? GetNamedDestination(CosName name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return FindNamedDestination(name, out _);
    }

    /// <summary>Looks a destination name up: a name in the catalog's <c>Dests</c> first, a string in the tree first, then the other.</summary>
    /// <param name="name">A <see cref="CosName"/> or <see cref="CosString"/>.</param>
    /// <param name="found">Whether the document holds the name, whatever its value.</param>
    /// <returns>The explicit destination, or <see langword="null"/>.</returns>
    internal PdfExplicitDestination? FindNamedDestination(CosObject name, out bool found)
    {
        CosObject? value = FindNamedDestinationValue(name);
        found = value is not null;
        return value is null ? null : ReadNamedDestinationValue(value);
    }

    /// <summary>Looks a destination name up and reads the <c>SD</c> entry of a dictionary value (§12.3.2.4, Table 201).</summary>
    /// <param name="name">A <see cref="CosName"/> or <see cref="CosString"/>.</param>
    /// <returns>The structure destination, or <see langword="null"/>.</returns>
    internal PdfExplicitDestination? FindNamedStructureDestination(CosObject name)
    {
        CosObject? value = FindNamedDestinationValue(name);
        if (Resolve(value) is not CosDictionary dictionary || !dictionary.TryGetValue(NavigationNames.SD, out CosObject? sd))
        {
            return null;
        }

        CosReference? reference = sd as CosReference ?? value as CosReference;
        switch (Resolve(sd))
        {
            case CosArray array:
                return new PdfExplicitDestination(this, array, isRemote: false, reference);
            case CosNull:
                return null;
            default:
                _diagnostics.Report(
                    NavigationDiagnostics.DestinationInvalid,
                    DiagnosticSeverity.Warning,
                    "A named destination's SD entry is not a destination array; it is ignored and D is used.",
                    objectReference: reference);
                return null;
        }
    }

    /// <summary>The raw value a destination name maps to: a name in the catalog's <c>Dests</c> first, a string in the tree first.</summary>
    private CosObject? FindNamedDestinationValue(CosObject name)
    {
        CosObject? value = null;
        switch (name)
        {
            case CosName key:
                value = LegacyDestination(key) ?? TreeDestination(key.Bytes);
                break;
            case CosString key:
                value = TreeDestination(key.Bytes);
                if (value is null && key.Bytes.Length > 0 && !key.Bytes.Contains((byte)0))
                {
                    value = LegacyDestination(new CosName(key.Bytes));
                }

                break;
        }

        return value;
    }

    /// <summary>Reads a named destination's value: a destination array, or a dictionary whose <c>D</c> entry is one (§12.3.2.4).</summary>
    private PdfExplicitDestination? ReadNamedDestinationValue(CosObject value)
    {
        var reference = value as CosReference;
        CosObject resolved = Resolve(value);
        if (resolved is CosDictionary dictionary && dictionary.TryGetValue(NavigationNames.D, out CosObject? d))
        {
            reference = d as CosReference ?? reference;
            resolved = Resolve(d);
        }

        if (resolved is CosArray array)
        {
            return new PdfExplicitDestination(this, array, isRemote: false, reference);
        }

        _diagnostics.Report(
            NavigationDiagnostics.DestinationInvalid,
            DiagnosticSeverity.Warning,
            "A named destination's value is neither a destination array nor a dictionary with a D entry; the name shows no page.",
            objectReference: reference);
        return null;
    }

    private CosObject? TreeDestination(ReadOnlySpan<byte> key) =>
        Names?.Dests is { } tree && tree.Reader.TryGetRawValue(new CosString(key), out CosObject? value) ? value : null;

    private CosObject? LegacyDestination(CosName key) =>
        Catalog.TryGetValue(NavigationNames.Dests, out CosObject? entry)
            && Resolve(entry) is CosDictionary dests
            && dests.TryGetValue(key, out CosObject? value)
            ? value
            : null;

    /// <summary>Returns the document's reader for the name tree rooted at <paramref name="root"/>, creating it on first use.</summary>
    /// <param name="root">The root node or a reference to it.</param>
    /// <returns>The reader; <see langword="null"/> when the root does not resolve to a dictionary.</returns>
    internal NameTreeReader? GetNameTreeReader(CosObject? root) =>
        ResolveTreeRoot(root, NavigationDiagnostics.NameTreeNodeInvalid, "name tree") is { } node
            ? _nameTrees.GetValue(node, dictionary => new NameTreeReader(dictionary, root as CosReference, Resolve, _diagnostics, () => ObjectsVersion))
            : null;

    /// <summary>Returns the document's reader for the number tree rooted at <paramref name="root"/>, creating it on first use.</summary>
    /// <param name="root">The root node or a reference to it.</param>
    /// <returns>The reader; <see langword="null"/> when the root does not resolve to a dictionary.</returns>
    internal NumberTreeReader? GetNumberTreeReader(CosObject? root) =>
        ResolveTreeRoot(root, NavigationDiagnostics.NumberTreeNodeInvalid, "number tree") is { } node
            ? _numberTrees.GetValue(node, dictionary => new NumberTreeReader(dictionary, root as CosReference, Resolve, _diagnostics, () => ObjectsVersion))
            : null;

    /// <summary>Gets the diagnostics sink, for document-model views that report what they find on first read.</summary>
    internal DiagnosticSink DiagnosticSink => _diagnostics;

    /// <summary>Gets the document's filter pipeline, for the image layer, which stops it before an image codec.</summary>
    internal StreamDecoder Streams => _streams;

    /// <summary>Gets the document's annotation views and the page each belongs to.</summary>
    internal AnnotationIndex AnnotationIndex
    {
        get
        {
            AnnotationIndex? index = Volatile.Read(ref _annotationIndex);
            return index ?? Interlocked.CompareExchange(ref _annotationIndex, new AnnotationIndex(this), null) ?? _annotationIndex!;
        }
    }
    /// <summary>Gets the document's optional content (layers), or <see langword="null"/> when the catalog has no <c>OCProperties</c>.</summary>
    /// <remarks>
    /// ISO 32000-2 §8.11 and §7.7.2, Table 29 (PDF 1.5). Without <c>OCProperties</c> every optional content structure is ignored and all
    /// content is visible (§8.11.4.2). The same view is returned while the catalog's <c>OCProperties</c> is the same dictionary and
    /// nothing its group list was read from has changed; otherwise a new view is created.
    /// </remarks>
    public PdfOptionalContentProperties? OptionalContent
    {
        get
        {
            if (Resolve(Catalog.TryGetValue(FileAndLayerNames.OCProperties, out CosObject? entry) ? entry : null) is not CosDictionary dictionary)
            {
                return null;
            }

            PdfOptionalContentProperties? cached = Volatile.Read(ref _optionalContent);
            if (cached is not null && ReferenceEquals(cached.Dictionary, dictionary) && cached.IsCurrent)
            {
                return cached;
            }

            CosReference? reference = entry as CosReference ?? (Trailer.TryGetValue(KnownNames.Root, out CosObject? root) ? root as CosReference : null);
            var created = new PdfOptionalContentProperties(this, dictionary, reference);
            PdfOptionalContentProperties? raced = Interlocked.CompareExchange(ref _optionalContent, created, cached);
            return raced == cached ? created : (ReferenceEquals(raced!.Dictionary, dictionary) && raced.IsCurrent ? raced : created);
        }
    }

    /// <summary>Gets the document's embedded files: the entries of the name dictionary's <c>EmbeddedFiles</c> tree, in tree order.</summary>
    /// <remarks>
    /// ISO 32000-2 §7.7.4, Table 32 (PDF 1.4), and §7.11.4. Read on every call. An entry whose value is not a file specification is
    /// skipped with a <c>FileSpecificationInvalid</c> diagnostic. Files attached only to annotations or associated files are not
    /// listed here (PDF 2.0 Application Note 002 §6.2): see <see cref="EnumerateAssociatedFiles"/>.
    /// </remarks>
    public IReadOnlyList<PdfEmbeddedFileEntry> EmbeddedFiles
    {
        get
        {
            if (Names?.EmbeddedFiles is not { } tree)
            {
                return [];
            }

            var entries = new List<PdfEmbeddedFileEntry>();
            foreach (KeyValuePair<CosString, CosObject> entry in tree)
            {
                if (PdfFileSpecification.Create(this, entry.Value) is { } file)
                {
                    entries.Add(new PdfEmbeddedFileEntry(entry.Key, file));
                }
                else
                {
                    ViewReading.Warn(this, FileSpecificationDiagnostics.FileSpecificationInvalid, $"The EmbeddedFiles entry '{entry.Key.DecodeText()}' is not a file specification; it is skipped.", tree.RootReference);
                }
            }

            return entries;
        }
    }

    /// <summary>Gets the document's portable collection (<c>Collection</c>), or <see langword="null"/> when it is not a portfolio.</summary>
    /// <remarks>ISO 32000-2 §7.7.2, Table 29 (PDF 1.7), and §12.3.5. Read from the catalog on every call.</remarks>
    public PdfCollection? Collection =>
        Resolve(Catalog.TryGetValue(FileAndLayerNames.Collection, out CosObject? entry) ? entry : null) is CosDictionary dictionary
            ? new PdfCollection(this, dictionary, entry as CosReference)
            : null;

    /// <summary>Gets the PDF Declarations of the whole document, from the XMP of the catalog's <c>Metadata</c>.</summary>
    /// <remarks>PDF Declarations §7 and §8. Declarations live only in XMP; there is no catalog key. Read on every call (the packet is parsed once).</remarks>
    public IReadOnlyList<PdfDeclaration> Declarations => PdfDeclaration.Read(Metadata?.Packet);

    /// <summary>Gets the files associated with the whole document (the catalog's <c>AF</c>).</summary>
    /// <remarks>ISO 32000-2 §7.7.2, Table 29 (PDF 2.0), and §14.13.3. Read on every call: a live view over the catalog's <c>AF</c> array.
    /// A single dictionary is read as an array of one and a file specification string is accepted, both with an <c>AssociatedFilesInvalid</c>
    /// diagnostic (§14.13.2). An embedded associated file without <c>Subtype</c>, or with <c>Params</c> but no <c>ModDate</c>, is reported.
    /// A missing <c>AFRelationship</c> means Unspecified and is not reported.</remarks>
    public IReadOnlyList<PdfFileSpecification> AssociatedFiles => AssociatedFileReader.ReadOwner(this, Catalog, CatalogReference);

    /// <summary>Enumerates every associated file of the document with the object it is associated with.</summary>
    /// <param name="deep">
    /// <see langword="false"/> walks the known locations: the catalog and its metadata, the structure tree, document parts, and every
    /// page with its resources (form and image XObjects, marked-content property lists, recursively through forms) and annotations.
    /// <see langword="true"/> also scans every object of the file for an <c>AF</c> entry (Application Note 002 §3.2: AF may appear on
    /// any object), reporting those as <see cref="PdfAssociatedFileLocation.Other"/>.
    /// </param>
    /// <returns>A lazy sequence; each object is reported once. Nothing is cached.</returns>
    /// <remarks>ISO 32000-2 §14.13 and PDF 2.0 Application Note 002 §6.2.</remarks>
    public IEnumerable<PdfAssociatedFile> EnumerateAssociatedFiles(bool deep = false) => AssociatedFileReader.Enumerate(this, deep);

    /// <summary>Enumerates every object-level metadata stream of the document with the object it describes.</summary>
    /// <param name="deep">
    /// <see langword="false"/> walks the locations Application Note 003 lists: the catalog, optional content groups, threads,
    /// structure elements, document parts, embedded files, pages, XObjects, ICC profiles, embedded font programs, Type 3 fonts, tiling
    /// patterns, shadings, marked-content property lists, annotations and 3D artwork. <see langword="true"/> also scans every object
    /// of the file for a <c>Metadata</c> entry, reporting those as <see cref="PdfMetadataLocation.Other"/>.
    /// </param>
    /// <returns>A lazy sequence; each object is reported once. Nothing is cached.</returns>
    /// <remarks>
    /// ISO 32000-2 §14.3.2 (PDF 1.4), Tables 347 and 348, and PDF 2.0 Application Note 003. A metadata stream without <c>Type</c>
    /// <c>Metadata</c> and <c>Subtype</c> <c>XML</c> is still reported, with a <c>MetadataStreamInvalid</c> diagnostic.
    /// </remarks>
    public IEnumerable<PdfObjectMetadata> EnumerateObjectMetadata(bool deep = false) => AssociatedFileReader.EnumerateMetadata(this, deep);

    /// <summary>Enumerates the reference of every object the cross-reference information lists as in use, by object number.</summary>
    internal IEnumerable<CosReference> EnumerateObjectReferences()
    {
        foreach (KeyValuePair<int, XrefEntry> entry in _loader.CrossReference.Entries.OrderBy(entry => entry.Key))
        {
            switch (entry.Value.Kind)
            {
                case XrefEntryKind.InUse:
                    yield return new CosReference(entry.Key, entry.Value.Generation);
                    break;
                case XrefEntryKind.Compressed:
                    yield return new CosReference(entry.Key, 0);
                    break;
            }
        }
    }

    /// <summary>Returns a view over a file specification held by <paramref name="value"/>, resolving it first.</summary>
    /// <param name="value">A file specification string or dictionary, or a reference to one, of this document.</param>
    /// <returns>The view, or <see langword="null"/> when the value is neither a string nor a dictionary.</returns>
    /// <remarks>ISO 32000-2 §7.11. For file specifications the document model does not reach itself (an action's <c>F</c>, say).</remarks>
    public PdfFileSpecification? GetFileSpecification(CosObject? value) => PdfFileSpecification.Create(this, value);

    /// <summary>Returns the data of <paramref name="stream"/> decoded through the filters its <c>Filter</c> entry names.</summary>
    /// <param name="stream">A stream of this document.</param>
    /// <returns>The decoded data; for a stream without filters, its <see cref="CosStream.EncodedData"/> itself.</returns>
    /// <exception cref="DiagnosticException">In strict mode, for the first deviation found while decoding.</exception>
    /// <remarks>
    /// ISO 32000-2 §7.3.8.2 and §7.4. Filters come from the engine's options (<see cref="PdfOptions.UseFilter"/>). In lenient mode a
    /// filter that is unknown or not implemented yet leaves the data as decoded up to it, with a diagnostic; damaged data decodes as
    /// far as it can. Decodes on every call; nothing is cached.
    /// </remarks>
    public ReadOnlyMemory<byte> DecodeStream(CosStream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return _streams.Decode(stream);
    }

    /// <summary>Decodes the data of <paramref name="stream"/> through the filters its <c>Filter</c> entry names into <paramref name="output"/>.</summary>
    /// <param name="stream">A stream of this document.</param>
    /// <param name="output">Where to write the decoded data.</param>
    /// <exception cref="DiagnosticException">In strict mode, for the first deviation found while decoding.</exception>
    /// <remarks>ISO 32000-2 §7.3.8.2 and §7.4. As <see cref="DecodeStream(CosStream)"/>, into a caller-provided or pooled buffer.</remarks>
    public void DecodeStream(CosStream stream, IBufferWriter<byte> output)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(output);
        _streams.Decode(stream, output);
    }

    /// <summary>
    /// Replaces the data of <paramref name="stream"/> with <paramref name="data"/> encoded through the filters its <c>Filter</c>
    /// entry names, so that <see cref="DecodeStream(CosStream)"/> gives <paramref name="data"/> back.
    /// </summary>
    /// <param name="stream">A stream of this document, or a new one; set its <c>Filter</c> and <c>DecodeParms</c> entries first.</param>
    /// <param name="data">The decoded data.</param>
    /// <param name="compressionLevel">How much encoders that compress, such as <c>FlateDecode</c>'s, compress.</param>
    /// <exception cref="ArgumentException">
    /// <c>Filter</c> or <c>DecodeParms</c> is malformed, a filter's parameters cannot be honoured, or the data is not whole rows of
    /// the predictor the parameters name.
    /// </exception>
    /// <exception cref="NotSupportedException">A filter is <c>Crypt</c> or has no encoder (only image codecs and <c>LZWDecode</c> by default).</exception>
    /// <remarks>
    /// <para>
    /// ISO 32000-2 §7.3.8.2 and §7.4. Encoders come from the engine's options (<see cref="PdfOptions.UseStreamEncoder"/>): by
    /// default <c>FlateDecode</c>, <c>ASCIIHexDecode</c>, <c>ASCII85Decode</c> and <c>RunLengthDecode</c>. They run in the reverse of
    /// the entry's order (§7.4.1), and the predictor a <c>FlateDecode</c> or <c>LZWDecode</c> filter's parameters name
    /// (§7.4.4.4: TIFF 2, PNG 10 to 15) is applied before it. A stream without a <c>Filter</c> entry takes the data as it is.
    /// </para>
    /// <para>The stream's <see cref="CosStream.EncodedData"/> is replaced, which marks it changed; its dictionary is not changed.</para>
    /// <para>
    /// <c>FlateDecode</c> is PDF 1.2 (§7.4.4), <c>JBIG2Decode</c> PDF 1.4 (§7.4.7) and <c>JPXDecode</c> PDF 1.5 (§7.4.9; Table 6):
    /// once a stream is encoded with one of them, a save of a document of an earlier version raises the version, or refuses in strict
    /// mode.
    /// </para>
    /// </remarks>
    public void EncodeStream(CosStream stream, ReadOnlySpan<byte> data, System.IO.Compression.CompressionLevel compressionLevel = System.IO.Compression.CompressionLevel.Optimal)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var output = new ArrayBufferWriter<byte>(Math.Max(256, data.Length / 2));
        new StreamEncoder(StreamEncoders, Resolve).Encode(data, stream.Dictionary, output, compressionLevel);
        stream.EncodedData = output.WrittenSpan.ToArray();

        // §7.4.1, Table 6: FlateDecode is PDF 1.2, JBIG2Decode 1.4 and JPXDecode 1.5 (through an encoder the caller registers); a
        // later save raises an earlier document to them.
        CosObject filter = Resolve(stream.Dictionary.GetValueOrDefault(FilterNames.Filter));
        IEnumerable<CosObject> names = filter is CosArray filters ? filters : [filter];
        foreach (CosObject name in names)
        {
            if (Resolve(name) is CosName filterName && VersionedFeatures.Filter(filterName) is { } feature)
            {
                RequireFeature(feature);
            }
        }
    }

    /// <summary>Returns the font view over a font dictionary of this document.</summary>
    /// <param name="font">A font dictionary, or an indirect reference to one, such as an entry of a resource dictionary's <c>Font</c> subdictionary.</param>
    /// <returns>
    /// The view, of the type the dictionary's <c>Subtype</c> selects; <see langword="null"/> when <paramref name="font"/> is not a
    /// dictionary and does not refer to one. The same dictionary always gives the same view instance.
    /// </returns>
    /// <exception cref="DiagnosticException">In strict mode, when the dictionary's <c>Type</c> or <c>Subtype</c> is not a font's.</exception>
    /// <remarks>ISO 32000-2 §9.5, Table 108, and §7.8.3.</remarks>
    public PdfFont? GetFont(CosObject? font)
    {
        if (Resolve(font) is not CosDictionary dictionary)
        {
            return null;
        }

        if (_fonts.TryGetValue(dictionary, out PdfFont? existing))
        {
            return existing;
        }

        // Two threads may create a view each; the first one added is the one everybody gets.
        PdfFont created = PdfFont.Create(this, dictionary, font as CosReference);
        return _fonts.TryAdd(dictionary, created) || !_fonts.TryGetValue(dictionary, out PdfFont? winner) ? created : winner;
    }

    /// <summary>Returns the view of a function object of this document.</summary>
    /// <param name="function">A function dictionary or stream, or an indirect reference to one.</param>
    /// <returns>
    /// The view, shared by every caller asking for the same object; <see langword="null"/>, with a diagnostic, when
    /// <paramref name="function"/> is not a dictionary or stream with a <c>FunctionType</c> of 0, 2, 3 or 4. A function of a known
    /// type that cannot be used is returned with <see cref="PdfFunction.IsValid"/> <see langword="false"/>.
    /// </returns>
    /// <exception cref="DiagnosticException">In strict mode, for the first deviation found in the function.</exception>
    /// <remarks>
    /// ISO 32000-2 §7.10. The function is compiled once, here, and again only when an object it was compiled from changes. Deviations
    /// are recorded on <see cref="Diagnostics"/> against <paramref name="function"/> when it is a reference.
    /// </remarks>
    public PdfFunction? GetFunction(CosObject function)
    {
        ArgumentNullException.ThrowIfNull(function);
        return Functions.Get(function);
    }

    /// <inheritdoc/>
    /// <remarks>Also empties the document's render caches (<see cref="CacheStatistics"/>).</remarks>
    public void Dispose()
    {
        _source.Dispose();
        Caches.Clear();
    }

    /// <summary>
    /// Returns the parsed program of a font file stream, parsing it on first use with the engine's font program parsers:
    /// once per stream however many fonts and threads ask, again only after the stream changes.
    /// </summary>
    /// <param name="stream">The font file stream.</param>
    /// <param name="reference">The reference it was reached through, which its diagnostics carry.</param>
    /// <param name="source">The font descriptor entry it comes from.</param>
    /// <param name="isCidFont">Whether it belongs to a CIDFont.</param>
    /// <param name="font">The font asking, whose <c>BaseFont</c> picks the font of a font collection.</param>
    /// <returns>The program, or <see langword="null"/> when no parser reads it.</returns>
    /// <remarks>ISO 32000-2 §9.9.</remarks>
    internal FontProgram? GetFontProgram(CosStream stream, CosReference? reference, FontProgramSource source, bool isCidFont, PdfFont font) =>
        _fontPrograms.GetOrCreate(
            new FontFileKey(stream, stream.Version, stream.Dictionary.Version),
            DecodeStamp.Of(this, stream),
            (Document: this, Reference: reference, Source: source, IsCidFont: isCidFont, Font: font),
            static (key, state) => new Created<FontProgram?>(state.Document.ParseFontProgram(key.Stream, state.Reference, state.Source, state.IsCidFont, state.Font.FaceName)),
            static (_, _) => null);

    /// <summary>Gets the document's functions, compiled once each: the seam colour spaces, graphics states and shadings use.</summary>
    internal FunctionCache Functions { get; }

    /// <summary>Gets the document's colour spaces, default colour spaces and colour converters.</summary>
    internal ColorSpaceCache ColorSpaces { get; }

    /// <summary>Returns the colour space a colour space value describes.</summary>
    /// <param name="colorSpace">
    /// A family name (<c>/DeviceRGB</c>, <c>/Pattern</c>), a colour space array (<c>[/ICCBased 5 0 R]</c>), or a reference to one, such
    /// as an image's <c>ColorSpace</c> entry or a value of a resource dictionary's <c>ColorSpace</c> subdictionary.
    /// </param>
    /// <returns>
    /// The space, shared by every caller asking for the same object. A value that is not a colour space, or one that cannot be used
    /// (an unknown family, a space that refers to itself), reads as DeviceGray with a diagnostic.
    /// </returns>
    /// <exception cref="DiagnosticException">In strict mode, for the first deviation found in the space.</exception>
    /// <remarks>
    /// ISO 32000-2 §8.6.3, Table 61. A name other than a family name (a resource name such as <c>/CS0</c>) is not looked up here;
    /// content streams resolve those through <see cref="Content.ContentContext.GetColorSpace"/>. Deviations are recorded on
    /// <see cref="Diagnostics"/> once, when the space is first read.
    /// </remarks>
    public PdfColorSpace GetColorSpace(CosObject colorSpace)
    {
        ArgumentNullException.ThrowIfNull(colorSpace);
        return ColorSpaces.Get(colorSpace);
    }

    /// <summary>Returns the default colour spaces of a resource dictionary.</summary>
    /// <param name="resources">The resource dictionary, such as <see cref="PdfPage.Resources"/>; <see langword="null"/> for none.</param>
    /// <returns>The defaults; <see cref="PdfDefaultColorSpaces.None"/> when the dictionary has none.</returns>
    /// <remarks>
    /// ISO 32000-2 §8.6.5.6. Invalid defaults are ignored with a diagnostic. Read again after the dictionary's <c>ColorSpace</c>
    /// subdictionary changes or an object is added or removed (which can change what a reference in it resolves to, §7.3.10).
    /// </remarks>
    public PdfDefaultColorSpaces GetDefaultColorSpaces(CosDictionary? resources) => ColorSpaces.GetDefaults(resources);

    /// <summary>Returns the converter from <paramref name="source"/> to RGB with the relative colorimetric intent.</summary>
    /// <param name="source">The colour space.</param>
    /// <param name="defaults">The default colour spaces in effect where the colour is painted; <see langword="null"/> for none.</param>
    /// <returns>The converter, shared by every caller asking for the same source and defaults.</returns>
    /// <remarks>ISO 32000-2 §8.6, §10.3 and §10.4; see <see cref="PdfColorConverter"/>.</remarks>
    public PdfColorConverter GetColorConverter(PdfColorSpace source, PdfDefaultColorSpaces? defaults) =>
        GetColorConverter(source, default, defaults);

    /// <summary>Returns the converter from <paramref name="source"/> to RGB with the relative colorimetric intent and no default spaces.</summary>
    /// <param name="source">The colour space.</param>
    /// <returns>The converter, shared by every caller asking for the same source.</returns>
    /// <remarks>ISO 32000-2 §8.6, §10.3 and §10.4; see <see cref="PdfColorConverter"/>.</remarks>
    public PdfColorConverter GetColorConverter(PdfColorSpace source) => GetColorConverter(source, default, null);

    /// <summary>
    /// Returns whether this document's engine offers images to the platform image decoder named <paramref name="name"/>: registered
    /// with <see cref="PdfOptions.UsePlatformImageDecoder"/> and not turned off globally or by name.
    /// </summary>
    /// <param name="name">The decoder's <see cref="Images.IPlatformImageDecoder.Name"/>.</param>
    /// <returns>Whether the decoder is in use.</returns>
    /// <remarks>ISO 32000-2 §7.4.8. For a backend that hands images to the same platform itself (a browser's WebGL texture upload).</remarks>
    public bool UsesPlatformImageDecoder(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return Configuration?.PlatformImages?.Uses(name) == true;
    }

    /// <summary>Returns the converter from <paramref name="source"/> under <paramref name="conversion"/>, with no default spaces.</summary>
    /// <param name="source">The colour space.</param>
    /// <param name="conversion">The target model, rendering intent and device controls.</param>
    /// <returns>The converter, shared by every caller asking for the same source and conversion.</returns>
    /// <exception cref="DiagnosticException">In strict mode, for the first deviation found building it.</exception>
    /// <remarks>ISO 32000-2 §8.6, §10.3 and §10.4; see <see cref="PdfColorConverter"/>.</remarks>
    public PdfColorConverter GetColorConverter(PdfColorSpace source, ColorConversion conversion) => GetColorConverter(source, conversion, null);

    /// <summary>Returns the converter from <paramref name="source"/> under <paramref name="conversion"/>.</summary>
    /// <param name="source">The colour space.</param>
    /// <param name="conversion">The target model, rendering intent and device controls.</param>
    /// <param name="defaults">The default colour spaces in effect where the colour is painted; <see langword="null"/> for none.</param>
    /// <returns>The converter, shared by every caller asking for the same source, conversion and defaults.</returns>
    /// <exception cref="DiagnosticException">In strict mode, for the first deviation found building it.</exception>
    /// <remarks>ISO 32000-2 §8.6, §10.3 and §10.4; see <see cref="PdfColorConverter"/>.</remarks>
    public PdfColorConverter GetColorConverter(PdfColorSpace source, ColorConversion conversion, PdfDefaultColorSpaces? defaults)
    {
        ArgumentNullException.ThrowIfNull(source);
        return ColorSpaces.GetConverter(source, conversion, defaults ?? PdfDefaultColorSpaces.None);
    }

    private CosDictionary? ResolveTreeRoot(CosObject? root, DiagnosticCode code, string kind)
    {
        switch (Resolve(root))
        {
            case CosDictionary dictionary:
                return dictionary;
            case CosNull:
                return null;
            default:
                _diagnostics.Report(
                    code,
                    DiagnosticSeverity.Warning,
                    $"The root of a {kind} is not a dictionary; the tree is read as absent.",
                    objectReference: root as CosReference);
                return null;
        }
    }

    /// <summary>Builds the bytes of a new one-page document and opens them.</summary>
    /// <param name="configuration">The engine's configuration.</param>
    /// <returns>The document.</returns>
    /// <remarks>
    /// ISO 32000-2 §7.7.2, §7.7.3, Table 31: a catalog, a page tree root and one US Letter page whose <c>Resources</c> is the empty
    /// dictionary (no resources) and which has no <c>Contents</c> (an empty page). Written as PDF 2.0 with file identifiers.
    /// </remarks>
    internal static PdfDocument CreateNew(EngineConfiguration configuration)
    {
        PdfDocument document = Read(PdfSource.FromMemory(NewDocumentFile()), configuration);
        document._isNew = true;
        return document;
    }

    /// <summary>Writes the file <see cref="CreateNew"/> opens.</summary>
    private static byte[] NewDocumentFile()
    {
        var catalog = new CosReference(1, 0);
        var pages = new CosReference(2, 0);
        var page = new CosReference(3, 0);
        var mediaBox = new CosArray([new CosInteger(0), new CosInteger(0), new CosInteger(612), new CosInteger(792)]);
        WriterObject[] objects =
        [
            new(catalog, new CosDictionary { [KnownNames.Type] = KnownNames.Catalog, [KnownNames.Pages] = pages }, null),
            new(pages, new CosDictionary { [KnownNames.Type] = KnownNames.Pages, [KnownNames.Kids] = new CosArray([page]), [KnownNames.Count] = new CosInteger(1) }, null),
            new(page, new CosDictionary { [KnownNames.Type] = KnownNames.Page, [KnownNames.Parent] = pages, [KnownNames.MediaBox] = mediaBox, [KnownNames.Resources] = new CosDictionary() }, null),
        ];
        var writer = new FileWriter(
            source: null,
            new PdfVersion(2, 0),
            objects,
            new Dictionary<int, int>(),
            new CosDictionary { [KnownNames.Root] = catalog },
            firstIdentifier: null,
            PdfCrossReferenceLayout.Table,
            StreamEncoderRegistry.Default.Flate,
            System.IO.Compression.CompressionLevel.Optimal);
        using var bytes = new MemoryStream();
        foreach (ReadOnlyMemory<byte> chunk in writer.Write())
        {
            bytes.Write(chunk.Span);
        }

        return bytes.ToArray();
    }

    /// <summary>Plans a full save; throws for what cannot be saved before anything is written.</summary>
    /// <summary>Writes every chunk of <paramref name="writer"/>'s file to <paramref name="stream"/>.</summary>
    private static void WriteTo(FileWriter writer, Stream stream)
    {
        foreach (ReadOnlyMemory<byte> chunk in writer.Write())
        {
            stream.Write(chunk.Span);
        }
    }

    private static async Task WriteToAsync(FileWriter writer, Stream stream, CancellationToken cancellationToken)
    {
        foreach (ReadOnlyMemory<byte> chunk in writer.Write())
        {
            cancellationToken.ThrowIfCancellationRequested();
            await stream.WriteAsync(chunk, cancellationToken).ConfigureAwait(false);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The save's own failure is the one to report; a temporary file that cannot be removed is left behind.
        }
    }

    /// <summary>Records explicit save options whose PDF/A or PDF/UA conformance differs from <see cref="DefaultSaveOptions"/>.</summary>
    private void ReportOverriddenConformance(PdfSaveOptions options)
    {
        if (DefaultSaveOptions is not { } defaults || ReferenceEquals(options, defaults) || options is null)
        {
            return;
        }

        if (options.PdfAConformance != defaults.PdfAConformance || options.PdfUAConformance != defaults.PdfUAConformance)
        {
            _diagnostics.Report(
                SavingDiagnostics.ConformanceOverridden,
                DiagnosticSeverity.Information,
                $"The save's options (PDF/A {options.PdfAConformance}, PDF/UA {options.PdfUAConformance}) override the document's default save options (PDF/A {defaults.PdfAConformance}, PDF/UA {defaults.PdfUAConformance}).");
        }
    }

    /// <summary>
    /// Plans a save in two steps, so that a save refused changes nothing in the document. First every check that can
    /// refuse it, on the document as it is: what the document's edits leave broken (<see cref="ReportBeforeSave"/>), what the writer
    /// cannot write (encryption it refuses, in strict mode a deviation found loading the objects to write), a version later than the
    /// document's in strict mode, deprecated encryption, the rules of a PDF/A conformance level. Then what a save changes in
    /// the document: a page tree for recovered pages written, grown font subsets completed, the modification dated
    ///, the PDF/A output intent and identification, the catalog's extensions and version, and the file planned
    /// again when any of them changed something.
    /// </summary>
    /// <param name="options">The save's options.</param>
    /// <param name="changes">
    /// Where to record what the second step changes, so that it can be reverted (<see cref="CosChangeLog.Revert"/>): signing, whose
    /// save changes the document before the signer is asked. <see langword="null"/> for a save, which keeps its changes.
    /// </param>
    /// <exception cref="DiagnosticException">In strict mode, for the first deviation the save-time checks report.</exception>
    private FileWriter PlanSave(PdfSaveOptions options, CosChangeLog? changes = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        CheckImageOptimization(options);
        CheckLinearization(options);
        ReportBeforeSave();
        CheckDuplicateMerge(options);
        bool archival = CheckArchivalSave(options);
        PrintConformanceSave? printSave = options.PrintSave;
        bool print = printSave?.Check(this, options) ?? false;
        AccessibleSave accessible = CheckAccessibleSave(options);
        VersionedSave planned = CheckVersionedSave(options, archival, accessible, print);
        ReportDeprecatedEncryption(options);
        archival = archival && CheckArchivalVersion(options, planned);
        print = print && printSave!.CheckVersion(this, options, planned.Features);
        accessible = CheckAccessibleVersion(planned, accessible);
        string? staleClaim = null;
        if (options.PdfAConformance != PdfAConformance.None && !archival)
        {
            // Issue 1002 upstream: a claim the document already makes is not kept on a file saved without meeting the level asked for.
            staleClaim = DescribePdfAIdentification();
            ReportNotIdentified(options, staleClaim);
        }
        else if (options.PdfAConformance == PdfAConformance.None)
        {
            // Issue 1042 upstream: a claim the document already makes is written unchecked; say so rather than keep it silently.
            ReportPdfAClaimNotChecked();
        }

        if (printSave is not null && !print)
        {
            printSave.ReportNotIdentified(this, options);
        }

        ReportAccessibilityNotWritten(options, accessible);
        ReportInvoiceSave(options, archival);

        // What the save changes from here on is recorded, so a refusal after it (the plan made again over the changed document can
        // still refuse: an information dictionary the dating adds may take a number past the limit, issue 371 upstream) leaves the document
        // as it was. A caller that passes its own log reverts it itself.
        CosChangeLog log = changes ?? new CosChangeLog();
        KeepMetadataSaveState(log);
        try
        {
            using CosChangeLog.Recording recording = log.Record();
            FileWriter writer = ApplySaveChanges(options, planned, archival, accessible, print, staleClaim is not null);
            ReportDuplicateMerge(writer);
            return writer;
        }
        catch when (changes is null)
        {
            log.Revert();
            throw;
        }
    }

    /// <summary>
    /// The second half of <see cref="PlanSave"/>, once every check has passed: what the save changes in the document (font subsets,
    /// dates, the metadata layout, a PDF/A or PDF/UA save's additions), then the writer planned again over the changed document. With
    /// <c>removeStaleClaim</c>, a lenient PDF/A save that does not identify the file takes out the PDF/A identification the document
    /// already has.
    /// </summary>
    private FileWriter ApplySaveChanges(PdfSaveOptions options, VersionedSave planned, bool archival, AccessibleSave accessible, bool print, bool removeStaleClaim)
    {
        // Issue 258 upstream: pages recovered from the page objects of a file without a usable page tree are written under a page tree,
        // so the saved file has the pages the document reads.
        bool changed = Pages.WriteRecoveredPageTree();

        // Issue 625 upstream: images are resampled and re-encoded first, so that what the save adds after it (subsets, PDF/A output) sees
        // the images as written; the pass keeps colour spaces and adds no versioned feature.
        changed |= OptimizeImagesForSave(options);
        changed |= CompleteFontSubsets();
        changed |= DateModification(options);

        // Issues 291 upstream and #301: the metadata takes the layout and date form of the version the save writes, read before the
        // incremental update's catalog Version below changes it. A raise to 2.0 moves the deprecated Info entries to the XMP packet
        // (§14.3.3); it only moves metadata the document has, so it adds no versioned feature and the version decided stands. A
        // full save under a ceiling below 2.0 (PDF/A-2, PDF/UA-1, MaximumVersion, #687) lays a 2.0 document's metadata out for it.
        // PDF/A-1 is based on PDF 1.4, PDF/A-2 and -3 on 1.7: the part's base is the save's ceiling, as MaximumVersion is.
        PdfVersion? archivalCeiling = archival && options.PdfAConformance.Part() != 4 ? options.PdfAConformance.BaseVersion() : null;
        PdfVersion? ceiling = LowestCeiling(LowestCeiling(options.MaximumVersion, archivalCeiling), accessible.Conformance == PdfUAConformance.PdfUA1 ? PdfA2Version : null);
        ceiling = LowestCeiling(ceiling, print ? options.PdfXConformance.Ceiling() : null);
        PdfVersion written = !options.IncrementalUpdate && ceiling is { } latest && planned.Needed > latest ? latest : planned.Needed;
        changed |= LayOutMetadataFor(Version, written);

        // Issue 1002 upstream: a lenient PDF/A save that could not meet the level leaves no PDF/A claim, so the document's own pdfaid
        // identification goes, before the PDF/UA and PDF/X identifications below read the packet.
        if (removeStaleClaim)
        {
            changed |= RemovePdfAIdentification(written);
        }

        // Issue 671 upstream: the PDF/X output intent goes in before the PDF/A one, which then shares its profile.
        if (print)
        {
            options.PrintSave!.AddOutputIntent(this, options);
            changed = true;
        }

        // Issue 201 upstream: what a conformant PDF/A save adds, an output intent and the identified XMP packet, PDF 1.4 features the check
        // step already counted (VersionedFeatures.PdfAOutput); the file is written as PDF 1.7, PDF/A-2's base, as PDF 1.4 for
        // PDF/A-1, or as PDF 2.0 for PDF/A-4 (#203, VersionedFeatures.PdfA4Output).
        if (archival)
        {
            changed |= ApplyArchivalSave(options, accessible);
        }

        // Issues 204 upstream, #205: what a conformant PDF/UA or WTPDF save adds (identification, declarations, DisplayDocTitle, MarkInfo,
        // Tabs); PDF/UA-1 is also PDF 1.7 at most, PDF/UA-2 and WTPDF PDF 2.0 (VersionedFeatures.PdfUA2Output).
        if (accessible.Any)
        {
            changed |= ApplyAccessibleSave(archival, accessible);
        }

        // Issue 671 upstream: the PDF/X identification, once the PDF/A and PDF/UA packets are written.
        if (print)
        {
            changed |= options.PrintSave!.Identify(this, options, archival, written);
        }

        return ApplyVersionedSave(options, planned, changed, ceiling);
    }

    /// <summary>
    /// Reports encryption with RC4 or AES-128, new or kept, which ISO 32000-2 §7.6.2, Table 20 deprecates (V 1 to 4), as an
    /// <c>EncryptionDeprecated</c> warning, so strict mode refuses the save before anything is written or changed.
    /// </summary>
    private void ReportDeprecatedEncryption(PdfSaveOptions options)
    {
        string? deprecated = options.Encryption switch
        {
            { Algorithm: PdfEncryptionAlgorithm.Rc4 } => "RC4 (V 2)",
            { Algorithm: PdfEncryptionAlgorithm.Aes128 } => "AES-128 (V 4)",
            null when Security is { Version: < 5 } kept && !options.RemoveEncryption => string.Create(CultureInfo.InvariantCulture, $"the document's own encryption (V {kept.Version})"),
            _ => null,
        };
        if (deprecated is not null)
        {
            _diagnostics.Report(
                SecurityDiagnostics.EncryptionDeprecated,
                DiagnosticSeverity.Warning,
                $"The saved file is encrypted with {deprecated}, which is deprecated in PDF 2.0 (ISO 32000-2 §7.6.2, Table 20; RC4 offers little protection); AES-256 is the PDF 2.0 algorithm.");
        }
    }

    /// <summary>
    /// The save-time diagnostics channel: checks of what the document's edits leave broken, reported in
    /// <see cref="Diagnostics"/> before anything is planned or written, so strict mode throws with nothing written. Each check is
    /// recorded once however often the document is saved. Add later save-time checks here.
    /// </summary>
    private void ReportBeforeSave() => RemovedPageReport.Report(this, _diagnostics);

    /// <summary>
    /// Refuses <see cref="PdfSaveOptions.MergeDuplicateObjects"/> and <see cref="PdfSaveOptions.MergeFontSubsets"/> on an incremental
    /// update (§7.5.6), which cannot change earlier revisions.
    /// </summary>
    /// <exception cref="InvalidOperationException">The options ask for an incremental update and a merge.</exception>
    private static void CheckDuplicateMerge(PdfSaveOptions options)
    {
        if (options.IncrementalUpdate && options.MergeDuplicateObjects)
        {
            throw new InvalidOperationException(
                "An incremental update cannot merge duplicate objects: the objects earlier revisions hold stay as written (ISO 32000-2 §7.5.6). Save without IncrementalUpdate to merge them.");
        }

        if (options.IncrementalUpdate && options.MergeFontSubsets)
        {
            throw new InvalidOperationException(
                "An incremental update cannot merge font subsets: the objects earlier revisions hold stay as written (ISO 32000-2 §7.5.6). Save without IncrementalUpdate to merge them.");
        }
    }

    /// <summary>Records what the planned save merged: one <c>DuplicateObjectsMerged</c> diagnostic, when anything merged.</summary>
    private void ReportDuplicateMerge(FileWriter writer)
    {
        ReportFontSubsetMerge(writer);
        if (writer.Merged is not { Duplicates: > 0 } merged)
        {
            return;
        }

        _diagnostics.Report(
            SavingDiagnostics.DuplicateObjectsMerged,
            DiagnosticSeverity.Information,
            string.Create(CultureInfo.InvariantCulture, $"The save wrote {merged.Duplicates} duplicate object(s) once each, as references to identical objects it keeps, in {merged.Rounds} round(s), leaving out {merged.StreamBytes} bytes of stream data (ISO 32000-2 §7.3.10)."));
    }

    /// <summary>
    /// Records what the planned save merged of font subsets: one <c>FontSubsetsMerged</c> diagnostic when any set
    /// merged, and one <c>FontSubsetNotMerged</c> diagnostic for each font left alone that shares its name with another.
    /// </summary>
    private void ReportFontSubsetMerge(FileWriter writer)
    {
        if (writer.FontsMerged is not { } fonts)
        {
            return;
        }

        if (fonts.Sets > 0)
        {
            _diagnostics.Report(
                SavingDiagnostics.FontSubsetsMerged,
                DiagnosticSeverity.Information,
                string.Create(CultureInfo.InvariantCulture, $"The save merged {fonts.Aliases.Count + fonts.Sets} font subset(s) into {fonts.Sets} font(s), leaving out {fonts.Removed} object(s); their programs held {fonts.ProgramBytesBefore} bytes, the merged programs {fonts.ProgramBytesAfter} bytes before compression (ISO 32000-2 §9.9.2)."));
        }

        foreach (FontSubsetRefusal refusal in fonts.Refusals)
        {
            _diagnostics.Report(
                SavingDiagnostics.FontSubsetNotMerged,
                DiagnosticSeverity.Information,
                $"The font subset of {refusal.Name} is written as it is, not merged with the other subsets of that font: {refusal.Reason} (ISO 32000-2 §9.9.2).",
                objectReference: refusal.Font);
        }
    }

    /// <summary>
    /// Refuses a linearized incremental update, and records that an incremental update of a linearized file leaves it unlinearized:
    /// its parameter dictionary's <c>L</c> no longer matches the file length (Annex F, F.1, Table F.1, G.7).
    /// </summary>
    private void CheckLinearization(PdfSaveOptions options)
    {
        if (!options.IncrementalUpdate)
        {
            return;
        }

        if (options.Linearize)
        {
            throw new ArgumentException(
                "An incremental update cannot be linearized: appending to a file leaves it unlinearized (ISO 32000-2 F.1, G.7). Save without IncrementalUpdate to linearize.",
                nameof(options));
        }

        if (IsLinearized)
        {
            _diagnostics.Report(
                FileStructureDiagnostics.LinearizationDropped,
                DiagnosticSeverity.Information,
                "The incremental update leaves the linearized file unlinearized: its linearization dictionary's L entry no longer matches the file length (ISO 32000-2 F.1, G.7). Save with Linearize to linearize it again.",
                objectReference: Linearization!.Reference);
        }
    }

    /// <summary>
    /// After an incremental update's last byte is written, reads the document from the updated file (§7.5.6): the update's section
    /// leads the cross-reference information, its revision is added, and the objects it wrote are no longer dirty. A full save
    /// changes nothing: the document keeps reading the file it was opened from.
    /// </summary>
    private void Rebase(FileWriter writer) => Rebase(writer.Update);

    /// <summary>As <see cref="Rebase(FileWriter)"/>, for an update whose bytes were completed after writing (a signature, issue 193 upstream).</summary>
    private void Rebase(UpdateResult? update)
    {
        if (update is null)
        {
            return;
        }

        _isNew = false;
        AppendedSource source = AppendedSource.Append(_source, update.Bytes);
        _loader.Rebase(source, update.Section, update.ListsEverything, update.Objects);
        _source = source;
        var revision = new PdfRevision(update.ListsEverything ? 0 : Revisions.Count, source.Length, update.Section.Trailer);
        Revisions = update.ListsEverything ? [revision] : [.. Revisions, revision];
    }

    /// <summary>The open path shared by every entry point: header, cross-reference information, trailer, catalog.</summary>
    /// <param name="source">The file; owned by the document, disposed if opening fails.</param>
    /// <param name="configuration">The engine's configuration.</param>
    /// <param name="credentials">The credentials for an encrypted document; <see langword="null"/> for the configuration's.</param>
    /// <returns>The document.</returns>
    internal static PdfDocument Read(PdfSource source, EngineConfiguration configuration, PdfCredentials? credentials = null)
    {
        try
        {
            var diagnostics = new DiagnosticSink(configuration.ReadingMode == PdfReadingMode.Strict, configuration.DiagnosticObserver);
            FileHeader header = FileHeader.Locate(source, diagnostics);

            // Cross-reference streams are decoded before any object can be loaded; their Filter and DecodeParms are direct
            // (§7.5.8.2), so until the loader exists a reference resolves to null.
            ObjectLoader? loader = null;
            var streams = new StreamDecoder(
                configuration.Filters,
                configuration.MaxDecodedLength,
                diagnostics,
                value => loader is not null ? loader.Resolve(value) : value is null or CosReference ? CosNull.Instance : value)
            {
                MaxImagePixels = configuration.MaxImagePixels,
            };
            // Publication only: the scan is pure, and a scan of a remote file that misses must not be cached as failed.
            var scan = new Lazy<FileScan>(() => FileScan.Run(source), LazyThreadSafetyMode.PublicationOnly);
            CrossReference? firstPageFirst = source.IsLocal || diagnostics.IsStrict ? null : ReadFirstPageFirst(source, header, streams, diagnostics, scan);
            CrossReference? crossReference = firstPageFirst ?? CrossReferenceReader.Read(source, header, streams, diagnostics, scan);
            bool reconstructed = crossReference is null;
            crossReference ??= Reconstruct(source, header, scan.Value, streams, diagnostics, reportMissingTrailer: true);
            loader = new ObjectLoader(source, header, crossReference, diagnostics, new ObjectLoaderHooks(), streams) { Scan = scan, Logger = configuration.Logger };

            // Decryption is installed on the loader before the catalog loads (§7.6.2): the Encrypt dictionary loads undecrypted,
            // everything after it decrypted. A rebuilt loader gets it installed again.
            PdfCredentials? offered = credentials ?? configuration.Credentials;
            PdfSecurity? security = DocumentSecurity.Open(
                source, loader, streams, configuration.SecurityHandlers, offered, diagnostics, reportUnusable: reconstructed, out bool encryptUnusable);
            CosDictionary? catalog = encryptUnusable ? null : ReadCatalog(loader, diagnostics, reportUnusableRoot: reconstructed);
            if (catalog is null)
            {
                // §7.5.5: the trailer's Root shall lead to the catalog (and its Encrypt to the encryption dictionary). When it does
                // not, the cross-reference information is not trusted either: rebuild it by scanning, which also finds a catalog no
                // trailer names.
                diagnostics.Report(
                    encryptUnusable ? SecurityDiagnostics.EncryptDictionaryInvalid : FileStructureDiagnostics.RootMissing,
                    DiagnosticSeverity.Warning,
                    encryptUnusable
                        ? "The trailer's Encrypt entry does not resolve to the encryption dictionary; the cross-reference information is rebuilt by scanning the file."
                        : "The trailer has no Root entry that resolves to the catalog dictionary; the cross-reference information is rebuilt by scanning the file.");
                crossReference = Reconstruct(source, header, scan.Value, streams, diagnostics, reportMissingTrailer: false);
                loader = new ObjectLoader(source, header, crossReference, diagnostics, new ObjectLoaderHooks(), streams) { Scan = scan, Logger = configuration.Logger };
                streams.CryptFilter = IdentityCryptFilterHandler.Instance;
                security = DocumentSecurity.Open(
                    source, loader, streams, configuration.SecurityHandlers, offered, diagnostics, reportUnusable: true, out _);
                catalog = ReadCatalog(loader, diagnostics, reportUnusableRoot: true)!;
            }
            else if (!reconstructed && !loader.CrossReference.IsDeferred && !ListsPageTreeRoot(loader, catalog)
                && RebuildForPageTree(source, header, scan.Value, streams, diagnostics) is { } rebuilt)
            {
                // §7.7.2: Pages is required. A catalog whose Pages is absent or names an object the cross-reference information
                // does not list is a table that misses the page tree (or a catalog an update left behind): rebuild it by scanning
                // when the scan finds a catalog with a page tree, as pdf.js and poppler do. Otherwise the page tree reader
                // recovers the page objects the file holds.
                crossReference = rebuilt;
                loader = new ObjectLoader(source, header, crossReference, diagnostics, new ObjectLoaderHooks(), streams) { Scan = scan, Logger = configuration.Logger };
                streams.CryptFilter = IdentityCryptFilterHandler.Instance;
                security = DocumentSecurity.Open(
                    source, loader, streams, configuration.SecurityHandlers, offered, diagnostics, reportUnusable: true, out _);
                catalog = ReadCatalog(loader, diagnostics, reportUnusableRoot: true)!;
            }

            // A linearized file whose length is its L has one revision (F.3.4, G.7), ending with the file; its tail is not read for it.
            IReadOnlyList<PdfRevision> revisions = loader.CrossReference.IsDeferred
                ? [new PdfRevision(0, source.Length, loader.CrossReference.FirstPageSection!.Trailer)]
                : ReadRevisions(source, crossReference, diagnostics);
            if (security is not null)
            {
                DocumentSecurity.CheckExtensions(security, catalog, loader.Resolve, diagnostics);
            }

            PdfLinearization? linearization = LinearizationReader.Read(source, loader, streams, diagnostics);
            var document = new PdfDocument(source, diagnostics, loader, streams, catalog, revisions, linearization, security, configuration.FontProgramParsers, configuration.ColorManagement, configuration.FontResolvers)
            {
                StreamEncoders = configuration.StreamEncoders,
                TimeProvider = configuration.TimeProvider,
                Configuration = configuration,
                Caches = new DocumentCaches(configuration.CacheBudgets),
                MaxMeshVertices = configuration.MaxMeshVertices,
                StartedFromFirstPageSection = firstPageFirst is not null,
            };
            if (loader.CrossReference.IsDeferred && linearization is not null)
            {
                // Annex G, G.4: the hint tables place other pages' objects and the shared objects, and find the pages, so neither
                // the main cross-reference section nor the page tree is read for them.
                CrossReference deferred = loader.CrossReference;
                deferred.Locator = new HintObjectLocator(source, header.Offset, () => linearization.Hints);
                document.Pages.UseHints(new HintedPageList(
                    document,
                    source,
                    header.Offset,
                    linearization,
                    number => deferred.FirstPageSection!.Entries.TryGetValue(number, out XrefEntry entry) ? entry : null,
                    diagnostics));
            }

            document.DetectXfa();

            // Table 15: ID is "required in PDF 2.0 or if an Encrypt entry is present" (the latter is the security handler's
            // EncryptionIdMissing).
            if (security is null && document.Version >= Pdf20 && !loader.CrossReference.Trailer.ContainsKey(KnownNames.ID))
            {
                diagnostics.Report(
                    FileStructureDiagnostics.TrailerIdMissing,
                    DiagnosticSeverity.Warning,
                    "The document is PDF 2.0, whose trailer shall have an ID entry; it has none.");
            }

            return document;
        }
        catch (Exception exception) when (exception is not PdfRangeNotLoadedException)
        {
            // A miss is not a failure: a remote open runs again once the bytes are fetched, over the same source.
            source.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Starts the cross-reference information of a remote linearized file from its first-page section (Annex G, G.2: "reading the
    /// startxref line is not necessary"): the parameter dictionary is valid and its <c>L</c> is the file's length, the section after
    /// it reads cleanly, lists the dictionary, has no free entries and a trailer with <c>Root</c> and a forward <c>Prev</c> (F.3.4).
    /// The rest of the chain is read when first needed. Anything else reads the file from its end as usual.
    /// </summary>
    private static CrossReference? ReadFirstPageFirst(PdfSource source, FileHeader header, StreamDecoder streams, DiagnosticSink diagnostics, Lazy<FileScan> scan)
    {
        if (LinearizationReader.ReadParameters(source, header) is not { } parameters
            || CrossReferenceReader.ReadFirstPageSection(source, parameters.End, streams) is not { } firstPage
            || firstPage.Trailer.ContainsKey(KnownNames.XRefStm)
            || !firstPage.Trailer.ContainsKey(KnownNames.Root)
            || !firstPage.Trailer.TryGetValue(KnownNames.Prev, out CosObject? prev)
            || prev is not CosInteger { Value: var previous }
            || header.Offset + previous <= firstPage.Offset
            || !firstPage.Entries.TryGetValue(parameters.Reference.ObjectNumber, out XrefEntry dictionaryEntry)
            || dictionaryEntry.Kind != XrefEntryKind.InUse
            || firstPage.Entries.Values.Any(static entry => entry.Kind == XrefEntryKind.Free))
        {
            return null;
        }

        return CrossReference.Deferred(firstPage, () =>
        {
            CrossReference complete = CrossReferenceReader.ReadAfterFirstPage(source, header, firstPage, streams, diagnostics, scan);
            source.AddObjectBoundaries(ObjectBoundaries(complete.Sections, header.Offset));
            return complete;
        });
    }

    /// <summary>Describes each revision: its byte range and its own trailer (§7.5.6).</summary>
    private static PdfRevision[] ReadRevisions(PdfSource source, CrossReference crossReference, DiagnosticSink diagnostics)
    {
        long[] ends = RevisionReader.ReadEnds(source, crossReference, diagnostics);
        var revisions = new PdfRevision[ends.Length];
        for (int index = 0; index < ends.Length; index++)
        {
            revisions[index] = new PdfRevision(index, ends[index], crossReference.Revisions[index].Newest.Trailer);
        }

        return revisions;
    }

    /// <summary>
    /// Rebuilds the cross-reference information by scanning the file when it cannot be read or does not lead to the catalog (§7.5.4,
    /// §7.5.5; issue 41 upstream). Throws when the file holds no catalog at all.
    /// </summary>
    private static CrossReference Reconstruct(
        PdfSource source,
        FileHeader header,
        FileScan scan,
        StreamDecoder streams,
        DiagnosticSink diagnostics,
        bool reportMissingTrailer)
    {
        CrossReference? crossReference = CrossReferenceReconstructor.Reconstruct(source, header, scan, streams, diagnostics, reportMissingTrailer);
        if (crossReference is null)
        {
            diagnostics.Fail(
                FileStructureDiagnostics.CatalogNotFound,
                "The cross-reference information cannot be read, and scanning the file finds no catalog dictionary: the file cannot be read.");
        }

        return crossReference;
    }

    /// <summary>
    /// Whether the catalog's <c>Pages</c> entry (§7.7.2, Table 29) is a dictionary or a reference the cross-reference information
    /// lists in use. Decided without loading the page tree root, so opening a file still parses the catalog and nothing else; a
    /// listed root that does not load as a dictionary is the page tree reader's to recover.
    /// </summary>
    private static bool ListsPageTreeRoot(ObjectLoader loader, CosDictionary catalog) =>
        catalog.TryGetValue(KnownNames.Pages, out CosObject? pages)
        && pages switch
        {
            CosDictionary => true,
            CosReference reference => loader.CrossReference.TryGetEntry(reference.ObjectNumber, out XrefEntry entry) && entry.Kind != XrefEntryKind.Free,
            _ => false,
        };

    /// <summary>
    /// Rebuilds the cross-reference information by scanning, for a catalog whose <c>Pages</c> the file's own does not list (§7.7.2, §7.7.3),
    /// and keeps it only when the scan finds a catalog with a page tree; in strict mode, throws instead.
    /// </summary>
    /// <returns>The rebuilt cross-reference information, or <see langword="null"/> to keep the file's own.</returns>
    private static CrossReference? RebuildForPageTree(PdfSource source, FileHeader header, FileScan scan, StreamDecoder streams, DiagnosticSink diagnostics)
    {
        const string message = "The catalog has no Pages entry, or one naming an object the cross-reference information does not list; the cross-reference information is rebuilt by scanning the file, which finds a catalog with a page tree.";
        if (diagnostics.IsStrict)
        {
            diagnostics.Report(DocumentDiagnostics.PagesMissing, DiagnosticSeverity.Error, message);
        }

        // What the rebuild reports is kept only when its result is: a scan that finds no catalog with a page tree changes nothing.
        var attempt = new DiagnosticSink(strict: false);
        CrossReference? rebuilt = CrossReferenceReconstructor.Reconstruct(source, header, scan, streams, attempt, reportMissingTrailer: false);
        if (rebuilt is null)
        {
            return null;
        }

        diagnostics.Report(DocumentDiagnostics.PagesMissing, DiagnosticSeverity.Warning, message);
        foreach (Diagnostic diagnostic in attempt.Snapshot())
        {
            diagnostics.Report(diagnostic.Code, diagnostic.Severity, diagnostic.Message, diagnostic.Offset, diagnostic.ObjectReference);
        }

        return rebuilt;
    }

    /// <summary>Loads the catalog through the trailer's <c>Root</c> and checks its <c>Type</c> and <c>Version</c> (§7.7.2).</summary>
    /// <returns>The catalog, or <see langword="null"/> when <c>Root</c> does not resolve to a dictionary.</returns>
    private static CosDictionary? ReadCatalog(ObjectLoader loader, DiagnosticSink diagnostics, bool reportUnusableRoot)
    {
        CosDictionary trailer = loader.CrossReference.Trailer;
        trailer.TryGetValue(KnownNames.Root, out CosObject? root);
        if (root is CosDictionary)
        {
            diagnostics.Report(
                FileStructureDiagnostics.RootNotIndirect,
                DiagnosticSeverity.Warning,
                "The trailer's Root entry shall be an indirect reference; it is a direct dictionary.");
        }

        if (loader.Resolve(root) is not CosDictionary catalog)
        {
            if (reportUnusableRoot)
            {
                diagnostics.Fail(FileStructureDiagnostics.RootMissing, "The trailer has no Root entry that resolves to the catalog dictionary.");
            }

            return null;
        }

        if (!catalog.TryGetValue(KnownNames.Type, out CosObject? type) || !KnownNames.Catalog.Equals(type))
        {
            diagnostics.Report(
                DocumentDiagnostics.CatalogTypeInvalid,
                DiagnosticSeverity.Warning,
                "The catalog dictionary's Type entry shall be /Catalog.",
                objectReference: root as CosReference);
        }

        _ = ReadCatalogVersion(catalog, diagnostics, root as CosReference);
        return catalog;
    }

    /// <summary>Reads the catalog's <c>Version</c> entry; reports deviations when <paramref name="diagnostics"/> is given.</summary>
    private static PdfVersion? ReadCatalogVersion(CosDictionary catalog, DiagnosticSink? diagnostics, CosReference? catalogReference = null)
    {
        if (!catalog.TryGetValue(KnownNames.Version, out CosObject? entry))
        {
            return null;
        }

        if (entry is CosName name && PdfVersion.TryParse(name.Bytes, out PdfVersion version))
        {
            return version;
        }

        if (entry is CosNumber number && PdfVersion.TryFromNumber(number, out version))
        {
            diagnostics?.Report(
                DocumentDiagnostics.CatalogVersionNotName,
                DiagnosticSeverity.Warning,
                "The catalog's Version entry shall be a name such as /1.7; it is a number, read as that version.",
                objectReference: catalogReference);
            return version;
        }

        diagnostics?.Report(
            DocumentDiagnostics.CatalogVersionInvalid,
            DiagnosticSeverity.Warning,
            "The catalog's Version entry is not a version name such as /1.7; it is ignored.",
            objectReference: catalogReference);
        return null;
    }
}
