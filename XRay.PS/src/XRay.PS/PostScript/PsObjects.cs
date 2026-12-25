// Ported from ps/objects.py, ps/errors.py and ps/stack.py.
//
// PostScript values are carried as plain CLR objects, the way the original carried Python
// objects: long (integer), double (real), bool, null, string (a dictionary key), and the
// classes below for names, strings, arrays, dictionaries and the rest. PsOps holds the
// helpers that give them the original's comparison, hashing and truthiness semantics.

using XRay.PS.Rendering;

namespace XRay.PS.PostScript;

/// <summary>A PostScript name; literal names are written with a leading slash.</summary>
public sealed record PsName(string Value, bool Literal = false)
{
    /// <summary>Where a dictionary had this name when it was last looked up (see <see cref="PsDict.TryGet"/>).</summary>
    internal int Slot;

    // By value: where the name was found says nothing about what it is.
    public bool Equals(PsName? other) => other is not null && Literal == other.Literal && Value == other.Value;

    public override int GetHashCode() => HashCode.Combine(Value, Literal);

    public override string ToString() => Literal ? "/" + Value : Value;
}

/// <summary>A reference to a built-in operator.</summary>
public sealed record PsOperator(string Name)
{
    /// <summary>What the name stood for in the registry that ran it last.</summary>
    internal OperatorBinding? Binding;

    public bool Equals(PsOperator? other) => other is not null && Name == other.Name;

    public override int GetHashCode() => Name.GetHashCode(StringComparison.Ordinal);

    public override string ToString() => "--" + Name + "--";
}

/// <summary>A PostScript string (bytes). Mutable in place, like the original.</summary>
/// <remarks>Deviation from the original, whose strings were independent byte arrays: an interval
/// (<see cref="Slice"/>) shares its characters with the string it was taken from, as the PLRM
/// specifies for <c>getinterval</c>, <c>search</c>, <c>readstring</c> and <c>cvs</c>. An array handed
/// out by <see cref="Value"/> is never changed afterwards: the next write copies first.</remarks>
public sealed class PsString
{
    private sealed class Box(byte[] data)
    {
        public byte[] Data = data;
        public bool HandedOut;
    }

    private Box _box;
    private int _offset;
    private int _length;

    public PsString(byte[] value, string? remainingFilter = null, Dictionary<string, object?>? filterParams = null)
    {
        _box = new Box(value) { HandedOut = true };
        _length = value.Length;
        RemainingFilter = remainingFilter;
        FilterParams = filterParams;
    }

    private PsString(PsString source, int offset, int length, bool executable)
    {
        _box = source._box;
        _offset = source._offset + offset;
        _length = length;
        Executable = executable;
        RemainingFilter = source.RemainingFilter;
        FilterParams = source.FilterParams;
    }

    /// <summary>The bytes. Setting an array of another length detaches the string from the
    /// strings it shared its characters with.</summary>
    public byte[] Value
    {
        get
        {
            if (_offset != 0 || _length != _box.Data.Length)
                return Span.ToArray();
            _box.HandedOut = true;
            return _box.Data;
        }
        set
        {
            if (value.Length == _length && (_offset != 0 || _length != _box.Data.Length))
            {
                value.CopyTo(Writable());
                return;
            }
            if (value.Length == _length)
            {
                _box.Data = value;
                _box.HandedOut = true;
                return;
            }
            _box = new Box(value) { HandedOut = true };
            _offset = 0;
            _length = value.Length;
        }
    }

    internal int Length => _length;

    /// <summary>The bytes, for reading only and not to be kept.</summary>
    internal ReadOnlySpan<byte> Span => _box.Data.AsSpan(_offset, _length);

    /// <summary>The bytes for writing in place.</summary>
    internal Span<byte> Writable()
    {
        if (_box.HandedOut)
        {
            _box.Data = (byte[])_box.Data.Clone();
            _box.HandedOut = false;
        }
        return _box.Data.AsSpan(_offset, _length);
    }

