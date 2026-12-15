using Suru.Compiler;
using Suru.Compiler.Debug;

namespace Suru.Tests.Compiler.Semantic;

/// <summary>
/// <c>#mock f()</c>: which call each mock covers, and what the analyzer refuses. A covered call
/// shows its mock in the typed dump (<c>&lt;- #mock (line,col) kind</c>), so a test about which
/// call took which mock asserts on the whole dump.
/// </summary>
public class MockCallSemanticTests
{
    private static IReadOnlyList<string> Analyze(string text) => Source.Analyze(text, BuildMode.Test);

    private static string TypedDump(string text) =>
        AstPrinter.Print(Source.Analyzed(text, BuildMode.Test), withTypes: true);

    private static string Error(int line, int column, string message) =>
        $"{Source.Path}({line},{column}): {message}";

    // ---- what a mock covers ----

    [Fact]
    public void AValueMockCoversTheNextCall()
    {
        Assert.Equal(
            """
            Module test.suru
              FunctionDeclaration (1,1) f i64 : i64
                BlockStatement (1,12) function
                  ReturnStatement (1,14)
                    IntLiteral (1,21) 1 : i64
              FunctionDeclaration (2,1) main void : void
                BlockStatement (2,16) function
                  MockCallDirective (3,3) f() value
                    IntLiteral (3,14) 5 : i64
                  ExpressionStatement (4,3)
                    CallExpression (4,3) printLn : void
                      CallExpression (4,11) f : i64 <- #mock (3,3) value

            """,
            TypedDump(
                """
                fn f() i64 { return 1 }
                fn main() void {
                  #mock f(): 5
                  printLn(f())
                }
                """));
    }

    [Fact]
    public void ASkipMockCoversACallToAVoidFunction()
    {
        Assert.Equal(
            """
            Module test.suru
              FunctionDeclaration (1,1) log void : void
                BlockStatement (1,15) function
                  ExpressionStatement (1,17)
                    CallExpression (1,17) printLn : void
                      IntLiteral (1,25) 1 : i64
              FunctionDeclaration (2,1) main void : void
                BlockStatement (2,16) function
                  MockCallDirective (3,3) log() skip
                  ExpressionStatement (4,3)
                    CallExpression (4,3) log : void <- #mock (3,3) skip

            """,
            TypedDump(
                """
                fn log() void { printLn(1) }
                fn main() void {
                  #mock log() skip
                  log()
                }
                """));
    }

    [Fact]
    public void APassMockCoversTheNextCallWhateverItReturns()
    {
        Assert.Equal(
            """
            Module test.suru
              FunctionDeclaration (1,1) f i64 : i64
                BlockStatement (1,12) function
                  ReturnStatement (1,14)
                    IntLiteral (1,21) 1 : i64
              FunctionDeclaration (2,1) log void : void
                BlockStatement (2,15) function
                  ExpressionStatement (2,17)
                    CallExpression (2,17) printLn : void
                      IntLiteral (2,25) 1 : i64
              FunctionDeclaration (3,1) main void : void
                BlockStatement (3,16) function
                  MockCallDirective (4,3) f() pass
                  MockCallDirective (5,3) log() pass
                  ExpressionStatement (6,3)
                    CallExpression (6,3) log : void <- #mock (5,3) pass
                  ExpressionStatement (7,3)
                    CallExpression (7,3) printLn : void
                      CallExpression (7,11) f : i64 <- #mock (4,3) pass

            """,
            TypedDump(
                """
                fn f() i64 { return 1 }
                fn log() void { printLn(1) }
                fn main() void {
                  #mock f() pass
                  #mock log() pass
                  log()
                  printLn(f())
                }
                """));
    }

