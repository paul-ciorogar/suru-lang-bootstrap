namespace Suru.Tests.Compiler.Testing;

/// <summary>
/// <c>#mock f()</c>: each mock covers the next call to <c>f</c> written below it in its own
/// function, and a production build runs as if the mocks were comments. Each case is its own
/// function under test; a callee runs live only through <c>pass</c>.
/// </summary>
[Collection("Integration")]
public class MockFunctionTests
{
    private const string Fixture = "mock-function";

    private readonly CompiledFixtures _fixtures;

    public MockFunctionTests(CompiledFixtures fixtures) => _fixtures = fixtures;

    /// <summary>
    /// One function's text as a run of <paramref name="underTest"/> left it, so a line that
    /// several functions share, such as <c>#view r:</c>, is checked where it belongs.
    /// </summary>
    private string Body(string underTest, string function)
    {
        var source = _fixtures.GetTestRun(Fixture, underTest).Source;
        var start = source.IndexOf($"fn {function}(", StringComparison.Ordinal);
        var end = source.IndexOf("\n}\n", start, StringComparison.Ordinal);
        return source[start..(end + 3)];
    }

    [Fact]
    public void AProductionBuildRunsTheRealFunctions()
    {
        Assert.Equal(
            "12\n6\n2\n2\n9\n24\n10\n4\n",
            Executable.Run(_fixtures.GetExecutable(Fixture)));
    }

    // Every callee of 'main' runs inert, so the run prints what production prints, except the
    // last line, where 'main' mocks 'two' to 50 and passes 'helper', which returns the real 2.
    [Fact]
    public void ACalleeWithNoMockRunsAsProductionWould()
    {
        Assert.Equal(
            "12\n6\n2\n2\n9\n24\n10\n52\n",
            _fixtures.GetTestRun(Fixture, "main").Result.Output);
    }

    // An inert body's directives are comments, and its lines are not the run's to write.
    [Fact]
    public void AnInertCalleesLinesAreLeftAlone()
    {
        Assert.Contains("  #view total:\n", Body("main", "price"));
        Assert.Contains("  #view n:\n", Body("main", "noisy"));
        Assert.Contains("  #view r:\n", Body("main", "pick"));
    }

    [Fact]
    public void AValueMockPassAndUncoveredCallEachGetTheirOwnResult()
    {
        // 3 * 5 under the mock, 3 * 3 under 'pass'.
        var price = Body("price", "price");

        Assert.Contains("  #view total: 15\n", price);
        Assert.Contains("  #view qty * unitCost(): 9\n", price);
    }

    [Fact]
    public void MocksAreTakenInEvaluationOrder()
    {
        var order = Body("order", "order");

        Assert.Contains("  #view two() - two(): -10\n", order);

        // The inner call is evaluated first, so it takes the first mock.
        Assert.Contains("  #view inc(inc(1)): 200\n", order);
    }

    [Fact]
    public void AMockCoversEveryPassOfALoop()
    {
        Assert.Contains("  #view total: 15\n", Body("loop", "loop"));
    }

    [Fact]
    public void AMockCoversTheThenCallAndLeavesTheElseCallUncovered()
    {
        Assert.Contains("  #view r: 2\n", Body("pick", "pick"));
    }

    [Fact]
    public void AMockDoesNotReachIntoAFunctionItsBlockCalls()
    {
        // 'main' mocks 'two' just before passing 'helper', which still calls the real one.
        Assert.Contains("  #view r: 2\n", Body("main", "helper"));
    }

    [Fact]
    public void TheArgumentsOfAMockedCallStillRun()
    {
        Assert.Contains("  #view n: 4\n", Body("sideEffects", "noisy"));
        Assert.Contains("  #view r: 0\n", Body("sideEffects", "sideEffects"));
    }

    [Fact]
    public void ASpecLineIsLeftAsItIs()
    {
        // '#spec' only records which saved test is in the source; a run neither reads nor rewrites it.
        Assert.Contains("fn sideEffects() i64 {\n  #spec bulk\n", Body("sideEffects", "sideEffects"));
        Assert.Contains("fn noisy(n i64) i64 {\n  #spec sideEffects::bulk\n", Body("sideEffects", "noisy"));
    }

    [Fact]
    public void ARecursiveCallIsMockedInsideItsOwnBody()
    {
        Assert.Contains("  #view r: 40\n", Body("fact", "fact"));
    }

    [Fact]
    public void OnlyThePassedCallRunsLive()
    {
        // 'log(2)' is skipped and 'log(3)' runs inert, so the only call to report is 'log(1)'.
        Assert.Contains("  #view n: 1\n", Body("logs", "log"));
    }

    [Fact]
    public void ASkippedBuiltinPrintsNothingAndItsArgumentStillRuns()
    {
        var run = _fixtures.GetTestRun(Fixture, "quiet");

        Assert.Equal("", run.Result.Output);
        Assert.Contains("  #view n: 5\n", Body("quiet", "noisy"));
    }

    [Theory]
    [InlineData("price", 2)]
    [InlineData("order", 2)]
    [InlineData("main", 1)]
    [InlineData("logs", 1)]
    public void EveryLiveViewIsReached(string underTest, int views)
    {
        var result = _fixtures.GetTestRun(Fixture, underTest).Result;

        Assert.Equal(views, result.Views);
        Assert.Equal(0, result.Undefined);
    }

    [Theory]
    [InlineData("price")]
    [InlineData("main")]
    [InlineData("logs")]
    public void AnnotatingIsIdempotent(string underTest)
    {
        var run = _fixtures.GetTestRun(Fixture, underTest);

        Assert.Equal(run.Source, run.SourceAfterRerun);
    }
}