    /// <summary>The executable attribute (<c>cvx</c>).</summary>
    internal bool Executable { get; }

    /// <summary>An interval sharing this string's characters.</summary>
    internal PsString Slice(int offset, int length) => new(this, offset, length, Executable);

    internal PsString WithExecutable(bool executable) => executable == Executable ? this : new(this, 0, _length, executable);

    internal bool SameString(PsString other) => ReferenceEquals(_box, other._box) && _offset == other._offset && _length == other._length;

    /// <summary>A filter left undecoded when the string was read through a filter chain
    /// (DCTDecode or CCITTFaxDecode, which image consumers decode themselves).</summary>
    public string? RemainingFilter { get; }

    public Dictionary<string, object?>? FilterParams { get; }

    public static PsString FromText(string text) => new(Internal.Py.Latin1.GetBytes(text));

    public string Text => Internal.Py.Latin1String(Span);
}

/// <summary>A PostScript array (literal).</summary>
public sealed class PsArray(List<object?> items)
{
    public List<object?> Items { get; set; } = items;
}

/// <summary>An executable array (procedure).</summary>
public sealed class PsProcedure(List<object?> items)
{
    public List<object?> Items { get; set; } = items;
}

/// <summary>A PostScript dictionary, ordered by insertion like the original's Python dict.</summary>
public sealed class PsDict
{
    public PsDict() => Items = new OrderedDictionary<object, object?>(PsKeyComparer.Instance);

    public PsDict(OrderedDictionary<object, object?> items) => Items = items;

    public OrderedDictionary<object, object?> Items { get; }

    public static OrderedDictionary<object, object?> NewItems() => new(PsKeyComparer.Instance);

    public object? Get(object key) => Items.TryGetValue(key, out var v) ? v : null;

    /// <summary>Looks a name up, first where <paramref name="slot"/> says that it was the last time:
    /// a program looks the same few names up for every pixel, and hashing them took most of the time.
    /// The slot is only a hint, for the key there is compared.</summary>
    internal bool TryGet(string name, ref int slot, out object? value)
    {
        if (HasAt(slot, name, out value))
            return true;
        int index = Items.IndexOf(name);
        if (index < 0)
            return false;
        slot = index;
        value = Items.GetAt(index).Value;
        return true;
    }

    /// <summary>Defines a name, with the same hint.</summary>
    internal void Set(string name, ref int slot, object? value)
    {
        if (!HasAt(slot, name, out _))
        {
            int index = Items.IndexOf(name);
            if (index < 0)
            {
                slot = Items.Count;
                Items.Add(name, value);
                return;
            }
            slot = index;
        }
        Items.SetAt(slot, value);
    }

    private bool HasAt(int slot, string name, out object? value)
    {
        if ((uint)slot < (uint)Items.Count)
        {
            var entry = Items.GetAt(slot);
            if (entry.Key is string key && key == name)
            {
                value = entry.Value;
                return true;
            }
        }
        value = null;
        return false;
    }

    /// <summary>The capacity the program asked for (<c>dict</c>), which <c>maxlength</c> reports.</summary>
    internal int Capacity { get; init; }

    /// <summary>True for a dictionary in global VM, which <c>restore</c> leaves alone.</summary>
    internal bool Global { get; init; }

    /// <summary>The save level at which <c>restore</c> last took a copy of the entries.</summary>
    internal long SavedAt { get; set; }
}

/// <summary>A mark on the operand stack (<c>mark</c>, <c>[</c> or <c>&lt;&lt;</c>).</summary>
public sealed record PsMark(string Kind = "mark");

/// <summary>A <c>gstate</c> object.</summary>
public sealed record PsGState(GraphicsState State);

/// <summary>A file object: the program being executed (<c>currentfile</c>), a filter over it, over
/// a string or over a procedure, or a file with nothing behind it.</summary>
public sealed record PsFile(string? Name, string? Mode, IReadOnlyList<FilterSpec> Filters)
{
    public static readonly IReadOnlyList<FilterSpec> NoFilters = [];

