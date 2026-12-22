using Suru.Compiler.Lex;
using Suru.Compiler.Parse.Ast;

namespace Suru.Compiler.Testing;

/// <summary>Why a directive has no saved line, or a saved line no directive.</summary>
public enum UnmatchedReason
{
    /// <summary>Nothing of its kind and name is on the other side.</summary>
    Missing,

    /// <summary>The names fit more than one way, so nothing guesses which.</summary>
    Ambiguous,

    /// <summary>The names fit, but the saved value no longer type-checks against the directive.</summary>
    WrongType,
}

/// <summary>A directive of the code that takes no saved line.</summary>
/// <param name="Line">The saved line it was matched to by name, set exactly when <paramref name="Reason"/> is <see cref="UnmatchedReason.WrongType"/>.</param>
/// <param name="Expected">The type the directive wants, set exactly with <paramref name="Line"/>.</param>
public sealed record UnmatchedDirective(
    Directive Directive, UnmatchedReason Reason, TestSpecLine? Line = null, SuruType? Expected = null)
{
    /// <param name="test">The test as a report names it, <c>price::single</c>.</param>
    public string Describe(string test) => Reason switch
    {
        UnmatchedReason.Missing => $"'{test}' has no saved value for '{SpecMatch.Display(Directive)}'",
        UnmatchedReason.Ambiguous =>
            $"'{test}' cannot tell which '{SpecMatch.Display(Directive)}' is new, so it has no saved value",
        _ => $"'{test}' saved '{Line!.Text}', which no longer fits '{SpecMatch.Display(Directive)}' of type {Expected?.ToString() ?? "unknown"}",
    };
}

/// <summary>
/// A saved line that no directive takes. A run ignores it, and a spec keeps it until that test
/// is saved again, since a value the code cannot place today may still be placed by hand.
/// </summary>
public sealed record UnmatchedLine(TestSpecLine Line, UnmatchedReason Reason)
{
    /// <inheritdoc cref="UnmatchedDirective.Describe"/>
    public string Describe(string test) => Reason switch
    {
        UnmatchedReason.Ambiguous => $"'{test}' saved '{Line.Text}', which more than one directive could take",
        _ => $"'{test}' saved '{Line.Text}', which matches no directive",
    };
}

