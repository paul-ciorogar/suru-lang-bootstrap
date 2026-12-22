using Suru.Compiler.Testing;

namespace Suru.Tests.Compiler.Testing;

/// <summary>
/// The diff-style alignment matching rests on (<c>doc/spec-file.md</c>, "Matching"), over plain
/// names. Each case is rendered as one line: every saved item, then every code item, as the
/// index it is matched to, <c>?</c> when ambiguous and <c>-</c> when missing.
/// </summary>
public class AlignmentTests
{
    private static string Align(string saved, string code)
    {
        var alignment = Alignment.Of(Names(saved), Names(code));
        return $"saved: {string.Join(" ", alignment.Saved)} | code: {string.Join(" ", alignment.Code)}";
    }

    private static string[] Names(string names) => names.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    [Fact]
    public void IdenticalListsMatchOneToOne()
    {
        Assert.Equal("saved: 0 1 2 | code: 0 1 2", Align("a b c", "a b c"));
    }

    [Fact]
    public void EmptyListsAlignToNothing()
    {
        Assert.Equal("saved:  | code: - -", Align("", "a b"));
        Assert.Equal("saved: - - | code: ", Align("a b", ""));
    }

    [Fact]
    public void AnInsertedDirectiveIsTheOnlyOneMissing()
    {
        Assert.Equal("saved: 0 2 | code: 0 - 1", Align("a c", "a b c"));
    }

    [Fact]
    public void ARemovedDirectiveLeavesItsLineMissing()
    {
        Assert.Equal("saved: 0 - 1 | code: 0 2", Align("a b c", "a c"));
    }

    [Fact]
    public void ASwapOfTwoNamesPlacesNeither()
    {
        Assert.Equal("saved: 0 ? ? 3 | code: 0 ? ? 3", Align("a b c d", "a c b d"));
    }

    [Fact]
    public void ARenameMissesOnBothSides()
    {
        Assert.Equal("saved: 0 - 2 | code: 0 - 2", Align("a b c", "a x c"));
    }

    [Fact]
    public void ARunOfRepeatedNamesWithANewOnePlacesNone()
    {
        Assert.Equal("saved: ? ? | code: ? ? ?", Align("u u", "u u u"));
    }

    [Fact]
    public void ARunOfRepeatedNamesUnchangedMatchesInOrder()
    {
        Assert.Equal("saved: 0 1 2 | code: 0 1 2", Align("u u u", "u u u"));
    }

    /// <summary>The first example in <c>doc/spec-file.md</c>: different names anchor the repeats.</summary>
    [Fact]
    public void DifferentNamesAnchorRepeatedOnes()
    {
        Assert.Equal(
            "saved: 0 1 3 4 | code: 0 1 - 2 3",
            Align("unitCost qty discount unitCost", "unitCost qty unitCost discount unitCost"));
    }

    [Fact]
    public void AnAnchorBetweenRepeatsKeepsTheAmbiguityOnOneSide()
    {
        Assert.Equal("saved: ? ? 3 | code: ? ? ? 2", Align("u u x", "u u u x"));
    }
}
