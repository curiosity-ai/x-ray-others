namespace XRay.Visio.Internal;

/// <summary>
/// A shape as a page shows it: its own sheet over that of its master over the style sheets ([MS-VSDX] 2.2.5.3 and 2.2.5.4).
/// </summary>
internal sealed class ShapeNode
{
    private static readonly HashSet<string> LineCells =
    [
        "LineWeight", "LineColor", "LineColorTrans", "LinePattern", "Rounding", "BeginArrow", "EndArrow", "BeginArrowSize", "EndArrowSize", "LineCap",
        "CompoundType", "LineGradientDir", "LineGradientAngle", "LineGradientEnabled", "QuickStyleLineColor", "QuickStyleLineMatrix",
    ];

    private static readonly HashSet<string> FillCells =
    [
        "FillForegnd", "FillForegndTrans", "FillBkgnd", "FillBkgndTrans", "FillPattern", "ShdwForegnd", "ShdwForegndTrans", "ShdwBkgnd", "ShdwBkgndTrans", "ShdwPattern",
        "ShapeShdwOffsetX", "ShapeShdwOffsetY", "ShapeShdwType", "ShapeShdwObliqueAngle", "ShapeShdwScaleFactor", "ShapeShdwBlur", "ShapeShdwShow",
        "FillGradientDir", "FillGradientAngle", "FillGradientEnabled", "RotateGradientWithShape", "QuickStyleFillColor", "QuickStyleFillMatrix",
        "QuickStyleShadowColor", "QuickStyleEffectsMatrix",
    ];

    private static readonly HashSet<string> TextCells =
    [
        "LeftMargin", "RightMargin", "TopMargin", "BottomMargin", "VerticalAlign", "TextBkgnd", "TextBkgndTrans", "DefaultTabStop", "TextDirection",
        "QuickStyleFontColor", "QuickStyleFontMatrix",
    ];

    private readonly DrawingData _data;
    private readonly bool _resized;
    private ThemeValues? _theme;

    public ShapeNode(DrawingData data, PageSheet page, ShapeNode? parent, List<ShapeSheet> levels, bool isInherited)
    {
        _data = data;
        Page = page;
        Parent = parent;
        Levels = levels;
        IsInherited = isInherited;
        if (levels.Count > 1)
        {
            _resized = Differs("Width") || Differs("Height");
        }

        // A line without a width is as long as the way from its begin to its end.
        Width = Math.Abs(Limit(Get("Width") is null && Is1D
            ? Math.Sqrt(Math.Pow(Number("EndX", 0) - Number("BeginX", 0), 2) + Math.Pow(Number("EndY", 0) - Number("BeginY", 0), 2))
            : Number("Width", 0)));
        Height = Math.Abs(Limit(Number("Height", 0)));

        bool Differs(string name) =>
            levels[0].Cells.TryGetValue(name, out var own) && levels[1].Cells.TryGetValue(name, out var master) && Math.Abs(own.Number - master.Number) > 1e-6;
    }

    public PageSheet Page { get; }

    public ShapeNode? Parent { get; }

    /// <summary>The sheets to look in, the shape's own first.</summary>
    public List<ShapeSheet> Levels { get; }

    /// <summary>The shape is not in the file under the page: its group takes it over from the master.</summary>
    public bool IsInherited { get; }

    public List<ShapeNode> Children { get; } = [];

    public string? MasterName { get; init; }

    public double Width { get; }

    public double Height { get; }

    public int Id => Levels[0].Id;

    public string? Name => First(l => l.Name) ?? First(l => l.NameU);

    public string Type => First(l => l.Type) ?? "Shape";

    public bool IsGroup => Type == "Group" || Children.Count > 0;

    /// <summary>A shape with a begin and an end point.</summary>
    /// <remarks>Asked without the theme, which itself asks this first.</remarks>
    public bool Is1D => Raw("BeginX", out _) is not null || Raw("EndX", out _) is not null;

    public ThemeValues Theme => _theme ??= new ThemeValues(_data, this);

    public DrawingData Data => _data;

    /// <summary>A coordinate that cannot be real would only overflow what is computed from it.</summary>
    public static double Limit(double value) => double.IsNaN(value) ? 0 : Math.Clamp(value, -1e7, 1e7);

    public T? First<T>(Func<ShapeSheet, T?> get)
        where T : class
    {
        foreach (var level in Levels)
        {
            if (get(level) is { } value)
            {
                return value;
            }
        }

        return null;
    }

    public static StyleKind KindOf(string cell) =>
        LineCells.Contains(cell) ? StyleKind.Line : FillCells.Contains(cell) ? StyleKind.Fill : TextCells.Contains(cell) ? StyleKind.Text : StyleKind.None;

    /// <summary>The cell in effect, or null when neither the shape, its master nor a style sheet has it.</summary>
    public Cell? Get(string name)
    {
        var cell = Raw(name, out var level);
        if (cell is { IsThemed: true })
        {
            return Theme.Evaluate(name) ?? Root(name);
        }

        return cell is not null && level > 0 && _resized && cell.Formula is not null && Evaluate(cell) is { } value ? new Cell(value) : cell;
    }

