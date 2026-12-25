// Ported from ps/interpreter.py.

using XRay.PS.Internal;

namespace XRay.PS.PostScript;

/// <summary>Executes PostScript objects against a registry of operators.</summary>
public sealed class PsInterpreter(OperatorRegistry operators)
{
    // The original ran on the Python call stack, so very deep procedure nesting failed with a
    // RecursionError at about a thousand frames. The port counts the equivalent frames, so that a
    // runaway recursion fails the same way and never overflows the CLR stack. Every context a thread
    // runs counts in the same place; the context keeps it at hand, for finding it takes a while.
    [ThreadStatic]
    private static CallDepth? t_calls;

    private static CallDepth Calls => t_calls ??= new CallDepth();

    /// <summary>The default frame budget. Deviation from the original, whose recursion limit left
    /// room for about 160 nested calls: programs that draw recursively go deeper, and PostScript
    /// interpreters allow thousands.</summary>
    internal const int MaxDepth = 20_000;

    /// <summary>The key under which the active tokenizer is published in systemdict.</summary>
    public const string TokenizerKey = "__tokenizer__";

    public OperatorRegistry Operators => operators;

    /// <summary>Parses and executes a PostScript byte stream.</summary>
    public void Execute(byte[] data, PsExecutionContext ctx)
    {
        ctx.Dsc = DscMetadata.Parse(data);
        var tokenizer = new PsTokenizer(data);
        var calls = Calls;
        var outerCalls = ctx.Calls;
        int savedMaxDepth = calls.Max;
        calls.Max = ctx.Limits.MaxExecutionDepth == 0 ? MaxDepth : ctx.Limits.MaxExecutionDepth;
        ctx.Calls = calls;
        using var guard = Guard.Begin(ctx.CancellationToken, ctx.Limits.MaxMemoryBytes, watchHeap: true);
        try
        {
            RunSource(new PsBytesSource(tokenizer), ctx, ctx.SuppressErrors);
            ThrowIfExitPending(ctx);
        }
        catch (PsQuit)
        {
        }
        finally
        {
            calls.Max = savedMaxDepth;
            ctx.Calls = outerCalls;
        }
    }

    // How many errors one page may have before the rest of it is given up. Data left in the
    // program by an error (an image nobody read) scans as one undefined name after another.
    private const int MaxErrorsPerPage = 50;

    /// <summary>Executes a file (deviation from the original, which ran only the program itself).</summary>
    internal void ExecuteSource(PsFileSource source, PsExecutionContext ctx)
    {
        var calls = ctx.Calls ?? Calls;
        Enter(calls);
        try
        {
            RunSource(source, ctx, suppress: false);
        }
        finally
        {
            calls.Depth--;
        }
    }

