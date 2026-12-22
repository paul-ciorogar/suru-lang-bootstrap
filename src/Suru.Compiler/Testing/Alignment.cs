namespace Suru.Compiler.Testing;

/// <summary>How one item of a list fared in an <see cref="Alignment"/>.</summary>
public enum PlacementKind
{
    /// <summary>Every longest alignment pairs it with the same item of the other list.</summary>
    Matched,

    /// <summary>Some longest alignment pairs it, but not every one agrees on it.</summary>
    Ambiguous,

    /// <summary>No longest alignment pairs it with anything.</summary>
    Missing,
}

/// <param name="Other">The index of the item it is matched to; -1 unless <paramref name="Kind"/> is <see cref="PlacementKind.Matched"/>.</param>
public readonly record struct Placement(PlacementKind Kind, int Other)
{
    public override string ToString() => Kind switch
    {
        PlacementKind.Matched => Other.ToString(),
        PlacementKind.Ambiguous => "?",
        _ => "-",
    };
}

/// <summary>
/// Two lists of keys aligned the way a diff aligns two files: the pairs of equal keys, never
/// crossing, that keep as many items as possible (<c>doc/spec-file.md</c>, "Matching").
/// <para>
/// An item is matched only when <em>every</em> longest alignment pairs it with the same item.
/// When the keys alone cannot say which of several equal items is the new one, none of them is
/// matched: a saved value is never guessed onto a directive.
/// </para>
/// </summary>
/// <param name="Saved">One placement per saved item, its <c>Other</c> an index into the code.</param>
/// <param name="Code">One placement per code item, its <c>Other</c> an index into the saved items.</param>
public sealed record Alignment(IReadOnlyList<Placement> Saved, IReadOnlyList<Placement> Code)
{
    /// <summary>
    /// Decides each item from the longest common subsequence of a prefix and of a suffix, so it
    /// never enumerates the alignments, which a run of repeated keys makes exponential.
    /// </summary>
    public static Alignment Of<TKey>(
        IReadOnlyList<TKey> saved, IReadOnlyList<TKey> code, IEqualityComparer<TKey>? comparer = null)
    {
        comparer ??= EqualityComparer<TKey>.Default;
        int n = saved.Count, m = code.Count;

        // prefix[i, j]: longest alignment of saved[..i] with code[..j]; suffix of saved[i..] with code[j..].
        var prefix = new int[n + 1, m + 1];
        var suffix = new int[n + 1, m + 1];
        for (var i = 1; i <= n; i++)
            for (var j = 1; j <= m; j++)
                prefix[i, j] = comparer.Equals(saved[i - 1], code[j - 1])
                    ? prefix[i - 1, j - 1] + 1
                    : Math.Max(prefix[i - 1, j], prefix[i, j - 1]);
        for (var i = n - 1; i >= 0; i--)
            for (var j = m - 1; j >= 0; j--)
                suffix[i, j] = comparer.Equals(saved[i], code[j])
                    ? suffix[i + 1, j + 1] + 1
                    : Math.Max(suffix[i + 1, j], suffix[i, j + 1]);
        var longest = suffix[0, 0];

        bool Usable(int i, int j) =>
            comparer.Equals(saved[i], code[j]) && prefix[i, j] + 1 + suffix[i + 1, j + 1] == longest;

        var savedPlacements = new Placement[n];
        var codePlacements = new Placement[m];
        Array.Fill(codePlacements, new Placement(PlacementKind.Missing, -1));

        for (var i = 0; i < n; i++)
        {
            var usable = Enumerable.Range(0, m).Where(j => Usable(i, j)).ToList();
            foreach (var j in usable)
                codePlacements[j] = new Placement(PlacementKind.Ambiguous, -1);

            // Some longest alignment leaves saved[i] out when one splits the code around it.
            var skippable = Enumerable.Range(0, m + 1).Any(j => prefix[i, j] + suffix[i + 1, j] == longest);

            savedPlacements[i] = usable.Count == 0 ? new Placement(PlacementKind.Missing, -1)
                : skippable || usable.Count > 1 ? new Placement(PlacementKind.Ambiguous, -1)
                : new Placement(PlacementKind.Matched, usable[0]);
        }

        // A code item pairs with a matched line in every alignment, so with nothing else in any.
        for (var i = 0; i < n; i++)
            if (savedPlacements[i].Kind == PlacementKind.Matched)
                codePlacements[savedPlacements[i].Other] = new Placement(PlacementKind.Matched, i);

        return new Alignment(savedPlacements, codePlacements);
    }
}
