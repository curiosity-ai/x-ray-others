// Ported from ps/base_ops.py: stack, math, dictionary, string and control operators.
//
// Deviation from the original. It followed Python where the PostScript manual says otherwise:
// arithmetic always yielded reals, `exit` was only caught by `loop`, `0 copy` duplicated the
// whole stack, `mod` took the sign of the divisor, `atan` answered -180 to 180, arrays and
// dictionaries were equal when their elements were, strings could not be ordered, and host errors
// (division by zero, ...) were not caught by `stopped`. Programs rely on each of these, so the
// operators here follow the PLRM (chapter 8).

using System.Numerics;
using System.Text;
using XRay.PS.Internal;

namespace XRay.PS.PostScript;

/// <summary>Registers the core stack, math, dictionary and control operators.</summary>
public static class BaseOperators
{
    public static void Register(OperatorRegistry registry)
    {
        var interpreter = new PsInterpreter(registry);
        registry.Register("pop", ctx => ctx.OperandStack.Pop(), 1);
        registry.Register("dup", ctx => ctx.OperandStack.Push(ctx.OperandStack.Peek()), 1);
        registry.Register("exch", OpExch, 2);
        registry.Register("clear", ctx => ctx.OperandStack.Clear());
        registry.Register("copy", OpCopy, 1);
        registry.Register("roll", OpRoll, 2);
        registry.Register("index", OpIndex, 1);
        registry.Register("count", ctx => ctx.OperandStack.Push((long)ctx.OperandStack.Count));

        registry.Register("add", ctx => Arithmetic(ctx, (a, b) => a + b, (a, b) => a + b), 2);
        registry.Register("sub", ctx => Arithmetic(ctx, (a, b) => a - b, (a, b) => a - b), 2);
        registry.Register("mul", ctx => Arithmetic(ctx, (a, b) => a * b, (a, b) => a * b), 2);
        registry.Register("div", ctx => BinaryNumber(ctx, Py.Div), 2);
        registry.Register("idiv", OpIdiv, 2);
        registry.Register("mod", OpMod, 2);
        registry.Register("neg", ctx => RoundTo(ctx, d => -d, l => -l), 1);
        registry.Register("abs", ctx => RoundTo(ctx, Math.Abs, Math.Abs), 1);
        registry.Register("sqrt", ctx => ctx.OperandStack.Push(Py.Sqrt(PopNumber(ctx))), 1);
        registry.Register("sin", ctx => ctx.OperandStack.Push(Sine(PopNumber(ctx))), 1);
        registry.Register("cos", ctx => ctx.OperandStack.Push(Sine(PopNumber(ctx) + 90.0)), 1);
        registry.Register("atan", OpAtan, 2);

        registry.Register("eq", ctx => { var b = ctx.OperandStack.Pop(); var a = ctx.OperandStack.Pop(); ctx.OperandStack.Push(PsEquals(a, b)); }, 2);
        registry.Register("ne", ctx => { var b = ctx.OperandStack.Pop(); var a = ctx.OperandStack.Pop(); ctx.OperandStack.Push(!PsEquals(a, b)); }, 2);
        registry.Register("lt", ctx => BinaryCompare(ctx, "<"), 2);
        registry.Register("gt", ctx => BinaryCompare(ctx, ">"), 2);
        registry.Register("le", ctx => BinaryCompare(ctx, "<="), 2);
        registry.Register("ge", ctx => BinaryCompare(ctx, ">="), 2);
        registry.Register("and", ctx => BitOp(ctx, "and"), 2);
        registry.Register("or", ctx => BitOp(ctx, "or"), 2);
        registry.Register("not", OpNot, 1);
        registry.Register("bitshift", OpBitshift, 2);

        registry.Register("array", OpArray, 1);
        registry.Register("packedarray", OpPackedArray, 1);
        registry.Register("matrix", ctx => ctx.OperandStack.Push(new PsArray([1.0, 0.0, 0.0, 1.0, 0.0, 0.0])));
        registry.Register("string", OpString, 1);
        registry.Register("readstring", ctx => OpReadString(ctx, false), 2);
        registry.Register("readhexstring", ctx => OpReadString(ctx, true), 2);
        registry.Register("token", ctx => OpToken(ctx, interpreter), 1);
        registry.Register("status", ctx => ctx.OperandStack.Push(ctx.OperandStack.Pop() is PsFile { Source: { Closed: false } }), 1);
        registry.Register("flushfile", OpFlushFile, 1);
        registry.Register("closefile", ctx => (ctx.OperandStack.Pop() as PsFile)?.Source?.Close(), 1);
        registry.Register("currentfile", ctx => ctx.OperandStack.Push(new PsFile("currentfile", null, PsFile.NoFilters) { Source = ctx.CurrentSource }));
        registry.Register("filter", ctx => OpFilter(ctx, interpreter), 2);
        registry.Register("eexec", ctx => OpEexec(ctx, interpreter), 1);
        registry.Register("length", OpLength, 1);
        registry.Register("get", ctx => OpGet(ctx, registry), 2);
        registry.Register("put", OpPut, 3);
        registry.Register("getinterval", OpGetInterval, 3);
        registry.Register("putinterval", OpPutInterval, 3);
        registry.Register("aload", OpAload, 1);
        registry.Register("astore", OpAstore, 1);

        registry.Register("dict", ctx =>
        {
            long capacity = PopInt(ctx);
            if (capacity < 0)
                throw new PsRangeError("dict size must be non-negative");
            ctx.OperandStack.Push(NewDict(ctx, (int)Math.Min(capacity, int.MaxValue)));
        }, 1);
        registry.Register("<<", ctx => ctx.OperandStack.Push(new PsMark("dictmark")));
        registry.Register(">>", OpDictClose);
        registry.Register("begin", OpBegin, 1);
        registry.Register("end", OpEnd);
        registry.Register("def", OpDef, 2);
        registry.Register("undef", OpUndef, 2);
        registry.Register("load", ctx => OpLoad(ctx, registry), 1);
        registry.Register("currentdict", ctx => ctx.OperandStack.Push(ctx.DictionaryStack.Peek()));
        registry.Register("countdictstack", ctx => ctx.OperandStack.Push((long)ctx.DictionaryStack.Count));
        registry.Register("known", ctx => OpKnown(ctx, registry), 2);

        registry.Register("exec", ctx => OpExec(ctx, interpreter), 1);
        registry.Register("if", ctx => OpIf(ctx, interpreter), 2);
        registry.Register("ifelse", ctx => OpIfElse(ctx, interpreter), 3);
        registry.Register("repeat", ctx => OpRepeat(ctx, interpreter), 2);
        registry.Register("for", ctx => OpFor(ctx, interpreter), 4);
        registry.Register("forall", ctx => OpForall(ctx, interpreter), 2);
        registry.Register("loop", ctx => OpLoop(ctx, interpreter), 1);
        registry.Register("exit", ctx => ctx.ExitPending = true);
        registry.Register("bind", ctx => OpBind(ctx, registry), 1);

        registry.Register("mark", ctx => ctx.OperandStack.Push(new PsMark()));
        registry.Register("[", ctx => ctx.OperandStack.Push(new PsMark()));
        registry.Register("]", OpCloseMarkArray);
        registry.Register("cleartomark", OpClearToMark);
        registry.Register("counttomark", OpCountToMark);
        registry.Register("cvs", OpCvs, 2);
        registry.Register("print", ctx => ctx.OperandStack.Pop(), 1);
        registry.Register("=", ctx => ctx.OperandStack.Pop(), 1);
        registry.Register("==", ctx => ctx.OperandStack.Pop(), 1);
        registry.Register("flush", _ => { });
        registry.Register("cvi", OpCvi, 1);
        registry.Register("cvr", OpCvr, 1);
        registry.Register("cvn", OpCvn, 1);
        registry.Register("cvx", OpCvx, 1);
        registry.Register("xcheck", OpXcheck, 1);
        registry.Register("stopped", ctx => OpStopped(ctx, interpreter), 1);
        registry.Register("execform", ctx => OpExecForm(ctx, interpreter), 1);
        registry.Register("where", ctx => OpWhere(ctx, registry), 1);
        registry.Register("type", OpType, 1);
        registry.Register("round", ctx => RoundTo(ctx, d => Math.Floor(d + 0.5)), 1);
        registry.Register("floor", ctx => RoundTo(ctx, Math.Floor), 1);
        registry.Register("ceiling", ctx => RoundTo(ctx, Math.Ceiling), 1);
        registry.Register("truncate", ctx => RoundTo(ctx, Math.Truncate), 1);
        registry.Register("cvlit", OpCvlit, 1);
        registry.Register("readonly", ctx => ctx.OperandStack.Push(ctx.OperandStack.Pop()), 1);
        registry.Register("findresource", ctx => OpFindResource(ctx, interpreter), 2);
        registry.Register("defineresource", OpDefineResource, 3);
        registry.Register("resourcestatus", OpResourceStatus, 2);
        registry.Register("resourceforall", ctx => OpResourceForall(ctx, interpreter), 4);
        registry.Register("currentpagedevice", ctx => ctx.OperandStack.Push(GraphicsOperators.PageDevice(ctx)));
        registry.Register("setuserparams", OpSetUserParams, 1);
        registry.Register("currentglobal", ctx => ctx.OperandStack.Push(PsOps.Truthy(ctx.Systemdict.Get("__currentglobal__"))));
        registry.Register("setglobal", ctx => ctx.Systemdict.Items["__currentglobal__"] = PsOps.Truthy(ctx.OperandStack.Pop()), 1);
        registry.Register("currentpacking", ctx => ctx.OperandStack.Push(PsOps.Truthy(ctx.Systemdict.Get("__currentpacking__"))));
        registry.Register("setpacking", ctx => ctx.Systemdict.Items["__currentpacking__"] = PsOps.Truthy(ctx.OperandStack.Pop()), 1);
        registry.Register("quit", _ => throw new PsQuit());
    }