    /// <summary>What reading the file reads; null for a file with nothing behind it.</summary>
    internal PsFileSource? Source { get; init; }

    /// <summary>The executable attribute (<c>cvx</c>).</summary>
    internal bool Executable { get; init; }
}

/// <summary>A filter name and its parameter dictionary.</summary>
public sealed record FilterSpec(string Name, Dictionary<string, object?>? Params);

/// <summary>A font identifier.</summary>
public sealed record PsFontId(object Id);

/// <summary>An instantiated pattern (the result of <c>makepattern</c>).</summary>
public sealed record PsPattern(string PatternId, Pattern Pattern);

/// <summary>Base class for PostScript errors (<c>typecheck</c>, <c>rangecheck</c>, ...).</summary>
public class PsError(string code, string message) : Exception($"{code}: {message}")
{
    public string Code { get; } = code;
    public string PsMessage { get; } = message;
}

public sealed class PsSyntaxError(string message = "syntax error") : PsError("syntaxerror", message);
public sealed class PsTypeError(string message = "type check") : PsError("typecheck", message);
public sealed class PsRangeError : PsError
{
    public PsRangeError(string message = "range check")
        : base("rangecheck", message)
    {
    }

    private PsRangeError(string code, string message)
        : base(code, message)
    {
    }

    /// <summary>The <c>stackunderflow</c> error.</summary>
    internal static PsRangeError Underflow(string message = "stack underflow") => new("stackunderflow", message);
}

public sealed class PsUndefinedError(string message = "undefined") : PsError("undefined", message);
public sealed class PsIOError(string message = "io error") : PsError("ioerror", message);
public sealed class PsLimitCheck(string message = "limit check") : PsError("limitcheck", message);
public sealed class PsInvalidAccess(string message = "invalid access") : PsError("invalidaccess", message);

/// <summary>Raised by <c>quit</c> to stop execution without an error.</summary>
public sealed class PsQuit : Exception
{
    public PsQuit()
        : base("quit")
    {
    }
}

/// <summary>A stack for interpreter execution (operand, dictionary and graphics state stacks).</summary>
public sealed class PsStack<T>
{
    public PsStack() => Items = [];

    public PsStack(IEnumerable<T> items) => Items = [.. items];

    /// <summary>The items, bottom first.</summary>
    public List<T> Items { get; }

    public int Count => Items.Count;

    public void Push(T item) => Items.Add(item);

    public T Pop()
    {
        if (Items.Count == 0)
            throw PsRangeError.Underflow();
        var item = Items[^1];
        Items.RemoveAt(Items.Count - 1);
        _popped[_popCount++ & (LogSize - 1)] = item;
        return item;
    }

    // The last items popped, so that the operands of an operator that fails can be put back
    // (PLRM 3.11: an error leaves the operand stack as it was before the operator).
    private const int LogSize = 32;
    private readonly T[] _popped = new T[LogSize];
    private long _popCount;

    /// <summary>A point <see cref="Rewind"/> can return to.</summary>
    internal (int Count, long Pops) Checkpoint() => (Items.Count, _popCount);

    /// <summary>Undoes the pops made since the checkpoint. Does nothing when the log no longer
    /// tells what the stack looked like (many pops, or pushes in between).</summary>
    internal void Rewind((int Count, long Pops) checkpoint)
    {
        long popped = _popCount - checkpoint.Pops;
        if (popped is <= 0 or > LogSize || Items.Count != checkpoint.Count - popped)
            return;
        for (long i = _popCount - 1; i >= checkpoint.Pops; i--)
            Items.Add(_popped[i & (LogSize - 1)]);
        _popCount = checkpoint.Pops;
    }

    public T Peek()
    {
        if (Items.Count == 0)
            throw PsRangeError.Underflow();
        return Items[^1];
    }

    public void Clear() => Items.Clear();

    public PsStack<T> Clone() => new(Items);

    public List<T> ToList() => [.. Items];
}
