using System.Text.RegularExpressions;

namespace XRay.Pdf.Text;

/// <summary>
/// A field whose value sits beside a label: the words to the label's right on the same line, or the line below it, such as the
/// number after "Invoice No." or the date under "Issued".
/// </summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §9.10 and §14.8.2.5. The label is found with text search (<see cref="TextQuery"/>): a literal label ignores case and
/// diacritics, and an end of it that is a letter or digit does not match inside a longer word ("Total" does not match in
/// "Subtotal", while "Total:" matches in "Total:12.50"); a regular expression runs as <see cref="TextQuery.FromRegex(Regex)"/> runs it. Every
/// match of the label in the document, in reading order, is a candidate.
/// </para>
/// <para>
/// <see cref="ValueDirection.Right"/> takes the words on the label's line (their baseline within half the label's height of the
/// label's) that start after the label and within <see cref="MaxDistance"/> of it, up to a gap wider than three of the label's
/// average character widths or a word of another label of the template. <see cref="ValueDirection.Below"/> takes, from the nearest
/// line below within <see cref="MaxDistance"/> that has one, the run of words (split at the same gaps) that overlaps the label
/// horizontally. Positions are compared in the page's display orientation, its <c>Rotate</c> applied (§7.7.3.3).
/// </para>
/// <para>
/// <see cref="ValuePattern"/>, when set, keeps the part of a candidate value that it matches and rejects a candidate it does not
/// match; the first candidate that passes wins.
/// </para>
/// </remarks>
public sealed class LabelRule : ExtractionRule
{
    private readonly double _maxDistance = 200;
    private readonly ValueDirection _direction;

    /// <summary>Creates a rule for a literal label.</summary>
    /// <param name="name">The field's name.</param>
    /// <param name="label">The label's text; case and diacritics are ignored, and it does not match inside a longer word.</param>
    /// <exception cref="ArgumentException"><paramref name="name"/> or <paramref name="label"/> is <see langword="null"/>, empty or white space.</exception>
    /// <remarks>ISO 32000-2 §9.10 and §14.8.2.6.2 (word breaks).</remarks>
    public LabelRule(string name, string label)
        : base(name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        Label = label;
        Query = new TextQuery(label);
        IsLiteral = true;
    }

    /// <summary>Creates a rule for a label given as a regular expression.</summary>
    /// <param name="name">The field's name.</param>
    /// <param name="label">The label's pattern, run with its own options (case is ignored only if it ignores case).</param>
    /// <exception cref="ArgumentException"><paramref name="name"/> is <see langword="null"/>, empty or white space, or <paramref name="label"/>'s pattern is empty.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="label"/> is <see langword="null"/>.</exception>
    /// <remarks>ISO 32000-2 §9.10.</remarks>
    public LabelRule(string name, Regex label)
        : base(name)
    {
        ArgumentNullException.ThrowIfNull(label);
        LabelPattern = label;
        Query = TextQuery.FromRegex(label);
    }

    /// <summary>Gets the literal label, or <see langword="null"/> when the label is a regular expression (<see cref="LabelPattern"/>).</summary>
    public string? Label { get; }

    /// <summary>Gets the label's regular expression, or <see langword="null"/> when the label is literal (<see cref="Label"/>).</summary>
    public Regex? LabelPattern { get; }

    /// <summary>Gets where the value is looked for. Default <see cref="ValueDirection.Right"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a <see cref="ValueDirection"/>.</exception>
    /// <remarks>ISO 32000-2 §7.7.3.3: in the page's display orientation.</remarks>
    public ValueDirection Direction
    {
        get => _direction;
        init
        {
            if (!Enum.IsDefined(value))
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "Not a value direction.");
            }

            _direction = value;
        }
    }

    /// <summary>Gets how far from the label, in points of default user space, a value may start. Default 200.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a finite number greater than zero.</exception>
    public double MaxDistance
    {
        get => _maxDistance;
        init
        {
            if (!double.IsFinite(value) || value <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, "The distance shall be a finite number greater than zero.");
            }

            _maxDistance = value;
        }
    }

    /// <summary>
    /// Gets a pattern the value shall match, such as a date or an amount, or <see langword="null"/> (the default) to take the value
    /// as found. The value is the part the pattern matches.
    /// </summary>
    public Regex? ValuePattern { get; init; }

    /// <summary>The label's query, built once: a template may be shared between threads.</summary>
    internal TextQuery Query { get; }

    /// <summary>Whether the label is literal, so its matches inside longer words are dropped.</summary>
    internal bool IsLiteral { get; }
}