    private void RunSource(PsFileSource source, PsExecutionContext ctx, bool suppress)
    {
        var tokenizer = source.Reader;
        var parser = new PsParser(tokenizer) { MaxNesting = ctx.Limits.MaxNestingDepth };
        var outer = ctx.CurrentSource;
        ctx.CurrentSource = source;
        ctx.Systemdict.Items.TryGetValue(TokenizerKey, out var previous);
        ctx.Systemdict.Items[TokenizerKey] = tokenizer;
        int suppressed = 0;
        int onPage = 0;
        int page = ctx.PagesShown;
        try
        {
            while (!ctx.ExitPending)
            {
                int operands = ctx.OperandStack.Count;
                int dictionaries = ctx.DictionaryStack.Count;
                int graphicsStates = ctx.GraphicsStateStack.Count;
                object? obj = null;
                try
                {
                    int immediate = parser.ImmediateNames;
                    obj = parser.ParseObject();
                    if (ReferenceEquals(obj, PsParser.EndOfInput))
                        break;
                    if (parser.ImmediateNames != immediate)
                        obj = ResolveImmediateNames(obj, ctx);
                    ExecuteObject(obj, ctx);
                    if (suppress)
                        ThrowIfExitPending(ctx);
                }
                catch (Exception ex) when (suppress && IsRecoverable(ex))
                {
                    ctx.Warnings?.Add(new ConversionWarning("ps", ErrorCode(ex), ex.Message, PageNumber(ctx)));
                    // A runaway job (limit, too many errors) cannot be resumed.
                    if (ex is PsResourceLimitError || ++suppressed > ctx.Limits.MaxSuppressedErrors)
                        break;
                    if (page != ctx.PagesShown)
                    {
                        page = ctx.PagesShown;
                        onPage = 0;
                    }
                    if (++onPage >= MaxErrorsPerPage)
                    {
                        onPage = 0;
                        if (!SkipToEndOfPage(parser, ctx, ref suppressed))
                            break;
                        continue;
                    }
                    // Go on with the next object of the program, on the same page, without what
                    // the object that failed left behind (see PdfSaveOptions.SuppressErrors).
                    ctx.ExitPending = false;
                    ctx.InErrorHandler = false;
                    TrimTo(ctx.OperandStack, operands);
                    // A file that is not there counts as an empty one: a save object is often below its name.
                    if (obj is PsName { Value: "run" } && ErrorCode(ex) == "undefinedfilename")
                        TrimTo(ctx.OperandStack, operands - 1);
                    TrimTo(ctx.DictionaryStack, dictionaries);
                    while (ctx.GraphicsStateStack.Count > graphicsStates && operators.Get("grestore") is { } grestore)
                        grestore.Fn(ctx);
                }
            }
        }
        finally
        {
            ctx.CurrentSource = outer;
            if (previous is null)
                ctx.Systemdict.Items.Remove(TokenizerKey);
            else
                ctx.Systemdict.Items[TokenizerKey] = previous;
        }
    }

    private static void TrimTo<T>(PsStack<T> stack, int count)
    {
        if (stack.Count > count)
            stack.Items.RemoveRange(count, stack.Count - count);
    }

    private static void ThrowIfExitPending(PsExecutionContext ctx)
    {
        if (!ctx.ExitPending)
            return;
        ctx.ExitPending = false;
        throw new PsError("invalidexit", "exit outside of loop");
    }

    private static bool IsRecoverable(Exception ex) => ex is PsError or HostErrorException or InvalidOperationException
        or ArgumentException or IndexOutOfRangeException or InvalidCastException or OverflowException or FormatException
        or KeyNotFoundException or NullReferenceException or DivideByZeroException or NotSupportedException or InvalidDataException;

    /// <summary>The PostScript name of an error (PLRM 3.11).</summary>
    private static string ErrorName(Exception ex) => ex switch
    {
        PsError e => e.Code,
        HostErrorException { Kind: "ZeroDivisionError" or "OverflowError" } => "undefinedresult",
        HostErrorException { Kind: "TypeError" } => "typecheck",
        HostErrorException { Kind: "RecursionError" } => "execstackoverflow",
        HostErrorException { Kind: "MemoryError" } => "VMerror",
        HostErrorException { Kind: "zlib.error" } => "ioerror",
        _ => "rangecheck",
    };

    private static string ErrorCode(Exception ex) => ex switch
    {
        PsError e => e.Code,
        HostErrorException h => h.Kind,
        _ => ex.GetType().Name,
    };

    private static int? PageNumber(PsExecutionContext ctx) =>
        ctx.Extras.TryGetValue(PageCounterKey, out var v) && v is int n ? n : null;

    /// <summary>The key under which showpage handling may publish the number of the page being drawn.</summary>
    internal const string PageCounterKey = "__page_number__";

    // After many errors the rest of the page is not trustworthy: skip source objects up to the
    // next showpage, run that one so the page is closed, and resume after it. A job without
    // another showpage ends here, and the page drawn so far is what the caller gets.
    private bool SkipToEndOfPage(PsParser parser, PsExecutionContext ctx, ref int suppressed)
    {
        while (true)
        {
            ctx.CancellationToken.ThrowIfCancellationRequested();
            object? obj;
            try
            {
                obj = parser.ParseObject();
            }
            catch (PsError ex)
            {
                ctx.Warnings?.Add(new ConversionWarning("ps", ex.Code, ex.Message, PageNumber(ctx)));
                if (++suppressed > ctx.Limits.MaxSuppressedErrors)
                    return false;
                continue;
            }
            if (ReferenceEquals(obj, PsParser.EndOfInput))
                return false;
            if (obj is PsName { Literal: false, Value: "showpage" } or PsOperator { Name: "showpage" })
            {
                try
                {
                    ExecuteObject(obj, ctx);
                }
                catch (Exception ex) when (IsRecoverable(ex))
                {
                    ctx.Warnings?.Add(new ConversionWarning("ps", ErrorCode(ex), ex.Message, PageNumber(ctx)));
                }
                return true;
            }
        }
    }