    private static void OpExch(PsExecutionContext ctx)
    {
        var b = ctx.OperandStack.Pop();
        var a = ctx.OperandStack.Pop();
        ctx.OperandStack.Push(b);
        ctx.OperandStack.Push(a);
    }

    private static void OpCopy(PsExecutionContext ctx)
    {
        var value = ctx.OperandStack.Pop();
        if (PsOps.IsNumeric(value))
        {
            long count = CoerceInt(value);
            if (count < 0)
                throw new PsRangeError("copy count must be non-negative");
            var items = ctx.OperandStack.Items;
            if (count > items.Count)
                throw PsRangeError.Underflow();
            int start = items.Count - (int)count;
            items.AddRange(items.GetRange(start, items.Count - start));
            return;
        }
        var destination = value;
        var source = ctx.OperandStack.Pop();
        switch (source)
        {
            case PsArray sa when destination is PsArray da:
                if (da.Items.Count < sa.Items.Count)
                    throw new PsRangeError("copy rangecheck");
                var snapshot = sa.Items.ToList();
                ctx.Touch(da.Items);
                for (int i = 0; i < snapshot.Count; i++)
                    SharedIntervals.Write(da.Items, i, snapshot[i]);
                ctx.OperandStack.Push(da);
                return;
            case PsProcedure sp when destination is PsProcedure dp:
                if (dp.Items.Count < sp.Items.Count)
                    throw new PsRangeError("copy rangecheck");
                var procSnapshot = sp.Items.ToList();
                ctx.Touch(dp.Items);
                for (int i = 0; i < procSnapshot.Count; i++)
                    SharedIntervals.Write(dp.Items, i, procSnapshot[i]);
                ctx.OperandStack.Push(dp);
                return;
            // Deviation from the original, which required the same kind on both sides: an array
            // and a procedure (an executable array) copy into each other like arrays.
            case PsArray or PsProcedure when destination is PsArray or PsProcedure:
            {
                var from = source is PsArray fa ? fa.Items : ((PsProcedure)source).Items;
                var into = destination is PsArray ta ? ta.Items : ((PsProcedure)destination!).Items;
                if (into.Count < from.Count)
                    throw new PsRangeError("copy rangecheck");
                var copied = from.ToList();
                ctx.Touch(into);
                for (int i = 0; i < copied.Count; i++)
                    SharedIntervals.Write(into, i, copied[i]);
                ctx.OperandStack.Push(destination);
                return;
            }
            case PsString ss when destination is PsString ds:
                if (ds.Length < ss.Length)
                    throw new PsRangeError("copy rangecheck");
                ss.Span.ToArray().CopyTo(ds.Writable());
                // Deviation from the original, which returned the whole destination: the result is
                // the part of it that was written.
                ctx.OperandStack.Push(ds.Slice(0, ss.Length));
                return;
            case PsDict sd when destination is PsDict dd:
                ctx.Touch(dd);
                foreach (var (k, v) in sd.Items.ToList())
                    dd.Items[k] = v;
                ctx.OperandStack.Push(dd);
                return;
        }
        throw new PsTypeError("copy expects integer or compatible composite objects");
    }

    private static void OpRoll(PsExecutionContext ctx)
    {
        long shift = PopInt(ctx);
        long count = PopInt(ctx);
        if (count <= 0)
            return;
        var items = ctx.OperandStack.Items;
        if (count > items.Count)
            throw PsRangeError.Underflow();
        shift = ((shift % count) + count) % count;
        if (shift == 0)
            return;
        int n = (int)count;
        int s = (int)shift;
        int baseIndex = items.Count - n;
        var tail = items.GetRange(baseIndex, n);
        for (int i = 0; i < n; i++)
            items[baseIndex + i] = tail[(i - s + n) % n];
    }

    private static void OpIndex(PsExecutionContext ctx)
    {
        long index = PopInt(ctx);
        if (index < 0)
            throw new PsRangeError("index must be non-negative");
        var items = ctx.OperandStack.Items;
        if (index >= items.Count)
            throw PsRangeError.Underflow();
        ctx.OperandStack.Push(items[items.Count - 1 - (int)index]);
    }

    // Two integers give an integer, or a real when the result needs more than 32 bits.
    private static void Arithmetic(PsExecutionContext ctx, Func<long, long, long> whole, Func<double, double, double> real)
    {
        var b = ctx.OperandStack.Pop();
        var a = ctx.OperandStack.Pop();
        if (a is long la && b is long lb && la is >= int.MinValue and <= int.MaxValue && lb is >= int.MinValue and <= int.MaxValue)
        {
            long result = whole(la, lb);
            ctx.OperandStack.Push(result is < int.MinValue or > int.MaxValue ? (object)(double)result : result);
            return;
        }
        if (!PsOps.IsNumeric(a) || !PsOps.IsNumeric(b))
            throw new PsTypeError("number expected");
        ctx.OperandStack.Push(real(PsOps.ToDouble(a), PsOps.ToDouble(b)));
    }

    // The result has the type of the operand.
    private static void RoundTo(PsExecutionContext ctx, Func<double, double> real, Func<long, long>? whole = null)
    {
        var value = ctx.OperandStack.Pop();
        if (value is long l)
            ctx.OperandStack.Push(whole is null ? l : whole(l));
        else if (PsOps.IsNumeric(value))
            ctx.OperandStack.Push(real(PsOps.ToDouble(value)));
        else
            throw new PsTypeError("number expected");
    }

    // Exact at the multiples of 90 degrees, as interpreters are: programs compare the results.
    internal static double Sine(double degrees)
    {
        double turn = Math.IEEERemainder(degrees, 360.0);
        return turn switch
        {
            0.0 or 180.0 or -180.0 => 0.0,
            90.0 => 1.0,
            -90.0 => -1.0,
            _ => Math.Sin(Py.Radians(turn)),
        };
    }

    private static long PopWhole(PsExecutionContext ctx)
    {
        var value = ctx.OperandStack.Pop();
        return value switch
        {
            long l => l,
            double d when Math.Abs(d) < 1e18 => (long)d,
            _ => throw new PsTypeError("integer expected"),
        };
    }

    private static void OpMod(PsExecutionContext ctx)
    {
        long b = PopWhole(ctx);
        long a = PopWhole(ctx);
        if (b == 0)
            throw new PsError("undefinedresult", "mod by zero");
        ctx.OperandStack.Push(b == -1 ? 0L : a % b);
    }

    /// <summary><c>eq</c>: numbers by value, strings and names by their characters (one can equal
    /// the other), other composite objects when they are the same object.</summary>
    internal static bool PsEquals(object? a, object? b)
    {
        if (ReferenceEquals(a, b))
            return true;
        if (a is null || b is null)
            return false;
        if (a is bool || b is bool)
            return a is bool x && b is bool y && x == y;
        if (PsOps.IsNumeric(a) && PsOps.IsNumeric(b))
            return PsOps.NumericEquals(a, b);
        switch (a)
        {
            case PsString sa when b is PsString sb:
                return sa.Span.SequenceEqual(sb.Span);
            case PsString or PsName when b is PsString or PsName:
                return TextOf(a) == TextOf(b);
            case PsArray or PsProcedure when b is PsArray or PsProcedure:
                return ReferenceEquals(ItemsOf(a), ItemsOf(b)) || ItemsOf(a)!.Count == 0 && ItemsOf(b)!.Count == 0;
            case PsMark:
                return b is PsMark;
            case PsDict:
                return false;
            default:
                return a.Equals(b);
        }
    }

    private static string TextOf(object value) => value is PsString s ? s.Text : ((PsName)value).Value;

    internal static List<object?>? ItemsOf(object? value) => value switch
    {
        PsArray a => a.Items,
        PsProcedure p => p.Items,
        _ => null,
    };

