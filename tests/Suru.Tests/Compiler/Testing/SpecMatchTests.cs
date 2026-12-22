using System.Text;
using Suru.Compiler;
using Suru.Compiler.Parse.Ast;
using Suru.Compiler.Testing;

namespace Suru.Tests.Compiler.Testing;

/// <summary>
/// Placing a saved test on the code it now runs against (<c>doc/spec-file.md</c>, "Matching").
/// In-process: the code is analyzed in test mode and the test read from spec text. Each case is
/// one dump: every directive in source order with the line it takes or why it takes none, then
/// every saved line nothing took.
/// </summary>
public class SpecMatchTests
{
    private const string Test = "price::bulk";

    private static string Match(string code, string function, string spec)
    {
        var module = Source.Analyzed(code, BuildMode.Test);
        var declaration = FunctionBody.Functions(module).Single(f => f.Name == function).Declaration;
        var file = SpecFile.Read(spec, "price.spec").Match(
            read => read,
            error => throw new Xunit.Sdk.XunitException($"expected a spec, got {error}"));
        var match = SpecMatch.Of(declaration, Assert.Single(Assert.Single(file.Functions).Tests));

        var output = new StringBuilder();
        foreach (var directive in FunctionBody.Statements(declaration).OfType<Directive>())
        {
            if (match.Matched.TryGetValue(directive, out var line))
                output.Append($"{SpecMatch.Display(directive)} <- {line.Text}\n");
            else if (match.Unmatched.SingleOrDefault(u => u.Directive == directive) is { } unmatched)
                output.Append(unmatched.Describe(Test)).Append('\n');
        }
        foreach (var ignored in match.Ignored)
            output.Append(ignored.Describe(Test)).Append('\n');
        return output.ToString();
    }

    private const string Price =
        """
        fn price(qty i64) i64 {
          #mock qty: 10
          #mock unitCost(): 5
          let total i64: qty * unitCost()
          #assert(total, 50)
          #mock tax() pass
          return total + tax(total)
        }

        fn tax(t i64) i64 {
          let rate i64: 1
          #mock rate: 2
          #assert(t * rate, 100)
          return t * rate
        }

        fn unitCost() i64 {
          return 7
        }
        """;

    /// <summary>The example in <c>doc/spec-file.md</c>, unchanged since it was saved.</summary>
    [Fact]
    public void TheDocumentedExampleMatchesWhole()
    {
        Assert.Equal(
            """
            #mock qty <- mock qty: 10
            #mock unitCost() <- mock unitCost(): 5
            #assert(total, …) <- assert(total, 50)
            #mock tax() <- mock tax() pass

            """,
            Match(Price, "price", """
                fn price {
                  spec bulk {
                    mock qty: 10
                    mock unitCost(): 5
                    assert(total, 50)
                    mock tax() pass
                  }
                }
                """));
    }

    [Fact]
    public void AnAssertIsNamedByItsTokensNotItsSpacing()
    {
        Assert.Equal(
            """
            #mock rate <- mock rate: 2
            #assert(t * rate, …) <- assert(t*rate, 100)

            """,
            Match(Price, "tax", """
                fn tax {
                  spec price::bulk {
                    mock rate: 2
                    assert(t*rate, 100)
                  }
                }
                """));
    }

    [Fact]
    public void ParenthesesAndALiteralsSpellingAreTokensOfTheName()
    {
        Assert.Equal(
            """
            'price::bulk' has no saved value for '#assert(t * rate, …)'
            'price::bulk' has no saved value for '#assert(t = 0xff, …)'
            'price::bulk' saved 'assert((t * rate), 100)', which matches no directive
            'price::bulk' saved 'assert(t = 255, true)', which matches no directive

            """,
            Match(
                """
                fn tax(t i64) i64 {
                  let rate i64: 1
                  #assert(t * rate, 100)
                  #assert(t = 0xff, true)
                  return t * rate
                }
                """,
                "tax", """
                fn tax {
                  spec price::bulk {
                    assert((t * rate), 100)
                    assert(t = 255, true)
                  }
                }
                """));
    }

