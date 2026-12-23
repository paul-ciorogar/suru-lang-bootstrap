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

    [Fact]
    public void ATestNameFollowsTheFunction()
    {
        Assert.Equal(new TestSelector("main.suru", "price", "bulk_2"), Parsed("main.suru::price::bulk_2"));
    }

    // A test name is an identifier, as in '#save' and the spec file, so it holds no '::' of its own.
    [Theory]
    [InlineData("bulk::v2")]
    [InlineData("v2/eu")]
    [InlineData("2x")]
    [InlineData("bulk.v2")]
    public void ATestNameFollowsTheLexersRule(string test)
    {
        Assert.Equal(
            $"'{test}' is not a test name; a test name is an identifier like 'bulk'",
            Error($"main.suru::price::{test}"));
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