    internal static PsDict NewDict(PsExecutionContext ctx, int capacity = 0) =>
        new() { Capacity = capacity, Global = PsOps.Truthy(ctx.Systemdict.Get("__currentglobal__")), SavedAt = ctx.SaveSerial };

    private static void BinaryNumber(PsExecutionContext ctx, Func<double, double, double> fn)
    {
        double b = PopNumber(ctx);
        double a = PopNumber(ctx);
        ctx.OperandStack.Push(fn(a, b));
    }

    private static void BinaryCompare(PsExecutionContext ctx, string op)
    {
        var b = ctx.OperandStack.Pop();
        var a = ctx.OperandStack.Pop();
        if (a is PsString sa && b is PsString sb)
        {
            int order = sa.Span.SequenceCompareTo(sb.Span);
            ctx.OperandStack.Push(op switch { "<" => order < 0, ">" => order > 0, "<=" => order <= 0, _ => order >= 0 });
            return;
        }
        if (!PsOps.IsNumeric(a) || !PsOps.IsNumeric(b))
            throw new PsTypeError("numbers or strings expected");
        ctx.OperandStack.Push(PsOps.PyCompare(a, b, op));
    }

    private static void OpIdiv(PsExecutionContext ctx)
    {
        long b = PopWhole(ctx);
        long a = PopWhole(ctx);
        if (b == 0)
            throw new PsError("undefinedresult", "idiv by zero");
        ctx.OperandStack.Push(b == -1 ? -a : a / b);
    }

    private static void OpAtan(PsExecutionContext ctx)
    {
        double x = PopNumber(ctx);
        double y = PopNumber(ctx);
        if (x == 0 && y == 0)
            throw new PsError("undefinedresult", "atan of 0 0");
        double degrees = Py.Degrees(Math.Atan2(y, x));
        ctx.OperandStack.Push(degrees < 0 ? degrees + 360.0 : degrees);
    }

    private static void BitOp(PsExecutionContext ctx, string op)
    {
        var b = ctx.OperandStack.Pop();
        var a = ctx.OperandStack.Pop();
        if (a is bool ba && b is bool bb)
        {
            ctx.OperandStack.Push(op == "and" ? ba && bb : ba || bb);
            return;
        }
        if (PsOps.IsInt(a) && PsOps.IsInt(b))
        {
            long la = AsLong(a);
            long lb = AsLong(b);
            ctx.OperandStack.Push(op == "and" ? la & lb : la | lb);
            return;
        }
        throw new PsTypeError($"{op} expects bool or int operands");
    }

    internal static long AsLong(object? value) => value switch
    {
        long l => l,
        bool b => b ? 1 : 0,
        int i => i,
        _ => throw new PsTypeError("integer expected"),
    };

    private static void OpNot(PsExecutionContext ctx)
    {
        var value = ctx.OperandStack.Pop();
        if (value is bool b)
        {
            ctx.OperandStack.Push(!b);
            return;
        }
        if (PsOps.IsInt(value))
        {
            ctx.OperandStack.Push(~AsLong(value));
            return;
        }
        throw new PsTypeError("not expects bool or int operand");
    }

    private static void OpBitshift(PsExecutionContext ctx)
    {
        long shift = PopInt(ctx);
        long value = PopInt(ctx);
        // On the 32 bits of an integer, zeros shifted in from either side.
        uint bits = unchecked((uint)value);
        uint result = shift is <= -32 or >= 32 ? 0 : shift >= 0 ? bits << (int)shift : bits >> (int)-shift;
        ctx.OperandStack.Push((long)unchecked((int)result));
    }

    private static void OpArray(PsExecutionContext ctx)
    {
        long size = PopInt(ctx);
        if (size < 0)
            throw new PsRangeError("array size must be non-negative");
        if (size > 100_000_000)
            throw new HostErrorException("MemoryError", "array too large");
        Guard.Charge(size * 8, "array");
        ctx.OperandStack.Push(new PsArray(Enumerable.Repeat<object?>(null, (int)size).ToList()));
    }

    private static void OpPackedArray(PsExecutionContext ctx)
    {
        long size = PopInt(ctx);
        if (size < 0)
            throw new PsRangeError("packedarray size must be non-negative");
        if (size > ctx.OperandStack.Count)
            throw PsRangeError.Underflow();
        var items = new List<object?>((int)size);
        for (int i = 0; i < size; i++)
            items.Add(ctx.OperandStack.Pop());
        items.Reverse();
        ctx.OperandStack.Push(new PsArray(items));
    }

    private static void OpString(PsExecutionContext ctx)
    {
        long size = PopInt(ctx);
        if (size < 0)
            throw new PsRangeError("string size must be non-negative");
        if (size > int.MaxValue / 2)
            throw new HostErrorException("MemoryError", "string too large");
        Guard.Charge(size, "string");
        ctx.OperandStack.Push(new PsString(new byte[size]));
    }

    private static void OpFilter(PsExecutionContext ctx, PsInterpreter interpreter)
    {
        string filterName = ctx.OperandStack.Pop() switch
        {
            PsName n => n.Value,
            string s => s,
            _ => throw new PsTypeError("filter expects name"),
        };
        // source [dict] [parameters] name: only SubFileDecode and RunLengthEncode take parameters
        // outside a dictionary (PLRM 3.13).
        Dictionary<string, object?>? parameters = null;
        if (filterName == "SubFileDecode" && ctx.OperandStack.Count >= 3 && ctx.OperandStack.Peek() is PsString)
        {
            var eod = (PsString)ctx.OperandStack.Pop()!;
            long eodCount = PopInt(ctx);
            parameters = new Dictionary<string, object?> { ["EODCount"] = eodCount, ["EODString"] = eod.Value };
        }
        if (filterName == "RunLengthEncode" && ctx.OperandStack.Count >= 2 && PsOps.IsNumeric(ctx.OperandStack.Peek()))
            ctx.OperandStack.Pop();
        if (ctx.OperandStack.Peek() is PsDict)
        {
            foreach (var (key, value) in FilterParamsToDict((PsDict)ctx.OperandStack.Pop()!))
                (parameters ??= new Dictionary<string, object?>(StringComparer.Ordinal)).TryAdd(key, value);
        }
        var source = ctx.OperandStack.Pop();
        var filters = new List<FilterSpec>();
        if (source is PsFile below)
            filters.AddRange(below.Filters);
        filters.Add(new FilterSpec(filterName, parameters));
        var data = DataSource(ctx, interpreter, source);
        if (data is null)
        {
            // Nothing to read: an encoding filter, or a file this interpreter does not have.
            ctx.OperandStack.Push(new PsFile(null, null, PsFile.NoFilters));
            return;
        }
        if (filterName == "ReusableStreamDecode")
        {
            data = AddFilters(data, parameters?.GetValueOrDefault("Filter"), parameters?.GetValueOrDefault("DecodeParms"));
            // It takes all of its data when it is made: the program goes on after the data.
            data.Prepare();
        }
        else if (PsFilterSource.IsKnown(filterName))
        {
            data = new PsFilterSource(data, filterName, parameters);
        }
        else if (filterName.EndsWith("Decode", StringComparison.Ordinal))
        {
            throw new PsUndefinedError($"unsupported filter {filterName}");
        }
        else
        {
            data = null;
        }
        ctx.OperandStack.Push(new PsFile(data is null ? null : "currentfile", null, filters) { Source = data });
    }

    /// <summary>What a file, a string or a procedure used as a data source reads, or null.</summary>
    internal static PsFileSource? DataSource(PsExecutionContext ctx, PsInterpreter interpreter, object? source) => source switch
    {
        PsFile f => f.Source,
        PsString s => new PsBytesSource(new PsTokenizer(s.Value)),
        PsProcedure p => new PsProcedureSource(ctx, interpreter, p),
        PsName { Value: "currentfile" } or "currentfile" => ctx.CurrentSource,
        _ => throw new PsTypeError("data source must be a file, a string or a procedure"),
    };

    private static PsFileSource AddFilters(PsFileSource data, object? filter, object? parameters)
    {
        // Names arrive as text, and a single filter may stand without its array.
        var names = filter as List<object?> ?? (filter is null ? [] : [filter]);
        var settings = parameters as List<object?> ?? [parameters];
        for (int i = 0; i < names.Count; i++)
        {
            if (names[i] is not string name || !PsFilterSource.IsKnown(name))
                throw new PsUndefinedError($"unsupported filter {PsOps.Str(names[i])}");
            data = new PsFilterSource(data, name, i < settings.Count ? settings[i] as Dictionary<string, object?> : null);
        }
        return data;
    }

