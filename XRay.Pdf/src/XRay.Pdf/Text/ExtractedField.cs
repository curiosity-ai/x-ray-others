using XRay.Pdf.Graphics;

namespace XRay.Pdf.Text;

/// <summary>A value a <see cref="LabelRule"/> or <see cref="RegionRule"/> found, or the absence of one.</summary>
/// <remarks>ISO 32000-2 §9.10. Positions are in default user space, as the words' (<see cref="TextWord.Quad"/>).</remarks>
/// <param name="Name">The rule's name.</param>
/// <param name="Value">The value's text, or <see langword="null"/> when the document has none for the rule.</param>
/// <param name="PageIndex">The zero-based page the value is on, or -1 when there is none.</param>
/// <param name="Bounds">The box around the value's words, or <see langword="null"/> when there is none.</param>
/// <param name="Confidence">
/// 1 when the value is the only candidate the rule found; 1 divided by the number of candidates when several were found (each is
/// reported, first in reading order first); 0 when there is none.
/// </param>
public sealed record ExtractedField(string Name, string? Value, int PageIndex, Quad? Bounds, double Confidence);
