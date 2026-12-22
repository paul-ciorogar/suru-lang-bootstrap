using Suru.Compiler.Parse.Ast;
using Suru.Compiler.Testing;

namespace Suru.Tests.Compiler.Testing;

/// <summary>
/// Reading and writing <c>price.spec</c> (<c>doc/spec-file.md</c>). In-process: the reader is
/// the Suru lexer and parser, so no LLVM and no <c>cc</c>. A canonical file round-trips byte for
/// byte, and any other layout the grammar allows is read and written back canonical.
/// </summary>
public class SpecFileTests
{
    private const string Path = "price.spec";

    /// <summary>The example in <c>doc/spec-file.md</c>.</summary>
    private const string Example =
        """
        fn price {
          spec bulk {
            mock qty: 10
            mock unitCost(): 5
            assert(total, 50)
            mock tax() pass
          }

          spec single {
            mock qty: 1
            mock unitCost(): 5
            assert(total, 5)
            mock tax(): 3
          }
        }

        fn tax {
          spec price::bulk {
            mock rate: 2
            assert(t * rate, 100)
          }
        }

        """;

    [Fact]
    public void RoundTripsTheDocumentedExample()
    {
        Assert.Equal(Example, Read(Example).Write());
    }

    [Fact]
    public void RoundTripsEveryKindOfLineAndBlock()
    {
        const string text =
            """
            fn outer {
              spec empty {}

              spec flags {
                mock mask: 0xff
                mock delta: -1
                mock ratio: 1.5
                mock on: true
                mock big: 1_000_000
                mock log() skip
                mock fee(): -0.25
                assert(sum(a, b) + 1, 0b101)
              }

              spec price::bulk {}
            }

            fn outer.helper {
              spec price::bulk {
                mock n: 3
              }

              spec price::single {
                mock n: 4
              }

              spec tax::bulk {
                assert(not done, false)
              }
            }

            """;

        Assert.Equal(text, Read(text).Write());
    }

    [Fact]
    public void AnEmptyFileHasNoFunctions()
    {
        var spec = Read("");

        Assert.Empty(spec.Functions);
        Assert.Equal("", spec.Write());
    }

    [Fact]
    public void KeepsTheNamesAndTheValuesAsWritten()
    {
        var spec = Read(
            """
            fn outer.helper {
              spec price::bulk {
                mock mask: 0xff
                mock f() pass
                assert(t*rate, 1)
              }
            }
            """);

        var function = Assert.Single(spec.Functions);
        Assert.Equal("outer.helper", function.Name);
        var test = Assert.Single(function.Tests);
        Assert.Equal(("price", "bulk", "price::bulk"), (test.Root, test.Name, test.Ref));
        Assert.Equal(new SourcePosition(2, 3), test.Position);

        Assert.Collection(
            test.Lines,
            line =>
            {
                var mock = Assert.IsType<TestSpecMock>(line);
                Assert.Equal(("mask", "0xff", 255L), (mock.Name, mock.Value.Text, Assert.IsType<IntLiteral>(mock.Value.Expression).Value));
            },
            line =>
            {
                var mock = Assert.IsType<TestSpecMockCall>(line);
                Assert.Equal(("f", MockKind.Pass, null), (mock.Name, mock.Kind, mock.Value));
            },
            line =>
            {
                var assert = Assert.IsType<TestSpecAssert>(line);
                Assert.Equal(("t*rate", "1"), (assert.Actual.Text, assert.Expected.Text));
            });
    }

    [Fact]
    public void AnOwnTestHasNoRoot()
    {
        var test = Assert.Single(Assert.Single(Read("fn price { spec bulk {} }").Functions).Tests);

        Assert.Equal((null, "bulk", "bulk"), (test.Root, test.Name, test.Ref));
    }

    [Fact]
    public void WritesAnyLayoutTheGrammarAllowsInTheFixedOne()
    {
        // Out of order, oddly spaced, commented, and a function with no tests.
        const string text =
            """
            // saved by hand
            fn tax{spec price::bulk{mock rate:2 assert( t *  rate ,100 )}}
            fn empty {}

            fn price {
              spec single { mock qty : 1 }
              spec price::other {}
              spec bulk {
                mock tax ( ) pass   // runs tax live
                assert(f(1,
                         2) // the sum
                       , 3)
              }
            }
            """;

        Assert.Equal(
            """
            fn price {
              spec bulk {
                mock tax() pass
                assert(f(1, 2), 3)
              }

              spec single {
                mock qty: 1
              }

              spec price::other {}
            }

            fn tax {
              spec price::bulk {
                mock rate: 2
                assert(t *  rate, 100)
              }
            }

            """,
            Read(text).Write());
    }

