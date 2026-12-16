using Suru.CLI;

namespace Suru.Tests.CLI;

/// <summary>
/// <see cref="TestSelector.Parse"/> reads the grammar whole. What a run does not support yet,
/// such as a saved test, is <see cref="Spec"/>'s to reject, so the grammar does not change when
/// it is supported.
/// </summary>
public class TestSelectorTests
{
    private static TestSelector Parsed(string argument) =>
        TestSelector.Parse(argument).Match(
            selector => selector,
            error => throw new Xunit.Sdk.XunitException($"expected a selector, got error: {error.Message}"));

    private static string Error(string argument) =>
        TestSelector.Parse(argument).Match(
            selector => throw new Xunit.Sdk.XunitException($"expected an error, got '{selector}'"),
            error => error.Message);

    [Fact]
    public void APathAlone()
    {
        Assert.Equal(new TestSelector("src/main.suru", null, null), Parsed("src/main.suru"));
    }

    [Fact]
    public void NothingMeansTheCurrentFolder()
    {
        Assert.Equal(new TestSelector(".", null, null), Parsed(""));
    }

    [Fact]
    public void APathAndAFunction()
    {
        Assert.Equal(new TestSelector("main.suru", "price", null), Parsed("main.suru::price"));
    }

    [Fact]
    public void ANestedFunctionIsDotted()
    {
        Assert.Equal(new TestSelector("main.suru", "outer.helper", null), Parsed("main.suru::outer.helper"));
    }

    // Everything after the second '::' is the test's, separators and all.
    [Fact]
    public void ATestNameIsTheRestOfTheArgument()
    {
        Assert.Equal(
            new TestSelector("main.suru", "price", "bulk::v2/eu"),
            Parsed("main.suru::price::bulk::v2/eu"));
    }

    [Theory]
    [InlineData("main.suru::")]
    [InlineData("main.suru::price.")]
    [InlineData("main.suru::.price")]
    [InlineData("main.suru::2fast")]
    [InlineData("main.suru::pri-ce")]
    public void AFunctionNameFollowsTheLexersRule(string argument)
    {
        var function = argument["main.suru::".Length..];
        Assert.Equal(
            $"'{function}' is not a function name; expected a name like 'price' or 'outer.helper'",
            Error(argument));
    }

    [Fact]
    public void AnEmptyTestNameIsAnError()
    {
        Assert.Equal("expected a test name after 'price::'", Error("main.suru::price::"));
    }

    [Fact]
    public void ItPrintsAsItWasWritten()
    {
        Assert.Equal("main.suru::outer.helper::bulk", Parsed("main.suru::outer.helper::bulk").ToString());
    }
}