    [Fact]
    public void OneMockCoversOneCallAndTheNextIsUncovered()
    {
        Assert.Equal(
            """
            Module test.suru
              FunctionDeclaration (1,1) f i64 : i64
                BlockStatement (1,12) function
                  ReturnStatement (1,14)
                    IntLiteral (1,21) 1 : i64
              FunctionDeclaration (2,1) main void : void
                BlockStatement (2,16) function
                  MockCallDirective (3,3) f() value
                    IntLiteral (3,14) 5 : i64
                  ExpressionStatement (4,3)
                    CallExpression (4,3) printLn : void
                      CallExpression (4,11) f : i64 <- #mock (3,3) value
                  ExpressionStatement (5,3)
                    CallExpression (5,3) printLn : void
                      CallExpression (5,11) f : i64

            """,
            TypedDump(
                """
                fn f() i64 { return 1 }
                fn main() void {
                  #mock f(): 5
                  printLn(f())
                  printLn(f())
                }
                """));
    }

    [Fact]
    public void TwoMocksCoverTwoCallsOnOneLineInTheOrderTheyWereWritten()
    {
        Assert.Equal(
            """
            Module test.suru
              FunctionDeclaration (1,1) f i64 : i64
                BlockStatement (1,12) function
                  ReturnStatement (1,14)
                    IntLiteral (1,21) 1 : i64
              FunctionDeclaration (2,1) main void : void
                BlockStatement (2,16) function
                  MockCallDirective (3,3) f() value
                    IntLiteral (3,14) 5 : i64
                  MockCallDirective (4,3) f() value
                    IntLiteral (4,14) 6 : i64
                  ExpressionStatement (5,3)
                    CallExpression (5,3) printLn : void
                      BinaryExpression (5,11) + : i64
                        CallExpression (5,11) f : i64 <- #mock (3,3) value
                        CallExpression (5,17) f : i64 <- #mock (4,3) value

            """,
            TypedDump(
                """
                fn f() i64 { return 1 }
                fn main() void {
                  #mock f(): 5
                  #mock f(): 6
                  printLn(f() + f())
                }
                """));
    }

    [Fact]
    public void AnArgumentsCallTakesTheFirstMock()
    {
        Assert.Equal(
            """
            Module test.suru
              FunctionDeclaration (1,1) f i64 : i64
                Parameter (1,6) n i64 : i64
                BlockStatement (1,17) function
                  ReturnStatement (1,19)
                    IdentifierExpression (1,26) n : i64
              FunctionDeclaration (2,1) main void : void
                BlockStatement (2,16) function
                  MockCallDirective (3,3) f() value
                    IntLiteral (3,14) 5 : i64
                  MockCallDirective (4,3) f() value
                    IntLiteral (4,14) 6 : i64
                  ExpressionStatement (5,3)
                    CallExpression (5,3) printLn : void
                      CallExpression (5,11) f : i64 <- #mock (4,3) value
                        CallExpression (5,13) f : i64 <- #mock (3,3) value
                          IntLiteral (5,15) 1 : i64

            """,
            TypedDump(
                """
                fn f(n i64) i64 { return n }
                fn main() void {
                  #mock f(): 5
                  #mock f(): 6
                  printLn(f(f(1)))
                }
                """));
    }

    [Fact]
    public void AMockCoversTheThenCallAndLeavesTheElseCallUncovered()
    {
        Assert.Equal(
            """
            Module test.suru
              FunctionDeclaration (1,1) f i64 : i64
                BlockStatement (1,12) function
                  ReturnStatement (1,14)
                    IntLiteral (1,21) 1 : i64
              FunctionDeclaration (2,1) main void : void
                BlockStatement (2,16) function
                  MockCallDirective (3,3) f() value
                    IntLiteral (3,14) 5 : i64
                  IfStatement (4,3)
                    BoolLiteral (4,6) true : bool
                    BlockStatement (4,11) branch
                      ExpressionStatement (4,13)
                        CallExpression (4,13) printLn : void
                          CallExpression (4,21) f : i64 <- #mock (3,3) value
                    BlockStatement (4,33) branch
                      ExpressionStatement (4,35)
                        CallExpression (4,35) printLn : void
                          CallExpression (4,43) f : i64

            """,
            TypedDump(
                """
                fn f() i64 { return 1 }
                fn main() void {
                  #mock f(): 5
                  if true { printLn(f()) } else { printLn(f()) }
                }
                """));
    }