    /// <summary>As <see cref="Get(string)"/>, without asking the theme.</summary>
    public Cell? Raw(string name, out int levelFound)
    {
        var kind = KindOf(name);
        for (var i = 0; i < Levels.Count; i++)
        {
            if (Levels[i].Cells.TryGetValue(name, out var cell) && !cell.IsEmpty)
            {
                levelFound = i;
                return cell;
            }

            if (OverridesStyle(i, kind))
            {
                break;
            }
        }

        levelFound = -1;
        return FromStyles(kind, sheet => sheet.Cells.TryGetValue(name, out var cell) && !cell.IsEmpty ? cell : null);
    }

    public double Number(string name, double fallback) => Get(name) is { } cell && !double.IsNaN(cell.Number) ? cell.Number : fallback;

    public int Integer(string name, int fallback)
    {
        var number = Number(name, fallback);
        return number is >= int.MinValue and <= int.MaxValue ? (int)number : fallback;
    }

    public bool Flag(string name, bool fallback = false) => Number(name, fallback ? 1 : 0) != 0;

    /// <summary>The colour of a cell: "#rrggbb" or an index of the colour table.</summary>
    public Rgba? Colour(string name) => Colour(Get(name));

    public Rgba? Colour(Cell? cell)
    {
        if (cell is null || cell.Text.Length == 0)
        {
            return null;
        }

        return cell.Text[0] == '#'
            ? Rgba.ParseHex(cell.Text)
            : double.IsNaN(cell.Number) || cell.Number is < 0 or > 1e6 ? null : Rgba.FromIndex((int)cell.Number, _data.Colours);
    }

    /// <summary>A cell of a row that style sheets may hold too: Character, Paragraph or Tabs.</summary>
    public Cell? Get(string section, int row, string name)
    {
        Cell? found = null;
        for (var i = 0; i < Levels.Count && found is null; i++)
        {
            if (Levels[i].Find(section) is { IsDeleted: false } rows)
            {
                // The first row formats text whose own row is gone.
                found = Cell(rows, row, name) ?? (i == 0 && !HasRow(rows, row) ? Cell(rows, 0, name) : null);
            }

            if (OverridesStyle(i, StyleKind.Text))
            {
                break;
            }
        }

        found ??= FromStyles(StyleKind.Text, sheet => sheet.Find(section) is { } rows ? Cell(rows, 0, name) : null);
        if (found is { IsThemed: true })
        {
            return Theme.Evaluate(name) ?? (_data.Styles.GetValueOrDefault(0)?.Find(section) is { } root ? Cell(root, 0, name) : null);
        }

        return found;
    }

    /// <summary>The first cell that holds a value, following the styles of a kind and then the root style sheet.</summary>
    public T? FromStyles<T>(StyleKind kind, Func<Sheet, T?> get)
        where T : class
    {
        int? id = null;
        foreach (var level in Levels)
        {
            if ((id = level.Style(kind == StyleKind.None ? StyleKind.Line : kind)) is not null)
            {
                break;
            }
        }

        for (var steps = 0; steps < 32 && id is { } current && _data.Styles.TryGetValue(current, out var sheet); steps++)
        {
            if (get(sheet) is { } value)
            {
                return value;
            }

            var next = sheet.Style(kind == StyleKind.None ? StyleKind.Line : kind);
            if (next == current)
            {
                break;
            }

            id = next;
        }

        return _data.Styles.TryGetValue(0, out var root) ? get(root) : null;
    }

    public Cell? Root(string name) => _data.Styles.TryGetValue(0, out var root) && root.Cells.TryGetValue(name, out var cell) && !cell.IsThemed ? cell : null;

    /// <summary>The rows of a section with those of the master, by name or index, without the deleted ones.</summary>
    public List<MergedRow> Rows(string section, int index = 0)
    {
        List<MergedRow>? result = null;
        for (var i = Levels.Count - 1; i >= 0; i--)
        {
            if (Levels[i].Find(section, index) is not { } own)
            {
                continue;
            }

            if (own.IsDeleted)
            {
                result = null;
                continue;
            }

            if (own.IsComplete)
            {
                // The rows of the master only fill in cells that these lack, such as the points of a curve.
                var master = new Dictionary<int, MergedRow>();
                foreach (var row in result ?? [])
                {
                    master.TryAdd(row.Index, row);
                }

                result = new List<MergedRow>(own.Rows.Count);
                foreach (var row in own.Rows)
                {
                    result.Add(new MergedRow(this, row, master.TryGetValue(row.Index, out var below) && below.Type == row.Type ? below : null, i));
                }

                continue;
            }

            if (result is null)
            {
                result = new List<MergedRow>(own.Rows.Count);
                foreach (var row in own.Rows)
                {
                    if (!row.IsDeleted)
                    {
                        result.Add(new MergedRow(this, row, null, i));
                    }
                }

                continue;
            }

            Merge(result, own, i);
        }

        return result ?? [];
    }