/// <summary>
/// One saved test placed on the code it now runs against (<c>doc/spec-file.md</c>, "Matching"):
/// the function's own mocks and asserts, in source order, aligned with the test's lines by kind
/// and name. Every directive and every line is accounted for exactly once.
/// <para>
/// It only says what was placed and why the rest was not. What a run does with an unmatched
/// directive (a mock is <c>undefined</c>, an assert fails) is the run's business.
/// </para>
/// </summary>
/// <param name="Matched">The saved line of each directive that has one, keyed by the directive itself.</param>
/// <param name="Unmatched">The directives with no saved line, in source order.</param>
/// <param name="Ignored">The saved lines no directive takes, in the order they were saved.</param>
public sealed record SpecMatch(
    IReadOnlyDictionary<Directive, TestSpecLine> Matched,
    IReadOnlyList<UnmatchedDirective> Unmatched,
    IReadOnlyList<UnmatchedLine> Ignored)
{
    private enum Kind
    {
        Mock,
        MockCall,
        Assert,
    }

    /// <summary>What a directive and a line are aligned on. How a function mock resolves is not part of it.</summary>
    private readonly record struct Key(Kind Kind, string Name);

    /// <param name="function">A declaration of a module analyzed in test mode with no errors, since the directives' types decide what a saved value fits.</param>
    public static SpecMatch Of(FunctionDeclaration function, TestSpec test)
    {
        var directives = FunctionBody.Statements(function)
            .OfType<Directive>()
            .Where(directive => directive is MockDirective or MockCallDirective or AssertDirective)
            .ToList();
        var lines = test.Lines;

        var alignment = Alignment.Of(lines.Select(KeyOf).ToList(), directives.Select(KeyOf).ToList());
        var covered = CoveredCallTypes(function);

        var matched = new Dictionary<Directive, TestSpecLine>(ReferenceEqualityComparer.Instance);
        var unmatched = new List<UnmatchedDirective>();
        for (var j = 0; j < directives.Count; j++)
        {
            var directive = directives[j];
            var placement = alignment.Code[j];
            if (placement.Kind != PlacementKind.Matched)
            {
                unmatched.Add(new UnmatchedDirective(directive, Reason(placement.Kind)));
                continue;
            }

            var line = lines[placement.Other];
            var expected = ExpectedType(directive, covered);
            if (Fits(directive, line, expected))
                matched.Add(directive, line);
            else
                unmatched.Add(new UnmatchedDirective(directive, UnmatchedReason.WrongType, line, expected));
        }

        var ignored = lines
            .Select((line, i) => (line, placement: alignment.Saved[i]))
            .Where(saved => saved.placement.Kind != PlacementKind.Matched)
            .Select(saved => new UnmatchedLine(saved.line, Reason(saved.placement.Kind)))
            .ToList();

        return new SpecMatch(matched, unmatched, ignored);
    }

    /// <summary>How a report names a directive: <c>#mock qty</c>, <c>#mock unitCost()</c>, <c>#assert(total, …)</c>.</summary>
    public static string Display(Directive directive) => directive switch
    {
        MockDirective mock => $"#mock {mock.Name}",
        MockCallDirective mock => $"#mock {mock.Name}()",
        AssertDirective assert => $"#assert({assert.ActualText}, …)",
        _ => throw new ArgumentException($"no saved line for {directive.GetType().Name}", nameof(directive)),
    };

    private static UnmatchedReason Reason(PlacementKind kind) =>
        kind == PlacementKind.Ambiguous ? UnmatchedReason.Ambiguous : UnmatchedReason.Missing;

    private static Key KeyOf(Directive directive) => directive switch
    {
        MockDirective mock => new Key(Kind.Mock, mock.Name),
        MockCallDirective mock => new Key(Kind.MockCall, mock.Name),
        AssertDirective assert => new Key(Kind.Assert, TokensOf(assert.ActualText)),
        _ => throw new ArgumentException($"no saved line for {directive.GetType().Name}", nameof(directive)),
    };

    private static Key KeyOf(TestSpecLine line) => line switch
    {
        TestSpecMock mock => new Key(Kind.Mock, mock.Name),
        TestSpecMockCall mock => new Key(Kind.MockCall, mock.Name),
        TestSpecAssert assert => new Key(Kind.Assert, TokensOf(assert.Actual.Text)),
        _ => throw new ArgumentException($"unknown spec line {line.GetType().Name}", nameof(line)),
    };

    /// <summary>
    /// An assert's name, token by token: spacing does not count (<c>t*rate</c> is <c>t * rate</c>),
    /// every token does, so <c>(t * rate)</c> and <c>0xff</c> are names of their own. A stricter
    /// name costs little, since saving a test writes its block anew.
    /// </summary>
    private static string TokensOf(string text)
    {
        var lexer = new Lexer(text, "", BuildMode.Test);
        var lexemes = new List<string>();
        for (var token = lexer.NextToken(); token.Kind != TokenKind.Eof; token = lexer.NextToken())
            lexemes.Add(text[token.Start..token.End]);
        return string.Join(" ", lexemes);
    }

    /// <summary>The type each function mock's covered call yields, which is what a saved value must be.</summary>
    private static Dictionary<MockCallDirective, SuruType?> CoveredCallTypes(FunctionDeclaration function) =>
        FunctionBody.Statements(function)
            .SelectMany(FunctionBody.Expressions)
            .OfType<CallExpression>()
            .Where(call => call.Mock is not null)
            .ToDictionary(call => call.Mock!, call => call.Type);

    private static SuruType? ExpectedType(Directive directive, Dictionary<MockCallDirective, SuruType?> covered) =>
        directive switch
        {
            MockDirective mock => mock.Value.Type,
            MockCallDirective mock => covered.GetValueOrDefault(mock),
            AssertDirective assert => assert.Actual.Type,
            _ => null,
        };

    private static bool Fits(Directive directive, TestSpecLine line, SuruType? expected) => (directive, line) switch
    {
        (MockDirective, TestSpecMock mock) => expected is not null && LiteralType(mock.Value) == expected,
        (MockCallDirective, TestSpecMockCall { Kind: MockKind.Pass }) => true,
        (MockCallDirective, TestSpecMockCall { Kind: MockKind.Skip }) => expected == SuruType.Void,
        (MockCallDirective, TestSpecMockCall { Kind: MockKind.Value } mock) =>
            expected is not null && expected != SuruType.Void && LiteralType(mock.Value!) == expected,
        (AssertDirective, TestSpecAssert assert) => expected is not null && LiteralType(assert.Expected) == expected,
        _ => false,
    };

    /// <summary>A saved value is a literal (<see cref="SpecReader"/> refuses anything else), so its node says its type.</summary>
    private static SuruType? LiteralType(TestSpecValue value) => value.Expression switch
    {
        BoolLiteral => SuruType.Bool,
        IntLiteral => SuruType.I64,
        FloatLiteral => SuruType.F64,
        _ => null,
    };
}