    private static void OpEexec(PsExecutionContext ctx, PsInterpreter interpreter)
    {
        // Not in the original. Executes the encrypted program that follows in the file (Adobe Type
        // 1 Font Format, chapter 7) with systemdict on the dictionary stack.
        var source = DataSource(ctx, interpreter, ctx.OperandStack.Pop());
        if (source is null)
            return;
        var program = new PsBytesSource(new PsTokenizer(PsEexec.Decrypt(source)));
        ctx.DictionaryStack.Push(ctx.Systemdict);
        int depth = ctx.DictionaryStack.Count;
        interpreter.ExecuteSource(program, ctx);
        if (ctx.DictionaryStack.Count == depth && ReferenceEquals(ctx.DictionaryStack.Peek(), ctx.Systemdict))
            ctx.DictionaryStack.Pop();
    }

    private static void OpFlushFile(PsExecutionContext ctx)
    {
        // Deviation from the original, which ignored it: the rest of the file is read, which for a
        // filter over the program skips the filter's data and nothing more.
        if ((ctx.OperandStack.Pop() as PsFile)?.Source is { } source)
        {
            while (source.ReadByte() >= 0)
                source.Reader.Position = source.Reader.Length;
        }
    }

    private static void OpReadString(PsExecutionContext ctx, bool hexMode)
    {
        if (ctx.OperandStack.Pop() is not PsString target)
            throw new PsTypeError(hexMode ? "readhexstring expects string" : "readstring expects string");
        var source = ctx.OperandStack.Pop();
        var file = source is PsFile f ? f.Source : source is PsName { Value: "currentfile" } ? ctx.CurrentSource : throw new PsTypeError("file expected");
        if (target.Length == 0)
            throw new PsRangeError("readstring into an empty string");
        // Deviation from the original, which returned a padded copy: the string given is filled and
        // the part of it that was read is returned.
        byte[] data;
        if (file is null || file.Closed)
        {
            data = [];
        }
        else if (hexMode)
        {
            data = file.Reader.ReadHexDigits(target.Length);
        }
        else
        {
            file.Reader.SkipTokenTerminator();
            data = file.Reader.ReadRaw(target.Length);
        }
        data.CopyTo(target.Writable());
        ctx.OperandStack.Push(target.Slice(0, data.Length));
        ctx.OperandStack.Push(data.Length == target.Length);
    }

    private static void OpToken(PsExecutionContext ctx, PsInterpreter interpreter)
    {
        var source = ctx.OperandStack.Pop();
        PsTokenizer tokenizer;
        if (source is PsString text)
            tokenizer = new PsTokenizer(text.Value);
        else if ((source as PsFile)?.Source is { Closed: false } file)
            tokenizer = file.Reader;
        else
        {
            ctx.OperandStack.Push(false);
            return;
        }
        // Deviation from the original, which answered false for a string: scan one object
        // from it and push the rest of the string, the object and true.
        var obj = interpreter.ResolveImmediateNames(new PsParser(tokenizer) { MaxNesting = ctx.Limits.MaxNestingDepth }.ParseObject(), ctx);
        if (ReferenceEquals(obj, PsParser.EndOfInput))
        {
            ctx.OperandStack.Push(false);
            return;
        }
        if (source is PsString whole)
        {
            // The scanner consumes the one white-space character that ends a token.
            tokenizer.SkipTokenTerminator();
            ctx.OperandStack.Push(whole.Slice(tokenizer.Position, whole.Length - tokenizer.Position));
        }
        ctx.OperandStack.Push(obj);
        ctx.OperandStack.Push(true);
    }

    private static void OpLength(PsExecutionContext ctx)
    {
        var value = ctx.OperandStack.Pop();
        long length = value switch
        {
            PsArray a => a.Items.Count,
            PsProcedure p => p.Items.Count,
            PsDict d => d.Items.Count,
            PsString s => s.Length,
            PsName n => n.Value.Length,
            string s => s.Length,
            _ => throw new PsTypeError("length expects array, dict, or string"),
        };
        ctx.OperandStack.Push(length);
    }

    private static void OpGet(PsExecutionContext ctx, OperatorRegistry registry)
    {
        var key = ctx.OperandStack.Pop();
        var container = ctx.OperandStack.Pop();
        switch (container)
        {
            case PsArray a:
                ctx.OperandStack.Push(a.Items[CheckIndex(CoerceInt(key), a.Items.Count, "get rangecheck")]);
                return;
            case PsProcedure p:
                ctx.OperandStack.Push(p.Items[CheckIndex(CoerceInt(key), p.Items.Count, "get rangecheck")]);
                return;
            case PsString s:
                ctx.OperandStack.Push((long)s.Span[CheckIndex(CoerceInt(key), s.Length, "get rangecheck")]);
                return;
            case PsDict d:
                var name = CoerceKey(key);
                if (!d.Items.TryGetValue(name, out var value))
                {
                    if (IsSystemOperator(ctx, d, name, registry))
                    {
                        ctx.OperandStack.Push(new PsOperator((string)name));
                        return;
                    }
                    // Deviation from the original: findfont hands out a summary of a font defined
                    // by the program, so a key only the program's dictionary has (a Type 3 font's
                    // CharProcs, FontBBox, FontInfo) is read from that dictionary.
                    if (d.Items.TryGetValue("__font_dict__", out var original) && original is PsDict programFont
                        && programFont.Items.TryGetValue(name, out var fromProgram))
                    {
                        ctx.OperandStack.Push(fromProgram);
                        return;
                    }
                    // ... and a font the resolver supplied answers for the entries every font
                    // dictionary has (FontInfo with its underline metrics, FontBBox, PaintType).
                    if (d.Items.TryGetValue("__font_resource__", out var supplied) && supplied is Fonts.FontResource font
                        && SyntheticFontEntry(font, name) is { } synthetic)
                    {
                        ctx.OperandStack.Push(synthetic);
                        return;
                    }
                    throw new PsUndefinedError($"undefined key {PsOps.Str(name)}");
                }
                ctx.OperandStack.Push(value);
                return;
        }
        throw new PsTypeError("get expects array, dict, or string");
    }

    private static int CheckIndex(long index, int count, string message)
    {
        if (index < 0 || index >= count)
            throw new PsRangeError(message);
        return (int)index;
    }

    private static void OpPut(PsExecutionContext ctx)
    {
        var value = ctx.OperandStack.Pop();
        var key = ctx.OperandStack.Pop();
        var container = ctx.OperandStack.Pop();
        switch (container)
        {
            case PsArray a:
                ctx.Touch(a.Items);
                SharedIntervals.Write(a.Items, CheckIndex(CoerceInt(key), a.Items.Count, "put rangecheck"), value);
                return;
            case PsProcedure p:
                ctx.Touch(p.Items);
                SharedIntervals.Write(p.Items, CheckIndex(CoerceInt(key), p.Items.Count, "put rangecheck"), value);
                return;
            case PsString s:
            {
                int index = CheckIndex(CoerceInt(key), s.Length, "put rangecheck");
                long byteValue;
                try
                {
                    byteValue = CoerceInt(value);
                }
                catch (PsTypeError)
                {
                    throw new PsTypeError("put expects int for string");
                }
                if (byteValue is < 0 or > 255)
                    throw new PsRangeError("put expects value in 0..255 for string");
                s.Writable()[index] = (byte)byteValue;
                return;
            }
            case PsDict d:
                ctx.Touch(d);
                d.Items[CoerceKey(key)] = value;
                return;
        }
        throw new PsTypeError("put expects array, procedure, dict, or string");
    }

    private static void OpGetInterval(PsExecutionContext ctx)
    {
        long count = PopInt(ctx);
        long index = PopInt(ctx);
        var container = ctx.OperandStack.Pop();
        if (count < 0 || index < 0)
            throw new PsRangeError("getinterval expects non-negative index and count");
        switch (container)
        {
            case PsArray a:
                if (index + count > a.Items.Count)
                    throw new PsRangeError("getinterval rangecheck");
                ctx.OperandStack.Push(new PsArray(SharedIntervals.Slice(a.Items, (int)index, (int)count)));
                return;
            case PsProcedure p:
                if (index + count > p.Items.Count)
                    throw new PsRangeError("getinterval rangecheck");
                ctx.OperandStack.Push(new PsProcedure(SharedIntervals.Slice(p.Items, (int)index, (int)count)));
                return;
            case PsString s:
                if (index + count > s.Length)
                    throw new PsRangeError("getinterval rangecheck");
                ctx.OperandStack.Push(s.Slice((int)index, (int)count));
                return;
        }
        throw new PsTypeError("getinterval expects array or string");
    }

