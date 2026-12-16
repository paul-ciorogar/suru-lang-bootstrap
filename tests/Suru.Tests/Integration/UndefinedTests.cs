namespace Suru.Tests.Integration;

/// <summary>
/// The <c>undefined</c> value, end to end: a parameter of the function under test that no
/// <c>#mock</c> sets, and everything it takes part in. Each case is its own function under test,
/// and each run is made twice, so annotating an undefined value is checked to be idempotent too.
/// </summary>
[Collection("Integration")]
public class UndefinedTests
{
    private const string Fixture = "undefined";

    private readonly CompiledFixtures _fixtures;

    public UndefinedTests(CompiledFixtures fixtures) => _fixtures = fixtures;

    /// <summary>One function's text as a run of it left it.</summary>
    private string Body(string function)
    {
        var run = _fixtures.GetTestRun(Fixture, function);
        Assert.Equal(run.Source, run.SourceAfterRerun);

        var start = run.Source.IndexOf($"fn {function}(", StringComparison.Ordinal);
        var end = run.Source.IndexOf("\n}\n", start, StringComparison.Ordinal);
        return run.Source[start..(end + 3)];
    }

    [Fact]
    public void AMockedParameterIsDefined()
    {
        Assert.Contains("  #view n * 2: 8\n", Body("mocked"));
        Assert.True(_fixtures.GetTestRun(Fixture, "mocked").Result.Success);
    }

    [Fact]
    public void AnOperationOnAnUnmockedParameterIsUndefined()
    {
        var body = Body("viewed");
        Assert.Contains("  #view n * 2: undefined\n", body);
        Assert.Contains("  #view n = 1: undefined\n", body);

        var result = _fixtures.GetTestRun(Fixture, "viewed").Result;
        Assert.Equal(2, result.Views);
        Assert.Equal(0, result.Undefined);
        Assert.True(result.Success);
    }

    [Fact]
    public void AnAssertOnAnUndefinedValueFails()
    {
        Assert.Contains("  #assert(n + 1, 3): fail, got undefined\n", Body("asserted"));

        var result = _fixtures.GetTestRun(Fixture, "asserted").Result;
        Assert.Equal(1, result.Failed);
        Assert.EndsWith("assert failed: expected 3, got undefined", Assert.Single(result.Failures));
        Assert.False(result.Success);
    }

    [Fact]
    public void AnInertCallOnAnUndefinedArgumentDoesNotRun()
    {
        Assert.Contains("  #view r: undefined\n", Body("inertCall"));
        Assert.Equal("", _fixtures.GetTestRun(Fixture, "inertCall").Result.Output);
    }

    [Fact]
    public void AnUndefinedLeftSideDoesNotRunTheRightSide()
    {
        Assert.Contains("  #view b: undefined\n", Body("shortCircuit"));
        Assert.Equal("", _fixtures.GetTestRun(Fixture, "shortCircuit").Result.Output);
    }

    [Fact]
    public void AnUndefinedIfConditionStopsTheRun()
    {
        var body = Body("stopsAtIf");
        Assert.Contains("  #view before: 1\n", body);
        Assert.Contains("  #view before + 1: undefined\n", body);

        var result = _fixtures.GetTestRun(Fixture, "stopsAtIf").Result;
        Assert.EndsWith(
            "(52,3): 'stopsAtIf': the condition of this 'if' is undefined; mock 'n' to run past it",
            result.Stop);
        Assert.Equal("", result.Output);
        Assert.Equal(1, result.Undefined);
        Assert.False(result.Crashed);
        Assert.False(result.Success);
    }

    [Fact]
    public void AnUndefinedWhileConditionStopsTheRunAndNamesEveryUnmockedParameter()
    {
        Assert.Contains("  #view i: undefined\n", Body("stopsAtWhile"));

        Assert.EndsWith(
            "(61,3): 'stopsAtWhile': the condition of this 'while' is undefined; " +
            "mock 'a' and 'b' to run past it",
            _fixtures.GetTestRun(Fixture, "stopsAtWhile").Result.Stop);
    }
}