    private void Merge(List<MergedRow> rows, Section own, int level)
    {
        var byKey = new Dictionary<object, int>();
        for (var i = 0; i < rows.Count; i++)
        {
            byKey.TryAdd(rows[i].Key, i);
        }

        var deleted = new HashSet<int>();
        var added = false;
        foreach (var row in own.Rows)
        {
            if (byKey.TryGetValue(MergedRow.KeyOf(row), out var at))
            {
                if (row.IsDeleted)
                {
                    deleted.Add(at);
                }
                else
                {
                    rows[at] = new MergedRow(this, row, rows[at], level);
                }
            }
            else if (!row.IsDeleted)
            {
                rows.Add(new MergedRow(this, row, null, level));
                added = true;
            }
        }

        if (deleted.Count > 0)
        {
            var kept = new List<MergedRow>(rows.Count);
            for (var i = 0; i < rows.Count; i++)
            {
                if (!deleted.Contains(i))
                {
                    kept.Add(rows[i]);
                }
            }

            rows.Clear();
            rows.AddRange(kept);
        }

        if (added && rows.TrueForAll(r => r.Name is null))
        {
            var sorted = rows.OrderBy(r => r.Index).ToList();
            rows.Clear();
            rows.AddRange(sorted);
        }
    }

    /// <summary>The number of every Geometry section, in order.</summary>
    public List<int> GeometrySections()
    {
        var found = new SortedSet<int>();
        var deleted = new HashSet<int>();
        foreach (var level in Levels)
        {
            foreach (var section in level.Sections)
            {
                if (section.Name == "Geometry" && !deleted.Contains(section.Index))
                {
                    (section.IsDeleted && !found.Contains(section.Index) ? deleted : (ISet<int>)found).Add(section.Index);
                }
            }

            if (level.Sections.Exists(s => s is { Name: "Geometry", IsComplete: true }))
            {
                break;
            }
        }

        return [.. found];
    }

    /// <summary>A cell of a section itself, such as NoFill.</summary>
    public Cell? SectionCell(string section, int index, string name)
    {
        foreach (var level in Levels)
        {
            if (level.Find(section, index)?.Cells.GetValueOrDefault(name) is { IsEmpty: false } cell)
            {
                return cell;
            }
        }

        return null;
    }

    /// <summary>
    /// The value of a cell taken over from a master of another size. Visio writes such cells again with the new value; other programs leave
    /// them out, and then the formula says what the value would be.
    /// </summary>
    public double? Evaluate(Cell cell) => _resized && cell.Formula is { } formula ? Formula.Evaluate(formula, name => name switch
    {
        "Width" => Width,
        "Height" => Height,
        _ => null,
    }) : null;

    private static Cell? Cell(Section section, int row, string name)
    {
        // Rows are few and nearly always in order.
        if ((uint)row < (uint)section.Rows.Count && section.Rows[row].Index == row)
        {
            return Usable(section.Rows[row]);
        }

        foreach (var candidate in section.Rows)
        {
            if (candidate.Index == row)
            {
                return Usable(candidate);
            }
        }

        return null;

        Cell? Usable(Row found) => !found.IsDeleted && found[name] is { IsEmpty: false } cell ? cell : null;
    }

    private static bool HasRow(Section section, int row) => ((uint)row < (uint)section.Rows.Count && section.Rows[row].Index == row) || section.Rows.Exists(r => r.Index == row);

    /// <summary>A shape given another style than its master's shows that style, not the master's cells.</summary>
    private bool OverridesStyle(int level, StyleKind kind) =>
        kind != StyleKind.None && level + 1 < Levels.Count && Levels[level].Style(kind) is { } own && Levels[level + 1].Style(kind) is { } master && own != master;
}

/// <summary>A row over the same row of the master.</summary>
internal sealed class MergedRow(ShapeNode owner, Row row, MergedRow? below, int level)
{
    public object Key { get; } = KeyOf(row);

    public int Index => row.Index;

    public string? Name => row.Name;

    public string? Type => row.Type ?? below?.Type;

    public Cell? this[string name] => row[name] is { } cell ? (cell.IsEmpty ? null : cell) : below?[name];

    public static object KeyOf(Row row) => row.Name is { } name ? name : row.Index;

    /// <summary>A cell's number, 0 when it has none.</summary>
    public double Number(string name) => ShapeNode.Limit(Unlimited(name));

    /// <summary>As <see cref="Number"/>, without the range of a coordinate.</summary>
    public double Unlimited(string name)
    {
        if (row[name] is { } cell && !cell.IsEmpty)
        {
            var value = level > 0 && cell.Formula is not null ? owner.Evaluate(cell) ?? cell.Number : cell.Number;
            return double.IsNaN(value) ? 0 : value;
        }

        return below?.Unlimited(name) ?? 0;
    }

    public string Text(string name) => this[name]?.Text ?? "";
}
