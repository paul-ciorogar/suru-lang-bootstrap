namespace Suru.Tests.Integration;

/// <summary>
/// A live body carries a defined bit beside every value, which production code never sees. A run
/// that meets no undefined value must compute exactly what production does, so each fixture is
/// run twice: as a production executable, and as a test of <c>main</c>, whose body is then live.
/// </summary>
[Collection("Integration")]
public class LiveBodyTests(CompiledFixtures fixtures)
{
    [Theory]
    [InlineData("expressions")]
    [InlineData("short-circuit")]
    [InlineData("if")]
    [InlineData("while")]
    [InlineData("blocks")]
    [InlineData("functions")]
    [InlineData("constants")]
    [InlineData("print")]
    [InlineData("live-calls")]
    public void ALiveMainPrintsWhatProductionPrints(string fixture)
    {
        var production = Executable.Run(fixtures.GetExecutable(fixture));

        var run = fixtures.GetTestRun(fixture, "main").Result;

        Assert.True(run.Success, string.Join("\n", run.Errors));
        Assert.Equal(production, run.Output);
    }
}
