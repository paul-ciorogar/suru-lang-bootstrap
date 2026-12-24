using System.Text;
using Suru.Compiler;
using Suru.Compiler.Semantic;
using Suru.Compiler.Testing;

namespace Suru.Tests.Compiler.Testing;

/// <summary>
/// What a run's <c>#save</c>s write into a spec (<c>doc/spec-file.md</c>, "Writing"). In-process:
/// the code is analyzed in test mode and the plan is made against spec text, with no file touched.
/// Each case is one dump: the spec as it would be written, then one line per saved block and per
/// callee left unsaved.
/// </summary>
public class SpecSaveTests
{
    private static string Save(string code, string function, string spec = "")
    {
        var module = Source.Analyzed(code, BuildMode.Test);
        var entry = TestEntry.Prepare(module, function).Match(
            prepared => prepared,
            errors => throw new Xunit.Sdk.XunitException($"expected a test entry, got {string.Join("; ", errors)}"));
        var existing = SpecFile.Read(spec, "test.spec").Match(
            read => read,
            error => throw new Xunit.Sdk.XunitException($"expected a spec, got {error}"));

        var result = SpecSave.Plan(module, entry, existing);

        var output = new StringBuilder(result.Updated.Write());
        output.Append("--\n");
        foreach (var block in result.Saved)
            output.Append($"saved {block.Function} {block.Ref} at {block.Directive.Position}\n");
        foreach (var unsaved in result.Unsaved)
            output.Append($"unsaved {unsaved}\n");
        return output.ToString();
    }

    private const string Callees =
        """
        fn tax(t i64) i64 {
          #save price::bulk
          let rate i64: 1
          #mock rate: 2
          #assert(t * rate, 100)
          return t * rate
        }

        fn unitCost() i64 {
          return 7
        }

        fn log() void {
        }
        """;

    [Fact]
    public void EveryKindOfLineIsSavedAsWritten()
    {
        const string code =
            """
            fn price(qty i64) i64 {
              #save bulk
              #mock qty: 0xff
              #mock unitCost(): 5
              let total i64: qty * unitCost()
              #view total:
              #assert(total, 50): fail, got 1275
              #mock log() skip
              log()
              #mock tax() pass
              return total + tax(total)
            }

            """ + Callees;

        Assert.Equal(
            """
            fn price {
              spec bulk {
                mock qty: 0xff
                mock unitCost(): 5
                assert(total, 50)
                mock log() skip
                mock tax() pass
              }
            }

            fn tax {
              spec price::bulk {
                mock rate: 2
                assert(t * rate, 100)
              }
            }
            --
            saved price bulk at (2,3)
            saved tax price::bulk at (14,3)

            """,
            Save(code, "price"));
    }

    [Fact]
    public void ACalleeIsSavedIntoTheTestItsRootSaves()
    {
        const string code =
            """
            fn price(qty i64) i64 {
              #save bulk
              #mock qty: 10
              #mock tax() pass
              return tax(qty)
            }

            """ + Callees;

        Assert.Equal(
            """
            fn price {
              spec bulk {
                mock qty: 10
                mock tax() pass
              }
            }

            fn tax {
              spec price::bulk {
                mock rate: 2
                assert(t * rate, 100)
              }
            }
            --
            saved price bulk at (2,3)
            saved tax price::bulk at (8,3)

            """,
            Save(code, "price"));
    }

    [Fact]
    public void ACalleeIsSavedIntoTheTestItsRootHolds()
    {
        const string code =
            """
            fn price(qty i64) i64 {
              #spec bulk
              #mock qty: 10
              #mock tax() pass
              return tax(qty)
            }

            """ + Callees;

        Assert.Equal(
            """
            fn tax {
              spec price::bulk {
                mock rate: 2
                assert(t * rate, 100)
              }
            }
            --
            saved tax price::bulk at (8,3)

            """,
            Save(code, "price"));
    }

    [Theory]
    [InlineData("#spec single\n  ")]
    [InlineData("#save single\n  ")]
    [InlineData("")]
    public void ACalleeIsNotSavedIntoATestItsRootDoesNotHold(string rootLine)
    {
        var code =
            $$"""
            fn price(qty i64) i64 {
              {{rootLine}}#mock qty: 10
              #mock tax() pass
              return tax(qty)
            }

            """ + Callees;

        var dump = Save(code, "price");

        Assert.EndsWith(
            "unsaved '#save price::bulk' in 'tax' was not saved: 'price' holds no test 'bulk'\n", dump);
        Assert.DoesNotContain("fn tax", dump);
    }

    [Fact]
    public void ASaveRootedInAnotherFunctionIsIgnored()
    {
        const string code =
            """
            fn price(qty i64) i64 {
              #save bulk
              #mock qty: 10
              #mock tax() pass
              return tax(qty)
            }

            fn tax(t i64) i64 {
              #save other::bulk
              return t
            }

            fn other() i64 {
              #mock tax() pass
              return tax(1)
            }
            """;

        Assert.Equal(
            """
            fn price {
              spec bulk {
                mock qty: 10
                mock tax() pass
              }
            }
            --
            saved price bulk at (2,3)

            """,
            Save(code, "price"));
    }

    [Fact]
    public void ANestedFunctionIsSavedUnderItsQualifiedName()
    {
        const string code =
            """
            fn outer() void {
              fn helper(n i64) i64 {
                #save one
                #mock n: 1
                #assert(n, 1)
                return n
              }
            }
            """;

        Assert.Equal(
            """
            fn outer.helper {
              spec one {
                mock n: 1
                assert(n, 1)
              }
            }
            --
            saved outer.helper one at (3,5)

            """,
            Save(code, "outer.helper"));
    }

    [Fact]
    public void ASaveReplacesOnlyItsOwnBlock()
    {
        const string code =
            """
            fn price(qty i64) i64 {
              #save bulk
              #mock qty: 20
              return qty
            }
            """;

        const string spec =
            """
            fn gone {
              spec old {
                mock x: 1
              }
            }

            fn price {
              spec bulk {
                mock qty: 10
                mock fee: 3
              }

              spec single {
                mock qty: 1
              }

              spec other::bulk {}
            }

            """;

        Assert.Equal(
            """
            fn gone {
              spec old {
                mock x: 1
              }
            }

            fn price {
              spec bulk {
                mock qty: 20
              }

              spec single {
                mock qty: 1
              }

              spec other::bulk {}
            }
            --
            saved price bulk at (2,3)

            """,
            Save(code, "price", spec));
    }

    [Fact]
    public void AFunctionWithNoSaveSavesNothing()
    {
        const string code =
            """
            fn price(qty i64) i64 {
              #spec bulk
              #mock qty: 20
              return qty
            }
            """;

        Assert.Equal("--\n", Save(code, "price"));
    }
}