    // Deviation from the original (see PsImmediateName): substitutes the value of every //name in
    // a just-parsed object, looked up the way a name is executed: dictionaries, then operators.
    // A name with no value is left as an executable name, to fail (or not) when it runs.
    internal object? ResolveImmediateNames(object? obj, PsExecutionContext ctx)
    {
        switch (obj)
        {
            case PsImmediateName immediate:
                if (LookupDict(immediate.Value, ctx, out var value))
                    return value;
                if (operators.Get(immediate.Value) is not null || operators.GetFallback(immediate.Value) is not null)
                    return new PsOperator(immediate.Value);
                return new PsName(immediate.Value);
            case PsProcedure proc:
                var items = proc.Items;
                for (int i = 0; i < items.Count; i++)
                    items[i] = ResolveImmediateNames(items[i], ctx);
                return proc;
            default:
                return obj;
        }
    }

    /// <summary>Executes already-parsed objects in sequence.</summary>
    public void ExecuteObjects(IEnumerable<object?> objects, PsExecutionContext ctx)
    {
        foreach (var obj in objects)
            ExecuteObject(obj, ctx);
    }

    /// <summary>Counts one unit of work against the limits and polls the cancellation token.
    /// Called for every executed object and procedure call, so every loop construct (an empty
    /// <c>{} loop</c> included) passes through it.</summary>
    private static void Tick(PsExecutionContext ctx)
    {
        long n = ++ctx.OperatorCount;
        var limits = ctx.Limits;
        if (n > limits.MaxOperators)
            throw new PsResourceLimitError($"operator limit of {limits.MaxOperators} exceeded");
        if (ctx.OperandStack.Items.Count > limits.MaxOperandStackDepth)
            throw new PsResourceLimitError($"operand stack deeper than {limits.MaxOperandStackDepth}");
        if ((n & 0xFF) != 0)
            return;
        ctx.CancellationToken.ThrowIfCancellationRequested();
        if ((n & 0xFFFF) == 0)
            CheckHeap(ctx);
    }

    private static void CheckHeap(PsExecutionContext ctx)
    {
        if (ctx.Limits.MaxMemoryBytes is not { } max)
            return;
        long now = GC.GetTotalMemory(false);
        if (ctx.HeapBaseline < 0)
        {
            ctx.HeapBaseline = now;
            return;
        }
        if (now - ctx.HeapBaseline <= max)
            return;
        // The number includes garbage not yet collected: confirm after a collection.
        if (GC.GetTotalMemory(true) - ctx.HeapBaseline > max)
            throw new PsResourceLimitError($"memory limit of {max} bytes exceeded");
    }

    /// <summary>Executes one object as the scanner or a procedure body delivers it: executable
    /// names, operators, strings and files run, everything else (procedures included) is pushed.</summary>
    public void ExecuteObject(object? obj, PsExecutionContext ctx)
    {
        Tick(ctx);
        var calls = ctx.Calls ?? Calls;
        Enter(calls);
        try
        {
            if (obj is PsName name)
            {
                if (name.Literal)
                    ctx.OperandStack.Push(obj);
                else
                    ExecuteName(name.Value, ref name.Slot, ctx);
            }
            else if (obj is PsOperator op)
            {
                ExecuteOperator(op.Name, operators.Resolve(op), ctx);
            }
            else if (obj is PsString { Executable: true } or PsFile { Executable: true })
            {
                Invoke(obj, ctx);
            }
            else
            {
                ctx.OperandStack.Push(obj);
            }
        }
        catch (PsError ex) when (ctx.ErrorHandler is not null)
        {
            ctx.ErrorHandler(ex);
        }
        catch (Exception ex) when (HasProgramHandler(ex, ctx, out _))
        {
            RunProgramHandler(ex, obj, ctx);
        }
        finally
        {
            calls.Depth--;
        }
    }

