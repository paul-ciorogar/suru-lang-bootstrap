using Suru.Compiler.Testing;

namespace Suru.Tests.Compiler.Testing;

/// <summary>
/// The channel's failures, each its own sentence. A run that fails on the channel leaves the
/// source unwritten, since nothing it reported can be trusted to be the whole story.
/// </summary>
[Collection("Integration")]
public class TestChannelTests
{
    /// <summary>Short, because the run is meant to be killed at this deadline.</summary>
    private static readonly TestOptions Hang =
        new(TestOptions.Default.Connect, TimeSpan.FromMilliseconds(200));

    private readonly CompiledFixtures _fixtures;

    public TestChannelTests(CompiledFixtures fixtures) => _fixtures = fixtures;

    [Fact]
    public void AProgramThatNeverEndsIsKilledAtTheRunDeadline()
    {
        Assert.Equal(
            ["The program connected but did not finish within 200ms, and was killed. Raise it with --timeout=<ms>."],
            _fixtures.GetFailedTestRun("hang", Hang).Errors);
    }

    [Fact]
    public void AKilledRunLeavesTheSourceUnwritten()
    {
        // The '#view' before the loop did send its frame; it is still not written back.
        Assert.Equal(
            File.ReadAllText(CompiledFixtures.FixturePath("hang")),
            _fixtures.GetFailedTestRun("hang", Hang).Source);
    }
}
