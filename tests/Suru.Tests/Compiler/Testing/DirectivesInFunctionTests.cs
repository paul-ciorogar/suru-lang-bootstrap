namespace Suru.Tests.Compiler.Testing;

/// <summary>
/// A test run is about one function: the run calls it directly, its directives run, and a callee
/// runs live only through <c>#mock f() pass</c>. A live body runs once per call, so a directive
/// there can report many times or never, answered by the same id-keyed rules as a loop.
/// </summary>
[Collection("Integration")]
public class DirectivesInFunctionTests
{
    private const string Fixture = "directives-in-function";

    private readonly CompiledFixtures _fixtures;

    public DirectivesInFunctionTests(CompiledFixtures fixtures) => _fixtures = fixtures;

    private string Source(string underTest) => _fixtures.GetTestRun(Fixture, underTest).Source;

    [Fact]
    public void AFunctionIsTestedDirectlyWithItsParameterMocked()
    {
        var source = Source("square");

        Assert.Contains("  #view result: 9\n", source);
        Assert.Contains("  #assert(result, 9): pass\n", source);
    }

    // The run starts at the function under test, not at 'main', so nothing is printed.
    [Fact]
    public void ARunDoesNotStartAtMain()
    {
        Assert.Equal("", _fixtures.GetTestRun(Fixture, "square").Result.Output);
    }

    // 'square' runs inert from 'main': its mock is a comment, so it squares the 2 it was passed,
    // and its lines stay as the fixture has them.
    [Fact]
    public void ACalleeWithNoPassRunsAsProductionAndIsNotAnnotated()
    {
        var run = _fixtures.GetTestRun(Fixture, "main");

        Assert.Equal("4\n36\n7\n42\n", run.Result.Output);
        Assert.Contains("  #view result:\n  #assert(result, 9):\n", run.Source);
    }

    [Fact]
    public void APassedCallRunsTheCalleeLive()
    {
        // 'echo' is passed 1, and its own mock replaces it.
        Assert.Contains("  #view n: 7\n", Source("main"));
    }

    [Fact]
    public void AViewInALiveCalleeCalledThreeTimesShowsTheLastCall()
    {
        var source = Source("tally");

        Assert.Contains("  #view result: 27\n", source);
        Assert.Contains("  #view total: 36\n", source);
    }

    [Fact]
    public void AnAssertInALiveCalleeIsStickyAndKeepsTheValueThatFailed()
    {
        // Failed on the first call, held on the second, failed on the third.
        Assert.Contains("  #assert(result, 8): fail, got 1\n", Source("tally"));
    }

    [Fact]
    public void ADirectiveInALiveCalleeIsCountedOnceHoweverOftenItIsCalled()
    {
        var result = _fixtures.GetTestRun(Fixture, "tally").Result;

        Assert.Equal(0, result.Passed);
        Assert.Equal(1, result.Failed);
        Assert.Equal(2, result.Views);
        Assert.Equal(0, result.Undefined);
        Assert.Single(result.Failures);
    }

    [Fact]
    public void WritesUndefinedInABranchNotTakenAndPastAReturn()
    {
        var run = _fixtures.GetTestRun(Fixture, "sign");

        Assert.Contains("    #view n: undefined\n", run.Source);
        Assert.Contains("  #view 2: undefined\n", run.Source);
        Assert.Equal(2, run.Result.Undefined);
    }

    [Fact]
    public void ANestedFunctionIsTestedByItsQualifiedName()
    {
        Assert.Contains("    #view m: 40\n", Source("outer.inner"));
    }

    [Fact]
    public void AFunctionDeclaredInUnreachableCodeCanBeTested()
    {
        Assert.Contains("      #view 3: 3\n", Source("unreachable.hidden"));
    }

    [Theory]
    [InlineData("square")]
    [InlineData("tally")]
    [InlineData("main")]
    [InlineData("sign")]
    public void AnnotatingAFunctionsDirectivesIsIdempotent(string underTest)
    {
        var run = _fixtures.GetTestRun(Fixture, underTest);

        Assert.Equal(run.Source, run.SourceAfterRerun);
    }
}