    private static void OpPutInterval(PsExecutionContext ctx)
    {
        var source = ctx.OperandStack.Pop();
        long index = PopInt(ctx);
        var container = ctx.OperandStack.Pop();
        if (index < 0)
            throw new PsRangeError("putinterval expects non-negative index");
        if (container is PsArray or PsProcedure)
        {
            var target = container is PsArray a ? a.Items : ((PsProcedure)container).Items;
            var sourceItems = source switch
            {
                PsArray sa => sa.Items,
                PsProcedure sp => sp.Items,
                _ => throw new PsTypeError("putinterval expects array source"),
            };
            long end = index + sourceItems.Count;
            if (end > target.Count)
                throw new PsRangeError("putinterval rangecheck");
            var snapshot = sourceItems.ToList();
            ctx.Touch(target);
            for (int i = 0; i < snapshot.Count; i++)
                SharedIntervals.Write(target, (int)index + i, snapshot[i]);
            return;
        }
        if (container is PsString s)
        {
            byte[] sourceBytes = source switch
            {
                PsString ss => ss.Value,
                string str => Py.Latin1.GetBytes(str),
                _ => throw new PsTypeError("putinterval expects string source"),
            };
            long end = index + sourceBytes.Length;
            if (end > s.Length)
                throw new PsRangeError("putinterval rangecheck");
            sourceBytes.CopyTo(s.Writable()[(int)index..]);
            return;
        }
        throw new PsTypeError("putinterval expects array or string");
    }

    private static void OpAload(PsExecutionContext ctx)
    {
        var array = ctx.OperandStack.Pop();
        var items = array switch
        {
            PsArray a => a.Items,
            PsProcedure p => p.Items,
            _ => throw new PsTypeError("aload expects array"),
        };
        foreach (var item in items.ToList())
            ctx.OperandStack.Push(item);
        ctx.OperandStack.Push(array);
    }

    private static void OpAstore(PsExecutionContext ctx)
    {
        var array = ctx.OperandStack.Pop();
        var items = array switch
        {
            PsArray a => a.Items,
            PsProcedure p => p.Items,
            _ => throw new PsTypeError("astore expects array"),
        };
        if (ctx.OperandStack.Count < items.Count)
            throw PsRangeError.Underflow("stack underflow for operator astore");
        ctx.Touch(items);
        for (int index = items.Count - 1; index >= 0; index--)
            SharedIntervals.Write(items, index, ctx.OperandStack.Pop());
        ctx.OperandStack.Push(array);
    }

    private static void OpDictClose(PsExecutionContext ctx)
    {
        var items = new List<object?>();
        bool found = false;
        while (ctx.OperandStack.Count > 0)
        {
            var value = ctx.OperandStack.Pop();
            if (value is PsMark)
            {
                found = true;
                break;
            }
            items.Add(value);
        }
        if (!found)
            throw new PsRangeError(">> without <<");
        items.Reverse();
        if (items.Count % 2 != 0)
            throw new PsRangeError("dict stack mismatch");
        var dict = NewDict(ctx, items.Count / 2);
        for (int i = 0; i < items.Count; i += 2)
            dict.Items[CoerceKey(items[i])] = items[i + 1];
        ctx.OperandStack.Push(dict);
    }

    private static void OpBegin(PsExecutionContext ctx)
    {
        var value = ctx.OperandStack.Pop();
        if (value is not PsDict d)
            throw new PsTypeError("begin expects dictionary");
        ctx.DictionaryStack.Push(d);
    }

    private static void OpEnd(PsExecutionContext ctx)
    {
        // The bottom three (systemdict, globaldict, userdict) are permanent.
        if (ctx.DictionaryStack.Count <= ctx.PermanentDictionaries)
            throw new PsError("dictstackunderflow", "end without begin");
        ctx.DictionaryStack.Pop();
    }

    private static void OpDef(PsExecutionContext ctx)
    {
        var value = ctx.OperandStack.Pop();
        var key = ctx.OperandStack.Pop();
        if (key is not PsName && value is PsProcedure proc && proc.Items.Count > 0 && proc.Items[0] is PsName { Literal: true } head)
        {
            key = head;
            value = new PsProcedure(proc.Items.Skip(1).ToList());
        }
        var current = ctx.DictionaryStack.Peek();
        ctx.Touch(current);
        current.Items[CoerceKey(key)] = value;
    }

    private static void OpUndef(PsExecutionContext ctx)
    {
        var key = CoerceKey(ctx.OperandStack.Pop());
        var dictionary = ctx.OperandStack.Pop();
        if (dictionary is not PsDict d)
            throw new PsTypeError("undef expects dictionary");
        ctx.Touch(d);
        d.Items.Remove(key);
    }

    private static void OpLoad(PsExecutionContext ctx, OperatorRegistry registry)
    {
        var key = ctx.OperandStack.Pop();
        string? keyName = key switch
        {
            PsName n => n.Value,
            string s => s,
            PsOperator op => op.Name,
            _ => null,
        };
        if (keyName is null)
        {
            // Deviation from the original, which accepted only names: any key can be loaded
            // (a string is looked up as the name it spells, a number as itself).
            var anyKey = CoerceKey(key);
            if (anyKey is string spelled)
            {
                keyName = spelled;
            }
            else
            {
                var stack = ctx.DictionaryStack.Items;
                for (int i = stack.Count - 1; i >= 0; i--)
                {
                    if (stack[i].Items.TryGetValue(anyKey, out var found))
                    {
                        ctx.OperandStack.Push(found);
                        return;
                    }
                }
                throw new PsUndefinedError($"undefined key {PsOps.Str(anyKey)}");
            }
        }
        string name = keyName;
        if (PsInterpreter.LookupDict(name, ctx, out var value))
        {
            ctx.OperandStack.Push(value);
            return;
        }
        // Deviation: a fallback operator (see ExtraOperators) loads like a built-in one.
        if (registry.Get(name) is not null || registry.GetFallback(name) is not null)
        {
            ctx.OperandStack.Push(new PsOperator(name));
            return;
        }
        throw new PsUndefinedError($"undefined name {name}");
    }

    private static void OpKnown(PsExecutionContext ctx, OperatorRegistry registry)
    {
        var key = CoerceKey(ctx.OperandStack.Pop());
        var dictionary = ctx.OperandStack.Pop();
        if (dictionary is not PsDict d)
            throw new PsTypeError("known expects dictionary");
        ctx.OperandStack.Push(d.Items.ContainsKey(key) || IsSystemOperator(ctx, d, key, registry));
    }

    private static object? SyntheticFontEntry(Fonts.FontResource font, object key)
    {
        double units = font.UnitsPerEm > 0 ? font.UnitsPerEm : 1000.0;
        double Em(double thousandths) => thousandths * units / 1000.0;
        switch (key)
        {
            case "FontInfo":
                var info = new PsDict();
                info.Items["FamilyName"] = PsString.FromText(font.Name);
                info.Items["FullName"] = PsString.FromText(font.Name);
                info.Items["Weight"] = PsString.FromText(font.Name.Contains("Bold", StringComparison.Ordinal) ? "Bold" : "Medium");
                info.Items["ItalicAngle"] = 0.0;
                info.Items["isFixedPitch"] = font.Name.StartsWith("Courier", StringComparison.Ordinal);
                info.Items["UnderlinePosition"] = Em(-100);
                info.Items["UnderlineThickness"] = Em(50);
                return info;
            case "FontBBox":
                return new PsArray([Em(-200), Em(-250), Em(1200), Em(950)]);
            case "PaintType":
                return 0L;
            case "StrokeWidth":
                return 0.0;
            default:
                return null;
        }
    }

    // Deviation (see OpWhere): systemdict answers for the built-in operators too.
    private static bool IsSystemOperator(PsExecutionContext ctx, PsDict d, object key, OperatorRegistry registry) =>
        ReferenceEquals(d, ctx.Systemdict) && key is string name && (registry.Get(name) is not null || registry.GetFallback(name) is not null);

    // Deviation from the original, which raised a typecheck: per the PLRM, exec of an object
    // that is not executable (a number, a literal name, a dictionary) pushes it back.
    private static void OpExec(PsExecutionContext ctx, PsInterpreter interpreter) => interpreter.Invoke(ctx.OperandStack.Pop(), ctx);

    private static void OpStopped(PsExecutionContext ctx, PsInterpreter interpreter)
    {
        var value = ctx.OperandStack.Pop();
        try
        {
            interpreter.Invoke(value, ctx);
            if (ctx.ExitPending)
            {
                // exit cannot leave a stopped context (PLRM, invalidexit).
                ctx.ExitPending = false;
                ctx.OperandStack.Push(true);
                return;
            }
        }
        // Deviation from the original, whose host errors (a division by zero, a type mismatch in
        // its Python code) escaped: to the program they are errors like any other.
        catch (Exception ex) when (ex is PsError and not PsResourceLimitError or HostErrorException)
        {
            ctx.ExitPending = false;
            ctx.InErrorHandler = false;
            ctx.OperandStack.Push(true);
            return;
        }
        ctx.OperandStack.Push(false);
    }

    /// <summary>True when the body of a loop ran <c>exit</c>, which ends that loop.</summary>
    internal static bool Exited(PsExecutionContext ctx)
    {
        if (!ctx.ExitPending)
            return false;
        ctx.ExitPending = false;
        return true;
    }

