namespace Suru.Tests.Compiler.Testing;

/// <summary>
/// <c>#mock f()</c>: each mock covers the next call to <c>f</c> written below it in its own
/// function, and a production build runs as if the mocks were comments.
/// </summary>
[Collection("Integration")]
public class MockFunctionTests
{
    private readonly CompiledFixtures _fixtures;

    public MockFunctionTests(CompiledFixtures fixtures) => _fixtures = fixtures;

    private string Source => _fixtures.GetTestRun("mock-function").Source;

    [Fact]
    public void ATestBuildRunsTheMocks()
    {
        Assert.Equal(
            "18\n15\n7\n2\n0\n40\n52\n",
            _fixtures.GetTestRun("mock-function").Result.Output);
    }

    [Fact]
    public void AProductionBuildRunsTheRealFunctions()
    {
        // The 8 is 'quiet's printLn, which the test build skips.
        Assert.Equal(
            "12\n6\n2\n2\n9\n24\n8\n4\n",
            Executable.Run(_fixtures.GetExecutable("mock-function")));
    }

    [Fact]
    public void AValueMockPassAndUncoveredCallEachGetTheirOwnResult()
    {
        // 3 * 5 under the mock, 3 * 3 under 'pass', and 'price' returns 15 + 3 uncovered.
        Assert.Contains("  #view total: 15\n", Source);
        Assert.Contains("  #view qty * unitCost(): 9\n", Source);
    }

    [Fact]
    public void MocksAreTakenInEvaluationOrder()
    {
        Assert.Contains("  #view two() - two(): -10\n", Source);

        // The inner call is evaluated first, so it takes the first mock.
        Assert.Contains("  #view inc(inc(1)): 200\n", Source);
    }

    [Fact]
    public void AMockCoversEveryPassOfALoop()
    {
        Assert.Contains("  #view total: 15\n", Source[Source.IndexOf("fn loop", StringComparison.Ordinal)..]);
    }

    [Fact]
    public void AMockDoesNotReachIntoAFunctionItsBlockCalls()
    {
        // 'main' mocks 'two' just before calling 'helper', which still calls the real one.
        Assert.Contains("  #view r: 2\n", Source);
    }

    [Fact]
    public void TheArgumentsOfAMockedCallStillRun()
    {
        Assert.Contains("  #view n: 4\n", Source);
    }

    [Fact]
    public void ASkippedCallDoesNotRunItsBody()
    {
        // 'log(2)' is skipped, so the last call to reach the view is 'log(1)'.
        Assert.Contains("  #view n: 1\n", Source);
    }

    [Fact]
    public void EveryViewIsReached()
    {
        var result = _fixtures.GetTestRun("mock-function").Result;

        Assert.Equal(8, result.Views);
        Assert.Equal(0, result.Undefined);
    }

    [Fact]
    public void AnnotatingIsIdempotent()
    {
        var run = _fixtures.GetTestRun("mock-function");

        Assert.Equal(run.Source, run.SourceAfterRerun);
    }
}
