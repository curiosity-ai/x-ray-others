namespace XRay.Visio.Internal;

/// <summary>Builds the shapes of a page with their masters ([MS-VSDX] 2.2.5.4).</summary>
internal sealed class NodeBuilder(DrawingData data, ReadContext context)
{
    private readonly Stack<PageSheet> _open = new();
    private int _count;

    public List<ShapeNode> Build(PageSheet page)
    {
        _count = 0;
        _open.Clear();
        var result = new List<ShapeNode>();
        foreach (var shape in page.Shapes)
        {
            if (Build(page, null, shape, null, null, 1) is { } node)
            {
                result.Add(node);
            }
        }

        return result;
    }

    /// <param name="page">The page.</param>
    /// <param name="parent">The group the shape is in.</param>
    /// <param name="own">The shape's own sheet; null when the group takes the shape over from its master.</param>
    /// <param name="inherited">The sheet of the master for a shape without its own.</param>
    /// <param name="master">The master of the group, in which MasterShape is looked up.</param>
    /// <param name="depth">The depth of nesting.</param>
    private ShapeNode? Build(PageSheet page, ShapeNode? parent, ShapeSheet? own, ShapeSheet? inherited, PageSheet? master, int depth)
    {
        if (own is { IsDeleted: true } || inherited is { IsDeleted: true })
        {
            return null;
        }

        if (depth > ReadContext.MaxDepth || _count >= context.Options.MaxShapes)
        {
            context.Warn(depth > ReadContext.MaxDepth ? $"Groups nested deeper than {ReadContext.MaxDepth} levels were left out." : "A page has more shapes than VisioLoadOptions.MaxShapes; the rest were left out.");
            return null;
        }

        if ((++_count & 0xFF) == 0)
        {
            context.Token.ThrowIfCancellationRequested();
        }

        var levels = new List<ShapeSheet>(3);
        List<ShapeSheet>? masterShapes = null;
        string? masterName = null;
        var opened = 0;
        var first = own ?? inherited!;
        levels.Add(first);
        var current = first;
        var references = new List<PageSheet?>(3) { master };
        PageSheet? shapesMaster = null;
        for (var steps = 0; steps < 8; steps++)
        {
            ShapeSheet? next = null;
            if (current.Master is { } id)
            {
                if (!data.Masters.TryGetValue(id, out var found))
                {
                    context.Warn($"Master {id} is missing.");
                    break;
                }

                if (_open.Contains(found))
                {
                    context.Warn($"The master \"{found.Name ?? found.NameU}\" contains itself.");
                    break;
                }

                _open.Push(found);
                opened++;
                references[steps] = found;
                masterName ??= found.Name ?? found.NameU;
                if (current.MasterShape is { } inside)
                {
                    next = found.FindShape(inside);
                }
                else if (found.Shapes.Count(s => !s.IsDeleted) == 1)
                {
                    next = found.Shapes.First(s => !s.IsDeleted);
                }
                else
                {
                    masterShapes ??= found.Shapes;
                }
            }
            else if (steps == 0 && current.MasterShape is { } inside && master is not null)
            {
                next = master.FindShape(inside);
            }

            if (next is null || levels.Contains(next))
            {
                break;
            }

            levels.Add(next);
            references.Add(null);
            current = next;
        }

        var node = new ShapeNode(data, page, parent, levels, own is null) { MasterName = masterName };
        if (data.GroupsAreComplete)
        {
            masterShapes = [];
        }

        for (var i = 1; i < levels.Count && masterShapes is null; i++)
        {
            if (levels[i].Shapes.Count > 0)
            {
                masterShapes = levels[i].Shapes;
                shapesMaster = references[i];
            }
        }

        AddChildren(node, page, first.Shapes, masterShapes, own is null, references[0], shapesMaster, depth);
        for (; opened > 0; opened--)
        {
            _open.Pop();
        }

        return node;
    }

    /// <param name="node">The group.</param>
    /// <param name="page">The page.</param>
    /// <param name="own">The shapes in the group's first sheet.</param>
    /// <param name="masterShapes">The shapes in the sheet of its master.</param>
    /// <param name="inherited">The group itself comes from a master.</param>
    /// <param name="ownMaster">The master that the MasterShape of the first ones refers to.</param>
    /// <param name="shapesMaster">The same for the second ones.</param>
    /// <param name="depth">The depth of the group.</param>
    private void AddChildren(ShapeNode node, PageSheet page, List<ShapeSheet> own, List<ShapeSheet>? masterShapes, bool inherited, PageSheet? ownMaster, PageSheet? shapesMaster, int depth)
    {
        masterShapes ??= [];

        // The shapes of the master that the group does not mention keep their place in the order.
        var mentioned = new HashSet<int>();
        foreach (var child in own)
        {
            if (child.MasterShape is { } id)
            {
                mentioned.Add(id);
            }
        }

        var at = 0;
        foreach (var child in own)
        {
            if (child.MasterShape is { } id && masterShapes.FindIndex(s => s.Id == id) is >= 0 and var index)
            {
                AddMissing(index);
                at = Math.Max(at, index + 1);
            }

            Add(child, inherited, ownMaster);
        }

        AddMissing(masterShapes.Count);

        void AddMissing(int end)
        {
            for (; at < end; at++)
            {
                if (!mentioned.Contains(masterShapes[at].Id))
                {
                    Add(masterShapes[at], true, shapesMaster);
                }
            }
        }

        void Add(ShapeSheet shape, bool fromMaster, PageSheet? context)
        {
            if (Build(page, node, fromMaster ? null : shape, fromMaster ? shape : null, context, depth + 1) is { } built)
            {
                node.Children.Add(built);
            }
        }
    }
}
