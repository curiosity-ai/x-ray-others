using System.Diagnostics.CodeAnalysis;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Parsing;

/// <summary>
/// The one place a document's reader records deviations. Lenient: append and continue. Strict: append, then throw a
/// <see cref="DiagnosticException"/> for the first deviation of severity <see cref="DiagnosticSeverity.Warning"/> or
/// <see cref="DiagnosticSeverity.Error"/>; <see cref="DiagnosticSeverity.Information"/> never throws.
/// </summary>
/// <remarks>
/// <para>
/// Thread-safe: objects load lazily after open, possibly on several threads, and every load reports here. The
/// optional observer sees each recorded diagnostic before strict mode throws (issue 46 upstream logs through it).
/// </para>
/// <para>
/// Each repair is recorded once. <see cref="Report(string, DiagnosticSeverity, string, long?, CosReference?)"/> drops a diagnostic equal in code, offset and object to one already recorded
/// (the same object loaded on two threads, a lazy value computed twice, a structure validated before and after reconstruction).
/// <see cref="ReportOnce(string, DiagnosticSeverity, string, long?, CosReference?)"/> keeps only the first diagnostic of a code per object, whatever its offset: for deviations that can
/// repeat many times inside one object, such as an operator error in every line of a page's content. A dropped duplicate is not
/// observed and not added, but strict mode still throws it: the operation that met it failed again.
/// </para>
/// <para>
/// The key keeps the most severe diagnostic: a repeat of higher severity than the one recorded replaces it in place (and is
/// observed), so an <see cref="DiagnosticSeverity.Error"/> is never hidden behind an <see cref="DiagnosticSeverity.Information"/>
/// with the same code, such as a filter that one stream names as an unsupported standard filter and another as unknown.
/// </para>
/// </remarks>
internal sealed class DiagnosticSink(bool strict, Action<Diagnostic>? observer = null)
{
    private readonly Lock _gate = new();
    private readonly List<Diagnostic> _diagnostics = [];
    private readonly Dictionary<(string Code, long? Offset, CosReference? Reference), int> _recorded = [];
    private Dictionary<(string Code, CosReference? Reference), int>? _recordedPerObject;

    /// <summary>Gets a value indicating whether the first deviation throws.</summary>
    public bool IsStrict => strict;

    /// <summary>Records a deviation, unless an equal one is already recorded; in strict mode, throws it.</summary>
    /// <param name="code">The diagnostic code, from the catalog classes such as <see cref="FileStructureDiagnostics"/>.</param>
    /// <param name="severity">How much the repair may have changed the document.</param>
    /// <param name="message">What was wrong and what the reader did.</param>
    /// <param name="offset">The absolute byte offset in the file, when known.</param>
    /// <param name="objectReference">The object the deviation is in, when known.</param>
    /// <exception cref="DiagnosticException">The sink is strict and the severity is not <see cref="DiagnosticSeverity.Information"/>.</exception>
    public void Report(string code, DiagnosticSeverity severity, string message, long? offset = null, CosReference? objectReference = null) =>
        Report(new Diagnostic(code, severity, message, offset, objectReference));

    /// <summary>Records a deviation, unless an equal one is already recorded; in strict mode, throws it.</summary>
    /// <param name="code">The diagnostic code, from the catalog (<see cref="DiagnosticCatalog"/>).</param>
    /// <param name="severity">How much the repair may have changed the document.</param>
    /// <param name="message">What was wrong and what the reader did.</param>
    /// <param name="offset">The absolute byte offset in the file, when known.</param>
    /// <param name="objectReference">The object the deviation is in, when known.</param>
    /// <exception cref="DiagnosticException">The sink is strict and the severity is not <see cref="DiagnosticSeverity.Information"/>.</exception>
    public void Report(DiagnosticCode code, DiagnosticSeverity severity, string message, long? offset = null, CosReference? objectReference = null) =>
        Report(new Diagnostic(code, severity, message, offset, objectReference));