    /// <summary>Records an error in <c>$error</c> once, and tells whether the program replaced the
    /// procedure <c>errordict</c> holds for it (deviation from the original, which did neither).</summary>
    private static bool HasProgramHandler(Exception ex, PsExecutionContext ctx, out PsProcedure? handler)
    {
        handler = null;
        if (ex is PsStopError or PsResourceLimitError or OperationCanceledException or PsQuit || !IsRecoverable(ex))
            return false;
        string name = ErrorName(ex);
        if (ctx.InErrorHandler || ctx.Systemdict.Get("errordict") is not PsDict errordict)
            return false;
        if (!ReferenceEquals(ctx.ReportedError, ex))
        {
            ctx.ReportedError = ex;
            if (ctx.Systemdict.Get("$error") is PsDict record)
            {
                record.Items["newerror"] = true;
                record.Items["errorname"] = new PsName(name, true);
                record.Items["errorinfo"] = null;
                record.Items["ostack"] = new PsArray(ctx.OperandStack.Items.TakeLast(500).ToList());
            }
            handler = errordict.Get(name) as PsProcedure;
            return handler is not null and not { Items: [PsName { Value: "stop" }] };
        }
        return false;
    }

    private void RunProgramHandler(Exception ex, object? command, PsExecutionContext ctx)
    {
        if ((ctx.Systemdict.Get("errordict") as PsDict)?.Get(ErrorName(ex)) is not PsProcedure handler)
            return;
        ctx.OperandStack.Push(command);
        ctx.InErrorHandler = true;
        try
        {
            ExecuteProcedure(handler, ctx);
        }
        finally
        {
            ctx.InErrorHandler = false;
        }
    }

    /// <summary>Executes an object the way <c>exec</c> does, or a name that has it for its value:
    /// procedures run too.</summary>
    internal void Invoke(object? value, PsExecutionContext ctx)
    {
        switch (value)
        {
            case PsProcedure proc:
                ExecuteProcedure(proc, ctx);
                return;
            case PsOperator op:
                ExecuteOperator(op.Name, operators.Resolve(op), ctx);
                return;
            case PsName { Literal: false } name:
                ExecuteName(name.Value, ref name.Slot, ctx);
                return;
            case PsString { Executable: true } text:
                ExecuteSource(new PsBytesSource(new PsTokenizer(text.Value)), ctx);
                return;
            case PsFile { Executable: true } file:
                if (file.Source is { Closed: false } source && !ReferenceEquals(source, ctx.CurrentSource))
                    ExecuteSource(source, ctx);
                return;
        }
        ctx.OperandStack.Push(value);
    }

    /// <summary>Calls the procedure of a data source or a filter for its next string.</summary>
    internal PsString CallDataSource(PsProcedure proc, PsExecutionContext ctx)
    {
        Guard.Check();
        int depth = ctx.OperandStack.Count;
        ExecuteProcedure(proc, ctx);
        if (ctx.OperandStack.Count <= depth || ctx.OperandStack.Pop() is not PsString chunk)
            throw new PsTypeError("data source procedure must return a string");
        return chunk;
    }

