using Suru.Compiler;
using Suru.Compiler.Parse.Ast;
using Suru.Compiler.Semantic;

namespace Suru.Tests.Compiler.Semantic;

/// <summary>
/// <see cref="TestEntry.Prepare"/>: which function a selector names, whether a run can call it
/// with no caller to pass its arguments, and which functions the run makes live.
/// </summary>
public class TestEntryTests
{
    private static TestEntryPoint Prepared(string text, string function) =>
        TestEntry.Prepare(Source.Analyzed(text, BuildMode.Test), function).Match(
            entry => entry,
            errors => throw new Xunit.Sdk.XunitException(
                $"expected an entry, got errors:\n{string.Join("\n", errors)}"));

    private static IReadOnlyList<string> Errors(string text, string function) =>
        TestEntry.Prepare(Source.Analyzed(text, BuildMode.Test), function).Match(
            entry => throw new Xunit.Sdk.XunitException($"expected errors, got an entry for '{entry.Name}'"),
            errors => errors);

    private static string Error(int line, int column, string message) =>
        $"{Source.Path}({line},{column}): {message}";

    // ---- which function ----

    [Fact]
    public void AFileLevelFunctionIsSelectedByName()
    {
        var entry = Prepared("fn f() void { }\nfn g() void { }", "g");

        Assert.Equal("g", entry.UnderTest.Name);
        Assert.Equal("g", entry.Name);
    }

    [Fact]
    public void ANestedFunctionIsSelectedByItsQualifiedName()
    {
        var entry = Prepared(
            """
            fn outer() void {
              fn inner() void { }
            }
            """,
            "outer.inner");

        Assert.Equal("inner", entry.UnderTest.Name);
    }

    [Fact]
    public void MainCanBeTested()
    {
        Assert.Equal("main", Prepared("fn main() void { }", "main").UnderTest.Name);
    }

    [Fact]
    public void AnUnknownFunctionIsAnError()
    {
        Assert.Equal(
            ["no function 'nope' in test.suru"],
            Errors("fn f() void { }", "nope"));
    }

    // A nested name is not found by its last segment alone.
    [Fact]
    public void ANestedFunctionIsNotFoundByItsOwnName()
    {
        Assert.Equal(
            ["no function 'inner' in test.suru"],
            Errors("fn outer() void {\n  fn inner() void { }\n}", "inner"));
    }

    // Two blocks may each declare a function of the same name, and both get the same qualified
    // name.
    [Fact]
    public void ANameThatSelectsTwoFunctionsIsAnError()
    {
        Assert.Equal(
            ["'outer.h' names more than one function in test.suru"],
            Errors(
                """
                fn outer() void {
                  {
                    fn h() void { }
                  }
                  {
                    fn h() void { }
                  }
                }
                """,
                "outer.h"));
    }

    // ---- the parameters ----

    [Fact]
    public void AParameterMockedBeforeItIsReadIsAccepted()
    {
        Prepared(
            """
            fn price(qty i64) i64 {
              #mock qty: 3
              return qty * 2
            }
            """,
            "price");
    }

    [Fact]
    public void AParameterThatIsNeverReadNeedsNoMock()
    {
        Prepared("fn f(n i64) void { }", "f");
    }

    [Fact]
    public void AParameterReadBeforeItIsMockedIsAnError()
    {
        Assert.Equal(
            [Error(2, 18,
                "'price' is under test and reads its parameter 'qty' before mocking it; " +
                "add '#mock qty: <value>' above it")],
            Errors(
                """
                fn price(qty i64) i64 {
                  let total i64: qty * 2
                  #mock qty: 3
                  return total
                }
                """,
                "price"));
    }

    // A mock in an arm runs on only some paths.
    [Fact]
    public void AMockInsideABlockDoesNotCount()
    {
        Assert.Equal(
            [Error(5, 9,
                "'f' is under test and reads its parameter 'n' before mocking it; " +
                "add '#mock n: <value>' above it")],
            Errors(
                """
                fn f(n i64) void {
                  if true {
                    #mock n: 1
                  }
                  #view n:
                }
                """,
                "f"));
    }

    [Fact]
    public void AMockWhoseValueReadsTheParameterIsARead()
    {
        Assert.Equal(
            [Error(2, 12,
                "'f' is under test and reads its parameter 'n' before mocking it; " +
                "add '#mock n: <value>' above it")],
            Errors("fn f(n i64) void {\n  #mock n: n + 1\n}", "f"));
    }

    [Fact]
    public void EachUnmockedParameterIsReported()
    {
        Assert.Equal(2, Errors("fn f(a i64, b i64) i64 {\n  return a + b\n}", "f").Count);
    }

    // Only the function under test has no caller: a callee's parameters are passed to it.
    [Fact]
    public void ACalleesParametersNeedNoMock()
    {
        Prepared(
            """
            fn g(n i64) i64 {
              return n
            }
            fn f() i64 {
              #mock g() pass
              return g(1)
            }
            """,
            "f");
    }

    // ---- the live set ----

    [Fact]
    public void ThePassedCalleesAreLiveHoweverDeep()
    {
        var entry = Prepared(
            """
            fn d() void { }
            fn b() void {
              #mock d() pass
              d()
            }
            fn c() void { }
            fn a() void {
              #mock b() pass
              b()
              c()
            }
            """,
            "a");

        Assert.Equal(["a", "b", "d"], entry.Live.Select(f => f.Name).Order());
    }

    // A nested function's 'pass' belongs to it, not to the function it is declared in.
    [Fact]
    public void ANestedFunctionsPassDoesNotMakeItsCalleeLive()
    {
        var entry = Prepared(
            """
            fn g() void { }
            fn f() void {
              fn h() void {
                #mock g() pass
                g()
              }
            }
            """,
            "f");

        Assert.Equal(["f"], entry.Live.Select(f => f.Name));
    }
}
