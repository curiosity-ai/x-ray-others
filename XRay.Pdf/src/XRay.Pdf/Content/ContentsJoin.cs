using System.Globalization;
using XRay.Pdf.Diagnostics;
using XRay.Pdf.Objects;

namespace XRay.Pdf.Content;

/// <summary>
/// The join of a page's <c>Contents</c> array: its streams decoded and joined with a line feed after each (Table 31), held to the
/// decoded length limit. Shared by the content cache's <see cref="ContentResourceCache.JoinedContent"/> and by the readers that do
/// not run the content interpreter (form import, font embedding, the tagged content walk), which join without the cache so that
/// the writing paths do not reach it.
/// </summary>
/// <remarks>ISO 32000-2 §7.4, §7.8.2, Table 31.</remarks>
internal static class ContentsJoin
{
    /// <summary>
    /// The most bytes of one content stream, or of one page's streams together, that are run: a few megabytes of Flate data can stand
    /// for gigabytes of operators, and no real page comes near this.
    /// </summary>
    public const int MaxContentLength = 1 << 27;

    /// <summary>
    /// Joins the decoded data of <paramref name="elements"/>, the array's elements resolved, each stream followed by a line feed, and
    /// held to the one-stream limit (MaxDecodedLength, §7.4) and truncated there like a stream: each stream alone already is, but one
    /// stream named many times would otherwise join to that limit times the array's length.
    /// </summary>
    /// <param name="document">The document the elements belong to.</param>
    /// <param name="elements">The array's elements, resolved.</param>
    /// <param name="starts">Receives where each element starts in the joined data, or -1 when it adds nothing: it is not a stream, or the limit was reached before it.</param>
    /// <param name="truncation">Receives the message of the truncation at the limit, or <see langword="null"/> when nothing was left out.</param>
    /// <param name="cancellationToken">Cancels the decoding.</param>
    /// <returns>The joined data.</returns>
    public static byte[] Join(PdfDocument document, ReadOnlySpan<CosObject> elements, Span<int> starts, out string? truncation, CancellationToken cancellationToken)
    {
        int count = elements.Length;
        var decoded = new ReadOnlyMemory<byte>[count];
        int[] lengths = new int[count];
        int limit = (int)Math.Min(document.Streams.MaxDecodedLength, MaxContentLength);
        int total = 0;
        bool truncated = false;
        for (int index = 0; index < count; index++)
        {
            if (elements[index] is CosStream stream)
            {
                if (total == limit)
                {
                    truncated = true;
                    continue;
                }

                decoded[index] = document.Streams.Decode(stream, 0, cancellationToken, limit - total);
                int length = (int)Math.Min(decoded[index].Length + 1L, limit - total);
                truncated |= length <= decoded[index].Length;
                lengths[index] = length;
                total += length;
            }
        }

        truncation = truncated
            ? string.Create(CultureInfo.InvariantCulture, $"The page's Contents array decodes to more than the limit of {limit} bytes; it is truncated there.")
            : null;

        byte[] data = new byte[total];
        int position = 0;
        for (int index = 0; index < count; index++)
        {
            if (lengths[index] == 0)
            {
                starts[index] = -1;
                continue;
            }

            starts[index] = position;
            ReadOnlySpan<byte> part = decoded[index].Span;
            part = part[..Math.Min(part.Length, lengths[index])];
            part.CopyTo(data.AsSpan(position));
            position += part.Length;
            if (lengths[index] > part.Length)
            {
                data[position++] = (byte)'\n';
            }
        }

        return data;
    }

    /// <summary>Returns the message of an element of the array that is not a stream and is skipped.</summary>
    public static string NotAStream(int index) => $"Element {index} of the page's Contents array is not a stream; skipped.";

    /// <summary>
    /// Returns the content of a page's <c>Contents</c> array joined as a run of the page joins it, without the content cache, for a
    /// reader that does not run the content interpreter: the same data, held to the same limit, and the same diagnostic, the
    /// array's first problem (the truncation, else the first element that is not a stream) as <c>ContentStreamInvalid</c> against
    /// the array's first stream, or <paramref name="page"/> when that stream is a direct object.
    /// </summary>
    /// <param name="document">The document the page belongs to.</param>
    /// <param name="contents">The page's <c>Contents</c> array.</param>
    /// <param name="page">The page's reference, when it has one.</param>
    /// <param name="cancellationToken">Cancels the decoding.</param>
    public static ReadOnlyMemory<byte> Read(PdfDocument document, CosArray contents, CosReference? page, CancellationToken cancellationToken = default)
    {
        int count = contents.Count;
        var elements = new CosObject[count];
        for (int index = 0; index < count; index++)
        {
            elements[index] = document.Resolve(contents[index]);
        }

        int[] starts = new int[count];
        byte[] data = Join(document, elements, starts, out string? problem, cancellationToken);
        CosReference? first = null;
        bool streamSeen = false;
        for (int index = 0; index < count; index++)
        {
            if (starts[index] >= 0 && !streamSeen)
            {
                streamSeen = true;
                first = contents[index] as CosReference;
            }

            if (problem is null && elements[index] is not CosStream)
            {
                problem = NotAStream(index);
            }
        }

        if (problem is not null)
        {
            // ContentStreamInvalid, a warning (ContentIssues): named directly, so that this reader does not reach the code table of
            // every content issue.
            document.DiagnosticSink.ReportOnce(ContentDiagnostics.ContentStreamInvalid, DiagnosticSeverity.Warning, problem, offset: null, first ?? page);
        }

        return data;
    }
}