    /// <summary>Executes a procedure's items in order.</summary>
    public void ExecuteProcedure(PsProcedure proc, PsExecutionContext ctx)
    {
        Tick(ctx);
        // The caller may be on an ordinary stack rather than the one of RunWithLargeStack.
        if (!System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
            throw new HostErrorException("RecursionError", "maximum recursion depth exceeded");
        var calls = ctx.Calls ?? Calls;
        Enter(calls);
        try
        {
            // The original iterated the live list, so a procedure that grows itself sees its
            // new items; index-based iteration keeps that.
            var items = proc.Items;
            for (int i = 0; i < items.Count && !ctx.ExitPending; i++)
                ExecuteObject(items[i], ctx);
        }
        finally
        {
            calls.Depth--;
        }
    }

    /// <summary>Looks a name up on the dictionary stack, then among the operators, and executes
    /// its value.</summary>
    /// <remarks>Deviation from the original, which took an operator before any dictionary: the
    /// operators live in <c>systemdict</c>, at the bottom of the dictionary stack (PLRM 3.4), so a
    /// program's own definition of a name wins, whatever the name.</remarks>
    public void ExecuteName(string name, PsExecutionContext ctx)
    {
        int slot = -1;
        ExecuteName(name, ref slot, ctx);
    }

    private void ExecuteName(string name, ref int slot, PsExecutionContext ctx)
    {
        var calls = ctx.Calls ?? Calls;
        Enter(calls);
        try
        {
            if (LookupDict(name, ref slot, ctx, out var value))
                Invoke(value, ctx);
            else
                ExecuteOperator(name, ctx);
        }
        finally
        {
            calls.Depth--;
        }
    }

    /// <summary>Executes a built-in operator, whatever the program defined under its name.</summary>
    internal void ExecuteOperator(string name, PsExecutionContext ctx) =>
        ExecuteOperator(name, operators.Get(name) ?? operators.GetFallback(name), ctx);

    private static void ExecuteOperator(string name, OperatorEntry? entry, PsExecutionContext ctx)
    {
        if (entry is null)
        {
            var undefined = new PsUndefinedError($"undefined name {name}");
            ctx.RestoredFor = undefined;
            throw undefined;
        }
        if (ctx.OperandStack.Count < entry.MinOperands)
        {
            var underflow = PsRangeError.Underflow($"stack underflow for operator {name}");
            ctx.RestoredFor = underflow;
            throw underflow;
        }
        // The operator's own frames (the registered lambda and its function).
        var calls = ctx.Calls ?? Calls;
        Enter(calls);
        Enter(calls);
        var operands = ctx.OperandStack;
        var checkpoint = operands.Checkpoint();
        try
        {
            entry.Fn(ctx);
        }
        catch (Exception ex) when (PutOperandsBack(ex, ctx, operands, checkpoint))
        {
            throw;
        }
        finally
        {
            calls.Depth -= 2;
        }
    }

    // A filter that is always false: it runs where the error was raised, before anything handles
    // it, and only the innermost operator is the one that failed.
    private static bool PutOperandsBack(Exception ex, PsExecutionContext ctx, PsStack<object?> operands, (int, long) checkpoint)
    {
        if (ReferenceEquals(ctx.RestoredFor, ex))
            return false;
        ctx.RestoredFor = ex;
        if (ex is not PsStopError)
            operands.Rewind(checkpoint);
        return false;
    }

    private static void Enter(CallDepth calls)
    {
        if (++calls.Depth > calls.Max)
        {
            calls.Depth--;
            throw new HostErrorException("RecursionError", "maximum recursion depth exceeded");
        }
    }

    /// <summary>Runs an action with extra frames counted against the recursion budget, for
    /// operators that recurse through helper calls.</summary>
    internal static void CountFrames(int frames, Action action)
    {
        var calls = Calls;
        for (int i = 0; i < frames; i++)
            Enter(calls);
        try
        {
            action();
        }
        finally
        {
            calls.Depth -= frames;
        }
    }

    internal static bool LookupDict(string name, PsExecutionContext ctx, out object? value)
    {
        int slot = -1;
        return LookupDict(name, ref slot, ctx, out value);
    }

    private static bool LookupDict(string name, ref int slot, PsExecutionContext ctx, out object? value)
    {
        var items = ctx.DictionaryStack.Items;
        for (int i = items.Count - 1; i >= 0; i--)
        {
            if (items[i].TryGet(name, ref slot, out value))
                return true;
        }
        value = null;
        return false;
    }

    /// <summary>Runs work on a thread with a large stack so that the frame budget, not the CLR
    /// stack, is what limits recursion.</summary>
    internal static T RunWithLargeStack<T>(Func<T> work, CancellationToken token = default, long? maxAllocation = null)
    {
        T result = default!;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var guard = Guard.Begin(token, maxAllocation);
                result = work();
            }
            catch (Exception ex)
            {
                error = ex;
            }
        }, 512 * 1024 * 1024);
        thread.Start();
        thread.Join();
        if (error is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
        return result;
    }
}

/// <summary>How deep a thread is in the frames of the programs it executes, and how deep it may go.</summary>
internal sealed class CallDepth
{
    public int Depth;
    public int Max = PsInterpreter.MaxDepth;
}