    [Fact]
    public void SortsNamesOrdinally()
    {
        // Ordinal puts every uppercase letter before every lowercase one, whatever the culture.
        var spec = Read("fn b { spec b {} spec a {} spec B {} } fn a { spec x {} } fn B { spec x {} }");

        Assert.Equal(
            """
            fn B {
              spec x {}
            }

            fn a {
              spec x {}
            }

            fn b {
              spec B {}

              spec a {}

              spec b {}
            }

            """,
            spec.Write());
    }

    [Theory]
    [InlineData("fm price {}", "price.spec(1,1): expected 'fn', got 'fm'")]
    [InlineData("fn price { spce bulk {} }", "price.spec(1,12): expected 'spec', got 'spce'")]
    [InlineData("fn price { spec bulk { mokc qty: 1 } }", "price.spec(1,24): expected 'mock', 'assert' or '}', got 'mokc'")]
    [InlineData("fn price { spec bulk {\n#mock qty: 1\n} }", "price.spec(2,1): expected 'mock', 'assert' or '}', got '#'")]
    [InlineData("fn price { spec bulk { mock f() 3 } }", "price.spec(1,33): expected ':', 'skip' or 'pass' after 'mock f()', got '3'")]
    [InlineData("fn price { spec bulk { mock qty 1 } }", "price.spec(1,33): expected ':', got '1'")]
    [InlineData("fn price { spec bulk { assert(x) } }", "price.spec(1,32): expected ',', got ')'")]
    [InlineData("fn price { spec price.x {} }", "price.spec(1,25): expected '::', got '{'")]
    [InlineData("fn price { spec bulk { mock qty: 1 }", "price.spec(1,37): expected '}', got the end of the file")]
    [InlineData("fn price { spec bulk {} } fn price {}", "price.spec(1,27): a second 'fn price' block; a function has one")]
    [InlineData("fn price { spec bulk {} spec bulk {} }", "price.spec(1,25): a second 'spec bulk' block in 'fn price'")]
    [InlineData("fn tax { spec price::bulk {} spec bulk {} spec price::bulk {} }", "price.spec(1,43): a second 'spec price::bulk' block in 'fn tax'")]
    public void RejectsAFileOffTheGrammar(string text, string error)
    {
        Assert.Equal(error, ReadError(text));
    }

    [Theory]
    [InlineData("mock x: y + 1", "price.spec(1,32): 'y + 1' is not constant data; a saved value must be a literal")]
    [InlineData("mock f(): g()", "price.spec(1,34): 'g()' is not constant data; a saved value must be a literal")]
    [InlineData("assert(total, a)", "price.spec(1,38): 'a' is not constant data; a saved value must be a literal")]
    [InlineData("mock x: -y", "price.spec(1,32): '-y' is not constant data; a saved value must be a literal")]
    public void RejectsAValueThatIsNotConstantData(string line, string error)
    {
        Assert.Equal(error, ReadError($"fn price {{ spec bulk {{ {line} }} }}"));
    }

    [Fact]
    public void AnAssertsActualSideMayBeAnyExpression()
    {
        var line = Assert.IsType<TestSpecAssert>(
            Assert.Single(Assert.Single(Assert.Single(Read("fn p { spec t { assert(f(a) * 2, 4) } }").Functions).Tests).Lines));

        Assert.Equal("f(a) * 2", line.Actual.Text);
    }

    [Theory]
    [InlineData("mock x: 0xz", "price.spec(1,34): invalid digit 'z' in hexadecimal literal")]
    [InlineData("mock x: 9223372036854775808", "price.spec(1,32): integer literal is out of range for 'i64'")]
    [InlineData("mock x: $", "price.spec(1,32): unexpected character '$'")]
    public void ReportsAnErrorInsideAValueAtItsPosition(string line, string error)
    {
        Assert.Equal(error, ReadError($"fn price {{ spec bulk {{ {line} }} }}"));
    }

    private static SpecFile Read(string text) =>
        SpecFile.Read(text, Path).Match(
            spec => spec,
            error => throw new Xunit.Sdk.XunitException($"expected a spec, got {error}"));

    private static string ReadError(string text) =>
        SpecFile.Read(text, Path).Match(
            spec => throw new Xunit.Sdk.XunitException("expected an error, got a spec"),
            error => error.ToString());
}
