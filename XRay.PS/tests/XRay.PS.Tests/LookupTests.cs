// The interpreter remembers where it found a name and what an operator stood for. These programs
// change either after it was looked up once. Every program of the theory was also run through
// Ghostscript with the same result.

using XRay.PS.PostScript;

namespace XRay.PS.Tests;

public class LookupTests
{
    [Theory]
    // A dictionary begun later hides the name, one that has something else in the same place does not.
    [InlineData("/x 1 def /p {x} def p 5 dict begin /x 2 def p end p", "1 2 1")]
    [InlineData("/x 1 def /p {x} def p 5 dict begin /y 2 def p /x 3 def p end p", "1 1 3 1")]
    [InlineData("/d 3 dict def /p {/n exch def n} def 1 p d begin /z 0 def 2 p end n d /n get", "1 2 1 2")]
    // Removing a name moves the ones after it.
    [InlineData("/a 1 def /b 2 def /c 3 def /p {c} def p currentdict /a undef p /c 4 def p b", "3 3 4 2")]
    [InlineData("/a 1 def /b 2 def /p {/b 5 def} def p currentdict /a undef /c 6 def p b c", "5 6")]
    [InlineData("/x 1 def /p {x} def p currentdict /x undef {p} stopped /r exch def clear r", "true")]
    // So does restore, which puts the entries back.
    [InlineData("/x 1 def /p {x} def p save /y 5 def /x 2 def p exch restore p", "1 2 1")]
    // A bound procedure keeps its operators, another takes what is defined when it runs.
    [InlineData("/p {3 4 add} bind def p /add {mul} def p 3 4 add", "7 7 12")]
    [InlineData("/p {3 4 add} def p /add {mul} def p", "7 12")]
    // Characters that source and target share.
    [InlineData("/s (abcdef) def s 1 s 0 4 getinterval putinterval s", "(aabcdf)")]
    [InlineData("/s (abcdef) def s 0 s 2 4 getinterval putinterval s", "(cdefef)")]
    // Around the ends of the integers that are shared.
    [InlineData("1022 1 1025 {} for -127 -1 -130 {} for 1023 1 add -128 1 sub", "1022 1023 1024 1025 -127 -128 -129 -130 1024 -129")]
    [InlineData("(\\377) 0 get 255 eq 1 2 lt 2 1 lt", "true true false")]
    public void Names_are_found_where_they_are_now(string program, string expected) => LanguageTests.Leaves(program, expected);

    [Fact]
    public void An_operator_registered_again_replaces_the_one_that_ran()
    {
        var registry = new OperatorRegistry();
        BaseOperators.Register(registry);
        var interpreter = new PsInterpreter(registry);
        var ctx = PsPipeline.CreateDefaultContext();
        var op = new PsOperator("add");
        void Run()
        {
            ctx.OperandStack.Push(3L);
            ctx.OperandStack.Push(4L);
            interpreter.ExecuteObject(op, ctx);
        }

        Run();
        registry.Register("add", c => c.OperandStack.Push("other"));
        Run();
        // The same object in the hands of another interpreter.
        var second = new OperatorRegistry();
        second.RegisterFallback("add", c => c.OperandStack.Push("fallback"));
        new PsInterpreter(second).ExecuteObject(op, ctx);
        Assert.Equal([7L, 3L, 4L, "other", "fallback"], ctx.OperandStack.Items);
    }

    [Fact]
    public void Names_and_operators_are_equal_by_value()
    {
        var (ctx, _) = LanguageTests.Execute("/x 1 def /y 2 def /p {y} def p pop /p load 0 get");
        var used = Assert.IsType<PsName>(ctx.OperandStack.Peek());
        Assert.Equal(new PsName("y"), used);
        Assert.Equal(new PsName("y").GetHashCode(), used.GetHashCode());
        Assert.NotEqual(new PsName("y", true), used);
    }

    [Fact]
    public void A_loop_over_small_values_allocates_next_to_nothing()
    {
        static long Allocated(int times)
        {
            string program = $"/s 3 string def /p {{/n 3 def 0 1 n {{pop}} for s 1 7 put s 1 get 1 add 8 eq pop s 0 (ab) putinterval}} bind def {times} {{p}} repeat";
            long before = GC.GetAllocatedBytesForCurrentThread();
            LanguageTests.Execute(program);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Allocated(10);
        long perPass = (Allocated(20_010) - Allocated(10)) / 20_000;
        Assert.True(perPass < 100, $"{perPass} bytes in each pass");
    }
}