    [Fact]
    public void AMockCoversACallInsideALoopBody()
    {
        Assert.Equal(
            """
            Module test.suru
              FunctionDeclaration (1,1) f i64 : i64
                BlockStatement (1,12) function
                  ReturnStatement (1,14)
                    IntLiteral (1,21) 1 : i64
              FunctionDeclaration (2,1) main void : void
                BlockStatement (2,16) function
                  MockCallDirective (3,3) f() value
                    IntLiteral (3,14) 5 : i64
                  WhileStatement (4,3)
                    BoolLiteral (4,9) false : bool
                    BlockStatement (4,15) loop
                      ExpressionStatement (4,17)
                        CallExpression (4,17) printLn : void
                          CallExpression (4,25) f : i64 <- #mock (3,3) value

            """,
            TypedDump(
                """
                fn f() i64 { return 1 }
                fn main() void {
                  #mock f(): 5
                  while false { printLn(f()) }
                }
                """));
    }

    [Fact]
    public void AnInnerBlocksMockIsTakenBeforeAnOuterOne()
    {
        Assert.Equal(
            """
            Module test.suru
              FunctionDeclaration (1,1) f i64 : i64
                BlockStatement (1,12) function
                  ReturnStatement (1,14)
                    IntLiteral (1,21) 1 : i64
              FunctionDeclaration (2,1) main void : void
                BlockStatement (2,16) function
                  MockCallDirective (3,3) f() value
                    IntLiteral (3,14) 5 : i64
                  BlockStatement (4,3)
                    MockCallDirective (5,5) f() value
                      IntLiteral (5,16) 6 : i64
                    ExpressionStatement (6,5)
                      CallExpression (6,5) printLn : void
                        CallExpression (6,13) f : i64 <- #mock (5,5) value
                  ExpressionStatement (8,3)
                    CallExpression (8,3) printLn : void
                      CallExpression (8,11) f : i64 <- #mock (3,3) value

            """,
            TypedDump(
                """
                fn f() i64 { return 1 }
                fn main() void {
                  #mock f(): 5
                  {
                    #mock f(): 6
                    printLn(f())
                  }
                  printLn(f())
                }
                """));
    }

    [Fact]
    public void ARecursiveFunctionCanMockItsOwnCall()
    {
        Assert.Equal(
            """
            Module test.suru
              FunctionDeclaration (1,1) down i64 : i64
                Parameter (1,9) n i64 : i64
                BlockStatement (1,20) function
                  MockCallDirective (2,3) down() value
                    IntLiteral (2,17) 0 : i64
                  ReturnStatement (3,3)
                    CallExpression (3,10) down : i64 <- #mock (2,3) value
                      BinaryExpression (3,15) - : i64
                        IdentifierExpression (3,15) n : i64
                        IntLiteral (3,19) 1 : i64
              FunctionDeclaration (5,1) main void : void
                BlockStatement (5,16) function
                  ExpressionStatement (5,18)
                    CallExpression (5,18) printLn : void
                      CallExpression (5,26) down : i64
                        IntLiteral (5,31) 3 : i64

            """,
            TypedDump(
                """
                fn down(n i64) i64 {
                  #mock down(): 0
                  return down(n - 1)
                }
                fn main() void { printLn(down(3)) }
                """));
    }

    [Fact]
    public void AMockValueIsAnalyzedBeforeItsMockIsPending()
    {
        Assert.Equal(
            """
            Module test.suru
              FunctionDeclaration (1,1) f i64 : i64
                BlockStatement (1,12) function
                  ReturnStatement (1,14)
                    IntLiteral (1,21) 1 : i64
              FunctionDeclaration (2,1) main void : void
                BlockStatement (2,16) function
                  MockCallDirective (3,3) f() value
                    CallExpression (3,14) f : i64
                  ExpressionStatement (4,3)
                    CallExpression (4,3) printLn : void
                      CallExpression (4,11) f : i64 <- #mock (3,3) value

            """,
            TypedDump(
                """
                fn f() i64 { return 1 }
                fn main() void {
                  #mock f(): f()
                  printLn(f())
                }
                """));
    }