    /// <summary>Records a deviation made elsewhere, unless an equal one is already recorded; in strict mode, throws it.</summary>
    /// <param name="diagnostic">The diagnostic.</param>
    /// <exception cref="DiagnosticException">The sink is strict and the severity is not <see cref="DiagnosticSeverity.Information"/>.</exception>
    public void Report(Diagnostic diagnostic)
    {
        bool added;
        lock (_gate)
        {
            added = Record(diagnostic, perObject: false);
        }

        Publish(diagnostic, added);
    }

    /// <summary>
    /// Records a finding that is not a deviation of the file, such as a form script that is not recognized, unless an equal one is
    /// already recorded; never throws, in strict mode either.
    /// </summary>
    /// <param name="code">The diagnostic code, from the catalog (<see cref="DiagnosticCatalog"/>).</param>
    /// <param name="severity">How much the finding matters.</param>
    /// <param name="message">What was found and what was done.</param>
    /// <param name="objectReference">The object it is about, when known.</param>
    public void Note(DiagnosticCode code, DiagnosticSeverity severity, string message, CosReference? objectReference = null)
    {
        var diagnostic = new Diagnostic(code, severity, message, null, objectReference);
        bool added;
        lock (_gate)
        {
            added = Record(diagnostic, perObject: false);
        }

        if (added)
        {
            observer?.Invoke(diagnostic);
        }
    }

    /// <summary>
    /// Records a deviation unless one with the same code is already recorded for <paramref name="objectReference"/>; in strict mode,
    /// throws it. For deviations that repeat inside one object (one per code per object, or per page when the object is the page).
    /// </summary>
    /// <param name="code">The diagnostic code.</param>
    /// <param name="severity">How much the repair may have changed the document.</param>
    /// <param name="message">What was wrong and what the reader did.</param>
    /// <param name="offset">The absolute byte offset in the file, when known; not part of the key.</param>
    /// <param name="objectReference">The object the deviation is in, when known.</param>
    /// <exception cref="DiagnosticException">The sink is strict and the severity is not <see cref="DiagnosticSeverity.Information"/>.</exception>
    public void ReportOnce(string code, DiagnosticSeverity severity, string message, long? offset = null, CosReference? objectReference = null)
    {
        if (IsDroppedRepeat(code, severity, objectReference))
        {
            return;
        }

        ReportOnce(new Diagnostic(code, severity, message, offset, objectReference));
    }

    /// <summary>Records a deviation unless one with the same code is already recorded for <paramref name="objectReference"/>; see the string overload.</summary>
    /// <param name="code">The diagnostic code, from the catalog (<see cref="DiagnosticCatalog"/>).</param>
    /// <param name="severity">How much the repair may have changed the document.</param>
    /// <param name="message">What was wrong and what the reader did.</param>
    /// <param name="offset">The absolute byte offset in the file, when known; not part of the key.</param>
    /// <param name="objectReference">The object the deviation is in, when known.</param>
    /// <exception cref="DiagnosticException">The sink is strict and the severity is not <see cref="DiagnosticSeverity.Information"/>.</exception>
    public void ReportOnce(DiagnosticCode code, DiagnosticSeverity severity, string message, long? offset = null, CosReference? objectReference = null)
    {
        if (code is not null && IsDroppedRepeat(code.Name, severity, objectReference))
        {
            return;
        }

        ReportOnce(new Diagnostic(code!, severity, message, offset, objectReference));
    }

    /// <summary>
    /// Whether a <see cref="ReportOnce(string, DiagnosticSeverity, string, long?, CosReference?)"/> would be dropped without effect:
    /// the code is recorded for the object with the same or a higher severity, and the sink would not throw it. Checked before the
    /// diagnostic is built, so a deviation repeated per pixel or per glyph allocates nothing after the first.
    /// </summary>
    private bool IsDroppedRepeat(string code, DiagnosticSeverity severity, CosReference? objectReference)
    {
        if (strict && severity != DiagnosticSeverity.Information)
        {
            return false;
        }

        lock (_gate)
        {
            return _recordedPerObject is { } recorded
                && recorded.TryGetValue((code, objectReference), out int index)
                && severity <= _diagnostics[index].Severity;
        }
    }