    private static void OpExecForm(PsExecutionContext ctx, PsInterpreter interpreter)
    {
        var form = ctx.OperandStack.Pop();
        if (form is not PsDict d)
            return;
        if (d.Get("PaintProc") is not PsProcedure paintProc)
            return;
        // Deviation from the original, which ran PaintProc bare: per the PLRM execform saves the
        // graphics state, concatenates the form's Matrix, clips to its BBox and hands PaintProc
        // the form dictionary on the stack.
        interpreter.ExecuteOperator("gsave", ctx);
        int depth = ctx.GraphicsStateStack.Count;
        try
        {
            if (d.Get("Matrix") is PsArray matrix)
            {
                ctx.OperandStack.Push(matrix);
                interpreter.ExecuteOperator("concat", ctx);
            }
            if (d.Get("BBox") is PsArray { Items.Count: 4 } bbox && bbox.Items.All(PsOps.IsNumeric))
            {
                double x0 = PsOps.ToDouble(bbox.Items[0]), y0 = PsOps.ToDouble(bbox.Items[1]);
                double x1 = PsOps.ToDouble(bbox.Items[2]), y1 = PsOps.ToDouble(bbox.Items[3]);
                interpreter.ExecuteOperator("newpath", ctx);
                foreach (double v in (double[])[Math.Min(x0, x1), Math.Min(y0, y1), Math.Abs(x1 - x0), Math.Abs(y1 - y0)])
                    ctx.OperandStack.Push(v);
                interpreter.ExecuteOperator("rectpath", ctx);
                interpreter.ExecuteOperator("clip", ctx);
                interpreter.ExecuteOperator("newpath", ctx);
            }
            ctx.OperandStack.Push(d);
            interpreter.ExecuteProcedure(paintProc, ctx);
        }
        finally
        {
            while (ctx.GraphicsStateStack.Count >= depth && ctx.GraphicsStateStack.Count > 1)
                interpreter.ExecuteOperator("grestore", ctx);
        }
    }

    private static void OpIf(PsExecutionContext ctx, PsInterpreter interpreter)
    {
        var proc = ctx.OperandStack.Pop();
        bool condition = PopBool(ctx);
        if (condition)
        {
            if (proc is not PsProcedure p)
                throw new PsTypeError("if expects procedure");
            interpreter.ExecuteProcedure(p, ctx);
        }
    }

    private static void OpIfElse(PsExecutionContext ctx, PsInterpreter interpreter)
    {
        var procFalse = ctx.OperandStack.Pop();
        var procTrue = ctx.OperandStack.Pop();
        bool condition = PopBool(ctx);
        var proc = condition ? procTrue : procFalse;
        if (proc is not PsProcedure p)
            throw new PsTypeError("ifelse expects procedure");
        interpreter.ExecuteProcedure(p, ctx);
    }

    private static void OpRepeat(PsExecutionContext ctx, PsInterpreter interpreter)
    {
        var proc = ctx.OperandStack.Pop();
        long count = PopInt(ctx);
        if (proc is not PsProcedure p)
            throw new PsTypeError("repeat expects procedure");
        if (count < 0)
            throw new PsRangeError("repeat count must be non-negative");
        for (long i = 0; i < count; i++)
        {
            interpreter.ExecuteProcedure(p, ctx);
            if (Exited(ctx))
                break;
        }
    }

    private static void OpFor(PsExecutionContext ctx, PsInterpreter interpreter)
    {
        var proc = ctx.OperandStack.Pop();
        double limit = PopNumber(ctx);
        var step = ctx.OperandStack.Pop();
        var first = ctx.OperandStack.Pop();
        if (proc is not PsProcedure p)
            throw new PsTypeError("for expects procedure");
        if (!PsOps.IsNumeric(step) || !PsOps.IsNumeric(first))
            throw new PsTypeError("number expected");
        // The control variable is an integer when the initial value and the increment are.
        bool whole = step is long && first is long;
        double increment = PsOps.ToDouble(step);
        double slack = whole ? 0.0 : 1e-9;
        if (increment == 0 && !whole)
            return;
        for (double value = PsOps.ToDouble(first); increment >= 0 ? value <= limit + slack : value >= limit - slack; value += increment)
        {
            ctx.OperandStack.Push(whole ? (object)(long)value : value);
            interpreter.ExecuteProcedure(p, ctx);
            if (Exited(ctx))
                break;
        }
    }

    private static void OpForall(PsExecutionContext ctx, PsInterpreter interpreter)
    {
        var proc = ctx.OperandStack.Pop();
        var container = ctx.OperandStack.Pop();
        if (proc is not PsProcedure p)
            throw new PsTypeError("forall expects procedure");
        switch (container)
        {
            case PsArray a:
            {
                var items = a.Items;
                for (int i = 0; i < items.Count; i++)
                {
                    ctx.OperandStack.Push(items[i]);
                    interpreter.ExecuteProcedure(p, ctx);
                    if (Exited(ctx))
                        break;
                }
                return;
            }
            // Deviation from the original, which rejected it: forall over a procedure (an
            // executable array) visits its elements like an array's.
            case PsProcedure procedure:
            {
                var items = procedure.Items;
                for (int i = 0; i < items.Count; i++)
                {
                    ctx.OperandStack.Push(items[i]);
                    interpreter.ExecuteProcedure(p, ctx);
                    if (Exited(ctx))
                        break;
                }
                return;
            }
            case PsString s:
            {
                var bytes = s.Value;
                foreach (byte b in bytes)
                {
                    ctx.OperandStack.Push((long)b);
                    interpreter.ExecuteProcedure(p, ctx);
                    if (Exited(ctx))
                        break;
                }
                return;
            }
            case PsDict d:
            {
                // Deviation from the original, which failed when the procedure added or removed an
                // entry: it visits the entries there were, except those removed meanwhile.
                foreach (var (key, _) in d.Items.ToArray())
                {
                    if (!d.Items.TryGetValue(key, out var value))
                        continue;
                    ctx.OperandStack.Push(key is string sk ? new PsName(sk, true) : key);
                    ctx.OperandStack.Push(value);
                    interpreter.ExecuteProcedure(p, ctx);
                    if (Exited(ctx))
                        break;
                }
                return;
            }
        }
        throw new PsTypeError("forall expects array, dict, or string");
    }

    private static void OpLoop(PsExecutionContext ctx, PsInterpreter interpreter)
    {
        var proc = ctx.OperandStack.Pop();
        if (proc is not PsProcedure p)
            throw new PsTypeError("loop expects procedure");
        while (true)
        {
            interpreter.ExecuteProcedure(p, ctx);
            if (Exited(ctx))
                break;
        }
    }

    private static void OpBind(PsExecutionContext ctx, OperatorRegistry registry)
    {
        var proc = ctx.OperandStack.Pop();
        if (ItemsOf(proc) is not { } items)
            throw new PsTypeError("bind expects procedure");
        BindItems(items, ctx, registry);
        ctx.OperandStack.Push(proc);
    }