    [Fact]
    public void ANestedFunctionThatShadowsTheMockedOneDoesNotTakeItsMock()
    {
        Assert.Equal(
            """
            Module test.suru
              FunctionDeclaration (1,1) f i64 : i64
                BlockStatement (1,12) function
                  ReturnStatement (1,14)
                    IntLiteral (1,21) 1 : i64
              FunctionDeclaration (2,1) main void : void
                BlockStatement (2,16) function
                  MockCallDirective (3,3) f() value
                    IntLiteral (3,14) 5 : i64
                  BlockStatement (4,3)
                    FunctionDeclaration (5,5) f i64 : i64
                      BlockStatement (5,16) function
                        ReturnStatement (5,18)
                          IntLiteral (5,25) 2 : i64
                    ExpressionStatement (6,5)
                      CallExpression (6,5) printLn : void
                        CallExpression (6,13) f : i64
                  ExpressionStatement (8,3)
                    CallExpression (8,3) printLn : void
                      CallExpression (8,11) f : i64 <- #mock (3,3) value

            """,
            TypedDump(
                """
                fn f() i64 { return 1 }
                fn main() void {
                  #mock f(): 5
                  {
                    fn f() i64 { return 2 }
                    printLn(f())
                  }
                  printLn(f())
                }
                """));
    }

    [Fact]
    public void AProductionBuildCoversNothing()
    {
        var module = Source.Analyzed(
            """
            fn f() i64 { return 1 }
            fn main() void {
              #mock f(): 5
              printLn(f())
            }
            """);

        Assert.DoesNotContain("<- #mock", AstPrinter.Print(module, withTypes: true));
    }

    // ---- covers no call ----

    [Fact]
    public void AMockWithNoCallBelowItCoversNoCall()
    {
        Assert.Equal(
            [Error(3, 3, "'#mock f()' covers no call; nothing below it in this block calls 'f'")],
            Analyze(
                """
                fn f() i64 { return 1 }
                fn main() void {
                  #mock f(): 5
                }
                """));
    }

    [Fact]
    public void OneMockTooManyCoversNoCall()
    {
        Assert.Equal(
            [Error(4, 3, "'#mock f()' covers no call; nothing below it in this block calls 'f'")],
            Analyze(
                """
                fn f() i64 { return 1 }
                fn main() void {
                  #mock f(): 5
                  #mock f(): 6
                  printLn(f())
                }
                """));
    }

    [Fact]
    public void ACallAboveTheMockIsNotCovered()
    {
        Assert.Equal(
            [Error(4, 3, "'#mock f()' covers no call; nothing below it in this block calls 'f'")],
            Analyze(
                """
                fn f() i64 { return 1 }
                fn main() void {
                  printLn(f())
                  #mock f(): 5
                }
                """));
    }

    [Fact]
    public void AMockWhoseOnlyCallIsAfterItsBlockCoversNoCall()
    {
        Assert.Equal(
            [Error(4, 5, "'#mock f()' covers no call; nothing below it in this block calls 'f'")],
            Analyze(
                """
                fn f() i64 { return 1 }
                fn main() void {
                  {
                    #mock f(): 5
                  }
                  printLn(f())
                }
                """));
    }

    [Fact]
    public void AMockDoesNotReachIntoANestedFunctionBody()
    {
        Assert.Equal(
            [Error(3, 3, "'#mock f()' covers no call; nothing below it in this block calls 'f'")],
            Analyze(
                """
                fn f() i64 { return 1 }
                fn main() void {
                  #mock f(): 5
                  fn g() i64 { return f() }
                  printLn(g())
                }
                """));
    }

    [Fact]
    public void APassMockCoversNoCallTheSameWay()
    {
        Assert.Equal(
            [Error(3, 3, "'#mock f()' covers no call; nothing below it in this block calls 'f'")],
            Analyze(
                """
                fn f() i64 { return 1 }
                fn main() void {
                  #mock f() pass
                }
                """));
    }

    [Fact]
    public void ACallWithTheWrongArgumentsStillTakesItsMock()
    {
        Assert.Equal(
            [Error(4, 11, "'f' expects 0 arguments, got 1")],
            Analyze(
                """
                fn f() i64 { return 1 }
                fn main() void {
                  #mock f(): 5
                  printLn(f(1))
                }
                """));
    }

