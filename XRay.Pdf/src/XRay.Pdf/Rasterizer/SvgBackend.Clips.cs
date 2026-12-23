using System.Buffers;
using XRay.Pdf.Graphics;

namespace XRay.Pdf.Rendering;

/// <summary>Clipping paths in the SVG backend: one <c>&lt;clipPath&gt;</c> per distinct clip, chained to its parent.</summary>
public sealed partial class SvgBackend
{
    // The path data of every clip written, in one pooled arena, chained by hash: a new clip costs no object of its own.
    private readonly Dictionary<int, int> _clipHeads = [];
    private ClipEntry[] _clipEntries = new ClipEntry[16];
    private int _clipEntryCount;
    private char[] _clipText = [];
    private int _clipTextLength;

    /// <summary>
    /// Intersects the clip with the path data being captured in the writer: finds an equal clip already written (same parent, rule
    /// and data), or writes a new one; ends the capture.
    /// </summary>
    private void IntersectCapturedClip(FillRule rule)
    {
        ReadOnlySpan<char> data = _w.Captured;
        int hash = HashCode.Combine(string.GetHashCode(data, StringComparison.Ordinal), _clip, rule);
        if (_clipHeads.TryGetValue(hash, out int index))
        {
            for (; index >= 0; index = _clipEntries[index].Next)
            {
                ref readonly ClipEntry entry = ref _clipEntries[index];
                if (entry.Parent == _clip && entry.Rule == rule && data.SequenceEqual(_clipText.AsSpan(entry.Start, entry.Length)))
                {
                    _w.EndCapture(keep: false);
                    _clip = entry.Id;
                    return;
                }
            }
        }
        else
        {
            index = -1;
        }

        if (_clipTextLength + data.Length > _clipText.Length)
        {
            char[] larger = ArrayPool<char>.Shared.Rent(Math.Max(4096, Math.Max(_clipText.Length * 2, _clipTextLength + data.Length)));
            _clipText.AsSpan(0, _clipTextLength).CopyTo(larger);
            ReturnClipText();
            _clipText = larger;
        }

        int start = _clipTextLength;
        data.CopyTo(_clipText.AsSpan(start));
        _clipTextLength += data.Length;
        _w.EndCapture(keep: false);

        int id = DefineClip(_clipText.AsSpan(start, data.Length), rule);
        if (_clipEntryCount == _clipEntries.Length)
        {
            Array.Resize(ref _clipEntries, _clipEntryCount * 2);
        }

        _clipEntries[_clipEntryCount] = new ClipEntry(_clip, rule, start, data.Length, id, _clipHeads.TryGetValue(hash, out int head) ? head : index);
        _clipHeads[hash] = _clipEntryCount++;
        _clip = id;
    }

    /// <summary>Writes a <c>&lt;clipPath&gt;</c> that intersects the current clip with <paramref name="data"/>, and returns its id.</summary>
    /// <remarks>ISO 32000-2 §8.5.4: the clip is the intersection of every clipping path in force; a <c>clip-path</c> on a <c>&lt;clipPath&gt;</c> intersects it with another.</remarks>
    private int DefineClip(ReadOnlySpan<char> data, FillRule rule)
    {
        int id = NextId();
        _w.Write("<defs><clipPath id=\"c");
        _w.Write(id);
        _w.Write('"');
        if (_clip != 0)
        {
            _w.Write(" clip-path=\"url(#c");
            _w.Write(_clip);
            _w.Write(")\"");
        }

        _w.Write("><path d=\"");
        _w.Write(data);
        _w.Write('"');
        WriteFillRule(rule, "clip-rule");
        _w.Write("/></clipPath></defs>\n");
        return id;
    }

    /// <summary>Intersects the clip with a rectangle in SVG units.</summary>
    private void ClipToDeviceRectangle(double x0, double y0, double x1, double y1)
    {
        _clipBounds = _clipBounds.Intersect(new Bounds(x0, y0, x1, y1));
        _w.BeginCapture();
        _w.Write('M');
        _w.Write(x0, _p);
        _w.Write(' ');
        _w.Write(y0, _p);
        _w.Write('H');
        _w.Write(x1, _p);
        _w.Write('V');
        _w.Write(y1, _p);
        _w.Write('H');
        _w.Write(x0, _p);
        _w.Write('z');
        IntersectCapturedClip(FillRule.NonZero);
    }

    private void ReturnClipText()
    {
        if (_clipText.Length > 0)
        {
            ArrayPool<char>.Shared.Return(_clipText);
            _clipText = [];
        }
    }

    private readonly record struct ClipEntry(int Parent, FillRule Rule, int Start, int Length, int Id, int Next);
}
