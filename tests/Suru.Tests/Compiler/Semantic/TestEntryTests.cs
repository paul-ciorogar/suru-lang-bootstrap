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
    //
    // A run has no caller, so a parameter nobody mocked is undefined. That is no error; the
    // names are what a run stopped on an undefined condition tells you to mock.

    [Fact]
    public void AParameterMockedBeforeItIsReadIsDefined()
    {
        var entry = Prepared(
            """
            fn price(qty i64) i64 {
              #mock qty: 3
              return qty * 2
            }
            """,
            "price");

        Assert.Empty(entry.Unmocked);
    }

    [Fact]
    public void AParameterThatIsNeverReadIsNotNamed()
    {
        Assert.Empty(Prepared("fn f(n i64) void { }", "f").Unmocked);
    }

    [Fact]
    public void AParameterReadBeforeItIsMockedIsUnmocked()
    {
        var entry = Prepared(
            """
            fn price(qty i64) i64 {
              let total i64: qty * 2
              #mock qty: 3
              return total
            }
            """,
            "price");

        Assert.Equal(["qty"], entry.Unmocked);
    }

    // A mock in an arm runs on only some paths.
    [Fact]
    public void AMockInsideABlockDoesNotCount()
    {
        var entry = Prepared(
            """
            fn f(n i64) void {
              if true {
                #mock n: 1
              }
              #view n:
            }
            """,
            "f");

        Assert.Equal(["n"], entry.Unmocked);
    }

    [Fact]
    public void AMockWhoseValueReadsTheParameterIsARead()
    {
        Assert.Equal(["n"], Prepared("fn f(n i64) void {\n  #mock n: n + 1\n}", "f").Unmocked);
    }

    [Fact]
    public void EachUnmockedParameterIsNamedInOrder()
    {
        Assert.Equal(["a", "b"], Prepared("fn f(a i64, b i64) i64 {\n  return b + a\n}", "f").Unmocked);
    }

    // Only the function under test has no caller: a callee's parameters are passed to it.
    [Fact]
    public void ACalleesParametersNeedNoMock()
    {
        var entry = Prepared(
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

        Assert.Empty(entry.Unmocked);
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
