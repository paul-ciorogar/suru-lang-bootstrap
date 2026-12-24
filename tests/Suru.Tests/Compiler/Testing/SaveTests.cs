using Suru.Compiler.Testing;

namespace Suru.Tests.Compiler.Testing;

/// <summary>
/// <c>#save</c> through a real run: the spec is written before the build, so a failing assert, a
/// stop and a killed run all save, and a saved <c>#save</c> becomes <c>#spec</c> wherever the
/// source is written.
/// </summary>
[Collection("Integration")]
public class SaveTests
{
    private const string Fixture = "save";

    /// <summary>Short, because <c>spin</c> is meant to be killed at this deadline.</summary>
    private static readonly TestOptions Spin =
        new(TestOptions.Default.Connect, TimeSpan.FromMilliseconds(200));

    private readonly CompiledFixtures _fixtures;

    public SaveTests(CompiledFixtures fixtures) => _fixtures = fixtures;

    [Fact]
    public void AFailingRunSavesTheTestAndItsCallee()
    {
        var run = _fixtures.GetTestRun(Fixture, "price");

        Assert.Equal(1, run.Result.Failed);
        Assert.Equal(
            """
            fn price {
              spec bulk {
                mock qty: 0xa
                mock unitCost(): 5
                assert(total, 60)
                mock tax() pass
              }
            }

            fn tax {
              spec price::bulk {
                mock rate: 2
                assert(t * rate, 100)
              }
            }

            """,
            run.Spec);
        Assert.Equal(
            [("price", "bulk"), ("tax", "price::bulk")],
            run.Result.Saved.Select(block => (block.Function, block.Ref)));
        Assert.Empty(run.Result.Unsaved);
    }

    [Fact]
    public void ASavedSaveBecomesSpecInTheSameWriteAsTheAnnotations()
    {
        var source = _fixtures.GetTestRun(Fixture, "price").Source;

        Assert.Contains("  #spec bulk\n", source);
        Assert.Contains("  #spec price::bulk\n", source);
        Assert.Contains("  #assert(total, 60): fail, got 50\n", source);
        // Not this run's: 'stopped' and 'spin' keep theirs.
        Assert.Contains("  #save unmocked\n", source);
        Assert.Contains("  #save forever\n", source);
    }

    /// <summary>A <c>#spec</c> saves nothing, so a second run leaves the spec as the first wrote it.</summary>
    [Fact]
    public void ARerunSavesNothingMore()
    {
        var run = _fixtures.GetTestRun(Fixture, "price");

        Assert.Equal(run.Spec, run.SpecAfterRerun);
        Assert.Equal(run.Source, run.SourceAfterRerun);
    }

    [Fact]
    public void AStoppedRunStillSaves()
    {
        var run = _fixtures.GetTestRun(Fixture, "stopped");

        Assert.True(run.Result.Stopped);
        Assert.Equal(
            """
            fn stopped {
              spec unmocked {
                mock unitCost(): 1
              }
            }

            """,
            run.Spec);
        Assert.Contains("  #spec unmocked\n", run.Source);
    }

    /// <summary>
    /// The spec is written, and the source, which a killed run never writes, keeps its
    /// <c>#save</c>, so the next run saves the same row again.
    /// </summary>
    [Fact]
    public void AKilledRunSavesAndKeepsItsSave()
    {
        var run = _fixtures.GetFailedTestRun(Fixture, "spin", Spin);

        Assert.Equal(
            """
            fn spin {
              spec forever {
                assert(x, 1)
              }
            }

            """,
            run.Spec);
        Assert.Equal(File.ReadAllText(CompiledFixtures.FixturePath(Fixture)), run.Source);
        Assert.Equal([("spin", "forever")], run.Saved.Select(block => (block.Function, block.Ref)));
    }
}
