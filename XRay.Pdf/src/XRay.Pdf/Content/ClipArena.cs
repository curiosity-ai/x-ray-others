using System.Buffers;
using XRay.Pdf.Graphics;

namespace XRay.Pdf.Content;

/// <summary>
/// The clip nodes of a top-level run and of every nested run inside it. A graphics state refers to its clip by a handle, so
/// <c>q</c> and <c>Q</c> save and restore clips by copying an integer; nodes are never removed during the run.
/// </summary>
/// <remarks>ISO 32000-2 §8.5.4: each node intersects its parent with a region; handle 0 is the run's initial clipping path.</remarks>
internal sealed class ClipArena
{
    private Node[] _nodes = ArrayPool<Node>.Shared.Rent(16);
    private PathVerb[] _verbs = ArrayPool<PathVerb>.Shared.Rent(64);
    private PathPoint[] _points = ArrayPool<PathPoint>.Shared.Rent(128);
    private TextClipGlyph[] _glyphs = [];
    private int _nodeCount;
    private int _glyphCount;
    private int _verbCount;
    private int _pointCount;

    // Outgrown buffers, returned to the pool by Reset: a ClipView's spans stay valid until the run ends, nested runs included,
    // while nested runs keep adding nodes.
    private readonly List<Node[]> _outgrownNodes = [];
    private readonly List<PathVerb[]> _outgrownVerbs = [];
    private readonly List<PathPoint[]> _outgrownPoints = [];

    /// <summary>Gets how many text clip glyphs the run's nodes hold (<see cref="ContentInterpreter.MaxTextClipGlyphs"/>).</summary>
    /// <remarks>ISO 32000-2 §9.3.6.</remarks>
    public int GlyphCount => _glyphCount;

    /// <summary>Forgets every node, at the end of a top-level run, and gives oversized buffers back to the pool.</summary>
    public void Reset()
    {
        _nodeCount = 0;
        _verbCount = 0;
        _pointCount = 0;
        _glyphs.AsSpan(0, _glyphCount).Clear();
        _glyphCount = 0;
        if (_glyphs.Length > 1 << 16)
        {
            // A cached interpreter keeps the arena: a run that clipped to tens of thousands of glyphs does not hold their buffer (up
            // to ContentInterpreter.MaxTextClipGlyphs, 29 MB) for the next run.
            _glyphs = [];
        }

        ReturnOutgrown(_outgrownNodes);
        ReturnOutgrown(_outgrownVerbs);
        ReturnOutgrown(_outgrownPoints);
        if (_points.Length > 1 << 16)
        {
            ArrayPool<Node>.Shared.Return(_nodes);
            ArrayPool<PathVerb>.Shared.Return(_verbs);
            ArrayPool<PathPoint>.Shared.Return(_points);
            _nodes = ArrayPool<Node>.Shared.Rent(16);
            _verbs = ArrayPool<PathVerb>.Shared.Rent(64);
            _points = ArrayPool<PathPoint>.Shared.Rent(128);
        }
    }

    /// <summary>Adds a node intersecting <paramref name="parent"/> with a copy of <paramref name="path"/>; returns its handle.</summary>
    public int Add(int parent, ClipKind kind, FillRule rule, PathView path, Matrix ctm)
    {
        if (_nodeCount == _nodes.Length)
        {
            Grow(ref _nodes, _nodeCount, _nodeCount + 1, _outgrownNodes);
        }

        if (_verbCount + path.Verbs.Length > _verbs.Length)
        {
            Grow(ref _verbs, _verbCount, _verbCount + path.Verbs.Length, _outgrownVerbs);
        }

        if (_pointCount + path.Points.Length > _points.Length)
        {
            Grow(ref _points, _pointCount, _pointCount + path.Points.Length, _outgrownPoints);
        }

        path.Verbs.CopyTo(_verbs.AsSpan(_verbCount));
        path.Points.CopyTo(_points.AsSpan(_pointCount));
        _nodes[_nodeCount++] = new Node(parent, kind, rule, _verbCount, path.Verbs.Length, _pointCount, path.Points.Length, ctm, 0, 0);
        _verbCount += path.Verbs.Length;
        _pointCount += path.Points.Length;
        return _nodeCount;
    }

    /// <summary>Adds a text clip node intersecting <paramref name="parent"/> with the outlines of a copy of <paramref name="glyphs"/>; returns its handle.</summary>
    public int AddText(int parent, ReadOnlySpan<TextClipGlyph> glyphs, Matrix ctm)
    {
        if (_nodeCount == _nodes.Length)
        {
            Grow(ref _nodes, _nodeCount, _nodeCount + 1, _outgrownNodes);
        }

        if (_glyphCount + glyphs.Length > _glyphs.Length)
        {
            var larger = new TextClipGlyph[Math.Max(_glyphCount + glyphs.Length, Math.Max(16, _glyphs.Length * 2))];
            _glyphs.AsSpan(0, _glyphCount).CopyTo(larger);
            _glyphs = larger;
        }

        glyphs.CopyTo(_glyphs.AsSpan(_glyphCount));
        _nodes[_nodeCount++] = new Node(parent, ClipKind.Text, FillRule.NonZero, 0, 0, 0, 0, ctm, _glyphCount, glyphs.Length);
        _glyphCount += glyphs.Length;
        return _nodeCount;
    }

    /// <summary>Returns the node a handle refers to; handle 0, and any handle not issued in this run, is the initial clip.</summary>
    public ClipView Get(int handle)
    {
        if (handle <= 0 || handle > _nodeCount)
        {
            return new ClipView { Kind = ClipKind.Initial, Ctm = Matrix.Identity };
        }

        ref readonly Node node = ref _nodes[handle - 1];
        return new ClipView
        {
            Handle = handle,
            ParentHandle = node.Parent,
            Kind = node.Kind,
            Rule = node.Rule,
            Path = new PathView(_verbs.AsSpan(node.VerbStart, node.VerbCount), _points.AsSpan(node.PointStart, node.PointCount)),
            Ctm = node.Ctm,
            Glyphs = _glyphs.AsSpan(node.GlyphStart, node.GlyphCount),
        };
    }

    private static void Grow<T>(ref T[] array, int used, int minimum, List<T[]> outgrown)
    {
        T[] larger = ArrayPool<T>.Shared.Rent(Math.Max(minimum, array.Length * 2));
        array.AsSpan(0, used).CopyTo(larger);
        outgrown.Add(array);
        array = larger;
    }

    private static void ReturnOutgrown<T>(List<T[]> outgrown)
    {
        foreach (T[] array in outgrown)
        {
            ArrayPool<T>.Shared.Return(array);
        }

        outgrown.Clear();
    }

    private readonly record struct Node(int Parent, ClipKind Kind, FillRule Rule, int VerbStart, int VerbCount, int PointStart, int PointCount, Matrix Ctm, int GlyphStart, int GlyphCount);
}