    // ---- what a mock may name ----

    [Fact]
    public void MockingAnUnknownFunctionIsReported()
    {
        Assert.Equal(
            [Error(2, 9, "unknown function 'nope'")],
            Analyze("fn main() void {\n  #mock nope(): 1\n}"));
    }

    [Fact]
    public void MockingAVariableWithParenthesesIsReported()
    {
        Assert.Equal(
            [Error(3, 9, "'x' is a variable; '#mock x' without '()' mocks it")],
            Analyze("fn main() void {\n  let x i64: 1\n  #mock x(): 2\n}"));
    }

    [Fact]
    public void MockingAConstantWithParenthesesIsReported()
    {
        Assert.Equal(
            [Error(3, 9, "'rate' is not a function")],
            Analyze("let rate i64: 1\nfn main() void {\n  #mock rate(): 2\n}"));
    }

    [Fact]
    public void ASkipMockCoversTheNextCallToPrintLn()
    {
        Assert.Equal(
            """
            Module test.suru
              FunctionDeclaration (1,1) main void : void
                BlockStatement (1,16) function
                  MockCallDirective (2,3) printLn() skip
                  ExpressionStatement (3,3)
                    CallExpression (3,3) printLn : void <- #mock (2,3) skip
                      IntLiteral (3,11) 1 : i64
                  ExpressionStatement (4,3)
                    CallExpression (4,3) printLn : void
                      IntLiteral (4,11) 2 : i64

            """,
            TypedDump(
                """
                fn main() void {
                  #mock printLn() skip
                  printLn(1)
                  printLn(2)
                }
                """));
    }

    [Fact]
    public void AValueMockOfPrintLnIsReported()
    {
        Assert.Equal(
            [Error(2, 3, "'printLn' returns nothing; '#mock printLn() skip' mocks a void function")],
            Analyze("fn main() void {\n  #mock printLn(): 1\n  printLn(1)\n}"));
    }

    [Fact]
    public void APrintLnMockThatCoversNoCallIsReported()
    {
        Assert.Equal(
            [Error(2, 3, "'#mock printLn()' covers no call; nothing below it in this block calls 'printLn'")],
            Analyze("fn main() void {\n  #mock printLn() skip\n}"));
    }

    [Fact]
    public void MockingMainIsReported()
    {
        Assert.Equal(
            [Error(3, 9, "'main' cannot be mocked")],
            Analyze("fn f() void {\n  printLn(1)\n  #mock main() skip\n}\nfn main() void { f() }"));
    }

    // ---- what a mock may yield ----

    [Fact]
    public void AValueOfTheWrongTypeIsReported()
    {
        Assert.Equal(
            [Error(3, 14, "cannot mock 'f' of return type 'i64' with a value of type 'f64'")],
            Analyze(
                """
                fn f() i64 { return 1 }
                fn main() void {
                  #mock f(): 1.5
                  printLn(f())
                }
                """));
    }

    [Fact]
    public void AValueForAVoidFunctionIsReported()
    {
        Assert.Equal(
            [Error(3, 3, "'log' returns nothing; '#mock log() skip' mocks a void function")],
            Analyze(
                """
                fn log() void { printLn(1) }
                fn main() void {
                  #mock log(): 1
                  log()
                }
                """));
    }

    [Fact]
    public void SkipOnAFunctionThatReturnsAValueIsReported()
    {
        Assert.Equal(
            [Error(3, 3, "'#mock f() skip' is for a void function; 'f' returns 'i64', so give it a value")],
            Analyze(
                """
                fn f() i64 { return 1 }
                fn main() void {
                  #mock f() skip
                  printLn(f())
                }
                """));
    }

    [Fact]
    public void AValueThatFailsReportsOnlyItsOwnError()
    {
        Assert.Equal(
            [Error(3, 14, "unknown variable 'nope'")],
            Analyze(
                """
                fn f() i64 { return 1 }
                fn main() void {
                  #mock f(): nope
                  printLn(f())
                }
                """));
    }
}