    [Fact]
    public void AFunctionMockMatchesHoweverItWasResolved()
    {
        Assert.Equal(
            """
            #mock qty <- mock qty: 10
            #mock unitCost() <- mock unitCost() pass
            #assert(total, …) <- assert(total, 50)
            #mock tax() <- mock tax(): 3

            """,
            Match(Price, "price", """
                fn price {
                  spec bulk {
                    mock qty: 10
                    mock unitCost() pass
                    assert(total, 50)
                    mock tax(): 3
                  }
                }
                """));
    }

    [Fact]
    public void ANewDirectiveHasNoSavedValueAndARemovedOnesLineIsIgnored()
    {
        Assert.Equal(
            """
            #mock qty <- mock qty: 10
            'price::bulk' has no saved value for '#mock fee'
            #assert(total, …) <- assert(total, 50)
            'price::bulk' saved 'mock unitCost(): 5', which matches no directive

            """,
            Match(
                """
                fn price(qty i64) i64 {
                  #mock qty: 10
                  let fee i64: 0
                  #mock fee: 1
                  let total i64: qty + fee
                  #assert(total, 50)
                  return total
                }
                """,
                "price", """
                fn price {
                  spec bulk {
                    mock qty: 10
                    mock unitCost(): 5
                    assert(total, 50)
                  }
                }
                """));
    }

    [Fact]
    public void ARepeatedNameThatCannotBePlacedIsNamedOnEverySide()
    {
        Assert.Equal(
            """
            'price::bulk' cannot tell which '#mock unitCost()' is new, so it has no saved value
            'price::bulk' cannot tell which '#mock unitCost()' is new, so it has no saved value
            'price::bulk' cannot tell which '#mock unitCost()' is new, so it has no saved value
            'price::bulk' saved 'mock unitCost(): 5', which more than one directive could take
            'price::bulk' saved 'mock unitCost(): 7', which more than one directive could take

            """,
            Match(
                """
                fn price() i64 {
                  #mock unitCost(): 1
                  #mock unitCost(): 2
                  #mock unitCost(): 3
                  return unitCost() + unitCost() + unitCost()
                }

                fn unitCost() i64 {
                  return 7
                }
                """,
                "price", """
                fn price {
                  spec bulk {
                    mock unitCost(): 5
                    mock unitCost(): 7
                  }
                }
                """));
    }

    [Fact]
    public void ADirectiveInAnArmIsAlignedAndOneInANestedFunctionIsNot()
    {
        Assert.Equal(
            """
            #mock qty <- mock qty: 10
            #mock unitCost() <- mock unitCost(): 5
            #assert(qty, …) <- assert(qty, 10)

            """,
            Match(
                """
                fn price(qty i64) i64 {
                  #mock qty: 10
                  fn helper(x i64) i64 {
                    #mock x: 3
                    return x
                  }
                  if qty > 1 {
                    #mock unitCost(): 5
                    qty: unitCost()
                  }
                  while qty > 100 {
                    #assert(qty, 10)
                    break
                  }
                  return qty
                }

                fn unitCost() i64 {
                  return 7
                }
                """,
                "price", """
                fn price {
                  spec bulk {
                    mock qty: 10
                    mock unitCost(): 5
                    assert(qty, 10)
                  }
                }
                """));
    }

    [Fact]
    public void ASavedValueThatNoLongerTypeChecksIsUnmatched()
    {
        Assert.Equal(
            """
            'price::bulk' saved 'mock qty: true', which no longer fits '#mock qty' of type i64
            'price::bulk' saved 'mock printLn(): 3', which no longer fits '#mock printLn()' of type void
            'price::bulk' saved 'mock unitCost() skip', which no longer fits '#mock unitCost()' of type i64
            'price::bulk' saved 'assert(ratio, 2)', which no longer fits '#assert(ratio, …)' of type f64
            #mock tax() <- mock tax() pass

            """,
            Match(
                """
                fn price(qty i64) i64 {
                  #mock qty: 10
                  #mock printLn() skip
                  printLn(qty)
                  #mock unitCost(): 5
                  let ratio f64: 1.5
                  let total i64: unitCost()
                  #assert(ratio, 1.5)
                  #mock tax() pass
                  tax()
                  return total
                }

                fn unitCost() i64 {
                  return 7
                }

                fn tax() void {
                }
                """,
                "price", """
                fn price {
                  spec bulk {
                    mock qty: true
                    mock printLn(): 3
                    mock unitCost() skip
                    assert(ratio, 2)
                    mock tax() pass
                  }
                }
                """));
    }
}