    private void ReportOnce(Diagnostic diagnostic)
    {
        bool added;
        lock (_gate)
        {
            added = Record(diagnostic, perObject: true);
        }

        Publish(diagnostic, added);
    }


    /// <summary>Records a deviation the reader cannot repair, and throws it in either mode.</summary>
    /// <param name="code">The diagnostic code.</param>
    /// <param name="message">What was wrong.</param>
    /// <param name="offset">The absolute byte offset in the file, when known.</param>
    /// <exception cref="DiagnosticException">Always.</exception>
    [DoesNotReturn]
    public void Fail(string code, string message, long? offset = null) =>
        Fail(new Diagnostic(code, DiagnosticSeverity.Error, message, offset));

    /// <summary>Records a deviation the reader cannot repair, and throws it in either mode.</summary>
    /// <param name="code">The diagnostic code, from the catalog (<see cref="DiagnosticCatalog"/>).</param>
    /// <param name="message">What was wrong.</param>
    /// <param name="offset">The absolute byte offset in the file, when known.</param>
    /// <exception cref="DiagnosticException">Always.</exception>
    [DoesNotReturn]
    public void Fail(DiagnosticCode code, string message, long? offset = null) =>
        Fail(new Diagnostic(code, DiagnosticSeverity.Error, message, offset));

    [DoesNotReturn]
    private void Fail(Diagnostic diagnostic)
    {
        bool added;
        lock (_gate)
        {
            added = Record(diagnostic, perObject: false);
        }

        if (added)
        {
            observer?.Invoke(diagnostic);
        }

        throw new DiagnosticException(diagnostic);
    }


    /// <summary>Returns the diagnostics recorded so far, in the order they were reported.</summary>
    /// <returns>A snapshot; later reports do not change it.</returns>
    public Diagnostic[] Snapshot()
    {
        lock (_gate)
        {
            return [.. _diagnostics];
        }
    }

    /// <summary>
    /// Adds <paramref name="diagnostic"/> unless its key is recorded with the same or a higher severity; a higher severity replaces
    /// the recorded diagnostic in place. Called under the gate.
    /// </summary>
    /// <param name="diagnostic">The diagnostic.</param>
    /// <param name="perObject">Whether the code is also keyed per object whatever the offset (<see cref="ReportOnce(string, DiagnosticSeverity, string, long?, CosReference?)"/>).</param>
    /// <returns><see langword="true"/> when the diagnostic was added or replaced a less severe one.</returns>
    private bool Record(Diagnostic diagnostic, bool perObject)
    {
        var key = (diagnostic.Code, diagnostic.Offset, diagnostic.ObjectReference);
        int index = -1;
        if (perObject && (_recordedPerObject ??= []).TryGetValue((diagnostic.Code, diagnostic.ObjectReference), out int perObjectIndex))
        {
            index = perObjectIndex;
        }
        else if (_recorded.TryGetValue(key, out int keyIndex))
        {
            index = keyIndex;
        }

        if (index >= 0)
        {
            if (diagnostic.Severity <= _diagnostics[index].Severity)
            {
                return false;
            }

            _diagnostics[index] = diagnostic;
        }
        else
        {
            index = _diagnostics.Count;
            _diagnostics.Add(diagnostic);
        }

        _recorded[key] = index;
        if (perObject)
        {
            _recordedPerObject![(diagnostic.Code, diagnostic.ObjectReference)] = index;
        }

        return true;
    }

    private void Publish(Diagnostic diagnostic, bool added)
    {
        if (added)
        {
            observer?.Invoke(diagnostic);
        }

        if (strict && diagnostic.Severity != DiagnosticSeverity.Information)
        {
            throw new DiagnosticException(diagnostic);
        }
    }
}