    private static void BindItems(List<object?> items, PsExecutionContext ctx, OperatorRegistry registry)
    {
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i] is PsProcedure inner)
                PsInterpreter.CountFrames(1, () => BindItems(inner.Items, ctx, registry));
            else if (items[i] is PsName { Literal: false } name && BindLookup(name.Value, ctx, registry) is { } replacement)
                items[i] = replacement;
        }
    }

    private static PsOperator? BindLookup(string name, PsExecutionContext ctx, OperatorRegistry registry)
    {
        if (PsInterpreter.LookupDict(name, ctx, out var value))
            return value as PsOperator;
        if (registry.Get(name) is not null || registry.GetFallback(name) is not null)
            return new PsOperator(name);
        return null;
    }

    private static void OpClearToMark(PsExecutionContext ctx)
    {
        var items = ctx.OperandStack.Items;
        int mark = items.FindLastIndex(v => v is PsMark);
        if (mark < 0)
            throw new PsError("unmatchedmark", "cleartomark without mark");
        items.RemoveRange(mark, items.Count - mark);
    }

    private static void OpCountToMark(PsExecutionContext ctx)
    {
        var items = ctx.OperandStack.Items;
        long count = 0;
        for (int i = items.Count - 1; i >= 0; i--)
        {
            if (items[i] is PsMark)
            {
                ctx.OperandStack.Push(count);
                return;
            }
            count++;
        }
        throw new PsRangeError("unmatched mark");
    }

    private static void OpCloseMarkArray(PsExecutionContext ctx)
    {
        var items = new List<object?>();
        while (ctx.OperandStack.Count > 0)
        {
            var item = ctx.OperandStack.Pop();
            if (item is PsMark)
            {
                items.Reverse();
                ctx.OperandStack.Push(new PsArray(items));
                return;
            }
            items.Add(item);
        }
        throw new PsRangeError("] without mark");
    }

    private static void OpCvs(PsExecutionContext ctx)
    {
        var container = ctx.OperandStack.Pop();
        var value = ctx.OperandStack.Pop();
        if (container is not PsString s)
            throw new PsTypeError("cvs expects string");
        var encoded = Py.Latin1.GetBytes(FormatPsValue(value));
        if (encoded.Length > s.Length)
            throw new PsRangeError("string too small for cvs");
        // Deviation from the original, which left the string it was given untouched.
        encoded.CopyTo(s.Writable());
        ctx.OperandStack.Push(s.Slice(0, encoded.Length));
    }

    private static void OpCvi(PsExecutionContext ctx)
    {
        var value = ctx.OperandStack.Pop();
        if (value is bool b)
        {
            ctx.OperandStack.Push(b ? 1L : 0L);
            return;
        }
        if (PsOps.IsNumeric(value))
        {
            ctx.OperandStack.Push(value is long l ? l : Py.Int(PsOps.ToDouble(value)));
            return;
        }
        if (value is PsString s)
        {
            string text = Py.Strip(s.Text);
            // The string is read by the scanner's rules, radix numbers included.
            if (ParseRadixIntegerText(text) is { } radix)
            {
                ctx.OperandStack.Push(radix);
                return;
            }
            if (Py.TryFloat(text, out double d))
            {
                ctx.OperandStack.Push(Py.Int(d));
                return;
            }
            throw new PsTypeError("cvi expects numeric string");
        }
        throw new PsTypeError("cvi expects number or string");
    }

    private static void OpCvr(PsExecutionContext ctx)
    {
        var value = ctx.OperandStack.Pop();
        if (PsOps.IsNumeric(value))
        {
            ctx.OperandStack.Push(PsOps.ToDouble(value));
            return;
        }
        if (value is PsString s)
        {
            if (Py.TryFloat(Py.Strip(s.Text), out double d))
            {
                ctx.OperandStack.Push(d);
                return;
            }
            throw new PsTypeError("cvr expects numeric string");
        }
        throw new PsTypeError("cvr expects number or string");
    }

    private static void OpCvn(PsExecutionContext ctx)
    {
        var value = ctx.OperandStack.Pop();
        if (value is not PsString s)
            throw new PsTypeError("cvn expects string");
        ctx.OperandStack.Push(new PsName(s.Text, !s.Executable));
    }

    private static void OpCvx(PsExecutionContext ctx)
    {
        var value = ctx.OperandStack.Pop();
        switch (value)
        {
            case PsName n:
                ctx.OperandStack.Push(new PsName(n.Value, false));
                return;
            case PsArray a:
                // The same array with another attribute, not a copy.
                ctx.OperandStack.Push(new PsProcedure(a.Items));
                return;
            case PsString s:
                ctx.OperandStack.Push(s.WithExecutable(true));
                return;
            case PsFile f:
                ctx.OperandStack.Push(f with { Executable = true });
                return;
        }
        ctx.OperandStack.Push(value);
    }

    private static void OpXcheck(PsExecutionContext ctx)
    {
        var value = ctx.OperandStack.Pop();
        ctx.OperandStack.Push(value is PsProcedure or PsOperator or PsName { Literal: false }
            or PsString { Executable: true } or PsFile { Executable: true });
    }

    private static void OpWhere(PsExecutionContext ctx, OperatorRegistry registry)
    {
        var name = CoerceKey(ctx.OperandStack.Pop());
        var items = ctx.DictionaryStack.Items;
        for (int i = items.Count - 1; i >= 0; i--)
        {
            if (items[i].Items.ContainsKey(name))
            {
                ctx.OperandStack.Push(items[i]);
                ctx.OperandStack.Push(true);
                return;
            }
        }
        // Deviation from the original, which kept operators outside every dictionary: in
        // PostScript they live in systemdict, so `/findfont where` finds it there. Answered only
        // after the dictionaries, so a name a program defined itself is found as before.
        if (name is string op && (registry.Get(op) is not null || registry.GetFallback(op) is not null))
        {
            ctx.OperandStack.Push(ctx.Systemdict);
            ctx.OperandStack.Push(true);
            return;
        }
        ctx.OperandStack.Push(false);
    }

    private static void OpType(PsExecutionContext ctx)
    {
        var value = ctx.OperandStack.Pop();
        string t = value switch
        {
            PsArray => "arraytype",
            PsDict => "dicttype",
            PsString => "stringtype",
            PsProcedure => "arraytype",
            PsName => "nametype",
            PsOperator => "operatortype",
            bool => "booleantype",
            long or int => "integertype",
            double => "realtype",
            null => "nulltype",
            PsMark => "marktype",
            PsFile => "filetype",
            PsSaveState => "savetype",
            PsGState => "gstatetype",
            PsFontId => "fonttype",
            _ => "dicttype",
        };
        // Executable, as the PLRM has it: programs dispatch on it with exec.
        ctx.OperandStack.Push(new PsName(t, false));
    }

    private static void OpCvlit(PsExecutionContext ctx)
    {
        var value = ctx.OperandStack.Pop();
        ctx.OperandStack.Push(value switch
        {
            PsName n => new PsName(n.Value, true),
            PsProcedure p => new PsArray(p.Items),
            PsString s => s.WithExecutable(false),
            PsFile f => f with { Executable = false },
            _ => value,
        });
    }

    private static void OpFindResource(PsExecutionContext ctx, PsInterpreter interpreter)
    {
        var category = CoerceKey(ctx.OperandStack.Pop());
        var instance = ctx.OperandStack.Pop();
        var key = CoerceKey(instance);
        if (ResourceStore(ctx).TryGetValue(category, out var categoryDict) && categoryDict.Items.TryGetValue(key, out var value))
        {
            ctx.OperandStack.Push(value);
            return;
        }
        if (category is "Font")
        {
            ctx.OperandStack.Push(instance);
            interpreter.ExecuteOperator("findfont", ctx);
            return;
        }
        if (BuiltInResource(ctx, category, key) is { } builtIn)
        {
            ctx.OperandStack.Push(builtIn);
            return;
        }
        // Deviation from the original, which answered an empty dictionary for anything: a program
        // asks inside `stopped` to learn whether it must bring its own. CID fonts and CMaps the
        // program does not define are still given, empty, because they are asked for unguarded.
        if (category is "CMap" or "CIDFont")
        {
            var named = NewDict(ctx);
            named.Items[category is "CMap" ? "CMapName" : "CIDFontName"] = new PsName(PsOps.Str(key), true);
            ctx.OperandStack.Push(named);
            return;
        }
        throw new PsError("undefinedresource", $"{PsOps.Str(category)} resource {PsOps.Str(key)}");
    }

    private static readonly string[] FilterNames = ["ASCII85Decode", "ASCIIHexDecode", "CCITTFaxDecode", "DCTDecode", "FlateDecode",
        "LZWDecode", "ReusableStreamDecode", "RunLengthDecode", "SubFileDecode"];

    private static readonly string[] Categories = ["Category", "CIDFont", "CMap", "ColorRendering", "ColorRenderingType", "ColorSpace",
        "ColorSpaceFamily", "Encoding", "Filter", "FMapType", "Font", "FontSet", "FontType", "Form", "FormType", "Generic", "Halftone",
        "HalftoneType", "IdiomSet", "ImageType", "OutputDevice", "Pattern", "PatternType", "ProcSet", "ShadingType"];

    private static readonly string[] EncodingArrays = ["StandardEncoding", "ISOLatin1Encoding"];

    // The resources every interpreter has (PLRM 3.9).
    private static object? BuiltInResource(PsExecutionContext ctx, object category, object key) => (category, key) switch
    {
        ("Encoding", string name) when EncodingArrays.Contains(name) || name is "SymbolEncoding" or "ZapfDingbatsEncoding" => ctx.Systemdict.Get(name),
        ("ProcSet", "CIDInit" or "ColorRendering" or "FontSetInit" or "BitmapFontInit") => NewDict(ctx),
        ("ColorRendering", "DefaultColorRendering") => DefaultColorRendering(ctx),
        ("Filter", string name) when FilterNames.Contains(name) => new PsName(name, true),
        ("Category", string name) when Categories.Contains(name) => NewDict(ctx),
        ("ColorSpaceFamily", "DeviceGray" or "DeviceRGB" or "DeviceCMYK" or "CIEBasedA" or "CIEBasedABC" or "CIEBasedDEF" or "CIEBasedDEFG"
            or "Indexed" or "Pattern" or "Separation" or "DeviceN") => new PsName((string)key, true),
        ("FontType", 0L or 1L or 3L or 42L) or ("FormType", 1L) or ("PatternType", 1L or 2L) or ("ImageType", 1L or 3L or 4L)
            or ("ShadingType", >= 1L and <= 7L) or ("ColorRenderingType", 1L) or ("HalftoneType", 1L or 3L or 5L) => key,
        _ => null,
    };

    internal static PsDict DefaultColorRendering(PsExecutionContext ctx)
    {
        var rendering = NewDict(ctx);
        rendering.Items["ColorRenderingType"] = 1L;
        rendering.Items["WhitePoint"] = new PsArray([0.9505, 1.0, 1.089]);
        return rendering;
    }

    private static void OpDefineResource(PsExecutionContext ctx)
    {
        var category = CoerceKey(ctx.OperandStack.Pop());
        var instance = ctx.OperandStack.Pop();
        var key = CoerceKey(ctx.OperandStack.Pop());
        var resources = ResourceStore(ctx);
        if (!resources.TryGetValue(category, out var categoryDict))
        {
            categoryDict = new PsDict();
            resources[category] = categoryDict;
        }
        categoryDict.Items[key] = instance;
        ctx.OperandStack.Push(instance);
    }

    private static void OpResourceStatus(PsExecutionContext ctx)
    {
        var category = CoerceKey(ctx.OperandStack.Pop());
        var key = CoerceKey(ctx.OperandStack.Pop());
        var resources = ResourceStore(ctx);
        if (resources.TryGetValue(category, out var categoryDict) && categoryDict.Items.ContainsKey(key))
        {
            ctx.OperandStack.Push(0L);
            ctx.OperandStack.Push(0L);
            ctx.OperandStack.Push(true);
            return;
        }
        if (BuiltInResource(ctx, category, key) is not null || category is "Font" && key is string font && Fonts.FontResolver.IsStandardFont(font))
        {
            // Built in, and taking no more memory to load.
            ctx.OperandStack.Push(2L);
            ctx.OperandStack.Push(0L);
            ctx.OperandStack.Push(true);
            return;
        }
        ctx.OperandStack.Push(false);
    }

    private static void OpResourceForall(PsExecutionContext ctx, PsInterpreter interpreter)
    {
        // Deviation from the original, which visited nothing: template proc scratch category.
        var category = CoerceKey(ctx.OperandStack.Pop());
        var scratch = ctx.OperandStack.Pop() as PsString ?? throw new PsTypeError("resourceforall expects string");
        var proc = ctx.OperandStack.Pop() as PsProcedure ?? throw new PsTypeError("resourceforall expects procedure");
        var template = ctx.OperandStack.Pop() as PsString ?? throw new PsTypeError("resourceforall expects template string");
        var keys = new List<object>();
        if (ResourceStore(ctx).TryGetValue(category, out var defined))
            keys.AddRange(defined.Items.Keys);
        if (category is "Font")
        {
            if (ctx.Systemdict.Get("FontDirectory") is PsDict directory)
                keys.AddRange(directory.Items.Keys);
            keys.AddRange(Fonts.FontResolver.StandardFontNames);
        }
        else if (category is "Encoding")
        {
            keys.AddRange(EncodingArrays);
        }
        else if (category is "Filter")
        {
            keys.AddRange(FilterNames);
        }
        string pattern = template.Text;
        foreach (var key in keys.Distinct(PsKeyComparer.Instance).ToArray())
        {
            string text = key is string s ? s : FormatPsValue(key);
            if (!Matches(pattern, text))
                continue;
            if (text.Length > scratch.Length)
                throw new PsRangeError("resourceforall scratch string too small");
            Py.Latin1.GetBytes(text).CopyTo(scratch.Writable());
            ctx.OperandStack.Push(scratch.Slice(0, text.Length));
            interpreter.ExecuteProcedure(proc, ctx);
            if (Exited(ctx))
                break;
        }
    }

    /// <summary>A template of <c>filenameforall</c> and <c>resourceforall</c>: * any characters, ? one,
    /// \ the next character itself.</summary>
    internal static bool Matches(string template, string text)
    {
        int t = 0, i = 0, star = -1, retry = 0;
        while (i < text.Length)
        {
            if (t < template.Length && template[t] == '*')
            {
                star = ++t;
                retry = i;
                continue;
            }
            bool quoted = t + 1 < template.Length && template[t] == '\\';
            if (t < template.Length && (quoted ? template[t + 1] == text[i] : template[t] == '?' || template[t] == text[i]))
            {
                t += quoted ? 2 : 1;
                i++;
                continue;
            }
            if (star < 0)
                return false;
            t = star;
            i = ++retry;
        }
        while (t < template.Length && template[t] == '*')
            t++;
        return t == template.Length;
    }





    private static void OpSetUserParams(PsExecutionContext ctx)
    {
        if (ctx.OperandStack.Pop() is not PsDict value)
            throw new PsTypeError("setuserparams expects dictionary");
        if (ctx.Systemdict.Get("__userparams__") is not PsDict parameters)
        {
            parameters = new PsDict();
            ctx.Systemdict.Items["__userparams__"] = parameters;
        }
        foreach (var (k, v) in value.Items.ToList())
            parameters.Items[k] = v;
    }

    internal static Dictionary<string, object?> FilterParamsToDict(PsDict value)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, raw) in value.Items)
            result[key as string ?? PsOps.Str(key)] = ToFilterParam(raw);
        return result;
    }

    private static object? ToFilterParam(object? value) => value switch
    {
        PsName n => n.Value,
        PsString s => s.Value,
        PsArray a => a.Items.Select(ToFilterParam).ToList(),
        PsDict d => FilterParamsToDict(d),
        _ => value,
    };

    internal static double PopNumber(PsExecutionContext ctx)
    {
        var value = ctx.OperandStack.Pop();
        if (PsOps.IsNumeric(value))
            return PsOps.ToDouble(value);
        throw new PsTypeError("number expected");
    }

    internal static long PopInt(PsExecutionContext ctx) => CoerceInt(ctx.OperandStack.Pop());

    internal static long CoerceInt(object? value)
    {
        if (value is PsName n)
            value = n.Value;
        switch (value)
        {
            case bool b:
                return b ? 1 : 0;
            case long l:
                return l;
            case int i:
                return i;
            case double d:
                return Py.Int(d);
            case string s:
            {
                string text = Py.Strip(s);
                long? radix = ParseRadixIntegerText(text);
                if (radix is not null)
                    return radix.Value;
                if (Py.TryInt(text, 10, out long parsed))
                    return parsed;
                throw new PsTypeError("integer expected");
            }
        }
        throw new PsTypeError("integer expected");
    }

    /// <summary>The dictionary key a value stands for (<c>_coerce_key</c>).</summary>
    internal static object CoerceKey(object? value) => value switch
    {
        PsName n => n.Value,
        PsOperator o => o.Name,
        PsString s => s.Text,
        string s => s,
        bool b => b,
        long l => l,
        int i => (long)i,
        double d => Math.Floor(d) == d && !double.IsInfinity(d) ? Py.Int(d) : d,
        // Deviation from the original, which took only names, strings and numbers: any object but
        // null can be a key (PLRM 3.3.10); an array or a dictionary is itself, not its elements.
        null => throw new PsTypeError("key expected"),
        _ => value,
    };

    internal static bool PopBool(PsExecutionContext ctx)
    {
        var value = ctx.OperandStack.Pop();
        if (value is bool b)
            return b;
        if (PsOps.IsNumeric(value))
            return PsOps.ToDouble(value) != 0;
        throw new PsTypeError("boolean expected");
    }

    internal static string FormatPsValue(object? value)
    {
        switch (value)
        {
            case bool b:
                return b ? "true" : "false";
            case long l:
                return Py.Str(l);
            case double d:
            {
                // Deviation from the original, which dropped the point from whole reals: it is
                // what tells a real from an integer.
                string text = Py.FormatG(d, 6);
                return text.Contains('.') || text.Contains('e') || text.Contains('n') ? text : text + ".0";
            }
            case PsName n:
                return n.Value;
            case PsOperator op:
                return op.Name;
            case PsString s:
                return s.Text;
            case string s:
                return s;
        }
        return "--nostringval--";
    }

    private static long? ParseRadixIntegerText(string text)
    {
        long sign = 1;
        string body = text;
        if (body.StartsWith('+'))
        {
            body = body[1..];
        }
        else if (body.StartsWith('-'))
        {
            sign = -1;
            body = body[1..];
        }
        int hash = body.IndexOf('#', StringComparison.Ordinal);
        if (hash < 0)
            return null;
        string baseText = body[..hash];
        string numberText = body[(hash + 1)..];
        if (baseText.Length == 0 || numberText.Length == 0 || !Py.TryInt(baseText, 10, out long radix) || radix < 2 || radix > 36)
            return null;
        if (!Py.TryInt(numberText, (int)radix, out long number))
            return null;
        return radix != 10 && number is > int.MaxValue and <= uint.MaxValue ? unchecked((int)(uint)number) : sign * number;
    }

    internal static Dictionary<object, PsDict> ResourceStore(PsExecutionContext ctx)
    {
        if (ctx.Systemdict.Get("__resources__") is Dictionary<object, PsDict> existing)
            return existing;
        var resources = new Dictionary<object, PsDict>(PsKeyComparer.Instance);
        ctx.Systemdict.Items["__resources__"] = resources;
        return resources;
    }
}
