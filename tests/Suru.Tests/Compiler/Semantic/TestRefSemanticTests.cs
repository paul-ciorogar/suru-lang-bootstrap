using Suru.Compiler;

namespace Suru.Tests.Compiler.Semantic;

/// <summary>
/// <c>#save</c>, <c>#load</c> and <c>#spec</c>: where one may be written, and what a callee's
/// <c>price::bulk</c> must name. Nothing here saves or loads; that is a run's.
/// </summary>
public class TestRefSemanticTests
{
    private static IReadOnlyList<string> Analyze(string text) => Source.Analyze(text, BuildMode.Test);

    private static string Error(int line, int column, string message) =>
        $"{Source.Path}({line},{column}): {message}";

    // ---- where it is written ----

    [Theory]
    [InlineData("save")]
    [InlineData("load")]
    [InlineData("spec")]
    public void IsAcceptedAsTheFirstLineOfABody(string keyword)
    {
        Assert.Empty(Analyze($"fn price() void {{\n  #{keyword} bulk\n  printLn(1)\n}}"));
    }

    [Fact]
    public void IsAcceptedInANestedFunction()
    {
        Assert.Empty(Analyze(
            """
            fn outer() void {
              fn helper() void {
                #spec bulk
              }
              helper()
            }
            """));
    }

    [Fact]
    public void IsRejectedBelowTheFirstLine()
    {
        Assert.Equal(
            [Error(3, 3, "'#save' must be the first line of the function's body")],
            Analyze("fn price() void {\n  let x i64: 1\n  #save bulk\n}"));
    }

    [Fact]
    public void IsRejectedInsideABlock()
    {
        // The block is the body's first line, but the directive is not: it would read as scoped.
        Assert.Equal(
            [Error(3, 5, "'#load' must be the first line of the function's body")],
            Analyze("fn price() void {\n  {\n    #load bulk\n  }\n}"));
    }

    [Fact]
    public void IsRejectedInsideAnArm()
    {
        Assert.Equal(
            [Error(3, 5, "'#spec' must be the first line of the function's body")],
            Analyze("fn price() void {\n  if true {\n    #spec bulk\n  }\n}"));
    }

    [Fact]
    public void AFunctionHoldsAtMostOne()
    {
        Assert.Equal(
            [Error(3, 3, "a function holds at most one '#save', '#load' or '#spec'")],
            Analyze("fn price() void {\n  #spec bulk\n  #save single\n}"));
    }

    [Fact]
    public void IsRejectedAtFileLevel()
    {
        Assert.Equal(
            [Error(1, 1, "a directive can only appear inside a function")],
            Analyze("#save bulk\nfn price() void {}"));
    }

    // ---- a callee's root ----

    private const string PassedThrough =
        """
        fn price() i64 {
          #mock tax() pass
          return tax()
        }
        fn tax() i64 {
          #save price::bulk
          return 1
        }
        """;

    [Fact]
    public void AcceptsACalleeThatIsPassedThrough()
    {
        Assert.Empty(Analyze(PassedThrough));
    }

    [Fact]
    public void AcceptsACalleeReachedThroughTwoPasses()
    {
        // The key is the root test at every depth, never the function that passed into it.
        Assert.Empty(Analyze(
            """
            fn price() i64 {
              #mock tax() pass
              return tax()
            }
            fn tax() i64 {
              #mock rate() pass
              return rate()
            }
            fn rate() i64 {
              #spec price::bulk
              return 2
            }
            """));
    }

    [Fact]
    public void AcceptsANestedRoot()
    {
        Assert.Empty(Analyze(
            """
            fn outer() void {
              fn helper() i64 {
                #mock tax() pass
                return tax()
              }
              printLn(helper())
            }
            fn tax() i64 {
              #load outer.helper::bulk
              return 1
            }
            """));
    }

    [Fact]
    public void RejectsARootThatIsNoFunction()
    {
        Assert.Equal(
            [Error(2, 9, "'#save cost::bulk': no function 'cost' in test.suru")],
            Analyze("fn tax() i64 {\n  #save cost::bulk\n  return 1\n}"));
    }

    [Fact]
    public void RejectsARootThatNamesTwoFunctions()
    {
        Assert.Equal(
            [Error(10, 9, "'#spec outer.helper::bulk': 'outer.helper' names more than one function")],
            Analyze(
                """
                fn outer() void {
                  {
                    fn helper() void {}
                  }
                  {
                    fn helper() void {}
                  }
                }
                fn tax() i64 {
                  #spec outer.helper::bulk
                  return 1
                }
                """));
    }

    [Fact]
    public void RejectsARootThatIsTheFunctionItself()
    {
        Assert.Equal(
            [Error(2, 9, "'#save price::bulk' is in 'price' itself; write '#save bulk'")],
            Analyze("fn price() void {\n  #save price::bulk\n}"));
    }

    [Fact]
    public void RejectsACalleeThatIsNotPassedThrough()
    {
        Assert.Equal(
            [Error(5, 3, "'#save price::bulk': 'tax' is not passed through from 'price', so its directives never run in price's tests")],
            Analyze(PassedThrough.Replace("  #mock tax() pass\n", "")));
    }

    [Fact]
    public void NamesANestedCalleeByItsQualifiedName()
    {
        Assert.Equal(
            [Error(7, 5, "'#spec price::bulk': 'outer.helper' is not passed through from 'price', so its directives never run in price's tests")],
            Analyze(
                """
                fn price() void {
                  printLn(1)
                }
                fn outer() void {
                  helper()
                  fn helper() void {
                    #spec price::bulk
                  }
                }
                """));
    }

    [Fact]
    public void ChecksTheCallGraphOnlyInACleanFile()
    {
        // 'tax(1)' has the wrong arity; whether 'tax' is passed through is not asked of a broken call.
        Assert.Equal(
            [Error(3, 10, "'tax' expects 0 arguments, got 1")],
            Analyze(PassedThrough.Replace("return tax()", "return tax(1)")));
    }
}
